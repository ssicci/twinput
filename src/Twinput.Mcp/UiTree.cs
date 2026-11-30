using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Twinput.Mcp;

/// <summary>One element of the uiautomator hierarchy, bounds in device pixels.</summary>
internal sealed record UiNode(string Text, string Desc, string ResourceId, string Class, string Package,
    bool Clickable, bool LongClickable, bool Scrollable, bool Editable, bool Checked, bool Checkable, bool Focused,
    int Left, int Top, int Right, int Bottom)
{
    public int CenterX => (Left + Right) / 2;
    public int CenterY => (Top + Bottom) / 2;
    public bool HasArea => Right > Left && Bottom > Top;
}

/// <summary>Parses `uiautomator dump` XML and turns it into a short numbered list for the model (pure).</summary>
internal static partial class UiTree
{
    /// <summary>Parses the XML (anything before the first '&lt;' and after the last '&gt;' is ignored).</summary>
    public static List<UiNode> Parse(string xml)
    {
        int start = xml.IndexOf("<?xml", StringComparison.Ordinal);
        if (start < 0) start = xml.IndexOf("<hierarchy", StringComparison.Ordinal);
        int end = xml.LastIndexOf("</hierarchy>", StringComparison.Ordinal);
        if (start < 0 || end < 0) throw new FormatException("no uiautomator hierarchy in output");
        var doc = new XmlDocument();
        doc.LoadXml(xml[start..(end + "</hierarchy>".Length)]);
        var nodes = new List<UiNode>();
        foreach (XmlElement e in doc.GetElementsByTagName("node"))
        {
            var b = BoundsRegex().Match(e.GetAttribute("bounds"));
            if (!b.Success) continue;
            int I(int g) => int.Parse(b.Groups[g].Value, CultureInfo.InvariantCulture);
            bool B(string a) => e.GetAttribute(a) == "true";
            string cls = e.GetAttribute("class");
            nodes.Add(new UiNode(e.GetAttribute("text"), e.GetAttribute("content-desc"), e.GetAttribute("resource-id"), cls,
                e.GetAttribute("package"), B("clickable"), B("long-clickable"), B("scrollable"),
                cls.EndsWith("EditText", StringComparison.Ordinal) || B("editable"), B("checked"), B("checkable"), B("focused"),
                I(1), I(2), I(3), I(4)));
        }
        return nodes;
    }

    /// <summary>
    /// Keeps the elements worth showing: anything with text or a description, plus clickable, editable or scrollable
    /// elements with an on-screen area. Order follows the hierarchy (roughly top to bottom).
    /// </summary>
    public static List<UiNode> Interesting(IEnumerable<UiNode> nodes, int screenWidth, int screenHeight)
        => nodes.Where(n => n.HasArea
                            && n.Right > 0 && n.Bottom > 0 && n.Left < screenWidth && n.Top < screenHeight
                            && (n.Text.Length > 0 || n.Desc.Length > 0 || n.Clickable || n.Editable || n.Scrollable))
                .ToList();

    /// <summary>
    /// Whether a dump shows the display whose top app is <paramref name="topPackage"/>: uiautomator dumps the window
    /// with input focus, which can be on the other display. Null when it cannot be told.
    /// </summary>
    public static bool? DumpIsOf(IReadOnlyList<UiNode> nodes, string? topPackage)
        => topPackage == null || nodes.Count == 0 ? null : nodes.Any(n => n.Package == topPackage);

    /// <summary>
    /// True when two element lists describe the same screen (same texts, descriptions, ids and positions), i.e. an
    /// action had no visible effect.
    /// </summary>
    public static bool SameScreen(IReadOnlyList<UiNode> a, IReadOnlyList<UiNode> b)
        => a.Count == b.Count && a.Zip(b).All(p =>
            p.First.Text == p.Second.Text && p.First.Desc == p.Second.Desc && p.First.ResourceId == p.Second.ResourceId
            && p.First.Checked == p.Second.Checked && p.First.Focused == p.Second.Focused
            && (p.First.Left, p.First.Top, p.First.Right, p.First.Bottom) == (p.Second.Left, p.Second.Top, p.Second.Right, p.Second.Bottom));

    /// <summary>Last segment of "com.app:id/send_button" → "send_button".</summary>
    public static string ShortId(string resourceId)
    {
        int i = resourceId.LastIndexOf('/');
        return i >= 0 ? resourceId[(i + 1)..] : resourceId;
    }

