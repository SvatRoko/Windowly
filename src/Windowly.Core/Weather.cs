using System.Globalization;
using System.Text.Json;

namespace Windowly.Core;

public enum Sky { Clear, PartlyCloudy, Cloudy, Fog, Drizzle, Rain, Snow, Thunder }

public readonly record struct WeatherHour(DateTime Time, double Temperature, Sky Sky, bool Day);

/// <summary>A day. Without a sunrise the sun stays down, without a sunset it stays up; near the poles both happen.</summary>
public readonly record struct WeatherDay(DateTime Date, double Low, double High, Sky Sky, DateTime? Sunrise, DateTime? Sunset);

/// <summary>A place chosen by name instead of this PC's own location.</summary>
public sealed record WeatherPlace
{
    public string Name { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }

    internal bool IsValid => Math.Abs(Latitude) <= 90 && Math.Abs(Longitude) <= 180; // false for NaN as well
}

/// <summary>A forecast by Open-Meteo. All times are the place's own, which can differ from this PC's.</summary>
public sealed record Forecast(TimeSpan Offset, WeatherHour Current, IReadOnlyList<WeatherHour> Hours, IReadOnlyList<WeatherDay> Days)
{
    /// <summary>
    /// The position is rounded to a tenth of a degree, about 10 km. That is all a forecast needs,
    /// and all the weather service gets to know.
    /// </summary>
    public static string Address(double latitude, double longitude) => string.Create(CultureInfo.InvariantCulture,
        $"https://api.open-meteo.com/v1/forecast?latitude={latitude:0.0}&longitude={longitude:0.0}&current=temperature_2m,weather_code,is_day" +
        $"&hourly=temperature_2m,weather_code,is_day&daily=weather_code,temperature_2m_max,temperature_2m_min,sunrise,sunset&timezone=auto&forecast_days=7");

    public static Forecast Read(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var now = root.GetProperty("current");
            var hourly = root.GetProperty("hourly");
            var daily = root.GetProperty("daily");

            var hours = new List<WeatherHour>();
            JsonElement times = hourly.GetProperty("time"), degrees = hourly.GetProperty("temperature_2m"), codes = hourly.GetProperty("weather_code"), light = hourly.GetProperty("is_day");
            for (var i = 0; i < times.GetArrayLength(); i++)
                if (degrees[i].ValueKind == JsonValueKind.Number && codes[i].ValueKind == JsonValueKind.Number)
                    hours.Add(new(Time(times[i]), degrees[i].GetDouble(), SkyOf(codes[i].GetInt32()), light[i].GetInt32() == 1));

            var days = new List<WeatherDay>();
            JsonElement dates = daily.GetProperty("time"), lows = daily.GetProperty("temperature_2m_min"), highs = daily.GetProperty("temperature_2m_max"),
                skies = daily.GetProperty("weather_code"), rises = daily.GetProperty("sunrise"), sets = daily.GetProperty("sunset");
            for (var i = 0; i < dates.GetArrayLength(); i++)
            {
                if (lows[i].ValueKind != JsonValueKind.Number || highs[i].ValueKind != JsonValueKind.Number || skies[i].ValueKind != JsonValueKind.Number) continue;
                DateTime rise = Time(rises[i]), set = Time(sets[i]);
                // The service writes a day of darkness as no time at all, and a day of light as all 24 hours.
                var length = set - rise;
                days.Add(new(Time(dates[i]), lows[i].GetDouble(), highs[i].GetDouble(), SkyOf(skies[i].GetInt32()),
                    length > TimeSpan.Zero ? rise : null, length < TimeSpan.FromHours(24) ? set : null));
            }
            return new(TimeSpan.FromSeconds(root.GetProperty("utc_offset_seconds").GetInt32()),
                new(Time(now.GetProperty("time")), now.GetProperty("temperature_2m").GetDouble(), SkyOf(now.GetProperty("weather_code").GetInt32()), now.GetProperty("is_day").GetInt32() == 1),
                hours, days);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            throw new FormatException("The weather service's answer can't be read.");
        }
    }

    private static DateTime Time(JsonElement e) => DateTime.Parse(e.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.None);

    /// <summary>Groups the international weather codes into what an icon can show.</summary>
    public static Sky SkyOf(int code) => code switch
    {
        0 or 1 => Sky.Clear,
        2 => Sky.PartlyCloudy,
        45 or 48 => Sky.Fog,
        >= 51 and <= 57 => Sky.Drizzle,
        >= 61 and <= 67 or >= 80 and <= 82 => Sky.Rain,
        >= 71 and <= 77 or 85 or 86 => Sky.Snow,
        >= 95 => Sky.Thunder,
        _ => Sky.Cloudy,
    };
}

