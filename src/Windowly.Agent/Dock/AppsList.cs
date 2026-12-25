using System.Buffers.Binary;
using System.Runtime.InteropServices;
using TerraFX.Interop.Windows;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using Windowly.Core;
using static TerraFX.Interop.Windows.Windows;

namespace Windowly.Agent.Dock;

/// <summary>The background apps, above the status bar's arrow. Clicks go to the apps, as they would on the taskbar.</summary>
internal static unsafe class AppsList
{
    private const string WindowClass = "Windowly.Apps";
    private const float Cell = 44, Pad = 10, Title = 30, Symbol = 20;
    private const int Most = 5; // in a row

    private static HWND _window;
    private static DesktopWindowTarget? _target;
    private static Stage? _stage;
    private static SpriteVisual? _back, _hover, _ink;
    private static readonly List<TrayIcon> Shown = [];
    private static Action? _closed;
    private static bool _registered, _tracking, _closing;
    private static float _scale;
    private static int _middle, _bottom, _width, _height, _columns;
    private static PixelRect _screen;
    private static TrayIcon? _over, _clicked;
    private static PixelRect _clickedAt;

    public static bool IsOpen => _window != HWND.NULL;

    public static void Show(Stage stage, int middle, int bottom, float scale, PixelRect screen, Action closed)
    {
        Close();
        (_stage, _middle, _bottom, _scale, _screen, _closed) = (stage, middle, bottom, scale, screen, closed);
        Taskbar.Clean();
        var instance = GetModuleHandleW(null);
        fixed (char* name = WindowClass, title = "Background apps")
        {
            if (!_registered)
            {
                var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), style = CS.CS_DBLCLKS, lpfnWndProc = &Proc, hInstance = instance, lpszClassName = name, hCursor = LoadCursorW(HINSTANCE.NULL, IDC.IDC_ARROW) };
                RegisterClassExW(&wc);
                _registered = true;
            }
            _window = CreateWindowExW(WS.WS_EX_TOOLWINDOW | WS.WS_EX_TOPMOST | WS.WS_EX_NOREDIRECTIONBITMAP, name, title, unchecked((uint)WS.WS_POPUP), 0, 0, 1, 1, HWND.NULL, HMENU.NULL, instance, null);
        }
        if (_window == HWND.NULL) return;
        var c = stage.Compositor;
        var root = c.CreateContainerVisual();
        (_back, _hover, _ink) = (c.CreateSpriteVisual(), c.CreateSpriteVisual(), c.CreateSpriteVisual());
        foreach (var part in (ReadOnlySpan<SpriteVisual>)[_back, _hover, _ink]) root.Children.InsertAtTop(part);
        _hover.Size = new(Px(Cell));
        _hover.Brush = stage.Draw(Px(Cell), Px(Cell), scale, k => k.Bar(2, 2, Cell - 4, Cell - 4, 10, new(new(255, 255, 255), .14)));
        _hover.Opacity = 0;
        _hover.ImplicitAnimations = stage.Glide(120, "Opacity");
        _target = stage.Attach(_window, root);
        Taskbar.AppsChanged += Draw;
        Draw();

        var appear = c.CreateScalarKeyFrameAnimation();
        appear.InsertKeyFrame(0, 0);
        appear.InsertKeyFrame(1, 1);
        appear.Duration = TimeSpan.FromMilliseconds(Stage.Animates ? 120 : 1);
        root.StartAnimation("Opacity", appear);
        ShowWindow(_window, AppPaths.IsIsolated ? SW.SW_SHOWNOACTIVATE : SW.SW_SHOW);
        if (!AppPaths.IsIsolated) SetForegroundWindow(_window); // so that it hears when something else is clicked
    }

    private static int Px(float units) => (int)MathF.Round(units * _scale);

    private static void Draw()
    {
        if (!IsOpen || _stage is null) return;
        Shown.Clear();
        Shown.AddRange(Taskbar.Apps.Icons.Where(i => i.IsVisible));
        if (_over is not null && !Shown.Contains(_over)) _over = null;
        _columns = Math.Clamp(Shown.Count, 4, Most);
        int rows = Math.Max(1, (Shown.Count + _columns - 1) / _columns), width = 2 * Px(Pad) + _columns * Px(Cell), height = Px(Title) + rows * Px(Cell) + 2 * Px(Pad);
        if ((width, height) != (_width, _height) || _back!.Brush is null)
        {
            (_width, _height) = (width, height);
            var x = Math.Clamp(_middle - width / 2, _screen.Left + Px(8), _screen.Right - width - Px(8));
            SetWindowPos(_window, HWND.HWND_TOPMOST, x, _bottom - height, width, height, SWP.SWP_NOACTIVATE);
            Replace(_back!, _stage.Draw(width, height, 1, c =>
            {
                c.Bar(0, 0, width, height, 16 * _scale, DockLook.PopFill with { Opacity = 1 });
                c.Edge(width, height, 16 * _scale, DockLook.PopEdge);
            }));
            _back!.Size = _ink!.Size = new(width, height);
        }
        Replace(_ink!, _stage.Draw(width, height, 1, Ink));
        PlaceHover();
    }

    private static void Replace(SpriteVisual visual, CompositionSurfaceBrush brush)
    {
        var old = visual.Brush as CompositionSurfaceBrush;
        visual.Brush = brush;
        (old?.Surface as IDisposable)?.Dispose();
        old?.Dispose();
    }

    /// <summary>Where an app's place starts. Every row is centered, also one that isn't full.</summary>
    private static (int X, int Y) At(int i)
    {
        int row = i / _columns, inRow = Math.Min(_columns, Shown.Count - row * _columns);
        return ((_width - inRow * Px(Cell)) / 2 + i % _columns * Px(Cell), Px(Pad) + Px(Title) + row * Px(Cell));
    }

    private static void Ink(Widgets.Graphics.Canvas c)
    {
        var size = 13 * _scale;
        var text = _over is null ? Shown.Count == 0 ? "No background apps" : "Background apps" : NameOf(_over);
        var room = _width - 2 * Px(Pad) - 8 * _scale;
        if (c.Measure(text, size, 400).Width > room)
        {
            while (text.Length > 1 && c.Measure(text + "…", size, 400).Width > room) text = text[..^1];
            text = text.TrimEnd() + "…";
        }
        c.TextMiddle(text, _width / 2f, Px(Pad) + Px(Title) / 2f - 2 * _scale, size, 400, DockLook.PopInk with { Opacity = _over is null ? .7 : 1 });
        int cell = Px(Cell), most = Px(Symbol);
        for (var i = 0; i < Shown.Count; i++)
        {
            if (Taskbar.Look(Shown[i].Kept) is not { } picture) continue;
            var (x, y) = At(i);
            // Icons that are nearly the right size stay as they are, so that they are perfectly sharp.
            var side = Math.Max(picture.Width, picture.Height);
            var zoom = side <= most && side >= most * .75f ? 1 : most / (float)side;
            int w = (int)MathF.Round(picture.Width * zoom), h = (int)MathF.Round(picture.Height * zoom);
            c.Image(picture, x + (cell - w) / 2, y + (cell - h) / 2, w, h, 0);
        }
    }

    private static string NameOf(TrayIcon icon)
    {
        var tip = string.Join(", ", icon.Tip.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return tip.Length > 0 ? tip : Path.GetFileNameWithoutExtension(AppWindow.ProgramPath((nint)(int)icon.Window) ?? "Unknown app");
    }

    private static void PlaceHover()
    {
        var at = _over is null ? -1 : Shown.IndexOf(_over);
        if (at >= 0) _hover!.Offset = new(At(at).X, At(at).Y, 0);
        _hover!.Opacity = at >= 0 ? 1 : 0;
    }

    public static void Close()
    {
        if (!IsOpen || _closing) return;
        _closing = true;
        Taskbar.AppsChanged -= Draw;
        _target?.Dispose();
        var window = _window;
        _window = default;
        DestroyWindow(window);
        (_target, _stage, _back, _hover, _ink, _over, _tracking) = (null, null, null, null, null, null, false);
        (_width, _height, _closing) = (0, 0, false);
        Shown.Clear();
        _closed?.Invoke();
    }

    // ---- Mouse ----

    private static void Hover(LPARAM position)
    {
        int x = (short)(nint)position, y = (short)((nint)position >> 16), cell = Px(Cell);
        TrayIcon? over = null;
        for (var i = 0; i < Shown.Count; i++)
            if (At(i) is var (left, top) && x >= left && x < left + cell && y >= top && y < top + cell) over = Shown[i];
        if (over == _over) return;
        _over = over;
        Replace(_ink!, _stage!.Draw(_width, _height, 1, Ink));
        PlaceHover();
    }

    private static void Click(params ReadOnlySpan<uint> events)
    {
        if (_over is not { } icon) return;
        POINT p;
        GetCursorPos(&p);
        RECT r;
        GetWindowRect(_window, &r);
        var (x, y) = At(Shown.IndexOf(icon));
        _clicked = icon;
        _clickedAt = new(r.left + x, r.top + y, r.left + x + Px(Cell), r.top + y + Px(Cell));
        var window = (HWND)(nint)(int)icon.Window;
        AllowSetForegroundWindow(AppWindow.ProcessId((nint)window)); // so that its menu or window can come to the front
        foreach (var what in events)
        {
            var (wParam, lParam) = icon.Tell(what, p.x, p.y);
            if (!PostMessageW(window, icon.Callback, wParam, lParam)) { Log.Write($"{NameOf(icon)} didn't take a click"); break; }
        }
    }

    /// <summary>Tells an app that asks where its icon is, for example to open its window there. Null for any other question.</summary>
    public static LRESULT? Place(ReadOnlySpan<byte> question)
    {
        if (_clicked is null || question.Length < 40) return null;
        uint what = Read(question, 4), window = Read(question, 16), id = Read(question, 20);
        var guid = new Guid(question.Slice(24, 16));
        if (guid != default ? guid != _clicked.Guid : (window, id) != (_clicked.Window, _clicked.Id)) return null;
        return what switch
        {
            1 => Pack(_clickedAt.Left, _clickedAt.Top),
            2 => Pack(_clickedAt.Right, _clickedAt.Bottom),
            _ => null,
        };

        static uint Read(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
        static LRESULT Pack(int x, int y) => (nint)(int)((uint)(ushort)x | (uint)(ushort)y << 16);
    }

    [UnmanagedCallersOnly]
    private static LRESULT Proc(HWND window, uint message, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (window == _window && window != HWND.NULL && _stage is not null)
                switch (message)
                {
                    case WM.WM_MOUSEMOVE:
                        if (!_tracking)
                        {
                            var track = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TME.TME_LEAVE, hwndTrack = window };
                            _tracking = AppPaths.IsIsolated || TrackMouseEvent(&track);
                        }
                        Hover(lParam);
                        return 0;
                    case WM.WM_MOUSELEAVE:
                        _tracking = false;
                        Hover(-1);
                        return 0;
                    case WM.WM_LBUTTONUP:
                        if (_over is { Version: >= 3 }) Click(WM.WM_LBUTTONDOWN, WM.WM_LBUTTONUP, 0x400 /* chosen */);
                        else Click(WM.WM_LBUTTONDOWN, WM.WM_LBUTTONUP);
                        return 0;
                    case WM.WM_LBUTTONDBLCLK: // some apps only open with a double click
                        Click(WM.WM_LBUTTONDBLCLK);
                        return 0;
                    case WM.WM_RBUTTONUP:
                        if (_over is { Version: >= 3 }) Click(WM.WM_RBUTTONDOWN, WM.WM_RBUTTONUP, WM.WM_CONTEXTMENU);
                        else Click(WM.WM_RBUTTONDOWN, WM.WM_RBUTTONUP);
                        return 0;
                    case WM.WM_KEYDOWN when wParam == VK.VK_ESCAPE:
                    case WM.WM_ACTIVATE when ((nuint)wParam & 0xFFFF) == 0:
                        Close();
                        return 0;
                }
        }
        catch (Exception e) { Log.Write($"Background apps message {message:X}: {e}"); }
        return DefWindowProcW(window, message, wParam, lParam);
    }
}
