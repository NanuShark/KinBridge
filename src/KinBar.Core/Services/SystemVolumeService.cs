using System.Diagnostics;
using System.Runtime.InteropServices;

namespace KinBar.Core.Services;

public readonly record struct VolumeSnapshot(int Percent, bool IsMuted, bool IsFromKinBar = false);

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
    public static readonly Guid KinBarVolumeEventContext = new("7E9F6C31-9B14-4C0A-8F2D-5C8D3E4A1B09");

    private static readonly Lazy<string> CachedOsDisplayName = new(QueryOsDisplayName);

    public static string ResolveUserDisplayName(string? customName)
    {
        if (!string.IsNullOrWhiteSpace(customName)) return customName.Trim();
        return CachedOsDisplayName.Value;
    }

    private static string QueryOsDisplayName()
    {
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
        private readonly object _lock = new();
        private object? _enumeratorObj;
        private IMMDeviceEnumerator? _enumerator;
        private DeviceNotificationClient? _deviceClient;
        private IntPtr _deviceClientPtr;
        private IMMDevice? _device;
        private object? _endpointObj;
        private IAudioEndpointVolume? _volume;
        private Callback? _callback;
        private IntPtr _callbackPtr;
        private bool _disposed;

        public event Action<VolumeSnapshot>? VolumeChanged;

        public void Start()
        {
            lock (_lock)
            {
                if (_enumerator is not null || _disposed) return;
                try
                {
                    Type? type = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
                    if (type is null) return;
                    _enumeratorObj = Activator.CreateInstance(type);
                    if (_enumeratorObj is not IMMDeviceEnumerator enumerator) return;
                    _enumerator = enumerator;

                    _deviceClient = new DeviceNotificationClient(OnDefaultDeviceChanged);
                    _deviceClientPtr = Marshal.GetComInterfaceForObject(_deviceClient, typeof(IMMNotificationClient));
                    _enumerator.RegisterEndpointNotificationCallback(_deviceClientPtr);

                    BindDefaultEndpointLocked();
                }
                catch
                {
                    DisposeLocked();
                }
            }
        }

        private void OnDefaultDeviceChanged(int flow, int role)
        {
            if (flow != eRender || role != eConsole) return;
            lock (_lock)
            {
                if (_disposed || _enumerator is null) return;
                UnbindEndpointLocked();
                BindDefaultEndpointLocked();
            }
        }

        private void BindDefaultEndpointLocked()
        {
            if (_enumerator is null) return;
            try
            {
                if (_enumerator.GetDefaultAudioEndpoint(eRender, eConsole, out _device) != 0 || _device is null) return;
                Guid iid = IID_IAudioEndpointVolume;
                if (_device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out _endpointObj) != 0 || _endpointObj is not IAudioEndpointVolume vol) return;

                _volume = vol;
                _callback = new Callback(snap => VolumeChanged?.Invoke(snap));
                _callbackPtr = Marshal.GetComInterfaceForObject(_callback, typeof(IAudioEndpointVolumeCallback));
                _volume.RegisterControlChangeNotify(_callbackPtr);
            }
            catch
            {
                UnbindEndpointLocked();
            }
        }

        private void UnbindEndpointLocked()
        {
            try
            {
                if (_volume is not null && _callbackPtr != IntPtr.Zero)
                    _volume.UnregisterControlChangeNotify(_callbackPtr);
            }
            catch { }
            if (_callbackPtr != IntPtr.Zero)
            {
                try { Marshal.Release(_callbackPtr); } catch { }
                _callbackPtr = IntPtr.Zero;
            }
            ReleaseCom(_endpointObj);
            ReleaseCom(_device);
            _volume = null;
            _callback = null;
            _endpointObj = null;
            _device = null;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                DisposeLocked();
            }
        }

        private void DisposeLocked()
        {
            if (_disposed) return;
            _disposed = true;
            UnbindEndpointLocked();
            try
            {
                if (_enumerator is not null && _deviceClientPtr != IntPtr.Zero)
                    _enumerator.UnregisterEndpointNotificationCallback(_deviceClientPtr);
            }
            catch { }
            if (_deviceClientPtr != IntPtr.Zero)
            {
                try { Marshal.Release(_deviceClientPtr); } catch { }
                _deviceClientPtr = IntPtr.Zero;
            }
            ReleaseCom(_enumeratorObj);
            _enumerator = null;
            _enumeratorObj = null;
            _deviceClient = null;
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

        [ComImport]
        [Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMNotificationClient
        {
            [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, int dwNewState);
            [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
            [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
            [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? pwstrDefaultDeviceId);
            [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PROPERTYKEY key);
        }

        [ComVisible(true)]
        private sealed class DeviceNotificationClient(Action<int, int> onDefaultChanged) : IMMNotificationClient
        {
            public int OnDeviceStateChanged(string pwstrDeviceId, int dwNewState) => 0;
            public int OnDeviceAdded(string pwstrDeviceId) => 0;
            public int OnDeviceRemoved(string pwstrDeviceId) => 0;
            public int OnDefaultDeviceChanged(int flow, int role, string? pwstrDefaultDeviceId)
            {
                try { onDefaultChanged(flow, role); } catch { }
                return 0;
            }
            public int OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key) => 0;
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
                        bool fromKinBar = data.guidEventContext == KinBarVolumeEventContext;
                        onChanged(new VolumeSnapshot(pct, data.bMuted, fromKinBar));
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
        Guid ctx = KinBarVolumeEventContext;
        vol.SetMasterVolumeLevelScalar(next, ref ctx);
        if (deltaScalar > 0f)
        {
            vol.GetMute(out bool wasMuted);
            if (wasMuted) vol.SetMute(false, ref ctx);
        }
        vol.GetMute(out bool muted);
        return new VolumeSnapshot((int)Math.Round(next * 100f), muted, IsFromKinBar: true);
    });

    public static VolumeSnapshot? AdjustVolumeStep(int deltaPercent) => WithEndpoint(vol =>
    {
        vol.GetMasterVolumeLevelScalar(out float current);
        int curPct = (int)Math.Round(Math.Clamp(current, 0f, 1f) * 100f);
        int nextPct = Math.Clamp(curPct + deltaPercent, 0, 100);
        float next = nextPct / 100f;
        Guid ctx = KinBarVolumeEventContext;
        vol.SetMasterVolumeLevelScalar(next, ref ctx);
        if (deltaPercent > 0)
        {
            vol.GetMute(out bool wasMuted);
            if (wasMuted) vol.SetMute(false, ref ctx);
        }
        vol.GetMute(out bool muted);
        return new VolumeSnapshot(nextPct, muted, IsFromKinBar: true);
    });

    public static VolumeSnapshot? ToggleMute() => WithEndpoint(vol =>
    {
        vol.GetMute(out bool muted);
        bool nextMuted = !muted;
        Guid ctx = KinBarVolumeEventContext;
        vol.SetMute(nextMuted, ref ctx);
        vol.GetMasterVolumeLevelScalar(out float scalar);
        return new VolumeSnapshot((int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100f), nextMuted, IsFromKinBar: true);
    });

    public static VolumeSnapshot? SetVolumeScalar(float scalar) => WithEndpoint(vol =>
    {
        float clamped = Math.Clamp(scalar, 0f, 1f);
        Guid ctx = KinBarVolumeEventContext;
        vol.SetMasterVolumeLevelScalar(clamped, ref ctx);
        if (clamped > 0f)
        {
            vol.GetMute(out bool muted);
            if (muted) vol.SetMute(false, ref ctx);
        }
        vol.GetMute(out bool isMuted);
        return new VolumeSnapshot((int)Math.Round(clamped * 100f), isMuted, IsFromKinBar: true);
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
                // ReleaseComObject (not FinalReleaseComObject) so shared COM singletons like VolumeMonitor's RCW stay alive.
                Marshal.ReleaseComObject(obj);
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
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice? ppDevice);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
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
        [PreserveSig] int GetCount(out uint pcDevices);
        [PreserveSig] int Item(uint nDevice, out IMMDevice? ppDevice);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);
        [PreserveSig] int Commit();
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
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? interfacePointer);
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore? ppProperties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? ppstrId);
        [PreserveSig] int GetState(out int pdwState);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int GetChannelCount(out int pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [ComImport]
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr audioSessionGuid, uint streamFlags, out IntPtr sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr audioSessionGuid, uint streamFlags, out IntPtr audioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator? sessionEnum);
    }

    [ComImport]
    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int sessionCount);
        [PreserveSig] int GetSession(int sessionCount, out IAudioSessionControl? session);
    }

    [ComImport]
    [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string? pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string? pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid @override, ref Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr newNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr newNotifications);
    }

    [ComImport]
    [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string? pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string? pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid @override, ref Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr newNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr newNotifications);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string? pRetVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string? pRetVal);
        [PreserveSig] int GetProcessId(out uint pRetVal);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport]
    [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float fLevel, ref Guid eventContext);
        [PreserveSig] int GetMasterVolume(out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }
}
