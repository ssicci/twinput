namespace Twinput.Phone.Dongle.Flash;

/// <summary>
/// Writes a <see cref="DongleFirmwareImage"/> to a dongle through its ROM bootloader: reset into download mode, SYNC,
/// chip check, SPI attach, each region compressed with an MD5 check, then a reset into the new firmware.
/// The ROM bootloader cannot be overwritten, so a failed or cancelled write is simply retried from the start.
/// The caller makes sure nothing else has the port open.
/// </summary>
public sealed class DongleFlasher(Func<string, IFlashSerial> open, Action<string>? log = null, Action<int>? sleep = null)
{
    /// <summary>How long opening the port may keep failing (the normal connection may still be closing it).</summary>
    public TimeSpan OpenRetryTime { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Reset + SYNC rounds before giving up on reaching the ROM loader.</summary>
    public int ConnectAttempts { get; init; } = 3;

    private void Log(string m) => log?.Invoke("[flash] " + m);

    /// <summary>
    /// Writes the image. <paramref name="eraseAll"/> erases the whole flash first (developer tool, blank boards: this
    /// also erases the pairings). Throws <see cref="IOException"/> (or <see cref="EspRomException"/>) on failure and
    /// <see cref="OperationCanceledException"/> when cancelled; in both cases the chip is reset (the old or partial
    /// firmware then fails to start, and a new attempt reaches the ROM loader again). The board's chip must be the one
    /// the image is built for, so an ESP32-S3 image is never written to an ESP32-C3 or the other way round.
    /// </summary>
    public void Write(string portName, DongleFirmwareImage image, IProgress<double>? progress, CancellationToken ct, bool eraseAll = false)
    {
        using var port = OpenWithRetry(portName, ct);
        var rom = new EspRomLoader(port, log);
        bool inLoader = false;
        try
        {
            progress?.Report(0);
            for (int attempt = 1; !inLoader; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                rom.ResetIntoBootloader(sleep);
                inLoader = rom.TrySync();
                if (!inLoader)
                {
                    Log($"no answer from the ROM loader (attempt {attempt})");
                    if (attempt >= ConnectAttempts) throw new EspRomException("the dongle did not enter its bootloader");
                }
            }
            Log("ROM loader connected");
            Log($"chip {rom.Prepare(image.FlashSize, image.Chip).DisplayName()}");
            if (eraseAll)
            {
                Log($"erasing all {image.FlashSize / 1024} KB");
                rom.Erase(0, image.FlashSize);
            }
            long total = image.Regions.Sum(r => (long)r.Length), before = 0;
            foreach (var (offset, length) in image.Regions)
            {
                long done = before;
                rom.WriteRegion(offset, image.Data.AsSpan(offset, length), n => progress?.Report(0.99 * (done + n) / total), ct);
                before += length;
            }
            rom.HardReset(sleep);
            inLoader = false;
            progress?.Report(1);
            Log("done, dongle restarting");
        }
        finally
        {
            if (inLoader)
            {
                // Leave download mode so the dongle is not left waiting there; a retry resets into it again.
                try { rom.HardReset(sleep); } catch (Exception ex) { Log("reset after failure: " + ex.Message); }
            }
        }
    }

    private IFlashSerial OpenWithRetry(string portName, CancellationToken ct)
    {
        var until = DateTime.UtcNow + OpenRetryTime;
        while (true)
        {
            try { return open(portName); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && DateTime.UtcNow < until)
            {
                ct.WaitHandle.WaitOne(200);
                ct.ThrowIfCancellationRequested();
            }
        }
    }
}
