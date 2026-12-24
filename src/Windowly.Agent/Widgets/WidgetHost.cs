using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Windowly.Core;
using static TerraFX.Interop.Windows.Windows;

namespace Windowly.Agent.Widgets;

/// <summary>
/// Puts the widgets on the desktop, one small window each, owned by the desktop so they stay behind
/// every app. The compositor moves the hands; this code wakes each minute, and every two seconds to
/// see whether a clock is covered, because moving hands nobody sees would waste power.
/// </summary>
internal static unsafe class WidgetHost
{
    public const nuint MinuteTimer = 20, CoverTimer = 21;
    private const string WindowClass = "Windowly.Widget";
    private const uint CmdRemove = 1, CmdStudio = 2, CmdKind = 10;

    private sealed class Widget : IDisposable
    {
        public required WidgetItem Item;
        public HWND Window;
        public bool Covered;
        public ComPtr<IDCompositionTarget> Target;
        public ComPtr<IDCompositionVisual2> Root;

        public void Dispose()
        {
            Target.Dispose();
            Root.Dispose();
            if (Window != HWND.NULL && IsWindow(Window)) DestroyWindow(Window);
            Window = HWND.NULL;
        }
    }

    private static readonly List<Widget> Shown = [];
    private static WidgetSettings _settings = new();
    private static Func<Func<Settings, Settings>, Settings> _save = null!;
    private static Action _openStudio = null!;
    private static Graphics? _graphics;
    private static nint _agent;
    private static bool _registered;
    private static HWINEVENTHOOK _windowsHook;

    public static void Start(nint agent, WidgetSettings settings, Func<Func<Settings, Settings>, Settings> save, Action openStudio)
    {
        (_agent, _save, _openStudio) = (agent, save, openStudio);
        Apply(settings);
    }

    public static void Stop() => Clear();

    public static void Apply(WidgetSettings settings)
    {
        if (settings.Look == _settings.Look && settings.CustomColor == _settings.CustomColor &&
            settings.Items.SequenceEqual(_settings.Items) && Shown.Count > 0) return;
        _settings = settings;
        Rebuild();
    }

    /// <summary>Screen, scaling, clock or Explorer changed: place and draw everything again.</summary>
    public static void Rebuild()
    {
        try { Build(); }
        catch (Exception e)
        {
            // The graphics device can disappear, for example after a driver update. Try once with a new one.
            Log.Write($"Widgets are being redrawn after a problem: {e.Message}");
            Clear();
            try { Build(); }
            catch (Exception again) { Log.Write($"Widgets can't be shown: {again}"); Clear(); }
        }
    }

    public static bool Handle(uint message, nuint wParam)
    {
        switch (message)
        {
            case WM.WM_TIMER when wParam == MinuteTimer:
                Minute();
                return true;
            case WM.WM_TIMER when wParam == CoverTimer:
                CheckCovered();
                return true;
            case WM.WM_DISPLAYCHANGE or WM.WM_TIMECHANGE:
            case WM.WM_SETTINGCHANGE when wParam is SPI.SPI_SETWORKAREA or SPI.SPI_SETCLIENTAREAANIMATION or 0:
            case WM.WM_POWERBROADCAST when wParam == PBT.PBT_APMRESUMEAUTOMATIC:
                if (_settings.Items.Count > 0) Native.SetTimer(_agent, MinuteTimer, 300, 0); // several arrive together
                _rebuildNext = true;
                return false;
            default:
                return false;
        }
    }

    private static bool _rebuildNext;

    private static void Minute()
    {
        if (_rebuildNext || DateTime.Now.Minute == 0) Rebuild(); // hourly, so the hands never drift
        else
        {
            try
            {
                foreach (var widget in Shown)
                    if (ClockWidget.HasText(widget.Item.Kind) || widget.Covered || !AnimationsOn) Draw(widget);
                _graphics?.Commit();
            }
            catch (Exception) { Rebuild(); }
        }
        ScheduleMinute();
    }

    private static void ScheduleMinute()
    {
        if (Shown.Count == 0) { Native.KillTimer(_agent, MinuteTimer); return; }
        var now = DateTime.Now;
        Native.SetTimer(_agent, MinuteTimer, (uint)(60_000 - now.Second * 1000 - now.Millisecond + 15), 0);
    }

    /// <summary>Watches for windows covering the clocks, only while there are moving hands.</summary>
    private static void WatchCover()
    {
        var needed = AnimationsOn && Shown.Any(w => ClockWidget.HasHands(w.Item.Kind));
        if (needed)
        {
            // Foreground, move and minimize events make a revealed clock start again right away.
            if (_windowsHook == HWINEVENTHOOK.NULL)
                _windowsHook = SetWinEventHook(EVENT.EVENT_SYSTEM_FOREGROUND, EVENT.EVENT_SYSTEM_MINIMIZEEND, HMODULE.NULL, &OnWindowEvent, 0, 0, 0);
            Native.SetTimer(_agent, CoverTimer, 250, 0);
            return;
        }
        Native.KillTimer(_agent, CoverTimer);
        if (_windowsHook != HWINEVENTHOOK.NULL) UnhookWinEvent(_windowsHook);
        _windowsHook = HWINEVENTHOOK.NULL;
    }

