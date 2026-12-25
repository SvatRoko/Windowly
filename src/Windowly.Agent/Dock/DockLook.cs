using Windowly.Agent.Widgets;
using Windowly.Core;

namespace Windowly.Agent.Dock;

/// <summary>The dock's colors in each of the widgets' looks, and its few drawn parts.</summary>
internal sealed record DockLook(Paint Fill, Paint Edge, Paint Mark, Paint Line)
{
    private static readonly Rgb White = new(255, 255, 255), Ink = new(28, 28, 30); // first, because the next line uses them
    /// <summary>Whether it is dark on light.</summary>
    public bool IsBright => Mark.Color == Ink;

    public static readonly Paint Attention = new(Rgb.Parse("#FF8A73")), PopFill = new(new(38, 38, 42), .96), PopEdge = new(White, .1), PopInk = new(White);

    /// <param name="glass">Whether the blurred wallpaper shows through. Without it the dock is nearly solid.</param>
    public static DockLook For(WidgetLook look, string customColor, bool glass)
    {
        var bright = new DockLook(default!, new(White, .15), new(White, .92), new(White, .2));
        switch (look)
        {
            case WidgetLook.Light:
                return new(new(glass ? White : new(226, 226, 231), glass ? .44 : .96), new(White, .6), new(Ink, .82), new(Ink, .2));
            case WidgetLook.Custom:
                var color = Rgb.TryParse(customColor, out var c) ? c : Rgb.Parse(WidgetSettings.DefaultCustomColor);
                var light = .2126 * color.R + .7152 * color.G + .0722 * color.B > 140;
                var fill = new Paint(color, glass ? .5 : .96);
                return light ? new(fill, new(White, .4), new(Ink, .82), new(Ink, .22)) : bright with { Fill = fill };
            case WidgetLook.Dark:
                return bright with { Fill = glass ? new(new(58, 58, 64), .44) : new(new(44, 44, 49), .96) };
            default:
                return bright with { Fill = glass ? new(new(34, 38, 42), .4) : new(new(38, 40, 45), .96) };
        }
    }

    /// <summary>
    /// A rounded panel with its edge and a soft shadow around it, as small as possible: its middle
    /// can be stretched to any size.
    /// </summary>
    public static Picture Panel(Paint fill, Paint edge, float radius, int around, float drop, float shadow)
    {
        var size = 2 * Corner(radius, around) + 1;
        var pixels = new byte[size * size * 4];
        float half = size / 2f - around, soft = around * .45f;
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var inside = Outside(x, y, 0);
                var body = Math.Clamp(.5f - inside, 0, 1);
                var rim = body - Math.Clamp(-.5f - inside, 0, 1);
                var dark = shadow / (1 + MathF.Exp(Outside(x, y, drop) / soft * 1.7f)) * (1 - body);
                var rimPart = (float)edge.Opacity * rim;
                var fillPart = (float)fill.Opacity * body * (1 - rimPart);
                var at = (y * size + x) * 4;
                pixels[at] = Mix(fill.Color.B, edge.Color.B);
                pixels[at + 1] = Mix(fill.Color.G, edge.Color.G);
                pixels[at + 2] = Mix(fill.Color.R, edge.Color.R);
                pixels[at + 3] = (byte)MathF.Round(255 * (fillPart + rimPart + dark));
                byte Mix(byte f, byte e) => (byte)MathF.Round(f * fillPart + e * rimPart);
            }
        return new(size, size, pixels);

        float Outside(int x, int y, float down)
        {
            float dx = Math.Abs(x + .5f - size / 2f) - half + radius, dy = Math.Abs(y + .5f - size / 2f - down) - half + radius;
            return MathF.Sqrt(Math.Max(dx, 0) * Math.Max(dx, 0) + Math.Max(dy, 0) * Math.Max(dy, 0)) + Math.Min(Math.Max(dx, dy), 0) - radius;
        }
    }

    public static int Corner(float radius, int around) => (int)MathF.Ceiling(radius) + around + 2;

    /// <summary>
    /// Where the marks under an icon go, from left to right, in whole pixels and centered: a dot for
    /// a window, a line for the one in use, and a second dot when there are more.
    /// </summary>
    public static (int X, int Width)[] Marks(int width, float unit, int windows, bool inUse)
    {
        int dot = MarkHeight(width, unit), space = (int)MathF.Round(3 * unit), first = inUse ? (int)MathF.Round(14 * unit) : dot;
        var total = windows > 1 ? first + space + dot : first;
        if ((total ^ width) % 2 != 0) // the same number of pixels on both sides, and dots stay round
        {
            total++;
            if (windows > 1) space++;
            else first++;
        }
        var x = (width - total) / 2;
        return windows switch { 0 => [], 1 => [(x, first)], _ => [(x, first), (x + first + space, dot)] };
    }

    /// <summary>A dot's size, even or odd like the icon's, so that it can be exactly under its middle.</summary>
    public static int MarkHeight(int width, float unit)
    {
        var dot = (int)MathF.Round(4 * unit);
        return (dot ^ width) % 2 == 0 ? dot : dot + 1;
    }
}
