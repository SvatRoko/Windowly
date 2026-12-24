using Windowly.Core;

namespace Windowly.Agent.Widgets;

/// <summary>The four calendars. Measurements are in widget units, taken from the approved design.</summary>
internal static class CalendarWidget
{
    private readonly record struct Line(string Title, string When, bool Soon);

    private static int Count(WidgetKind kind) => kind switch { WidgetKind.MonthCalendar => 0, WidgetKind.LargeCalendar => 2, _ => 1 };

    private static Line[] Lines(WidgetKind kind, DateTime now)
    {
        if (Count(kind) == 0) return [];
        switch (CalendarSync.State)
        {
            case CalendarState.NotLinked: return [new("Add your calendar", "Opens Studio", true)];
            case CalendarState.Loading: return [];
            case CalendarState.Failed: return [new("Not updated", "Trying again soon", false)];
        }
        var next = Agenda.Next(CalendarSync.Events, now, Count(kind));
        return next.Count == 0 ? [new("Nothing planned", "", false)]
            : next.Select(e => new Line(e.Title, When(e, now), Agenda.Day(e, now) == now.Date)).ToArray();
    }

    /// <summary>Changes exactly when the widget would look different, so it isn't drawn for nothing.</summary>
    public static string Signature(WidgetKind kind, DateTime now) => $"{now:yyyyMMdd}{string.Join("|", Lines(kind, now))}";

    private static string When(CalendarEvent e, DateTime now)
    {
        var day = Agenda.Day(e, now);
        var name = (day - now.Date).Days switch { 0 => "", 1 => "Tomorrow", < 7 => LocalTime.Weekday(day), _ => LocalTime.Date(day) };
        if (e.AllDay) return name.Length == 0 ? "All day" : name;
        if (name.Length > 0) return $"{name}, {LocalTime.EventTime(e.Start)}";
        var ends = e.End.Date == e.Start.Date || e.End < e.Start.AddHours(24);
        return e.End > e.Start && ends ? $"{LocalTime.EventTime(e.Start)} to {LocalTime.EventTime(e.End)}" : LocalTime.EventTime(e.Start);
    }

    public static WidgetButton ButtonAt(WidgetKind kind, float height, float x, float y) =>
        CalendarSync.State == CalendarState.NotLinked && Count(kind) > 0 && x is >= 14 and <= 164 && y >= height - 60 ? WidgetButton.Choose : WidgetButton.None;

    public static void DrawBody(Graphics.Canvas c, WidgetKind kind, float width, float height, WidgetPalette p, DateTime now, DayOfWeek weekStart, WidgetButton hover)
    {
        c.Tile(width, height, 26, p);
        var lines = Lines(kind, now);
        if (hover == WidgetButton.Choose) c.Bar(kind == WidgetKind.LargeCalendar ? 18 : 10, height - 57, 142, 48, 12, p.Ink with { Opacity = .1 });
        switch (kind)
        {
            case WidgetKind.DayCalendar:
                c.Text(LocalTime.Weekday(now), 18, 18, 14, 600, p.Accent, maxWidth: 124);
                c.Text(now.Day.ToString(), 17, 36.6f, 46, 300, p.Ink, 50);
                foreach (var line in lines)
                {
                    c.Text(line.Title, 18, 108.7f, 13, 600, p.Ink, maxWidth: 126);
                    c.Text(line.When, 18, 126, 12, 400, p.Sub, maxWidth: 126);
                }
                break;
            case WidgetKind.MonthCalendar:
                c.Text(LocalTime.Month(now, false), 18, 13, 13, 600, p.Accent, 18);
                Month(c, 12, 31, 136, 120, 11, 18, now, weekStart, p);
                break;
            case WidgetKind.MediumCalendar:
                c.Text(LocalTime.Weekday(now), 20, 16, 14, 600, p.Accent, maxWidth: 140);
                c.Text(now.Day.ToString(), 19.3f, 34.6f, 34, 300, p.Ink, 38);
                Entries(c, lines, 20, 113, 143, 0, p);
                Month(c, 177, 13, 150, 134, 11, 19, now, weekStart, p);
                break;
            default:
                c.Text(LocalTime.Month(now, false), 28, 18, 18, 600, p.Accent);
                Month(c, 18, 46, 304, 211, 14, 28, now, weekStart, p);
                c.Bar(18, 278.5f, 304, 1, 0, p.Line);
                Entries(c, lines, 28, 291, lines.Length > 1 ? 137 : 284, 147, p);
                break;
        }
    }

    private static void Entries(Graphics.Canvas c, Line[] lines, float x, float y, float width, float step, WidgetPalette p)
    {
        foreach (var line in lines)
        {
            var single = line.When.Length == 0;
            c.Bar(x, y + 1.5f, 4, 28, 2, line.Soon ? p.Accent : p.Sub);
            c.Text(line.Title, x + 13, single ? y + 7.5f : y, 13, 600, p.Ink, 16, maxWidth: width - 13);
            if (!single) c.Text(line.When, x + 13, y + 16, 12, 400, p.Sub, 15, maxWidth: width - 13);
            x += step;
        }
    }

    private static void Month(Graphics.Canvas c, float x, float y, float width, float height, float size, float dot, DateTime now, DayOfWeek weekStart, WidgetPalette p)
    {
        var weeks = Agenda.Month(now, weekStart);
        float column = width / 7, row = height / (weeks.Count + 1);
        for (var i = 0; i < 7; i++)
            c.TextMiddle(LocalTime.WeekdayLetter((DayOfWeek)(((int)weekStart + i) % 7)), x + column * (i + .5f), y + row / 2, size, 400, p.Sub);
        for (var w = 0; w < weeks.Count; w++)
            for (var i = 0; i < 7; i++)
            {
                if (weeks[w][i] is not { } day) continue;
                float cx = x + column * (i + .5f), cy = y + row * (w + 1.5f);
                var today = day == now.Date;
                if (today) c.Circle(cx, cy, dot / 2, p.Accent);
                c.TextMiddle(day.Day.ToString(), cx, cy, size, today ? 700 : 400, today ? p.OnAccent : p.Ink);
            }
    }
}
