using System.Buffers.Binary;
using System.Text;

namespace Twinput.Mcp.Tests;

public class DisplayTests
{
    // Shape of `dumpsys activity activities | grep -E 'Display #|topResumedActivity'` with an AI display (id 6).
    private const string Tops =
        "Display #6 (activities from top to bottom):\n" +
        "    topResumedActivity=ActivityRecord{145594547 u0 com.android.settings/.SubSettings t22115}\n" +
        "Display #0 (activities from top to bottom):\n" +
        "    topResumedActivity=ActivityRecord{33313809 u0 com.termux.widget/.activities.LauncherActivity t22114}\n" +
        "Display #1 (activities from top to bottom):\n";

    [Fact]
    public void Top_activity_per_display()
    {
        var tops = PhoneParsers.ParseTopActivities(Tops);
        Assert.Equal(("com.android.settings", 22115), tops[6]);
        Assert.Equal(("com.termux.widget", 22114), tops[0]);
        Assert.False(tops.ContainsKey(1)); // nothing resumed there
    }

    [Fact]
    public void Focused_display_and_new_display_id()
    {
        Assert.Equal(6, PhoneParsers.ParseTopFocusedDisplay("  mTopFocusedDisplayId=6\n"));
        Assert.Null(PhoneParsers.ParseTopFocusedDisplay("nothing"));
        Assert.Equal(7, PhoneParsers.ParseNewDisplayId("[server] INFO: New display: 1080x2160/420 (id=7)"));
        Assert.Null(PhoneParsers.ParseNewDisplayId("[server] INFO: Device: x"));
    }

    [Fact]
    public void Scrcpy_virtual_display_ids_for_screencap()
    {
        const string text =
            "Display 4630946449689556883 (HWC display 0): port=147 pnpId=QCM displayName=\"\"\n" +
            "Display 11529215048399399585 (Virtual display): displayName=\"scrcpy\"\n" +
            "Display 11529215048399399586 (Virtual display): displayName=\"Other\"\n";
        Assert.Equal(["11529215048399399585"], PhoneParsers.ParseScrcpyVirtualDisplays(text));
    }

    [Fact]
    public void Main_size_follows_rotation_of_display_0()
    {
        const string portrait = "      Viewport INTERNAL: displayId=0, uniqueId=local:1, port=147, orientation=0, logicalFrame=[0, 0, 1968, 2184], physicalFrame=[0, 0, 1968, 2184], isActive=[1]\n";
        const string landscape = "      Viewport INTERNAL: displayId=1, uniqueId=local:1, port=147, orientation=0, logicalFrame=[0, 0, 1968, 2184], isActive=[0]\n" +
                                 "      Viewport INTERNAL: displayId=0, uniqueId=local:2, port=148, orientation=1, logicalFrame=[0, 0, 2520, 1080], isActive=[1]\n";
        Assert.Equal((1968, 2184), PhoneParsers.ParseMainSize(portrait));
        Assert.Equal((2520, 1080), PhoneParsers.ParseMainSize(landscape));
    }

    [Theory]
    [InlineData(1968, 2184, 1080, 2160)] // unfolded: phone-like
    [InlineData(1080, 2520, 1080, 2160)] // folded cover screen
    [InlineData(2520, 1080, 1080, 1080)] // landscape main: must fit inside it (uiautomator clips to the main screen)
    [InlineData(721, 1601, 720, 1600)]   // even sizes
    public void Virtual_display_fits_inside_main(int mw, int mh, int w, int h)
        => Assert.Equal((w, h), PhoneParsers.VirtualDisplaySize(mw, mh));

    [Fact]
    public void Resolved_launcher_activity()
    {
        Assert.Equal("com.android.settings/.Settings", PhoneParsers.ParseResolvedActivity(
            "priority=0 preferredOrder=0 match=0x108000 specificIndex=-1 isDefault=false\ncom.android.settings/.Settings\n"));
        Assert.Null(PhoneParsers.ParseResolvedActivity("No activity found\n"));
    }

    [Fact]
    public void Dump_belongs_to_the_display_with_that_top_app()
    {
        var node = new UiNode("", "", "", "", "com.a", false, false, false, false, false, false, false, 0, 0, 10, 10);
        Assert.True(UiTree.DumpIsOf([node], "com.a"));
        Assert.False(UiTree.DumpIsOf([node], "com.b"));
        Assert.Null(UiTree.DumpIsOf([node], null));
        Assert.Null(UiTree.DumpIsOf([], "com.a"));
    }

