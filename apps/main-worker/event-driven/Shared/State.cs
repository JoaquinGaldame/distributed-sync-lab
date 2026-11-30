using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using IntegrationsCore.Contracts;
using IntegrationsCore.Source;

namespace Events;

internal enum Phase { Identity, Content, Lifecycle, Calendar }

internal sealed record SynchronizationEvent(int Version, string PropertyId, WorkItem[] Destinations);

internal sealed record WorkItem(int Version, Guid Cycle, long Sequence, PmsSnapshot Source, Guid? OperationId,
    bool FirstPublish)
{
    [JsonIgnore]
    public string MessageId => $"{Cycle:N}:{Source.Publication.Key.PropertyId}:{Source.Publication.ChannelCode}";
}

internal sealed record Evidence(
    string Phase, string Outcome, string? Step = null, CalendarDimension? Dimension = null,
    int? HttpStatus = null, object? Detail = null)
{
    public DateTimeOffset AtUtc { get; init; } = DateTimeOffset.UtcNow;
}

internal sealed record Progress(PublicationKey Publication, ExternalMapping[] Mappings,
    string? RootCode = null, Guid? CreateKey = null, Guid? RetiredBy = null)
{
    [JsonIgnore]
    public string? Root => Mappings.FirstOrDefault(mapping => mapping.Key.Kind == ExternalResourceKind.Accommodation)?.ExternalId;
}

internal sealed class Journal : IDisposable
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly object gate = new();
    private readonly FileStream file;
    private readonly StreamWriter writer;

    public Journal(string path, Action<JsonElement> replay)
    {
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        file = new(fullPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        try
        {
            // La última línea se confirma con el salto de línea y puede quedar incompleta tras una caída.
            var end = file.Length;
            while (end > 0)
            {
                file.Position = end - 1;
                if (file.ReadByte() == '\n')
                    break;
                end--;
            }
            if (end != file.Length)
                file.SetLength(end);
            file.Position = 0;
            using (var reader = new StreamReader(file, leaveOpen: true))
            {
                while (reader.ReadLine() is { } line)
                {
                    using var row = JsonDocument.Parse(line);
                    if (row.RootElement.TryGetProperty("state", out var state))
                        replay(state);
                }
            }
            file.Position = end;
            writer = new(file, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public void Save<T>(T state) => Append(new { atUtc = DateTimeOffset.UtcNow, state }, durable: true);

    public void Write(Guid cycle, string propertyId, string? destination, Guid? operationId, Evidence evidence,
        long? sequence = null, long? attempt = null) =>
        Append(new
        {
            evidence.AtUtc, cycle, propertyId, destination, operationId, sequence, attempt,
            evidence.Dimension, evidence.Phase, evidence.Outcome, evidence.Step, evidence.HttpStatus, evidence.Detail
        });

    private void Append<T>(T entry, bool durable = false)
    {
        lock (gate)
        {
            writer.WriteLine(JsonSerializer.Serialize(entry, Json));
            if (durable)
                file.Flush(flushToDisk: true);
        }
    }

    public void Dispose()
    {
        writer.Dispose();
        file.Dispose();
    }
}
