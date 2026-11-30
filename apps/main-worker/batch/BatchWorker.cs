using System.Net;
using System.Text;
using System.Text.Json;
using IntegrationsCore.Contracts;
using IntegrationsCore.OtaA;
using IntegrationsCore.OtaB;
using IntegrationsCore.Source;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Batch;

internal sealed partial class BatchWorker
{
    private const string OtaA = "ota-a";
    private const string OtaB = "ota-b";
    private static readonly CalendarDimension[] Dimensions = [CalendarDimension.Price, CalendarDimension.Availability];

    private readonly BatchSettings settings;
    private readonly PmsReader pms;
    private readonly HttpClient http;
    private readonly BatchJournal journal;
    private readonly ILogger<BatchWorker> logger;
    private readonly OtaAAdapter otaA = new(OtaA);
    private readonly OtaBAdapter otaB = new(OtaB);
    private readonly Dictionary<(string Property, string Destination, CalendarDimension Dimension),
        (Guid Cycle, ExpectedDay[] Days)> pending = new();

    public BatchWorker(BatchSettings settings, PmsReader pms, HttpClient http, BatchJournal journal, ILogger<BatchWorker> logger)
    {
        this.settings = settings;
        this.pms = pms;
        this.http = http;
        this.journal = journal;
        this.logger = logger;
    }

    public async Task<bool> SweepAsync(CancellationToken token)
    {
        var cycle = Guid.NewGuid();
        var completed = 0L;
        logger.LogInformation("Barrido {Cycle}: {Count} alojamientos del {From} al {Until} (exclusivo).",
            cycle, settings.Sample.Length, settings.Window.From, settings.Window.Until);
        foreach (var propertyId in settings.Sample)
        {
            token.ThrowIfCancellationRequested();
            PmsReadResult<PmsCalendarSources> result;
            try
            {
                result = await pms.ReadCalendarAsync(propertyId, settings.OtaAChannelId, settings.OtaBChannelId, settings.Window, token);
            }
            catch (Exception error) when (error is NpgsqlException or TimeoutException)
            {
                token.ThrowIfCancellationRequested();
                result = new(null, new("pms_read_failed", "pms", error.Message));
            }

            if (result.Value is not { } sources)
            {
                Reject(cycle, propertyId, OtaA, "source_unavailable", result.Issue);
                Reject(cycle, propertyId, OtaB, "source_unavailable", result.Issue);
                continue;
            }

            if (await SyncPublicationAsync(cycle, sources.OtaA, OtaA, settings.OtaAEndpoint, token))
                completed++;
            if (await SyncPublicationAsync(cycle, sources.OtaB, OtaB, settings.OtaBEndpoint, token))
                completed++;
        }

        var expected = settings.Sample.Length * 2L;
        logger.LogInformation("Barrido {Cycle}: {Completed}/{Expected} alojamientos por destino sin trabajo pendiente.", cycle, completed, expected);
        return completed == expected;
    }

