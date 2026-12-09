using Orbit.Ui.Services;

namespace Orbit.Maui.Services;

/// <summary>
/// What the page decided to paint, held where the Android activity can read it. The web view cannot reach
/// the system bars, and the activity cannot see CSS, so this tiny store is the whole contract between them.
/// </summary>
public static class NativeTheme
{
    public static bool IsDark { get; private set; }

    public static event Action? Changed;

    /// <summary>Restores the last known palette before the first frame, so the clock is never unreadable.</summary>
    public static void Seed(bool dark) => IsDark = dark;

    public static void Set(bool dark)
    {
        if (IsDark == dark) return;

        IsDark = dark;
        Changed?.Invoke();
    }
}

/// <summary>The bridge Orbit.Ui asks for; MainActivity listens to the same store.</summary>
public sealed class NativeThemeHost : IThemeHost
{
    public void EffectiveChanged(bool dark) => NativeTheme.Set(dark);
}
