using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Orbit.Api.Filters;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.Api.Controllers;

/// <summary>Files attached to a lead, a customer, a person or a deal. 20 MB per file.</summary>
[ApiController]
[Route("api/attachments")]
[Produces("application/json")]
[Authorize(Policy = Policies.SignIn)]
public class AttachmentsController(IAttachmentService attachments) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<AttachmentDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] Guid? leadId, [FromQuery] Guid? accountId,
        [FromQuery] Guid? contactId, [FromQuery] Guid? opportunityId, CancellationToken ct)
        => Ok(await attachments.ListForAsync(leadId, accountId, contactId, opportunityId, ct));

    /// <summary>
    /// Streams an upload; the stored name is a Guid so a hostile filename never reaches disk. No
    /// permission attribute here on purpose: the target may be a lead, account, contact or deal, and
    /// the service checks that record's own edit permission.
    /// </summary>
    [HttpPost]
    [RequestSizeLimit(25L * 1024 * 1024)]
    [ProducesResponseType(typeof(AttachmentDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Upload([FromQuery] Guid? leadId, [FromQuery] Guid? accountId,
        [FromQuery] Guid? contactId, [FromQuery] Guid? opportunityId, IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return BadRequest(new ApiError
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "فایل دریافت نشد",
            Detail = "یک فایل انتخاب کنید."
        });

        await using var stream = file.OpenReadStream();
        var created = await attachments.UploadAsync(leadId, accountId, contactId, opportunityId,
            file.FileName, file.ContentType, stream, ct);

        return CreatedAtAction(nameof(Download), new { id = created.Id }, created);
    }

    /// <summary>Original file bytes; the caller must be able to see the record it belongs to.</summary>
    [HttpGet("{id:guid}/content")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Download(Guid id, CancellationToken ct)
    {
        var (meta, content) = await attachments.OpenAsync(id, ct);
        return File(content, meta.ContentType, meta.FileName);
    }

    /// <summary>Removes the row and its bytes; the owning record's edit permission is enforced in the service.</summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await attachments.DeleteAsync(id, ct);
        return NoContent();
    }
}
