using System.Buffers.Binary;
using System.Text;

namespace Twinput.Mcp;

/// <summary>
/// The few scrcpy v5.0.1 control messages this server uses (PC → phone) and the device messages it reads back.
/// Source: app/src/control_msg.c and device_msg.h at tag v5.0.1. Integers are big-endian.
/// </summary>
internal static class ScrcpyMessages
{
    public const byte TypeInjectText = 1;
    public const byte TypeGetClipboard = 8;
    public const byte TypeSetClipboard = 9;

    public const byte DeviceClipboard = 0;
    public const byte DeviceAckClipboard = 1;
    public const byte DeviceUhidOutput = 2;

    /// <summary>SC_CONTROL_MSG_CLIPBOARD_TEXT_MAX_LENGTH: (1 &lt;&lt; 18) - 14 bytes of UTF-8.</summary>
    public const int MaxClipboardBytes = (1 << 18) - 14;

    /// <summary>type(1) sequence(8) paste(1) length(4) text(utf-8)</summary>
    public static byte[] SetClipboard(ulong sequence, string text, bool paste)
    {
        byte[] t = Encoding.UTF8.GetBytes(text);
        if (t.Length > MaxClipboardBytes) throw new ArgumentException($"text too long ({t.Length} bytes, max {MaxClipboardBytes})");
        var buf = new byte[14 + t.Length];
        buf[0] = TypeSetClipboard;
        BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(1), sequence);
        buf[9] = paste ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(10), (uint)t.Length);
        t.CopyTo(buf, 14);
        return buf;
    }

    /// <summary>SC_CONTROL_MSG_INJECT_TEXT_MAX_LENGTH: 300 bytes of UTF-8.</summary>
    public const int MaxInjectTextBytes = 300;

    /// <summary>
    /// type(1) length(4) text(utf-8). The server turns each character into key events (ASCII only in practice), so it
    /// does not touch the clipboard and shows no "copied" message.
    /// </summary>
    public static byte[] InjectText(string text)
    {
        byte[] t = Encoding.UTF8.GetBytes(text);
        if (t.Length > MaxInjectTextBytes) throw new ArgumentException($"text too long for one message ({t.Length} bytes, max {MaxInjectTextBytes})");
        var buf = new byte[5 + t.Length];
        buf[0] = TypeInjectText;
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(1), (uint)t.Length);
        t.CopyTo(buf, 5);
        return buf;
    }

    /// <summary>Splits text into pieces that each fit one INJECT_TEXT message, never inside a character.</summary>
    public static IEnumerable<string> InjectTextChunks(string text)
    {
        int start = 0;
        while (start < text.Length)
        {
            int len = Math.Min(MaxInjectTextBytes, text.Length - start); // ASCII: 1 byte per char
            while (len > 1 && Encoding.UTF8.GetByteCount(text.AsSpan(start, len)) > MaxInjectTextBytes) len--;
            if (len < text.Length - start && char.IsHighSurrogate(text[start + len - 1])) len--;
            yield return text.Substring(start, len);
            start += len;
        }
    }

    /// <summary>True when every character can be typed with INJECT_TEXT key events (printable ASCII, tab, newline).</summary>
    public static bool IsInjectable(string text) => text.All(c => c is (>= ' ' and <= '~') or '\n' or '\t');

    /// <summary>type(1) copy_key(1); copy_key 0 = none (just read the current clipboard).</summary>
    public static byte[] GetClipboard() => [TypeGetClipboard, 0];

    /// <summary>A decoded device message.</summary>
    public readonly record struct DeviceMessage(byte Type, ulong Sequence, string? Text);

    /// <summary>
    /// Reads one device message from the stream. Clipboard: type len(4) text; ack: type seq(8); uhid output:
    /// type id(2) size(2) data (skipped). Returns null at end of stream.
    /// </summary>
    public static async Task<DeviceMessage?> ReadAsync(Stream s, CancellationToken ct)
    {
        var head = new byte[1];
        if (!await ReadExactAsync(s, head, ct).ConfigureAwait(false)) return null;
        switch (head[0])
        {
            case DeviceClipboard:
            {
                var len = new byte[4];
                if (!await ReadExactAsync(s, len, ct).ConfigureAwait(false)) return null;
                var text = new byte[BinaryPrimitives.ReadUInt32BigEndian(len)];
                if (!await ReadExactAsync(s, text, ct).ConfigureAwait(false)) return null;
                return new DeviceMessage(DeviceClipboard, 0, Encoding.UTF8.GetString(text));
            }
            case DeviceAckClipboard:
            {
                var seq = new byte[8];
                if (!await ReadExactAsync(s, seq, ct).ConfigureAwait(false)) return null;
                return new DeviceMessage(DeviceAckClipboard, BinaryPrimitives.ReadUInt64BigEndian(seq), null);
            }
            case DeviceUhidOutput:
            {
                var hdr = new byte[4];
                if (!await ReadExactAsync(s, hdr, ct).ConfigureAwait(false)) return null;
                var data = new byte[BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(2))];
                if (!await ReadExactAsync(s, data, ct).ConfigureAwait(false)) return null;
                return new DeviceMessage(DeviceUhidOutput, 0, null);
            }
            default:
                throw new InvalidDataException($"unknown scrcpy device message type {head[0]}");
        }
    }

    private static async Task<bool> ReadExactAsync(Stream s, byte[] buf, CancellationToken ct)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }
}
