using System.Buffers;
using System.Text;
using System.Text.Json;

namespace CodexQuotaCore;

internal static class CodexTokenLog
{
    // Each returned record is valid only until the enumerator advances.
    internal static IEnumerable<ReadOnlyMemory<byte>> Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 1, FileOptions.SequentialScan);
        if (!PositionForUtf8(stream))
        {
            // Preserve the BOM-detected encodings accepted by StreamReader.
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                var utf8 = Encoding.UTF8.GetBytes(line);
                if (MayBeTokenCount(utf8)) yield return utf8;
            }
            yield break;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(32 * 1024);
        try
        {
            ArrayBufferWriter<byte>? pending = null;
            var skipping = false;
            int count;
            while ((count = stream.Read(buffer)) > 0)
            {
                for (var start = 0; start < count;)
                {
                    var newline = buffer.AsSpan(start, count - start).IndexOfAny((byte)'\n', (byte)'\r');
                    var complete = newline >= 0;
                    var end = complete ? start + newline : count;
                    ReadOnlyMemory<byte> line = buffer.AsMemory(start, end - start);
                    start = end + (complete ? 1 : 0);
                    if (skipping)
                    {
                        skipping = !complete;
                        continue;
                    }
                    if (pending is not null)
                    {
                        pending.Write(line.Span);
                        line = pending.WrittenMemory;
                    }

                    if (!MayBeTokenCount(line.Span))
                    {
                        pending = null;
                        skipping = !complete;
                    }
                    else if (complete)
                    {
                        pending = null;
                        if (!line.IsEmpty) yield return line;
                    }
                    else if (pending is null)
                    {
                        pending = new ArrayBufferWriter<byte>();
                        pending.Write(line.Span);
                    }
                }
            }

            if (pending is not null) yield return pending.WrittenMemory;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static bool PositionForUtf8(FileStream stream)
    {
        Span<byte> header = stackalloc byte[4];
        var count = stream.ReadAtLeast(header, header.Length, false);
        header = header[..count];
        stream.Position = header.StartsWith("\uFEFF"u8) ? 3 : 0;
        return !header.StartsWith(new byte[] { 0xFF, 0xFE }) &&
               !header.StartsWith(new byte[] { 0xFE, 0xFF }) &&
               !header.StartsWith(new byte[] { 0, 0, 0xFE, 0xFF });
    }

    // Codex writes the record type before large message or tool-result bodies. A partial
    // header is a candidate until its type is known, so a split header is never lost.
    private static bool MayBeTokenCount(ReadOnlySpan<byte> prefix)
    {
        var reader = new Utf8JsonReader(prefix, isFinalBlock: false, state: default);
        var inPayload = false;
        var eventMessage = false;
        var tokenCount = false;
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName) continue;
                var depth = reader.CurrentDepth;
                if (depth == 1) inPayload = reader.ValueTextEquals("payload"u8);
                if ((depth != 1 && !(depth == 2 && inPayload)) || !reader.ValueTextEquals("type"u8)) continue;
                if (!reader.Read()) return true;
                if (reader.TokenType != JsonTokenType.String ||
                    !reader.ValueTextEquals(depth == 1 ? "event_msg"u8 : "token_count"u8)) return false;
                if (depth == 1) eventMessage = true;
                else tokenCount = true;
                if (eventMessage && tokenCount) return true;
            }
            return reader.TokenType != JsonTokenType.EndObject || reader.CurrentDepth != 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
