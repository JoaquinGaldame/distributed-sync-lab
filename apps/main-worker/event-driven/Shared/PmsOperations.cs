using System.Net;
using System.Text.Json;
using IntegrationsCore.Contracts;

namespace Events;

internal sealed record Operation(Guid OperationId, long Sequence, PublicationIntent OperationKind, string Status)
{
    // La API del PMS denomina "operation" al tipo de operación.
    public static Operation? Read(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty("operationId", out var id) || id.ValueKind != JsonValueKind.String ||
            !id.TryGetGuid(out var operationId) || operationId == Guid.Empty ||
            !value.TryGetProperty("sequence", out var seq) || seq.ValueKind != JsonValueKind.Number ||
            !seq.TryGetInt64(out var sequence) || sequence < 1 ||
            !value.TryGetProperty("operation", out var operation) || operation.ValueKind != JsonValueKind.String ||
            !Enum.TryParse<PublicationIntent>(operation.GetString(), out var intent) || !Enum.IsDefined(intent) ||
            !value.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String ||
            status.GetString() is not { } statusName)
            return null;
        return new(operationId, sequence, intent, statusName);
    }
}

internal sealed class PmsUnavailableException(string message) : Exception(message) { }
internal sealed class SupersededException(Guid? operationId) : Exception
{
    public Guid? OperationId { get; } = operationId;
}

internal sealed class PmsOperations(JsonHttp http)
{
    public async Task<Operation?> LatestAsync(PublicationKey key, CancellationToken token)
    {
        var reply = await http.SendAsync(new("GET", Path(key)), token);
        if (reply.Status == HttpStatusCode.OK && reply.Body is { ValueKind: JsonValueKind.Array } body)
        {
            if (body.GetArrayLength() == 0)
                return null;
            if (Operation.Read(body[body.GetArrayLength() - 1]) is { } current)
                return current;
        }
        throw new PmsUnavailableException($"No se pudo leer la operación vigente del PMS ({(int?)reply.Status} {reply.Error}).");
    }

    public async Task RequestFirstAsync(PublicationKey key, Action<Evidence> write, CancellationToken token)
    {
        write(new("pms-request", "attempted"));
        var reply = await http.SendAsync(JsonHttp.Request("POST", Path(key),
            new { Operation = "Publish", IfUnrequested = true }), token, readBody: false);
        write(new("pms-request", reply.WriteOutcome, HttpStatus: (int?)reply.Status, Detail: reply.Error));
    }

    public async Task<bool> CompleteAsync(PublicationKey key, Guid id, RemotePublicationState state, string? externalId,
        Action<Evidence> write, CancellationToken token)
    {
        write(new("pms-result", "attempted"));
        var reply = await http.SendAsync(JsonHttp.Request("PUT", $"{Path(key)}/{id:D}/result",
            new { Status = "Succeeded", ObservedState = state.ToString(), ExternalPropertyId = externalId }), token);
        var verified = reply.Status == HttpStatusCode.OK &&
            reply.Body is { ValueKind: JsonValueKind.Object } body &&
            body.TryGetProperty("isCurrentOperation", out var current) && current.ValueKind == JsonValueKind.True;
        write(new("pms-result", verified ? "verified" : "pending", HttpStatus: (int?)reply.Status, Detail: reply.Error));
        return verified;
    }

    private static string Path(PublicationKey key) =>
        $"/properties/{Uri.EscapeDataString(key.PropertyId)}/publications/{key.ChannelId}/operations";
}
