using Windowly.Core;

namespace Windowly.Agent.Widgets;

/// <summary>The four weather widgets. Measurements are in widget units, taken from the approved design.</summary>
internal static class WeatherWidget
{
    private static WeatherView? View => WeatherSync.Forecast is { } forecast ? WeatherView.Of(forecast, DateTime.UtcNow) : null;

    private static (string Title, string Detail) Problem => WeatherSync.State switch
    {
        WeatherState.Loading => ("", ""),
        WeatherState.NoLocation => ("Location is off", "Choose a city"),
        _ => ("Not updated", "Trying again soon"),
    };

    /// <summary>Changes exactly when the widget would look different, so it isn't drawn for nothing.</summary>
    public static string Signature(WidgetKind kind, WeatherPlace? place)
    {
        if (View is not { } view) return $"{place?.Name}{Problem}";
        if (kind == WidgetKind.SunWeather) return $"{view.Sun with { Position = Math.Round(view.Sun.Position, 2) }}";
        return $"{place?.Name}{view.Now}{view.Today}{view.Hours[0]}";
    }

    public static WidgetButton ButtonAt(float height, float x, float y) =>
        WeatherSync.State == WeatherState.NoLocation && x is >= 14 and <= 164 && y >= height - 60 ? WidgetButton.Choose : WidgetButton.None;

    public static void DrawBody(Graphics.Canvas c, WidgetKind kind, float width, float height, WidgetPalette p, WeatherPlace? place, WidgetButton hover)
    {
        c.Tile(width, height, 26, p);
        var name = place?.Name ?? "My location";
        if (View is not { } view)
        {
            var (title, detail) = Problem;
            var left = kind is WidgetKind.MediumWeather or WidgetKind.LargeWeather ? 20 : 18;
            if (hover == WidgetButton.Choose) c.Bar(left - 8, height - 57, 142, 48, 12, p.Ink with { Opacity = .1 });
            c.Text(kind == WidgetKind.SunWeather ? "Sunset" : name, left, 18, 14, 600, p.Ink, maxWidth: width - 2 * left);
            c.Text(title, left, height - 51.3f, 13, 600, p.Ink);
            c.Text(detail, left, height - 34, 12, 400, p.Sub);
            return;
        }
        switch (kind)
        {
            case WidgetKind.SmallWeather:
                c.Text(name, 18, 18, 14, 600, p.Ink, maxWidth: 124);
                c.Text(WeatherView.Degrees(view.Now.Temperature), 16.5f, 36.6f, 42, 300, p.Ink, 44);
                Icon(c, view.Now, 16, 85, 22, p);
                c.Text(WeatherView.Name(view.Now.Sky, view.Now.Day), 18, 108, 13, 600, p.Ink, 17, maxWidth: 126);
                c.Text(WeatherView.Range(view.Today), 18, 125, 13, 400, p.Sub, 17);
                break;
            case WidgetKind.SunWeather: Sun(c, view.Sun, p); break;
            case WidgetKind.MediumWeather:
                Now(c, view, name, 15, width, p);
                Hours(c, view, 85, p);
                break;
            default:
                Now(c, view, name, 18, width, p);
                c.Bar(20, 107, 300, 1, 0, p.Line);
                Hours(c, view, 121, p);
                c.Bar(20, 206, 300, 1, 0, p.Line);
                for (var i = 0; i < view.Week.Count; i++) Day(c, view.Week[i], view.Week, 229 + i * 28, p);
                break;
        }
    }

    private static void Icon(Graphics.Canvas c, WeatherHour hour, float x, float y, float size, WidgetPalette p) =>
        c.Path(WeatherIcon.Path(hour.Sky, hour.Day), x, y, size, p.Ink, (float)WeatherIcon.Pen);

    private static void Now(Graphics.Canvas c, WeatherView view, string name, float y, float width, WidgetPalette p)
    {
        c.Text(name, 20, y, 14, 600, p.Ink, maxWidth: 190);
        c.Text(WeatherView.Degrees(view.Now.Temperature), 18.5f, y + 18.6f, 42, 300, p.Ink, 46);
        Icon(c, view.Now, width - 43, y, 24, p);
        c.TextRight(WeatherView.Name(view.Now.Sky, view.Now.Day), width - 20, y + 26, 12, 600, p.Ink, 16);
        c.TextRight(WeatherView.Range(view.Today), width - 20, y + 44, 12, 400, p.Sub, 16);
    }

    /// <summary>Six columns whose first and last line up with the widget's margins.</summary>
    private static void Hours(Graphics.Canvas c, WeatherView view, float y, WidgetPalette p)
    {
        for (var i = 0; i < 6; i++)
        {
            var hour = i == 0 ? view.Now : view.Hours[i - 1];
            var x = 32 + i * 55.2f;
            c.TextMiddle(i == 0 ? "Now" : LocalTime.Hour(hour.Time), x, y + 8, 12, 400, p.Sub);
            Icon(c, hour, x - 10, y + 20, 20, p);
            c.TextMiddle(WeatherView.Degrees(hour.Temperature), x, y + 52, 12, 600, p.Ink);
        }
    }

    private static void Day(Graphics.Canvas c, WeatherDay day, IReadOnlyList<WeatherDay> week, float middle, WidgetPalette p)
    {
        const float line = 18, from = 130, to = 286;
        var top = middle - line / 2;
        c.Text(LocalTime.ShortWeekday(day.Date), 20, top, 13, 600, p.Ink, line, maxWidth: 42);
        c.Path(WeatherIcon.Path(day.Sky, true), 64, middle - 9, 18, p.Ink, (float)WeatherIcon.Pen);
        c.TextRight(WeatherView.Degrees(day.Low), 120, top, 13, 400, p.Sub, line);
        c.Bar(from, middle - 2, to - from, 4, 2, p.Chip);
        var (a, b) = WeatherView.Bar(day, week);
        var start = from + (float)a * (to - from);
        var length = Math.Max(4, (float)(b - a) * (to - from));
        c.Bar(Math.Min(start, to - length), middle - 2, length, 4, 2, p.Accent);
        c.TextRight(WeatherView.Degrees(day.High), 320, top, 13, 600, p.Ink, line);
    }

    private static void Sun(Graphics.Canvas c, SunView sun, WidgetPalette p)
    {
        const float left = 18, top = 72;
        if (sun.Next is { } next)
        {
            c.Text(sun.NextIsSunset ? "Sunset" : "Sunrise", left, 18, 13, 400, p.Sub);
            c.Text(LocalTime.EventTime(next), left - 1, 35.3f, 28, 400, p.Ink, 34);
            c.Text($"{(sun.NextIsSunset ? "Sunrise" : "Sunset")} {LocalTime.EventTime(sun.Other!.Value)}", left, 126, 12, 400, p.Sub);
        }
        else
        {
            c.Text(sun.Up ? "No sunset" : "No sunrise", left, 18, 13, 400, p.Sub);
            c.Text(sun.Up ? "Light" : "Dark", left - 1, 35.3f, 28, 400, p.Ink, 34);
            c.Text("All day today", left, 126, 12, 400, p.Sub);
        }
        c.Path("M2 48C28 48 34 6 62 6C90 6 96 48 122 48", left, top, (float)SunView.Width, p.Sub with { Opacity = p.Sub.Opacity * .6 }, 2.5f, false, (float)SunView.Width);
        c.Bar(left, top + (float)SunView.Horizon - .5f, (float)SunView.Width, 1, 0, p.Line);
        var (x, y) = SunView.Point(sun.Position);
        c.Circle(left + (float)x, top + (float)y, 7, sun.Up ? p.Accent : p.Sub);
    }
}
