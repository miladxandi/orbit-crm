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
