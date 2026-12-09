using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Orbit.Application.Common;

namespace Orbit.Api.Filters;

/// <summary>
/// Turns the domain vocabulary into HTTP answers. Clients always receive the same shape,
/// and an unexpected failure never leaks a stack trace.
/// </summary>
public sealed class ApiErrorFilter : IExceptionFilter
{
    private readonly ILogger<ApiErrorFilter> log;

    public ApiErrorFilter(ILogger<ApiErrorFilter> log) => this.log = log;

    public void OnException(ExceptionContext context)
    {
        var (status, title, detail) = context.Exception switch
        {
            ForbiddenException ex => (StatusCodes.Status403Forbidden, "دسترسی مجاز نیست", ex.Message),
            NotFoundException ex => (StatusCodes.Status404NotFound, "رکورد پیدا نشد", ex.Message),
            DomainRuleException ex => (StatusCodes.Status400BadRequest, "قانون کسب‌وکار", ex.Message),
            InvalidOperationException ex => (StatusCodes.Status400BadRequest, "عملیات نامعتبر", ex.Message),
            ArgumentException ex => (StatusCodes.Status400BadRequest, "ورودی نامعتبر", ex.Message),
            _ => (0, "", "")
        };

        if (status == 0)
        {
            log.LogError(context.Exception, "Unhandled error while serving {Path}",
                context.HttpContext.Request.Path);
            context.Result = new ObjectResult(new ApiError
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "خطای غیرمنتظره",
                Detail = "خطا در سرور رخ داد و ثبت شد. اگر تکرار شد، با مدیر سیستم تماس بگیرید."
            }) { StatusCode = StatusCodes.Status500InternalServerError };
            context.ExceptionHandled = true;
            return;
        }

        context.Result = new ObjectResult(new ApiError { Status = status, Title = title, Detail = detail })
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

    public Dictionary<string, string[]>? Errors { get; init; }
}
