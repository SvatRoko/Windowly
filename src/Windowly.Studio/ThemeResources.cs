using System.Windows;
using System.Windows.Media;
using Windowly.Core;

namespace Windowly.Studio;

/// <summary>Turns the shared theme into WPF resources. Controls use these by name and update live.</summary>
internal static class ThemeResources
{
    public static SolidColorBrush Brush(Rgb c)
    {
        var brush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
        brush.Freeze();
        return brush;
    }

    public static void Apply(ResourceDictionary r, Theme theme)
    {
        r["BackgroundBrush"] = Brush(Theme.Background);
        r["SurfaceBrush"] = Brush(Theme.Surface);
        r["RaisedBrush"] = Brush(Theme.Raised);
        r["HairlineBrush"] = Brush(Theme.Hairline);
        r["TextBrush"] = Brush(Theme.Text);
        r["SecondaryTextBrush"] = Brush(Theme.SecondaryText);
        r["AccentBrush"] = Brush(theme.Accent);
        r["OnAccentBrush"] = Brush(theme.OnAccent);
        r["CardRadius"] = new CornerRadius(theme.CornerRadius);
        r["ControlRadius"] = new CornerRadius(Math.Min(8, theme.CornerRadius));
        r["ThemeFont"] = new FontFamily(theme.FontFamily);
    }
}
