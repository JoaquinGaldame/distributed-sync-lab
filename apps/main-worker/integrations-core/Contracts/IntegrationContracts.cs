using System.Net;
using System.Text.Json;

namespace IntegrationsCore.Contracts;

public enum PublicationIntent { Publish, Close, Open, Remove }
public enum ContentIntent { Publish, Update }
public enum RemovalMode { PhysicalDelete, SoftDelete }
public enum RemotePublicationState { Published, Closed, Removed }
public enum CalendarDimension { Price, Availability }
public enum ExternalResourceKind { Accommodation, ReservableResource, PricingConfiguration }

public sealed record ChannelCapabilities(
    bool SupportsClose, bool SupportsReopen, RemovalMode Removal,
    bool CombinesCalendarDimensions, IReadOnlyList<ExternalResourceKind> GeneratedIds);

public sealed record PublicationKey(string PropertyId, long ChannelId);

public sealed record ExternalResourceKey(
    PublicationKey Publication, ExternalResourceKind Kind, string SourceResourceKey);

public sealed record ExternalMapping(ExternalResourceKey Key, string ExternalId);

public sealed record IntegrationIssue(string Code, string Field, string Message, DateOnly? Date = null);

public sealed record DateWindow
{
    public DateWindow(DateOnly from, DateOnly until)
    {
        if (until.DayNumber - from.DayNumber is < 1 or > 730)
            throw new ArgumentOutOfRangeException(nameof(until), "El intervalo debe abarcar entre 1 y 730 noches.");
        From = from;
        Until = until;
    }

    public DateOnly From { get; }
    public DateOnly Until { get; }
    public int Days => Until.DayNumber - From.DayNumber;
}

public sealed record RemoteRequest(string Method, string Path, JsonElement? Body = null)
{
    internal static RemoteRequest WithBody<T>(string method, string path, T body) =>
        new(method, path, JsonSerializer.SerializeToElement(body, WireJson.Options));
}

internal static class WireJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

public sealed record GeneratedIdentity(ExternalResourceKey Key, bool Numeric)
{
    // Both simulators return the new identifier in data.id.
    public ExternalMapping? Read(JsonElement response)
    {
        if (!WireValue.TryGet(response, "data.id", out var id))
            return null;
        if (Numeric)
            return id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var value) && value > 0
                ? new(Key, value.ToString(System.Globalization.CultureInfo.InvariantCulture))
                : null;
        return id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var guid) && guid != Guid.Empty
            ? new(Key, guid.ToString("D"))
            : null;
    }
}

public sealed record PreparedStep(
    string Key, RemoteRequest Request, GeneratedIdentity? GeneratedId = null,
    IReadOnlyList<CalendarDimension>? CalendarDimensions = null);

public sealed record ProjectionPlan(
    IReadOnlyList<PreparedStep> ReadySteps,
    IReadOnlyList<ExternalResourceKey> PendingIdentities,
    IReadOnlyList<IntegrationIssue> Issues,
    IReadOnlyList<RemoteCheck> Checks,
    IReadOnlyList<ExpectedDay> ExpectedDays,
    RemotePublicationState? ExpectedPublicationState = null,
    IReadOnlyList<RemoteCheck>? Preconditions = null)
{
    public bool IsValid => Issues.Count == 0;

    internal static ProjectionPlan Rejected(IntegrationIssue issue) => Rejected([issue]);
    internal static ProjectionPlan Rejected(IReadOnlyList<IntegrationIssue> issues) =>
        new([], [], issues, [], []);
}

public sealed record ExpectedDay(DateOnly Date, decimal? Price, string? CurrencyCode, bool? Available);

public sealed record ExpectedValue(string Path, JsonElement Value)
{
    internal static ExpectedValue From<T>(string path, T value) =>
        new(path, JsonSerializer.SerializeToElement(value, WireJson.Options));
}

public sealed record ExpectedRow(IReadOnlyList<ExpectedValue> Values);

public sealed record RemoteCheck(
    RemoteRequest Request, IReadOnlyList<ExpectedValue> Values,
    string? RowsPath = null, IReadOnlyList<ExpectedRow>? Rows = null,
    CalendarDimension? Dimension = null, HttpStatusCode Status = HttpStatusCode.OK)
{
    public bool Matches(HttpStatusCode status, JsonElement body)
    {
        if (status != Status || !WireValue.Matches(body, Values))
            return false;
        if (RowsPath is null || Rows is null)
            return true;
        if (!WireValue.TryGet(body, RowsPath, out var array) || array.ValueKind != JsonValueKind.Array)
            return false;

        return Rows.All(row => array.EnumerateArray().Any(item => WireValue.Matches(item, row.Values)));
    }
}

internal static class WireValue
{
    internal static bool Matches(JsonElement root, IReadOnlyList<ExpectedValue> expected) =>
        expected.All(value => TryGet(root, value.Path, out var actual) && JsonElement.DeepEquals(actual, value.Value));

    internal static bool TryGet(JsonElement root, string path, out JsonElement value)
    {
        value = root;
        foreach (var part in path.Split('.'))
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(part, out var next))
                return false;
            value = next;
        }
        return true;
    }
}