    [UnmanagedCallersOnly]
    private static void OnWindowEvent(HWINEVENTHOOK hook, uint e, HWND window, int objectId, int child, uint thread, uint time) =>
        Native.SetTimer(_agent, CoverTimer, 150, 0); // let the window finish moving first

    private static void CheckCovered()
    {
        Native.SetTimer(_agent, CoverTimer, 2000, 0);
        try
        {
            var changed = false;
            foreach (var widget in Shown)
            {
                if (!ClockWidget.HasHands(widget.Item.Kind) || IsCovered(widget.Window) is var covered && covered == widget.Covered) continue;
                widget.Covered = covered;
                Draw(widget);
                changed = true;
            }
            if (changed) _graphics?.Commit();
        }
        catch (Exception) { Rebuild(); }
    }

    /// <summary>True when no point of a fine grid over the widget is visible.</summary>
    private static bool IsCovered(HWND window)
    {
        RECT r;
        GetWindowRect(window, &r);
        const int steps = 8;
        for (var y = 0; y <= steps; y++)
            for (var x = 0; x <= steps; x++)
            {
                var point = new POINT { x = r.left + 2 + (r.right - r.left - 5) * x / steps, y = r.top + 2 + (r.bottom - r.top - 5) * y / steps };
                if (WindowFromPoint(point) == window) return false;
            }
        return true;
    }

    private static bool AnimationsOn
    {
        get
        {
            BOOL on = true;
            SystemParametersInfoW(SPI.SPI_GETCLIENTAREAANIMATION, 0, &on, 0);
            return on;
        }
    }

    private static void Clear()
    {
        foreach (var widget in Shown) widget.Dispose();
        Shown.Clear();
        _graphics?.Dispose();
        _graphics = null;
        Native.KillTimer(_agent, MinuteTimer);
        WatchCover();
    }

