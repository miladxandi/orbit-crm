namespace Orbit.Ui.Services;

/// <summary>
/// The shell a screen runs inside. A native install carries its own server address and can be asked to change it;
/// a browser is already pinned to the origin that served the page, so it has nothing to edit here.
/// </summary>
public interface IAppHost
{
    bool IsNativeApp { get; }

    /// <summary>Where this install dials its login request, or null when the host has no say in it.</summary>
    string? ApiBaseUrl { get; }

    /// <summary>The address a fresh install dials before anyone has typed anything.</summary>
    string? DefaultApiBaseUrl { get; }

    /// <summary>True while this install still points at the shipped server rather than a chosen one.</summary>
    bool UsesDefaultServer { get; }

    /// <summary>
    /// Points this install at another API from now on, including the stored token, which belongs to whoever
    /// issued it. Returns null once applied, or the Persian reason it refused.
    /// </summary>
    Task<string?> UseServerAsync(string url, CancellationToken ct = default);

    /// <summary>Puts the shipped server back and forgets the token the other one issued.</summary>
    Task<string?> UseDefaultServerAsync(CancellationToken ct = default);
}

/// <summary>The web host: the address comes from the URL bar and from the operator's DNS, not from this page.</summary>
public sealed class BrowserAppHost : IAppHost
{
    public bool IsNativeApp => false;

    public string? ApiBaseUrl => null;

    public string? DefaultApiBaseUrl => null;

    public bool UsesDefaultServer => true;

    public Task<string?> UseServerAsync(string url, CancellationToken ct = default)
        => Task.FromResult<string?>("این نسخه نشانی سرور را خودش تعیین نمی‌کند.");

    public Task<string?> UseDefaultServerAsync(CancellationToken ct = default)
        => Task.FromResult<string?>(null);
}
