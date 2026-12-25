using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace LuminaIsland.Services;

public record SystemSnapshot(
    double CpuPercent,
    double[] CpuHistory,
    double RamPercent,
    double RamUsedGb,
    double RamTotalGb,
    double NetDownBytesPerSec,
    double NetUpBytesPerSec,
    double DiskFreeGb,
    double DiskTotalGb,
    double DiskUsedPercent,
    bool HasBattery,
    int BatteryPercent,
    bool IsCharging,
    TimeSpan Uptime);

public sealed class SystemMonitorService
{
    private const int HistoryLength = 24;

    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasPrevCpu;

    private long _prevRx;
    private long _prevTx;
    private DateTime _prevNetTime = DateTime.MinValue;
    private readonly double[] _cpuHistory = new double[HistoryLength];

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
        public readonly ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    public SystemSnapshot Capture()
    {
        double cpu = ReadCpuPercent();
        Array.Copy(_cpuHistory, 1, _cpuHistory, 0, HistoryLength - 1);
        _cpuHistory[HistoryLength - 1] = cpu;

        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        double ramPct = 0, ramUsed = 0, ramTotal = 0;
        if (GlobalMemoryStatusEx(ref mem))
        {
            ramPct = mem.dwMemoryLoad;
            ramTotal = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
            ramUsed = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
        }

        var (downRate, upRate) = ReadNetworkThroughput();
        var (diskFree, diskTotal, diskUsedPct) = ReadSystemDisk();

        bool hasBattery = false;
        int batteryPct = 100;
        bool isCharging = true;
        if (GetSystemPowerStatus(out var pwr))
        {
            hasBattery = (pwr.BatteryFlag & 128) == 0 && pwr.BatteryLifePercent <= 100;
            if (hasBattery)
            {
                batteryPct = pwr.BatteryLifePercent;
                isCharging = pwr.ACLineStatus == 1;
            }
        }

        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        return new SystemSnapshot(
            cpu,
            (double[])_cpuHistory.Clone(),
            ramPct,
            ramUsed,
            ramTotal,
            downRate,
            upRate,
            diskFree,
            diskTotal,
            diskUsedPct,
            hasBattery,
            batteryPct,
            isCharging,
            uptime);
    }

    private double ReadCpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return 0;

        ulong curIdle = idle.ToUInt64();
        ulong curKernel = kernel.ToUInt64();
        ulong curUser = user.ToUInt64();

        if (!_hasPrevCpu)
        {
            _prevIdle = curIdle;
            _prevKernel = curKernel;
            _prevUser = curUser;
            _hasPrevCpu = true;
            return 0;
        }

        ulong idleDiff = curIdle - _prevIdle;
        ulong kernelDiff = curKernel - _prevKernel;
        ulong userDiff = curUser - _prevUser;

        _prevIdle = curIdle;
        _prevKernel = curKernel;
        _prevUser = curUser;

        ulong total = kernelDiff + userDiff;
        if (total == 0) return 0;

        double usage = (double)(total - idleDiff) * 100.0 / total;
        return Math.Clamp(usage, 0, 100);
    }

    private (double Down, double Up) ReadNetworkThroughput()
    {
        try
        {
            long rx = 0, tx = 0;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                var stats = ni.GetIPv4Statistics();
                rx += stats.BytesReceived;
                tx += stats.BytesSent;
            }

            var now = DateTime.UtcNow;
            if (_prevNetTime == DateTime.MinValue)
            {
                _prevRx = rx;
                _prevTx = tx;
                _prevNetTime = now;
                return (0, 0);
            }

            double sec = Math.Max(0.25, (now - _prevNetTime).TotalSeconds);
            double down = Math.Max(0, (rx - _prevRx) / sec);
            double up = Math.Max(0, (tx - _prevTx) / sec);

            _prevRx = rx;
            _prevTx = tx;
            _prevNetTime = now;
            return (down, up);
        }
        catch
        {
            return (0, 0);
        }
    }

    private static (double FreeGb, double TotalGb, double UsedPct) ReadSystemDisk()
    {
        try
        {
            var di = new DriveInfo("C");
            if (!di.IsReady) return (0, 0, 0);
            double total = di.TotalSize / (1024.0 * 1024.0 * 1024.0);
            double free = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
            double usedPct = total > 0 ? Math.Clamp((total - free) * 100.0 / total, 0, 100) : 0;
            return (free, total, usedPct);
        }
        catch
        {
            return (0, 0, 0);
        }
    }

    public static string FormatRate(double bytesPerSec)
    {
        if (bytesPerSec >= 1024 * 1024)
            return $"{bytesPerSec / (1024 * 1024):0.0} MB/s";
        if (bytesPerSec >= 1024)
            return $"{bytesPerSec / 1024:0} KB/s";
        return $"{bytesPerSec:0} B/s";
    }
}
