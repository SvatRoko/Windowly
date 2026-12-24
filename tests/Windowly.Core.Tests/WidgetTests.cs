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
                    Assert.NotEqual(p.Top, p.Bottom);
                    foreach (var part in new[] { p.Top.Color, p.Bottom.Color })
                        Assert.True(WidgetPalette.Contrast(WidgetPalette.Blend(p.Sub, part), part) >= 4.5, $"{ground} at {part}");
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
        Assert.True(p.Top.Color.Luminance > p.Bottom.Color.Luminance, "every look gets deeper toward the bottom");
        foreach (var wall in new[] { Rgb.Parse("#000000"), Rgb.Parse("#FFFFFF") })
            foreach (var ground in new[] { WidgetPalette.Blend(p.Top, wall), WidgetPalette.Blend(p.Bottom, wall) })
                foreach (var ink in new[] { p.Ink, p.Sub, p.Accent })
                {
                    var contrast = WidgetPalette.Contrast(WidgetPalette.Blend(ink, ground), ground);
                    Assert.True(contrast >= 4.5, $"{look} {color} on {wall}: {contrast:F2}");
                }
    }
}

public class PictureTests
{
    private static Picture Fill(int width, int height, Func<int, int, Rgb> color)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var (c, i) = (color(x, y), (y * width + x) * 4);
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (c.B, c.G, c.R, 255);
            }
        return new(width, height, pixels);
    }

    [Fact]
    public void Vivid_color_wins_over_a_larger_gray_area()
    {
        var c = Fill(100, 100, (x, _) => x < 25 ? new(30, 90, 200) : new(120, 120, 120)).MainColor();
        Assert.True(c.B > 150 && c.R < 80, c.ToString());
    }

    [Theory]
    [InlineData("#FFFFFF")]
    [InlineData("#FFF200")]
    [InlineData("#000000")]
    [InlineData("#1ED760")]
    public void Music_text_is_readable_on_any_album_color(string album)
    {
        var p = WidgetPalette.For(WidgetLook.Color, "", WidgetFamily.Music, Rgb.Parse(album));
        foreach (var ground in new[] { p.Top.Color, p.Bottom.Color })
            Assert.True(WidgetPalette.Contrast(WidgetPalette.Blend(p.Sub, ground), ground) >= 4.5);
    }
}

public class PhotoTests
{
    [Fact]
    public void Folder_order_is_stable_shuffled_and_photos_only()
    {
        var files = Enumerable.Range(0, 30).Select(i => $@"C:\p\{i:00}.jpg").Append(@"C:\p\notes.txt").ToArray();
        var order = PhotoRotation.Order(files, "a");
        Assert.Equal(30, order.Count);
        Assert.Equal(order, PhotoRotation.Order(files.Reverse(), "a"));
        Assert.NotEqual(order, PhotoRotation.Order(files, "b"));
        Assert.NotEqual(order, order.Order());
    }

    [Fact]
    public void Picture_changes_once_per_interval()
    {
        var t = new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
        Assert.Equal(PhotoRotation.Turn(t, 60), PhotoRotation.Turn(t.AddMinutes(59), 60));
        Assert.Equal(PhotoRotation.Turn(t, 60) + 1, PhotoRotation.Turn(t.AddMinutes(60), 60));
    }

    [Theory]
    [InlineData(4000, 3000, 340, 160)]
    [InlineData(3000, 4000, 160, 160)]
    [InlineData(50, 2000, 340, 340)]
    public void Crop_fills_the_widget_and_stays_inside(double w, double h, double tw, double th)
    {
        var c = PhotoRotation.Crop(w, h, tw, th);
        Assert.Equal(tw / th, c.Width / c.Height, 6);
        Assert.True(c.X >= 0 && c.Y >= 0 && c.X + c.Width <= w + 1e-6 && c.Y + c.Height <= h + 1e-6);
        Assert.True(Math.Abs(c.Width - w) < 1e-6 || Math.Abs(c.Height - h) < 1e-6);
    }

    [Fact]
    public void Every_kind_has_a_name_and_a_family()
    {
        var kinds = Enum.GetValues<WidgetKind>();
        Assert.Equal(kinds.Length, kinds.Select(WidgetItem.NameOf).Distinct().Count());
        Assert.Equal(kinds, Enum.GetValues<WidgetFamily>().SelectMany(WidgetItem.KindsOf));
    }
}
