using QRCoder;

namespace Twinput.App.Core;

/// <summary>
/// 폰 도우미 앱(Twinput Companion) 내려받기. 동글만 쓰는 사용자는 USB 디버깅(adb)으로 설치할 수 없으므로,
/// 릴리스 자산의 서명된 APK 주소를 QR 코드로 보여 주어 폰으로 직접 받게 한다.
/// 나중에 Play 스토어로 옮기면 <see cref="Url"/> 한 곳만 바꾸면 된다.
/// </summary>
public static class CompanionDownload
{
    /// <summary>릴리스 자산 이름. release.yml 이 같은 이름으로 올린다.</summary>
    public const string AssetName = "Twinput-Companion.apk";

    /// <summary>폰이 받을 주소: 항상 최신 릴리스의 APK (GitHub 가 최신 릴리스로 넘겨 준다). QR 코드·표시·복사에 모두 이 값을 쓴다.</summary>
    public const string Url = "https://github.com/ssicci/twinput/releases/latest/download/" + AssetName;
}

/// <summary>QR 코드 모듈 행렬 (true = 어두운 칸). 조용한 영역(여백)이 이미 포함되어 있다.</summary>
public static class QrCodeMatrix
{
    public static bool[,] Create(string text)
    {
        using var generator = new QRCodeGenerator();
        // 오류 정정 M(약 15%): 화면에서 폰 카메라로 읽기에 충분하고, 주소가 길어도 크기가 작다.
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var rows = data.ModuleMatrix;
        int n = rows.Count;
        var result = new bool[n, n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                result[y, x] = rows[y][x];
        return result;
    }
}
