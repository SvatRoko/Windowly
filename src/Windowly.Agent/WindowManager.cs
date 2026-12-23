using System.Runtime.InteropServices;
using Windowly.Core;
using static Windowly.Agent.WindowNative;

namespace Windowly.Agent;

/// <summary>
/// Puts app windows where their rules say. Windows announces new app windows through the shell hook,
/// so nothing runs in between. Placing one takes a few short steps on a timer that stops when done,
/// because apps often move themselves right after opening.
/// </summary>
internal static unsafe class WindowManager
{
    public const nuint Timer = 10;
    private const uint TickMs = 50;
    private const int SnapBackHotkey = 1, FirstPresetHotkey = 2;
    private const int MaxMoves = 8;

    private enum Reason { Opened, Asked, Locked }

    private sealed class Job(nint window, Reason reason, WindowPreset? preset)
    {
        public nint Window => window;
        public Reason Reason => reason;
        public WindowPreset? Preset = preset;     // null until the app behind the window is known
        public long Due = Environment.TickCount64;
        public long Deadline = Environment.TickCount64 + 3000;
        public int Moves, Checks;
    }

    private static readonly Dictionary<nint, Job> Jobs = [];
    private static readonly HashSet<nint> Seen = [];                 // opened windows already dealt with
    private static readonly Dictionary<nint, WindowPreset> Locked = [];
    private static readonly Dictionary<nint, (int Width, int Height, WindowPreset Preset)> AcceptedSizes = [];
    private static readonly Dictionary<uint, nint> LockHooks = [];   // process -> event hook
    private static readonly List<int> Hotkeys = [];
    private static WindowSettings _settings = new() { Rules = [], Presets = [] };
    private static nint _agent, _foregroundHook;
    private static uint _shellMessage;
    private static bool _hotkeysOn;

    public static void Start(nint agentWindow, WindowSettings settings)
    {
        _agent = agentWindow;
        _shellMessage = Native.RegisterWindowMessage("SHELLHOOK");
        if (!RegisterShellHookWindow(agentWindow)) Log.Write("Windows won't report new windows; rules only apply by shortcut.");
        Apply(settings);
    }

    public static void Stop()
    {
        DeregisterShellHookWindow(_agent);
        SetHotkeys(false);
        foreach (var hook in LockHooks.Values) UnhookWinEvent(hook);
        if (_foregroundHook != 0) UnhookWinEvent(_foregroundHook);
    }

    /// <summary>Takes new settings and moves open windows whose rule or preset changed.</summary>
    public static void Apply(WindowSettings settings)
    {
        var old = _settings;
        _settings = settings;

        SetHotkeys(false);
        var watchForeground = settings.Rules.Any(r => r.ShortcutsOff);
        if (watchForeground && _foregroundHook == 0)
            _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, &OnWinEvent, 0, 0, 0);
        else if (!watchForeground && _foregroundHook != 0)
        {
            UnhookWinEvent(_foregroundHook);
            _foregroundHook = 0;
        }
        UpdateHotkeys();

