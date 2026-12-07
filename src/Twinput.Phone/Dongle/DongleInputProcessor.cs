using Twinput.Contracts;
using Twinput.Phone.Tracking;

namespace Twinput.Phone.Dongle;

/// <summary>
/// Phone mode input for the dongle (call from one thread only). Like <see cref="PhoneInputProcessor"/> it tracks the
/// phone cursor with <see cref="CursorTracker"/> (a Bluetooth mouse is relative only, so the position is estimated),
/// but it emits dongle protocol lines instead of UHID messages.
/// </summary>
internal sealed class DongleInputProcessor(Action<string> send, Action<double> exitRequested, Action<int>? pause = null)
{
    /// <summary>
    /// Pause between the entry moves (ms). Needed even without pointer acceleration: the firmware merges consecutive mouse
    /// reports that wait for the radio, and merging the corner push with the move along the edge would lose the wall clamp
    /// the tracker relies on.
    /// </summary>
    public int HomeSettleMs { get; set; } = 60;

    public CursorTracker Tracker { get; } = new();
    public bool InPhoneMode { get; private set; }

    private PhoneMouseButtons _buttons;

    public void Enter(double ratio, PhoneEntryEdge edge = PhoneEntryEdge.Left)
    {
        InPhoneMode = true;
        _buttons = PhoneMouseButtons.None;
        Home(ratio, edge);
    }

    public void Leave()
    {
        if (!InPhoneMode) return;
        ReleaseAll();
        InPhoneMode = false;
        _buttons = PhoneMouseButtons.None;
        Tracker.Leave();
    }

    // Media keys pressed in phone mode and not released yet (in press order).
    private readonly List<ushort> _consumerHeld = [];

    /// <summary>
    /// One media key (firmware 0.5.0+; the caller checks). Only in phone mode; a release is sent only for a key whose
    /// press was sent, so a key pressed before entering phone mode is not released on the phone.
    /// </summary>
    public void Consumer(ushort usage, bool down)
    {
        if (!InPhoneMode || usage == 0) return;
        if (down)
        {
            if (!_consumerHeld.Contains(usage)) _consumerHeld.Add(usage);
            send(DongleProtocol.ConsumerKey(usage, true));
        }
        else if (_consumerHeld.Remove(usage))
        {
            send(DongleProtocol.ConsumerKey(usage, false));
        }
    }

    /// <summary>Held media keys are released one by one (older firmware's R does not know them), then R.</summary>
    private void ReleaseAll()
    {
        foreach (var usage in _consumerHeld) send(DongleProtocol.ConsumerKey(usage, false));
        _consumerHeld.Clear();
        send(DongleProtocol.ReleaseCommand);
    }

    public void Mouse(int dx, int dy, PhoneMouseButtons buttons, int wheel)
    {
        if (!InPhoneMode) return;
        bool held = buttons != PhoneMouseButtons.None;
        if (Tracker.Move(dx, dy, held, out double exitRatio))
        {
            ReleaseAll();
            InPhoneMode = false;
            _buttons = PhoneMouseButtons.None;
            exitRequested(exitRatio);
            return;
        }
        _buttons = buttons;
        foreach (var line in DongleProtocol.MouseChunked(dx, dy, buttons, wheel)) send(line);
    }

    public void Keyboard(byte modifiers, ReadOnlySpan<byte> keys)
    {
        if (!InPhoneMode) return;
        send(DongleProtocol.Keyboard(modifiers, keys));
    }

    /// <summary>Screen size change. In phone mode the cursor is re-homed at the same ratio along the entry edge.</summary>
    public void Resize(int width, int height)
    {
        if (Tracker.SetScreen(width, height) && InPhoneMode)
            Home(Tracker.EdgeRatio, Tracker.Edge);
    }

    /// <summary>The link went away: clear state without sending anything.</summary>
    public void Reset()
    {
        InPhoneMode = false;
        _buttons = PhoneMouseButtons.None;
        _consumerHeld.Clear();
        Tracker.Leave();
    }

    private void Home(double ratio, PhoneEntryEdge edge)
    {
        var moves = Tracker.Enter(ratio, edge);
        for (int i = 0; i < moves.Count; i++)
        {
            if (i > 0 && HomeSettleMs > 0) pause?.Invoke(HomeSettleMs);
            foreach (var line in DongleProtocol.MouseChunked(moves[i].Dx, moves[i].Dy, _buttons, 0)) send(line);
        }
    }
}
