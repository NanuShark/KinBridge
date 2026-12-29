using System.Diagnostics;
using System.Runtime.InteropServices;

namespace KinBar.Core.Services;

public readonly record struct VolumeSnapshot(int Percent, bool IsMuted);

public readonly record struct AudioOutputDevice(string Id, string Name, bool IsDefault)
{
    public override string ToString() => Name;
}

public readonly record struct AppAudioSession(
    uint ProcessId,
    string DisplayName,
    int VolumePercent,
    bool IsMuted);

/// <summary>
/// Documented Windows Core Audio COM endpoint &amp; per-app session volume controller.
/// Strictly AV-friendly, zero polling, zero background threads, safe COM cleanup.
/// </summary>
public static class SystemVolumeService
{
    private const int eRender = 0;
    private const int eConsole = 0;
    private const int CLSCTX_ALL = 23;
    private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly Guid IID_IAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    public static string ResolveUserDisplayName(string? customName)
    {
        if (!string.IsNullOrWhiteSpace(customName)) return customName.Trim();
        try
        {
            var sb = new System.Text.StringBuilder(256);
            int size = sb.Capacity;
            if (GetUserNameEx(3 /* NameDisplay */, sb, ref size) && sb.Length > 0)
            {
                string display = sb.ToString().Trim();
                int space = display.IndexOf(' ');
                return space > 0 ? display[..space] : display;
            }
        }
        catch { }

        string env = Environment.UserName;
        return string.IsNullOrWhiteSpace(env) ? "there" : char.ToUpperInvariant(env[0]) + env[1..];
    }

