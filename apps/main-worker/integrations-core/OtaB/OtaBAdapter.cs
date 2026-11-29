using System.Globalization;
using System.Text.Json;
using IntegrationsCore.Contracts;
using IntegrationsCore.Source;
using static IntegrationsCore.Contracts.ProjectionRules;

namespace IntegrationsCore.OtaB;

public sealed record OtaBProfile(
    string CategoryCode, IReadOnlyDictionary<string, string> RentalModeByRoomType,
    string LanguageCode, string CancellationTermCode, IReadOnlyDictionary<string, int> CurrencyDecimals);

public sealed class OtaBAdapter(string channelCode)
{
    private static readonly string[] ListingFields =
        ["title", "categoryCode", "rentalModeCode", "currencyCode", "primaryLanguageCode",
            "secondaryLanguageCode", "timezone", "statusCode", "maxGuests"];

    public ChannelCapabilities Capabilities { get; } = new(true, true, RemovalMode.PhysicalDelete, false,
        [ExternalResourceKind.Accommodation]);

    public ProjectionPlan PrepareContent(PmsSnapshot source, ScenarioProfile scenario, OtaBProfile profile,
        IReadOnlyList<ExternalMapping> mappings, ContentIntent intent, string? currentStatus = null)
    {
        if (CheckSource(source, channelCode) is { } issue)
            return ProjectionPlan.Rejected(issue);
        var issues = ValidateContent(source.Content, scenario);
        _ = Calendar(source, prices: true, availability: false, issues);
        var key = Accommodation(source.Publication.Key);
        var id = ReadId(source.Publication, mappings, key, issues);
        var currency = Currency(source, issues);
        if (currency is not null)
            ResolvePrecision(currency, profile, issues);
        if (!ValidText(profile.CategoryCode, 40) || !ValidText(profile.LanguageCode, 15)
            || !ValidText(profile.CancellationTermCode, 60))
            issues.Add(Missing("otaB.catalog"));
        string? rentalMode = null;
        if (source.Content.RoomType is not { } roomType
            || !profile.RentalModeByRoomType.TryGetValue(roomType, out rentalMode) || !ValidText(rentalMode, 30))
            issues.Add(new("unsupported_room_type", "roomType", "El tipo de alojamiento PMS requiere una traducción de modalidad para OTA B."));
        if (intent == ContentIntent.Update && (!id.HasValue || currentStatus is not ("DRAFT" or "LIVE" or "HIDDEN" or "ARCHIVED")))
            issues.Add(new("remote_state_required", "statusCode", "Actualizar requiere el anuncio externo y su estado observado."));
        if (!Enum.IsDefined(intent))
            issues.Add(Missing("contentIntent"));
        if (issues.Count > 0)
            return ProjectionPlan.Rejected(issues);

        var listing = new
        {
            Title = source.Content.Name.Trim(), profile.CategoryCode, RentalModeCode = rentalMode, CurrencyCode = currency,
            PrimaryLanguageCode = profile.LanguageCode, SecondaryLanguageCode = (string?)null, Timezone = scenario.Timezone.Trim(),
            StatusCode = intent == ContentIntent.Publish ? "LIVE" : currentStatus, scenario.MaxGuests
        };
        RemotePublicationState? expected = intent == ContentIntent.Publish ? RemotePublicationState.Published : null;
        if (id is not Guid existing)
        {
            var request = RemoteRequest.WithBody("POST", "/listings", listing);
            return new([new("listing", request, new GeneratedIdentity(key, false))], [key], [], [], [], expected);
        }

        var path = ListingPath(existing);
        var general = RemoteRequest.WithBody("PUT", path, listing);
        var location = RemoteRequest.WithBody("PUT", path + "/location", Location(source.Content, scenario));
        var rules = RemoteRequest.WithBody("PUT", path + "/booking-rules", new
        {
            profile.CancellationTermCode, MinNights = source.Content.MinimumNights, scenario.MaxNights
        });
        var preconditions = new List<RemoteCheck> { CurrencyCheck(path, currency!) };
        if (intent == ContentIntent.Update)
            preconditions.Add(new(Get(path), [ExpectedValue.From("data.listing.statusCode", currentStatus)]));

        return new([new("listing", general), new("location", location), new("booking-rules", rules)], [], [],
            [
                ContentCheck(Get(path), "data.listing", general.Body!.Value),
                ContentCheck(Get(path), "data.location", location.Body!.Value),
                ContentCheck(Get(path), "data.bookingRules", rules.Body!.Value)
            ], [], expected, preconditions);
    }

