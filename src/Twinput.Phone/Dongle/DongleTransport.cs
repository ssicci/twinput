using System.IO.Ports;
using System.Text;
using Microsoft.Win32;

namespace Twinput.Phone.Dongle;

/// <summary>Finds and opens dongle serial ports. Replaced by a fake in tests.</summary>
public interface IDongleTransport
{
    /// <summary>COM port names of the dongles that are plugged in now (may be empty).</summary>
    IReadOnlyList<string> FindPorts();

    /// <summary>Opens a port. Throws when it cannot be opened.</summary>
    IDongleConnection Open(string port);
}

/// <summary>An open dongle port. One thread reads; writes may come from another thread.</summary>
public interface IDongleConnection : IDisposable
{
    /// <summary>Writes one line (the newline is added). Throws <see cref="IOException"/> when the port is gone.</summary>
    void WriteLine(string line);

    /// <summary>Reads one line; null on timeout. Throws <see cref="IOException"/> when the port is gone.</summary>
    string? ReadLine(TimeSpan timeout);
}

/// <summary>The real transport: USB serial ports with the ESP32-S3's USB vendor id (303A).</summary>
public sealed class SerialDongleTransport : IDongleTransport
{
    /// <summary>Espressif's USB vendor id. The ESP32-S3's built-in USB Serial/JTAG port uses it.</summary>
    public const string VendorId = "303A";

    public IReadOnlyList<string> FindPorts()
    {
        if (!OperatingSystem.IsWindows()) return [];
        try
        {
            // Ports present now (SERIALCOMM lists only attached devices), intersected with the USB devices of our vendor.
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var comm = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM"))
            {
                if (comm == null) return [];
                foreach (var name in comm.GetValueNames())
                    if (comm.GetValue(name) is string port) present.Add(port);
            }

            var found = new List<string>();
            using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            if (usb == null) return [];
            foreach (var dev in usb.GetSubKeyNames())
            {
                if (!dev.StartsWith("VID_" + VendorId, StringComparison.OrdinalIgnoreCase)) continue;
                using var devKey = usb.OpenSubKey(dev);
                if (devKey == null) continue;
                foreach (var inst in devKey.GetSubKeyNames())
                {
                    using var p = devKey.OpenSubKey(inst + @"\Device Parameters");
                    if (p?.GetValue("PortName") is string port && present.Contains(port) && !found.Contains(port))
                        found.Add(port);
                }
            }
            found.Sort(StringComparer.OrdinalIgnoreCase);
            return found;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    public IDongleConnection Open(string port) => new SerialDongleConnection(port);

    private sealed class SerialDongleConnection : IDongleConnection
    {
        private readonly SerialPort _port;
        private readonly object _writeLock = new();

        public SerialDongleConnection(string name)
        {
            _port = new SerialPort(name, 115200)
            {
                // DTR/RTS must stay off: the USB Serial/JTAG controller treats them as esptool's reset lines,
                // and asserting them reboots the dongle (dropping the phone's Bluetooth link).
                DtrEnable = false,
                RtsEnable = false,
                Handshake = Handshake.None,
                NewLine = "\n",
                Encoding = Encoding.ASCII,
                WriteTimeout = 500,
            };
            _port.Open();
            _port.DiscardInBuffer();
        }

        public void WriteLine(string line)
        {
            lock (_writeLock)
            {
                try { _port.Write(line + "\n"); }
                catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or UnauthorizedAccessException)
                {
                    throw new IOException("dongle write failed: " + ex.Message, ex);
                }
            }
        }

        public string? ReadLine(TimeSpan timeout)
        {
            _port.ReadTimeout = Math.Max(1, (int)timeout.TotalMilliseconds);
            try
            {
                return _port.ReadLine().TrimEnd('\r');
            }
            catch (TimeoutException)
            {
                return null;
            }
            catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
            {
                throw new IOException("dongle read failed: " + ex.Message, ex);
            }
        }

        public void Dispose()
        {
            try { _port.Dispose(); } catch { /* the device may already be gone */ }
        }
    }
}
