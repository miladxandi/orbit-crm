using Orbit.Ui.Services;

namespace Orbit.Maui.Services;

/// <summary>
/// Android paints its status bar over the web view, and <c>env(safe-area-inset-top)</c> stays 0 there
/// unless the device reports a display cutout. So the platform layer measures the bands into this static
/// store — the activity runs before any Blazor service is reachable — and the shared layout publishes
/// them through <see cref="IPlatformInsets"/>, where orbit-ui.css turns them into the sticky strip.
/// </summary>
public static class NativeInsets
{
    /// <summary>CSS pixels (device-independent), which is what the page lays out in.</summary>
    public static int TopCssPx { get; private set; }

    public static int BottomCssPx { get; private set; }

    public static event Action? Changed;

    public static void Update(int topCssPx, int bottomCssPx)
    {
        if (topCssPx == TopCssPx && bottomCssPx == BottomCssPx) return;

        TopCssPx = topCssPx;
        BottomCssPx = bottomCssPx;
        Changed?.Invoke();
    }
}

/// <summary>The bridge Orbit.Ui asks for; the SafeArea component reads the values on first render.</summary>
public sealed class NativeInsetsService : IPlatformInsets
{
    public PlatformInsets Current => new(NativeInsets.TopCssPx, NativeInsets.BottomCssPx);

    public event Action? Changed
    {
        add => NativeInsets.Changed += value;
        remove => NativeInsets.Changed -= value;
    }
}
