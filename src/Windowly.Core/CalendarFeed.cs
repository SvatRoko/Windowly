using System.Globalization;

namespace Windowly.Core;

/// <summary>One event in this PC's time. All-day events run from midnight to midnight.</summary>
public sealed record CalendarEvent(string Title, DateTime Start, DateTime End, bool AllDay);

/// <summary>
/// Reads the iCalendar format (RFC 5545) that Google and others share calendars in, including
/// repeating events, their exceptions, and the time zones described inside the file.
/// </summary>
public sealed class CalendarFeed
{
    public string Name { get; private init; } = "";
    public IReadOnlyList<CalendarEvent> Events { get; private init; } = [];

    private sealed record Property(string Name, Dictionary<string, string> Options, string Value);

    private sealed class Part(string kind)
    {
        public string Kind => kind;
        public List<Property> Properties { get; } = [];
        public List<Part> Children { get; } = [];
        public Property? this[string name] => Properties.Find(p => p.Name == name);
    }

    /// <summary>A moment as written in the file: a date, a UTC time, or a wall-clock time in some zone.</summary>
    private readonly record struct Moment(DateTime Wall, bool IsDate, bool IsUtc, string? Zone);

    /// <exception cref="FormatException">The text isn't a calendar.</exception>
    public static CalendarFeed Read(string text, DateTime from, DateTime to, TimeZoneInfo? local = null)
    {
        local ??= TimeZoneInfo.Local;
        var root = Parse(text);
        var zones = root.Children.Where(c => c.Kind == "VTIMEZONE" && c["TZID"] is not null)
            .GroupBy(c => c["TZID"]!.Value).ToDictionary(g => g.Key, g => new Zone(g.First()));
        var events = new List<CalendarEvent>();
        foreach (var series in root.Children.Where(c => c.Kind == "VEVENT" && c["DTSTART"] is not null).GroupBy(c => c["UID"]?.Value ?? Guid.NewGuid().ToString()))
        {
            // Changed occurrences of a repeating event are listed separately and replace the original.
            var replaced = series.Where(e => e["RECURRENCE-ID"] is not null).Select(e => Instant(Read(e["RECURRENCE-ID"]!)[0])).ToHashSet();
            foreach (var e in series)
            {
                try { AddEvent(e, e["RECURRENCE-ID"] is null ? replaced : []); }
                catch (Exception x) when (x is FormatException or ArgumentException or OverflowException) { } // one odd event must not hide the rest
            }
        }
        return new() { Name = Unescape(root["X-WR-CALNAME"]?.Value ?? ""), Events = events.OrderBy(e => e.Start).ThenBy(e => e.Title).ToArray() };

        void AddEvent(Part e, HashSet<DateTime> skip)
        {
            if (e["STATUS"]?.Value.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase) == true) return;
            var start = Read(e["DTSTART"]!)[0];
            var length = e["DTEND"] is { } end ? Instant(Read(end)[0]) - Instant(start)
                : e["DURATION"] is { } duration ? Duration(duration.Value)
                : start.IsDate ? TimeSpan.FromDays(1) : TimeSpan.Zero;
            if (length < TimeSpan.Zero) length = TimeSpan.Zero;
            var title = Unescape(e["SUMMARY"]?.Value ?? "").Trim();
            if (title.Length == 0) title = "Busy";

            foreach (var x in e.Properties.Where(p => p.Name == "EXDATE").SelectMany(Read)) skip = [.. skip, Instant(x)];
            // Two days of slack cover any difference between the event's zone and this PC's.
            DateTime early = from - length - TimeSpan.FromDays(2), late = to + TimeSpan.FromDays(2);
            var times = e["RRULE"] is { } rule
                ? Recurrence.Parse(rule.Value).Occurrences(start.Wall, early, late, wall => Instant(start with { Wall = wall }))
                : [start.Wall];
            var moments = times.Select(t => start with { Wall = t }).Concat(e.Properties.Where(p => p.Name == "RDATE").SelectMany(Read));
            foreach (var instant in moments.Select(Instant).Distinct())
            {
                if (skip.Contains(instant)) continue;
                var begins = start.IsDate ? instant : TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(instant, DateTimeKind.Utc), local);
                var ends = start.IsDate ? instant + length : TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(instant + length, DateTimeKind.Utc), local);
                if (begins < to && (ends > from || begins >= from))
                    events.Add(new(title, DateTime.SpecifyKind(begins, DateTimeKind.Unspecified), DateTime.SpecifyKind(ends, DateTimeKind.Unspecified), start.IsDate));
            }
        }

        // UTC for times; dates have no zone and stay as they are.
        DateTime Instant(Moment m)
        {
            if (m.IsDate || m.IsUtc) return m.Wall;
            if (m.Zone is not null && zones.TryGetValue(m.Zone, out var zone)) return m.Wall - zone.OffsetAt(m.Wall);
            var known = m.Zone is not null && TimeZoneInfo.TryFindSystemTimeZoneById(m.Zone, out var system) ? system : local;
            return m.Wall - known.GetUtcOffset(DateTime.SpecifyKind(m.Wall, DateTimeKind.Unspecified));
        }
    }

    private static Part Parse(string text)
    {
        if (!text.AsSpan().TrimStart("\uFEFF \r\n\t").StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase)) throw new FormatException("This isn't a calendar.");
        var root = new Part("");
        var open = new Stack<Part>([root]);
        foreach (var line in Unfold(text))
        {
            if (Split(line) is not { } p) continue;
            if (p.Name == "BEGIN")
            {
                var part = new Part(p.Value.ToUpperInvariant());
                open.Peek().Children.Add(part);
                open.Push(part);
            }
            else if (p.Name == "END") { if (open.Count > 1) open.Pop(); }
            else open.Peek().Properties.Add(p);
        }
        return root.Children.FirstOrDefault() ?? root;
    }

    /// <summary>Long lines are broken up in the file; a leading space marks a continuation.</summary>
    private static IEnumerable<string> Unfold(string text)
    {
        using var reader = new StringReader(text);
        string? line = null;
        while (reader.ReadLine() is { } next)
        {
            if (next.Length > 0 && next[0] is ' ' or '\t') { line += next[1..]; continue; }
            if (line is not null) yield return line;
            line = next;
        }
        if (line is not null) yield return line;
    }

    private static Property? Split(string line)
    {
        var quoted = false;
        var colon = -1;
        for (var i = 0; i < line.Length && colon < 0; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == ':' && !quoted) colon = i;
        }
        if (colon <= 0) return null;
        var head = line[..colon].Split(';');
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var option in head.Skip(1))
            if (option.IndexOf('=') is > 0 and var at) options[option[..at]] = option[(at + 1)..].Trim('"');
        return new(head[0].ToUpperInvariant(), options, line[(colon + 1)..]);
    }

    private static Moment[] Read(Property p)
    {
        p.Options.TryGetValue("TZID", out var zone);
        return p.Value.Split(',').Select(v => ParseMoment(v.Trim().Split('/')[0], zone)).ToArray();
    }

    private static Moment ParseMoment(string text, string? zone)
    {
        if (text.Length == 8) return new(DateTime.ParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture), true, false, null);
        var utc = text.EndsWith('Z');
        return new(DateTime.ParseExact(utc ? text[..^1] : text, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture), false, utc, utc ? null : zone);
    }

    private static TimeSpan Duration(string text)
    {
        var total = TimeSpan.Zero;
        var number = 0;
        foreach (var c in text)
        {
            if (char.IsAsciiDigit(c)) { number = number * 10 + c - '0'; continue; }
            total += c switch
            {
                'W' => TimeSpan.FromDays(7 * number),
                'D' => TimeSpan.FromDays(number),
                'H' => TimeSpan.FromHours(number),
                'M' => TimeSpan.FromMinutes(number),
                'S' => TimeSpan.FromSeconds(number),
                _ => TimeSpan.Zero,
            };
            number = 0;
        }
        return text.StartsWith('-') ? -total : total;
    }

    private static string Unescape(string text)
    {
        if (!text.Contains('\\')) return text;
        var result = new System.Text.StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\' || i + 1 == text.Length) { result.Append(text[i]); continue; }
            var next = text[++i];
            result.Append(next is 'n' or 'N' ? ' ' : next);
        }
        return result.ToString();
    }

    /// <summary>A time zone as the file describes it: standard and summer time, each with its yearly switch.</summary>
    private sealed class Zone(Part source)
    {
        private readonly Dictionary<int, List<(DateTime Wall, TimeSpan Offset)>> _years = [];

        public TimeSpan OffsetAt(DateTime wall)
        {
            if (!_years.TryGetValue(wall.Year, out var switches))
            {
                switches = [];
                foreach (var part in source.Children)
                {
                    if (part["DTSTART"] is not { } start || part["TZOFFSETTO"] is not { } to) continue;
                    var first = Read(start)[0].Wall;
                    var offset = Offset(to.Value);
                    if (first.Year <= wall.Year) switches.Add((first, offset));
                    if (part["RRULE"] is { } rule)
                        foreach (var t in Recurrence.Parse(rule.Value).Occurrences(first, new(Math.Max(1, wall.Year - 1), 1, 1), new(Math.Min(9998, wall.Year) + 1, 1, 1), w => w)) switches.Add((t, offset));
                    foreach (var t in part.Properties.Where(p => p.Name == "RDATE").SelectMany(Read)) switches.Add((t.Wall, offset));
                }
                switches.Sort((a, b) => a.Wall.CompareTo(b.Wall));
                _years[wall.Year] = switches;
            }
            var last = switches.FindLast(s => s.Wall <= wall);
            if (last != default) return last.Offset;
            return source.Children.Select(c => c["TZOFFSETFROM"]).FirstOrDefault(p => p is not null) is { } before ? Offset(before.Value) : TimeSpan.Zero;
        }

        private static TimeSpan Offset(string text)
        {
            var digits = text.TrimStart('+', '-').PadRight(6, '0');
            var value = new TimeSpan(int.Parse(digits[..2]), int.Parse(digits[2..4]), int.Parse(digits[4..6]));
            return text.StartsWith('-') ? -value : value;
        }
    }
}

