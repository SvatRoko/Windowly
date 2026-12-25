using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Windowly.Core.Icons;

/// <summary>An app as the dock shows it.</summary>
/// <param name="Icon">A square picture of <see cref="DockIcons.Size"/> pixels.</param>
public sealed record DockFace(DockApp App, Picture Icon);

/// <summary>
/// The dock's icons. A separate short run makes them and leaves them in a folder, ready to show, so
/// the dock itself never holds the code or memory for reading other programs' icons.
/// </summary>
public static class DockIcons
{
    public const int Size = 128;
    private const int Magic = 0x31444B57;

    /// <summary>Stands for the Start button, which is no app but gets an icon in the same look.</summary>
    public static readonly DockApp Start = new() { Id = "windowly:start", Name = "Start" };

    private static string Folder => Path.Combine(AppPaths.DataDir, "icons", "dock");

    /// <summary>Changes whenever the icons would come out differently.</summary>
    public static string Stamp(Settings s) =>
        Hash($"{IconStyle.Version}|logo2|{s.Widgets.Look}|{(s.Widgets.Look == WidgetLook.Custom ? s.Widgets.CustomColor : "")}|{string.Join("|", s.Icons.Choices.Select(c => c.App + ">" + c.Picture))}")[..8];

    public static string FileFor(DockApp app, string stamp) => Path.Combine(Folder, $"{Hash(app.Key())}-{stamp}.icon");

    public static DockFace? Load(DockApp app, string stamp)
    {
        try
        {
            using var file = new BinaryReader(File.OpenRead(FileFor(app, stamp)));
            if (file.ReadInt32() != Magic) return null;
            var found = new DockApp { Id = file.ReadString(), Name = file.ReadString(), Path = file.ReadString() };
            var pixels = file.ReadBytes(Size * Size * 4);
            return pixels.Length == Size * Size * 4 ? new(found, new(Size, Size, pixels)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Makes the icons of these apps. Must run on a thread from <see cref="Shell.Run"/>.</summary>
    public static void Make(IEnumerable<DockApp> apps, Settings settings)
    {
        Directory.CreateDirectory(Folder);
        var stamp = Stamp(settings);
        IReadOnlyList<DockApp>? known = null;
        IReadOnlyList<StartApp>? changed = null;
        foreach (var app in apps)
        {
            var found = app;
            IconPixels? icon;
            if (app.Key() == Start.Key())
            {
                found = Start;
                icon = IconStyle.StartButton(settings.Widgets.Look, settings.Widgets.CustomColor);
            }
            else
            {
                found = Identify(app, known ??= Shell.StartApps());
                icon = StartIcons.Make(found.Name, StartIcons.SourceOf(found, changed ??= StartIcons.Changed()), settings) ?? (found.Path.Length > 0 ? StartIcons.Make(found.Name, found.Path, settings) : null)
                    ?? IconStyle.Make(IconStyle.Unknown(), settings.Widgets.Look, settings.Widgets.CustomColor);
            }
            Write(FileFor(app, stamp), found, Square(icon));
        }
        foreach (var old in Directory.EnumerateFiles(Folder, "*.icon"))
            if (!old.EndsWith($"-{stamp}.icon", StringComparison.Ordinal)) File.Delete(old);
    }

    /// <summary>Finds the proper name of a window's app, from the list of all apps or else from its program file.</summary>
    public static DockApp Identify(DockApp app, IReadOnlyList<DockApp> known)
    {
        if (known.FirstOrDefault(k => app.Id.Length > 0 && k.Id.Equals(app.Id, StringComparison.OrdinalIgnoreCase)) is { } same)
            return same with { Path = same.Path.Length > 0 ? same.Path : app.Path };
        // Several of Windows' tools open through File Explorer's program, so File Explorer itself comes first.
        if (known.Where(k => app.Path.Length > 0 && k.Path.Equals(app.Path, StringComparison.OrdinalIgnoreCase)).MaxBy(k => k.Id == Shell.Explorer) is { } program) return program;
        // Some Store apps are left out of the list, such as the second Photos app that opens pictures.
        if (app.Id.Contains('!') && Shell.NameOf(app.Source()) is { } hidden) return app with { Name = hidden };
        if (app.Path.Length == 0) return app with { Name = app.Name.Length > 0 ? app.Name : app.Id };
        var description = File.Exists(app.Path) ? FileVersionInfo.GetVersionInfo(app.Path).FileDescription : null;
        // The id a window gives itself is only good for opening when Windows' own list has it too.
        return new() { Path = app.Path, Name = string.IsNullOrWhiteSpace(description) ? Path.GetFileNameWithoutExtension(app.Path) : description.Trim() };
    }

    /// <summary>The apps on the Windows taskbar, to start the dock with something familiar.</summary>
    public static IReadOnlyList<DockApp> FromTaskbar()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        var names = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.lnk").Select(f => Path.GetFileNameWithoutExtension(f)!).ToArray() : [];
        var known = Shell.StartApps();
        return [.. names.Select(n => known.FirstOrDefault(k => k.Name.Equals(n, StringComparison.CurrentCultureIgnoreCase))).OfType<DockApp>()
            .OrderByDescending(a => a.Id == Shell.Explorer)];
    }

    private static IconPixels Square(IconPixels icon)
    {
        var scale = (double)Size / Math.Max(icon.Width, icon.Height);
        int w = Math.Max(1, (int)Math.Round(icon.Width * scale)), h = Math.Max(1, (int)Math.Round(icon.Height * scale));
        return icon.Resized(w, h).Crop(-(Size - w) / 2, -(Size - h) / 2, Size, Size);
    }

    private static void Write(string path, DockApp app, IconPixels icon)
    {
        var bgra = icon.ToBgra();
        for (var i = 0; i < bgra.Length; i += 4)
            for (var c = 0; c < 3; c++) bgra[i + c] = (byte)((bgra[i + c] * bgra[i + 3] + 127) / 255); // as the compositor wants it
        var temporary = $"{path}.{Environment.ProcessId}.tmp";
        using (var file = new BinaryWriter(File.Create(temporary)))
        {
            file.Write(Magic);
            file.Write(app.Id);
            file.Write(app.Name);
            file.Write(app.Path);
            file.Write(bgra);
        }
        File.Move(temporary, path, overwrite: true);
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
}
