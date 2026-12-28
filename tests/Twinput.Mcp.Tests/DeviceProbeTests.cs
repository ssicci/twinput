using ModelContextProtocol.Protocol;
using Xunit.Abstractions;

namespace Twinput.Mcp.Tests;

/// <summary>
/// Real-phone checks. They run only with TWINPUT_DEVICE_TESTS=1 and a phone on USB, and do nothing otherwise.
/// TWINPUT_DEVICE_SCRIPT holds tool calls, one per line or separated by ';', each "tool arg=value ..." (values
/// without spaces; use %20 for a space), e.g. "mouse_scroll direction=down ticks=5 x=300 y=500; key_combo keys=win+r".
/// </summary>
public class DeviceProbeTests(ITestOutputHelper output)
{
    private static bool Enabled => Environment.GetEnvironmentVariable("TWINPUT_DEVICE_TESTS") == "1";

    [Fact]
    public async Task Pointer_position_is_read_back_in_screen_coordinates()
    {
        if (!Enabled) return;
        var adb = new Adb(Adb.Locate());
        await using var ch = new ScrcpyChannel(adb, Adb.LocateScrcpyServer()!, output.WriteLine, null);
        await ch.StartInBackground();
        await ch.InputAsync([new(HidInput.MouseId, HidInput.Mouse(-32767, -32767), 30), new(HidInput.MouseId, HidInput.Mouse(-32767, -32767), 60)], default);
        var home = PhoneParsers.ParsePointer(await adb.ShellAsync(PhoneSession.PointerCommand, default), PhoneSession.MouseName);
        Assert.NotNull(home);
        Assert.Equal((0, 0), ((int)home.Value.X, (int)home.Value.Y));
        await ch.InputAsync([new(HidInput.MouseId, HidInput.Mouse(100, 50), 80)], default);
        var moved = PhoneParsers.ParsePointer(await adb.ShellAsync(PhoneSession.PointerCommand, default), PhoneSession.MouseName)!.Value;
        output.WriteLine($"+100,+50 counts -> ({moved.X:F1},{moved.Y:F1}) px");
        Assert.True(moved.X > 0 && moved.Y > 0);
        Assert.InRange(moved.X / moved.Y, 1.8, 2.2);
    }

    [Fact]
    public async Task Run_script()
    {
        if (!Enabled || Environment.GetEnvironmentVariable("TWINPUT_DEVICE_SCRIPT") is not { Length: > 0 } script) return;
        var err = new StringWriter();
        var oldErr = Console.Error;
        Console.SetError(TextWriter.Synchronized(err)); // server log and TWINPUT_MCP_TRACE lines
        await using var phone = new PhoneSession();
        var tools = new PhoneTools(phone);
        try { await RunLines(tools, script); }
        finally { Console.SetError(oldErr); output.WriteLine(err.ToString()); }
    }

    private async Task RunLines(PhoneTools tools, string script)
    {
        foreach (var line in script.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var a = parts.Skip(1).Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
            string? S(string k) => a.TryGetValue(k, out var v) ? v : null;
            double? D(string k) => S(k) is string v ? double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : null;
            int? I(string k) => S(k) is string v ? int.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : null;
            bool B(string k) => S(k) == "true";
            var watch = System.Diagnostics.Stopwatch.StartNew();
            CallToolResult r = parts[0] switch
            {
                "mouse_scroll" => await tools.PhoneMouseScroll(S("direction")!, I("ticks") ?? 3, I("index"), D("x"), D("y")),
                "mouse_click" => await tools.PhoneMouseClick(I("index"), D("x"), D("y"), S("button") ?? "left", I("clicks") ?? 1),
                "mouse_drag" => await tools.PhoneMouseDrag(D("x1")!.Value, D("y1")!.Value, D("x2")!.Value, D("y2")!.Value, S("button") ?? "left"),
                "mouse_move" => await tools.PhoneMouseMove(I("index"), D("x"), D("y")),
                "key_combo" => await tools.PhoneKeyCombo(S("keys")!, I("repeat") ?? 1, B("allow")),
                "type" => await tools.PhoneType(S("text") ?? "", B("submit"), I("index"), B("clear"), S("mode") ?? "paste", B("hangul_toggle")),
                "status" => await tools.PhoneStatus(),
                "wait" => await Task.Delay(I("ms") ?? 500).ContinueWith(_ => new CallToolResult { Content = [new TextContentBlock { Text = "waited" }] }),
                _ => throw new ArgumentException("unknown tool " + parts[0]),
            };
            string text = string.Join("\n", r.Content.OfType<TextContentBlock>().Select(c => c.Text));
            output.WriteLine($"> {line}  [{watch.ElapsedMilliseconds} ms]{(r.IsError == true ? " ERROR" : "")}\n{text.Split('\n').FirstOrDefault()}");
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5.2), "over the 5 s budget");
        }
    }
}
