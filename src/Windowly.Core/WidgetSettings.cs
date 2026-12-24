using System.Text.Json.Serialization;

namespace Windowly.Core;

[JsonConverter(typeof(JsonStringEnumConverter<WidgetLook>))]
public enum WidgetLook { Color, Dark, Light, Custom }

[JsonConverter(typeof(JsonStringEnumConverter<WidgetKind>))]
public enum WidgetKind
{
    AnalogClock, DigitalClock, FullClock, LargeClock,
    SmallMusic, CoverMusic, MediumMusic,
    SmallPhoto, MediumPhoto, LargePhoto,
    DayCalendar, MonthCalendar, MediumCalendar, LargeCalendar,
    SmallNote, MediumNote, LargeNote,
    SmallWeather, SunWeather, MediumWeather, LargeWeather,
}

/// <summary>Kinds that show the same thing in different sizes.</summary>
public enum WidgetFamily { Clock, Music, Photos, Calendar, Notes, Weather }

/// <summary>One widget on the desktop. Column and Row are its top-left grid cell.</summary>
public sealed record WidgetItem
{
    public string Id { get; set; } = "";
    public WidgetKind Kind { get; set; }
    public int Column { get; set; }
    public int Row { get; set; }

    /// <summary>Photos only: a picture file, or a folder to go through.</summary>
    public string Source { get; set; } = "";

    /// <summary>Photos only: how long each picture of a folder stays.</summary>
    public int Minutes { get; set; } = 60;

    /// <summary>Notes only. See <see cref="Note"/> for how a checklist is written.</summary>
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public bool Checklist { get; set; }
    public DateTime? Edited { get; set; }

    [JsonIgnore]
    public WidgetFamily Family => FamilyOf(Kind);

    /// <summary>Size in grid cells, following Apple's small, medium and large.</summary>
    [JsonIgnore]
    public (int Columns, int Rows) Span => SpanOf(Kind);

    public static (int Columns, int Rows) SpanOf(WidgetKind kind) => kind switch
    {
        WidgetKind.LargeClock or WidgetKind.LargePhoto or WidgetKind.LargeCalendar or WidgetKind.LargeNote or WidgetKind.LargeWeather => (2, 2),
        WidgetKind.FullClock or WidgetKind.MediumMusic or WidgetKind.MediumPhoto or WidgetKind.MediumCalendar or WidgetKind.MediumNote or WidgetKind.MediumWeather => (2, 1),
        _ => (1, 1),
    };

    public static string NameOf(WidgetKind kind) => kind switch
    {
        WidgetKind.AnalogClock => "Analog clock",
        WidgetKind.DigitalClock => "Digital clock",
        WidgetKind.FullClock => "Clock and date",
        WidgetKind.LargeClock => "Large clock",
        WidgetKind.SmallMusic => "Small player",
        WidgetKind.CoverMusic => "Album cover",
        WidgetKind.MediumMusic => "Player with controls",
        WidgetKind.SmallPhoto => "Small photo",
        WidgetKind.MediumPhoto => "Wide photo",
        WidgetKind.LargePhoto => "Large photo",
        WidgetKind.DayCalendar => "Today",
        WidgetKind.MonthCalendar => "Month",
        WidgetKind.MediumCalendar => "Today and month",
        WidgetKind.LargeCalendar => "Large calendar",
        WidgetKind.SmallNote => "Small note",
        WidgetKind.MediumNote => "Wide note",
        WidgetKind.LargeNote => "Large note",
        WidgetKind.SmallWeather => "Current weather",
        WidgetKind.SunWeather => "Sunrise and sunset",
        WidgetKind.MediumWeather => "Hourly weather",
        _ => "Weather this week",
    };

    public static WidgetFamily FamilyOf(WidgetKind kind) => kind switch
    {
        <= WidgetKind.LargeClock => WidgetFamily.Clock,
        <= WidgetKind.MediumMusic => WidgetFamily.Music,
        <= WidgetKind.LargePhoto => WidgetFamily.Photos,
        <= WidgetKind.LargeCalendar => WidgetFamily.Calendar,
        <= WidgetKind.LargeNote => WidgetFamily.Notes,
        _ => WidgetFamily.Weather,
    };

    public static IEnumerable<WidgetKind> KindsOf(WidgetFamily family) => Enum.GetValues<WidgetKind>().Where(k => FamilyOf(k) == family);
}

/// <summary>A linked calendar. Its address works like a password, so it is stored encrypted.</summary>
public sealed record CalendarLink
{
    public string Name { get; set; } = "";
    public string Secret { get; set; } = "";
}

public sealed record WidgetSettings
{
    public const string DefaultCustomColor = "#2F6455";

    public WidgetLook Look { get; set; } = WidgetLook.Color;
    public string CustomColor { get; set; } = DefaultCustomColor;
    public bool WeekStartsOnMonday { get; set; } = true;
    public IReadOnlyList<CalendarLink> Calendars { get; set; } = [];

