using System.Collections.Concurrent;
using Twinput.Contracts;
using Twinput.Phone.Dongle;
using Twinput.Phone.Protocol;

namespace Twinput.Phone.Tests;

/// <summary>Media keys (Consumer Control) and the settable dongle name, firmware 0.5.0.</summary>
public class DongleMediaAndNameTests
{
    /// <summary>A dongle answering like firmware <see cref="Firmware"/>: STATUS with name=, and L / C from 0.5.0.</summary>
    private sealed class Dongle : IDongleConnection
    {
        public readonly BlockingCollection<string> Incoming = new();
        public readonly ConcurrentQueue<string> Written = new();
        public string Firmware = "0.5.0";
        public volatile string Name = "Twinput-3F2A";
        public volatile bool Lost;

        public void WriteLine(string line)
        {
            if (Lost) throw new IOException("gone");
            Written.Enqueue(line);
            bool v05 = DongleProtocol.SupportsMediaAndName(Firmware);
            if (line == "S")
                Incoming.Add($"STATUS proto=1 fw={Firmware} ble=connected bonds=1 queue=0 name={Name} pairing=closed left=0 iocap=2 screen=none uptime=1");
            else if (v05 && (line == "L" || line.StartsWith("L ")))
            {
                string suffix = line.Length > 2 ? line[2..] : "";
                if (suffix.Length != 0 && !DongleNames.IsValidSuffix(suffix)) { Incoming.Add("ERR bad name"); return; }
                Name = DongleNames.Prefix + (suffix.Length == 0 ? "3F2A" : suffix);
                Incoming.Add("EVENT name=" + Name);
                Incoming.Add("OK");
            }
            else if (!v05 && (line.StartsWith("L") || line.StartsWith("C ")))
                Incoming.Add("ERR unknown command");
        }

        public string? ReadLine(TimeSpan timeout)
        {
            if (Lost) throw new IOException("gone");
            return Incoming.TryTake(out var l, timeout) ? l : null;
        }

        public void Dispose() { }
    }

    private static async Task<(DonglePhoneLink Link, Dongle Conn)> Start(string firmware = "0.5.0", string name = "Twinput-3F2A")
    {
        var c = new Dongle { Firmware = firmware, Name = name };
        var link = new DonglePhoneLink(new DelegateTransport(c), DonglePhoneLinkTests.FastOptions());
        await link.StartAsync(CancellationToken.None);
        DonglePhoneLinkTests.WaitUntil(() => link.State == PhoneLinkState.Ready);
        return (link, c);
    }

    private sealed class DelegateTransport(IDongleConnection conn) : IDongleTransport
    {
        public IReadOnlyList<string> FindPorts() => ["COM7"];
        public IDongleConnection Open(string port) => conn;
    }

    private static List<string> Input(Dongle c) => c.Written.Where(l => l != "S" && !l.StartsWith("M ")).ToList();

    [Fact]
    public void Status_name_is_the_full_name_only_from_firmware_0_5_0()
    {
        var s = DongleProtocol.ParseStatus("STATUS proto=1 fw=0.5.0 ble=connected bonds=1 queue=0 name=Twinput-My_Fold-7 pairing=closed left=0 uptime=1")!;
        Assert.Equal("Twinput-My_Fold-7", s.Name);
        Assert.Equal("Twinput-My_Fold-7", DonglePhoneLink.NameFromStatus(s));
        var old = DongleProtocol.ParseStatus("STATUS proto=1 fw=0.4.3 ble=connected bonds=1 queue=0 name=Twinput pairing=closed left=0")!;
        Assert.Null(DonglePhoneLink.NameFromStatus(old));
        var oldUnique = DongleProtocol.ParseStatus("STATUS proto=1 fw=0.2.1 ble=connected bonds=1 queue=0 name=Twinput-5686 pairing=closed left=0")!;
        Assert.Null(DonglePhoneLink.NameFromStatus(oldUnique));   // not settable on that firmware
        var noName = DongleProtocol.ParseStatus("STATUS proto=1 fw=0.5.0 ble=connected bonds=1 queue=0")!;
        Assert.Null(noName.Name);
        Assert.Null(DonglePhoneLink.NameFromStatus(noName));
        Assert.Equal("Twinput-AB", DongleProtocol.ParseNameEvent("EVENT name=Twinput-AB"));
        Assert.Null(DongleProtocol.ParseNameEvent("EVENT pairing=open seconds=60"));
    }

