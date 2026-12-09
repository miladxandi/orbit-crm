using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.Api.Controllers;

/// <summary>
/// The authenticated half of the Telefonchy integration. The provider-facing webhook routes live in
/// <see cref="TelefonchyHooksController"/> and carry a URL secret instead of a session.
/// </summary>
[ApiController]
[Route("api/integrations/telefonchy")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class TelefonchyController(ITelefonchyService telefonchy) : ControllerBase
{
    /// <summary>Everything the phone screen shows in one round trip: settings, counters, lines, extensions and operator state.</summary>
    [HttpGet("overview")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(TelefonchyOverviewDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Overview(CancellationToken ct) => Ok(await telefonchy.OverviewAsync(ct));

    /// <summary>Connection settings. The token is write-only, so this reports whether one is set and its last characters.</summary>
    [HttpGet("status")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(TelefonchyStatusDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Status(CancellationToken ct) => Ok(await telefonchy.GetStatusAsync(ct));

    /// <summary>Saves the connection; the answer carries the freshly generated webhook URLs.</summary>
    [HttpPut("settings")]
    [RequirePermission(Permissions.TelefonchyManage)]
    [ProducesResponseType(typeof(TelefonchyStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdateSettings([FromBody] UpdateTelefonchySettingsRequest request,
        CancellationToken ct) => Ok(await telefonchy.UpdateAsync(request, ct));

    /// <summary>Checks the token against the provider's own routes and reports what actually answered.</summary>
    [HttpPost("test")]
    [RequirePermission(Permissions.TelefonchyManage)]
    [ProducesResponseType(typeof(TelefonchyConnectionTestDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Test(CancellationToken ct) => Ok(await telefonchy.TestConnectionAsync(ct));

    /// <summary>Pulled call detail records; the push channel fills the same table, so this only fills the gaps.</summary>
    [HttpPost("sync/calls")]
    [RequirePermission(Permissions.TelefonchyManage)]
    [ProducesResponseType(typeof(TelefonchySyncResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SyncCalls(CancellationToken ct) => Ok(await telefonchy.SyncCallsAsync(ct));

    /// <summary>Refreshes lines, extensions and live operator state from the provider.</summary>
    [HttpPost("sync/directory")]
    [RequirePermission(Permissions.TelefonchyManage)]
    [ProducesResponseType(typeof(TelefonchySyncResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SyncDirectory(CancellationToken ct)
        => Ok(await telefonchy.SyncDirectoryAsync(ct));

    /// <summary>Server-side paging, sorting, filtering and search over the call detail records the caller may see.</summary>
    [HttpGet("calls")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(PagedResult<TelefonchyCallDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListCalls([FromQuery] TelefonchyCallFilters filters, CancellationToken ct)
        => Ok(await telefonchy.ListCallsAsync(filters, ct));

    /// <summary>One call with its raw provider payload and the webhook traffic that describes it.</summary>
    [HttpGet("calls/{id:guid}")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(TelefonchyCallDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetCall(Guid id, CancellationToken ct) => Ok(await telefonchy.GetCallAsync(id, ct));

    /// <summary>Corrects or removes the CRM link of a call, and optionally hands it to another owner.</summary>
    [HttpPut("calls/{id:guid}/link")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(TelefonchyCallDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> LinkCall(Guid id, [FromBody] LinkTelefonchyCallRequest request,
        CancellationToken ct) => Ok(await telefonchy.LinkAsync(id, request, ct));

    /// <summary>Stored call audio. Served as a range-friendly file so the player can seek.</summary>
    [HttpGet("calls/{id:guid}/recording")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Recording(Guid id, CancellationToken ct)
    {
        var (fileName, contentType, content) = await telefonchy.OpenRecordingAsync(id, ct);
        return File(content, contentType, fileName, enableRangeProcessing: true);
    }

    /// <summary>Downloads the call audio from the provider into Orbit; costs one provider quota unit.</summary>
    [HttpPost("calls/{id:guid}/recording")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(TelefonchyCallDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> FetchRecording(Guid id, CancellationToken ct)
        => Ok(await telefonchy.FetchRecordingAsync(id, ct));

    /// <summary>Asks the provider to analyse the conversation behind a call.</summary>
    [HttpPost("calls/{id:guid}/analysis/request")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(TelefonchyCallDetailDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RequestAnalysis(Guid id, CancellationToken ct)
        => Ok(await telefonchy.RequestAnalysisAsync(id, ct));

    /// <summary>Reads the analysis report again; the provider works asynchronously.</summary>
    [HttpPost("calls/{id:guid}/analysis/refresh")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(TelefonchyCallDetailDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RefreshAnalysis(Guid id, CancellationToken ct)
        => Ok(await telefonchy.RefreshAnalysisAsync(id, ct));

    /// <summary>The webhook log: what the provider pushed, whether it was applied, and why not.</summary>
    [HttpGet("events")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(PagedResult<TelefonchyEventDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListEvents([FromQuery] TelefonchyEventFilters filters, CancellationToken ct)
        => Ok(await telefonchy.ListEventsAsync(filters, ct));

    /// <summary>Voicemails whose audio Orbit has already downloaded.</summary>
    [HttpGet("voicemails")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(IReadOnlyList<TelefonchyVoicemailDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Voicemails(CancellationToken ct) => Ok(await telefonchy.ListVoicemailsAsync(ct));

    /// <summary>Pulls one voicemail file by the id the provider reported for it.</summary>
    [HttpPost("voicemails/{fileId}/fetch")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(TelefonchyVoicemailDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> FetchVoicemail(string fileId, CancellationToken ct)
        => Ok(await telefonchy.FetchVoicemailAsync(fileId, ct));

    /// <summary>Voicemail audio.</summary>
    [HttpGet("voicemails/{id:guid}/content")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> VoicemailContent(Guid id, CancellationToken ct)
    {
        var (meta, content) = await telefonchy.OpenVoicemailAsync(id, ct);
        return File(content, meta.ContentType, $"{meta.FileId}.mp3", enableRangeProcessing: true);
    }

    /// <summary>Marks a voicemail as listened to.</summary>
    [HttpPut("voicemails/{id:guid}/heard")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(TelefonchyVoicemailDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> MarkVoicemailHeard(Guid id, CancellationToken ct)
        => Ok(await telefonchy.MarkVoicemailHeardAsync(id, ct));

    /// <summary>Dials a number from the caller's extension through the phone system.</summary>
    [HttpPost("click-to-call")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(TelefonchySmartCallDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ClickToCall([FromBody] TelefonchyClickToCallRequest request,
        CancellationToken ct) => Ok(await telefonchy.ClickToCallAsync(request, ct));

    /// <summary>Recent click-to-call requests, with their provider-side status.</summary>
    [HttpGet("smart-calls")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(IReadOnlyList<TelefonchySmartCallDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> SmartCalls(CancellationToken ct) => Ok(await telefonchy.RecentSmartCallsAsync(ct));

    /// <summary>Asks the provider where a click-to-call request got to.</summary>
    [HttpPost("smart-calls/{id:guid}/refresh")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(TelefonchySmartCallDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RefreshSmartCall(Guid id, CancellationToken ct)
        => Ok(await telefonchy.RefreshSmartCallAsync(id, ct));

    /// <summary>Province and city list for number selection.</summary>
    [HttpGet("cities")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(IReadOnlyList<TelefonchyProvinceDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Cities(CancellationToken ct) => Ok(await telefonchy.CitiesAsync(ct));

    /// <summary>The provider's own clock, used to show line credit expiry correctly.</summary>
    [HttpGet("server-time")]
    [RequirePermission(Permissions.TelefonchyView)]
    [ProducesResponseType(typeof(TelefonchyServerTimeDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ServerTime(CancellationToken ct) => Ok(await telefonchy.ServerTimeAsync(ct));

    /// <summary>Binds an extension to an Orbit user so imported calls land on the right person.</summary>
    [HttpPut("extensions/{number}/assign")]
    [RequirePermission(Permissions.TelefonchyManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> AssignExtension(string number, [FromBody] AssignExtensionRequest request,
        CancellationToken ct)
    {
        await telefonchy.AssignExtensionAsync(number, request.UserId, ct);
        return NoContent();
    }
}

/// <summary>Null <c>UserId</c> unassigns the extension.</summary>
public record AssignExtensionRequest(Guid? UserId);
