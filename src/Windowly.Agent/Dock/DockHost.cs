using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.Windows;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using Windowly.Core;
using Windowly.Core.Icons;
using static TerraFX.Interop.Windows.Windows;

namespace Windowly.Agent.Dock;

/// <summary>
/// The dock at the bottom of the main screen. It has two windows: one that shows everything and
/// lets every click through, and an invisible one, exactly over the dock, that takes the mouse.
/// Nothing runs while the dock isn't used; Windows tells when apps open, close or move.
/// </summary>
internal static unsafe class DockHost
{
    private const nuint RefreshTimer = 30, SettleTimer = 31, HideTimer = 32, RevealTimer = 33, RebuildTimer = 34, PreviewTimer = 35, TaskbarTimer = 38;
    private const uint IconsMessage = Native.WM_APP + 20;
    private const uint Flash = 0x8006, LanguageChanged = 8;
    private const string ShowClass = "Windowly.Dock", InputClass = "Windowly.DockInput";
    private const uint CmdNew = 1, CmdKeep = 2, CmdIcon = 3, CmdClose = 4;

    private sealed class Item
    {
        public required DockApp App;
        public DockFace? Face;
        public bool Kept;
        public readonly List<nint> Windows = [];
        public SpriteVisual? Icon;
        public ContainerVisual? Mark;
        public SpriteVisual[] Dots = [];
        public CompositionBrush? Sharp, Large;
        public string Marks = "";
        public CompositionBrush? Label;
        public Vector2 LabelSize;
        public string LabelText = "";
        public double X, Shift; // where it is drawn, and how far that still is from its place
        public float Size = 1;
        public bool IsLarge, Placed;

        /// <summary>The app with its proper name, once that is known.</summary>
        public DockApp Real => Face?.App ?? App;
        public bool IsStart => App.Key() == DockIcons.Start.Key();
    }

    private static readonly List<Item> Items = [];
    private static readonly HashSet<string> Asked = [];
    private static readonly HashSet<nint> Calling = []; // windows that want attention
    private static Settings _settings = new();
    private static Func<Func<Settings, Settings>, Settings> _save = null!;
    private static Action _openStudio = null!;
    private static nint _agent;
    private static uint _shell;
    private static string _stamp = "";

    private static Stage? _stage;
    private static DesktopWindowTarget? _target;
    private static HWND _window, _input;
    private static bool _registered;
    private static HWINEVENTHOOK _windowsHook, _moveHook;
    private static uint _movePid;

    private static ContainerVisual _root = null!, _all = null!, _icons = null!;
    private static SpriteVisual _panel = null!, _label = null!;
    private static CompositionRoundedRectangleGeometry? _glass;
    private static readonly List<SpriteVisual> Lines = [];
    private static ImplicitAnimationCollection? _fade, _morph;
    private static CompositionBrush _mark = null!, _attention = null!;
    private static DockLook _look = null!;
    private static DockSizes _sizes = DockSizes.At(1);
    private static float _scale = 1;
    private static PixelRect _screen;
    private static int _bottom, _top, _around; // the dock's lower edge on the screen, the show window's top, and the shadow's reach
    private static double _middle;
    private static DockLayout _layout = new(DockSizes.At(1), [], null);

    private static bool _shown, _inside, _tracking, _menuOpen, _dragging;
    private static double? _mouse;
    private static int _over = -1, _pressed = -1;
    private static double _pressedAt;

    private const uint FrameMessage = Native.WM_APP + 21;
    private static readonly AutoResetEvent Ticks = new(false);
    private static Thread? _ticker;
    private static bool _waiting, _animates, _labelShown;
    private static long _lastFrame;
    private static List<Item> _visible = []; // icons that are still being made don't take up room yet
    private static bool[] _lines = [];
    private static DockLayout _rest = new(DockSizes.At(1), [], null);
    private static double _grown, _lastMouse, _left, _right, _shiftLeft, _shiftRight;
    private static int _room; // how much wider the dock can get on either side
    private static PixelRect _inputAt;

    public static void Start(nint agent, Settings settings, Func<Func<Settings, Settings>, Settings> save, Action openStudio)
    {
        (_agent, _save, _openStudio) = (agent, save, openStudio);
        _shell = Native.RegisterWindowMessage("SHELLHOOK");
        Apply(settings);
    }

    public static void Stop()
    {
        Clear();
        Taskbar.Replace(false);
    }

    /// <summary>Explorer started again. Its new taskbar has to go too, and apps may have found that one first.</summary>
    public static void TaskbarCreated()
    {
        if (!Taskbar.IsReplaced || Taskbar.IsAsking) return;
        Taskbar.Keep();
        Taskbar.Ask();
    }

    /// <summary>True while the mouse is on the dock, when nothing else should take time.</summary>
    public static bool IsInUse => _inside || StatusBar.IsInside || _menuOpen || DockPreview.IsOpen || AppsList.IsOpen;

    public static void Apply(Settings settings)
    {
        var old = _settings;
        _settings = settings;
        if (!settings.Dock.Enabled)
        {
            if (_stage is not null) Clear();
            Taskbar.Replace(false);
            return;
        }
        var stamp = DockIcons.Stamp(settings);
        if (_stage is not null && stamp == _stamp && settings.Dock.Apps.SequenceEqual(old.Dock.Apps) && settings.Dock.StatusBar == old.Dock.StatusBar) return;
        if (_stage is null || stamp != _stamp || settings.Dock.StatusBar != old.Dock.StatusBar) Rebuild();
        else Try(Refresh);
    }

