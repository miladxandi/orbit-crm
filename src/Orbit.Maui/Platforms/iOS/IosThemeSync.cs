using Foundation;
using Orbit.Maui.Services;
using UIKit;

namespace Orbit.Maui;

/// <summary>
/// The iOS half of the theme contract — what MainActivity does on Android. The page owns the palette and this
/// mirrors it onto the windows of every scene, so the status bar icons, the safe-area band and the header can
/// never end up the same colour. Overriding the trait also makes the web view's prefers-color-scheme agree
/// with what the app is already painting.
/// </summary>
internal static class IosThemeSync
{
    private const string StoredPaletteKey = "orbit.theme.palette";
    private const string DarkValue = "dark";
    private const string LightValue = "light";

    public static void Start()
    {
        NativeTheme.Seed(ColdStartDark(out var remembered));
        if (remembered) Apply(NativeTheme.IsDark);

        NativeTheme.Changed += OnThemeChanged;
    }

    private static void OnThemeChanged() =>
        UIApplication.SharedApplication.InvokeOnMainThread(() => Apply(NativeTheme.IsDark));

    private static void Apply(bool dark)
    {
        var style = dark ? UIUserInterfaceStyle.Dark : UIUserInterfaceStyle.Light;

        // The scene has no override of its own in the bindings — each window of the scene carries the trait.
        foreach (var scene in UIApplication.SharedApplication.ConnectedScenes.AsEnumerable<UIScene>())
        {
            if (scene is not UIWindowScene windowScene) continue;

            foreach (var window in windowScene.Windows) window.OverrideUserInterfaceStyle = style;
        }

        NSUserDefaults.StandardUserDefaults.SetString(dark ? DarkValue : LightValue, StoredPaletteKey);
    }

    /// <summary>
    /// The palette saved on the last run when there is one — otherwise what the device is set to now. Reading
    /// the stored value keeps a cold start in dark mode from beginning with dark icons over a dark band.
    /// </summary>
    private static bool ColdStartDark(out bool remembered)
    {
        var stored = NSUserDefaults.StandardUserDefaults.StringForKey(StoredPaletteKey);
        remembered = stored == DarkValue || stored == LightValue;
        return stored == DarkValue;
    }
}
