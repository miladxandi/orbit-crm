namespace Orbit.Infrastructure.Services;

/// <summary>
/// Text rules shared by the two conversion paths — lead → customer/deal and deal → customer — so a
/// name, an e-mail address or a domain is read the same way whichever side wrote the record.
/// </summary>
internal static class ConversionText
{
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static string? Lower(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    public static string? DomainOf(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@')) return null;
        var domain = email.Split('@')[1].Trim().ToLowerInvariant();
        return domain.Length == 0 ? null : domain;
    }

    /// <summary>Persian names are written «نام نام‌خانوادگی»; everything before the last word is the first name.</summary>
    public static (string First, string Last) SplitName(string fullName)
    {
        var parts = fullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => ("سرنخ", "جدید"),
            1 => (parts[0], "-"),
            _ => (string.Join(' ', parts[..^1]), parts[^1])
        };
    }
}
