using System.ComponentModel;
using ModelContextProtocol.Server;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.Api.Mcp;

[McpServerToolType]
public sealed class AccountTools(
    ICurrentUser current,
    IAccountService accounts,
    IContactService contacts) : OrbitMcpTools(current)
{
    public sealed record AccountPage(PagedResult<AccountListItemDto> Page, AccountTabCounts? Counts);

    public sealed record ContactPage(PagedResult<ContactListItemDto> Page, ContactTabCounts? Counts);

    [McpServerTool(Name = "orbit_list_customers", ReadOnly = true)]
    [Description("Lists customer companies (and sole traders) the caller can see, with lifetime revenue and " +
                 "open pipeline on each row.")]
    public async Task<AccountPage> ListCustomers(
        [Description("Free text over name, phone, email, city.")] string? query = null,
        [Description("Corporate | Individual.")] string? type = null,
        [Description("Prospect | Active | Inactive | Churned.")] string? status = null,
        [Description("Lead source id (GUID).")] string? leadSourceId = null,
        [Description("Owner user id (GUID).")] string? ownerId = null,
        [Description("Only customers owned by the signed-in caller.")] bool onlyMine = false,
        [Description("Property name, e.g. name | createdAtUtc | lifetimeRevenue.")] string? sort = null,
        [Description("asc | desc.")] string? dir = null,
        [Description("1-based page number.")] int page = 1,
        [Description("Rows per page, 1-50. Default 10.")] int? pageSize = null,
        [Description("Also return the all / corporate / individual / active counters.")] bool includeCounts = false,
        CancellationToken ct = default)
    {
        var filters = new AccountFilters
        {
            Q = Optional(query),
            Sort = Optional(sort),
            Dir = DirArg(dir),
            Page = Page(page),
            PageSize = Size(pageSize),
            Type = OptionalEnum<AccountType>(type, "type"),
            Status = OptionalEnum<AccountStatus>(status, "status"),
            LeadSourceId = OptionalGuid(leadSourceId, "leadSourceId"),
            OwnerId = OptionalGuid(ownerId, "ownerId"),
            OnlyMine = onlyMine
        };

        var result = await accounts.ListAsync(filters, ct);
        return new AccountPage(result, includeCounts ? await accounts.CountsAsync(filters, ct) : null);
    }

    [McpServerTool(Name = "orbit_get_customer", ReadOnly = true)]
    [Description("One customer in full: contact details, the people linked to it and its deals.")]
    public Task<AccountDto> GetCustomer(
        [Description("Customer (account) id (GUID).")] string id, CancellationToken ct = default)
        => accounts.GetAsync(RequiredGuid(id, "id"), ct);

    [McpServerTool(Name = "orbit_find_similar_customers", ReadOnly = true)]
    [Description("Customers that look like the input, so a new one is not created twice. Matches on name, " +
                 "email and national id.")]
    public Task<IReadOnlyList<AccountListItemDto>> FindSimilar(
        [Description("Company or person name.")] string? name = null,
        [Description("Email address.")] string? email = null,
        [Description("National/company registration id (شناسه ملی).")] string? nationalId = null,
        CancellationToken ct = default)
        => accounts.FindSimilarAsync(Optional(name), Optional(email), Optional(nationalId), ct);

    [McpServerTool(Name = "orbit_create_customer")]
    [Description("Creates a customer company or sole trader. Only name is required; ownerId defaults to the " +
                 "signed-in caller. Check orbit_find_similar_customers first.")]
    public async Task<AccountDto> CreateCustomer(CreateAccountRequest input, CancellationToken ct = default)
    {
        NormalizeStrings(input);
        Validate(input);
        return await accounts.CreateAsync(input, ct);
    }

    [McpServerTool(Name = "orbit_update_customer")]
    [Description("Changes a customer. Send only the fields to change; everything else keeps its current " +
                 "value.")]
    public async Task<AccountDto> UpdateCustomer(
        [Description("Customer id (GUID).")] string id,
        [Description("New name.")] string? name = null,
        [Description("Corporate | Individual.")] string? type = null,
        [Description("Prospect | Active | Inactive | Churned.")] string? status = null,
        [Description("Industry.")] string? industry = null,
        [Description("Website.")] string? website = null,
        [Description("Phone.")] string? phone = null,
        [Description("Email.")] string? email = null,
        [Description("City.")] string? city = null,
        [Description("Postal address.")] string? address = null,
        [Description("National/company id (شناسه ملی).")] string? nationalId = null,
        [Description("Employee range label.")] string? employeeRange = null,
        [Description("Tax id (شناسه اقتصادی).")] string? taxId = null,
        [Description("Lead source id (GUID).")] string? leadSourceId = null,
        [Description("Owner user id (GUID).")] string? ownerId = null,
        [Description("Free-text notes.")] string? notes = null,
        CancellationToken ct = default)
    {
        var accountId = RequiredGuid(id, "id");
        var existing = await accounts.GetAsync(accountId, ct);

        var request = new UpdateAccountRequest
        {
            Name = Optional(name) ?? existing.Name,
            Type = RequiredEnum(type, existing.Type, "type"),
            Status = RequiredEnum(status, existing.Status, "status"),
            Industry = industry is null ? existing.Industry : Optional(industry),
            Website = website is null ? existing.Website : Optional(website),
            Phone = phone is null ? existing.Phone : Optional(phone),
            Email = email is null ? existing.Email : Optional(email),
            City = city is null ? existing.City : Optional(city),
            Address = address is null ? existing.Address : Optional(address),
            NationalId = nationalId is null ? existing.NationalId : Optional(nationalId),
            EmployeeRange = employeeRange is null ? existing.EmployeeRange : Optional(employeeRange),
            TaxId = taxId is null ? existing.TaxId : Optional(taxId),
            LeadSourceId = leadSourceId is null ? existing.LeadSourceId : OptionalGuid(leadSourceId, "leadSourceId"),
            OwnerId = OptionalGuid(ownerId, "ownerId") ?? existing.OwnerId,
            Notes = notes is null ? existing.Notes : Optional(notes)
        };

        Validate(request);
        return await accounts.UpdateAsync(accountId, request, ct);
    }

    [McpServerTool(Name = "orbit_assign_customer")]
    [Description("Moves a customer to another representative. Needs accounts.edit and a target user the " +
                 "caller may work with.")]
    public Task<AccountDto> AssignCustomer(
        [Description("Customer id (GUID).")] string id,
        [Description("User id (GUID) of the new owner.")] string ownerId,
        CancellationToken ct = default)
        => accounts.AssignAsync(RequiredGuid(id, "id"), RequiredGuid(ownerId, "ownerId"), ct);

    [McpServerTool(Name = "orbit_list_people", ReadOnly = true)]
    [Description("Lists the people (contacts) the caller can see. Filter by customer to get that company's " +
                 "people.")]
    public async Task<ContactPage> ListPeople(
        [Description("Free text over name, email, phone.")] string? query = null,
        [Description("Only people linked to this customer id (GUID).")] string? accountId = null,
        [Description("PrimaryContact | DecisionMaker | TechnicalEvaluator | Procurement | Influencer | Champion | User | Other.")]
        string? relationshipType = null,
        [Description("Only decision makers and champions.")] bool onlyKeyContacts = false,
        [Description("Only recently added people.")] bool recentlyAdded = false,
        [Description("Only people owned by the signed-in caller.")] bool onlyMine = false,
        [Description("Property name, e.g. firstName | createdAtUtc.")] string? sort = null,
        [Description("asc | desc.")] string? dir = null,
        [Description("1-based page number.")] int page = 1,
        [Description("Rows per page, 1-50. Default 10.")] int? pageSize = null,
        [Description("Also return the all / key contacts / recently added counters.")] bool includeCounts = false,
        CancellationToken ct = default)
    {
        var filters = new ContactFilters
        {
            Q = Optional(query),
            Sort = Optional(sort),
            Dir = DirArg(dir),
            Page = Page(page),
            PageSize = Size(pageSize),
            AccountId = OptionalGuid(accountId, "accountId"),
            RelationshipType = OptionalEnum<RelationshipType>(relationshipType, "relationshipType"),
            OnlyKeyContacts = onlyKeyContacts,
            RecentlyAdded = recentlyAdded,
            OnlyMine = onlyMine
        };

        var result = await contacts.ListAsync(filters, ct);
        return new ContactPage(result, includeCounts ? await contacts.CountsAsync(filters, ct) : null);
    }

    [McpServerTool(Name = "orbit_get_person", ReadOnly = true)]
    [Description("One person in full, including every company they are linked to and their deals.")]
    public Task<ContactDto> GetPerson(
        [Description("Person (contact) id (GUID).")] string id, CancellationToken ct = default)
        => contacts.GetAsync(RequiredGuid(id, "id"), ct);

    [McpServerTool(Name = "orbit_create_person")]
    [Description("Adds a person. firstName, lastName and ownerId are required; ownerId defaults to the " +
                 "signed-in caller. Give accountId to link them to a customer in the same call.")]
    public async Task<ContactDto> CreatePerson(CreateContactRequest input, CancellationToken ct = default)
    {
        NormalizeStrings(input);
        if (input.OwnerId is null) input.OwnerId = ActorId;
        Validate(input);
        return await contacts.CreateAsync(input, ct);
    }

    [McpServerTool(Name = "orbit_update_person")]
    [Description("Changes a person. Send only the fields to change; the rest keep their current value.")]
    public async Task<ContactDto> UpdatePerson(
        [Description("Person id (GUID).")] string id,
        [Description("First name.")] string? firstName = null,
        [Description("Last name.")] string? lastName = null,
        [Description("Email.")] string? email = null,
        [Description("Landline.")] string? phone = null,
        [Description("Mobile.")] string? mobile = null,
        [Description("City.")] string? city = null,
        [Description("Preferred channel, e.g. تماس, واتساپ.")] string? preferredChannel = null,
        [Description("Owner user id (GUID).")] string? ownerId = null,
        [Description("Free-text notes.")] string? notes = null,
        CancellationToken ct = default)
    {
        var contactId = RequiredGuid(id, "id");
        var existing = await contacts.GetAsync(contactId, ct);
        var primary = existing.Companies.Count > 0 ? existing.Companies[0] : null;

        var request = new UpdateContactRequest
        {
            FirstName = Optional(firstName) ?? existing.FirstName,
            LastName = Optional(lastName) ?? existing.LastName,
            Email = email is null ? existing.Email : Optional(email),
            Phone = phone is null ? existing.Phone : Optional(phone),
            Mobile = mobile is null ? existing.Mobile : Optional(mobile),
            City = city is null ? existing.City : Optional(city),
            PreferredChannel = preferredChannel is null ? existing.PreferredChannel : Optional(preferredChannel),
            TimeZoneId = existing.TimeZoneId,
            OwnerId = OptionalGuid(ownerId, "ownerId") ?? existing.OwnerId,
            LeadSourceId = existing.LeadSourceId,
            Notes = notes is null ? existing.Notes : Optional(notes),
            AccountId = primary?.AccountId,
            JobTitle = primary?.JobTitle,
            RelationshipType = primary?.RelationshipType ?? RelationshipType.PrimaryContact
        };

        Validate(request);
        return await contacts.UpdateAsync(contactId, request, ct);
    }
}
