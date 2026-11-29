// Twinput MCP server (prototype): an AI assistant sees and operates a USB-connected Android phone over adb.
//   Twinput.Mcp.exe                 → stdio MCP server (what Claude Desktop / Claude Code launch)
//   Twinput.Mcp.exe --cli <command> → manual test without an MCP client:
//       status | screen [out.jpg] | tap <x> <y> | key <name> | type <text> [--submit] | apps [filter] | open <app>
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
    public static async Task<int> RunAsync(string[] a)
    {
        Console.OutputEncoding = Encoding.UTF8;
        await using var phone = new PhoneSession();
        var ct = CancellationToken.None;
        try
        {
            PhoneResult r = (a.Length > 0 ? a[0] : "status") switch
            {
                "status" => await phone.StatusAsync(ct),
                "screen" => await phone.ScreenAsync(true, true, ct),
                "tap" => await Then(phone, () => phone.TapAsync(null, double.Parse(a[1]), double.Parse(a[2]), ct)),
                "key" => await phone.KeyAsync(a[1], 1, ct),
                "type" => await phone.TypeAsync(a[1], a.Contains("--submit"), null, ct),
                "apps" => await phone.ListAppsAsync(a.Length > 1 ? a[1] : null, ct),
                "open" => await phone.OpenAppAsync(a[1], ct),
                _ => throw new PhoneException("unknown command"),
            };
            Console.WriteLine(r.Text);
            if (r.Jpeg != null)
            {
                string path = a.Length > 1 && a[0] == "screen" ? a[1] : Path.Combine(Path.GetTempPath(), "twinput-mcp-screen.jpg");
                await File.WriteAllBytesAsync(path, r.Jpeg);
                Console.WriteLine($"(screenshot {r.Jpeg.Length / 1024} KB → {path})");
            }
            return 0;
        }
        catch (PhoneException e)
        {
            Console.WriteLine("ERROR: " + e.Message);
            return 1;
        }
    }

    /// <summary>Coordinates need a screen first, so the CLI takes one silently before tapping.</summary>
    private static async Task<PhoneResult> Then(PhoneSession phone, Func<Task<PhoneResult>> next)
    {
        await phone.ScreenAsync(false, false, CancellationToken.None);
        return await next();
    }
}
