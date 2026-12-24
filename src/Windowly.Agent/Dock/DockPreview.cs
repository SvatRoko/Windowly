using TerraFX.Interop.Windows;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using Windowly.Core;
using static TerraFX.Interop.Windows.Windows;

namespace Windowly.Agent.Dock;

/// <summary>Small live pictures of an app's windows, above its icon. Windows draws and updates them itself.</summary>
internal static unsafe class DockPreview
{
    private const string WindowClass = "Windowly.Preview";
    private const nuint CloseTimer = 1;
    private const int Most = 6;

    private static HWND _window;
    private static DesktopWindowTarget? _target;
    private static readonly List<nint> Thumbnails = [];
    private static IReadOnlyList<nint> _windows = [];
    private static Action? _closed;
    private static Stage? _stage;
    private static SpriteVisual? _hover;
    private static bool _registered, _tracking;
    private static float _scale;
    private static int _over = -1;
    private static bool _overClose;

    private const float Pad = 14, Wide = 208, Tall = 122, Title = 28, Space = 14;

    public static bool IsOpen => _window != HWND.NULL;

    public static void Show(Stage stage, IReadOnlyList<nint> windows, int middle, int bottom, float scale, PixelRect screen, Action closed)
    {
        Release();
        (_stage, _scale, _closed) = (stage, scale, closed);
        _windows = [.. windows.Take(Math.Min(Most, Math.Max(1, (int)((screen.Width / scale - 60) / (Wide + Space))))).Order()]; // always in the same order
        int w = Px(2 * Pad - Space + _windows.Count * (Wide + Space)), h = Px(Pad + Title + Tall + Pad - 4);
        var x = Math.Clamp(middle - w / 2, screen.Left + Px(8), screen.Right - w - Px(8));

        var instance = GetModuleHandleW(null);
        fixed (char* name = WindowClass, title = "Windowly preview")
        {
            if (!_registered)
            {
                var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &Proc, hInstance = instance, lpszClassName = name, hCursor = LoadCursorW(HINSTANCE.NULL, IDC.IDC_ARROW) };
                RegisterClassExW(&wc);
                _registered = true;
            }
            _window = CreateWindowExW(WS.WS_EX_TOOLWINDOW | WS.WS_EX_NOACTIVATE | WS.WS_EX_TOPMOST | WS.WS_EX_NOREDIRECTIONBITMAP, name, title, unchecked((uint)WS.WS_POPUP),
                x, bottom - h, w, h, HWND.NULL, HMENU.NULL, instance, null);
        }
        if (_window == HWND.NULL) return;

        var root = stage.Compositor.CreateContainerVisual();
        var back = stage.Compositor.CreateSpriteVisual();
        back.Size = new(w, h);
        back.Brush = stage.Draw(w, h, scale, c =>
        {
            c.Bar(0, 0, w / scale, h / scale, 16, DockLook.PopFill with { Opacity = 1 });
            c.Edge(w / scale, h / scale, 16, DockLook.PopEdge);
            for (var i = 0; i < _windows.Count; i++)
            {
                var left = Pad + i * (Wide + Space);
                var text = AppWindow.Title(_windows[i]);
                c.Text(text.Length == 0 ? "Window" : text, left, Pad - 4, 13, 400, DockLook.PopInk, maxWidth: Wide - 28);
                c.Bar(left, Pad - 4 + Title - 2, Wide, Tall, 6, new(new(28, 29, 33)));
            }
        });
        _hover = stage.Compositor.CreateSpriteVisual();
        root.Children.InsertAtTop(back);
        root.Children.InsertAtTop(_hover);
        _target = stage.Attach(_window, root);

