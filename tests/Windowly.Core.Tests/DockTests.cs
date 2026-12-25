using Windowly.Core;
using Windowly.Core.Icons;

namespace Windowly.Core.Tests;

public class DockTests
{
    private static readonly bool[] Ten = [false, true, false, false, false, false, false, false, false, true];

    [Fact]
    public void At_rest_the_dock_is_symmetric_and_evenly_spaced()
    {
        var dock = new DockLayout(DockSizes.At(1), Ten, null);
        Assert.Equal(-dock.Left, dock.Right, 6);
        Assert.Equal(10 * 52 + 9 * 8 + 2 * 17 + 20, dock.Right - dock.Left, 6);
        Assert.Equal(60, dock.Centers[3] - dock.Centers[2], 6);
        // A line sits exactly between its neighbors.
        Assert.Equal((dock.Centers[0] + dock.Centers[1]) / 2, dock.Lines[0] + .5, 6);
        Assert.Equal((dock.Centers[8] + dock.Centers[9]) / 2, dock.Lines[1] + .5, 6);
    }

    [Fact]
    public void What_is_under_the_mouse_stays_under_it()
    {
        var rest = new DockLayout(DockSizes.At(1), Ten, null);
        for (var x = rest.Left + 11; x < rest.Right - 11; x++)
        {
            var dock = new DockLayout(DockSizes.At(1), Ten, x);
            var i = dock.At(x);
            if (i < 0) continue; // on a line
            Assert.InRange(x, dock.Centers[i] - dock.Sizes[i] / 2 - 5, dock.Centers[i] + dock.Sizes[i] / 2 + 5);
            Assert.True(dock.Left < x && x < dock.Right);
            for (var j = 1; j < dock.Count; j++) // nothing overlaps
                Assert.True(dock.Centers[j] - dock.Sizes[j] / 2 - (dock.Centers[j - 1] + dock.Sizes[j - 1] / 2) >= 7.99);
        }
        Assert.Equal(52 * 1.42, new DockLayout(DockSizes.At(1), Ten, rest.Centers[4]).Sizes[4], 6);
    }

    [Fact]
    public void Movement_is_smooth()
    {
        for (double x = -330; x < 330; x++)
        {
            DockLayout a = new(DockSizes.At(1), Ten, x), b = new(DockSizes.At(1), Ten, x + 1);
            for (var i = 0; i < a.Count; i++) Assert.True(Math.Abs(a.Centers[i] - b.Centers[i]) < 2);
        }
    }

    [Theory]
    [InlineData(1), InlineData(1.1), InlineData(1.25), InlineData(1.5), InlineData(1.75), InlineData(2.25)]
    public void Everything_sits_on_whole_pixels_at_any_scale(double scale)
    {
        var s = DockSizes.At(scale);
        var dock = new DockLayout(s, Ten, null);
        for (var i = 0; i < dock.Count; i++) Assert.Equal(0, (dock.Centers[i] - s.Icon / 2.0 - dock.Left) % 1, 6);
        foreach (var line in dock.Lines) Assert.Equal(0, (line - dock.Left) % 1, 6);
        Assert.Equal(dock.Lines[0] - (dock.Centers[0] + s.Icon / 2.0), dock.Centers[1] - s.Icon / 2.0 - dock.Lines[0] - s.Line, 6);
    }

    [Fact]
    public void An_empty_or_huge_dock_is_fine()
    {
        Assert.Equal(20, new DockLayout(DockSizes.At(1), [], null).Right - new DockLayout(DockSizes.At(1), [], null).Left, 6);
        Assert.Equal(-1, new DockLayout(DockSizes.At(1), [], 3).At(3));
        Assert.Equal(1.25, DockLayout.Fit(Ten, 1920, 1.25));
        var many = new bool[60];
        Assert.InRange(DockLayout.Fit(many, 1536, 1) * (60 * 60 + 12), 1000, 1536);
    }

