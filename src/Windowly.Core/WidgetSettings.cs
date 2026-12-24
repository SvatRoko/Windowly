using System.Text.Json.Serialization;

namespace Windowly.Core;

[JsonConverter(typeof(JsonStringEnumConverter<WidgetLook>))]
public enum WidgetLook { Color, Dark, Light, Custom }

[JsonConverter(typeof(JsonStringEnumConverter<WidgetKind>))]
public enum WidgetKind { AnalogClock, DigitalClock, FullClock, LargeClock }

/// <summary>One widget on the desktop. Column and Row are its top-left grid cell.</summary>
public sealed record WidgetItem
{
    public string Id { get; set; } = "";
    public WidgetKind Kind { get; set; }
    public int Column { get; set; }
    public int Row { get; set; }

    /// <summary>Size in grid cells, following Apple's small, medium and large.</summary>
    [JsonIgnore]
    public (int Columns, int Rows) Span => SpanOf(Kind);

    public static (int Columns, int Rows) SpanOf(WidgetKind kind) => kind switch
    {
        WidgetKind.LargeClock => (2, 2),
        WidgetKind.FullClock => (2, 1),
        _ => (1, 1),
    };

    public static string NameOf(WidgetKind kind) => kind switch
    {
        WidgetKind.AnalogClock => "Analog clock",
        WidgetKind.DigitalClock => "Digital clock",
        WidgetKind.FullClock => "Clock and date",
        _ => "Large clock",
    };
}

public sealed record WidgetSettings
{
    public const string DefaultCustomColor = "#2F6455";

    public WidgetLook Look { get; set; } = WidgetLook.Color;
    public string CustomColor { get; set; } = DefaultCustomColor;
    public IReadOnlyList<WidgetItem> Items { get; set; } = [];

    /// <summary>Cleans hand-edited values: unknown kinds go, ids become unique.</summary>
    public WidgetSettings Normalized()
    {
        var ids = new HashSet<string>();
        return this with
        {
            Look = Enum.IsDefined(Look) ? Look : WidgetLook.Color,
            CustomColor = Rgb.TryParse(CustomColor, out var c) ? c.ToString() : DefaultCustomColor,
            Items = (Items ?? []).Where(i => i is not null && Enum.IsDefined(i.Kind)).Select(i =>
            {
                var id = string.IsNullOrWhiteSpace(i.Id) ? NewId() : i.Id;
                while (!ids.Add(id)) id = NewId();
                return i with { Id = id, Column = Math.Max(0, i.Column), Row = Math.Max(0, i.Row) };
            }).ToArray(),
        };
    }

    public WidgetSettings Add(WidgetKind kind, WidgetGrid grid)
    {
        var item = new WidgetItem { Id = NewId(), Kind = kind };
        return grid.FindSpot(item, Items) is { } spot
            ? this with { Items = [.. Items, item with { Column = spot.Column, Row = spot.Row }] }
            : this;
    }

    public WidgetSettings Remove(string id) => this with { Items = Items.Where(i => i.Id != id).ToArray() };

    public WidgetSettings Replace(WidgetItem item) => this with { Items = Items.Select(i => i.Id == item.Id ? item : i).ToArray() };

    private static string NewId() => Guid.NewGuid().ToString("N")[..8];
}

/// <summary>
/// The desktop grid: 160-unit cells with 20-unit gaps, centered on the usable screen. Units are
/// device-independent, so widgets keep their size when display scaling changes.
/// </summary>
public readonly record struct WidgetGrid(double ScreenWidth, double ScreenHeight)
{
    public const int Cell = 160, Gap = 20, Pitch = Cell + Gap, MinMargin = 24;

    public int Columns => Fit(ScreenWidth);
    public int Rows => Fit(ScreenHeight);
    public double Left => (ScreenWidth - Length(Columns)) / 2;
    public double Top => (ScreenHeight - Length(Rows)) / 2;

    private static int Fit(double length) => Math.Max(1, (int)((length - 2 * MinMargin + Gap) / Pitch));

    /// <summary>Length of a run of cells including the gaps between them.</summary>
    public static int Length(int cells) => cells * Pitch - Gap;

    public (double X, double Y) Position(int column, int row) => (Left + column * Pitch, Top + row * Pitch);

    /// <summary>The cell whose corner is nearest to a dropped widget.</summary>
    public (int Column, int Row) Nearest(double x, double y, (int Columns, int Rows) span) => (
        Math.Clamp((int)Math.Round((x - Left) / Pitch), 0, Math.Max(0, Columns - span.Columns)),
        Math.Clamp((int)Math.Round((y - Top) / Pitch), 0, Math.Max(0, Rows - span.Rows)));

    /// <summary>The free place closest to where the item wants to be, or null when the desktop is full.</summary>
    public (int Column, int Row)? FindSpot(WidgetItem item, IEnumerable<WidgetItem> others)
    {
        var taken = others.Where(o => o.Id != item.Id).ToArray();
        var (w, h) = item.Span;
        (int, int)? best = null;
        var bestDistance = double.MaxValue;
        for (var row = 0; row + h <= Rows; row++)
            for (var column = 0; column + w <= Columns; column++)
            {
                if (taken.Any(o => column < o.Column + o.Span.Columns && o.Column < column + w && row < o.Row + o.Span.Rows && o.Row < row + h)) continue;
                double dx = column - item.Column, dy = row - item.Row, distance = dx * dx + dy * dy;
                if (distance < bestDistance) (best, bestDistance) = ((column, row), distance);
            }
        return best;
    }

    /// <summary>
    /// Places for all widgets on this screen. Saved places win; on a smaller screen the ones that
    /// no longer fit move to the nearest free spot, without changing what is saved.
    /// </summary>
    public IReadOnlyList<WidgetItem> Arrange(IReadOnlyList<WidgetItem> items)
    {
        var placed = new List<WidgetItem>();
        foreach (var item in items)
            if (FindSpot(item, placed) is { } spot) placed.Add(item with { Column = spot.Column, Row = spot.Row });
        return placed;
    }
}

