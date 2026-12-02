using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using Twinput.Contracts;
using Twinput.Phone.Dongle;
using Twinput.Phone.Dongle.Flash;

namespace Twinput.Phone.Tests;

/// <summary>
/// A fake ESP32-S3 ROM loader behind a fake serial port: SLIP frames, the commands the flasher uses, a 4 MB flash.
/// It enters the loader only after the DTR/RTS reset sequence, and can fail a chosen data block once.
/// </summary>
internal sealed class FakeRom : IFlashSerial
{
    public readonly byte[] Flash = new byte[4 * 1024 * 1024];
    public readonly List<string> Commands = [];
    public bool InLoader, Reset, Disposed;
    public int FailBlockOnce = -1;      // throw IOException when this DEFL_DATA seq arrives (once)
    public bool NeverAnswer;            // a board that never reaches the loader
    private bool _dtr, _rts, _dtrSeen;
    private readonly Queue<byte> _out = new();
    private readonly List<byte> _in = [];
    private bool _inFrame, _esc;
    private int _deflOffset, _deflBlocks, _deflSeq;
    private MemoryStream? _deflData;

    public FakeRom() => Array.Fill(Flash, (byte)0xFF);

    public void SetDtr(bool on) { _dtr = on; if (on) _dtrSeen = true; }

    public void SetRts(bool on)
    {
        bool rising = on && !_rts;
        _rts = on;
        if (rising && _dtrSeen && !NeverAnswer) { InLoader = true; _dtrSeen = false; Commands.Add("reset-download"); }
        else if (rising && !_dtr) { if (InLoader) { InLoader = false; Reset = true; Commands.Add("reset-run"); } }
    }

    public void DiscardInput() => _out.Clear();

    public void Dispose() => Disposed = true;

    public int Read(byte[] buffer, int timeoutMs)
    {
        if (_out.Count == 0) { Thread.Sleep(1); return 0; }
        int n = 0;
        while (n < buffer.Length && _out.Count > 0) buffer[n++] = _out.Dequeue();
        return n;
    }

    public void Write(byte[] data)
    {
        foreach (byte b in data)
        {
            if (b == Slip.End)
            {
                if (_inFrame && _in.Count > 0) Handle(_in.ToArray());
                _in.Clear();
                _inFrame = true;
                continue;
            }
            if (_esc) { _in.Add(b == Slip.EscEnd ? Slip.End : Slip.Esc); _esc = false; }
            else if (b == Slip.Esc) _esc = true;
            else _in.Add(b);
        }
    }

