namespace Twinput.Mcp.Tests;

public class HidInputTests
{
    [Theory]
    [InlineData('a', 0, 0x04)]
    [InlineData('Z', HidInput.Shift, 0x1D)]
    [InlineData('1', 0, 0x1E)]
    [InlineData('0', 0, 0x27)]
    [InlineData(':', HidInput.Shift, 0x33)]
    [InlineData('-', 0, 0x2D)]
    [InlineData('{', HidInput.Shift, 0x2F)]
    [InlineData(' ', 0, 0x2C)]
    [InlineData('\n', 0, 0x28)]
    [InlineData('~', HidInput.Shift, 0x35)]
    public void ForChar_uses_us_key_positions(char c, byte mods, byte usage)
        => Assert.Equal(new HidInput.Stroke(mods, usage), HidInput.ForChar(c));

    [Fact]
    public void ForChar_has_no_key_for_other_characters()
    {
        Assert.Null(HidInput.ForChar('한'));
        Assert.Null(HidInput.ForChar('é'));
    }

    [Theory]
    [InlineData("ctrl+c", HidInput.Ctrl, 0x06)]
    [InlineData("Ctrl + L", HidInput.Ctrl, 0x0F)]
    [InlineData("win+r", HidInput.Win, 0x15)]
    [InlineData("win", HidInput.Win, 0)]
    [InlineData("alt+f4", HidInput.Alt, 0x3D)]
    [InlineData("shift+f10", HidInput.Shift, 0x43)]
    [InlineData("esc", 0, 0x29)]
    [InlineData("up", 0, 0x52)]
    [InlineData("f12", 0, 0x45)]
    [InlineData("ctrl+shift+esc", HidInput.Ctrl | HidInput.Shift, 0x29)]
    [InlineData("hangul", HidInput.RightAlt, 0)]
    [InlineData("hanja", HidInput.RightCtrl, 0)]
    [InlineData("ctrl++", HidInput.Ctrl | HidInput.Shift, 0x2E)]
    [InlineData("ctrl+A", HidInput.Ctrl, 0x04)]
    public void ParseCombo_reads_modifiers_and_key(string combo, int mods, int usage)
        => Assert.Equal(new HidInput.Stroke((byte)mods, (byte)usage), HidInput.ParseCombo(combo));

    [Theory]
    [InlineData("ctrl+banana")]
    [InlineData("ctrl+a+b")]
    [InlineData("ctrl+")]
    public void ParseCombo_rejects_unknown_or_double_keys(string combo)
        => Assert.Throws<PhoneException>(() => HidInput.ParseCombo(combo));

