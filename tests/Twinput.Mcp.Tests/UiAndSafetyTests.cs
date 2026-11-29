using System.Buffers.Binary;
using System.Text;

namespace Twinput.Mcp.Tests;

public class UiTreeTests
{
    // Shape of `uiautomator dump /dev/tty` output (text invented), including the trailing status line.
    private const string Dump =
        "<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation=\"0\">" +
        "<node index=\"0\" text=\"\" resource-id=\"\" class=\"android.widget.FrameLayout\" package=\"com.kakao.talk\" content-desc=\"\" checkable=\"false\" checked=\"false\" clickable=\"false\" focused=\"false\" scrollable=\"false\" long-clickable=\"false\" bounds=\"[0,0][1080,2400]\">" +
        "<node index=\"0\" text=\"채팅\" resource-id=\"com.kakao.talk:id/title\" class=\"android.widget.TextView\" package=\"com.kakao.talk\" content-desc=\"\" checkable=\"false\" checked=\"false\" clickable=\"false\" focused=\"false\" scrollable=\"false\" long-clickable=\"false\" bounds=\"[40,100][240,180]\" />" +
        "<node index=\"1\" text=\"\" resource-id=\"com.kakao.talk:id/message_edit_text\" class=\"android.widget.EditText\" package=\"com.kakao.talk\" content-desc=\"\" checkable=\"false\" checked=\"false\" clickable=\"true\" focused=\"true\" scrollable=\"false\" long-clickable=\"true\" bounds=\"[100,2200][900,2300]\" />" +
        "<node index=\"2\" text=\"\" resource-id=\"com.kakao.talk:id/send\" class=\"android.widget.ImageButton\" package=\"com.kakao.talk\" content-desc=\"전송\" checkable=\"false\" checked=\"false\" clickable=\"true\" focused=\"false\" scrollable=\"false\" long-clickable=\"false\" bounds=\"[920,2200][1060,2300]\" />" +
        "<node index=\"3\" text=\"Wi-Fi\" resource-id=\"android:id/switch_widget\" class=\"android.widget.Switch\" package=\"com.kakao.talk\" content-desc=\"\" checkable=\"true\" checked=\"true\" clickable=\"true\" focused=\"false\" scrollable=\"false\" long-clickable=\"false\" bounds=\"[0,300][1080,400]\" />" +
        "<node index=\"4\" text=\"\" resource-id=\"\" class=\"android.view.View\" package=\"com.kakao.talk\" content-desc=\"\" checkable=\"false\" checked=\"false\" clickable=\"false\" focused=\"false\" scrollable=\"false\" long-clickable=\"false\" bounds=\"[0,500][1080,600]\" />" +
        "<node index=\"5\" text=\"offscreen\" resource-id=\"\" class=\"android.widget.TextView\" package=\"com.kakao.talk\" content-desc=\"\" checkable=\"false\" checked=\"false\" clickable=\"false\" focused=\"false\" scrollable=\"false\" long-clickable=\"false\" bounds=\"[0,2500][100,2600]\" />" +
        "</node></hierarchy>UI hierchary dumped to: /dev/tty\n";

    [Fact]
    public void Parse_reads_attributes_and_bounds()
    {
        var nodes = UiTree.Parse(Dump);
        Assert.Equal(7, nodes.Count);
        var send = nodes.Single(n => n.Desc == "전송");
        Assert.True(send.Clickable);
        Assert.Equal((990, 2250), (send.CenterX, send.CenterY));
        Assert.True(nodes.Single(n => n.ResourceId.EndsWith("message_edit_text")).Editable);
    }

    [Fact]
    public void Interesting_drops_empty_and_offscreen_elements()
    {
        var items = UiTree.Interesting(UiTree.Parse(Dump), 1080, 2400);
        Assert.Equal(["채팅", "", "", "Wi-Fi"], items.Select(i => i.Text));
    }

    [Fact]
    public void Summary_numbers_elements_and_uses_screenshot_coordinates()
    {
        var items = UiTree.Interesting(UiTree.Parse(Dump), 1080, 2400);
        string text = UiTree.Summarize(items, scale: 2.4);
        string[] lines = text.TrimEnd('\n').Split('\n');
        Assert.Equal("[1] \"채팅\" id=title @(58,58)", lines[0]);
        Assert.Equal("[2] id=message_edit_text (edit,click,long,focused) @(208,938)", lines[1]);
        Assert.Equal("[3] desc=\"전송\" id=send (click) @(413,938)", lines[2]);
        Assert.Equal("[4] \"Wi-Fi\" id=switch_widget (click,checked) @(225,146)", lines[3]);
    }

    [Fact]
    public void Missing_hierarchy_is_a_format_error()
        => Assert.Throws<FormatException>(() => UiTree.Parse("ERROR: could not get idle state."));
}