    /// <summary>Where to show the weather for, or null for this PC's own location.</summary>
    public WeatherPlace? Place { get; set; }
    public IReadOnlyList<WidgetItem> Items { get; set; } = [];

    public IReadOnlyList<SavedLayout> Layouts { get; set; } = [];

    /// <summary>Notes that aren't in the layout on the desktop. They are kept here so their text is never lost.</summary>
    public IReadOnlyList<WidgetItem> PutAway { get; set; } = [];

    /// <summary>The desktop before the last layout was applied.</summary>
    public SavedLayout? Previous { get; set; }

    /// <summary>Cleans hand-edited values: unknown kinds go, ids become unique.</summary>
    public WidgetSettings Normalized()
    {
        HashSet<string> ids = [], layoutIds = [];
        return this with
        {
            Look = Enum.IsDefined(Look) ? Look : WidgetLook.Color,
            CustomColor = Rgb.TryParse(CustomColor, out var c) ? c.ToString() : DefaultCustomColor,
            Calendars = (Calendars ?? []).Where(c => c is not null && !string.IsNullOrEmpty(c.Secret)).Select(c => c with { Name = c.Name ?? "" }).ToArray(),
            Place = Place is { IsValid: true } p ? p with { Name = string.IsNullOrWhiteSpace(p.Name) ? "Weather" : p.Name } : null,
            Items = Clean(Items, ids),
            PutAway = Clean(PutAway, ids).Where(i => i.Family == WidgetFamily.Notes).ToArray(),
            Layouts = (Layouts ?? []).Where(l => l is not null).Select(l => CleanLayout(l) with
            {
                Id = Unique(l.Id, layoutIds), Name = string.IsNullOrWhiteSpace(l.Name) ? "Layout" : l.Name.Trim(),
            }).ToArray(),
            Previous = Previous is null ? null : CleanLayout(Previous),
        };

        static SavedLayout CleanLayout(SavedLayout l) => l with
        {
            Name = l.Name ?? "",
            Look = Enum.IsDefined(l.Look) ? l.Look : WidgetLook.Color,
            CustomColor = Rgb.TryParse(l.CustomColor, out var c) ? c.ToString() : DefaultCustomColor,
            Items = Clean(l.Items, []).Select(Core.Layouts.WithoutText).ToArray(),
        };

        static string Unique(string? id, HashSet<string> taken)
        {
            if (string.IsNullOrWhiteSpace(id)) id = NewId();
            while (!taken.Add(id)) id = NewId();
            return id;
        }

        static WidgetItem[] Clean(IReadOnlyList<WidgetItem>? items, HashSet<string> taken) =>
            (items ?? []).Where(i => i is not null && Enum.IsDefined(i.Kind)).Select(i => i with { Id = Unique(i.Id, taken), Column = Math.Max(0, i.Column), Row = Math.Max(0, i.Row), Source = i.Source ?? "", Title = i.Title ?? "", Text = i.Text ?? "", Minutes = Math.Clamp(i.Minutes, 1, 7 * 24 * 60) }).ToArray();
    }

    public WidgetSettings Add(WidgetKind kind, WidgetGrid grid)
    {
        var item = new WidgetItem { Id = NewId(), Kind = kind };
        return grid.FindSpot(item, Items) is { } spot
            ? this with { Items = [.. Items, item with { Column = spot.Column, Row = spot.Row }] }
            : this;
    }

    /// <summary>Takes a widget off the desktop. A note is deleted for good, so layouts forget it too.</summary>
    public WidgetSettings Remove(string id)
    {
        var note = Items.Concat(PutAway).Any(i => i.Id == id && i.Family == WidgetFamily.Notes);
        WidgetItem[] Without(IReadOnlyList<WidgetItem> items) => items.Where(i => i.Id != id).ToArray();
        return this with
        {
            Items = Without(Items),
            PutAway = Without(PutAway),
            Layouts = note ? Layouts.Select(l => l with { Items = Without(l.Items) }).ToArray() : Layouts,
            Previous = note && Previous is { } p ? p with { Items = Without(p.Items) } : Previous,
        };
    }

    public WidgetSettings Replace(WidgetItem item) => this with { Items = Items.Select(i => i.Id == item.Id ? item : i).ToArray() };

    /// <summary>Changes one widget as it is saved now, leaving anything edited elsewhere alone. Reaches notes that are put away too.</summary>
    public WidgetSettings Edit(string id, Func<WidgetItem, WidgetItem> change) =>
        this with { Items = Items.Select(i => i.Id == id ? change(i) : i).ToArray(), PutAway = PutAway.Select(i => i.Id == id ? change(i) : i).ToArray() };

