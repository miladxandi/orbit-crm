using System.Globalization;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// Telefonchy reports time three ways: naive Gregorian wall time on the call APIs, Jalali wall time on the
/// CDR webhook, and ISO-8601 with an offset on the operator routes. Everything leaves this class as UTC, so
/// the rest of the product only ever stores one kind of instant.
/// </summary>
public static class TelefonchyTime
{
    private static readonly PersianCalendar Jalali = new();

    /// <summary>"2024-12-10 12:30:00" or "2024-12-10T12:30:00", read as a wall clock in <paramref name="zone"/>.</summary>
    public static DateTime? GregorianToUtc(string? text, TimeZoneInfo zone)
        => TryWall(text, out var wall) ? ToUtc(wall, zone) : null;

    /// <summary>"1403-09-21 10:35:16" — Persian calendar, read as a wall clock in <paramref name="zone"/>.</summary>
    public static DateTime? JalaliToUtc(string? text, TimeZoneInfo zone)
    {
        if (!TryWall(text, out var wall)) return null;

        try
        {
            var gregorian = Jalali.ToDateTime(wall.Year, wall.Month, wall.Day, wall.Hour, wall.Minute, wall.Second, 0);
            return ToUtc(DateTime.SpecifyKind(gregorian, DateTimeKind.Unspecified), zone);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    public static DateTime? ParseIso(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal,
                out var offset))
            return offset.UtcDateTime;

        return DateTime.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var plain)
            ? plain
            : null;
    }

    public static DateTime? UnixToUtc(long? seconds)
        => seconds is > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds.Value).UtcDateTime : null;

    /// <summary>The call list filters dates as Jalali midnight, formatted <c>Y/m/d 00:00</c>.</summary>
    public static string JalaliFilter(DateTime utc, TimeZoneInfo zone)
    {
        var wall = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);
        return $"{Jalali.GetYear(wall):0000}/{Jalali.GetMonth(wall):00}/{Jalali.GetDayOfMonth(wall):00} 00:00";
    }

    public static DateTime? ToUtc(DateTime? wall, TimeZoneInfo zone)
        => wall is null ? null : ToUtc(wall.Value, zone);

    /// <summary>Interprets an unspecified wall time in the provider zone; a UTC value passes through.</summary>
    public static DateTime ToUtc(DateTime wall, TimeZoneInfo zone)
        => wall.Kind == DateTimeKind.Utc
            ? wall
            : TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(wall, DateTimeKind.Unspecified), zone);

    /// <summary>
    /// Splits "yyyy-MM-dd HH:mm:ss" (either separator set, time optional) into components without building a
    /// DateTime, so the Jalali path can decide the calendar itself.
    /// </summary>
    private static bool TryWall(string? text, out DateTime wall)
    {
        wall = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var raw = text.Trim().Replace('T', ' ');
        var space = raw.IndexOf(' ');
        var datePart = space > 0 ? raw[..space] : raw;
        var timePart = space > 0 ? raw[(space + 1)..] : string.Empty;

        var dateBits = datePart.Split('/', '-');
        if (dateBits.Length != 3) return false;

        if (!int.TryParse(dateBits[0], out var year) || !int.TryParse(dateBits[1], out var month) ||
            !int.TryParse(dateBits[2], out var day))
            return false;

        var timeBits = timePart.Split(':');
        var hour = timeBits.Length > 0 && int.TryParse(timeBits[0], out var h) ? h : 0;
        var minute = timeBits.Length > 1 && int.TryParse(timeBits[1], out var m) ? m : 0;
        var second = timeBits.Length > 2 && int.TryParse(timeBits[2], out var s) ? Math.Min(s, 59) : 0;

        try
        {
            wall = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }
}
