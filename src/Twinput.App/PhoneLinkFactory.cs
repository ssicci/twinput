using Twinput.Contracts;

namespace Twinput.App;

/// <summary>IPhoneLink 를 만드는 유일한 조립 지점. 실제 구현(AdbPhoneLink)은 여기에 연결한다.</summary>
internal static class PhoneLinkFactory
{
    public static IPhoneLink Create(string[] args, Action<string> log)
    {
        if (args.Contains("--fake")) return new FakePhoneLink(log);

        var tools = Path.Combine(AppContext.BaseDirectory, "tools");
        var adb = new Twinput.Phone.AdbPhoneLink(
            Path.Combine(tools, "adb.exe"),
            Path.Combine(tools, "scrcpy-server"),
            new Twinput.Phone.AdbPhoneLinkOptions
            {
                Log = log,
                CompanionApkPath = Path.Combine(tools, "companion.apk"),   // 폰 도우미 앱. 없으면 엔진이 설치 가능 상태로 보지 않는다
            });
        if (args.Contains("--no-dongle")) return adb;

        // 동글(USB 직렬, 블루투스 키보드·마우스)이 꽂혀 있으면 동글, 없으면 USB/adb. 화면 크기는 USB 로 알아낸 값을 기억해 쓴다.
        var store = new Twinput.Phone.Dongle.PhoneScreenStore();
        var saved = store.Load();
        var dongle = new Twinput.Phone.Dongle.DonglePhoneLink(
            new Twinput.Phone.Dongle.SerialDongleTransport(),
            new Twinput.Phone.Dongle.DongleLinkOptions
            {
                Log = log,
                ScreenSize = saved is null ? null : (saved.Width, saved.Height),
                CursorGain = saved?.Gain ?? 2.68,
            });
        return new Twinput.Phone.Dongle.AutoPhoneLink(dongle, adb, () => (adb.ScreenSize, adb.MeasuredGain), store, log);
    }
}
