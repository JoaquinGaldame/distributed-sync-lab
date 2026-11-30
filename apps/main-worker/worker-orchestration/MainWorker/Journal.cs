using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using IntegrationsCore.Contracts;

namespace Orchestration;

internal sealed class Journal : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly FileStream file;
    private readonly StreamWriter writer;
    private readonly object gate = new();
    private readonly Dictionary<string, Guid> pending = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, Activation> activations = [];
    private readonly Dictionary<Guid, int> attempts = [];
    private readonly Dictionary<PublicationKey, Progress> publications = [];

    public Journal(string path)
    {
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        file = new(fullPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        try
        {
            var unterminated = false;
            if (file.Length > 0)
            {
                file.Position = file.Length - 1;
                unterminated = file.ReadByte() != '\n';
                file.Position = 0;
            }
            using (var reader = new StreamReader(file, leaveOpen: true))
            {
                while (reader.ReadLine() is { } line)
                {
                    if (line.Length == 0)
                        continue;
                    try
                    {
                        using var row = JsonDocument.Parse(line);
                        var entry = row.RootElement;
                        if (entry.TryGetProperty("activation", out var start))
                            Apply(start.Deserialize<Activation>(Json)!);
                        if (entry.TryGetProperty("completed", out var finish))
                            pending.Remove(finish.GetString()!);
                        if (entry.TryGetProperty("deliveryAttempt", out var attempt))
                            attempts[entry.GetProperty("cycle").GetGuid()] = attempt.GetInt32();
                        if (entry.TryGetProperty("checkpoint", out var checkpoint))
                        {
                            var progress = checkpoint.Deserialize<Progress>(Json)!;
                            publications[progress.Publication] = progress;
                        }
                    }
                    catch (JsonException) when (unterminated && reader.EndOfStream)
                    {
                        // Una caída puede dejar el último registro JSONL incompleto.
                        file.SetLength(file.Length - Encoding.UTF8.GetByteCount(line));
                        unterminated = false;
                    }
                }
            }
            file.Seek(0, SeekOrigin.End);
            writer = new(file, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            if (unterminated)
                writer.WriteLine();
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public KeyValuePair<string, Guid>[] Pending()
    {
        lock (gate)
            return pending.ToArray();
    }

    public bool Register(Activation activation)
    {
        lock (gate)
        {
            if (activations.TryGetValue(activation.RequestId, out var existing))
                return activation.PropertyIds.ToHashSet(StringComparer.Ordinal).SetEquals(existing.PropertyIds);
            var replaced = activation.PropertyIds.Where(pending.ContainsKey)
                .Select(property => (Property: property, Request: pending[property])).ToArray();
            Append(new { atUtc = DateTimeOffset.UtcNow, cycle = activation.RequestId, activation }, durable: true);
            Apply(activation);
            foreach (var (property, previous) in replaced)
                Write(previous, property, null, null, new("activation", "superseded", Detail: activation.RequestId));
            return true;
        }
    }

    public void Complete(Guid cycle, string propertyId)
    {
        lock (gate)
        {
            Append(new { atUtc = DateTimeOffset.UtcNow, cycle, completed = propertyId }, durable: true);
            pending.Remove(propertyId);
        }
    }

    public int? BeginAttempt(Guid cycle, int maxAttempts)
    {
        var attempt = attempts.GetValueOrDefault(cycle);
        if (attempt >= maxAttempts)
            return null;
        attempt++;
        Append(new { atUtc = DateTimeOffset.UtcNow, cycle, deliveryAttempt = attempt }, durable: true);
        attempts[cycle] = attempt;
        return attempt;
    }

    public Progress Read(PublicationKey key) => publications.GetValueOrDefault(key) ?? new(key, []);

    public void Save(Guid cycle, Progress progress)
    {
        Append(new { atUtc = DateTimeOffset.UtcNow, cycle, checkpoint = progress }, durable: true);
        publications[progress.Publication] = progress;
    }

    public void Write(Guid cycle, string propertyId, string? destination, Guid? operationId, Evidence evidence) =>
        Append(new
        {
            evidence.AtUtc, cycle, propertyId, destination, operationId,
            evidence.Dimension, evidence.Phase, evidence.Outcome, evidence.Step, evidence.HttpStatus, evidence.Detail
        });

    private void Apply(Activation activation)
    {
        activations[activation.RequestId] = activation;
        foreach (var property in activation.PropertyIds)
            pending[property] = activation.RequestId;
    }

    private void Append<T>(T entry, bool durable = false)
    {
        writer.WriteLine(JsonSerializer.Serialize(entry, Json));
        if (durable)
            file.Flush(flushToDisk: true);
    }

    public void Dispose()
    {
        writer.Dispose();
        file.Dispose();
    }
}

internal sealed record Activation(Guid RequestId, string[] PropertyIds);

internal sealed record Progress(PublicationKey Publication, ExternalMapping[] Mappings,
    string? RootCode = null, Guid? CreateKey = null, Guid? RetiredBy = null)
{
    [JsonIgnore]
    public string? Root => Mappings.FirstOrDefault(mapping => mapping.Key.Kind == ExternalResourceKind.Accommodation)?.ExternalId;
}
