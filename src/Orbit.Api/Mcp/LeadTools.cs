using System.ComponentModel;
using ModelContextProtocol.Server;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.Api.Mcp;

[McpServerToolType]
public sealed class LeadTools(ICurrentUser current, ILeadService leads) : OrbitMcpTools(current)
{
    public sealed record LeadPage(PagedResult<LeadListItemDto> Page, LeadTabCounts? Counts);

    [McpServerTool(Name = "orbit_list_leads", ReadOnly = true)]
    [Description("Lists leads the caller is allowed to see, newest follow-ups first by default. " +
                 "Own-role accounts only ever return their own leads.")]
    public async Task<LeadPage> List(
        [Description("Free text over name, company, phone, email.")] string? query = null,
        [Description("New | Contacted | Qualified | Unqualified | Converted.")] string? status = null,
        [Description("Low | Medium | High.")] string? priority = null,
        [Description("Cold | Warm | Hot | Unknown.")] string? qualification = null,
        [Description("Only leads with no follow-up date or one already in the past.")] bool needsFollowUp = false,
        [Description("Restrict to one representative by user id.")] string? ownerId = null,
        [Description("Only the leads owned by the signed-in caller.")] bool onlyMine = false,
        [Description("Property name: createdAtUtc | followUpAtUtc | estimatedValue | fullName | priority | status.")]
        string? sort = null,
        [Description("asc | desc.")] string? dir = null,
        [Description("1-based page number.")] int page = 1,
        [Description("Rows per page, 1-50. Default 10.")] int? pageSize = null,
        [Description("Also return the all / mine / needs-follow-up tab counters for this filter.")]
        bool includeCounts = false,
        CancellationToken ct = default)
    {
        var filters = NewFilter(query, sort, dir, page, pageSize);
        filters.Status = OptionalEnum<LeadStatus>(status, "status");
        filters.Priority = OptionalEnum<Priority>(priority, "priority");
        filters.Qualification = OptionalEnum<LeadQualification>(qualification, "qualification");
        filters.NeedsFollowUp = needsFollowUp;
        filters.OwnerIdEq = OptionalGuid(ownerId, "ownerId");
        filters.OnlyMine = onlyMine;

        var result = await leads.ListAsync(filters, ct);
        return new LeadPage(result, includeCounts ? await leads.CountsAsync(filters, ct) : null);
    }

    [McpServerTool(Name = "orbit_get_lead", ReadOnly = true)]
    [Description("One lead in full, including its linked customer/person ids, notes field and conversion result.")]
    public Task<LeadDto> Get(
        [Description("Lead id (GUID).")] string id, CancellationToken ct = default)
        => leads.GetAsync(RequiredGuid(id, "id"), ct);

    [McpServerTool(Name = "orbit_create_lead")]
    [Description("Adds a lead. Only fullName and ownerId are required; ownerId defaults to the signed-in " +
                 "caller. estimatedValue is in currencyCode (default IRR). Dates in followUpAtUtc are UTC.")]
    public async Task<LeadDto> Create(
        [Description("The new lead. fullName, phone, email, company, city, leadSourceId, priority " +
                     "(Low|Medium|High), qualification (Cold|Warm|Hot|Unknown), estimatedValue, currencyCode, " +
                     "ownerId, notes, followUpAtUtc.")] CreateLeadRequest input,
        CancellationToken ct = default)
    {
        NormalizeStrings(input);
        if (input.OwnerId == Guid.Empty) input.OwnerId = ActorId;
        Validate(input);
        return await leads.CreateAsync(input, ct);
    }

    [McpServerTool(Name = "orbit_update_lead")]
    [Description("Changes a lead. Send ONLY the fields you want to change: anything you leave out keeps its " +
                 "current value, so this never clears a phone number or note by accident.")]
    public async Task<LeadDto> Update(
        [Description("Lead id (GUID).")] string id,
        [Description("New full name.")] string? fullName = null,
        [Description("Individual | Corporate.")] string? type = null,
        [Description("Company name.")] string? company = null,
        [Description("Email address.")] string? email = null,
        [Description("Phone number as typed by the caller.")] string? phone = null,
        [Description("Job title.")] string? jobTitle = null,
        [Description("City.")] string? city = null,
        [Description("Lead source id (GUID) from orbit_list_sources.")] string? leadSourceId = null,
        [Description("Channel the lead came in on.")] string? channel = null,
        [Description("Low | Medium | High.")] string? priority = null,
        [Description("Cold | Warm | Hot | Unknown.")] string? qualification = null,
        [Description("New | Contacted | Qualified | Unqualified.")] string? status = null,
        [Description("Estimated value in currencyCode.")] decimal? estimatedValue = null,
        [Description("Currency code of estimatedValue, e.g. IRR, USD.")] string? currencyCode = null,
        [Description("New owner user id (GUID).")] string? ownerId = null,
        [Description("Free-text notes.")] string? notes = null,
        [Description("Follow-up moment, ISO-8601 UTC (2026-12-10T09:00:00Z).")] string? followUpAtUtc = null,
        CancellationToken ct = default)
    {
        var leadId = RequiredGuid(id, "id");
        var existing = await leads.GetAsync(leadId, ct);

        var request = new UpdateLeadRequest
        {
            FullName = Optional(fullName) ?? existing.FullName,
            Type = RequiredEnum(type, existing.Type, "type"),
            CompanyName = company is null ? existing.CompanyName : Optional(company),
            Email = email is null ? existing.Email : Optional(email),
            Phone = phone is null ? existing.Phone : Optional(phone),
            JobTitle = jobTitle is null ? existing.JobTitle : Optional(jobTitle),
            City = city is null ? existing.City : Optional(city),
            LeadSourceId = leadSourceId is null ? existing.LeadSourceId : OptionalGuid(leadSourceId, "leadSourceId"),
            Channel = channel is null ? existing.Channel : Optional(channel),
            Priority = RequiredEnum(priority, existing.Priority, "priority"),
            Qualification = RequiredEnum(qualification, existing.Qualification, "qualification"),
            Status = RequiredEnum(status, existing.Status, "status"),
            EstimatedValue = estimatedValue ?? existing.EstimatedValue,
            CurrencyCode = Optional(currencyCode) ?? existing.CurrencyCode,
            OwnerId = OptionalGuid(ownerId, "ownerId") ?? existing.OwnerId,
            Notes = notes is null ? existing.Notes : Optional(notes),
            FollowUpAtUtc = OptionalUtc(followUpAtUtc, "followUpAtUtc") ?? existing.FollowUpAtUtc,
            AccountId = existing.AccountId,
            ContactId = existing.ContactId,
            RelationshipType = existing.RelationshipType
        };

        Validate(request);
        return await leads.UpdateAsync(leadId, request, ct);
    }

