using TerraFX.Interop.Windows;
using Windowly.Core;
using static TerraFX.Interop.Windows.Windows;

namespace Windowly.Agent.Dock;

/// <summary>Knows which app every open window belongs to, and shows and closes windows.</summary>
internal static unsafe class DockWindows
{
    private static readonly Dictionary<nint, DockApp> Known = [];

    /// <summary>The app windows that are open, the last used first.</summary>
    public static List<(nint Window, DockApp App)> Open()
    {
        var open = new List<(nint, DockApp)>();
        foreach (var window in AppWindow.All())
        {
            if (!AppWindow.IsAppWindow(window)) continue;
            if (!Known.TryGetValue(window, out var app))
            {
                if (AppWindow.Title(window).Length == 0) continue; // still opening, or a helper window
                app = new() { Id = IdOf(window) is { Length: > 0 } id ? id : AppWindow.StoreId(window) ?? "", Path = AppWindow.ProgramPath(window) ?? "" };
                if (app.Id.Length + app.Path.Length == 0) continue;
                Known[window] = app;
            }
            open.Add((window, app));
        }
        foreach (var gone in Known.Keys.Where(w => !IsWindow((HWND)w)).ToArray()) Known.Remove(gone);
        return open;
    }

    /// <summary>True when a window reaches into this area of the main screen.</summary>
    public static bool AnyIn(PixelRect area)
    {
        foreach (var window in AppWindow.All())
            if (AppWindow.IsAppWindow(window) && !AppWindow.IsMinimized(window) && AppWindow.TryGetRects(window, out var r, out _) &&
                r.Left < area.Right && r.Right > area.Left && r.Top < area.Bottom && r.Bottom > area.Top) return true;
        return false;
    }

    /// <summary>True while a game or video fills the main screen.</summary>
    public static bool IsFullScreen(PixelRect screen)
    {
        var front = (nint)GetForegroundWindow();
        return AppWindow.IsAppWindow(front) && AppWindow.IsFullScreen(front) && !IsZoomed((HWND)front) && AppWindow.TryGetScreen(front, out var on, out _) && on == screen;
    }

    public static string ClassOf(nint window)
    {
        const int max = 256;
        var name = stackalloc char[max];
        return new(name, 0, GetClassNameW((HWND)window, name, max));
    }

    public static bool IsShown(nint window)
    {
        uint cloaked = 0;
        DwmGetWindowAttribute((HWND)window, (uint)DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(uint));
        return IsWindowVisible((HWND)window) && cloaked == 0;
    }

    public static void Show(nint window)
    {
        if (IsIconic((HWND)window)) ShowWindowAsync((HWND)window, SW.SW_RESTORE);
        SetForegroundWindow((HWND)window);
    }

    public static void Minimize(nint window) => ShowWindowAsync((HWND)window, SW.SW_MINIMIZE);

    public static void Close(nint window) => PostMessageW((HWND)window, WM.WM_SYSCOMMAND, SC.SC_CLOSE, 0);

    /// <summary>The name a window gave itself, which keeps web apps apart from their browser.</summary>
    private static string IdOf(nint window)
    {
        using ComPtr<IPropertyStore> store = default;
        if (SHGetPropertyStoreForWindow((HWND)window, __uuidof<IPropertyStore>(), (void**)store.GetAddressOf()).FAILED) return "";
        var key = new PROPERTYKEY { fmtid = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
        PROPVARIANT value;
        if (store.Get()->GetValue(&key, &value).FAILED) return "";
        var id = value.vt == (ushort)VARENUM.VT_LPWSTR ? new string(value.pwszVal) : "";
        PropVariantClear(&value);
        return id;
    }
}