    internal static string NewId() => Guid.NewGuid().ToString("N")[..8];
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
    Paint Top, Paint Bottom, Paint Edge, Paint Ink, Paint Sub, Paint Accent, Paint Dial, Paint Hand, Paint Chip, Paint Line, Paint OnAccent)
{
    private static readonly Rgb White = new(255, 255, 255), Ink17 = Rgb.Parse("#17171A");

    /// <param name="album">The playing album's main color, which music takes on in the Color look.</param>
    public static WidgetPalette For(WidgetLook look, string customColor, WidgetFamily family = WidgetFamily.Clock, Rgb? album = null)
    {
        switch (look)
        {
            case WidgetLook.Dark:
                return new(new(Rgb.Parse("#303034"), .93), new(Rgb.Parse("#151517"), .95), new(White, .09), new(White), new(Rgb.Parse("#ABABB2")), new(Rgb.Parse("#FF8A73")), new(White, .07), new(Rgb.Parse("#FF8A73")), new(Rgb.Parse("#48484C")), new(Rgb.Parse("#3D3D41")), new(Theme.Background));
            case WidgetLook.Light:
                return new(new(White, .95), new(Rgb.Parse("#E6E6EB"), .95), new(White, .7), new(Theme.Background), new(Rgb.Parse("#58585F")), new(Rgb.Parse("#B02E18")), new(new(0, 0, 0), .06), new(Rgb.Parse("#D9432A")), new(new(0, 0, 0), .11), new(new(0, 0, 0), .12), new(White));
            case WidgetLook.Custom:
                var custom = Rgb.TryParse(customColor, out var c) ? c : Rgb.Parse(WidgetSettings.DefaultCustomColor);
                return OnCustom(custom);
            default:
                return family switch
                {
                    WidgetFamily.Clock => OnColor(Rgb.Parse("#47439C"), Rgb.Parse("#2D2A6E")),
                    WidgetFamily.Calendar => OnColor(Rgb.Parse("#A93342"), Rgb.Parse("#7F2033")),
                    WidgetFamily.Notes => OnColor(Rgb.Parse("#8A6516"), Rgb.Parse("#65470B")),
                    WidgetFamily.Weather => OnColor(Rgb.Parse("#2F6DB0"), Rgb.Parse("#1C4A85")),
                    WidgetFamily.Photos => OnColor(Rgb.Parse("#2E5F62"), Rgb.Parse("#1D4144")),
                    _ when album is { } color => OnAlbum(color),
                    _ => OnColor(Rgb.Parse("#8C4526"), Rgb.Parse("#5E2818")),
                };
        }
    }

    private static WidgetPalette OnColor(Rgb top, Rgb bottom) =>
        new(new(top), new(bottom), new(White, .14), new(White), new(White, .8), new(White), new(White, .13), new(Rgb.Parse("#FFC46B")), new(White, .22), new(White, .2), new(top));

    /// <summary>Darkens the album's color until white text reads well on it, keeping its hue.</summary>
    private static WidgetPalette OnAlbum(Rgb color)
    {
        var top = color;
        while (Contrast(Blend(new(White, .8), top), top) < 4.6) top = Darker(top, .96);
        return OnColor(top, Darker(top, .67));
    }

    /// <summary>
    /// Any color works. It shades into a deeper tone of itself, like the Color look. Text turns dark
    /// or light to suit, and faint text gets stronger until it is readable on the whole tile.
    /// </summary>
    private static WidgetPalette OnCustom(Rgb color)
    {
        const double readable = 4.6;
        if (Contrast(White, color) >= readable)
        {
            // Nearly black can't get deeper, so there the top gets a little lighter instead.
            var top = color.Luminance < .01 ? Blend(new(White, .1), color) : color;
            return OnColor(top, Darker(color, .67)) with { Sub = Faint(White, top) };
        }

        var ink = Contrast(Ink17, color) >= readable ? Ink17 : new Rgb(0, 0, 0);
        // Dark text needs a light ground: go only as deep as it allows, and lighten the top as well.
        var depth = .8;
        while (depth < 1 && Contrast(ink, Darker(color, depth)) < readable) depth += .02;
        var bottom = Darker(color, Math.Min(1, depth));
        return new(new(Blend(new(White, .18), color)), new(bottom), new(White, .3), new(ink), Faint(ink, bottom), new(ink), new(White, .3), new(White), new(ink, .14), new(ink, .16), new(bottom));

        static Paint Faint(Rgb ink, Rgb ground)
        {
            var opacity = .8;
            while (opacity < 1 && Contrast(Blend(new(ink, opacity), ground), ground) < readable) opacity += .02;
            return new(ink, Math.Min(1, opacity));
        }
    }

    private static Rgb Darker(Rgb c, double by) => new((byte)(c.R * by), (byte)(c.G * by), (byte)(c.B * by));

    public static double Contrast(Rgb a, Rgb b) =>
        (Math.Max(a.Luminance, b.Luminance) + .05) / (Math.Min(a.Luminance, b.Luminance) + .05);

    /// <summary>What a see-through paint looks like on top of a solid color.</summary>
    public static Rgb Blend(Paint over, Rgb under)
    {
        byte Mix(byte a, byte b) => (byte)Math.Round(a * over.Opacity + b * (1 - over.Opacity));
        return new(Mix(over.Color.R, under.R), Mix(over.Color.G, under.G), Mix(over.Color.B, under.B));
    }
}
