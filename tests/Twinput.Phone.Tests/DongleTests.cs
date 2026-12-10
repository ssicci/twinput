using System.Collections.Concurrent;
using System.Diagnostics;
using Twinput.Contracts;
using Twinput.Phone.Dongle;

namespace Twinput.Phone.Tests;

public class DongleProtocolTests
{
    [Fact]
    public void Mouse_line_uses_contract_buttons_and_clamps_wheel()
    {
        Assert.Equal("M 12 -3 9 -127", DongleProtocol.Mouse(12, -3, PhoneMouseButtons.Left | PhoneMouseButtons.Back, -500));
        Assert.Equal("M 0 0 16 0", DongleProtocol.Mouse(0, 0, PhoneMouseButtons.Forward, 0));
    }

    [Fact]
    public void Large_moves_are_split_into_report_sized_lines()
    {
        var lines = DongleProtocol.MouseChunked(-70000, 10, PhoneMouseButtons.None, 2).ToList();
        Assert.Equal(["M -32767 10 0 2", "M -32767 0 0 0", "M -4466 0 0 0"], lines);
    }

    [Fact]
    public void Keyboard_line_is_hex_and_drops_trailing_empty_keys()
    {
        Assert.Equal("K 2 B", DongleProtocol.Keyboard(0x02, [0x0B, 0, 0, 0, 0, 0]));
        Assert.Equal("K 0", DongleProtocol.Keyboard(0, new byte[6]));
        Assert.Equal("K 0 90", DongleProtocol.Keyboard(0, [0x90]));          // Korean/English key passes through
        Assert.Equal("K 1 4 5 6 7 8 9", DongleProtocol.Keyboard(1, [4, 5, 6, 7, 8, 9, 10]));
    }

    [Fact]
    public void Status_and_events_are_parsed_and_unknown_fields_ignored()
    {
        var s = DongleProtocol.ParseStatus("STATUS proto=1 fw=0.1.0 ble=connected bonds=1 queue=0 uptime=5 future=x");
        Assert.Equal(new DongleStatus(1, "0.1.0", DongleBle.Connected, 1), s);
        Assert.Null(DongleProtocol.ParseStatus("ESP-ROM:esp32s3-20210327"));
        Assert.Null(DongleProtocol.ParseStatus("STATUS fw=1"));
        Assert.Equal(DongleBle.Advertising, DongleProtocol.ParseBleEvent("EVENT ble=advertising"));
        Assert.Null(DongleProtocol.ParseBleEvent("EVENT disconnect reason=0x13"));
    }
}

public class DongleInputProcessorTests
{
    private readonly List<string> _sent = [];
    private readonly List<double> _exits = [];
    private readonly List<int> _pauses = [];

    private DongleInputProcessor Create(double gain = 1)
    {
        var p = new DongleInputProcessor(_sent.Add, _exits.Add, _pauses.Add);
        p.Tracker.Gain = gain;
        p.Tracker.SetScreen(1000, 2000);
        return p;
    }

    [Fact]
    public void Enter_pushes_to_the_corner_then_pauses_then_moves_along_the_edge()
    {
        var p = Create();
        p.Enter(0.5, PhoneEntryEdge.Left);
        Assert.Equal(["M -4000 -4000 0 0", "M 0 1000 0 0"], _sent);
        Assert.Equal([60], _pauses);
    }

    [Fact]
    public void Pushing_past_the_entry_edge_releases_and_requests_exit()
    {
        var p = Create();
        p.Enter(0.25, PhoneEntryEdge.Left);
        _sent.Clear();
        p.Mouse(-10, 0, PhoneMouseButtons.None, 0);   // pushed 10 < 24
        p.Mouse(-20, 0, PhoneMouseButtons.None, 0);   // pushed 30 → exit
        Assert.Equal(["M -10 0 0 0", "R"], _sent);
        var r = Assert.Single(_exits);
        Assert.Equal(0.25, r, 2);
        Assert.False(p.InPhoneMode);
    }

    [Fact]
    public void Dragging_does_not_exit_and_buttons_pass_through()
    {
        var p = Create();
        p.Enter(0.5, PhoneEntryEdge.Left);
        _sent.Clear();
        p.Mouse(-100, 0, PhoneMouseButtons.Left, 0);  // pushed past the edge while dragging: no exit
        p.Mouse(50, 0, PhoneMouseButtons.Back, 0);    // back inside
        p.Mouse(0, 0, PhoneMouseButtons.None, -3);
        Assert.Equal(["M -100 0 1 0", "M 50 0 8 0", "M 0 0 0 -3"], _sent);
        Assert.Empty(_exits);
    }

    [Fact]
    public void Leave_sends_release_and_input_outside_phone_mode_is_dropped()
    {
        var p = Create();
        p.Mouse(5, 5, PhoneMouseButtons.None, 0);
        p.Keyboard(0, [4]);
        Assert.Empty(_sent);
        p.Enter(0, PhoneEntryEdge.Right);
        _sent.Clear();
        p.Keyboard(0, [0x90]);
        p.Leave();
        Assert.Equal(["K 0 90", "R"], _sent);
    }

    [Fact]
    public void Resize_in_phone_mode_rehomes_at_the_same_edge_ratio()
    {
        var p = Create();
        p.Enter(0.5, PhoneEntryEdge.Left);
        _sent.Clear();
        p.Resize(2000, 1000);
        Assert.Equal(["M -4000 -4000 0 0", "M 0 500 0 0"], _sent);
    }
}

