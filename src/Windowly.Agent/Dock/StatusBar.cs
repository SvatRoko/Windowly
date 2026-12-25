using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.Windows;
using Windows.UI.Composition;
using Windowly.Agent.Widgets;
using Windowly.Core;
using static TerraFX.Interop.Windows.Windows;

namespace Windowly.Agent.Dock;

/// <summary>
/// Language, Wi-Fi, sound, battery, time and new notifications, in the corner beside the dock. It
/// is shown by the dock's window and has an invisible window of its own for the mouse. The arrow opens
/// the background apps; the other parts open Windows' own panels.
/// </summary>
internal static unsafe class StatusBar
{
    private const nuint MinuteTimer = 36, RevealTimer = 37;
    private const uint ChangedMessage = Native.WM_APP + 22;
    private const string InputClass = "Windowly.StatusInput";
    private const int Side = 22, High = 52; // in units: as far from the edges as the dock's icons, and as high

    private enum Part { Arrow, Language, Network, Sound, Battery, Clock }

    private static readonly List<(Part Part, int X, int Width)> Parts = [];
    private static readonly List<int> Lines = [];

    private static Stage? _stage;
    private static ContainerVisual _all = null!;
    private static SpriteVisual _panel = null!, _ink = null!, _hover = null!, _label = null!;
    private static CompositionRoundedRectangleGeometry? _glass;
    private static DockLook _look = null!;
    private static HWND _input;
    private static bool _registered, _tracking, _shown, _blocked;
    private static float _scale;
    private static PixelRect _screen, _inputAt;
    private static int _bottom, _top, _around, _width, _height;
    private static nint _agent;
    private static Part? _over;
    private static string _drawn = "", _labelText = "";
    private static int _wheel;

    public static bool IsOn => _stage is not null;
    public static bool IsInside { get; private set; }

    /// <summary>How much of the screen's width it takes, in units, with the space beside it.</summary>
    public static double Room => IsOn ? Side + _width / _scale : 0;

    public static void Build(Stage stage, ContainerVisual parent, DockLook look, float scale, PixelRect screen, int bottom, int top, int around, nint agent)
    {
        var first = _stage is null;
        (_stage, _look, _scale, _screen, _bottom, _top, _around, _agent) = (stage, look, scale, screen, bottom, top, around, agent);
        _height = DockSizes.At(scale).Icon;
        var c = stage.Compositor;
        if (!first) parent.Children.Remove(_all);
        _all = c.CreateContainerVisual();
        parent.Children.InsertAtTop(_all);

        var radius = 20 * scale;
        _glass = null;
        if (stage.Glass() is { } glass)
        {
            var back = c.CreateSpriteVisual();
            back.Size = new(screen.Width, bottom - top);
            back.Brush = glass;
            _glass = c.CreateRoundedRectangleGeometry();
            _glass.CornerRadius = new(radius, radius);
            back.Clip = c.CreateGeometricClip(_glass);
            _all.Children.InsertAtTop(back);
        }
        // Text needs a little more behind it than the dock's icons do.
        var fill = look.Fill with { Opacity = Math.Min(.96, look.Fill.Opacity + (look.IsBright ? .18 : .13)) };
        _panel = c.CreateSpriteVisual();
        _panel.Brush = DockHost.Stretchy(stage, DockLook.Panel(fill, look.Edge, radius, around, 7 * scale, .3f), DockLook.Corner(radius, around));
        _hover = c.CreateSpriteVisual();
        var soft = 14 * scale;
        _hover.Brush = DockHost.Stretchy(stage, DockLook.Panel(look.Mark with { Opacity = look.IsBright ? .1 : .14 }, default, soft, 0, 0, 0), DockLook.Corner(soft, 0));
        _hover.Opacity = 0;
        _ink = c.CreateSpriteVisual();
        _label = c.CreateSpriteVisual();
        _label.Opacity = 0;
        foreach (var part in (ReadOnlySpan<SpriteVisual>)[_panel, _hover, _ink, _label]) _all.Children.InsertAtTop(part);
        _all.Offset = new(0, _shown ? 0 : Hidden, 0);
        _all.ImplicitAnimations = stage.Glide(200, "Offset");
        _hover.ImplicitAnimations = _label.ImplicitAnimations = stage.Glide(120, "Opacity");
        (_drawn, _labelText) = ("", "");

        if (first)
        {
            CreateInput();
            SystemStatus.Start(agent, ChangedMessage);
        }
        Draw();
        NextMinute();
    }

