namespace Windowly.Core.Icons;

/// <summary>
/// Turns any app icon into a tile in the widgets' look. Icons that are a symbol on a plain shape
/// (a circle, square or diamond) lose that shape and give the tile its color. Loose logos go on a
/// neutral tile, and icons that already are a full picture fill the tile.
/// </summary>
public static class IconStyle
{
    public const int Size = 256;
    private const float SymbolSize = .66f;

    /// <summary>Change this when icons come out differently, so existing ones are made again.</summary>
    public const int Version = 2;

    private static readonly float[] Mask = MakeMask();

    private readonly record struct Color(float R, float G, float B)
    {
        public static Color Hex(string hex) { var c = Rgb.Parse(hex); return new(c.R, c.G, c.B); }
        public static Color operator *(Color c, float f) => new(c.R * f, c.G * f, c.B * f);
        public static Color operator +(Color a, Color b) => new(a.R + b.R, a.G + b.G, a.B + b.B);
        public float Light => (.2126f * R + .7152f * G + .0722f * B) / 255;
        public float Vivid => Math.Max(R, Math.Max(G, B)) - Math.Min(R, Math.Min(G, B));
        public static Color Mix(Color a, Color b, float t) => a * (1 - t) + b * t;
    }

    private static readonly Color White = new(255, 255, 255), Ink = Color.Hex("#17171A");

    /// <summary>A symbol found on a plain shape: the shape's color per row, and how much each pixel belongs to the symbol.</summary>
    private sealed record Symbol(IconPixels Icon, Color[] Plate, float[] Part);

    public static IconPixels Make(IconPixels source, WidgetLook look, string customColor)
    {
        var icon = Content(source);
        var symbol = FindSymbol(icon);
        switch (look)
        {
            case WidgetLook.Dark:
            case WidgetLook.Light:
                var dark = look == WidgetLook.Dark;
                var ground = dark ? Shade(Color.Hex("#303034"), Color.Hex("#151517")) : Shade(White, Color.Hex("#E6E6EB"));
                return Tile(ground, symbol is null ? Fit(icon, SymbolSize) : Lift(symbol, IsColorful(symbol) ? null : Readable(symbol, dark)), dark ? .13f : .6f);

            case WidgetLook.Custom:
                var top = Color.Hex(Rgb.TryParse(customColor, out var c) ? c.ToString() : WidgetSettings.DefaultCustomColor);
                var light = top.Light > .5f;
                var ink = light ? Ink : White;
                return Tile(Shade(top, top * (light ? .86f : .67f)), symbol is null ? Fit(OneTone(icon, ink, light), SymbolSize) : Lift(symbol, ink), .16f);

            default:
                if (symbol is not null)
                {
                    var n = Math.Max(1, symbol.Plate.Length / 5);
                    Color high = Mean(symbol.Plate.AsSpan(0, n)) * 1.06f + new Color(4, 4, 4), low = Mean(symbol.Plate.AsSpan(symbol.Plate.Length - n)) * .9f;
                    return Tile(Shade(high, low), Lift(symbol, null), .22f);
                }
                if (IsFullPicture(icon)) return Tile(Shade(Around(icon, .08f), Around(icon, .92f)), icon.Resized(Size, Size), .16f);
                return Tile(Shade(White, Color.Hex("#E6E6EB")), Fit(icon, SymbolSize), .5f);
        }
    }

    /// <summary>The dock's Start button: the Windows logo in the same look as the icons.</summary>
    public static IconPixels StartButton(WidgetLook look, string customColor)
    {
        var custom = Color.Hex(Rgb.TryParse(customColor, out var c) ? c.ToString() : WidgetSettings.DefaultCustomColor);
        var lightCustom = custom.Light > .5f;
        var (top, bottom, ink, edge) = look switch
        {
            WidgetLook.Dark => (Color.Hex("#303034"), Color.Hex("#151517"), White, .13f),
            WidgetLook.Light => (White, Color.Hex("#E6E6EB"), Color.Hex("#1C1C1E"), .6f),
            WidgetLook.Custom => (custom, custom * (lightCustom ? .86f : .67f), lightCustom ? Ink : White, .16f),
            _ => (Color.Hex("#3E8EF0"), Color.Hex("#1F5FC4"), White, .22f),
        };
        const int left = 64, pane = 60, step = 68, corner = 4; // close together and nearly square, as in Windows 11
        var logo = Shapes(ink, (left, left, pane, corner), (left + step, left, pane, corner), (left, left + step, pane, corner), (left + step, left + step, pane, corner));
        if (look is WidgetLook.Dark or WidgetLook.Light) // where apps keep their own colors, so does Windows
        {
            Color light = Color.Hex(look == WidgetLook.Dark ? "#7BE3FF" : "#35C1F5"), deep = Color.Hex(look == WidgetLook.Dark ? "#1583E0" : "#0062C4");
            for (var y = 0; y < Size; y++)
                for (var x = 0; x < Size; x++)
                {
                    var t = Math.Clamp((x + y - 2f * left) / (2 * (pane + step)), 0, 1);
                    var p = logo[x, y];
                    (p[0], p[1], p[2]) = (light.R + (deep.R - light.R) * t, light.G + (deep.G - light.G) * t, light.B + (deep.B - light.B) * t);
                }
        }
        return Tile(Shade(top, bottom), logo, edge);
    }

