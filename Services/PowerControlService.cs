using System.Runtime.InteropServices;

namespace LuminaIsland.Services;

public sealed class PowerControlService : IDisposable
{
    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    public bool IsKeepAwakeEnabled { get; private set; }

    public void SetKeepAwake(bool enabled)
    {
        IsKeepAwakeEnabled = enabled;
        try
        {
            SetThreadExecutionState(enabled
                ? (ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED)
                : ES_CONTINUOUS);
        }
        catch { }
    }

    public bool ToggleKeepAwake()
    {
        SetKeepAwake(!IsKeepAwakeEnabled);
        return IsKeepAwakeEnabled;
    }

    public void SleepPc()
    {
        // Release keep-awake before suspending so Windows sleeps cleanly
        if (IsKeepAwakeEnabled) SetKeepAwake(false);
        try
        {
            SetSuspendState(false, false, false);
        }
        catch { }
    }

    public void Dispose()
    {
        if (IsKeepAwakeEnabled)
        {
            SetKeepAwake(false);
        }
    }
}
