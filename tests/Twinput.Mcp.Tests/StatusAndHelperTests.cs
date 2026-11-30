namespace Twinput.Mcp.Tests;

public class StatusAndHelperTests
{
    [Fact]
    public void Wifi_status()
    {
        Assert.Equal((true, (string?)null), PhoneParsers.ParseWifi("Wifi is enabled\nWifi scanning is always available\nWifi is not connected\n"));
        Assert.Equal((true, "Home-5G"), PhoneParsers.ParseWifi("Wifi is enabled\nWifi is connected to \"Home-5G\"\n"));
        Assert.Equal((true, "Office"), PhoneParsers.ParseWifi("Wifi is enabled\nWifiInfo: SSID: \"Office\", BSSID: 00:11:22:33:44:55\n"));
        Assert.Equal((true, (string?)null), PhoneParsers.ParseWifi("Wifi is enabled\nWifiInfo: SSID: \"<unknown ssid>\"\n"));
        Assert.Equal((false, (string?)null), PhoneParsers.ParseWifi("Wifi is disabled\n"));
    }

    [Fact]
    public void Volume_and_tagged_lines()
    {
        const string text = "MAKER=samsung\nBT=1\nAudioManager.getStreamVolume(3) -> 6\nAudioManager.getStreamMaxVolume(3) -> 15\n" +
                            "AudioManager.getStreamVolume(2) -> 0\nAudioManager.getStreamMaxVolume(2) -> 15\n";
        Assert.Equal((6, 15), PhoneParsers.ParseVolume(text, 3));
        Assert.Equal((0, 15), PhoneParsers.ParseVolume(text, 2));
        Assert.Null(PhoneParsers.ParseVolume(text, 4));
        Assert.Equal("samsung", PhoneParsers.ParseTagged(text, "MAKER"));
        Assert.Equal("1", PhoneParsers.ParseTagged(text, "BT"));
        Assert.Null(PhoneParsers.ParseTagged(text, "AIRPLANE"));
    }

    // Shape of PhoneState.Command output (one adb call), measured on the test phone with the screen off.
    private const string LockedState =
        "  mWakefulness=Dozing\n    mCurrentOrientation=0\n" +
        "      Viewport INTERNAL: displayId=0, uniqueId=local:1, port=147, orientation=0, logicalFrame=[0, 0, 1968, 2184], isActive=[1]\n" +
        "Display #0 (activities from top to bottom):\n  mTopFocusedDisplayId=0\n    isKeyguardShowing=true\n";

    [Fact]
    public void Phone_state_from_one_call()
    {
        var s = PhoneState.Parse(LockedState);
        Assert.False(s.Awake);
        Assert.True(s.KeyguardShowing);
        Assert.True(s.Locked);
        Assert.Equal((1968, 2184), s.MainSize);
        Assert.Equal("1", s.MainCaptureId);
        Assert.Equal(0, s.FocusedDisplay);
        Assert.Null(s.TopPackage(0));
    }

    [Theory]
    [InlineData("mWakefulness=Awake", "isKeyguardShowing=false", false)]
    [InlineData("mWakefulness=Awake", "isKeyguardShowing=true", true)]  // lock screen showing
    [InlineData("mWakefulness=Asleep", "isKeyguardShowing=false", true)] // screen off, not locked yet
    [InlineData("", "", false)]                                          // unknown: do not refuse
    public void Locked_means_keyguard_or_screen_off(string power, string keyguard, bool locked)
        => Assert.Equal(locked, PhoneState.Parse(power + "\n" + keyguard + "\n").Locked);

    [Theory]
    [InlineData(0, "7", true)]   // scrcpy's value still set: put the user's 0 back
    [InlineData(2, "7\n", true)]
    [InlineData(0, "0", false)]  // already restored (scrcpy clean-up ran)
    [InlineData(0, "3", false)]  // the user changed it since: leave it
    [InlineData(7, "7", false)]  // the user had 7 themselves
    [InlineData(0, "", false)]
    public void Stay_awake_restore_rule(int saved, string current, bool restore)
        => Assert.Equal(restore, KeepAwake.ShouldRestore(saved, current));

    // Output of Helper/UiDump.java: uiautomator's format plus an "editable" attribute.
    private const string HelperXml =
        "<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation=\"0\" display=\"7\">" +
        "<node text=\"\" resource-id=\"\" class=\"android.widget.FrameLayout\" package=\"com.android.chrome\" content-desc=\"\" checkable=\"false\" checked=\"false\" clickable=\"false\" focused=\"false\" scrollable=\"false\" long-clickable=\"false\" editable=\"false\" bounds=\"[0,0][1080,2160]\">" +
        "<node text=\"서울 날씨\" resource-id=\"com.android.chrome:id/url_bar\" class=\"android.widget.EditText\" package=\"com.android.chrome\" content-desc=\"\" checkable=\"false\" checked=\"false\" clickable=\"true\" focused=\"true\" scrollable=\"false\" long-clickable=\"true\" editable=\"true\" bounds=\"[100,80][900,180]\"></node>" +
        "<node text=\"\" resource-id=\"\" class=\"android.view.View\" package=\"com.android.chrome\" content-desc=\"search box\" checkable=\"false\" checked=\"false\" clickable=\"true\" focused=\"false\" scrollable=\"false\" long-clickable=\"false\" editable=\"true\" bounds=\"[40,400][1040,500]\"></node>" +
        "</node></hierarchy>\n";

    [Fact]
    public void Helper_output_parses_like_uiautomator_and_reads_editable()
    {
        var items = UiTree.Interesting(UiTree.Parse(HelperXml), 1080, 2160);
        Assert.Equal(2, items.Count);
        Assert.True(items[0].Editable);  // EditText
        Assert.True(items[1].Editable);  // web field: not an EditText, but editable
        Assert.Equal("서울 날씨", items[0].Text);
    }

    [Fact]
    public void Same_screen_ignores_new_objects_but_not_changes()
    {
        var a = UiTree.Parse(HelperXml);
        var b = UiTree.Parse(HelperXml);
        Assert.True(UiTree.SameScreen(a, b));
        var c = UiTree.Parse(HelperXml.Replace("서울 날씨", "부산 날씨"));
        Assert.False(UiTree.SameScreen(a, c));
    }
}
