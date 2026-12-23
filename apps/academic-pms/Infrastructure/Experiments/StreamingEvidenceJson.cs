using System.Text.Json;
using AcademicPms.Application.Experiments;

namespace AcademicPms.Infrastructure.Experiments;

// System.Text.Json validates every token, including subtrees we do not retain.
// Only one selected record is buffered; source arrays never become a JsonDocument.
internal static class StreamingEvidenceJson
{
    private sealed class Frame(string path, bool array)
    {
        public string Path { get; } = path;
        public bool Array { get; } = array;
        public long Index { get; set; }
        public string? Property { get; set; }
    }

    public static async Task ReadAsync(Stream stream, int maximum, int depth,
        Func<string, bool> select, Action<string, JsonElement> accept, CancellationToken ct, int maxTokenBytes = 1024 * 1024)
    {
        var buffer = new byte[Math.Min(256 * 1024, maximum)];
        var used = 0;
        var final = false;
        var started = false;
        var stack = new Stack<Frame>();
        var state = new JsonReaderState(new JsonReaderOptions { MaxDepth = depth });
        while (!final)
        {
            if (used == buffer.Length)
            {
                if (buffer.Length >= maximum) throw Limit();
                Array.Resize(ref buffer, Math.Min(maximum, checked(buffer.Length * 2)));
            }
            var count = await stream.ReadAsync(buffer.AsMemory(used), ct);
            final = count == 0;
            used += count;
            // UTF-8 BOM is accepted only at the beginning of the document.
            if (!started && used >= 3 && buffer[0] == 0xef && buffer[1] == 0xbb && buffer[2] == 0xbf)
            { Buffer.BlockCopy(buffer, 3, buffer, 0, used - 3); used -= 3; }
            var reader = new Utf8JsonReader(buffer.AsSpan(0, used), final, state);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var checkpoint = reader;
                if (!reader.Read()) break;
                if (reader.ValueSpan.Length > maxTokenBytes) throw Limit();
                if (!started)
                {
                    if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("Se esperaba un objeto raíz.");
                    started = true;
                    stack.Push(new("", false));
                    continue;
                }
                if (reader.TokenType == JsonTokenType.PropertyName)
                { stack.Peek().Property = reader.GetString(); continue; }
                if (reader.TokenType is JsonTokenType.EndArray or JsonTokenType.EndObject)
                { stack.Pop(); if (stack.Count > 0 && stack.Peek().Array) stack.Peek().Index++; continue; }
                var parent = stack.Peek();
                var part = parent.Array ? parent.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) : parent.Property!;
                var path = parent.Path + "/" + part;
                if (select(path))
                {
                    if (!JsonDocument.TryParseValue(ref reader, out var document)) { reader = checkpoint; break; }
                    using (document) { ValidateTokens(document.RootElement, maxTokenBytes); accept(path, document.RootElement); }
                    if (parent.Array) parent.Index++;
                }
                else if (reader.TokenType is JsonTokenType.StartArray or JsonTokenType.StartObject)
                    stack.Push(new(path, reader.TokenType == JsonTokenType.StartArray));
                else if (parent.Array) parent.Index++;
            }
            var consumed = checked((int)reader.BytesConsumed);
            state = reader.CurrentState;
            Buffer.BlockCopy(buffer, consumed, buffer, 0, used - consumed);
            used -= consumed;
            if (final && (!started || used != 0 || stack.Count != 0)) throw new JsonException("Documento incompleto.");
        }
    }

    internal static ExperimentResultsException Limit() => new(413, "processing_limit_exceeded",
        "Un registro supera el presupuesto de lectura. Consultá o descargá el archivo original.");
    private static void ValidateTokens(JsonElement value, int maximum)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                if (System.Text.Encoding.UTF8.GetByteCount(value.GetString()!) > maximum) throw Limit();
                break;
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                { if (System.Text.Encoding.UTF8.GetByteCount(property.Name) > maximum) throw Limit(); ValidateTokens(property.Value, maximum); }
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray()) ValidateTokens(item, maximum);
                break;
        }
    }
}
