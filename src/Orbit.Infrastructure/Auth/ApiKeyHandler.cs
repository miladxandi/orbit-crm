using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using System.Text.Encodings.Web;

namespace Orbit.Infrastructure.Auth;

/// <summary>Nothing to configure today; the scheme exists so the handler can be added like any other.</summary>
public class ApiKeyOptions : AuthenticationSchemeOptions
{
}

/// <summary>
/// Second authentication scheme for the API: an <c>X-Orbit-Key</c> header (or a bearer value starting with
/// <c>orbit_</c>) authenticates as the key's owner. When neither is present it answers <em>no result</em> rather
/// than a failure, which is what lets the bearer token scheme take the request instead — the desktop and mobile
/// hosts keep signing in exactly as before.
/// </summary>
public sealed class ApiKeyHandler(IOptionsMonitor<ApiKeyOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, ApiKeyAuthenticator keys)
    : AuthenticationHandler<ApiKeyOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        StringValues header = Request.Headers[ApiKeyAuthenticator.HeaderName];
        var raw = ApiKeyAuthenticator.ReadFrom(header.ToString(), Request.Headers.Authorization.ToString());
        if (raw is null) return AuthenticateResult.NoResult();

        var principal = await keys.ResolveAsync(raw, Context.RequestAborted);
        if (principal is null) return AuthenticateResult.NoResult();

        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }
}
