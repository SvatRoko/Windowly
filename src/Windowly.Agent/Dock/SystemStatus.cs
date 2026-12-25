using System.Runtime.InteropServices;
using TerraFX.Interop.Windows;
using Windows.Networking.Connectivity;
using Windowly.Core;
using static TerraFX.Interop.Windows.Windows;

namespace Windowly.Agent.Dock;

internal enum Network { None, Wired, Wireless }

/// <summary>
/// What the status bar shows about this PC. Windows reports every change by itself, so nothing is
/// asked again and again; only the Wi-Fi strength is looked up once a minute.
/// </summary>
internal static unsafe partial class SystemStatus
{
    public static bool HasBattery { get; private set; }
    public static bool IsCharging { get; private set; }
    public static int Battery { get; private set; }
    public static TimeSpan? BatteryLeft { get; private set; }

    public static bool HasSound { get; private set; }
    public static bool IsMuted { get; private set; }
    public static int Volume { get; private set; }

    public static Network Network { get; private set; }
    public static string NetworkName { get; private set; } = "";
    public static int Signal { get; private set; }

    /// <summary>The keyboard language as three letters, or "" when there is only one.</summary>
    public static string Language { get; private set; } = "";
    public static string LanguageName { get; private set; } = "";

    public static bool HasNews { get; private set; }

    private static nint _window;
    private static uint _message;
    private static HPOWERNOTIFY _percent, _source;
    private static IMMDeviceEnumerator* _devices;
    private static IAudioEndpointVolume* _sound;
    private static nint _unreadHook;
    private static int _seen = -1;

    /// <summary>Starts watching. Every change posts the message to the window.</summary>
    public static void Start(nint window, uint message)
    {
        (_window, _message) = (window, message);
        var percent = new Guid("A7AD8041-B45A-4CAE-87A3-EECBB468A9E1");
        var source = new Guid("5D3E9A59-E9D5-4B00-A6BD-FF34FF516548");
        _percent = RegisterPowerSettingNotification((HANDLE)window, &percent, 0);
        _source = RegisterPowerSettingNotification((HANDLE)window, &source, 0);
        Attempt("Sound", StartSound);
        Attempt("Network", () => NetworkInformation.NetworkStatusChanged += OnNetwork);
        Attempt("Notifications", () =>
        {
            nint hook;
            if (RtlSubscribeWnfStateChangeNotification(&hook, UnreadState, 0, &OnUnread, 0, 0, 0, 0) >= 0) _unreadHook = hook;
        });
        AskNetwork();
        Read();
    }

    public static void Stop()
    {
        if (_window == 0) return;
        if (_percent != HPOWERNOTIFY.NULL) UnregisterPowerSettingNotification(_percent);
        if (_source != HPOWERNOTIFY.NULL) UnregisterPowerSettingNotification(_source);
        (_percent, _source) = (default, default);
        ReleaseSound();
        if (_devices != null)
        {
            _devices->UnregisterEndpointNotificationCallback((IMMNotificationClient*)Listeners.Device);
            _devices->Release();
            _devices = null;
        }
        Attempt("Network", () => NetworkInformation.NetworkStatusChanged -= OnNetwork);
        if (_unreadHook != 0) RtlUnsubscribeWnfStateChangeNotification(_unreadHook);
        (_unreadHook, _seen, _window) = (0, -1, 0);
    }

    private static void Attempt(string what, Action work)
    {
        try { work(); }
        catch (Exception e) { Log.Write($"{what} can't be shown in the status bar: {e.Message}"); }
    }

    private static void Changed(int what = 0) => Native.PostMessage(_window, _message, (nuint)what, 0);

    /// <summary>Looks at everything that is quick to look at. Runs on the main thread.</summary>
    public static void Read()
    {
        SYSTEM_POWER_STATUS power;
        if (GetSystemPowerStatus(&power))
        {
            HasBattery = (power.BatteryFlag & 128) == 0 && power.BatteryLifePercent <= 100;
            IsCharging = power.ACLineStatus == 1;
            Battery = power.BatteryLifePercent;
            BatteryLeft = power.BatteryLifeTime == uint.MaxValue ? null : TimeSpan.FromSeconds(power.BatteryLifeTime);
        }
        ReadSound();
        ReadLanguage();
        ReadUnread();
    }

