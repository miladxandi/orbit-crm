using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Orbit.Application.Common;
using Orbit.Domain;
using Orbit.Domain.Identity;
using Orbit.Application;

namespace Orbit.Infrastructure.Auth;

/// <summary>
/// Resolves the caller from the bearer token claims. Permission checks read the
/// claims (no database round trip); the team member list is loaded once per request.
/// </summary>
public class HttpCurrentUser(
    IHttpContextAccessor accessor,
    IServiceProvider services) : ICurrentUser
{
    // Read on every access: a policy with more than one scheme (the bearer token and an API key)
    // publishes its identity during authorization, which can be after this object was constructed.
    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;
    private IReadOnlyCollection<Guid>? teamOwnerIds;
    private string[]? permissions;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public Guid? UserId =>
        Guid.TryParse(Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public string UserName => Principal?.FindFirstValue(ClaimTypes.Name) ?? string.Empty;

    public string DisplayName => Principal?.FindFirstValue(TokenService.DisplayNameClaim) ?? UserName;

    public UserRole Role
    {
        get
        {
            var raw = Principal?.FindFirstValue(ClaimTypes.Role);
            return Enum.TryParse<UserRole>(raw, out var role) ? role : UserRole.SalesRepresentative;
        }
    }

    public DataScope Scope => DataScopes.For(Role);

    public bool Has(string permission) => PermissionsList.Contains(permission);

    public IReadOnlyCollection<Guid> TeamOwnerIds => teamOwnerIds ??= LoadTeamOwnerIds();

    private string[] PermissionsList => permissions ??= ResolvePermissions();

    private string[] ResolvePermissions()
    {
        var fromClaims = Principal?.FindAll(TokenService.PermissionClaim).Select(c => c.Value).ToArray() ?? [];
        return fromClaims.Length > 0 ? fromClaims : Permissions.For(Role).ToArray();
    }

    // Resolved lazily: the DbContext itself depends on ICurrentUser.
    private IReadOnlyCollection<Guid> LoadTeamOwnerIds()
    {
        if (Scope != DataScope.Team || UserId is not { } managerId) return [];
        if (services.GetService(typeof(OrbitDbContext)) is not OrbitDbContext db) return [];

        return db.Users
            .Where(u => u.ManagerId == managerId || u.Id == managerId)
            .Select(u => u.Id)
            .ToList();
    }
}

/// <summary>Used by background jobs and seeding where nobody is logged in.</summary>
public class SystemCurrentUser : ICurrentUser
{
    public Guid? UserId => null;
    public string UserName => "system";
    public string DisplayName => "system";
    public UserRole Role => UserRole.Administrator;
    public bool IsAuthenticated => false;
    public DataScope Scope => DataScope.All;
    public IReadOnlyCollection<Guid> TeamOwnerIds => [];
    public bool Has(string permission) => true;
}
