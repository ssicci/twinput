namespace Twinput.Mcp;

/// <summary>
/// Everything a tool needs to know about the phone before and after acting, read with one adb call
/// (<see cref="Command"/>) instead of five: about 0.4 s instead of about 1.5 s.
/// </summary>
internal sealed record PhoneState(
    bool? Awake,
    bool? KeyguardShowing,
    int? Rotation,
    (int W, int H)? MainSize,
    string? MainCaptureId,
    Dictionary<int, (string Package, int TaskId)> Tops,
    int? FocusedDisplay)
{
    public const string Command =
        "dumpsys power | grep -m1 mWakefulness=; " +
        "dumpsys display | grep -m1 mCurrentOrientation; " +
        "dumpsys input | grep 'Viewport INTERNAL'; " +
        "dumpsys activity activities | grep -E 'Display #|topResumedActivity'; " +
        "w=$(dumpsys window); echo \"$w\" | grep -m1 mTopFocusedDisplayId; echo \"$w\" | grep -m1 isKeyguardShowing=";

    /// <summary>Only screen on/off and the lock screen (about 0.3 s instead of about 1.2 s for <see cref="Command"/>).</summary>
    public const string ScreenCommand = "dumpsys power | grep -m1 mWakefulness=; dumpsys window | grep -m1 isKeyguardShowing=";

    /// <summary>This state with screen on/off and lock screen taken from <see cref="ScreenCommand"/> output.</summary>
    public PhoneState WithScreen(string text) => this with
    {
        Awake = PhoneParsers.ParseAwake(text) ?? Awake,
        KeyguardShowing = PhoneParsers.ParseKeyguardShowing(text) ?? KeyguardShowing,
    };

    public static readonly PhoneState Unknown = new(null, null, null, null, null, [], null);

    public static PhoneState Parse(string text) => new(
        PhoneParsers.ParseAwake(text),
        PhoneParsers.ParseKeyguardShowing(text),
        PhoneParsers.ParseRotation(text),
        PhoneParsers.ParseMainSize(text),
        PhoneParsers.ParseActiveDisplayId(text),
        PhoneParsers.ParseTopActivities(text),
        PhoneParsers.ParseTopFocusedDisplay(text));

    /// <summary>Lock screen showing, or screen off.</summary>
    public bool Locked => KeyguardShowing == true || Awake == false;

    public string? TopPackage(int displayId) => Tops.TryGetValue(displayId, out var t) ? t.Package : null;

    /// <summary>A plain statement of the screen state when it is off or locked, or null. Facts only: actions still run.</summary>
    public string? ScreenNote => Awake == false ? "The phone's screen is off."
        : KeyguardShowing == true ? "The phone's lock screen is showing." : null;
}
