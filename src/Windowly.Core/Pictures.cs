namespace Windowly.Core;

/// <summary>A decoded picture: four bytes per pixel in blue, green, red, alpha order.</summary>
public sealed record Picture(int Width, int Height, byte[] Pixels)
{
    /// <summary>The color people would name when asked about this cover: common, but favoring vivid over gray.</summary>
    public Rgb MainColor()
    {
        // 4 bits per channel is enough to group what the eye sees as one color.
        var weight = new double[4096];
        var sum = new (double R, double G, double B)[4096];
        var step = Math.Max(1, (int)Math.Sqrt(Width * (double)Height / 10_000));
        for (var y = 0; y < Height; y += step)
            for (var x = 0; x < Width; x += step)
            {
                var i = (y * Width + x) * 4;
                byte b = Pixels[i], g = Pixels[i + 1], r = Pixels[i + 2];
                int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                var vivid = (max - min) / 255.0;
                var w = .04 + vivid * vivid * 2;
                var bin = r >> 4 << 8 | g >> 4 << 4 | b >> 4;
                weight[bin] += w;
                sum[bin] = (sum[bin].R + r * w, sum[bin].G + g * w, sum[bin].B + b * w);
            }
        var best = Array.IndexOf(weight, weight.Max());
        var (sr, sg, sb) = sum[best];
        return new(Mean(sr), Mean(sg), Mean(sb));

        byte Mean(double total) => (byte)Math.Round(total / weight[best]);
    }
}

/// <summary>Decides which picture of a folder is showing. The same moment always gives the same answer.</summary>
public static class PhotoRotation
{
    private static readonly string[] Types = [".jpg", ".jpeg", ".png", ".heic", ".heif", ".webp", ".avif", ".bmp", ".gif", ".tif", ".tiff", ".jxl"];

    public static bool IsPhoto(string path) => Types.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Number of the current turn; it goes up by one each time the picture should change.</summary>
    public static long Turn(DateTime utc, int minutes) => (long)(utc - DateTime.UnixEpoch).TotalMinutes / Math.Max(1, minutes);

    /// <summary>Shuffles by widget, so two widgets on one folder show different pictures.</summary>
    public static IReadOnlyList<string> Order(IEnumerable<string> files, string widgetId) =>
        files.Where(IsPhoto).OrderBy(f => Hash(widgetId + f)).ThenBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();

    private static uint Hash(string text)
    {
        var hash = 2166136261u; // FNV-1a: unlike GetHashCode, the same after a restart
        foreach (var c in text.ToLowerInvariant()) hash = (hash ^ c) * 16777619u;
        hash ^= hash >> 15;
        return hash * 2246822519u;
    }

    /// <summary>
    /// The largest part of a photo with the widget's shape. Tall photos are cut a little above the
    /// middle, where faces usually are.
    /// </summary>
    public static (double X, double Y, double Width, double Height) Crop(double width, double height, double targetWidth, double targetHeight)
    {
        var scale = Math.Min(width / targetWidth, height / targetHeight);
        double w = targetWidth * scale, h = targetHeight * scale;
        return (Math.Max(0, (width - w) / 2), Math.Max(0, (height - h) * .38), w, h);
    }
}