    [Fact]
    public void Fingerprint_difference()
    {
        var a = new byte[1024];
        var b = (byte[])a.Clone();
        Assert.Equal(0, ScreenImage.Difference(a, b));
        for (int i = 0; i < 20; i++) b[i] = 200;  // ~2% of the picture changed
        Assert.Equal(20 / 1024.0, ScreenImage.Difference(a, b), 6);
        b[100] = 10;                               // small brightness change is ignored
        Assert.Equal(20 / 1024.0, ScreenImage.Difference(a, b), 6);
    }
}

public class TextInputTests
{
    [Theory]
    [InlineData("hello world 123!?", true)]
    [InlineData("line1\nline2\tx", true)]
    [InlineData("안녕", false)]
    [InlineData("café", false)]
    [InlineData("😀", false)]
    public void Injectable_means_ascii_only(string text, bool expected)
        => Assert.Equal(expected, ScrcpyMessages.IsInjectable(text));

    [Fact]
    public void InjectText_layout()
    {
        byte[] m = ScrcpyMessages.InjectText("wifi");
        Assert.Equal(1, m[0]);
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32BigEndian(m.AsSpan(1)));
        Assert.Equal("wifi", Encoding.ASCII.GetString(m, 5, 4));
        Assert.Throws<ArgumentException>(() => ScrcpyMessages.InjectText(new string('a', 301)));
    }

    [Fact]
    public void Long_text_is_split_into_messages()
    {
        var chunks = ScrcpyMessages.InjectTextChunks(new string('a', 650)).ToList();
        Assert.Equal([300, 300, 50], chunks.Select(c => c.Length));
        Assert.Empty(ScrcpyMessages.InjectTextChunks(""));
    }
}

public class ConfigAndSettingsTests
{
    [Fact]
    public void Defaults_use_the_users_screen()
    {
        var c = new McpConfig();
        Assert.Equal("main", c.DefaultDisplay); // decided 2026-11-30: the user watches the assistant work
        Assert.True(c.RestoreClipboard);
    }

    [Fact]
    public void Config_json_with_comments_and_unknown_keys()
    {
        var c = McpConfig.Parse("""
            {
              // comment
              "_comment": "ignored",
              "blockedPackages": ["old setting, ignored"],
              "defaultDisplay": "main",
              "screenshotMaxSide": 800,
            }
            """);
        Assert.Equal("main", c.DefaultDisplay);
        Assert.Equal(800, c.ScreenshotMaxSide);
    }

    [Fact]
    public void Shipped_config_parses_to_defaults()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "twinput-mcp.json"); // copied by the server project
        var shipped = McpConfig.Parse(File.ReadAllText(file));
        var defaults = new McpConfig();
        Assert.Equal(defaults.DefaultDisplay, shipped.DefaultDisplay);
        Assert.Equal((defaults.VirtualDisplayMaxWidth, defaults.VirtualDisplayMaxHeight, defaults.VirtualDisplayDpi),
            (shipped.VirtualDisplayMaxWidth, shipped.VirtualDisplayMaxHeight, shipped.VirtualDisplayDpi));
    }

    [Fact]
    public void Settings_pages_use_multiple_task_only_on_the_ai_display()
    {
        Assert.Equal("-f 0x18000000 -a android.intent.action.POWER_USAGE_SUMMARY", SettingsPages.AmArguments("battery", null, multipleTask: true));
        Assert.Equal("-f 0x10000000 -a android.settings.WIFI_SETTINGS", SettingsPages.AmArguments("WiFi", null, multipleTask: false));
        Assert.Null(SettingsPages.AmArguments("nowhere", null, true));
    }

    [Fact]
    public void App_details_needs_a_valid_package()
    {
        Assert.EndsWith("-d package:com.kakao.talk", SettingsPages.AmArguments("app_details", "com.kakao.talk", true));
        Assert.Throws<PhoneException>(() => SettingsPages.AmArguments("app_details", null, true));
        Assert.Throws<PhoneException>(() => SettingsPages.AmArguments("app_details", "x; reboot", true));
    }
}
