using Microsoft.JSInterop;

namespace Orbit.Ui.Services;

/// <summary>The three stored values. Strings because they cross into localStorage and back unchanged.</summary>
public static class ThemeModes
{
    public const string System = "system";
    public const string Light = "light";
    public const string Dark = "dark";
}

/// <summary>
/// Lets a native shell keep its system bars consistent with the palette the page actually painted: dark
/// icons over the light header band, light icons over the dark one. A browser answers
/// <c>prefers-color-scheme</c> itself, so it uses the silent default.
/// </summary>
public interface IThemeHost
{
    void EffectiveChanged(bool dark);
}

public sealed class NoThemeHost : IThemeHost
{
    public void EffectiveChanged(bool dark) { }
}

/// <summary>
/// The live half of the theme. orbit-theme-boot.js has already painted the resolved palette before the
/// first frame, so this service only mirrors what the browser knows, pushes explicit choices back into
/// it, and tells the host when the effective palette flips.
/// </summary>
public sealed class ThemeService : IAsyncDisposable
{
    private readonly IJSRuntime _js;
    private readonly IThemeHost _host;
    private DotNetObjectReference<ThemeService>? _self;

    public ThemeService(IJSRuntime js, IThemeHost host)
    {
        _js = js;
        _host = host;
    }

    /// <summary>What the caller asked for: system, light or dark.</summary>
    public string Mode { get; private set; } = ThemeModes.System;

    /// <summary>What is on screen, which equals Mode only when Mode is not system.</summary>
    public bool EffectiveDark { get; private set; }

    public event Action? Changed;

    /// <summary>
    /// Called once a circuit is on screen. Without it nothing in .NET knows the palette, which is fine
    /// for the web and wrong for a hybrid shell whose status bar has to follow.
    /// </summary>
    public async Task AttachAsync()
    {
        try
        {
            var state = await _js.InvokeAsync<ThemeState>("orbitUi.theme.state");
            Mirror(state.Mode, state.Dark);

            _self ??= DotNetObjectReference.Create(this);
            await _js.InvokeAsync<bool>("orbitUi.theme.bind", _self);
        }
        catch (JSDisconnectedException)
        {
        }
        catch (InvalidOperationException)
        {
            // No JS runtime yet: the page is still painted correctly, only the native bars stay behind.
        }
    }

    public async Task SetModeAsync(string mode)
    {
        var next = mode is ThemeModes.Light or ThemeModes.Dark ? mode : ThemeModes.System;

        try
        {
            var state = await _js.InvokeAsync<ThemeState?>("orbitUi.theme.set", next);
            Mirror(state?.Mode ?? next, state?.Dark ?? next == ThemeModes.Dark);
        }
        catch (JSDisconnectedException)
        {
        }
    }

    /// <summary>The device flipped underneath a "system" preference, or another view changed it.</summary>
    [JSInvokable]
    public void OnThemeChanged(string mode, bool dark) => Mirror(mode, dark);

    public ValueTask DisposeAsync()
    {
        if (_self is not null)
        {
            var reference = _self;
            _self = null;
            _ = Unbind(reference);
        }

        Changed = null;
        return ValueTask.CompletedTask;
    }

    private async Task Unbind(DotNetObjectReference<ThemeService> reference)
    {
        try
        {
            await _js.InvokeAsync<bool>("orbitUi.theme.bind", (object?)null);
        }
        catch (JSDisconnectedException)
        {
        }
        catch (InvalidOperationException)
        {
        }

        reference.Dispose();
    }

    private void Mirror(string mode, bool dark)
    {
        if (mode is not (ThemeModes.System or ThemeModes.Light or ThemeModes.Dark)) mode = ThemeModes.System;

        var flipped = mode != Mode || dark != EffectiveDark;
        Mode = mode;
        EffectiveDark = dark;
        if (!flipped) return;

        _host.EffectiveChanged(dark);
        Changed?.Invoke();
    }

    private sealed record ThemeState(string Mode, bool Dark);
}
