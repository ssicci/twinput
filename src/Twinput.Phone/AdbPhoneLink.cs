using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Twinput.Contracts;
using Twinput.Phone.Adb;
using Twinput.Phone.Companion;
using Twinput.Phone.Diagnostics;
using Twinput.Phone.Tracking;

namespace Twinput.Phone;

/// <summary>
/// USB/ADB 전송 통로. scrcpy 서버를 영상·음성 없이 제어 소켓만으로 띄우고,
/// UHID 가상 마우스·키보드로 입력을 넣는다.
///
/// 스레드 구조:
/// - Send*/Enter/Leave: 명령을 무할당 구조체로 채널에 넣고 즉시 반환.
/// - 작업 스레드 1개: 채널을 비우며 커서 추적·소켓 쓰기 (PhoneInputProcessor).
/// - 감시 루프 1개: 폰 찾기 → 서버 실행 → 연결 → 끊김 감지 → 재시도.
/// </summary>
public sealed class AdbPhoneLink : IPhoneLink, ISuspendableLink
{
    private readonly string _serverPath;
    private readonly AdbPhoneLinkOptions _options;
    private readonly AdbRunner _adb;
    private readonly Channel<Cmd> _queue = Channel.CreateUnbounded<Cmd>(new UnboundedChannelOptions { SingleReader = true });
    private readonly PhoneInputProcessor _processor;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _worker;
    private Task? _supervisor;
    private volatile Session? _session;
    private int _state = (int)PhoneLinkState.Disconnected;
    private readonly IUsbDeviceProbe _usb;
    private readonly object _diagLock = new();
    private PhoneLinkDiagnosis _diagnosis = PhoneLinkDiagnosis.Healthy;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private volatile string? _lastSerial;
    private readonly ScreenKeeper _keeper;
    private readonly SemaphoreSlim _keeperWake = new(0, 1);
    private volatile bool _keepScreenOn;
    private Task? _keeperTask;

