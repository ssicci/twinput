using System.Text.RegularExpressions;
using System.Windows.Forms;
using Twinput.App.Core;
using Twinput.Contracts;
using Xunit;

namespace Twinput.App.Tests;

/// <summary>"폰 도우미 앱 받기…": 다운로드 주소와 QR 코드, 창(모달리스 닫기·복사), 메뉴(USB 와 무관하게 보임), 릴리스 자산 이름.</summary>
[Collection("UiLanguage")]
public class CompanionDownloadTests
{
    // ---- 주소 ----

    [Fact]
    public void UrlPointsAtTheLatestReleaseAssetAndIsDefinedInOnePlace()
    {
        Assert.Equal("https://github.com/ssicci/twinput/releases/latest/download/Twinput-Companion.apk", CompanionDownload.Url);
        Assert.EndsWith("/" + CompanionDownload.AssetName, CompanionDownload.Url);
        Assert.StartsWith(UpdateService.RepoUrl + "/", CompanionDownload.Url);   // 저장소 주소와 같은 곳
    }

    // ---- QR 코드 ----

    private static bool[,] Qr(string text = CompanionDownload.Url) => QrCodeMatrix.Create(text);

    [Fact]
    public void MatrixIsSquareHasDarkModulesAndIsDeterministic()
    {
        var a = Qr();
        var b = Qr();
        Assert.Equal(a.GetLength(0), a.GetLength(1));
        Assert.InRange(a.GetLength(0), 25, 100);                 // 이 길이의 주소는 버전 5~6 정도 + 여백
        int dark = 0, n = a.GetLength(0);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                Assert.Equal(a[y, x], b[y, x]);
                if (a[y, x]) dark++;
            }
        Assert.InRange(dark, n * n / 5, n * n * 3 / 5);          // 어두운 칸이 적당히 섞여 있다 (빈 그림이 아니다)
    }

    [Fact]
    public void ThreeFinderPatternsAreInTheCornersInsideAQuietZone()
    {
        var m = Qr();
        int n = m.GetLength(0);
        // 조용한 영역: 첫 어두운 칸이 나오기 전의 여백 (표준은 4칸)
        int q = Enumerable.Range(0, n).First(i => m[i, i]);
        Assert.True(q >= 4, "quiet zone " + q);
        int size = n - 2 * q;
        foreach (var (top, left) in new[] { (q, q), (q, q + size - 7), (q + size - 7, q) })
            AssertFinder(m, top, left);
        // 여백은 모두 밝다
        for (int i = 0; i < q; i++)
            for (int j = 0; j < n; j++)
                Assert.False(m[i, j] || m[j, i] || m[n - 1 - i, j] || m[j, n - 1 - i]);
    }

    /// <summary>7×7 위치 검출 무늬: 바깥 테두리 어둡고, 그 안쪽 한 겹은 밝고, 가운데 3×3 은 어둡다.</summary>
    private static void AssertFinder(bool[,] m, int top, int left)
    {
        for (int y = 0; y < 7; y++)
            for (int x = 0; x < 7; x++)
            {
                bool border = y is 0 or 6 || x is 0 or 6;
                bool ring = !border && (y is 1 or 5 || x is 1 or 5);
                bool expectDark = !ring;
                Assert.True(m[top + y, left + x] == expectDark, $"finder at ({top},{left}) module ({y},{x})");
            }
    }

    [Fact]
    public void DifferentTextsGiveDifferentCodes()
    {
        var a = Qr("https://example.com/a");
        var b = Qr("https://example.com/b");
        Assert.True(a.GetLength(0) != b.GetLength(0) || Enumerable.Range(0, a.Length).Any(i => a[i / a.GetLength(1), i % a.GetLength(1)] != b[i / b.GetLength(1), i % b.GetLength(1)]));
    }

    // ---- 창 ----

    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() => { try { body(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(error);
    }

    // ---- 릴리스 ----

    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Directory.Build.props"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    [Fact]
    public void ReleaseWorkflowUploadsTheSignedApkAsTheNamedAssetAndKeepsTheBundledOne()
    {
        string yml = File.ReadAllText(Path.Combine(Root(), ".github", "workflows", "release.yml"));
        Assert.Contains(CompanionDownload.AssetName, yml);                          // 앱의 주소와 같은 자산 이름
        Assert.Contains("gh release upload", yml);
        Assert.Matches(new Regex(@"Copy-Item\s+publish/tools/companion\.apk\s+" + Regex.Escape(CompanionDownload.AssetName)), yml);   // 서명된 APK 를 복사해 올린다
        Assert.Contains("publish/tools/companion.apk", yml);                        // 설치 폴더 쪽 companion.apk 는 그대로
        int upload = yml.IndexOf("vpk upload github", StringComparison.Ordinal);
        Assert.True(upload >= 0 && yml.IndexOf("gh release upload", StringComparison.Ordinal) > upload, "릴리스가 만들어진 뒤에 올려야 한다");
    }

    [Fact]
    public void ThirdPartyNoticesListQrCoder()
    {
        string notices = File.ReadAllText(Path.Combine(Root(), "THIRD-PARTY-NOTICES.md"));
        Assert.Contains("QRCoder", notices);
        Assert.Contains("MIT", notices);
    }
}
