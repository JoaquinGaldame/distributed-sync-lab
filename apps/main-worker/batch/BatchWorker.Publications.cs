using System.Net;
using System.Text.Json;
using IntegrationsCore.Contracts;
using IntegrationsCore.Source;
using Npgsql;

namespace Batch;

internal sealed partial class BatchWorker
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private async Task<bool> SyncPublicationAsync(Guid cycle, PmsSnapshot source, string destination, Uri endpoint,
        CancellationToken token)
    {
        var publication = source.Publication;
        var key = publication.Key;
        var operations = $"/properties/{Uri.EscapeDataString(key.PropertyId)}/publications/{key.ChannelId}/operations";
        var isA = destination == OtaA;
        PmsPublicationCommand? command = null;
        try
        {
            if (!publication.ChannelEnabled)
                return Record("publication", "channel_disabled");

            command = await pms.ReadLatestPublicationCommandAsync(key, token);
            if (command is null && publication.ExternalPropertyId is null && publication.DesiredPublished != false)
            {
                var requested = await SendAsync(settings.PmsEndpoint, JsonRequest("POST", operations,
                    new { Operation = "Publish", IfUnrequested = true }), false, token);
                Record("pms-request", WriteOutcome(requested.Status), http: (int?)requested.Status);
                command = await pms.ReadLatestPublicationCommandAsync(key, token);
                if (command is null)
                    return false;
            }

            if (command is { Status: not ("Requested" or "Succeeded") })
                return Record("publication", "pms_terminal_result", command);

            var progress = journal.Read(key);
            if (progress.RetiredBy is not null && command is { Intent: PublicationIntent.Publish, Status: "Requested" })
            {
                // Antes de una nueva generación, volver a comprobar el retiro de la anterior.
                var previous = await ResolvePrincipalAsync(progress, null);
                if (!previous.Observed || (previous.Id is not null &&
                    !await ApplyLifecycleAsync(PublicationIntent.Remove, SetPrincipal(previous.Id), [], command)))
                    return false;
                progress = new(key, []);
                journal.Save(cycle, progress);
            }

            var succeededRemove = command is { Intent: PublicationIntent.Remove, Status: "Succeeded" };
            var principal = await ResolvePrincipalAsync(progress, succeededRemove ? null : publication.ExternalPropertyId);
            if (!principal.Observed)
                return Record("publication", "identity_unknown");
            var root = principal.Id;
            source = source with { Publication = SetPrincipal(root) };

            if (command is { Intent: PublicationIntent.Remove })
            {
                if (root is not null && progress.Root is null)
                    journal.Save(cycle, progress = progress.With(new(
                        new(key, ExternalResourceKind.Accommodation, key.PropertyId), root)));
                if (root is not null &&
                    !await ApplyLifecycleAsync(PublicationIntent.Remove, source.Publication, progress.Mappings, command))
                    return false;
                if (progress.RetiredBy != command.OperationId)
                    journal.Save(cycle, progress with { RetiredBy = command.OperationId });
                return await CompleteAsync(command, RemotePublicationState.Removed, root);
            }

            if (command is null && root is null)
                return Record("publication", "inactive", success: true);

            if (command is { Intent: PublicationIntent.Open or PublicationIntent.Close })
            {
                if (root is null)
                    return Record("publication", "missing_external_id", command);
                if (!await ApplyLifecycleAsync(command.Intent, source.Publication, progress.Mappings, command))
                    return false;
                var state = command.Intent == PublicationIntent.Open ? RemotePublicationState.Published : RemotePublicationState.Closed;
                if (!await CompleteAsync(command, state, root))
                    return false;
            }

            var content = await SyncContentAsync(cycle, source, destination, endpoint, command, progress, token);
            var needsPublication = command is { Intent: PublicationIntent.Publish, Status: "Requested" };
            if (content is null && (needsPublication || root is null))
                return false;
            root = content?.Root ?? root;
            source = source with { Publication = SetPrincipal(root) };
            if (needsPublication && !await CompleteAsync(command!, RemotePublicationState.Published, root))
                return false;

            if (!await IsCurrentAsync(key, command, token))
                return Record("publication", "superseded");
            var mappings = (content ?? journal.Read(key)).Mappings;
            var plan = isA ? otaA.PrepareCalendar(source, settings.OtaAProfile, mappings)
                : otaB.PrepareCalendar(source, settings.OtaBProfile, mappings);
            var calendar = await SyncAsync(cycle, key.PropertyId, destination, endpoint, plan, key, command, token);
            return content is not null && calendar == Dimensions.Length;
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            return Record("publication", "pms_read_failed", error.Message);
        }

        PmsPublication SetPrincipal(string? id) => publication with { ExternalPropertyId = id };

        async Task<(bool Observed, string? Id)> ResolvePrincipalAsync(PublicationProgress progress, string? pmsId)
        {
            if (pmsId is not null && progress.Root is { } known && known != pmsId)
            {
                var old = await ReadDetailAsync(endpoint, isA, pmsId, token);
                return old.Status == HttpStatusCode.NotFound ? (true, known) : (false, null);
            }
            if ((pmsId ?? progress.Root) is { } root)
                return (true, root);
            if (isA && progress.RootCode is { } code)
                return await FindOtaAAsync(endpoint, "/properties", code, token);
            if (!isA && progress.CreateKey is Guid uuid)
            {
                var reply = await ReadDetailAsync(endpoint, false, uuid.ToString("D"), token);
                return (reply.Status is HttpStatusCode.OK or HttpStatusCode.NotFound, reply.Status == HttpStatusCode.OK ? uuid.ToString("D") : null);
            }
            return (true, null);
        }

        async Task<bool> ApplyLifecycleAsync(PublicationIntent intent, PmsPublication current, ExternalMapping[] mappings,
            PmsPublicationCommand? expected)
        {
            var observed = await ReadDetailAsync(endpoint, isA, current.ExternalPropertyId!, token);
            if (intent == PublicationIntent.Remove && observed.Status == HttpStatusCode.NotFound)
                return Record("lifecycle", "verified", intent, success: true);
            if (observed.Status != HttpStatusCode.OK || observed.Body.ValueKind != JsonValueKind.Object)
                return Record("lifecycle", "unknown", intent, (int?)observed.Status);

            var plan = isA ? otaA.PrepareLifecycle(current, mappings, intent, observed.Body)
                : otaB.PrepareLifecycle(current, mappings, intent, observed.Body);
            if (!plan.IsValid || plan.PendingIdentities.Count > 0)
                return Record("lifecycle", "projection_rejected", new { plan.Issues, plan.PendingIdentities });
            if (plan.Checks.All(check => check.Matches(HttpStatusCode.OK, observed.Body)))
                return Record("lifecycle", "verified", intent, success: true);
            if (!await IsCurrentAsync(key, expected, token))
                return Record("lifecycle", "superseded", intent);
            foreach (var step in plan.ReadySteps)
            {
                Record("lifecycle-write", "attempted", step.Key);
                var reply = await SendAsync(endpoint, step.Request, false, token);
                Record("lifecycle-write", WriteOutcome(reply.Status), step.Key, (int?)reply.Status);
            }
            var verified = await VerifyAsync(endpoint, plan.Checks, token);
            return Record("lifecycle", verified ? "verified" : "pending", intent, success: verified);
        }

        async Task<bool> CompleteAsync(PmsPublicationCommand operation, RemotePublicationState state, string? id)
        {
            if (!await IsCurrentAsync(key, operation, token))
                return Record("pms-result", "superseded", operation.OperationId);
            if (operation.Status == "Succeeded")
                return true;
            var result = await SendAsync(settings.PmsEndpoint, JsonRequest("PUT",
                $"{operations}/{operation.OperationId:D}/result", new
                {
                    Status = "Succeeded", ObservedState = state.ToString(), ExternalPropertyId = id
                }), true, token);
            var current = result.Status == HttpStatusCode.OK && result.Body.ValueKind == JsonValueKind.Object &&
                result.Body.TryGetProperty("isCurrentOperation", out var value) && value.ValueKind == JsonValueKind.True;
            return Record("pms-result", current ? "verified" : "pending", operation.OperationId, (int?)result.Status, current);
        }

        bool Record(string phase, string outcome, object? detail = null, int? http = null, bool success = false)
        {
            journal.Write(cycle, key.PropertyId, destination, null, phase, outcome, httpStatus: http, detail: detail,
                operationId: command?.OperationId);
            return success;
        }
    }

    private async Task<PublicationProgress?> SyncContentAsync(Guid cycle, PmsSnapshot source, string destination, Uri endpoint,
        PmsPublicationCommand? command, PublicationProgress progress, CancellationToken token)
    {
        var key = source.Publication.Key;
        var isA = destination == OtaA;
        var finished = new HashSet<string>(StringComparer.Ordinal);
        var intent = command?.Intent == PublicationIntent.Publish ? ContentIntent.Publish : ContentIntent.Update;
        var canCreate = command is { Intent: PublicationIntent.Publish, Status: "Requested" };
        var root = source.Publication.ExternalPropertyId;
        string? observedStatus = null;
        if (root is not null)
        {
            var detail = await ReadDetailAsync(endpoint, isA, root, token);
            if (detail.Status == HttpStatusCode.NotFound && canCreate)
            {
                progress = progress with { Mappings = [] };
                journal.Save(cycle, progress);
                source = source with { Publication = source.Publication with { ExternalPropertyId = null } };
            }
            else if (!TrySectionStatus(detail, isA, out observedStatus))
                return Stop("remote_state_required");
            else
            {
                var principal = new ExternalMapping(new(key, ExternalResourceKind.Accommodation, key.PropertyId), root);
                if (progress.Root is null)
                    journal.Save(cycle, progress = progress.With(principal));
            }
        }
        else if (!canCreate)
            return Stop("missing_external_id");

        while (true)
        {
            var plan = isA
                ? otaA.PrepareContent(source, settings.Scenario, settings.OtaAProfile, progress.Mappings, intent, observedStatus)
                : otaB.PrepareContent(source, settings.Scenario, settings.OtaBProfile, progress.Mappings, intent, observedStatus);
            if (!plan.IsValid)
                return Stop("projection_rejected", plan.Issues);
            if (plan.PendingIdentities.Count == 0 && await VerifyAsync(endpoint, plan.Checks, token))
                return Verified();
            if (!await VerifyAsync(endpoint, plan.Preconditions ?? [], token))
                return Stop("precondition_failed");

            var generated = false;
            foreach (var step in plan.ReadySteps.Where(step => !finished.Contains(step.Key)))
            {
                if (!await IsCurrentAsync(key, command, token))
                    return Stop("superseded");
                Guid? idempotencyKey = null;
                if (step.GeneratedId?.Key.Kind == ExternalResourceKind.Accommodation)
                {
                    if (isA && progress.RootCode is null && step.Request.Body is { } body)
                        journal.Save(cycle, progress = progress with { RootCode = body.GetProperty("externalCode").GetString() });
                    if (!isA)
                    {
                        if (progress.CreateKey is null)
                            journal.Save(cycle, progress = progress with { CreateKey = command!.OperationId });
                        idempotencyKey = progress.CreateKey;
                    }
                }
                journal.Write(cycle, key.PropertyId, destination, null, "content-write", "attempted", step.Key,
                    operationId: command?.OperationId);
                var response = await SendAsync(endpoint, step.Request, step.GeneratedId is not null, token, idempotencyKey);
                var outcome = WriteOutcome(response.Status);
                journal.Write(cycle, key.PropertyId, destination, null, "content-write", outcome, step.Key,
                    (int?)response.Status, response.Error, command?.OperationId);
                if (step.GeneratedId is not { } generator)
                {
                    if (outcome == "acknowledged")
                        finished.Add(step.Key);
                    continue;
                }

                var received = outcome == "acknowledged" ? generator.Read(response.Body) : null;
                if (received is not null && idempotencyKey is Guid requestKey && received.ExternalId != requestKey.ToString("D"))
                    return Stop("idempotency_key_not_honored");
                var mapping = received;
                if (mapping is null && isA && (outcome != "rejected" || response.Status == HttpStatusCode.Conflict) &&
                    step.Request.Body is { } payload && payload.GetProperty("externalCode").GetString() is { } code)
                {
                    var (_, id) = await FindOtaAAsync(endpoint, step.Request.Path, code, token);
                    if (id is not null)
                        mapping = new(generator.Key, id);
                }
                if (mapping is null)
                    return Stop("identity_pending", generator.Key);

                journal.Save(cycle, progress = progress.With(mapping));
                generated = true;
                // Si se recuperó un alta anterior, su contenido puede ser de otra versión.
                if (received is not null && isA)
                    finished.Add(step.Key);
                break;
            }

            if (generated)
                continue;
            if (plan.PendingIdentities.Count == 0 && await VerifyAsync(endpoint, plan.Checks, token))
                return Verified();
            return Stop("pending", plan.PendingIdentities);
        }

        PublicationProgress Verified()
        {
            journal.Write(cycle, key.PropertyId, destination, null, "content", "verified", operationId: command?.OperationId);
            return progress;
        }

        PublicationProgress? Stop(string outcome, object? detail = null)
        {
            journal.Write(cycle, key.PropertyId, destination, null, "content", outcome, detail: detail,
                operationId: command?.OperationId);
            return null;
        }
    }

    private async Task<bool> IsCurrentAsync(PublicationKey key, PmsPublicationCommand? expected, CancellationToken token)
    {
        var current = await pms.ReadLatestPublicationCommandAsync(key, token);
        return current?.OperationId == expected?.OperationId && current?.Status is not ("Failed" or "OutcomeUnknown");
    }

    private async Task<bool> VerifyAsync(Uri endpoint, IReadOnlyList<RemoteCheck> checks, CancellationToken token)
    {
        var replies = new Dictionary<RemoteRequest, Reply>();
        foreach (var check in checks)
        {
            if (!replies.TryGetValue(check.Request, out var reply))
                replies[check.Request] = reply = await SendAsync(endpoint, check.Request, true, token);
            if (reply.Status != check.Status || !check.Matches(check.Status, reply.Body))
                return false;
        }
        return true;
    }

    private Task<Reply> ReadDetailAsync(Uri endpoint, bool isA, string id, CancellationToken token) =>
        SendAsync(endpoint, new("GET", (isA ? "/properties/" : "/listings/") + Uri.EscapeDataString(id)), true, token);

    private static bool TrySectionStatus(Reply reply, bool isA, out string? status)
    {
        status = null;
        return reply.Status == HttpStatusCode.OK && reply.Body.ValueKind == JsonValueKind.Object &&
            reply.Body.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty(isA ? "property" : "listing", out var section) && section.ValueKind == JsonValueKind.Object &&
            section.TryGetProperty(isA ? "status" : "statusCode", out var value) && value.ValueKind == JsonValueKind.String &&
            (status = value.GetString()) is not null;
    }

    private async Task<(bool Observed, string? Id)> FindOtaAAsync(Uri endpoint, string collection, string code,
        CancellationToken token)
    {
        const int pageSize = 100;
        for (var page = 1; ; page++)
        {
            var reply = await SendAsync(endpoint, new("GET", $"{collection}?page={page}&pageSize={pageSize}"), true, token);
            if (reply.Status != HttpStatusCode.OK || reply.Body.ValueKind != JsonValueKind.Object ||
                !reply.Body.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array ||
                !data.TryGetProperty("total", out var total) || total.ValueKind != JsonValueKind.Number ||
                !total.TryGetInt64(out var count))
                return (false, null);
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("externalCode", out var externalCode) &&
                    externalCode.ValueKind == JsonValueKind.String && externalCode.GetString() == code &&
                    item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number &&
                    id.TryGetInt64(out var numericId) && numericId > 0)
                    return (true, numericId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            if ((long)page * pageSize >= count)
                return (true, null);
        }
    }

    private static RemoteRequest JsonRequest<T>(string method, string path, T body) =>
        new(method, path, JsonSerializer.SerializeToElement(body, WebJson));
}