    /// <summary>The look, screen or scaling changed: make everything again.</summary>
    private static void Rebuild()
    {
        Clear();
        try { Build(); }
        catch (Exception e)
        {
            Log.Write($"The dock can't be shown: {e}");
            Widgets.Graphics.Forget();
            Clear();
        }
        Taskbar.Replace(StatusBar.IsOn); // only what the status bar offers instead makes it unnecessary
    }

    private static void Try(Action work)
    {
        try { work(); }
        catch (Exception e)
        {
            Log.Write($"The dock is being made again after a problem: {e.Message}");
            Native.SetTimer(_agent, RebuildTimer, 1000, 0);
        }
    }

    public static bool Handle(uint message, nuint wParam, nint lParam)
    {
        if (_stage is null) return false;
        if (message == _shell && message != 0)
        {
            var what = (uint)wParam & 0xFFFF;
            if (what == Flash && lParam != (nint)GetForegroundWindow()) Calling.Add(lParam);
            if (what == LanguageChanged) StatusBar.Update();
            if (what is WindowNative.HSHELL_WINDOWCREATED or WindowNative.HSHELL_WINDOWDESTROYED or WindowNative.HSHELL_WINDOWACTIVATED or WindowNative.HSHELL_RUDEAPPACTIVATED or Flash)
                Native.SetTimer(_agent, RefreshTimer, 60, 0);
            return false; // the window rules listen too
        }
        if (StatusBar.Handle(message, wParam)) return true;
        switch (message)
        {
            case IconsMessage: Try(IconsReady); return true;
            case FrameMessage:
                _waiting = false;
                Try(Frame);
                return true;
            case WM.WM_DISPLAYCHANGE:
            case WM.WM_SETTINGCHANGE:
                Native.SetTimer(_agent, RebuildTimer, 700, 0); // several arrive together
                return false;
            case WM.WM_TIMER:
                switch (wParam)
                {
                    case RefreshTimer: Once(RefreshTimer, Refresh); return true;
                    case SettleTimer: Once(SettleTimer, Settle); return true;
                    case HideTimer: Once(HideTimer, Settle); return true;
                    case RevealTimer: Once(RevealTimer, Reveal); return true;
                    case PreviewTimer: Once(PreviewTimer, Preview); return true;
                    case TaskbarTimer:
                        Native.KillTimer(_agent, TaskbarTimer);
                        Taskbar.Keep();
                        return true;
                    case RebuildTimer:
                        Native.KillTimer(_agent, RebuildTimer);
                        Rebuild();
                        return true;
                }
                return false;
            default: return false;
        }

        static void Once(nuint timer, Action work)
        {
            Native.KillTimer(_agent, timer);
            Try(work);
        }
    }

    // ---- Building ----

    private static void Clear()
    {
        for (var timer = RefreshTimer; timer <= PreviewTimer; timer++) Native.KillTimer(_agent, timer);
        Native.KillTimer(_agent, TaskbarTimer);
        DockPreview.Close();
        StatusBar.Clear();
        if (_windowsHook != HWINEVENTHOOK.NULL) UnhookWinEvent(_windowsHook);
        if (_moveHook != HWINEVENTHOOK.NULL) UnhookWinEvent(_moveHook);
        (_windowsHook, _moveHook, _movePid) = (default, default, 0);
        Items.Clear();
        Lines.Clear();
        Asked.Clear();
        _target?.Dispose();
        _target = null;
        _glass = null;
        if (_input != HWND.NULL) DestroyWindow(_input);
        if (_window != HWND.NULL) DestroyWindow(_window);
        (_window, _input) = (default, default);
        _stage?.Dispose();
        _stage = null;
        (_shown, _inside, _tracking, _dragging, _mouse, _over, _pressed, _labelShown) = (false, false, false, false, null, -1, -1, false);
        (_visible, _grown, _left, _right, _inputAt) = ([], 0, 0, 0, default);
    }

    private static void Build()
    {
        _stamp = DockIcons.Stamp(_settings);
        var monitor = MonitorFromPoint(default, MONITOR.MONITOR_DEFAULTTOPRIMARY);
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        GetMonitorInfoW(monitor, &info);
        uint dpi = 96, same = 96;
        GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, &dpi, &same);
        _screen = new(info.rcMonitor.left, info.rcMonitor.top, info.rcMonitor.right, info.rcMonitor.bottom);
        _bottom = info.rcWork.bottom;

        _stage = new Stage();
        SetScale(dpi / 96f);
        CreateWindows();

        var c = _stage.Compositor;
        _all = c.CreateContainerVisual();
        _icons = c.CreateContainerVisual();
        _animates = Stage.Animates;
        _fade = _stage.Glide(120, "Opacity");
        _morph = _stage.Glide(220, "Offset", "Size", "Opacity");

        _root = c.CreateContainerVisual();
        _root.Children.InsertAtTop(_all);
        _target = _stage.Attach(_window, _root);
        Dress();
        _label = c.CreateSpriteVisual();
        _label.Opacity = 0;
        _label.ImplicitAnimations = _fade;
        _all.Children.InsertAtTop(_icons);
        _all.Children.InsertAtTop(_label);
        _all.Offset = new(0, Hidden, 0);
        _all.ImplicitAnimations = _stage.Glide(200, "Offset");

        // While the real taskbar is always there, a second clock would only be in the way.
        if (_settings.Dock.StatusBar && _bottom == _screen.Bottom) BuildStatus();

