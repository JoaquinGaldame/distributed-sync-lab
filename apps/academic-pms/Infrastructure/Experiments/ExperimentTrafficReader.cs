using System.Text.Json;
using AcademicPms.Application.Experiments;
using T = AcademicPms.Infrastructure.Experiments.TrafficProjection;

namespace AcademicPms.Infrastructure.Experiments;

public sealed partial class ExperimentResultsReader
{
    // One bounded, process-local snapshot. No files, database, or persistent index.
    // The gate prevents duplicate builds; cancellation never exposes a partial group.
    private static readonly SemaphoreSlim TrafficGate = new(1, 1);
    private static TrafficSnapshot? trafficSnapshot;
    private sealed class TrafficSnapshot(string key, string revision, JsonElement? run)
    {
        public string Key { get; } = key;
        public string Revision { get; } = revision;
        public JsonElement? Run { get; } = run;
        public long Scanned { get; set; }
        public bool Complete { get; set; }
        public DateTimeOffset Used { get; set; } = DateTimeOffset.UtcNow;
        public List<EvidenceLine> Entries { get; } = [];
        public List<EvidenceIssue> Issues { get; } = [];
        public Dictionary<string, T.Request> Requests { get; } = new(StringComparer.Ordinal);
    }

    private static ExperimentResultsException TrafficLimit() => new(413, "experiment_traffic_limit",
        "La consulta agrupada admite hasta 32 MiB, 50000 líneas y 65536 caracteres por línea. Descargá el archivo original para investigar evidencia mayor.");

    private static void ValidateTraffic(TrafficQuery q)
    {
        if (q.Projection is not ("requests" or "events") || q.AfterLine < 0 || q.Limit is < 1 or > 100 ||
            q.Destination is not (null or "ota-a" or "ota-b") || q.RequestId is { Length: > 256 } ||
            q.Method is { Length: > 64 } || q.Path is { Length: > 8192 } || q.Event is { Length: > 256 } || q.FaultId is { Length: > 256 } ||
            q.Status is not null && !System.Text.RegularExpressions.Regex.IsMatch(q.Status, @"\A(?:[1-5]\d{2}|[1-5]xx)\z")) throw InvalidQuery();
    }

    // Caller holds TrafficGate until the response is constructed. Cache keys also
    // include run.json because the interpretation of fault kinds depends on it.
    private async Task<TrafficSnapshot> TrafficAsync(string runKey, string? revision, CancellationToken ct)
    {
        var path = EvidencePath(runKey, "traffic.jsonl"); var stamp = Stamp(path);
        if (stamp.Size > Math.Min(ResultsOptions.MaxJsonlBytes, 32L * 1024 * 1024)) throw TrafficLimit();
        var runPath = EvidencePath(runKey, "run.json"); var runStamp = Stamp(runPath);
        var combined = $"{stamp.Revision}:{runStamp.Revision}";
        if (revision is not null && revision != combined) throw Changed();
        var key = $"{path}:{combined}";
        if (trafficSnapshot is null || trafficSnapshot.Key != key || DateTimeOffset.UtcNow - trafficSnapshot.Used > TimeSpan.FromMinutes(2))
        {
            var issues = new List<EvidenceIssue>();
            var run = await ReadObjectAsync(DirectoryPath(runKey), "run.json", issues, ct);
            trafficSnapshot = new(key, combined, run);
            trafficSnapshot.Issues.AddRange(issues);
        }
        var snapshot = trafficSnapshot;
        snapshot.Used = DateTimeOffset.UtcNow;
        if (!snapshot.Complete)
        {
            using var reader = new StreamReader(Open(path));
            for (long skipped = 0; skipped < snapshot.Scanned; skipped++)
                if (await reader.ReadLineAsync(ct) is null) throw Changed();
            var count = 0;
            while (count++ < Math.Max(1, ResultsOptions.MaxScanLines))
            {
                var text = await reader.ReadLineAsync(ct);
                if (text is null) { snapshot.Complete = true; break; }
                if (snapshot.Scanned >= 50000 || text.Length > 65536) { trafficSnapshot = null; throw TrafficLimit(); }
                snapshot.Scanned++;
                if (string.IsNullOrWhiteSpace(text)) continue;
                try
                {
                    using var document = JsonDocument.Parse(text);
                    if (!T.Valid(document.RootElement)) throw new JsonException();
                    var entry = new EvidenceLine(snapshot.Scanned, document.RootElement.Clone());
                    snapshot.Entries.Add(entry);
                    if (string.IsNullOrEmpty(T.Id(entry.Data))) snapshot.Issues.Add(new("traffic.jsonl", "missing_request_id", "Evento sin requestId; disponible solo en Eventos.", entry.Line));
                }
                catch (JsonException) { snapshot.Issues.Add(new("traffic.jsonl", "invalid_line", "Registro inválido o incompleto; se omitió.", snapshot.Scanned)); }
            }
            if (!snapshot.Complete) snapshot.Complete = await reader.ReadLineAsync(ct) is null;
            if (snapshot.Complete)
            {
                var overtaken = T.OvertakenForwards(snapshot.Entries, ct);
                foreach (var group in snapshot.Entries.Where(e => !string.IsNullOrEmpty(T.Id(e.Data))).GroupBy(e => T.Id(e.Data)!))
                {
                    ct.ThrowIfCancellationRequested();
                    var request = new T.Request(group.Key, group.ToArray());
                    T.Describe(request, snapshot.Run, overtaken, snapshot.Issues.Count > 0);
                    snapshot.Requests.Add(group.Key, request);
                }
            }
        }
        if (Stamp(path).Revision != stamp.Revision || Stamp(runPath).Revision != runStamp.Revision) { trafficSnapshot = null; throw Changed(); }
        return snapshot;
    }

