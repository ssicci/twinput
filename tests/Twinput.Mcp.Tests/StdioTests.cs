using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Twinput.Mcp.Tests;

/// <summary>
/// Regression test for "the server stopped answering" (2026-11-30). The real server runs over stdio; its adb child
/// processes inherited the server's stdin, which is the client's JSON-RPC channel, and the long-running
/// `adb shell … app_process` (scrcpy server for the AI display and keep-awake) read it, taking the client's next
/// requests. The fake adb here behaves the same way: that shell reads stdin until it closes. Every request must still
/// get its answer.
/// </summary>
public sealed class StdioTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "twinput-mcp-stdio-" + Guid.NewGuid().ToString("N")[..8]);

    private const string FakeAdb = """
        @echo off
        if "%~1"=="devices" (
          echo List of devices attached
          echo FAKE0001	device
          exit /b 0
        )
        if "%~3"=="forward" (echo 12345& exit /b 0)
        if "%~3"=="push" exit /b 0
        if "%~3"=="shell" goto shell
        exit /b 0
        :shell
        echo %* | findstr /c:"app_process" >nul && (findstr "^" & exit /b 0)
        echo   mWakefulness=Awake
        echo     isKeyguardShowing=false
        echo MAKER=fake
        echo   level: 50
        exit /b 0
        """;

    public StdioTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "adb.cmd"), FakeAdb.Replace("\n", "\r\n"));
        File.WriteAllText(Path.Combine(_dir, "twinput-mcp.json"), """{ "defaultDisplay": "main" }""");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public async Task Every_request_is_answered_while_scrcpy_shells_run()
    {
        var psi = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Twinput.Mcp.exe"))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        psi.Environment["TWINPUT_ADB"] = Path.Combine(_dir, "adb.cmd");
        psi.Environment["TWINPUT_MCP_CONFIG"] = Path.Combine(_dir, "twinput-mcp.json");
        psi.Environment["TWINPUT_MCP_STATE_DIR"] = _dir;
        using var server = Process.Start(psi)!;
        _ = server.StandardError.ReadToEndAsync();
        try
        {
            async Task Send(object message)
            {
                await server.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message));
                await server.StandardInput.FlushAsync();
            }
            async Task<JsonElement> Receive(int id)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                while (true)
                {
                    string? line = await server.StandardOutput.ReadLineAsync(cts.Token)
                                   ?? throw new Xunit.Sdk.XunitException("server closed its output");
                    var doc = JsonDocument.Parse(line).RootElement;
                    if (doc.TryGetProperty("id", out var got) && got.GetInt32() == id) return doc.Clone();
                }
            }

            await Send(new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "test", version = "0" } } });
            await Receive(1);
            await Send(new { jsonrpc = "2.0", method = "notifications/initialized" });
            for (int id = 2; id <= 5; id++)
            {
                await Send(new { jsonrpc = "2.0", id, method = "tools/call", @params = new { name = "phone_status", arguments = new { } } });
                var answer = await Receive(id); // before the fix: the request was swallowed and this timed out
                Assert.True(answer.TryGetProperty("result", out _), $"request {id}: {answer}");
                await Task.Delay(1500); // let the keep-awake scrcpy shell start and sit on stdin
            }
        }
        finally
        {
            try { server.Kill(entireProcessTree: true); } catch { }
        }
    }
}
