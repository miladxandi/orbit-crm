using System.Text.Json;
using Orbit.Application.Common;

namespace Orbit.ApiClient.Http;

/// <summary>
/// Reads the documented error body — <c>{ status, title, detail, errors }</c> — and re-throws the
/// exception type the in-process services would have thrown. Without this mapping every page would
/// need an HTTP-aware catch block, which is exactly the host-specific code the client exists to hide.
/// </summary>
internal static class ApiErrorMapper
{
    private const int BodyLimit = 4096;

    public static async Task<Exception> MapAsync(HttpResponseMessage response, JsonSerializerOptions json,
        CancellationToken ct)
    {
        var path = response.RequestMessage?.RequestUri?.ToString();

        string body;
        try
        {
            body = await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception)
        {
            return Fallback(response, path, null);
        }

        ApiErrorPayload? payload = TryRead(body, json);

        if (payload is null) return Fallback(response, path, body);

        var status = payload.Status != 0 ? payload.Status : (int)response.StatusCode;
        var title = payload.Title ?? response.ReasonPhrase ?? "خطای نامشخص";

        switch (status)
        {
            case 401:
                return new ApiException(status, title, payload.Detail, path, payload.Errors.ToFlat());

            // ASP.NET model validation never reaches the controllers' own error shape.
            case 400 when IsValidationProblem(payload):
                return new DomainRuleException(FirstFieldError(payload) ?? payload.Detail ?? title,
                    "validation");

            case 400:
                return new DomainRuleException(payload.Detail ?? payload.Errors?.Values
                    .SelectMany(v => v).FirstOrDefault() ?? title, payload.Errors is null ? "rule_violation" : "validation");

            case 403:
                return new ForbiddenException(payload.Detail ?? title);

            case 404:
                return new ApiNotFoundException(response.RequestMessage?.RequestUri, payload.Detail);

            default:
                return new ApiException(status, title, payload.Detail, path, payload.Errors.ToFlat());
        }
    }

    private static ApiErrorPayload? TryRead(string body, JsonSerializerOptions json)
    {
        if (string.IsNullOrWhiteSpace(body)) return new ApiErrorPayload();

        try
        {
            return JsonSerializer.Deserialize<ApiErrorPayload>(body, json);
        }
        catch (JsonException)
        {
            return null; // a gateway or a static-file response, not the API's own error body
        }
    }

    private static Exception Fallback(HttpResponseMessage response, string? path, string? body)
    {
        var snippet = Truncate(body);
        var title = string.IsNullOrWhiteSpace(response.ReasonPhrase)
            ? $"خطای ارتباط با سرور ({(int)response.StatusCode})"
            : response.ReasonPhrase!;

        return new ApiException((int)response.StatusCode, title, snippet, path);
    }

    private static bool IsValidationProblem(ApiErrorPayload payload)
        => payload.Errors is { Count: > 0 }
           && (payload.Type?.Contains("validation", StringComparison.OrdinalIgnoreCase) == true
               || payload.Title?.Contains("validation", StringComparison.OrdinalIgnoreCase) == true
               || payload.Detail is null);

    private static string? FirstFieldError(ApiErrorPayload payload)
    {
        if (payload.Errors is null) return null;

        foreach (var (_, messages) in payload.Errors)
        foreach (var message in messages)
            if (!string.IsNullOrWhiteSpace(message)) return message;

        return null;
    }

    private static string? Truncate(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;

        var trimmed = body.Trim();
        return trimmed.Length <= BodyLimit ? trimmed : string.Concat(trimmed.AsSpan(0, BodyLimit), "…");
    }

    private static IReadOnlyDictionary<string, string[]>? ToFlat(this Dictionary<string, List<string>>? errors)
        => errors is null ? null : errors.ToDictionary(p => p.Key, p => p.Value.ToArray());

    /// <summary>404 that keeps the server's own sentence while remaining a <see cref="NotFoundException"/>.</summary>
    private sealed class ApiNotFoundException(Uri? uri, string? serverMessage)
        : NotFoundException(Resource(uri), Identify(uri))
    {
        private string? ServerMessage { get; } = serverMessage;

        public override string Message => string.IsNullOrWhiteSpace(ServerMessage) ? base.Message : ServerMessage!;

        /// <summary>The collection name from the route, e.g. <c>api/leads/3</c> gives <c>leads</c>.</summary>
        private static string Resource(Uri? uri)
        {
            var segments = uri?.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments is not { Length: > 1 }) return "record";

            return segments[0].Equals("api", StringComparison.OrdinalIgnoreCase) ? segments[1] : segments[0];
        }

        /// <summary>The identifier in the route, falling back to the path so the message stays readable.</summary>
        private static object Identify(Uri? uri)
        {
            var segments = uri?.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [];

            foreach (var segment in segments)
                if (Guid.TryParse(segment, out var guid)) return guid;

            return segments.Length > 0 ? string.Join('/', segments) : "(unknown)";
        }
    }
}

/// <summary>The single error body every Orbit endpoint returns, plus ProblemDetails' extra members.</summary>
internal sealed class ApiErrorPayload
{
    public int Status { get; set; }

    public string? Title { get; set; }

    public string? Detail { get; set; }

    public string? Type { get; set; }

    public Dictionary<string, List<string>>? Errors { get; set; }
}
