using System.ComponentModel;
using ModelContextProtocol.Server;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.Api.Mcp;

[McpServerToolType]
public sealed class TeamTools(
    ICurrentUser current,
    ITeamService team,
    ISettingsService settings) : OrbitMcpTools(current)
{
    [McpServerTool(Name = "orbit_team_members", ReadOnly = true)]
    [Description("The sales team: who is active, their role, manager and open pipeline. Use the ids here as " +
                 "ownerId when assigning leads, customers, deals, calls or tasks.")]
    public Task<IReadOnlyList<TeamMemberDto>> Members(
        [Description("Include deactivated accounts too.")] bool includeInactive = false,
        CancellationToken ct = default)
        => team.ListAsync(includeInactive, ct);

    [McpServerTool(Name = "orbit_audit_log", ReadOnly = true)]
    [Description("Who changed what: create/edit/delete/assign entries with the record type, id and user. " +
                 "Needs audit.view.")]
    public Task<IReadOnlyList<AuditLogDto>> Audit(
        [Description("Free text over user and action.")] string? query = null,
        [Description("Record type, e.g. Lead | Account | Contact | Opportunity | Call | Task | User.")]
        string? entityType = null,
        [Description("id (GUID) of the record that changed.")] string? entityId = null,
        [Description("User id (GUID) whose actions to show.")] string? userId = null,
        [Description("Window start, ISO-8601 UTC.")] string? fromUtc = null,
        [Description("Window end, ISO-8601 UTC.")] string? toUtc = null,
        [Description("1-based page number.")] int page = 1,
        [Description("Rows per page, 1-50. Default 10.")] int? pageSize = null,
        CancellationToken ct = default)
        => team.AuditAsync(new AuditLogFilters
        {
            Q = Optional(query),
            Dir = DirArg(null, "desc"),
            Page = Page(page),
            PageSize = Size(pageSize),
            EntityType = Optional(entityType),
            EntityId = OptionalGuid(entityId, "entityId"),
            UserId = OptionalGuid(userId, "userId"),
            FromUtc = OptionalUtc(fromUtc, "fromUtc"),
            ToUtc = OptionalUtc(toUtc, "toUtc")
        }, ct);

    [McpServerTool(Name = "orbit_list_stages", ReadOnly = true)]
    [Description("The pipeline stages in board order, each with its default probability and whether it is a " +
                 "won or lost column. stageId for orbit_create_deal and orbit_move_deal_stage comes from here.")]
    public Task<IReadOnlyList<PipelineStageDto>> Stages(CancellationToken ct = default)
        => settings.ListStagesAsync(ct);

    [McpServerTool(Name = "orbit_list_sources", ReadOnly = true)]
    [Description("Lead sources (channels) with how many leads each brought. Use the id as leadSourceId.")]
    public Task<IReadOnlyList<LeadSourceDto>> Sources(CancellationToken ct = default)
        => settings.ListSourcesAsync(ct);

    [McpServerTool(Name = "orbit_money_context", ReadOnly = true)]
    [Description("The workspace default currency and every configured currency with its rate and symbol — " +
                 "needed to read the amount fields the other tools return.")]
    public Task<MoneyContextDto> Money(CancellationToken ct = default)
        => settings.GetMoneyContextAsync(ct);

    [McpServerTool(Name = "orbit_workspace_settings", ReadOnly = true)]
    [Description("Workspace name, time zone and default currency.")]
    public Task<WorkspaceSettingsDto> Workspace(CancellationToken ct = default)
        => settings.GetWorkspaceAsync(ct);
}
