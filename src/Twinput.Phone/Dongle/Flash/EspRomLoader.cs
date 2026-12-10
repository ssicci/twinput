using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Twinput.Phone.Dongle.Flash;

/// <summary>Raised when the ROM bootloader rejects a command or does not answer.</summary>
public sealed class EspRomException(string message) : IOException(message);

/// <summary>
/// The ESP32-S3 / ESP32-C3 ROM serial bootloader protocol, written from Espressif's published protocol description (esptool's
/// "serial protocol" documentation); esptool itself (GPL) is not used or bundled. Packets are SLIP frames:
/// request <c>00 op len16 checksum32 data</c>, response <c>01 op len16 value32 data</c>, where the ROM puts 4 status
/// bytes at the end of the data (status, error, 0, 0). Only the ROM loader is used (no RAM stub), so writes go in
/// 1 KB blocks, zlib-compressed (FLASH_DEFL_*), and the ROM erases each range when it begins.
/// </summary>
public sealed class EspRomLoader(IFlashSerial port, Action<string>? log = null)
{
    public const byte FlashBegin = 0x02, FlashData = 0x03, FlashEnd = 0x04, Sync = 0x08, WriteReg = 0x09, ReadReg = 0x0A,
        SpiSetParams = 0x0B, SpiAttach = 0x0D, FlashDeflBegin = 0x10, FlashDeflData = 0x11, FlashDeflEnd = 0x12, SpiFlashMd5 = 0x13,
        GetSecurityInfo = 0x14;

    /// <summary>The ROM loader's flash write block size.</summary>
    public const int BlockSize = 0x400;

    /// <summary>ESP32-S3: the value read at 0x40001000 (chip detect magic).</summary>
    public const uint Esp32S3Magic = 0x9;

    /// <summary>ESP32-C3: the values read at 0x40001000, one per silicon revision (ECO0/1, ECO3, ECO6, ECO7).</summary>
    public static readonly uint[] Esp32C3Magics = [0x6921506F, 0x1B31506F, 0x4881606F, 0x4361606F];

    /// <summary>The chip id GET_SECURITY_INFO reports (the same id as in an image header).</summary>
    public const uint Esp32S3ChipId = 9, Esp32C3ChipId = 5;

    public const uint ChipDetectMagicReg = 0x40001000;
    private const uint RtcCntlBase = 0x60008000;
    private const uint WdtWKey = 0x50D83AA1, SwdWKey = 0x8F1D312A, SwdAutoFeed = 1u << 31;

    /// <summary>
    /// Per-chip addresses (from Espressif's technical reference manuals, as esptool uses them): the ROM variable that says
    /// which port the loader talks on and its USB Serial/JTAG value, the RTC watchdog and super watchdog registers, and
    /// the "force download boot" register to clear before leaving the loader (none on the C3).
    /// </summary>
    internal sealed record ChipRegs(uint UartDevBufNo, uint UsbJtagSerial, uint WdtConfig0, uint WdtWProtect, uint SwdConf, uint SwdWProtect,
        uint? ForceDownloadBoot);

    internal static ChipRegs Regs(DongleChip chip) => chip switch
    {
        DongleChip.Esp32S3 => new(0x3FCEF14C, 4, RtcCntlBase + 0x98, RtcCntlBase + 0xB0, RtcCntlBase + 0xB4, RtcCntlBase + 0xB8, 0x6000812C),
        DongleChip.Esp32C3 => new(0x3FCDF07C, 3, RtcCntlBase + 0x90, RtcCntlBase + 0xA8, RtcCntlBase + 0xAC, RtcCntlBase + 0xB0, null),
        _ => throw new ArgumentOutOfRangeException(nameof(chip)),
    };

    /// <summary>The chip <see cref="Prepare"/> found, or null before it ran.</summary>
    public DongleChip? Chip { get; private set; }

    private const int DefaultTimeoutMs = 3000;
    private readonly byte[] _buf = new byte[4096];
    private readonly Queue<byte> _pending = new();

    private void Log(string m) => log?.Invoke("[flash] " + m);

