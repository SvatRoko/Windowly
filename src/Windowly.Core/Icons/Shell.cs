using System.Runtime.InteropServices;

namespace Windowly.Core.Icons;

/// <summary>The few parts of the Windows shell icons need: reading an icon, and reading and changing a shortcut.</summary>
public static unsafe partial class Shell
{
    private static readonly Guid ShellLinkClass = new("00021401-0000-0000-C000-000000000046"), ShellLinkId = new("000214F9-0000-0000-C000-000000000046"),
        PersistFileId = new("0000010b-0000-0000-C000-000000000046"), ImageFactoryId = new("bcc18b79-ba16-442f-80c4-8a59c30c463b"),
        ItemId = new("43826d1e-e718-42ee-bc55-a1e261c37bfe"),
        PropertiesId = new("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), PropertiesHandler = new("0384e1a4-1523-439c-a4c8-ab911052f586"),
        EnumItemsId = new("70629033-e363-4a28-a567-0db78006e6d7"), EnumItemsHandler = new("94f60519-2850-4924-aa5a-d15e84868039");

    private static readonly string InstallerFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer") + "\\";

    /// <summary>What a shortcut opens and shows. Target is empty for places such as Control Panel, and for apps that Windows Installer looks after.</summary>
    public readonly record struct Shortcut(string Target, string IconPath);

    /// <summary>Runs work that talks to the shell on a thread set up for it.</summary>
    public static void Run(Action work)
    {
        Exception? problem = null;
        var thread = new Thread(() =>
        {
            CoInitializeEx(0, 2 /* single-threaded */);
            try { work(); }
            catch (Exception e) { problem = e; }
            finally { CoUninitialize(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (problem is not null) throw new InvalidOperationException(problem.Message, problem);
    }

    /// <summary>The icon of a file or shortcut, or the picture itself for an image. Null when there is none.</summary>
    public static IconPixels? LoadIcon(string path, bool isPicture = false)
    {
        if (SHCreateItemFromParsingName(path, 0, ImageFactoryId, out var factory) < 0) return null;
        try
        {
            nint bitmap;
            const uint iconOnly = 4, biggerIsFine = 1;
            var size = 256L << 32 | 256;
            var getImage = (delegate* unmanaged<nint, long, uint, nint*, int>)(*(void***)factory)[3];
            if (getImage(factory, size, isPicture ? biggerIsFine : iconOnly, &bitmap) < 0) return null;
            try
            {
                Bitmap info;
                if (GetObject(bitmap, sizeof(Bitmap), &info) == 0 || info.Width is <= 0 or > 4096 || info.Height is <= 0 or > 4096) return null;
                var header = new BitmapHeader { Size = 40, Width = info.Width, Height = -info.Height, Planes = 1, Bits = 32 };
                var bytes = new byte[info.Width * info.Height * 4];
                var screen = GetDC(0);
                int lines;
                fixed (byte* b = bytes) lines = GetDIBits(screen, bitmap, 0, (uint)info.Height, b, &header, 0);
                ReleaseDC(0, screen);
                return lines == 0 ? null : IconPixels.FromWindows(info.Width, info.Height, bytes);
            }
            finally { DeleteObject(bitmap); }
        }
        finally { Release(factory); }
    }

    public static Shortcut ReadShortcut(string path) => Open(path, false, (link, _) =>
    {
        const int max = 1024;
        var text = stackalloc char[max];
        text[0] = '\0';
        var target = ((delegate* unmanaged<nint, char*, int, void*, uint, int>)(*(void***)link)[3])(link, text, max, null, 0) == 0 ? new string(text) : "";
        text[0] = '\0';
        int index;
        ((delegate* unmanaged<nint, char*, int, int*, int>)(*(void***)link)[16])(link, text, max, &index);
        // Those report their icon instead of the program they open.
        if (Path.GetExtension(target).Equals(".ico", StringComparison.OrdinalIgnoreCase) || target.StartsWith(InstallerFolder, StringComparison.OrdinalIgnoreCase)) target = "";
        return new Shortcut(target, Environment.ExpandEnvironmentVariables(new string(text)));
    });

    /// <summary>Gives a shortcut another icon and changes nothing else about it. An empty path returns it to its app's icon.</summary>
    public static void SetShortcutIcon(string path, string icon) => Open(path, true, (link, file) =>
    {
        fixed (char* i = icon, p = path)
        {
            Check(((delegate* unmanaged<nint, char*, int, int>)(*(void***)link)[17])(link, i, 0));
            Check(((delegate* unmanaged<nint, char*, int, int>)(*(void***)file)[6])(file, p, 1));
        }
        return 0;
    });

    public const string Explorer = "Microsoft.Windows.Explorer";

    /// <summary>Everything in Windows' list of all apps, Store apps included.</summary>
    public static IReadOnlyList<DockApp> StartApps()
    {
        var apps = new List<DockApp>();
        if (SHCreateItemFromParsingName("shell:AppsFolder", 0, ItemId, out var folder) < 0) return apps;
        try
        {
            nint list;
            fixed (Guid* handler = &EnumItemsHandler, id = &EnumItemsId)
                if (((delegate* unmanaged<nint, nint, Guid*, Guid*, nint*, int>)(*(void***)folder)[3])(folder, 0, handler, id, &list) < 0) return apps;
            try
            {
                nint item;
                uint got;
                while (((delegate* unmanaged<nint, uint, nint*, uint*, int>)(*(void***)list)[3])(list, 1, &item, &got) == 0 && got == 1)
                {
                    try
                    {
                        const uint shown = 0, relative = 0x80018001;
                        var app = new DockApp { Id = ItemName(item, relative), Name = ItemName(item, shown), Path = ItemTarget(item) };
                        if (app.Id == Explorer) app.Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                        // Leave out websites, documents and uninstallers.
                        var isApp = app.Path.Length == 0 ? !app.Id.Contains("://") : StartIcons.AppTypes.Contains(Path.GetExtension(app.Path), StringComparer.OrdinalIgnoreCase);
                        if (app.Id.Length > 0 && app.Name.Length > 0 && isApp && !app.Name.StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase)) apps.Add(app);
                    }
                    finally { Release(item); }
                }
            }
            finally { Release(list); }
        }
        finally { Release(folder); }
        return apps;
    }

    private static string ItemName(nint item, uint form)
    {
        char* text;
        if (((delegate* unmanaged<nint, uint, char**, int>)(*(void***)item)[5])(item, form, &text) < 0) return "";
        var name = new string(text);
        CoTaskMemFree(text);
        return name;
    }

    private static string ItemTarget(nint item)
    {
        nint details;
        fixed (Guid* handler = &PropertiesHandler, id = &PropertiesId)
            if (((delegate* unmanaged<nint, nint, Guid*, Guid*, nint*, int>)(*(void***)item)[3])(item, 0, handler, id, &details) < 0) return "";
        try
        {
            var key = new PropertyKey { Set = new("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), Id = 2 }; // the program an entry opens
            Variant value = default;
            if (((delegate* unmanaged<nint, PropertyKey*, Variant*, int>)(*(void***)details)[5])(details, &key, &value) < 0) return "";
            const ushort text = 31;
            var path = value.Type == text ? new string((char*)value.Pointer) : "";
            PropVariantClear(&value);
            return path;
        }
        finally { Release(details); }
    }

    /// <summary>The name of something Windows can show, such as a hidden Store app, or null.</summary>
    public static string? NameOf(string source)
    {
        if (SHCreateItemFromParsingName(source, 0, ItemId, out var item) < 0) return null;
        try { return ItemName(item, 0) is { Length: > 0 } name ? name : null; }
        finally { Release(item); }
    }

    private static T Open<T>(string path, bool write, Func<nint, nint, T> use)
    {
        Check(CoCreateInstance(ShellLinkClass, 0, 1, ShellLinkId, out var link));
        try
        {
            nint file;
            fixed (Guid* id = &PersistFileId) Check(((delegate* unmanaged<nint, Guid*, nint*, int>)(*(void***)link)[0])(link, id, &file));
            try
            {
                fixed (char* p = path) Check(((delegate* unmanaged<nint, char*, uint, int>)(*(void***)file)[5])(file, p, write ? 2u : 0u));
                return use(link, file);
            }
            finally { Release(file); }
        }
        finally { Release(link); }
    }

    /// <summary>Tells Windows to show a shortcut's new icon.</summary>
    public static void NotifyChanged(string path)
    {
        const int updateItem = 0x2000;
        const uint isPath = 5;
        fixed (char* p = path) SHChangeNotify(updateItem, isPath, p, null);
    }

    /// <summary>Tells Windows to read all icons again.</summary>
    public static void NotifyAllIcons() => SHChangeNotify(0x08000000, 0, null, null);

    private static void Release(nint com) => ((delegate* unmanaged<nint, uint>)(*(void***)com)[2])(com);

    private static void Check(int result)
    {
        if (result < 0) throw new IOException($"Windows refused with {result:X8}.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap { public int Type, Width, Height, WidthBytes; public short Planes, BitsPixel; public nint Bits; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Set; public uint Id; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Variant { public ushort Type, A, B, C; public nint Pointer, More; }

    [LibraryImport("ole32")]
    private static partial int PropVariantClear(Variant* value);
    [LibraryImport("ole32")]
    private static partial void CoTaskMemFree(void* memory);
    [LibraryImport("ole32")]
    private static partial int CoInitializeEx(nint reserved, uint flags);
    [LibraryImport("ole32")]
    private static partial void CoUninitialize();
    [LibraryImport("ole32")]
    private static partial int CoCreateInstance(in Guid type, nint outer, uint context, in Guid id, out nint result);
    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, nint context, in Guid id, out nint result);
    [LibraryImport("shell32")]
    private static partial void SHChangeNotify(int change, uint flags, void* first, void* second);
    [LibraryImport("gdi32", EntryPoint = "GetObjectW")]
    private static partial int GetObject(nint handle, int size, Bitmap* result);
    [LibraryImport("gdi32")]
    private static partial int GetDIBits(nint dc, nint bitmap, uint start, uint lines, byte* bits, BitmapHeader* info, uint usage);
    [LibraryImport("gdi32")]
    private static partial int DeleteObject(nint handle);
    [LibraryImport("user32")]
    private static partial nint GetDC(nint window);
    [LibraryImport("user32")]
    private static partial int ReleaseDC(nint window, nint dc);
}