        Refresh();
        ShowWindow(_window, SW.SW_SHOWNOACTIVATE);
        ShowWindow(_input, SW.SW_SHOWNOACTIVATE);
        _windowsHook = SetWinEventHook(EVENT.EVENT_SYSTEM_FOREGROUND, EVENT.EVENT_SYSTEM_MINIMIZEEND, HMODULE.NULL, &OnWindowEvent, 0, 0, 2 /* not this program */);
        Settle();
    }

    private static void BuildStatus() => StatusBar.Build(_stage!, _root, _look, _scale, _screen, _bottom, _top, _around, _agent);

    private static float Hidden => _sizes.Height + 12 * _scale + _around;

    private static void SetScale(float scale)
    {
        _scale = scale;
        _sizes = DockSizes.At(scale);
        _around = (int)MathF.Ceiling(30 * scale);
        _top = _bottom - (int)MathF.Ceiling(150 * scale);
    }

    /// <summary>The panel: blurred wallpaper in its shape, and over it color, edge and shadow.</summary>
    private static void Dress()
    {
        var c = _stage!.Compositor;
        var radius = 27 * _scale;
        var glass = _stage.Glass();
        _look = DockLook.For(_settings.Widgets.Look, _settings.Widgets.CustomColor, glass is not null);
        if (glass is not null)
        {
            var back = c.CreateSpriteVisual();
            back.Size = new(_screen.Width, _bottom - _top);
            back.Brush = glass;
            _glass = c.CreateRoundedRectangleGeometry();
            _glass.CornerRadius = new(radius, radius);
            back.Clip = c.CreateGeometricClip(_glass);
            _all.Children.InsertAtBottom(back);
        }
        _panel = c.CreateSpriteVisual();
        _panel.Brush = Stretchy(_stage, DockLook.Panel(_look.Fill, _look.Edge, radius, _around, 7 * _scale, .3f), DockLook.Corner(radius, _around));
        _all.Children.InsertAtTop(_panel);
        _mark = MarkBrush(_look.Mark);
        _attention = MarkBrush(DockLook.Attention);
    }

    /// <summary>A dot that can be stretched into a line and keeps its round ends.</summary>
    private static CompositionBrush MarkBrush(Paint paint)
    {
        int tall = DockLook.MarkHeight(_sizes.Icon, _scale), end = tall / 2, wide = 2 * end + 1;
        var brush = _stage!.Compositor.CreateNineGridBrush();
        brush.Source = _stage.Draw(wide, tall, 1, c => c.Bar(0, 0, wide, tall, tall / 2f, paint));
        brush.SetInsets(end, 0, end, 0);
        return brush;
    }

    /// <summary>A picture whose corners keep their size however large it gets.</summary>
    internal static CompositionBrush Stretchy(Stage stage, Picture picture, int corner)
    {
        var brush = stage.Compositor.CreateNineGridBrush();
        brush.Source = stage.Draw(picture.Width, picture.Height, 1, k => k.Image(picture, 0, 0, picture.Width, picture.Height, 0));
        brush.SetInsets(corner);
        return brush;
    }

    private static void CreateWindows()
    {
        var instance = GetModuleHandleW(null);
        fixed (char* show = ShowClass, input = InputClass, title = "Windowly dock")
        {
            if (!_registered)
            {
                var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &ShowProc, hInstance = instance, lpszClassName = show };
                RegisterClassExW(&wc);
                wc.lpfnWndProc = &InputProc;
                wc.lpszClassName = input;
                wc.hCursor = LoadCursorW(HINSTANCE.NULL, IDC.IDC_ARROW);
                RegisterClassExW(&wc);
                _registered = true;
            }
            const uint common = WS.WS_EX_TOOLWINDOW | WS.WS_EX_NOACTIVATE | WS.WS_EX_TOPMOST | WS.WS_EX_NOREDIRECTIONBITMAP;
            _window = CreateWindowExW(common | WS.WS_EX_LAYERED | WS.WS_EX_TRANSPARENT, show, title, unchecked((uint)WS.WS_POPUP),
                _screen.Left, _top, _screen.Width, _bottom - _top, HWND.NULL, HMENU.NULL, instance, null);
            _input = CreateWindowExW(common, input, title, unchecked((uint)WS.WS_POPUP), _screen.Left, _bottom, 1, 1, HWND.NULL, HMENU.NULL, instance, null);
        }
        if (_window == HWND.NULL || _input == HWND.NULL) throw new InvalidOperationException("Could not create the dock's windows");
    }

    // ---- What is in the dock ----

    private static void Refresh()
    {
        var open = DockWindows.Open();
        Calling.RemoveWhere(w => !IsWindow((HWND)w) || w == (nint)GetForegroundWindow());

        var next = new List<Item> { Find(DockIcons.Start) ?? new Item { App = DockIcons.Start } };
        foreach (var app in _settings.Dock.Apps) next.Add(Find(app) ?? new Item { App = app });
        foreach (var item in next) item.Kept = true;
        next.AddRange(Items.Where(i => !next.Contains(i))); // open apps keep their places
        foreach (var item in next.Skip(1 + _settings.Dock.Apps.Count)) item.Kept = false;
        foreach (var item in next) item.Windows.Clear();
        foreach (var (window, app) in open)
        {
            var home = next.Where(i => !i.IsStart).Select(i => (Item: i, Fit: Math.Max(i.App.Match(app.Id, app.Path), i.Face?.App.Match(app.Id, app.Path) ?? 0)))
                .Where(m => m.Fit > 0 && (m.Item.Kept || m.Fit >= 2)).OrderByDescending(m => m.Fit).ThenByDescending(m => m.Item.Kept).Select(m => m.Item).FirstOrDefault();
            if (home is null) next.Add(home = new Item { App = app });
            home.Windows.Add(window);
        }
        foreach (var gone in next.Where(i => !i.Kept && i.Windows.Count == 0).ToArray()) next.Remove(gone);
        foreach (var gone in Items.Where(i => !next.Contains(i)))
        {
            if (gone.Icon is { } icon) _icons.Children.Remove(icon);
            if (gone.Mark is { } mark) _icons.Children.Remove(mark);
        }
        Items.Clear();
        Items.AddRange(next);

        AskForIcons();
        Fit();
        foreach (var item in Items) DrawMarks(item);
        Reflow();
        if (StatusBar.IsOn) StatusBar.Update(); // every window can have its own language
        Native.SetTimer(_agent, SettleTimer, 60, 0);

        static Item? Find(DockApp app) => Items.Find(i => i.App.Key() == app.Key());
    }

    /// <summary>Loads icons that are ready, and has the others made.</summary>
    private static void AskForIcons()
    {
        var missing = new List<string>();
        foreach (var item in Items)
        {
            if (item.Face is not null) continue;
            item.Face = DockIcons.Load(item.App, _stamp);
            if (item.Face is not null) MakeVisuals(item);
            else if (Asked.Add(item.App.Key())) missing.Add($"\"{item.App.Id}|{item.App.Path}\"");
        }
        if (missing.Count > 0)
            Native.ShellExecute(0, "open", Environment.ProcessPath!, $"--dock-icons {_agent} {IconsMessage} {string.Join(' ', missing)}", null, Native.SW_SHOWNORMAL);
    }

    private static void IconsReady()
    {
        AskForIcons();
        Refresh(); // the proper names may bring windows and apps together
    }

    private static void MakeVisuals(Item item)
    {
        var c = _stage!.Compositor;
        if (item.Icon is null)
        {
            item.Icon = c.CreateSpriteVisual();
            item.Icon.Opacity = 0;
            item.Mark = c.CreateContainerVisual();
            item.Dots = [c.CreateSpriteVisual(), c.CreateSpriteVisual()];
            foreach (var dot in item.Dots)
            {
                dot.Opacity = 0;
                item.Mark.Children.InsertAtTop(dot);
            }
            _icons.Children.InsertAtTop(item.Icon);
            _icons.Children.InsertAtTop(item.Mark);
        }
        int rest = _sizes.Icon, large = (int)Math.Ceiling(rest * (1 + DockLayout.Growth));
        var picture = item.Face!.Icon;
        item.Sharp = _stage.Draw(rest, rest, 1, k => k.Image(picture, 0, 0, rest, rest, 0));
        item.Large = _stage.Draw(large, large, 1, k => k.Image(picture, 0, 0, large, large, 0));
        item.Icon.Size = new(rest, rest);
        item.Icon.CenterPoint = new(rest / 2f, rest, 0);
        item.Icon.Brush = null;
        item.Label = null;
        item.Marks = "";
        item.Face = item.Face with { Icon = Empty }; // the pictures live with Windows from here on
    }

    private static readonly Picture Empty = new(1, 1, new byte[4]);

    /// <summary>Shows how many windows an app has and whether it is in use. Windows animates the change by itself.</summary>
    private static void DrawMarks(Item item)
    {
        if (item.Mark is null) return;
        var front = item.Windows.Contains((nint)GetForegroundWindow());
        var calls = item.Windows.Any(Calling.Contains);
        var state = $"{Math.Min(item.Windows.Count, 2)}{front}{calls}";
        if (state == item.Marks) return;
        var isNew = item.Marks.Length == 0;
        item.Marks = state;

        var marks = DockLook.Marks(_sizes.Icon, _scale, item.Windows.Count, front);
        int tall = DockLook.MarkHeight(_sizes.Icon, _scale), middle = (_sizes.Icon - tall) / 2;
        for (var i = 0; i < item.Dots.Length; i++)
        {
            var dot = item.Dots[i];
            var shows = i < marks.Length;
            var (x, width) = shows ? marks[i] : (middle, tall); // those not needed wait in the middle
            dot.ImplicitAnimations = isNew ? null : _morph;
            dot.Brush = calls ? _attention : _mark;
            dot.Offset = new(x, 0, 0);
            dot.Size = new(width, tall);
            dot.Opacity = shows ? 1 : 0;
        }
    }

    private static bool[] LinesBefore() => [.. VisibleItems().Select((item, i) => i > 0 && (i == 1 || !item.Kept && VisibleItems()[i - 1].Kept))];

    /// <summary>Icons that are still being made don't take up room yet.</summary>
    private static List<Item> VisibleItems() => Items.FindAll(i => i.Icon is not null);

    /// <summary>With very many apps the whole dock gets smaller.</summary>
    private static void Fit()
    {
        uint dpi = 96, same = 96;
        GetDpiForMonitor(MonitorFromPoint(default, MONITOR.MONITOR_DEFAULTTOPRIMARY), MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, &dpi, &same);
        var scale = (float)DockLayout.Fit(LinesBefore(), _screen.Width, dpi / 96.0, StatusBar.IsOn ? StatusBar.Room + 12 + 29 : 50); // 29: grown icons
        if (Math.Abs(scale - _scale) < .01f) return;
        SetScale(scale);
        SetWindowPos(_window, HWND.HWND_TOPMOST, _screen.Left, _top, _screen.Width, _bottom - _top, SWP.SWP_NOACTIVATE);
        foreach (var part in _all.Children.Where(v => v != _icons && v != _label).ToArray()) _all.Children.Remove(part);
        Dress();
        if (StatusBar.IsOn) BuildStatus();
        _all.Children.Remove(_icons);
        _all.Children.Remove(_label);
        _all.Children.InsertAtTop(_icons);
        _all.Children.InsertAtTop(_label);
        foreach (var item in Items)
        {
            if (item.Icon is null) continue;
            item.Face = DockIcons.Load(item.App, _stamp) ?? item.Face;
            MakeVisuals(item);
        }
    }

    // ---- Placing ----

    /// <summary>Works out where everything belongs after a change, and lets it move there from where it is now.</summary>
    private static void Reflow()
    {
        _visible = Items.FindAll(i => i.Icon is not null);
        _lines = LinesBefore();
        _rest = new(_sizes, _lines, null);
        _middle = Math.Round((_screen.Left + _screen.Right) / 2.0 + _rest.Left) - _rest.Left; // whole pixels
        _room = (int)Math.Ceiling(_rest.Left - new DockLayout(_sizes, _lines, _rest.Right).Left);
        while (Lines.Count < _rest.Lines.Length)
        {
            var line = _stage!.Compositor.CreateSpriteVisual();
            var paint = _look.Line;
            line.Brush = _stage.Compositor.CreateColorBrush(Windows.UI.Color.FromArgb((byte)(paint.Opacity * 255), paint.Color.R, paint.Color.G, paint.Color.B));
            Lines.Add(line);
            _icons.Children.InsertAtBottom(line);
        }
        for (var i = 0; i < Lines.Count; i++)
        {
            Lines[i].IsVisible = i < _rest.Lines.Length;
            Lines[i].Size = new(_sizes.Line, LineHeight);
        }

        double left = _left, right = _right;
        var from = _visible.ConvertAll(i => i.X);
        foreach (var item in _visible) item.Shift = 0;
        (_shiftLeft, _shiftRight) = (0, 0);
        Place();
        if (_shown && _animates)
        {
            if (right > left) (_shiftLeft, _shiftRight) = (left - _left, right - _right);
            for (var i = 0; i < _visible.Count; i++)
                if (_visible[i].Placed) _visible[i].Shift = from[i] - _visible[i].X;
            Place();
        }
        foreach (var item in _visible)
        {
            if (item.Placed) continue;
            item.Placed = true; // a new icon fades in where it belongs
            item.Icon!.ImplicitAnimations = _fade;
            item.Icon.Opacity = 1;
        }
        PlaceInput();
        Wake();
    }

    private static float LineHeight => MathF.Round(34 * _scale / 2) * 2 + _sizes.Height % 2;

    /// <summary>Has <see cref="Frame"/> called at the screen's next refresh.</summary>
    private static void Wake()
    {
        if (_waiting) return;
        _waiting = true;
        if (_ticker is null)
        {
            _ticker = new Thread(Tick, 128 * 1024) { IsBackground = true };
            _ticker.Start();
        }
        Ticks.Set();
    }

    /// <summary>Sleeps until it is needed, then waits for the screen's next refresh.</summary>
    private static void Tick()
    {
        while (true)
        {
            Ticks.WaitOne();
            if (DwmFlush().FAILED) Thread.Sleep(10);
            Native.PostMessage(_agent, FrameMessage, 0, 0);
        }
    }

    /// <summary>
    /// One step of the movement, at most once per refresh of the screen however often the mouse
    /// reports. What is under the mouse follows it directly; growing and making room are eased.
    /// </summary>
    private static void Frame()
    {
        var passed = System.Diagnostics.Stopwatch.GetElapsedTime(_lastFrame).TotalMilliseconds;
        _lastFrame = System.Diagnostics.Stopwatch.GetTimestamp();
        var step = _animates ? 1 - Math.Exp(-(passed > 100 ? 16 : passed) / 40) : 1;

        var goal = _mouse is null ? 0 : 1;
        _grown += (goal - _grown) * step;
        if (Math.Abs(goal - _grown) < .004) _grown = goal;
        var moving = _grown != goal;
        Ease(ref _shiftLeft);
        Ease(ref _shiftRight);
        foreach (var item in _visible) Ease(ref item.Shift);
        Place();
        if (moving) Wake();

        void Ease(ref double shift)
        {
            shift *= 1 - step;
            if (Math.Abs(shift) < .3) shift = 0;
            else moving = true;
        }
    }

    /// <summary>Puts everything where it is at this moment.</summary>
    private static void Place()
    {
        if (_mouse is { } at) _lastMouse = at;
        _layout = _grown == 0 ? _rest : new(_sizes, _lines, _lastMouse, _grown);
        var floor = _bottom - _top - MathF.Round(12 * _scale); // the panel's lower edge inside the window
        var baseline = floor - _sizes.Pad;
        double origin = _middle - _screen.Left;
        var markTop = baseline + MathF.Round(3 * _scale);

        for (var i = 0; i < _visible.Count; i++)
        {
            var item = _visible[i];
            item.X = origin + _layout.Centers[i] - _sizes.Icon / 2.0 + item.Shift;
            var size = (float)(_layout.Sizes[i] / _sizes.Icon);
            var large = _grown != 0;
            if (item.IsLarge != large || item.Icon!.Brush is null)
            {
                item.IsLarge = large;
                item.Icon!.Brush = large ? item.Large : item.Sharp;
            }
            item.Icon!.Offset = new((float)item.X, baseline - _sizes.Icon, 0);
            if (item.Size != size) item.Icon.Scale = new(item.Size = size, size, 1);
            item.Mark!.Offset = new((float)item.X, markTop, 0);
        }
        for (var i = 0; i < _layout.Lines.Length; i++)
            Lines[i].Offset = new((float)(origin + _layout.Lines[i]), floor - (_sizes.Height + LineHeight) / 2, 0);

        (_left, _right) = (origin + _layout.Left + _shiftLeft, origin + _layout.Right + _shiftRight);
        var panel = new Vector2((float)(_right - _left), _sizes.Height);
        _panel.Offset = new((float)_left - _around, floor - _sizes.Height - _around, 0);
        _panel.Size = panel + new Vector2(2 * _around);
        if (_glass is not null)
        {
            _glass.Offset = new((float)_left, floor - _sizes.Height);
            _glass.Size = panel;
        }
        PlaceLabel(origin, baseline);
    }

    private static void PlaceLabel(double origin, float baseline)
    {
        var show = _mouse is not null && _over >= 0 && _over < _visible.Count && !_menuOpen && !_dragging && !DockPreview.IsOpen;
        if (show)
        {
            var item = _visible[_over];
            var text = item.Real.Name;
            if (item.Label is null || item.LabelText != text)
            {
                item.LabelText = text;
                (item.Label, item.LabelSize) = MakeLabel(_stage!, _scale, text.Length > 60 ? text[..59] + "…" : text);
            }
            if (_label.Brush != item.Label)
            {
                _label.Brush = item.Label;
                _label.Size = item.LabelSize;
            }
            _label.Offset = new((float)Math.Round(origin + _layout.Centers[_over] - item.LabelSize.X / 2),
                MathF.Round(baseline - _sizes.Icon * (1 + (float)DockLayout.Growth) - 14 * _scale - item.LabelSize.Y), 0);
        }
        if (show != _labelShown) _label.Opacity = (_labelShown = show) ? 1 : 0;
    }

    internal static (CompositionBrush, Vector2) MakeLabel(Stage stage, float scale, string text)
    {
        const float size = 13, padX = 12, padY = 6;
        var (tw, th) = stage.Measure(text, size, 400);
        float w = MathF.Ceiling((tw + 2 * padX) * scale), h = MathF.Ceiling((th + 2 * padY) * scale);
        return (stage.Draw((int)w, (int)h, scale, c =>
        {
            c.Bar(0, 0, w / scale, h / scale, 10, DockLook.PopFill);
            c.Edge(w / scale, h / scale, 10, DockLook.PopEdge);
            c.Text(text, padX, padY, size, 400, DockLook.PopInk);
        }), new(w, h));
    }

    /// <summary>
    /// The part of the screen where the dock takes the mouse: all of it down to the screen's edge,
    /// or only a sliver at that edge while it is away. While used, it has room for grown icons, so
    /// that it doesn't have to change with every movement.
    /// </summary>
    private static void PlaceInput()
    {
        if (_blocked) { ShowWindow(_input, SW.SW_HIDE); return; }
        var room = _mouse is null ? 0 : _room;
        int left = (int)Math.Floor(_middle + _rest.Left) - room, right = (int)Math.Ceiling(_middle + _rest.Right) + room;
        var height = !_shown ? Math.Max(2, (int)MathF.Round(3 * _scale))
            : (int)MathF.Round(12 * _scale) + _sizes.Height + (_mouse is null ? 0 : (int)(_sizes.Icon * DockLayout.Growth) - _sizes.Pad);
        var place = new PixelRect(left, _bottom - height, right, _bottom);
        if (place == _inputAt && IsWindowVisible(_input)) return;
        _inputAt = place;
        SetWindowPos(_input, HWND.HWND_TOPMOST, left, _bottom - height, right - left, height, SWP.SWP_NOACTIVATE | SWP.SWP_SHOWWINDOW);
    }

    // ---- Coming and going ----

    private static bool _blocked;

    /// <summary>Called when the mouse goes to or leaves the status bar.</summary>
    public static void SettleNow() => Try(Settle);
    public static void SettleSoon() => Native.SetTimer(_agent, HideTimer, 350, 0);

    /// <summary>Shows the dock on the desktop, and hides it while a window needs the space.</summary>
    private static void Settle()
    {
        FollowFront();
        Taskbar.Keep();
        _blocked = DockWindows.IsFullScreen(_screen);
        var area = new PixelRect((int)(_middle + _rest.Left), _bottom - _sizes.Height - (int)(12 * _scale), (int)(_middle + _rest.Right), _bottom);
        var show = !_blocked && (_inside || StatusBar.IsInside || _menuOpen || _dragging || DockPreview.IsOpen || !DockWindows.AnyIn(area));
        if (show != _shown)
        {
            _shown = show;
            _all.Offset = new(0, show ? 0 : Hidden, 0);
            if (!show && _mouse is not null) { _mouse = null; _over = -1; Wake(); }
        }
        PlaceInput();
        if (!_blocked) StayAboveTaskbar(_input, (int)_middle);
        StatusBar.Settle(_blocked, _inside || _menuOpen || _dragging);
    }

    /// <summary>The hidden taskbar also waits at the screen's edge. Where the dock is, the dock answers.</summary>
    internal static void StayAboveTaskbar(HWND input, int x)
    {
        var edge = WindowFromPoint(new POINT { x = x, y = _bottom - 1 });
        if (edge == input) return;
        RECT r;
        if (!Taskbar.IsReplaced && edge == Taskbar.Real && GetWindowRect(edge, &r) && r.top < _bottom - 10 * _scale) return; // it is open; let it be
        SetWindowPos(input, HWND.HWND_TOPMOST, 0, 0, 0, 0, SWP.SWP_NOACTIVATE | SWP.SWP_NOMOVE | SWP.SWP_NOSIZE);
    }

    /// <summary>Listens to movements of the window in front only, since that is the one people move.</summary>
    private static void FollowFront()
    {
        var pid = AppWindow.ProcessId((nint)GetForegroundWindow());
        if (pid == _movePid) return;
        if (_moveHook != HWINEVENTHOOK.NULL) UnhookWinEvent(_moveHook);
        _movePid = pid;
        _moveHook = pid == 0 || pid == Environment.ProcessId ? default
            : SetWinEventHook(EVENT.EVENT_OBJECT_LOCATIONCHANGE, EVENT.EVENT_OBJECT_LOCATIONCHANGE, HMODULE.NULL, &OnWindowEvent, pid, 0, 0);
    }

    private static long _settleAt;

    [UnmanagedCallersOnly]
    private static void OnWindowEvent(HWINEVENTHOOK hook, uint e, HWND window, int objectId, int child, uint thread, uint time)
    {
        if (e == EVENT.EVENT_OBJECT_LOCATIONCHANGE)
        {
            // Also sent for text cursors and for every step of a drag: one look every now and then is enough.
            if (objectId != 0 || child != 0 || window != GetForegroundWindow() || Environment.TickCount64 < _settleAt) return;
            _settleAt = Environment.TickCount64 + 150;
        }
        else if (e != EVENT.EVENT_SYSTEM_FOREGROUND && e < EVENT.EVENT_SYSTEM_MOVESIZESTART) return; // menus and sounds
        if (e == EVENT.EVENT_SYSTEM_FOREGROUND) Native.SetTimer(_agent, TaskbarTimer, 500, 0); // the taskbar comes forward a moment after Start does
        Native.SetTimer(_agent, e == EVENT.EVENT_SYSTEM_FOREGROUND ? RefreshTimer : SettleTimer, e == EVENT.EVENT_SYSTEM_FOREGROUND ? 60u : 160u, 0);
    }

    private static void Reveal()
    {
        if (_shown || !MouseIsOver()) return;
        _inside = true;
        Settle();
        Moved();
    }

    private static bool MouseIsOver()
    {
        if (AppPaths.IsIsolated) return _tracking; // tests send mouse messages without moving the mouse
        POINT p;
        return GetCursorPos(&p) && WindowFromPoint(p) == _input;
    }

    // ---- Mouse ----

    [UnmanagedCallersOnly]
    private static LRESULT ShowProc(HWND window, uint message, WPARAM wParam, LPARAM lParam) => DefWindowProcW(window, message, wParam, lParam);

    [UnmanagedCallersOnly]
    private static LRESULT InputProc(HWND window, uint message, WPARAM wParam, LPARAM lParam)
    {
        if (_stage is not null)
            switch (message)
            {
                case WM.WM_MOUSEMOVE:
                    _pointer = PointerX(lParam);
                    Try(OnMove);
                    return 0;
                case WM.WM_MOUSELEAVE: Try(OnLeave); return 0;
                case WM.WM_LBUTTONDOWN:
                    _pointer = PointerX(lParam);
                    Try(OnPress);
                    return 0;
                case WM.WM_LBUTTONUP: Try(OnRelease); return 0;
                case WM.WM_MBUTTONUP: Try(() => { if (Over() is { IsStart: false } item) Launch(item); }); return 0;
                case WM.WM_RBUTTONUP: Try(ShowMenu); return 0;
                case WM.WM_CAPTURECHANGED: _dragging = false; _pressed = -1; return 0;
                case WM.WM_MOUSEACTIVATE: return MA.MA_NOACTIVATE;
            }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    private static int _pointer; // on the screen, not in the window, whose place changes

    private static int PointerX(LPARAM position)
    {
        RECT r;
        GetWindowRect(_input, &r);
        return r.left + (short)(nint)position;
    }

    private static Item? Over() => _visible.ElementAtOrDefault(_over);

    private static void OnMove()
    {
        if (!_tracking)
        {
            var track = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TME.TME_LEAVE, hwndTrack = _input };
            _tracking = AppPaths.IsIsolated || TrackMouseEvent(&track);
        }
        if (!_shown)
        {
            Native.SetTimer(_agent, RevealTimer, 45, 0); // passing by isn't asking for it
            return;
        }
        _inside = true;
        Native.KillTimer(_agent, HideTimer);
        Moved();
    }

    private static void Moved()
    {
        var x = _pointer - _middle;
        if (_mouse == x) return;
        if (_mouse is not null && !_dragging && _pressed < 0 && (x < _layout.Left || x > _layout.Right)) // beside the dock, in the room for growing
        {
            Left();
            return;
        }
        var entered = _mouse is null;
        _mouse = x;
        if (entered) PlaceInput();
        var over = _layout.At(x);
        var items = _visible;
        if (_pressed > 0 && !_dragging && Math.Abs(_pointer - _pressedAt) > 8 * _scale && items[_pressed].Kept)
        {
            _dragging = true;
            DockPreview.Close();
        }
        if (_dragging && over > 0 && over != _pressed && items[over].Kept)
        {
            _settings = _settings with { Dock = _settings.Dock.Move(items[_pressed].App, over - 1) };
            _pressed = over;
            Refresh();
        }
        if (over != _over)
        {
            _over = over;
            if (_dragging) { }
            else if (DockPreview.IsOpen) Preview();
            else Native.SetTimer(_agent, PreviewTimer, 300, 0);
        }
        Wake();
    }

    private static void OnLeave()
    {
        _tracking = false;
        if (_dragging || MouseIsOver()) return;
        Left();
    }

    private static void Left()
    {
        Native.KillTimer(_agent, RevealTimer);
        Native.KillTimer(_agent, PreviewTimer);
        (_inside, _mouse, _pressed) = (false, null, -1);
        if (!DockPreview.IsOpen) _over = -1;
        else DockPreview.CloseSoon();
        PlaceInput();
        Wake();
        Native.SetTimer(_agent, HideTimer, 350, 0);
    }

    private static void OnPress()
    {
        Native.KillTimer(_agent, PreviewTimer);
        (_pressed, _pressedAt) = (_over, _pointer);
        SetCapture(_input);
    }

    private static void OnRelease()
    {
        var (pressed, dragged) = (_pressed, _dragging);
        ReleaseCapture();
        (_pressed, _dragging) = (-1, false);
        if (dragged)
        {
            var order = _settings.Dock.Apps;
            Change(d => order.Aggregate(d, (all, app) => all.Move(app, all.Apps.Count))); // apps added elsewhere meanwhile stay
            if (!MouseIsOver()) OnLeave();
            return;
        }
        if (pressed == _over && Over() is { } item) Click(item);
    }

    private static void Click(Item item)
    {
        DockPreview.Close();
        if (item.IsStart) { PressStart(); return; }
        if (item.Windows.Count == 0) { Launch(item); return; }
        var front = (nint)GetForegroundWindow();
        // Clicking an app in use puts its window away, or goes on to its next window.
        if (!item.Windows.Contains(front)) DockWindows.Show(item.Windows.Find(w => !AppWindow.IsMinimized(w)) is var open and not 0 ? open : item.Windows[0]);
        else if (item.Windows.Count == 1) DockWindows.Minimize(front);
        else DockWindows.Show(item.Windows[^1]);
    }

    private static void Launch(Item item)
    {
        var app = item.Real;
        var open = new Thread(() => // starting an app can take a while
        {
            if (Native.ShellExecute(0, "open", app.Source(), null, null, Native.SW_SHOWNORMAL) <= 32) Log.Write($"Could not open {app.Name} ({app.Source()})");
        }) { IsBackground = true };
        open.SetApartmentState(ApartmentState.STA);
        open.Start();
        var pulse = _stage!.Compositor.CreateScalarKeyFrameAnimation(); // something is happening
        pulse.InsertKeyFrame(.5f, .45f);
        pulse.InsertKeyFrame(1, 1);
        pulse.Duration = TimeSpan.FromMilliseconds(700);
        item.Icon?.StartAnimation("Opacity", pulse);
    }

    private static void PressStart() => Press(VK.VK_LWIN);

    /// <summary>Presses keys together, as on the keyboard.</summary>
    internal static void Press(params ReadOnlySpan<int> pressed)
    {
        if (AppPaths.IsIsolated)
        {
            Log.Write($"Would press {string.Join('+', pressed.ToArray().Select(k => k.ToString("X")))}"); // tests must not type into other programs
            return;
        }
        var count = pressed.Length;
        var keys = stackalloc INPUT[2 * count];
        for (var i = 0; i < count; i++)
        {
            keys[i].type = keys[2 * count - 1 - i].type = INPUT.INPUT_KEYBOARD;
            keys[i].Anonymous.ki.wVk = keys[2 * count - 1 - i].Anonymous.ki.wVk = (ushort)pressed[i];
            keys[2 * count - 1 - i].Anonymous.ki.dwFlags = 2; // let go, in the opposite order
        }
        SendInput((uint)(2 * count), keys, sizeof(INPUT));
    }

    private static void ShowMenu()
    {
        if (Over() is not { } item) return;
        DockPreview.Close();
        var menu = Native.CreatePopupMenu();
        if (!item.IsStart)
        {
            Native.AppendMenu(menu, 0, CmdNew, item.Windows.Count == 0 ? "Open" : "New window");
            Native.AppendMenu(menu, 0, CmdKeep, item.Kept ? "Remove from dock" : "Keep in dock");
            Native.AppendMenu(menu, Native.MF_SEPARATOR, 0, null);
        }
        Native.AppendMenu(menu, 0, CmdIcon, "Dock settings");
        if (item.Windows.Count > 0)
        {
            Native.AppendMenu(menu, Native.MF_SEPARATOR, 0, null);
            Native.AppendMenu(menu, 0, CmdClose, item.Windows.Count == 1 ? "Close window" : "Close all windows");
        }
        var x = (int)(_middle + _layout.Centers[_over]);
        _menuOpen = true;
        Wake();
        Native.SetForegroundWindow(_agent); // otherwise the menu won't close when you click elsewhere
        const uint center = 4;
        var command = (uint)Native.TrackPopupMenuEx(menu, Native.TPM_RIGHTBUTTON | Native.TPM_NONOTIFY | Native.TPM_RETURNCMD | Native.TPM_BOTTOMALIGN | center,
            x, _bottom - (int)MathF.Round((12 + 10 + 52 * (1 + (float)DockLayout.Growth) + 8) * _scale), _agent, 0);
        Native.DestroyMenu(menu);
        _menuOpen = false;
        if (_stage is null) return;
        if (!MouseIsOver()) OnLeave();
        else Wake();

        switch (command)
        {
            case CmdNew: Launch(item); break;
            case CmdKeep when item.Kept: Change(d => d.Remove(item.App)); break;
            case CmdKeep:
                var app = item.Real;
                if (app.Key() != item.App.Key() && File.Exists(DockIcons.FileFor(item.App, _stamp))) File.Copy(DockIcons.FileFor(item.App, _stamp), DockIcons.FileFor(app, _stamp), true);
                item.App = app;
                Change(d => d.Keep(app));
                break;
            case CmdIcon: _openStudio(); break;
            case CmdClose:
                foreach (var window in item.Windows) DockWindows.Close(window);
                break;
        }
    }

    private static void Change(Func<DockSettings, DockSettings> change)
    {
        _settings = _save(s => s with { Dock = change(s.Dock) });
        if (_settings.Dock.Enabled) Refresh();
    }

    // ---- Previews ----

    private static void Preview()
    {
        if (_mouse is null || _dragging || Over() is not { Windows.Count: > 1 } item)
        {
            DockPreview.Close();
            Wake();
            return;
        }
        DockPreview.Show(_stage!, item.Windows, (int)(_middle + _layout.Centers[_over]), _bottom - (int)MathF.Round((12 + 10 + 52 * (1 + (float)DockLayout.Growth) + 14) * _scale), _scale, _screen, () =>
        {
            if (_stage is null) return;
            if (!MouseIsOver()) (_inside, _mouse, _over) = (false, null, -1);
            Try(PlaceInput);
            Wake();
            Native.SetTimer(_agent, HideTimer, 350, 0);
        });
        Wake();
    }
}