    // ---- Language ----

    public static void ReadLanguage()
    {
        if (GetKeyboardLayoutList(0, null) < 2)
        {
            Language = "";
            return;
        }
        uint pid;
        var thread = GetWindowThreadProcessId(GetForegroundWindow(), &pid);
        if (pid == Environment.ProcessId && Language.Length > 0) return; // the list of background apps; nobody types there
        var layout = (nint)GetKeyboardLayout(thread);
        if (layout == 0) return; // some system windows don't say; keep what was there
        const int max = 100;
        var name = stackalloc char[max];
        if (LCIDToLocaleName((uint)layout & 0xFFFF, name, max, 0) == 0) return;
        Language = Ask(0x67 /* three letters */).ToUpperInvariant();
        LanguageName = Ask(0x6F /* in the PC's own language */);

        string Ask(uint what)
        {
            var text = stackalloc char[max];
            var length = GetLocaleInfoEx(name, what, text, max);
            return length > 1 ? new string(text, 0, length - 1) : "";
        }
    }

    // ---- Network ----

    private static void OnNetwork(object sender) => AskNetwork();

    /// <summary>Asks in the background, because the answer can take a moment.</summary>
    public static void AskNetwork() => Task.Run(() => Attempt("Network", () =>
    {
        var profile = NetworkInformation.GetInternetConnectionProfile();
        var kind = profile is null ? Network.None : profile.IsWlanConnectionProfile ? Network.Wireless : Network.Wired;
        var signal = kind == Network.Wireless ? profile!.GetSignalBars() ?? 5 : 0;
        var name = profile?.ProfileName ?? "";
        if ((kind, signal, name) == (Network, Signal, NetworkName)) return;
        (Network, Signal, NetworkName) = (kind, signal, name);
        Changed();
    }));

    // ---- Sound ----

    private static void StartSound()
    {
        var kind = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        IMMDeviceEnumerator* devices;
        Widgets.Graphics.Check(CoCreateInstance(&kind, null, (uint)CLSCTX.CLSCTX_INPROC_SERVER, __uuidof<IMMDeviceEnumerator>(), (void**)&devices));
        _devices = devices;
        _devices->RegisterEndpointNotificationCallback((IMMNotificationClient*)Listeners.Device);
        FindSound();
    }