public class DonglePhoneLinkTests
{
    internal sealed class FakeConnection : IDongleConnection
    {
        public readonly BlockingCollection<string> Incoming = new();
        public readonly ConcurrentQueue<string> Written = new();
        public volatile bool Lost;
        public string Ble = "advertising";
        public volatile bool Disposed;
        /// <summary>Behave like firmware 0.2.0 (pairing control): STATUS has name/pairing/left, P and B work.</summary>
        public bool Pairing;
        public volatile bool PairingOpen;
        public volatile int Bonds = 1;
        public volatile bool AwaitingEntry;
        /// <summary>The STATUS screen field of firmware 0.4.0+ (companion service).</summary>
        public volatile string ScreenField = "screen=none";
        /// <summary>The STATUS chip field of firmware 0.6.0+ ("chip=esp32c3"); empty: older firmware without it.</summary>
        public string ChipField = "";

        public void WriteLine(string line)
        {
            if (Lost) throw new IOException("gone");
            Written.Enqueue(line);
            if (line == "S")
                Incoming.Add(Pairing
                    ? $"STATUS proto=1 fw=0.2.0 ble={Ble} bonds={Bonds} queue=0 name=Twinput-5686 pairing={(PairingOpen ? "open" : "closed")} left={(PairingOpen ? 60 : 0)} iocap=2 {ScreenField} uptime=1"
                    : $"STATUS proto=1 fw=0.1.0 {ChipField} ble={Ble} bonds=1 queue=0");
            else if (Pairing && line.StartsWith("P "))
            {
                int sec = int.Parse(line[2..]);
                Incoming.Add("OK");
                PairingOpen = sec > 0;
                Incoming.Add(sec > 0 ? $"EVENT pairing=open seconds={sec}" : "EVENT pairing=closed");
            }
            else if (Pairing && line == "B") { Bonds = 0; Incoming.Add("OK"); }
            else if (Pairing && line.StartsWith("N ")) Incoming.Add(AwaitingEntry ? "OK" : "ERR nothing to answer");
        }

        public string? ReadLine(TimeSpan timeout)
        {
            if (Lost) throw new IOException("gone");
            return Incoming.TryTake(out var l, timeout) ? l : null;
        }

        public void Dispose() => Disposed = true;
    }

    internal sealed class FakeTransport : IDongleTransport
    {
        public List<string> Ports = [];
        public FakeConnection? Next;
        public IReadOnlyList<string> FindPorts() => Ports.ToList();
        public IDongleConnection Open(string port) => Next ?? throw new IOException("no device");
    }

    internal static DongleLinkOptions FastOptions() => new()
    {
        PollInterval = TimeSpan.FromMilliseconds(20),
        StatusInterval = TimeSpan.FromMilliseconds(50),
        Pause = _ => { },
    };

