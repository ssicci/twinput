// Twinput dongle flasher (developer tool): writes a firmware image to an ESP32-S3 board over its USB serial port.
//   dotnet run --project tools/Twinput.DongleFlash -- --port COM7 --image Twinput-Dongle-0.4.1.bin [--erase-all] [--force]
// Before writing it asks the board for STATUS. A Twinput dongle with paired phones (bonds >= 1) is refused unless
// --force is given, so a user's own dongle is not overwritten by mistake. --erase-all erases the whole flash first
// (pairings included): use it for blank or unknown boards.
//   --app-update: update the plugged-in dongle exactly the way the app does (DonglePhoneLink.UpdateDongleFirmwareAsync:
//   only a dongle that answers STATUS, pairings kept), then wait for it to reconnect. For testing the app's path.
using Twinput.Contracts;
using Twinput.Phone.Dongle;
using Twinput.Phone.Dongle.Flash;

string? port = null, imagePath = null;
bool eraseAll = false, force = false, appUpdate = false;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--port" when i + 1 < args.Length: port = args[++i]; break;
        case "--image" when i + 1 < args.Length: imagePath = args[++i]; break;
        case "--erase-all": eraseAll = true; break;
        case "--force": force = true; break;
        case "--app-update": appUpdate = true; break;
        default: return Usage($"unknown argument: {args[i]}");
    }
}
imagePath ??= DongleFirmwareImage.FindNewest(Directory.GetCurrentDirectory());
if (appUpdate) return imagePath == null ? Usage("--image is required") : await AppUpdate(imagePath);
if (port == null) return Usage("--port is required (the board's COM port; VID 303A)");
if (imagePath == null) return Usage("--image is required (no Twinput-Dongle-*.bin in the current folder)");

DongleFirmwareImage image;
try { image = DongleFirmwareImage.Load(imagePath); }
catch (Exception ex) when (ex is IOException or InvalidDataException) { Console.Error.WriteLine("image: " + ex.Message); return 2; }
Console.WriteLine($"image {Path.GetFileName(imagePath)}: version {image.Version ?? "?"}, {image.Data.Length} bytes, flash {image.FlashSize / 1024 / 1024} MB");
foreach (var (off, len) in image.Regions) Console.WriteLine($"  write 0x{off:X6} {len,8} bytes");
foreach (var p in image.Partitions.Where(p => p.Type == 1)) Console.WriteLine($"  keep  0x{p.Offset:X6} {p.Size,8} bytes ({p.Label})" + (eraseAll ? " - erased by --erase-all" : ""));

// What is on the port now?
var status = Probe(port);
if (status != null)
{
    Console.WriteLine($"{port}: Twinput dongle, firmware {status.Firmware}, name {status.Name ?? "-"}, {status.Bonds} paired phone(s)");
    if (status.Bonds >= 1 && !force)
    {
        Console.Error.WriteLine("This dongle has paired phones (someone's dongle in use). Not written. Use --force to write anyway.");
        return 3;
    }
}
else Console.WriteLine($"{port}: no Twinput STATUS reply (blank or other firmware)");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
int lastPct = -1;
var progress = new InlineProgress(p =>
{
    int pct = (int)(p * 100);
    if (pct / 10 != lastPct / 10) Console.WriteLine($"  {pct}%");
    lastPct = pct;
});
try
{
    new DongleFlasher(n => new SerialFlashPort(n), Console.WriteLine).Write(port, image, progress, cts.Token, eraseAll);
}
catch (OperationCanceledException) { Console.Error.WriteLine("cancelled (run again to retry)"); return 4; }
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("failed: " + ex.Message + " (run again to retry)"); return 5; }

// The board restarts into the new firmware.
var after = WaitForStatus(port, TimeSpan.FromSeconds(10));
if (after == null) { Console.Error.WriteLine("written, but no STATUS after the restart"); return 6; }
Console.WriteLine($"{port}: STATUS fw={after.Firmware} name={after.Name ?? "-"} bonds={after.Bonds}");
return 0;

static async Task<int> AppUpdate(string imagePath)
{
    var folder = Path.Combine(Path.GetTempPath(), "twinput-dongleflash-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    File.Copy(imagePath, Path.Combine(folder, Path.GetFileName(imagePath)));
    var start = DateTime.UtcNow;
    void Log(string m) => Console.WriteLine($"{(DateTime.UtcNow - start).TotalSeconds,6:F1}s {m}");
    await using var link = new DonglePhoneLink(new SerialDongleTransport(), new DongleLinkOptions { FirmwareFolder = folder, Log = Log });
    link.DongleFirmwareChanged += f => Log("firmware: " + (f?.ToString() ?? "none"));
    await link.StartAsync(CancellationToken.None);
    for (int i = 0; i < 100 && link.LastStatus == null; i++) await Task.Delay(100);
    if (link.LastStatus is not { } before) { Console.Error.WriteLine("no Twinput dongle found"); return 3; }
    Log($"before: {link.Port} fw={before.Firmware} bonds={before.Bonds} ble={before.Ble} state={link.State}");
    int last = -1;
    var progress = new InlineProgress(p => { int pct = (int)(p * 100); if (pct / 10 != last / 10) Log($"  {pct}%"); last = pct; });
    bool ok = await link.UpdateDongleFirmwareAsync(progress, CancellationToken.None);
    Log($"update returned {ok}" + (link.LastUpdateError is { } e ? " (" + e + ")" : ""));
    if (!ok) return 5;
    for (int i = 0; i < 300 && link.State != PhoneLinkState.Ready; i++) await Task.Delay(100);
    var after = link.LastStatus;
    Log($"after: {link.Port} fw={after?.Firmware} bonds={after?.Bonds} ble={after?.Ble} state={link.State}");
    try { Directory.Delete(folder, true); } catch { }
    return link.State == PhoneLinkState.Ready ? 0 : 6;
}

static int Usage(string error)
{
    Console.Error.WriteLine(error);
    Console.Error.WriteLine("usage: Twinput.DongleFlash --port COMn [--image Twinput-Dongle-x.y.z.bin] [--erase-all] [--force]");
    return 1;
}

static DongleStatus? Probe(string port)
{
    try
    {
        using var c = new SerialDongleTransport().Open(port);
        for (int i = 0; i < 3; i++)
        {
            c.WriteLine(DongleProtocol.StatusCommand);
            var until = DateTime.UtcNow.AddMilliseconds(400);
            while (DateTime.UtcNow < until)
                if (c.ReadLine(TimeSpan.FromMilliseconds(100)) is { } line && DongleProtocol.ParseStatus(line) is { } s)
                {
                    // Right after boot the Bluetooth stack is still starting and bonds reads 0: wait until it is up.
                    if (s.Ble != DongleBle.Off || i == 2) return s;
                    Thread.Sleep(1000);
                    break;
                }
        }
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
    {
        Console.WriteLine($"{port}: {ex.Message}");
    }
    return null;
}

static DongleStatus? WaitForStatus(string port, TimeSpan time)
{
    var until = DateTime.UtcNow + time;
    while (DateTime.UtcNow < until)
    {
        Thread.Sleep(1000);
        if (Probe(port) is { } s) return s;
    }
    return null;
}

internal sealed class InlineProgress(Action<double> report) : IProgress<double>
{
    public void Report(double value) => report(value);
}
