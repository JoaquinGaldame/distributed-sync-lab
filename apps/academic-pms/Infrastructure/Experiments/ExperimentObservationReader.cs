using System.Text.Json;
using AcademicPms.Application.Experiments;
using P = AcademicPms.Infrastructure.Experiments.ObservationProjection;

namespace AcademicPms.Infrastructure.Experiments;

public sealed partial class ExperimentResultsReader
{
    private static void ValidateObservationQuery(ObservationQuery q)
    {
        if (q.AfterLine < 0 || q.Limit is < 1 or > 100 || q.Phase is < 1 ||
            q.Destination is not (null or "ota-a" or "ota-b") || q.State is not ("all" or "matching" or "different" or "reading-error") ||
            q.Projection is not ("summary" or "timeline") || q.PropertyId is { Length: > 256 } ||
            (q.Projection == "timeline" && string.IsNullOrWhiteSpace(q.PropertyId))) throw InvalidQuery();
    }

    public async Task<ObservationPage> ReadObservationsAsync(string runKey, ObservationQuery q, CancellationToken ct)
    {
        ValidateObservationQuery(q);
        var path = EvidencePath(runKey, "observations.jsonl");
        var stamp = Stamp(path);
        if (stamp.Size > ResultsOptions.MaxJsonlBytes) throw new ExperimentResultsException(413, "experiment_evidence_too_large", "El archivo supera el límite de lectura configurado.");
        if (q.Revision is not null && q.Revision != stamp.Revision) throw Changed();
        var previous = new Dictionary<string, P.Previous>();
        if (q.Projection == "timeline" && q.AfterLine > 0)
        {
            if (q.Context is null) throw new ExperimentResultsException(409, "experiment_observation_context_changed", "Falta el contexto de evolución. Recargá desde el inicio.");
            previous = P.Decode(q.Context, runKey, stamp.Revision, q.PropertyId!, q.AfterLine).Previous;
        }
        var entries = new List<EvidenceLine>();
        var issues = new List<EvidenceIssue>();
        var scanned = 0; var valid = 0; var eof = false; var more = false;
        long physical = q.AfterLine;
        var responseBytes = 4096;
        using var lineIndex = index.OpenReady(runKey, "observations");
        using var reader = ExperimentLineIndex.ReaderAt(path, lineIndex, q.AfterLine);
        while (scanned < Math.Max(1, ResultsOptions.MaxScanLines))
        {
            ct.ThrowIfCancellationRequested();
            var text = await reader.ReadLineAsync(ct);
            if (text is null) { eof = true; break; }
            physical++;
            if (physical <= q.AfterLine) continue;
            scanned++;
            if (string.IsNullOrWhiteSpace(text)) { previous.Clear(); continue; }
            try
            {
                using var doc = JsonDocument.Parse(text);
                var row = doc.RootElement;
                if (!P.IsObservation(row)) throw new JsonException();
                valid++;
                var all = row.GetProperty("targets").EnumerateArray().ToArray();
                var visible = all.Where(t => P.Matches(t, q)).ToArray();
                var changes = new List<P.Delta>();
                var selected = new List<JsonElement>();
                var ambiguous = new List<string>();
                // Compute context before state/phase filters, including observations
                // that are not returned. Hold lookahead updates until consumed.
                var updates = new Dictionary<string, P.Previous>();
                if (q.Projection == "timeline")
                {
                    var groups = all.Where(t => P.Text(t, "propertyId") == q.PropertyId && P.Text(t, "destination") is "ota-a" or "ota-b")
                        .GroupBy(t => P.Text(t, "destination")!).ToDictionary(g => g.Key, g => g.ToArray());
                    foreach (var (destination, group) in groups.OrderBy(g => g.Key, StringComparer.Ordinal))
                    {
                        if (group.Length != 1)
                        {
                            if (group.Any(target => P.Matches(target, q))) ambiguous.Add(destination);
                            continue;
                        }
                        var target = group[0];
                        previous.TryGetValue(destination, out var prior);
                        var change = P.Change(row, target, prior);
                        if (P.Matches(target, q) && (!q.ChangesOnly || change.Kind != "unchanged")) { selected.Add(target); changes.Add(change); }
                        updates[destination] = P.Snapshot(physical, row, target);
                    }
                    visible = selected.ToArray();
                }
                var matches = (q.Phase is null || row.GetProperty("phase").TryGetInt32(out var phase) && phase == q.Phase) &&
                    (visible.Length > 0 || ambiguous.Count > 0 || q.Projection == "summary" && q.PropertyId is null && q.Destination is null && q.State == "all");
                if (matches && entries.Count == q.Limit) { more = true; break; }
                if (matches)
                {
                    var data = P.Globals(row);
                    data["summary"] = P.Counts(all); data["visible"] = P.Counts(visible);
                    if (q.Projection == "timeline") { data["targets"] = visible; data["changes"] = changes; data["ambiguousPairs"] = ambiguous; }
                    var projected = JsonSerializer.SerializeToElement(data, P.Json);
                    var size = System.Text.Encoding.UTF8.GetByteCount(projected.GetRawText()) + 64;
                    if (responseBytes + size > ResultsOptions.MaxResponseBytes)
                    { if (entries.Count == 0) throw StreamingEvidenceJson.Limit(); more = true; break; }
                    responseBytes += size;
                    entries.Add(new(physical, projected));
                }
                if (q.Projection == "timeline")
                {
                    // Missing or duplicate pairs break continuity rather than
                    // comparing through an unknown observation.
                    foreach (var dest in new[] { "ota-a", "ota-b" })
                    {
                        if (all.Count(t => P.Text(t, "propertyId") == q.PropertyId && P.Text(t, "destination") == dest) != 1) previous.Remove(dest);
                        else previous[dest] = updates[dest];
                    }
                }
            }
            catch (JsonException)
            { previous.Clear(); issues.Add(new("observations.jsonl", "invalid_line", "Registro inválido o incompleto; se omitió.", physical)); }
        }
        if (!more && !eof) eof = await reader.ReadLineAsync(ct) is null;
        var continuation = more ? "matches" : eof ? "end" : "scan-limit";
        var cursor = more ? physical - 1 : physical;
        if (Stamp(path).Revision != stamp.Revision) throw Changed();
        var context = continuation == "end" || q.Projection != "timeline" ? null :
            P.Encode(new(runKey, stamp.Revision, q.PropertyId!, cursor, previous));
        var result = new ObservationPage(entries.ToArray(), issues.ToArray(), continuation == "end" ? null : cursor,
            continuation != "end", stamp.Revision, continuation, scanned, valid, issues.Count, context);
        if (JsonSerializer.SerializeToUtf8Bytes(result, P.Json).Length > ResultsOptions.MaxResponseBytes) throw StreamingEvidenceJson.Limit();
        return result;
    }

