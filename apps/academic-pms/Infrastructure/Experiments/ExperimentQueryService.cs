using System.Text;
using System.Text.Json;
using AcademicPms.Application.Experiments;
using Microsoft.Data.Sqlite;

namespace AcademicPms.Infrastructure.Experiments;

public sealed class ExperimentQueryService(ExperimentEvidenceStore store, ExperimentIndexService index)
{
    private static readonly string[] Collections = ["sample", "phases", "operations", "mutations", "expected", "faults", "journalOutcomes"];
    public Task<ExperimentOverview> SummaryAsync(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var state = index.Ensure(key, "manifest");
        JsonElement? run = null; JsonElement? metrics = null; var sample = 0; var phases = 0; var operations = 0;
        EvidenceIssue[] issues = [];
        if (state.Status == "ready")
        {
            using var db = index.OpenReady(key, "manifest", state.Revision);
            var data = ExperimentIndexService.ReadMeta(db, "summary");
            run = Object(data.GetProperty("run")); metrics = Object(data.GetProperty("metrics"));
            sample = data.GetProperty("sampleCount").GetInt32(); phases = data.GetProperty("phaseCount").GetInt32(); operations = data.GetProperty("operationCount").GetInt32();
            issues = JsonSerializer.Deserialize<EvidenceIssue[]>(data.GetProperty("issues"), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
            if (Encoding.UTF8.GetByteCount(data.GetRawText()) > index.Limits.MaxResponseBytes) throw StreamingEvidenceJson.Limit();
        }
        else if (state.Status == "failed") issues = [new("run.json", state.Code ?? "experiment_index_failed", state.Message ?? "No se pudo preparar el índice.")];
        if (index.Revision(key, "manifest") != state.Revision) throw ExperimentEvidenceStore.Changed();
        return Task.FromResult(new ExperimentOverview(key, run, metrics, sample, phases, operations, state.Revision, state, store.Inventory(key), issues));
    }

    public async Task<ExperimentCatalogPage> ListAsync(int page, int limit, CancellationToken ct)
    {
        if (page is < 1 or > 100000 || limit is < 1 or > 100) throw ExperimentEvidenceStore.Invalid();
        var dirs = new DirectoryInfo(store.Root()).EnumerateDirectories().Where(d => ExperimentEvidenceStore.ValidKey(d.Name) && (d.Attributes & FileAttributes.ReparsePoint) == 0)
            .OrderBy(d => d.Name, StringComparer.Ordinal).ToArray();
        var items = new List<ExperimentRunSummary>();
        foreach (var dir in dirs.Skip((page - 1) * limit).Take(limit))
        {
            try
            {
                var data = await SummaryAsync(dir.Name, ct); var processing = (ExperimentIndexService.State)data.Processing;
                items.Add(new(dir.Name, Text(data.Run, "id"), Text(data.Run, "strategy"), data.Run is { } r && r.TryGetProperty("scenario", out var scenario) ? Text(scenario, "name") : null,
                    Text(data.Run, "status"), Text(data.Run, "createdAtUtc"), data.Run.HasValue ? data.SampleCount : null, data.Run.HasValue ? data.PhaseCount : null,
                    data.Metrics.HasValue, data.Evidence, data.Issues, processing.Status));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ExperimentResultsException)
            { items.Add(new(dir.Name, null, null, null, null, null, null, null, false, [], [new(dir.Name, "run_unavailable", "No se pudo consultar esta carpeta. Actualizá para reintentar.")], "failed")); }
        }
        return new(items.ToArray(), page, limit, (long)page * limit < dirs.Length, []);
    }

    public Task<ExperimentCollectionPage> PageAsync(string key, string collection, int phase, ExperimentCollectionQuery q, CancellationToken ct)
    {
        if (!Collections.Contains(collection) || q.Limit is < 1 or > 100 || phase < 0 || q.Phase is < 1 ||
            q.Destination is not (null or "ota-a" or "ota-b") || q.PropertyId is { Length: > 256 } || q.Search is { Length: > 256 } || q.Outcome is { Length: > 64 }) throw ExperimentEvidenceStore.Invalid();
        var revision = index.Revision(key, "manifest");
        if (q.Revision is not null && q.Revision != revision) throw ExperimentEvidenceStore.Changed();
        var signature = JsonSerializer.Serialize(new { key, collection, phase, q.Phase, q.PropertyId, q.Destination, q.Outcome, q.Search, revision });
        long offset = 0;
        if (q.Cursor is not null)
        {
            try
            {
                if (q.Cursor.Length > 8192) throw new FormatException();
                using var doc = JsonDocument.Parse(Convert.FromBase64String(q.Cursor));
                if (doc.RootElement.GetProperty("signature").GetString() != signature) throw ExperimentEvidenceStore.Changed();
                offset = doc.RootElement.GetProperty("offset").GetInt64();
                if (offset < 0) throw new FormatException();
            }
            catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException or InvalidOperationException) { throw ExperimentEvidenceStore.Invalid(); }
        }
        using var db = index.OpenReady(key, "manifest", revision);
        var summary = ExperimentIndexService.ReadMeta(db, "summary");
        if ((collection is "operations" or "faults" or "journalOutcomes") && summary.GetProperty("metrics").ValueKind != JsonValueKind.Object)
            throw new ExperimentResultsException(409, "metrics_identity_unverified", "Las métricas no tienen una identidad vinculada válida.");
        if (summary.GetProperty("run").ValueKind != JsonValueKind.Object) throw new ExperimentResultsException(409, "run_identity_unavailable", "La corrida no tiene una identidad validada.");
        using var command = db.CreateCommand();
        var where = "collection=$collection AND phase=$phase";
        command.Parameters.AddWithValue("$collection", collection); command.Parameters.AddWithValue("$phase", phase);
        void Filter(string sql, string name, object? value) { if (value is null) return; where += " AND " + sql; command.Parameters.AddWithValue(name, value); }
        Filter("pid=$pid", "$pid", q.PropertyId); Filter("destination=$destination", "$destination", q.Destination);
        Filter("outcome=$outcome", "$outcome", q.Outcome); Filter("instr(pid,$search)>0", "$search", q.Search);
        Filter("json_extract(data,'$.phase')=$operationPhase", "$operationPhase", q.Phase);
        command.CommandText = "SELECT COUNT(*) FROM records WHERE " + where;
        var total = (long)command.ExecuteScalar()!;
        command.CommandText = "SELECT ordinal,data FROM records WHERE " + where + (collection == "sample" ? " ORDER BY sortkey COLLATE BINARY,ordinal" : " ORDER BY ordinal") + " LIMIT $limit OFFSET $offset";
        command.Parameters.AddWithValue("$limit", q.Limit + 1); command.Parameters.AddWithValue("$offset", offset);
        var items = new List<ExperimentCollectionItem>(); var bytes = 2048;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var raw = reader.GetString(1); var size = Encoding.UTF8.GetByteCount(raw) + 64;
                if (items.Count == q.Limit || bytes + size > index.Limits.MaxResponseBytes)
                { if (items.Count == 0) throw StreamingEvidenceJson.Limit(); break; }
                using var doc = JsonDocument.Parse(raw); items.Add(new(reader.GetInt64(0), doc.RootElement.Clone())); bytes += size;
            }
        }
        var more = offset + items.Count < total;
        var cursor = more ? Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { signature, offset = offset + items.Count })) : null;
        if (index.Revision(key, "manifest") != revision) throw ExperimentEvidenceStore.Changed();
        var result = new ExperimentCollectionPage(items.ToArray(), revision, cursor, more, total, []);
        if (JsonSerializer.SerializeToUtf8Bytes(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)).Length > index.Limits.MaxResponseBytes) throw StreamingEvidenceJson.Limit();
        return Task.FromResult(result);
    }
    private static JsonElement? Object(JsonElement value) => value.ValueKind == JsonValueKind.Object ? value : null;
    private static string? Text(JsonElement? value, string key) => value is { } row ? ExperimentManifestReader.Text(row, key) : null;
}
