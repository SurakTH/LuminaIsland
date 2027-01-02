using System.Runtime.InteropServices;

namespace LuminaIsland.Services;

public sealed class CoreAudioService : IDisposable
{
    private IMMDeviceEnumerator? _enumerator;
    private IMMDevice? _device;
    private IAudioEndpointVolume? _volume;
    private IAudioMeterInformation? _meter;
    private DateTime _lastRefresh = DateTime.MinValue;

    public CoreAudioService()
    {
        TryInitialize();
    }

    private void TryInitialize()
    {
        try
        {
            ReleaseComObjects();
            var enumeratorType = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            if (enumeratorType == null) return;

            _enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(enumeratorType);
            if (_enumerator == null) return;

            // eRender = 0, eMultimedia = 1
            int hr = _enumerator.GetDefaultAudioEndpoint(0, 1, out _device);
            if (hr != 0 || _device == null) return;

            Guid iidVolume = typeof(IAudioEndpointVolume).GUID;
            _device.Activate(ref iidVolume, 0x17, IntPtr.Zero, out object volObj);
            _volume = volObj as IAudioEndpointVolume;

            Guid iidMeter = typeof(IAudioMeterInformation).GUID;
            _device.Activate(ref iidMeter, 0x17, IntPtr.Zero, out object meterObj);
            _meter = meterObj as IAudioMeterInformation;

            _lastRefresh = DateTime.UtcNow;
        }
        catch
        {
            ReleaseComObjects();
        }
    }

    public void ForceRefreshEndpoint()
    {
        TryInitialize();
    }

    private void EnsureReady()
    {
        if (_volume == null || _meter == null || (DateTime.UtcNow - _lastRefresh).TotalSeconds > 10)
        {
            TryInitialize();
        }
    }

    public float GetPeakValue()
    {
        try
        {
            if (_meter == null) EnsureReady();
            if (_meter != null && _meter.GetPeakValue(out float peak) == 0)
            {
                return Math.Clamp(peak, 0f, 1f);
            }
        }
        catch
        {
            TryInitialize();
        }
        return 0f;
    }

    public float GetMasterVolume()
    {
        try
        {
            if (_volume == null) EnsureReady();
            if (_volume != null && _volume.GetMasterVolumeLevelScalar(out float level) == 0)
            {
                return Math.Clamp(level, 0f, 1f);
            }
        }
        catch
        {
            TryInitialize();
        }
        return 0.5f;
    }

    public void SetMasterVolume(float level)
    {
        try
        {
            if (_volume == null) EnsureReady();
            _volume?.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), Guid.Empty);
        }
        catch
        {
            TryInitialize();
        }
    }

    public bool GetMute()
    {
        try
        {
            if (_volume == null) EnsureReady();
            if (_volume != null && _volume.GetMute(out bool muted) == 0)
            {
                return muted;
            }
        }
        catch
        {
            TryInitialize();
        }
        return false;
    }

    public void SetMute(bool muted)
    {
        try
        {
            if (_volume == null) EnsureReady();
            _volume?.SetMute(muted, Guid.Empty);
        }
        catch
        {
            TryInitialize();
        }
    }

    private void ReleaseComObjects()
    {
        if (_meter != null) { Marshal.ReleaseComObject(_meter); _meter = null; }
        if (_volume != null) { Marshal.ReleaseComObject(_volume); _volume = null; }
        if (_device != null) { Marshal.ReleaseComObject(_device); _device = null; }
        if (_enumerator != null) { Marshal.ReleaseComObject(_enumerator); _enumerator = null; }
    }

    public void Dispose()
    {
        ReleaseComObjects();
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IntPtr ppDevices);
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
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int GetChannelCount(out uint pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, Guid pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, Guid pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, Guid pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, Guid pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, Guid pguidEventContext);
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
