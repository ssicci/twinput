// Twinput MCP server (prototype): an AI assistant sees and operates a USB-connected Android phone over adb.
//   Twinput.Mcp.exe          → stdio MCP server (what Claude Desktop / Claude Code launch)
//   Twinput.Mcp.exe --cli …  → manual test without an MCP client. Steps run in one process, so the AI display
//                              survives between them; it closes (with its apps) when the process ends:
//       Twinput.Mcp.exe --cli "settings battery" "screen out.jpg" "tap 3" "back"
//   Steps: status | screen [out.jpg] [--main] | tap <n> | tap <x> <y> | key <name> | back | type <text> [--submit]
//          | apps [filter] | open <app> | settings <page> | show | main | virtual | wait <ms>
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Twinput.Mcp;

if (args.Length > 0 && args[0] == "--cli") return await Cli.RunAsync(args[1..]);

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
// stdout carries the MCP protocol; every log goes to stderr.
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddSingleton<PhoneSession>();
builder.Services
    .AddMcpServer(o =>
    {
        o.ServerInfo = new() { Name = "twinput-phone", Version = typeof(PhoneTools).Assembly.GetName().Version?.ToString(3) ?? "0.0.0" };
        o.ServerInstructions = PhoneTools.Instructions;
    })
    .WithStdioServerTransport()
    .WithTools<PhoneTools>();
await builder.Build().RunAsync();
return 0;

internal static class Cli
{
    public static async Task<int> RunAsync(string[] steps)
    {
        Console.OutputEncoding = Encoding.UTF8;
        await using var phone = new PhoneSession();
        var ct = CancellationToken.None;
        string? display = null;
        int shots = 0;
        string last = "";
        foreach (var step in steps.Length == 0 ? ["status"] : steps)
        {
            var a = step.Split(' ', 2, StringSplitOptions.TrimEntries);
            string arg = a.Length > 1 ? a[1] : "";
            Console.WriteLine($"> {step}");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using var budget = Budget.Start(Budget.ToolLimit, ct); // same 5 s limit as a tool call
            try
            {
                PhoneResult? r = a[0] switch
                {
                    // tapid <id end>: tap the first element with that resource id in the last result (test helper)
                    "tapid" when System.Text.RegularExpressions.Regex.Match(last, $@"id={arg}\b[^\n]*@\((\d+),(\d+)\)") is { Success: true } m
                        => await phone.TapAsync(null, double.Parse(m.Groups[1].Value), double.Parse(m.Groups[2].Value), display, false, ct),
                    "status" => await phone.StatusAsync(ct),
                    "screen" => await phone.ScreenAsync(arg.Contains("--main") ? "main" : display, true, true, ct),
                    "elements" => await phone.ScreenAsync(display, false, true, ct),
                    "tap" when arg.Split(' ') is [var n] => await phone.TapAsync(int.Parse(n), null, null, display, false, ct),
                    "tap" when arg.Split(' ') is [var x, var y] => await phone.TapAsync(null, double.Parse(x), double.Parse(y), display, false, ct),
                    "lpress" when arg.Split(' ') is [var x, var y] => await phone.LongPressAsync(null, double.Parse(x), double.Parse(y), 800, display, false, ct),
                    "scroll" => await phone.ScrollAsync(arg, 0.5, null, display, false, ct),
                    "key" => await phone.KeyAsync(arg, 1, display, false, ct),
                    "back" => await phone.KeyAsync("back", 1, display, false, ct),
                    "type" => await phone.TypeAsync(arg.Replace(" --submit", "").Replace(" --clear", "").Replace("--clear", ""),
                        arg.Contains("--submit"), null, display, false, ct, clear: arg.Contains("--clear")),
                    // do <step> | <step> | ...: phone_do with these steps
                    "do" => await phone.DoAsync(arg.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), display, false, ct),
                    "del" => await phone.KeyAsync("delete", int.Parse(arg), display, false, ct),
                    "apps" => await phone.ListAppsAsync(arg.Length > 0 ? arg : null, ct),
                    "open" => await phone.OpenAppAsync(arg, display, false, ct),
                    "settings" => await phone.OpenSettingsAsync(arg, null, display, false, ct),
                    "show" => await phone.ShowToUserAsync(false, ct),
                    "main" or "virtual" => Set(ref display, a[0]),
                    "wait" => await Wait(int.Parse(arg)),
                    _ => throw new PhoneException("unknown step"),
                };
                if (r == null) continue;
                Console.WriteLine(r.Text.TrimEnd());
                last = r.Text;
                if (r.Jpeg != null)
                {
                    string path = arg.Split(' ').FirstOrDefault(p => p.EndsWith(".jpg")) ?? Path.Combine(Path.GetTempPath(), $"twinput-mcp-{++shots}.jpg");
                    await File.WriteAllBytesAsync(path, r.Jpeg);
                    Console.WriteLine($"(screenshot {r.Jpeg.Length / 1024} KB → {path})");
                }
            }
            catch (PhoneException e)
            {
                Console.WriteLine("ERROR: " + e.Message);
            }
            Console.WriteLine($"({watch.ElapsedMilliseconds} ms)");
        }
        return 0;
    }

    private static PhoneResult? Set(ref string? display, string value) { display = value; return null; }

    private static async Task<PhoneResult?> Wait(int ms) { await Task.Delay(ms); return null; }
}
