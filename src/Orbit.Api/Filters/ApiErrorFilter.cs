using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Orbit.Application.Common;
using Orbit.Domain.Common;
using Sentry;

namespace Orbit.Api.Filters;

/// <summary>
/// Turns the domain vocabulary into HTTP answers. Clients always receive the same shape, and an unexpected
/// failure never leaks a stack trace: only a sentence the code wrote for a person is allowed to reach the
/// screen, everything else is reported to the error tracker and answered with the generic line.
/// </summary>
public sealed class ApiErrorFilter : IExceptionFilter
{
    private readonly ILogger<ApiErrorFilter> log;

    public ApiErrorFilter(ILogger<ApiErrorFilter> log) => this.log = log;

    public void OnException(ExceptionContext context)
    {
        // A reader that hung up while the response was still being built. Nothing about it is an incident and
        // nobody is left to answer, so it is set aside before the branches below can call it a failure.
        if (context.Exception is OperationCanceledException
            && context.HttpContext.RequestAborted.IsCancellationRequested)
        {
            log.LogWarning("The client left before {Path} was answered", context.HttpContext.Request.Path);
            context.Result = new StatusCodeResult(499);
            context.ExceptionHandled = true;
            return;
        }

        var (status, title, detail, code) = context.Exception switch
        {
            ForbiddenException ex => (StatusCodes.Status403Forbidden, "دسترسی مجاز نیست", ex.Message, "forbidden"),
            NotFoundException ex => (StatusCodes.Status404NotFound, "رکورد پیدا نشد", ex.Message, "not_found"),
            DomainRuleException ex => (StatusCodes.Status400BadRequest, "قانون کسب‌وکار", ex.Message, ex.Code),
            // A refusal a rule wrote. The sentence was composed for whoever is filling in the form, so it may
            // travel; the plain InvalidOperationException underneath cannot, because that text is a library
            // explaining itself to a developer.
            BusinessRuleException ex => (StatusCodes.Status400BadRequest, "عملیات نامعتبر", ex.Message, "invalid_operation"),
            // Worth a 400, but the framework's sentence names a parameter and a type rather than a mistake.
            ArgumentException => (StatusCodes.Status400BadRequest, "ورودی نامعتبر",
                "یکی از مقادیر ارسالی معتبر نیست.", "bad_request"),
            _ => (0, "", "", "")
        };

        if (status == 0)
        {
            log.LogError(context.Exception, "Unhandled error while serving {Path}",
                context.HttpContext.Request.Path);
            // The one place this failure becomes visible to whoever runs the server: it is handled right here,
            // so the tracker's own middleware never gets a chance to see it.
            SentrySdk.CaptureException(context.Exception);
            context.Result = new ObjectResult(new ApiError
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "خطای غیرمنتظره",
                Detail = "خطا در سرور رخ داد و ثبت شد. اگر تکرار شد، با مدیر سیستم تماس بگیرید.",
                Code = "internal_error"
            }) { StatusCode = StatusCodes.Status500InternalServerError };
            context.ExceptionHandled = true;
            return;
        }

        context.Result = new ObjectResult(new ApiError
        {
            Status = status, Title = title, Detail = detail, Code = code
        })
        {
            StatusCode = status
        };
        context.ExceptionHandled = true;
    }
}

/// <summary>The single error body every endpoint returns.</summary>
public sealed record ApiError
{
    public int Status { get; init; }

    public required string Title { get; init; }

    public required string Detail { get; init; }

    /// <summary>
    /// The stable English tag behind the Persian sentence — <c>demo_readonly</c>, <c>not_found</c>,
    /// <c>forbidden</c>, <c>validation</c>, or the code a business rule was thrown with. It exists so a client
    /// can branch on what happened instead of comparing prose that is allowed to be reworded.
    /// </summary>
    public string? Code { get; init; }

    public Dictionary<string, string[]>? Errors { get; init; }
}
