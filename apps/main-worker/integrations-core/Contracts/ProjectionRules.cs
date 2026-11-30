using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IntegrationsCore.Source;

namespace IntegrationsCore.Contracts;

public sealed record ScenarioProfile(
    string CountryCode, string City, string Timezone, int MaxGuests, int MaxAdults, int MaxChildren,
    string? Region = null, int? MaxNights = null);

internal sealed record CommonLocation(
    string CountryCode, string? Region, string City, string? Neighbourhood,
    string? AddressLine, string? PostalCode, decimal? Latitude, decimal? Longitude);

internal static class ProjectionRules
{
    internal const string CalendarCurrencyCode = "ARS";

    internal static IntegrationIssue Missing(string field) =>
        new("required_data_missing", field, "Falta un dato requerido o su valor no es válido para el destino.");

    internal static IntegrationIssue? CheckPublication(PmsPublication publication, string channelCode)
    {
        if (!string.Equals(publication.ChannelCode, channelCode, StringComparison.Ordinal))
            return new("channel_mismatch", "channel", "La publicación pertenece a otro canal.");
        if (!publication.ChannelEnabled)
            return new("channel_disabled", "channel", "El canal está deshabilitado en el PMS.");
        return null;
    }

    internal static IntegrationIssue? CheckSource(PmsSnapshot source, string channelCode)
    {
        var issue = CheckPublication(source.Publication, channelCode);
        if (issue is not null)
            return issue;
        if (source.Content.PropertyId != source.Publication.Key.PropertyId)
            return new("property_mismatch", "property", "La propiedad fuente no coincide con la publicación.");
        return source.ReservableResources.Count == 1 ? null
            : new("unsupported_cardinality", "property_resources", "La muestra requiere exactamente un recurso activo y reservable.");
    }

    internal static IntegrationIssue? CheckCalendarSource(PmsSnapshot source, string channelCode)
    {
        if (CheckSource(source, channelCode) is { } issue)
            return issue;
        if (source.Publication.DesiredPublished != true)
            return new("publication_not_published", "publication", "La campaña requiere una publicación vigente en el PMS.");
        return string.IsNullOrWhiteSpace(source.Publication.ExternalPropertyId)
            ? new("missing_external_id", "publications.external_property_id", "Falta la referencia principal de la publicación en el PMS.")
            : null;
    }

    internal static List<IntegrationIssue> ValidateContent(PmsContent content, ScenarioProfile profile)
    {
        var issues = new List<IntegrationIssue>();
        if (!ValidText(content.Name, 200))
            issues.Add(Missing("name"));
        if (content.MinimumNights is not > 0)
            issues.Add(Missing("minimumNights"));
        if (profile.MaxNights is int maximum && (maximum < 1 || maximum < content.MinimumNights))
            issues.Add(Missing("maxNights"));
        if (profile.MaxGuests < 1 || profile.MaxAdults < 1 || profile.MaxAdults > profile.MaxGuests
            || profile.MaxChildren < 0 || profile.MaxChildren > profile.MaxGuests)
            issues.Add(Missing("guestCapacity"));
        if (!ValidText(profile.Timezone, 100) || !TimeZoneInfo.TryFindSystemTimeZoneById(profile.Timezone.Trim(), out _))
            issues.Add(Missing("timezone"));
        if (profile.CountryCode is not [>= 'A' and <= 'Z', >= 'A' and <= 'Z']
            || !ValidText(profile.City, 150) || profile.Region?.Length > 150)
            issues.Add(Missing("location"));
        if (content.Neighbourhood?.Length > 150 || content.Latitude.HasValue != content.Longitude.HasValue
            || content.Latitude is < -90 or > 90 || content.Longitude is < -180 or > 180)
            issues.Add(Missing("coordinates_or_neighbourhood"));
        return issues;
    }

