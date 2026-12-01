using System.Text;

namespace Twinput.App.Core;

/// <summary>
/// 로그 파일 쓰기 (로그 스레드 하나에서만 부른다). 어떤 일이 있어도 로그 줄을 조용히 잃지 않는다:
/// <list type="bullet">
/// <item>원래 파일(<c>primary</c>)을 열 수 없으면(다른 프로세스가 읽기 전용 공유로 잡고 있는 경우 등) 대체 파일에 쓰고,
/// 그 사실과 이유를 대체 파일 첫 줄에 남긴다.</item>
/// <item>대체 파일도 열 수 없으면 줄을 메모리에 모아 두었다가 파일이 열리는 대로 순서대로 기록한다 (상한을 넘으면 가장 오래된 줄을 버리고 그 수를 기록한다).</item>
/// <item>대체 파일에 쓰는 동안 <see cref="Tick"/> 이 일정 시간마다 원래 파일을 다시 열어 보고, 열리면 이어서 거기에 쓴다
/// (양쪽에 서로 어디서 이어지는지 한 줄씩 남긴다).</item>
/// <item>쓰는 도중 실패해도(디스크·핸들 문제) 그 줄은 버리지 않고 다시 연다.</item>
/// </list>
/// 열기는 오래 기다리지 않는다 (시도 몇 번 뒤 바로 대체 파일로). 호출하는 쪽(UI·훅 스레드)은 큐에 넣기만 하므로 막히지 않는다.
/// </summary>
public sealed class LogFileWriter : IDisposable
{
    public sealed record Options(
        int PrimaryAttempts = 3,
        TimeSpan PrimaryDelay = default,
        TimeSpan RetryPrimaryEvery = default,
        int MaxPendingLines = 2000)
    {
        public TimeSpan PrimaryDelayOrDefault => PrimaryDelay == default ? TimeSpan.FromMilliseconds(200) : PrimaryDelay;
        public TimeSpan RetryPrimaryEveryOrDefault => RetryPrimaryEvery == default ? TimeSpan.FromSeconds(5) : RetryPrimaryEvery;
    }

    /// <summary>파일 열기: 경로, 모드 → 스트림 (실패하면 null, 이유는 errors 에). 테스트에서 바꿀 수 있다.</summary>
    public delegate Stream? OpenFile(string path, FileMode mode, int attempts, TimeSpan delay, List<string> errors);

    private static Stream? DefaultOpen(string path, FileMode mode, int attempts, TimeSpan delay, List<string> errors)
        => RetryingFile.Open(path, mode, attempts, delay, errors);

    private readonly string _primary;
    private readonly IReadOnlyList<string> _fallbacks;
    private readonly Options _opt;
    private readonly Func<DateTime> _clock;
    private readonly Action<string>? _mirror;
    private readonly OpenFile _open;
    private readonly Queue<string> _pending = new();
    private StreamWriter? _writer;
    private string? _path;
    private bool _onPrimary;
    private bool _everOpenedPrimary;
    private int _dropped;
    private DateTime _lastAttempt = DateTime.MinValue;

    /// <summary>지금 쓰고 있는 파일 (아직 열지 못했으면 null).</summary>
    public string? CurrentPath => _path;
    /// <summary>원래 파일에 쓰고 있는지 (false 면 대체 파일이거나 아직 못 열었다).</summary>
    public bool OnPrimary => _onPrimary;
    /// <summary>파일을 열지 못해 메모리에 쌓아 둔 줄 수.</summary>
    public int PendingLines => _pending.Count;

    public LogFileWriter(string primaryPath, IReadOnlyList<string> fallbackPaths, Options? options = null,
        Func<DateTime>? clock = null, Action<string>? mirror = null, OpenFile? open = null)
    {
        _primary = primaryPath;
        _fallbacks = fallbackPaths;
        _opt = options ?? new Options();
        _clock = clock ?? (() => DateTime.Now);
        _mirror = mirror;
        _open = open ?? DefaultOpen;
    }

    private string Stamp() => $"{_clock():HH:mm:ss.fff}";

