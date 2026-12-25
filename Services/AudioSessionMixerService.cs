using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media;

namespace LuminaIsland.Services;

public sealed record AppAudioSnapshot(
    string AppKey,
    string DisplayName,
    ImageSource? Icon,
    double VolumePercent,
    bool IsMuted,
    double PeakLevel,
    bool IsActive);

public sealed class AudioSessionMixerService : IDisposable
{
    private readonly Dictionary<string, ImageSource?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public List<AppAudioSnapshot> CaptureSessions()
    {
        if (_disposed) return [];

        var grouped = new Dictionary<string, MutableGroup>(StringComparer.OrdinalIgnoreCase);

        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioSessionManager2? manager = null;
        IAudioSessionEnumerator? sessionEnum = null;

        try
        {
            var enumType = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            if (enumType == null) return [];

            enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(enumType);
            if (enumerator == null || enumerator.GetDefaultAudioEndpoint(0, 1, out device) != 0 || device == null)
                return [];

            Guid iidMgr = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref iidMgr, 0x17, IntPtr.Zero, out object mgrObj) != 0)
                return [];

            manager = mgrObj as IAudioSessionManager2;
            if (manager == null || manager.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null)
                return [];

            if (sessionEnum.GetCount(out int count) != 0 || count <= 0)
                return [];

            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctl = null;
                try
                {
                    if (sessionEnum.GetSession(i, out ctl) != 0 || ctl == null) continue;
                    if (ctl.GetState(out int state) != 0 || state == 2) continue; // 2 = Expired

                    var ctl2 = ctl as IAudioSessionControl2;
                    if (ctl2 == null) continue;

                    bool isSysSound = ctl2.IsSystemSoundsSession() == 0;
                    ctl2.GetProcessId(out uint pid);

                    // Skip System Sounds clutter unless desired
                    if (isSysSound || pid == 0) continue;

                    string appKey;
                    string displayName;
                    string? exePath = null;
                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        appKey = proc.ProcessName.ToLowerInvariant();
                        displayName = FormatFriendlyName(proc.ProcessName);
                        try { exePath = proc.MainModule?.FileName; } catch { }
                    }
                    catch
                    {
                        continue; // Process exited
                    }

                    // Skip self
                    if (appKey == "luminaisland") continue;

                    float vol = 1f;
                    bool muted = false;
                    if (ctl is ISimpleAudioVolume simpleVol)
                    {
                        simpleVol.GetMasterVolume(out vol);
                        simpleVol.GetMute(out muted);
                    }

                    float peak = 0f;
                    if (ctl is IAudioMeterInformation meter)
                    {
                        meter.GetPeakValue(out peak);
                    }

                    bool isActive = state == 1 || peak > 0.004f;
                    ImageSource? icon = GetCachedIcon(appKey, exePath);