    public AdbPhoneLink(string adbPath, string scrcpyServerPath, AdbPhoneLinkOptions? options = null, IUsbDeviceProbe? usbProbe = null)
    {
        _usb = usbProbe ?? new WindowsUsbDeviceProbe();
        if (!File.Exists(adbPath)) throw new FileNotFoundException("adb 를 찾을 수 없습니다", adbPath);
        if (!File.Exists(scrcpyServerPath)) throw new FileNotFoundException("scrcpy-server 를 찾을 수 없습니다", scrcpyServerPath);
        _serverPath = scrcpyServerPath;
        _options = options ?? new AdbPhoneLinkOptions();
        var log = _options.Log ?? (m => Debug.WriteLine("[Twinput.Phone] " + m));
        _adb = new AdbRunner(adbPath, log);
        _processor = new PhoneInputProcessor(WriteToSession, RaiseExit, Thread.Sleep);
        _processor.Tracker.Gain = _options.CursorGain;
        _processor.Tracker.ExitThreshold = _options.ExitThreshold;
        _keeper = new ScreenKeeper(new ScreenOnLease(_options.KeepScreenOnStateFile ?? ScreenOnLease.DefaultFile, "tray"),
            ShellOutputAsync, StartStayAwakeAsync, log);
        _worker = Task.Factory.StartNew(WorkerLoop, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
    }

    public PhoneLinkState State => (PhoneLinkState)Volatile.Read(ref _state);

    public event Action<PhoneLinkState>? StateChanged;
    public event Action<double>? ExitRequested;

    /// <summary>현재 추정한 폰 화면 크기 (진단용).</summary>
    public (int Width, int Height) ScreenSize => (_processor.Tracker.Width, _processor.Tracker.Height);

    /// <summary>연결 때 측정한 커서 이득 (폰 px / 입력 카운트). 측정 실패면 null.</summary>
    public double? MeasuredGain { get; private set; }

    /// <summary>폰의 마우스 포인터 가속 설정. true 면 빠른 이동에서 추적이 어긋난다. 모르면 null.</summary>
    public bool? MouseAccelerationEnabled { get; private set; }

    // ---- 진단 ----

    public PhoneLinkDiagnosis Diagnosis { get { lock (_diagLock) return _diagnosis; } }

    /// <summary>Problem 이나 Warnings 가 바뀔 때만 발생 (같은 원인의 반복 판정은 이벤트를 내지 않는다).</summary>
    public event Action<PhoneLinkDiagnosis>? DiagnosisChanged;

    private void SetProblem(PhoneLinkProblem problem, string? detail)
    {
        if (problem != PhoneLinkProblem.None && DateTime.UtcNow.Ticks < Interlocked.Read(ref _quietUntilTicks))
        {
            _adb.Log($"diagnosis held during companion install: {problem} {detail}");
            return;
        }
        UpdateDiagnosisCore(problem, detail);
    }

    /// <summary>Problems are not reported before this time (companion install makes the link flicker).</summary>
    private long _quietUntilTicks;

    private void UpdateDiagnosisCore(PhoneLinkProblem problem, string? detail)
        => UpdateDiagnosis(d => d with { Problem = problem, Detail = problem == PhoneLinkProblem.None ? null : detail });

    private void SetWarning(PhoneLinkWarnings flag, bool on)
        => UpdateDiagnosis(d => d with { Warnings = on ? d.Warnings | flag : d.Warnings & ~flag });

    private void UpdateDiagnosis(Func<PhoneLinkDiagnosis, PhoneLinkDiagnosis> change)
    {
        PhoneLinkDiagnosis next;
        lock (_diagLock)
        {
            next = change(_diagnosis);
            if (next.Problem == _diagnosis.Problem && next.Warnings == _diagnosis.Warnings) return;
            _diagnosis = next;
        }
        _adb.Log($"진단: {next.Problem} / {next.Warnings} {next.Detail}");
        try { DiagnosisChanged?.Invoke(next); } catch (Exception ex) { _adb.Log("DiagnosisChanged 구독자 오류: " + ex.Message); }
    }

    public async Task<bool> TryFixAsync(PhoneLinkFix fix)
    {
        switch (fix)
        {
            case PhoneLinkFix.Retry:
                bool ok = true;
                if (Diagnosis.Problem == PhoneLinkProblem.AdbFailed)
                {
                    _adb.Log("adb 서버 재시작");
                    try { await _adb.RunAsync(["kill-server"], TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception ex) { _adb.Log("kill-server: " + ex.Message); }
                    try
                    {
                        var (code, outp) = await _adb.RunAsync(["start-server"], TimeSpan.FromSeconds(20), CancellationToken.None).ConfigureAwait(false);
                        ok = code == 0;
                        if (!ok) _adb.Log("start-server 실패: " + outp.Trim());
                    }
                    catch (Exception ex) { _adb.Log("start-server: " + ex.Message); ok = false; }
                }
                Wake();
                return ok;

            case PhoneLinkFix.DisablePointerAcceleration:
                string? serial = _session?.Serial ?? _lastSerial;
                if (serial == null) return false;
                try
                {
                    await _adb.RunAsync(["-s", serial, "shell", "settings put system " + AccelerationSettingKey + " 0"], TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
                    for (int i = 0; i < 10; i++) // 적용 확인 (다시 읽기)
                    {
                        var (_, line) = await _adb.RunAsync(["-s", serial, "shell", "dumpsys input | grep -m1 'Mouse pointer acceleration enabled'"], TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
                        if (AdbParsers.ParseMouseAccelerationEnabled(line) == false)
                        {
                            MouseAccelerationEnabled = false;
                            _queue.Writer.TryWrite(new Cmd(CmdKind.SetHomeSettle) { A = 0 });
                            SetWarning(PhoneLinkWarnings.PointerAcceleration, false);
                            return true;
                        }
                        await Task.Delay(200).ConfigureAwait(false);
                    }
                    _adb.Log("포인터 가속 끄기 후에도 켜져 있음");
                }
                catch (Exception ex) { _adb.Log("포인터 가속 끄기 실패: " + ex.Message); }
                return false;

            case PhoneLinkFix.InstallCompanion:
                return await InstallCompanionAsync().ConfigureAwait(false);

            case PhoneLinkFix.DisableUsbDebugging:
                return await DisableUsbDebuggingAsync().ConfigureAwait(false);

            default:
                return false;
        }
    }

    // ---- Companion app ----

    private int _companion = (int)CompanionState.Unknown;
    private readonly SemaphoreSlim _companionGate = new(1, 1);

    public CompanionState Companion => (CompanionState)Volatile.Read(ref _companion);

    /// <summary>Changes Companion and, if it changed, raises DiagnosisChanged once with the current diagnosis.</summary>
    private void SetCompanion(CompanionState state)
    {
        if (Interlocked.Exchange(ref _companion, (int)state) == (int)state) return;
        _adb.Log("companion: " + state);
        var d = Diagnosis;
        try { DiagnosisChanged?.Invoke(d); } catch (Exception ex) { _adb.Log("DiagnosisChanged 구독자 오류: " + ex.Message); }
    }

    /// <summary>The bundled APK's package and versionCode, read from its binary manifest. Null if missing or not the companion.</summary>
    private ApkInfo? ReadBundledApk()
    {
        string? path = _options.CompanionApkPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        var info = ApkManifestReader.TryRead(path);
        if (info?.Package != CompanionLogic.Package)
        {
            _adb.Log($"companion APK unreadable or wrong package: {info?.Package ?? "(none)"}");
            return null;
        }
        return info;
    }

    private async Task RefreshCompanionAsync(string serial, CancellationToken ct)
    {
        try
        {
            var apk = ReadBundledApk();
            if (apk == null) { SetCompanion(CompanionState.Unknown); return; }
            var (_, output) = await _adb.RunAsync(["-s", serial, "shell", CompanionLogic.QueryCommand(CompanionLogic.Package) + "; echo " + QueryEndMarker],
                TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            if (!output.Contains(QueryEndMarker, StringComparison.Ordinal)) { _adb.Log("companion query failed: " + output.Trim()); return; }
            var installed = CompanionLogic.ParseInstalled(output, CompanionLogic.Package);
            _adb.Log($"companion on phone: installed={installed.Installed} versionCode={installed.VersionCode} " +
                     $"writeSecureSettings={installed.CanWriteSecureSettings}; bundled versionCode={apk.Value.VersionCode}");
            if (_session?.Serial != serial) return; // the link dropped meanwhile; checked again on the next Ready
            SetCompanion(CompanionLogic.Decide(apk.Value.VersionCode, installed));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _adb.Log("companion check failed: " + ex.Message);
        }
        catch (OperationCanceledException) { }
    }

    private const string QueryEndMarker = "__TWINPUT_END__";

    /// <summary>
    /// install -r (uninstall + install on a signature mismatch), grant WRITE_SECURE_SETTINGS, battery allow list,
    /// notification permission, then open the app so its foreground service starts. 60 s overall. Problems are held
    /// back meanwhile and for a short grace period, because the app toggling adb makes the link flicker.
    /// </summary>
    private async Task<bool> InstallCompanionAsync()
    {
        var s = _session;
        var apk = ReadBundledApk();
        if (State != PhoneLinkState.Ready || s == null || apk == null) return false;
        if (!await _companionGate.WaitAsync(0).ConfigureAwait(false)) return false; // already running
        string serial = s.Serial, pkg = CompanionLogic.Package, path = _options.CompanionApkPath!;
        var timeout = _options.CompanionInstallTimeout;
        Interlocked.Exchange(ref _quietUntilTicks, (DateTime.UtcNow + timeout + TimeSpan.FromSeconds(15)).Ticks);
        using var cts = new CancellationTokenSource(timeout);
        var sw = Stopwatch.StartNew();
        bool ok = false;
        try
        {
            async Task<(int Code, string Out)> Step(string name, params string[] args)
            {
                var left = timeout - sw.Elapsed;
                if (left <= TimeSpan.Zero) throw new OperationCanceledException();
                var r = await _adb.RunAsync(["-s", serial, .. args], left, cts.Token).ConfigureAwait(false);
                _adb.Log($"companion {name}: exit {r.Code} {r.Output.Trim()} ({sw.ElapsedMilliseconds} ms)");
                return r;
            }

            _adb.Log($"companion install: bundled {apk.Value.VersionName} (versionCode {apk.Value.VersionCode})");
            var (code, outp) = await Step("install -r", "install", "-r", path).ConfigureAwait(false);
            var outcome = CompanionLogic.ParseInstall(code, outp);
            if (outcome == InstallOutcome.SignatureMismatch)
            {
                await Step("uninstall (signature mismatch)", "uninstall", pkg).ConfigureAwait(false);
                (code, outp) = await Step("install", "install", path).ConfigureAwait(false);
                outcome = CompanionLogic.ParseInstall(code, outp);
            }
            if (outcome != InstallOutcome.Success)
            {
                _adb.Log("companion install failed: " + (CompanionLogic.FailureCode(outp) ?? outp.Trim()));
                return false;
            }

            (code, _) = await Step("grant WRITE_SECURE_SETTINGS", "shell", $"pm grant {pkg} {CompanionLogic.WriteSecureSettings}").ConfigureAwait(false);
            if (code != 0) return false;
            await Step("battery allow list", "shell", $"cmd deviceidle whitelist +{pkg}").ConfigureAwait(false);
            await Step("grant POST_NOTIFICATIONS", "shell", $"pm grant {pkg} {CompanionLogic.PostNotifications}").ConfigureAwait(false);
            await Step("launch", "shell", $"monkey -p {pkg} -c android.intent.category.LAUNCHER 1").ConfigureAwait(false);
            ok = true;
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
            _adb.Log($"companion install timed out after {sw.ElapsedMilliseconds} ms");
        }
        catch (Exception ex)
        {
            _adb.Log("companion install error: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _quietUntilTicks, (DateTime.UtcNow + TimeSpan.FromSeconds(10)).Ticks);
            _companionGate.Release();
        }
        _adb.Log($"InstallCompanion = {ok} ({sw.ElapsedMilliseconds} ms)");
        await RefreshCompanionAsync(serial, CancellationToken.None).ConfigureAwait(false);
        return ok;
    }

    /// <summary>Set after the app turned USB debugging off on purpose; the supervisor then does not report DebuggingOff.</summary>
    private volatile bool _debuggingIntentionallyOff;

    /// <summary>
    /// Turns USB debugging off with `settings put global adb_enabled 0` (called on app exit, so it must finish
    /// within about 3 s). adbd stops right after the setting changes, so the shell may end with an error or
    /// hang; success is decided by whether the command ran or the phone left adb afterwards.
    /// </summary>
    private async Task<bool> DisableUsbDebuggingAsync()
    {
        var s = _session;
        if (State != PhoneLinkState.Ready || s == null) return false;
        var sw = Stopwatch.StartNew();
        _debuggingIntentionallyOff = true; // before the command, so the supervisor never reports the drop
        bool ok;
        try
        {
            var (code, outp) = await _adb.RunAsync(["-s", s.Serial, "shell", "settings put global adb_enabled 0"],
                TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
            _adb.Log($"adb_enabled 0: exit {code} {outp.Trim()} ({sw.ElapsedMilliseconds} ms)");
            ok = code == 0 || await PhoneLeftAdbAsync(s.Serial).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _adb.Log($"adb_enabled 0: {ex.Message} ({sw.ElapsedMilliseconds} ms)");
            ok = await PhoneLeftAdbAsync(s.Serial).ConfigureAwait(false);
        }
        if (!ok) _debuggingIntentionallyOff = false;
        _adb.Log($"DisableUsbDebugging = {ok} ({sw.ElapsedMilliseconds} ms)");
        return ok;
    }

    /// <summary>True when adb no longer reports the phone as "device" (debugging went off).</summary>
    private async Task<bool> PhoneLeftAdbAsync(string serial)
    {
        try
        {
            var (_, state) = await _adb.RunAsync(["-s", serial, "get-state"], TimeSpan.FromMilliseconds(800), CancellationToken.None).ConfigureAwait(false);
            return state.Trim() != "device";
        }
        catch (TimeoutException) { return false; }
    }

    /// <summary>안드로이드 16+ 마우스 포인터 가속 설정 키 (0단계 실측: 0 이면 이득이 속도와 무관하게 고정).</summary>
    internal const string AccelerationSettingKey = "mouse_pointer_acceleration_enabled";

    private void Wake()
    {
        try { _wake.Release(); } catch (SemaphoreFullException) { }
    }

    private readonly object _suspendLock = new();
    private volatile bool _suspended;
    private CancellationTokenSource _run = new();

    /// <summary>
    /// While true the link runs no adb command and does not look for the phone; an existing connection is closed
    /// (screen keep-on is released first by its own loop, which puts the phone's setting back). Can be set from any
    /// thread, before or after StartAsync, any number of times; returns at once.
    /// </summary>
    public bool Suspended
    {
        get => _suspended;
        set
        {
            lock (_suspendLock)
            {
                if (_suspended == value) return;
                _suspended = value;
                if (value) _run.Cancel();
                else { _run.Dispose(); _run = new CancellationTokenSource(); }
            }
            _adb.Log(value ? "USB link suspended" : "USB link resumed");
            if (value) UpdateDiagnosisCore(PhoneLinkProblem.None, null);
            Wake();
            if (value) _serverStop = Task.Run(() => StopServerWhenIdleAsync(() => _suspended));
        }
    }

    // ---- adb 서버 정리 ----

    private Task _serverStop = Task.CompletedTask;
    private int _keeperWorking;

    /// <summary>Paths of the running adb.exe processes (server and clients); null where the path cannot be read.</summary>
    internal Func<IReadOnlyList<string?>> AdbProcessPaths { get; set; } = () => ProcessPaths("adb");

    /// <summary>True while another Twinput program that uses adb runs (the AI phone tools, Twinput.Mcp).</summary>
    internal Func<bool> OtherTwinputAdbUser { get; set; } = () => ProcessPaths("Twinput.Mcp").Count > 0;

    /// <summary>
    /// Whether to end the adb server when the USB link stops: only when every adb process on the PC runs from our own
    /// adb.exe (so the server is the one our commands started, and no other adb, such as Android Studio's or the AI
    /// phone tools' copy, is talking to it), and the AI phone tools are not running (they may use our server between
    /// calls). Otherwise the server is left alone: ending it would break that other program's connection.
    /// </summary>
    internal static bool ShouldStopServer(string ourAdb, IReadOnlyList<string?> adbPaths, bool otherTwinputAdbUser)
        => adbPaths.Count > 0 && !otherTwinputAdbUser
           && adbPaths.All(p => p != null && string.Equals(Path.GetFullPath(p), Path.GetFullPath(ourAdb), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// After the link stopped: waits until the connection is closed, screen keep-on has put the phone's setting back
    /// and no adb command of ours is running, then ends the adb server when <see cref="ShouldStopServer"/> allows.
    /// </summary>
    private async Task StopServerWhenIdleAsync(Func<bool> stillWanted, int waitSeconds = 15)
    {
        try
        {
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(waitSeconds);
            while (DateTime.UtcNow < until)
            {
                if (!stillWanted()) return;
                if (AdbQuiet())
                {
                    await Task.Delay(300).ConfigureAwait(false); // background clean-up (forward --remove) may start right after
                    if (AdbQuiet()) break;
                }
                await Task.Delay(100).ConfigureAwait(false);
            }
            if (stillWanted()) await StopServerAsync().ConfigureAwait(false);
        }
        catch (Exception ex) { _adb.Log("adb server stop: " + ex.Message); }
    }

    private bool AdbQuiet()
        => State == PhoneLinkState.Disconnected && !_keeper.Holding && Volatile.Read(ref _keeperWorking) == 0 && _adb.Idle;

    private async Task StopServerAsync()
    {
        if (!_adb.Used) return; // this link ran no adb since the last stop: the server is not ours to end
        var paths = AdbProcessPaths();
        if (paths.Count == 0) { _adb.ClearUsed(); return; }
        if (!ShouldStopServer(_adb.AdbPath, paths, OtherTwinputAdbUser()))
        {
            _adb.Log("adb server left running: another program uses adb");
            return;
        }
        try { await _adb.RunAsync(["kill-server"], TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { _adb.Log("kill-server: " + ex.Message); }
        _adb.ClearUsed();
        _adb.Log("adb server stopped");
    }

    private static IReadOnlyList<string?> ProcessPaths(string name)
    {
        var list = new List<string?>();
        foreach (var p in Process.GetProcessesByName(name))
        {
            using (p)
            {
                try { list.Add(p.MainModule?.FileName); } catch { list.Add(null); }
            }
        }
        return list;
    }

    private CancellationToken RunToken { get { lock (_suspendLock) return _run.Token; } }

    /// <summary>폴링 대기. TryFixAsync(Retry) 로 바로 깨어난다.</summary>
    private Task SleepAsync(TimeSpan delay, CancellationToken ct) => _wake.WaitAsync(delay, ct);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_supervisor != null) return Task.CompletedTask;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        _supervisor = Task.Run(() => SupervisorLoop(cts.Token));
        _keeperTask = Task.Run(() => KeeperLoop(cts.Token));
        return Task.CompletedTask;
    }

    // ---- 입력 (훅 스레드, 즉시 반환) ----

    public void Enter(double yRatio) => Enter(yRatio, PhoneEntryEdge.Left);

    public void Enter(double ratio, PhoneEntryEdge edge)
    {
        if (State == PhoneLinkState.Ready) _queue.Writer.TryWrite(new Cmd(CmdKind.Enter) { Y = ratio, A = (int)edge });
    }

    public void Leave()
    {
        if (State == PhoneLinkState.Ready) _queue.Writer.TryWrite(new Cmd(CmdKind.Leave));
    }

    public void SendMouse(int dx, int dy, PhoneMouseButtons buttons, int wheel)
    {
        if (State == PhoneLinkState.Ready)
            _queue.Writer.TryWrite(new Cmd(CmdKind.Mouse) { A = dx, B = dy, C = (int)buttons, D = wheel });
    }

    public void SendKeyboard(byte modifiers, ReadOnlySpan<byte> keys)
    {
        if (State != PhoneLinkState.Ready) return;
        ulong packed = 0;
        int n = Math.Min(keys.Length, 6);
        for (int i = 0; i < n; i++) packed |= (ulong)keys[i] << (8 * i);
        _queue.Writer.TryWrite(new Cmd(CmdKind.Keyboard) { C = modifiers, Keys = packed });
    }

    /// <summary>미디어 키: scrcpy 제어 소켓의 INJECT_KEYCODE 로 안드로이드 키코드를 주입한다.</summary>
    public void SendConsumerKey(ushort usage, bool down)
    {
        if (State == PhoneLinkState.Ready) _queue.Writer.TryWrite(new Cmd(CmdKind.Consumer) { A = usage, B = down ? 1 : 0 });
    }

    // ---- 작업 스레드 ----

    private enum CmdKind : byte { Enter, Leave, Mouse, Keyboard, Resize, CreateDevices, Reset, CalibrateHome, CalibrateStep, SetGain, SetHomeSettle, Consumer }

    private readonly record struct Cmd(CmdKind Kind)
    {
        public int A { get; init; }
        public int B { get; init; }
        public int C { get; init; }
        public int D { get; init; }
        public double Y { get; init; }
        public ulong Keys { get; init; }
    }

    private async Task WorkerLoop()
    {
        var reader = _queue.Reader;
        var keys = new byte[6];
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out var c))
                {
                    try
                    {
                        switch (c.Kind)
                        {
                            case CmdKind.Enter: _processor.Enter(c.Y, (PhoneEntryEdge)c.A); break;
                            case CmdKind.Leave: _processor.Leave(); break;
                            case CmdKind.Mouse: _processor.Mouse(c.A, c.B, (PhoneMouseButtons)c.C, c.D); break;
                            case CmdKind.Keyboard:
                                for (int i = 0; i < 6; i++) keys[i] = (byte)(c.Keys >> (8 * i));
                                _processor.Keyboard((byte)c.C, keys);
                                break;
                            case CmdKind.Consumer: _processor.Consumer((ushort)c.A, c.B != 0); break;
                            case CmdKind.Resize: _processor.Resize(c.A, c.B); break;
                            case CmdKind.CreateDevices: _processor.CreateDevices(); break;
                            case CmdKind.Reset: _processor.Reset(); break;
                            case CmdKind.CalibrateHome: _processor.CalibrationHome(); break;
                            case CmdKind.CalibrateStep: _processor.CalibrationStep(c.A); break;
                            case CmdKind.SetGain: _processor.Tracker.Gain = c.Y; break;
                            case CmdKind.SetHomeSettle: _processor.HomeSettleMs = c.A; break;
                        }
                    }
                    catch (Exception ex)
                    {
                        _adb.Log("입력 처리 오류: " + ex.Message);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is ChannelClosedException or OperationCanceledException) { }
    }

    private void WriteToSession(byte[] data)
    {
        var s = _session;
        if (s?.Stream == null) return;
        try
        {
            s.Stream.Write(data);
        }
        catch (Exception ex)
        {
            _adb.Log("제어 소켓 쓰기 실패: " + ex.Message);
            s.Lost.TrySetResult();
        }
    }

    private void RaiseExit(double yRatio)
    {
        var handler = ExitRequested;
        if (handler != null) ThreadPool.QueueUserWorkItem(_ => handler(yRatio));
    }

    private void SetState(PhoneLinkState s)
    {
        if (Interlocked.Exchange(ref _state, (int)s) == (int)s) return;
        _adb.Log("상태: " + s);
        WakeKeeper();
        try { StateChanged?.Invoke(s); } catch (Exception ex) { _adb.Log("StateChanged 구독자 오류: " + ex.Message); }
    }

    // ---- 화면 켜짐 유지 ----

    /// <summary>
    /// Keeps the phone screen from timing out while connected. Implemented with a second scrcpy-server instance started
    /// with <c>stay_awake=true</c> next to the input server, so turning it on or off never interrupts input. The
    /// phone's own setting is put back when it is turned off, the phone disconnects or the link is disposed (and,
    /// after a crash, at the next connection); see <see cref="ScreenOnLease"/> for how this works together with the
    /// MCP server, which uses the same mechanism.
    /// </summary>
    public bool KeepScreenOn
    {
        get => _keepScreenOn;
        set { if (_keepScreenOn == value) return; _keepScreenOn = value; WakeKeeper(); }
    }

    private void WakeKeeper()
    {
        try { _keeperWake.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
    }

    private async Task KeeperLoop(CancellationToken ct)
    {
        Session? recoveredFor = null;
        while (!ct.IsCancellationRequested)
        {
            var main = _session;
            bool ready = main != null && State == PhoneLinkState.Ready;
            bool want = _keepScreenOn && ready;
            var retry = Timeout.InfiniteTimeSpan;
            Interlocked.Increment(ref _keeperWorking);
            try
            {
                if (_keeper.Holding && _keeper.Ended.IsCompleted) await _keeper.ReleaseAsync("instance ended").ConfigureAwait(false);
                if (want && !_keeper.Holding) await _keeper.HoldAsync(main!.Serial, ct).ConfigureAwait(false);
                else if (!want && _keeper.Holding) await _keeper.ReleaseAsync(_keepScreenOn ? "disconnected" : "turned off").ConfigureAwait(false);
                if (ready && !_keeper.Holding && recoveredFor != main)
                {
                    recoveredFor = main;
                    await _keeper.RecoverAsync(main!.Serial, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _adb.Log("keep screen on: " + ex.Message);
                retry = TimeSpan.FromSeconds(10);
            }
            finally { Interlocked.Decrement(ref _keeperWorking); }
            await Task.WhenAny(_keeperWake.WaitAsync(retry, ct), _keeper.Ended).ConfigureAwait(false);
        }
        await _keeper.ReleaseAsync("closing").ConfigureAwait(false);
    }

    private async Task<string> ShellOutputAsync(string serial, string command, CancellationToken ct)
    {
        var (code, output) = await _adb.RunAsync(["-s", serial, "shell", command], TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        return code == 0 ? output : "";
    }

    /// <summary>A control-only scrcpy-server with stay_awake: no input devices, no video. Ends when its socket closes.</summary>
    private async Task<IStayAwakeInstance> StartStayAwakeAsync(string serial, CancellationToken ct)
    {
        var s = new Session(serial);
        try
        {
            int scid = Random.Shared.Next(1, int.MaxValue);
            string socket = "scrcpy_" + scid.ToString("x8", CultureInfo.InvariantCulture);
            s.Port = FreeTcpPort();
            var (code, outp) = await _adb.RunAsync(["-s", serial, "forward", "tcp:" + s.Port, "localabstract:" + socket], TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            if (code != 0) throw new InvalidOperationException("adb forward 실패: " + outp.Trim());
            s.Server = _adb.StartLong(
            [
                "-s", serial, "shell",
                "CLASSPATH=" + _options.DeviceServerPath, "app_process", "/", "com.genymobile.scrcpy.Server", _options.ServerVersion,
                "scid=" + scid.ToString("x8", CultureInfo.InvariantCulture),
                "log_level=warn", "video=false", "audio=false", "control=true", "tunnel_forward=true",
                "send_device_meta=false", "send_dummy_byte=true", "clipboard_autosync=false", "cleanup=true", "power_on=false",
                "stay_awake=true",
            ], line => _adb.Log("[keep-on] " + line));
            s.Server.Exited += (_, _) => s.Lost.TrySetResult();
            await ConnectSocketAsync(s, ct).ConfigureAwait(false);
            _ = Task.Run(async () =>
            {
                var buf = new byte[256];
                try { while (s.Stream != null && await s.Stream.ReadAsync(buf).ConfigureAwait(false) > 0) { } } catch { }
                s.Lost.TrySetResult();
            });
            return new StayAwakeSession(s, _adb);
        }
        catch
        {
            await s.DisposeAsync(_adb).ConfigureAwait(false);
            throw;
        }
    }

    private sealed class StayAwakeSession(Session s, AdbRunner adb) : IStayAwakeInstance
    {
        public Task Ended => s.Lost.Task;
        public async ValueTask StopAsync() => await s.DisposeAsync(adb).ConfigureAwait(false);
    }

    // ---- 감시 루프 ----

    /// <summary>Runs <see cref="ConnectionLoop"/> while not suspended; suspending cancels it (closing the connection).</summary>
    private async Task SupervisorLoop(CancellationToken lifetime)
    {
        while (!lifetime.IsCancellationRequested)
        {
            if (_suspended)
            {
                SetState(PhoneLinkState.Disconnected);
                try { await SleepAsync(TimeSpan.FromMinutes(1), lifetime).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                continue;
            }
            using var run = CancellationTokenSource.CreateLinkedTokenSource(lifetime, RunToken);
            await ConnectionLoop(run.Token).ConfigureAwait(false);
        }
        SetState(PhoneLinkState.Disconnected);
    }

    private async Task ConnectionLoop(CancellationToken ct)
    {
        int adbFailures = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var verdict = await FindDeviceAsync(ct).ConfigureAwait(false);
                // adb 서버가 재시작되는 순간(kill-server 직후 등)에는 한 번쯤 통신 실패가 난다 (실측: connection reset).
                // 연속 실패일 때만 AdbFailed 로 알리고, 첫 실패는 짧게 쉬고 다시 본다.
                adbFailures = verdict.Problem == PhoneLinkProblem.AdbFailed ? adbFailures + 1 : 0;
                if (adbFailures == 1)
                {
                    _adb.Log("adb 통신 실패, 곧 다시 확인: " + verdict.Detail);
                    await SleepAsync(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
                    continue;
                }
                bool wasOff = _debuggingIntentionallyOff;
                (verdict, bool stillOff) = LinkDiagnostics.ApplyIntentionalDebuggingOff(verdict, wasOff);
                if (wasOff && !stillOff) { _debuggingIntentionallyOff = false; _adb.Log("USB debugging is visible again"); }
                if (verdict.Problem != PhoneLinkProblem.None || verdict.Serial == null)
                {
                    if (verdict.Problem != PhoneLinkProblem.None || stillOff) SetProblem(verdict.Problem, verdict.Detail);
                    await SleepAsync(_options.PollInterval, ct).ConfigureAwait(false);
                    continue;
                }

                _lastSerial = verdict.Serial;
                SetState(PhoneLinkState.Connecting);
                Session session;
                try
                {
                    session = await ConnectAsync(verdict.Serial, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _adb.Log("연결 실패: " + ex.Message);
                    SetProblem(ex is LinkFailureException lf ? lf.Problem : PhoneLinkProblem.ServerFailed, ex.Message);
                    SetState(PhoneLinkState.Disconnected);
                    await SleepAsync(_options.PollInterval, ct).ConfigureAwait(false);
                    continue;
                }

                SetProblem(PhoneLinkProblem.None, null);
                SetState(PhoneLinkState.Ready);
                _ = Task.Run(() => RefreshCompanionAsync(session.Serial, ct));
                try
                {
                    await session.Lost.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                finally
                {
                    _queue.Writer.TryWrite(new Cmd(CmdKind.Reset));
                    _session = null;
                    SetState(PhoneLinkState.Disconnected);
                    SetCompanion(CompanionState.Unknown);
                    await session.DisposeAsync(_adb).ConfigureAwait(false);
                }
                await SleepAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _adb.Log("감시 루프 오류: " + ex.Message);
                try { await SleepAsync(_options.PollInterval, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
        }
        SetState(PhoneLinkState.Disconnected);
    }

    /// <summary>`adb devices -l` 과 (adb 에 아무것도 없을 때만) Windows USB 장치 목록으로 폰 찾기 단계를 판정한다.</summary>
    private async Task<DeviceVerdict> FindDeviceAsync(CancellationToken ct)
    {
        AdbDevicesResult result;
        try
        {
            var (code, output) = await _adb.RunAsync(["devices", "-l"], TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
            result = new AdbDevicesResult(code, output, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            result = new AdbDevicesResult(null, "", ex.GetType().Name + ": " + ex.Message);
        }
        bool needUsb = result.Error == null && result.ExitCode == 0 && AdbParsers.ParseDevices(result.Output).Count == 0;
        return LinkDiagnostics.ClassifyDevices(result, needUsb ? _usb.GetPresentUsbDeviceIds() : []);
    }

    private async Task<Session> ConnectAsync(string serial, CancellationToken ct)
    {
        var s = new Session(serial);
        try
        {
            var (code, outp) = await _adb.RunAsync(["-s", serial, "push", _serverPath, _options.DeviceServerPath], TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            if (code != 0) throw new LinkFailureException(PhoneLinkProblem.ServerFailed, "서버 push 실패: " + outp.Trim());

            int scid = Random.Shared.Next(1, int.MaxValue);
            string socket = "scrcpy_" + scid.ToString("x8", CultureInfo.InvariantCulture);
            s.Port = FreeTcpPort();
            (code, outp) = await _adb.RunAsync(["-s", serial, "forward", "tcp:" + s.Port, "localabstract:" + socket], TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            if (code != 0) throw new LinkFailureException(PhoneLinkProblem.ServerFailed, "adb forward 실패: " + outp.Trim());

            s.Server = _adb.StartLong(
            [
                "-s", serial, "shell",
                "CLASSPATH=" + _options.DeviceServerPath, "app_process", "/", "com.genymobile.scrcpy.Server", _options.ServerVersion,
                "scid=" + scid.ToString("x8", CultureInfo.InvariantCulture),
                "log_level=info", "video=false", "audio=false", "control=true", "tunnel_forward=true",
                "send_device_meta=false", "send_dummy_byte=true", "clipboard_autosync=false", "cleanup=true", "power_on=false",
            ], line => _adb.Log("[server] " + line));
            s.Server.Exited += (_, _) => s.Lost.TrySetResult();

            await ConnectSocketAsync(s, ct).ConfigureAwait(false);
            _session = s;
            _ = Task.Run(() => ReadDeviceMessages(s));
            _queue.Writer.TryWrite(new Cmd(CmdKind.CreateDevices));
            await Task.Delay(_options.DeviceSettleDelay, ct).ConfigureAwait(false);

            // 마우스 커서가 있는 화면 크기 + 가속 설정 (Enter 보다 먼저 처리되도록 Ready 전에 큐에 넣는다)
            var (_, dump) = await _adb.RunAsync(["-s", serial, "shell", "dumpsys input"], TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            if (!HasInputDevices(dump))
            {
                await Task.Delay(1000, ct).ConfigureAwait(false); // 등록이 늦을 수 있어 한 번 더
                (_, dump) = await _adb.RunAsync(["-s", serial, "shell", "dumpsys input"], TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                if (!HasInputDevices(dump))
                    throw new LinkFailureException(PhoneLinkProblem.InputDeviceFailed,
                        "가상 입력 장치가 폰 입력 목록에 없음" + (s.Lost.Task.IsCompleted ? " (서버 종료됨)" : ""));
            }
            if (AdbParsers.TryParseMouseViewport(dump, out int displayId, out int w, out int h))
            {
                s.LastSize = (w, h);
                _queue.Writer.TryWrite(new Cmd(CmdKind.Resize) { A = w, B = h });
                _adb.Log($"마우스 화면: display {displayId} {w}x{h}");
            }
            else _adb.Log("마우스 화면 크기를 읽지 못함, 기본값 사용");

            MouseAccelerationEnabled = AdbParsers.ParseMouseAccelerationEnabled(dump);
            SetWarning(PhoneLinkWarnings.PointerAcceleration, MouseAccelerationEnabled == true);
            _queue.Writer.TryWrite(new Cmd(CmdKind.SetHomeSettle) { A = MouseAccelerationEnabled == false ? 0 : (int)_options.HomeSettleDelay.TotalMilliseconds });
            if (MouseAccelerationEnabled == true)
                _adb.Log("경고: 폰의 마우스 포인터 가속이 켜져 있음. 빠르게 움직이면 커서 추적이 어긋난다 (폰 설정에서 끄기 권장)");

            if (_options.AutoCalibrate) await CalibrateAsync(s, w, ct).ConfigureAwait(false);

            // 접기/펼치기/회전 감시: 1초마다 마우스 화면 viewport 출력
            s.Watcher = _adb.StartLong(
                ["-s", serial, "shell", "while true; do dumpsys input | grep -m1 'viewport: Viewport'; sleep 1; done"],
                line =>
                {
                    if (AdbParsers.TryParseMouseViewport(line, out _, out int ww, out int hh) && (ww, hh) != s.LastSize)
                    {
                        _adb.Log($"화면 크기 변경: {s.LastSize} → ({ww}, {hh})");
                        s.LastSize = (ww, hh);
                        _queue.Writer.TryWrite(new Cmd(CmdKind.Resize) { A = ww, B = hh });
                    }
                });

            if (s.Lost.Task.IsCompleted) throw new LinkFailureException(PhoneLinkProblem.ServerFailed, "서버가 바로 종료됨");
            return s;
        }
        catch
        {
            if (_session == s) _session = null;
            await s.DisposeAsync(_adb).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// 이득 자동 측정: 좌상단에 붙인 뒤 CalibrationCounts 를 한 리포트로 보내고, 전후 실제 포인터 위치의 거리를 잰다.
    /// 단일 리포트는 가속이 붙지 않으므로 가속 설정과 무관하게 기본 이득이 나온다.
    /// </summary>
    private async Task CalibrateAsync(Session s, int width, CancellationToken ct)
    {
        int counts = _options.CalibrationCounts;
        _queue.Writer.TryWrite(new Cmd(CmdKind.CalibrateHome));
        await Task.Delay(600, ct).ConfigureAwait(false); // 가속 속도 추정이 식을 때까지
        // 회전된 화면에서는 호버 좌표가 회전 전 기준이므로, 구석 위치와 이동 뒤 위치를 둘 다 읽어 거리로 잰다.
        var (_, before) = await _adb.RunAsync(["-s", s.Serial, "shell", "dumpsys input | grep -m1 'MOUSE) at'"], TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        _queue.Writer.TryWrite(new Cmd(CmdKind.CalibrateStep) { A = counts });
        await Task.Delay(400, ct).ConfigureAwait(false);
        var (_, line) = await _adb.RunAsync(["-s", s.Serial, "shell", "dumpsys input | grep -m1 'MOUSE) at'"], TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        bool b0 = AdbParsers.TryParseMousePosition(before, out double x0, out double y0);
        bool b1 = AdbParsers.TryParseMousePosition(line, out double x1, out double y1);
        double? gain = b0 && b1 ? Calibration.GainFromMove((x0, y0), (x1, y1), counts, width) : null;
        if (gain is double g)
        {
            MeasuredGain = g;
            _queue.Writer.TryWrite(new Cmd(CmdKind.SetGain) { Y = g });
            _adb.Log($"커서 이득 측정: {counts} 카운트, ({x0:F1}, {y0:F1}) → ({x1:F1}, {y1:F1}), 이득 {g:F3}");
        }
        else _adb.Log($"커서 이득 측정 실패, 설정값 {_options.CursorGain} 사용 (전 {before.Trim()} / 후 {line.Trim()})");
    }

    private static bool HasInputDevices(string dump)
        => LinkDiagnostics.HasVirtualInputDevices(dump, PhoneInputProcessor.MouseName, PhoneInputProcessor.KeyboardName);

    private static async Task ConnectSocketAsync(Session s, CancellationToken ct)
    {
        // adb forward 는 서버가 아직 listen 전이어도 TCP 연결을 받아 준 뒤 바로 닫는다.
        // 그래서 서버가 보내는 dummy byte 1개를 받아야 진짜 연결로 본다.
        var buf = new byte[1];
        for (int attempt = 0; attempt < 100; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (s.Lost.Task.IsCompleted) throw new LinkFailureException(PhoneLinkProblem.ServerFailed, "서버 프로세스가 종료됨 (로그 확인)");
            var tcp = new TcpClient { NoDelay = true };
            try
            {
                await tcp.ConnectAsync(IPAddress.Loopback, s.Port, ct).ConfigureAwait(false);
                var stream = tcp.GetStream();
                using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                t.CancelAfter(TimeSpan.FromSeconds(2));
                int n = await stream.ReadAsync(buf, t.Token).ConfigureAwait(false);
                if (n == 1)
                {
                    s.Tcp = tcp;
                    s.Stream = stream;
                    return;
                }
            }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException && !ct.IsCancellationRequested) { }
            tcp.Dispose();
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        throw new LinkFailureException(PhoneLinkProblem.ServerFailed, "scrcpy 서버 소켓 연결 시간 초과");
    }

    /// <summary>폰 → PC 메시지 (키보드 LED 등). 내용은 쓰지 않고, 끊김(EOF) 감지에만 쓴다.</summary>
    private async Task ReadDeviceMessages(Session s)
    {
        var buf = new byte[4096];
        try
        {
            while (s.Stream != null && await s.Stream.ReadAsync(buf).ConfigureAwait(false) > 0) { }
            _adb.Log("제어 소켓 닫힘");
        }
        catch (Exception ex)
        {
            _adb.Log("제어 소켓 읽기 종료: " + ex.Message);
        }
        s.Lost.TrySetResult();
    }

    private static int FreeTcpPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private sealed class Session(string serial)
    {
        public string Serial { get; } = serial;
        public int Port { get; set; }
        public Process? Server { get; set; }
        public Process? Watcher { get; set; }
        public TcpClient? Tcp { get; set; }
        public NetworkStream? Stream { get; set; }
        public (int, int) LastSize { get; set; }
        public TaskCompletionSource Lost { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task DisposeAsync(AdbRunner adb)
        {
            Lost.TrySetResult();
            try { Tcp?.Dispose(); } catch { }
            AdbRunner.TryKill(Watcher);
            AdbRunner.TryKill(Server);
            if (Port != 0)
            {
                // 재연결을 막지 않도록 기다리지 않는다 (adb 서버가 죽었거나 기기가 빠졌으면 수 초 걸린다)
                string serial = Serial, port = "tcp:" + Port;
                _ = Task.Run(async () =>
                {
                    try { await adb.RunAsync(["-s", serial, "forward", "--remove", port], TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false); }
                    catch { /* 기기가 이미 빠짐 */ }
                });
            }
            Watcher?.Dispose();
            Server?.Dispose();
            await Task.CompletedTask.ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_lifetime.IsCancellationRequested) return;
        _lifetime.Cancel();
        if (_supervisor != null)
        {
            try { await _supervisor.ConfigureAwait(false); } catch { }
        }
        if (_keeperTask != null)
        {
            try { await _keeperTask.ConfigureAwait(false); } catch { }
        }
        // End the adb server we started, once our own clean-up commands (forward --remove) are done.
        try { await _serverStop.ConfigureAwait(false); } catch { }
        await StopServerWhenIdleAsync(() => true, waitSeconds: 5).ConfigureAwait(false);
        _queue.Writer.TryComplete();
        try { await _worker.ConfigureAwait(false); } catch { }
        _lifetime.Dispose();
    }
}
