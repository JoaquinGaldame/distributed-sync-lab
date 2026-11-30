using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using IntegrationsCore.Contracts;
using IntegrationsCore.Source;
using static IntegrationsCore.Contracts.ProjectionRules;

namespace IntegrationsCore.OtaA;

public sealed record OtaAProfile(
    int PropertyTypeId, int UnitTypeId, int LanguageId, int CancellationPolicyId,
    IReadOnlyDictionary<string, int> CurrencyIds, string RatePlanName);

public sealed class OtaAAdapter(string channelCode)
{
    private static readonly string[] PropertyFields =
        ["externalCode", "name", "propertyTypeId", "currencyId", "primaryLanguageId", "timezone", "status"];

    public ChannelCapabilities Capabilities { get; } = new(true, true, RemovalMode.PhysicalDelete, true,
        [ExternalResourceKind.Accommodation, ExternalResourceKind.ReservableResource, ExternalResourceKind.PricingConfiguration]);

    public ProjectionPlan PrepareContent(PmsSnapshot source, ScenarioProfile scenario, OtaAProfile profile,
        IReadOnlyList<ExternalMapping> mappings, ContentIntent intent, string? currentStatus = null)
    {
        if (CheckSource(source, channelCode) is { } issue)
            return ProjectionPlan.Rejected(issue);
        var issues = ValidateContent(source.Content, scenario);
        ValidateNightlyRates(source, issues);
        var ids = Resolve(source, mappings, issues);
        var currencyId = ResolveCurrency(Currency(source, issues), profile, issues);
        var resource = source.ReservableResources[0];
        if (!ValidText(resource.Name, 200))
            issues.Add(Missing("resource.name"));
        if (profile.PropertyTypeId <= 0 || profile.UnitTypeId <= 0 || profile.LanguageId <= 0
            || profile.CancellationPolicyId <= 0 || !ValidText(profile.RatePlanName, 150))
            issues.Add(Missing("otaA.catalogOrRatePlanName"));
        if (intent == ContentIntent.Update && (!ids.Property.HasValue || currentStatus is not ("active" or "inactive" or "draft")))
            issues.Add(new("remote_state_required", "status", "Actualizar requiere la propiedad externa y su estado observado."));
        if (!Enum.IsDefined(intent))
            issues.Add(Missing("contentIntent"));
        if (issues.Count > 0)
            return ProjectionPlan.Rejected(issues);

        var steps = new List<PreparedStep>();
        var pending = new List<ExternalResourceKey>();
        var checks = new List<RemoteCheck>();
        var preconditions = new List<RemoteCheck>();
        var status = intent == ContentIntent.Publish ? "active" : currentStatus!;
        var property = new
        {
            ExternalCode = CorrelationCode("p", ids.PropertyKey), Name = source.Content.Name.Trim(),
            profile.PropertyTypeId, CurrencyId = currencyId, PrimaryLanguageId = profile.LanguageId,
            Timezone = scenario.Timezone.Trim(), Status = status
        };
        var unit = new
        {
            ExternalCode = CorrelationCode("u", ids.UnitKey), resource.Name, profile.UnitTypeId, TotalUnits = 1,
            MaximumOccupancy = scenario.MaxGuests, MaximumAdults = scenario.MaxAdults,
            MaximumChildren = scenario.MaxChildren, IsActive = true
        };
        var ratePlan = new
        {
            ExternalCode = CorrelationCode("r", ids.PlanKey), Name = profile.RatePlanName, profile.CancellationPolicyId,
            source.Content.MinimumNights, MaximumNights = scenario.MaxNights, IsActive = true
        };

        var propertyPath = Upsert("property", "/properties", ids.Property, ids.PropertyKey, property, "data.property");
        if (propertyPath is not null)
        {
            preconditions.Add(CurrencyCheck(propertyPath, currencyId));
            if (intent == ContentIntent.Update)
                preconditions.Add(new(Get(propertyPath), [ExpectedValue.From("data.property.status", status)]));
            var locationWrite = RemoteRequest.WithBody("PUT", propertyPath + "/location", Location(source.Content, scenario));
            steps.Add(new("location", locationWrite));
            checks.Add(ContentCheck(Get(propertyPath), "data.location", locationWrite.Body!.Value));
            var unitPath = Upsert("unit", propertyPath + "/units", ids.Unit, ids.UnitKey, unit, "data.unit");
            if (unitPath is not null)
            {
                var planPath = Upsert("rate-plan", unitPath + "/rate-plans", ids.Plan, ids.PlanKey, ratePlan, "data", "cancellationPolicyId");
                if (planPath is not null)
                    checks.Add(new(Get(planPath), [ExpectedValue.From("data.cancellationPolicy.id", profile.CancellationPolicyId)]));
            }
            else
                pending.Add(ids.PlanKey);
        }
        else
            pending.AddRange([ids.UnitKey, ids.PlanKey]);

        return new(steps, pending, [], checks, [],
            intent == ContentIntent.Publish ? RemotePublicationState.Published : null, preconditions);

        string? Upsert<T>(string step, string collection, long? id, ExternalResourceKey key, T body,
            string responseSection, params string[] omitted)
        {
            var path = id.HasValue ? $"{collection}/{id.Value.ToString(CultureInfo.InvariantCulture)}" : collection;
            var write = RemoteRequest.WithBody(id.HasValue ? "PUT" : "POST", path, body);
            steps.Add(new(step, write, id.HasValue ? null : new GeneratedIdentity(key, true)));
            if (id.HasValue)
            {
                checks.Add(ContentCheck(Get(path), responseSection, write.Body!.Value, omitted));
                return path;
            }

            pending.Add(key);
            return null;
        }
    }

