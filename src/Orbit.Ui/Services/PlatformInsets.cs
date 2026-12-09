namespace Orbit.Ui.Services;

/// <summary>A band a native host paints over the page, in CSS pixels.</summary>
public readonly record struct PlatformInsets(int TopPx, int BottomPx);

/// <summary>
/// How a hybrid shell (MAUI) tells the shared UI about the system bars it draws under. A plain browser
/// needs none of this: it answers <c>env(safe-area-inset-*)</c> on its own, so the web host keeps the
/// silent default and the strip collapses to zero height.
/// </summary>
public interface IPlatformInsets
{
    PlatformInsets Current { get; }

    /// <summary>Raised whenever the host measures something new, e.g. after a rotation.</summary>
    event Action? Changed;
}

/// <summary>Nothing to report: the layout falls back to the CSS env() values.</summary>
public sealed class NoPlatformInsets : IPlatformInsets
{
    public PlatformInsets Current => default;

    // Declared with empty accessors so the class stays warning-free without the no-op event warning.
    public event Action? Changed { add { } remove { } }
}
