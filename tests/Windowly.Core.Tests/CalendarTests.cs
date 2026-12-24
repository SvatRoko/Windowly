using System.Text;
using Windowly.Core;

namespace Windowly.Core.Tests;

public class CalendarTests
{
    private static readonly TimeZoneInfo Bratislava = TimeZoneInfo.FindSystemTimeZoneById("Central Europe Standard Time");

    private const string NewYork = """
        BEGIN:VTIMEZONE
        TZID:America/New_York
        BEGIN:DAYLIGHT
        TZOFFSETFROM:-0500
        TZOFFSETTO:-0400
        DTSTART:19700308T020000
        RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=2SU
        END:DAYLIGHT
        BEGIN:STANDARD
        TZOFFSETFROM:-0400
        TZOFFSETTO:-0500
        DTSTART:19701101T020000
        RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=1SU
        END:STANDARD
        END:VTIMEZONE

        """;

    private static IReadOnlyList<CalendarEvent> Read(string body, string from = "2026-12-01", string to = "2027-02-01") =>
        CalendarFeed.Read("BEGIN:VCALENDAR\r\nX-WR-CALNAME:Home\r\n" + body.ReplaceLineEndings("\r\n") + "\r\nEND:VCALENDAR", DateTime.Parse(from), DateTime.Parse(to), Bratislava).Events;

    private static string Event(string lines, string uid = "1") => $"BEGIN:VEVENT\nUID:{uid}\nSUMMARY:Test\n{lines}\nEND:VEVENT\n";

    private static string Starts(IEnumerable<CalendarEvent> events) => string.Join(" ", events.Select(e => e.Start.ToString("MM-dd'T'HH:mm")));

    [Fact]
    public void Utc_times_become_local()
    {
        var e = Assert.Single(Read(Event("DTSTART:20261224T170000Z\nDTEND:20261224T190000Z")));
        Assert.Equal((new DateTime(2026, 12, 24, 18, 0, 0), new DateTime(2026, 12, 24, 20, 0, 0), false), (e.Start, e.End, e.AllDay));
    }

    [Fact]
    public void All_day_events_keep_their_date()
    {
        var e = Assert.Single(Read(Event("DTSTART;VALUE=DATE:20261225\nDTEND;VALUE=DATE:20261227")));
        Assert.Equal((new DateTime(2026, 12, 25), new DateTime(2026, 12, 27), true), (e.Start, e.End, e.AllDay));
    }

    [Fact]
    public void Foreign_zone_follows_its_own_summer_time()
    {
        // New York changes on 8 March 2026, Bratislava on 29 March; in between the gap is five hours.
        var e = Read(NewYork + Event("DTSTART;TZID=America/New_York:20260302T090000\nDTEND;TZID=America/New_York:20260302T100000\nRRULE:FREQ=WEEKLY"), "2026-03-01", "2026-04-08");
        Assert.Equal("03-02T15:00 03-09T14:00 03-16T14:00 03-23T14:00 03-30T15:00 04-06T15:00", Starts(e));
    }

    [Theory]
    [InlineData("20200101T080000", "FREQ=DAILY;INTERVAL=10", "12-05T08:00 12-15T08:00 12-25T08:00 01-04T08:00 01-14T08:00 01-24T08:00")]
    [InlineData("20261201T080000", "FREQ=DAILY;COUNT=3", "12-01T08:00 12-02T08:00 12-03T08:00")]
    [InlineData("20261130T080000", "FREQ=WEEKLY;BYDAY=MO,TH;UNTIL=20261210T230000Z", "12-03T08:00 12-07T08:00 12-10T08:00")]
    [InlineData("20260106T080000", "FREQ=WEEKLY;INTERVAL=2;BYDAY=TU", "12-08T08:00 12-22T08:00 01-05T08:00 01-19T08:00")]
    [InlineData("20260113T080000", "FREQ=MONTHLY;BYDAY=2TU", "12-08T08:00 01-12T08:00")]
    [InlineData("20260130T080000", "FREQ=MONTHLY;BYDAY=-1FR", "12-25T08:00 01-29T08:00")]
    [InlineData("20260131T080000", "FREQ=MONTHLY", "12-31T08:00 01-31T08:00")]
    [InlineData("20260131T080000", "FREQ=MONTHLY;BYMONTHDAY=-1", "12-31T08:00 01-31T08:00")]
    [InlineData("20260130T080000", "FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1", "12-31T08:00 01-29T08:00")]
    [InlineData("19900115T080000", "FREQ=YEARLY", "01-15T08:00")]
    [InlineData("20201126T080000", "FREQ=YEARLY;BYMONTH=12;BYDAY=4TH", "12-24T08:00")]
    public void Repeat_rules(string start, string rule, string expected) =>
        Assert.Equal(expected, Starts(Read(Event($"DTSTART:{start}\nDURATION:PT1H\nRRULE:{rule}"))));

