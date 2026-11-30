using Twinput.Phone;

namespace Twinput.Phone.Tests;

/// <summary>
/// Keep-screen-on with two holders (tray link and MCP server) on a fake phone that behaves like scrcpy's stay_awake:
/// an instance sets 7 when it starts and its clean-up puts back the value it found, unless that was already 7.
/// </summary>
public sealed class KeepScreenOnTests : IDisposable
{
    private const string Serial = "TEST";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "twinput-keep-on-" + Guid.NewGuid().ToString("N"));
    private readonly HashSet<int> _alive = [1, 2, 3];
    private readonly FakePhone _phone = new();

    private string File_ => Path.Combine(_dir, "keep-screen-on.json");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private ScreenKeeper Keeper(int pid, string name)
        => new(new ScreenOnLease(File_, name, new ScreenOnLease.Holder(pid, pid, name), h => _alive.Contains(h.Pid)),
               _phone.ShellAsync, _phone.StartAsync, _ => { })
        { CleanupWait = TimeSpan.FromMilliseconds(100), CleanupPoll = TimeSpan.FromMilliseconds(10) };

    [Fact]
    public async Task Turning_off_puts_the_users_value_back()
    {
        _phone.Value = 0;
        var tray = Keeper(1, "tray");
        await tray.HoldAsync(Serial, default);
        Assert.Equal(7, _phone.Value);
        await tray.ReleaseAsync("turned off");
        Assert.Equal(0, _phone.Value);
        Assert.False(File.Exists(File_));
    }

    [Theory]
    [InlineData(true)]  // tray started first: its clean-up restores 0 while the MCP server still holds
    [InlineData(false)] // MCP started first
    public async Task One_holder_ending_does_not_turn_off_the_other(bool trayFirst)
    {
        _phone.Value = 2; // the user's own value (USB only)
        var tray = Keeper(1, "tray");
        var mcp = Keeper(2, "mcp");
        var (first, second) = trayFirst ? (tray, mcp) : (mcp, tray);
        await first.HoldAsync(Serial, default);
        await second.HoldAsync(Serial, default);

        await first.ReleaseAsync("off");
        Assert.Equal(7, _phone.Value);

        await second.ReleaseAsync("off");
        Assert.Equal(2, _phone.Value);
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public async Task Value_left_on_by_a_crash_is_put_back_at_the_next_connection()
    {
        _phone.Value = 0;
        var tray = Keeper(1, "tray");
        await tray.HoldAsync(Serial, default);
        _phone.CleanupLost = true; // e.g. the phone rebooted while on: nothing restored on the phone
        _alive.Remove(1);          // the tray process died
        Assert.Equal(7, _phone.Value);

        await Keeper(3, "tray").RecoverAsync(Serial, default);
        Assert.Equal(0, _phone.Value);
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public async Task Holding_again_after_a_crash_keeps_the_users_value()
    {
        _phone.Value = 0;
        await Keeper(1, "tray").HoldAsync(Serial, default);
        _phone.CleanupLost = true;
        _alive.Remove(1);

        var again = Keeper(3, "tray"); // restarted app, option still on: it finds 7 already
        await again.HoldAsync(Serial, default);
        await again.ReleaseAsync("off");
        Assert.Equal(0, _phone.Value);
    }

    [Fact]
    public async Task Recovery_leaves_a_live_holder_alone()
    {
        _phone.Value = 0;
        await Keeper(2, "mcp").HoldAsync(Serial, default);
        await Keeper(1, "tray").RecoverAsync(Serial, default);
        Assert.Equal(7, _phone.Value);
        Assert.True(File.Exists(File_));
    }

    [Fact]
    public async Task Users_own_stay_awake_stays_on()
    {
        _phone.Value = 7; // developer option "Stay awake" already on
        var tray = Keeper(1, "tray");
        await tray.HoldAsync(Serial, default);
        await tray.ReleaseAsync("off");
        Assert.Equal(7, _phone.Value);
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public async Task Cable_pulled_keeps_the_record_until_the_next_connection()
    {
        _phone.Value = 0;
        var tray = Keeper(1, "tray");
        await tray.HoldAsync(Serial, default);
        _phone.Connected = false;
        await tray.ReleaseAsync("disconnected"); // the phone-side clean-up restored 0 by itself
        Assert.True(File.Exists(File_));

        _phone.Connected = true;
        await tray.RecoverAsync(Serial, default);
        Assert.Equal(0, _phone.Value);
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public async Task Instance_that_fails_to_start_is_not_left_as_a_holder()
    {
        _phone.Value = 0;
        _phone.FailStart = true;
        var tray = Keeper(1, "tray");
        await Assert.ThrowsAsync<InvalidOperationException>(() => tray.HoldAsync(Serial, default));
        Assert.False(tray.Holding);
        Assert.False(File.Exists(File_));
        Assert.Equal(0, _phone.Value);
    }

    private sealed class FakePhone
    {
        public int Value;
        public bool Connected = true;
        public bool CleanupLost;
        public bool FailStart;

        public Task<string> ShellAsync(string serial, string command, CancellationToken ct)
        {
            if (!Connected) return Task.FromResult("");
            if (command.StartsWith("settings get global " + ScreenOnLease.Setting, StringComparison.Ordinal))
                return Task.FromResult(Value + "\n");
            if (command.StartsWith("settings put global " + ScreenOnLease.Setting + " ", StringComparison.Ordinal))
                Value = int.Parse(command.Split(' ')[^1]);
            return Task.FromResult("");
        }

        public Task<IStayAwakeInstance> StartAsync(string serial, CancellationToken ct)
        {
            if (FailStart) throw new InvalidOperationException("server did not start");
            int? restore = Value == ScreenOnLease.StayOnValue ? null : Value;
            Value = ScreenOnLease.StayOnValue;
            return Task.FromResult<IStayAwakeInstance>(new Instance(this, restore));
        }

        private sealed class Instance(FakePhone phone, int? restore) : IStayAwakeInstance
        {
            public Task Ended => Task.Delay(Timeout.Infinite);

            public ValueTask StopAsync()
            {
                // scrcpy's clean-up runs on the phone even when the cable is pulled (the server ends with it)
                if (restore is int v && !phone.CleanupLost) phone.Value = v;
                return ValueTask.CompletedTask;
            }
        }
    }
}
