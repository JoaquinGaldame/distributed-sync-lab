using System.Net;
using System.Text;
using System.Text.Json;
using IntegrationsCore.Contracts;
using IntegrationsCore.OtaA;
using IntegrationsCore.OtaB;
using IntegrationsCore.Source;

namespace ExperimentRunner;

internal sealed record ExpectedTarget(PmsSnapshot Source, string Lifecycle, Guid ListingId, Guid[] ListingHistory,
    string[] RetiredOtaAIds);
internal sealed record TargetObservation(string PropertyId, string Destination, string? ExternalId,
    DateTimeOffset AtUtc, bool? Lifecycle, bool? Content, bool? Price, bool? Availability,
    int? Duplicates, string? Issue = null)
{
    public bool MatchesAll => Lifecycle == true && Content != false && Price != false && Availability != false &&
        Duplicates == 0 && Issue is null;

    public bool Matches(string kind) => kind switch
    {
        "price" => Price == true,
        "availability" => Availability == true,
        "calendar" => Price == true && Availability == true,
        "content" => Content == true,
        "open" or "close" or "remove" => Lifecycle == true && Duplicates == 0,
        _ => MatchesAll
    };
}

internal sealed record Observation(DateTimeOffset AtUtc, int Phase, TargetObservation[] Targets,
    int? UnmatchedA, int? UnmatchedB, int ActiveWrites, long WriteRevision, bool WritesStable, bool? PmsLifecycleConfirmed = null)
{
    public bool MatchesAll => Targets.Length > 0 && Targets.All(target => target.MatchesAll) &&
        UnmatchedA == 0 && UnmatchedB == 0;
}

internal sealed class Convergence(PmsReader reader, HttpClient http, Uri otaA, Uri otaB, Uri proxy, Scenario scenario)
{
    private readonly OtaAAdapter a = new("ota-a");
    private readonly OtaBAdapter b = new("ota-b");
    private readonly ScenarioProfile profile = scenario.Profile.Deserialize<ScenarioProfile>(Scenario.Json)!;
    private readonly OtaAProfile aProfile = scenario.OtaAProfile.Deserialize<OtaAProfile>(Scenario.Json)!;
    private readonly OtaBProfile bProfile = scenario.OtaBProfile.Deserialize<OtaBProfile>(Scenario.Json)!;

    public async Task<ExpectedTarget[]> CaptureAsync(Phase phase, IEnumerable<Phase> previous, Property[] sample,
        Channel[] channels, CancellationToken token)
    {
        var lifecycle = phase.Step.Kind switch
        {
            "publish" or "republish" or "open" => "open",
            "close" => "closed",
            "remove" => "removed",
            _ => previous.Last().Expected![0].Lifecycle
        };
        var targets = new List<ExpectedTarget>();
        foreach (var property in sample)
        {
            var snapshot = await reader.ReadCalendarAsync(property.Id, channels.Single(c => c.Code == "ota-a").Id,
                channels.Single(c => c.Code == "ota-b").Id, new(scenario.From, scenario.Until), token);
            var source = snapshot.Value ?? throw new InvalidOperationException(
                $"No se pudo leer la expectativa PMS de {property.Id}. {snapshot.Issue}");
            var history = previous.LastOrDefault()?.Expected?.Single(target =>
                target.Source.Publication.Key.PropertyId == property.Id && target.Source.Publication.ChannelCode == "ota-b")
                .ListingHistory ?? [];
            if (phase.Step.Kind is "publish" or "republish")
                history = [.. history, phase.Mutations.Single(mutation => mutation.PropertyId == property.Id &&
                    mutation.Destination == "ota-b").OperationId!.Value];
            var retired = previous.LastOrDefault()?.Expected?.Single(target =>
                target.Source.Publication.Key.PropertyId == property.Id && target.Source.Publication.ChannelCode == "ota-a")
                .RetiredOtaAIds ?? [];
            if (phase.Step.Kind == "republish")
            {
                var oldIds = previous.SelectMany(item => item.ObservedIds)
                    .Where(item => item.Property == property.Id && item.Destination == "ota-a")
                    .Select(item => item.Id).Concat(retired).ToHashSet(StringComparer.Ordinal);
                foreach (var command in previous.Where(item => item.Step.Kind is "publish" or "republish")
                    .SelectMany(item => item.Mutations).Where(mutation => mutation.PropertyId == property.Id &&
                        mutation.Destination == "ota-a"))
                {
                    var publication = await reader.ReadPublicationCommandAsync(command.OperationId!.Value, token);
                    if (publication.Value?.ReportedExternalId is { } oldId)
                        oldIds.Add(oldId);
                }
                retired = oldIds.Order(StringComparer.Ordinal).ToArray();
            }
            targets.Add(new(source.OtaA, lifecycle, default, [], retired));
            targets.Add(new(source.OtaB, lifecycle, history[^1], history, []));
        }
        return targets.ToArray();
    }

