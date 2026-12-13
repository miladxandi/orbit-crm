using System.Text;
using System.Text.RegularExpressions;

namespace Orbit.Infrastructure.Messaging;

/// <summary>
/// Text preparation for both channels. The paragraph rule is the whole point of this class: a message that
/// leaves Orbit with blank lines between its paragraphs must arrive at the handset with them still there,
/// because a four-part Persian message collapsed into one block is unreadable on a phone screen.
/// </summary>
public static partial class MessageText
{
    /// <summary>One SMS part when the text fits in a single message, GSM-7 or UCS-2.</summary>
    public const int SingleSegmentGsm = 160;
    public const int SingleSegmentUcs2 = 70;

    /// <summary>Per-part budget once a message splits, because each part spends header bytes of its own.</summary>
    public const int MultiSegmentGsm = 153;
    public const int MultiSegmentUcs2 = 67;

    /// <summary>Anything longer than eight parts is worth warning about before it is billed eight times.</summary>
    public const int SmsSegmentWarn = 8;

    /// <summary>
    /// ASCII printable except the characters GSM-7 either lacks entirely or reaches only through an escape
    /// pair. Underscore is absent from the list on purpose: GSM-7 does carry it.
    /// </summary>
    private const string NotInGsm = "`\\^[]|~";

    public static string Normalize(string? input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;

        // Every line ending becomes LF first, so the rules below only ever see one form and a provider
        // never receives a lone CR that its own validator reads as an empty line.
        var text = input.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        // These are invisible in every editor but real characters: a BOM and a zero-width space both
        // count toward the billed length, and sms.ir can reject a text that looks identical on screen.
        // U+200C (the Persian half-space) is deliberately NOT touched — removing it corrupts the language.
        text = text.Replace("\uFEFF", string.Empty, StringComparison.Ordinal)
            .Replace("\u200B", string.Empty, StringComparison.Ordinal);

        var lines = text.Split('\n');
        var sb = new StringBuilder(text.Length);
        var blank = false;
        var opened = false;

        foreach (var raw in lines)
        {
            // Trailing spaces are invisible and billable; a leading indent is not, because in a Persian
            // message it is often the only way to line up a list.
            var line = raw.TrimEnd();

            if (line.Length == 0)
            {
                // Collapse three or more blank lines into one. A single blank line is a deliberate paragraph
                // break and survives untouched; a run of them is pasted formatting that costs money.
                blank = opened;
                continue;
            }

            if (opened)
            {
                sb.Append('\n');
                // A second newline only when the writer left a whole line between the paragraphs.
                if (blank) sb.Append('\n');
            }

            sb.Append(line);
            opened = true;
            blank = false;
        }

        return sb.ToString();
    }

    /// <summary>The paragraphs the normalized text is made of, in order.</summary>
    public static IReadOnlyList<string> Paragraphs(string? normalized)
    {
        if (string.IsNullOrEmpty(normalized)) return [];

        return normalized.Split("\n\n", StringSplitOptions.None)
            .Select(p => p.Trim('\n'))
            .Where(p => p.Length > 0)
            .ToList();
    }

    /// <summary>
    /// UCS-2 whenever a single character falls outside the GSM-7 table, which any Persian text does. The
    /// distinction matters because the split point is more than twice as low. Anything not clearly in the
    /// basic alphabet counts as UCS-2, so a doubtful character raises the estimate instead of hiding a part.
    /// </summary>
    public static bool IsGsm7(string text)
    {
        foreach (var c in text)
        {
            var allowed = c is '\n' or '\r' or '\f'
                          || (c >= ' ' && c <= '~' && NotInGsm.IndexOf(c) < 0);
            if (!allowed) return false;
        }

        return true;
    }

    /// <summary>How many parts the provider will bill this text as.</summary>
    public static int SegmentCount(string text)
    {
        if (text.Length == 0) return 0;
        return Parts(text.Length, IsGsm7(text));
    }