    public static void Clear()
    {
        if (_stage is null) return;
        for (var timer = MinuteTimer; timer <= RevealTimer; timer++) Native.KillTimer(_agent, timer);
        AppsList.Close();
        SystemStatus.Stop();
        if (_input != HWND.NULL) DestroyWindow(_input);
        _input = default;
        (_stage, _glass, _over, _inputAt) = (null, null, null, default);
        (IsInside, _tracking, _shown, _drawn, _labelText) = (false, false, false, "", "");
    }

    private static float Hidden => _height + Side * _scale + _around;

    private static void CreateInput()
    {
        var instance = GetModuleHandleW(null);
        fixed (char* name = InputClass, title = "Windowly status bar")
        {
            if (!_registered)
            {
                var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &InputProc, hInstance = instance, lpszClassName = name, hCursor = LoadCursorW(HINSTANCE.NULL, IDC.IDC_ARROW) };
                RegisterClassExW(&wc);
                _registered = true;
            }
            _input = CreateWindowExW(WS.WS_EX_TOOLWINDOW | WS.WS_EX_NOACTIVATE | WS.WS_EX_TOPMOST | WS.WS_EX_NOREDIRECTIONBITMAP, name, title, unchecked((uint)WS.WS_POPUP),
                _screen.Right - 1, _bottom - 1, 1, 1, HWND.NULL, HMENU.NULL, instance, null);
        }
        if (_input == HWND.NULL) throw new InvalidOperationException("Could not create the status bar's window");
    }

    public static bool Handle(uint message, nuint wParam)
    {
        if (_stage is null) return false;
        switch (message)
        {
            case ChangedMessage:
                if (wParam == 1) SystemStatus.FindSound();
                Update();
                return true;
            case WM.WM_POWERBROADCAST:
                Update();
                return false;
            case WM.WM_TIMECHANGE:
                Update();
                NextMinute();
                return false;
            case WM.WM_TIMER when wParam == MinuteTimer:
                SystemStatus.AskNetwork();
                Update();
                NextMinute();
                return true;
            case WM.WM_TIMER when wParam == RevealTimer:
                Native.KillTimer(_agent, RevealTimer);
                if (!_shown && MouseIsOver())
                {
                    IsInside = true;
                    DockHost.SettleNow();
                    Hover();
                }
                return true;
            default: return false;
        }
    }

    private static void NextMinute()
    {
        var now = DateTime.Now;
        Native.SetTimer(_agent, MinuteTimer, (uint)(60_050 - now.Second * 1000 - now.Millisecond), 0);
    }

    public static void Update()
    {
        SystemStatus.Read();
        Draw();
    }

    // ---- Drawing ----

    private static int Px(float units) => (int)MathF.Round(units * _scale);

    /// <summary>Places the parts and draws them, when anything looks different from before.</summary>
    private static void Draw()
    {
        if (_stage is null) return;
        var now = DateTime.Now;
        string time = LocalTime.Time(now), date = LocalTime.ShortDate(now);
        var state = $"{time}|{date}|{SystemStatus.Language}|{SystemStatus.Network}{SystemStatus.Signal}|{SystemStatus.HasSound}{Waves}|" +
            $"{SystemStatus.HasBattery}{SystemStatus.IsCharging}{SystemStatus.Battery}|{SystemStatus.HasNews}";
        if (state != _drawn)
        {
            _drawn = state;
            Place(time, date);
            var old = _ink.Brush as CompositionSurfaceBrush;
            _ink.Brush = _stage.Draw(_width, _height, 1, c => Ink(c, time, date));
            (old?.Surface as IDisposable)?.Dispose();
            old?.Dispose();
            _ink.Size = new(_width, _height);
            PlaceInput();
        }
        ShowLabel();
    }

    private static int Waves => SystemStatus.IsMuted || SystemStatus.Volume == 0 ? 0 : SystemStatus.Volume <= 40 ? 1 : 2;

    private static void Place(string time, string date)
    {
        Parts.Clear();
        Lines.Clear();
        int x = Px(6), space = Px(5), line = Px(1);
        Add(Part.Arrow, 32);
        if (SystemStatus.Language.Length > 0) Add(Part.Language, 46);
        Divide();
        x += Px(3);
        Add(Part.Network, 30);
        if (SystemStatus.HasSound) Add(Part.Sound, 30);
        if (SystemStatus.HasBattery) Add(Part.Battery, 34);
        x += Px(3);
        Divide();
        var text = Math.Max(_stage!.Measure(time, 14, 600).Width, _stage.Measure(date, 12, 400).Width);
        Add(Part.Clock, MathF.Ceiling(text) + 22);
        _width = x + Px(6);

        int left = Left - _screen.Left, top = _bottom - _top - Px(12) - DockSizes.At(_scale).Pad - _height; // in line with the dock's icons
        _panel.Offset = new(left - _around, top - _around, 0);
        _panel.Size = new(_width + 2 * _around, _height + 2 * _around);
        _ink.Offset = new(left, top, 0);
        if (_glass is not null)
        {
            _glass.Offset = new(left, top);
            _glass.Size = new(_width, _height);
        }

        void Add(Part part, float units)
        {
            var width = Px(units);
            Parts.Add((part, x, width));
            x += width;
        }

        void Divide()
        {
            Lines.Add(x + space);
            x += 2 * space + line;
        }
    }

    private static int Left => _screen.Right - Px(Side) - _width;

    private static void Ink(Graphics.Canvas c, string time, string date)
    {
        var ink = _look.Mark with { Opacity = .95 }; // text needs to be clearer than the dock's dots
        var faint = ink with { Opacity = ink.Opacity * .3 };
        float middle = _height / 2f, unit = _scale;
        foreach (var line in Lines)
        {
            var tall = Px(24) + (Px(24) ^ _height) % 2;
            c.Bar(line, (_height - tall) / 2f, Px(1), tall, 0, _look.Line);
        }
        foreach (var (part, x, width) in Parts)
        {
            float center = x + width / 2f, size = 20 * unit, left = center - size / 2, top = middle - size / 2;
            void Draw(string path, Paint paint, bool fill = false, float pen = 1.6f) => c.Path(path, left, top, size, paint, pen, fill, 20);
            switch (part)
            {
                case Part.Arrow:
                    Draw("M5.5 12.2L10 7.8L14.5 12.2", ink);
                    break;
                case Part.Language:
                    c.TextMiddle(SystemStatus.Language, center, middle, 13 * unit, 600, ink);
                    break;
                case Part.Network when SystemStatus.Network == Network.Wired:
                    Draw("M3 4.2L17 4.2L17 12.6L3 12.6Z", ink);
                    Draw("M10 12.6L10 16", ink);
                    Draw("M6.6 16L13.4 16", ink);
                    break;
                case Part.Network:
                    var bars = SystemStatus.Network == Network.None ? 0 : SystemStatus.Signal;
                    Draw("M2.6 8.65A10.6 10.6 0 0 1 17.4 8.65", bars >= 4 ? ink : faint);
                    Draw("M5.3 11.55A6.7 6.7 0 0 1 14.7 11.55", bars >= 2 ? ink : faint);
                    Draw("M7.9 14.35A3 3 0 0 1 12.1 14.35", bars >= 1 ? ink : faint);
                    if (SystemStatus.Network == Network.None) Draw("M3.5 3.5L16.5 16.5", ink);
                    break;
                case Part.Sound:
                    Draw("M2.6 7.8L5.2 7.8L9 4.6L9 15.4L5.2 12.2L2.6 12.2Z", ink);
                    if (Waves >= 1) Draw("M11.9 7.8A3.2 3.2 0 0 1 11.9 12.2", ink);
                    if (Waves == 2) Draw("M14.4 5.6A6.3 6.3 0 0 1 14.4 14.4", ink);
                    if (Waves == 0)
                    {
                        Draw("M12.6 8L16.6 12", ink);
                        Draw("M16.6 8L12.6 12", ink);
                    }
                    break;
                case Part.Battery:
                    left = center - 12.2f * unit; // it is wider than the others
                    Draw("M22.6 8.6L22.6 11.4", ink);
                    if (SystemStatus.IsCharging)
                    {
                        // The outline leaves room for the bolt.
                        Draw("M8.2 14.6L4.6 14.6A2.8 2.8 0 0 1 1.8 11.8L1.8 8.2A2.8 2.8 0 0 1 4.6 5.4L8.9 5.4", ink);
                        Draw("M13.8 5.4L17.4 5.4A2.8 2.8 0 0 1 20.2 8.2L20.2 11.8A2.8 2.8 0 0 1 17.4 14.6L13.1 14.6", ink);
                        Draw("M12.2 3.2L7.6 10.7L10.6 10.7L9.8 16.8L14.4 9.3L11.4 9.3Z", ink, true, .6f);
                        break;
                    }
                    Draw("M4.6 5.4L17.4 5.4A2.8 2.8 0 0 1 20.2 8.2L20.2 11.8A2.8 2.8 0 0 1 17.4 14.6L4.6 14.6A2.8 2.8 0 0 1 1.8 11.8L1.8 8.2A2.8 2.8 0 0 1 4.6 5.4Z", ink);
                    c.Bar(left + 4.2f * unit, top + 7.8f * unit, Math.Max(1.6f, 13.6f * SystemStatus.Battery / 100) * unit, 4.4f * unit, 1 * unit,
                        SystemStatus.Battery <= 20 ? DockLook.Attention : ink);
                    break;
                case Part.Clock:
                    c.TextMiddle(time, center, middle - 7.7f * unit, 14 * unit, 600, ink);
                    c.TextMiddle(date, center, middle + 8.3f * unit, 12 * unit, 400, ink);
                    if (SystemStatus.HasNews) c.Circle(x + width - Px(6), Px(14), 3 * unit, DockLook.Attention);
                    break;
            }
        }
    }

    private static string Describe(Part part) => part switch
    {
        Part.Arrow => "Background apps",
        Part.Language => SystemStatus.LanguageName,
        Part.Network => SystemStatus.Network switch
        {
            Network.None => "No internet",
            Network.Wired => $"{SystemStatus.NetworkName}, wired",
            _ => $"{SystemStatus.NetworkName}, {(SystemStatus.Signal >= 4 ? "strong" : SystemStatus.Signal >= 2 ? "medium" : "weak")} signal",
        },
        Part.Sound => SystemStatus.IsMuted ? "Muted" : $"Sound {SystemStatus.Volume}%",
        Part.Battery => $"{SystemStatus.Battery}%" + (SystemStatus.IsCharging ? SystemStatus.Battery == 100 ? ", plugged in" : ", charging" : SystemStatus.BatteryLeft switch
        {
            null => "",
            { TotalMinutes: < 90 } left => $", about {Math.Max(5, Math.Round(left.TotalMinutes / 5) * 5)} minutes left",
            { } left => $", about {Math.Round(left.TotalHours)} hours left",
        }),
        _ => $"{LocalTime.Weekday(DateTime.Now)}, {LocalTime.Date(DateTime.Now)}",
    };

    private static void ShowLabel()
    {
        var at = Parts.FindIndex(p => p.Part == _over);
        if (at < 0 || !_shown || AppsList.IsOpen && _over == Part.Arrow)
        {
            _label.Opacity = 0;
            _hover.Opacity = 0;
            return;
        }
        var text = Describe(Parts[at].Part);
        if (text != _labelText)
        {
            _labelText = text;
            var old = _label.Brush as CompositionSurfaceBrush;
            (_label.Brush, _label.Size) = DockHost.MakeLabel(_stage!, _scale, text.Length > 60 ? text[..59] + "…" : text);
            (old?.Surface as IDisposable)?.Dispose();
            old?.Dispose();
        }
        // Wi-Fi, sound and battery open the same panel, so they light up together.
        var (from, to) = (at, at);
        if (IsQuick(Parts[at].Part)) (from, to) = (Parts.FindIndex(p => IsQuick(p.Part)), Parts.FindLastIndex(p => IsQuick(p.Part)));
        var extra = from == at && to == at && !IsQuick(Parts[at].Part) ? 0 : Px(3);
        int left = Left - _screen.Left, x = Parts[from].X - extra, width = Parts[to].X + Parts[to].Width + extra - x, tall = _height - 2 * Px(6);
        _hover.Offset = new(left + x, _ink.Offset.Y + Px(6), 0);
        _hover.Size = new(width, tall);
        _hover.Opacity = 1;
        var place = left + Parts[at].X + (Parts[at].Width - _label.Size.X) / 2;
        _label.Offset = new(MathF.Round(Math.Min(place, _screen.Width - Px(8) - _label.Size.X)), _ink.Offset.Y - Px(16) - _label.Size.Y, 0);
        _label.Opacity = 1;
    }

    private static bool IsQuick(Part part) => part is Part.Network or Part.Sound or Part.Battery;

    // ---- Coming and going ----

    /// <param name="blocked">Something fills the whole screen.</param>
    /// <param name="wanted">The mouse is on the dock, so this comes along.</param>
    public static void Settle(bool blocked, bool wanted)
    {
        if (_stage is null) return;
        _blocked = blocked || IsPanelOpen(); // Windows' panels need the same corner
        if (_blocked) IsInside = false;
        var area = new PixelRect(Left, _bottom - Px(Side) - _height, _screen.Right, _bottom);
        var show = !_blocked && (IsInside || wanted || AppsList.IsOpen || !DockWindows.AnyIn(area));
        if (show != _shown)
        {
            _shown = show;
            _all.Offset = new(0, show ? 0 : Hidden, 0);
            if (!show) _over = null;
            ShowLabel();
        }
        PlaceInput();
        if (!_blocked) DockHost.StayAboveTaskbar(_input, _screen.Right - Px(Side) - _width / 2);
    }

    private static bool IsPanelOpen()
    {
        var front = GetForegroundWindow();
        if (!DockWindows.IsShown((nint)front)) return false; // Windows can call a closed panel the one in front
        return DockWindows.ClassOf((nint)front) switch
        {
            "ControlCenterWindow" or "TopLevelWindowForOverflowXamlIsland" => true,
            "Windows.UI.Core.CoreWindow" => Path.GetFileName(AppWindow.ProgramPath((nint)front) ?? "").Equals("ShellExperienceHost.exe", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static void PlaceInput()
    {
        if (_input == HWND.NULL) return;
        if (_blocked)
        {
            _inputAt = default;
            ShowWindow(_input, SW.SW_HIDE);
            return;
        }
        var height = _shown ? Px(Side) + _height : Math.Max(2, Px(3));
        var place = new PixelRect(Left, _bottom - height, _screen.Right, _bottom);
        if (place == _inputAt && IsWindowVisible(_input)) return;
        _inputAt = place;
        SetWindowPos(_input, HWND.HWND_TOPMOST, place.Left, place.Top, place.Width, place.Height, SWP.SWP_NOACTIVATE | SWP.SWP_SHOWWINDOW);
    }

    // ---- Mouse ----

    private static bool MouseIsOver()
    {
        if (AppPaths.IsIsolated) return _tracking;
        POINT p;
        return GetCursorPos(&p) && WindowFromPoint(p) == _input;
    }

    private static int _pointer;

    private static void Hover()
    {
        Part? over = null;
        foreach (var (part, x, width) in Parts)
            if (_pointer >= x && _pointer < x + width) over = part;
        if (_pointer >= _width && Parts.Count > 0) over = Part.Clock; // the very corner is easy to hit
        if (over is null) return; // between two parts: stay with the last one
        if (over == _over) return;
        _over = over;
        ShowLabel();
    }

    [UnmanagedCallersOnly]
    private static LRESULT InputProc(HWND window, uint message, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (_stage is not null)
                switch (message)
                {
                    case WM.WM_MOUSEMOVE:
                        _pointer = (short)(nint)lParam;
                        if (!_tracking)
                        {
                            var track = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TME.TME_LEAVE, hwndTrack = window };
                            _tracking = AppPaths.IsIsolated || TrackMouseEvent(&track);
                        }
                        if (!_shown) Native.SetTimer(_agent, RevealTimer, 45, 0); // passing by isn't asking for it
                        else
                        {
                            IsInside = true;
                            Hover();
                        }
                        return 0;
                    case WM.WM_MOUSELEAVE:
                        _tracking = false;
                        if (MouseIsOver()) return 0;
                        Native.KillTimer(_agent, RevealTimer);
                        (IsInside, _over) = (false, null);
                        ShowLabel();
                        DockHost.SettleSoon();
                        return 0;
                    case WM.WM_LBUTTONUP when _shown && _over is { } part:
                        Click(part);
                        return 0;
                    case WM.WM_MOUSEWHEEL when _over == Part.Sound:
                        _wheel += (short)((nuint)wParam >> 16);
                        var steps = _wheel / 120;
                        _wheel -= steps * 120;
                        if (steps != 0) SystemStatus.ChangeVolume(steps * 2); // as Windows does over its own symbol
                        return 0;
                    case WM.WM_MOUSEACTIVATE: return MA.MA_NOACTIVATE;
                }
        }
        catch (Exception e) { Log.Write($"Status bar message {message:X}: {e}"); }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    private static void Click(Part part)
    {
        if (part != Part.Arrow) AppsList.Close();
        switch (part)
        {
            case Part.Arrow:
                if (AppsList.IsOpen) AppsList.Close();
                else
                {
                    var (_, x, width) = Parts.Find(p => p.Part == Part.Arrow);
                    AppsList.Show(_stage!, Left + x + width / 2, _bottom - Px(Side) - _height - Px(12), _scale, _screen, () =>
                    {
                        if (_stage is null) return;
                        ShowLabel();
                        DockHost.SettleSoon();
                    });
                    ShowLabel();
                }
                return;
            case Part.Language:
                DockHost.Press(VK.VK_LWIN, VK.VK_SPACE);
                break;
            case Part.Clock:
                SystemStatus.MarkSeen();
                Draw();
                DockHost.Press(VK.VK_LWIN, 'N');
                break;
            default:
                DockHost.Press(VK.VK_LWIN, 'A');
                break;
        }
    }
}
