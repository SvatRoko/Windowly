namespace Windowly.Core;

/// <summary>
/// Weather icons as outlines on a 24-unit square, filled and then drawn around with a round pen.
/// They only use M, L, H, A and Z with plain numbers, which both programs can read.
/// </summary>
public static class WeatherIcon
{
    public const double Pen = 1.6;

    private const string
        HighCloud = "M7 14H17A3.5 3.5 0 0 0 17.5 7.04A5.3 5.3 0 0 0 7.2 7.5A3.3 3.3 0 0 0 7 14Z",
        LowCloud = "M5.14 19.8H13.34A3.28 3.28 0 0 0 13.83 13.28A4.92 4.92 0 0 0 4.48 13.73A3.12 3.12 0 0 0 5.14 19.8Z";

    public static string Path(Sky sky, bool day) => sky switch
    {
        Sky.Clear when day => "M12 8A4 4 0 1 0 12 16A4 4 0 1 0 12 8ZM12 2L12 4M12 20L12 22M2 12H4M20 12H22M4.9 4.9L6.3 6.3M17.7 17.7L19.1 19.1M19.1 4.9L17.7 6.3M6.3 17.7L4.9 19.1",
        Sky.Clear => "M12.4 3.5A5.7 5.7 0 0 0 20.9 12A8.5 8.5 0 1 1 12.4 3.5Z",
        Sky.PartlyCloudy when day => LowCloud + "M12.4 7.89A3.4 3.4 0 1 1 16.15 11.38A7.82 7.82 0 0 0 12.4 7.89ZM12.05 4.25L11.2 3.4M15.8 2.7L15.8 1.5M19.55 4.25L20.4 3.4M21.1 8L22.3 8M19.55 11.75L20.4 12.6",
        Sky.PartlyCloudy => LowCloud + "M18 1.6A2.7 2.7 0 0 0 22.05 5.65A4.05 4.05 0 1 1 18 1.6Z",
        Sky.Fog => HighCloud + "M6 17.3H18M8.5 20.5H15.5",
        Sky.Drizzle => HighCloud + "M10 17.4L9.5 19M15 17.4L14.5 19",
        Sky.Rain => HighCloud + "M9 17L8 20M13 17L12 20M17 17L16 20",
        Sky.Snow => HighCloud + "M8 17.6L8 17.61M12 20L12 20.01M16 17.6L16 17.61",
        Sky.Thunder => HighCloud + "M12.6 16.8L10.4 19.4L13.2 19.4L11 22",
        _ => "M7 18H17A4 4 0 0 0 17.6 10.05A6 6 0 0 0 6.2 10.6A3.8 3.8 0 0 0 7 18Z",
    };
}
