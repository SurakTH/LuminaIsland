using System.IO;
using System.Text.Json;

namespace LuminaIsland.Services;

public sealed class ScratchpadStorageService
{
    private readonly string _dir;
    private readonly string _scratchPath;
    private readonly string _swatchesPath;

    public ScratchpadStorageService()
    {
        _dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LuminaIsland");
        _scratchPath = Path.Combine(_dir, "scratchpad.txt");
        _swatchesPath = Path.Combine(_dir, "swatches.json");
    }

    public string LoadScratchpad()
    {
        try
        {
            return File.Exists(_scratchPath) ? File.ReadAllText(_scratchPath) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public void SaveScratchpad(string text)
    {
        try
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllText(_scratchPath, text ?? string.Empty);
        }
        catch { /* ignore IO errors */ }
    }

    public List<string> LoadSwatches()
    {
        try
        {
            if (File.Exists(_swatchesPath))
            {
                string json = File.ReadAllText(_swatchesPath);
                var list = JsonSerializer.Deserialize<List<string>>(json);
                if (list is { Count: > 0 }) return list;
            }
        }
        catch { /* ignore */ }

        // Default tasteful monochrome & neutral palette
        return ["#FAFAFA", "#A1A1AA", "#3F3F46", "#18181B", "#34D399", "#F59E0B"];
    }

    public void SaveSwatches(IEnumerable<string> hexCodes)
    {
        try
        {
            Directory.CreateDirectory(_dir);
            string json = JsonSerializer.Serialize(hexCodes.Take(6).ToList());
            File.WriteAllText(_swatchesPath, json);
        }
        catch { /* ignore */ }
    }
}
