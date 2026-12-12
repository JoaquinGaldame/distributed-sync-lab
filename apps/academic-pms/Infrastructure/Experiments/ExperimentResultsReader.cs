using System.Text.Json;
using System.Text.RegularExpressions;
using AcademicPms.Application.Experiments;
using Microsoft.Extensions.Options;

namespace AcademicPms.Infrastructure.Experiments;

public sealed partial class ExperimentResultsReader(IOptions<ExperimentResultsOptions> options,
    ILogger<ExperimentResultsReader> logger)
{
    private static readonly string[] Names = ["run.json", "metrics.json", "metrics.csv", "phases.csv",
        "operations.csv", "faults.csv", "observations.jsonl", "traffic.jsonl"];
    private ExperimentResultsOptions ResultsOptions => options.Value;

    public async Task<ExperimentCatalogPage> ListAsync(int page, int limit, CancellationToken ct)
    {
        if (page < 1 || page > 100000 || limit is < 1 or > 100) throw InvalidQuery();
        var root = Root();
        var issues = new List<EvidenceIssue>();
        var directories = new DirectoryInfo(root).EnumerateDirectories()
            .Where(directory => ValidKey(directory.Name) && !IsLink(directory))
            .OrderBy(directory => directory.Name, StringComparer.Ordinal).ToArray();
        var selected = directories.Skip((page - 1) * limit).Take(limit).ToArray();
        var items = new List<ExperimentRunSummary>();
        foreach (var directory in selected)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var detail = await GetAsync(directory.Name, ct);
                var run = detail.Run;
                items.Add(new(directory.Name, Text(run, "id"), Text(run, "strategy"),
                    Text(Property(run, "scenario"), "name"), Text(run, "status"), Text(run, "createdAtUtc"),
                    Count(run, "sample"), Count(run, "phases"), detail.Metrics.HasValue, detail.Evidence, detail.Issues));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ExperimentResultsException)
            {
                logger.LogWarning(error, "No se pudo leer la carpeta experimental {RunKey}", directory.Name);
                var issue = new EvidenceIssue(directory.Name, "run_unavailable", "No se pudo leer esta carpeta. Actualizá el catálogo para reintentar.");
                items.Add(new(directory.Name, null, null, null, null, null, null, null, false, [], [issue]));
                issues.Add(issue);
            }
        }
        return new(items.ToArray(), page, limit, (long)page * limit < directories.Length, issues.ToArray());
    }

    public async Task<ExperimentRunDetail> GetAsync(string runKey, CancellationToken ct)
    {
        var directory = DirectoryPath(runKey);
        var issues = new List<EvidenceIssue>();
        var inventory = Inventory(directory, issues);
        var run = await ReadObjectAsync(directory, "run.json", issues, ct);
        if (run.HasValue && string.IsNullOrWhiteSpace(Text(run, "id")))
        {
            issues.Add(new("run.json", "invalid_identity", "run.json no contiene un ID válido; la carpeta no se puede comparar como corrida."));
            run = null;
        }
        var metrics = await ReadObjectAsync(directory, "metrics.json", issues, ct);
        if (metrics.HasValue)
        {
            if (!run.HasValue || Text(metrics, "id") != Text(run, "id"))
            {
                issues.Add(new("metrics.json", "metrics_id_mismatch", "El ID no coincide con run.json o falta la identidad; las métricas se excluyeron."));
                metrics = null;
            }
            else
                foreach (var key in new[] { "strategy", "status" })
                    if (Text(metrics, key) != Text(run, key))
                        issues.Add(new("metrics.json", "metrics_inconsistent", $"{key} difiere de run.json; revisá la exportación."));
        }
        return new(runKey, run, metrics, inventory, issues.ToArray());
    }

    public async Task<ExperimentEvidencePage> ReadLinesAsync(string runKey, string name, long afterLine,
        int limit, int? phase, string? destination, bool faultsOnly, string? revision, CancellationToken ct)
    {
        if (afterLine < 0 || limit is < 1 or > 100 || phase is < 1 ||
            destination is not (null or "ota-a" or "ota-b") || name is not ("observations.jsonl" or "traffic.jsonl")) throw InvalidQuery();
        var path = EvidencePath(runKey, name);
        var before = Stamp(path);
        if (before.Size > options.Value.MaxJsonlBytes)
            throw new ExperimentResultsException(413, "experiment_evidence_too_large", "El archivo supera el límite de lectura configurado.");
        if (revision is not null && revision != before.Revision) throw Changed();
        var entries = new List<EvidenceLine>();
        var issues = new List<EvidenceIssue>();
        using var reader = new StreamReader(Open(path));
        long physical = 0;
        var scanned = 0;
        var valid = 0;
        var eof = false;
        var confirmedMatch = false;
        while (scanned < Math.Max(1, options.Value.MaxScanLines))
        {
            ct.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(ct);
            if (line is null) { eof = true; break; }
            physical++;
            if (physical <= afterLine) continue;
            scanned++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var document = JsonDocument.Parse(line);
                var row = document.RootElement;
                if (row.ValueKind != JsonValueKind.Object ||
                    (name == "observations.jsonl" && (Property(row, "targets")?.ValueKind != JsonValueKind.Array ||
                        Property(row, "phase")?.ValueKind != JsonValueKind.Number)) ||
                    (name == "traffic.jsonl" && Text(row, "event") is null)) throw new JsonException();
                bool matches;
                if (name == "observations.jsonl")
                {
                    matches = (!phase.HasValue || Property(row, "phase")?.GetInt32() == phase) &&
                        (destination is null || row.GetProperty("targets").EnumerateArray()
                            .Any(target => Text(target, "destination") == destination));
                }
                else matches = (destination is null || Text(row, "destination") == destination) &&
                    (!faultsOnly || Text(row, "faultId") is not null);
                valid++;
                if (!matches) continue;
                // Confirm one additional match within the same scan budget. Leave it
                // before the cursor so the next page returns it, including its line.
                if (entries.Count == limit) { confirmedMatch = true; break; }
                entries.Add(new(physical, row.Clone()));
            }
            catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException)
            {
                issues.Add(new(name, "invalid_line", "Registro inválido o incompleto; se omitió.", physical));
            }
        }
        // A physical line beyond the budget is only unexplored evidence, not a
        // confirmed filtered result. The peek is not parsed or advanced past.
        if (!confirmedMatch && !eof) eof = (await reader.ReadLineAsync(ct)) is null;
        var continuation = confirmedMatch ? "matches" : eof ? "end" : "scan-limit";
        var cursor = confirmedMatch ? physical - 1 : physical;
        if (Stamp(path).Revision != before.Revision) throw Changed();
        return new(entries.ToArray(), issues.ToArray(), continuation != "end" ? cursor : null,
            continuation != "end", before.Revision, continuation, scanned, valid, issues.Count);
    }

    public Stream OpenEvidence(string runKey, string name) => Open(EvidencePath(runKey, name));

    private async Task<JsonElement?> ReadObjectAsync(string directory, string name, List<EvidenceIssue> issues, CancellationToken ct)
    {
        var path = Path.Combine(directory, name);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) { issues.Add(new(name, "missing_file", "Archivo faltante.")); return null; }
            if (IsLink(info)) { issues.Add(new(name, "unsupported_link", "No se leen enlaces de archivos.")); return null; }
            if (info.Length > options.Value.MaxJsonBytes) { issues.Add(new(name, "file_too_large", "Supera el límite de lectura configurado.")); return null; }
            var before = Stamp(path);
            await using var stream = Open(path);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
            if (Stamp(path).Revision != before.Revision)
            { issues.Add(new(name, "file_changed", "El archivo cambió durante la lectura; actualizá para reintentar.")); return null; }
            return document.RootElement.Clone();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(error, "No se pudo leer evidencia {FileName}", name);
            issues.Add(new(name, "invalid_or_unavailable_file", "No se pudo leer un objeto JSON completo. La exportación puede estar incompleta."));
            return null;
        }
    }

    private static EvidenceFile[] Inventory(string directory, List<EvidenceIssue> issues) => Names.Select(name =>
    {
        try
        {
            var file = new FileInfo(Path.Combine(directory, name));
            if (!file.Exists) return new EvidenceFile(name, false, null, null);
            if (IsLink(file)) { issues.Add(new(name, "unsupported_link", "No se leen enlaces de archivos.")); return new(name, false, null, null); }
            var stamp = Stamp(file.FullName);
            return new EvidenceFile(name, true, stamp.Size, stamp.Revision);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { issues.Add(new(name, "file_unavailable", "No se pudo consultar este archivo.")); return new(name, false, null, null); }
    }).ToArray();

    private string Root()
    {
        if (string.IsNullOrWhiteSpace(options.Value.RootPath))
            throw new ExperimentResultsException(503, "experiment_results_not_configured", "La carpeta de resultados no está configurada.");
        var root = Path.GetFullPath(options.Value.RootPath);
        if (!Directory.Exists(root))
            throw new ExperimentResultsException(503, "experiment_results_unavailable", "La carpeta de resultados no está disponible.");
        return root;
    }
    private string DirectoryPath(string key)
    {
        if (!ValidKey(key)) throw InvalidQuery();
        var root = Root();
        var path = Path.GetFullPath(Path.Combine(root, key));
        if (!path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw InvalidQuery();
        var directory = new DirectoryInfo(path);
        if (!directory.Exists) throw new ExperimentResultsException(404, "experiment_run_not_found", "La carpeta de la corrida ya no está disponible.");
        if (IsLink(directory)) throw InvalidQuery();
        return path;
    }
    private string EvidencePath(string key, string name)
    {
        if (!Names.Contains(name, StringComparer.Ordinal)) throw InvalidQuery();
        var path = Path.Combine(DirectoryPath(key), name);
        var file = new FileInfo(path);
        if (!file.Exists) throw new ExperimentResultsException(404, "experiment_evidence_not_found", "El archivo solicitado no está disponible.");
        if (IsLink(file)) throw InvalidQuery();
        return path;
    }
    private static bool ValidKey(string key) => Regex.IsMatch(key, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z");
    private static bool IsLink(FileSystemInfo entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0;
    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
    private static (long Size, string Revision) Stamp(string path)
    { var info = new FileInfo(path); return (info.Length, $"{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}"); }
    private static JsonElement? Property(JsonElement? row, string key) => row is { ValueKind: JsonValueKind.Object } value &&
        value.TryGetProperty(key, out var property) ? property : null;
    private static string? Text(JsonElement? row, string key) => Property(row, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static int? Count(JsonElement? row, string key) => Property(row, key) is { ValueKind: JsonValueKind.Array } value ? value.GetArrayLength() : null;
    private static ExperimentResultsException InvalidQuery() => new(400, "invalid_experiment_query", "Revisá la carpeta, el archivo y los parámetros solicitados.");
    private static ExperimentResultsException Changed() => new(409, "experiment_evidence_changed", "El archivo cambió. Recargá la evidencia desde la primera página.");
}
