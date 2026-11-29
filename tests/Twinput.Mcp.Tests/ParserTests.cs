using System.Text;

namespace Twinput.Mcp.Tests;

public class ParserTests
{
    [Fact]
    public void Devices_split_ready_and_other_states()
    {
        var (ready, other) = PhoneParsers.ParseDevices(
            "* daemon started successfully\r\nList of devices attached\r\nR3XX00000AA\tdevice\r\nEMU1\tunauthorized\r\n\r\n");
        Assert.Equal(["R3XX00000AA"], ready);
        Assert.Equal(["unauthorized"], other);
    }

    [Fact]
    public void Foreground_skips_null_focus_of_inactive_display()
    {
        const string text = "  mCurrentFocus=null\n  mFocusedApp=null\n" +
                            "  mCurrentFocus=Window{2db4e6b u0 com.kakao.talk/com.kakao.talk.activity.main.MainActivity}\n" +
                            "  mFocusedApp=ActivityRecord{33055417 u0 com.kakao.talk/.activity.main.MainActivity t22089}\n";
        Assert.Equal("com.kakao.talk", PhoneParsers.ParseForegroundPackage(text));
    }

    [Fact]
    public void Foreground_falls_back_to_focused_app_and_handles_windows_without_activity()
    {
        Assert.Equal("com.android.systemui",
            PhoneParsers.ParseForegroundPackage("  mCurrentFocus=Window{1a u0 com.android.systemui}\n"));
        Assert.Equal("com.example",
            PhoneParsers.ParseForegroundPackage("  mCurrentFocus=null\n  mFocusedApp=ActivityRecord{9 u0 com.example/.Main t1}\n"));
        Assert.Null(PhoneParsers.ParseForegroundPackage("  mCurrentFocus=null\n"));
    }

    [Fact]
    public void Battery_reads_header_not_event_log()
    {
        const string text = "Current Battery Service state:\n  AC powered: false\n  USB powered: true\n  status: 2\n  level: 42\n" +
                            "11-29 16:00:09.368  Sending ACTION_BATTERY_CHANGED: level:31, status:3\n";
        Assert.Equal(new BatteryInfo(42, "charging", "USB"), PhoneParsers.ParseBattery(text));
        Assert.Null(PhoneParsers.ParseBattery("nothing"));
    }

    private const string AppsOutput =
        "[server] INFO: Device: [samsung] samsung SM-F966N (Android 17)\n" +
        "[server] INFO: List of apps:\n" +
        " * Chrome                         com.android.chrome\n" +
        " * 설정                             com.android.settings\n" +
        " - YouTube ReVanced               app.revanced.android.youtube\n" +
        " * YouTube                        com.google.android.youtube\n" +
        " - 카카오 T                          com.kakao.taxi\n" +
        " - 카카오톡                           com.kakao.talk\n";

    [Fact]
    public void Apps_from_scrcpy_list()
    {
        var apps = PhoneParsers.ParseApps(AppsOutput);
        Assert.Equal(6, apps.Count);
        Assert.Contains(new AppEntry("카카오 T", "com.kakao.taxi", false), apps);
        Assert.Contains(new AppEntry("설정", "com.android.settings", true), apps);
    }

    [Theory]
    [InlineData("com.kakao.talk", "com.kakao.talk")]   // package
    [InlineData("카카오톡", "com.kakao.talk")]          // exact label
    [InlineData("youtube", "com.google.android.youtube")] // exact label, case-insensitive
    [InlineData("ReVanced", "app.revanced.android.youtube")] // unique partial
    [InlineData("카카오T", "com.kakao.taxi")]          // spaces ignored
    public void FindApp_matches(string query, string package)
        => Assert.Equal(package, PhoneParsers.FindApp(PhoneParsers.ParseApps(AppsOutput), query).Match?.Package);

    [Fact]
    public void FindApp_reports_ambiguity()
    {
        var (match, candidates) = PhoneParsers.FindApp(PhoneParsers.ParseApps(AppsOutput), "카카오");
        Assert.Null(match);
        Assert.Equal(2, candidates.Count);
    }

    [Fact]
    public void Rotation_and_awake()
    {
        Assert.Equal(1, PhoneParsers.ParseRotation("    mCurrentOrientation=1\n"));
        Assert.True(PhoneParsers.ParseAwake("  mWakefulness=Awake\n"));
        Assert.False(PhoneParsers.ParseAwake("  mWakefulness=Asleep\n"));
    }

    [Fact]
    public void Active_display_prefers_logical_display_0()
    {
        const string unfolded =
            "      Viewport INTERNAL: displayId=0, uniqueId=local:111, port=147, orientation=0, isActive=[1]\n" +
            "      Viewport INTERNAL: displayId=1, uniqueId=local:222, port=148, orientation=0, isActive=[0]\n";
        Assert.Equal("111", PhoneParsers.ParseActiveDisplayId(unfolded));
        const string folded =
            "  mViewports=[DisplayViewport{type=INTERNAL, valid=true, isActive=true, displayId=0, uniqueId='local:222'}]\n" +
            "      Viewport INTERNAL: displayId=0, uniqueId=local:222, port=148, orientation=1, isActive=[1]\n" +
            "      Viewport INTERNAL: displayId=1, uniqueId=local:111, port=147, orientation=0, isActive=[0]\n";
        Assert.Equal("222", PhoneParsers.ParseActiveDisplayId(folded));
        Assert.Null(PhoneParsers.ParseActiveDisplayId("nothing"));
    }

    [Fact]
    public void TrimToPng_drops_warning_text()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        byte[] withWarning = [.. Encoding.ASCII.GetBytes("[Warning] Multiple displays were found\n"), .. png];
        Assert.Equal(png, PhoneParsers.TrimToPng(withWarning));
        Assert.Equal(png, PhoneParsers.TrimToPng(png));
        Assert.Throws<PhoneException>(() => PhoneParsers.TrimToPng(Encoding.ASCII.GetBytes("error")));
    }
}