    private void Handle(byte[] p)
    {
        if (!InLoader) return;
        byte op = p[1];
        int len = BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(2));
        uint chk = BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4));
        var d = p.AsSpan(8, len);
        var words = p[8..(8 + len)];
        uint W(int i) => BinaryPrimitives.ReadUInt32LittleEndian(words.AsSpan(i * 4));
        Commands.Add(op switch
        {
            EspRomLoader.Sync => "sync", EspRomLoader.ReadReg => $"read {W(0):X}", EspRomLoader.WriteReg => $"write {W(0):X}={W(1):X}",
            EspRomLoader.SpiAttach => "attach", EspRomLoader.SpiSetParams => $"params {W(1)}", EspRomLoader.FlashBegin => $"erase {W(3):X}+{W(0):X}",
            EspRomLoader.FlashDeflBegin => $"begin {W(3):X}", EspRomLoader.FlashDeflData => "data", EspRomLoader.SpiFlashMd5 => $"md5 {W(0):X}",
            _ => $"op {op:X}",
        });
        switch (op)
        {
            case EspRomLoader.Sync:
                for (int i = 0; i < 8; i++) Reply(op, 0x12345678, []);
                return;
            case EspRomLoader.ReadReg:
                Reply(op, W(0) switch { 0x40001000 => 9u, 0x3FCEF14C => 4u, _ => 0u }, []);
                return;
            case EspRomLoader.FlashBegin:
                Array.Fill(Flash, (byte)0xFF, (int)W(3), (int)W(0));
                break;
            case EspRomLoader.FlashDeflBegin:
                Assert.Equal(5 * 4, len);                    // ESP32-S3 ROM: 5 words (the last one: not encrypted)
                Assert.Equal(0, (int)W(0) % EspRomLoader.BlockSize);
                _deflOffset = (int)W(3); _deflBlocks = (int)W(1); _deflSeq = 0; _deflData = new MemoryStream();
                Array.Fill(Flash, (byte)0xFF, _deflOffset, (int)W(0));
                break;
            case EspRomLoader.FlashDeflData:
                int size = (int)W(0), seq = (int)W(1);
                if (seq == FailBlockOnce) { FailBlockOnce = -1; throw new IOException("cable wobble"); }
                Assert.Equal(_deflSeq++, seq);
                Assert.Equal(EspRomLoader.Checksum(d.Slice(16, size)), chk);
                _deflData!.Write(d.Slice(16, size));
                if (_deflSeq == _deflBlocks)
                {
                    _deflData.Position = 0;
                    using var z = new ZLibStream(_deflData, CompressionMode.Decompress);
                    using var plain = new MemoryStream();
                    z.CopyTo(plain);
                    plain.ToArray().CopyTo(Flash, _deflOffset);
                }
                break;
            case EspRomLoader.SpiFlashMd5:
                var hex = Convert.ToHexString(MD5.HashData(Flash.AsSpan((int)W(0), (int)W(1)))).ToLowerInvariant();
                Reply(op, 0, System.Text.Encoding.ASCII.GetBytes(hex));
                return;
        }
        Reply(op, 0, []);
    }

    private void Reply(byte op, uint value, byte[] data)
    {
        var r = new byte[8 + data.Length + 4];
        r[0] = 1; r[1] = op;
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(2), (ushort)(data.Length + 4));
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(4), value);
        data.CopyTo(r, 8);
        foreach (byte b in Slip.Encode(r)) _out.Enqueue(b);
    }
}

public class FlashTests
{
    /// <summary>A small merged image: bootloader at 0x0 (4 MB flash), partition table at 0x8000, app at 0x10000.</summary>
    internal static byte[] Image(int appSize = 40_000, byte seed = 1)
    {
        var img = new byte[0x10000 + appSize];
        Array.Fill(img, (byte)0xFF);
        img[0] = 0xE9; img[3] = 0x20;
        for (int i = 4; i < 0x5000; i++) img[i] = (byte)(i * 7 + seed);
        void Entry(int i, int type, int sub, int off, int size, string label)
        {
            var e = img.AsSpan(0x8000 + 32 * i, 32);
            e[0] = 0xAA; e[1] = 0x50; e[2] = (byte)type; e[3] = (byte)sub;
            BinaryPrimitives.WriteUInt32LittleEndian(e[4..], (uint)off);
            BinaryPrimitives.WriteUInt32LittleEndian(e[8..], (uint)size);
            e.Slice(12, 16).Clear();
            System.Text.Encoding.ASCII.GetBytes(label).CopyTo(e[12..]);
            e.Slice(28, 4).Clear();
        }
        Entry(0, 1, 0x02, 0x9000, 0x6000, "nvs");
        Entry(1, 1, 0x01, 0xF000, 0x1000, "phy_init");
        Entry(2, 0, 0x00, 0x10000, 0x180000, "factory");
        var rnd = new Random(seed);
        rnd.NextBytes(img.AsSpan(0x10000, appSize));
        img[0x10000] = 0xE9;
        return img;
    }

    private static DongleFlasher Flasher(FakeRom rom) => new(_ => rom, sleep: _ => { });

    [Fact]
    public void Slip_escapes_the_frame_bytes()
        => Assert.Equal(new byte[] { 0xC0, 1, 0xDB, 0xDC, 0xDB, 0xDD, 2, 0xC0 }, Slip.Encode([1, 0xC0, 0xDB, 2]));

    [Fact]
    public void Image_regions_skip_the_data_partitions()
    {
        var image = new DongleFirmwareImage(Image());
        Assert.Equal(4 * 1024 * 1024, image.FlashSize);
        Assert.Equal([(0, 0x9000), (0x10000, 40_000)], image.Regions);
        Assert.Equal(["nvs", "phy_init", "factory"], image.Partitions.Select(p => p.Label));
    }