    internal static bool ValidText(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max;

    internal static CommonLocation Location(PmsContent content, ScenarioProfile profile) =>
        new(profile.CountryCode, profile.Region, profile.City.Trim(), content.Neighbourhood, null, null,
            RoundCoordinate(content.Latitude), RoundCoordinate(content.Longitude));

    private static decimal? RoundCoordinate(decimal? value) =>
        value is decimal coordinate ? decimal.Round(coordinate, 6, MidpointRounding.ToEven) : null;

    internal static string? Currency(PmsSnapshot source, List<IntegrationIssue> issues)
    {
        var codes = source.Rates.Select(rate => rate.CurrencyCode).Distinct(StringComparer.Ordinal).ToArray();
        if (codes is [var code] && code is [>= 'A' and <= 'Z', >= 'A' and <= 'Z', >= 'A' and <= 'Z'])
            return code;
        issues.Add(new("currency_unresolved", "pms_rates.currency_code", "Se requiere una moneda PMS única para el intervalo."));
        return null;
    }

    internal static void ValidateNightlyRates(PmsSnapshot source, List<IntegrationIssue> issues)
    {
        for (var date = source.Window.From; date < source.Window.Until; date = date.AddDays(1))
            RateForNight(source.Rates, date, issues);
    }

    internal static ExpectedDay[] Calendar(
        PmsSnapshot source, bool prices, bool availability, List<IntegrationIssue> issues)
    {
        if (!prices && !availability)
        {
            issues.Add(new("empty_calendar_selection", "calendar", "Seleccioná precio, disponibilidad o ambos."));
            return [];
        }

        var observations = source.Observations.ToDictionary(day => day.Date, day => day.IsAvailable);
        var result = new ExpectedDay[source.Window.Days];
        for (var index = 0; index < result.Length; index++)
        {
            var date = source.Window.From.AddDays(index);
            var rate = RateForNight(source.Rates, date, issues);
            if (rate is not null)
            {
                if (rate.CurrencyCode != CalendarCurrencyCode)
                    issues.Add(new("unsupported_currency", "pms_rates.currency_code", "La campaña requiere tarifas en ARS.", date));
                if (rate.Amount > 9999999999.99m || decimal.Round(rate.Amount, 2) != rate.Amount)
                    issues.Add(new("unrepresentable_price", "pms_rates.nightly_amount",
                        "La tarifa debe caber en numeric(12,2), el límite de OTA A.", date));
            }

            var hasObservation = observations.TryGetValue(date, out var observed);
            if (!hasObservation)
                issues.Add(new("missing_availability", "calendar_days", "Falta la observación de disponibilidad para la fecha.", date));

            result[index] = new(date, prices ? rate?.Amount : null, prices ? rate?.CurrencyCode : null,
                availability && hasObservation ? observed : null);
        }
        return result;
    }

    private static PmsRate? RateForNight(IReadOnlyList<PmsRate> rates, DateOnly date, List<IntegrationIssue> issues)
    {
        var candidates = rates.Where(rate => rate.From <= date && rate.Until > date).Take(2).ToArray();
        if (candidates is [var only] && only.Amount > 0)
            return only;
        issues.Add(new(candidates.Length > 1 ? "overlapping_rates" : "missing_price",
            "pms_rates", "La fecha requiere exactamente una tarifa positiva aplicable.", date));
        return null;
    }

    internal static ExternalResourceKey Accommodation(PublicationKey key) =>
        new(key, ExternalResourceKind.Accommodation, key.PropertyId);

    // External codes are client-controlled correlation codes, never remote IDs.
    internal static string CorrelationCode(string prefix, ExternalResourceKey key)
    {
        var input = JsonSerializer.Serialize(new { key.Publication.PropertyId, key.SourceResourceKey });
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
        return $"pms-{prefix}-{hash[..48]}";
    }

    internal static string? Mapping(
        PmsPublication publication, IReadOnlyList<ExternalMapping> mappings, ExternalResourceKey key,
        List<IntegrationIssue> issues)
    {
        var matches = mappings.Where(mapping => mapping.Key == key).ToArray();
        var principal = key.Kind == ExternalResourceKind.Accommodation ? publication.ExternalPropertyId : null;
        var mapping = matches.FirstOrDefault()?.ExternalId;
        if (matches.Length > 1 || (principal is not null && mapping is not null && principal != mapping))
            issues.Add(new("mapping_conflict", key.Kind.ToString(), "Hay correspondencias incompatibles para el mismo recurso."));
        return mapping ?? principal;
    }

    internal static RemoteCheck ContentCheck(RemoteRequest request, string section, JsonElement payload,
        params string[] omitted)
    {
        var values = payload.EnumerateObject().Where(p => !omitted.Contains(p.Name))
            .Select(p => new ExpectedValue(section + "." + p.Name, p.Value)).ToArray();
        return new(request, values);
    }

    internal static RemoteRequest Get(string path) => new("GET", path);

    internal static ProjectionPlan Remove(string path) =>
        new([new("remove", new("DELETE", path))], [], [],
            [new(Get(path), [], Status: System.Net.HttpStatusCode.NotFound)], [], RemotePublicationState.Removed);

    internal static ProjectionPlan SetStatus(string path, string section, string statusField, string status,
        RemotePublicationState expected, JsonElement observed, ExpectedValue identity, string[] fields)
    {
        if (!WireValue.Matches(observed, [identity]) ||
            !WireValue.TryGet(observed, section, out var current) || current.ValueKind != JsonValueKind.Object ||
            fields.Any(field => !current.TryGetProperty(field, out _)))
            return ProjectionPlan.Rejected(new IntegrationIssue("remote_state_required", section,
                "Se requiere el detalle remoto actual del recurso para preservar sus demás campos."));

        var body = fields.ToDictionary(field => field, field => current.GetProperty(field));
        body[statusField] = JsonSerializer.SerializeToElement(status);
        return new([new("set-status", RemoteRequest.WithBody("PUT", path, body))], [], [],
            [new(Get(path), [identity, ExpectedValue.From(section + "." + statusField, status)])], [], expected);
    }
}
