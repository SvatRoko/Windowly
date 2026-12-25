using System.Runtime.InteropServices;
using TerraFX.Interop.Windows;
using Windowly.Agent.Widgets;
using Windowly.Core;
using static TerraFX.Interop.Windows.Windows;

namespace Windowly.Agent.Dock;

/// <summary>
/// Takes over from Windows' taskbar while the status bar is on. The taskbar keeps running, because
/// Windows needs it, but it can't be seen or clicked. Apps look for a window with a certain name to
/// show their icon beside the clock; an invisible one with that name hears them first and passes
/// everything on, so nothing is missing when the taskbar comes back.
/// </summary>
internal static unsafe class Taskbar
{
    private const string Name = "Shell_TrayWnd", TestName = "Windowly.TestTray"; // tests must not touch the real one
    private const uint Raise = SWP.SWP_NOACTIVATE | SWP.SWP_NOMOVE | SWP.SWP_NOSIZE;

    private static HWND _window;
    private static bool _registered;

    public static Tray Apps { get; private set; } = new();
    public static event Action? AppsChanged;

    public static bool IsReplaced => _window != HWND.NULL;

    /// <summary>True while Windowly itself asks all apps to show their icons again.</summary>
    public static bool IsAsking { get; private set; }

    /// <summary>Windows' own taskbar on the main screen, not the stand-in.</summary>
    public static HWND Real
    {
        get
        {
            fixed (char* name = Name)
                for (var window = FindWindowExW(HWND.NULL, HWND.NULL, name, null); window != HWND.NULL; window = FindWindowExW(HWND.NULL, window, name, null))
                    if (AppWindow.ProcessId((nint)window) != Environment.ProcessId) return window;
            return default;
        }
    }

    public static void Replace(bool on)
    {
        if (on == IsReplaced)
        {
            if (on) Keep();
            else Hide(false); // also when an earlier run ended without putting it back
            return;
        }
        if (on)
        {
            Listen();
            if (IsReplaced) Keep();
            return;
        }
        Hide(false);
        DestroyWindow(_window);
        _window = default;
        foreach (var icon in Apps.Icons) Drop(icon);
        Apps = new();
    }

    /// <summary>Windows sometimes moves its taskbar to the front, or starts it again.</summary>
    public static void Keep()
    {
        if (!IsReplaced) return;
        if (!AppPaths.IsIsolated)
            fixed (char* name = Name)
                if (FindWindowW(name, null) != _window) SetWindowPos(_window, HWND.HWND_TOPMOST, 0, 0, 0, 0, Raise);
        Hide(true);
    }

    private static void Hide(bool hide)
    {
        if (AppPaths.IsIsolated) return;
        var taskbar = Real;
        if (taskbar == HWND.NULL) return;
        var style = GetWindowLongW(taskbar, GWL.GWL_EXSTYLE);
        byte alpha = 255;
        uint flags = 0;
        var gone = (style & WS.WS_EX_LAYERED) != 0 && GetLayeredWindowAttributes(taskbar, null, &alpha, &flags) && (flags & LWA.LWA_ALPHA) != 0 && alpha == 0;
        if (gone == hide) return;
        if (hide) SetWindowLongW(taskbar, GWL.GWL_EXSTYLE, style | WS.WS_EX_LAYERED);
        SetLayeredWindowAttributes(taskbar, 0, (byte)(hide ? 0 : 255), LWA.LWA_ALPHA);
        if (hide) return;
        SetWindowLongW(taskbar, GWL.GWL_EXSTYLE, style & ~WS.WS_EX_LAYERED);
        RedrawWindow(taskbar, null, HRGN.NULL, RDW.RDW_INVALIDATE | RDW.RDW_FRAME | RDW.RDW_ALLCHILDREN);
    }