/// <summary>What the widgets show at one moment.</summary>
/// <param name="Hours">The next five hours.</param>
/// <param name="Week">The next four days.</param>
public sealed record WeatherView(WeatherHour Now, WeatherDay Today, IReadOnlyList<WeatherHour> Hours, IReadOnlyList<WeatherDay> Week, SunView Sun)
{
    /// <summary>Null when the forecast is too old to say anything about this moment.</summary>
    public static WeatherView? Of(Forecast forecast, DateTime utcNow)
    {
        var now = utcNow + forecast.Offset;
        var hours = forecast.Hours.Where(h => h.Time > now).Take(5).ToArray();
        var today = forecast.Days.Where(d => d.Date == now.Date).ToArray();
        if (hours.Length < 5 || today.Length == 0) return null;
        // While offline, what was forecast for this hour beats what was measured long ago.
        var current = forecast.Current;
        if (now - current.Time > TimeSpan.FromMinutes(75)) current = forecast.Hours.Last(h => h.Time <= now);
        return new(current, today[0], hours, forecast.Days.Where(d => d.Date > now.Date).Take(4).ToArray(), SunView.Of(forecast.Days, now));
    }

    public static string Name(Sky sky, bool day) => sky switch
    {
        Sky.Clear => day ? "Sunny" : "Clear",
        Sky.PartlyCloudy => "Partly cloudy",
        Sky.Thunder => "Thunderstorm",
        _ => sky.ToString(),
    };

    /// <summary>Whole degrees with a real minus sign, and never "−0".</summary>
    public static string Degrees(double value)
    {
        var whole = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return (whole < 0 ? "−" : "") + Math.Abs(whole).ToString(CultureInfo.InvariantCulture) + "°";
    }

    public static string Range(WeatherDay day) => $"H {Degrees(day.High)}  L {Degrees(day.Low)}";

    /// <summary>Where a day's bar starts and ends, 0 to 1 across the coldest and warmest of all days shown.</summary>
    public static (double From, double To) Bar(WeatherDay day, IReadOnlyList<WeatherDay> all)
    {
        double low = all.Min(d => d.Low), width = Math.Max(1, all.Max(d => d.High) - low);
        return ((day.Low - low) / width, (day.High - low) / width);
    }
}

/// <summary>The next sunrise or sunset, the other one, and where the sun is on its way.</summary>
/// <param name="Next">Null when the sun won't cross the horizon today.</param>
/// <param name="Position">0 at midnight, 1 at the next, with sunrise and sunset where the curve meets the horizon.</param>
public readonly record struct SunView(bool NextIsSunset, DateTime? Next, DateTime? Other, bool Up, double Position)
{
    /// <summary>The curve on a field of 124 by 52, and the height of the horizon in it.</summary>
    public const double Width = 124, Height = 52, Horizon = 34;
    private const double Rise = .197; // the position where the curve climbs through the horizon

    public static SunView Of(IReadOnlyList<WeatherDay> days, DateTime now)
    {
        var today = days.First(d => d.Date == now.Date);
        double DayPart(DateTime t) => (t - now.Date).TotalDays;
        if (today.Sunrise is not { } rise || today.Sunset is not { } set) // no sunrise means dark all day
            return new(today.Sunrise is not null, null, null, today.Sunrise is not null, DayPart(now));

        const double from = Rise, to = 1 - from;
        var part = DayPart(now);
        double a = DayPart(rise), b = DayPart(set);
        var position = now < rise ? part / a * from : now < set ? from + (part - a) / (b - a) * (to - from) : to + (part - b) / Math.Max(1e-6, 1 - b) * from;
        if (now < rise) return new(false, rise, set, false, position);
        if (now < set) return new(true, set, rise, true, position);
        return new(false, days.FirstOrDefault(d => d.Date == now.Date.AddDays(1)).Sunrise ?? rise, set, false, Math.Min(1, position));
    }

    /// <summary>A point of the curve, for a position from 0 to 1.</summary>
    public static (double X, double Y) Point(double position)
    {
        var x = 2 + Math.Clamp(position, 0, 1) * 120;
        var half = x > 62 ? 124 - x : x;
        double low = 0, high = 1;
        for (var i = 0; i < 30; i++)
        {
            var t = (low + high) / 2;
            if (Bezier(t, 2, 28, 34, 62) < half) low = t; else high = t;
        }
        return (x, Bezier(low, 48, 48, 6, 6));
    }

    private static double Bezier(double t, double a, double b, double c, double d)
    {
        var u = 1 - t;
        return u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d;
    }
}

/// <summary>Finds places by name, for people who don't want to use their location.</summary>
public static class PlaceSearch
{
    public readonly record struct Found(string Name, string Detail, double Latitude, double Longitude);

    public static string Address(string name, string language) =>
        $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(name)}&count=5&language={Uri.EscapeDataString(language)}&format=json";

    public static IReadOnlyList<Found> Read(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("results", out var results)) return []; // nothing found
            return results.EnumerateArray().Select(r => new Found(Text(r, "name"),
                string.Join(", ", new[] { Text(r, "admin1"), Text(r, "country") }.Where(t => t.Length > 0 && t != Text(r, "name")).Distinct()),
                r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble())).Where(f => f.Name.Length > 0).ToArray();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { throw new FormatException("The answer can't be read."); }

        static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "";
    }
}
