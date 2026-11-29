using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Twinput.Mcp;

/// <summary>The MCP tools. Each wraps a PhoneSession call and turns PhoneException into an error result.</summary>
[McpServerToolType]
public sealed class PhoneTools
{
    internal const string Confirm =
        " Before anything hard to undo (sending a message, deleting, paying, purchasing, changing settings, calling), " +
        "tell the user exactly what you are about to do and wait for their confirmation.";

    public const string Instructions =
        "These tools operate the user's real Android phone over USB. Work in small steps: call phone_screen, act, " +
        "then call phone_screen again to confirm the result before the next step. Coordinates are screenshot pixels; " +
        "prefer element numbers from the latest phone_screen. Banking, brokerage, card and payment apps are blocked: " +
        "if a step needs one, ask the user to do it." + Confirm +
        " Report what you did and what the screen showed at the end.";

    private readonly PhoneSession _phone;

    public PhoneTools(PhoneSession phone) => _phone = phone;

    private static async Task<CallToolResult> Run(Func<Task<PhoneResult>> body)
    {
        try
        {
            var r = await body().ConfigureAwait(false);
            var content = new List<ContentBlock> { new TextContentBlock { Text = r.Text } };
            if (r.Jpeg != null) content.Add(ImageContentBlock.FromBytes(r.Jpeg, "image/jpeg"));
            return new CallToolResult { Content = content };
        }
        catch (PhoneException e)
        {
            return new CallToolResult { Content = [new TextContentBlock { Text = e.Message }], IsError = true };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            PhoneSession.Log("tool error: " + e);
            return new CallToolResult { Content = [new TextContentBlock { Text = "Unexpected error: " + e.Message }], IsError = true };
        }
    }

    [McpServerTool(Name = "phone_screen", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Screenshot of the phone (JPEG, longer side about 1000 px) plus a numbered list of on-screen elements " +
                 "(text, description, id, clickable/editable flags, center point), the foreground app package, screen size and rotation. " +
                 "Call it before acting and after every action to check the result. All coordinates are screenshot pixels.")]
    public Task<CallToolResult> PhoneScreen(
        [Description("Include the screenshot image (default true). Set false to save tokens when the element list is enough.")] bool image = true,
        [Description("Include the element list (default true).")] bool elements = true,
        CancellationToken ct = default)
        => Run(() => _phone.ScreenAsync(image, elements, ct));

    [McpServerTool(Name = "phone_tap", Destructive = true, OpenWorld = true)]
    [Description("Tap an element by its number from the latest phone_screen, or a point in screenshot pixels." + Confirm)]
    public Task<CallToolResult> PhoneTap(
        [Description("Element number [n] from the latest phone_screen.")] int? index = null,
        [Description("X in screenshot pixels (with y, instead of index).")] double? x = null,
        [Description("Y in screenshot pixels.")] double? y = null,
        CancellationToken ct = default)
        => Run(() => _phone.TapAsync(index, x, y, ct));

    [McpServerTool(Name = "phone_long_press", Destructive = true, OpenWorld = true)]
    [Description("Long-press an element number or a point (screenshot pixels), e.g. to open a context menu." + Confirm)]
    public Task<CallToolResult> PhoneLongPress(
        [Description("Element number [n] from the latest phone_screen.")] int? index = null,
        [Description("X in screenshot pixels.")] double? x = null,
        [Description("Y in screenshot pixels.")] double? y = null,
        [Description("Press duration in milliseconds (default 800).")] int durationMs = 800,
        CancellationToken ct = default)
        => Run(() => _phone.LongPressAsync(index, x, y, durationMs, ct));

    [McpServerTool(Name = "phone_swipe", Destructive = true, OpenWorld = true)]
    [Description("Swipe from one point to another (screenshot pixels).")]
    public Task<CallToolResult> PhoneSwipe(
        [Description("Start X.")] double x1, [Description("Start Y.")] double y1,
        [Description("End X.")] double x2, [Description("End Y.")] double y2,
        [Description("Duration in milliseconds (default 300).")] int durationMs = 300,
        CancellationToken ct = default)
        => Run(() => _phone.SwipeAsync(x1, y1, x2, y2, durationMs, ct));

    [McpServerTool(Name = "phone_scroll", Destructive = false, OpenWorld = true)]
    [Description("Scroll the content: 'down' shows what is further down (the finger moves up), 'up', 'left', 'right'.")]
    public Task<CallToolResult> PhoneScroll(
        [Description("up, down, left or right.")] string direction,
        [Description("How far, as a share of the screen (0.1-0.9, default 0.5).")] double amount = 0.5,
        [Description("Optional element number of the scrollable area to scroll inside.")] int? index = null,
        CancellationToken ct = default)
        => Run(() => _phone.ScrollAsync(direction, amount, index, ct));

    [McpServerTool(Name = "phone_type", Destructive = true, OpenWorld = true)]
    [Description("Type text into the focused field (Korean, emoji and any Unicode work; pasted through the phone clipboard, " +
                 "which is restored afterwards). Optionally tap an element first, and optionally press Enter. " +
                 "In chat apps Enter may send the message:" + Confirm)]
    public Task<CallToolResult> PhoneType(
        [Description("The text to type.")] string text,
        [Description("Press Enter after typing (default false).")] bool submit = false,
        [Description("Optional element number to tap (focus) before typing.")] int? index = null,
        CancellationToken ct = default)
        => Run(() => _phone.TypeAsync(text, submit, index, ct));

    [McpServerTool(Name = "phone_key", Destructive = false, OpenWorld = true)]
    [Description("Press a key: back, home, recents, wake (screen on), sleep, power, volume_up, volume_down, mute, enter, delete, tab, notifications.")]
    public Task<CallToolResult> PhoneKey(
        [Description("Key name.")] string key,
        [Description("How many times (1-20, default 1).")] int repeat = 1,
        CancellationToken ct = default)
        => Run(() => _phone.KeyAsync(key, repeat, ct));

    [McpServerTool(Name = "phone_open_app", Destructive = false, OpenWorld = true)]
    [Description("Launch an app by its label as shown on the phone (e.g. '카카오톡', 'Settings') or by package name.")]
    public Task<CallToolResult> PhoneOpenApp(
        [Description("App label or package name.")] string app,
        CancellationToken ct = default)
        => Run(() => _phone.OpenAppAsync(app, ct));

    [McpServerTool(Name = "phone_list_apps", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("List launchable apps (label and package), optionally filtered by a word in the label or package.")]
    public Task<CallToolResult> PhoneListApps(
        [Description("Optional filter.")] string? query = null,
        CancellationToken ct = default)
        => Run(() => _phone.ListAppsAsync(query, ct));

    [McpServerTool(Name = "phone_status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Connection state, phone model and Android version, battery, screen on/off, foreground app.")]
    public Task<CallToolResult> PhoneStatus(CancellationToken ct = default)
        => Run(() => _phone.StatusAsync(ct));
}