    internal static void WaitUntil(Func<bool> cond)
    {
        var sw = Stopwatch.StartNew();
        while (!cond())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException(); // generous: the first run after a build is slow
            Thread.Sleep(10);
        }
    }

    [Fact]
    public async Task State_follows_dongle_presence_and_phone_connection()
    {
        var t = new FakeTransport();
        await using var link = new DonglePhoneLink(t, FastOptions());
        var states = new ConcurrentQueue<PhoneLinkState>();
        link.StateChanged += states.Enqueue;
        await link.StartAsync(CancellationToken.None);
        Thread.Sleep(60);
        Assert.Equal(PhoneLinkState.Disconnected, link.State);

        var c = new FakeConnection();
        t.Next = c;
        t.Ports = ["COM9"];
        WaitUntil(() => link.State == PhoneLinkState.Connecting);
        Assert.Equal("COM9", link.Port);

        c.Incoming.Add("EVENT ble=connected");
        c.Ble = "connected";
        WaitUntil(() => link.State == PhoneLinkState.Ready);

        c.Ble = "advertising";
        c.Incoming.Add("EVENT ble=advertising");
        WaitUntil(() => link.State == PhoneLinkState.Connecting);

        t.Ports = [];
        c.Lost = true;
        WaitUntil(() => link.State == PhoneLinkState.Disconnected);
        WaitUntil(() => c.Disposed);   // closed on a pool thread (a serial port can block in Dispose)
        Assert.Equal([PhoneLinkState.Connecting, PhoneLinkState.Ready, PhoneLinkState.Connecting, PhoneLinkState.Disconnected], states);
    }

    [Fact]
    public async Task Without_a_learned_size_the_unfolded_reference_screen_is_assumed()
    {
        await using var guess = new DonglePhoneLink(new FakeTransport(), FastOptions());
        Assert.Equal((1968, 2184), guess.ScreenSize);
        await using var learned = new DonglePhoneLink(new FakeTransport(), new DongleLinkOptions { ScreenSize = (1080, 2520) });
        Assert.Equal((1080, 2520), learned.ScreenSize);
    }

    /// <summary>Works like a dongle until <see cref="Pull"/>; then every call (read, write, dispose) blocks for good, as a pulled USB serial device did on Windows.</summary>
    internal sealed class PullableConnection : IDongleConnection
    {
        private readonly FakeConnection _inner = new() { Ble = "connected" };
        private readonly ManualResetEventSlim _never = new();
        public volatile bool Pulled;
        public void Pull() => Pulled = true;
        public void WriteLine(string line) { if (Pulled) _never.Wait(); _inner.WriteLine(line); }
        public string? ReadLine(TimeSpan timeout) { if (Pulled) _never.Wait(); return _inner.ReadLine(timeout); }
        public void Dispose() { if (Pulled) _never.Wait(); }
    }

    [Fact]
    public async Task A_pulled_dongle_whose_calls_block_is_detected_and_a_replugged_one_is_used_again()
    {
        var first = new PullableConnection();
        var t = new FakeTransport { Ports = ["COM5"] };
        var opened = new ConcurrentQueue<string>();
        IDongleConnection? next = first;
        var transport = new DelegateTransport(() => t.Ports, port => { opened.Enqueue(port); return next ?? throw new IOException("gone"); });
        var o = FastOptions();
        await using var link = new DonglePhoneLink(transport, new DongleLinkOptions
        {
            PollInterval = o.PollInterval, StatusInterval = o.StatusInterval, Pause = o.Pause, StatusTimeout = TimeSpan.FromMilliseconds(300),
        });
        await link.StartAsync(CancellationToken.None);
        WaitUntil(() => link.State == PhoneLinkState.Ready);
        link.Enter(0.5, PhoneEntryEdge.Left);

        // Pull: the port stays listed for a moment (Windows keeps the name while a handle is open), every call blocks.
        first.Pull();
        next = null;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 200; i++) link.SendMouse(1, 0, PhoneMouseButtons.None, 0);
        link.SendKeyboard(0, [4]);
        Assert.True(sw.ElapsedMilliseconds < 200, $"Send* blocked for {sw.ElapsedMilliseconds} ms");
        t.Ports = [];
        WaitUntil(() => link.State == PhoneLinkState.Disconnected);
        Assert.Null(link.Port);

        // Plug back in, possibly under another COM number: used again without a restart.
        next = new FakeConnection { Ble = "connected" };
        t.Ports = ["COM6"];
        WaitUntil(() => link.State == PhoneLinkState.Ready);
        Assert.Equal("COM6", link.Port);
    }

    [Fact]
    public async Task A_port_whose_open_blocks_is_skipped()
    {
        var gate = new ManualResetEventSlim();
        int attempts = 0;
        var transport = new DelegateTransport(() => ["COM7"], _ => { Interlocked.Increment(ref attempts); gate.Wait(); throw new IOException("late"); });
        var o = FastOptions();
        var logs = new ConcurrentQueue<string>();
        await using var logged = new DonglePhoneLink(transport, new DongleLinkOptions
        {
            PollInterval = o.PollInterval, Pause = o.Pause, OpenTimeout = TimeSpan.FromMilliseconds(100), Log = logs.Enqueue,
        });
        await logged.StartAsync(CancellationToken.None);
        WaitUntil(() => Volatile.Read(ref attempts) >= 3);   // keeps trying instead of hanging on the first attempt
        Assert.Equal(1, logs.Count(l => l.Contains("open timed out")));   // the same problem is logged once
        Assert.Equal(PhoneLinkState.Disconnected, logged.State);
        gate.Set();
    }

    [Fact]
    public async Task A_port_without_a_status_reply_is_not_used()
    {
        var silent = new SilentConnection();
        var t = new FakeTransport { Ports = ["COM3"] };
        var opened = 0;
        var transport = new DelegateTransport(() => t.Ports, _ => { opened++; return silent; });
        var o = FastOptions();
        await using var link = new DonglePhoneLink(transport, new DongleLinkOptions
        {
            PollInterval = o.PollInterval, StatusInterval = o.StatusInterval, Pause = o.Pause, ProbeTimeout = TimeSpan.FromMilliseconds(100),
        });
        await link.StartAsync(CancellationToken.None);
        WaitUntil(() => opened >= 2);
        Assert.Equal(PhoneLinkState.Disconnected, link.State);
        WaitUntil(() => silent.Disposed);
    }

    [Fact]
    public async Task Input_is_sent_as_protocol_lines_only_when_ready()
    {
        var c = new FakeConnection { Ble = "connected" };
        var t = new FakeTransport { Ports = ["COM9"], Next = c };
        await using var link = new DonglePhoneLink(t, FastOptions());
        link.SendMouse(1, 1, PhoneMouseButtons.None, 0);   // not started: ignored
        await link.StartAsync(CancellationToken.None);
        WaitUntil(() => link.State == PhoneLinkState.Ready);

        link.Enter(0.5, PhoneEntryEdge.Left);
        link.SendMouse(30, 0, PhoneMouseButtons.Right, 1);
        link.SendKeyboard(0x02, [0x0B]);
        link.Leave();
        WaitUntil(() => c.Written.Contains("R"));
        var input = c.Written.Where(l => l != "S").ToList();
        Assert.Equal(4 + 1, input.Count);  // two entry moves, mouse, key, release
        Assert.StartsWith("M -", input[0]);
        Assert.Equal(["M 30 0 2 1", "K 2 B", "R"], input.Skip(2));
    }

    [Fact]
    public async Task Exit_is_raised_when_the_cursor_is_pushed_back_over_the_entry_edge()
    {
        var c = new FakeConnection { Ble = "connected" };
        var t = new FakeTransport { Ports = ["COM9"], Next = c };
        await using var link = new DonglePhoneLink(t, FastOptions());
        var exit = new TaskCompletionSource<double>();
        link.ExitRequested += r => exit.TrySetResult(r);
        await link.StartAsync(CancellationToken.None);
        WaitUntil(() => link.State == PhoneLinkState.Ready);

        link.Enter(0.4, PhoneEntryEdge.Left);
        link.SendMouse(-100, 0, PhoneMouseButtons.None, 0);
        double r = await exit.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(0.4, r, 2);
    }

    private sealed class SilentConnection : IDongleConnection
    {
        public volatile bool Disposed;
        public void WriteLine(string line) { }
        public string? ReadLine(TimeSpan timeout) { Thread.Sleep(timeout); return null; }
        public void Dispose() => Disposed = true;
    }

    private sealed class DelegateTransport(Func<IReadOnlyList<string>> find, Func<string, IDongleConnection> open) : IDongleTransport
    {
        public IReadOnlyList<string> FindPorts() => find();
        public IDongleConnection Open(string port) => open(port);
    }
}

