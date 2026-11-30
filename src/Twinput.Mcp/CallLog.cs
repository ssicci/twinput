using ModelContextProtocol.Protocol;

namespace Twinput.Mcp;

/// <summary>
/// One line per tool call in %LOCALAPPDATA%\Twinput\mcp-calls.log (or TWINPUT_MCP_STATE_DIR): time, tool, duration,
/// error flag, and any timeout or lock notes, so a report like "the call never answered" can be traced afterwards.
/// No arguments and no screen content are written (they can hold private text). Kept under 1 MB.
/// </summary>
internal static class CallLog
{
    private static readonly object Gate = new();

    private static string File => Path.Combine(
        Environment.GetEnvironmentVariable("TWINPUT_MCP_STATE_DIR") is { Length: > 0 } dir
            ? dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Twinput.Mcp"),
        "mcp-calls.log");

    public static void Start(string tool) => Append($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {tool,-22} start");

    public static void Line(string tool, TimeSpan took, string what)
        => Append($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {tool,-22} {took.TotalMilliseconds,6:F0} ms {what}");

    private static void Append(string line)
    {
        try
        {
            lock (Gate)
            {
                string path = File;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                System.IO.File.AppendAllText(path, line + Environment.NewLine);
            }
        }
        catch { /* logging must never break a tool call */ }
    }

    public static void Write(string tool, TimeSpan took, CallToolResult result)
    {
        try
        {
            string text = string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
            var flags = text.Split('\n')
                .Where(l => l.Contains("timed out", StringComparison.Ordinal) || l.Contains("locked", StringComparison.Ordinal)
                            || l.Contains("did not answer", StringComparison.Ordinal) || l.Contains("did not change", StringComparison.Ordinal))
                .Select(l => l.Length > 120 ? l[..120] : l);
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {tool,-22} {took.TotalMilliseconds,6:F0} ms {(result.IsError == true ? "ERROR" : "ok   ")} {string.Join(" | ", flags)}";
            lock (Gate)
            {
                string path = File;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (System.IO.File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                    System.IO.File.Move(path, path + ".old", overwrite: true);
                System.IO.File.AppendAllText(path, line.TrimEnd() + Environment.NewLine);
            }
        }
        catch { /* logging must never break a tool call */ }
    }
}