    [Theory]
    [InlineData("Twinput-Dongle-0.4.1.bin", "0.4.1")]
    [InlineData("twinput-dongle-10.0.12.bin", "10.0.12")]
    [InlineData("Twinput-Dongle.bin", null)]
    [InlineData("other.bin", null)]
    public void Version_comes_from_the_file_name(string name, string? version)
        => Assert.Equal(version, DongleFirmwareImage.VersionFromName(name));

    [Theory]
    [InlineData("0.4.2", "0.4.1", true)]
    [InlineData("0.10.0", "0.9.9", true)]
    [InlineData("0.4.1", "0.4.1", false)]
    [InlineData("0.4.0", "0.4.1", false)]
    [InlineData(null, "0.4.1", false)]
    [InlineData("0.4.1", null, false)]
    public void Update_is_offered_only_for_a_newer_bundled_version(string? bundled, string? installed, bool newer)
        => Assert.Equal(newer, DongleFirmwareImage.IsNewer(bundled, installed));

    [Fact]
    public void Not_an_image_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => new DongleFirmwareImage(new byte[0x20000]));
        var noTable = Image();
        noTable.AsSpan(0x8000, 0x1000).Fill(0xFF);
        Assert.Throws<InvalidDataException>(() => new DongleFirmwareImage(noTable));
    }

    [Fact]
    public void Writes_bootloader_and_app_keeps_the_pairings_and_restarts_the_dongle()
    {
        var rom = new FakeRom();
        rom.Flash.AsSpan(0x9000, 0x6000).Fill(0x42);   // NVS: the phone pairings
        var data = Image();
        var progress = new List<double>();
        Flasher(rom).Write("COM9", new DongleFirmwareImage(data), new SyncProgress(progress.Add), CancellationToken.None);

        Assert.True(data.AsSpan(0, 0x9000).SequenceEqual(rom.Flash.AsSpan(0, 0x9000)));
        Assert.True(data.AsSpan(0x10000).SequenceEqual(rom.Flash.AsSpan(0x10000, data.Length - 0x10000)));
        Assert.All(rom.Flash.AsSpan(0x9000, 0x6000).ToArray(), b => Assert.Equal(0x42, b));
        Assert.True(rom.Reset);
        Assert.Equal(1.0, progress[^1]);
        Assert.True(progress.SequenceEqual(progress.Order()));

        // reset → sync → chip check → watchdogs (USB Serial/JTAG) → attach → params → regions with MD5 → leave download mode
        var c = rom.Commands;
        Assert.Equal("reset-download", c[0]);
        Assert.Equal("sync", c[1]);
        Assert.Equal("read 40001000", c[2]);
        Assert.Contains("write 600080B0=50D83AA1", c);
        int attach = c.IndexOf("attach");
        Assert.Equal("params 4194304", c[attach + 1]);
        Assert.True(c.IndexOf("begin 0") > attach);
        Assert.True(c.IndexOf("md5 0") < c.IndexOf("begin 10000"));
        Assert.Contains("md5 10000", c);
        Assert.DoesNotContain(c, x => x.StartsWith("erase"));
        Assert.Equal("write 6000812C=0", c[^2]);
        Assert.Equal("reset-run", c[^1]);
    }

    [Fact]
    public void A_failed_write_can_simply_be_retried()
    {
        var rom = new FakeRom { FailBlockOnce = 3 };
        var data = Image(60_000, seed: 3);
        var image = new DongleFirmwareImage(data);
        Assert.Throws<IOException>(() => Flasher(rom).Write("COM9", image, null, CancellationToken.None));
        Assert.True(rom.Disposed);

        Flasher(rom).Write("COM9", image, null, CancellationToken.None);
        Assert.True(data.AsSpan(0x10000).SequenceEqual(rom.Flash.AsSpan(0x10000, data.Length - 0x10000)));
    }

    [Fact]
    public void Cancelling_resets_the_dongle_out_of_download_mode()
    {
        var rom = new FakeRom();
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p => { if (p > 0.3) cts.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => Flasher(rom).Write("COM9", new DongleFirmwareImage(Image(200_000)), progress, cts.Token));
        Assert.True(rom.Reset);
        Assert.False(rom.InLoader);
    }

    [Fact]
    public void A_board_that_never_enters_the_loader_fails_without_writing()
    {
        var rom = new FakeRom { NeverAnswer = true };
        var flasher = new DongleFlasher(_ => rom, sleep: _ => { }) { ConnectAttempts = 2 };
        Assert.Throws<EspRomException>(() => flasher.Write("COM9", new DongleFirmwareImage(Image()), null, CancellationToken.None));
        Assert.All(rom.Flash.AsSpan(0, 0x9000).ToArray(), b => Assert.Equal(0xFF, b));
    }

    [Fact]
    public void Erase_all_clears_the_pairings_too()
    {
        var rom = new FakeRom();
        rom.Flash.AsSpan(0x9000, 0x6000).Fill(0x42);
        Flasher(rom).Write("COM9", new DongleFirmwareImage(Image()), null, CancellationToken.None, eraseAll: true);
        Assert.Contains("erase 0+400000", rom.Commands);
        Assert.All(rom.Flash.AsSpan(0x9000, 0x6000).ToArray(), b => Assert.Equal(0xFF, b));
    }

    /// <summary>Progress&lt;T&gt; posts to the thread pool; tests need the calls in order and done on return.</summary>
    internal sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}

