using System.Net;
using System.Security.Cryptography;
using System.Text;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Webhooks;

/// <summary>
/// Where Orbit is allowed to make an outbound request. An operator supplies the URL, but the same form is a
/// convenient way to make the server knock on its own internal ports, so the address is checked again before
/// every send rather than only at save time.
/// </summary>
public static class WebhookGuard
{
    /// <summary>
    /// https only, and never a loopback or link-local target, unless <c>AllowInsecure</c> is set on a box that
    /// legitimately posts to itself. Private ranges stay allowed: the audience runs LAN tools next to Orbit and
    /// the endpoint list is already gated by settings.manage.
    /// </summary>
    public static bool IsAllowed(string? url, bool allowInsecure, out string? reason)
    {
        reason = null;

        if (string.IsNullOrWhiteSpace(url))
        {
            reason = "آدرس وب‌هوک خالی است.";
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri is null)
        {
            reason = "آدرس وب‌هوک معتبر نیست.";
            return false;
        }

        var secure = uri.Scheme == Uri.UriSchemeHttps;
        if (!secure && !(allowInsecure && uri.Scheme == Uri.UriSchemeHttp))
        {
            reason = allowInsecure
                ? "آدرس وب‌هوک باید با http:// یا https:// شروع شود."
                : "آدرس وب‌هوک باید https باشد. برای http روی همان سرور، Orbit__Integrations__Webhooks__AllowInsecure را فعال کنید.";
            return false;
        }

        if (uri.Host.Length == 0)
        {
            reason = "آدرس وب‌هوک میزبان ندارد.";
            return false;
        }

        if (IsLocalName(uri.Host))
        {
            if (!allowInsecure)
            {
                reason = "ارسال به خود این ماشین مسدود است.";
                return false;
            }
        }

        if (!IPAddress.TryParse(uri.Host, out var ip)) return true;

        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var octets = ip.GetAddressBytes();

        // 169.254.169.254 and friends: a cloud metadata endpoint is never a legal webhook target.
        if (ip.IsIPv6LinkLocal || IsIPv4LinkLocal(octets))
        {
            reason = "نشانی‌های پیوند-محلی (مانند متادیتای ابر) مجاز نیستند.";
            return false;
        }

        if (IsLoopback(ip, octets))
        {
            if (allowInsecure) return true;
            reason = "ارسال به خود این ماشین مسدود است.";
            return false;
        }

        if (IsUnusable(octets))
        {
            reason = "این نشانی IP برای وب‌هوک مجاز نیست.";
            return false;
        }

        return true;
    }

    /// <summary>A subscription list never carries ping; the test button is allowed through separately.</summary>
    public static bool Subscribed(WebhookEndpoint endpoint, string eventName) =>
        eventName == WebhookEvents.Ping || endpoint.Events.Contains(eventName, StringComparer.Ordinal);

    private static bool IsLocalName(string host) => host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);

    private static bool IsIPv4LinkLocal(byte[] octets) =>
        octets.Length == 4 && octets[0] == 169 && octets[1] == 254;

    private static bool IsLoopback(IPAddress ip, byte[] octets) =>
        octets.Length == 4 ? octets[0] == 127 : IPAddress.IPv6Loopback.Equals(ip);

    /// <summary>0.0.0.0 / :: (bind-any) and 224.0.0.0/4 (multicast) cannot be a destination.</summary>
    private static bool IsUnusable(byte[] octets) =>
        octets.Length == 4
            ? octets[0] == 0 || (octets[0] >= 224 && octets[0] <= 239)
            : octets.All(b => b == 0);
}

/// <summary>
/// The signing half of the contract: one hex key per endpoint, an HMAC over the exact bytes posted. A receiver
/// compares with <see cref="FixedTimeEquals"/> rather than <c>==</c>, and so does Orbit on the way in.
/// </summary>
public static class WebhookSigner
{
    /// <summary>48 hex characters, the same shape as the Telefonchy webhook secret.</summary>
    public static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    public static string Compute(string secret, ReadOnlySpan<byte> body) =>
        "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body)).ToLowerInvariant();
}
