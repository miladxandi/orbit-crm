using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Orbit.Infrastructure.Auth;

namespace Orbit.Api.Auth;

/// <summary>
/// One fixed one-minute window per caller. A desk client gets a generous budget on purpose — the page sweeps and
/// the mobile app make several calls per screen — while an integration key gets its own smaller one, so a
/// runaway script slows itself down instead of the humans.
/// </summary>
public static class OrbitRateLimiting
{
    private const int WindowSeconds = 60;

    public static IServiceCollection AddOrbitRateLimiting(this IServiceCollection services, IConfiguration config)
    {
        var perCaller = Math.Max(1, config.GetValue("Orbit:RateLimit:PermitPerMinute", 600));
        var perKey = Math.Max(1, config.GetValue("Orbit:RateLimit:ApiKeyPermitPerMinute", 120));

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, ct) =>
            {
                context.HttpContext.Response.Headers.RetryAfter = WindowSeconds.ToString();
                await context.HttpContext.Response.WriteAsJsonAsync(new ProblemDetails
                {
                    Status = StatusCodes.Status429TooManyRequests,
                    Title = "درخواست‌ها بیش از حد مجاز",
                    Detail = "در این دقیقه بیشتر از سهم خودتان درخواست فرستاده‌اید؛ یک دقیقه دیگر دوباره تلاش کنید."
                }, ct);
            };

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
            {
                // A key is its own partition: revoking or slowing one integration cannot touch another.
                var keyId = http.User.FindFirstValue(ApiKeyAuthenticator.KeyIdClaim);
                var partition = keyId is not null
                    ? "key:" + keyId
                    : http.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } user
                        ? "user:" + user
                        : "ip:" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown");

                var permit = keyId is not null ? perKey : perCaller;

                return RateLimitPartition.GetFixedWindowLimiter(partition, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permit,
                    Window = TimeSpan.FromSeconds(WindowSeconds),
                    QueueLimit = 0,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst
                });
            });
        });

        return services;
    }
}