    [Fact]
    public void Command_lines_for_media_keys_and_the_name()
    {
        Assert.Equal("C E9 1", DongleProtocol.ConsumerKey(ConsumerUsage.VolumeUp, true));
        Assert.Equal("C E9 0", DongleProtocol.ConsumerKey(ConsumerUsage.VolumeUp, false));
        Assert.Equal("C CD 1", DongleProtocol.ConsumerKey(ConsumerUsage.PlayPause, true));
        Assert.Equal("C B6 0", DongleProtocol.ConsumerKey(ConsumerUsage.PreviousTrack, false));
        Assert.Equal("L Desk_2", DongleProtocol.SetName("Desk_2"));
        Assert.Equal("L", DongleProtocol.SetName(""));
        Assert.True(DongleProtocol.SupportsMediaAndName("0.5.0"));
        Assert.True(DongleProtocol.SupportsMediaAndName("0.10.1"));
        Assert.False(DongleProtocol.SupportsMediaAndName("0.4.3"));
        Assert.False(DongleProtocol.SupportsMediaAndName(null));
    }

    [Fact]
    public async Task Dongle_name_comes_from_STATUS_and_is_cleared_when_the_dongle_goes()
    {
        var (link, c) = await Start();
        await using var _l = link;
        DonglePhoneLinkTests.WaitUntil(() => link.DongleName == "Twinput-3F2A");
        var seen = new ConcurrentQueue<string?>();
        link.DongleNameChanged += seen.Enqueue;
        c.Lost = true;
        DonglePhoneLinkTests.WaitUntil(() => link.DongleName == null);
        Assert.Equal([null], seen);
    }

    [Fact]
    public async Task Older_firmware_has_no_name()
    {
        var (link, c) = await Start(firmware: "0.4.3", name: "Twinput");
        await using var _l = link;
        Thread.Sleep(120);
        Assert.Null(link.DongleName);
        Assert.False(await link.SetDongleNameAsync("Desk"));
        Assert.DoesNotContain(c.Written, l => l.StartsWith('L'));
    }

    [Fact]
    public async Task SetDongleNameAsync_sends_valid_suffixes_raises_the_event_and_rejects_invalid_ones_without_sending()
    {
        var (link, c) = await Start();
        await using var _l = link;
        DonglePhoneLinkTests.WaitUntil(() => link.DongleName == "Twinput-3F2A");
        var seen = new ConcurrentQueue<string?>();
        link.DongleNameChanged += seen.Enqueue;

        foreach (var bad in new[] { "has space", "toolongsuffix1", "한글", "a.b", "x=y" })
            Assert.False(await link.SetDongleNameAsync(bad));
        Assert.DoesNotContain(c.Written, l => l.StartsWith('L'));

        Assert.True(await link.SetDongleNameAsync("My_Fold-7"));
        Assert.Contains("L My_Fold-7", c.Written);
        Assert.Equal("Twinput-My_Fold-7", link.DongleName);
        DonglePhoneLinkTests.WaitUntil(() => seen.Contains("Twinput-My_Fold-7"));

        Assert.True(await link.SetDongleNameAsync(""));      // back to the default
        Assert.Contains("L", c.Written);
        Assert.Equal("Twinput-3F2A", link.DongleName);
        Thread.Sleep(120);                                    // STATUS polls agree and raise nothing more
        Assert.Equal(["Twinput-My_Fold-7", "Twinput-3F2A"], seen);
    }

    [Fact]
    public async Task Media_keys_are_sent_in_phone_mode_and_Leave_releases_a_held_one()
    {
        var (link, c) = await Start();
        await using var _l = link;
        link.SendConsumerKey(ConsumerUsage.Mute, true);       // not in phone mode: dropped
        link.Enter(0.5, PhoneEntryEdge.Left);
        link.SendConsumerKey(ConsumerUsage.VolumeUp, true);
        link.SendConsumerKey(ConsumerUsage.VolumeUp, false);
        link.SendConsumerKey(ConsumerUsage.PlayPause, true);  // still held when leaving
        link.Leave();
        await link.SettledAsync().WaitAsync(TimeSpan.FromSeconds(10));
        DonglePhoneLinkTests.WaitUntil(() => c.Written.Contains("R"));
        Assert.Equal(["C E9 1", "C E9 0", "C CD 1", "C CD 0", "R"], Input(c));
    }

