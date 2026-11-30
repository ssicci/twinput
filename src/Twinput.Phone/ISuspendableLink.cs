namespace Twinput.Phone;

/// <summary>
/// A link that can stop and later resume its connection without being disposed (used by
/// <see cref="Dongle.AutoPhoneLink"/> to turn the USB/adb link off and on at run time).
/// </summary>
public interface ISuspendableLink
{
    /// <summary>True: no connection attempts and no connection. Any thread, returns at once.</summary>
    bool Suspended { get; set; }
}
