using System.ComponentModel;
using ModelContextProtocol.Server;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.Api.Mcp;

[McpServerToolType]
public sealed class DealTools(IOpportunityService deals, ICurrentUser current) : OrbitMcpTools(current)
{
    public sealed record DealPage(PagedResult<OpportunityListItemDto> Page, OpportunityTabCounts? Counts);

    public sealed record BoardColumn(
        Guid StageId,
        string StageName,
        int DealCount,
        decimal Value,
        decimal ValueInDefault,
        decimal WeightedInDefault,
        int Probability,
        bool IsWon,
        bool IsLost,
        IReadOnlyList<OpportunityListItemDto> Deals);

    public sealed record PipelineBoard(IReadOnlyList<BoardColumn> Columns, int OpenDealCount, decimal TotalPipeline,
        decimal WeightedForecast, string DefaultCurrency);

    [McpServerTool(Name = "orbit_list_deals", ReadOnly = true)]
    [Description("Lists deals (opportunities) the caller can see. amount is in currencyCode; " +
                 "amountInDefault and weightedAmountInDefault are in the workspace currency.")]
    public async Task<DealPage> List(
        [Description("Free text over deal title and customer name.")] string? query = null,
        [Description("Pipeline stage id (GUID) from orbit_list_stages.")] string? stageId = null,
        [Description("Open | Won | Lost.")] string? status = null,
        [Description("Low | Medium | High.")] string? priority = null,
        [Description("Customer id (GUID).")] string? accountId = null,
        [Description("Owner user id (GUID).")] string? ownerId = null,
        [Description("Only deals expected to close in this UTC instant range (ISO-8601).")]
        string? closeFromUtc = null,
        [Description("Only deals expected to close before this UTC instant (ISO-8601).")] string? closeToUtc = null,
        [Description("Only the deals owned by the signed-in caller.")] bool onlyMine = false,
        [Description("Property name, e.g. amount | expectedCloseDateUtc | createdAtUtc | title.")]
        string? sort = null,
        [Description("asc | desc.")] string? dir = null,
        [Description("1-based page number.")] int page = 1,
        [Description("Rows per page, 1-50. Default 10.")] int? pageSize = null,
        [Description("Also return open/won/lost counters and pipeline totals.")] bool includeCounts = false,
        CancellationToken ct = default)
    {
        var filters = NewFilters(query, sort, dir, page, pageSize);
        filters.StageId = OptionalGuid(stageId, "stageId");
        filters.Status = OptionalEnum<OpportunityStatus>(status, "status");
        filters.Priority = OptionalEnum<Priority>(priority, "priority");
        filters.AccountId = OptionalGuid(accountId, "accountId");
        filters.OwnerId = OptionalGuid(ownerId, "ownerId");
        filters.CloseFromUtc = OptionalUtc(closeFromUtc, "closeFromUtc");
        filters.CloseToUtc = OptionalUtc(closeToUtc, "closeToUtc");
        filters.OnlyMine = onlyMine;

        var result = await deals.ListAsync(filters, ct);
        return new DealPage(result, includeCounts ? await deals.CountsAsync(filters, ct) : null);
    }

    [McpServerTool(Name = "orbit_get_deal", ReadOnly = true)]
    [Description("One deal in full, including the buying committee (each person's role, decision-maker and " +
                 "blocker flags), lost reason and next step.")]
    public Task<OpportunityDto> Get(
        [Description("Deal id (GUID).")] string id, CancellationToken ct = default)
        => deals.GetAsync(RequiredGuid(id, "id"), ct);