    [McpServerTool(Name = "orbit_set_lead_status")]
    [Description("Moves a lead through its lifecycle without touching anything else. This writes the " +
                 "timeline entry the CRM screen shows.")]
    public Task<LeadDto> SetStatus(
        [Description("Lead id (GUID).")] string id,
        [Description("New | Contacted | Qualified | Unqualified.")] string status,
        CancellationToken ct = default)
        => leads.SetStatusAsync(RequiredGuid(id, "id"),
            RequiredEnum(status, LeadStatus.New, "status"), ct);

    [McpServerTool(Name = "orbit_assign_lead")]
    [Description("Hands a lead to another representative. Needs the leads.assign permission and the target " +
                 "must be a user the caller may work with (see orbit_team_members).")]
    public Task<LeadDto> Assign(
        [Description("Lead id (GUID).")] string id,
        [Description("User id (GUID) of the new owner.")] string ownerId,
        CancellationToken ct = default)
        => leads.AssignAsync(RequiredGuid(id, "id"), RequiredGuid(ownerId, "ownerId"), ct);

    [McpServerTool(Name = "orbit_set_lead_followup")]
    [Description("Sets or clears the follow-up moment of a lead. Pass an ISO-8601 UTC instant, or leave it " +
                 "empty to clear the reminder.")]
    public Task<LeadDto> SetFollowUp(
        [Description("Lead id (GUID).")] string id,
        [Description("Follow-up instant in UTC, e.g. 2026-12-10T06:30:00Z. Empty clears it.")] string? followUpAtUtc,
        CancellationToken ct = default)
        => leads.SetFollowUpAsync(RequiredGuid(id, "id"), OptionalUtc(followUpAtUtc, "followUpAtUtc"), ct);

    [McpServerTool(Name = "orbit_convert_lead")]
    [Description("Turns a lead into a customer and/or a deal, in one transaction. createCustomer=false converts " +
                 "the lead into a deal only (the customer can still be made later with " +
                 "orbit_convert_deal_to_customer); createOpportunity=false makes the customer only. At least one " +
                 "of the two must be true. Its calls, tasks, notes and timeline move with it. Reuses " +
                 "accountId/contactId when given.")]
    public Task<ConvertLeadResult> Convert(
        [Description("Lead id (GUID).")] string id,
        [Description("Create (or reuse) the customer and its person. Default true.")] bool createCustomer = true,
        [Description("Also open a deal for the new customer. Default true.")] bool createOpportunity = true,
        [Description("Existing customer id (GUID) to reuse instead of creating one.")] string? accountId = null,
        [Description("Existing person id (GUID) to reuse instead of creating one.")] string? contactId = null,
        [Description("Deal title; defaults to the lead/company name.")] string? opportunityTitle = null,
        [Description("Pipeline stage id (GUID) for the new deal; defaults to the first open stage.")]
        string? stageId = null,
        [Description("Expected close date, ISO-8601 UTC.")] string? expectedCloseDateUtc = null,
        [Description("Note recorded on the conversion.")] string? notes = null,
        CancellationToken ct = default)
    {
        var request = new ConvertLeadRequest
        {
            CreateCustomer = createCustomer,
            CreateOpportunity = createOpportunity,
            AccountId = OptionalGuid(accountId, "accountId"),
            ContactId = OptionalGuid(contactId, "contactId"),
            OpportunityTitle = Optional(opportunityTitle),
            StageId = OptionalGuid(stageId, "stageId"),
            ExpectedCloseDateUtc = OptionalUtc(expectedCloseDateUtc, "expectedCloseDateUtc"),
            Notes = Optional(notes)
        };

        return leads.ConvertAsync(RequiredGuid(id, "id"), request, ct);
    }

    private static LeadFilters NewFilter(string? query, string? sort, string? dir, int page, int? pageSize)
        => new()
        {
            Q = Optional(query),
            Sort = Optional(sort),
            Dir = DirArg(dir),
            Page = Page(page),
            PageSize = Size(pageSize)
        };
}
