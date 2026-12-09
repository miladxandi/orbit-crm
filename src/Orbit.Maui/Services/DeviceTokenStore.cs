using Orbit.ApiClient.Auth;

namespace Orbit.Maui.Services;

/// <summary>
/// The device keychain holds the bearer tokens: Keystore on Android, DPAPI/Windows Credential storage
/// on Windows. Nothing else on the device reads them, and a logout wipes both entries.
/// </summary>
public static class DeviceTokenStore
{
    private const string AccessKey = "orbit.access";
    private const string RefreshKey = "orbit.refresh";

    public static ITokenStore Create() => new DelegatingTokenStore(ReadAsync, PersistAsync, ClearAsync);

    private static async Task<(string? AccessToken, string? RefreshToken)> ReadAsync(CancellationToken ct)
    {
        var access = await SecureStorage.Default.TryGet(AccessKey);
        var refresh = await SecureStorage.Default.TryGet(RefreshKey);
        return (access, refresh);
    }

    private static async Task PersistAsync(string? accessToken, string? refreshToken)
    {
        await Store(AccessKey, accessToken);
        await Store(RefreshKey, refreshToken);
    }

    private static async Task ClearAsync()
    {
        SecureStorage.Default.Remove(AccessKey);
        SecureStorage.Default.Remove(RefreshKey);
        await Task.CompletedTask;
    }

    private static async Task Store(string key, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            SecureStorage.Default.Remove(key);
            return;
        }

        await SecureStorage.Default.SetAsync(key, value);
    }

    private static async Task<string?> TryGet(this ISecureStorage storage, string key)
    {
        try
        {
            return await storage.GetAsync(key);
        }
        catch (Exception)
        {
            // First run has no entry; a locked keychain must not stop the app from starting.
            return null;
        }
    }
}