    [Fact]
    public void Removed_moved_and_cancelled_occurrences()
    {
        var series = Event("DTSTART:20261201T080000Z\nDTEND:20261201T090000Z\nRRULE:FREQ=DAILY;COUNT=5\nEXDATE:20261202T080000Z");
        var moved = Event("DTSTART:20261203T150000Z\nDTEND:20261203T160000Z\nRECURRENCE-ID:20261203T080000Z");
        var cancelled = Event("DTSTART:20261204T080000Z\nRECURRENCE-ID:20261204T080000Z\nSTATUS:CANCELLED");
        Assert.Equal("12-01T09:00 12-03T16:00 12-05T09:00", Starts(Read(series + moved + cancelled)));
    }

    [Fact]
    public void Long_event_that_began_earlier_is_included() =>
        Assert.Single(Read(Event("DTSTART;VALUE=DATE:20261120\nDTEND;VALUE=DATE:20261220")));

    [Fact]
    public void Folded_and_escaped_titles_are_restored()
    {
        var e = Assert.Single(Read("BEGIN:VEVENT\nUID:9\nDTSTART:20261224T170000Z\nSUMMARY:Dinner\\, wi\n th Eva\\; at 8\nEND:VEVENT"));
        Assert.Equal("Dinner, with Eva; at 8", e.Title);
    }

    [Fact]
    public void One_bad_event_does_not_hide_others() =>
        Assert.Single(Read(Event("DTSTART:nonsense", "a") + Event("DTSTART:20261224T170000Z\nRRULE:FREQ=SOMETIMES", "b") + Event("DTSTART:20261224T170000Z", "c")));

    [Fact]
    public void Web_page_is_not_a_calendar() =>
        Assert.Throws<FormatException>(() => CalendarFeed.Read("<html>Sign in</html>", DateTime.MinValue, DateTime.MaxValue));

    [Fact]
    public void Agenda_prefers_appointments_over_all_day_events()
    {
        DateTime day = new(2026, 12, 24), now = day.AddHours(12);
        CalendarEvent[] events =
        [
            new("Holiday", day, day.AddDays(1), true), new("Over", day.AddHours(8), day.AddHours(9), false),
            new("Now", day.AddHours(11), day.AddHours(13), false), new("Dinner", day.AddHours(18), day.AddHours(20), false),
            new("Tomorrow", day.AddDays(1).AddHours(9), day.AddDays(1).AddHours(10), false),
        ];
        Assert.Equal("Now Dinner Holiday Tomorrow", string.Join(" ", Agenda.Next(events, now, 9).Select(e => e.Title)));
    }

    [Theory]
    [InlineData(2026, 12, DayOfWeek.Monday, 5, 1)]
    [InlineData(2026, 12, DayOfWeek.Sunday, 5, 2)]
    [InlineData(2027, 2, DayOfWeek.Monday, 4, 0)]
    [InlineData(2026, 8, DayOfWeek.Monday, 6, 5)]
    public void Month_grid(int year, int month, DayOfWeek first, int weeks, int lead)
    {
        var grid = Agenda.Month(new(year, month, 9), first);
        Assert.Equal(weeks, grid.Count);
        Assert.Equal(lead, Array.FindIndex(grid[0], d => d is not null));
        Assert.Equal(DateTime.DaysInMonth(year, month), grid.Sum(w => w.Count(d => d is not null)));
        Assert.All(grid, w => Assert.All(w.Select((d, i) => (d, i)).Where(x => x.d is not null), x => Assert.Equal((DayOfWeek)(((int)first + x.i) % 7), x.d!.Value.DayOfWeek)));
    }
}

