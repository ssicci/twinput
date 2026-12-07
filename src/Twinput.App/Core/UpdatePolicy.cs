using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Twinput.App.Core;

/// <summary>X.Y.Z[-접미사] 버전. 접미사가 있으면 같은 숫자의 정식 버전보다 낮다.</summary>
public readonly record struct AppVersion(int Major, int Minor, int Patch, string Pre) : IComparable<AppVersion>
{
    public static bool TryParse(string? text, out AppVersion version)
    {
        version = default;
        if (text is null) return false;
        var m = Regex.Match(text.Trim(), @"^v?(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.\-]+))?(?:\+.*)?$");
        if (!m.Success) return false;
        version = new AppVersion(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), m.Groups[4].Value);
        return true;
    }

    public int CompareTo(AppVersion o)
    {
        int c = Major.CompareTo(o.Major);
        if (c == 0) c = Minor.CompareTo(o.Minor);
        if (c == 0) c = Patch.CompareTo(o.Patch);
        if (c != 0) return c;
        if (Pre == o.Pre) return 0;
        if (Pre.Length == 0) return 1;      // 정식 > 접미사 있는 버전
        if (o.Pre.Length == 0) return -1;
        return string.CompareOrdinal(Pre, o.Pre);
    }

    public override string ToString() => $"{Major}.{Minor}.{Patch}" + (Pre.Length > 0 ? "-" + Pre : "");
}

public static class UpdatePolicy
{
    /// <summary>
    /// 새 버전을 사용자에게 보여 줄지. candidate 가 현재보다 높아야 하고,
    /// 자동 확인은 사용자가 건너뛴 버전을 다시 보여 주지 않는다 (수동 확인은 보여 준다).
    /// </summary>
    public static bool ShouldOffer(string? current, string? candidate, string? skipped, bool manual)
    {
        if (!AppVersion.TryParse(candidate, out var cand)) return false;
        if (AppVersion.TryParse(current, out var cur) && cand.CompareTo(cur) <= 0) return false;
        if (manual) return true;
        return !(AppVersion.TryParse(skipped, out var skip) && skip.CompareTo(cand) == 0);
    }
}

/// <summary>GitHub 릴리스 노트(마크다운)를 업데이트 창의 일반 텍스트로 다듬는다.</summary>
public static class ReleaseNotes
{
    public const int MaxLength = 6000;

    /// <summary>
    /// 영문 → 가로줄(---) → 한글 순서로 병기된 노트에서 지정한 언어 쪽만 꺼낸다.
    /// 앞쪽에 한글이 없고 뒤쪽에 한글이 있을 때만 병기로 보고, 그렇지 않은 노트(구분이 없거나 한 언어뿐)는 그대로 돌려준다.
    /// </summary>
    public static string ForLanguage(string? markdown, string lang)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return markdown ?? "";
        string s = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
        var m = Regex.Match(s, @"^[ \t]*---+[ \t]*$", RegexOptions.Multiline);
        if (!m.Success) return markdown;
        string first = s[..m.Index], second = s[(m.Index + m.Length)..];
        if (HasHangul(first) || !HasHangul(second)) return markdown;
        return (lang == Language.Korean ? second : first).Trim();
    }

    private static bool HasHangul(string text) => text.Any(c => c is >= '\uAC00' and <= '\uD7A3');

    public static string Clean(string? markdown, System.Globalization.CultureInfo? culture = null)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return L.T("Update_NoNotes", culture);
        string s = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
        s = Regex.Replace(s, @"<!--.*?-->", "", RegexOptions.Singleline);
        var lines = new List<string>();
        foreach (var raw in s.Split('\n'))
        {
            string line = raw.TrimEnd();
            if (Regex.IsMatch(line, @"^\s*(-{3,}|\*{3,}|_{3,})\s*$")) { lines.Add("────────────────────"); continue; }   // 가로줄
            line = Regex.Replace(line, @"^\s{0,3}#{1,6}\s*", "");                 // 제목 표시
            line = Regex.Replace(line, @"^(\s*)[-*+]\s+", "$1• ");                // 목록 표시
            line = Regex.Replace(line, @"\*\*(.+?)\*\*|__(.+?)__", "$1$2");        // 굵게
            line = Regex.Replace(line, @"`([^`]*)`", "$1");                       // 코드
            line = Regex.Replace(line, @"\[([^\]]+)\]\([^)]+\)", "$1");           // 링크
            lines.Add(line);
        }
        s = Regex.Replace(string.Join("\n", lines), @"\n{3,}", "\n\n").Trim();
        if (s.Length > MaxLength) s = s[..MaxLength].TrimEnd() + "\n…";
        return s.Replace("\n", Environment.NewLine);
    }
}

