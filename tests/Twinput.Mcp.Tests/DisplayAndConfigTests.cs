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
    private static UiNode Field(string text, bool focused = true, bool editable = true)
        => new(text, "", "app:id/search", editable ? "android.widget.EditText" : "android.widget.TextView", "app",
            true, false, false, editable, false, false, focused, 0, 0, 100, 50);

    [Fact]
    public void Garbled_field_is_reported()
    {
        // Measured: Samsung keyboard in Korean mode turned key events for "USB A to C" into jamo.
        string? warning = TextInput.Check([Field("ㅕ뉴 ㅁ 새 ㅊ")], "USB A to C", clear: false);
        Assert.NotNull(warning);
        Assert.Contains("does not match", warning);
    }

    [Fact]
    public void Field_containing_the_text_is_fine()
    {
        Assert.Null(TextInput.Check([Field("towild USB A to C")], "USB A to C", clear: false));
        Assert.Null(TextInput.Check([Field("블루투스  테스트")], "블루투스 테스트", clear: false)); // spaces normalised
    }

    [Fact]
    public void Clear_needs_exactly_the_text()
    {
        Assert.Null(TextInput.Check([Field("wifi")], "wifi", clear: true));
        Assert.NotNull(TextInput.Check([Field("old text wifi")], "wifi", clear: true));
    }

    [Fact]
    public void Unfocused_text_field_is_reported()
    {
        // Measured: a search box showing "마우스" without focus ignored paste and delete; the tool looked successful.
        string? warning = TextInput.Check([Field("마우스", focused: false)], "USB", clear: false);
        Assert.NotNull(warning);
        Assert.Contains("no text field has input focus", warning);
        Assert.Null(TextInput.Check([], "USB", clear: false)); // no text field on screen: nothing to say
    }

    [Fact]
    public void Clear_command_selects_all_then_deletes_only_when_nothing_is_typed()
    {
        Assert.Equal("input keycombination KEYCODE_CTRL_LEFT KEYCODE_A", TextInput.ClearCommand("input ", deleteSelection: false));
        Assert.Equal("input -d 7 keycombination KEYCODE_CTRL_LEFT KEYCODE_A; input -d 7 keyevent KEYCODE_DEL",
            TextInput.ClearCommand("input -d 7 ", deleteSelection: true));
    }

    [Fact]
    public void Delete_key_is_backspace()
        => Assert.Equal("KEYCODE_DEL", PhoneSession.Keys["delete"]);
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

public class AdbEnvironmentTests
{
    [Fact]
    public void Adb_runs_without_mdns()
    {
        // The adb server inherits this; with mDNS on it opens network sockets and Windows asks about the firewall.
        var psi = new Adb(@"C:\adb.exe").NewStartInfo(["devices"]);
        Assert.Equal("0", psi.Environment["ADB_MDNS"]);
        Assert.DoesNotContain("-a", psi.ArgumentList); // the server stays on localhost
    }
}
