using System.Text;
using System.Text.Json;
using AcademicPms.Application.Experiments;
using Microsoft.Data.Sqlite;
using T = AcademicPms.Infrastructure.Experiments.TrafficProjection;

namespace AcademicPms.Infrastructure.Experiments;

public sealed partial class ExperimentResultsReader
{
    private static void ValidateTraffic(TrafficQuery q)
    {
        if (q.Projection is not ("requests" or "events") || q.AfterLine < 0 || q.Limit is < 1 or > 100 ||
            q.Destination is not (null or "ota-a" or "ota-b") || q.RequestId is { Length: > 256 } ||
            q.Method is { Length: > 64 } || q.Path is { Length: > 8192 } || q.Event is { Length: > 256 } || q.FaultId is { Length: > 256 } ||
            q.Status is not null && !System.Text.RegularExpressions.Regex.IsMatch(q.Status, @"\A(?:[1-5]\d{2}|[1-5]xx)\z")) throw InvalidQuery();
    }
    private static string TrafficWhere(SqliteCommand command, TrafficQuery q)
    {
        var clauses = new List<string>();
        void Add(string sql, string name, object? value) { if (value is null) return; clauses.Add(sql); command.Parameters.AddWithValue(name, value); }
        Add("e.requestId=$id", "$id", q.RequestId); Add("e.destination=$dest", "$dest", q.Destination);
        Add("e.method=$method", "$method", q.Method); Add("instr(e.path,$path)>0", "$path", q.Path);
        Add("e.event=$event", "$event", q.Event); Add("e.faultId=$fault", "$fault", q.FaultId);
        if (q.FaultsOnly) clauses.Add("e.faultId IS NOT NULL AND e.faultId<>''");
        if (q.ErrorsOnly) clauses.Add("e.status BETWEEN 400 AND 599");
        if (q.IncompleteOnly) clauses.Add("r.sequence='incomplete'");
        if (q.AppliedOnly) clauses.Add("EXISTS(SELECT 1 FROM json_each(r.applied) a WHERE a.value=e.faultId)");
        if (q.Status is not null) Add(q.Status.EndsWith("xx", StringComparison.Ordinal) ? "e.status/100=$status" : "e.status=$status", "$status", int.Parse(q.Status.EndsWith("xx", StringComparison.Ordinal) ? q.Status[..1] : q.Status));
        return clauses.Count == 0 ? "1=1" : string.Join(" AND ", clauses);
    }
    private static long Scalar(SqliteConnection db, string sql)
    { using var cmd = db.CreateCommand(); cmd.CommandText = sql; return (long)cmd.ExecuteScalar()!; }
    private static string[] TrafficValues(SqliteConnection db, string field)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = $"SELECT DISTINCT {field} FROM events WHERE {field} IS NOT NULL ORDER BY {field} LIMIT 200";
        using var reader = cmd.ExecuteReader(); var values = new List<string>(); while (reader.Read()) values.Add(reader.GetString(0)); return values.ToArray();
    }
    public Task<object> ReadTrafficAsync(string runKey, TrafficQuery q, CancellationToken ct)
    {
        ValidateTraffic(q);
        _ = EvidencePath(runKey, "traffic.jsonl");
        var revision = index.Revision(runKey, "traffic");
        using var db = index.OpenReady(runKey, "traffic", q.Revision);
        using var command = db.CreateCommand(); var where = TrafficWhere(command, q);
        var source = q.Projection == "requests" ? "requests r WHERE EXISTS(SELECT 1 FROM events e WHERE e.requestId=r.id AND " + where + ")" : "events e LEFT JOIN requests r ON r.id=e.requestId WHERE " + where;
        command.CommandText = "SELECT COUNT(*) FROM " + source; var matched = (long)command.ExecuteScalar()!;
        command.CommandText = q.Projection == "requests" ? "SELECT r.first,r.summary FROM " + source + " AND r.first>$after ORDER BY r.first LIMIT $limit" : "SELECT e.line,e.data FROM " + source + " AND e.line>$after ORDER BY e.line LIMIT $limit";
        command.Parameters.AddWithValue("$after", q.AfterLine); command.Parameters.AddWithValue("$limit", q.Limit + 1);
        var entries = new List<EvidenceLine>(); var more = false; var bytes = 4096;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested(); var raw = reader.GetString(1); var size = Encoding.UTF8.GetByteCount(raw) + 64;
                if (entries.Count == q.Limit || bytes + size > ResultsOptions.MaxResponseBytes)
                { if (entries.Count == 0) throw StreamingEvidenceJson.Limit(); more = true; break; }
                using var doc = JsonDocument.Parse(raw); entries.Add(new(reader.GetInt64(0), doc.RootElement.Clone())); bytes += size;
            }
        }
        var stats = ExperimentIndexService.ReadMeta(db, "stats");
        if (revision != index.Revision(runKey, "traffic")) throw Changed();
        var result = new { entries, issues = stats.GetProperty("issues"), issueCount = stats.GetProperty("issues").GetArrayLength(),
            fileRevision = revision, continuation = more ? "matches" : "end", hasMore = more, nextAfterLine = more ? (long?)entries[^1].Line : null,
            scannedLines = stats.GetProperty("scanned"), validRecords = Scalar(db, "SELECT COUNT(*) FROM events"), invalidRecords = stats.GetProperty("invalid"),
            totalEvents = Scalar(db, "SELECT COUNT(*) FROM events"), totalRequests = Scalar(db, "SELECT COUNT(*) FROM requests"), matched,
            methods = TrafficValues(db, "method"), events = TrafficValues(db, "event"), faultIds = TrafficValues(db, "faultId") };
        if (JsonSerializer.SerializeToUtf8Bytes(result, T.Json).Length > ResultsOptions.MaxResponseBytes) throw StreamingEvidenceJson.Limit();
        return Task.FromResult<object>(result);
    }
    public Task<object> ReadTrafficRequestAsync(string runKey, string requestId, string? revision, int offset, int limit, CancellationToken ct)
    {
        if (requestId.Length is < 1 or > 256 || offset < 0 || limit is < 1 or > 100) throw InvalidQuery();
        _ = EvidencePath(runKey, "traffic.jsonl");
        var current = index.Revision(runKey, "traffic"); using var db = index.OpenReady(runKey, "traffic", revision);
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT summary FROM requests WHERE id=$id"; cmd.Parameters.AddWithValue("$id", requestId);
        var raw = cmd.ExecuteScalar() as string; JsonElement? summary = raw is null ? null : JsonSerializer.Deserialize<JsonElement>(raw);
        var request = ExperimentTrafficIndex.LoadRequest(db, requestId, ResultsOptions.MaxRecordBytes);
        var entries = request.Events.OrderBy(e => T.Time(e.Data) ?? DateTimeOffset.MaxValue).ThenBy(e => e.Line).Skip(offset).Take(limit).ToArray();
        ct.ThrowIfCancellationRequested();
        var result = new { kind = summary.HasValue ? "valid" : "missing", fileRevision = current, summary, entries, totalEvents = request.Events.Length, offset,
            hasMore = offset + entries.Length < request.Events.Length, scannedLines = ExperimentIndexService.ReadMeta(db, "stats").GetProperty("scanned"), issues = Array.Empty<EvidenceIssue>(), issueCount = 0 };
        if (JsonSerializer.SerializeToUtf8Bytes(result, T.Json).Length > ResultsOptions.MaxResponseBytes) throw StreamingEvidenceJson.Limit();
        if (current != index.Revision(runKey, "traffic")) throw Changed();
        return Task.FromResult<object>(result);
    }
    public Task<object> ReadTrafficLineAsync(string runKey, long line, TrafficQuery q, CancellationToken ct)
    {
        ValidateTraffic(q); if (line < 1) throw InvalidQuery();
        _ = EvidencePath(runKey, "traffic.jsonl");
        var revision = index.Revision(runKey, "traffic"); using var db = index.OpenReady(runKey, "traffic", q.Revision);
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT data FROM events WHERE line=$line"; cmd.Parameters.AddWithValue("$line", line);
        var raw = cmd.ExecuteScalar() as string; JsonElement? data = raw is null ? null : JsonSerializer.Deserialize<JsonElement>(raw);
        var stats = ExperimentIndexService.ReadMeta(db, "stats"); var scanned = stats.GetProperty("scanned").GetInt64();
        using var match = db.CreateCommand(); var where = TrafficWhere(match, q); match.Parameters.AddWithValue("$line", line);
        match.CommandText = "SELECT COUNT(*) FROM events e LEFT JOIN requests r ON r.id=e.requestId WHERE e.line=$line AND " + where;
        var excluded = data.HasValue && (long)match.ExecuteScalar()! == 0;
        var kind = data.HasValue ? "valid" : line > scanned ? "missing" : "invalid";
        ct.ThrowIfCancellationRequested();
        var result = new { kind, line, fileRevision = revision, scannedLines = scanned, data, excluded };
        if (JsonSerializer.SerializeToUtf8Bytes(result, T.Json).Length > ResultsOptions.MaxResponseBytes) throw StreamingEvidenceJson.Limit();
        if (revision != index.Revision(runKey, "traffic")) throw Changed();
        return Task.FromResult<object>(result);
    }
}
