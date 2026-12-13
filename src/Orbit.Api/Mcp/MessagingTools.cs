using System.ComponentModel;
using ModelContextProtocol.Server;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.Api.Mcp;

/// <summary>
/// SMS and email from the same surface the screens use. The services decide what may be sent and to whom —
/// these tools only turn loose arguments into a request, so a model that can see a card can read its message
/// history, and one that holds the send permission is the only one that can write to it.
/// </summary>
[McpServerToolType]
public sealed class MessagingTools(ICurrentUser current, IMessagingService messaging) : OrbitMcpTools(current)
{
    [McpServerTool(Name = "orbit_messaging_availability", ReadOnly = true)]
    [Description("Whether SMS and email are configured, which sender is in use, and what is missing. Ask this " +
                 "before promising to send anything; it contains no credentials.")]
    public Task<MessagingAvailabilityDto> Availability(CancellationToken ct = default)
        => messaging.AvailabilityAsync(ct);

    [McpServerTool(Name = "orbit_preview_message", ReadOnly = true)]
    [Description("Recipient count, character count and the number of billed SMS parts for a draft, without " +
                 "writing anything. Paragraph breaks are normalized exactly as they will be sent.")]
    public Task<MessagePreviewDto> Preview(SendMessageRequest input, CancellationToken ct = default)
    {
        NormalizeStrings(input);
        return messaging.PreviewAsync(input, ct);
    }

    [McpServerTool(Name = "orbit_send_message")]
    [Description("Sends one SMS or email to one lead, customer, person or deal — or to an address typed here. " +
                 "Blank lines in body become real paragraph breaks. Returns the created message rows, each with " +
                 "its own id, so the delivery report can be looked up afterwards. Recipients without a usable " +
                 "address are listed in rejected rather than silently dropped.")]
    public async Task<SendMessageResultDto> SendMessage(SendMessageRequest input, CancellationToken ct = default)
    {
        NormalizeStrings(input);
        Validate(input);
        return await messaging.SendAsync(input, ct);
    }

    [McpServerTool(Name = "orbit_send_campaign")]
    [Description("One message to many recipients at once, up to a hundred. Each recipient still gets its own " +
                 "row and its own delivery status, so a person who was never reached is visible. Mixing record " +
                 "ids and bare addresses in one call is refused: pick one or the other.")]
    public async Task<SendMessageResultDto> SendCampaign(SendBulkMessageRequest input, CancellationToken ct = default)
    {
        NormalizeStrings(input);
        Validate(input);
        return await messaging.SendBulkAsync(input, ct);
    }

    [McpServerTool(Name = "orbit_list_messages", ReadOnly = true)]
    [Description("Outbound SMS and email history, newest first. Filter by one record to see what that person " +
                 "has been sent, or by state to find what is still waiting on a provider report.")]
    public async Task<PagedResult<OutboundMessageDto>> ListMessages(
        [Description("Free text over the address, the name, the subject and the body.")] string? query = null,
        [Description("Sms | Email.")] string? channel = null,
        [Description("Queued | Scheduled | Submitted | Pending | Delivered | Opened | Undeliverable | Failed | Cancelled.")]
        string? state = null,
        [Description("Only messages that have reached a final state.")] bool onlyFinal = false,
        [Description("Only messages still waiting on the provider.")] bool onlyOpen = false,
        [Description("Lead id (GUID).")] string? leadId = null,
        [Description("Customer id (GUID).")] string? accountId = null,
        [Description("Person id (GUID).")] string? contactId = null,
        [Description("Deal id (GUID).")] string? opportunityId = null,
        [Description("Campaign id (GUID) — every recipient of one bulk send shares it.")] string? batchId = null,
        [Description("Created from this instant, ISO-8601 UTC.")] string? fromUtc = null,
        [Description("Created before this instant, ISO-8601 UTC.")] string? toUtc = null,
        [Description("createdAt | state | channel | recipient | deliveredAt | cost.")] string? sort = null,
        [Description("asc | desc.")] string? dir = null,
        [Description("1-based page number.")] int page = 1,
        [Description("Rows per page, 1-50. Default 10.")] int? pageSize = null,
        CancellationToken ct = default)
    {
        var filters = new MessageFilters
        {
            Q = Optional(query),
            Sort = Optional(sort),
            Dir = DirArg(dir),
            Page = Page(page),
            PageSize = Size(pageSize),
            Channel = OptionalEnum<MessageChannel>(channel, "channel"),
            State = OptionalEnum<MessageState>(state, "state"),
            OnlyFinal = onlyFinal,
            OnlyOpen = onlyOpen,
            LeadId = OptionalGuid(leadId, "leadId"),
            AccountId = OptionalGuid(accountId, "accountId"),
            ContactId = OptionalGuid(contactId, "contactId"),
            OpportunityId = OptionalGuid(opportunityId, "opportunityId"),
            BatchId = OptionalGuid(batchId, "batchId"),
            FromUtc = OptionalUtc(fromUtc, "fromUtc"),
            ToUtc = OptionalUtc(toUtc, "toUtc")
        };

        return await messaging.ListAsync(filters, ct);
    }

    [McpServerTool(Name = "orbit_message_counters", ReadOnly = true)]
    [Description("How many messages sit in each state for a filter, plus the total cost. Use it to answer " +
                 "what still needs attention without paging through the log.")]
    public Task<MessageCountersDto> Counters(
        [Description("Same filters as orbit_list_messages; only channel, state and the record ids are read.")]
        MessageFilters filters, CancellationToken ct = default)
        => messaging.CountersAsync(filters, ct);

    [McpServerTool(Name = "orbit_get_message", ReadOnly = true)]
    [Description("One message with its full delivery log: every acceptance, provider report and failure in " +
                 "order, which is the answer to «did this actually reach them».")]
    public Task<OutboundMessageDetailDto> Get(
        [Description("Message id (GUID), from orbit_list_messages or a send result.")] string id,
        CancellationToken ct = default)
        => messaging.GetAsync(RequiredGuid(id, "id"), ct);

    [McpServerTool(Name = "orbit_refresh_message")]
    [Description("Asks sms.ir for the delivery state now instead of waiting for the next worker pass. SMS " +
                 "only: an email has no status API, its state arrives solely through the signed webhook.")]
    public Task<OutboundMessageDetailDto> Refresh(
        [Description("Message id (GUID).")] string id, CancellationToken ct = default)
        => messaging.RefreshStatusAsync(RequiredGuid(id, "id"), ct);

    [McpServerTool(Name = "orbit_cancel_message")]
    [Description("Withdraws a send that has not gone out yet. A scheduled SMS pack is deleted at the operator " +
                 "and the credit returns; an email already handed to Resend cannot be recalled.")]
    public Task<OutboundMessageDto> Cancel(
        [Description("Message id (GUID).")] string id, CancellationToken ct = default)
        => messaging.CancelAsync(RequiredGuid(id, "id"), ct);

    [McpServerTool(Name = "orbit_messaging_status", ReadOnly = true)]
    [Description("The SMS and email configuration as the settings screen shows it: enabled flags, the sending " +
                 "line and address, the webhook registration and the last provider error. Keys are masked.")]
    public Task<MessagingStatusDto> Status(CancellationToken ct = default) => messaging.GetStatusAsync(ct);
}
