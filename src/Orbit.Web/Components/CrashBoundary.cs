using Microsoft.AspNetCore.Components.Web;
using Sentry;

namespace Orbit.Web.Components;

/// <summary>
/// The last line of defence for a circuit. Everything a page catches on its own turns into a toast and stays
/// invisible here; what arrives at this boundary is a fault nobody expected — a render that threw, a JS call
/// that came back wrong, a null nobody guarded.
/// <para>
/// Without it, such an exception takes the whole page down and only leaves a line in a server log, while the
/// browser shows a bare error panel. With it, the report goes to the error tracker and the person at the
/// screen gets a sentence instead of a stack trace.
/// </para>
/// </summary>
public sealed class CrashBoundary : ErrorBoundary
{
    protected override Task OnErrorAsync(Exception exception)
    {
        // Deliberately not rethrowing anything toward the client: the markup in App.razor is the only thing
        // this exception produces on the wire.
        SentrySdk.CaptureException(exception);

        return base.OnErrorAsync(exception);
    }
}
