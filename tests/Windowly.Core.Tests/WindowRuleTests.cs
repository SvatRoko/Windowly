using Windowly.Core;

namespace Windowly.Core.Tests;

public class LayoutTests
{
    private static readonly PixelRect Screen = new(0, 0, 1920, 1080);

    [Fact]
    public void Island_is_centered_with_the_default_size()
    {
        var r = Layout.Target(WindowPreset.Island, Screen);
        Assert.Equal(new PixelRect(192, 81, 1728, 999), r);
        Assert.Equal(r.Left - Screen.Left, Screen.Right - r.Right);
        Assert.Equal(r.Top - Screen.Top, Screen.Bottom - r.Bottom);
    }

    [Fact]
    public void Maximized_always_means_the_whole_screen() =>
        Assert.Equal(Screen, Layout.Target(new WindowPreset { Name = "Max", Maximized = true, Width = 50 }.Normalized(), Screen));

    [Fact]
    public void Works_on_a_screen_left_of_the_main_one_with_a_taskbar()
    {
        var work = new PixelRect(-2560, -200, 0, 1192);
        var r = Layout.Target(WindowPreset.Island, work);
        Assert.Equal(-2304, r.Left);
        Assert.Equal(-256, r.Right);
        Assert.InRange(r.Top - work.Top - (work.Bottom - r.Bottom), -1, 1);
    }

    [Fact]
    public void Window_that_refuses_to_shrink_stays_centered()
    {
        var target = new PixelRect(800, 400, 1120, 680);
        Assert.Equal(new PixelRect(710, 390, 1210, 690), Layout.Fit(target, 500, 300, Screen));
    }

    [Fact]
    public void Window_bigger_than_the_screen_keeps_its_title_bar_reachable() =>
        Assert.Equal(new PixelRect(0, 0, 2200, 1300), Layout.Fit(new(192, 81, 1728, 999), 2200, 1300, Screen));

    [Fact]
    public void Capturing_a_placed_window_gives_the_same_place_back()
    {
        var original = new WindowPreset { Name = "Left", X = 2, Y = 3, Width = 46.5, Height = 94 };
        var captured = Layout.Capture(original, Layout.Target(original, Screen), Screen);
        Assert.True(Layout.Target(captured, Screen).IsNear(Layout.Target(original, Screen), 1));
    }
}

public class DragTests
{
    private static readonly WindowPreset Island = WindowPreset.Island;

    [Fact]
    public void Centered_preset_resizes_from_both_sides_and_cannot_be_pushed_off_center()
    {
        var p = Layout.Drag(Island, Edges.Right, -5, 0, keepCentered: true);
        Assert.Equal((15.0, 70.0), (p.X, p.Width));
        p = Layout.Drag(Island, Edges.Left | Edges.Top, -50, -50, keepCentered: true);
        Assert.Equal((0.0, 0.0, 100.0, 100.0), (p.X, p.Y, p.Width, p.Height));
        Assert.True(Layout.IsCentered(Layout.Drag(Island, Edges.None, 7, 7, keepCentered: true)));
    }

    [Fact]
    public void Free_preset_moves_stops_at_the_screen_edge_and_settles_in_the_middle()
    {
        var p = Layout.Drag(Island, Edges.None, -40, 0, keepCentered: false);
        Assert.Equal((0.0, 80.0), (p.X, p.Width));
        Assert.True(Layout.IsCentered(Layout.Drag(p with { Y = 7 }, Edges.None, 9, 0, keepCentered: false)));
    }

    [Fact]
    public void Free_preset_keeps_the_opposite_edge_and_a_minimum_size()
    {
        var p = Layout.Drag(Island, Edges.Left, 200, 0, keepCentered: false);
        Assert.Equal((80.0, 10.0), (p.X, p.Width));
        p = Layout.Drag(Island, Edges.Bottom, 0, 50, keepCentered: false);
        Assert.Equal((7.5, 92.5), (p.Y, p.Height));
    }
}

