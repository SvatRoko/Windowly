using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Windowly.Core;

namespace Windowly.Studio;

/// <summary>Names and icons for apps, from Windows itself. Handles Store apps and ordinary programs alike.</summary>
internal static class AppCatalog
{
    private static readonly Dictionary<string, (string? Name, BitmapSource? Icon)> Cache = [];

    /// <summary>One entry per app that has a window open which can be resized or maximized.</summary>
    public static List<AppRule> OpenApps() =>
        OpenWindows().Select(w => w.App).DistinctBy(a => a.App).ToList();

    public static List<(nint Window, AppRule App)> OpenWindows()
    {
        var found = new List<(nint, AppRule)>();
        foreach (var window in AppWindow.All())
        {
            if (!AppWindow.IsAppWindow(window) || !(AppWindow.CanResize(window) || AppWindow.CanMaximize(window))) continue;
            if (AppWindow.ProgramPath(window) is not { } path || AppRule.AppId(path) == "windowly.studio.exe") continue;
            var source = AppWindow.StoreId(window) is { } id && id.Contains('!') ? @"shell:AppsFolder\" + id : path;
            found.Add((window, FromSource(AppRule.AppId(path), source)));
        }
        return found;
    }

    public static AppRule FromSource(string app, string source) => new() { App = app, Source = source, Name = Look(source).Name ?? app };

    public static BitmapSource? Icon(AppRule app) => app.Source is null ? null : Look(app.Source).Icon;

    private static (string? Name, BitmapSource? Icon) Look(string source)
    {
        if (Cache.TryGetValue(source, out var known)) return known;
        (string?, BitmapSource?) result = (null, null);
        try
        {
            var iid = typeof(IShellItem).GUID;
            if (SHCreateItemFromParsingName(source, 0, iid, out var item) == 0)
                result = (Name(item, source), Image((IShellItemImageFactory)item));
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException)
        {
            Log.Write($"No icon for {source}: {e.Message}");
        }
        return Cache[source] = result;
    }

    private static string? Name(IShellItem item, string source)
    {
        // A program's description ("Google Chrome") reads better than its file name.
        if (!source.StartsWith("shell:", StringComparison.Ordinal))
        {
            var description = System.Diagnostics.FileVersionInfo.GetVersionInfo(source).FileDescription;
            if (!string.IsNullOrWhiteSpace(description)) return description.Trim();
        }
        return item.GetDisplayName(0, out var text) == 0 ? text : null;
    }

    private static BitmapSource? Image(IShellItemImageFactory factory)
    {
        if (factory.GetImage(new SIZE { cx = 48, cy = 48 }, 4 /* icon only */, out var bitmap) != 0) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { DeleteObject(bitmap); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx, cy; }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler();
        void GetParent();
        [PreserveSig] int GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, uint flags, out nint bitmap);
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint context, in Guid iid, out IShellItem item);
    [DllImport("gdi32")]
    private static extern bool DeleteObject(nint handle);
}