    // ---- reset lines (USB Serial/JTAG: the controller turns DTR/RTS patterns into chip resets) ----

    /// <summary>Resets the chip into the ROM download mode (esptool's USB-JTAG-Serial sequence).</summary>
    public void ResetIntoBootloader(Action<int>? sleep = null)
    {
        sleep ??= Thread.Sleep;
        port.SetRts(false); port.SetDtr(false); port.SetRts(false);   // idle
        sleep(100);
        port.SetDtr(true); port.SetRts(false);                         // IO0 low
        sleep(100);
        port.SetRts(true); port.SetDtr(false); port.SetRts(true);     // reset, through (1,1) rather than (0,0)
        sleep(100);
        port.SetDtr(false); port.SetRts(false);                        // out of reset: runs the ROM loader
        sleep(50);
        _pending.Clear();
    }

    /// <summary>Leaves the loader and starts the firmware: clears "force download boot", then pulses RTS (chip reset).</summary>
    public void HardReset(Action<int>? sleep = null)
    {
        sleep ??= Thread.Sleep;
        // An unknown chip gets no register write, only the reset.
        if (Chip is { } chip && Regs(chip).ForceDownloadBoot is { } option1)
        {
            try { WriteRegister(option1, 0, 0x1); } catch (Exception ex) when (ex is IOException) { /* reset anyway */ }
        }
        port.SetDtr(false);
        port.SetRts(true);
        sleep(100);
        port.SetRts(false);
    }

    // ---- session setup ----

    /// <summary>SYNC until the loader answers (it replies several times; the extra replies are drained).</summary>
    public bool TrySync(int attempts = 8)
    {
        var payload = new byte[36];
        payload[0] = 0x07; payload[1] = 0x07; payload[2] = 0x12; payload[3] = 0x20;
        for (int i = 4; i < 36; i++) payload[i] = 0x55;
        for (int i = 0; i < attempts; i++)
        {
            try
            {
                port.DiscardInput();
                _pending.Clear();
                Send(Sync, payload, 0);
                if (ReadResponse(Sync, 150) != null)
                {
                    for (int k = 0; k < 7; k++) ReadResponse(Sync, 50);
                    port.DiscardInput();
                    _pending.Clear();
                    return true;
                }
            }
            catch (EspRomException) { /* not yet */ }
        }
        return false;
    }

