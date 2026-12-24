using Windowly.Core;

namespace Windowly.Agent.Widgets;

internal enum CalendarState { NotLinked, Loading, Ready, Failed }

/// <summary>
/// Keeps the linked calendars' events in memory. Google offers no way to be told about changes in a
/// private link, so it looks every 15 minutes, off the main thread. Nothing is written to disk.
/// </summary>
internal static class CalendarSync
{
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(15);

    private static string _links = "";
    private static DateTime _nextTry;
    private static int _round, _failures;
    private static volatile IReadOnlyList<CalendarEvent> _events = [];

    public static IReadOnlyList<CalendarEvent> Events => _events;
    public static CalendarState State { get; private set; } = CalendarState.NotLinked;

    /// <summary>Called each minute and on every settings change; only downloads when it is time to.</summary>
    /// <param name="changed">Called on another thread when there is something new to show.</param>
    public static void Update(IReadOnlyList<CalendarLink> calendars, Action changed)
    {
        var links = string.Join("\n", calendars.Select(c => c.Secret));
        if (links != _links)
        {
            _links = links;
            _events = [];
            (_nextTry, _failures) = (default, 0);
            State = links.Length == 0 ? CalendarState.NotLinked : CalendarState.Loading;
            Interlocked.Increment(ref _round);
        }
        if (links.Length == 0 || DateTime.UtcNow < _nextTry) return;
        _nextTry = DateTime.UtcNow + Pause;
        var round = _round;
        _ = Task.Run(() =>
        {
            var (events, failure) = Load(calendars);
            if (round != Volatile.Read(ref _round)) return; // the links changed meanwhile
            if (failure is null) _failures = 0;
            else
            {
                // Often the network isn't up yet, as right after sign-in, so try again soon at first.
                if (_failures++ is 0 or 5) Log.Write($"Calendar not updated: {failure}");
                _nextTry = DateTime.UtcNow + TimeSpan.FromSeconds(_failures <= 5 ? 50 : 290);
            }
            // After a failure the last known events stay; they are far more useful than none.
            if (events is not null) _events = events;
            State = events is not null || State == CalendarState.Ready ? CalendarState.Ready : CalendarState.Failed;
            changed();
            GC.Collect(2, GCCollectionMode.Aggressive, true, true); // a whole calendar is large, its next events are not
        });
    }

    public static void Hurry() => _nextTry = default;

    private static (IReadOnlyList<CalendarEvent>? Events, string? Failure) Load(IReadOnlyList<CalendarLink> calendars)
    {
        try
        {
            var today = DateTime.Today;
            var all = new List<CalendarEvent>();
            foreach (var calendar in calendars)
            {
                var link = Secret.Reveal(calendar.Secret) ?? throw new InvalidOperationException("The saved link can't be read by this Windows account.");
                // Test runs may read a sample file instead of a real calendar.
                var bytes = AppPaths.IsIsolated && File.Exists(link) ? File.ReadAllBytes(link) : Web.Get(link);
                all.AddRange(CalendarFeed.Read(System.Text.Encoding.UTF8.GetString(bytes), today, today.AddDays(120)).Events);
            }
            return (all.Distinct().OrderBy(e => e.Start).ToArray(), null);
        }
        catch (Exception e) { return (null, e.Message); }
    }
}
