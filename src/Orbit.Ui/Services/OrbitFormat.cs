using System.Globalization;
using Orbit.Application;
using Orbit.Application.Common;

namespace Orbit.Ui.Services;

/// <summary>
/// Every number and date the interface shows goes through here: Persian digits, Jalali
/// calendar dates, and amounts paired with the right currency symbol.
/// </summary>
public static class OrbitFormat
{
    private static readonly CultureInfo Fa = CultureInfo.GetCultureInfo("fa-IR");
    private static readonly PersianCalendar Jalali = new();
    private static readonly string[] DayNames =
        ["شنبه", "یکشنبه", "دوشنبه", "سه‌شنبه", "چهارشنبه", "پنجشنبه", "جمعه"];

    private static readonly string[] MonthNames =
        ["فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"];

    public static CultureInfo Culture => Fa;

    /// <summary>
    /// fa-IR under ICU only localises the separators — the digits come back ASCII — so every formatted string
    /// is mapped through <see cref="Digits(string)"/> here rather than trusting the culture to do it.
    /// </summary>
    public static string Number(decimal value, int decimals = 0)
        => Digits(value.ToString(decimals == 0 ? "#,##0" : "#,##0." + new string('0', decimals), Fa));

    public static string Percent(int value) => $"{Number(value)}٪";

    /// <summary>Compact money for cards and charts: «۸۴۲٬۰۰۰٬۰۰۰ ریال» or «۲٬۴ م» when asked to shorten.</summary>
    public static string Money(decimal amount, string? currencyCode, bool compact = false)
    {
        var (value, suffix) = compact ? Shrink(amount) : (amount, string.Empty);
        var text = Digits(value.ToString(compact ? "#,##0.#" : "#,##0", Fa));
        return $"{text}{suffix} {CurrencyLabel(currencyCode)}".Trim();
    }

    public static string CurrencyLabel(string? code) => code switch
    {
        null or "" => "ریال",
        "IRR" => "ریال",
        "IRT" => "تومان",
        "USD" => "دلار",
        "EUR" => "یورو",
        "AED" => "درهم",
        "GBP" => "پوند",
        "CNY" => "یوان",
        _ => code
    };

    public static string SignedMoney(decimal amount, string? currencyCode)
        => amount switch
        {
            > 0 => $"+ {Money(amount, currencyCode, compact: true)}",
            < 0 => $"− {Money(Math.Abs(amount), currencyCode, compact: true)}",
            _ => Money(0, currencyCode, compact: true)
        };

    private static (decimal Value, string Suffix) Shrink(decimal amount)
    {
        var abs = Math.Abs(amount);
        return abs switch
        {
            >= 1_000_000_000m => (amount / 1_000_000_000m, " میلیارد"),
            >= 1_000_000m => (amount / 1_000_000m, " میلیون"),
            >= 1_000m => (amount / 1_000m, " هزار"),
            _ => (amount, string.Empty)
        };
    }