/// <summary>A color with opacity, both 0 to 1 when drawn.</summary>
public readonly record struct Paint(Rgb Color, double Opacity = 1);

/// <summary>Every color a widget may use. Widgets pick from here and never define their own.</summary>
public sealed record WidgetPalette(
    Paint Top, Paint Bottom, Paint Edge, Paint Ink, Paint Sub, Paint Accent, Paint Dial, Paint Hand)
{
    private static readonly Rgb White = new(255, 255, 255), Ink17 = Rgb.Parse("#17171A");

    public static WidgetPalette For(WidgetLook look, string customColor)
    {
        switch (look)
        {
            case WidgetLook.Dark:
                var dark = new Paint(Theme.Background, .93);
                return new(dark, dark, new(White, .09), new(White), new(Rgb.Parse("#ABABB2")), new(Rgb.Parse("#FF8A73")), new(White, .07), new(Rgb.Parse("#FF8A73")));
            case WidgetLook.Light:
                var light = new Paint(Rgb.Parse("#FAFAFB"), .95);
                return new(light, light, new(White, .7), new(Theme.Background), new(Rgb.Parse("#5C5C63")), new(Rgb.Parse("#C2371F")), new(new(0, 0, 0), .06), new(Rgb.Parse("#D9432A")));
            case WidgetLook.Custom:
                var custom = Rgb.TryParse(customColor, out var c) ? c : Rgb.Parse(WidgetSettings.DefaultCustomColor);
                return OnCustom(custom);
            default:
                return OnColor(Rgb.Parse("#47439C"), Rgb.Parse("#2D2A6E")); // clocks; each new kind of widget brings its own
        }
    }

    private static WidgetPalette OnColor(Rgb top, Rgb bottom) =>
        new(new(top), new(bottom), new(White, .14), new(White), new(White, .8), new(White), new(White, .13), new(Rgb.Parse("#FFC46B")));

    /// <summary>Any color works: text turns dark or light, and faint text gets stronger until it is readable.</summary>
    private static WidgetPalette OnCustom(Rgb ground)
    {
        const double readable = 4.6;
        var light = Contrast(White, ground) >= readable;
        var ink = light ? White : Contrast(Ink17, ground) >= readable ? Ink17 : new Rgb(0, 0, 0);
        var sub = .8;
        while (sub < 1 && Contrast(Blend(new(ink, sub), ground), ground) < readable) sub += .02;
        return light
            ? OnColor(ground, ground) with { Sub = new(ink, Math.Min(1, sub)) }
            : new(new(ground), new(ground), new(White, .3), new(ink), new(ink, Math.Min(1, sub)), new(ink), new(White, .3), new(White));
    }

    public static double Contrast(Rgb a, Rgb b) =>
        (Math.Max(a.Luminance, b.Luminance) + .05) / (Math.Min(a.Luminance, b.Luminance) + .05);

    /// <summary>What a see-through paint looks like on top of a solid color.</summary>
    public static Rgb Blend(Paint over, Rgb under)
    {
        byte Mix(byte a, byte b) => (byte)Math.Round(a * over.Opacity + b * (1 - over.Opacity));
        return new(Mix(over.Color.R, under.R), Mix(over.Color.G, under.G), Mix(over.Color.B, under.B));
    }
}