        for (var i = 0; i < _windows.Count; i++) AddThumbnail(i);
        DrawHover();
        ShowWindow(_window, SW.SW_SHOWNOACTIVATE);
    }

    private static int Px(float units) => (int)MathF.Round(units * _scale);

    private static void AddThumbnail(int i)
    {
        HTHUMBNAIL thumbnail;
        if (DwmRegisterThumbnail(_window, (HWND)_windows[i], &thumbnail).FAILED) return;
        Thumbnails.Add((nint)thumbnail);
        SIZE source;
        if (DwmQueryThumbnailSourceSize(thumbnail, &source).FAILED || source.cx <= 0 || source.cy <= 0) return;
        int left = Px(Pad + i * (Wide + Space)), top = Px(Pad - 4 + Title - 2), wide = Px(Wide), tall = Px(Tall);
        var zoom = Math.Min(wide / (double)source.cx, tall / (double)source.cy);
        int w = (int)(source.cx * zoom), h = (int)(source.cy * zoom);
        var look = new DWM_THUMBNAIL_PROPERTIES
        {
            dwFlags = DWM.DWM_TNP_RECTDESTINATION | DWM.DWM_TNP_VISIBLE, fVisible = BOOL.TRUE,
            rcDestination = new RECT { left = left + (wide - w) / 2, top = top + (tall - h) / 2, right = left + (wide - w) / 2 + w, bottom = top + (tall - h) / 2 + h },
        };
        DwmUpdateThumbnailProperties(thumbnail, &look);
    }

    /// <summary>The cross to close a window shows on the one under the mouse.</summary>
    private static void DrawHover()
    {
        if (_hover is null || _stage is null) return;
        _hover.IsVisible = _over >= 0;
        if (_over < 0) return;
        const float size = 22;
        _hover.Size = new(Px(size), Px(size));
        _hover.Offset = new(Px(Pad + _over * (Wide + Space) + Wide - size), Px(Pad - 4 - 3), 0);
        _hover.Brush = _stage.Draw(Px(size), Px(size), _scale, c =>
        {
            if (_overClose) c.Bar(0, 0, size, size, 6, new(new(255, 255, 255), .16));
            c.Stroke([(7.5f, 7.5f), (14.5f, 14.5f)], 1.4f, DockLook.PopInk);
            c.Stroke([(14.5f, 7.5f), (7.5f, 14.5f)], 1.4f, DockLook.PopInk);
        });
    }

    /// <summary>Leaves a moment to move the mouse from the icon to the previews.</summary>
    public static void CloseSoon() => SetTimer(_window, CloseTimer, 280, null);

    public static void Close()
    {
        if (!IsOpen) return;
        Release();
        _closed?.Invoke();
    }

    private static void Release()
    {
        foreach (var thumbnail in Thumbnails) DwmUnregisterThumbnail((HTHUMBNAIL)thumbnail);
        Thumbnails.Clear();
        _target?.Dispose();
        (_target, _hover, _over, _overClose, _tracking) = (null, null, -1, false, false);
        var window = _window;
        _window = default;
        if (window != HWND.NULL) DestroyWindow(window);
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static LRESULT Proc(HWND window, uint message, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (window == _window && window != HWND.NULL)
                switch (message)
                {
                    case WM.WM_MOUSEMOVE:
                        KillTimer(window, CloseTimer);
                        if (!_tracking)
                        {
                            var track = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TME.TME_LEAVE, hwndTrack = window };
                            _tracking = TrackMouseEvent(&track);
                        }
                        float x = (short)(nint)lParam / _scale - Pad, y = (short)((nint)lParam >> 16) / _scale;
                        var over = x < 0 || x % (Wide + Space) > Wide ? -1 : Math.Min((int)(x / (Wide + Space)), _windows.Count - 1);
                        var close = over >= 0 && y < Pad + Title - 6 && x % (Wide + Space) > Wide - 26;
                        if ((over, close) != (_over, _overClose))
                        {
                            (_over, _overClose) = (over, close);
                            DrawHover();
                        }
                        return 0;
                    case WM.WM_MOUSELEAVE:
                        _tracking = false;
                        CloseSoon();
                        return 0;
                    case WM.WM_LBUTTONUP when _over >= 0:
                        var target = _windows[_over];
                        if (_overClose) DockWindows.Close(target);
                        else DockWindows.Show(target);
                        Close();
                        return 0;
                    case WM.WM_TIMER when wParam == CloseTimer:
                        KillTimer(window, CloseTimer);
                        Close();
                        return 0;
                    case WM.WM_MOUSEACTIVATE: return MA.MA_NOACTIVATE;
                }
        }
        catch (Exception e) { Log.Write($"Preview message {message:X}: {e}"); }
        return DefWindowProcW(window, message, wParam, lParam);
    }
}
