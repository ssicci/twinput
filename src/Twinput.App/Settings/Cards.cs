using System.Windows.Input;
using Twinput.App.Core;

namespace Twinput.App.Settings;

/// <summary>설정 창의 카드 한 장: 왼쪽에 제목과 회색 설명, 오른쪽에 컨트롤(종류마다 다르다).</summary>
public abstract class CardVm : Observable
{
    private bool _visible = true, _enabled = true;
    private readonly string _titleKey;
    private readonly string? _descriptionKey;

    protected CardVm(string id, string titleKey, string? descriptionKey = null, string? glyph = null)
    {
        Id = id;
        _titleKey = titleKey;
        _descriptionKey = descriptionKey;
        Glyph = glyph;
    }

    /// <summary>카드를 가리키는 고정 이름 (테스트·자동화용).</summary>
    public string Id { get; }

    /// <summary>카드 왼쪽의 아이콘 (Segoe Fluent Icons 글자, 없으면 null).</summary>
    public string? Glyph { get; }

    public virtual string Title => L.T(_titleKey);
    public virtual string? Description => _descriptionKey == null ? null : L.T(_descriptionKey);

    public bool Visible { get => _visible; set => Set(ref _visible, value); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
}

/// <summary>켜고 끄는 카드. 바꾸면 바로 적용·저장한다 (저장 버튼이 없다).</summary>
public sealed class ToggleCardVm : CardVm
{
    private readonly Func<bool> _get;
    private readonly Action<bool> _set;

    private readonly Func<string?>? _description;

    public ToggleCardVm(string id, string titleKey, string? descriptionKey, Func<bool> get, Action<bool> set, string? glyph = null, Func<string?>? description = null)
        : base(id, titleKey, descriptionKey, glyph) { _get = get; _set = set; _description = description; }

    public override string? Description => _description != null ? _description() : base.Description;

    public bool IsOn
    {
        get => _get();
        set
        {
            if (_get() == value) return;
            _set(value);
            Raise();
        }
    }
}

/// <summary>목록에서 하나를 고르는 카드(드롭다운).</summary>
public sealed record ChoiceItem(string Id, string Text);

public sealed class ChoiceCardVm : CardVm
{
    private readonly Func<IReadOnlyList<ChoiceItem>> _items;
    private readonly Func<string?> _selectedId;
    private readonly Action<string?> _select;
    private IReadOnlyList<ChoiceItem> _cache;

    public ChoiceCardVm(string id, string titleKey, string? descriptionKey, Func<IReadOnlyList<ChoiceItem>> items,
        Func<string?> selectedId, Action<string?> select, string? glyph = null)
        : base(id, titleKey, descriptionKey, glyph)
    {
        _items = items;
        _selectedId = selectedId;
        _select = select;
        _cache = items();
    }

    public IReadOnlyList<ChoiceItem> Items => _cache;

    public ChoiceItem? SelectedItem
    {
        get { string? sel = _selectedId(); return _cache.FirstOrDefault(i => i.Id == (sel ?? "")); }
        set
        {
            if (value == null || value.Id == (_selectedId() ?? "")) return;
            _select(value.Id == "" ? null : value.Id);
            Raise();
        }
    }

    public override void Refresh()
    {
        _cache = _items();   // 문구는 언어에 따라 바뀐다
        base.Refresh();
    }
}

/// <summary>슬라이더 카드: 값이 바뀌면 바로 적용·저장하고, 오른쪽에 값을 글자로도 보여 준다.</summary>
public sealed class SliderCardVm : CardVm
{
    private readonly Func<double> _get;
    private readonly Action<double> _set;
    private readonly Func<double, string> _format;

    public SliderCardVm(string id, string titleKey, string? descriptionKey, double min, double max, double step,
        Func<double> get, Action<double> set, Func<double, string> format, string? glyph = null)
        : base(id, titleKey, descriptionKey, glyph)
    {
        Minimum = min; Maximum = max; Step = step;
        _get = get; _set = set; _format = format;
    }

    public double Minimum { get; }
    public double Maximum { get; }
    public double Step { get; }

    public double Value
    {
        get => _get();
        set
        {
            double snapped = Math.Round(Math.Clamp(value, Minimum, Maximum) / Step) * Step;
            snapped = Math.Round(snapped, 6);
            if (Math.Abs(_get() - snapped) < Step / 1000) return;
            _set(snapped);
            Raise();
            Raise(nameof(ValueText));
        }
    }

    public string ValueText => _format(_get());
}

/// <summary>버튼이 오른쪽에 있는 카드 (두 번째 버튼은 선택).</summary>
public sealed class ButtonCardVm : CardVm
{
    private readonly Func<string> _text;
    private readonly Func<string>? _secondText;

