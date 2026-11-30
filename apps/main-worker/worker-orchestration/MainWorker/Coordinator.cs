using System.Net;
using System.Text.Json;
using IntegrationsCore.Contracts;
using IntegrationsCore.Source;
using Npgsql;

namespace Orchestration;

internal sealed record DestinationStatus(string Destination, string Outcome)
{
    public bool Verified => Outcome is "verified" or "inactive" or "channel_disabled";
}

internal sealed record PropertyResult(Guid RequestId, string PropertyId, DestinationStatus[] Destinations)
{
    public bool Verified => Destinations.All(destination => destination.Verified);
}

internal sealed class Coordinator(Settings settings, DateWindow window, PmsReader pms, Journal journal,
    JsonHttp pmsHttp, JsonHttp otaA, JsonHttp otaB)
{
    private readonly SemaphoreSlim gate = new(1);

    public async Task<PropertyResult[]> SyncAsync(Activation? activation, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            KeyValuePair<string, Guid>[] work;
            if (activation is not null)
            {
                var selected = activation.PropertyIds.ToHashSet(StringComparer.Ordinal);
                foreach (var (oldProperty, oldRequest) in journal.Pending())
                    if (oldRequest != activation.RequestId && selected.Contains(oldProperty))
                        journal.Write(oldRequest, oldProperty, null, null,
                            new("activation", "superseded", Detail: activation.RequestId));
                journal.Start(activation);
                work = activation.PropertyIds.Select(property => KeyValuePair.Create(property, activation.RequestId)).ToArray();
            }
            else
                work = journal.Pending();

            var results = new List<PropertyResult>(work.Length);
            foreach (var (property, cycle) in work)
            {
                token.ThrowIfCancellationRequested();
                var result = await SyncPropertyAsync(cycle, property, token);
                if (result.Verified)
                    journal.Complete(cycle, property);
                results.Add(result);
            }
            return [.. results];
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<PropertyResult> SyncPropertyAsync(Guid cycle, string property, CancellationToken token)
    {
        PmsReadResult<PmsCalendarSources> source;
        try
        {
            source = await pms.ReadCalendarAsync(property, settings.OtaAChannelId, settings.OtaBChannelId, window, token);
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            journal.Write(cycle, property, null, null, new("source", "pms_read_failed", Detail: error.Message));
            return new(cycle, property, [new("ota-a", "pending"), new("ota-b", "pending")]);
        }
        if (source.Value is not { } snapshots)
        {
            journal.Write(cycle, property, null, null, new("source", "projection_rejected", Detail: source.Issue));
            return new(cycle, property, [new("ota-a", "pending"), new("ota-b", "pending")]);
        }

        var a = await SyncDestinationAsync(cycle, snapshots.OtaA, otaA, token);
        var b = await SyncDestinationAsync(cycle, snapshots.OtaB, otaB, token);
        return new(cycle, property, [a, b]);
    }

    private async Task<DestinationStatus> SyncDestinationAsync(Guid cycle, PmsSnapshot source, JsonHttp service,
        CancellationToken token)
    {
        var publication = source.Publication;
        var key = publication.Key;
        var channel = publication.ChannelCode;
        var operations = $"/properties/{Uri.EscapeDataString(key.PropertyId)}/publications/{key.ChannelId}/operations";
        var progress = journal.Read(key);
        PmsPublicationCommand? command = null;
        try
        {
            if (!publication.ChannelEnabled)
                return Finish("channel_disabled");

            command = await pms.ReadLatestPublicationCommandAsync(key, token);
            if (command is null && publication.ExternalPropertyId is null && publication.DesiredPublished != false)
            {
                Record(new("pms-request", "attempted"));
                var reply = await pmsHttp.SendAsync(JsonHttp.Request("POST", operations,
                    new { Operation = "Publish", IfUnrequested = true }), token, readBody: false);
                Record(new("pms-request", reply.WriteOutcome, HttpStatus: (int?)reply.Status, Detail: reply.Error));
                command = await pms.ReadLatestPublicationCommandAsync(key, token);
                if (command is null)
                    return Finish("pending");
            }

            if (command is { Status: not ("Requested" or "Succeeded") })
                return Finish("pms_terminal_result");

            // Las referencias y la intención de publicación pueden cambiar después de la lectura conjunta.
            var current = await pms.ReadPublicationAsync(key, token);
            if (current.Value is not { } latestPublication)
                return Finish("pending");
            publication = latestPublication;
            if (!publication.ChannelEnabled)
                return Finish("channel_disabled");

            var publishing = command is { Intent: PublicationIntent.Publish, Status: "Requested" };
            if (publishing && progress.RetiredBy is not null)
            {
                if (!await CallAsync(Phase.Identity, useSourceId: false) ||
                    !await CallAsync(Phase.Lifecycle, PublicationIntent.Remove, useSourceId: false))
                    return Finish("pending");
                Save(new(key, []));
            }

            var removing = command is { Intent: PublicationIntent.Remove };
            var useSourceId = command is not { Intent: PublicationIntent.Remove, Status: "Succeeded" };
            if (publishing && channel == "ota-b" && progress.CreateKey is null)
                Save(progress with { CreateKey = command!.OperationId });
            if (!await CallAsync(Phase.Identity, canCreate: publishing, useSourceId: useSourceId))
                return Finish("pending");

            if (removing)
            {
                if (!await CallAsync(Phase.Lifecycle, PublicationIntent.Remove, useSourceId: false))
                    return Finish("pending");
                if (progress.RetiredBy != command!.OperationId)
                    Save(progress with { RetiredBy = command.OperationId });
                return Finish(await CompleteAsync(command, RemotePublicationState.Removed)
                    ? "verified" : "pending");
            }

            if (command is null && progress.Root is null)
                return Finish(await IsCurrentAsync() ? "inactive" : "pending");

            if (command is { Intent: PublicationIntent.Open or PublicationIntent.Close })
            {
                var state = command.Intent == PublicationIntent.Open ? RemotePublicationState.Published : RemotePublicationState.Closed;
                if (!await CallAsync(Phase.Lifecycle, command.Intent, useSourceId: false) ||
                    !await CompleteAsync(command, state))
                    return Finish("pending");
            }

            var contentVerified = await CallAsync(Phase.Content, command?.Intent, publishing, useSourceId: false);
            if (publishing && (!contentVerified || progress.Root is null ||
                !await CompleteAsync(command!, RemotePublicationState.Published)))
                return Finish("pending");
            // El calendario puede continuar si el contenido quedó pendiente y la identidad ya existe.
            var calendarVerified = progress.Root is not null && await CallAsync(Phase.Calendar, useSourceId: false);
            return Finish(contentVerified && calendarVerified && await IsCurrentAsync() ? "verified" : "pending");
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            Record(new("source", "pms_read_failed", Detail: error.Message));
            return Finish("pending");
        }

        async Task<bool> IsCurrentAsync()
        {
            var latest = await pms.ReadLatestPublicationCommandAsync(key, token);
            if (latest?.OperationId == command?.OperationId && latest?.Status is not ("Failed" or "OutcomeUnknown"))
                return true;
            Record(new("coordination", "superseded", Detail: latest?.OperationId));
            return false;
        }

        async Task<bool> CallAsync(Phase phase, PublicationIntent? intent = null, bool canCreate = false, bool useSourceId = true)
        {
            if (!await IsCurrentAsync())
                return false;
            var phaseName = phase.ToString().ToLowerInvariant();
            var snapshot = source with
            {
                Publication = publication with { ExternalPropertyId = useSourceId ? publication.ExternalPropertyId : progress.Root }
            };
            var request = new DestinationRequest(phase, snapshot, progress.Mappings, intent, canCreate, progress.CreateKey, progress.RootCode);
            Record(new("service", "attempted", phaseName));
            Reply reply;
            try
            {
                reply = await service.SendAsync(JsonHttp.Request("POST", "/reconcile", request), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                Unknown(new(null, Error: "request_cancelled"));
                throw;
            }
            DestinationResult? result = null;
            if (reply.Status == HttpStatusCode.OK && reply.Body is { ValueKind: JsonValueKind.Object } body)
            {
                try
                {
                    result = body.Deserialize<DestinationResult>(JsonHttp.Json);
                }
                catch (JsonException error)
                {
                    reply = reply with { Error = error.Message };
                }
            }
            if (result?.Evidence is null || result.Mappings is null)
            {
                Unknown(reply);
                return false;
            }
            if (result.RootCode != progress.RootCode || !result.Mappings.SequenceEqual(progress.Mappings))
                Save(progress with { Mappings = result.Mappings, RootCode = result.RootCode });
            foreach (var entry in result.Evidence)
                Record(entry);
            return result.Verified && await IsCurrentAsync();

            void Unknown(Reply unavailable)
            {
                Record(new("service", "unknown", phaseName, HttpStatus: (int?)unavailable.Status, Detail: unavailable.Error));
                if (phase == Phase.Calendar)
                    foreach (var dimension in Enum.GetValues<CalendarDimension>())
                        Record(new("result", "unknown", Dimension: dimension));
            }
        }

        async Task<bool> CompleteAsync(PmsPublicationCommand operation, RemotePublicationState state)
        {
            if (!await IsCurrentAsync())
                return false;
            if (operation.Status == "Succeeded")
                return true;
            Record(new("pms-result", "attempted"));
            var reply = await pmsHttp.SendAsync(JsonHttp.Request("PUT", $"{operations}/{operation.OperationId:D}/result",
                new { Status = "Succeeded", ObservedState = state.ToString(), ExternalPropertyId = progress.Root }), token);
            var verified = reply.Status == HttpStatusCode.OK &&
                reply.Body is { ValueKind: JsonValueKind.Object } body &&
                body.TryGetProperty("isCurrentOperation", out var value) && value.ValueKind == JsonValueKind.True;
            Record(new("pms-result", verified ? "verified" : "pending", HttpStatus: (int?)reply.Status, Detail: reply.Error));
            return verified;
        }

        DestinationStatus Finish(string outcome)
        {
            Record(new("destination-result", outcome));
            return new(channel, outcome);
        }

        void Record(Evidence entry) => journal.Write(cycle, key.PropertyId, channel, command?.OperationId, entry);

        void Save(Progress update)
        {
            journal.Save(cycle, update);
            progress = update;
        }
    }
}
