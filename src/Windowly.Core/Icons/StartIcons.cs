using System.Security.Cryptography;
using System.Text;

namespace Windowly.Core.Icons;

/// <summary>One part of the Start menu, and where its original shortcuts and new icons are kept.</summary>
public sealed record StartPlace(string Shortcuts, string Originals, string Icons)
{
    /// <summary>The current user's own shortcuts. No permission is needed to change them.</summary>
    public static StartPlace Own => new(
        AppPaths.IsIsolated ? Path.Combine(AppPaths.DataDir, "start") : Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        Path.Combine(AppPaths.DataDir, "icons", "originals"), Path.Combine(AppPaths.DataDir, "icons", "start"));

    /// <summary>
    /// Shortcuts for everyone on this PC. Changing them needs an administrator, so they are changed
    /// only once, to point to icon files this user may replace. The originals stay out of reach of
    /// programs without administrator rights, because they are copied back with those rights.
    /// </summary>
    public static StartPlace Shared
    {
        get
        {
            var home = AppPaths.IsIsolated ? Path.Combine(AppPaths.DataDir, "shared") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windowly");
            return new(AppPaths.IsIsolated ? Path.Combine(AppPaths.DataDir, "start-shared") : Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Path.Combine(home, "Original shortcuts"), Path.Combine(home, "Icons"));
        }
    }
}

/// <summary>An app in the Start menu.</summary>
/// <param name="Changed">Whether it shows an icon by Windowly now.</param>
public sealed record StartApp(string Name, string Path, string Id, StartPlace Place, bool Changed, string IconPath, string Target)
{
    public string Original => System.IO.Path.Combine(Place.Originals, Id + ".lnk");

    /// <summary>Something that still has the app's own icon.</summary>
    public string Source => !Changed ? Path : HasOriginal ? Original : Target.Length > 0 ? Target : Path;

    /// <summary>False when there is no copy, or when an update edited the shortcut since, so that the copy is out of date.</summary>
    public bool HasOriginal
    {
        get
        {
            try { return File.Exists(Original) && Shell.ReadShortcut(Original).Target.Equals(Target, StringComparison.OrdinalIgnoreCase); }
            catch (IOException) { return false; }
        }
    }
}

/// <summary>
/// Changes icons in the Start menu. Before a shortcut is touched, an exact copy is kept, and going
/// back restores that copy byte for byte. When an app's update replaces or edits its shortcut, the
/// new one becomes the original.
/// </summary>
public static class StartIcons
{
    internal static readonly string[] AppTypes = [".exe", ".msc", ".com", ".bat", ".cmd"];

    public static IReadOnlyList<StartApp> Apps(StartPlace place)
    {
        var apps = new List<StartApp>();
        if (!Directory.Exists(place.Shortcuts)) return apps;
        var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var path in Directory.EnumerateFiles(place.Shortcuts, "*.lnk", all))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var relative = Path.GetRelativePath(place.Shortcuts, path);
            if (name.StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("Startup\\", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var shortcut = Shell.ReadShortcut(path);
                var changed = shortcut.IconPath.StartsWith(place.Icons + "\\", StringComparison.OrdinalIgnoreCase);
                // Leave documents and shortcuts to programs that are gone, but never lose sight of one that was changed.
                if (!changed && shortcut.Target.Length > 0 && (!AppTypes.Contains(Path.GetExtension(shortcut.Target), StringComparer.OrdinalIgnoreCase) || !File.Exists(shortcut.Target))) continue;
                apps.Add(new(name, path, Hash(relative.ToLowerInvariant()), place, changed, shortcut.IconPath, shortcut.Target));
            }
            catch (IOException) { } // a damaged shortcut
        }
        return apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    /// <summary>Brings the Start menu in line with the settings. Does nothing for icons that are already right.</summary>
    public static void Apply(Settings settings, StartPlace own, StartPlace shared)
    {
        if (settings.Icons.InStart) ApplyOwn(settings, own);
        else Restore(own);
        ApplyShared(settings, shared, Path.Combine(Path.GetDirectoryName(own.Icons)!, "shared.txt"));
    }

    /// <summary>Every shortcut that shows an icon by Windowly now.</summary>
    public static IReadOnlyList<StartApp> Changed() => [.. Apps(StartPlace.Own).Concat(Apps(StartPlace.Shared)).Where(a => a.Changed)];