public class AutoPhoneLinkTests
{
    private sealed class FakeLink : IPhoneLink, ISuspendableLink
    {
        public int Starts;
        public bool Suspended { get; set; }
        public List<bool> KeepScreenOnSets = [];
        public bool KeepScreenOn { get => KeepScreenOnSets.LastOrDefault(); set => KeepScreenOnSets.Add(value); }
        public int Fixes;
        public Task<bool> TryFixAsync(PhoneLinkFix fix) { Fixes++; return Task.FromResult(true); }
        public CompanionState Companion => CompanionState.NotInstalled;
        private PhoneLinkState _state;
        public PhoneLinkState State => _state;
        public event Action<PhoneLinkState>? StateChanged;
        public event Action<double>? ExitRequested;
        public List<string> Calls = [];
        public PhoneLinkDiagnosis Diagnosis { get; private set; } = PhoneLinkDiagnosis.Healthy;
        public event Action<PhoneLinkDiagnosis>? DiagnosisChanged;
        public void Set(PhoneLinkState s) { _state = s; StateChanged?.Invoke(s); }
        public void SetDiagnosis(PhoneLinkProblem p) { Diagnosis = new(p, PhoneLinkWarnings.None, "adb"); DiagnosisChanged?.Invoke(Diagnosis); }
        public void RaiseExit(double r) => ExitRequested?.Invoke(r);
        public Task StartAsync(CancellationToken cancellationToken) { Starts++; return Task.CompletedTask; }
        public void Enter(double yRatio) => Calls.Add("enter");
        public void Leave() => Calls.Add("leave");
        public void SendMouse(int dx, int dy, PhoneMouseButtons buttons, int wheel) => Calls.Add($"mouse {dx}");
        public void SendKeyboard(byte modifiers, ReadOnlySpan<byte> keys) => Calls.Add("key");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static (AutoPhoneLink Auto, DonglePhoneLinkTests.FakeConnection Conn, DonglePhoneLinkTests.FakeTransport T, DonglePhoneLink Dongle, FakeLink Adb)
        Create(Func<((int, int), double?)?>? screen = null, PhoneScreenStore? store = null, bool usb = true)
    {
        var t = new DonglePhoneLinkTests.FakeTransport();
        var dongle = new DonglePhoneLink(t, DonglePhoneLinkTests.FastOptions());
        var adb = new FakeLink();
        var auto = new AutoPhoneLink(dongle, adb, screen ?? (() => null), store) { UsbLinkEnabled = usb };
        return (auto, new DonglePhoneLinkTests.FakeConnection(), t, dongle, adb);
    }

    [Fact]
    public async Task Uses_adb_without_a_dongle_and_the_dongle_once_the_phone_connects_to_it()
    {
        var (auto, c, t, _, adb) = Create();
        await using var _a = auto;
        var states = new ConcurrentQueue<PhoneLinkState>();
        auto.StateChanged += states.Enqueue;
        await auto.StartAsync(CancellationToken.None);

        adb.Set(PhoneLinkState.Ready);
        Assert.False(auto.UsingDongle);
        Assert.Equal(PhoneLinkState.Ready, auto.State);
        auto.SendMouse(3, 0, PhoneMouseButtons.None, 0);
        Assert.Contains("mouse 3", adb.Calls);

        // Dongle plugged in but the phone is not connected to it yet: adb (Ready) stays in use.
        t.Next = c;
        t.Ports = ["COM9"];
        DonglePhoneLinkTests.WaitUntil(() => c.Written.Contains("S"));
        Thread.Sleep(100);
        Assert.False(auto.UsingDongle);

        // Phone connects over Bluetooth: switch, passing through Connecting so the app returns to the laptop.
        c.Ble = "connected";
        c.Incoming.Add("EVENT ble=connected");
        DonglePhoneLinkTests.WaitUntil(() => auto.UsingDongle);
        Assert.Contains("leave", adb.Calls);
        Assert.Equal([PhoneLinkState.Ready, PhoneLinkState.Connecting, PhoneLinkState.Ready], states);
    }

    [Fact]
    public async Task Plugged_dongle_waiting_for_the_phone_is_shown_as_connecting_when_adb_is_absent()
    {
        var (auto, c, t, _, _) = Create();
        await using var _a = auto;
        t.Next = c;
        t.Ports = ["COM9"];
        await auto.StartAsync(CancellationToken.None);
        DonglePhoneLinkTests.WaitUntil(() => auto.State == PhoneLinkState.Connecting);
        Assert.True(auto.UsingDongle);
        Assert.Equal(PhoneLinkProblem.DongleNotConnected, auto.Diagnosis.Problem);
    }

