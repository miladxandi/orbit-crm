using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Orbit.Infrastructure.Auth;

namespace Orbit.Api.Auth;

/// <summary>
/// Feeds the JWT validator the same signing key and claim types that
/// <see cref="TokenService"/> minted, so no setting is duplicated by hand.
/// </summary>
public sealed class JwtBearerSetup(TokenService tokens) : IConfigureNamedOptions<JwtBearerOptions>
{
    public void Configure(string? name, JwtBearerOptions options)
    {
        if (name is not (null or JwtBearerDefaults.AuthenticationScheme)) return;
        Configure(options);
    }

    public void Configure(JwtBearerOptions options)
    {
        options.TokenValidationParameters = tokens.ValidationParameters;

        // Claim types are written with their full names by TokenService and are mapped back
        // inbound by the default handler; HttpCurrentUser reads those mapped types.
        options.MapInboundClaims = true;
        options.RequireHttpsMetadata = false;
    }
}