    public async Task<object> ReadTrafficAsync(string runKey, TrafficQuery q, CancellationToken ct)
    {
        ValidateTraffic(q);
        await TrafficGate.WaitAsync(ct);
        try
        {
            var s = await TrafficAsync(runKey, q.Revision, ct);
            var requests = s.Complete && q.Projection == "requests" ? s.Requests.Values.Where(r => r.Events.Any(e => T.Matches(e, q, r))).OrderBy(r => r.First).ToArray() : [];
            var events = s.Complete && q.Projection == "events" ? s.Entries.Where(e => T.Matches(e, q, s.Requests.GetValueOrDefault(T.Id(e.Data) ?? ""))).ToArray() : [];
            var matched = q.Projection == "requests" ? requests.Length : events.Length;
            // Serialize only this page of summaries, never every matching group.
            var candidates = q.Projection == "requests" ? requests.Where(r => r.First > q.AfterLine).Take(q.Limit + 1)
                .Select(r => new EvidenceLine(r.First, JsonSerializer.SerializeToElement(r.Summary, T.Json))).ToArray() : events.Where(e => e.Line > q.AfterLine).Take(q.Limit + 1).ToArray();
            var entries = candidates.Take(q.Limit).ToArray();
            var more = candidates.Length > entries.Length;
            return new
            {
                entries, issues = s.Issues.Take(100).ToArray(), issueCount = s.Issues.Count,
                fileRevision = s.Revision, continuation = !s.Complete ? "scan-limit" : more ? "matches" : "end",
                hasMore = !s.Complete || more, nextAfterLine = !s.Complete ? (long?)q.AfterLine : more ? entries[^1].Line : null,
                scannedLines = s.Scanned, validRecords = s.Entries.Count, invalidRecords = s.Issues.Count(i => i.Code == "invalid_line"),
                totalEvents = s.Complete ? (int?)s.Entries.Count : null, totalRequests = s.Complete ? (int?)s.Requests.Count : null,
                matched = s.Complete ? (int?)matched : null,
                methods = T.Values(s.Entries, "method").Take(200).ToArray(), events = T.Values(s.Entries, "event").Take(200).ToArray(), faultIds = T.Values(s.Entries, "faultId").Take(200).ToArray()
            };
        }
        catch { trafficSnapshot = null; throw; }
        finally { TrafficGate.Release(); }
    }

    public async Task<object> ReadTrafficRequestAsync(string runKey, string requestId, string? revision, int offset, int limit, CancellationToken ct)
    {
        if (requestId.Length is < 1 or > 256 || offset < 0 || limit is < 1 or > 100) throw InvalidQuery();
        await TrafficGate.WaitAsync(ct);
        try
        {
            var s = await TrafficAsync(runKey, revision, ct);
            var request = s.Requests.GetValueOrDefault(requestId);
            // Sort by the original instant (100ns precision), preserving physical order for ties.
            var ordered = request?.Events.OrderBy(e => T.Time(e.Data) ?? DateTimeOffset.MaxValue).ThenBy(e => e.Line).ToArray() ?? [];
            return new { kind = !s.Complete ? "scan-limit" : request is null ? "missing" : "valid", fileRevision = s.Revision,
                scannedLines = s.Scanned, summary = request?.Summary, entries = ordered.Skip(offset).Take(limit).ToArray(),
                totalEvents = ordered.Length, offset, hasMore = offset + limit < ordered.Length,
                issues = s.Issues.Take(100).ToArray(), issueCount = s.Issues.Count };
        }
        catch { trafficSnapshot = null; throw; }
        finally { TrafficGate.Release(); }
    }

    public async Task<object> ReadTrafficLineAsync(string runKey, long line, TrafficQuery q, CancellationToken ct)
    {
        ValidateTraffic(q);
        if (line < 1) throw InvalidQuery();
        await TrafficGate.WaitAsync(ct);
        try
        {
            var s = await TrafficAsync(runKey, q.Revision, ct);
            var entry = s.Entries.FirstOrDefault(e => e.Line == line);
            var kind = !s.Complete ? "scan-limit" : line > s.Scanned ? "missing" : entry is not null ? "valid" : s.Issues.Any(i => i.Code == "invalid_line" && i.Line == line) ? "invalid" : "empty";
            return new { kind, line, fileRevision = s.Revision, scannedLines = s.Scanned, data = entry?.Data,
                excluded = entry is not null && !T.Matches(entry, q, s.Requests.GetValueOrDefault(T.Id(entry.Data) ?? "")) };
        }
        catch { trafficSnapshot = null; throw; }
        finally { TrafficGate.Release(); }
    }
}