    [Fact]
    public void Windows_find_their_app()
    {
        var code = new DockApp { Id = "Microsoft.VisualStudioCode", Path = @"C:\Apps\Code\Code.exe" };
        Assert.Equal(3, code.Match("microsoft.visualstudiocode", @"D:\x.exe"));
        Assert.Equal(2, code.Match("", @"c:\apps\code\code.exe"));
        Assert.Equal(0, code.Match("Other", @"C:\Apps\Other\Other.exe"));
        var chat = new DockApp { Path = @"C:\Users\me\Chat\app-1.0\Chat.exe" };
        Assert.Equal(1, chat.Match("", @"C:\Users\me\Chat\app-1.1\Chat.exe"));
        Assert.Equal(0, chat.Match("", @"C:\Other\app-1.1\Chat.exe"));
        Assert.Equal(0, new DockApp { Id = "Store!App" }.Match("", @"C:\a.exe"));
    }

    [Fact]
    public void Apps_are_kept_moved_and_removed()
    {
        DockApp a = new() { Id = "a" }, b = new() { Id = "b" }, c = new() { Path = @"C:\c.exe" };
        var dock = new DockSettings().Keep(a).Keep(b).Keep(c).Keep(a with { Id = "A" });
        Assert.Equal(3, dock.Apps.Count);
        Assert.Equal([b, c, a], dock.Move(a, 2).Apps);
        Assert.Equal([c, a, b], dock.Move(c, -4).Apps);
        Assert.Equal([a, b], dock.Remove(c with { Path = @"c:\C.exe" }).Apps);
        Assert.Empty(new DockSettings { Apps = [null!, new()] }.Normalized().Apps);
    }

    [Fact]
    public void Dock_settings_survive_saving()
    {
        var json = new Settings { Dock = new DockSettings { Enabled = true }.Keep(new() { Id = "x", Name = "X" }) }.ToJson();
        Assert.Contains("\"dock\"", json);
        Assert.DoesNotContain("source", json.Split("\"dock\"")[1]);
    }

    [Fact]
    public void Windows_apps_are_listed_with_their_programs() => Shell.Run(() =>
    {
        var apps = Shell.StartApps();
        Assert.Contains(apps, a => a.Id == Shell.Explorer && a.Path.EndsWith("explorer.exe"));
        Assert.Contains(apps, a => a.Path.EndsWith("charmap.exe", StringComparison.OrdinalIgnoreCase));
        Assert.All(apps, a => Assert.True(a.Name.Length > 0 && a.Id.Length > 0));
        var explorer = DockIcons.Identify(new() { Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe") }, apps);
        Assert.Equal(Shell.Explorer, explorer.Id);
        var map = DockIcons.Identify(new() { Id = "Made.Up", Path = Path.Combine(Environment.SystemDirectory, "charmap.exe") }, []);
        Assert.True(map.Id == "" && map.Name.Length > 0);
    });

    [Fact]
    public void A_changed_shortcut_leads_to_the_original_icon()
    {
        var place = new StartPlace("s", "o", "i");
        StartApp[] changed = [new("Figma", @"s\Figma.lnk", "1", place, true, "", @"C:\old\Figma.exe"), new("Figma", @"s\b\Figma.lnk", "2", place, true, "", @"C:\new\Figma.exe")];
        Assert.Equal(@"C:\new\Figma.exe", StartIcons.SourceOf(new() { Id = "figma", Name = "Figma", Path = @"C:\new\Figma.exe" }, changed));
        Assert.Equal(DockApp.AppsFolder + "x", StartIcons.SourceOf(new() { Id = "x", Name = "Other" }, changed));
    }

    [Theory]
    [InlineData(10), InlineData(13), InlineData(25)]
    public void A_full_dock_leaves_room_for_the_status_bar(int apps)
    {
        var icons = new bool[apps];
        const double side = 356;
        var scale = DockLayout.Fit(icons, 1920, 1.25, side);
        var dock = new DockLayout(DockSizes.At(scale), icons, null);
        Assert.True(dock.Right + side * scale <= 962, $"{dock.Right + side * scale}");
    }

    [Fact]
    public void The_start_button_is_centered()
    {
        var icon = IconStyle.StartButton(WidgetLook.Color, "");
        for (var x = 0; x < 128; x++)
            Assert.Equal(icon[x, 90][0], icon[255 - x, 90][0], 1f);
        Assert.True(icon[96, 96][0] > 250 && icon[128, 128][0] < 60);
    }
}
