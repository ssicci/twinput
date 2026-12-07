namespace Twinput.Contracts;

/// <summary>동글 광고 이름 규칙: "Twinput-" + 사용자가 정하는 뒷부분.</summary>
public static class DongleNames
{
    /// <summary>바꿀 수 없는 앞부분.</summary>
    public const string Prefix = "Twinput-";

    /// <summary>뒷부분 최대 길이 (31바이트 광고에 이름 전체가 들어가도록).</summary>
    public const int MaxSuffixLength = 12;

    /// <summary>뒷부분이 규칙에 맞는지: 1~12자, ASCII 영문·숫자·'-'·'_'.</summary>
    public static bool IsValidSuffix(string? suffix)
    {
        if (string.IsNullOrEmpty(suffix) || suffix.Length > MaxSuffixLength) return false;
        foreach (char c in suffix)
            if (!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')) return false;
        return true;
    }

    /// <summary>전체 이름에서 뒷부분을 꺼낸다. 앞부분이 다르면 null.</summary>
    public static string? SuffixOf(string? name)
        => name is not null && name.StartsWith(Prefix, StringComparison.Ordinal) ? name[Prefix.Length..] : null;
}

/// <summary>미디어 키의 HID usage (Consumer 페이지 0x0C).</summary>
public static class ConsumerUsage
{
    public const ushort VolumeUp = 0xE9;
    public const ushort VolumeDown = 0xEA;
    public const ushort Mute = 0xE2;
    public const ushort PlayPause = 0xCD;
    public const ushort NextTrack = 0xB5;
    public const ushort PreviousTrack = 0xB6;
    public const ushort Stop = 0xB7;
}