    public async Task<ObservationLineResult> ReadObservationLineAsync(string runKey, long line,
        ObservationQuery q, int targetAfter, int targetLimit, bool raw, CancellationToken ct)
    {
        ValidateObservationQuery(q);
        if (line < 1 || targetAfter < 0 || targetLimit is < 1 or > 100) throw InvalidQuery();
        var path = EvidencePath(runKey, "observations.jsonl"); var stamp = Stamp(path);
        if (stamp.Size > ResultsOptions.MaxJsonlBytes) throw new ExperimentResultsException(413, "experiment_evidence_too_large", "El archivo supera el límite de lectura configurado.");
        if (q.Revision is not null && stamp.Revision != q.Revision) throw Changed();
        using var lineIndex = index.OpenReady(runKey, "observations");
        using var reader = ExperimentLineIndex.ReaderAt(path, lineIndex, line - 1);
        var text = await reader.ReadLineAsync(ct);
        ObservationLineResult result;
        if (text is null) result = new("missing", line, stamp.Revision);
        else if (string.IsNullOrWhiteSpace(text)) result = new("empty", line, stamp.Revision, RawText: text);
        else
        {
            try
            {
                using var doc = JsonDocument.Parse(text); var row = doc.RootElement;
                if (!P.IsObservation(row)) throw new JsonException();
                var targets = row.GetProperty("targets").EnumerateArray().Select((t, i) => (Target: t, Index: i)).ToArray();
                var visible = targets.Where(t => P.Matches(t.Target, q)).ToArray();
                var excluded = q.Phase is not null && (!row.GetProperty("phase").TryGetInt32(out var phase) || phase != q.Phase) || visible.Length == 0 && targets.Length > 0;
                var data = P.Globals(row);
                data["summary"] = P.Counts(targets.Select(t => t.Target).ToArray()); data["visible"] = P.Counts(visible.Select(t => t.Target).ToArray());
                data["targets"] = visible.Skip(targetAfter).Take(targetLimit).Select(t => t.Target.Clone()).ToArray();
                data["targetIndexes"] = visible.Skip(targetAfter).Take(targetLimit).Select(t => t.Index).ToArray();
                result = new("valid", line, stamp.Revision, raw ? row.Clone() : data,
                    visible.Length, targetAfter, targetAfter + targetLimit < visible.Length, excluded);
            }
            catch (JsonException) { result = new("invalid", line, stamp.Revision, RawText: text); }
        }
        if (Stamp(path).Revision != stamp.Revision) throw Changed();
        if (JsonSerializer.SerializeToUtf8Bytes(result, P.Json).Length > ResultsOptions.MaxResponseBytes) throw StreamingEvidenceJson.Limit();
        return result;
    }
}
