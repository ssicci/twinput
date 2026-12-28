namespace Twinput.Mcp.Tests;

public class BatchStepTests
{
    [Theory]
    [InlineData("tap 3", "TapIndex")]
    [InlineData("tap 120 640.5", "TapPoint")]
    [InlineData("tap text:검색", "TapText")]
    [InlineData("tap id:search_plate", "TapId")]
    [InlineData("type hello world", "Type")]
    [InlineData("key enter", "Key")]
    [InlineData("back", "Key")]
    [InlineData("scroll down", "Scroll")]
    [InlineData("wait 500", "Wait")]
    public void Steps_are_parsed(string raw, string kind)
        => Assert.Equal(kind, PhoneSession.ParseStep(raw, 1).Kind.ToString());

    [Fact]
    public void Typed_text_keeps_its_spaces()
        => Assert.Equal("USB  A to C", PhoneSession.ParseStep("type USB  A to C", 1).Arg);

    [Theory]
    [InlineData("tap")]
    [InlineData("tap 0")]
    [InlineData("tap text:")]
    [InlineData("type")]
    [InlineData("key nonsense")]
    [InlineData("scroll sideways")]
    [InlineData("wait 5000")]
    [InlineData("launch rockets")]
    public void Bad_steps_name_the_step(string raw)
    {
        var e = Assert.Throws<PhoneException>(() => PhoneSession.ParseStep(raw, 4));
        Assert.StartsWith("Step 4 (", e.Message);
    }

    private static UiNode Node(string text, string desc = "", string id = "", bool click = false)
        => new(text, desc, id, "android.widget.TextView", "com.example", click, false, false, false, false, false, false, 0, 0, 10, 10);

    [Fact]
    public void Text_lookup_prefers_an_exact_match_then_a_clickable_one()
    {
        var items = new List<UiNode> { Node("Battery usage"), Node("Battery", click: false), Node("Battery saver", click: true) };
        Assert.Same(items[1], PhoneSession.FindElement(items, PhoneSession.ParseStep("tap text:battery", 1)));
        var noExact = new List<UiNode> { Node("Battery usage"), Node("Battery saver", click: true) };
        Assert.Same(noExact[1], PhoneSession.FindElement(noExact, PhoneSession.ParseStep("tap text:batt", 1)));
        var byDesc = new List<UiNode> { Node("", desc: "Battery usage", click: true) };
        Assert.Same(byDesc[0], PhoneSession.FindElement(byDesc, PhoneSession.ParseStep("tap text:usage", 1)));
    }

    [Fact]
    public void Id_lookup_matches_the_end_of_the_resource_id()
    {
        var items = new List<UiNode> { Node("", id: "com.android.settings:id/search_plate") };
        Assert.Same(items[0], PhoneSession.FindElement(items, PhoneSession.ParseStep("tap id:search_plate", 1)));
        Assert.Null(PhoneSession.FindElement(items, PhoneSession.ParseStep("tap id:plate", 1)));
    }
}

public class FrameStreamTests
{
    /// <summary>One frame as screenrecord's frame output writes it.</summary>
    private static byte[] Frame(int w, int h, byte fill, int? sizeField = null)
    {
        int stride = w * 3, bytes = stride * h;
        var f = new byte[20 + bytes];
        BitConverter.GetBytes(sizeField ?? bytes + 16).CopyTo(f, 0);
        BitConverter.GetBytes(w).CopyTo(f, 4);
        BitConverter.GetBytes(h).CopyTo(f, 8);
        BitConverter.GetBytes(stride).CopyTo(f, 12);
        BitConverter.GetBytes(3).CopyTo(f, 16);
        Array.Fill(f, fill, 20, bytes);
        return f;
    }

    [Fact]
    public void Frames_are_read_one_after_another()
    {
        var stream = new MemoryStream([.. Frame(4, 2, 7), .. Frame(4, 2, 9)]);
        var got = new List<MainFrames.Frame>();
        MainFrames.ReadFrames(stream, f => { got.Add(f); return true; }, _ => { });
        Assert.Equal(2, got.Count);
        Assert.All(got, f => Assert.Equal((4, 2, 12), (f.Width, f.Height, f.Stride)));
        Assert.Equal(9, got[1].Rgb[0]);
    }

    [Fact]
    public void A_wrong_header_stops_the_stream()
    {
        var logs = new List<string>();
        var got = 0;
        MainFrames.ReadFrames(new MemoryStream([.. Frame(4, 2, 7, sizeField: 24), .. Frame(4, 2, 7)]), _ => { got++; return true; }, logs.Add);
        Assert.Equal(0, got);
        Assert.Contains(logs, l => l.Contains("unexpected header"));
    }

    [Fact]
    public void A_cut_frame_is_dropped()
    {
        var full = Frame(4, 2, 7);
        var got = 0;
        MainFrames.ReadFrames(new MemoryStream(full[..^3]), _ => { got++; return true; }, _ => { });
        Assert.Equal(0, got);
    }

    [Fact]
    public void A_frame_becomes_a_screenshot_of_the_expected_size()
    {
        // 430x1000 stream (even width) for a 429x1000 screenshot of a 1080x2520 screen.
        var f = Frame(430, 1000, 200);
        var shot = ScreenImage.FromRgb(f[20..], 430, 1000, 430 * 3, 1080, 2520, 429, 1000, 429 / 1080.0, 70);
        Assert.Equal((429, 1000, 1080, 2520), (shot.ImageWidth, shot.ImageHeight, shot.DeviceWidth, shot.DeviceHeight));
        Assert.Equal(0, shot.BlackFraction);
        Assert.True(shot.Jpeg is [0xFF, 0xD8, ..]);
    }
}
