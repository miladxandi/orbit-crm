using Orbit.Application.Common;

namespace Orbit.ApiClient.Http;

/// <summary>
/// A failure the API reported that has no server-side equivalent type: an unexpected status code, a
/// transport error or a payload we could not read. Documented failures are translated into
/// <see cref="DomainRuleException"/>, <see cref="ForbiddenException"/> or
/// <see cref="NotFoundException"/> instead, so UI catch blocks behave the same over HTTP as they do
/// when the service runs in-process.
/// </summary>
public sealed class ApiException : Exception
{
    public ApiException(int statusCode, string title, string? detail = null, string? requestUri = null,
        IReadOnlyDictionary<string, string[]>? errors = null)
        : base(BuildMessage(statusCode, title, detail))
    {
        StatusCode = statusCode;
        Title = title;
        Detail = detail;
        RequestUri = requestUri;
        Errors = errors ?? Empty;
    }

    private static readonly IReadOnlyDictionary<string, string[]> Empty =
        new Dictionary<string, string[]>();

    /// <summary>HTTP status returned by the API.</summary>
    public int StatusCode { get; }

    /// <summary>Short human label from the server (Persian).</summary>
    public string Title { get; }

    /// <summary>Longer explanation from the server, safe to show as a toast body.</summary>
    public string? Detail { get; }

    /// <summary>Path that failed, useful in logs.</summary>
    public string? RequestUri { get; }

    /// <summary>Field level messages when the server sent them.</summary>
    public IReadOnlyDictionary<string, string[]> Errors { get; }

    public bool IsUnauthorized => StatusCode == 401;

    public bool IsNotFound => StatusCode == 404;

    /// <summary>
    /// A transport failure has no status to quote; adding «(0)» to a sentence that is already the whole answer
    /// would look like a code someone forgot to explain.
    /// </summary>
    private static string BuildMessage(int status, string title, string? detail)
        => status <= 0
            ? title
            : string.IsNullOrWhiteSpace(detail) ? $"{title} ({status})" : $"{title}: {detail}";
}
