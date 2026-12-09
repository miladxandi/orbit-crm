using Orbit.Ui.Services;

namespace Orbit.Maui.Services;

/// <summary>
/// The app decides which server it talks to, so the shared login screen may name that address and offer to
/// change it. The value is read per call: /device saves a new one and the next cold start dials it.
/// </summary>
public sealed class NativeAppHost : IAppHost
{
    public bool IsNativeApp => true;

    public string? ApiBaseUrl => DeviceSettings.ReadUrl();
}
