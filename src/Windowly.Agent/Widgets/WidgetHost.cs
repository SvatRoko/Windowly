using System.Collections.Concurrent;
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
    public const nuint MinuteTimer = 20, CoverTimer = 21, MusicTimer = 22;
    private const uint MusicMessage = Native.WM_APP + 10, PhotoMessage = Native.WM_APP + 11, CalendarMessage = Native.WM_APP + 12, WeatherMessage = Native.WM_APP + 13;
    private const string WindowClass = "Windowly.Widget";
    private const uint CmdRemove = 1, CmdStudio = 2, CmdNextPhoto = 3, CmdEdit = 4, CmdChecklist = 5, CmdKind = 10;

    private sealed class Widget : IDisposable
    {
        public required WidgetItem Item;
        public HWND Window;
        public bool Covered;
        public ComPtr<IDCompositionTarget> Target;
        public ComPtr<IDCompositionVisual2> Root;
        public ComPtr<IDCompositionRectangleClip> Progress;
        public WidgetButton Hover, Pressed;
        public bool Tracking;
        public Photo? Photo;
        public string WantedPhoto = "";
        public int Skipped;
        public string Signature = "";

        public (float Width, float Height) Size => (WidgetGrid.Length(Item.Span.Columns), WidgetGrid.Length(Item.Span.Rows));

        public void Dispose()
        {
            Progress.Dispose();
            Target.Dispose();
            Root.Dispose();
            if (Window != HWND.NULL && IsWindow(Window)) DestroyWindow(Window);
            Window = HWND.NULL;
        }
    }

    private static readonly List<Widget> Shown = [];
    private static readonly ConcurrentQueue<(string Id, Photo Photo)> LoadedPhotos = [];
    private static Track? _track;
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

    public static void Stop()
    {
        Clear();
        MusicPlayer.Stop();
    }

    public static void Apply(WidgetSettings settings)
    {
        if (settings.Look == _settings.Look && settings.CustomColor == _settings.CustomColor &&
            settings.WeekStartsOnMonday == _settings.WeekStartsOnMonday && settings.Calendars.SequenceEqual(_settings.Calendars) && settings.Place == _settings.Place &&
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
            Graphics.Forget();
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
            case MusicMessage:
                MusicChanged();
                return true;
            case CalendarMessage or WeatherMessage:
                TextChanged();
                return true;
            case PhotoMessage:
                PhotosLoaded();
                return true;
            case WM.WM_TIMER when wParam == MusicTimer:
                MoveProgress();
                return true;
            case WM.WM_TIMER when wParam == CoverTimer:
                CheckCovered();
                return true;
            case WM.WM_DISPLAYCHANGE or WM.WM_TIMECHANGE:
            case WM.WM_SETTINGCHANGE when wParam is SPI.SPI_SETWORKAREA or SPI.SPI_SETCLIENTAREAANIMATION or 0:
            case WM.WM_POWERBROADCAST when wParam == PBT.PBT_APMRESUMEAUTOMATIC:
                if (message == WM.WM_POWERBROADCAST)
                {
                    CalendarSync.Hurry();
                    WeatherSync.Hurry();
                }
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
                {
                    if (widget.Item.Family == WidgetFamily.Photos)
                    {
                        if (widget.Photo is { Picture: null }) widget.WantedPhoto = ""; // the folder may be back
                        AskForPhoto(widget);
                    }
                    else if (ClockWidget.HasText(widget.Item.Kind) || ClockWidget.HasHands(widget.Item.Kind) && (widget.Covered || !AnimationsOn)) Draw(widget);
                }
                _graphics?.Commit();
                TextChanged();
                FollowCalendars();
                FollowWeather();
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

    /// <summary>Redraws calendars, notes and weather whose words are different now, such as after midnight.</summary>
    private static void TextChanged()
    {
        try
        {
            var changed = false;
            foreach (var widget in Shown)
            {
                if (Signature(widget.Item) == widget.Signature) continue;
                Draw(widget);
                changed = true;
            }
            if (changed) _graphics?.Commit();
        }
        catch (Exception) { Rebuild(); }
    }

    private static string Signature(WidgetItem item) => item.Family switch
    {
        WidgetFamily.Calendar => CalendarWidget.Signature(item.Kind, DateTime.Now),
        WidgetFamily.Notes => NoteWidget.Edited(item, DateTime.Now),
        WidgetFamily.Weather => WeatherWidget.Signature(item.Kind, _settings.Place),
        _ => "",
    };

    private static void FollowWeather()
    {
        var agent = _agent;
        WeatherSync.Update(_settings.Items.Any(i => i.Family == WidgetFamily.Weather), _settings.Place, () => Native.PostMessage(agent, WeatherMessage, 0, 0));
    }

    private static void FollowCalendars()
    {
        var agent = _agent;
        var wanted = _settings.Items.Any(i => i.Family == WidgetFamily.Calendar && i.Kind != WidgetKind.MonthCalendar);
        CalendarSync.Update(wanted ? _settings.Calendars : [], () => Native.PostMessage(agent, CalendarMessage, 0, 0));
    }

    private static void MusicChanged()
    {
        var old = _track;
        _track = MusicPlayer.Latest;
        if (_track is null ? old is null : _track.LooksLike(old))
        {
            MoveProgress(); // only the position is new
            return;
        }
        try
        {
            foreach (var widget in Shown.Where(w => w.Item.Family == WidgetFamily.Music)) Draw(widget);
            _graphics?.Commit();
        }
        catch (Exception) { Rebuild(); }
        MoveProgress();
    }

    /// <summary>Brings visible progress bars up to date and sleeps until they need the next step.</summary>
    private static void MoveProgress()
    {
        Native.KillTimer(_agent, MusicTimer);
        if (_track is not { } track || _graphics is null) return;
        var scale = Screen().Scale;
        var any = false;
        foreach (var widget in Shown)
        {
            if (widget.Covered || widget.Progress.Get() == null) continue;
            MusicWidget.SetProgress(widget.Progress.Get(), scale, track);
            any = true;
        }
        if (!any) return;
        _graphics.Commit();
        if (track.Playing && track.Progress < 1) Native.SetTimer(_agent, MusicTimer, MusicWidget.StepMilliseconds(scale, track), 0);
    }

    /// <summary>Loads the picture due now, unless it is already there or on its way.</summary>
    private static void AskForPhoto(Widget widget)
    {
        var item = widget.Item;
        if (item.Source.Length == 0) { widget.Photo = null; widget.WantedPhoto = ""; return; }
        var scale = Screen().Scale;
        var (w, h) = widget.Size;
        int width = (int)Math.Ceiling(w * scale), height = (int)Math.Ceiling(h * scale);
        var turn = PhotoRotation.Turn(DateTime.UtcNow, item.Minutes) + widget.Skipped;
        var key = $"{item.Source}|{(Directory.Exists(item.Source) ? turn : 0)}|{width}x{height}";
        if (key == widget.WantedPhoto) return;
        widget.WantedPhoto = key;
        _ = Task.Run(() =>
        {
            LoadedPhotos.Enqueue((item.Id, PhotoWidget.Load(item, key, turn, width, height)));
            Native.PostMessage(_agent, PhotoMessage, 0, 0);
        });
    }

    /// <summary>Decoding needs far more memory than showing the result. It happens rarely, so tidy up at once.</summary>
    private static void GiveBackMemory()
    {
        if (LoadedPhotos.IsEmpty) _ = Task.Run(() => GC.Collect(2, GCCollectionMode.Aggressive, true, true));
    }

    private static void PhotosLoaded()
    {
        try
        {
            while (LoadedPhotos.TryDequeue(out var loaded))
            {
                if (Shown.Find(w => w.Item.Id == loaded.Id) is not { } widget || widget.WantedPhoto != loaded.Photo.Key) continue;
                widget.Photo = loaded.Photo;
                Draw(widget);
            }
            _graphics?.Commit();
            GiveBackMemory();
        }
        catch (Exception) { Rebuild(); }
    }

    /// <summary>True for widgets that move, and so should rest while nobody sees them.</summary>
    private static bool Moves(WidgetKind kind) => ClockWidget.HasHands(kind) && AnimationsOn || kind == WidgetKind.MediumMusic;

    /// <summary>Watches for windows covering widgets, only while there are some that move.</summary>
    private static void WatchCover()
    {
        var needed = Shown.Any(w => Moves(w.Item.Kind));
        if (needed)
        {
            // Foreground, move and minimize events make a revealed widget start again right away.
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
                if (!Moves(widget.Item.Kind) || IsCovered(widget.Window) is var covered && covered == widget.Covered) continue;
                widget.Covered = covered;
                if (ClockWidget.HasHands(widget.Item.Kind)) Draw(widget);
                changed = true;
            }
            if (!changed) return;
            _graphics?.Commit();
            MoveProgress();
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
        Native.KillTimer(_agent, MusicTimer);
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
        FollowMusic();
        FollowCalendars();
        FollowWeather();
        if (_settings.Items.Count == 0) { Clear(); return; }
        _graphics ??= Graphics.Share();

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
            if (item.Family == WidgetFamily.Photos) AskForPhoto(widget);
            Draw(widget);
        }
        _graphics.Commit();
        foreach (var widget in Shown) ShowWindow(widget.Window, SW.SW_SHOWNOACTIVATE);
        ScheduleMinute();
        WatchCover();
        MoveProgress();
    }

    private static void FollowMusic()
    {
        if (_settings.Items.Any(i => i.Family == WidgetFamily.Music))
        {
            var agent = _agent;
            MusicPlayer.Start(() => Native.PostMessage(agent, MusicMessage, 0, 0));
            return;
        }
        MusicPlayer.Stop();
        _track = null;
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
        var (width, height) = widget.Size;
        var item = widget.Item;
        var palette = WidgetPalette.For(_settings.Look, _settings.CustomColor, item.Family, _track?.Color);
        var now = DateTime.Now;
        widget.Signature = Signature(item);

        using ComPtr<IDCompositionVisual2> root = default, body = default;
        Graphics.Check(g.Composition->CreateVisual(root.GetAddressOf()));
        Graphics.Check(g.Composition->CreateVisual(body.GetAddressOf()));
        g.Draw(body.Get(), width, height, scale, c =>
        {
            switch (item.Family)
            {
                case WidgetFamily.Music: MusicWidget.DrawBody(c, item.Kind, width, height, palette, _track, widget.Hover); break;
                case WidgetFamily.Photos: PhotoWidget.DrawBody(c, item, width, height, palette, widget.Photo, widget.Hover); break;
                case WidgetFamily.Calendar: CalendarWidget.DrawBody(c, item.Kind, width, height, palette, now, _settings.WeekStartsOnMonday ? DayOfWeek.Monday : DayOfWeek.Sunday, widget.Hover); break;
                case WidgetFamily.Notes: NoteWidget.DrawBody(c, item, width, height, palette, now, widget.Hover); break;
                case WidgetFamily.Weather: WeatherWidget.DrawBody(c, item.Kind, width, height, palette, _settings.Place, widget.Hover); break;
                default: ClockWidget.DrawBody(c, item.Kind, width, height, palette, now); break;
            }
        });
        Graphics.AddOnTop(root.Get(), body.Get());
        ClockWidget.AddHands(g, root.Get(), widget.Item.Kind, scale, palette, DateTime.Now, AnimationsOn, AnimationsOn && !widget.Covered);
        widget.Progress.Dispose();
        widget.Progress = MusicWidget.HasProgress(item.Kind, _track) ? MusicWidget.AddProgress(g, root.Get(), scale, palette, _track!) : default;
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
                case WM.WM_NCHITTEST: // everything except the buttons can be dragged
                    RECT r;
                    GetWindowRect(window, &r);
                    return ButtonAt(window, (short)(nint)lParam - r.left, (short)((nint)lParam >> 16) - r.top) == WidgetButton.None ? HTCAPTION : HTCLIENT;
                case WM.WM_MOUSEMOVE:
                    Hover(window, ButtonAt(window, (short)(nint)lParam, (short)((nint)lParam >> 16)), true);
                    return 0;
                case WM.WM_MOUSELEAVE:
                    Hover(window, WidgetButton.None, false);
                    return 0;
                case WM.WM_LBUTTONDOWN or WM.WM_LBUTTONDBLCLK:
                    if (Shown.Find(w => w.Window == window) is { } down) down.Pressed = ButtonAt(window, (short)(nint)lParam, (short)((nint)lParam >> 16));
                    return 0;
                case WM.WM_LBUTTONUP:
                    Click(window, ButtonAt(window, (short)(nint)lParam, (short)((nint)lParam >> 16)));
                    return 0;
                case WM.WM_MOUSEACTIVATE: return MA.MA_NOACTIVATE;
                case WM.WM_NCLBUTTONDBLCLK:
                    Open(window);
                    return 0;
                case WM.WM_WINDOWPOSCHANGING:
                    ((WINDOWPOS*)(nint)lParam)->hwndInsertAfter = HWND.HWND_BOTTOM;
                    break;
                case WM.WM_EXITSIZEMOVE:
                    Dropped(window);
                    return 0;
                case WM.WM_RBUTTONUP:
                    POINT cursor;
                    GetCursorPos(&cursor);
                    ShowMenu(window, cursor.x, cursor.y);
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

    private static WidgetButton ButtonAt(HWND window, int clientX, int clientY)
    {
        if (Shown.Find(w => w.Window == window) is not { } widget) return WidgetButton.None;
        var scale = Screen().Scale;
        var (width, height) = widget.Size;
        float x = clientX / scale, y = clientY / scale;
        return widget.Item.Family switch
        {
            WidgetFamily.Music => MusicWidget.ButtonAt(widget.Item.Kind, x, y, _track),
            WidgetFamily.Photos => PhotoWidget.ButtonAt(widget.Item, width, height, x, y),
            WidgetFamily.Calendar => CalendarWidget.ButtonAt(widget.Item.Kind, height, x, y),
            WidgetFamily.Notes => NoteWidget.ButtonAt(widget.Item, width, height, x, y),
            WidgetFamily.Weather => WeatherWidget.ButtonAt(height, x, y),
            _ => WidgetButton.None,
        };
    }

    private static void Hover(HWND window, WidgetButton over, bool inside)
    {
        if (Shown.Find(w => w.Window == window) is not { } widget) return;
        if (!inside) (widget.Tracking, widget.Pressed) = (false, WidgetButton.None);
        else if (!widget.Tracking)
        {
            var track = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TME.TME_LEAVE, hwndTrack = window };
            widget.Tracking = TrackMouseEvent(&track);
        }
        if (over == widget.Hover) return;
        widget.Hover = over;
        Draw(widget);
        _graphics?.Commit();
    }

    private static void Click(HWND window, WidgetButton over)
    {
        if (Shown.Find(w => w.Window == window) is not { } widget) return;
        var button = widget.Pressed;
        widget.Pressed = WidgetButton.None;
        if (button != over) return; // let go somewhere else
        switch (button)
        {
            case WidgetButton.Previous: MusicPlayer.Previous(); break;
            case WidgetButton.Next: MusicPlayer.Next(); break;
            case WidgetButton.Play when _track is null: Native.ShellExecute(0, "open", "spotify:", null, null, Native.SW_SHOWNORMAL); break;
            case WidgetButton.Play: MusicPlayer.Toggle(); break;
            case WidgetButton.Choose when widget.Item.Family == WidgetFamily.Notes: EditNote(widget); break;
            case WidgetButton.Choose: _openStudio(); break;
            case >= NoteWidget.FirstTick:
                var line = button - NoteWidget.FirstTick;
                SaveItems(s => s.Edit(widget.Item.Id, n => n with { Text = Note.Toggle(n.Text, line) }));
                break;
        }
    }

    /// <summary>A double-click opens what the widget shows: the photo, music app, calendar, note or forecast.</summary>
    private static void Open(HWND window)
    {
        if (Shown.Find(w => w.Window == window) is not { } widget) return;
        if (widget.Item.Family == WidgetFamily.Photos && widget.Photo is { Path.Length: > 0 } photo)
            Native.ShellExecute(0, "open", photo.Path, null, null, Native.SW_SHOWNORMAL);
        else if (widget.Item.Family == WidgetFamily.Notes) EditNote(widget);
        else if (widget.Item.Family == WidgetFamily.Calendar) Native.ShellExecute(0, "open", "https://calendar.google.com/", null, null, Native.SW_SHOWNORMAL);
        else if (widget.Item.Family == WidgetFamily.Weather)
            Native.ShellExecute(0, "open", "https://www.google.com/search?q=" + Uri.EscapeDataString($"weather {_settings.Place?.Name}".Trim()), null, null, Native.SW_SHOWNORMAL);
        else if (widget.Item.Family == WidgetFamily.Music)
        {
            var app = _track is null || _track.App.Contains("spotify", StringComparison.OrdinalIgnoreCase) ? "spotify:" : @"shell:AppsFolder\" + _track.App;
            Native.ShellExecute(0, "open", app, null, null, Native.SW_SHOWNORMAL);
        }
    }

    /// <summary>Notes are written in a small Studio window that opens on top of the widget.</summary>
    private static void EditNote(Widget widget)
    {
        RECT r;
        GetWindowRect(widget.Window, &r);
        var studio = Path.Combine(AppContext.BaseDirectory, "Studio", "Windowly.Studio.exe");
        if (Native.ShellExecute(0, "open", studio, $"--note {widget.Item.Id} {r.left} {r.top}", null, Native.SW_SHOWNORMAL) <= 32) Log.Write($"Could not open {studio}");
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
        SaveItems(s => s.Edit(widget.Item.Id, i => i with { Column = widget.Item.Column, Row = widget.Item.Row }));
    }

    private static void ShowMenu(HWND window, int x, int y)
    {
        if (Shown.Find(w => w.Window == window) is not { } widget) return;
        var menu = Native.CreatePopupMenu();
        foreach (var kind in WidgetItem.KindsOf(widget.Item.Family))
            Native.AppendMenu(menu, kind == widget.Item.Kind ? Native.MF_CHECKED : 0, CmdKind + (uint)kind, WidgetItem.NameOf(kind));
        Native.AppendMenu(menu, Native.MF_SEPARATOR, 0, null);
        var folder = widget.Item.Family == WidgetFamily.Photos && Directory.Exists(widget.Item.Source);
        if (folder) Native.AppendMenu(menu, 0, CmdNextPhoto, "Next photo");
        var note = widget.Item.Family == WidgetFamily.Notes;
        if (note)
        {
            Native.AppendMenu(menu, 0, CmdEdit, "Edit note");
            Native.AppendMenu(menu, widget.Item.Checklist ? Native.MF_CHECKED : 0, CmdChecklist, "Checklist");
        }
        Native.AppendMenu(menu, 0, CmdStudio, widget.Item.Family switch
        {
            WidgetFamily.Photos => "Choose photos in Studio",
            WidgetFamily.Calendar => "Calendars in Studio",
            WidgetFamily.Weather => "Change place in Studio",
            _ => "Change look in Studio",
        });
        Native.AppendMenu(menu, 0, CmdRemove, note ? "Delete note" : "Remove widget");
        Native.SetForegroundWindow(_agent); // otherwise the menu won't close when you click elsewhere
        var command = (uint)Native.TrackPopupMenuEx(menu, Native.TPM_RIGHTBUTTON | Native.TPM_NONOTIFY | Native.TPM_RETURNCMD, x, y, _agent, 0);
        Native.DestroyMenu(menu);

        if (command == CmdStudio) _openStudio();
        else if (command == CmdNextPhoto)
        {
            widget.Skipped++;
            AskForPhoto(widget);
        }
        else if (command == CmdEdit) EditNote(widget);
        else if (command == CmdChecklist) SaveItems(s => s.Edit(widget.Item.Id, i => i with { Checklist = !i.Checklist, Text = i.Checklist ? Note.Plain(i.Text) : i.Text }));
        else if (command == CmdRemove && note && !Note.IsEmpty(widget.Item) && !Confirm("Delete this note? What you wrote in it can't be brought back.")) { }
        else if (command == CmdRemove) SaveItems(s => s.Remove(widget.Item.Id));
        else if (command >= CmdKind && widget.Item with { Kind = (WidgetKind)(command - CmdKind) } is var changed && changed != widget.Item)
        {
            var (work, scale) = Screen();
            if (Grid(work, scale).FindSpot(changed, Shown.Select(w => w.Item)) is { } spot)
                SaveItems(s => s.Edit(changed.Id, i => i with { Kind = changed.Kind, Column = spot.Column, Row = spot.Row }));
        }
    }

    private static bool Confirm(string question)
    {
        fixed (char* text = question, title = "Windowly")
            return MessageBoxW((HWND)_agent, text, title, MB.MB_YESNO | MB.MB_ICONWARNING | MB.MB_DEFBUTTON2) == IDYES;
    }

    private static void SaveItems(Func<WidgetSettings, WidgetSettings> change) =>
        Apply(_save(s => s with { Widgets = change(s.Widgets) }).Widgets);
}
