using System.Buffers.Binary;
using System.Text;

namespace Twinput.Mcp;

/// <summary>
/// The few scrcpy v5.0.1 control messages this server uses (PC → phone) and the device messages it reads back.
/// Source: app/src/control_msg.c and device_msg.h at tag v5.0.1. Integers are big-endian.
/// </summary>
internal static class ScrcpyMessages
{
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

    public const byte TypeUhidCreate = 12;
    public const byte TypeUhidInput = 13;
    public const byte TypeUhidDestroy = 14;

    /// <summary>type(1) id(2) vendor(2) product(2) nameLen(1) name(ascii) descLen(2) desc</summary>
    public static byte[] UhidCreate(ushort id, string name, ReadOnlySpan<byte> descriptor)
    {
        byte[] n = Encoding.ASCII.GetBytes(name.Length > 127 ? name[..127] : name);
        var buf = new byte[10 + n.Length + descriptor.Length];
        buf[0] = TypeUhidCreate;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(1), id);
        // vendor 0 / product 0: the phone then uses its generic key layout (Generic.kl) for the keyboard.
        buf[7] = (byte)n.Length;
        n.CopyTo(buf, 8);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(8 + n.Length), (ushort)descriptor.Length);
        descriptor.CopyTo(buf.AsSpan(10 + n.Length));
        return buf;
    }

    /// <summary>type(1) id(2) size(2) data</summary>
    public static byte[] UhidInput(ushort id, ReadOnlySpan<byte> report)
    {
        var buf = new byte[5 + report.Length];
        buf[0] = TypeUhidInput;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(1), id);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(3), (ushort)report.Length);
        report.CopyTo(buf.AsSpan(5));
        return buf;
    }

    /// <summary>type(1) id(2)</summary>
    public static byte[] UhidDestroy(ushort id) => [TypeUhidDestroy, (byte)(id >> 8), (byte)id];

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