public class SecretTests
{
    [Fact]
    public void Encrypts_and_reads_back()
    {
        const string link = "https://example.com/private-key/basic.ics";
        var stored = Secret.Protect(link);
        Assert.DoesNotContain("example", Encoding.Latin1.GetString(Convert.FromBase64String(stored)));
        Assert.Equal(link, Secret.Reveal(stored));
        Assert.Null(Secret.Reveal("not encrypted"));
        Assert.Null(Secret.Reveal("AAAA"));
    }

    [Fact]
    public void Web_errors_never_show_the_address()
    {
        var e = Assert.Throws<WebException>(() => Web.Get("https://secret-name.invalid/private"));
        Assert.DoesNotContain("secret-name", e.ToString());
        Assert.Throws<WebException>(() => Web.Get("http://example.com/"));
    }
}

public class NoteTests
{
    [Fact]
    public void Ticking_changes_one_line_and_back()
    {
        const string text = "Call Mom\nBuy bread\n\nWrap gifts";
        var ticked = Note.Toggle(text, 1);
        Assert.Equal("Call Mom\n[x] Buy bread\n\nWrap gifts", ticked);
        Assert.Equal([(0, "Call Mom", false), (1, "Buy bread", true), (3, "Wrap gifts", false)], Note.Entries(ticked).Select(e => (e.Line, e.Text, e.Done)));
        Assert.Equal(text, Note.Toggle(ticked, 1));
        Assert.Equal(text, Note.Toggle(text, 99));
    }

    [Fact]
    public void Editing_keeps_ticks_on_unchanged_lines()
    {
        const string before = "[x] Call Mom\nBuy bread\n[x] Wrap gifts";
        Assert.Equal("Call Mom\nBuy bread\nWrap gifts", Note.Plain(before));
        Assert.Equal("New first\n[x] Call Mom\nBuy bread and milk\nWrap all gifts", Note.KeepTicks("New first\nCall Mom\nBuy bread and milk\nWrap all gifts", before));
    }

    [Fact]
    public void Too_many_entries_show_open_ones_and_a_count()
    {
        var (shown, more) = Note.Fit("[x] a\nb\nc\nd\ne", 3);
        Assert.Equal(["b", "c"], shown.Select(s => s.Text));
        Assert.Equal(3, more);
        Assert.Equal((3, 0), (Note.Fit("a\nb\nc", 3).Shown.Count, Note.Fit("a\nb\nc", 3).More));
    }
}

public class SharedSettingsTests
{
    [Fact]
    public void Simultaneous_changes_are_all_kept()
    {
        var dir = Directory.CreateTempSubdirectory("windowly-tests-").FullName;
        var path = Path.Combine(dir, "settings.json");
        new SettingsStore(path).Save(new() { Widgets = new() { Items = [new() { Id = "n", Kind = WidgetKind.SmallNote }] } });
        Parallel.For(0, 40, new() { MaxDegreeOfParallelism = 8 }, i => new SettingsStore(path).Update(s => s with { Widgets = s.Widgets.Edit("n", n => n with { Text = n.Text + i + "\n" }) }));
        Assert.True(new SettingsStore(path).TryLoad(out var after));
        Assert.Equal(40, Note.Entries(after.Widgets.Items[0].Text).Count);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Locked_file_is_never_replaced()
    {
        var dir = Directory.CreateTempSubdirectory("windowly-tests-").FullName;
        var path = Path.Combine(dir, "settings.json");
        var store = new SettingsStore(path);
        store.Save(new() { Widgets = new() { Items = [new() { Id = "n", Kind = WidgetKind.SmallNote, Text = "precious" }] } });
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(() => store.Update(s => s with { StartAtSignIn = false }));
        Assert.Contains("precious", File.ReadAllText(path));
        Directory.Delete(dir, true);
    }
}
