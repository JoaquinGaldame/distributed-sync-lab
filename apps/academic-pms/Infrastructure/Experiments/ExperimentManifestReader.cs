using System.Text.Json;
using System.Text.Json.Nodes;
using AcademicPms.Application.Experiments;
using Microsoft.Data.Sqlite;

namespace AcademicPms.Infrastructure.Experiments;

internal sealed class ExperimentManifestReader(ExperimentEvidenceStore store, ExperimentResultsOptions limits)
{
    public async Task BuildAsync(string key, SqliteConnection db, CancellationToken ct)
    {
        var run = new JsonObject(); var metrics = new JsonObject(); var issues = new List<EvidenceIssue>();
        var sampleCount = 0; var phaseCount = 0; var operations = 0;
        var phaseOrdinal = -1; var phase = new JsonObject();
        void FlushPhase()
        {
            if (phaseOrdinal < 0) return;
            Insert(db, "phases", 0, phaseOrdinal, JsonSerializer.SerializeToElement(phase)); phaseCount++;
        }
        await Read("run.json", run, (parts, value) =>
        {
            if (parts[0] == "sample" && parts.Length == 2)
            { Insert(db, "sample", 0, int.Parse(parts[1]), value, Text(value, "id"), sort: SampleSort(value)); sampleCount++; }
            else if (parts[0] == "phases" && parts.Length >= 3)
            {
                var ordinal = int.Parse(parts[1]);
                if (phaseOrdinal != ordinal) { FlushPhase(); phaseOrdinal = ordinal; phase = new JsonObject(); }
                if (parts.Length == 3) phase[parts[2]] = JsonNode.Parse(value.GetRawText());
                else if (parts.Length == 4 && parts[2] is "expected" or "mutations")
                {
                    var source = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("source", out var snapshot) ? snapshot : default;
                    var propertyId = Text(value, "propertyId") ?? (source.ValueKind == JsonValueKind.Object && source.TryGetProperty("content", out var content) ? Text(content, "propertyId") : null);
                    var destination = Text(value, "destination") ?? (source.ValueKind == JsonValueKind.Object && source.TryGetProperty("publication", out var publication) ? Text(publication, "channelCode") : null);
                    Insert(db, parts[2], ordinal + 1, int.Parse(parts[3]), value, propertyId, destination);
                    var countKey = parts[2] == "expected" ? "expectedCount" : "confirmationCount";
                    phase[countKey] = (phase[countKey]?.GetValue<int>() ?? 0) + 1;
                    if (parts[2] == "mutations" && Text(value, "confirmedAtUtc") is { } time)
                    {
                        var first = phase["firstConfirmedAtUtc"]?.GetValue<string>(); var last = phase["lastConfirmedAtUtc"]?.GetValue<string>();
                        if (first is null || DateTimeOffset.Parse(time) < DateTimeOffset.Parse(first)) phase["firstConfirmedAtUtc"] = time;
                        if (last is null || DateTimeOffset.Parse(time) > DateTimeOffset.Parse(last)) phase["lastConfirmedAtUtc"] = time;
                    }
                }
            }
        });
        if (run.Count > 0) FlushPhase();
        else { sampleCount = 0; phaseCount = 0; }
        if (string.IsNullOrWhiteSpace(run["id"]?.GetValue<string>())) issues.Add(new("run.json", "run_identity_unavailable", "No se pudo validar la identidad de la corrida."));
        await Read("metrics.json", metrics, (parts, value) =>
        {
            if (parts.Length == 2)
            { Insert(db, parts[0], 0, int.Parse(parts[1]), value, Text(value, "propertyId"), Text(value, "destination"), Text(value, "outcome")); if (parts[0] == "operations") operations++; }
        });
        if (metrics.Count > 0)
        {
            if (run["id"] is null) { metrics.Clear(); issues.Add(new("metrics.json", "metrics_identity_unverified", "No se puede vincular metrics.json sin una identidad validada de run.json.")); }
            else if (metrics["id"]?.GetValue<string>() != run["id"]?.GetValue<string>())
            { metrics.Clear(); issues.Add(new("metrics.json", "metrics_id_mismatch", "El ID de metrics.json difiere del ID validado de run.json.")); }
            else foreach (var field in new[] { "status", "strategy" })
                if (!JsonNode.DeepEquals(run[field], metrics[field])) issues.Add(new("metrics.json", "metrics_inconsistent", $"{field} difiere de run.json."));
        }
        ExperimentIndexService.Meta(db, "summary", new { run = run.Count > 0 && run["id"] is not null ? run : null,
            metrics = metrics.Count > 0 ? metrics : null, sampleCount, phaseCount, operationCount = operations, issues });

        async Task Read(string name, JsonObject root, Action<string[], JsonElement> item)
        {
            try
            {
                var path = store.PathFor(key, name); await using var stream = ExperimentEvidenceStore.Open(path);
                await StreamingEvidenceJson.ReadAsync(stream, limits.MaxRecordBytes, limits.MaxDepth, path =>
                {
                    var p = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length == 1) return p[0] is not ("sample" or "phases" or "finalObservation" or "operations" or "faults" or "journalOutcomes");
                    return p[0] switch
                    {
                        "sample" or "operations" or "faults" or "journalOutcomes" => p.Length == 2,
                        "phases" => p.Length == 3 && p[2] is not ("expected" or "mutations") || p.Length == 4 && p[2] is "expected" or "mutations",
                        _ => false
                    };
                }, (path, value) =>
                {
                    var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 1) root[parts[0]] = JsonNode.Parse(value.GetRawText()); else item(parts, value);
                }, ct, limits.MaxTokenBytes);
            }
            catch (Exception e) when (e is JsonException || e is ExperimentResultsException { Status: 404 })
            {
                root.Clear();
                // Never expose records from a JSON that did not validate through EOF.
                if (name == "run.json") ExperimentIndexService.Execute(db, "DELETE FROM records WHERE collection IN ('sample','phases','expected','mutations')");
                else ExperimentIndexService.Execute(db, "DELETE FROM records WHERE collection IN ('operations','faults','journalOutcomes')");
                issues.Add(new(name, e is JsonException ? "invalid_json" : "missing_file", e is JsonException ? "El JSON original es inválido o está incompleto." : "Archivo faltante."));
            }
        }
    }

    internal static string? Text(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field)
        ? field.ValueKind == JsonValueKind.String ? field.GetString() : field.ValueKind == JsonValueKind.Number ? field.GetRawText() : null : null;
    private static string SampleSort(JsonElement value) => string.Join("/", new[] { "id", "resourceId", "rateId" }
        .Select(key => string.Concat((Text(value, key) ?? "").Select(character => ((int)character).ToString("x4")))));
    internal static void Insert(SqliteConnection db, string collection, int phase, int ordinal, JsonElement value,
        string? pid = null, string? destination = null, string? outcome = null, string? sort = null) => ExperimentIndexService.Execute(db,
        "INSERT INTO records VALUES($c,$p,$o,$d,$id,$dest,$outcome,$sort)", ("$c", collection), ("$p", phase), ("$o", ordinal),
        ("$d", value.GetRawText()), ("$id", pid), ("$dest", destination), ("$outcome", outcome), ("$sort", sort));
}