        Locked.Clear();
        if (settings.Rules.Any(r => r.Preset is not null))
        {
            foreach (var window in AppWindow.All())
            {
                if (!AppWindow.IsAppWindow(window)) continue;
                var app = AppRule.AppId(AppWindow.ProgramPath(window));
                if (settings.PresetFor(app) is not { } preset) continue;
                Seen.Add(window);
                Lock(window, app, preset);
                var before = old.PresetFor(app);
                var samePlace = before is not null && before with { Name = preset.Name, Shortcut = preset.Shortcut } == preset;
                var newlyLocked = settings.FindRule(app)!.Locked && old.FindRule(app) is not { Locked: true };
                if (!samePlace || newlyLocked) Begin(window, Reason.Asked, preset);
            }
        }
        DropUnusedLockHooks();
    }

    /// <summary>Handles messages meant for the window manager. Returns false for anything else.</summary>
    public static bool Handle(uint message, nuint wParam, nint lParam)
    {
        if (message == _shellMessage && message != 0)
        {
            switch ((uint)wParam & 0xFFFF)
            {
                case HSHELL_WINDOWCREATED or HSHELL_WINDOWACTIVATED or HSHELL_RUDEAPPACTIVATED: Opened(lParam); break;
                case HSHELL_WINDOWDESTROYED: Closed(lParam); break;
            }
            return true;
        }
        switch (message)
        {
            case Native.WM_TIMER when wParam == Timer: Tick(); return true;
            case Native.WM_HOTKEY: OnHotkey((int)wParam); return true;
            default: return false;
        }
    }

    private static void Opened(nint window)
    {
        if (window == 0 || !_settings.Rules.Any(r => r.Preset is not null)) return;
        if (Seen.Contains(window) || Jobs.ContainsKey(window)) return;
        Begin(window, Reason.Opened, null);
    }

    private static void Closed(nint window)
    {
        Seen.Remove(window);
        Jobs.Remove(window);
        AcceptedSizes.Remove(window);
        if (Locked.Remove(window)) DropUnusedLockHooks();
    }

    private static void Begin(nint window, Reason reason, WindowPreset? preset)
    {
        Jobs[window] = new Job(window, reason, preset);
        Tick();
    }

    private static void Tick()
    {
        var now = Environment.TickCount64;
        foreach (var job in Jobs.Values.ToArray())
            if (now >= job.Due && !Step(job, now)) Jobs.Remove(job.Window);

        if (Jobs.Count > 0) Native.SetTimer(_agent, Timer, TickMs, 0);
        else Native.KillTimer(_agent, Timer);
    }

    /// <summary>Does one step of placing a window. Returns false when there is nothing left to do.</summary>
    private static bool Step(Job job, long now)
    {
        var window = job.Window;
        if (!IsWindow(window)) { Closed(window); return false; }
        if (IsIconic(window))
        {
            Seen.Remove(window); // so it is placed when it comes back
            return false;
        }
        if (now > job.Deadline && job.Reason != Reason.Locked) { Seen.Add(window); return false; }
        if (IsHungAppWindow(window)) { job.Due = now + 500; job.Deadline = now + 3000; return true; }

        if (job.Preset is null)
        {
            // A window can be announced before it is visible or before its app is known.
            var path = AppWindow.IsAppWindow(window) ? AppWindow.ProgramPath(window) : null;
            if (path is null) { job.Due = now + 100; return true; }
            Seen.Add(window);
            var app = AppRule.AppId(path);
            if (_settings.PresetFor(app) is not { } preset) return false;
            job.Preset = preset;
            Lock(window, app, preset);
        }

        if (IsBeingMoved(window))
        {
            if (job.Reason != Reason.Locked) return false; // the person has taken over
            job.Due = now + 100;
            return true;
        }
        if (AppWindow.IsFullScreen(window) && !IsZoomed(window)) return false;

        if (IsPlaced(window, job, out var target))
        {
            // Look again shortly after, in case the app restores its own remembered position.
            if (job.Reason == Reason.Locked || job.Checks++ >= 2) return false;
            job.Due = now + 100 * (1 << job.Checks);
            return true;
        }
        if (target is null && !job.Preset.Maximized) return false; // can't be resized
        if (job.Moves++ >= MaxMoves)
        {
            Locked.Remove(window); // don't fight an app that insists
            Log.Write($"{AppRule.AppId(AppWindow.ProgramPath(window))} would not stay in '{job.Preset.Name}'.");
            return false;
        }

        if (job.Preset.Maximized) ShowWindowAsync(window, SW_MAXIMIZE);
        else if (IsZoomed(window)) ShowWindowAsync(window, SW_SHOWNOACTIVATE);
        else if (!Move(window, target!.Value)) return false;
        job.Due = now + TickMs * job.Moves; // give slow apps more time on each try
        return true;
    }

    /// <summary>Checks the window's place and works out where it should go instead.</summary>
    private static bool IsPlaced(nint window, Job job, out PixelRect? target)
    {
        target = null;
        if (job.Preset!.Maximized) return IsZoomed(window) || !AppWindow.CanMaximize(window);
        if (!AppWindow.CanResize(window) || !AppWindow.TryGetScreen(window, out _, out var work) ||
            !AppWindow.TryGetRects(window, out var visible, out _)) return false;

        var wanted = Layout.Target(job.Preset, work);
        // Some apps have a minimum size. After a few tries accept the size they insist on, centered.
        var size = (visible.Width, visible.Height, job.Preset);
        if (job.Moves >= 3 || AcceptedSizes.TryGetValue(window, out var accepted) && accepted == size)
            wanted = Layout.Fit(wanted, visible.Width, visible.Height, work);
        target = wanted;
        if (IsZoomed(window) || !visible.IsNear(wanted)) return false;
        AcceptedSizes[window] = size;
        return true;
    }

    private static bool Move(nint window, PixelRect target)
    {
        if (!AppWindow.TryGetRects(window, out var visible, out var full)) return false;
        // Add back the invisible borders, so the part you see lands exactly on the target.
        int left = target.Left - (visible.Left - full.Left), top = target.Top - (visible.Top - full.Top);
        int right = target.Right + (full.Right - visible.Right), bottom = target.Bottom + (full.Bottom - visible.Bottom);
        if (SetWindowPos(window, 0, left, top, right - left, bottom - top,
                SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS)) return true;
        // Usually access denied: the app runs as administrator and Windowly doesn't.
        Log.Write($"Windows won't let {AppRule.AppId(AppWindow.ProgramPath(window))} be moved (error {Marshal.GetLastPInvokeError()}).");
        return false;
    }

    // ---- Locked windows ----

    private static void Lock(nint window, string app, WindowPreset preset)
    {
        if (_settings.FindRule(app) is not { Locked: true }) return;
        Locked[window] = preset;
        // Movement events are frequent, so listen only to the apps that need it.
        var pid = AppWindow.ProcessId(window);
        if (!LockHooks.ContainsKey(pid))
            LockHooks[pid] = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, 0, &OnWinEvent, pid, 0, 0);
    }

    private static void DropUnusedLockHooks()
    {
        var needed = Locked.Keys.Select(AppWindow.ProcessId).ToHashSet();
        foreach (var pid in LockHooks.Keys.Where(p => !needed.Contains(p)).ToArray())
        {
            UnhookWinEvent(LockHooks[pid]);
            LockHooks.Remove(pid);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnWinEvent(nint hook, uint e, nint window, int objectId, int childId, uint thread, uint time)
    {
        try
        {
            if (e == EVENT_SYSTEM_FOREGROUND) UpdateHotkeys();
            else if (objectId == 0 && childId == 0 && !Jobs.ContainsKey(window) && Locked.TryGetValue(window, out var preset))
            {
                Jobs[window] = new Job(window, Reason.Locked, preset) { Due = Environment.TickCount64 + 150 };
                Native.SetTimer(_agent, Timer, TickMs, 0);
            }
        }
        catch (Exception x)
        {
            Log.Write($"Window event: {x}"); // an exception must not cross back into Windows
        }
    }

    // ---- Shortcuts ----

    /// <summary>Gives the shortcuts up while an app that wants the keys for itself is in front.</summary>
    private static void UpdateHotkeys()
    {
        var front = _foregroundHook == 0 ? null : _settings.FindRule(AppRule.AppId(AppWindow.ProgramPath(GetForegroundWindow())));
        SetHotkeys(front is not { ShortcutsOff: true });
    }

    private static void SetHotkeys(bool on)
    {
        if (on == _hotkeysOn) return;
        _hotkeysOn = on;
        if (!on)
        {
            foreach (var id in Hotkeys) UnregisterHotKey(_agent, id);
            Hotkeys.Clear();
            return;
        }
        Register(SnapBackHotkey, _settings.SnapBackShortcut);
        for (var i = 0; i < _settings.Presets.Count; i++) Register(FirstPresetHotkey + i, _settings.Presets[i].Shortcut);
    }

    private static void Register(int id, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!Shortcut.TryParse(text, out var s)) Log.Write($"'{text}' isn't a shortcut Windowly can use.");
        else if (RegisterHotKey(_agent, id, s.Modifiers | MOD_NOREPEAT, s.Key)) Hotkeys.Add(id);
        else Log.Write($"{s} is already taken by another program or shortcut.");
    }

    private static void OnHotkey(int id)
    {
        var window = GetForegroundWindow();
        if (window == 0 || !AppWindow.IsAppWindow(window)) return;
        var preset = id == SnapBackHotkey
            ? _settings.PresetFor(AppRule.AppId(AppWindow.ProgramPath(window)))
            : _settings.Presets.ElementAtOrDefault(id - FirstPresetHotkey);
        if (preset is not null) Begin(window, Reason.Asked, preset);
    }
}