    /// <summary>
    /// Something with an app's own icon. Windows' list of apps takes its icons from the shortcuts in
    /// Start, so for a changed shortcut the original has to be found.
    /// </summary>
    public static string SourceOf(DockApp app, IReadOnlyList<StartApp> changed) => changed
        .Where(c => c.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase))
        .MaxBy(c => app.Path.Length > 0 && c.Target.Equals(app.Path, StringComparison.OrdinalIgnoreCase))?.Source ?? app.Source();

    /// <summary>The icon an app gets, or null when its own icon can't be read.</summary>
    public static IconPixels? Make(StartApp app, Settings settings) => Make(app.Name, app.Source, settings);

    /// <param name="original">Something with the app's own icon: a shortcut, a program or an entry in Windows' list of apps.</param>
    public static IconPixels? Make(string app, string original, Settings settings)
    {
        var choice = settings.Icons.For(app);
        if (choice is { Picture: "" }) return Shell.LoadIcon(original);
        var source = choice is not null && File.Exists(choice.Picture) ? Shell.LoadIcon(choice.Picture, PhotoRotation.IsPhoto(choice.Picture)) : null;
        source ??= Shell.LoadIcon(original);
        return source is null ? null : IconStyle.Make(source, settings.Widgets.Look, settings.Widgets.CustomColor);
    }

    /// <summary>The same as long as the icon would come out the same.</summary>
    public static string Stamp(string app, Settings settings)
    {
        var (widgets, choice) = (settings.Widgets, settings.Icons.For(app));
        var picture = choice is null ? "auto" : choice.Picture.Length == 0 ? "original" : choice.Picture + (File.Exists(choice.Picture) ? File.GetLastWriteTimeUtc(choice.Picture).Ticks : 0);
        return Hash($"{IconStyle.Version}|{widgets.Look}|{(widgets.Look == WidgetLook.Custom ? widgets.CustomColor : "")}|{picture}")[..8];
    }

    private static void ApplyOwn(Settings settings, StartPlace place)
    {
        Directory.CreateDirectory(place.Icons);
        Directory.CreateDirectory(place.Originals);
        foreach (var app in Apps(place))
        {
            try
            {
                if (settings.Icons.For(app.Name) is { Picture: "" })
                {
                    if (app.Changed) Restore(app);
                    continue;
                }
                // A new name for every new icon, because Windows remembers icons by their name.
                var icon = Path.Combine(place.Icons, $"{app.Id}-{Stamp(app.Name, settings)}.ico");
                if (app.IconPath.Equals(icon, StringComparison.OrdinalIgnoreCase) && File.Exists(icon) && app.HasOriginal) continue;
                if (Make(app, settings) is not { } made) continue;
                if (app.Changed && !app.HasOriginal) Shell.SetShortcutIcon(app.Path, "");
                if (!app.Changed || !app.HasOriginal) File.Copy(app.Path, app.Original, overwrite: true);
                Write(icon, IconFile.Write(made));
                Shell.SetShortcutIcon(app.Path, icon);
                Shell.NotifyChanged(app.Path);
                foreach (var old in Directory.EnumerateFiles(place.Icons, app.Id + "-*.ico"))
                    if (!old.Equals(icon, StringComparison.OrdinalIgnoreCase)) File.Delete(old);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"The icon of {app.Name} was not changed: {e.Message}"); }
        }
    }

    /// <summary>Shared shortcuts always point to the same files, so a new look needs no permission.</summary>
    private static void ApplyShared(Settings settings, StartPlace place, string list)
    {
        if (!Directory.Exists(place.Icons)) return;
        var made = File.Exists(list) ? File.ReadAllLines(list).ToHashSet() : [];
        var now = new List<string>();
        var changed = false;
        foreach (var app in Apps(place).Where(a => a.Changed))
        {
            try
            {
                var icon = Path.Combine(place.Icons, app.Id + ".ico");
                var line = $"{app.Id} {Stamp(app.Name, settings)}";
                if (!made.Contains(line) || !File.Exists(icon))
                {
                    if (Make(app, settings) is not { } pixels) continue;
                    Write(icon, IconFile.Write(pixels));
                    changed = true;
                }
                now.Add(line);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"The icon of {app.Name} was not changed: {e.Message}"); }
        }
        if (!changed) return;
        Directory.CreateDirectory(Path.GetDirectoryName(list)!);
        File.WriteAllLines(list, now);
        Shell.NotifyAllIcons();
    }

    /// <summary>
    /// Runs with administrator rights. It takes nothing from places other programs can write to:
    /// it only copies shared shortcuts and points them to the shared icon folder.
    /// </summary>
    public static void ChangeShared(StartPlace place)
    {
        Directory.CreateDirectory(place.Originals);
        foreach (var app in Apps(place).Where(a => !a.Changed))
        {
            try
            {
                File.Copy(app.Path, app.Original, overwrite: true);
                Shell.SetShortcutIcon(app.Path, Path.Combine(place.Icons, app.Id + ".ico"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // some belong to Windows itself
        }
    }

    /// <summary>Puts back every original shortcut of a place and removes Windowly's files.</summary>
    public static void Restore(StartPlace place)
    {
        if (!Directory.Exists(place.Icons) && !Directory.Exists(place.Originals)) return;
        var all = true;
        foreach (var app in Apps(place).Where(a => a.Changed))
        {
            try { Restore(app); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { all = false; }
        }
        if (!all) return; // keep the originals and try again next time
        foreach (var folder in (string[])[place.Icons, place.Originals])
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    private static void Restore(StartApp app)
    {
        if (app.HasOriginal) File.Copy(app.Original, app.Path, overwrite: true);
        else Shell.SetShortcutIcon(app.Path, ""); // without a good copy, the app's own icon is the best guess
        File.Delete(app.Original);
        Shell.NotifyChanged(app.Path);
    }

    private static void Write(string path, byte[] bytes)
    {
        File.WriteAllBytes(path + ".tmp", bytes);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
}
