using Microsoft.AspNetCore.Authorization;

namespace Orbit.Api.Filters;

/// <summary>Named policies that are not a single permission code.</summary>
public static class Policies
{
    public const string SignIn = "orbit:signed-in";
    public const string Administrator = "orbit:administrator";
    public const string ManagerOrAdministrator = "orbit:manager-or-administrator";

    public static string For(string permission) => $"orbit:perm:{permission}";
}

/// <summary>
/// Gates an action on one permission code. The codes ride in the access token, so a revoked
/// permission stops working as soon as the token is refreshed.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequirePermissionAttribute : AuthorizeAttribute
{
    public RequirePermissionAttribute(string permission)
    {
        Permission = permission;
        Policy = Policies.For(permission);
    }

    /// <summary>The raw permission code, useful for tests and API documentation.</summary>
    public string Permission { get; }
}