/// <summary>A repeat rule such as "every second Tuesday of the month".</summary>
public sealed record Recurrence
{
    private enum Pace { Daily, Weekly, Monthly, Yearly }

    private Pace Every { get; init; }
    private int Interval { get; init; } = 1;
    private int? Count { get; init; }
    private DateTime? Until { get; init; }
    private (int Nth, DayOfWeek Day)[] Days { get; init; } = [];
    private int[] MonthDays { get; init; } = [];
    private int[] Months { get; init; } = [];
    private int[] Positions { get; init; } = [];
    private DayOfWeek WeekStart { get; init; } = DayOfWeek.Monday;

    public static Recurrence Parse(string text)
    {
        var rule = new Recurrence();
        foreach (var part in text.Split(';'))
        {
            if (part.IndexOf('=') is not (> 0 and var at)) continue;
            var value = part[(at + 1)..].Trim().ToUpperInvariant();
            rule = part[..at].Trim().ToUpperInvariant() switch
            {
                "FREQ" => rule with { Every = value switch { "DAILY" => Pace.Daily, "WEEKLY" => Pace.Weekly, "MONTHLY" => Pace.Monthly, "YEARLY" => Pace.Yearly, _ => throw new FormatException("Unknown repeat rule") } },
                "INTERVAL" => rule with { Interval = Math.Max(1, int.Parse(value)) },
                "COUNT" => rule with { Count = int.Parse(value) },
                "UNTIL" => rule with { Until = value.Length == 8 ? DateTime.ParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture).AddDays(1).AddTicks(-1) : DateTime.ParseExact(value.TrimEnd('Z'), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture) },
                "BYDAY" => rule with { Days = value.Split(',').Select(d => (d.Length > 2 ? int.Parse(d[..^2]) : 0, Day(d[^2..]))).ToArray() },
                "BYMONTHDAY" => rule with { MonthDays = Numbers(value) },
                "BYMONTH" => rule with { Months = Numbers(value) },
                "BYSETPOS" => rule with { Positions = Numbers(value) },
                "WKST" => rule with { WeekStart = Day(value) },
                _ => rule,
            };
        }
        return rule;

