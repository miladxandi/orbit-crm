using Orbit.ApiClient;
using Orbit.ApiClient.Auth;
using Orbit.Ui.Services;

namespace Orbit.Maui.Services;

/// <summary>
/// The app decides which server it talks to, and it may change its mind while it runs. The address lives in the
/// one options instance the client was registered with, and every pooled HttpClient is built from that instance
/// again on its next use, so re-pointing it here is enough - no restart, no second configuration anywhere.
/// </summary>
public sealed class NativeAppHost(OrbitClientOptions options, ITokenStore tokens) : IAppHost
{
    public bool IsNativeApp => true;

    public string? ApiBaseUrl => DeviceSettings.ReadUrl();

    public string? DefaultApiBaseUrl => DeviceSettings.DefaultUrl;

    public bool UsesDefaultServer => SameServer(DeviceSettings.ReadUrl(), DeviceSettings.DefaultUrl);

    public Task<string?> UseServerAsync(string url, CancellationToken ct = default) => ApplyAsync(url, ct);

    public Task<string?> UseDefaultServerAsync(CancellationToken ct = default)
        => ApplyAsync(DeviceSettings.DefaultUrl, ct);

    private async Task<string?> ApplyAsync(string url, CancellationToken ct)
    {
        var normalized = DeviceSettings.Normalize(url);
        if (normalized is null) return DeviceSettings.InvalidUrlNotice;

        // The token was issued by whoever the app was pointed at; a different server cannot read it, and an
        // error saying so is worse than simply asking for a login again.
        var moved = !SameServer(normalized, DeviceSettings.ReadUrl());

        DeviceSettings.SaveUrl(normalized);
        options.BaseAddress = new Uri(normalized + "/", UriKind.Absolute);
        if (moved)
        {
            try
            {
                await tokens.ClearAsync(ct);
            }
            catch (Exception)
            {
                // A keychain that refuses to be wiped must not keep the app on the old server. The leftover
                // token simply will not verify there, and the client ends that session on the first call.
            }
        }

        return null;
    }

    /// <summary>Two addresses count as the same server when only the trailing slash or the case differ.</summary>
    private static bool SameServer(string? left, string? right)
        => string.Equals(left?.TrimEnd('/'), right?.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}
