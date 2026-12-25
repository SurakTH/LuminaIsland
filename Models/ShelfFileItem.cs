using System.IO;
using System.Windows.Media;

namespace LuminaIsland.Models;

public sealed class ShelfFileItem
{
    public string FullPath { get; }
    public string FileName { get; }
    public string SizeDisplay { get; }
    public string TypeBadge { get; }
    public bool IsDirectory { get; }
    public ImageSource? Icon { get; }

    public ShelfFileItem(string path)
    {
        FullPath = path;
        IsDirectory = Directory.Exists(path);
        FileName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(FileName)) FileName = path;

        if (IsDirectory)
        {
            SizeDisplay = "Folder";
            TypeBadge = "DIR";
        }
        else
        {
            var fi = new FileInfo(path);
            SizeDisplay = fi.Exists ? FormatBytes(fi.Length) : "—";
            string ext = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            TypeBadge = string.IsNullOrEmpty(ext) ? "FILE" : (ext.Length > 4 ? ext[..4] : ext);
            Icon = Services.NativeInterop.ExtractFileIcon(path);
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.#} {units[unit]}";
    }
}
