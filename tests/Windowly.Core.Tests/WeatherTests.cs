using System.Text;
using Windowly.Core;

namespace Windowly.Core.Tests;

public class WeatherTests
{
    private static readonly DateTime Day = new(2026, 12, 24);

    private static byte[] Json(string rise = "07:40", string set = "16:02", int offset = 3600)
    {
        string Join<T>(int n, Func<int, T> f) => string.Join(",", Enumerable.Range(0, n).Select(f));
        return Encoding.UTF8.GetBytes($$"""
            {"utc_offset_seconds":{{offset}},"current":{"time":"2026-12-24T12:15","temperature_2m":5.0,"weather_code":61,"is_day":1},
            "hourly":{"time":[{{Join(168, i => $"\"{Day.AddHours(i):yyyy-MM-ddTHH:mm}\"")}}],"temperature_2m":[{{Join(168, i => i % 24)}}],"weather_code":[{{Join(168, _ => 3)}}],"is_day":[{{Join(168, i => i % 24 is > 7 and < 16 ? 1 : 0)}}]},
            "daily":{"time":[{{Join(7, i => $"\"{Day.AddDays(i):yyyy-MM-dd}\"")}}],"weather_code":[{{Join(7, _ => 71)}}],"temperature_2m_max":[{{Join(7, i => i + 3)}}],"temperature_2m_min":[{{Join(7, i => i - 2)}}],
            "sunrise":[{{Join(7, i => $"\"{Day.AddDays(i):yyyy-MM-dd}T{rise}\"")}}],"sunset":[{{Join(7, i => $"\"{Day.AddDays(set == "24" ? i + 1 : i):yyyy-MM-dd}T{(set == "24" ? "00:00" : set)}\"")}}]} }
            """);
    }

    private static WeatherView At(DateTime local) => WeatherView.Of(Forecast.Read(Json()), local.AddHours(-1))!;

    [Fact]
    public void Shows_now_the_next_hours_and_days_in_the_place_s_time()
    {
        var view = At(Day.AddHours(12.5));
        Assert.Equal((5.0, Sky.Rain), (view.Now.Temperature, view.Now.Sky));
        Assert.Equal([13, 14, 15, 16, 17], view.Hours.Select(h => h.Time.Hour));
        Assert.Equal([25, 26, 27, 28], view.Week.Select(d => d.Date.Day));
        Assert.Equal("H 3°  L −2°", WeatherView.Range(view.Today));
    }

    [Fact]
    public void An_old_forecast_moves_along_and_then_gives_up()
    {
        Assert.Equal((23.0, Sky.Cloudy), (At(Day.AddHours(47.5)).Now.Temperature, At(Day.AddHours(47.5)).Now.Sky));
        Assert.Null(WeatherView.Of(Forecast.Read(Json()), Day.AddDays(8)));
    }

    [Theory]
    [InlineData(3, "Sunrise 07:40", false)]
    [InlineData(12, "Sunset 16:02", true)]
    [InlineData(20, "Sunrise 07:40", false)]
    public void Tells_what_the_sun_does_next(int hour, string expected, bool up)
    {
        var sun = At(Day.AddHours(hour)).Sun;
        Assert.Equal((expected, up), ($"{(sun.NextIsSunset ? "Sunset" : "Sunrise")} {sun.Next:HH:mm}", sun.Up));
        Assert.Equal(up, SunView.Point(sun.Position).Y < SunView.Horizon);
    }

    [Fact]
    public void The_sun_crosses_the_horizon_on_time_and_never_jumps()
    {
        Assert.Equal(SunView.Horizon, SunView.Point(At(Day.AddHours(7).AddMinutes(40)).Sun.Position).Y, 0);
        Assert.Equal(SunView.Horizon, SunView.Point(At(Day.AddHours(16).AddMinutes(2)).Sun.Position).Y, 0);
        var points = Enumerable.Range(0, 24 * 60).Select(m => SunView.Point(At(Day.AddMinutes(m)).Sun.Position)).ToArray();
        Assert.All(points.Zip(points.Skip(1)), p => Assert.InRange(p.Second.X - p.First.X, 0, 1));
        Assert.Equal(6, points.Min(p => p.Y), 0);
    }

    [Fact]
    public void Polar_days_and_nights_have_no_sunset_or_sunrise()
    {
        SunView At(string set) => WeatherView.Of(Forecast.Read(Json("00:00", set)), Day.AddHours(11))!.Sun;
        Assert.Equal((null, false), (At("00:00").Next, At("00:00").Up));
        Assert.Equal((null, true), (At("24").Next, At("24").Up));
    }

    [Theory]
    [InlineData(-0.4, "0°"), InlineData(-0.5, "−1°"), InlineData(2.5, "3°"), InlineData(-12.2, "−12°")]
    public void Degrees_are_whole(double value, string expected) => Assert.Equal(expected, WeatherView.Degrees(value));

    [Fact]
    public void Only_an_approximate_position_is_sent()
    {
        Assert.Contains("latitude=48.2&longitude=-17.1&", Forecast.Address(48.15132, -17.09844));
    }

    [Theory]
    [InlineData("<html>"), InlineData("{}"), InlineData("{\"error\":true,\"reason\":\"x\"}"), InlineData("[]")]
    public void Nonsense_is_refused(string text) => Assert.Throws<FormatException>(() => Forecast.Read(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Finds_places()
    {
        var found = PlaceSearch.Read(Encoding.UTF8.GetBytes("""{"results":[{"name":"Vienna","latitude":48.2,"longitude":16.4,"admin1":"Vienna","country":"Austria"},{"name":"Vienna","latitude":32.1,"longitude":-83.8,"admin1":"Georgia","country":"United States"}]}"""));
        Assert.Equal(["Austria", "Georgia, United States"], found.Select(f => f.Detail));
        Assert.Empty(PlaceSearch.Read("{\"generationtime_ms\":0.5}"u8.ToArray()));
        Assert.Contains("name=S%C3%A3o%20Paulo%26x&", PlaceSearch.Address("São Paulo&x", "en"));
    }

    [Fact]
    public void An_impossible_place_falls_back_to_the_location()
    {
        Assert.Null(new WidgetSettings { Place = new() { Name = "x", Latitude = 200 } }.Normalized().Place);
        Assert.Equal("Oslo", new WidgetSettings { Place = new() { Name = "Oslo", Latitude = 59.9 } }.Normalized().Place!.Name);
    }

    [Fact]
    public void Icons_use_only_what_both_programs_can_read()
    {
        foreach (var sky in Enum.GetValues<Sky>())
            foreach (var day in (bool[])[true, false])
                Assert.Matches(@"^(M|L|H|A|Z|[\d.]+| )+$", WeatherIcon.Path(sky, day));
    }
}