    /// <summary>The main screen's usable area in pixels, and its scaling.</summary>
    private static (RECT Work, float Scale) Screen()
    {
        var monitor = MonitorFromPoint(default, MONITOR.MONITOR_DEFAULTTOPRIMARY);
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        GetMonitorInfoW(monitor, &info);
        uint x = 96, y = 96;
        GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, &x, &y);
        return (info.rcWork, x / 96f);
    }

    private static WidgetGrid Grid(RECT work, float scale) => new((work.right - work.left) / scale, (work.bottom - work.top) / scale);

    private static void Build()
    {
        _rebuildNext = false;
        if (_settings.Items.Count == 0) { Clear(); return; }
        _graphics ??= new Graphics();

        var (work, scale) = Screen();
        var wanted = Grid(work, scale).Arrange(_settings.Items);
        foreach (var gone in Shown.Where(w => !IsWindow(w.Window) || wanted.All(i => i.Id != w.Item.Id)).ToArray())
        {
            Shown.Remove(gone);
            gone.Dispose();
        }
        foreach (var item in wanted)
        {
            var widget = Shown.Find(w => w.Item.Id == item.Id);
            if (widget is null) Shown.Add(widget = Create(item));
            widget.Item = item;
            Place(widget);
            Draw(widget);
        }
        _graphics.Commit();
        foreach (var widget in Shown) ShowWindow(widget.Window, SW.SW_SHOWNOACTIVATE);
        ScheduleMinute();
        WatchCover();
    }

    private static Widget Create(WidgetItem item)
    {
        var instance = GetModuleHandleW(null);
        fixed (char* name = WindowClass, title = "Windowly widget", desktop = "Progman")
        {
            if (!_registered)
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WindowProc, hInstance = instance, lpszClassName = name,
                    hCursor = LoadCursorW(HINSTANCE.NULL, IDC.IDC_ARROW),
                };
                if (RegisterClassExW(&wc) == 0) throw new InvalidOperationException("Could not register the widget window");
                _registered = true;
            }
            var widget = new Widget { Item = item };
            widget.Window = CreateWindowExW(WS.WS_EX_TOOLWINDOW | WS.WS_EX_NOACTIVATE | WS.WS_EX_NOREDIRECTIONBITMAP, name, title,
                unchecked((uint)WS.WS_POPUP), 0, 0, 10, 10, FindWindowW(desktop, null), HMENU.NULL, instance, null);
            if (widget.Window == HWND.NULL) throw new InvalidOperationException("Could not create a widget window");
            fixed (IDCompositionTarget** t = widget.Target) Graphics.Check(_graphics!.Composition->CreateTargetForHwnd(widget.Window, true, t));
            return widget;
        }
    }

    private static void Place(Widget widget)
    {
        var (work, scale) = Screen();
        var (x, y) = Grid(work, scale).Position(widget.Item.Column, widget.Item.Row);
        var (w, h) = widget.Item.Span;
        SetWindowPos(widget.Window, HWND.HWND_BOTTOM, work.left + (int)Math.Round(x * scale), work.top + (int)Math.Round(y * scale),
            (int)Math.Ceiling(WidgetGrid.Length(w) * scale), (int)Math.Ceiling(WidgetGrid.Length(h) * scale), SWP.SWP_NOACTIVATE);
    }

    private static void Draw(Widget widget)
    {
        var g = _graphics!;
        var scale = Screen().Scale;
        var (columns, rows) = widget.Item.Span;
        float width = WidgetGrid.Length(columns), height = WidgetGrid.Length(rows);
        var palette = WidgetPalette.For(_settings.Look, _settings.CustomColor);
        var now = DateTime.Now;

        using ComPtr<IDCompositionVisual2> root = default, body = default;
        Graphics.Check(g.Composition->CreateVisual(root.GetAddressOf()));
        Graphics.Check(g.Composition->CreateVisual(body.GetAddressOf()));
        g.Draw(body.Get(), width, height, scale, c => ClockWidget.DrawBody(c, widget.Item.Kind, width, height, palette, now));
        Graphics.AddOnTop(root.Get(), body.Get());
        ClockWidget.AddHands(g, root.Get(), widget.Item.Kind, scale, palette, DateTime.Now, AnimationsOn, AnimationsOn && !widget.Covered);
        Graphics.Check(widget.Target.Get()->SetRoot((IDCompositionVisual*)root.Get()));
        widget.Root.Dispose();
        widget.Root = new ComPtr<IDCompositionVisual2>(root.Get());
    }

    [UnmanagedCallersOnly]
    private static LRESULT WindowProc(HWND window, uint message, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            switch (message)
            {
                case WM.WM_NCHITTEST: return HTCAPTION; // the whole widget can be dragged
                case WM.WM_MOUSEACTIVATE: return MA.MA_NOACTIVATE;
                case WM.WM_NCLBUTTONDBLCLK: return 0;
                case WM.WM_WINDOWPOSCHANGING:
                    ((WINDOWPOS*)(nint)lParam)->hwndInsertAfter = HWND.HWND_BOTTOM;
                    break;
                case WM.WM_EXITSIZEMOVE:
                    Dropped(window);
                    return 0;
                case WM.WM_NCRBUTTONUP:
                    ShowMenu(window, (short)(nint)lParam, (short)((nint)lParam >> 16));
                    return 0;
            }
        }
        catch (Exception e)
        {
            Log.Write($"Widget message {message:X}: {e}"); // must not cross back into Windows
        }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    private static void Dropped(HWND window)
    {
        if (Shown.Find(w => w.Window == window) is not { } widget) return;
        RECT r;
        GetWindowRect(window, &r);
        var (work, scale) = Screen();
        var grid = Grid(work, scale);
        var (column, row) = grid.Nearest((r.left - work.left) / scale, (r.top - work.top) / scale, widget.Item.Span);
        if (grid.FindSpot(widget.Item with { Column = column, Row = row }, Shown.Select(w => w.Item)) is { } spot)
            widget.Item = widget.Item with { Column = spot.Column, Row = spot.Row };
        Place(widget);
        SaveItems(s => s.Replace(widget.Item));
    }

    private static void ShowMenu(HWND window, int x, int y)
    {
        if (Shown.Find(w => w.Window == window) is not { } widget) return;
        var menu = Native.CreatePopupMenu();
        foreach (var kind in Enum.GetValues<WidgetKind>())
            Native.AppendMenu(menu, kind == widget.Item.Kind ? Native.MF_CHECKED : 0, CmdKind + (uint)kind, WidgetItem.NameOf(kind));
        Native.AppendMenu(menu, Native.MF_SEPARATOR, 0, null);
        Native.AppendMenu(menu, 0, CmdStudio, "Change look in Studio");
        Native.AppendMenu(menu, 0, CmdRemove, "Remove widget");
        Native.SetForegroundWindow(_agent); // otherwise the menu won't close when you click elsewhere
        var command = (uint)Native.TrackPopupMenuEx(menu, Native.TPM_RIGHTBUTTON | Native.TPM_NONOTIFY | Native.TPM_RETURNCMD, x, y, _agent, 0);
        Native.DestroyMenu(menu);

        if (command == CmdStudio) _openStudio();
        else if (command == CmdRemove) SaveItems(s => s.Remove(widget.Item.Id));
        else if (command >= CmdKind && widget.Item with { Kind = (WidgetKind)(command - CmdKind) } is var changed && changed != widget.Item)
        {
            var (work, scale) = Screen();
            if (Grid(work, scale).FindSpot(changed, Shown.Select(w => w.Item)) is { } spot)
                SaveItems(s => s.Replace(changed with { Column = spot.Column, Row = spot.Row }));
        }
    }

    private static void SaveItems(Func<WidgetSettings, WidgetSettings> change) =>
        Apply(_save(s => s with { Widgets = change(s.Widgets) }).Widgets);
}
