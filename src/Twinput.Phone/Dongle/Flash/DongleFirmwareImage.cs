using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace Twinput.Phone.Dongle.Flash;

/// <summary>
/// A dongle firmware image as CI builds it: esptool's merge_bin of bootloader, partition table and app, starting at
/// flash address 0x0 (file name <c>Twinput-Dongle-&lt;version&gt;.bin</c> for the ESP32-S3,
/// <c>Twinput-Dongle-C3-&lt;version&gt;.bin</c> for the ESP32-C3). Writing it skips every data partition of its
/// partition table (NVS holds the phone pairings, phy_init the radio calibration), so an update keeps the pairings.
/// </summary>
public sealed partial class DongleFirmwareImage
{
    public const int PartitionTableOffset = 0x8000;
    private const int PartitionTableSize = 0x1000;

    /// <summary>The image file.</summary>
    public string? Path { get; private init; }

    /// <summary>The firmware version from the file name, or null.</summary>
    public string? Version { get; private init; }

    public byte[] Data { get; }

    /// <summary>The chip the image is built for (the chip id in the bootloader's image header).</summary>
    public DongleChip Chip { get; }

    /// <summary>Flash ranges to write, in address order (the image minus the data partitions).</summary>
    public IReadOnlyList<(int Offset, int Length)> Regions { get; }

    /// <summary>Flash size from the bootloader header (bytes), used for the ROM's SPI parameters.</summary>
    public int FlashSize { get; }

    public IReadOnlyList<Partition> Partitions { get; }

    public sealed record Partition(string Label, int Type, int SubType, int Offset, int Size);

    /// <summary>Parses and checks an image; throws <see cref="InvalidDataException"/> when it is not one.</summary>
    public DongleFirmwareImage(byte[] data)
    {
        Data = data;
        if (data.Length < PartitionTableOffset + PartitionTableSize || data[0] != 0xE9)
            throw new InvalidDataException("not a merged dongle image (no bootloader at 0x0)");
        ushort chipId = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12));
        Chip = DongleChips.FromImageChipId(chipId) ?? throw new InvalidDataException($"image for an unsupported chip (chip id {chipId})");
        Partitions = ParsePartitions(data);
        var apps = Partitions.Where(p => p.Type == 0).ToList();
        if (apps.Count == 0) throw new InvalidDataException("the partition table has no app partition");
        if (apps[0].Offset >= data.Length || data[apps[0].Offset] != 0xE9)
            throw new InvalidDataException("no app image at the app partition");
        FlashSize = (data[3] >> 4) switch { 0 => 1, 1 => 2, 2 => 4, 3 => 8, 4 => 16, 5 => 32, 6 => 64, 7 => 128, _ => 4 } * 1024 * 1024;
        Regions = ComputeRegions(data.Length, Partitions.Where(p => p.Type == 1).Select(p => (p.Offset, p.Size)));
    }

    /// <summary>Loads an image file; the version comes from its name.</summary>
    public static DongleFirmwareImage Load(string path)
        => new(File.ReadAllBytes(path)) { Path = path, Version = VersionFromName(System.IO.Path.GetFileName(path)) };

    /// <summary>"Twinput-Dongle-0.4.1.bin" → "0.4.1", "Twinput-Dongle-C3-0.6.0.bin" → "0.6.0".</summary>
    public static string? VersionFromName(string fileName)
        => NameRegex().Match(fileName) is { Success: true } m ? m.Groups[2].Value : null;

    /// <summary>The chip a file name is for (no chip tag: ESP32-S3), or null when it is not an image name.</summary>
    public static DongleChip? ChipFromName(string fileName)
        => NameRegex().Match(fileName) is { Success: true } m ? (m.Groups[1].Success ? DongleChip.Esp32C3 : DongleChip.Esp32S3) : null;

    /// <summary>The highest-version image for <paramref name="chip"/> in a folder, or null.</summary>
    public static string? FindNewest(string? folder, DongleChip chip = DongleChip.Esp32S3)
    {
        if (folder == null || !Directory.Exists(folder)) return null;
        return Directory.GetFiles(folder, "Twinput-Dongle-*.bin")
            .Where(f => ChipFromName(System.IO.Path.GetFileName(f)) == chip)
            .Select(f => (File: f, V: System.Version.TryParse(VersionFromName(System.IO.Path.GetFileName(f)), out var v) ? v : null))
            .Where(x => x.V != null)
            .OrderByDescending(x => x.V)
            .Select(x => x.File)
            .FirstOrDefault();
    }

    /// <summary>True when <paramref name="bundled"/> is a higher version than <paramref name="installed"/>.</summary>
    public static bool IsNewer(string? bundled, string? installed)
        => System.Version.TryParse(bundled, out var b) && System.Version.TryParse(installed, out var i) && b > i;

    internal static List<Partition> ParsePartitions(byte[] data)
    {
        var list = new List<Partition>();
        for (int i = PartitionTableOffset; i + 32 <= PartitionTableOffset + PartitionTableSize; i += 32)
        {
            var e = data.AsSpan(i, 32);
            if (e[0] != 0xAA || e[1] != 0x50) break; // 0xFFFF ends the table; 0xEBEB is its MD5 entry
            int offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(e[4..]);
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(e[8..]);
            string label = System.Text.Encoding.ASCII.GetString(e.Slice(12, 16)).TrimEnd('\0');
            list.Add(new Partition(label, e[2], e[3], offset, size));
        }
        if (list.Count == 0) throw new InvalidDataException("no partition table at 0x8000");
        return list;
    }

    /// <summary>[0, length) minus the skipped ranges, as sorted, non-empty ranges.</summary>
    internal static List<(int Offset, int Length)> ComputeRegions(int length, IEnumerable<(int Offset, int Size)> skip)
    {
        var regions = new List<(int, int)>();
        int pos = 0;
        foreach (var (off, size) in skip.OrderBy(s => s.Offset))
        {
            int start = Math.Min(off, length), end = Math.Min(off + size, length);
            if (start > pos) regions.Add((pos, start - pos));
            pos = Math.Max(pos, end);
        }
        if (pos < length) regions.Add((pos, length - pos));
        return regions;
    }

    [GeneratedRegex(@"^Twinput-Dongle-(C3-)?(\d+\.\d+\.\d+)\.bin$", RegexOptions.IgnoreCase)]
    private static partial Regex NameRegex();
}
