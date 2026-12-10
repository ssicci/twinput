namespace Twinput.Phone.Dongle.Flash;

/// <summary>The dongle boards' chips. Both are built from the same firmware source and use the same serial protocol.</summary>
public enum DongleChip
{
    Esp32S3,
    Esp32C3,
}

public static class DongleChips
{
    /// <summary>
    /// The chip from STATUS <c>chip=</c> (firmware 0.6.0+). A dongle that does not report it runs older firmware, which
    /// was only built for the ESP32-S3. An unknown value gives null: the app has no image for it and offers no update.
    /// </summary>
    public static DongleChip? FromStatus(string? chip) => chip switch
    {
        null or "" or "esp32s3" => DongleChip.Esp32S3,
        "esp32c3" => DongleChip.Esp32C3,
        _ => null,
    };

    /// <summary>The chip id in an ESP image header (byte 12, esptool's IMAGE_CHIP_ID).</summary>
    public static ushort ImageChipId(this DongleChip chip) => chip switch
    {
        DongleChip.Esp32S3 => 9,
        DongleChip.Esp32C3 => 5,
        _ => throw new ArgumentOutOfRangeException(nameof(chip)),
    };

    public static DongleChip? FromImageChipId(ushort id) => id switch
    {
        9 => DongleChip.Esp32S3,
        5 => DongleChip.Esp32C3,
        _ => null,
    };

    /// <summary>
    /// The image file name prefix: <c>Twinput-Dongle-</c> for the ESP32-S3 (the name every release before firmware
    /// 0.6.0 used), <c>Twinput-Dongle-C3-</c> for the ESP32-C3.
    /// </summary>
    public static string FilePrefix(this DongleChip chip) => chip switch
    {
        DongleChip.Esp32S3 => "Twinput-Dongle-",
        DongleChip.Esp32C3 => "Twinput-Dongle-C3-",
        _ => throw new ArgumentOutOfRangeException(nameof(chip)),
    };

    public static string DisplayName(this DongleChip chip) => chip switch
    {
        DongleChip.Esp32S3 => "ESP32-S3",
        DongleChip.Esp32C3 => "ESP32-C3",
        _ => chip.ToString(),
    };
}
