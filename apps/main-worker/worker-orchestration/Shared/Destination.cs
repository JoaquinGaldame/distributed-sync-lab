using System.Globalization;
using System.Net;
using System.Text.Json;
using IntegrationsCore.Contracts;
using IntegrationsCore.OtaA;
using IntegrationsCore.Source;

namespace Orchestration;

internal sealed class Destination(
    string channel, JsonHttp http,
    Func<PmsSnapshot, ExternalMapping[], ContentIntent, string?, ProjectionPlan> content,
    Func<PmsSnapshot, ExternalMapping[], ProjectionPlan> calendar,
    Func<PmsPublication, ExternalMapping[], PublicationIntent, JsonElement, ProjectionPlan> lifecycle)
{
    private readonly SemaphoreSlim gate = new(1);
    private string Channel => channel;
    private bool IsA => channel == "ota-a";

    public static void Run(string[] args, Func<IConfigurationSection, JsonHttp, Destination> configure)
    {
        var builder = WebApplication.CreateBuilder(args);
        var settings = builder.Configuration.GetRequiredSection("Destination");
        builder.Services.AddSingleton(_ => JsonHttp.CreateClient(settings["SimulatorUrl"],
            settings.GetValue("HttpTimeoutSeconds", 10)));
        builder.Services.AddSingleton(services => configure(settings, new(services.GetRequiredService<HttpClient>())));

        var app = builder.Build();
        _ = app.Services.GetRequiredService<Destination>();
        app.MapGet("/health", () => Results.Ok());
        app.MapPost("/reconcile", async (DestinationRequest request, Destination service, CancellationToken token) =>
        {
            if (request.Source?.Publication?.ChannelCode != service.Channel || request.Mappings is null ||
                request.Mappings.Any(mapping => mapping?.Key?.Publication != request.Source.Publication.Key) ||
                !Enum.IsDefined(request.Phase) ||
                (request.Phase == Phase.Lifecycle &&
                 request.Intent is not (PublicationIntent.Open or PublicationIntent.Close or PublicationIntent.Remove)))
                return Results.BadRequest();
            return Results.Ok(await service.ReconcileAsync(request, token));
        });
        app.Run();
    }

    private async Task<DestinationResult> ReconcileAsync(DestinationRequest request, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var work = new Reconciliation(this, request, token);
            return request.Phase switch
            {
                Phase.Identity => await work.ResolveAsync(),
                Phase.Content => await work.ContentAsync(),
                Phase.Lifecycle => await work.LifecycleAsync(),
                _ => await work.CalendarAsync()
            };
        }
        finally
        {
            gate.Release();
        }
    }

    private sealed class Reconciliation(Destination owner, DestinationRequest request, CancellationToken token)
    {
        private readonly List<Evidence> evidence = [];
        private PmsSnapshot source = request.Source;
        private ExternalMapping[] mappings = request.Mappings;
        private string? rootCode = request.RootCode;
        private string? Root => source.Publication.ExternalPropertyId;
        private ContentIntent Intent => request.Intent == PublicationIntent.Publish ? ContentIntent.Publish : ContentIntent.Update;

        private DestinationResult Result(string phase, string outcome, bool verified = false, object? detail = null)
        {
            evidence.Add(new(phase, outcome, Detail: detail));
            return new(verified, mappings, rootCode, [.. evidence]);
        }

        private void SetRoot(string? id)
        {
            source = source with { Publication = source.Publication with { ExternalPropertyId = id } };
            if (id is not null)
            {
                var publication = source.Publication.Key;
                Add(new(new(publication, ExternalResourceKind.Accommodation, publication.PropertyId), id));
            }
        }

        private void Add(ExternalMapping mapping) =>
            mappings = [.. mappings.Where(item => item.Key != mapping.Key), mapping];

        public async Task<DestinationResult> ResolveAsync()
        {
            var checkpoint = mappings.FirstOrDefault(item => item.Key.Kind == ExternalResourceKind.Accommodation)?.ExternalId;
            if (Root is { } actual && checkpoint is not null && actual != checkpoint)
            {
                var old = await DetailAsync(actual);
                if (old.Status != HttpStatusCode.NotFound)
                    return Result("identity", "identity_conflict", detail: new { actual, checkpoint });
            }

            var root = checkpoint ?? Root;
            if (root is null && owner.IsA && rootCode is not null)
            {
                var found = await FindAsync("/properties", rootCode);
                if (!found.Observed)
                    return Result("identity", "unknown");
                root = found.Id;
            }
            if (root is null && !owner.IsA && request.CreateKey is Guid key)
            {
                var candidate = key.ToString("D");
                var reply = await DetailAsync(candidate);
                if (reply.Status == HttpStatusCode.OK && reply.Body is { ValueKind: JsonValueKind.Object })
                    root = candidate;
                else if (reply.Status != HttpStatusCode.NotFound)
                    return Result("identity", "unknown");
            }
            SetRoot(root);

            if (rootCode is null && owner.IsA && request.CanCreate)
            {
                var unlinked = source with { Publication = source.Publication with { ExternalPropertyId = null } };
                var plan = owner.PrepareContent(unlinked, [], ContentIntent.Publish, null);
                if (!plan.IsValid)
                    return Result("identity", "projection_rejected", detail: plan.Issues);
                rootCode = plan.ReadySteps.FirstOrDefault(step => step.GeneratedId?.Key.Kind == ExternalResourceKind.Accommodation)
                    ?.Request.Body?.GetProperty("externalCode").GetString();
                if (rootCode is null)
                    return Result("identity", "missing_locator");
            }
            return Result("identity", root is null ? "absent" : "resolved", true);
        }

        public async Task<DestinationResult> ContentAsync()
        {
            string? status = null;
            if (Root is { } id)
            {
                var reply = await DetailAsync(id);
                if (reply.Status == HttpStatusCode.NotFound && request.CanCreate)
                {
                    mappings = [];
                    SetRoot(null);
                }
                else if (!TryStatus(reply, out status))
                    return Result("content", "remote_state_required");
            }
            if (Root is null && !request.CanCreate)
                return Result("content", "missing_external_id");

            var acknowledgements = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                var plan = owner.PrepareContent(source, mappings, Intent, status);
                if (!plan.IsValid)
                    return Result("content", "projection_rejected", detail: plan.Issues);
                if (plan.PendingIdentities.Count == 0 && await VerifyAsync(plan.Checks))
                    return Result("content", "verified", true);
                if (!await VerifyAsync(plan.Preconditions ?? []))
                    return Result("content", "precondition_failed");

                var generated = false;
                foreach (var step in plan.ReadySteps.Where(step => !acknowledgements.Contains(step.Key)))
                {
                    var generator = step.GeneratedId;
                    var creatingRoot = generator?.Key.Kind == ExternalResourceKind.Accommodation;
                    if (creatingRoot && (!request.CanCreate || (owner.IsA ? rootCode is null : request.CreateKey is null)))
                        return Result("content", "missing_creation_checkpoint");

                    var idempotency = creatingRoot && !owner.IsA ? request.CreateKey : null;
                    var reply = await WriteAsync("content-write", step, generator is not null, idempotency);
                    if (generator is null)
                    {
                        if (reply.WriteOutcome == "acknowledged")
                            acknowledgements.Add(step.Key);
                        continue;
                    }

                    var mapping = reply.WriteOutcome == "acknowledged" && reply.Body is { } body ? generator.Read(body) : null;
                    if (mapping is not null && idempotency is Guid key && mapping.ExternalId != key.ToString("D"))
                        return Result("content", "idempotency_key_not_honored");
                    if (mapping is null && owner.IsA &&
                        (reply.WriteOutcome != "rejected" || reply.Status == HttpStatusCode.Conflict) &&
                        step.Request.Body?.GetProperty("externalCode").GetString() is { } code)
                    {
                        var found = await FindAsync(step.Request.Path, code);
                        if (found.Id is not null)
                            mapping = new(generator.Key, found.Id);
                    }
                    if (mapping is null)
                        return Result("content", "identity_pending", detail: generator.Key);

                    if (creatingRoot)
                        SetRoot(mapping.ExternalId);
                    else
                        Add(mapping);
                    generated = true;
                    break;
                }

                if (generated)
                    continue;
                var verified = plan.PendingIdentities.Count == 0 && await VerifyAsync(plan.Checks);
                return Result("content", verified ? "verified" : "pending", verified, plan.PendingIdentities);
            }
        }

        public async Task<DestinationResult> LifecycleAsync()
        {
            var intent = request.Intent!.Value;
            if (Root is not { } id)
                return Result("lifecycle", intent == PublicationIntent.Remove ? "verified" : "missing_external_id",
                    intent == PublicationIntent.Remove);
            var observed = await DetailAsync(id);
            if (intent == PublicationIntent.Remove && observed.Status == HttpStatusCode.NotFound)
            {
                if (!owner.IsA || rootCode is null)
                    return Result("lifecycle", "verified", true);
                // Un alta tardía de A puede reaparecer con el mismo código y otro ID numérico.
                var found = await FindAsync("/properties", rootCode);
                if (!found.Observed)
                    return Result("lifecycle", "unknown");
                if (found.Id is null)
                    return Result("lifecycle", "verified", true);
                if (found.Id != id)
                    mappings = [];
                SetRoot(found.Id);
                observed = await DetailAsync(found.Id);
                if (observed.Status == HttpStatusCode.NotFound)
                    return Result("lifecycle", "verified", true);
            }
            if (observed.Status != HttpStatusCode.OK || observed.Body is not { ValueKind: JsonValueKind.Object } body)
                return Result("lifecycle", "unknown", detail: (int?)observed.Status);

            var plan = owner.PrepareLifecycle(source.Publication, mappings, intent, body);
            if (!plan.IsValid || plan.PendingIdentities.Count > 0)
                return Result("lifecycle", "projection_rejected", detail: new { plan.Issues, plan.PendingIdentities });
            if (plan.Checks.All(check => check.Matches(HttpStatusCode.OK, body)))
                return Result("lifecycle", "verified", true);
            foreach (var step in plan.ReadySteps)
                await WriteAsync("lifecycle-write", step);
            var verified = await VerifyAsync(plan.Checks);
            return Result("lifecycle", verified ? "verified" : "pending", verified);
        }

        public async Task<DestinationResult> CalendarAsync()
        {
            var plan = owner.PrepareCalendar(source, mappings);
            if (!plan.IsValid || plan.PendingIdentities.Count > 0)
            {
                foreach (var dimension in Enum.GetValues<CalendarDimension>())
                    evidence.Add(new("result", "projection_rejected", Dimension: dimension,
                        Detail: new { plan.Issues, plan.PendingIdentities }));
                return new(false, mappings, rootCode, [.. evidence]);
            }

            var before = await ObserveAsync(plan.Checks, "observe");
            var preconditions = await ObserveAsync(plan.Preconditions ?? [], "precondition");
            foreach (var step in plan.ReadySteps)
            {
                var dimensions = step.CalendarDimensions!;
                if (dimensions.Any(dimension => before[dimension] == "not_matched") &&
                    dimensions.All(dimension => before[dimension] != "unknown" &&
                        preconditions.GetValueOrDefault(dimension, "verified") == "verified"))
                    await WriteAsync("write", step);
            }
            var after = await ObserveAsync(plan.Checks, "verify");
            foreach (var (dimension, state) in after)
                evidence.Add(new("result", state, Dimension: dimension));
            return new(after.Count == 2 && after.Values.All(state => state == "verified"), mappings, rootCode, [.. evidence]);
        }

        private async Task<Dictionary<CalendarDimension, string>> ObserveAsync(IReadOnlyList<RemoteCheck> checks, string phase)
        {
            var replies = new Dictionary<RemoteRequest, Reply>();
            var states = new Dictionary<CalendarDimension, string>();
            foreach (var check in checks)
            {
                // El chequeo de moneda de OTA B es una precondición sin dimensión explícita.
                var dimension = check.Dimension ?? CalendarDimension.Price;
                if (!replies.TryGetValue(check.Request, out var reply))
                    replies[check.Request] = reply = await owner.Http.SendAsync(check.Request, token);
                var body = reply.Body ?? default;
                var state = owner.IsA && OtaAAdapter.IsUnconfiguredCalendar(check.Request, reply.Status, body) ? "not_matched"
                    : reply.Status != check.Status || body.ValueKind != JsonValueKind.Object ? "unknown"
                    : check.Matches(check.Status, body) ? "verified" : "not_matched";
                if (states.GetValueOrDefault(dimension, "verified") == "verified" || state == "unknown")
                    states[dimension] = state;
                evidence.Add(new(phase, state, Dimension: dimension, HttpStatus: (int?)reply.Status,
                    Detail: new { check.Request.Path, reply.Error }));
            }
            return states;
        }

        private async Task<Reply> WriteAsync(string phase, PreparedStep step, bool readBody = false, Guid? idempotency = null)
        {
            var dimensions = step.CalendarDimensions?.Select(dimension => (CalendarDimension?)dimension).ToArray() ?? [null];
            foreach (var dimension in dimensions)
                evidence.Add(new(phase, "attempted", step.Key, dimension));
            var reply = await owner.Http.SendAsync(step.Request, token, readBody, idempotency);
            foreach (var dimension in dimensions)
                evidence.Add(new(phase, reply.WriteOutcome, step.Key, dimension, (int?)reply.Status, reply.Error));
            return reply;
        }

        private async Task<bool> VerifyAsync(IReadOnlyList<RemoteCheck> checks)
        {
            var replies = new Dictionary<RemoteRequest, Reply>();
            foreach (var check in checks)
            {
                if (!replies.TryGetValue(check.Request, out var reply))
                    replies[check.Request] = reply = await owner.Http.SendAsync(check.Request, token,
                        readBody: check.Status != HttpStatusCode.NotFound);
                if (reply.Status != check.Status || !check.Matches(check.Status, reply.Body ?? default))
                    return false;
            }
            return true;
        }

        private Task<Reply> DetailAsync(string id) =>
            owner.Http.SendAsync(new("GET", (owner.IsA ? "/properties/" : "/listings/") + Uri.EscapeDataString(id)), token);

        private bool TryStatus(Reply reply, out string? status)
        {
            status = null;
            return reply.Status == HttpStatusCode.OK && reply.Body is { ValueKind: JsonValueKind.Object } body &&
                body.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty(owner.IsA ? "property" : "listing", out var section) && section.ValueKind == JsonValueKind.Object &&
                section.TryGetProperty(owner.IsA ? "status" : "statusCode", out var value) && value.ValueKind == JsonValueKind.String &&
                (status = value.GetString()) is not null;
        }

        private async Task<(bool Observed, string? Id)> FindAsync(string collection, string code)
        {
            const int pageSize = 100;
            for (var page = 1; ; page++)
            {
                var reply = await owner.Http.SendAsync(new("GET", $"{collection}?page={page}&pageSize={pageSize}"), token);
                if (reply.Status != HttpStatusCode.OK || reply.Body is not { ValueKind: JsonValueKind.Object } body ||
                    !body.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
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
                        return (true, numericId.ToString(CultureInfo.InvariantCulture));
                }
                if ((long)page * pageSize >= count)
                    return (true, null);
            }
        }
    }

    private JsonHttp Http => http;
    private ProjectionPlan PrepareContent(PmsSnapshot source, ExternalMapping[] mappings, ContentIntent intent, string? status) =>
        content(source, mappings, intent, status);
    private ProjectionPlan PrepareCalendar(PmsSnapshot source, ExternalMapping[] mappings) => calendar(source, mappings);
    private ProjectionPlan PrepareLifecycle(PmsPublication publication, ExternalMapping[] mappings, PublicationIntent intent,
        JsonElement observed) => lifecycle(publication, mappings, intent, observed);
}