    public ProjectionPlan PrepareCalendar(PmsSnapshot source, OtaAProfile profile, IReadOnlyList<ExternalMapping> mappings,
        bool prices = true, bool availability = true)
    {
        if (CheckSource(source, channelCode) is { } issue)
            return ProjectionPlan.Rejected(issue);
        var issues = new List<IntegrationIssue>();
        var ids = Resolve(source, mappings, issues);
        var expected = Calendar(source, prices, availability, issues);
        var currencyId = prices ? ResolveCurrency(CalendarCurrencyCode, profile, issues) : 0;
        if (issues.Count > 0)
            return ProjectionPlan.Rejected(issues);

        var pending = new List<ExternalResourceKey>();
        if (!ids.Property.HasValue) pending.Add(ids.PropertyKey);
        if (!ids.Unit.HasValue) pending.Add(ids.UnitKey);
        if (!ids.Plan.HasValue) pending.Add(ids.PlanKey);
        if (pending.Count > 0)
            return new([], pending, [], [], expected);

        var days = expected.Select(day => new CalendarWriteDay(day.Date, day.Price,
            day.Available is bool available ? (available ? 1 : 0) : null,
            day.Available is bool open ? (open ? 0 : 1) : null)).ToArray();
        var write = RemoteRequest.WithBody("POST", "/availability/sync",
            new CalendarWrite(ids.Property!.Value, ids.Unit!.Value, ids.Plan!.Value, days));
        var read = RemoteRequest.WithBody("POST", "/availability/list",
            new CalendarRead(ids.Property.Value, ids.Unit.Value, ids.Plan.Value, source.Window.From, source.Window.Days));
        var dimensions = new List<CalendarDimension>();
        var checks = new List<RemoteCheck>();
        AddCheck(CalendarDimension.Price, days.Where(day => day.Price.HasValue).Select(day =>
            new ExpectedRow([ExpectedValue.From("date", day.Date), ExpectedValue.From("price", day.Price)])));
        AddCheck(CalendarDimension.Availability, days.Where(day => day.Closed.HasValue).Select(day =>
            new ExpectedRow([ExpectedValue.From("date", day.Date), ExpectedValue.From("closed", day.Closed),
                ExpectedValue.From("available_units", day.AvailableUnits)])));
        var preconditions = new List<RemoteCheck>();
        if (prices)
        {
            var currency = new RemoteCheck(Get(PropertyPath(ids.Property.Value)),
                [ExpectedValue.From("data.property.id", ids.Property.Value), ExpectedValue.From("data.property.currencyId", currencyId)],
                Dimension: CalendarDimension.Price);
            preconditions.Add(currency);
            checks.Add(currency);
        }
        return new([new("calendar", write, CalendarDimensions: dimensions)], [], [], checks, expected,
            Preconditions: preconditions);

        void AddCheck(CalendarDimension dimension, IEnumerable<ExpectedRow> rows)
        {
            var expectedRows = rows.ToArray();
            if (expectedRows.Length == 0)
                return;
            dimensions.Add(dimension);
            checks.Add(new(read,
                [ExpectedValue.From("data.property_id", ids.Property), ExpectedValue.From("data.unit_id", ids.Unit),
                    ExpectedValue.From("data.rate_plan_id", ids.Plan)], "data.days", expectedRows, dimension));
        }
    }

