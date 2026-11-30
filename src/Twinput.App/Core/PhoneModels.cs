using System.Globalization;

namespace Twinput.App.Core;

/// <summary>폰 기종 한 가지의 화면 크기 (세로로 든 상태의 픽셀).</summary>
/// <param name="QualifierKey">같은 기종의 화면 구분(펼침·접힘 등) 리소스 키. 없으면 null.</param>
public sealed record PhoneModel(string Id, string Name, string? QualifierKey, int Width, int Height)
{
    /// <summary>"Galaxy Z Fold7, unfolded (1968×2184)" 같은 메뉴 문구.</summary>
    public string Label(CultureInfo? culture = null)
        => Name + (QualifierKey == null ? "" : ", " + L.T(QualifierKey, culture)) + $" ({Width}×{Height})";
}

/// <summary>
/// 폰 기종 표. 동글은 폰의 화면 크기를 알 수 없어서 사용자가 고른 기종의 크기로 커서 위치를 추정한다.
/// 값은 삼성 공식 사양의 화면 해상도이고 가로(너비) × 세로(높이)는 폰을 세로로 든 기준이다.
/// 폴드·플립처럼 화면이 둘인 기종은 지금은 하나를 골라야 한다 (자동 반영은 도우미 앱이 알려 주는 값으로 나중에).
/// Galaxy S+/Ultra 는 패널이 QHD+ 이지만 설정에서 FHD+ 로 쓰는 경우가 많아 두 가지를 모두 둔다 (직접 입력도 가능).
/// </summary>
public static class PhoneModels
{
    /// <summary>직접 입력한 크기를 가리키는 ID.</summary>
    public const string CustomId = "custom";

    /// <summary>직접 입력한 너비·높이로 받아들이는 범위 (픽셀).</summary>
    public const int MinSize = 300, MaxSize = 5000;

    public static readonly IReadOnlyList<PhoneModel> All = new PhoneModel[]
    {
        new("z-fold7-unfolded", "Galaxy Z Fold7", "Model_Unfolded", 1968, 2184),   // 메인 8.0" 2184×1968
        new("z-fold7-folded", "Galaxy Z Fold7", "Model_Folded", 1080, 2520),       // 커버 6.5" 2520×1080
        new("z-flip7-main", "Galaxy Z Flip7", "Model_Main", 1080, 2520),           // 메인 6.9" 2520×1080
        new("z-flip7-cover", "Galaxy Z Flip7", "Model_Cover", 948, 1048),          // 커버 4.1" 1048×948
        new("z-flip7fe-main", "Galaxy Z Flip7 FE", "Model_Main", 1080, 2640),      // 메인 6.7" 2640×1080
        new("s25", "Galaxy S25", null, 1080, 2340),                                // 6.2" FHD+ 2340×1080
        new("s25plus-ultra-qhd", "Galaxy S25+ / S25 Ultra", "Model_Qhd", 1440, 3120),   // 6.7"/6.9" QHD+ 3120×1440
        new("s25plus-ultra-fhd", "Galaxy S25+ / S25 Ultra", "Model_Fhd", 1080, 2340),   // 설정에서 FHD+ 로 쓸 때
    };

    public static PhoneModel? Find(string? id) => All.FirstOrDefault(m => m.Id == id);

    public static bool IsValidSize(int width, int height)
        => width is >= MinSize and <= MaxSize && height is >= MinSize and <= MaxSize;
}
