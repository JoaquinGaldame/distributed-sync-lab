using System.Text.RegularExpressions;
using AcademicPms.Application.Experiments;
using Microsoft.Extensions.Options;

namespace AcademicPms.Infrastructure.Experiments;

public sealed class ExperimentEvidenceStore(IOptions<ExperimentResultsOptions> options)
{
    public static readonly string[] Names = ["run.json", "metrics.json", "metrics.csv", "phases.csv", "operations.csv", "faults.csv", "observations.jsonl", "traffic.jsonl"];
    public static bool ValidKey(string key) => Regex.IsMatch(key, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z");
    public string Root()
    {
        if (string.IsNullOrWhiteSpace(options.Value.RootPath)) throw new ExperimentResultsException(503, "experiment_results_not_configured", "La carpeta de resultados no está configurada.");
        var root = Path.GetFullPath(options.Value.RootPath);
        if (!Directory.Exists(root)) throw new ExperimentResultsException(503, "experiment_results_unavailable", "La carpeta de resultados no está disponible.");
        return root;
    }
    public string DirectoryPath(string key)
    {
        if (!ValidKey(key)) throw Invalid();
        var path = Path.Combine(Root(), key);
        var info = new DirectoryInfo(path);
        if (!info.Exists) throw new ExperimentResultsException(404, "experiment_run_not_found", "No existe la carpeta solicitada.");
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw Invalid();
        return path;
    }
    public string PathFor(string key, string name)
    {
        if (!Names.Contains(name, StringComparer.Ordinal)) throw Invalid();
        var path = Path.Combine(DirectoryPath(key), name);
        var file = new FileInfo(path);
        if (!file.Exists) throw new ExperimentResultsException(404, "experiment_evidence_not_found", "El archivo solicitado no está disponible.");
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0) throw Invalid();
        return path;
    }
    public EvidenceFile[] Inventory(string key) => Names.Select(name =>
    {
        try { var path = PathFor(key, name); var stamp = Stamp(path); return new EvidenceFile(name, true, stamp.Size, stamp.Revision); }
        catch (ExperimentResultsException e) when (e.Status is 400 or 404) { return new EvidenceFile(name, false, null, null); }
    }).ToArray();
    public static (long Size, string Revision) Stamp(string path)
    { var info = new FileInfo(path); return (info.Length, $"{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}"); }
    public static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
        256 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
    internal static ExperimentResultsException Invalid() => new(400, "invalid_experiment_query", "Revisá la carpeta y los parámetros solicitados.");
    internal static ExperimentResultsException Changed() => new(409, "evidence_changed", "El original cambió. Recargá la consulta desde el inicio.");
}
