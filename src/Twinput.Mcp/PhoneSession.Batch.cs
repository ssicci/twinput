using System.Globalization;
using System.Text;

namespace Twinput.Mcp;

/// <summary>
/// phone_do: several steps in one call (tap, type, key, scroll, wait), then one look once the screen has settled.
/// Saves a round trip per step: the assistant gets only the final screen, or the step where it stopped.
/// </summary>
public sealed partial class PhoneSession
{
    public const int MaxSteps = 12;

    internal enum StepKind { TapIndex, TapPoint, TapText, TapId, Type, Key, Scroll, Wait }

    internal sealed record BatchStep(StepKind Kind, string Raw, string Arg = "", int Index = 0, double X = 0, double Y = 0)
    {
        /// <summary>Whether the step may change the screen (later lookups then read the screen again).</summary>
        public bool ChangesScreen => Kind != StepKind.Wait;

        /// <summary>Whether the step needs the current element list (find by text or id).</summary>
        public bool NeedsElements => Kind is StepKind.TapText or StepKind.TapId;
    }

    /// <summary>
    /// Parses one step: "tap 3", "tap 120 640", "tap text:Search", "tap id:search_plate", "type hello world",
    /// "key enter" (or "back", "home"), "scroll down", "wait 500". Throws PhoneException naming the step.
    /// </summary>
    internal static BatchStep ParseStep(string raw, int number)
    {
        string line = raw.Trim();
        int sp = line.IndexOf(' ');
        string verb = (sp < 0 ? line : line[..sp]).ToLowerInvariant();
        string rest = sp < 0 ? "" : line[(sp + 1)..].Trim();
        PhoneException Bad(string why) => new($"Step {number} (\"{line}\"): {why}");
        switch (verb)
        {
            case "tap":
                if (rest.StartsWith("text:", StringComparison.OrdinalIgnoreCase))
                    return rest.Length > 5 ? new(StepKind.TapText, line, rest[5..].Trim()) : throw Bad("give the text to look for after text:");
                if (rest.StartsWith("id:", StringComparison.OrdinalIgnoreCase))
                    return rest.Length > 3 ? new(StepKind.TapId, line, rest[3..].Trim()) : throw Bad("give the resource id after id:");
                var nums = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (nums.Length == 1 && int.TryParse(nums[0], out int i) && i >= 1) return new(StepKind.TapIndex, line, Index: i);
                if (nums.Length == 2 && double.TryParse(nums[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                    && double.TryParse(nums[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y))
                    return new(StepKind.TapPoint, line, X: x, Y: y);
                throw Bad("use tap <n>, tap <x> <y>, tap text:<text> or tap id:<resource id>");
            case "type":
                return rest.Length > 0 ? new(StepKind.Type, line, sp < 0 ? "" : line[(sp + 1)..]) : throw Bad("give the text to type");
            case "key":
                return Keys.ContainsKey(rest) ? new(StepKind.Key, line, rest) : throw Bad("unknown key; use one of: " + string.Join(", ", Keys.Keys));
            case "back" or "home" or "enter" or "recents":
                return rest.Length == 0 ? new(StepKind.Key, line, verb) : throw Bad("takes no argument");
            case "scroll":
                return rest.ToLowerInvariant() is "up" or "down" or "left" or "right" ? new(StepKind.Scroll, line, rest.ToLowerInvariant()) : throw Bad("use scroll up, down, left or right");
            case "wait":
                return int.TryParse(rest, out int ms) && ms is > 0 and <= 2000 ? new(StepKind.Wait, line, Index: ms) : throw Bad("use wait <milliseconds>, 1 to 2000");
            default:
                throw Bad("unknown step; use tap, type, key, back, home, enter, scroll or wait");
        }
    }

    /// <summary>The element for "tap text:" (text or description containing it, clickable first) or "tap id:".</summary>
    internal static UiNode? FindElement(IReadOnlyList<UiNode> items, BatchStep step)
    {
        if (step.Kind == StepKind.TapId)
            return items.FirstOrDefault(n => n.ResourceId == step.Arg || n.ResourceId.EndsWith("/" + step.Arg, StringComparison.Ordinal));
        var matches = items.Where(n => n.Text.Contains(step.Arg, StringComparison.OrdinalIgnoreCase)
                                    || n.Desc.Contains(step.Arg, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.FirstOrDefault(n => n.Text.Equals(step.Arg, StringComparison.OrdinalIgnoreCase) || n.Desc.Equals(step.Arg, StringComparison.OrdinalIgnoreCase))
            ?? matches.FirstOrDefault(n => n.Clickable) ?? matches.FirstOrDefault();
    }

    /// <summary>
    /// Waits until the screen has settled: from the main screen's frame stream when it runs (no new frame for a
    /// moment, at least <paramref name="min"/>), otherwise a fixed pause.
    /// </summary>
    private async Task SettleAsync(Target t, int w, int h, TimeSpan min, TimeSpan max, CancellationToken ct)
    {
        if (!t.Virtual && await _frames.WaitSettledAsync(w, h, min, Budget.Cap(max, Reserve), ct).ConfigureAwait(false) != null) return;
        await Budget.Delay((int)Math.Max(min.TotalMilliseconds, 400), ct).ConfigureAwait(false);
    }

    public Task<PhoneResult> DoAsync(IReadOnlyList<string> steps, string? display, bool includeImage, CancellationToken ct)
    {
        if (steps.Count == 0) throw new PhoneException("Give at least one step.");
        if (steps.Count > MaxSteps) throw new PhoneException($"At most {MaxSteps} steps per call.");
        var parsed = steps.Select((raw, i) => ParseStep(raw, i + 1)).ToList(); // all steps are checked before any runs
        return Locked(async () =>
        {
            var before = await StateAsync(ct).ConfigureAwait(false);
            var t = await TargetAsync(display, before, ct).ConfigureAwait(false);
            string? woke = null;
            if (!t.Virtual) (before, woke) = await WakeForMainAsync(before, ct).ConfigureAwait(false);
            var (w, h) = SizeOf(t, before);
            TouchFrames(t, before, w, h);
            var s = _screens.TryGetValue(t.Virtual, out var known) && (known.DeviceWidth, known.DeviceHeight) == (w, h)
                ? known
                : new ScreenState(w, h, Scaling.ScaleFor(w, h, Config.ScreenshotMaxSide), [], before.TopPackage(t.DisplayId));
            var done = new List<string>();
            string? stop = null;
            bool changed = false;
            for (int i = 0; i < parsed.Count; i++)
            {
                var step = parsed[i];
                // Keep enough for the final look; whatever does not fit is left for the next call.
                if (!Budget.Has(TimeSpan.FromSeconds(2.0)))
                {
                    stop = $"Stopped before step {i + 1} (\"{step.Raw}\"): no time left in this call. Steps {i + 1}-{parsed.Count} were not done; call phone_do again with them.";
                    break;
                }
                try
                {
                    if (changed && (step.NeedsElements || step.Kind is StepKind.TapIndex or StepKind.TapPoint))
                        await SettleAsync(t, w, h, TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
                    if (step.NeedsElements && (changed || s.Items.Count == 0))
                    {
                        var (items, problem) = await ElementsAsync(t, before, before.TopPackage(t.DisplayId), w, h, TimeSpan.FromSeconds(1.2), ct).ConfigureAwait(false);
                        if (problem != null) throw new PhoneException("could not read the screen to find it: " + problem);
                        s = s with { Items = items };
                        _screens[t.Virtual] = s;
                        changed = false;
                    }
                    done.Add($"{i + 1}. {await RunStepAsync(step, t, s, ct).ConfigureAwait(false)}");
                    if (step.ChangesScreen) changed = true;
                }
                catch (PhoneException e)
                {
                    stop = $"Stopped at step {i + 1} (\"{step.Raw}\"): {e.Message} Steps {i + 1}-{parsed.Count} were not done.";
                    break;
                }
            }
            // The final look (phone state and element list) needs about 1.7 s; the settling wait gets only the rest.
            if (changed) await SettleAsync(t, w, h, TimeSpan.FromMilliseconds(300), Budget.Cap(TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(1.7)), ct).ConfigureAwait(false);
            var sb = new StringBuilder();
            if (woke != null) sb.Append(woke).Append('\n');
            if (done.Count > 0) sb.Append("Done: ").Append(string.Join(" ", done)).Append('\n');
            if (stop != null) sb.Append(stop).Append('\n');
            var (result, _) = await ObserveAsync(t, null, includeImage, true, sb.ToString().TrimEnd(), ct).ConfigureAwait(false);
            return result;
        }, ct);
    }

    private async Task<string> RunStepAsync(BatchStep step, Target t, ScreenState s, CancellationToken ct)
    {
        switch (step.Kind)
        {
            case StepKind.TapIndex:
            case StepKind.TapPoint:
            {
                var (dx, dy) = step.Kind == StepKind.TapIndex ? Resolve(s, step.Index, null, null) : Resolve(s, null, step.X, step.Y);
                await _adb.ShellAsync($"{t.Input}tap {dx} {dy}", ct, 1.5, "tap").ConfigureAwait(false);
                return $"Tapped {Where(s, step.Kind == StepKind.TapIndex ? step.Index : null, dx, dy)}.";
            }
            case StepKind.TapText:
            case StepKind.TapId:
            {
                var n = FindElement(s.Items, step) ?? throw new PhoneException(step.Kind == StepKind.TapText
                    ? $"no element shows \"{step.Arg}\"."
                    : $"no element has the id \"{step.Arg}\".");
                await _adb.ShellAsync($"{t.Input}tap {n.CenterX} {n.CenterY}", ct, 1.5, "tap").ConfigureAwait(false);
                string label = n.Text.Length > 0 ? n.Text : n.Desc.Length > 0 ? n.Desc : n.ResourceId;
                return $"Tapped \"{label}\".";
            }
            case StepKind.Type:
            {
                string how = await (await TextChannelAsync(t, ct).ConfigureAwait(false)).TypeAsync(step.Arg, Config.RestoreClipboard, ct).ConfigureAwait(false);
                if (how.StartsWith("only", StringComparison.Ordinal)) throw new PhoneException($"typing was cut short ({how}).");
                return $"Typed {step.Arg.Length} characters.";
            }
            case StepKind.Key:
            {
                string code = Keys[step.Arg];
                await _adb.ShellAsync((GlobalKeys.Contains(code) ? "input " : t.Input) + "keyevent " + code, ct, 2, "key").ConfigureAwait(false);
                return $"Pressed {step.Arg.ToLowerInvariant()}.";
            }
            case StepKind.Scroll:
            {
                var (x1, y1, x2, y2) = Scaling.ScrollSwipe(step.Arg, 0.5, s.DeviceWidth, s.DeviceHeight, null, null);
                await _adb.ShellAsync($"{t.Input}swipe {x1} {y1} {x2} {y2} 300", ct, 1.5, "scroll").ConfigureAwait(false);
                return $"Scrolled {step.Arg}.";
            }
            case StepKind.Wait:
                await Budget.Delay(step.Index, ct).ConfigureAwait(false);
                return $"Waited {step.Index} ms.";
            default:
                throw new PhoneException("unknown step");
        }
    }
}