    [McpServerTool(Name = "orbit_pipeline_board", ReadOnly = true)]
    [Description("The whole pipeline as Kanban columns: per-stage totals plus the biggest deals in each " +
                 "column. The quickest read of where money is stuck.")]
    public async Task<PipelineBoard> Board(
        [Description("Deals per column, newest value first. Default 5, max 20.")] int dealsPerStage = 5,
        [Description("Only deals owned by the signed-in caller.")] bool onlyMine = false,
        [Description("Free text over deal title and customer name.")] string? query = null,
        CancellationToken ct = default)
    {
        var filters = NewFilters(query, null, null, 1, Math.Clamp(dealsPerStage, 1, 20));
        filters.OnlyMine = onlyMine;

        var board = await deals.BoardAsync(filters, ct);
        return new PipelineBoard(
            [.. board.Columns.Select(c => new BoardColumn(c.Stage.StageId, c.Stage.StageName, c.Stage.Count,
                c.Stage.Value, c.Stage.ValueInDefault, c.Stage.WeightedInDefault, c.Stage.Probability,
                c.Stage.IsWon, c.Stage.IsLost, c.Deals))],
            board.OpenDealCount, board.TotalPipeline, board.WeightedForecast, board.DefaultCurrency);
    }

    [McpServerTool(Name = "orbit_create_deal")]
    [Description("Opens a deal. title, stageId and amount are the essentials; stageId comes from " +
                 "orbit_list_stages and defaults nothing, so ask for the board first. ownerId defaults to " +
                 "the caller's. probability, when omitted, is taken from the stage.")]
    public async Task<OpportunityDto> Create(CreateOpportunityRequest input, CancellationToken ct = default)
    {
        NormalizeStrings(input);
        input.OwnerId ??= ActorId;
        Validate(input);
        return await deals.CreateAsync(input, ct);
    }

    [McpServerTool(Name = "orbit_update_deal")]
    [Description("Changes a deal without moving its stage. Send only the fields to change; the rest keep " +
                 "their current value. To change stage use orbit_move_deal_stage.")]
    public async Task<OpportunityDto> Update(
        [Description("Deal id (GUID).")] string id,
        [Description("Deal title.")] string? title = null,
        [Description("Customer id (GUID).")] string? accountId = null,
        [Description("Deal value in currencyCode.")] decimal? amount = null,
        [Description("Currency code of amount.")] string? currencyCode = null,
        [Description("Win probability 0-100.")] int? probability = null,
        [Description("Expected close date, ISO-8601 UTC.")] string? expectedCloseDateUtc = null,
        [Description("Low | Medium | High.")] string? priority = null,
        [Description("Description of what is being sold.")] string? description = null,
        [Description("Competitors mentioned by the buyer.")] string? competitors = null,
        [Description("Owner user id (GUID).")] string? ownerId = null,
        CancellationToken ct = default)
    {
        var dealId = RequiredGuid(id, "id");
        var existing = await deals.GetAsync(dealId, ct);

        var request = new UpdateOpportunityRequest
        {
            Title = Optional(title) ?? existing.Title,
            AccountId = OptionalGuid(accountId, "accountId") ?? existing.AccountId,
            LeadId = existing.LeadId,
            StageId = existing.StageId,
            OwnerId = OptionalGuid(ownerId, "ownerId") ?? existing.OwnerId,
            LeadSourceId = existing.LeadSourceId,
            Amount = amount ?? existing.Amount,
            CurrencyCode = Optional(currencyCode) ?? existing.CurrencyCode,
            Probability = probability ?? existing.Probability,
            ExpectedCloseDateUtc = OptionalUtc(expectedCloseDateUtc, "expectedCloseDateUtc")
                                   ?? existing.ExpectedCloseDateUtc,
            Priority = RequiredEnum(priority, existing.Priority, "priority"),
            Description = description is null ? existing.Description : Optional(description),
            NextAction = existing.NextAction,
            NextActionDateUtc = existing.NextActionDateUtc,
            Competitors = competitors is null ? existing.Competitors : Optional(competitors),
            ContactIds = [.. existing.Committee.Select(m => m.ContactId)],
            ContactRoles = existing.Committee
                .Where(m => m.DealRole is not null)
                .ToDictionary(m => m.ContactId, m => m.DealRole!)
        };

        Validate(request);
        return await deals.UpdateAsync(dealId, request, ct);
    }

