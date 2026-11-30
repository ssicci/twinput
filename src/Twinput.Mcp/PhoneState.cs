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

    public static readonly PhoneState Unknown = new(null, null, null, null, null, [], null);

    public static PhoneState Parse(string text) => new(
        PhoneParsers.ParseAwake(text),
        PhoneParsers.ParseKeyguardShowing(text),
        PhoneParsers.ParseRotation(text),
        PhoneParsers.ParseMainSize(text),
        PhoneParsers.ParseActiveDisplayId(text),
        PhoneParsers.ParseTopActivities(text),
        PhoneParsers.ParseTopFocusedDisplay(text));

    /// <summary>Locked, or screen off: the user has to unlock the phone before anything can be operated.</summary>
    public bool Locked => KeyguardShowing == true || Awake == false;

    public string? TopPackage(int displayId) => Tops.TryGetValue(displayId, out var t) ? t.Package : null;

    public const string LockedMessage =
        "The phone is locked (or its screen is off). The user must unlock it; do not try to unlock it yourself, " +
        "and do not report the action as done.";
}