    [Fact]
    public async Task Dongle_without_a_phone_reports_DongleNotConnected_once_and_clears_when_a_link_reaches_the_phone()
    {
        var (auto, c, t, _, adb) = Create();
        await using var _a = auto;
        adb.SetDiagnosis(PhoneLinkProblem.NoDevice);
        var seen = new ConcurrentQueue<PhoneLinkDiagnosis>();
        auto.DiagnosisChanged += seen.Enqueue;
        await auto.StartAsync(CancellationToken.None);
        Assert.Equal(PhoneLinkProblem.NoDevice, auto.Diagnosis.Problem);   // no dongle: adb's own diagnosis

        t.Next = c;
        t.Ports = ["COM9"];
        DonglePhoneLinkTests.WaitUntil(() => auto.Diagnosis.Problem == PhoneLinkProblem.DongleNotConnected);
        Assert.Contains("fw=0.1.0", auto.Diagnosis.Detail);
        Assert.Contains("COM9", auto.Diagnosis.Detail);
        c.Incoming.Add("EVENT ble=off");          // off → advertising after a disconnect must not repeat the event
        c.Incoming.Add("EVENT ble=advertising");
        Thread.Sleep(300);   // several STATUS polls: no repeated events for the same diagnosis
        adb.SetDiagnosis(PhoneLinkProblem.Offline);   // adb's own changes do not matter while the dongle waits
        Assert.Equal(PhoneLinkProblem.DongleNotConnected, auto.Diagnosis.Problem);
        Assert.Equal(1, seen.Count(d => d.Problem == PhoneLinkProblem.DongleNotConnected));

        adb.SetDiagnosis(PhoneLinkProblem.None);
        adb.Set(PhoneLinkState.Ready);                                   // phone on the cable: adb's diagnosis again
        Assert.Equal(PhoneLinkProblem.None, auto.Diagnosis.Problem);

        adb.Set(PhoneLinkState.Disconnected);
        Assert.Equal(PhoneLinkProblem.DongleNotConnected, auto.Diagnosis.Problem);
        c.Ble = "connected";
        c.Incoming.Add("EVENT ble=connected");
        DonglePhoneLinkTests.WaitUntil(() => auto.State == PhoneLinkState.Ready);
        Assert.Equal(PhoneLinkDiagnosis.Healthy, auto.Diagnosis);
        Assert.Equal(PhoneLinkDiagnosis.Healthy, seen.Last());
    }

    [Fact]
    public async Task Exit_requests_come_only_from_the_active_link()
    {
        var (auto, _, _, _, adb) = Create();
        await using var _a = auto;
        var exits = new List<double>();
        auto.ExitRequested += exits.Add;
        await auto.StartAsync(CancellationToken.None);
        adb.Set(PhoneLinkState.Ready);
        adb.RaiseExit(0.3);
        Assert.Equal([0.3], exits);
    }

