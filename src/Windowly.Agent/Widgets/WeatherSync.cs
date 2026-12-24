using Windows.Devices.Geolocation;
using Windowly.Core;

namespace Windowly.Agent.Widgets;

internal enum WeatherState { Loading, Ready, NoLocation, Failed }

/// <summary>
/// Keeps the forecast in memory, refreshed every half hour off the main thread. The PC's location
/// comes from Windows, is asked for only now and then, and is never written to disk.
/// </summary>
internal static class WeatherSync
{
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(30), LocationAge = TimeSpan.FromHours(3);

    private static bool _wanted;
    private static WeatherPlace? _place;
    private static DateTime _nextTry;
    private static int _round, _failures;

    private sealed record Location(double Latitude, double Longitude, DateTime Found);
    private static volatile Location? _location;
    private static volatile Forecast? _forecast;

    public static Forecast? Forecast => _forecast;
    public static WeatherState State { get; private set; }

    /// <summary>Called each minute and on every settings change; only downloads when it is time to.</summary>
    /// <param name="changed">Called on another thread when there is something new to show.</param>
    public static void Update(bool wanted, WeatherPlace? place, Action changed)
    {
        if (wanted != _wanted || place != _place)
        {
            (_wanted, _place) = (wanted, place);
            (_forecast, _location) = (null, null);
            (_nextTry, _failures) = (default, 0);
            State = WeatherState.Loading;
            Interlocked.Increment(ref _round);
        }
        if (!wanted || DateTime.UtcNow < _nextTry) return;
        _nextTry = DateTime.UtcNow + Pause;
        var round = _round;
        _ = Task.Run(async () =>
        {
            try
            {
                var forecast = Forecast.Read(Sample() ?? await Download(place));
                if (round != Volatile.Read(ref _round)) return; // the place changed meanwhile
                _failures = 0;
                _forecast = forecast;
                State = WeatherState.Ready;
            }
            catch (UnauthorizedAccessException)
            {
                if (round != Volatile.Read(ref _round)) return;
                (_forecast, _location) = (null, null);
                State = WeatherState.NoLocation;
                _nextTry = DateTime.UtcNow + TimeSpan.FromMinutes(5); // it may be turned on again
            }
            catch (Exception e)
            {
                if (round != Volatile.Read(ref _round)) return;
                // Often the network isn't up yet, as right after sign-in, so try again soon at first.
                if (_failures++ is 0 or 5) Log.Write($"Weather not updated: {e.Message}");
                _nextTry = DateTime.UtcNow + TimeSpan.FromSeconds(_failures <= 5 ? 50 : 290);
                if (_forecast is null) State = WeatherState.Failed; // otherwise the last forecast still helps
            }
            changed();
        });
    }

    private static async Task<byte[]> Download(WeatherPlace? place)
    {
        var (latitude, longitude) = place is null ? await Locate() : (place.Latitude, place.Longitude);
        return Web.Get(Forecast.Address(latitude, longitude));
    }

    /// <summary>Test runs may use a prepared forecast; an empty one stands for a location that is turned off.</summary>
    private static byte[]? Sample()
    {
        var file = Path.Combine(AppPaths.DataDir, "weather.json");
        if (!AppPaths.IsIsolated || !File.Exists(file)) return null;
        return File.ReadAllBytes(file) is { Length: > 0 } sample ? sample : throw new UnauthorizedAccessException();
    }

    /// <summary>After sleep the PC may be somewhere else.</summary>
    public static void Hurry()
    {
        _nextTry = default;
        if (_location is { } old) _location = old with { Found = default };
    }

    private static async Task<(double, double)> Locate()
    {
        if (_location is { } known && DateTime.UtcNow - known.Found < LocationAge) return (known.Latitude, known.Longitude);
        try
        {
            var locator = new Geolocator { DesiredAccuracyInMeters = 5000 };
            var position = (await locator.GetGeopositionAsync(TimeSpan.FromHours(1), TimeSpan.FromSeconds(30))).Coordinate.Point.Position;
            _location = new(position.Latitude, position.Longitude, DateTime.UtcNow);
        }
        catch (Exception e) when (e is not UnauthorizedAccessException && _location is not null) { } // the last place is still a good guess
        return (_location!.Latitude, _location.Longitude);
    }
}
