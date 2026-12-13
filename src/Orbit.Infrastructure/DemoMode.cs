using Microsoft.Extensions.Configuration;
using Orbit.Application.Common;

namespace Orbit.Infrastructure;

/// <summary>
/// Reads the <c>IS_DEMO</c> switch and tracks the one exception to it.
/// <para>
/// The value is written as <c>on</c> rather than <c>true</c> because a demo is switched on by somebody
/// at a keyboard on a server, and <c>GetValue&lt;bool&gt;</c> throws on <c>"on"</c>. Anything that is not
/// a recognised affirmative — including a missing variable and a typo — means the process is a normal
/// deployment. Defaulting to off is the only safe direction for a flag that disables saving.
/// </para>
/// </summary>
public sealed class DemoMode : IDemoMode
{
    /// <summary>The variable the operator sets: <c>IS_DEMO=on</c>.</summary>
    public const string EnvironmentKey = "IS_DEMO";

    /// <summary>The equivalent inside <c>appsettings.json</c>: <c>Orbit:Demo:Enabled</c>.</summary>
    public const string ConfigKey = "Orbit:Demo:Enabled";

    /// <summary>Machine-readable tag on a refusal, so a client can recognise one without matching prose.</summary>
    public const string RefusalCode = "demo_readonly";

    /// <summary>What the visitor is told when a change is refused.</summary>
    public const string RefusalNotice = "این نسخه نمایشی است؛ در نسخه دمو هیچ چیز تغییر نمی‌کند.";

    /// <summary>Short label for the banner in the shell.</summary>
    public const string BannerLabel = "نسخه نمایشی";

    /// <summary>
    /// Ambient, not instance: several <see cref="DemoMode"/> objects legitimately describe the same
    /// process (the seeder scope, an MCP filter built from configuration), and a scope opened in one
    /// must be honoured by the guard whichever instance it was handed.
    /// </summary>
    private static readonly AsyncLocal<bool> SystemWrites = new();

    public DemoMode(IConfiguration config)
    {
        Enabled = IsOn(config[EnvironmentKey]) || IsOn(config[ConfigKey]);
    }

    public bool Enabled { get; }

    public string Notice => RefusalNotice;

    public bool AllowsWrites => !Enabled || SystemWrites.Value;

    public IDisposable AllowSystemWrites() => new Scope();

    /// <summary>
    /// The spellings an operator realistically types. Deliberately case- and space-insensitive, and
    /// silent about everything else: an unrecognised value is off, never a crash on startup.
    /// </summary>
    private static bool IsOn(string? value)
    {
        var text = value?.Trim().ToLowerInvariant();
        return text is "on" or "1" or "true" or "yes" or "y" or "da" or "بله";
    }

    private sealed class Scope : IDisposable
    {
        private readonly bool previous = SystemWrites.Value;
        private bool done;

        public Scope() => SystemWrites.Value = true;

        public void Dispose()
        {
            if (done) return;
            done = true;
            SystemWrites.Value = previous;
        }
    }
}