    private async Task<int> SyncAsync(Guid cycle, string property, string destination, Uri endpoint,
        ProjectionPlan plan, PublicationKey key, PmsPublicationCommand? command, CancellationToken token)
    {
        if (!plan.IsValid || plan.PendingIdentities.Count > 0)
        {
            Reject(cycle, property, destination, "projection_rejected", new { plan.Issues, plan.PendingIdentities });
            return 0;
        }

        foreach (var dimension in Dimensions)
            TrackExpectation(cycle, property, destination, dimension, plan.ExpectedDays);

        var reads = new Dictionary<RemoteRequest, Reply>();
        var observed = await ObserveAsync("before");
        var unknownWrites = new HashSet<CalendarDimension>();
        var attemptedWrite = false;

        foreach (var step in plan.ReadySteps)
        {
            var dimensions = step.CalendarDimensions!;
            if (!dimensions.Any(dimension => observed[dimension] == Observation.Different) ||
                dimensions.Any(dimension => observed[dimension] == Observation.Unknown))
                continue;

            var allowed = true;
            foreach (var check in plan.Preconditions ?? [])
            {
                if (check.Dimension is { } dimension && !dimensions.Contains(dimension))
                    continue;
                var reply = await ReadAsync(check.Request);
                if (Match(check, reply) == Observation.Verified)
                    continue;

                foreach (var affected in dimensions)
                    journal.Write(cycle, property, destination, affected, "precondition", "blocked", step.Key,
                        (int?)reply.Status, new { check.Request.Path, reply.Error });
                allowed = false;
            }
            if (!allowed)
                continue;

            if (!await IsCurrentAsync(key, command, token))
            {
                Reject(cycle, property, destination, "superseded", command?.OperationId);
                return 0;
            }
            token.ThrowIfCancellationRequested();
            foreach (var dimension in dimensions)
                journal.Write(cycle, property, destination, dimension, "write", "attempted", step.Key);
            attemptedWrite = true;
            var response = await SendAsync(endpoint, step.Request, readBody: false, token);
            var outcome = WriteOutcome(response.Status);
            foreach (var dimension in dimensions)
            {
                journal.Write(cycle, property, destination, dimension, "write", outcome, step.Key,
                    (int?)response.Status, response.Error);
                if (outcome == "unknown")
                    unknownWrites.Add(dimension);
            }
        }

        if (attemptedWrite)
        {
            reads.Clear();
            observed = await ObserveAsync("after");
        }

        var count = 0;
        foreach (var (dimension, state) in observed)
        {
            var outcome = state == Observation.Different && unknownWrites.Contains(dimension)
                ? "unknown" : Describe(state);
            journal.Write(cycle, property, destination, dimension, "result", outcome);
            if (state == Observation.Verified)
            {
                pending.Remove((property, destination, dimension));
                count++;
            }
        }
        return count;

        async Task<Reply> ReadAsync(RemoteRequest request)
        {
            if (!reads.TryGetValue(request, out var reply))
            {
                reply = await SendAsync(endpoint, request, readBody: true, token);
                reads.Add(request, reply);
            }
            return reply;
        }

        async Task<Dictionary<CalendarDimension, Observation>> ObserveAsync(string phase)
        {
            var observations = new Dictionary<CalendarDimension, Observation>();
            foreach (var dimension in Dimensions)
            {
                Observation? state = null;
                foreach (var check in plan.Checks.Where(check => check.Dimension == dimension))
                {
                    var reply = await ReadAsync(check.Request);
                    var current = destination == OtaA && OtaAAdapter.IsUnconfiguredCalendar(check.Request, reply.Status, reply.Body)
                        ? Observation.Different : Match(check, reply);
                    if (state is null or Observation.Verified || current == Observation.Unknown)
                        state = current;
                    journal.Write(cycle, property, destination, dimension, phase, Describe(current),
                        httpStatus: (int?)reply.Status, detail: new { check.Request.Path, reply.Error });
                }
                observations.Add(dimension, state ?? Observation.Unknown);
            }
            return observations;
        }
    }

    private void TrackExpectation(Guid cycle, string property, string destination, CalendarDimension dimension,
        IReadOnlyList<ExpectedDay> days)
    {
        var key = (property, destination, dimension);
        var expected = days.Select(day => dimension == CalendarDimension.Price
            ? day with { Available = null }
            : day with { Price = null, CurrencyCode = null }).ToArray();
        if (pending.TryGetValue(key, out var previous) && !previous.Days.SequenceEqual(expected))
            journal.Write(cycle, property, destination, dimension, "result", "superseded", detail: new { previous.Cycle });
        pending[key] = (cycle, expected);
    }

    private void Reject(Guid cycle, string property, string destination, string outcome, object? detail)
    {
        foreach (var dimension in Dimensions)
            journal.Write(cycle, property, destination, dimension, "result", outcome, detail: detail);
        logger.LogWarning("Barrido {Cycle}: {Property} en {Destination}: {Outcome}.", cycle, property, destination, outcome);
    }

    private async Task<Reply> SendAsync(Uri endpoint, RemoteRequest request, bool readBody, CancellationToken token,
        Guid? idempotencyKey = null)
    {
        using var message = new HttpRequestMessage(new HttpMethod(request.Method), new Uri(endpoint, request.Path));
        if (request.Body is { } body)
            message.Content = new StringContent(body.GetRawText(), Encoding.UTF8, "application/json");
        if (idempotencyKey is Guid key)
            message.Headers.Add("Idempotency-Key", key.ToString("D"));
        HttpStatusCode? status = null;
        try
        {
            using var response = await http.SendAsync(message, token);
            status = response.StatusCode;
            if (!readBody)
                return new(status);

            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            return new(status, document.RootElement.Clone());
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(status, Error: "timeout");
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException)
        {
            return new(status, Error: error.Message);
        }
    }

    private static Observation Match(RemoteCheck check, Reply reply) =>
        reply.Status != check.Status || reply.Body.ValueKind == JsonValueKind.Undefined
            ? Observation.Unknown
            : check.Matches(check.Status, reply.Body) ? Observation.Verified : Observation.Different;

    private static string WriteOutcome(HttpStatusCode? status) => (int?)status switch
    {
        >= 200 and < 300 => "acknowledged",
        >= 400 and < 500 when status != HttpStatusCode.RequestTimeout => "rejected",
        _ => "unknown"
    };

    private static string Describe(Observation observation) => observation switch
    {
        Observation.Verified => "verified",
        Observation.Different => "not_matched",
        _ => "unknown"
    };

    private enum Observation { Verified, Different, Unknown }
    private sealed record Reply(HttpStatusCode? Status, JsonElement Body = default, string? Error = null);
}
