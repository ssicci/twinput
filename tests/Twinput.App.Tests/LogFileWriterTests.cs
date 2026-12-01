using Twinput.App.Core;
using Xunit;

namespace Twinput.App.Tests;

/// <summary>
/// 로그가 조용히 사라지던 문제(v0.11.0): 다른 프로세스(로그 감시 tail)가 twinput.log 를 잡고 있는 동안 앱이 로그를 하나도 남기지 않았다.
/// 임시 폴더의 파일을 다른 핸들로 잡은 채 쓰는 방식으로 재현한다.
/// </summary>
public sealed class LogFileWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "twinput-test-" + Guid.NewGuid().ToString("N"));
    private string Primary => Path.Combine(_dir, "twinput.log");
    private string Fallback => Path.Combine(_dir, "twinput-4242.log");
    private DateTime _now = new(2026, 12, 2, 10, 0, 0);

    public LogFileWriterTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static readonly LogFileWriter.Options Fast = new(PrimaryAttempts: 2, PrimaryDelay: TimeSpan.FromMilliseconds(1), RetryPrimaryEvery: TimeSpan.FromSeconds(5), MaxPendingLines: 50);

    private LogFileWriter Make(IReadOnlyList<string>? fallbacks = null, LogFileWriter.Options? opt = null, LogFileWriter.OpenFile? open = null)
        => new(Primary, fallbacks ?? new[] { Fallback }, opt ?? Fast, () => _now, null, open);

    /// <summary>File.OpenRead 처럼 읽기 공유만 허용하는 핸들: 우리가 쓰기로 열 수 없다.</summary>
    private FileStream HoldLikeOpenRead()
    {
        File.WriteAllText(Primary, "old" + Environment.NewLine);
        return new FileStream(Primary, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    /// <summary>쓰는 중인 파일을 tail 처럼(읽기 접근, 읽기·쓰기·삭제 공유) 읽는다.</summary>
    private static string[] Lines(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs);
        return r.ReadToEnd().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }

    // ---- FileShare ----

    [Fact]
    public void RetryingFileOpensWhileATailLikeReaderIsWatching()
    {
        File.WriteAllText(Primary, "old" + Environment.NewLine);
        // tail -f / Get-Content -Wait 처럼 읽기 접근이고 읽기·쓰기·삭제 공유를 허용하는 감시자
        using var tail = new FileStream(Primary, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var errors = new List<string>();
        using var fs = RetryingFile.Open(Primary, FileMode.Create, 1, TimeSpan.Zero, errors);
        Assert.NotNull(fs);
        Assert.Empty(errors);
    }

    [Fact]
    public void ReadOnlyShareHandleCannotBeOpenedForWritingWhateverOurShareIs()
    {
        // 원인: 파일 공유는 양쪽이 모두 허용해야 열린다. 다른 쪽이 FileShare.Read 로 잡으면 우리 FileShare 와 상관없이 열 수 없다.
        using var held = HoldLikeOpenRead();
        var errors = new List<string>();
        using var fs = RetryingFile.Open(Primary, FileMode.Create, 2, TimeSpan.Zero, errors, _ => { });
        Assert.Null(fs);
        Assert.Contains("IOException", errors[0]);
    }

    // ---- 원래 파일이 잠겨 있을 때 ----

    [Fact]
    public void WritesToTheFallbackWithAnExplanationFirstWhenThePrimaryIsHeld()
    {
        using var held = HoldLikeOpenRead();
        using var w = Make();
        w.Write("line 1");
        w.Write("line 2");
        Assert.False(w.OnPrimary);
        Assert.Equal(Fallback, w.CurrentPath);
        var lines = Lines(Fallback);
        Assert.Contains(Primary, lines[0]);          // 첫 줄: 왜 여기에 쓰는지 (원래 파일 경로)
        Assert.Contains("IOException", lines[0]);    //        와 열지 못한 이유
        Assert.Equal(new[] { "line 1", "line 2" }, lines.Skip(1).ToArray());   // 줄은 하나도 잃지 않는다
        Assert.Equal("old", Lines(Primary)[0]);      // 원래 파일은 건드리지 않았다
    }

    [Fact]
    public void WritesToThePrimaryWhileATailLikeReaderWatchesAndTheReaderSeesTheLines()
    {
        File.WriteAllText(Primary, "old" + Environment.NewLine);
        using var tail = new FileStream(Primary, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var w = Make();
        w.Write("hello");
        Assert.True(w.OnPrimary);
        Assert.False(File.Exists(Fallback));
        tail.Position = 0;
        using var r = new StreamReader(tail, leaveOpen: true);
        Assert.Contains("hello", r.ReadToEnd());
    }

    [Fact]
    public void ReturnsToThePrimaryWhenTheLockIsReleasedAndNoLineIsLost()
    {
        var held = HoldLikeOpenRead();
        using var w = Make();
        w.Write("a");
        w.Write("b");
        Assert.False(w.OnPrimary);

        held.Dispose();                                   // 감시 프로그램이 파일을 놓는다
        w.Tick();                                         // 아직 다시 시도할 때가 아니다
        Assert.False(w.OnPrimary);
        _now += TimeSpan.FromSeconds(6);
        w.Tick();                                         // 5초 뒤 원래 파일을 다시 열어 본다
        Assert.True(w.OnPrimary);
        w.Write("c");

        var primary = Lines(Primary);
        Assert.Contains(primary, l => l.Contains(Fallback) && l.Contains("이어서"));   // 어디서 이어지는지
        Assert.Contains("c", primary);
        var fallback = Lines(Fallback);
        Assert.Contains(fallback, l => l.Contains("돌아갑니다"));
        var all = primary.Concat(fallback).ToList();
        Assert.All(new[] { "a", "b", "c" }, x => Assert.Contains(x, all));   // 두 파일을 합치면 모든 줄이 있다
    }

    [Fact]
    public void StaysOnTheFallbackWhileTheLockContinues()
    {
        using var held = HoldLikeOpenRead();
        using var w = Make();
        w.Write("a");
        for (int i = 0; i < 3; i++) { _now += TimeSpan.FromSeconds(6); w.Tick(); }
        w.Write("b");
        Assert.False(w.OnPrimary);
        Assert.Equal(Fallback, w.CurrentPath);
        Assert.Contains("b", Lines(Fallback));
    }

    // ---- 어느 파일도 못 열 때 ----

    [Fact]
    public void KeepsLinesInMemoryWhenNoFileCanBeOpenedAndWritesThemInOrderLater()
    {
        var held = HoldLikeOpenRead();
        string blocker = Path.Combine(_dir, "not-a-folder");
        File.WriteAllText(blocker, "x");
        string badFallback = Path.Combine(blocker, "twinput-4242.log");   // 폴더 자리에 파일이 있어 만들 수 없다
        using var w = Make(new[] { badFallback });
        w.Write("one");
        w.Write("two");
        w.Write("three");
        Assert.Null(w.CurrentPath);
        Assert.Equal(3, w.PendingLines);                   // 조용히 버리지 않는다

        held.Dispose();
        _now += TimeSpan.FromSeconds(6);
        w.Tick();                                          // 다시 열어 쌓인 줄을 순서대로 기록
        Assert.True(w.OnPrimary);
        Assert.Equal(0, w.PendingLines);
        var lines = Lines(Primary);
        Assert.Equal(new[] { "one", "two", "three" }, lines.Where(l => l is "one" or "two" or "three").ToArray());
    }

    [Fact]
    public void TheMemoryBufferIsBoundedAndSaysHowManyLinesWereDropped()
    {
        var held = HoldLikeOpenRead();
        string blocker = Path.Combine(_dir, "not-a-folder");
        File.WriteAllText(blocker, "x");
        using var w = Make(new[] { Path.Combine(blocker, "x.log") }, new LogFileWriter.Options(2, TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(5), MaxPendingLines: 5));
        for (int i = 1; i <= 8; i++) w.Write("L" + i);
        Assert.Equal(5, w.PendingLines);
        held.Dispose();
        _now += TimeSpan.FromSeconds(6);
        w.Tick();
        var lines = Lines(Primary);
        Assert.Contains(lines, l => l.Contains("3줄을 버렸습니다"));
        Assert.Equal(new[] { "L4", "L5", "L6", "L7", "L8" }, lines.Where(l => l.StartsWith('L')).ToArray());
    }

    [Fact]
    public void DoesNotRetryOpeningOnEveryLineWhileNothingCanBeOpened()
    {
        using var held = HoldLikeOpenRead();
        string blocker = Path.Combine(_dir, "not-a-folder");
        File.WriteAllText(blocker, "x");
        int opens = 0;
        LogFileWriter.OpenFile counting = (path, mode, attempts, delay, errors) => { opens++; return RetryingFile.Open(path, mode, attempts, TimeSpan.Zero, errors, _ => { }); };
        using var w = Make(new[] { Path.Combine(blocker, "x.log") }, new LogFileWriter.Options(2, TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(5), MaxPendingLines: 500), counting);
        for (int i = 0; i < 100; i++) w.Write("x" + i);
        Assert.InRange(opens, 1, 3);                       // 줄마다 열기를 다시 시도하면 로그 스레드가 계속 막힌다
        Assert.Equal(100, w.PendingLines);
    }

    [Fact]
    public void OpeningDoesNotWaitForSeconds()
    {
        using var held = HoldLikeOpenRead();
        // 기본 옵션: 시도 3번 × 200ms 정도에서 바로 대체 파일로 (예전에는 10초 동안 붙잡고 있었다)
        using var w = new LogFileWriter(Primary, new[] { Fallback });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        w.Write("x");
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), sw.Elapsed.ToString());
        Assert.Equal(Fallback, w.CurrentPath);
    }

    // ---- 쓰는 도중 실패 ----

    /// <summary>지정한 횟수까지만 쓰고 그 뒤로는 IOException 을 던지는 스트림.</summary>
    private sealed class FlakyStream : MemoryStream
    {
        public int WritesLeft;
        public override void Write(byte[] buffer, int offset, int count) { if (WritesLeft-- <= 0) throw new IOException("disk"); base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { if (WritesLeft-- <= 0) throw new IOException("disk"); base.Write(buffer); }
        protected override void Dispose(bool disposing) { /* 내용을 읽을 수 있게 열어 둔다 */ }
    }

    [Fact]
    public void AWriteFailureInTheMiddleDoesNotLoseTheLine()
    {
        var flaky = new FlakyStream { WritesLeft = 2 };
        int opens = 0;
        LogFileWriter.OpenFile open = (path, mode, attempts, delay, errors) =>
        {
            opens++;
            return opens == 1 ? flaky : RetryingFile.Open(path, mode, 1, TimeSpan.Zero, errors, _ => { });
        };
        using var w = Make(open: open);
        w.Write("a");
        w.Write("b");
        w.Write("c");                                      // 여기서 쓰기가 실패한다
        w.Write("d");
        string flakyText = System.Text.Encoding.UTF8.GetString(flaky.ToArray());
        var reopened = File.Exists(Primary) ? Lines(Primary) : Array.Empty<string>();
        var all = flakyText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).Concat(reopened).ToList();
        Assert.All(new[] { "a", "b", "c", "d" }, x => Assert.Contains(x, all));
        Assert.True(opens >= 2);                           // 다시 열었다
    }
}
