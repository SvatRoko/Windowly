using System.Buffers.Binary;
using Windowly.Core;
using Windowly.Core.Icons;

namespace Windowly.Core.Tests;

public sealed class IconTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("windowly-icons").FullName;
    private StartPlace Own => new(Path.Combine(_home, "start"), Path.Combine(_home, "icons", "originals"), Path.Combine(_home, "icons", "start"));
    private StartPlace Shared => new(Path.Combine(_home, "all"), Path.Combine(_home, "pf", "originals"), Path.Combine(_home, "pf", "icons"));

    public void Dispose() => Directory.Delete(_home, true);

    /// <summary>A disc of one color with a square symbol on it.</summary>
    private static IconPixels Disc((int R, int G, int B) plate, (int R, int G, int B) symbol)
    {
        var p = new IconPixels(256, 256);
        for (var y = 0; y < 256; y++)
            for (var x = 0; x < 256; x++)
            {
                if ((x - 127.5) * (x - 127.5) + (y - 127.5) * (y - 127.5) > 127 * 127) continue;
                var c = x is > 80 and < 176 && y is > 80 and < 176 ? symbol : plate;
                var o = p[x, y];
                (o[0], o[1], o[2], o[3]) = (c.R, c.G, c.B, 1);
            }
        return p;
    }

    [Fact]
    public void A_symbol_on_a_disc_gives_the_tile_its_color()
    {
        var icon = IconStyle.Make(Disc((30, 215, 96), (20, 20, 20)), WidgetLook.Color, "");
        Assert.True(icon[128, 20][1] > 180 && icon[128, 20][0] < 80); // green where the disc didn't reach
        Assert.True(icon[40, 40][3] > .9f && icon[40, 40][1] > 180);
        Assert.True(icon[128, 128][1] < 60);
        Assert.Equal(0, icon[1, 1][3]); // round corners
    }

    [Fact]
    public void Dark_and_light_give_the_symbol_the_app_s_color()
    {
        foreach (var look in (WidgetLook[])[WidgetLook.Dark, WidgetLook.Light])
        {
            var icon = IconStyle.Make(Disc((30, 215, 96), (255, 255, 255)), look, "");
            var middle = icon[128, 128];
            Assert.True(middle[1] > middle[0] + 60 && middle[1] > middle[2] + 40, look.ToString());
        }
    }

    [Theory]
    [InlineData("#2F6455", 255), InlineData("#DCC8A4", 23)]
    public void Custom_uses_one_readable_tone(string color, float ink) =>
        Assert.Equal(ink, IconStyle.Make(Disc((30, 215, 96), (20, 20, 20)), WidgetLook.Custom, color)[128, 128][0], 1f);

    [Fact]
    public void Every_look_handles_odd_icons()
    {
        var odd = new[] { new IconPixels(256, 256), new IconPixels(1, 1), Disc((9, 9, 9), (9, 9, 9)), Disc((30, 215, 96), (255, 255, 255)).Resized(16, 16), Disc((1, 2, 200), (255, 0, 0)).Crop(100, 0, 20, 256) };
        foreach (var look in Enum.GetValues<WidgetLook>())
            foreach (var icon in odd)
                Assert.All(IconStyle.Make(icon, look, "nonsense").Data, v => Assert.True(float.IsFinite(v)));
    }

    [Fact]
    public void Icon_files_hold_every_size()
    {
        var file = IconFile.Write(IconStyle.Make(Disc((30, 215, 96), (20, 20, 20)), WidgetLook.Color, ""));
        Assert.Equal(IconFile.Sizes.Length, BinaryPrimitives.ReadInt16LittleEndian(file.AsSpan(4)));
        for (var i = 0; i < IconFile.Sizes.Length; i++)
        {
            var at = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(6 + i * 16 + 12));
            Assert.Equal(0x89504E47, BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at)));
            Assert.Equal(IconFile.Sizes[i], BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at + 16)));
        }
    }

    [Fact]
    public void Choices_replace_each_other()
    {
        var s = new IconSettings().Choose("Word", "a.png").Choose("word", "");
        Assert.Equal("", s.For("WORD")!.Picture);
        Assert.Null(s.Choose("Word", null).For("Word"));
        Assert.Empty(new IconSettings { Choices = [null!, new() { App = " " }] }.Normalized().Choices);
    }

    private static void Link(string path, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        var link = shell.CreateShortcut(path);
        link.TargetPath = target;
        link.Arguments = "--some \"argument\"";
        link.Description = "Keep me";
        link.Save();
    }

    private static readonly string Notepad = Path.Combine(Environment.SystemDirectory, "charmap.exe");
    private static Settings With(WidgetLook look, IconSettings? icons = null) => new() { Widgets = new() { Look = look }, Icons = icons ?? new() { InStart = true } };

    [Fact]
    public void Start_shortcuts_change_with_the_look_and_come_back_exactly() => Shell.Run(() =>
    {
        string app = Path.Combine(Own.Shortcuts, "Tools", "Map.lnk"), gone = Path.Combine(Own.Shortcuts, "Gone.lnk"), text = Path.Combine(Own.Shortcuts, "Manual.lnk");
        Link(app, Notepad);
        Link(gone, Path.Combine(_home, "missing.exe"));
        File.WriteAllText(Path.Combine(_home, "manual.txt"), "x");
        Link(text, Path.Combine(_home, "manual.txt"));
        File.WriteAllText(Path.Combine(Own.Shortcuts, "Damaged.lnk"), "not a shortcut");
        byte[] before = File.ReadAllBytes(app), goneBefore = File.ReadAllBytes(gone), textBefore = File.ReadAllBytes(text);

        StartIcons.Apply(With(WidgetLook.Dark), Own, Shared);
        var dark = StartIcons.Apps(Own).Single();
        Assert.True(dark.Changed && File.Exists(dark.IconPath));
        Assert.Equal(before, File.ReadAllBytes(dark.Original));
        Assert.Equal(Notepad, Shell.ReadShortcut(app).Target, true);

        var written = File.GetLastWriteTimeUtc(app);
        StartIcons.Apply(With(WidgetLook.Dark), Own, Shared);
        Assert.Equal(written, File.GetLastWriteTimeUtc(app)); // nothing to do, nothing touched

        StartIcons.Apply(With(WidgetLook.Light), Own, Shared);
        Assert.NotEqual(dark.IconPath, StartIcons.Apps(Own).Single().IconPath);
        Assert.Single(Directory.GetFiles(Own.Icons));
        Assert.Equal(before, File.ReadAllBytes(dark.Original));

        // The app updates and edits its shortcut, whose old copy must not come back.
        var cleaner = Path.Combine(Environment.SystemDirectory, "cleanmgr.exe");
        Link(app, cleaner);
        StartIcons.Apply(With(WidgetLook.Light), Own, Shared);
        var edited = StartIcons.Apps(Own).Single();
        Assert.True(edited is { Changed: true, HasOriginal: true });
        Assert.Equal(cleaner, Shell.ReadShortcut(edited.Original).Target, true);
        Assert.DoesNotContain(_home, Shell.ReadShortcut(edited.Original).IconPath);

        // Another update brings a new shortcut, which is the original from then on.
        File.Delete(app);
        Link(app, Notepad);
        var updated = File.ReadAllBytes(app);
        StartIcons.Apply(With(WidgetLook.Light), Own, Shared);
        Assert.True(StartIcons.Apps(Own).Single().Changed);

        StartIcons.Apply(With(WidgetLook.Light, new()), Own, Shared);
        Assert.Equal(updated, File.ReadAllBytes(app));
        Assert.Equal(goneBefore, File.ReadAllBytes(gone));
        Assert.Equal(textBefore, File.ReadAllBytes(text));
        Assert.False(Directory.Exists(Own.Originals) || Directory.Exists(Own.Icons));
    });

    [Fact]
    public void A_changed_shortcut_comes_back_even_when_its_app_is_gone() => Shell.Run(() =>
    {
        string app = Path.Combine(Own.Shortcuts, "Map.lnk"), program = Path.Combine(_home, "app.exe");
        File.Copy(Notepad, program);
        Link(app, program);
        var before = File.ReadAllBytes(app);
        StartIcons.Apply(With(WidgetLook.Color), Own, Shared);
        File.Delete(program);
        StartIcons.Apply(With(WidgetLook.Color, new()), Own, Shared);
        Assert.Equal(before, File.ReadAllBytes(app));
    });

    [Fact]
    public void One_app_can_keep_its_original() => Shell.Run(() =>
    {
        var app = Path.Combine(Own.Shortcuts, "Map.lnk");
        Link(app, Notepad);
        var before = File.ReadAllBytes(app);
        StartIcons.Apply(With(WidgetLook.Color), Own, Shared);
        StartIcons.Apply(With(WidgetLook.Color, new IconSettings { InStart = true }.Choose("Map", "")), Own, Shared);
        Assert.Equal(before, File.ReadAllBytes(app));
    });

    [Fact]
    public void Shared_shortcuts_are_changed_once_and_then_only_their_icon_files() => Shell.Run(() =>
    {
        var app = Path.Combine(Shared.Shortcuts, "Map.lnk");
        Link(app, Notepad);
        var before = File.ReadAllBytes(app);
        StartIcons.Apply(With(WidgetLook.Color), Own, Shared);
        Assert.Equal(before, File.ReadAllBytes(app)); // not without permission

        Directory.CreateDirectory(Shared.Icons);
        StartIcons.ChangeShared(Shared);
        StartIcons.Apply(With(WidgetLook.Color), Own, Shared);
        var changed = File.ReadAllBytes(app);
        var icon = File.ReadAllBytes(StartIcons.Apps(Shared).Single().IconPath);
        StartIcons.Apply(With(WidgetLook.Dark), Own, Shared);
        Assert.Equal(changed, File.ReadAllBytes(app));
        Assert.NotEqual(icon, File.ReadAllBytes(StartIcons.Apps(Shared).Single().IconPath));

        StartIcons.Restore(Shared);
        Assert.Equal(before, File.ReadAllBytes(app));
    });
}
