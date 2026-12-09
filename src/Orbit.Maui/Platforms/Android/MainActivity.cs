using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using AndroidX.Core.View;
using Orbit.Maui.Services;

namespace Orbit.Maui;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    // The palette is remembered natively so a cold start in dark mode does not begin with dark icons.
    private const string ThemeStore = "orbit.theme";
    private const string ThemeDarkKey = "dark";

    // Smallest status bar Android ships (dp, i.e. CSS px here). Only a floor: a real reading always wins.
    private const int MinStatusBarCssPx = 24;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        NativeTheme.Seed(ReadStoredDark());
        ApplyEdgeToEdge();
        ApplyBarAppearance();
        ReportInsets();

        // Insets are dispatched with the first layout pass, and the window is not attached yet at this point,
        // so the reading above can still be the fallback. Queue one for after the decor is measured.
        Window?.DecorView?.Post(ReportInsets);

        // The page can change palette without the activity changing, and the clock has to stay readable.
        NativeTheme.Changed += OnThemeChanged;
    }

    protected override void OnResume()
    {
        base.OnResume();

        // RootWindowInsets only settles once the window is attached, so the first pass may have had to use
        // the dimension fallback; this one reads the real bars. Another app may also have reset appearance.
        ReportInsets();
        ApplyBarAppearance();
    }

    public override void OnConfigurationChanged(Android.Content.Res.Configuration? newConfig)
    {
        // Rotation moves notches to the sides and changes the navigation bar.
        base.OnConfigurationChanged(newConfig!);
        ReportInsets();
        ApplyBarAppearance();
    }

    protected override void OnDestroy()
    {
        NativeTheme.Changed -= OnThemeChanged;
        base.OnDestroy();
    }

    private void OnThemeChanged() => RunOnUiThread(ApplyBarAppearance);

    /// <summary>
    /// Gives the web view the whole screen. The page then paints its own band under the status bar
    /// (.orbit-safearea), which is the only way the Persian header can be both sticky and clear of it.
    /// </summary>
    private void ApplyEdgeToEdge()
    {
        var window = Window;
        if (window is null) return;

        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            window.SetDecorFitsSystemWindows(false);
            return;
        }

        var flags = (int)(SystemUiFlags.LayoutFullscreen | SystemUiFlags.LayoutStable);

        if (window.DecorView is { } decor)
        {
            // View.SystemUiFlags is the modern spelling but needs API 34; this branch is the older one.
#pragma warning disable CS0618
            decor.SystemUiVisibility = (StatusBarVisibility)flags;
#pragma warning restore CS0618
        }

        if (OperatingSystem.IsAndroidVersionAtLeast(21))
        {
            window.AddFlags(WindowManagerFlags.DrawsSystemBarBackgrounds);
            window.SetStatusBarColor(Android.Graphics.Color.Transparent);
            window.SetNavigationBarColor(Android.Graphics.Color.Transparent);
        }
    }

    /// <summary>
    /// The one place the icon colour is decided, so the band above it (.orbit-safearea, painted with
    /// --surface) and the clock can never disagree: light theme means dark icons, dark theme means white.
    /// </summary>
    private void ApplyBarAppearance()
    {
        var window = Window;
        if (window is null) return;

        var dark = NativeTheme.IsDark;

        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            var mask = (int)(WindowInsetsControllerAppearance.LightStatusBars |
                             WindowInsetsControllerAppearance.LightNavigationBars);
            window.InsetsController?.SetSystemBarsAppearance(dark ? 0 : mask, mask);
            WriteStoredDark(dark);
            return;
        }

        var flags = (int)(SystemUiFlags.LayoutFullscreen | SystemUiFlags.LayoutStable);
        if (!dark && OperatingSystem.IsAndroidVersionAtLeast(23)) flags |= (int)SystemUiFlags.LightStatusBar;
        if (!dark && OperatingSystem.IsAndroidVersionAtLeast(26)) flags |= (int)SystemUiFlags.LightNavigationBar;

        if (window.DecorView is { } decor)
        {
#pragma warning disable CS0618
            decor.SystemUiVisibility = (StatusBarVisibility)flags;
#pragma warning restore CS0618
        }

        WriteStoredDark(dark);
    }

    private bool ReadStoredDark() =>
        GetSharedPreferences(ThemeStore, FileCreationMode.Private) is { } prefs && prefs.GetBoolean(ThemeDarkKey, false);

    private void WriteStoredDark(bool dark)
    {
        var editor = GetSharedPreferences(ThemeStore, FileCreationMode.Private)?.Edit();
        editor?.PutBoolean(ThemeDarkKey, dark)?.Apply();
    }

    /// <summary>
    /// Top = status bar plus any notch, bottom = navigation bar, converted to CSS pixels.
    /// <para>
    /// Read through <see cref="WindowInsetsCompat"/> whenever the platform can answer: this window draws
    /// edge-to-edge, and the legacy <c>RootWindowInsets.StableInsetTop</c> reports 0 for exactly that case,
    /// which is what lets the header slide under the clock. The result is then floored at a stock status bar,
    /// because this activity always paints behind one — a band of 0 is a missing measurement, never an absent bar.
    /// </para>
    /// </summary>
    private void ReportInsets()
    {
        var decor = Window?.DecorView;
        if (decor is null) return;

        var density = decor.Resources?.DisplayMetrics?.Density ?? 1f;
        if (density <= 0f) density = 1f;

        var topPx = DimensionPx("status_bar_height");
        var bottomPx = 0;

        if (ViewCompat.GetRootWindowInsets(decor) is { } compat)
        {
            if (compat.GetInsets(WindowInsetsCompat.Type.StatusBars() |
                                 WindowInsetsCompat.Type.DisplayCutout()) is { } top)
            {
                topPx = Math.Max(topPx, top.Top);
            }

            if (compat.GetInsets(WindowInsetsCompat.Type.NavigationBars()) is { } bottom)
            {
                bottomPx = Math.Max(bottomPx, bottom.Bottom);
            }
        }
        else if (decor.RootWindowInsets is { } legacy)
        {
            topPx = Math.Max(topPx, legacy.StableInsetTop);
            bottomPx = legacy.StableInsetBottom;

            if (OperatingSystem.IsAndroidVersionAtLeast(28))
                topPx = Math.Max(topPx, legacy.DisplayCutout?.SafeInsetTop ?? 0);
        }

        NativeInsets.Update(Math.Max(ToCssPx(topPx, density), MinStatusBarCssPx), ToCssPx(bottomPx, density));
    }

    private int DimensionPx(string name)
    {
        var resources = Resources;
        if (resources is null) return 0;

        var id = resources.GetIdentifier(name, "dimen", "android");
        return id > 0 ? resources.GetDimensionPixelSize(id) : 0;
    }

    private static int ToCssPx(int devicePx, float density) => (int)Math.Round(devicePx / density);
}