public class ShortcutTests
{
    [Theory]
    [InlineData("ctrl + alt+SHIFT+home", "Ctrl+Alt+Shift+Home")]
    [InlineData("Win+Alt+f12", "Win+Alt+F12")]
    [InlineData("Ctrl+5", "Ctrl+5")]
    public void Reads_shortcuts(string text, string expected)
    {
        Assert.True(Shortcut.TryParse(text, out var s));
        Assert.Equal(expected, s.ToString());
        Assert.True(Shortcut.TryParse(s.ToString(), out var again));
        Assert.Equal(s, again);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Home")]
    [InlineData("Shift+A")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+F25")]
    [InlineData("Ctrl+Banana")]
    public void Refuses_shortcuts_that_cannot_work(string? text) => Assert.False(Shortcut.TryParse(text, out _));

    [Fact]
    public void Default_shortcuts_are_valid_and_different()
    {
        var w = new WindowSettings();
        var all = w.Presets.Select(p => p.Shortcut).Append(w.SnapBackShortcut).ToArray();
        Assert.All(all, s => Assert.True(Shortcut.TryParse(s, out _)));
        Assert.Equal(all.Length, all.Distinct().Count());
    }
}

public class RuleTests
{
    private static readonly AppRule Chrome = new() { App = "chrome.exe", Name = "Chrome" };
    private static readonly AppRule Code = new() { App = "code.exe", Name = "Code" };

    [Fact]
    public void One_preset_goes_to_several_apps_at_once()
    {
        var w = new WindowSettings().ChangeRules([Chrome, Code], r => r with { Preset = "Island" });
        Assert.Equal("Island", w.PresetFor("CHROME.EXE")?.Name);
        Assert.Equal("Island", w.PresetFor("code.exe")?.Name);
        Assert.Null(w.PresetFor("notepad.exe"));
        Assert.Null(w.PresetFor(null));
    }

    [Fact]
    public void Changing_the_preset_keeps_other_choices_and_clearing_everything_removes_the_rule()
    {
        var w = new WindowSettings().ChangeRules([Chrome], r => r with { Preset = "Island", Locked = true, ShortcutsOff = true });
        w = w.ChangeRules([Chrome], r => r with { Preset = "Maximized" });
        Assert.True(w.Rules[0] is { Locked: true, ShortcutsOff: true, Preset: "Maximized" });
        w = w.ChangeRules([Chrome], r => r with { Preset = null });
        Assert.True(w.Rules[0] is { Locked: false, ShortcutsOff: true });
        w = w.ChangeRules([Chrome], r => r with { ShortcutsOff = false });
        Assert.Empty(w.Rules);
    }

    [Fact]
    public void Renaming_a_preset_keeps_its_apps_and_deleting_it_frees_them()
    {
        var w = new WindowSettings().ChangeRules([Chrome], r => r with { Preset = "Island" });
        w = w.ReplacePreset("Island", WindowPreset.Island with { Name = "Floating" });
        Assert.Equal("Floating", w.PresetFor("chrome.exe")?.Name);
        w = w.ReplacePreset("Floating", null);
        Assert.Empty(w.Rules);
        Assert.Single(w.Presets);
    }

    [Fact]
    public void Hand_edited_rules_are_cleaned_but_typos_are_not_thrown_away()
    {
        var w = new WindowSettings
        {
            Presets = [new() { Name = " Big ", X = 90, Width = 400, Height = -5 }, new() { Name = "big" }, new()],
            Rules = [new() { App = @"C:\Apps\Foo.EXE", Preset = "Bgi" }, new() { App = "foo.exe" }, new() { App = " " }],
        }.Normalized();
        var preset = Assert.Single(w.Presets);
        Assert.Equal(("Big", 0.0, 100.0, 10.0), (preset.Name, preset.X, preset.Width, preset.Height));
        var rule = Assert.Single(w.Rules);
        Assert.Equal(("foo.exe", "Bgi"), (rule.App, rule.Preset));
        Assert.Null(w.PresetFor("foo.exe"));
    }
}