    /// <summary>
    /// Detects the chip: the chip-detect magic at 0x40001000, and for a magic this code does not know (a newer silicon
    /// revision) the chip id from GET_SECURITY_INFO. Throws for any chip other than an ESP32-S3 or ESP32-C3.
    /// </summary>
    public DongleChip DetectChip()
    {
        uint magic = ReadRegister(ChipDetectMagicReg);
        if (magic == Esp32S3Magic) return DongleChip.Esp32S3;
        if (Array.IndexOf(Esp32C3Magics, magic) >= 0) return DongleChip.Esp32C3;
        uint? id = null;
        try
        {
            // flags(4) flash_crypt_cnt(1) key_purposes(7) chip_id(4) api_version(4); older ROMs stop before chip_id.
            var d = Check("security info", GetSecurityInfo, [], 0, DefaultTimeoutMs).Data;
            if (d.Length >= 16) id = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(12));
        }
        catch (EspRomException) { /* a ROM without the command */ }
        string idText = id is { } i ? $", chip id {i}" : "";
        return id switch
        {
            Esp32S3ChipId => DongleChip.Esp32S3,
            Esp32C3ChipId => DongleChip.Esp32C3,
            _ => throw new EspRomException($"unsupported chip (chip magic {magic:X}{idText})"),
        };
    }

    /// <summary>
    /// Checks the chip (it must be <paramref name="expected"/> when given), keeps its watchdogs from resetting it during
    /// a long write, and attaches the SPI flash. Returns the chip.
    /// </summary>
    public DongleChip Prepare(int flashSize, DongleChip? expected = null)
    {
        var chip = DetectChip();
        Chip = chip;   // so that HardReset uses this chip's registers even when the check below fails
        if (expected is { } want && chip != want)
            throw new EspRomException($"the board is an {chip.DisplayName()}, the image is for an {want.DisplayName()}");
        var r = Regs(chip);
        // Over USB Serial/JTAG the RTC watchdog and the super watchdog are not fed by the ROM loader (esptool does the same).
        if (ReadRegister(r.UartDevBufNo) == r.UsbJtagSerial)
        {
            WriteRegister(r.WdtWProtect, WdtWKey);
            WriteRegister(r.WdtConfig0, 0);
            WriteRegister(r.WdtWProtect, 0);
            WriteRegister(r.SwdWProtect, SwdWKey);
            WriteRegister(r.SwdConf, ReadRegister(r.SwdConf) | SwdAutoFeed);
            WriteRegister(r.SwdWProtect, 0);
        }
        Check("SPI attach", SpiAttach, new byte[8], 0, DefaultTimeoutMs);
        var p = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0), 0);              // flash id
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4), (uint)flashSize); // total size
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(8), 64 * 1024);      // block
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(12), 4 * 1024);      // sector
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(16), 256);           // page
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(20), 0xFFFF);        // status mask
        Check("set SPI parameters", SpiSetParams, p, 0, DefaultTimeoutMs);
        return chip;
    }

    // ---- flash ----

    /// <summary>Erases <paramref name="size"/> bytes at <paramref name="offset"/> (FLASH_BEGIN erases up front).</summary>
    public void Erase(int offset, int size)
    {
        Check("erase", FlashBegin, Words((uint)size, 0, BlockSize, (uint)offset, 0), 0, EraseTimeoutMs(size));
    }

    /// <summary>
    /// Writes one range compressed and checks its MD5 on the chip. <paramref name="progress"/> gets the uncompressed
    /// bytes done so far in this range.
    /// </summary>
    public void WriteRegion(int offset, ReadOnlySpan<byte> data, Action<int>? progress, CancellationToken ct)
    {
        byte[] compressed = Compress(data);
        int blocks = (compressed.Length + BlockSize - 1) / BlockSize;
        int eraseSize = (data.Length + BlockSize - 1) / BlockSize * BlockSize;   // the ROM wants whole blocks here
        Check("begin compressed write", FlashDeflBegin, Words((uint)eraseSize, (uint)blocks, BlockSize, (uint)offset, 0), 0, EraseTimeoutMs(eraseSize));
        for (int seq = 0; seq < blocks; seq++)
        {
            ct.ThrowIfCancellationRequested();
            int start = seq * BlockSize, len = Math.Min(BlockSize, compressed.Length - start);
            var block = compressed.AsSpan(start, len);
            var payload = new byte[16 + len];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), (uint)len);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), (uint)seq);
            block.CopyTo(payload.AsSpan(16));
            Check($"write block {seq}", FlashDeflData, payload, Checksum(block), 10_000);
            progress?.Invoke((int)((long)data.Length * (seq + 1) / blocks));
        }
        string want = Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();
        string got = Md5(offset, data.Length);
        if (got != want) throw new EspRomException($"MD5 mismatch at 0x{offset:X}: wrote {want}, flash has {got}");
        Log($"0x{offset:X6}: {data.Length} bytes ({compressed.Length} compressed) written and verified");
    }

    /// <summary>The flash's MD5 over a range, as lowercase hex.</summary>
    public string Md5(int offset, int size)
    {
        var data = Check("MD5", SpiFlashMd5, Words((uint)offset, (uint)size, 0, 0), 0, Math.Max(DefaultTimeoutMs, size / 1024 * 8)).Data;
        // ROM: 32 hex characters; a stub would send 16 raw bytes.
        return data.Length >= 32 ? System.Text.Encoding.ASCII.GetString(data, 0, 32).ToLowerInvariant()
             : data.Length >= 16 ? Convert.ToHexString(data, 0, 16).ToLowerInvariant()
             : throw new EspRomException("short MD5 reply");
    }

    public uint ReadRegister(uint address) => Check("read register", ReadReg, Words(address), 0, DefaultTimeoutMs).Value;

    public void WriteRegister(uint address, uint value, uint mask = 0xFFFFFFFF)
        => Check("write register", WriteReg, Words(address, value, mask, 0), 0, DefaultTimeoutMs);

    // ---- packets ----

    internal static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint c = 0xEF;
        foreach (byte b in data) c ^= b;
        return c;
    }

    internal static byte[] Compress(ReadOnlySpan<byte> data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, leaveOpen: true)) z.Write(data);
        return ms.ToArray();
    }

    private static byte[] Words(params uint[] words)
    {
        var b = new byte[words.Length * 4];
        for (int i = 0; i < words.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i * 4), words[i]);
        return b;
    }

    private static int EraseTimeoutMs(int size) => Math.Max(DefaultTimeoutMs, (int)(30_000L * size / (1024 * 1024)));

    internal readonly record struct Reply(uint Value, byte[] Data);

    /// <summary>Sends a command and checks the reply's status bytes (the last 4 data bytes for the ROM loader).</summary>
    private Reply Check(string what, byte op, byte[] data, uint checksum, int timeoutMs)
    {
        Send(op, data, checksum);
        var reply = ReadResponse(op, timeoutMs) ?? throw new EspRomException($"{what}: no reply");
        var d = reply.Data;
        if (d.Length < 2) throw new EspRomException($"{what}: short reply");
        int statusAt = d.Length >= 4 ? d.Length - 4 : d.Length - 2;
        if (d[statusAt] != 0) throw new EspRomException($"{what} failed (error 0x{d[statusAt + 1]:X2})");
        return new Reply(reply.Value, d[..statusAt]);
    }

    private void Send(byte op, byte[] data, uint checksum)
    {
        var packet = new byte[8 + data.Length];
        packet[0] = 0x00;
        packet[1] = op;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2), (ushort)data.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), checksum);
        data.CopyTo(packet, 8);
        port.Write(Slip.Encode(packet));
    }

    /// <summary>Reads frames until a response to <paramref name="op"/> arrives; null on timeout. Other bytes are skipped.</summary>
    private Reply? ReadResponse(byte op, int timeoutMs)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            var frame = ReadFrame(until);
            if (frame == null) return null;
            if (frame.Length < 8 || frame[0] != 0x01 || frame[1] != op) continue;
            return new Reply(BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4)), frame[8..]);
        }
    }

    private byte[]? ReadFrame(long until)
    {
        var frame = new List<byte>();
        bool inFrame = false, escape = false;
        while (true)
        {
            if (_pending.Count == 0)
            {
                int left = (int)(until - Environment.TickCount64);
                if (left <= 0) return null;
                int n = port.Read(_buf, Math.Min(left, 100));
                for (int i = 0; i < n; i++) _pending.Enqueue(_buf[i]);
                continue;
            }
            byte b = _pending.Dequeue();
            if (!inFrame)
            {
                if (b == Slip.End) inFrame = true;   // boot text before a frame is skipped
                continue;
            }
            if (b == Slip.End)
            {
                if (frame.Count == 0) continue;      // two ENDs in a row: a frame starts here
                return frame.ToArray();
            }
            if (escape)
            {
                frame.Add(b == Slip.EscEnd ? Slip.End : b == Slip.EscEsc ? Slip.Esc : b);
                escape = false;
            }
            else if (b == Slip.Esc) escape = true;
            else frame.Add(b);
        }
    }
}

/// <summary>SLIP framing (RFC 1055) as the ESP ROM loader uses it.</summary>
public static class Slip
{
    public const byte End = 0xC0, Esc = 0xDB, EscEnd = 0xDC, EscEsc = 0xDD;

    public static byte[] Encode(ReadOnlySpan<byte> packet)
    {
        var o = new List<byte>(packet.Length + 8) { End };
        foreach (byte b in packet)
        {
            if (b == End) { o.Add(Esc); o.Add(EscEnd); }
            else if (b == Esc) { o.Add(Esc); o.Add(EscEsc); }
            else o.Add(b);
        }
        o.Add(End);
        return o.ToArray();
    }
}
