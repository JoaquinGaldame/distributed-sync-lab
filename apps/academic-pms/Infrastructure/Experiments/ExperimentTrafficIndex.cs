using System.Numerics;
using System.Text.Json;
using AcademicPms.Application.Experiments;
using Microsoft.Data.Sqlite;
using T = AcademicPms.Infrastructure.Experiments.TrafficProjection;

namespace AcademicPms.Infrastructure.Experiments;

internal static class ExperimentTrafficIndex
{
    internal static async Task BuildAsync(string key, ExperimentEvidenceStore store, ExperimentIndexService index,
        SqliteConnection db, Action<long> progress, CancellationToken ct)
    {
        ExperimentIndexService.Execute(db, "CREATE TABLE events(line INTEGER PRIMARY KEY,data TEXT,requestId TEXT,event TEXT,destination TEXT,method TEXT,path TEXT,status INTEGER,faultId TEXT,ticks INTEGER); CREATE INDEX event_request ON events(requestId,line); CREATE TABLE requests(id TEXT PRIMARY KEY,first INTEGER NOT NULL,summary TEXT NOT NULL,sequence TEXT,applied TEXT); CREATE INDEX request_first ON requests(first); CREATE TABLE overtaken(line INTEGER PRIMARY KEY);");
        long scanned = 0; long invalid = 0; var issues = new List<EvidenceIssue>();
        await foreach (var line in ExperimentLineIndex.Lines(store.PathFor(key, "traffic.jsonl"), index.Limits.MaxRecordBytes, ct))
        {
            var text = ExperimentLineIndex.Text(line.Bytes, line.Number);
            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = index.Limits.MaxDepth }); var row = doc.RootElement;
                    if (!T.Valid(row)) throw new JsonException();
                    ExperimentIndexService.Execute(db, "INSERT INTO events VALUES($l,$d,$id,$e,$dest,$m,$p,$s,$f,$t)",
                        ("$l", line.Number), ("$d", row.GetRawText()), ("$id", T.Id(row)), ("$e", T.Text(row, "event")),
                        ("$dest", T.Text(row, "destination")), ("$m", T.Text(row, "method")), ("$p", T.Text(row, "path")),
                        ("$s", T.Number(row, "status")), ("$f", T.Text(row, "faultId")), ("$t", T.Time(row)?.UtcTicks));
                    if (string.IsNullOrEmpty(T.Id(row)) && issues.Count < 100) issues.Add(new("traffic.jsonl", "missing_request_id", "Evento sin requestId; disponible solo en Eventos.", line.Number));
                }
                catch (JsonException) { invalid++; if (issues.Count < 100) issues.Add(new("traffic.jsonl", "invalid_line", "Registro inválido; se omitió.", line.Number)); }
            }
            scanned = line.Number;
            if (scanned % 10000 == 0) progress(scanned);
        }
        // Preserve reorder semantics without retaining all forwards in RAM.
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT line,requestId,destination,method,path,ticks FROM events WHERE event='forward' AND ticks IS NOT NULL ORDER BY destination,method,path,ticks,line";
            using var reader = cmd.ExecuteReader();
            string? endpoint = null; BigInteger? maximum = null; BigInteger? instantMaximum = null; long? instant = null;
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var next = JsonSerializer.Serialize(new[] { reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4) });
                if (next != endpoint) { endpoint = next; maximum = null; instantMaximum = null; instant = null; }
                var ticks = reader.GetInt64(5);
                if (instant != ticks) { if (instantMaximum.HasValue && (!maximum.HasValue || instantMaximum > maximum)) maximum = instantMaximum; instantMaximum = null; instant = ticks; }
                if (!reader.IsDBNull(1) && BigInteger.TryParse(reader.GetString(1), out var id))
                {
                    if (maximum.HasValue && id < maximum) ExperimentIndexService.Execute(db, "INSERT INTO overtaken VALUES($l)", ("$l", reader.GetInt64(0)));
                    if (!instantMaximum.HasValue || id > instantMaximum) instantMaximum = id;
                }
            }
        }
        JsonElement? run = null;
        if (index.Ensure(key, "manifest").Status == "ready")
        { using var manifest = index.OpenReady(key, "manifest"); var summary = ExperimentIndexService.ReadMeta(manifest, "summary"); if (summary.GetProperty("run").ValueKind == JsonValueKind.Object) run = summary.GetProperty("run"); }
        else issues.Add(new("run.json", "run_identity_unavailable", "La interpretación de reglas requiere el resumen validado de la corrida."));
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT DISTINCT requestId FROM events WHERE requestId IS NOT NULL AND requestId<>''";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var id = reader.GetString(0); var request = LoadRequest(db, id, index.Limits.MaxRecordBytes);
                using var overtakenCmd = db.CreateCommand(); overtakenCmd.CommandText = "SELECT e.line FROM events e JOIN overtaken o ON o.line=e.line WHERE e.requestId=$id"; overtakenCmd.Parameters.AddWithValue("$id", id);
                using var overtakenRows = overtakenCmd.ExecuteReader(); var overtaken = new HashSet<long>(); while (overtakenRows.Read()) overtaken.Add(overtakenRows.GetInt64(0));
                T.Describe(request, run, overtaken, invalid > 0 || issues.Count > 0);
                ExperimentIndexService.Execute(db, "INSERT INTO requests VALUES($id,$first,$s,$seq,$a)", ("$id", id), ("$first", request.First),
                    ("$s", JsonSerializer.Serialize(request.Summary, T.Json)), ("$seq", request.Sequence), ("$a", JsonSerializer.Serialize(request.Applied)));
            }
        }
        ExperimentIndexService.Meta(db, "stats", new { scanned, invalid, issues });
    }

    internal static T.Request LoadRequest(SqliteConnection db, string id, int maximum)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT line,data FROM events WHERE requestId=$id ORDER BY line"; cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader(); var entries = new List<EvidenceLine>(); var bytes = 0;
        while (reader.Read())
        {
            var raw = reader.GetString(1); bytes += System.Text.Encoding.UTF8.GetByteCount(raw);
            if (bytes > maximum) throw StreamingEvidenceJson.Limit();
            using var doc = JsonDocument.Parse(raw); entries.Add(new(reader.GetInt64(0), doc.RootElement.Clone()));
        }
        return new(id, entries.ToArray());
    }
}