                    if (!grouped.TryGetValue(appKey, out var grp))
                    {
                        grp = new MutableGroup(appKey, displayName, icon, vol * 100.0, muted, peak, isActive);
                        grouped[appKey] = grp;
                    }
                    else
                    {
                        grp.PeakLevel = Math.Max(grp.PeakLevel, peak);
                        grp.IsActive |= isActive;
                        if (isActive)
                        {
                            grp.VolumePercent = vol * 100.0;
                            grp.IsMuted = muted;
                        }
                        if (grp.Icon == null && icon != null) grp.Icon = icon;
                    }
                }
                catch { }
                finally
                {
                    if (ctl != null) Marshal.ReleaseComObject(ctl);
                }
            }
        }
        catch { }
        finally
        {
            if (sessionEnum != null) Marshal.ReleaseComObject(sessionEnum);
            if (manager != null) Marshal.ReleaseComObject(manager);
            if (device != null) Marshal.ReleaseComObject(device);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }

        return grouped.Values
            .OrderByDescending(g => g.IsActive)
            .ThenByDescending(g => g.PeakLevel)
            .ThenBy(g => g.DisplayName)
            .Select(g => new AppAudioSnapshot(g.AppKey, g.DisplayName, g.Icon, g.VolumePercent, g.IsMuted, g.PeakLevel, g.IsActive))
            .ToList();
    }

    public void SetAppVolume(string appKey, float scalar)
    {
        scalar = Math.Clamp(scalar, 0f, 1f);
        ForEachMatchingSession(appKey, simpleVol =>
        {
            var ctx = Guid.Empty;
            simpleVol.SetMute(false, ref ctx);
            simpleVol.SetMasterVolume(scalar, ref ctx);
        });
    }

    public void SetAppMute(string appKey, bool muted)
    {
        ForEachMatchingSession(appKey, simpleVol =>
        {
            var ctx = Guid.Empty;
            simpleVol.SetMute(muted, ref ctx);
        });
    }

    private void ForEachMatchingSession(string targetAppKey, Action<ISimpleAudioVolume> action)
    {
        if (_disposed) return;

        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioSessionManager2? manager = null;
        IAudioSessionEnumerator? sessionEnum = null;

        try
        {
            var enumType = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            if (enumType == null) return;
            enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(enumType);
            if (enumerator == null || enumerator.GetDefaultAudioEndpoint(0, 1, out device) != 0 || device == null) return;

            Guid iidMgr = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref iidMgr, 0x17, IntPtr.Zero, out object mgrObj) != 0) return;
            manager = mgrObj as IAudioSessionManager2;
            if (manager == null || manager.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null) return;
            if (sessionEnum.GetCount(out int count) != 0) return;

            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctl = null;
                try
                {
                    if (sessionEnum.GetSession(i, out ctl) != 0 || ctl == null) continue;
                    if (ctl is not IAudioSessionControl2 ctl2) continue;
                    ctl2.GetProcessId(out uint pid);
                    if (pid == 0) continue;

                    string key;
                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        key = proc.ProcessName.ToLowerInvariant();
                    }
                    catch { continue; }

                    if (string.Equals(key, targetAppKey, StringComparison.OrdinalIgnoreCase) && ctl is ISimpleAudioVolume simpleVol)
                    {
                        action(simpleVol);
                    }
                }
                catch { }
                finally
                {
                    if (ctl != null) Marshal.ReleaseComObject(ctl);
                }
            }
        }
        catch { }
        finally
        {
            if (sessionEnum != null) Marshal.ReleaseComObject(sessionEnum);
            if (manager != null) Marshal.ReleaseComObject(manager);
            if (device != null) Marshal.ReleaseComObject(device);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }
    }

    private ImageSource? GetCachedIcon(string appKey, string? exePath)
    {
        if (_iconCache.TryGetValue(appKey, out var cached)) return cached;
        if (string.IsNullOrEmpty(exePath)) return null;
        var icon = NativeInterop.ExtractFileIcon(exePath);
        _iconCache[appKey] = icon;
        return icon;
    }

    private static string FormatFriendlyName(string procName)
    {
        return procName.ToLowerInvariant() switch
        {
            "chrome" => "Chrome",
            "msedge" => "Edge",
            "firefox" => "Firefox",
            "brave" => "Brave",
            "spotify" => "Spotify",
            "discord" => "Discord",
            "vlc" => "VLC",
            "applemusic" => "Apple Music",
            "microsoft.media.player" => "Media Player",
            "obs64" => "OBS Studio",
            "steamwebhelper" => "Steam",
            _ => procName.Length > 0 ? char.ToUpperInvariant(procName[0]) + procName[1..] : procName
        };
    }

    public void Dispose()
    {
        _disposed = true;
        _iconCache.Clear();
    }

    private sealed class MutableGroup(string appKey, string displayName, ImageSource? icon, double volumePercent, bool isMuted, double peakLevel, bool isActive)
    {
        public string AppKey { get; } = appKey;
        public string DisplayName { get; } = displayName;
        public ImageSource? Icon { get; set; } = icon;
        public double VolumePercent { get; set; } = volumePercent;
        public bool IsMuted { get; set; } = isMuted;
        public double PeakLevel { get; set; } = peakLevel;
        public bool IsActive { get; set; } = isActive;
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport]
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr AudioSessionGuid, int StreamFlags, out IntPtr SessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr AudioSessionGuid, int StreamFlags, out IntPtr AudioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        [PreserveSig] int RegisterSessionNotification(IntPtr SessionNotification);
        [PreserveSig] int UnregisterSessionNotification(IntPtr SessionNotification);
        [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionID, IntPtr duckNotification);
        [PreserveSig] int UnregisterDuckNotification(IntPtr duckNotification);
    }

    [ComImport]
    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int SessionCount);
        [PreserveSig] int GetSession(int SessionCount, out IAudioSessionControl Session);
    }

    [ComImport]
    [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
    }

    [ComImport]
    [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetProcessId(out uint pRetVal);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport]
    [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float fLevel, ref Guid EventContext);
        [PreserveSig] int GetMasterVolume(out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid EventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [ComImport]
    [Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float pfPeak);
    }
}