    [Fact]
    public async Task Adb_screen_size_and_gain_are_passed_to_the_dongle_and_remembered()
    {
        var path = Path.Combine(Path.GetTempPath(), "twinput-test-" + Guid.NewGuid() + ".json");
        try
        {
            var store = new PhoneScreenStore(path);
            var (auto, _, _, dongle, adb) = Create(() => ((1968, 2184), 2.5), store);
            await using var _a = auto;
            await auto.StartAsync(CancellationToken.None);
            adb.Set(PhoneLinkState.Ready);
            auto.SyncScreen();
            DonglePhoneLinkTests.WaitUntil(() => dongle.ScreenSize == (1968, 2184));
            Assert.Equal(new PhoneScreenStore.Entry(1968, 2184, 2.5), store.Load());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Usb_link_is_off_by_default_and_never_starts_adb()
    {
        var (auto, _, _, _, adb) = Create(usb: false);
        await using var _a = auto;
        Assert.False(auto.UsbLinkEnabled);
        Assert.True(adb.Suspended);
        await auto.StartAsync(CancellationToken.None);
        Assert.Equal(0, adb.Starts);
        Assert.Equal(PhoneLinkProblem.NoDongle, auto.Diagnosis.Problem);

        auto.KeepScreenOn = true;                       // remembered, not passed to adb
        Assert.True(auto.KeepScreenOn);
        Assert.Empty(adb.KeepScreenOnSets);
        Assert.Equal(CompanionState.Unknown, auto.Companion);
        Assert.False(await auto.TryFixAsync(PhoneLinkFix.Retry));
        Assert.Equal(0, adb.Fixes);
    }

    [Fact]
    public async Task With_the_usb_link_off_a_waiting_dongle_is_DongleNotConnected_whatever_adb_says()
    {
        var (auto, c, t, _, adb) = Create(usb: false);
        await using var _a = auto;
        adb.SetDiagnosis(PhoneLinkProblem.NoDevice);
        adb.Set(PhoneLinkState.Ready);                  // stale or not, adb is ignored while the USB link is off
        t.Next = c;
        t.Ports = ["COM9"];
        await auto.StartAsync(CancellationToken.None);
        DonglePhoneLinkTests.WaitUntil(() => auto.State == PhoneLinkState.Connecting);
        Assert.True(auto.UsingDongle);
        Assert.Equal(PhoneLinkProblem.DongleNotConnected, auto.Diagnosis.Problem);
    }

    [Fact]
    public async Task Usb_link_can_be_turned_on_and_off_while_running()
    {
        var (auto, _, _, _, adb) = Create(usb: false);
        await using var _a = auto;
        var states = new ConcurrentQueue<PhoneLinkState>();
        auto.StateChanged += states.Enqueue;
        await auto.StartAsync(CancellationToken.None);
        auto.KeepScreenOn = true;

        auto.UsbLinkEnabled = true;
        DonglePhoneLinkTests.WaitUntil(() => adb.Starts == 1);
        Assert.False(adb.Suspended);
        Assert.Equal([true], adb.KeepScreenOnSets);     // applied when turned on
        adb.Set(PhoneLinkState.Ready);
        Assert.False(auto.UsingDongle);
        Assert.Equal(PhoneLinkState.Ready, auto.State);

        auto.UsbLinkEnabled = false;                    // phone mode ends: no dongle, so Disconnected
        Assert.True(adb.Suspended);
        Assert.True(auto.UsingDongle);
        Assert.Equal(PhoneLinkState.Disconnected, auto.State);
        Assert.Equal(PhoneLinkState.Disconnected, states.Last());
        Assert.Equal(PhoneLinkProblem.NoDongle, auto.Diagnosis.Problem);

        auto.UsbLinkEnabled = true;                     // resumed, not started a second time
        Assert.False(adb.Suspended);
        Assert.Equal(1, adb.Starts);
        Assert.False(auto.UsingDongle);
    }

    [Fact]
    public async Task Screen_size_is_learned_only_while_the_usb_link_is_on()
    {
        int asked = 0;
        var (auto, _, _, dongle, adb) = Create(() => { asked++; return ((1000, 2000), 2.0); }, usb: false);
        await using var _a = auto;
        await auto.StartAsync(CancellationToken.None);
        adb.Set(PhoneLinkState.Ready);
        auto.SyncScreen();
        Assert.Equal(0, asked);

        auto.UsbLinkEnabled = true;
        auto.SyncScreen();
        DonglePhoneLinkTests.WaitUntil(() => dongle.ScreenSize == (1000, 2000));
    }
}

public class DonglePairingTests
{
    private static DongleLinkOptions Options(Action<string>? log = null) => new()
    {
        PollInterval = TimeSpan.FromMilliseconds(20),
        StatusInterval = TimeSpan.FromMilliseconds(50),
        Pause = _ => { },
        PairingResultHold = TimeSpan.FromMilliseconds(150),
        Log = log,
    };

    private static async Task<(DonglePhoneLink Link, DonglePhoneLinkTests.FakeConnection Conn)> Start(bool pairing = true)
    {
        var c = new DonglePhoneLinkTests.FakeConnection { Ble = "connected", Pairing = pairing };
        var link = new DonglePhoneLink(new DonglePhoneLinkTests.FakeTransport { Ports = ["COM5"], Next = c }, Options());
        await link.StartAsync(CancellationToken.None);
        DonglePhoneLinkTests.WaitUntil(() => link.State == PhoneLinkState.Ready);
        return (link, c);
    }

    [Fact]
    public void Status_and_pairing_events_of_firmware_0_2_are_parsed()
    {
        var s = DongleProtocol.ParseStatus("STATUS proto=1 fw=0.2.0 ble=advertising bonds=-1 queue=0 name=Twinput-5686 pairing=open left=42 uptime=3");
        Assert.Equal(new DongleStatus(1, "0.2.0", DongleBle.Advertising, 0, "Twinput-5686", true, 42), s);
        Assert.Null(DongleProtocol.ParseStatus("STATUS proto=1 fw=0.1.2 ble=connected bonds=1")!.PairingOpen);
        Assert.Equal(new DonglePairingEvent("passkey", null, "012345", null), DongleProtocol.ParsePairingEvent("EVENT pairing=passkey passkey=012345"));
        Assert.Equal(new DonglePairingEvent("open", 60, null, null), DongleProtocol.ParsePairingEvent("EVENT pairing=open seconds=60"));
        Assert.Null(DongleProtocol.ParsePairingEvent("EVENT ble=connected"));
        Assert.Equal("P 60", DongleProtocol.Pairing(60));
        Assert.Equal("P 600", DongleProtocol.Pairing(9999));
    }

    [Fact]
    public async Task Old_firmware_reports_pairing_as_unsupported()
    {
        var (link, _) = await Start(pairing: false);
        await using var _l = link;
        Assert.Equal(PhonePairingStage.Unsupported, link.Pairing.Stage);
        Assert.False(await link.OpenPairingAsync(TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public async Task Pairing_opens_shows_the_passkey_and_settles_to_closed_after_success()
    {
        var (link, c) = await Start();
        await using var _l = link;
        DonglePhoneLinkTests.WaitUntil(() => link.Pairing.Stage == PhonePairingStage.Closed);
        Assert.Equal("Twinput-5686", link.Pairing.DeviceName);
        Assert.Equal(1, link.Pairing.PairedPhones);
        var seen = new ConcurrentQueue<PhonePairing>();
        link.PairingChanged += seen.Enqueue;

        Assert.True(await link.OpenPairingAsync(TimeSpan.FromSeconds(60)));
        Assert.Contains("P 60", c.Written);
        Assert.Equal(PhonePairingStage.Open, link.Pairing.Stage);
        Assert.InRange((link.Pairing.ExpiresAt!.Value - DateTimeOffset.UtcNow).TotalSeconds, 55, 61);

        c.Incoming.Add("EVENT pairing=passkey passkey=012345");
        DonglePhoneLinkTests.WaitUntil(() => link.Pairing.Stage == PhonePairingStage.WaitingForPasskey);
        Assert.Equal("012345", link.Pairing.Passkey);
        Thread.Sleep(120);   // STATUS polls (pairing=open) must not wipe the passkey
        Assert.Equal("012345", link.Pairing.Passkey);

        c.Bonds = 2;
        c.PairingOpen = false;
        c.Incoming.Add("EVENT pairing=paired");
        c.Incoming.Add("EVENT pairing=closed");
        DonglePhoneLinkTests.WaitUntil(() => seen.Any(p => p.Stage == PhonePairingStage.Paired));
        DonglePhoneLinkTests.WaitUntil(() => link.Pairing.Stage == PhonePairingStage.Closed);
        DonglePhoneLinkTests.WaitUntil(() => link.Pairing.PairedPhones == 2);
        Assert.Null(link.Pairing.Passkey);
    }

    [Fact]
    public async Task Keyboard_entry_waits_for_the_passkey_typed_on_the_PC()
    {
        var (link, c) = await Start();
        await using var _l = link;
        Assert.True(await link.OpenPairingAsync(TimeSpan.FromSeconds(120)));
        Assert.False(await link.SubmitPasskeyAsync("028199"));          // nothing to answer yet

        c.AwaitingEntry = true;
        c.Incoming.Add("EVENT pairing=enter");
        DonglePhoneLinkTests.WaitUntil(() => link.Pairing.Stage == PhonePairingStage.WaitingForPasskey);
        Assert.Null(link.Pairing.Passkey);                              // the phone shows it, not the PC
        Assert.False(await link.SubmitPasskeyAsync("12345"));           // not six digits
        Assert.False(await link.SubmitPasskeyAsync("12a456"));
        Assert.True(await link.SubmitPasskeyAsync("028199"));           // leading zero kept
        Assert.Contains("N 028199", c.Written);

        c.PairingOpen = false;
        c.Incoming.Add("EVENT pairing=paired");
        c.Incoming.Add("EVENT pairing=closed");
        DonglePhoneLinkTests.WaitUntil(() => link.Pairing.Stage == PhonePairingStage.Closed);
    }

    [Fact]
    public async Task A_wrong_passkey_shows_failed_then_closed()
    {
        var (link, c) = await Start();
        await using var _l = link;
        var seen = new ConcurrentQueue<PhonePairing>();
        link.PairingChanged += seen.Enqueue;
        Assert.True(await link.OpenPairingAsync(TimeSpan.FromSeconds(30)));
        Assert.Contains("P 30", c.Written);
        c.Incoming.Add("EVENT pairing=passkey passkey=999999");
        c.PairingOpen = false;
        c.Incoming.Add("EVENT pairing=failed reason=0x4");
        c.Incoming.Add("EVENT pairing=closed");
        DonglePhoneLinkTests.WaitUntil(() => seen.Any(p => p.Stage == PhonePairingStage.Failed));
        DonglePhoneLinkTests.WaitUntil(() => link.Pairing.Stage == PhonePairingStage.Closed);
    }

    [Fact]
    public async Task Closing_and_forgetting_send_the_commands()
    {
        var (link, c) = await Start();
        await using var _l = link;
        Assert.True(await link.OpenPairingAsync(TimeSpan.FromSeconds(60)));
        link.ClosePairing();
        DonglePhoneLinkTests.WaitUntil(() => link.Pairing.Stage == PhonePairingStage.Closed);
        Assert.Contains("P 0", c.Written);

        Assert.True(await link.ForgetPairedPhonesAsync());
        Assert.Contains("B", c.Written);
        Assert.Equal(0, link.Pairing.PairedPhones);
    }

    [Fact]
    public async Task Losing_the_dongle_makes_pairing_unsupported()
    {
        var (link, c) = await Start();
        await using var _l = link;
        DonglePhoneLinkTests.WaitUntil(() => link.Pairing.Stage == PhonePairingStage.Closed);
        c.Lost = true;
        DonglePhoneLinkTests.WaitUntil(() => link.Pairing.Stage == PhonePairingStage.Unsupported);
        Assert.False(await link.OpenPairingAsync(TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public async Task The_chosen_model_is_used_until_a_size_is_learned_over_USB()
    {
        await using var link = new DonglePhoneLink(new DonglePhoneLinkTests.FakeTransport(), Options());
        await link.StartAsync(CancellationToken.None);
        link.ChosenScreenSize = (1080, 2340);
        DonglePhoneLinkTests.WaitUntil(() => link.ScreenSize == (1080, 2340));
        link.SetScreen(1968, 2184);                      // learned over USB
        DonglePhoneLinkTests.WaitUntil(() => link.ScreenSize == (1968, 2184));
        link.ChosenScreenSize = (1440, 3120);            // ignored now
        await link.SettledAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((1968, 2184), link.ScreenSize);

        await using var remembered = new DonglePhoneLink(new DonglePhoneLinkTests.FakeTransport(), new DongleLinkOptions { ScreenSize = (1080, 2520) });
        await remembered.StartAsync(CancellationToken.None);
        remembered.ChosenScreenSize = (1440, 3120);      // a size remembered from USB wins too
        await remembered.SettledAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((1080, 2520), remembered.ScreenSize);
    }

    [Fact]
    public async Task AutoPhoneLink_passes_pairing_and_the_chosen_model_to_the_dongle()
    {
        var c = new DonglePhoneLinkTests.FakeConnection { Ble = "connected", Pairing = true };
        var dongle = new DonglePhoneLink(new DonglePhoneLinkTests.FakeTransport { Ports = ["COM5"], Next = c }, Options());
        await using var auto = new AutoPhoneLink(dongle, new NoLink(), () => null);
        await auto.StartAsync(CancellationToken.None);
        DonglePhoneLinkTests.WaitUntil(() => auto.Pairing.Stage == PhonePairingStage.Closed);
        Assert.True(await auto.OpenPairingAsync(TimeSpan.FromSeconds(60)));
        Assert.Equal(PhonePairingStage.Open, auto.Pairing.Stage);
        auto.ChosenScreenSize = (1080, 2340);
        Assert.Equal((1080, 2340), dongle.ChosenScreenSize);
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

public class AutoPhoneLinkPairingTests
{
    [Fact]
    public async Task Passkey_typed_on_the_PC_goes_to_the_dongle()
    {
        var c = new DonglePhoneLinkTests.FakeConnection { Ble = "advertising", Pairing = true };
        var t = new DonglePhoneLinkTests.FakeTransport();
        var dongle = new DonglePhoneLink(t, DonglePhoneLinkTests.FastOptions());
        IPhoneLink auto = new AutoPhoneLink(dongle, new NullLink(), () => null);
        await using var _a = auto;
        await auto.StartAsync(CancellationToken.None);
        Assert.False(await auto.SubmitPasskeyAsync("028199"));           // no dongle

        t.Next = c;
        t.Ports = ["COM5"];
        DonglePhoneLinkTests.WaitUntil(() => auto.Pairing.Stage == PhonePairingStage.Closed);
        Assert.True(await auto.OpenPairingAsync(TimeSpan.FromSeconds(60)));
        c.AwaitingEntry = true;
        c.Incoming.Add("EVENT pairing=enter");
        DonglePhoneLinkTests.WaitUntil(() => auto.Pairing.Stage == PhonePairingStage.WaitingForPasskey);
        Assert.False(await auto.SubmitPasskeyAsync("12345"));
        Assert.True(await auto.SubmitPasskeyAsync("028199"));
        Assert.Contains("N 028199", c.Written);
    }

    private sealed class NullLink : IPhoneLink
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


public class DongleCompanionTests
{
    private static async Task<(DonglePhoneLink Link, DonglePhoneLinkTests.FakeConnection Conn)> Start(DongleLinkOptions? o = null)
    {
        var c = new DonglePhoneLinkTests.FakeConnection { Ble = "connected", Pairing = true };
        var link = new DonglePhoneLink(new DonglePhoneLinkTests.FakeTransport { Ports = ["COM5"], Next = c }, o ?? new DongleLinkOptions
        {
            PollInterval = TimeSpan.FromMilliseconds(20), StatusInterval = TimeSpan.FromMilliseconds(50), Pause = _ => { },
        });
        await link.StartAsync(CancellationToken.None);
        DonglePhoneLinkTests.WaitUntil(() => link.State == PhoneLinkState.Ready);
        return (link, c);
    }

    [Fact]
    public void Screen_reports_and_models_are_parsed()
    {
        Assert.Equal(new PhoneScreenReport(2184, 1968, 1, PhoneFold.Open), DongleProtocol.ParseScreenEvent("EVENT screen w=2184 h=1968 rot=1 fold=3"));
        Assert.Null(DongleProtocol.ParseScreenEvent("EVENT screen w=0 h=1968 rot=1 fold=3"));
        Assert.Null(DongleProtocol.ParseScreenEvent("EVENT screen w=10 h=10 rot=7 fold=3"));
        Assert.Equal("SM-F966N", DongleProtocol.ParseModelEvent("EVENT model name=SM-F966N"));
        Assert.Null(DongleProtocol.ParseModelEvent("EVENT model name=-"));
        var st = DongleProtocol.ParseStatus("STATUS proto=1 fw=0.4.0 ble=connected bonds=1 queue=0 name=Twinput pairing=closed left=0 iocap=2 screen=1080x2520 rot=0 fold=1 uptime=3");
        Assert.Equal(new PhoneScreenReport(1080, 2520, 0, PhoneFold.Folded), st!.Screen);
        Assert.Null(DongleProtocol.ParseStatus("STATUS proto=1 fw=0.4.0 ble=connected bonds=1 screen=none uptime=3")!.Screen);
    }

    [Fact]
    public async Task The_phone_apps_report_sets_the_screen_and_wins_over_USB_and_the_chosen_model()
    {
        var (link, c) = await Start();
        await using var _l = link;
        var seen = new System.Collections.Concurrent.ConcurrentQueue<PhoneScreenReport?>();
        link.PhoneScreenChanged += seen.Enqueue;

        c.Incoming.Add("EVENT screen w=1080 h=2520 rot=0 fold=1");   // folded, portrait
        DonglePhoneLinkTests.WaitUntil(() => link.ScreenSize == (1080, 2520));
        Assert.Equal(PhoneFold.Folded, link.PhoneScreen!.Fold);

        link.SetScreen(1968, 2184);                                    // from USB: ignored while the app reports
        link.ChosenScreenSize = (1440, 3120);                          // chosen model: ignored too
        await link.SettledAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((1080, 2520), link.ScreenSize);

        c.Incoming.Add("EVENT screen w=2184 h=1968 rot=1 fold=3");   // unfolded and turned
        DonglePhoneLinkTests.WaitUntil(() => link.ScreenSize == (2184, 1968));
        c.Incoming.Add("EVENT model name=SM-F966N");
        DonglePhoneLinkTests.WaitUntil(() => link.PhoneModel == "SM-F966N");
        Assert.True(seen.Count >= 2);
    }

    [Fact]
    public async Task A_report_in_STATUS_is_used_after_reconnecting_and_cleared_when_the_phone_leaves()
    {
        var (link, c) = await Start();
        await using var _l = link;
        c.ScreenField = "screen=1080x2520 rot=0 fold=1";
        DonglePhoneLinkTests.WaitUntil(() => link.PhoneScreen != null);
        await link.SettledAsync().WaitAsync(TimeSpan.FromSeconds(10));   // the size is applied by the input worker
        Assert.Equal((1080, 2520), link.ScreenSize);

        c.Ble = "advertising";
        c.ScreenField = "screen=none";
        c.Incoming.Add("EVENT ble=advertising");
        DonglePhoneLinkTests.WaitUntil(() => link.PhoneScreen == null);
        link.SetScreen(1968, 2184);                                    // without the app, USB's size applies again
        DonglePhoneLinkTests.WaitUntil(() => link.ScreenSize == (1968, 2184));
    }
}
