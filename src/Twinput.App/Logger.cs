using System.Collections.Concurrent;
using Twinput.App.Core;

namespace Twinput.App;

/// <summary>앱 데이터 폴더. 설정·로그·알림 아이콘을 둔다 (Velopack 설치 폴더와 같다).</summary>
internal static class AppPaths
{
    public static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Twinput");
}

/// <summary>
/// 훅 스레드를 막지 않는 비동기 로그. 파일과 콘솔에 쓴다 (호출하는 쪽은 큐에 넣기만 한다).
/// 파일 쓰기는 <see cref="LogFileWriter"/> 가 맡는다: 원래 파일(twinput.log)을 열 수 없으면(다른 프로세스가 읽기 전용 공유로 잡고 있는 경우 등)
/// 같은 폴더의 twinput-&lt;pid&gt;.log, 그것도 안 되면 TEMP 의 같은 이름에 쓰고 그 사실을 대체 파일 첫 줄에 남기며,
/// 잠금이 풀리면 원래 파일로 돌아간다. 어느 파일도 못 열어도 줄은 메모리에 모아 두었다가 기록한다 (조용히 사라지지 않는다).
/// </summary>
internal static class Logger
{
    private static readonly BlockingCollection<string> Queue = new(8192);
    private static readonly string PrimaryPath = Path.Combine(AppPaths.DataDir, "twinput.log");
    private static volatile string _filePath = PrimaryPath;

    /// <summary>지금 실제로 쓰고 있는 로그 파일 (원래 파일을 열 수 없으면 대체 파일).</summary>
    public static string FilePath => _filePath;

    static Logger()
    {
        var t = new Thread(Pump) { IsBackground = true, Name = "Twinput.Log" };
        t.Start();
    }

    public static void Info(string message) => Queue.TryAdd($"{DateTime.Now:HH:mm:ss.fff} {message}");

    public static void Flush()
    {
        for (int i = 0; i < 50 && Queue.Count > 0; i++) Thread.Sleep(20);
    }

    private static void Pump()
    {
        try
        {
            int pid = Environment.ProcessId;
            using var writer = new LogFileWriter(PrimaryPath,
                new[]
                {
                    Path.Combine(AppPaths.DataDir, $"twinput-{pid}.log"),
                    Path.Combine(Path.GetTempPath(), "Twinput", $"twinput-{pid}.log"),
                },
                mirror: line => { try { Console.WriteLine(line); } catch { } });
            while (!Queue.IsCompleted)
            {
                if (Queue.TryTake(out var line, 1000)) writer.Write(line);
                else writer.Tick();   // 한가할 때: 대체 파일에 쓰는 중이면 원래 파일을 다시 열어 본다
                _filePath = writer.CurrentPath ?? PrimaryPath;
            }
        }
        catch { /* 로그 실패가 앱을 죽이면 안 된다 */ }
    }
}