    [McpServerTool(Name = "orbit_move_deal_stage")]
    [Description("Moves a deal to another stage, which is how a deal is won or lost: pass the id of a stage " +
                 "flagged won/lost from orbit_list_stages. Writes the timeline entry and, for a lost deal, " +
                 "stores lostReason.")]
    public Task<OpportunityDto> MoveStage(
        [Description("Deal id (GUID).")] string id,
        [Description("Target stage id (GUID) from orbit_list_stages.")] string stageId,
        [Description("Keep the deal's own probability instead of adopting the stage default.")]
        bool keepProbability = false,
        [Description("Why the deal was lost (Persian, shown on the closed-deals report).")]
        string? lostReason = null,
        [Description("Closing moment in UTC; defaults to now.")] string? closedAtUtc = null,
        CancellationToken ct = default)
        => deals.MoveStageAsync(RequiredGuid(id, "id"), new MoveStageRequest
        {
            StageId = RequiredGuid(stageId, "stageId"),
            KeepProbability = keepProbability,
            LostReason = Optional(lostReason),
            ClosedAtUtc = OptionalUtc(closedAtUtc, "closedAtUtc")
        }, ct);

    [McpServerTool(Name = "orbit_set_deal_next_step")]
    [Description("Sets the agreed next action on a deal and when it happens. This is the field the pipeline " +
                 "screen flags as stalled when it is empty.")]
    public Task<OpportunityDto> SetNextStep(
        [Description("Deal id (GUID).")] string id,
        [Description("What will be done next, e.g. ارسال پیش‌فاکتور.")] string nextAction,
        [Description("When it happens, ISO-8601 UTC.")] string? nextActionDateUtc = null,
        CancellationToken ct = default)
        => deals.UpdateNextStepAsync(RequiredGuid(id, "id"), new UpdateNextStepRequest
        {
            NextAction = RequiredText(nextAction, "nextAction"),
            NextActionDateUtc = OptionalUtc(nextActionDateUtc, "nextActionDateUtc")
        }, ct);

    [McpServerTool(Name = "orbit_convert_deal_to_customer")]
    [Description("Gives a deal that has no customer one, in one transaction: creates (or links) the account, " +
                 "attaches the deal's people to it and moves the deal's notes, calls, tasks and timeline over. " +
                 "Without accountId a new customer is made from the deal's lead, falling back to the deal title. " +
                 "A deal that already has a customer is rejected unless accountId names another one.")]
    public Task<ConvertOpportunityResult> ConvertToCustomer(
        [Description("Deal id (GUID).")] string id,
        [Description("Existing customer id (GUID) to link instead of creating one.")] string? accountId = null,
        [Description("Name of the new customer; defaults to the lead's company, then the lead, then the deal title.")]
        string? accountName = null,
        [Description("Individual | Corporate. Defaults to what the lead says.")] string? type = null,
        [Description("Email of the new customer.")] string? email = null,
        [Description("Phone of the new customer.")] string? phone = null,
        [Description("City of the new customer.")] string? city = null,
        [Description("Existing person id (GUID) to link as the main contact.")] string? contactId = null,
        [Description("Role of that person in the customer: PrimaryContact | DecisionMaker | TechnicalEvaluator | " +
                     "Procurement | Influencer | Champion | User | Other.")]
        string? relationshipType = null,
        [Description("Job title of that person inside the customer.")] string? jobTitle = null,
        [Description("Note stored on the new customer.")] string? notes = null,
        CancellationToken ct = default)
    {
        var request = new ConvertOpportunityRequest
        {
            AccountId = OptionalGuid(accountId, "accountId"),
            AccountName = Optional(accountName),
            Type = OptionalEnum<AccountType>(type, "type"),
            Email = Optional(email),
            Phone = Optional(phone),
            City = Optional(city),
            ContactId = OptionalGuid(contactId, "contactId"),
            RelationshipType = RequiredEnum(relationshipType, RelationshipType.PrimaryContact, "relationshipType"),
            JobTitle = Optional(jobTitle),
            Notes = Optional(notes)
        };

        return deals.ConvertToCustomerAsync(RequiredGuid(id, "id"), request, ct);
    }

    private static OpportunityFilters NewFilters(string? query, string? sort, string? dir, int page, int? pageSize)
        => new()
        {
            Q = Optional(query),
            Sort = Optional(sort),
            Dir = DirArg(dir),
            Page = Page(page),
            PageSize = Size(pageSize)
        };
}