    public ButtonCardVm(string id, string titleKey, string? descriptionKey, Func<string> buttonText, ICommand command,
        Func<string>? secondText = null, ICommand? secondCommand = null, string? glyph = null)
        : base(id, titleKey, descriptionKey, glyph)
    {
        _text = buttonText;
        Command = command;
        _secondText = secondText;
        SecondCommand = secondCommand;
    }

    public string ButtonText => _text();
    public ICommand Command { get; }
    public string? SecondButtonText => _secondText?.Invoke();
    public ICommand? SecondCommand { get; }
    public bool HasSecond => _secondText != null;
}

/// <summary>값을 글자로 보여 주기만 하는 카드 (버전, 단축키 등). 제목·설명도 동적으로 바꿀 수 있다.</summary>
public sealed class InfoCardVm : CardVm
{
    private readonly Func<string> _value;
    private readonly Func<string>? _title;
    private readonly Func<string?>? _description;

    public InfoCardVm(string id, string titleKey, string? descriptionKey, Func<string> value, string? glyph = null,
        Func<string>? title = null, Func<string?>? description = null)
        : base(id, titleKey, descriptionKey, glyph) { _value = value; _title = title; _description = description; }

    public string Value => _value();
    public override string Title => _title?.Invoke() ?? base.Title;
    public override string? Description => _description != null ? _description() : base.Description;
}

/// <summary>카드 아래에 여러 줄·진행 표시·입력란이 들어가는 카드 (페어링, 펌웨어, QR, 기종 직접 입력, 상태 …).</summary>
public sealed class PanelCardVm : CardVm
{
    private readonly Func<string>? _title;
    private readonly Func<string?>? _description;

    public PanelCardVm(string id, string titleKey, string? descriptionKey, object panel, string? glyph = null,
        Func<string>? title = null, Func<string?>? description = null)
        : base(id, titleKey, descriptionKey, glyph) { Panel = panel; _title = title; _description = description; }

    /// <summary>카드 안에 보여 줄 뷰모델 (뷰는 종류별 데이터 템플릿으로 그린다).</summary>
    public object Panel { get; }

    public override string Title => _title?.Invoke() ?? base.Title;
    public override string? Description => _description != null ? _description() : base.Description;

    public override void Refresh()
    {
        (Panel as Observable)?.Refresh();
        base.Refresh();
    }
}

/// <summary>동글 펌웨어 카드 한 장: 왼쪽에 버전, 오른쪽에 업데이트 버튼, 펼쳐지는 아래쪽에 안내와 진행률.</summary>
public sealed class FirmwareCardVm : CardVm
{
    private readonly Func<string> _installed;
    private readonly Func<string?> _description;

    public FirmwareCardVm(string id, string titleKey, FirmwarePanelVm panel, Func<string> installed, Func<string?> description, string? glyph = null)
        : base(id, titleKey, null, glyph) { Panel = panel; _installed = installed; _description = description; }

    public FirmwarePanelVm Panel { get; }
    public string Value => _installed();
    public override string? Description => _description();

    public override void Refresh()
    {
        Panel.Refresh();
        base.Refresh();
    }
}

/// <summary>묶음 제목 아래의 카드 목록.</summary>
public sealed class GroupVm : Observable
{
    private readonly string? _titleKey;

    public GroupVm(string? titleKey, IEnumerable<CardVm> cards)
    {
        _titleKey = titleKey;
        Cards = cards.ToList();
        foreach (var c in Cards) c.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(CardVm.Visible) or "") Raise(nameof(Visible)); };
    }

    public string? Title => _titleKey == null ? null : L.T(_titleKey);
    public IReadOnlyList<CardVm> Cards { get; }
    public bool Visible => Cards.Any(c => c.Visible);

    public override void Refresh()
    {
        foreach (var c in Cards) c.Refresh();
        base.Refresh();
    }
}

public enum SettingsPageId { Connection, Phone, Dongle, Companion, Input, General }

/// <summary>왼쪽 내비게이션의 항목 하나이자 오른쪽에 보이는 페이지 하나.</summary>
public sealed class PageVm : Observable
{
    private readonly string _titleKey;

    public PageVm(SettingsPageId id, string titleKey, string glyph, IEnumerable<GroupVm> groups)
    {
        Id = id;
        _titleKey = titleKey;
        Glyph = glyph;
        Groups = groups.ToList();
    }

    public SettingsPageId Id { get; }
    public string Title => L.T(_titleKey);
    public string Glyph { get; }
    public IReadOnlyList<GroupVm> Groups { get; }

    public IEnumerable<CardVm> AllCards => Groups.SelectMany(g => g.Cards);

    public override void Refresh()
    {
        foreach (var g in Groups) g.Refresh();
        base.Refresh();
    }
}