    [Fact]
    public void Press_holds_modifiers_around_the_key_and_releases_everything()
    {
        var reports = HidInput.Press(HidInput.ParseCombo("ctrl+v")).ToList();
        Assert.Equal(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 }, reports[0]);
        Assert.Equal(new byte[] { 1, 0, 0x19, 0, 0, 0, 0, 0 }, reports[1]);
        Assert.Equal(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 }, reports[2]);
        Assert.Equal(new byte[8], reports[^1]);
        // A plain key is just down and up.
        Assert.Equal(2, HidInput.Press(HidInput.ForChar('a')!.Value).Count());
    }

    [Theory]
    [InlineData("한글", "gksrmf")]
    [InlineData("과", "rhk")]       // compound vowel ㅘ = ㅗ + ㅏ
    [InlineData("값", "rkqt")]      // compound final ㅄ = ㅂ + ㅅ
    [InlineData("빠른", "Qkfms")]   // double consonant with Shift
    [InlineData("예", "dP")]
    [InlineData("ㅋㅋ", "zz")]
    [InlineData("a 1한", "a 1gks")]
    public void HangulToKeys_types_2set_positions(string text, string keys)
        => Assert.Equal(keys, HidInput.HangulToKeys(text));

    [Fact]
    public void Runs_split_text_by_input_language_keeping_neutral_characters_in_place()
    {
        var runs = HidInput.Runs("abc 한글 과 값, ok 1");
        Assert.Equal(
            [(false, "abc ", "abc "), (true, "한글 과 값, ", "gksrmf rhk rkqt, "), (false, "ok 1", "ok 1")],
            runs);
        Assert.Equal("abc 한글 과 값, ok 1", string.Concat(runs.Select(r => r.Text)));
        Assert.Equal([(false, "12 !", "12 !")], HidInput.Runs("12 !"));
    }

    [Theory]
    [InlineData("esc", true)]
    [InlineData("win", true)]
    [InlineData("win+r", true)]
    [InlineData("alt+f4", true)]
    [InlineData("alt+tab", true)]
    [InlineData("ralt+tab", true)]
    [InlineData("ctrl+l", false)]
    [InlineData("shift+f10", false)]
    [InlineData("f4", false)]
    [InlineData("tab", false)]
    [InlineData("hangul", false)]
    public void TakenByPhone_flags_keys_the_phone_keeps(string combo, bool taken)
        => Assert.Equal(taken, HidInput.TakenByPhone(HidInput.ParseCombo(combo)) != null);

    [Fact]
    public void Mouse_report_is_little_endian_with_wheel_and_pan()
    {
        Assert.Equal(new byte[] { 0x02, 0xF4, 0x01, 0x38, 0xFF, 0xFF, 0x01 },
            HidInput.Mouse(500, -200, HidInput.Buttons.Right, wheel: -1, pan: 1));
        Assert.Equal(new byte[] { 0, 0xFF, 0x7F, 0x01, 0x80, 0x7F, 0x81 }, HidInput.Mouse(99999, -99999, wheel: 500, pan: -500));
    }

    [Fact]
    public void Uhid_messages_follow_the_scrcpy_layout()
    {
        var create = ScrcpyMessages.UhidCreate(2, "m", [0xAA, 0xBB]);
        Assert.Equal(new byte[] { 12, 0, 2, 0, 0, 0, 0, 1, (byte)'m', 0, 2, 0xAA, 0xBB }, create);
        Assert.Equal(new byte[] { 13, 0, 1, 0, 2, 7, 8 }, ScrcpyMessages.UhidInput(1, [7, 8]));
        Assert.Equal(new byte[] { 14, 0, 2 }, ScrcpyMessages.UhidDestroy(2));
    }

    [Fact]
    public void Mouse_descriptor_declares_the_seven_byte_report()
    {
        // 5 button bits + 3 padding, 2 x 16 bit, wheel 8 bit, pan 8 bit = 56 bits.
        Assert.Equal(7, HidInput.Mouse(0, 0).Length);
        var d = HidInput.MouseDescriptor.ToArray();
        Assert.Contains(new byte[] { 0x0A, 0x38, 0x02 }, Windows(d, 3)); // AC Pan
        Assert.Equal(0xC0, d[^1]);
    }

    private static IEnumerable<byte[]> Windows(byte[] d, int n) => Enumerable.Range(0, d.Length - n + 1).Select(i => d[i..(i + n)]);
}

public class MousePlacementTests
{
    // Real `dumpsys input` lines (Galaxy Z Fold7 inner screen, landscape), shortened to what PointerCommand keeps.
    private const string Hovering = """
          Device 109: Twinput AI mouse
            EventHub Devices: [ 153 ]
        --
                MouseCursorController:
                  viewport: Viewport INTERNAL: displayId=0, uniqueId=local:1, port=147, orientation=1, densityDpi=420 xDpi=367.552948, yDpi=367.374817, logicalFrame=[0, 0, 2184, 1968], physicalFrame=[0, 0, 2184, 1968], deviceSize=[2184, 1968], isActive=[1]
        --
                DeviceId(108):[touchingPointers=[], downTimeInTarget=<not set>, hoveringPointers=[Pointer(id=0, MOUSE) at (1919.77, 87.5498)], pilferingPointerIds=<none>]
                DeviceId(109):[touchingPointers=[], downTimeInTarget=<not set>, hoveringPointers=[Pointer(id=0, MOUSE) at (1164.12, 1339.8)], pilferingPointerIds=<none>]
        """;

