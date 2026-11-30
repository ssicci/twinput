using System.Text.Json;

namespace Twinput.Phone.Dongle;

/// <summary>
/// Remembers the phone's pointer screen size and cursor gain learned over USB/adb, so the dongle link (which cannot ask
/// the phone) can use them later, also when no cable is connected.
/// </summary>
public sealed class PhoneScreenStore(string? path = null)
{
    public sealed record Entry(int Width, int Height, double? Gain);

    public string Path { get; } = path ?? System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Twinput", "phone-screen.json");

    public Entry? Load()
    {
        try
        {
            if (!File.Exists(Path)) return null;
            var e = JsonSerializer.Deserialize<Entry>(File.ReadAllText(Path));
            return e is { Width: > 0, Height: > 0 } ? e : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(Entry entry)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path, JsonSerializer.Serialize(entry));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
    }
}