public class DongleFirmwareLinkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "twinput-fw-" + Guid.NewGuid().ToString("N"));

    public DongleFirmwareLinkTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public async Task Installed_and_bundled_versions_and_an_update_that_reconnects()
    {
        File.WriteAllBytes(Path.Combine(_dir, "Twinput-Dongle-0.4.0.bin"), FlashTests.Image(seed: 5));
        File.WriteAllBytes(Path.Combine(_dir, "Twinput-Dongle-0.5.0.bin"), FlashTests.Image(seed: 6));
        var rom = new FakeRom();
        var c = new DonglePhoneLinkTests.FakeConnection { Ble = "connected" };   // STATUS fw=0.1.0
        var t = new DonglePhoneLinkTests.FakeTransport { Ports = ["COM5"], Next = c };
        int flashOpens = 0;
        var o = DonglePhoneLinkTests.FastOptions();
        await using var link = new DonglePhoneLink(t, new DongleLinkOptions
        {
            PollInterval = o.PollInterval, StatusInterval = o.StatusInterval, Pause = o.Pause,
            FirmwareFolder = _dir, FlashSleep = _ => { },
            OpenFlashPort = port => { Assert.Equal("COM5", port); flashOpens++; return rom; },
        });
        IPhoneLink auto = new AutoPhoneLink(link, new NullAdb(), () => null);
        var seen = new System.Collections.Concurrent.ConcurrentQueue<DongleFirmware?>();
        auto.DongleFirmwareChanged += seen.Enqueue;
        Assert.Null(auto.DongleFirmware);
        await link.StartAsync(CancellationToken.None);
        DonglePhoneLinkTests.WaitUntil(() => link.State == PhoneLinkState.Ready);
        Assert.Equal(new DongleFirmware("0.1.0", "0.5.0", true, false), auto.DongleFirmware);

        var c2 = new DonglePhoneLinkTests.FakeConnection { Ble = "connected" };
        t.Next = c2;   // what the reconnect after the restart opens
        Assert.True(await auto.UpdateDongleFirmwareAsync(null, CancellationToken.None));
        Assert.Equal(1, flashOpens);
        Assert.True(rom.Reset);
        var newest = FlashTests.Image(seed: 6);
        Assert.True(newest.AsSpan(0x10000).SequenceEqual(rom.Flash.AsSpan(0x10000, newest.Length - 0x10000)));
        Assert.True(c.Disposed || SpinWait.SpinUntil(() => c.Disposed, 3000));   // the normal connection let go of the port
        Assert.Contains(seen, f => f is { Updating: true });
        DonglePhoneLinkTests.WaitUntil(() => link.State == PhoneLinkState.Ready);   // back after the restart
        Assert.Equal(new DongleFirmware("0.1.0", "0.5.0", true, false), auto.DongleFirmware);   // the fake still says 0.1.0
    }

    [Fact]
    public async Task No_update_without_a_dongle_or_without_bundled_firmware()
    {
        var o = DonglePhoneLinkTests.FastOptions();
        await using var none = new DonglePhoneLink(new DonglePhoneLinkTests.FakeTransport(), new DongleLinkOptions
        {
            PollInterval = o.PollInterval, Pause = o.Pause, FirmwareFolder = _dir,
            OpenFlashPort = _ => throw new InvalidOperationException("must not open"),
        });
        File.WriteAllBytes(Path.Combine(_dir, "Twinput-Dongle-0.5.0.bin"), FlashTests.Image());
        await none.StartAsync(CancellationToken.None);
        Assert.False(await none.UpdateDongleFirmwareAsync(null, CancellationToken.None));   // never saw a dongle
        Assert.Null(none.DongleFirmware);

        var c = new DonglePhoneLinkTests.FakeConnection { Ble = "connected" };
        await using var noImage = new DonglePhoneLink(new DonglePhoneLinkTests.FakeTransport { Ports = ["COM5"], Next = c }, new DongleLinkOptions
        {
            PollInterval = o.PollInterval, StatusInterval = o.StatusInterval, Pause = o.Pause, FirmwareFolder = Path.Combine(_dir, "missing"),
            OpenFlashPort = _ => throw new InvalidOperationException("must not open"),
        });
        await noImage.StartAsync(CancellationToken.None);
        DonglePhoneLinkTests.WaitUntil(() => noImage.State == PhoneLinkState.Ready);
        Assert.Equal(new DongleFirmware("0.1.0", null, false, false), noImage.DongleFirmware);
        Assert.False(await noImage.UpdateDongleFirmwareAsync(null, CancellationToken.None));
    }

    [Fact]
    public async Task A_failed_update_is_reported_and_can_be_retried_on_the_same_port()
    {
        File.WriteAllBytes(Path.Combine(_dir, "Twinput-Dongle-0.5.0.bin"), FlashTests.Image(seed: 7));
        var rom = new FakeRom { FailBlockOnce = 2 };
        var c = new DonglePhoneLinkTests.FakeConnection { Ble = "connected" };
        var t = new DonglePhoneLinkTests.FakeTransport { Ports = ["COM5"], Next = c };
        var o = DonglePhoneLinkTests.FastOptions();
        await using var link = new DonglePhoneLink(t, new DongleLinkOptions
        {
            PollInterval = o.PollInterval, StatusInterval = o.StatusInterval, Pause = o.Pause,
            FirmwareFolder = _dir, FlashSleep = _ => { }, OpenFlashPort = _ => rom,
        });
        await link.StartAsync(CancellationToken.None);
        DonglePhoneLinkTests.WaitUntil(() => link.State == PhoneLinkState.Ready);
        t.Ports = [];   // after the failure the board does not answer STATUS (sitting in the boot ROM)
        Assert.False(await link.UpdateDongleFirmwareAsync(null, CancellationToken.None));
        Assert.Contains("cable wobble", link.LastUpdateError);
        Assert.Null(link.Port);
        Assert.True(await link.UpdateDongleFirmwareAsync(null, CancellationToken.None));   // the port it was seen on
        Assert.Null(link.LastUpdateError);
    }

    private sealed class NullAdb : IPhoneLink
    {
        public PhoneLinkState State => PhoneLinkState.Disconnected;
        public event Action<PhoneLinkState>? StateChanged { add { } remove { } }
        public event Action<double>? ExitRequested { add { } remove { } }
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public void Enter(double yRatio) { }
        public void Leave() { }
        public void SendMouse(int dx, int dy, PhoneMouseButtons buttons, int wheel) { }
        public void SendKeyboard(byte modifiers, ReadOnlySpan<byte> keys) { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