    [Fact]
    public void ParsePointer_turns_the_natural_hover_position_into_screen_pixels()
    {
        var p = PhoneParsers.ParsePointer(Hovering, PhoneSession.MouseName)!.Value;
        Assert.Equal((1339.8, 1968 - 1164.12, 2184, 1968), (p.X, p.Y, p.Width, p.Height));
    }

    [Fact]
    public void ParsePointer_reads_only_its_own_device_and_needs_a_hover_position()
    {
        Assert.Null(PhoneParsers.ParsePointer(Hovering.Replace("Twinput AI mouse", "Other mouse"), PhoneSession.MouseName));
        // With the button held the phone lists the mouse as touching, without a position.
        string held = Hovering.Replace("DeviceId(109):[touchingPointers=[], downTimeInTarget=<not set>, hoveringPointers=[Pointer(id=0, MOUSE) at (1164.12, 1339.8)]",
            "DeviceId(109):[touchingPointers=[Pointer(id=0, MOUSE)], downTimeInTarget=286906253662000, hoveringPointers=[]");
        Assert.Null(PhoneParsers.ParsePointer(held, PhoneSession.MouseName));
    }

    [Theory]
    [InlineData(0, 100, 200, 100, 200)]
    [InlineData(1, 1968, 0, 0, 0)]     // top-left corner, measured
    [InlineData(3, 0, 2184, 0, 0)]
    public void ParsePointer_handles_each_orientation(int orientation, double hx, double hy, double sx, double sy)
    {
        string text = Hovering.Replace("orientation=1", $"orientation={orientation}").Replace("(1164.12, 1339.8)", $"({hx}, {hy})");
        var p = PhoneParsers.ParsePointer(text, PhoneSession.MouseName)!.Value;
        Assert.Equal((sx, sy), (p.X, p.Y));
    }

    [Fact]
    public void DragSteps_add_up_to_the_whole_move_with_the_button_held()
    {
        var steps = PhoneSession.DragSteps(-913, 301, 2.68, HidInput.Buttons.Left).ToList();
        int dx = 0, dy = 0;
        foreach (var s in steps)
        {
            Assert.Equal(HidInput.MouseId, s.Device);
            Assert.Equal(1, s.Report[0]); // left button held in every report
            dx += (short)(s.Report[1] | s.Report[2] << 8);
            dy += (short)(s.Report[3] | s.Report[4] << 8);
        }
        Assert.Equal((Math.Round(-913 / 2.68), Math.Round(301 / 2.68)), ((double)dx, (double)dy));
    }

    [Theory]
    [InlineData("    CredentialType: PIN", "PIN")]
    [InlineData("    CredentialType: PATTERN", "pattern")]
    [InlineData("    CredentialType: PASSWORD_OR_PIN", "PIN")]
    [InlineData("    CredentialType: PASSWORD", "password")]
    [InlineData("    CredentialType: NONE", null)]
    [InlineData("", null)]
    public void ParseCredentialType_names_the_lock_kind(string line, string? kind)
        => Assert.Equal(kind, PhoneParsers.ParseCredentialType(line));

    [Theory]
    [InlineData(" User 0: trustState=TRUSTED, trustManaged=1, deviceLocked=0, isActiveUnlockRunning=0", false)]
    [InlineData(" User 0: trustState=UNTRUSTED, trustManaged=1, deviceLocked=1", true)]
    [InlineData("Trust manager state:", null)]
    public void ParseDeviceLocked_tells_whether_a_credential_is_needed(string text, bool? locked)
        => Assert.Equal(locked, PhoneParsers.ParseDeviceLocked(text));

    [Fact]
    public void The_wake_key_is_one_that_does_nothing_in_an_app()
    {
        // Esc would act as Back if it ever reached an app; Shift alone does nothing there.
        var k = PhoneSession.WakeStroke;
        Assert.Null(HidInput.TakenByPhone(k));
        Assert.Equal(0, k.Usage);
    }
}
