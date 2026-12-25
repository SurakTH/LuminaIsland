using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace LuminaIsland.Services;

public sealed record MonitorInfo(
    string DeviceName,
    bool IsPrimary,
    int PhysLeft,
    int PhysTop,
    int PhysWidth,
    int PhysHeight,
    uint DpiX,
    uint DpiY)
{
    public double ScaleX => DpiX / 96.0;
    public double ScaleY => DpiY / 96.0;
    public double DipWidth => PhysWidth / ScaleX;
    public double DipHeight => PhysHeight / ScaleY;
}

public sealed record PhysicalRect(int Left, int Top, int Width, int Height);

public sealed class IslandSettings
{
    public string? PreferredMonitorDevice { get; set; }
    public string ThemeMode { get; set; } = "Album";
}

public sealed class DisplayLayoutService
{
    public const double HostDipWidth = 796;
    public const double HostDipHeight = 416;

    private readonly string _settingsPath;

    public DisplayLayoutService()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LuminaIsland");
        _settingsPath = Path.Combine(dir, "settings.json");
    }

    public List<MonitorInfo> GetAllMonitors()
    {
        var list = new List<MonitorInfo>();
        NativeInterop.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref NativeInterop.RECT _, IntPtr _) =>
        {
            var mi = new NativeInterop.MONITORINFOEX
            {
                cbSize = Marshal.SizeOf<NativeInterop.MONITORINFOEX>()
            };
            if (NativeInterop.GetMonitorInfo(hMon, ref mi))
            {
                var (dx, dy) = NativeInterop.QueryMonitorDpi(hMon);
                int w = mi.rcMonitor.Right - mi.rcMonitor.Left;
                int h = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
                list.Add(new MonitorInfo(mi.szDevice, mi.IsPrimary, mi.rcMonitor.Left, mi.rcMonitor.Top, w, h, dx, dy));
            }
            return true;
        }, IntPtr.Zero);

        return list.OrderByDescending(m => m.IsPrimary).ThenBy(m => m.DeviceName).ToList();
    }

    public static (double DipWidth, double DipHeight, double CornerRadius) GetCollapsedPillDipSize(bool hasExtraBadge)
    {
        return (hasExtraBadge ? 442 : 388, 40, 20);
    }

    public static (double DipWidth, double DipHeight, double CornerRadius) GetExpandedCardDipSize(MonitorInfo m)
    {
        double w = Math.Round(Math.Clamp(m.DipWidth * 0.36, 676, 716));
        return (w, 342, 30);
    }

    public static PhysicalRect ComputeHostPhysicalRect(MonitorInfo m, double hostDipW = HostDipWidth, double hostDipH = HostDipHeight)
    {
        int pw = (int)Math.Round(hostDipW * m.ScaleX);
        int ph = (int)Math.Round(hostDipH * m.ScaleY);
        int left = m.PhysLeft + (m.PhysWidth - pw) / 2;
        return new PhysicalRect(left, m.PhysTop, pw, ph);
    }

    public IslandSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath);
                var s = JsonSerializer.Deserialize<IslandSettings>(json);
                if (s != null) return s;
            }
        }
        catch { }
        return new IslandSettings();
    }

    public void SaveSettings(IslandSettings settings)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_settingsPath, json);
        }
        catch { }
    }
}