/// <summary>%LocalAppData%\Twinput\settings.json. 지금은 건너뛴 버전 하나만 저장한다.</summary>
public sealed class SettingsStore
{
    private sealed class Data
    {
        public string? SkippedVersion { get; set; }
        /// <summary>"auto"(기본), "ko", "en".</summary>
        public string? Language { get; set; }
        /// <summary>종료할 때 폰 USB 디버깅 끄기. 없으면 켜짐(기본).</summary>
        public bool? DisableUsbDebuggingOnExit { get; set; }
        /// <summary>마지막으로 확인했을 때 폰에 도우미 앱이 있었는지.</summary>
        public bool? CompanionPresent { get; set; }
        /// <summary>옛 PhoneEdge 에서 이름이 바뀌었다는 안내를 이미 보여 줬는지.</summary>
        public bool? LegacyNoticeShown { get; set; }
        /// <summary>연결된 동안 폰 화면 켜짐 유지. 없으면 켜짐(기본).</summary>
        public bool? KeepScreenOn { get; set; }
        /// <summary>경계 전환 표시. 없으면 켜짐(기본).</summary>
        public bool? EdgeCrossingEffect { get; set; }
        /// <summary>USB 케이블 연결(USB 디버깅 필요) 사용. 없으면 꺼짐(기본) — 기본 연결은 동글이다.</summary>
        public bool? UsbLinkEnabled { get; set; }
        /// <summary>동글 펌웨어 업데이트가 있다고 마지막으로 알린 버전 (같은 버전은 다시 알리지 않는다).</summary>
        public string? FirmwareNoticeVersion { get; set; }
        /// <summary>고른 폰 기종 ID (<see cref="PhoneModels"/>), "custom" 이면 CustomWidth/Height. 없으면 고르지 않음.</summary>
        public string? PhoneModel { get; set; }
        public int? CustomWidth { get; set; }
        public int? CustomHeight { get; set; }
        /// <summary>0.6 의 폰 위치("right"/"left"). 0.7 은 처음 실행할 때 프로필로 옮기고 지운다.</summary>
        public string? PhoneSide { get; set; }
        /// <summary>모니터 구성마다 기억한 폰 자리.</summary>
        public List<LayoutProfile>? Profiles { get; set; }
        /// <summary>오진입 방지 값. 없으면 기본값 (<see cref="EntryGuard.Default"/>).</summary>
        public EntryGuardData? EntryGuard { get; set; }
    }

    /// <summary>settings.json 의 EntryGuard. 빠진 값은 기본값을 쓴다.</summary>
    public sealed class EntryGuardData
    {
        public double? CornerRatio { get; set; }
        public int? PushCounts { get; set; }
        public int? IdleResetMs { get; set; }
    }

    /// <summary>0.6 의 폰 위치 설정 값 (없으면 null). 프로필로 옮긴 뒤에는 <see cref="ClearLegacyPhoneSide"/> 로 지운다.</summary>
    public string? LegacyPhoneSide => Read().PhoneSide;

    public void ClearLegacyPhoneSide() { var d = Read(); if (d.PhoneSide == null) return; d.PhoneSide = null; Write(d); }

    /// <summary>저장된 배치 프로필 목록 (복사본).</summary>
    public List<LayoutProfile> Profiles => Read().Profiles ?? new();

    /// <summary>같은 모니터 구성 키의 프로필을 바꾸거나 추가한다.</summary>
    public void SaveProfile(LayoutProfile profile)
    {
        var d = Read();
        var list = d.Profiles ?? new();
        list.RemoveAll(p => p.Key == profile.Key);
        list.Add(profile);
        d.Profiles = list;
        Write(d);
    }

    /// <summary>오진입 방지 값: settings.json 에서 바꾼 값이 있으면 그것(허용 범위로 맞춤), 없으면 기본값.</summary>
    /// <summary>오진입 방지 값을 저장한다 (설정 창의 슬라이더). 허용 범위로 맞춘 값을 쓴다.</summary>
    public void SetGuard(EntryGuard guard)
    {
        var g = guard.Clamped();
        var d = Read();
        d.EntryGuard = new EntryGuardData { CornerRatio = g.CornerRatio, PushCounts = g.PushCounts, IdleResetMs = g.IdleResetMs };
        Write(d);
    }

    public EntryGuard Guard
    {
        get
        {
            var g = Read().EntryGuard;
            var def = EntryGuard.Default;
            return g == null ? def : new EntryGuard(g.CornerRatio ?? def.CornerRatio, g.PushCounts ?? def.PushCounts, g.IdleResetMs ?? def.IdleResetMs).Clamped();
        }
    }

    /// <summary>동글 펌웨어 업데이트가 있다고 마지막으로 알린 버전 (없으면 null).</summary>
    public string? FirmwareNoticeVersion
    {
        get => Read().FirmwareNoticeVersion;
        set { var d = Read(); d.FirmwareNoticeVersion = value; Write(d); }
    }

    /// <summary>고른 폰 기종 ID (없으면 null = 고르지 않음). "custom" 이면 직접 입력한 크기.</summary>
    public string? PhoneModelId => Read().PhoneModel;

    /// <summary>직접 입력한 화면 크기 (범위 안의 값이 있을 때만).</summary>
    public (int Width, int Height)? CustomScreenSize
        => Read() is { CustomWidth: { } w, CustomHeight: { } h } && PhoneModels.IsValidSize(w, h) ? (w, h) : null;

