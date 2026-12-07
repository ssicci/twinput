using Twinput.App.Core;
using Twinput.Contracts;

namespace Twinput.App.Settings;

public enum DongleNameState { NoDongle, FirmwareTooOld, Editable }

/// <summary>
/// "동글 이름" 카드 안의 화면: 고정 앞부분 "Twinput-" 뒤의 뒷부분만 고친다.
/// 다른 설정과 달리 바로 적용하지 않는다 — 이름은 동글에 써 넣는 일이라 "이름 변경" 버튼으로 명시적으로 저장한다.
/// </summary>
public sealed class DongleNamePanelVm : Observable
{
    private readonly IPhoneLink _link;
    private string _suffix = "";
    private bool _dirty, _busy, _failed;

    public DongleNamePanelVm(IPhoneLink link)
    {
        _link = link;
        _suffix = CurrentSuffix;
        SaveCommand = new RelayCommand(SaveAsync, () => CanSave);
        RestoreCommand = new RelayCommand(RestoreAsync, () => CanRestore);
    }

    public RelayCommand SaveCommand { get; }
    public RelayCommand RestoreCommand { get; }

    public DongleNameState State =>
        _link.DongleName != null ? DongleNameState.Editable
        : _link.DongleFirmware != null ? DongleNameState.FirmwareTooOld
        : DongleNameState.NoDongle;

    public bool IsEditable => State == DongleNameState.Editable;
    public bool ShowReason => !IsEditable;
    public string ReasonText => State switch
    {
        DongleNameState.FirmwareTooOld => L.T("DongleName_TooOld"),
        DongleNameState.NoDongle => L.T("DongleName_NoDongle"),
        _ => "",
    };

    public string PrefixText => DongleNames.Prefix;
    public int MaxLength => DongleNames.MaxSuffixLength;
    public string CurrentText => _link.DongleName is { } n ? L.F("DongleName_Current", n) : "";
    public string NoteText => L.T("DongleName_Note");
    public string SaveText => L.T("DongleName_Save");
    public string RestoreText => L.T("DongleName_Restore");
    public bool ControlsEnabled => !_busy;

    private string CurrentSuffix => DongleNames.SuffixOf(_link.DongleName) ?? "";

    /// <summary>사용자가 입력 중인 뒷부분. 동글의 이름이 밖에서 바뀌면 (입력 중이 아닐 때) 따라간다.</summary>
    public string SuffixText
    {
        get => _suffix;
        set
        {
            value ??= "";
            if (value == _suffix) return;
            _suffix = value;
            _dirty = true;
            _failed = false;
            RaiseInputState();
        }
    }

    public bool IsSuffixValid => DongleNames.IsValidSuffix(_suffix);

    /// <summary>입력이 있는데 규칙에 맞지 않을 때, 또는 쓰기에 실패했을 때의 안내.</summary>
    public string ErrorText =>
        _failed ? L.T("DongleName_Failed")
        : _suffix.Length > 0 && !IsSuffixValid ? L.T("DongleName_Invalid")
        : "";

    public bool ShowError => ErrorText.Length > 0;

    public bool CanSave => IsEditable && !_busy && IsSuffixValid && _suffix != CurrentSuffix;

    /// <summary>기본 이름이 아닌지는 알 수 없으므로 동글이 있고 이름을 쓸 수 있으면 언제나 누를 수 있다.</summary>
    public bool CanRestore => IsEditable && !_busy;

    private void RaiseInputState()
    {
        Raise(nameof(SuffixText)); Raise(nameof(IsSuffixValid)); Raise(nameof(ErrorText)); Raise(nameof(ShowError));
        Raise(nameof(CanSave)); Raise(nameof(CanRestore));
        SaveCommand.RaiseCanExecuteChanged(); RestoreCommand.RaiseCanExecuteChanged();
    }

    private Task SaveAsync() => WriteAsync(_suffix);
    private Task RestoreAsync() => WriteAsync("");

    private async Task WriteAsync(string suffix)
    {
        if (_busy || !IsEditable) return;
        if (suffix.Length != 0 && !DongleNames.IsValidSuffix(suffix)) return;
        _busy = true;
        _failed = false;
        Refresh();
        bool ok;
        try { ok = await _link.SetDongleNameAsync(suffix); }
        catch (Exception ex) { Logger.Info("동글 이름 쓰기 실패: " + ex.Message); ok = false; }
        _busy = false;
        _failed = !ok;
        if (ok) _dirty = false;
        Logger.Info("동글 이름 쓰기: " + (ok ? "완료" : "실패"));
        Refresh();
    }

    /// <summary>링크 상태를 다시 읽는다. 입력 중이 아니면 입력란을 동글의 현재 이름에 맞춘다.</summary>
    public override void Refresh()
    {
        if (!_dirty || _link.DongleName == null) { _suffix = CurrentSuffix; _dirty = false; }
        base.Refresh();
        SaveCommand.RaiseCanExecuteChanged();
        RestoreCommand.RaiseCanExecuteChanged();
    }
}