    public async Task<Observation> ObserveAsync(Phase phase, CancellationToken token)
    {
        var before = await ProxyStatusAsync(token);
        var readA = CatalogAsync(otaA, "/properties", token);
        var readB = CatalogAsync(otaB, "/listings", token);
        await Task.WhenAll(readA, readB);
        var catalogA = await readA;
        var catalogB = await readB;
        var targets = phase.Expected!;
        var codes = targets.Where(target => target.Source.Publication.ChannelCode == "ota-a")
            .Select(target => Code(AContent(WithoutId(target.Source), []), "property")).ToHashSet(StringComparer.Ordinal);
        var knownListings = targets.SelectMany(target => target.ListingHistory).ToHashSet();
        var results = new TargetObservation[targets.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, targets.Length),
            new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 8 },
            async (index, ct) => results[index] = await InspectAsync(targets[index], catalogA, catalogB, ct));
        var after = await ProxyStatusAsync(token);
        return new(DateTimeOffset.UtcNow, phase.Index, results,
            catalogA?.Count(item => !codes.Contains(item.GetProperty("externalCode").GetString()!)),
            catalogB?.Count(item => !knownListings.Contains(item.GetProperty("id").GetGuid())),
            after?.ActiveWrites ?? -1, after?.WriteRevision ?? -1,
            before is { ActiveWrites: 0 } && after is { ActiveWrites: 0 } && before.WriteRevision == after.WriteRevision);
    }

    private async Task<TargetObservation> InspectAsync(ExpectedTarget target, JsonElement[]? catalogA,
        JsonElement[]? catalogB, CancellationToken token)
    {
        var isA = target.Source.Publication.ChannelCode == "ota-a";
        var source = WithoutId(target.Source);
        var root = (string?)null;
        var destination = isA ? otaA : otaB;
        var removed = target.Lifecycle == "removed";
        var closed = target.Lifecycle == "closed";
        var duplicates = 0;
        var mappings = new List<ExternalMapping>();
        var cache = new Dictionary<RemoteRequest, (HttpStatusCode Status, JsonElement Body)>();

        TargetObservation Result(bool? lifecycle, bool? content = null, bool? price = null, bool? availability = null,
            string? issue = null) => new(source.Content.PropertyId, source.Publication.ChannelCode, root,
                DateTimeOffset.UtcNow, lifecycle, content, price, availability, issue is null ? duplicates : null, issue);

        try
        {
            if (isA)
            {
                if (catalogA is null)
                    return Result(null, issue: "catalog_unavailable");
                var rootStep = Creation(AContent(source, []), "property");
                var roots = Matching(catalogA, rootStep);
                duplicates += Math.Max(0, roots.Length - 1);
                if (roots.Length == 0)
                    return removed ? Result(true) : Result(false, false, false, false);
                root = AddMapping(rootStep, roots[0]);
                if (removed)
                    return Result(false);
                if (target.RetiredOtaAIds.Contains(root, StringComparer.Ordinal))
                    return Result(false, false, false, false);

                foreach (var stepName in new[] { "unit", "rate-plan" })
                {
                    var step = Creation(AContent(source, mappings), stepName);
                    var rows = await CatalogAsync(otaA, step.Request.Path, token);
                    if (rows is null)
                        return Result(null, issue: "child_catalog_unavailable");
                    var matches = Matching(rows, step);
                    duplicates += Math.Max(0, matches.Length - 1);
                    if (matches.Length == 0)
                        return Result(await CheckStatusAsync($"/properties/{root}"), false, false, false);
                    AddMapping(step, matches[0]);
                }
            }
            else
            {
                if (catalogB is null)
                    return Result(null, issue: "catalog_unavailable");
                // El UUID enviado como Idempotency-Key es el ID del anuncio en el simulador B.
                var live = catalogB.Select(item => item.GetProperty("id").GetGuid()).ToHashSet();
                duplicates = Math.Max(0, target.ListingHistory.Count(live.Contains) - 1);
                root = target.ListingId.ToString("D");
                if (removed)
                {
                    var absent = true;
                    foreach (var id in target.ListingHistory)
                    {
                        var publication = source.Publication with { ExternalPropertyId = id.ToString("D") };
                        var checks = b.PrepareLifecycle(publication, [], PublicationIntent.Remove).Checks;
                        absent &= await AllAsync(checks);
                    }
                    return Result(absent);
                }
                if (!live.Contains(target.ListingId))
                    return Result(false, false, false, false);
                source = source with { Publication = source.Publication with { ExternalPropertyId = root } };
            }

            var contentPlan = isA ? a.PrepareContent(source, profile, aProfile, mappings, ContentIntent.Update,
                    closed ? "inactive" : "active")
                : b.PrepareContent(source, profile, bProfile, mappings, ContentIntent.Update, closed ? "HIDDEN" : "LIVE");
            var calendar = isA ? a.PrepareCalendar(source, aProfile, mappings) : b.PrepareCalendar(source, bProfile, mappings);
            if (!contentPlan.IsValid || !calendar.IsValid || contentPlan.PendingIdentities.Count != 0 ||
                calendar.PendingIdentities.Count != 0)
                return Result(null, issue: string.Join(", ", contentPlan.Issues.Concat(calendar.Issues).Select(issue => issue.Code)
                    .DefaultIfEmpty("missing_identity")));
            var lifecycle = await CheckStatusAsync(isA ? $"/properties/{root}" : $"/listings/{root}");
            var content = await AllAsync(contentPlan.Checks);
            var price = await AllAsync(calendar.Checks.Where(check => check.Dimension == CalendarDimension.Price));
            var availability = await AllAsync(calendar.Checks.Where(check => check.Dimension == CalendarDimension.Availability));
            return Result(lifecycle, content, price, availability);
        }
        catch (Exception error) when (IsReadFailure(error, token))
        {
            return Result(null, issue: error.Message);
        }

        string AddMapping(PreparedStep step, JsonElement row)
        {
            var id = row.GetProperty("id").GetRawText();
            mappings.Add(new(step.GeneratedId!.Key, id));
            return id;
        }

        async Task<bool> CheckStatusAsync(string path)
        {
            var intent = closed ? PublicationIntent.Close : PublicationIntent.Open;
            var detail = await ReadOnceAsync(new("GET", path));
            if (detail.Status != HttpStatusCode.OK)
                return false;
            var plan = isA ? a.PrepareLifecycle(source.Publication, mappings, intent, detail.Body)
                : b.PrepareLifecycle(source.Publication, mappings, intent, detail.Body);
            return plan.IsValid && await AllAsync(plan.Checks);
        }

        async Task<bool> AllAsync(IEnumerable<RemoteCheck> checks)
        {
            var matches = false;
            foreach (var check in checks)
            {
                var (status, body) = await ReadOnceAsync(check.Request);
                if (!check.Matches(status, body))
                    return false;
                matches = true;
            }
            return matches;
        }

        async Task<(HttpStatusCode Status, JsonElement Body)> ReadOnceAsync(RemoteRequest request)
        {
            if (!cache.TryGetValue(request, out var reply))
            {
                reply = await ReadAsync(destination, request, token);
                if (reply.Status is not (HttpStatusCode.OK or HttpStatusCode.NotFound) &&
                    !OtaAAdapter.IsUnconfiguredCalendar(request, reply.Status, reply.Body))
                    throw new HttpRequestException($"Lectura HTTP {(int)reply.Status} en {request.Path}.");
                cache.Add(request, reply);
            }
            return reply;
        }
    }

    private async Task<ProxyState?> ProxyStatusAsync(CancellationToken token)
    {
        try
        {
            var (status, body) = await ReadAsync(proxy, new("GET", "/status"), token);
            return status == HttpStatusCode.OK ? body.Deserialize<ProxyState>(Scenario.Json) : null;
        }
        catch (Exception error) when (IsReadFailure(error, token))
        {
            return null;
        }
    }

    private async Task<JsonElement[]?> CatalogAsync(Uri destination, string path, CancellationToken token)
    {
        try
        {
            var items = new List<JsonElement>();
            for (var page = 1; ; page++)
            {
                var (status, body) = await ReadAsync(destination, new("GET", $"{path}?page={page}&pageSize=100"), token);
                if (status != HttpStatusCode.OK)
                    return null;
                var data = body.GetProperty("data");
                var rows = data.GetProperty("items");
                items.AddRange(rows.EnumerateArray());
                if (rows.GetArrayLength() < 100 || items.Count >= data.GetProperty("total").GetInt64())
                    return items.ToArray();
            }
        }
        catch (Exception error) when (IsReadFailure(error, token))
        {
            return null;
        }
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> ReadAsync(Uri destination, RemoteRequest request,
        CancellationToken token)
    {
        if (request.Method != "GET" && (request.Method != "POST" || request.Path != "/availability/list"))
            throw new InvalidOperationException($"El observador solo admite lecturas. {request.Method} {request.Path}");
        using var message = new HttpRequestMessage(new HttpMethod(request.Method), new Uri(destination, request.Path));
        if (request.Body is { } body)
            message.Content = new StringContent(body.GetRawText(), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(message, token);
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Conflict))
            return (response.StatusCode, default);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return (response.StatusCode, json.RootElement.Clone());
    }

    private ProjectionPlan AContent(PmsSnapshot source, IReadOnlyList<ExternalMapping> mappings) =>
        a.PrepareContent(source, profile, aProfile, mappings, ContentIntent.Publish);

    private static PmsSnapshot WithoutId(PmsSnapshot source) =>
        source with { Publication = source.Publication with { ExternalPropertyId = null } };

    private static PreparedStep Creation(ProjectionPlan plan, string key)
    {
        if (!plan.IsValid)
            throw new InvalidOperationException($"Proyección de OTA A inválida para {key}. " +
                string.Join(", ", plan.Issues.Select(issue => $"{issue.Field}: {issue.Code}")));
        return plan.ReadySteps.Single(step => step.Key == key && step.GeneratedId is not null);
    }

    private static string Code(ProjectionPlan plan, string key) =>
        Creation(plan, key).Request.Body!.Value.GetProperty("externalCode").GetString()!;

    private static JsonElement[] Matching(JsonElement[] items, PreparedStep step)
    {
        var code = step.Request.Body!.Value.GetProperty("externalCode").GetString();
        return items.Where(item => item.GetProperty("externalCode").GetString() == code).ToArray();
    }

    private static bool IsReadFailure(Exception error, CancellationToken token) => error is
        HttpRequestException or IOException or JsonException or KeyNotFoundException or InvalidOperationException ||
        error is OperationCanceledException && !token.IsCancellationRequested;
}
