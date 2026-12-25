using System.Runtime.InteropServices;
using Windowly.Agent.Dock;
using Windowly.Agent.Widgets;
using Windowly.Core;
using Windowly.Core.Icons;
using static Windowly.Agent.Native;

namespace Windowly.Agent;

/// <summary>
/// The always-on part: one hidden window, one tray icon, one thread. It sleeps until Windows
/// sends a message or the settings folder changes, so it uses no CPU while idle.
/// </summary>
internal static unsafe class Agent
{
    public const string WindowClass = "Windowly.Agent";
    public const uint OpenStudioMessage = WM_APP + 2;

    private const uint TrayMessage = WM_APP + 1;
    private const nuint ReloadTimer = 1, TrayRetryTimer = 2, IconTimer = 3, RestTimer = 4;
    private const nint AppIconResource = 32512;
    private const nuint CmdStudio = 1, CmdStartup = 2, CmdFolder = 3, CmdQuit = 4, CmdUndoLayout = 5, CmdLayout = 100;

    private static readonly SettingsStore Store = new(AppPaths.SettingsFile);
    private static readonly Autostart Startup = new();
    private static Settings _settings = new();
    private static DateTime _settingsStamp;
    private static nint _window, _icon, _startMenu = InvalidHandle;
    private static string? _icons;
    private static uint _taskbarCreated;

    public static int Run()
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        if (Store.TryLoad(out _settings) && !File.Exists(AppPaths.SettingsFile)) Store.Save(_settings);
        _settingsStamp = File.GetLastWriteTimeUtc(AppPaths.SettingsFile);
        ApplySettings();

        UseDarkMenus();
        CreateHiddenWindow();
        AddTrayIcon();
        WindowManager.Start(_window, _settings.Windows);
        WidgetHost.Start(_window, _settings.Widgets, change => _settings = Store.Update(change), () => OpenStudio("--widgets"));
        DockHost.Start(_window, _settings, change => _settings = Store.Update(change), () => OpenStudio("--dock"));

        FollowIcons();

        var folder = FindFirstChangeNotification(AppPaths.DataDir, false,
            FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_LAST_WRITE);
        if (folder == InvalidHandle) Log.Write("Can't watch the settings folder; changes apply after a restart.");

