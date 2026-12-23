namespace Windowly.Core;

/// <summary>A rectangle in physical pixels. Matches the Win32 RECT layout.</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    public bool IsNear(PixelRect other, int tolerance = 2) =>
        Math.Abs(Left - other.Left) <= tolerance && Math.Abs(Top - other.Top) <= tolerance &&
        Math.Abs(Right - other.Right) <= tolerance && Math.Abs(Bottom - other.Bottom) <= tolerance;

    public bool Covers(PixelRect other) =>
        Left <= other.Left && Top <= other.Top && Right >= other.Right && Bottom >= other.Bottom;
}

/// <summary>The edges being dragged in the preset editor. None means the whole window.</summary>
[Flags]
public enum Edges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

public static class Layout
{
    public static bool IsCentered(WindowPreset p) =>
        Math.Abs(p.X * 2 + p.Width - 100) < 0.15 && Math.Abs(p.Y * 2 + p.Height - 100) < 0.15;

    public static WindowPreset Center(WindowPreset p) => p with { X = (100 - p.Width) / 2, Y = (100 - p.Height) / 2 };

    /// <summary>
    /// Moves or resizes a preset by a mouse distance in percent, in whole percent steps. A centered
    /// preset resizes from both sides at once. Otherwise it settles on the middle when close to it.
    /// </summary>
    public static WindowPreset Drag(WindowPreset p, Edges edges, double dx, double dy, bool keepCentered)
    {
        var (x, width) = Axis(p.X, p.Width, dx, (edges & Edges.Left) != 0, (edges & Edges.Right) != 0);
        var (y, height) = Axis(p.Y, p.Height, dy, (edges & Edges.Top) != 0, (edges & Edges.Bottom) != 0);
        return p with { X = x, Y = y, Width = width, Height = height };

        (double Start, double Size) Axis(double start, double size, double delta, bool low, bool high)
        {
            const double min = WindowPreset.MinSize;
            if (keepCentered)
            {
                if (low || high) size = Math.Clamp(Math.Round(size + (high ? 2 : -2) * delta), min, 100);
                return ((100 - size) / 2, size);
            }
            var end = start + size;
            if (low) start = Math.Clamp(Math.Round(start + delta), 0, end - min);
            else if (high) end = Math.Clamp(Math.Round(end + delta), start + min, 100);
            else if (edges == Edges.None)
            {
                start = Math.Clamp(Math.Round(start + delta), 0, 100 - size);
                if (Math.Abs(start + size / 2 - 50) < 1.5) start = (100 - size) / 2;
                end = start + size;
            }
            return (start, end - start);
        }
    }

    /// <summary>Where a preset lands on a screen's usable area.</summary>
    public static PixelRect Target(WindowPreset preset, PixelRect work)
    {
        static int At(int start, int length, double percent) => start + (int)Math.Round(length * percent / 100);
        return new(
            At(work.Left, work.Width, preset.X),
            At(work.Top, work.Height, preset.Y),
            At(work.Left, work.Width, preset.X + preset.Width),
            At(work.Top, work.Height, preset.Y + preset.Height));
    }

    /// <summary>
    /// For apps that refuse the wanted size (a minimum size, or whole text rows): keeps the size the
    /// app chose, on the same center, and on screen.
    /// </summary>
    public static PixelRect Fit(PixelRect target, int width, int height, PixelRect work)
    {
        static int Place(int from, int to, int size, int min, int max) =>
            Math.Max(min, Math.Min(from + (to - from - size) / 2, max - size));
        var x = Place(target.Left, target.Right, width, work.Left, work.Right);
        var y = Place(target.Top, target.Bottom, height, work.Top, work.Bottom);
        return new(x, y, x + width, y + height);
    }

    /// <summary>Turns a window's current place into a preset, rounded to a tenth of a percent.</summary>
    public static WindowPreset Capture(WindowPreset preset, PixelRect window, PixelRect work)
    {
        static double Percent(int part, int whole) => Math.Round(100.0 * part / whole, 1);
        return (preset with
        {
            Maximized = false,
            X = Percent(window.Left - work.Left, work.Width),
            Y = Percent(window.Top - work.Top, work.Height),
            Width = Percent(window.Width, work.Width),
            Height = Percent(window.Height, work.Height),
        }).Normalized();
    }
}
