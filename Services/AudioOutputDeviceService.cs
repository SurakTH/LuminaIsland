using System.Runtime.InteropServices;

namespace LuminaIsland.Services;

public sealed record AudioOutputDeviceInfo(
    string Id,
    string FriendlyName,
    string ShortName,
    bool IsDefault);

/// <summary>
/// Pure C# Windows Core Audio output endpoint enumerator & 1-click default device switcher
/// using IMMDeviceEnumerator + CPolicyConfigClient (zero third-party dependencies).
/// </summary>
public sealed class AudioOutputDeviceService
{
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid ClsidPolicyConfigClient = new("870af99c-171d-4f9e-af0d-e63df40c2bc9");
    private static readonly PROPERTYKEY PkeyDeviceFriendlyName = new()
    {
        fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
        pid = 14
    };

    public List<AudioOutputDeviceInfo> GetActiveOutputDevices()
    {
        var result = new List<AudioOutputDeviceInfo>();
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        IMMDevice? defaultDev = null;

        try
        {
            var enumType = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (enumType == null) return result;
            enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(enumType);
            if (enumerator == null) return result;

            string? defaultId = null;
            // eRender = 0, eMultimedia = 1
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out defaultDev) == 0 && defaultDev != null)
            {
                defaultDev.GetId(out defaultId);
            }

            // DEVICE_STATE_ACTIVE = 0x1
            if (enumerator.EnumAudioEndpoints(0, 0x1, out collection) != 0 || collection == null)
                return result;

            if (collection.GetCount(out uint count) != 0)
                return result;

            for (uint i = 0; i < count; i++)
            {
                IMMDevice? dev = null;
                IPropertyStore? props = null;
                try
                {
                    if (collection.Item(i, out dev) != 0 || dev == null) continue;
                    if (dev.GetId(out string id) != 0 || string.IsNullOrWhiteSpace(id)) continue;

                    string friendly = "Audio Output";
                    if (dev.OpenPropertyStore(0, out props) == 0 && props != null)
                    {
                        var key = PkeyDeviceFriendlyName;
                        if (props.GetValue(ref key, out PROPVARIANT pv) == 0)
                        {
                            try
                            {
                                // VT_LPWSTR = 31
                                if (pv.vt == 31 && pv.pwszVal != IntPtr.Zero)
                                {
                                    friendly = Marshal.PtrToStringUni(pv.pwszVal) ?? friendly;
                                }
                            }
                            finally
                            {
                                PropVariantClear(ref pv);
                            }
                        }
                    }

                    bool isDefault = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);
                    result.Add(new AudioOutputDeviceInfo(id, friendly, FormatShortName(friendly), isDefault));
                }
                catch { }
                finally
                {
                    if (props != null) Marshal.ReleaseComObject(props);
                    if (dev != null) Marshal.ReleaseComObject(dev);
                }
            }
        }
        catch { }
        finally
        {
            if (defaultDev != null) Marshal.ReleaseComObject(defaultDev);
            if (collection != null) Marshal.ReleaseComObject(collection);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }

        // Default device first, then alphabetical by friendly name
        return result
            .OrderByDescending(d => d.IsDefault)
            .ThenBy(d => d.FriendlyName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public bool SetDefaultOutputDevice(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;

        object? rawObj = null;
        try
        {
            var policyType = Type.GetTypeFromCLSID(ClsidPolicyConfigClient);
            if (policyType == null) return false;
            rawObj = Activator.CreateInstance(policyType);
            if (rawObj == null) return false;

            if (rawObj is IPolicyConfig policy)
            {
                // Apply across eConsole (0), eMultimedia (1), and eCommunications (2)
                int hr0 = policy.SetDefaultEndpoint(deviceId, 0);
                int hr1 = policy.SetDefaultEndpoint(deviceId, 1);
                int hr2 = policy.SetDefaultEndpoint(deviceId, 2);
                return hr0 == 0 || hr1 == 0 || hr2 == 0;
            }

            if (rawObj is IPolicyConfigVista vistaPolicy)
            {
                int hr0 = vistaPolicy.SetDefaultEndpoint(deviceId, 0);
                int hr1 = vistaPolicy.SetDefaultEndpoint(deviceId, 1);
                int hr2 = vistaPolicy.SetDefaultEndpoint(deviceId, 2);
                return hr0 == 0 || hr1 == 0 || hr2 == 0;
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (rawObj != null && Marshal.IsComObject(rawObj))
                Marshal.ReleaseComObject(rawObj);
        }
    }

    private static string FormatShortName(string friendlyName)
    {
        // E.g. "Speakers (Realtek(R) Audio)" -> "Realtek Audio"
        // E.g. "Q27G40E (2- NVIDIA High Definition Audio)" -> "Q27G40E"
        // E.g. "Speakers (USB Audio Device)" -> "USB Audio Device"
        if (string.IsNullOrWhiteSpace(friendlyName)) return "Output";

        int openIdx = friendlyName.IndexOf('(');
        if (openIdx > 0)
        {
            string prefix = friendlyName[..openIdx].Trim();
            string inside = friendlyName[(openIdx + 1)..].Trim().TrimEnd(')');

            bool genericPrefix =
                prefix.Equals("Speakers", StringComparison.OrdinalIgnoreCase) ||
                prefix.Equals("Headphones", StringComparison.OrdinalIgnoreCase) ||
                prefix.Equals("Headset Earphone", StringComparison.OrdinalIgnoreCase) ||
                prefix.Equals("Digital Audio (S/PDIF)", StringComparison.OrdinalIgnoreCase);

            string candidate = genericPrefix && !string.IsNullOrWhiteSpace(inside) ? inside : prefix;
            candidate = candidate.Replace("(R)", "", StringComparison.OrdinalIgnoreCase).Trim();
            return candidate.Length > 24 ? candidate[..23] + "…" : candidate;
        }

        string cleaned = friendlyName.Replace("(R)", "", StringComparison.OrdinalIgnoreCase).Trim();
        return cleaned.Length > 24 ? cleaned[..23] + "…" : cleaned;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pwszVal;
        [FieldOffset(16)] public ulong padding;
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint pcDevices);
        [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
    }

    [ComImport]
    [Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
    }

    [ComImport]
    [Guid("f8679f50-850a-41cf-9c72-430f290290c8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, out IntPtr ppFormat);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, out IntPtr ppFormat);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pmftPeriod);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bVisible);
    }

    [ComImport]
    [Guid("568b9108-44bf-40b4-9006-86afe5b5a620")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfigVista
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, out IntPtr ppFormat);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, out IntPtr ppFormat);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pmftPeriod);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr key, IntPtr pv);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bVisible);
    }
}