        var code = MessageLoop(folder);
        if (folder != InvalidHandle) FindCloseChangeNotification(folder);
        return code;
    }

    private static int MessageLoop(nint folder)
    {
        var handles = stackalloc nint[2];
        while (true)
        {
            var count = 0u;
            if (folder != InvalidHandle) handles[count++] = folder;
            if (_startMenu != InvalidHandle) handles[count++] = _startMenu;
            var woke = MsgWaitForMultipleObjectsEx(count, handles, INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
            if (woke < count && handles[woke] == _startMenu)
            {
                FindNextChangeNotification(_startMenu);
                SetTimer(_window, IconTimer, 5000, 0); // an app is being installed or updated; let it finish
            }
            else if (woke < count)
            {
                FindNextChangeNotification(folder);
                SetTimer(_window, ReloadTimer, 150, 0); // editors save in several steps; wait for the last one
            }
            while (PeekMessage(out var msg, 0, 0, 0, PM_REMOVE))
            {
                if (msg.message == WM_QUIT) return (int)msg.wParam;
                TranslateMessage(msg);
                DispatchMessage(msg);
            }
            if (Graphics.WasUsed)
            {
                Graphics.WasUsed = false;
                SetTimer(_window, RestTimer, 3000, 0); // starts over with every drawing, so it fires once all is quiet
            }
        }
    }

    private static void ReloadSettings()
    {
        var stamp = File.GetLastWriteTimeUtc(AppPaths.SettingsFile);
        if (stamp == _settingsStamp) return;
        _settingsStamp = stamp;
        if (!Store.TryLoad(out var loaded)) return; // keep the last good settings
        _settings = loaded;
        ApplySettings();
        WindowManager.Apply(_settings.Windows);
        WidgetHost.Apply(_settings.Widgets);
        DockHost.Apply(_settings);
        FollowIcons();
    }

    /// <summary>
    /// Icons are made by a separate run of this program that closes when it is done, so they never
    /// take memory here. It is also needed when they were just turned off, to put the originals back.
    /// </summary>
    private static void FollowIcons()
    {
        var on = _settings.Icons.InStart;
        if (on != (_startMenu != InvalidHandle))
        {
            if (on) _startMenu = FindFirstChangeNotification(StartPlace.Own.Shortcuts, true, FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_LAST_WRITE);
            else
            {
                FindCloseChangeNotification(_startMenu);
                _startMenu = InvalidHandle;
            }
        }
        var wanted = on ? $"{_settings.Widgets.Look}{_settings.Widgets.CustomColor}{string.Join("|", _settings.Icons.Choices)}" : "";
        if (wanted == _icons) return;
        _icons = wanted;
        if (on || Directory.Exists(StartPlace.Own.Originals)) MakeIcons();
    }

    private static void MakeIcons()
    {
        KillTimer(_window, IconTimer);
        ShellExecute(0, "open", Environment.ProcessPath!, "--icons", null, SW_SHOWNORMAL);
    }

    private static void ApplySettings()
    {
        if (AppPaths.IsIsolated) return;
        try { Startup.Apply(_settings.StartAtSignIn, Environment.ProcessPath!); }
        catch (Exception e) { Log.Write($"Could not change sign-in startup: {e.Message}"); }
    }

    private static void CreateHiddenWindow()
    {
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        var instance = GetModuleHandle(0);
        fixed (char* name = WindowClass)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WindowProc,
                hInstance = instance,
                lpszClassName = name,
            };
            if (RegisterClassEx(wc) == 0) throw new InvalidOperationException("RegisterClassEx failed");
        }
        // A normal, never-shown window: message-only windows don't hear when Explorer restarts.
        _window = CreateWindowEx(0, WindowClass, "Windowly", 0, 0, 0, 0, 0, 0, 0, instance, 0);
        if (_window == 0) throw new InvalidOperationException("CreateWindowEx failed");
    }

    private static NOTIFYICONDATAW TrayData() => new()
    {
        cbSize = (uint)sizeof(NOTIFYICONDATAW),
        hWnd = _window,
        uID = 1,
    };

    private static void AddTrayIcon()
    {
        if (_icon == 0)
        {
            var size = GetSystemMetricsForDpi(SM_CXSMICON, GetDpiForSystem());
            LoadIconWithScaleDown(GetModuleHandle(0), AppIconResource, size, size, out _icon);
        }

        var data = TrayData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
        data.uCallbackMessage = TrayMessage;
        data.hIcon = _icon;
        "Windowly".AsSpan().CopyTo(new Span<char>(data.szTip, 128));

        if (!ShellNotifyIcon(NIM_ADD, data) && !ShellNotifyIcon(NIM_MODIFY, data)) // the second is for when it is still there
        {
            SetTimer(_window, TrayRetryTimer, 2000, 0); // right after sign-in the taskbar may not be ready
            return;
        }
        KillTimer(_window, TrayRetryTimer);
        data.uVersion = NOTIFYICON_VERSION_4;
        ShellNotifyIcon(NIM_SETVERSION, data);
    }

    [UnmanagedCallersOnly]
    private static nint WindowProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        try
        {
            if (DockHost.Handle(msg, wParam, lParam)) return 0;
            if (WindowManager.Handle(msg, wParam, lParam) || WidgetHost.Handle(msg, wParam)) return 0;
            switch (msg)
            {
                case TrayMessage:
                    switch ((uint)lParam & 0xFFFF)
                    {
                        case NIN_SELECT or NIN_KEYSELECT: OpenStudio(); break;
                        case WM_CONTEXTMENU: ShowMenu((short)wParam, (short)(wParam >> 16)); break;
                    }
                    return 0;
                case OpenStudioMessage:
                    OpenStudio();
                    return 0;
                case WM_TIMER when wParam == ReloadTimer:
                    KillTimer(hwnd, ReloadTimer);
                    ReloadSettings();
                    return 0;
                case WM_TIMER when wParam == RestTimer:
                    if (DockHost.IsInUse) return 0; // tries again later
                    KillTimer(hwnd, RestTimer);
                    Graphics.Rest();
                    return 0;
                case WM_TIMER when wParam == IconTimer:
                    MakeIcons();
                    return 0;
                case WM_TIMER when wParam == TrayRetryTimer:
                    AddTrayIcon();
                    return 0;
                case WM_CLOSE:
                    DestroyWindow(hwnd);
                    return 0;
                case WM_DESTROY:
                    WindowManager.Stop();
                    WidgetHost.Stop();
                    DockHost.Stop();
                    ShellNotifyIcon(NIM_DELETE, TrayData());
                    if (_icon != 0) DestroyIcon(_icon);
                    PostQuitMessage(0);
                    return 0;
            }
            if (msg == _taskbarCreated && msg != 0)
            {
                AddTrayIcon();
                if (Taskbar.IsAsking) return 0; // only Windowly itself, and the desktop is still there
                DockHost.TaskbarCreated();
                WidgetHost.Rebuild(); // the old desktop took its widgets with it
            }
        }
        catch (Exception e)
        {
            Log.Write($"Message {msg:X}: {e}"); // an exception must not cross back into Windows
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private static void ShowMenu(int x, int y)
    {
        var menu = CreatePopupMenu();
        AppendMenu(menu, MF_STRING, CmdStudio, "Open Windowly Studio");
        AppendMenu(menu, MF_STRING, CmdFolder, "Open settings folder");
        var layouts = _settings.Widgets.Layouts;
        if (layouts.Count > 0)
        {
            var list = CreatePopupMenu(); // Windows removes it together with the menu it is in
            for (var i = 0; i < layouts.Count; i++)
                AppendMenu(list, MF_STRING | (_settings.Widgets.IsShowing(layouts[i]) ? MF_CHECKED : 0), CmdLayout + (nuint)i, layouts[i].Name.Replace("&", "&&"));
            if (_settings.Widgets.Previous is not null)
            {
                AppendMenu(list, MF_SEPARATOR, 0, null);
                AppendMenu(list, MF_STRING, CmdUndoLayout, "Undo last layout");
            }
            AppendMenu(menu, MF_POPUP, (nuint)list, "Layouts");
        }
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        AppendMenu(menu, MF_STRING | (_settings.StartAtSignIn ? MF_CHECKED : 0), CmdStartup, "Start at sign-in");
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        AppendMenu(menu, MF_STRING, CmdQuit, "Quit Windowly");
        SetMenuDefaultItem(menu, (uint)CmdStudio, 0);

        SetForegroundWindow(_window); // otherwise the menu won't close when you click elsewhere
        var command = (nuint)TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_BOTTOMALIGN | TPM_NONOTIFY | TPM_RETURNCMD, x, y, _window, 0);
        DestroyMenu(menu);

        switch (command)
        {
            case CmdStudio: OpenStudio(); break;
            case CmdFolder: ShellExecute(0, "open", AppPaths.DataDir, null, null, SW_SHOWNORMAL); break;
            case CmdStartup:
                _settings = Store.Update(s => s with { StartAtSignIn = !s.StartAtSignIn });
                ApplySettings(); // the folder watch then picks up anything else in the file
                break;
            case CmdQuit: DestroyWindow(_window); break;
            case CmdUndoLayout: ChangeLayout(w => w.UndoLayout()); break;
            case >= CmdLayout when (int)(command - CmdLayout) is var i && i < layouts.Count: ChangeLayout(w => w.ApplyLayout(layouts[i].Id)); break;
        }
    }

    private static void ChangeLayout(Func<WidgetSettings, WidgetSettings> change)
    {
        _settings = Store.Update(s => s with { Widgets = change(s.Widgets) });
        WidgetHost.Apply(_settings.Widgets);
        DockHost.Apply(_settings);
        FollowIcons();
    }

    private static void OpenStudio(string? page = null)
    {
        var studio = Path.Combine(AppContext.BaseDirectory, "Studio", "Windowly.Studio.exe");
        if (ShellExecute(0, "open", studio, page, null, SW_SHOWNORMAL) <= 32)
        {
            Log.Write($"Could not open {studio}");
            MessageBox(0, $"Windowly Studio could not be opened from:\n{studio}", "Windowly", MB_ICONERROR);
        }
    }
}
