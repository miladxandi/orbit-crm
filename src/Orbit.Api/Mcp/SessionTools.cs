using System.ComponentModel;
using ModelContextProtocol.Server;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.Api.Mcp;

[McpServerToolType]
public sealed class SessionTools(
    ICurrentUser current,
    IGlobalSearchService search) : OrbitMcpTools(current)
{
    public sealed record WhoAmiResult(
        Guid UserId,
        string UserName,
        string DisplayName,
        UserRole Role,
        DataScope Scope,
        int TeamSize,
        IReadOnlyList<string> Permissions);

    /// <summary>The permission codes the token really carries, not the role defaults.</summary>
    [McpServerTool(Name = "orbit_whoami", ReadOnly = true)]
    [Description("Reports who the connected Orbit user is: display name, role, data scope, and every " +
                 "permission code the account holds. Call this first; it decides which records the other " +
                 "tools can see.")]
    public WhoAmiResult WhoAmi()
        => new(ActorId, Current.UserName, Current.DisplayName, Current.Role, Current.Scope,
            Current.TeamOwnerIds.Count,
            Permissions.All.Where(Current.Has).ToList());

    [McpServerTool(Name = "orbit_search", ReadOnly = true)]
    [Description("Fast name/phone/email/company lookup across customers, people, leads and deals. Returns " +
                 "each hit with its record id and the page route. Use this to turn something a person said " +
                 "into an id before calling the detail tools. Persian queries work; matching is substring.")]
    public async Task<GlobalSearchDto> Search(
        [Description("Text to look for, e.g. a family name, 0912 number fragment, or company.")] string query,
        [Description("Hits per section (customers/people/leads/deals). Default 5, max 20.")] int take = 5,
        CancellationToken ct = default)
    {
        var text = Optional(query) ?? throw new DomainRuleException("query is required.", "bad_argument");
        return await search.SearchAsync(text, Math.Clamp(take, 1, 20), ct);
    }
}
