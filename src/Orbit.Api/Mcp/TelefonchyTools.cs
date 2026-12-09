using System.ComponentModel;
using ModelContextProtocol.Server;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.Api.Mcp;

/// <summary>
/// Read-side access to the cloud phone. Deliberately no click-to-dial and no analysis requests: those cost
/// provider quota and place a real call, so they stay on the screen where a person presses the button.
/// </summary>
[McpServerToolType]
public sealed class TelefonchyTools(
    ICurrentUser current,
    ITelefonchyService phone) : OrbitMcpTools(current)
{
    [McpServerTool(Name = "orbit_phone_status", ReadOnly = true)]
    [Description("Is the cloud phone connected, which base/service id it points at, and the webhook URLs the " +
                 "provider panel must be given. Never returns the token.")]
    public Task<TelefonchyStatusDto> Status(CancellationToken ct = default)
        => phone.GetStatusAsync(ct);

    [McpServerTool(Name = "orbit_phone_overview", ReadOnly = true)]
    [Description("Phone system at a glance: counters, lines, extensions and which operators are logged in.")]
    public Task<TelefonchyOverviewDto> Overview(CancellationToken ct = default)
        => phone.OverviewAsync(ct);

    [McpServerTool(Name = "orbit_phone_calls", ReadOnly = true)]
    [Description("Call detail records from the phone system, newest first, with the CRM record each one was " +
                 "matched to. Numbers are as the provider wrote them.")]
    public Task<PagedResult<TelefonchyCallDto>> Calls(
        [Description("incoming | outgoing, matched against the provider's own wording.")] string? direction = null,
        [Description("Provider status text, e.g. answered / busy / failed.")] string? status = null,
        [Description("Unmatched | MatchedByExtension | MatchedByPhone | MatchByText | Manual | Ignored.")]
        string? matchState = null,
        [Description("None | Requested | Running | Completed | Failed.")] string? analysisState = null,
        [Description("Only calls that have a recording on the provider.")] bool? hasRecording = null,
        [Description("Person id (GUID) the call was matched to.")] string? contactId = null,
        [Description("Customer id (GUID) the call was matched to.")] string? accountId = null,
        [Description("Lead id (GUID).")] string? leadId = null,
        [Description("Extension number, e.g. 102.")] string? exten = null,
        [Description("Window start, ISO-8601 UTC.")] string? fromUtc = null,
        [Description("Window end, ISO-8601 UTC.")] string? toUtc = null,
        [Description("Free text over numbers and names.")] string? query = null,
        [Description("1-based page number.")] int page = 1,
        [Description("Rows per page, 1-50. Default 10.")] int? pageSize = null,
        CancellationToken ct = default)
        => phone.ListCallsAsync(new TelefonchyCallFilters
        {
            Q = Optional(query),
            Dir = DirArg(null, "desc"),
            Page = Page(page),
            PageSize = Size(pageSize),
            Direction = Optional(direction),
            Status = Optional(status),
            MatchState = OptionalEnum<TelefonchyMatchState>(matchState, "matchState"),
            AnalysisState = OptionalEnum<TelefonchyAnalysisState>(analysisState, "analysisState"),
            HasRecording = hasRecording,
            ContactId = OptionalGuid(contactId, "contactId"),
            AccountId = OptionalGuid(accountId, "accountId"),
            LeadId = OptionalGuid(leadId, "leadId"),
            Exten = Optional(exten),
            FromUtc = OptionalUtc(fromUtc, "fromUtc"),
            ToUtc = OptionalUtc(toUtc, "toUtc")
        }, ct);

    [McpServerTool(Name = "orbit_phone_voicemails", ReadOnly = true)]
    [Description("Voicemails still on the provider, with who fetched them and whether they were heard.")]
    public Task<IReadOnlyList<TelefonchyVoicemailDto>> Voicemails(CancellationToken ct = default)
        => phone.ListVoicemailsAsync(ct);

    [McpServerTool(Name = "orbit_phone_sync")]
    [Description("Pulls new call detail records from the provider now, instead of waiting for the background " +
                 "schedule. Returns how many were fetched, created, updated and matched. Rate limit is 60 " +
                 "provider requests a minute, so call it once, not in a loop.")]
    public Task<TelefonchySyncResultDto> Sync(CancellationToken ct = default)
        => phone.SyncCallsAsync(ct);
}
