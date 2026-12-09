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
}

/// <summary>The web host: the address comes from the URL bar and from the operator's DNS, not from this page.</summary>
public sealed class BrowserAppHost : IAppHost
{
    public bool IsNativeApp => false;

    public string? ApiBaseUrl => null;
}