    private static void Listen()
    {
        var instance = GetModuleHandleW(null);
        fixed (char* name = AppPaths.IsIsolated ? TestName : Name)
        {
            if (!_registered)
            {
                var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &Proc, hInstance = instance, lpszClassName = name };
                RegisterClassExW(&wc);
                _registered = true;
            }
            _window = CreateWindowExW(WS.WS_EX_TOOLWINDOW | WS.WS_EX_TOPMOST | WS.WS_EX_NOACTIVATE, name, null, unchecked((uint)WS.WS_POPUP), 0, 0, 0, 0, HWND.NULL, HMENU.NULL, instance, null);
        }
        if (!IsReplaced)
        {
            Log.Write("The background apps can't be shown, so the Windows taskbar stays.");
            return;
        }
        ChangeWindowMessageFilterEx(_window, WM.WM_COPYDATA, 1 /* allow */, null);
        SetWindowPos(_window, HWND.HWND_TOPMOST, 0, 0, 0, 0, Raise);
        Ask();
    }

    /// <summary>Apps only say once that they are there. This is how Windows makes them say it again.</summary>
    public static void Ask()
    {
        if (!IsReplaced || AppPaths.IsIsolated) return;
        IsAsking = true;
        SendNotifyMessageW(HWND.HWND_BROADCAST, Native.RegisterWindowMessage("TaskbarCreated"), 0, 0);
        IsAsking = false;
    }

    // ---- What apps send ----

    [UnmanagedCallersOnly]
    private static LRESULT Proc(HWND window, uint message, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (message == WM.WM_COPYDATA) return OnData((COPYDATASTRUCT*)(nint)lParam, wParam);
            // Messages above this range go to every window, so the taskbar gets them by itself.
            if (message is WM.WM_COMMAND or >= WM.WM_USER and < 0xC000 && !AppPaths.IsIsolated)
                return InSendMessage() ? Pass(message, wParam, lParam) : PostMessageW(Real, message, wParam, lParam) ? 1 : 0;
        }
        catch (Exception e) { Log.Write($"Taskbar message {message:X}: {e}"); }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    private static LRESULT OnData(COPYDATASTRUCT* data, WPARAM from)
    {
        var bytes = new Span<byte>(data->lpData, (int)data->cbData);
        if (data->dwData == 3 && AppsList.Place(bytes) is { } place) return place;
        var result = Pass(WM.WM_COPYDATA, from, (LPARAM)(nint)data);
        if (data->dwData != 1) return result;

        if (bytes.Length > 8 && bytes[4] == 0 && result == 0)
        {
            // The taskbar already had this one from before. Without a yes, some apps would keep trying.
            bytes[4] = 1;
            result = Pass(WM.WM_COPYDATA, from, (LPARAM)(nint)data);
            bytes[4] = 0;
        }
        var change = Apps.Read(bytes, out var icon);
        if (change == TrayChange.None) return result;
        if (change == TrayChange.Removed) Drop(icon!);
        else if (icon!.Given != 0)
        {
            var copy = CopyIcon((HICON)icon.Given);
            if (copy != HICON.NULL)
            {
                Drop(icon);
                icon.Kept = (nint)copy;
            }
            icon.Given = 0;
        }
        AppsChanged?.Invoke();
        return AppPaths.IsIsolated ? 1 : result;
    }

    private static LRESULT Pass(uint message, WPARAM wParam, LPARAM lParam)
    {
        if (AppPaths.IsIsolated) return 0;
        nuint result = 0;
        SendMessageTimeoutW(Real, message, wParam, lParam, 2 /* not when it hangs */, 1000, &result);
        return (nint)result;
    }

    public static void Clean()
    {
        foreach (var icon in Apps.Clean(w => IsWindow((HWND)(nint)(int)w))) Drop(icon);
    }

    private static void Drop(TrayIcon icon)
    {
        if (icon.Kept != 0) DestroyIcon((HICON)icon.Kept);
        icon.Kept = 0;
    }

    /// <summary>An icon as a picture. Drawn on black and on white, so that it works for old icons without transparency too.</summary>
    public static Picture? Look(nint icon)
    {
        ICONINFO info;
        if (!GetIconInfo((HICON)icon, &info)) return null;
        BITMAP bitmap;
        var source = info.hbmColor != HBITMAP.NULL ? info.hbmColor : info.hbmMask;
        GetObjectW((HGDIOBJ)source, sizeof(BITMAP), &bitmap);
        int width = bitmap.bmWidth, height = info.hbmColor != HBITMAP.NULL ? bitmap.bmHeight : bitmap.bmHeight / 2;
        if (info.hbmColor != HBITMAP.NULL) DeleteObject((HGDIOBJ)info.hbmColor);
        if (info.hbmMask != HBITMAP.NULL) DeleteObject((HGDIOBJ)info.hbmMask);
        if (width is <= 0 or > 256 || height is <= 0 or > 256) return null;

        var black = Paint(0);
        var white = Paint(255);
        for (var i = 0; i < black.Length; i += 4)
            black[i + 3] = (byte)Math.Clamp(255 - (white[i + 1] - black[i + 1]), Math.Max(black[i], Math.Max(black[i + 1], black[i + 2])), 255);
        return new(width, height, black);

        byte[] Paint(byte ground)
        {
            var pixels = new byte[width * height * 4];
            var form = new BITMAPINFO();
            form.bmiHeader = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
            void* bits;
            var dc = CreateCompatibleDC(HDC.NULL);
            var canvas = CreateDIBSection(dc, &form, 0, &bits, HANDLE.NULL, 0);
            var old = SelectObject(dc, (HGDIOBJ)canvas);
            new Span<byte>(bits, pixels.Length).Fill(ground);
            DrawIconEx(dc, 0, 0, (HICON)icon, width, height, 0, HBRUSH.NULL, DI.DI_NORMAL);
            GdiFlush();
            new Span<byte>(bits, pixels.Length).CopyTo(pixels);
            SelectObject(dc, old);
            DeleteObject((HGDIOBJ)canvas);
            DeleteDC(dc);
            return pixels;
        }
    }
}
