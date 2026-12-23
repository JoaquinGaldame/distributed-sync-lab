using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AcademicPms.Infrastructure.Experiments;

internal static class ExperimentLineIndex
{
    internal sealed record SourceLine(long Number, long Offset, byte[] Bytes);
    internal static async IAsyncEnumerable<SourceLine> Lines(string path, int maximum, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var source = ExperimentEvidenceStore.Open(path);
        var buffer = new byte[256 * 1024];
        using var line = new MemoryStream();
        long offset = 0; long number = 0;
        int count;
        while ((count = await source.ReadAsync(buffer, ct)) > 0)
        {
            var start = 0;
            for (var i = 0; i < count; i++)
            {
                if (buffer[i] != 10) continue;
                if (line.Length + i - start > maximum) throw StreamingEvidenceJson.Limit();
                line.Write(buffer, start, i - start);
                var bytes = line.ToArray();
                yield return new(++number, offset, bytes);
                offset += bytes.Length + 1;
                line.SetLength(0); start = i + 1;
                ct.ThrowIfCancellationRequested();
            }
            if (line.Length + count - start > maximum) throw StreamingEvidenceJson.Limit();
            line.Write(buffer, start, count - start);
        }
        if (line.Length > 0) yield return new(++number, offset, line.ToArray());
    }
    internal static string Text(byte[] bytes, long line) => Encoding.UTF8.GetString(bytes).TrimEnd('\r').TrimStart(line == 1 ? '\uFEFF' : '\0');

    internal static async Task BuildAsync(string path, SqliteConnection db, ExperimentResultsOptions limits,
        Action<long> progress, CancellationToken ct)
    {
        ExperimentIndexService.Execute(db, "CREATE TABLE lines(line INTEGER PRIMARY KEY,offset INTEGER NOT NULL,length INTEGER NOT NULL,phase INTEGER,kind TEXT NOT NULL)");
        long scanned = 0;
        await foreach (var line in Lines(path, limits.MaxRecordBytes, ct))
        {
            var kind = "empty"; int? phase = null;
            var text = Text(line.Bytes, line.Number);
            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = limits.MaxDepth });
                    kind = ObservationProjection.IsObservation(doc.RootElement) ? "valid" : "invalid";
                    if (kind == "valid") phase = doc.RootElement.GetProperty("phase").GetInt32();
                }
                catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException) { kind = "invalid"; }
            }
            ExperimentIndexService.Execute(db, "INSERT INTO lines VALUES($n,$o,$l,$p,$k)",
                ("$n", line.Number), ("$o", line.Offset), ("$l", line.Bytes.Length), ("$p", phase), ("$k", kind));
            scanned = line.Number;
            if (scanned % 1000 == 0) progress(scanned);
        }
        ExperimentIndexService.Meta(db, "lineCount", scanned);
    }

    internal static StreamReader ReaderAt(string path, SqliteConnection db, long afterLine)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT offset FROM lines WHERE line=$line";
        cmd.Parameters.AddWithValue("$line", afterLine + 1);
        var offset = cmd.ExecuteScalar();
        var stream = ExperimentEvidenceStore.Open(path);
        stream.Seek(offset is long position ? position : stream.Length, SeekOrigin.Begin);
        return new StreamReader(stream, Encoding.UTF8, true, 256 * 1024);
    }
}
