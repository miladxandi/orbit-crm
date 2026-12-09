using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Orbit.Ui.Services;

namespace Orbit.Ui;

/// <summary>
/// The stateful services every Orbit screen expects. Both hosts call this right after
/// <c>AddOrbitApiClient</c>; nothing here knows whether the page is running on Web or MAUI.
/// </summary>
public static class OrbitUiServiceCollectionExtensions
{
    public static IServiceCollection AddOrbitUi(this IServiceCollection services)
    {
        // Scoped, because toasts, dialogs and the signed-in profile belong to one browser circuit.
        services.TryAddScoped<ToastService>();
        services.TryAddScoped<ConfirmService>();
        services.TryAddScoped<OrbitSession>();
        services.TryAddScoped<ThemeService>();

        // A hybrid host registers its own measurement before calling this; TryAdd leaves it in place.
        services.TryAddSingleton<IPlatformInsets, NoPlatformInsets>();

        // Same shape for the palette: MAUI answers this so its status bar icons follow the theme.
        services.TryAddSingleton<IThemeHost, NoThemeHost>();

        // And for the shell: only the hybrid host edits its own server address, so only it answers this.
        services.TryAddSingleton<IAppHost, BrowserAppHost>();

        return services;
    }
}