    public static string Digits(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        Span<char> buffer = stackalloc char[input.Length];
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            buffer[i] = c is >= '0' and <= '9' ? (char)('۰' + (c - '0')) : c;
        }
        return new string(buffer);
    }

    /// <summary>
    /// Persian digit form of a decimal, keeping any fraction. Number inputs echo this back so the
    /// whole UI stays in Persian digits, which is why parsing has to undo it.
    /// </summary>
    public static string Digits(decimal value, int decimals = 0) =>
        Digits(value.ToString($"F{decimals}", CultureInfo.InvariantCulture));

    /// <summary>
    /// Same mapping for a display field that may be absent. Text composed on the server (a metric's
    /// caption, a chart's axis label) arrives here already formatted, and only its digits need changing.
    /// </summary>
    public static string? DigitsIf(string? input) => string.IsNullOrEmpty(input) ? input : Digits(input);

    /// <summary>Accepts Persian (۰-۹) and Arabic-Indic (٠-٩) digits written by the user.</summary>
    public static string ToLatinDigits(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;

        Span<char> buffer = stackalloc char[input.Length];
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            buffer[i] = c switch
            {
                >= '۰' and <= '۹' => (char)('0' + (c - '۰')),
                >= '٠' and <= '٩' => (char)('0' + (c - '٠')),
                '٫' => '.',
                '،' => '.',
                _ => c
            };
        }

        return new string(buffer);
    }

    public static string JalaliDate(DateTime utc, string timeZoneId = "Asia/Tehran")
        => DatePart(ToUserTime(utc, timeZoneId));

    public static string JalaliDateTime(DateTime utc, string timeZoneId = "Asia/Tehran")
    {
        var local = ToUserTime(utc, timeZoneId);
        return $"{DatePart(local)} · {TimePart(local)}";
    }

    public static string JalaliTime(DateTime utc, string timeZoneId = "Asia/Tehran")
        => TimePart(ToUserTime(utc, timeZoneId));

    public static string JalaliDayName(DateTime utc, string timeZoneId = "Asia/Tehran")
    {
        // DayOfWeek counts from Sunday; the Persian week starts on Saturday.
        var local = ToUserTime(utc, timeZoneId);
        return local.DayOfWeek switch
        {
            DayOfWeek.Sunday => DayNames[1],
            DayOfWeek.Monday => DayNames[2],
            DayOfWeek.Tuesday => DayNames[3],
            DayOfWeek.Wednesday => DayNames[4],
            DayOfWeek.Thursday => DayNames[5],
            DayOfWeek.Friday => DayNames[6],
            _ => DayNames[0]
        };
    }

    public static string ShortJalaliDate(DateTime utc, string timeZoneId = "Asia/Tehran") =>
        Digits(DatePart(ToUserTime(utc, timeZoneId)));

    public static string PersianDate(DateTime utc, string timeZoneId = "Asia/Tehran")
    {
        var local = ToUserTime(utc, timeZoneId);
        return $"{Digits(Jalali.GetDayOfMonth(local))} {MonthNames[Jalali.GetMonth(local) - 1]} {Digits(Jalali.GetYear(local))}";
    }

    private static string DatePart(DateTime local)
        => Digits($"{Jalali.GetYear(local)}/{Jalali.GetMonth(local):00}/{Jalali.GetDayOfMonth(local):00}");

    private static string TimePart(DateTime local) => Digits($"{local.Hour:00}:{local.Minute:00}");

    public static DateTime ToUserTime(DateTime utc, string timeZoneId)
    {
        var instant = utc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(utc, DateTimeKind.Utc)
            : utc.ToUniversalTime();

        try
        {
            return TimeZoneInfo.ConvertTimeFromUtc(instant, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));
        }
        catch (TimeZoneNotFoundException)
        {
            return instant;
        }
    }

    public static DateTime FromUserTime(DateTime localWallClock, string timeZoneId)
    {
        try
        {
            return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localWallClock, DateTimeKind.Unspecified),
                TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));
        }
        catch (TimeZoneNotFoundException)
        {
            return localWallClock.ToUniversalTime();
        }
    }

    public static DateOnly ToJalaliParts(DateTime utc, string timeZoneId = "Asia/Tehran")
    {
        var local = ToUserTime(utc, timeZoneId);
        return new DateOnly(Jalali.GetYear(local), Jalali.GetMonth(local), Jalali.GetDayOfMonth(local));
    }

    public static DateTime FromJalali(int year, int month, int day, int hour = 0, int minute = 0)
        => Jalali.ToDateTime(year, month, day, hour, minute, 0, 0);

    /// <summary>«۳ روز پیش» / «همین حالا» — used on timelines and card footers.</summary>
    public static string Relative(DateTime utc, string timeZoneId = "Asia/Tehran")
    {
        var local = ToUserTime(utc, timeZoneId);
        var delta = DateTime.Now - local;

        return delta switch
        {
            { TotalSeconds: < 60 } => "همین حالا",
            { TotalMinutes: < 60 } => $"{Number((int)delta.TotalMinutes)} دقیقه پیش",
            { TotalHours: < 24 } => $"{Number((int)delta.TotalHours)} ساعت پیش",
            { TotalDays: < 7 } => $"{Number((int)delta.TotalDays)} روز پیش",
            { TotalDays: < 31 } => $"{Number((int)delta.TotalDays / 7)} هفته پیش",
            _ => ShortJalaliDate(utc, timeZoneId)
        };
    }

    public static string RelativeFuture(DateTime utc, string timeZoneId = "Asia/Tehran")
    {
        var local = ToUserTime(utc, timeZoneId);
        var delta = local - DateTime.Now;

        return delta switch
        {
            { TotalSeconds: <= 0 } => "اکنون",
            { TotalMinutes: < 60 } => $"{Number((int)delta.TotalMinutes)} دقیقه دیگر",
            { TotalHours: < 24 } => $"{Number((int)delta.TotalHours)} ساعت دیگر",
            { TotalDays: < 7 } => $"{Number((int)delta.TotalDays)} روز دیگر",
            _ => ShortJalaliDate(utc, timeZoneId)
        };
    }

    public static string Duration(int? minutes) => minutes switch
    {
        null or 0 => "—",
        < 60 => $"{Number(minutes.Value)} دقیقه",
        _ => $"{Number(minutes.Value / 60)} ساعت و {Number(minutes.Value % 60)} دقیقه"
    };

    public static string Phone(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : Digits(value);

    public static string Initials(string fullName)
    {
        var parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "؟",
            1 => new string(parts[0].Take(2).ToArray()),
            _ => $"{parts[0][0]}{parts[^1][0]}"
        };
    }
}
