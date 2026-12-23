using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using AcademicPms.Application.Experiments;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace AcademicPms.Infrastructure.Experiments;

// Disposable derived state. A temporary database is never visible to readers.
public sealed class ExperimentIndexService(ExperimentEvidenceStore store, IOptions<ExperimentResultsOptions> options,
    ILogger<ExperimentIndexService> logger) : BackgroundService
{
    public sealed record State(string Status, string Revision, long Processed = 0, string? Code = null, string? Message = null)
    { internal DateTimeOffset Updated { get; } = DateTimeOffset.UtcNow; }
    private sealed record Job(string Key, string Kind, string Revision, string Path);
    private readonly ConcurrentDictionary<string, State> states = new();
    private readonly Channel<Job> jobs = Channel.CreateBounded<Job>(new BoundedChannelOptions(Math.Max(1, options.Value.MaxPendingBuilds))
    { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private const string Version = "v2";
    internal ExperimentResultsOptions Limits => options.Value;

    public string Revision(string key, string kind)
    {
        var names = kind == "manifest" ? new[] { "run.json", "metrics.json" } : kind == "traffic" ? ["run.json", "metrics.json", "traffic.jsonl"] : new[] { "observations.jsonl" };
        return Version + ":" + string.Join(":", names.Select(name =>
        { try { return ExperimentEvidenceStore.Stamp(store.PathFor(key, name)).Revision; } catch (ExperimentResultsException e) when (e.Status == 404) { return "missing"; } }));
    }

    internal string CacheFile(string key, string kind, string revision)
    {
        var root = Path.GetFullPath(Limits.CachePath);
        var evidenceRoot = store.Root();
        if (root.Equals(evidenceRoot, StringComparison.OrdinalIgnoreCase) || root.StartsWith(Path.TrimEndingDirectorySeparator(evidenceRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ExperimentResultsException(503, "experiment_cache_unavailable", "La caché debe estar fuera de results/raw.");
        Directory.CreateDirectory(root);
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(store.DirectoryPath(key) + ":" + kind + ":" + revision)));
        return Path.Combine(root, id + ".sqlite");
    }

    public State Ensure(string key, string kind)
    {
        var revision = Revision(key, kind);
        if (kind == "traffic")
        {
            var manifest = Ensure(key, "manifest");
            if (manifest.Status != "ready") return new(manifest.Status, revision, manifest.Processed, manifest.Code, manifest.Message);
        }
        string path;
        try { path = CacheFile(key, kind, revision); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { return new("failed", revision, Code: "experiment_cache_unavailable", Message: "No se puede acceder al almacenamiento derivado."); }
        if (File.Exists(path)) return new("ready", revision);
        var jobId = path;
        if (states.TryGetValue(jobId, out var previous) && previous.Status == "failed" && DateTimeOffset.UtcNow - previous.Updated > TimeSpan.FromSeconds(30)) states.TryRemove(jobId, out _);
        var candidate = new State("pending", revision);
        if (states.TryAdd(jobId, candidate))
        {
            if (!jobs.Writer.TryWrite(new(key, kind, revision, path))) states.TryRemove(jobId, out _);
        }
        return states.GetValueOrDefault(jobId) ?? candidate;
    }

    internal SqliteConnection OpenReady(string key, string kind, string? revision = null)
    {
        var state = Ensure(key, kind);
        if (revision is not null && state.Revision != revision) throw ExperimentEvidenceStore.Changed();
        if (state.Status != "ready") throw new ExperimentResultsException(state.Status == "failed" ? 503 : 409,
            state.Code ?? "experiment_index_building", state.Message ?? "Preparando el índice. Reintentá la consulta en un momento.");
        var path = CacheFile(key, kind, state.Revision);
        try { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); return Connect(path, true); }
        catch (IOException) { throw new ExperimentResultsException(409, "experiment_index_building", "El índice fue liberado. Reintentá la consulta."); }
    }

    internal static SqliteConnection Connect(string path, bool readOnly = false)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        db.Open();
        return db;
    }
    internal static void Execute(SqliteConnection db, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = db.CreateCommand(); command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }
    internal static JsonElement ReadMeta(SqliteConnection db, string key)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT data FROM meta WHERE key=$key"; cmd.Parameters.AddWithValue("$key", key);
        using var document = JsonDocument.Parse((string?)cmd.ExecuteScalar() ?? "null"); return document.RootElement.Clone();
    }
    internal static void Meta(SqliteConnection db, string key, object? value) => Execute(db,
        "INSERT OR REPLACE INTO meta VALUES($key,$data)", ("$key", key), ("$data", JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web))));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in jobs.Reader.ReadAllAsync(stoppingToken))
        {
            var temporary = job.Path + "." + Guid.NewGuid().ToString("N") + ".building";
            try
            {
                states[job.Path] = new("building", job.Revision);
                Prune(job.Path);
                using (var db = Connect(temporary))
                {
                    Execute(db, "PRAGMA journal_mode=OFF; PRAGMA synchronous=OFF; PRAGMA cache_size=-4096; CREATE TABLE meta(key TEXT PRIMARY KEY,data TEXT NOT NULL); CREATE TABLE records(collection TEXT NOT NULL,phase INTEGER NOT NULL,ordinal INTEGER NOT NULL,data TEXT NOT NULL,pid TEXT,destination TEXT,outcome TEXT,sortkey TEXT,PRIMARY KEY(collection,phase,ordinal)); CREATE INDEX record_lookup ON records(collection,pid,destination,outcome); CREATE INDEX record_sort ON records(collection,sortkey,ordinal);");
                    Execute(db, "BEGIN");
                    if (job.Kind == "manifest") await new ExperimentManifestReader(store, Limits).BuildAsync(job.Key, db, stoppingToken);
                    else if (job.Kind == "observations") await ExperimentLineIndex.BuildAsync(store.PathFor(job.Key, "observations.jsonl"), db, Limits,
                        n => states[job.Path] = new("building", job.Revision, n), stoppingToken);
                    else await ExperimentTrafficIndex.BuildAsync(job.Key, store, this, db,
                        n => states[job.Path] = new("building", job.Revision, n), stoppingToken);
                    if (Revision(job.Key, job.Kind) != job.Revision) throw ExperimentEvidenceStore.Changed();
                    Execute(db, "COMMIT");
                }
                if (new FileInfo(temporary).Length > Limits.MaxCacheBytes) throw new ExperimentResultsException(413, "processing_limit_exceeded", "El índice supera la cuota de almacenamiento.");
                File.Move(temporary, job.Path, true);
                states.TryRemove(job.Path, out _);
                Prune(job.Path);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e)
            {
                logger.LogWarning(e, "No se pudo construir el índice {Kind} de {RunKey}", job.Kind, job.Key);
                var storageError = e is UnauthorizedAccessException || e is SqliteException { SqliteErrorCode: 8 or 14 };
                states[job.Path] = new("failed", job.Revision, Code: storageError ? "experiment_cache_unavailable" : e is ExperimentResultsException known ? known.Code : "experiment_index_failed",
                    Message: storageError ? "Academic PMS no puede abrir la caché SQLite. Revisá los permisos del volumen experiment-cache y ejecutá su servicio de inicialización." :
                        e is ExperimentResultsException detail ? detail.Message : "No se pudo preparar la evidencia. Revisá el original y el almacenamiento derivado.");
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException error) { logger.LogWarning(error, "No se pudo liberar un índice incompleto"); }
            }
        }
    }

    private void Prune(string keep)
    {
        var files = new DirectoryInfo(Path.GetDirectoryName(keep)!).EnumerateFiles("*.sqlite").OrderBy(f => f.LastAccessTimeUtc).ToArray();
        var total = files.Sum(f => f.Length);
        foreach (var file in files)
        {
            if (total <= Limits.MaxCacheBytes) break;
            if (file.FullName == keep) continue;
            try { File.Delete(file.FullName); total -= file.Length; } catch (IOException) { }
        }
    }
}
