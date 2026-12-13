using System.Globalization;
using System.Numerics;
using System.Text.Json;
using AcademicPms.Application.Experiments;

namespace AcademicPms.Infrastructure.Experiments;

internal static class TrafficProjection
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static JsonElement? Get(JsonElement row, string key) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) ? value : null;
    internal static string? Text(JsonElement row, string key) => Get(row, key) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    internal static string? Id(JsonElement row) => Get(row, "requestId") is { } v ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null : null;
    internal static int? Number(JsonElement row, string key) => Get(row, key) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var n) ? n : null;
    internal static DateTimeOffset? Time(JsonElement row) => Text(row, "atUtc") is { } text &&
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) &&
        System.Text.RegularExpressions.Regex.IsMatch(text, @"T.*(?:Z|[+-]\d{2}:\d{2})$") ? time : null;
    internal static bool Valid(JsonElement row) => !string.IsNullOrEmpty(Text(row, "event"));
    internal static string[] Values(IEnumerable<EvidenceLine> events, string key) => events.Select(e => Text(e.Data, key)).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();

    internal sealed class Request(string id, EvidenceLine[] events)
    {
        public string Id { get; } = id;
        public EvidenceLine[] Events { get; } = events;
        public long First => Events[0].Line;
        public string Sequence { get; set; } = "unknown";
        public object Summary { get; set; } = new { };
        public HashSet<string> Applied { get; } = new(StringComparer.Ordinal);
    }

    internal static HashSet<long> OvertakenForwards(IEnumerable<EvidenceLine> entries, CancellationToken ct)
    {
        var result = new HashSet<long>();
        var forwards = entries.Where(e => Text(e.Data, "event") == "forward")
            .Select(e => new { Entry = e, At = Time(e.Data), Id = BigInteger.TryParse(Id(e.Data), out var id) ? (BigInteger?)id : null })
            .Where(e => e.At.HasValue && e.Id.HasValue)
            .GroupBy(e => (Text(e.Entry.Data, "destination"), Text(e.Entry.Data, "method"), Text(e.Entry.Data, "path")));
        foreach (var endpoint in forwards)
        {
            BigInteger? maximum = null;
            foreach (var instant in endpoint.OrderBy(e => e.At).GroupBy(e => e.At))
            {
                ct.ThrowIfCancellationRequested();
                // Strictly earlier timestamp; simultaneous forwards do not prove reorder.
                foreach (var e in instant) if (maximum.HasValue && e.Id!.Value < maximum.Value) result.Add(e.Entry.Line);
                foreach (var e in instant) if (!maximum.HasValue || e.Id!.Value > maximum.Value) maximum = e.Id;
            }
        }
        return result;
    }

    internal static void Describe(Request request, JsonElement? run, HashSet<long> overtaken, bool damaged)
    {
        var events = request.Events;
        var ingress = events.Where(e => Text(e.Data, "event") == "ingress").ToArray();
        var finish = events.Where(e => Text(e.Data, "event") == "finish").ToArray();
        var faults = Values(events, "faultId");
        var rules = run is { } r && Get(r, "scenario") is { } scenario && Get(scenario, "faults") is { ValueKind: JsonValueKind.Array } list
            ? list.EnumerateArray().Where(f => Get(f, "strategy") is null or { ValueKind: JsonValueKind.Null } || Text(f, "strategy") == Text(r, "strategy")).ToArray() : [];
        var applications = new List<object>();
        foreach (var id in faults)
        {
            var matching = rules.Where(f => Text(f, "id") == id).ToArray();
            var kind = matching.Length == 1 ? Text(matching[0], "kind") : null;
            var related = events.Where(e => Text(e.Data, "faultId") == id).ToArray();
            bool? applied = kind switch
            {
                "unknown" => related.Any(e => Text(e.Data, "event") == "response_discarded"),
                "duplicate" => related.Any(e => Text(e.Data, "event") == "forward" && Number(e.Data, "copy") == 2),
                "reorder" => related.FirstOrDefault(e => Text(e.Data, "event") == "forward") is { } delayed && overtaken.Contains(delayed.Line),
                "http429" or "http5xx" => related.Any(e => Text(e.Data, "event") == "proxy_response"),
                "unavailable" or "timeout" or "latency" => related.Any(e => Text(e.Data, "event") == "ingress"),
                _ => null
            };
            if (run is not { } meta || Text(meta, "workloadStartedAtUtc") is not { } epoch ||
                !DateTimeOffset.TryParse(epoch, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) applied = null;
            if (applied == true) request.Applied.Add(id);
            applications.Add(new { id, kind, state = applied == true ? "applied" : applied == false && !damaged && ingress.Length == 1 && finish.Length == 1 ? "not-observed" : "unknown" });
        }
        var interrupted = events.Any(e => Text(e.Data, "event") is "cancelled" or "transport_error");
        var responseMissing = events.Any(e => Text(e.Data, "event") is "upstream_response" or "proxy_response" or "response_discarded" && Number(e.Data, "status") is not (>= 100 and <= 599));
        var unknownEvent = events.Any(e => Text(e.Data, "event") is not ("ingress" or "forward" or "upstream_response" or "proxy_response" or "response_discarded" or "cancelled" or "transport_error" or "finish"));
        var missingRule = events.Count(e => Get(e.Data, "faultId") is null || Get(e.Data, "faultId") is not { ValueKind: JsonValueKind.Null } && string.IsNullOrWhiteSpace(Text(e.Data, "faultId")));
        var sends = events.Where(e => Text(e.Data, "event") == "forward").ToArray();
        var responseCopies = events.Where(e => Text(e.Data, "event") == "upstream_response").Select(e => Number(e.Data, "copy")).OfType<int>().ToHashSet();
        var unmatchedSend = sends.Any(send => Number(send.Data, "copy") is { } copy && !responseCopies.Contains(copy));
        var unspecifiedCopy = sends.Any(e => Number(e.Data, "copy") is null);
        var noOutcome = !interrupted && !events.Any(e => Text(e.Data, "event") is "upstream_response" or "proxy_response" or "response_discarded");
        var ambiguous = new[] { "destination", "method", "path" }.Any(key => Values(events, key).Length != 1 || events.Any(e => Text(e.Data, key) is null));
        var start = ingress.Length == 1 ? Time(ingress[0].Data) : null;
        var end = finish.Length == 1 ? Time(finish[0].Data) : null;
        var bounds = start.HasValue && end.HasValue && start <= end && events.All(e => Time(e.Data) is { } time && time >= start && time <= end);
        request.Sequence = ingress.Length == 0 || finish.Length == 0 || responseMissing || unmatchedSend && !interrupted ? "incomplete" :
            damaged || ingress.Length != 1 || finish.Length != 1 || unknownEvent || ambiguous || !bounds || unspecifiedCopy || noOutcome ? "unknown" : interrupted ? "interrupted" : "bounded";
        request.Summary = new
        {
            requestId = request.Id, firstLine = request.First, lastLine = events[^1].Line, eventCount = events.Length,
            destinations = Values(events, "destination").Take(20).ToArray(), methods = Values(events, "method").Take(20).ToArray(),
            paths = Values(events, "path").Take(20).ToArray(), faultIds = faults.Take(20).ToArray(),
            summaryTruncated = new[] { "destination", "method", "path", "faultId", "event" }.Any(k => Values(events, k).Length > 20),
            ingressAtUtc = ingress.Length == 1 ? Text(ingress[0].Data, "atUtc") : null,
            finishAtUtc = finish.Length == 1 ? Text(finish[0].Data, "atUtc") : null,
            durationMilliseconds = bounds && ingress.Length == 1 && finish.Length == 1 ? (decimal?)((end!.Value - start!.Value).Ticks / 10000m) : null,
            sequence = request.Sequence, applications = applications.Take(20).ToArray(), missingRuleEvents = missingRule,
            counts = events.GroupBy(e => Text(e.Data, "event")!).Where(g => g.Key is "ingress" or "forward" or "upstream_response" or "proxy_response" or "response_discarded" or "cancelled" or "transport_error" or "finish").ToDictionary(g => g.Key, g => g.Count()),
            responses = events.Where(e => Text(e.Data, "event") is "upstream_response" or "proxy_response" or "response_discarded")
                .GroupBy(e => new { origin = Text(e.Data, "event"), status = Number(e.Data, "status") }).Select(g => new { g.Key.origin, g.Key.status, count = g.Count() }).Take(20).ToArray(),
            responseVariants = events.Where(e => Text(e.Data, "event") is "upstream_response" or "proxy_response" or "response_discarded").Select(e => (Text(e.Data, "event"), Number(e.Data, "status"))).Distinct().Count()
        };
    }

    // All event predicates must hold on the same event. Request matches retain the whole group.
    internal static bool Matches(EvidenceLine entry, TrafficQuery q, Request? request)
    {
        var row = entry.Data; var status = Number(row, "status"); var fault = Text(row, "faultId");
        return (q.RequestId is null || Id(row) == q.RequestId) && (q.Destination is null || Text(row, "destination") == q.Destination) &&
            (q.Method is null || Text(row, "method") == q.Method) && (q.Path is null || Text(row, "path")?.Contains(q.Path, StringComparison.Ordinal) == true) &&
            (q.Event is null || Text(row, "event") == q.Event) && (q.FaultId is null || fault == q.FaultId) && (!q.FaultsOnly || !string.IsNullOrEmpty(fault)) &&
            (!q.ErrorsOnly || status is >= 400 and <= 599) && (q.Status is null || status.HasValue && (q.Status.EndsWith("xx", StringComparison.Ordinal) ? status / 100 == q.Status[0] - '0' : status.ToString() == q.Status)) &&
            (!q.AppliedOnly || fault is not null && request?.Applied.Contains(fault) == true) && (!q.IncompleteOnly || request?.Sequence == "incomplete");
    }
}