public class ScalingTests
{
    [Fact]
    public void Scale_keeps_longer_side_within_limit_and_never_upscales()
    {
        Assert.Equal(2.184, Scaling.ScaleFor(1968, 2184, 1000), 3);
        Assert.Equal((901, 1000), Scaling.ImageSize(1968, 2184, Scaling.ScaleFor(1968, 2184, 1000)));
        Assert.Equal(1.0, Scaling.ScaleFor(720, 900, 1000));
    }

    [Fact]
    public void Image_to_device_round_trip_and_clamp()
    {
        double s = Scaling.ScaleFor(1968, 2184, 1000);
        var (dx, dy) = Scaling.ToDevice(233, 714, s, 1968, 2184);
        Assert.Equal((233, 714), Scaling.ToImage(dx, dy, s));
        Assert.Equal((1967, 0), Scaling.ToDevice(5000, -20, s, 1968, 2184));
    }

    [Theory]
    [InlineData("down", 500, 1500, 500, 500)]  // content moves up: finger goes from lower to upper
    [InlineData("up", 500, 500, 500, 1500)]
    [InlineData("right", 750, 1000, 250, 1000)]
    [InlineData("left", 250, 1000, 750, 1000)]
    public void Scroll_directions(string dir, int x1, int y1, int x2, int y2)
        => Assert.Equal((x1, y1, x2, y2), Scaling.ScrollSwipe(dir, 0.5, 1000, 2000));

    [Fact]
    public void Scroll_rejects_unknown_direction()
        => Assert.Throws<ArgumentException>(() => Scaling.ScrollSwipe("sideways", 0.5, 1000, 2000));
}

public class SafetyTests
{
    [Theory]
    [InlineData("com.kbstar.kbbank", "com.kbstar.kbbank")]
    [InlineData("VIVA.REPUBLICA.TOSS", "viva.republica.toss")]
    [InlineData("com.kakao.talk", null)]
    [InlineData(null, null)]
    public void Default_blocklist(string? package, string? rule)
        => Assert.Equal(rule, Blocklist.Match(McpConfig.Defaults(), package));

    [Fact]
    public void Prefix_rule()
    {
        var c = new McpConfig { BlockedPackagePrefixes = ["com.example.bank"] };
        Assert.Equal("com.example.bank*", Blocklist.Match(c, "com.example.bank.mobile"));
        Assert.Null(Blocklist.Match(c, "com.example.chat"));
    }

    [Fact]
    public void Config_json_with_comments_and_unknown_keys()
    {
        var c = McpConfig.Parse("""
            {
              // comment
              "_comment": "ignored",
              "blockedPackages": ["a.b"],
              "screenshotMaxSide": 800,
            }
            """);
        Assert.Equal(["a.b"], c.BlockedPackages);
        Assert.Equal(800, c.ScreenshotMaxSide);
        Assert.True(c.RestoreClipboard);
    }

    [Fact]
    public void Shipped_config_matches_built_in_defaults()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "twinput-mcp.json"); // copied by the server project
        Assert.Equal(Blocklist.DefaultPackages, McpConfig.Parse(File.ReadAllText(file)).BlockedPackages);
    }
}

public class ScrcpyMessageTests
{
    [Fact]
    public void SetClipboard_layout()
    {
        byte[] m = ScrcpyMessages.SetClipboard(7, "안녕", paste: true);
        byte[] text = Encoding.UTF8.GetBytes("안녕");
        Assert.Equal(14 + text.Length, m.Length);
        Assert.Equal(9, m[0]);
        Assert.Equal(7UL, BinaryPrimitives.ReadUInt64BigEndian(m.AsSpan(1)));
        Assert.Equal(1, m[9]);
        Assert.Equal((uint)text.Length, BinaryPrimitives.ReadUInt32BigEndian(m.AsSpan(10)));
        Assert.Equal(text, m[14..]);
        Assert.Equal(new byte[] { 8, 0 }, ScrcpyMessages.GetClipboard());
    }

    [Fact]
    public async Task Device_messages_are_decoded_in_sequence()
    {
        var ms = new MemoryStream();
        byte[] t = Encoding.UTF8.GetBytes("복사본");
        ms.WriteByte(2); ms.Write([0, 1, 0, 2, 0xAA, 0xBB]);                      // UHID output (skipped)
        ms.WriteByte(0); ms.Write(BitConverter.GetBytes(t.Length).Reverse().ToArray()); ms.Write(t); // clipboard
        ms.WriteByte(1); ms.Write([0, 0, 0, 0, 0, 0, 0, 7]);                       // ack 7
        ms.Position = 0;
        var a = await ScrcpyMessages.ReadAsync(ms, default);
        var b = await ScrcpyMessages.ReadAsync(ms, default);
        var c = await ScrcpyMessages.ReadAsync(ms, default);
        Assert.Equal(ScrcpyMessages.DeviceUhidOutput, a!.Value.Type);
        Assert.Equal("복사본", b!.Value.Text);
        Assert.Equal(7UL, c!.Value.Sequence);
        Assert.Null(await ScrcpyMessages.ReadAsync(ms, default));
    }
}