    [Fact]
    public async Task Older_firmware_ignores_media_keys()
    {
        var (link, c) = await Start(firmware: "0.4.3", name: "Twinput");
        await using var _l = link;
        link.Enter(0.5, PhoneEntryEdge.Left);
        link.SendConsumerKey(ConsumerUsage.VolumeUp, true);
        link.SendConsumerKey(ConsumerUsage.VolumeUp, false);
        link.Leave();
        await link.SettledAsync().WaitAsync(TimeSpan.FromSeconds(10));
        DonglePhoneLinkTests.WaitUntil(() => c.Written.Contains("R"));
        Assert.Equal(["R"], Input(c));
    }

    [Fact]
    public void Processor_releases_a_held_media_key_when_the_cursor_exits()
    {
        var sent = new List<string>();
        var p = new DongleInputProcessor(sent.Add, _ => { }, _ => { });
        p.Tracker.Gain = 1;
        p.Tracker.SetScreen(1000, 2000);
        p.Enter(0.5, PhoneEntryEdge.Left);
        sent.Clear();
        p.Consumer(ConsumerUsage.VolumeDown, true);
        p.Consumer(ConsumerUsage.Mute, false);               // never pressed: nothing sent
        p.Mouse(-100, 0, PhoneMouseButtons.None, 0);          // pushed back over the entry edge
        Assert.Equal(["C EA 1", "C EA 0", "R"], sent);
    }

    [Fact]
    public async Task AutoPhoneLink_forwards_the_name_and_media_keys_to_the_dongle()
    {
        var c = new Dongle();
        var dongle = new DonglePhoneLink(new DelegateTransport(c), DonglePhoneLinkTests.FastOptions());
        await using var auto = new AutoPhoneLink(dongle, new NoLink(), () => null);
        string? raised = null;
        auto.DongleNameChanged += n => raised = n;
        await auto.StartAsync(CancellationToken.None);
        DonglePhoneLinkTests.WaitUntil(() => auto.State == PhoneLinkState.Ready && auto.DongleName == "Twinput-3F2A");
        Assert.Equal("Twinput-3F2A", raised);
        Assert.True(await auto.SetDongleNameAsync("Desk"));
        Assert.Equal("Twinput-Desk", auto.DongleName);

        auto.Enter(0.5, PhoneEntryEdge.Left);
        auto.SendConsumerKey(ConsumerUsage.NextTrack, true);
        auto.Leave();
        DonglePhoneLinkTests.WaitUntil(() => c.Written.Contains("R"));
        Assert.Equal(["L Desk", "C B5 1", "C B5 0", "R"], Input(c));
    }

    [Fact]
    public void Usb_link_injects_android_keycodes_down_and_up_and_releases_on_leave()
    {
        var sent = new List<byte[]>();
        var p = new PhoneInputProcessor(sent.Add, _ => { });
        p.Tracker.SetScreen(1000, 2000);
        p.Enter(0.5, PhoneEntryEdge.Left);
        sent.Clear();
        p.Consumer(ConsumerUsage.VolumeUp, true);
        p.Consumer(ConsumerUsage.VolumeUp, false);
        p.Consumer(ConsumerUsage.Mute, true);
        p.Consumer(0x123, true);                              // unknown usage: ignored
        p.Leave();
        Assert.Equal(
            [
                [0, 0, 0, 0, 0, 24, 0, 0, 0, 0, 0, 0, 0, 0],
                [0, 1, 0, 0, 0, 24, 0, 0, 0, 0, 0, 0, 0, 0],
                [0, 0, 0, 0, 0, 164, 0, 0, 0, 0, 0, 0, 0, 0],
                [0, 1, 0, 0, 0, 164, 0, 0, 0, 0, 0, 0, 0, 0],
            ],
            sent);
        Assert.Equal(85, PhoneInputProcessor.AndroidKeycode(ConsumerUsage.PlayPause));
        Assert.Equal(87, PhoneInputProcessor.AndroidKeycode(ConsumerUsage.NextTrack));
        Assert.Equal(88, PhoneInputProcessor.AndroidKeycode(ConsumerUsage.PreviousTrack));
        Assert.Equal(86, PhoneInputProcessor.AndroidKeycode(ConsumerUsage.Stop));
        Assert.Equal(25, PhoneInputProcessor.AndroidKeycode(ConsumerUsage.VolumeDown));
        Assert.Equal(ControlMessages.InjectKeycode(0, 24), sent[0]);
    }

    private sealed class NoLink : IPhoneLink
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