    /// <summary>For apps without any icon: a plain window.</summary>
    internal static IconPixels Unknown()
    {
        var gray = new Color(120, 124, 134);
        var frame = Shapes(gray, (40, 56, 176, 26));
        var hole = Shapes(gray, (56, 96, 144, 12));
        for (var i = 3; i < frame.Data.Length; i += 4) frame.Data[i] *= 1 - hole.Data[i];
        return frame;
    }

    /// <summary>Rounded squares on an empty picture: left, top, size and corner.</summary>
    private static IconPixels Shapes(Color color, params ReadOnlySpan<(int X, int Y, int Size, int Corner)> squares)
    {
        var o = new IconPixels(Size, Size);
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                float cover = 0;
                foreach (var s in squares)
                {
                    float half = s.Size / 2f, dx = Math.Abs(x + .5f - s.X - half) - half + s.Corner, dy = Math.Abs(y + .5f - s.Y - half) - half + s.Corner;
                    var outside = MathF.Sqrt(Math.Max(dx, 0) * Math.Max(dx, 0) + Math.Max(dy, 0) * Math.Max(dy, 0)) + Math.Min(Math.Max(dx, dy), 0) - s.Corner;
                    cover = Math.Max(cover, Math.Clamp(.5f - outside, 0, 1));
                }
                var p = o[x, y];
                (p[0], p[1], p[2], p[3]) = (color.R, color.G, color.B, cover);
            }
        return o;
    }

    /// <summary>What there is to see. Windows puts icons that only exist in small sizes in the middle of a thin frame.</summary>
    private static IconPixels Content(IconPixels source)
    {
        var icon = source.Trimmed() ?? source;
        if (icon.Width == source.Width && icon.Height == source.Height && source.Width >= 64 && source.Trimmed(.1f, 6) is { } inner &&
            Math.Max(inner.Width, inner.Height) < source.Width * .45) return inner;
        return icon;
    }

    private static Symbol? FindSymbol(IconPixels icon)
    {
        if (Math.Min(icon.Width, icon.Height) < .9 * Math.Max(icon.Width, icon.Height) || Solidity(icon) < .97) return null;
        // The measures below are for large icons.
        var scale = 256f / Math.Max(icon.Width, icon.Height);
        if (scale > 1.5f) icon = icon.Resized((int)MathF.Round(icon.Width * scale), (int)MathF.Round(icon.Height * scale));
        const int margin = 8;
        var p = icon.Crop(-margin, -margin, icon.Width + 2 * margin, icon.Height + 2 * margin);
        int w = p.Width, h = p.Height;
        var inside = new bool[w * h];
        for (var i = 0; i < inside.Length; i++) inside[i] = p.Data[i * 4 + 3] > .78f;
        inside = Shrink(inside, w, h, 4);
        var deeper = Shrink(inside, w, h, 3);

        // The color along the rim, row by row, is the shape's own color.
        var plate = new Color?[h];
        for (var y = 0; y < h; y++)
        {
            List<float> r = [], g = [], b = [];
            for (var x = 0; x < w; x++)
                if (inside[y * w + x] && !deeper[y * w + x]) { var c = p[x, y]; r.Add(c[0]); g.Add(c[1]); b.Add(c[2]); }
            if (r.Count > 0) plate[y] = new(Median(r), Median(g), Median(b));
        }
        if (plate.Count(c => c is not null) < h * .55) return null;
        var full = Enumerable.Range(0, h).Select(y => plate[y] ?? plate[Enumerable.Range(0, h).Where(o => plate[o] is not null).MinBy(o => Math.Abs(o - y))]!.Value).ToArray();
        const int soften = 9;
        var smooth = Enumerable.Range(0, h).Select(y => Mean(Enumerable.Range(y - soften, 2 * soften + 1).Select(o => full[Math.Clamp(o, 0, h - 1)]).ToArray())).ToArray();

        var part = new float[w * h];
        int rim = 0, even = 0, area = 0;
        float symbol = 0;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                if (!inside[i]) continue;
                var c = p[x, y];
                float dr = c[0] - smooth[y].R, dg = c[1] - smooth[y].G, db = c[2] - smooth[y].B, distance = MathF.Sqrt(dr * dr + dg * dg + db * db);
                if (!deeper[i]) { rim++; if (distance < 46) even++; }
                part[i] = Math.Clamp((distance - 34) / 70, 0, 1);
                symbol += part[i];
                area++;
            }
        var share = symbol / part.Length;
        return rim == 0 || even < rim * .93 || area < w * h * .42 || share is <= .03f or >= .6f ? null : new(p, smooth, part);
    }

    /// <summary>How much of its outline an icon fills: 1 for circles and squares, less for stars and gears.</summary>
    private static double Solidity(IconPixels icon)
    {
        var points = new List<(int X, int Y)>();
        var filled = 0;
        for (var y = 0; y < icon.Height; y++)
        {
            int first = -1, last = -1;
            for (var x = 0; x < icon.Width; x++)
                if (icon[x, y][3] > .5f) { if (first < 0) first = x; last = x; filled++; }
            if (first >= 0) points.AddRange([(first, y), (last + 1, y), (first, y + 1), (last + 1, y + 1)]);
        }
        if (points.Count == 0) return 0;
        var sorted = points.Distinct().Order().ToList();
        var hull = Half(sorted);
        sorted.Reverse();
        hull.AddRange(Half(sorted));
        long area = 0;
        for (var i = 0; i < hull.Count; i++)
        {
            var (a, b) = (hull[i], hull[(i + 1) % hull.Count]);
            area += (long)a.X * b.Y - (long)b.X * a.Y;
        }
        return filled / Math.Max(1, Math.Abs(area) / 2.0);

        static List<(int X, int Y)> Half(List<(int X, int Y)> points)
        {
            var o = new List<(int X, int Y)>();
            foreach (var q in points)
            {
                while (o.Count > 1 && (long)(o[^1].X - o[^2].X) * (q.Y - o[^2].Y) - (long)(o[^1].Y - o[^2].Y) * (q.X - o[^2].X) <= 0) o.RemoveAt(o.Count - 1);
                o.Add(q);
            }
            o.RemoveAt(o.Count - 1);
            return o;
        }
    }

    private static bool IsFullPicture(IconPixels icon)
    {
        if (Math.Min(icon.Width, icon.Height) < .95 * Math.Max(icon.Width, icon.Height)) return false;
        int tile = 0, missing = 0;
        for (var y = 0; y < icon.Height; y++)
            for (var x = 0; x < icon.Width; x++)
            {
                if (Mask[y * Size / icon.Height * Size + x * Size / icon.Width] < .8f) continue;
                tile++;
                if (icon[x, y][3] < .78f) missing++;
            }
        return missing < tile * .01;
    }

    private static bool[] Shrink(bool[] shape, int w, int h, int by)
    {
        var across = new bool[shape.Length];
        var result = new bool[shape.Length];
        for (var y = 0; y < h; y++)
            for (var x = by; x < w - by; x++)
                across[y * w + x] = !shape.AsSpan(y * w + x - by, 2 * by + 1).Contains(false);
        for (var y = by; y < h - by; y++)
            for (var x = 0; x < w; x++)
            {
                var all = true;
                for (var d = -by; d <= by && all; d++) all = across[(y + d) * w + x];
                result[y * w + x] = all;
            }
        return result;
    }

    private static bool IsColorful(Symbol s)
    {
        float sum = 0, count = 0;
        for (var i = 0; i < s.Part.Length; i++)
            if (s.Part[i] > .8f) { sum += new Color(s.Icon.Data[i * 4], s.Icon.Data[i * 4 + 1], s.Icon.Data[i * 4 + 2]).Vivid; count++; }
        return count > 0 && sum / count > 90;
    }

    /// <summary>The shape's color for its symbol, made lighter or darker until it stands out. Grays become white or black.</summary>
    private static Color Readable(Symbol s, bool onDark)
    {
        var c = Mean(s.Plate);
        if (c.Vivid < 25) return onDark ? White : Color.Hex("#1C1C1E");
        for (var i = 0; i < 60 && (onDark ? c.Light < .32f : c.Light > .42f); i++) c = onDark ? Color.Mix(c, White, .06f) : c * .96f;
        return c;
    }

    /// <summary>Takes the symbol off its shape, in one color or its own, and centers it.</summary>
    private static IconPixels Lift(Symbol s, Color? color)
    {
        var o = new IconPixels(s.Icon.Width, s.Icon.Height);
        for (var i = 0; i < s.Part.Length; i++)
        {
            (o.Data[i * 4], o.Data[i * 4 + 1], o.Data[i * 4 + 2]) = color is { } c ? (c.R, c.G, c.B) : (s.Icon.Data[i * 4], s.Icon.Data[i * 4 + 1], s.Icon.Data[i * 4 + 2]);
            o.Data[i * 4 + 3] = s.Part[i];
        }
        var lifted = o.Trimmed(.5f)!;
        var share = (float)Math.Max(lifted.Width, lifted.Height) / Math.Max(o.Width, o.Height);
        return Fit(lifted, Math.Clamp(share * .92f, .52f, SymbolSize));
    }

    private static IconPixels OneTone(IconPixels icon, Color ink, bool darkIsStrong)
    {
        var o = new IconPixels(icon.Width, icon.Height);
        var levels = new List<float>();
        for (var i = 0; i < icon.Data.Length; i += 4)
            if (icon.Data[i + 3] > .78f) levels.Add(new Color(icon.Data[i], icon.Data[i + 1], icon.Data[i + 2]).Light);
        levels.Sort();
        float low = levels.Count > 0 ? levels[levels.Count * 4 / 100] : 0, high = levels.Count > 0 ? levels[levels.Count * 96 / 100] : 1;
        for (var i = 0; i < icon.Data.Length; i += 4)
        {
            var light = Math.Clamp((new Color(icon.Data[i], icon.Data[i + 1], icon.Data[i + 2]).Light - low) / Math.Max(high - low, .12f), 0, 1);
            var strength = high - low < .1f ? 1 : .34f + .66f * (darkIsStrong ? 1 - light : light);
            (o.Data[i], o.Data[i + 1], o.Data[i + 2], o.Data[i + 3]) = (ink.R, ink.G, ink.B, icon.Data[i + 3] * strength);
        }
        return o;
    }

    private static IconPixels Fit(IconPixels icon, float share)
    {
        var scale = Size * share / Math.Max(icon.Width, icon.Height);
        int w = Math.Max(1, (int)MathF.Round(icon.Width * scale)), h = Math.Max(1, (int)MathF.Round(icon.Height * scale));
        return icon.Resized(w, h).Crop(-(Size - w) / 2, -(Size - h) / 2, Size, Size);
    }

    private static Color[] Shade(Color top, Color bottom) => Enumerable.Range(0, Size).Select(y => Color.Mix(top, bottom, y / (Size - 1f))).ToArray();

    private static Color Around(IconPixels icon, float height)
    {
        var y = (int)(icon.Height * height);
        return Mean(Enumerable.Range(icon.Width / 5, icon.Width * 3 / 5).Select(x => { var c = icon[x, y]; return new Color(c[0], c[1], c[2]); }).ToArray());
    }

    private static Color Mean(ReadOnlySpan<Color> colors)
    {
        var sum = default(Color);
        foreach (var c in colors) sum += c;
        return sum * (1f / colors.Length);
    }

    private static float Median(List<float> values) { values.Sort(); return values[values.Count / 2]; }

    private static IconPixels Tile(Color[] ground, IconPixels front, float edge)
    {
        var o = new IconPixels(Size, Size);
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                var i = y * Size + x;
                if (Mask[i] == 0) continue;
                var f = front[x, y];
                var c = Color.Mix(ground[y], new(f[0], f[1], f[2]), f[3]);
                // A fine light rim, as on the widgets.
                c = Color.Mix(c, White, edge * Math.Max(0, Mask[i] - Inner(x, y)));
                var t = o[x, y];
                (t[0], t[1], t[2], t[3]) = (Math.Min(255, c.R), Math.Min(255, c.G), Math.Min(255, c.B), Mask[i]);
            }
        return o;

        static float Inner(int x, int y)
        {
            const float rim = 2, scale = Size / (Size - 2 * rim);
            (x, y) = (Math.Min(x, Size - 1 - x), Math.Min(y, Size - 1 - y)); // the same on every side
            int ix = (int)((x + .5f - rim) * scale), iy = (int)((y + .5f - rim) * scale);
            return ix is < 0 or >= Size || iy is < 0 or >= Size ? 0 : Mask[iy * Size + ix];
        }
    }

    /// <summary>The tile's shape: a square whose sides flow into the corners without a visible start.</summary>
    private static float[] MakeMask()
    {
        const double softness = 4;
        const int fine = 8;
        var mask = new float[Size * Size];
        for (var y = 0; y < Size / 2; y++)
            for (var x = 0; x < Size / 2; x++)
            {
                var hits = 0;
                for (var sy = 0; sy < fine; sy++)
                    for (var sx = 0; sx < fine; sx++)
                        if (Math.Pow(1 - (x + (sx + .5) / fine) / (Size / 2), softness) + Math.Pow(1 - (y + (sy + .5) / fine) / (Size / 2), softness) <= 1) hits++;
                var v = hits / (float)(fine * fine);
                int mx = Size - 1 - x, my = Size - 1 - y;
                mask[y * Size + x] = mask[y * Size + mx] = mask[my * Size + x] = mask[my * Size + mx] = v;
            }
        return mask;
    }
}