    /// <summary>한 줄 기록. 파일이 열려 있지 않으면 먼저 연다 (원래 파일 → 대체 파일 순). 어떤 경우에도 줄을 버리지 않는다.</summary>
    public void Write(string line)
    {
        try { _mirror?.Invoke(line); } catch { }
        // 아무 파일도 못 연 상태에서 줄마다 열기를 다시 시도하면 로그 스레드가 계속 막히므로, 일정 시간마다만 다시 시도한다.
        if (_writer == null && (!_everAttempted || _clock() - _lastAttempt >= _opt.RetryPrimaryEveryOrDefault)) EnsureOpen();
        if (_writer == null) { Buffer(line); return; }
        FlushPending();
        if (!TryWrite(line))
        {
            // 쓰는 도중 실패: 닫고, 이 줄은 다시 열린 뒤에 기록한다.
            CloseWriter();
            Buffer(line);
            EnsureOpen();
            if (_writer != null) FlushPending();
        }
    }

    private bool _everAttempted;

    /// <summary>
    /// 한가할 때(줄이 오지 않는 동안) 주기적으로 부른다: 대체 파일에 쓰는 중이면 원래 파일을 다시 열어 보고,
    /// 아무 파일도 못 열었으면 다시 열어 쌓아 둔 줄을 기록한다.
    /// </summary>
    public void Tick()
    {
        if (_writer == null)
        {
            if (_clock() - _lastAttempt >= _opt.RetryPrimaryEveryOrDefault) { EnsureOpen(); if (_writer != null) FlushPending(); }
            return;
        }
        if (_onPrimary || _clock() - _lastAttempt < _opt.RetryPrimaryEveryOrDefault) return;
        _lastAttempt = _clock();
        var errors = new List<string>();
        var stream = _open(_primary, FileMode.Append, 1, TimeSpan.Zero, errors);
        if (stream == null) return;   // 아직 잠겨 있다: 대체 파일을 계속 쓴다
        string from = _path ?? "?";
        TryWrite($"{Stamp()} 원래 로그 파일로 돌아갑니다: {_primary}");
        CloseWriter();
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        _path = _primary;
        _onPrimary = true;
        _everOpenedPrimary = true;
        TryWrite($"{Stamp()} {from} 에서 이어서 기록합니다.");
    }

    private void EnsureOpen()
    {
        if (_writer != null) return;
        _everAttempted = true;
        _lastAttempt = _clock();
        var errors = new List<string>();
        // 처음에는 새로 만들고(이전 실행의 내용은 지운다), 한 번 열었던 파일이면 이어서 쓴다.
        var mode = _everOpenedPrimary ? FileMode.Append : FileMode.Create;
        var stream = _open(_primary, mode, _opt.PrimaryAttempts, _opt.PrimaryDelayOrDefault, errors);
        if (stream != null)
        {
            _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            _path = _primary;
            _onPrimary = true;
            _everOpenedPrimary = true;
            return;
        }
        foreach (var fb in _fallbacks)
        {
            var fbErrors = new List<string>();
            var s = _open(fb, FileMode.Append, 2, TimeSpan.FromMilliseconds(50), fbErrors);
            if (s == null) { errors.AddRange(fbErrors); continue; }
            _writer = new StreamWriter(s, new UTF8Encoding(false)) { AutoFlush = true };
            _path = fb;
            _onPrimary = false;
            // 대체 파일 첫 줄: 왜 여기에 쓰는지 (원래 파일 경로와 열지 못한 이유)
            TryWrite($"{Stamp()} 로그 파일 {_primary} 을(를) 열 수 없어 이 파일에 기록합니다. 이유: {string.Join(" | ", errors.Take(3))}");
            return;
        }
        _path = null;   // 아무 파일도 못 열었다: 줄은 메모리에 모았다가 나중에 기록한다
    }

    private bool TryWrite(string line)
    {
        try { _writer!.WriteLine(line); return true; }
        catch { return false; }
    }

    private void Buffer(string line)
    {
        _pending.Enqueue(line);
        while (_pending.Count > _opt.MaxPendingLines) { _pending.Dequeue(); _dropped++; }
    }

    private void FlushPending()
    {
        if (_dropped > 0 && _writer != null)
        {
            TryWrite($"{Stamp()} 로그 파일을 열지 못한 동안 가장 오래된 {_dropped}줄을 버렸습니다 (메모리 상한).");
            _dropped = 0;
        }
        while (_pending.Count > 0 && _writer != null)
        {
            string l = _pending.Peek();
            if (!TryWrite(l)) { CloseWriter(); return; }
            _pending.Dequeue();
        }
    }

    private void CloseWriter()
    {
        try { _writer?.Dispose(); } catch { }
        _writer = null;
        _onPrimary = false;
    }

    public void Dispose()
    {
        if (_writer != null && _pending.Count > 0) FlushPending();
        CloseWriter();
    }
}
