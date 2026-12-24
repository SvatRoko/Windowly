using System.Runtime.InteropServices;

namespace Windowly.Agent.Widgets;

/// <summary>Time and date text the way this PC shows them (12 or 24 hours, language, order).</summary>
internal static unsafe partial class LocalTime
{
    public static string Time(DateTime now) => Format(now, true, 0x02 | 0x04 /* no seconds, no AM/PM */, null).Trim();
    public static string Weekday(DateTime now) => Format(now, false, 0, "dddd");
    public static string Date(DateTime now) => Format(now, false, 0, MonthDayPattern());

    public static string Month(DateTime t, bool withYear) => Format(t, false, 0, withYear ? "MMMM yyyy" : "MMMM");

    /// <summary>The month-and-day order of the user's region, such as "MMMM d" or "d MMMM".</summary>
    private static string MonthDayPattern()
    {
        const uint monthDay = 0x78; // LOCALE_SMONTHDAY
        const int max = 80;
        var buffer = stackalloc char[max];
        var length = GetLocaleInfoEx(null, monthDay, buffer, max);
        return length > 1 ? new string(buffer, 0, length - 1) : "MMMM d";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTime { public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds; }

    private static string Format(DateTime t, bool time, uint flags, string? pattern)
    {
        var st = new SystemTime
        {
            Year = (ushort)t.Year, Month = (ushort)t.Month, DayOfWeek = (ushort)t.DayOfWeek, Day = (ushort)t.Day,
            Hour = (ushort)t.Hour, Minute = (ushort)t.Minute, Second = (ushort)t.Second,
        };
        const int max = 80;
        var buffer = stackalloc char[max];
        var length = time ? GetTimeFormatEx(null, flags, &st, pattern, buffer, max) : GetDateFormatEx(null, flags, &st, pattern, buffer, max, null);
        return length > 1 ? new string(buffer, 0, length - 1) : t.ToString(time ? "HH:mm" : "yyyy-MM-dd");
    }

    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetLocaleInfoEx(string? locale, uint type, char* buffer, int size);
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetTimeFormatEx(string? locale, uint flags, SystemTime* time, string? format, char* buffer, int size);
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetDateFormatEx(string? locale, uint flags, SystemTime* time, string? format, char* buffer, int size, string? calendar);
}