    /// <summary>
    /// One line per element: "[n] "text" desc="…" id=… (flags) @(x,y)". Coordinates are in screenshot-image pixels
    /// (device pixels divided by <paramref name="scale"/>) so they can be passed straight to phone_tap.
    /// </summary>
    public static string Summarize(IReadOnlyList<UiNode> items, double scale, int maxTextLength = 60)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < items.Count; i++)
        {
            var n = items[i];
            sb.Append('[').Append(i + 1).Append(']');
            if (n.Text.Length > 0) sb.Append(" \"").Append(Clip(n.Text, maxTextLength)).Append('"');
            if (n.Desc.Length > 0 && n.Desc != n.Text) sb.Append(" desc=\"").Append(Clip(n.Desc, maxTextLength)).Append('"');
            string id = ShortId(n.ResourceId);
            if (id.Length > 0) sb.Append(" id=").Append(id);
            var flags = new List<string>();
            if (n.Editable) flags.Add("edit");
            if (n.Clickable) flags.Add("click");
            if (n.LongClickable) flags.Add("long");
            if (n.Scrollable) flags.Add("scroll");
            if (n.Checkable) flags.Add(n.Checked ? "checked" : "unchecked");
            if (n.Focused) flags.Add("focused");
            if (flags.Count > 0) sb.Append(" (").Append(string.Join(',', flags)).Append(')');
            if (n.Text.Length == 0 && n.Desc.Length == 0 && id.Length == 0) sb.Append(' ').Append(ShortClass(n.Class));
            var (x, y) = Scaling.ToImage(n.CenterX, n.CenterY, scale);
            sb.Append(" @(").Append(x).Append(',').Append(y).Append(')').Append('\n');
        }
        return sb.ToString();
    }

    private static string ShortClass(string cls) => cls[(cls.LastIndexOf('.') + 1)..];

    private static string Clip(string s, int max)
    {
        s = s.Replace('\n', ' ').Replace("\"", "'", StringComparison.Ordinal);
        return s.Length <= max ? s : s[..max] + "…";
    }

    [GeneratedRegex(@"\[(-?\d+),(-?\d+)\]\[(-?\d+),(-?\d+)\]")]
    private static partial Regex BoundsRegex();
}

/// <summary>Conversion between device pixels and the downscaled screenshot the model sees (pure).</summary>
internal static class Scaling
{
    /// <summary>Scale (device px per image px) so that the longer side is at most <paramref name="maxSide"/>. Never upscales.</summary>
    public static double ScaleFor(int width, int height, int maxSide)
        => Math.Max(1.0, Math.Max(width, height) / (double)maxSide);

    public static (int W, int H) ImageSize(int width, int height, double scale)
        => ((int)Math.Round(width / scale, MidpointRounding.AwayFromZero), (int)Math.Round(height / scale, MidpointRounding.AwayFromZero));

    public static (int X, int Y) ToImage(int deviceX, int deviceY, double scale)
        => ((int)Math.Round(deviceX / scale, MidpointRounding.AwayFromZero), (int)Math.Round(deviceY / scale, MidpointRounding.AwayFromZero));

    /// <summary>Image pixels → device pixels, clamped to the screen.</summary>
    public static (int X, int Y) ToDevice(double imageX, double imageY, double scale, int width, int height)
        => (Math.Clamp((int)Math.Round(imageX * scale, MidpointRounding.AwayFromZero), 0, Math.Max(0, width - 1)),
            Math.Clamp((int)Math.Round(imageY * scale, MidpointRounding.AwayFromZero), 0, Math.Max(0, height - 1)));

    /// <summary>Swipe endpoints (device px) for scrolling the content in a direction, from the screen center.</summary>
    public static (int X1, int Y1, int X2, int Y2) ScrollSwipe(string direction, double fraction, int width, int height,
        int? centerX = null, int? centerY = null)
    {
        fraction = Math.Clamp(fraction, 0.1, 0.9);
        int cx = centerX ?? width / 2, cy = centerY ?? height / 2;
        int dy = (int)(height * fraction / 2), dx = (int)(width * fraction / 2);
        // "down" means: show what is further down → finger moves up.
        return direction.ToLowerInvariant() switch
        {
            "down" => (cx, cy + dy, cx, cy - dy),
            "up" => (cx, cy - dy, cx, cy + dy),
            "right" => (cx + dx, cy, cx - dx, cy),
            "left" => (cx - dx, cy, cx + dx, cy),
            _ => throw new ArgumentException("direction must be up, down, left or right"),
        };
    }
}
