using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using AcademicPms.Application.Experiments;

namespace AcademicPms.Infrastructure.Experiments;

// Derived reading aids only. Never substitutes for Runner metrics or raw evidence.
internal static class ObservationProjection
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly byte[] ContextKey = RandomNumberGenerator.GetBytes(32);
    private static readonly string[] ComparedFields = ["lifecycle", "content", "price", "availability", "duplicates", "issue", "matchesAll"];
    internal sealed record Previous(long Line, int? Phase, string? AtUtc, string State, string[] Fingerprints);
    internal sealed record Delta(string Kind, long? PreviousLine, string? PreviousState, string[] Fields);
    internal sealed record Context(string Run, string Revision, string PropertyId, long AfterLine,
        Dictionary<string, Previous> Previous);

    internal static JsonElement? Get(JsonElement row, string key) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) ? value : null;
    internal static string? Text(JsonElement row, string key) => Get(row, key) is { ValueKind: JsonValueKind.String } v ? v.GetString() :
        key == "propertyId" && Get(row, key) is { ValueKind: JsonValueKind.Number } n ? n.GetRawText() : null;
    internal static bool IsObservation(JsonElement row) => Get(row, "targets") is { ValueKind: JsonValueKind.Array } && Get(row, "phase") is { ValueKind: JsonValueKind.Number };
    internal static string State(JsonElement target) => Get(target, "issue") is { ValueKind: not JsonValueKind.Null } ? "reading-error" :
        Get(target, "matchesAll")?.ValueKind == JsonValueKind.True ? "matching" :
        Get(target, "matchesAll")?.ValueKind == JsonValueKind.False ? "different" : "unknown";
    internal static bool Matches(JsonElement target, ObservationQuery q) =>
        (q.PropertyId is null || Text(target, "propertyId") == q.PropertyId) &&
        (q.Destination is null || Text(target, "destination") == q.Destination) &&
        (q.State == "all" || State(target) == q.State);
    internal static object Counts(JsonElement[] targets) => new {
        properties = targets.Select(t => Text(t, "propertyId")).Where(id => id is not null).Distinct().Count(),
        pairs = targets.Length, matching = targets.Count(t => State(t) == "matching"),
        different = targets.Count(t => State(t) == "different"), readingErrors = targets.Count(t => State(t) == "reading-error"),
        unknown = targets.Count(t => State(t) == "unknown")
    };
    internal static Dictionary<string, object?> Globals(JsonElement row) => row.EnumerateObject()
        .Where(p => p.Name != "targets").ToDictionary(p => p.Name, p => (object?)p.Value.Clone());

    private static string Fingerprint(JsonElement? value)
    {
        var canonical = value is null ? "missing" : value.Value.ValueKind == JsonValueKind.String ? "string:" + value.Value.GetString() :
            value.Value.ValueKind == JsonValueKind.Number && value.Value.TryGetDecimal(out var n) ? "number:" + n.ToString("G29", CultureInfo.InvariantCulture) : value.Value.GetRawText();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
    internal static Previous Snapshot(long line, JsonElement row, JsonElement target)
    {
        var at = Text(target, "atUtc");
        return new(line, row.GetProperty("phase").TryGetInt32(out var phase) ? phase : null,
            at is { Length: <= 64 } ? at : null, State(target), ComparedFields.Select(f => Fingerprint(Get(target, f))).ToArray());
    }
    private static bool Instant(string? text, out DateTimeOffset value)
    {
        value = default;
        return text is not null && Regex.IsMatch(text, @"^\d{4}-\d{2}-\d{2}T.*(?:Z|[+-]\d{2}:\d{2})$") &&
            DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }

    internal static Delta Change(JsonElement row, JsonElement target, Previous? prior)
    {
        var phase = row.GetProperty("phase");
        var at = Text(target, "atUtc");
        var phaseKnown = phase.TryGetInt32(out var currentPhase) && prior?.Phase is not null;
        var samePhase = phaseKnown && prior!.Phase == currentPhase;
        var chronological = prior is not null && Instant(prior.AtUtc, out var before) && Instant(at, out var now) && now >= before;
        var changed = samePhase && chronological ? ComparedFields.Where((field, index) =>
            prior!.Fingerprints[index] != Fingerprint(Get(target, field))).ToArray() : [];
        return new(prior is null ? "baseline" : !phaseKnown ? "uncertain" : !samePhase ? "phase-start" : !chronological ? "uncertain" : changed.Length > 0 ? "changed" : "unchanged",
            prior?.Line, prior?.State, changed);
    }

    internal static string Encode(Context context)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(context, Json);
        return Convert.ToBase64String(payload) + "." + Convert.ToBase64String(HMACSHA256.HashData(ContextKey, payload));
    }
    internal static Context Decode(string token, string run, string revision, string property, long afterLine)
    {
        try
        {
            if (token.Length > 65536) throw new FormatException();
            var parts = token.Split('.');
            if (parts.Length != 2) throw new FormatException();
            var payload = Convert.FromBase64String(parts[0]);
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(parts[1]), HMACSHA256.HashData(ContextKey, payload))) throw new FormatException();
            var value = JsonSerializer.Deserialize<Context>(payload, Json) ?? throw new FormatException();
            if (value.Run != run || value.Revision != revision || value.PropertyId != property || value.AfterLine != afterLine) throw new FormatException();
            return value;
        }
        catch (Exception e) when (e is FormatException or JsonException)
        { throw new ExperimentResultsException(409, "experiment_observation_context_changed", "El contexto de evolución ya no está disponible. Recargá desde el inicio."); }
    }
}
