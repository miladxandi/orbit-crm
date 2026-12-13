namespace Orbit.Maui.Services;

/// <summary>
/// Where the app finds the API. The shipped default is the published server, so a phone that never touched the
/// setup screen still works; a LAN or development address typed on /device wins over it and is saved in
/// Preferences.
/// </summary>
public static class DeviceSettings
{
    private const string UrlKey = "orbit.api.baseUrl";

    /// <summary>
    /// The nginx vhost proxies /api to the API process, and every client path already starts with "api/",
    /// so the base is the bare site origin with no port and no suffix.
    /// </summary>
    public const string DefaultUrl = "https://orbit.admetrix.ir";

    private static readonly string[] LegacyDefaults = ["http://10.0.2.2:5080", "http://localhost:5080"];

    public static bool IsConfigured => Preferences.ContainsKey(UrlKey);

    public static string ReadUrl()
    {
        var saved = Preferences.Get(UrlKey, string.Empty);
        return string.IsNullOrWhiteSpace(saved) ? DefaultUrl : saved.TrimEnd('/');
    }

    public static void SaveUrl(string url) => Preferences.Set(UrlKey, url.TrimEnd('/'));

    /// <summary>What both editors say when a typed address is not a web server.</summary>
    public const string InvalidUrlNotice = "نشانی باید با http:// یا https:// شروع شود.";

    /// <summary>
    /// The single rule a typed address has to pass, shared by the login card and /device so neither can accept
    /// something the other rejects. Null means "not a server address". The trailing slash is stripped on the way
    /// in, matching ReadUrl, because the client puts its own slash back before every api/ path.
    /// </summary>
    public static string? Normalize(string? url)
    {
        var text = (url ?? string.Empty).Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;

        return uri.AbsoluteUri.TrimEnd('/');
    }

    /// <summary>
    /// Builds before 2026-12-07 used the emulator/loopback address as the default on every platform, and /device
    /// prefilled it, so phones saved a host that cannot exist outside a developer machine. Only those two exact
    /// values are replaced - a hand-written LAN address is the user's choice and stays.
    /// </summary>
    public static void DropLegacyDefault()
    {
        var saved = Preferences.Get(UrlKey, string.Empty)?.TrimEnd('/');
        if (saved is not null && LegacyDefaults.Contains(saved, StringComparer.OrdinalIgnoreCase))
            Preferences.Set(UrlKey, DefaultUrl);
    }
}