    public ProjectionPlan PrepareCalendar(PmsSnapshot source, OtaBProfile profile, IReadOnlyList<ExternalMapping> mappings,
        bool prices = true, bool availability = true)
    {
        if (CheckSource(source, channelCode) is { } issue)
            return ProjectionPlan.Rejected(issue);
        var issues = new List<IntegrationIssue>();
        var key = Accommodation(source.Publication.Key);
        var id = ReadId(source.Publication, mappings, key, issues);
        var expected = Calendar(source, prices, availability, issues);
        var currency = prices ? Currency(source, issues) : null;
        var precision = currency is null ? null : ResolvePrecision(currency, profile, issues);
        var pricePeriods = new List<PricePeriod>();
        if (precision is int decimals)
        {
            var factor = decimals switch { 0 => 1m, 1 => 10m, 2 => 100m, 3 => 1000m, 4 => 10000m, 5 => 100000m, _ => 1000000m };
            foreach (var day in expected.Where(day => day.Price.HasValue))
            {
                var amount = day.Price!.Value;
                if (amount > long.MaxValue / factor || decimal.Truncate(amount * factor) != amount * factor)
                    issues.Add(new("unrepresentable_price", "price",
                        "El precio no se representa exactamente en unidades menores de OTA B.", day.Date));
                else
                    pricePeriods.Add(new(day.Date, day.Date.AddDays(1), (long)(amount * factor)));
            }
        }
        if (issues.Count > 0) return ProjectionPlan.Rejected(issues);

        var availabilityPeriods = expected.Where(day => day.Available.HasValue)
            .Select(day => new AvailabilityPeriod(day.Date, day.Date.AddDays(1), day.Available!.Value ? "OPEN" : "BLOCKED"))
            .ToArray();
        if (pricePeriods.Count == 0 && availabilityPeriods.Length == 0)
            return new([], [], [], [], expected);
        if (id is not Guid existing)
            return new([], [key], [], [], expected);

        var path = ListingPath(existing);
        var read = Get(path + "/calendar?from=" + Iso(source.Window.From) + "&until=" + Iso(source.Window.Until));
        var steps = new List<PreparedStep>();
        var checks = new List<RemoteCheck>();
        var preconditions = new List<RemoteCheck>();
        if (pricePeriods.Count > 0)
        {
            var write = RemoteRequest.WithBody("PUT", path + "/prices", new { Periods = pricePeriods });
            steps.Add(new("prices", write, CalendarDimensions: [CalendarDimension.Price]));
            var rows = pricePeriods.Select(period => new ExpectedRow(
                [ExpectedValue.From("date", period.From), ExpectedValue.From("amountMinor", period.AmountMinor),
                    ExpectedValue.From("priceSource", "OVERRIDE")])).ToArray();
            checks.Add(new(read, [ExpectedValue.From("data.listingId", existing), ExpectedValue.From("data.currencyCode", currency)],
                "data.days", rows, CalendarDimension.Price));
            preconditions.Add(CurrencyCheck(path, currency!));
        }
        if (availabilityPeriods.Length > 0)
        {
            var write = RemoteRequest.WithBody("PUT", path + "/availability", new { Periods = availabilityPeriods });
            steps.Add(new("availability", write, CalendarDimensions: [CalendarDimension.Availability]));
            var rows = availabilityPeriods.Select(period => new ExpectedRow(
                [ExpectedValue.From("date", period.From), ExpectedValue.From("stateCode", period.StateCode)])).ToArray();
            checks.Add(new(read, [ExpectedValue.From("data.listingId", existing)], "data.days", rows, CalendarDimension.Availability));
        }
        return new(steps, [], [], checks, expected, Preconditions: preconditions);
    }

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
        if (id is not Guid existing) return new([], [key], [], [], []);
        var path = ListingPath(existing);
        if (intent == PublicationIntent.Remove) return Remove(path);
        return SetStatus(path, "data.listing", "statusCode", intent == PublicationIntent.Close ? "HIDDEN" : "LIVE",
            intent == PublicationIntent.Close ? RemotePublicationState.Closed : RemotePublicationState.Published,
            observed, ExpectedValue.From("data.listing.id", existing), ListingFields);
    }

    private static RemoteCheck CurrencyCheck(string path, string currency) =>
        new(Get(path), [ExpectedValue.From("data.listing.currencyCode", currency)]);

    private static string ListingPath(Guid id) => $"/listings/{id:D}";
    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static int? ResolvePrecision(string currency, OtaBProfile profile, List<IntegrationIssue> issues)
    {
        if (profile.CurrencyDecimals.TryGetValue(currency, out var decimals) && decimals is >= 0 and <= 6)
            return decimals;
        issues.Add(new("unsupported_currency", "currency", "La moneda PMS requiere la precisión de su catálogo en OTA B."));
        return null;
    }

    private static Guid? ReadId(PmsPublication publication, IReadOnlyList<ExternalMapping> mappings,
        ExternalResourceKey key, List<IntegrationIssue> issues)
    {
        var raw = Mapping(publication, mappings, key, issues);
        if (raw is null) return null;
        if (Guid.TryParse(raw, out var id) && id != Guid.Empty) return id;
        issues.Add(new("invalid_external_id", key.Kind.ToString(), "OTA B requiere un UUID de anuncio."));
        return null;
    }

    private sealed record PricePeriod(DateOnly From, DateOnly Until, long AmountMinor);
    private sealed record AvailabilityPeriod(DateOnly From, DateOnly Until, string StateCode);
}
