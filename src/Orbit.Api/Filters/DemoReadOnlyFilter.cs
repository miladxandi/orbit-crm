using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Orbit.Application.Common;
using Orbit.Infrastructure;

namespace Orbit.Api.Filters;

/// <summary>
/// Marks a request that changes nothing even though it does not use a safe verb.
/// <para>
/// The demo guard works by verb because that is the only place a write can be recognised without teaching
/// every controller about the switch. A handful of endpoints are genuinely read-only yet take a body — the
/// message composer's preview being the one a visitor needs — and those say so here instead of being
/// refused for the shape of their request.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class DemoWritesAllowedAttribute : Attribute;

/// <summary>
/// Refuses every state-changing request while <c>IS_DEMO</c> is on.
/// <para>
/// A resource filter runs before model binding, so the refusal costs nothing: no service is constructed, no
/// provider is dialled, and no record is half-written before the guard notices. Reads, and with them every
/// form, dialog and export, are untouched — the demo is meant to be clicked through, only not changed.
/// </para>
/// <para>
/// Login and its two siblings are opted in. They answer POST because they are commands, but signing in is
/// the one thing a visitor has to be able to do, and the session row it writes is exempt in
/// <see cref="DemoWriteGuardInterceptor"/> for the same reason.
/// </para>
/// </summary>
public sealed class DemoReadOnlyFilter(IDemoMode demo) : IResourceFilter
{
    private static readonly string[] SafeMethods = [HttpMethods.Get, HttpMethods.Head, HttpMethods.Options];

    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        if (!demo.Enabled) return;

        var request = context.HttpContext.Request;
        if (Array.IndexOf(SafeMethods, request.Method) >= 0) return;
        if (context.ActionDescriptor.EndpointMetadata.Any(m => m is DemoWritesAllowedAttribute)) return;

        context.Result = new ObjectResult(new ApiError
        {
            Status = StatusCodes.Status400BadRequest,
            Title = DemoMode.BannerLabel,
            Detail = demo.Notice,
            // The same tag the save guard throws with and the MCP filter prefixes its tool error with, so one
            // demo refusal looks identical from the browser, from a script and from an AI client.
            Code = DemoMode.RefusalCode
        }) { StatusCode = StatusCodes.Status400BadRequest };
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