        static int[] Numbers(string value) => value.Split(',').Select(int.Parse).ToArray();
        static DayOfWeek Day(string name) => name switch
        {
            "MO" => DayOfWeek.Monday, "TU" => DayOfWeek.Tuesday, "WE" => DayOfWeek.Wednesday, "TH" => DayOfWeek.Thursday,
            "FR" => DayOfWeek.Friday, "SA" => DayOfWeek.Saturday, "SU" => DayOfWeek.Sunday, _ => throw new FormatException("Unknown weekday"),
        };
    }

    /// <summary>Wall-clock times between two moments. toInstant turns one into the scale the end date uses.</summary>
    public IEnumerable<DateTime> Occurrences(DateTime start, DateTime from, DateTime to, Func<DateTime, DateTime> toInstant)
    {
        // Without a count, old series can jump straight to the time of interest.
        long period = 0;
        if (Count is null && from > start)
        {
            var passed = Every switch
            {
                Pace.Daily => (long)(from - start).TotalDays,
                Pace.Weekly => (long)(from - start).TotalDays / 7,
                Pace.Monthly => (from.Year - start.Year) * 12L + from.Month - start.Month,
                _ => from.Year - start.Year,
            };
            period = Math.Max(0, passed / Interval - 1);
        }
        var found = 0;
        for (var guard = 0; guard < 50_000; guard++, period++)
        {
            var (days, begins) = Period(start, period * Interval);
            if (begins > to) yield break;
            foreach (var day in days)
            {
                var time = day + start.TimeOfDay;
                if (time < start) continue;
                if (Until is { } until && toInstant(time) > until) yield break;
                if (Count is { } count && ++found > count) yield break;
                if (time > to) yield break;
                if (time >= from) yield return time;
            }
        }
    }

    private (List<DateTime> Days, DateTime Begins) Period(DateTime start, long offset)
    {
        var days = new List<DateTime>();
        DateTime begins;
        switch (Every)
        {
            case Pace.Daily:
                begins = start.Date.AddDays(offset);
                if (InMonths(begins) && (MonthDays.Length == 0 || OnMonthDay(begins)) && (Days.Length == 0 || Days.Any(d => d.Day == begins.DayOfWeek))) days.Add(begins);
                break;
            case Pace.Weekly:
                begins = start.Date.AddDays(-(((int)start.DayOfWeek - (int)WeekStart + 7) % 7) + offset * 7);
                for (var i = 0; i < 7; i++)
                {
                    var day = begins.AddDays(i);
                    if (InMonths(day) && (Days.Length == 0 ? day.DayOfWeek == start.DayOfWeek : Days.Any(d => d.Day == day.DayOfWeek))) days.Add(day);
                }
                break;
            case Pace.Monthly:
                begins = new DateTime(start.Year, start.Month, 1).AddMonths((int)offset);
                if (InMonths(begins)) days.AddRange(InSpan(begins, begins.AddMonths(1), start.Day));
                break;
            default:
                begins = new DateTime(start.Year + (int)offset, 1, 1);
                if (Months.Length == 0 && Days.Length > 0 && MonthDays.Length == 0) days.AddRange(InSpan(begins, begins.AddYears(1), 0));
                else
                    foreach (var month in Months.Length > 0 ? Months.Order() : (IEnumerable<int>)[start.Month])
                        days.AddRange(InSpan(new(begins.Year, month, 1), new DateTime(begins.Year, month, 1).AddMonths(1), start.Day));
                break;
        }
        if (Positions.Length > 0)
            days = Positions.Select(p => p > 0 ? p - 1 : days.Count + p).Where(i => i >= 0 && i < days.Count).Distinct().Order().Select(i => days[i]).ToList();
        return (days, begins);
    }

    /// <summary>The chosen days of a month or year, by weekday, by number, or simply the starting day.</summary>
    private IEnumerable<DateTime> InSpan(DateTime first, DateTime end, int startDay)
    {
        for (var day = first; day < end; day = day.AddDays(1))
        {
            if (Days.Length == 0 && MonthDays.Length == 0) { if (day.Day == startDay) yield return day; continue; }
            if (MonthDays.Length > 0 && !OnMonthDay(day)) continue;
            if (Days.Length > 0)
            {
                int nth = (day - first).Days / 7 + 1, fromEnd = -((end - day).Days - 1) / 7 - 1;
                if (!Days.Any(d => d.Day == day.DayOfWeek && (d.Nth == 0 || d.Nth == nth || d.Nth == fromEnd))) continue;
            }
            yield return day;
        }
    }

    private bool InMonths(DateTime day) => Months.Length == 0 || Months.Contains(day.Month);
    private bool OnMonthDay(DateTime day) => MonthDays.Contains(day.Day) || MonthDays.Contains(day.Day - DateTime.DaysInMonth(day.Year, day.Month) - 1);
}

