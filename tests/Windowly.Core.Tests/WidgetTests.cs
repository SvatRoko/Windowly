using Windowly.Core;

namespace Windowly.Core.Tests;

public class WidgetGridTests
{
    private static readonly WidgetGrid Laptop = new(1536, 864); // 1920x1080 at 125%

    private static WidgetItem Item(string id, WidgetKind kind, int column, int row) => new() { Id = id, Kind = kind, Column = column, Row = row };

    [Fact]
    public void Grid_is_centered_and_fits()
    {
        Assert.Equal((8, 4), (Laptop.Columns, Laptop.Rows));
        Assert.Equal(Laptop.ScreenWidth - Laptop.Left, Laptop.Left + WidgetGrid.Length(8));
        Assert.Equal(Laptop.ScreenHeight - Laptop.Top, Laptop.Top + WidgetGrid.Length(4));
        Assert.True(Laptop.Left >= WidgetGrid.MinMargin && Laptop.Top >= WidgetGrid.MinMargin);
    }

    [Fact]
    public void Sizes_line_up_across_the_gap() => Assert.Equal(2 * WidgetGrid.Cell + WidgetGrid.Gap, WidgetGrid.Length(2));

    [Theory]
    [InlineData(-500, -500, 0, 0)]
    [InlineData(5000, 5000, 6, 2)]
    [InlineData(58 + 180 + 80, 82 + 85, 1, 0)]
    [InlineData(58 + 180 + 100, 82 + 95, 2, 1)]
    public void Dropped_widget_goes_to_the_nearest_cell_and_stays_on_screen(double x, double y, int column, int row) =>
        Assert.Equal((column, row), Laptop.Nearest(x, y, (2, 2)));

    [Fact]
    public void Widgets_never_overlap()
    {
        var big = Item("a", WidgetKind.LargeClock, 0, 0);
        Assert.Equal((2, 0), Laptop.FindSpot(Item("b", WidgetKind.AnalogClock, 1, 0), [big]));
        Assert.Equal((1, 0), Laptop.FindSpot(big with { Column = 1 }, [big])); // it doesn't block itself
    }

    [Fact]
    public void Full_desktop_adds_nothing()
    {
        var w = new WidgetSettings();
        for (var i = 0; i < 8; i++) w = w.Add(WidgetKind.LargeClock, Laptop);
        Assert.Equal(8, w.Items.Count);
        Assert.Equal(8, w.Add(WidgetKind.AnalogClock, Laptop).Items.Count);
        Assert.Equal(8, Laptop.Arrange(w.Items).Count);
        Assert.Equal(8, w.Items.Select(i => (i.Column, i.Row)).Distinct().Count());
    }

    [Fact]
    public void Smaller_screen_moves_widgets_back_into_view()
    {
        var small = new WidgetGrid(800, 600);
        var item = Assert.Single(small.Arrange([Item("a", WidgetKind.FullClock, 7, 3)]));
        Assert.True(item.Column + 2 <= small.Columns && item.Row < small.Rows);
    }
}

public class WidgetSettingsTests
{
    [Fact]
    public void Widgets_survive_saving_with_readable_names()
    {
        var s = new Settings { Widgets = new() { Look = WidgetLook.Light, Items = [new() { Id = "x", Kind = WidgetKind.FullClock, Column = 3, Row = 1 }] } };
        var path = Path.Combine(Directory.CreateTempSubdirectory("windowly-tests-").FullName, "settings.json");
        new SettingsStore(path).Save(s);
        var text = File.ReadAllText(path);
        Assert.Contains("\"FullClock\"", text);
        Assert.DoesNotContain("span", text);
        Assert.True(new SettingsStore(path).TryLoad(out var loaded));
        Assert.Equal(s.ToJson(), loaded.ToJson());
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }

    [Fact]
    public void Hand_edited_widgets_are_cleaned()
    {
        var w = new WidgetSettings { CustomColor = "pink", Items = [new() { Id = "a", Column = -4 }, new() { Id = "a" }, new() { Kind = (WidgetKind)99 }] }.Normalized();
        Assert.Equal(WidgetSettings.DefaultCustomColor, w.CustomColor);
        Assert.Equal(2, w.Items.Count);
        Assert.Equal(0, w.Items[0].Column);
        Assert.NotEqual(w.Items[0].Id, w.Items[1].Id);
    }

    [Fact]
    public void Any_custom_color_stays_readable()
    {
        for (var r = 0; r < 256; r += 15)
            for (var g = 0; g < 256; g += 15)
                for (var b = 0; b < 256; b += 15)
                {
                    var ground = new Rgb((byte)r, (byte)g, (byte)b);
                    var p = WidgetPalette.For(WidgetLook.Custom, ground.ToString());
                    Assert.True(WidgetPalette.Contrast(WidgetPalette.Blend(p.Sub, ground), ground) >= 4.5, ground.ToString());
                }
    }

    [Theory]
    [InlineData(WidgetLook.Color, "#000000")]
    [InlineData(WidgetLook.Dark, "#000000")]
    [InlineData(WidgetLook.Light, "#000000")]
    [InlineData(WidgetLook.Custom, "#2F6455")]
    [InlineData(WidgetLook.Custom, "#DCC8A4")]
    [InlineData(WidgetLook.Custom, "#808080")]
    [InlineData(WidgetLook.Custom, "#FFFFFF")]
    [InlineData(WidgetLook.Custom, "#000000")]
    public void Text_is_readable_in_every_look(WidgetLook look, string color)
    {
        var p = WidgetPalette.For(look, color);
        foreach (var wall in new[] { Rgb.Parse("#000000"), Rgb.Parse("#FFFFFF") })
            foreach (var ground in new[] { WidgetPalette.Blend(p.Top, wall), WidgetPalette.Blend(p.Bottom, wall) })
                foreach (var ink in new[] { p.Ink, p.Sub, p.Accent })
                {
                    var contrast = WidgetPalette.Contrast(WidgetPalette.Blend(ink, ground), ground);
                    Assert.True(contrast >= 4.5, $"{look} {color} on {wall}: {contrast:F2}");
                }
    }
}