    public static bool IsUnconfiguredCalendar(RemoteRequest request, HttpStatusCode? status, JsonElement response) =>
        request.Path == "/availability/list" && status == HttpStatusCode.Conflict &&
        WireValue.TryGet(response, "error.code", out var code) && code.ValueKind == JsonValueKind.String &&
        code.GetString() == "availability_not_configured";

    public ProjectionPlan PrepareLifecycle(PmsPublication publication, IReadOnlyList<ExternalMapping> mappings,
        PublicationIntent intent, JsonElement observed = default)
    {
        if (CheckPublication(publication, channelCode) is { } issue)
            return ProjectionPlan.Rejected(issue);
        if (intent is not (PublicationIntent.Close or PublicationIntent.Open or PublicationIntent.Remove))
            return ProjectionPlan.Rejected(new IntegrationIssue("unsupported_operation", "operation", "Usá PrepareContent para publicar."));
        var issues = new List<IntegrationIssue>();
        var key = Accommodation(publication.Key);
        var id = ReadId(publication, mappings, key, issues);
        if (issues.Count > 0) return ProjectionPlan.Rejected(issues);
        if (id is not long value) return new([], [key], [], [], []);
        var path = PropertyPath(value);
        if (intent == PublicationIntent.Remove) return Remove(path);
        return SetStatus(path, "data.property", "status", intent == PublicationIntent.Close ? "inactive" : "active",
            intent == PublicationIntent.Close ? RemotePublicationState.Closed : RemotePublicationState.Published,
            observed, ExpectedValue.From("data.property.id", value), PropertyFields);
    }

    private static RemoteCheck CurrencyCheck(string path, int currencyId) =>
        new(Get(path), [ExpectedValue.From("data.property.currencyId", currencyId)]);

    private static string PropertyPath(long id) => $"/properties/{id.ToString(CultureInfo.InvariantCulture)}";

    private static int ResolveCurrency(string? currency, OtaAProfile profile, List<IntegrationIssue> issues)
    {
        if (currency is null) return 0;
        if (profile.CurrencyIds.TryGetValue(currency, out var id) && id > 0) return id;
        issues.Add(new("unsupported_currency", "currency", "La moneda PMS no tiene una correspondencia en el catálogo de OTA A."));
        return 0;
    }

    private static Ids Resolve(PmsSnapshot source, IReadOnlyList<ExternalMapping> mappings, List<IntegrationIssue> issues)
    {
        var publication = source.Publication;
        var resource = source.ReservableResources[0];
        var rootKey = Accommodation(publication.Key);
        var unitKey = new ExternalResourceKey(publication.Key, ExternalResourceKind.ReservableResource, resource.Key);
        var planKey = new ExternalResourceKey(publication.Key, ExternalResourceKind.PricingConfiguration, resource.Key);
        var root = ReadId(publication, mappings, rootKey, issues);
        var unit = ReadId(publication, mappings, unitKey, issues);
        var plan = ReadId(publication, mappings, planKey, issues);
        if ((!root.HasValue && unit.HasValue) || (!unit.HasValue && plan.HasValue))
            issues.Add(new("orphan_mapping", "externalId", "La correspondencia hija requiere la correspondencia padre."));
        return new(rootKey, unitKey, planKey, root, unit, plan);
    }

    private static long? ReadId(PmsPublication publication, IReadOnlyList<ExternalMapping> mappings,
        ExternalResourceKey key, List<IntegrationIssue> issues)
    {
        var raw = Mapping(publication, mappings, key, issues);
        if (raw is null) return null;
        if (long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0) return id;
        issues.Add(new("invalid_external_id", key.Kind.ToString(), "OTA A requiere un ID numérico positivo."));
        return null;
    }

    private sealed record Ids(ExternalResourceKey PropertyKey, ExternalResourceKey UnitKey, ExternalResourceKey PlanKey,
        long? Property, long? Unit, long? Plan);

    private sealed record CalendarWrite(
        [property: JsonPropertyName("property_id")] long PropertyId,
        [property: JsonPropertyName("unit_id")] long UnitId,
        [property: JsonPropertyName("rate_plan_id")] long RatePlanId,
        IReadOnlyList<CalendarWriteDay> Days);

    private sealed record CalendarWriteDay(DateOnly Date, decimal? Price,
        [property: JsonPropertyName("available_units")] int? AvailableUnits, int? Closed);

    private sealed record CalendarRead(
        [property: JsonPropertyName("property_id")] long PropertyId,
        [property: JsonPropertyName("unit_id")] long UnitId,
        [property: JsonPropertyName("rate_plan_id")] long RatePlanId,
        [property: JsonPropertyName("start_date")] DateOnly StartDate, int Days);
}