    /// <summary>Connects to whatever plays sound now, such as headphones that were just plugged in.</summary>
    public static void FindSound()
    {
        ReleaseSound();
        if (_devices == null) return;
        using ComPtr<IMMDevice> device = default;
        if (_devices->GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, device.GetAddressOf()).FAILED) return;
        IAudioEndpointVolume* sound;
        if (device.Get()->Activate(__uuidof<IAudioEndpointVolume>(), (uint)CLSCTX.CLSCTX_INPROC_SERVER, null, (void**)&sound).FAILED) return;
        _sound = sound;
        _sound->RegisterControlChangeNotify((IAudioEndpointVolumeCallback*)Listeners.Volume);
    }

    private static void ReleaseSound()
    {
        if (_sound == null) return;
        _sound->UnregisterControlChangeNotify((IAudioEndpointVolumeCallback*)Listeners.Volume);
        _sound->Release();
        _sound = null;
    }

    private static void ReadSound()
    {
        float level = 0;
        BOOL muted = false;
        HasSound = _sound != null && _sound->GetMasterVolumeLevelScalar(&level).SUCCEEDED && _sound->GetMute(&muted).SUCCEEDED;
        (Volume, IsMuted) = ((int)MathF.Round(level * 100), muted);
    }

    public static void ChangeVolume(int by)
    {
        if (_sound == null) return;
        if (AppPaths.IsIsolated) // tests leave the real sound alone
        {
            Log.Write($"Would change the volume by {by}");
            return;
        }
        ReadSound();
        if (by > 0 && IsMuted) _sound->SetMute(false, null);
        _sound->SetMasterVolumeLevelScalar(Math.Clamp(Volume + by, 0, 100) / 100f, null);
    }

    /// <summary>Two small objects that Windows calls, from its own threads, when sound changes.</summary>
    private static class Listeners
    {
        public static readonly void** Volume, Device;

        static Listeners()
        {
            Volume = Make([(nint)(delegate* unmanaged<void*, void*, int>)&OnVolume]);
            Device = Make([(nint)(delegate* unmanaged<void*, void*, uint, int>)&OnState, (nint)(delegate* unmanaged<void*, void*, int>)&OnDevice,
                (nint)(delegate* unmanaged<void*, void*, int>)&OnDevice, (nint)(delegate* unmanaged<void*, int, int, void*, int>)&OnDefault,
                (nint)(delegate* unmanaged<void*, void*, PROPERTYKEY, int>)&OnProperty]);
        }

        private static void** Make(ReadOnlySpan<nint> own)
        {
            var memory = (nint*)NativeMemory.Alloc((nuint)(4 + own.Length), (nuint)sizeof(nint)); // kept for as long as the program runs
            memory[0] = (nint)(memory + 1);
            memory[1] = (nint)(delegate* unmanaged<void*, Guid*, void**, int>)&Query;
            memory[2] = memory[3] = (nint)(delegate* unmanaged<void*, uint>)&Count;
            own.CopyTo(new Span<nint>(memory + 4, own.Length));
            return (void**)memory;
        }

        [UnmanagedCallersOnly] private static int Query(void* self, Guid* id, void** result) { *result = self; return 0; }
        [UnmanagedCallersOnly] private static uint Count(void* self) => 1;
        [UnmanagedCallersOnly] private static int OnVolume(void* self, void* data) { Changed(); return 0; }
        [UnmanagedCallersOnly] private static int OnState(void* self, void* device, uint state) => 0;
        [UnmanagedCallersOnly] private static int OnDevice(void* self, void* device) => 0;
        [UnmanagedCallersOnly] private static int OnDefault(void* self, int flow, int role, void* device) { Changed(1); return 0; }
        [UnmanagedCallersOnly] private static int OnProperty(void* self, void* device, PROPERTYKEY key) => 0;
    }

    // ---- Notifications ----

    // The number of notifications waiting, which Windows shares inside itself. It isn't documented:
    // should it ever go away, the dot simply no longer shows. Only the number is read, never a text.
    private const ulong UnreadState = 0x0D83063EA3BC1035;

    private static void ReadUnread()
    {
        if (_unreadHook == 0) return;
        ulong state = UnreadState;
        uint stamp, size = 4;
        int count = 0;
        if (NtQueryWnfStateData(&state, 0, 0, &stamp, &count, &size) < 0 || size < 4) return;
        if (_seen < 0 || count < _seen) _seen = count; // what was there at the start isn't new
        HasNews = count > _seen;
        _unread = count;
    }

    private static int _unread;

    public static void MarkSeen() => (_seen, HasNews) = (_unread, false);

    [UnmanagedCallersOnly]
    private static int OnUnread(ulong state, uint stamp, nint type, nint context, nint data, uint size)
    {
        Changed();
        return 0;
    }

    [LibraryImport("ntdll")]
    private static partial int RtlSubscribeWnfStateChangeNotification(nint* hook, ulong state, uint stamp, delegate* unmanaged<ulong, uint, nint, nint, nint, uint, int> callback, nint context, nint type, uint group, uint unknown);
    [LibraryImport("ntdll")]
    private static partial int RtlUnsubscribeWnfStateChangeNotification(nint hook);
    [LibraryImport("kernel32")]
    private static partial int LCIDToLocaleName(uint language, char* name, int size, uint flags);
    [LibraryImport("kernel32")]
    private static partial int GetLocaleInfoEx(char* locale, uint what, char* text, int size);
    [LibraryImport("ntdll")]
    private static partial int NtQueryWnfStateData(ulong* state, nint type, nint scope, uint* stamp, void* data, uint* size);
}