    [DllImport("secur32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserNameEx(int nameFormat, System.Text.StringBuilder userName, ref int userNameSize);

    /// <summary>
    /// Event-driven OS-wide Core Audio master volume monitor (0% idle CPU).
    /// </summary>
    public sealed class VolumeMonitor : IDisposable
    {
        private object? _enumeratorObj;
        private IMMDevice? _device;
        private object? _endpointObj;
        private IAudioEndpointVolume? _volume;
        private Callback? _callback;
        private bool _disposed;

        public event Action<VolumeSnapshot>? VolumeChanged;

        public void Start()
        {
            if (_volume is not null || _disposed) return;
            try
            {
                Type? type = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
                if (type is null) return;
                _enumeratorObj = Activator.CreateInstance(type);
                if (_enumeratorObj is not IMMDeviceEnumerator enumerator) return;
                if (enumerator.GetDefaultAudioEndpoint(eRender, eConsole, out _device) != 0 || _device is null) return;
                Guid iid = IID_IAudioEndpointVolume;
                if (_device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out _endpointObj) != 0 || _endpointObj is not IAudioEndpointVolume vol) return;

                _volume = vol;
                _callback = new Callback(snap => VolumeChanged?.Invoke(snap));
                IntPtr cbPtr = Marshal.GetComInterfaceForObject(_callback, typeof(IAudioEndpointVolumeCallback));
                try
                {
                    _volume.RegisterControlChangeNotify(cbPtr);
                }
                finally
                {
                    Marshal.Release(cbPtr);
                }
            }
            catch
            {
                Dispose();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_volume is not null && _callback is not null)
                {
                    IntPtr cbPtr = Marshal.GetComInterfaceForObject(_callback, typeof(IAudioEndpointVolumeCallback));
                    try { _volume.UnregisterControlChangeNotify(cbPtr); }
                    finally { Marshal.Release(cbPtr); }
                }
            }
            catch { }
            ReleaseCom(_endpointObj);
            ReleaseCom(_device);
            ReleaseCom(_enumeratorObj);
            _volume = null;
            _callback = null;
            _endpointObj = null;
            _device = null;
            _enumeratorObj = null;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AUDIO_VOLUME_NOTIFICATION_DATA
        {
            public Guid guidEventContext;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bMuted;
            public float fMasterVolume;
            public uint nChannels;
        }

        [ComImport]
        [Guid("657804FA-D6AD-4496-8A60-352752AF4F89")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolumeCallback
        {
            [PreserveSig]
            int OnNotify(IntPtr pNotify);
        }

        [ComVisible(true)]
        private sealed class Callback(Action<VolumeSnapshot> onChanged) : IAudioEndpointVolumeCallback
        {
            public int OnNotify(IntPtr pNotify)
            {
                try
                {
                    if (pNotify != IntPtr.Zero)
                    {
                        var data = Marshal.PtrToStructure<AUDIO_VOLUME_NOTIFICATION_DATA>(pNotify);
                        int pct = (int)Math.Round(Math.Clamp(data.fMasterVolume, 0f, 1f) * 100f);
                        onChanged(new VolumeSnapshot(pct, data.bMuted));
                    }
                }
                catch { }
                return 0;
            }
        }
    }

    public static VolumeSnapshot? GetVolume() => WithEndpoint(vol =>
    {
        vol.GetMasterVolumeLevelScalar(out float scalar);
        vol.GetMute(out bool muted);
        return new VolumeSnapshot((int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100f), muted);
    });

    public static VolumeSnapshot? AdjustVolume(float deltaScalar) => WithEndpoint(vol =>
    {
        vol.GetMasterVolumeLevelScalar(out float current);
        float next = Math.Clamp(current + deltaScalar, 0f, 1f);
        Guid ctx = Guid.Empty;
        vol.SetMasterVolumeLevelScalar(next, ref ctx);
        if (deltaScalar > 0f)
        {
            vol.GetMute(out bool wasMuted);
            if (wasMuted) vol.SetMute(false, ref ctx);
        }
        vol.GetMute(out bool muted);
        return new VolumeSnapshot((int)Math.Round(next * 100f), muted);
    });

    public static VolumeSnapshot? ToggleMute() => WithEndpoint(vol =>
    {
        vol.GetMute(out bool muted);
        bool nextMuted = !muted;
        Guid ctx = Guid.Empty;
        vol.SetMute(nextMuted, ref ctx);
        vol.GetMasterVolumeLevelScalar(out float scalar);
        return new VolumeSnapshot((int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100f), nextMuted);
    });

    public static VolumeSnapshot? SetVolumeScalar(float scalar) => WithEndpoint(vol =>
    {
        float clamped = Math.Clamp(scalar, 0f, 1f);
        Guid ctx = Guid.Empty;
        vol.SetMasterVolumeLevelScalar(clamped, ref ctx);
        if (clamped > 0f)
        {
            vol.GetMute(out bool muted);
            if (muted) vol.SetMute(false, ref ctx);
        }
        vol.GetMute(out bool isMuted);
        return new VolumeSnapshot((int)Math.Round(clamped * 100f), isMuted);
    });

    public static IReadOnlyList<AppAudioSession> GetActiveAudioSessions()
    {
        var results = new List<AppAudioSession>();
        var seenPids = new HashSet<uint>();
        WithSessionEnumerator(enumerator =>
        {
            enumerator.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (enumerator.GetSession(i, out ctrl) != 0 || ctrl is null) continue;
                    ctrl.GetState(out int state);
                    // Only show active (1) or inactive-but-opened sessions with valid PIDs
                    if (state == 2) continue; // AudioSessionStateExpired

                    if (ctrl is not IAudioSessionControl2 ctrl2 || ctrl is not ISimpleAudioVolume vol) continue;
                    ctrl2.GetProcessId(out uint pid);
                    if (pid == 0 || !seenPids.Add(pid)) continue;

                    string name = ResolveFriendlyAppName(ctrl, pid);
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    vol.GetMasterVolume(out float scalar);
                    vol.GetMute(out bool muted);
                    results.Add(new AppAudioSession(pid, name, (int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100f), muted));
                }
                catch
                {
                }
                finally
                {
                    ReleaseCom(ctrl);
                }
            }
        });
        return results.OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).Take(6).ToList();
    }

    public static void SetAppVolume(uint processId, float scalar)
    {
        float clamped = Math.Clamp(scalar, 0f, 1f);
        WithAppSession(processId, vol =>
        {
            Guid ctx = Guid.Empty;
            vol.SetMasterVolume(clamped, ref ctx);
            if (clamped > 0f)
            {
                vol.GetMute(out bool muted);
                if (muted) vol.SetMute(false, ref ctx);
            }
        });
    }

    public static void ToggleAppMute(uint processId)
    {
        WithAppSession(processId, vol =>
        {
            vol.GetMute(out bool muted);
            Guid ctx = Guid.Empty;
            vol.SetMute(!muted, ref ctx);
        });
    }

    private static string ResolveFriendlyAppName(IAudioSessionControl ctrl, uint pid)
    {
        try
        {
            if (ctrl.GetDisplayName(out string? display) == 0 && !string.IsNullOrWhiteSpace(display) && !display.StartsWith('@'))
            {
                return display.Trim();
            }
        }
        catch
        {
        }

        try
        {
            using var proc = Process.GetProcessById((int)pid);
            string name = proc.ProcessName;
            if (name.Length > 0)
            {
                return char.ToUpper(name[0]) + name[1..];
            }
        }
        catch
        {
        }
        return string.Empty;
    }

    private static void WithAppSession(uint targetPid, Action<ISimpleAudioVolume> action)
    {
        WithSessionEnumerator(enumerator =>
        {
            enumerator.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (enumerator.GetSession(i, out ctrl) != 0 || ctrl is null) continue;
                    if (ctrl is IAudioSessionControl2 ctrl2 && ctrl is ISimpleAudioVolume vol)
                    {
                        ctrl2.GetProcessId(out uint pid);
                        if (pid == targetPid)
                        {
                            action(vol);
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    ReleaseCom(ctrl);
                }
            }
        });
    }

    private static void WithSessionEnumerator(Action<IAudioSessionEnumerator> action)
    {
        object? enumeratorObj = null;
        IMMDevice? device = null;
        object? mgrObj = null;
        IAudioSessionEnumerator? sessionEnum = null;
        try
        {
            Type? type = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
            if (type is null) return;
            enumeratorObj = Activator.CreateInstance(type);
            if (enumeratorObj is not IMMDeviceEnumerator enumerator) return;
            if (enumerator.GetDefaultAudioEndpoint(eRender, eConsole, out device) != 0 || device is null) return;

            Guid iid = IID_IAudioSessionManager2;
            if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out mgrObj) != 0 || mgrObj is not IAudioSessionManager2 mgr) return;
            if (mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum is null) return;
            action(sessionEnum);
        }
        catch
        {
        }
        finally
        {
            ReleaseCom(sessionEnum);
            ReleaseCom(mgrObj);
            ReleaseCom(device);
            ReleaseCom(enumeratorObj);
        }
    }

    private static VolumeSnapshot? WithEndpoint(Func<IAudioEndpointVolume, VolumeSnapshot> action)
    {
        object? enumeratorObj = null;
        IMMDevice? device = null;
        object? endpointObj = null;
        try
        {
            Type? type = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
            if (type is null) return null;

            enumeratorObj = Activator.CreateInstance(type);
            if (enumeratorObj is not IMMDeviceEnumerator enumerator) return null;

            int hr = enumerator.GetDefaultAudioEndpoint(eRender, eConsole, out device);
            if (hr != 0 || device is null) return null;

            Guid iid = IID_IAudioEndpointVolume;
            hr = device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out endpointObj);
            if (hr != 0 || endpointObj is not IAudioEndpointVolume volume) return null;

            return action(volume);
        }
        catch
        {
            return null;
        }
        finally
        {
            ReleaseCom(endpointObj);
            ReleaseCom(device);
            ReleaseCom(enumeratorObj);
        }
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
        {
            try
            {
                Marshal.FinalReleaseComObject(obj);
            }
            catch
            {
            }
        }
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? endpoint);
    }

    public static IReadOnlyList<AudioOutputDevice> GetOutputDevices()
    {
        var results = new List<AudioOutputDevice>();
        object? enumeratorObj = null;
        IMMDevice? defaultDevice = null;
        IMMDeviceCollection? collection = null;
        try
        {
            Type? type = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
            if (type is null) return results;

            enumeratorObj = Activator.CreateInstance(type);
            if (enumeratorObj is not IMMDeviceEnumerator enumerator) return results;

            string? defaultId = null;
            if (enumerator.GetDefaultAudioEndpoint(eRender, eConsole, out defaultDevice) == 0 && defaultDevice is not null)
            {
                defaultDevice.GetId(out defaultId);
            }

            const int DEVICE_STATE_ACTIVE = 1;
            if (enumerator.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out IntPtr colPtr) != 0 || colPtr == IntPtr.Zero)
                return results;

            collection = (IMMDeviceCollection)Marshal.GetObjectForIUnknown(colPtr);
            Marshal.Release(colPtr);

            collection.GetCount(out uint count);
            var pkeyFriendlyName = new PROPERTYKEY
            {
                fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
                pid = 14
            };

            for (uint i = 0; i < count; i++)
            {
                IMMDevice? dev = null;
                IPropertyStore? store = null;
                PROPVARIANT prop = default;
                try
                {
                    if (collection.Item(i, out dev) != 0 || dev is null) continue;
                    if (dev.GetId(out string? id) != 0 || string.IsNullOrWhiteSpace(id)) continue;

                    string name = "Audio Output";
                    if (dev.OpenPropertyStore(0 /* STGM_READ */, out store) == 0 && store is not null)
                    {
                        if (store.GetValue(ref pkeyFriendlyName, out prop) == 0 && prop.vt == 31 /* VT_LPWSTR */ && prop.pointerValue != IntPtr.Zero)
                        {
                            name = Marshal.PtrToStringUni(prop.pointerValue) ?? name;
                        }
                    }

                    bool isDefault = !string.IsNullOrEmpty(defaultId) && string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);
                    results.Add(new AudioOutputDevice(id, name, isDefault));
                }
                catch { }
                finally
                {
                    PropVariantClear(ref prop);
                    ReleaseCom(store);
                    ReleaseCom(dev);
                }
            }
        }
        catch { }
        finally
        {
            ReleaseCom(collection);
            ReleaseCom(defaultDevice);
            ReleaseCom(enumeratorObj);
        }

        return results;
    }

    public static bool SetDefaultOutputDevice(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        object? client = null;
        try
        {
            Type? type = Type.GetTypeFromCLSID(CLSID_PolicyConfigClient);
            if (type is null) return false;
            client = Activator.CreateInstance(type);
            if (client is not IPolicyConfig policy) return false;

            int hr0 = policy.SetDefaultEndpoint(deviceId, 0 /* eConsole */);
            policy.SetDefaultEndpoint(deviceId, 1 /* eMultimedia */);
            policy.SetDefaultEndpoint(deviceId, 2 /* eCommunications */);
            return hr0 == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseCom(client);
        }
    }

    private static readonly Guid CLSID_PolicyConfigClient = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public IntPtr pointerValue;
        public IntPtr extraValue;
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        int GetCount(out uint pcDevices);
        int Item(uint nDevice, out IMMDevice? ppDevice);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        int GetCount(out uint cProps);
        int GetAt(uint iProp, out PROPERTYKEY pkey);
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);
        int Commit();
    }

    [ComImport]
    [Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr ppFormat);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr ppFormat);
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
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? interfacePointer);
        int OpenPropertyStore(int stgmAccess, out IPropertyStore? ppProperties);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? ppstrId);
        int GetState(out int pdwState);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr pNotify);
        int UnregisterControlChangeNotify(IntPtr pNotify);
        int GetChannelCount(out int pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [ComImport]
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        int GetAudioSessionControl(IntPtr audioSessionGuid, uint streamFlags, out IntPtr sessionControl);
        int GetSimpleAudioVolume(IntPtr audioSessionGuid, uint streamFlags, out IntPtr audioVolume);
        int GetSessionEnumerator(out IAudioSessionEnumerator? sessionEnum);
    }

    [ComImport]
    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        int GetCount(out int sessionCount);
        int GetSession(int sessionCount, out IAudioSessionControl? session);
    }

    [ComImport]
    [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        int GetState(out int pRetVal);
        int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string? pRetVal);
        int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string? pRetVal);
        int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        int GetGroupingParam(out Guid pRetVal);
        int SetGroupingParam(ref Guid @override, ref Guid eventContext);
        int RegisterAudioSessionNotification(IntPtr newNotifications);
        int UnregisterAudioSessionNotification(IntPtr newNotifications);
    }

    [ComImport]
    [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        int GetState(out int pRetVal);
        int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string? pRetVal);
        int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string? pRetVal);
        int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        int GetGroupingParam(out Guid pRetVal);
        int SetGroupingParam(ref Guid @override, ref Guid eventContext);
        int RegisterAudioSessionNotification(IntPtr newNotifications);
        int UnregisterAudioSessionNotification(IntPtr newNotifications);
        int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string? pRetVal);
        int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string? pRetVal);
        int GetProcessId(out uint pRetVal);
        int IsSystemSoundsSession();
        int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport]
    [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        int SetMasterVolume(float fLevel, ref Guid eventContext);
        int GetMasterVolume(out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid eventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }
}
