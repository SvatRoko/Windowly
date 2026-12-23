using System.Runtime.InteropServices;

namespace Windowly.Core;

/// <summary>Reads facts about other programs' windows. Never changes them.</summary>
public static unsafe partial class AppWindow
{
    private const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    private const long WS_CHILD = 0x40000000, WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000, WS_MAXIMIZEBOX = 0x00010000;
    private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private const uint DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14;
    private const string StoreFrame = "applicationframehost.exe";

    /// <summary>
    /// True for an ordinary app window that is on screen. Dialogs, pop-ups, tool windows and windows
    /// on another virtual desktop don't count.
    /// </summary>
    public static bool IsAppWindow(nint hwnd)
    {
        if (!IsWindowVisible(hwnd) || GetWindow(hwnd, 4 /* GW_OWNER */) != 0) return false;
        long style = GetWindowLongPtr(hwnd, GWL_STYLE), ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        if ((style & WS_CHILD) != 0 || (ex & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0) return false;
        var cloaked = 0;
        if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, &cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        return ClassName(hwnd) is not ("#32770" or "Progman" or "WorkerW" or "Shell_TrayWnd");
    }

    public static bool IsMinimized(nint hwnd) => IsIconic(hwnd);
    public static bool CanResize(nint hwnd) => (GetWindowLongPtr(hwnd, GWL_STYLE) & WS_THICKFRAME) != 0;
    public static bool CanMaximize(nint hwnd) => (GetWindowLongPtr(hwnd, GWL_STYLE) & WS_MAXIMIZEBOX) != 0;

    /// <summary>A video or game filling the screen, as opposed to a maximized window.</summary>
    public static bool IsFullScreen(nint hwnd) =>
        (GetWindowLongPtr(hwnd, GWL_STYLE) & WS_CAPTION) != WS_CAPTION &&
        GetWindowRect(hwnd, out var rect) && TryGetScreen(hwnd, out var screen, out _) && rect.Covers(screen);

    /// <summary>The window as you see it, without the invisible resize borders Windows adds.</summary>
    public static bool TryGetRects(nint hwnd, out PixelRect visible, out PixelRect full)
    {
        visible = default;
        if (!GetWindowRect(hwnd, out full)) return false;
        fixed (PixelRect* p = &visible)
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, p, (uint)sizeof(PixelRect)) != 0) visible = full;
        return true;
    }

    public static bool TryGetScreen(nint hwnd, out PixelRect screen, out PixelRect work)
    {
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        var ok = GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* nearest */), ref info);
        (screen, work) = (info.Monitor, info.Work);
        return ok;
    }

    /// <summary>Full path of the program behind a window, or null if Windows won't say yet.</summary>
    public static string? ProgramPath(nint hwnd)
    {
        var path = ProcessPath(ProcessId(hwnd));
        if (path is null || AppRule.AppId(path) != StoreFrame) return path;
        // Some Store apps live inside a frame owned by Windows; the real app is a child window.
        var core = FindWindowEx(hwnd, 0, "Windows.UI.Core.CoreWindow", null);
        return core == 0 ? null : ProcessPath(ProcessId(core));
    }

    /// <summary>The Store identity of a window's app, or null for ordinary programs.</summary>
    public static string? StoreId(nint hwnd)
    {
        var core = FindWindowEx(hwnd, 0, "Windows.UI.Core.CoreWindow", null);
        var process = OpenProcess(0x1000, false, ProcessId(core == 0 ? hwnd : core));
        if (process == 0) return null;
        const int max = 512;
        var buffer = stackalloc char[max];
        uint length = max;
        var result = GetApplicationUserModelId(process, &length, buffer);
        CloseHandle(process);
        return result == 0 && length > 1 ? new string(buffer, 0, (int)length - 1) : null;
    }

    public static uint ProcessId(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid;
    }

    public static string Title(nint hwnd)
    {
        const int max = 256;
        var buffer = stackalloc char[max];
        return new string(buffer, 0, InternalGetWindowText(hwnd, buffer, max));
    }

    public static List<nint> All()
    {
        var list = new List<nint>();
        var handle = GCHandle.Alloc(list);
        EnumWindows(&Collect, GCHandle.ToIntPtr(handle));
        handle.Free();
        return list;
    }

    [UnmanagedCallersOnly]
    private static int Collect(nint hwnd, nint state)
    {
        ((List<nint>)GCHandle.FromIntPtr(state).Target!).Add(hwnd);
        return 1;
    }

    private static string? ProcessPath(uint pid)
    {
        var process = OpenProcess(0x1000 /* limited information */, false, pid);
        if (process == 0) return null;
        const int max = 1024;
        var buffer = stackalloc char[max];
        uint length = max;
        var ok = QueryFullProcessImageName(process, 0, buffer, ref length);
        CloseHandle(process);
        return ok ? new string(buffer, 0, (int)length) : null;
    }

    private static string ClassName(nint hwnd)
    {
        var buffer = stackalloc char[256];
        return new string(buffer, 0, GetClassName(hwnd, buffer, 256));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public uint cbSize; public PixelRect Monitor, Work; public uint Flags; }

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);
    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hwnd);
    [LibraryImport("user32")]
    private static partial nint GetWindow(nint hwnd, uint command);
    [LibraryImport("user32", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hwnd, int index);
    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hwnd, out PixelRect rect);
    [LibraryImport("user32")]
    private static partial nint MonitorFromWindow(nint hwnd, uint flags);
    [LibraryImport("user32", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MONITORINFO info);
    [LibraryImport("user32")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [LibraryImport("user32", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowEx(nint parent, nint after, string className, string? title);
    [LibraryImport("user32", EntryPoint = "GetClassNameW")]
    private static partial int GetClassName(nint hwnd, char* buffer, int max);
    [LibraryImport("user32")]
    private static partial int InternalGetWindowText(nint hwnd, char* buffer, int max); // can't hang on a frozen app
    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint state);
    [LibraryImport("dwmapi")]
    private static partial int DwmGetWindowAttribute(nint hwnd, uint attribute, void* value, uint size);
    [LibraryImport("kernel32")]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32", EntryPoint = "QueryFullProcessImageNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(nint process, uint flags, char* buffer, ref uint length);
    [LibraryImport("kernel32")]
    private static partial int GetApplicationUserModelId(nint process, uint* length, char* buffer);
}