    /// <summary>
    /// 링크에 넣을 화면 크기: 고른 기종의 크기, "custom" 이면 직접 입력한 크기, 고르지 않았거나 알 수 없는 ID 면 null.
    /// </summary>
    public (int Width, int Height)? ChosenScreenSize
    {
        get
        {
            string? id = PhoneModelId;
            if (id == PhoneModels.CustomId) return CustomScreenSize;
            return PhoneModels.Find(id) is { } m ? (m.Width, m.Height) : null;
        }
    }

    /// <summary>기종을 고른다. null 이면 고르지 않음으로 되돌린다. 직접 입력한 크기는 지우지 않는다.</summary>
    public void ChoosePhoneModel(string? id)
    {
        var d = Read();
        d.PhoneModel = id;
        Write(d);
    }

    /// <summary>직접 입력한 크기를 저장하고 그것을 고른다. 범위 밖이면 false (저장하지 않음).</summary>
    public bool ChooseCustomSize(int width, int height)
    {
        if (!PhoneModels.IsValidSize(width, height)) return false;
        var d = Read();
        d.CustomWidth = width;
        d.CustomHeight = height;
        d.PhoneModel = PhoneModels.CustomId;
        Write(d);
        return true;
    }

    /// <summary>USB 케이블 연결을 쓸지 (고급 설정). 새 설치의 기본값은 false.</summary>
    public bool UsbLinkEnabled
    {
        get => Read().UsbLinkEnabled ?? false;
        set { var d = Read(); d.UsbLinkEnabled = value; Write(d); }
    }

    /// <summary>
    /// 처음 한 번 값을 정해 저장한다. 새 설치(settings.json 이 없음)는 꺼짐, 이 기능이 생기기 전부터 쓰던 설치(파일이 이미 있음)는
    /// 지금까지 USB 로 쓰고 있었으므로 켜짐으로 저장해 갑자기 끊기지 않게 한다. 이미 값이 있으면 아무것도 하지 않는다.
    /// 설정을 쓰는 다른 코드보다 먼저 한 번 불러야 한다 (먼저 쓰면 새 설치도 "이미 있던 파일"로 보인다).
    /// </summary>
    public bool EnsureUsbLinkDefault()
    {
        bool existed = File.Exists(_path);
        var d = Read();
        if (d.UsbLinkEnabled is { } v) return v;
        d.UsbLinkEnabled = existed;
        Write(d);
        return existed;
    }

    /// <summary>연결된 동안 폰 화면을 켜 둘지. 기본값 true.</summary>
    public bool KeepScreenOn
    {
        get => Read().KeepScreenOn ?? true;
        set { var d = Read(); d.KeepScreenOn = value; Write(d); }
    }

    /// <summary>폰 경계를 넘을 때 경계선에 방향 화살표를 잠깐 보여 줄지. 기본값 true.</summary>
    public bool EdgeCrossingEffect
    {
        get => Read().EdgeCrossingEffect ?? true;
        set { var d = Read(); d.EdgeCrossingEffect = value; Write(d); }
    }

    /// <summary>"PhoneEdge 가 Twinput 으로 바뀌었다" 안내를 이미 보여 줬는지 (한 번만 보여 준다).</summary>
    public bool LegacyNoticeShown
    {
        get => Read().LegacyNoticeShown ?? false;
        set { var d = Read(); if (d.LegacyNoticeShown == value) return; d.LegacyNoticeShown = value; Write(d); }
    }

    /// <summary>
    /// 마지막으로 연결했을 때 폰에 도우미 앱이 있었는지. 폰이 빠지면 엔진은 상태를 Unknown 으로 돌리므로,
    /// 다음에 꽂을 때 "USB 디버깅 꺼짐"이 잠깐 보이는 것이 도우미 앱이 켜는 중이어서인지 판단하는 데 쓴다.
    /// </summary>
    public bool CompanionPresent
    {
        get => Read().CompanionPresent ?? false;
        set { var d = Read(); if (d.CompanionPresent == value) return; d.CompanionPresent = value; Write(d); }
    }

    private readonly string _path;
    public SettingsStore(string path) => _path = path;

    public string? SkippedVersion
    {
        get => Read().SkippedVersion;
        set { var d = Read(); d.SkippedVersion = value; Write(d); }
    }

    /// <summary>종료할 때 폰의 USB 디버깅을 끌지. 기본값 true.</summary>
    public bool DisableUsbDebuggingOnExit
    {
        get => Read().DisableUsbDebuggingOnExit ?? true;
        set { var d = Read(); d.DisableUsbDebuggingOnExit = value; Write(d); }
    }

    public string Language
    {
        get => Core.Language.Normalize(Read().Language);
        set { var d = Read(); d.Language = Core.Language.Normalize(value); Write(d); }
    }

    private Data Read()
    {
        try
        {
            return File.Exists(_path) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(_path, Encoding.UTF8)) ?? new() : new();
        }
        catch { return new(); }   // 깨진 설정 파일은 없는 것으로 본다
    }

    private void Write(Data d)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(d, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        }
        catch { /* 저장 실패는 치명적이지 않다 */ }
    }
}
