using Twinput.App.Core;
using Twinput.App.Settings;
using Twinput.Contracts;
using Xunit;

namespace Twinput.App.Tests;

[Collection("UiLanguage")]
public sealed class DongleNameTests : IDisposable
{
    private readonly string _lang = L.Lang;

    public DongleNameTests() => L.SetLanguage(Language.English);
    public void Dispose() => L.SetLanguage(_lang);

    private static FakePhoneLink Link(string? name, bool firmware = true)
    {
        var f = new FakePhoneLink(_ => { });
        if (firmware) f.SetFirmware(new DongleFirmware("0.5.0", "0.5.0", false, false));
        f.SetDongleName(name);
        return f;
    }

    [Fact]
    public void ShowsCurrentSuffixAndValidatesInput()
    {
        var vm = new DongleNamePanelVm(Link("Twinput-3F2A"));
        Assert.Equal(DongleNameState.Editable, vm.State);
        Assert.Equal("3F2A", vm.SuffixText);
        Assert.False(vm.CanSave);   // 바뀐 게 없다

        vm.SuffixText = "Desk_1";
        Assert.True(vm.CanSave);
        Assert.False(vm.ShowError);

        vm.SuffixText = "책상";
        Assert.False(vm.CanSave);
        Assert.True(vm.ShowError);
        Assert.Equal(L.T("DongleName_Invalid"), vm.ErrorText);

        vm.SuffixText = "ABCDEFGHIJKLM";   // 13자
        Assert.False(vm.CanSave);
        Assert.True(vm.ShowError);

        vm.SuffixText = "";
        Assert.False(vm.CanSave);
        Assert.False(vm.ShowError);   // 비어 있는 것은 오류 문구 없이 저장만 막는다
    }

    [Fact]
    public async Task SaveWritesSuffixAndUpdatesName()
    {
        var link = Link("Twinput-3F2A");
        var vm = new DongleNamePanelVm(link);
        vm.SuffixText = "SSICCI";
        await vm.SaveCommand.ExecuteAsync();

        Assert.Equal("SSICCI", link.LastSuffixWritten);
        Assert.Equal("Twinput-SSICCI", link.DongleName);
        Assert.False(vm.ShowError);
        Assert.Equal("SSICCI", vm.SuffixText);
        Assert.True(vm.ControlsEnabled);
    }

    [Fact]
    public async Task InvalidSuffixIsNeverWritten()
    {
        var link = Link("Twinput-3F2A");
        var vm = new DongleNamePanelVm(link);
        vm.SuffixText = "bad name";
        await vm.SaveCommand.ExecuteAsync();
        Assert.Null(link.LastSuffixWritten);
    }

    [Fact]
    public async Task RestoreWritesEmptySuffix()
    {
        var link = Link("Twinput-Desk");
        var vm = new DongleNamePanelVm(link);
        await vm.RestoreCommand.ExecuteAsync();
        Assert.Equal("", link.LastSuffixWritten);
        Assert.Equal("Twinput-3F2A", link.DongleName);
        Assert.Equal("3F2A", vm.SuffixText);
    }

    [Fact]
    public async Task FailureShowsErrorAndKeepsInput()
    {
        var link = Link("Twinput-3F2A");
        link.DongleNameWriteFails = true;
        var vm = new DongleNamePanelVm(link);
        vm.SuffixText = "Desk";
        await vm.SaveCommand.ExecuteAsync();

        Assert.True(vm.ShowError);
        Assert.Equal(L.T("DongleName_Failed"), vm.ErrorText);
        Assert.Equal("Desk", vm.SuffixText);
        Assert.True(vm.ControlsEnabled);

        vm.SuffixText = "Desk2";   // 다시 입력하면 오류 문구는 사라진다
        Assert.False(vm.ShowError);
    }

    [Fact]
    public async Task ControlsAreDisabledWhileWriting()
    {
        var gate = new TaskCompletionSource<bool>();
        var link = new GatedLink(gate.Task);
        var vm = new DongleNamePanelVm(link);
        vm.SuffixText = "Desk";
        var run = vm.SaveCommand.ExecuteAsync();
        Assert.False(vm.ControlsEnabled);
        Assert.False(vm.CanSave);
        Assert.False(vm.CanRestore);
        gate.SetResult(true);
        await run;
        Assert.True(vm.ControlsEnabled);
    }

    [Fact]
    public void NoDongleAndOldFirmwareStates()
    {
        var none = new DongleNamePanelVm(Link(null, firmware: false));
        Assert.Equal(DongleNameState.NoDongle, none.State);
        Assert.False(none.IsEditable);
        Assert.True(none.ShowReason);
        Assert.False(none.CanSave);
        Assert.False(none.CanRestore);

        var old = new DongleNamePanelVm(Link(null, firmware: true));
        Assert.Equal(DongleNameState.FirmwareTooOld, old.State);
        Assert.Equal("Update the dongle firmware to change its name.", old.ReasonText);
        Assert.False(old.CanRestore);
    }

    [Fact]
    public void NameChangedEventUpdatesSettingsViewAndPairingMessage()
    {
        var fake = new FakePhoneLink(_ => { });
        fake.StartAsync(default).GetAwaiter().GetResult();
        string path = Path.Combine(Path.GetTempPath(), "twinput-test-" + Guid.NewGuid().ToString("N") + ".json");
        var host = new FakeSettingsHost(path, fake);
        using var vm = new SettingsViewModel(host);
        var card = vm.Card("dongle-name");
        Assert.False(card.Visible);   // 동글 없음

        fake.SetFirmware(new DongleFirmware("0.5.0", "0.5.0", false, false));
        Assert.True(card.Visible);
        Assert.Equal(DongleNameState.FirmwareTooOld, vm.DongleName.State);

        fake.SetDongleName("Twinput-SSICCI");
        Assert.Equal(DongleNameState.Editable, vm.DongleName.State);
        Assert.Equal("SSICCI", vm.DongleName.SuffixText);
        Assert.Equal("Current name: Twinput-SSICCI", card.Description);
    }

    private sealed class GatedLink : IPhoneLink
    {
        private readonly Task<bool> _gate;
        public GatedLink(Task<bool> gate) => _gate = gate;
        public string? DongleName => "Twinput-3F2A";
        public Task<bool> SetDongleNameAsync(string suffix) => _gate;
        public PhoneLinkState State => PhoneLinkState.Ready;
        public event Action<PhoneLinkState>? StateChanged { add { } remove { } }
        public event Action<double>? ExitRequested { add { } remove { } }
        public Task StartAsync(CancellationToken c) => Task.CompletedTask;
        public void Enter(double y) { }
        public void Leave() { }
        public void SendMouse(int dx, int dy, PhoneMouseButtons b, int w) { }
        public void SendKeyboard(byte m, ReadOnlySpan<byte> k) { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
