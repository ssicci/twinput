using System.IO.Ports;

namespace Twinput.Phone.Dongle.Flash;

/// <summary>A serial port used for flashing: raw bytes plus the DTR/RTS lines (the reset into the ROM bootloader).</summary>
public interface IFlashSerial : IDisposable
{
    void SetDtr(bool on);
    void SetRts(bool on);
    void Write(byte[] data);

    /// <summary>Reads what is available (at least one byte), waiting up to <paramref name="timeoutMs"/>; 0 on timeout.</summary>
    int Read(byte[] buffer, int timeoutMs);

    void DiscardInput();
}

/// <summary>The real port (System.IO.Ports). Opened with DTR and RTS off, like the normal dongle connection.</summary>
public sealed class SerialFlashPort : IFlashSerial
{
    private readonly SerialPort _port;

    public SerialFlashPort(string name)
    {
        _port = new SerialPort(name, 115200)
        {
            DtrEnable = false,
            RtsEnable = false,
            Handshake = Handshake.None,
            WriteTimeout = 3000,
            ReadBufferSize = 64 * 1024,
        };
        _port.Open();
    }

    public void SetDtr(bool on) => Wrap(() => _port.DtrEnable = on);

    // Windows applies a DTR change only together with an RTS update (esptool's note), so RTS is always set after DTR.
    public void SetRts(bool on) => Wrap(() => _port.RtsEnable = on);

    public void Write(byte[] data) => Wrap(() => _port.Write(data, 0, data.Length));

    public int Read(byte[] buffer, int timeoutMs)
    {
        try
        {
            _port.ReadTimeout = Math.Max(1, timeoutMs);
            return _port.Read(buffer, 0, buffer.Length);
        }
        catch (TimeoutException) { return 0; }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
        {
            throw new IOException("port read failed: " + ex.Message, ex);
        }
    }

    public void DiscardInput() => Wrap(() => _port.DiscardInBuffer());

    private static void Wrap(Action a)
    {
        try { a(); }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or TimeoutException)
        {
            throw new IOException("port failed: " + ex.Message, ex);
        }
    }

    public void Dispose()
    {
        try { _port.Dispose(); } catch { /* the device may be gone */ }
    }
}