    private static int Parts(int length, bool gsm)
    {
        var single = gsm ? SingleSegmentGsm : SingleSegmentUcs2;
        var multi = gsm ? MultiSegmentGsm : MultiSegmentUcs2;
        return length <= single ? 1 : (length + multi - 1) / multi;
    }

    public record Analysis(int CharacterCount, int LineCount, int ParagraphCount, bool IsGsm7, int Segments);

    public static Analysis Analyze(string? input)
    {
        var text = Normalize(input);
        return new Analysis(
            text.Length,
            text.Length == 0 ? 0 : text.Count(c => c == '\n') + 1,
            Paragraphs(text).Count,
            IsGsm7(text),
            SegmentCount(text));
    }

    /// <summary>
    /// The plain-text body of an email turned into HTML, for an operator who wrote text but still wants the
    /// message to read as paragraphs on a phone. Blank lines become paragraphs and a single line break inside
    /// a paragraph becomes a real break, so the layout the writer saw is the layout the reader gets.
    /// Everything is escaped: this is the only path where typed text reaches an HTML body unfiltered.
    /// </summary>
    public static string TextToHtml(string? text)
    {
        var paragraphs = Paragraphs(Normalize(text));
        if (paragraphs.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        foreach (var paragraph in paragraphs)
        {
            sb.Append("<p>");
            var first = true;
            foreach (var line in paragraph.Split('\n'))
            {
                if (!first) sb.Append("<br />");
                sb.Append(System.Net.WebUtility.HtmlEncode(line));
                first = false;
            }

            sb.Append("</p>");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Wraps a body in the minimum document an email client accepts: RTL, a Persian-capable font stack and
    /// inline styles, because clients strip <c>&lt;style&gt;</c> blocks and ignore external CSS.
    /// </summary>
    public static string WrapEmailHtml(string bodyHtml, string? plainFallback = null)
    {
        var html = string.IsNullOrWhiteSpace(bodyHtml)
            ? TextToHtml(plainFallback ?? string.Empty)
            : bodyHtml;

        return string.Concat(
            "<!DOCTYPE html><html dir=\"rtl\" lang=\"fa\"><head><meta charset=\"utf-8\" />",
            "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\" /></head>",
            "<body style=\"margin:0;padding:16px;background:#ffffff;color:#1a1a1a;",
            "font-family:Tahoma,'Segoe UI',Vazirmatn,Arial,sans-serif;font-size:14px;line-height:1.9;",
            "direction:rtl;text-align:right\">",
            html,
            "</body></html>");
    }

    /// <summary>
    /// Persian and Arabic digits are typed constantly on an Iranian keyboard and a provider reads them as
    /// garbage in a phone number, so they are folded to ASCII before anything is validated.
    /// </summary>
    public static string ToAsciiDigits(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;

        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            sb.Append(c switch
            {
                >= '۰' and <= '۹' => (char)('0' + (c - '۰')),
                >= '٠' and <= '٩' => (char)('0' + (c - '٠')),
                _ => c
            });

        return sb.ToString();
    }

    /// <summary>
    /// An Iranian mobile in the form sms.ir wants: <c>98</c> plus the ten-digit subscriber number, no plus and
    /// no separators. Accepts <c>0912…</c>, <c>+98 912 …</c>, <c>0098912…</c> and Persian digits.
    /// </summary>
    public static string? NormalizeMobile(string? raw)
    {
        var text = ToAsciiDigits(raw);
        if (string.IsNullOrWhiteSpace(text)) return null;

        var digits = new string(text.Where(char.IsDigit).ToArray());
        if (digits.Length == 0) return null;

        // 0098… and +98… and 98… all arrive; 0xxxxxxxxx is the local form.
        if (digits.StartsWith("0098", StringComparison.Ordinal)) digits = digits[4..];
        else if (digits.StartsWith('9') && digits.Length == 12) digits = digits[2..];
        else if (digits.StartsWith('0')) digits = digits[1..];

        // After the above, a mobile is exactly ten digits starting with 9. Landlines are handled separately:
        // a line can send to them, but they never look like this.
        return digits.Length == 10 && digits[0] == '9' ? "98" + digits : null;
    }

    /// <summary>Keeps whatever digits a non-mobile number is made of, so a landline still sends.</summary>
    public static string? KeepDigits(string? raw, int minLength = 6, int maxLength = 20)
    {
        var digits = new string(ToAsciiDigits(raw).Where(char.IsDigit).ToArray());
        return digits.Length >= minLength && digits.Length <= maxLength ? digits : null;
    }

    public static string? NormalizeEmail(string? raw)
    {
        var text = ToAsciiDigits(raw)?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 120) return null;
        if (!text.Contains('@')) return null;

        var parts = text.Split('@');
        if (parts.Length != 2 || parts[0].Length == 0 || !parts[1].Contains('.')) return null;
        if (text.Any(char.IsWhiteSpace)) return null;

        return text.ToLowerInvariant();
    }

    /// <summary>
    /// True when the markup is real markup. An operator who left the HTML field empty gets the generated
    /// version; one who pasted prose into it gets it escaped rather than shipped raw.
    /// </summary>
    public static bool LooksLikeHtml(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        return TagOpen().IsMatch(value);
    }

    /// <summary>
    /// The subset of markup Orbit is willing to pass through untouched. Any other tag (script, iframe, a
    /// form, an event handler) means the field holds something that should not be delivered, so the caller
    /// falls back to the escaped text version instead of sending it.
    /// </summary>
    public static bool IsSafeEmailHtml(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (UnsafeTag().IsMatch(value)) return false;
        return !AttributeHandler().IsMatch(value) && !UrlScheme().IsMatch(value);
    }

    [GeneratedRegex(
        "<\\s*(p|br|div|span|a|b|i|u|strong|em|s|small|code|pre|blockquote|h[1-6]|ul|ol|li|dl|dt|dd|table|" +
        "thead|tbody|tr|td|th|img|hr|center|font|sup|sub|figure|figcaption|main|section|article)\\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex TagOpen();

    [GeneratedRegex("<\\s*/?\\s*(script|style|iframe|frame|frameset|object|embed|applet|form|input|button|" +
                    "meta|link|base|svg|math|textarea|select|option|video|audio|source)\\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex UnsafeTag();

    [GeneratedRegex("\\son[a-z-]+\\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex AttributeHandler();

    [GeneratedRegex("(javascript|vbscript|data)\\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex UrlScheme();

    /// <summary>
    /// A short one-line form of the body for the history list. Paragraph breaks become spaces here only —
    /// the stored text keeps them.
    /// </summary>
    public static string Excerpt(string? text, int max = 160)
    {
        var flat = Regex.Replace(text ?? string.Empty, "\\s+", " ").Trim();
        return flat.Length <= max ? flat : flat[..max] + "…";
    }

    public static long ToUnix(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeSpan.Zero).ToUnixTimeSeconds();

    /// <summary>
    /// The only way a provider timestamp is read here. An sms.ir <c>sendDateTime</c> is unix seconds and a
    /// Resend <c>created_at</c> is ISO-8601, but seconds have been seen as milliseconds in the wild, so an
    /// implausibly large value is treated as milliseconds rather than landing in the year 40,000.
    /// </summary>
    public static DateTime? FromUnixFlexible(long? value)
    {
        if (value is null or <= 0) return null;
        var v = value.Value;
        return v > 4_000_000_000
            ? DateTimeOffset.FromUnixTimeMilliseconds(v).UtcDateTime
            : DateTimeOffset.FromUnixTimeSeconds(v).UtcDateTime;
    }

    /// <summary>ISO-8601 as Resend sends it, or null when the field is absent or malformed.</summary>
    public static DateTime? FromIso(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed.UtcDateTime
            : null;
    }
}
