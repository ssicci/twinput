using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Twinput.App.Core;

namespace Twinput.App.Settings;

/// <summary>설정 창 뷰모델의 공통 기반. WPF 형식에 의존하지 않아 단위 테스트에서 바로 쓴다.</summary>
public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>모든 속성이 바뀌었다고 알린다 (언어가 바뀌었거나 상태를 다시 읽을 때).</summary>
    public virtual void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

/// <summary>동기·비동기 명령. 비동기 명령은 실행 중에 다시 실행되지 않는다.</summary>
public sealed class RelayCommand : ICommand
{
    private readonly Func<Task> _run;
    private readonly Func<bool>? _canRun;
    private bool _running;

    public RelayCommand(Action run, Func<bool>? canRun = null) : this(() => { run(); return Task.CompletedTask; }, canRun) { }

    public RelayCommand(Func<Task> run, Func<bool>? canRun = null)
    {
        _run = run;
        _canRun = canRun;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => !_running && (_canRun?.Invoke() ?? true);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return;
        _running = true;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        try { await _run(); }
        catch (Exception ex) { Logger.Info("설정 명령 실패: " + ex.Message); }
        finally
        {
            _running = false;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>테스트와 뷰에서 명령이 끝나기를 기다릴 때 쓴다.</summary>
    public Task ExecuteAsync() => CanExecute(null) ? RunAsync() : Task.CompletedTask;

    private async Task RunAsync()
    {
        _running = true;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        try { await _run(); }
        finally
        {
            _running = false;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>스레드를 옮기지 않고 바로 알려 주는 진행률 (Progress&lt;T&gt; 는 동기화 컨텍스트가 없으면 스레드 풀로 알린다).</summary>
public sealed class DirectProgress : IProgress<double>
{
    private readonly Action<double> _report;
    public DirectProgress(Action<double> report) => _report = report;
    public void Report(double value) => _report(value);
}
