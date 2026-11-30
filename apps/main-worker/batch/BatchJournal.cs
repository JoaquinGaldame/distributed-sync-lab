using System.Text.Json;
using System.Text.Json.Serialization;
using IntegrationsCore.Contracts;

namespace Batch;

internal sealed class BatchJournal : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly StreamWriter writer;
    private readonly Dictionary<PublicationKey, PublicationProgress> publications = new();

    public BatchJournal(string path)
    {
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        writer = new StreamWriter(new FileStream(fullPath, FileMode.Append, FileAccess.Write, FileShare.Read))
        {
            AutoFlush = true
        };
        using var reader = new StreamReader(new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
                continue;
            try
            {
                using var row = JsonDocument.Parse(line);
                if (row.RootElement.ValueKind == JsonValueKind.Object &&
                    row.RootElement.TryGetProperty("checkpoint", out var checkpoint) &&
                    checkpoint.Deserialize<PublicationProgress>(Json) is { } progress)
                    publications[progress.Publication] = progress;
            }
            catch (JsonException) when (!line.EndsWith('}'))
            {
                // Un cierre brusco puede interrumpir la última línea de una ejecución.
            }
        }
        if (writer.BaseStream.Length > 0)
            writer.WriteLine();
    }

    public PublicationProgress Read(PublicationKey publication) =>
        publications.GetValueOrDefault(publication) ?? new(publication, []);

    public void Save(Guid cycle, PublicationProgress progress)
    {
        writer.WriteLine(JsonSerializer.Serialize(new { atUtc = DateTimeOffset.UtcNow, cycle, checkpoint = progress }, Json));
        ((FileStream)writer.BaseStream).Flush(flushToDisk: true);
        publications[progress.Publication] = progress;
    }

    public void Write(Guid cycle, string propertyId, string destination, CalendarDimension? dimension,
        string phase, string outcome, string? step = null, int? httpStatus = null, object? detail = null,
        Guid? operationId = null) =>
        writer.WriteLine(JsonSerializer.Serialize(new
        {
            atUtc = DateTimeOffset.UtcNow, cycle, propertyId, destination, dimension, phase, outcome,
            step, httpStatus, detail, operationId
        }, Json));

    public void Dispose() => writer.Dispose();
}

internal sealed record PublicationProgress(
    PublicationKey Publication, ExternalMapping[] Mappings, Guid? CreateKey = null, string? RootCode = null,
    Guid? RetiredBy = null)
{
    [JsonIgnore]
    public string? Root => Mappings.FirstOrDefault(item => item.Key.Kind == ExternalResourceKind.Accommodation)?.ExternalId;

    public PublicationProgress With(ExternalMapping mapping) =>
        this with { Mappings = [.. Mappings.Where(item => item.Key != mapping.Key), mapping] };
}