/// <summary>Picks what matters now out of all events.</summary>
public static class Agenda
{
    /// <summary>
    /// The next events that aren't over. On each day timed events come first, so a birthday or
    /// holiday doesn't hide the next appointment.
    /// </summary>
    public static IReadOnlyList<CalendarEvent> Next(IEnumerable<CalendarEvent> events, DateTime now, int count) =>
        events.Where(e => e.End > now || e.Start >= now).OrderBy(e => Day(e, now)).ThenBy(e => e.AllDay).ThenBy(e => e.Start).ThenBy(e => e.Title).Take(count).ToArray();

    /// <summary>The day an event is shown under; one that already started belongs to today.</summary>
    public static DateTime Day(CalendarEvent e, DateTime now) => e.Start.Date < now.Date ? now.Date : e.Start.Date;

    /// <summary>The weeks of a month as rows of seven days, with null outside the month.</summary>
    public static IReadOnlyList<DateTime?[]> Month(DateTime day, DayOfWeek weekStart)
    {
        var first = new DateTime(day.Year, day.Month, 1);
        var lead = ((int)first.DayOfWeek - (int)weekStart + 7) % 7;
        var count = DateTime.DaysInMonth(day.Year, day.Month);
        return Enumerable.Range(0, (lead + count + 6) / 7).Select(week => Enumerable.Range(week * 7 - lead + 1, 7)
            .Select(n => n >= 1 && n <= count ? (DateTime?)first.AddDays(n - 1) : null).ToArray()).ToArray();
    }
}
