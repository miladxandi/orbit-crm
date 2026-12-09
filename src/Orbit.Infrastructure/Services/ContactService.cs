using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Services;

public class ContactService(OrbitDbContext db, ICurrentUser currentUser, IMoneyConverter money)
    : ServiceBase(db, currentUser), IContactService
{
    private static readonly Dictionary<string, LambdaExpression> SortMap = new()
    {
        ["name"] = Key<Contact, string>(e => e.LastName),
        ["first"] = Key<Contact, string>(e => e.FirstName),
        ["email"] = Key<Contact, string?>(e => e.Email),
        ["created"] = Key<Contact, DateTime>(e => e.CreatedAtUtc)
    };

    public async Task<PagedResult<ContactListItemDto>> ListAsync(ContactFilters filters, CancellationToken ct = default)
    {
        Require(Permissions.ContactsView);
        var page = await ToPagedAsync(Ordered(Filtered(filters), filters), filters, ct);
        var ids = page.Items.Select(c => c.Id).ToArray();
        var rows = await SummariesAsync(ids, ct);
        var names = await UserNamesAsync(ct);

        var items = page.Items.Select(c =>
        {
            rows.TryGetValue(c.Id, out var row);
            return new ContactListItemDto(c.Id, c.FirstName, c.LastName, c.FullName, c.Email, c.Phone, c.Mobile,
                c.OwnerId, names.GetValueOrDefault(c.OwnerId, "—"), row?.CompanyLabel, row?.PrimaryRelationship,
                row?.CompanyCount ?? 0, c.CreatedAtUtc);
        }).ToList();

        return new PagedResult<ContactListItemDto>(items, page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<ContactTabCounts> CountsAsync(ContactFilters filters, CancellationToken ct = default)
    {
        Require(Permissions.ContactsView);
        var query = Scoped(Db.Contacts);
        var all = await query.CountAsync(ct);
        var visible = Scoped(Db.Contacts).Select(c => c.Id).ToArray();
        var key = await Db.Relationships.CountAsync(r => r.IsPrimaryContact &&
                                                         r.Status == RelationshipStatus.Active &&
                                                         visible.Contains(r.ContactId), ct);
        var since = DayStartUtc(DateTime.UtcNow.AddDays(-30));
        var recent = await query.CountAsync(c => c.CreatedAtUtc >= since, ct);
        return new ContactTabCounts(all, key, recent);
    }

    public async Task<ContactDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.ContactsView);
        var contact = await Scoped(Db.Contacts).AsNoTracking()
            .Include(c => c.LeadSource)
            .Include(c => c.Relationships).ThenInclude(r => r.Account)
            .Include(c => c.Relationships).ThenInclude(r => r.Opportunities).ThenInclude(o => o.Opportunity)
            .FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException(nameof(Contact), id);

        var names = await UserNamesAsync(ct);
        var companies = contact.Relationships.OrderByDescending(r => r.IsPrimaryContact)
            .ThenBy(r => r.Status)
            .Select(AccountService.MapRelationship)
            .ToList();

        var deals = contact.Relationships
            .SelectMany(r => r.Opportunities)
            .Select(oc => oc.Opportunity)
            .Where(o => o is not null)
            .GroupBy(o => o!.Id)
            .Select(g => g.First()!)
            .ToList();

        return new ContactDto(contact.Id, contact.FirstName, contact.LastName, contact.FullName, contact.Email,
            contact.Phone, contact.Mobile, contact.City, contact.PreferredChannel, contact.TimeZoneId,
            contact.OwnerId, names.GetValueOrDefault(contact.OwnerId, "—"), contact.LeadSourceId,
            contact.LeadSource?.Name, contact.Notes, contact.BirthdayUtc, contact.ConvertedFromLeadId, companies,
            deals.Select(o => MapDeal(o, companies, names)).ToList(), contact.CreatedAtUtc, contact.UpdatedAtUtc);
    }

    public async Task<ContactDto> CreateAsync(CreateContactRequest request, CancellationToken ct = default)
    {
        Require(Permissions.ContactsCreate);
        var owner = await ResolveOwnerAsync(request.OwnerId, ct);
        var email = Clean(request.Email)?.ToLowerInvariant();
        await EnsureEmailFreeAsync(email, null, ct);

        var contact = new Contact
        {
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            Email = email,
            Phone = Clean(request.Phone),
            Mobile = Clean(request.Mobile),
            City = Clean(request.City),
            PreferredChannel = Clean(request.PreferredChannel),
            TimeZoneId = Clean(request.TimeZoneId),
            OwnerId = owner,
            LeadSourceId = request.LeadSourceId,
            Notes = Clean(request.Notes),
        };

        Db.Contacts.Add(contact);
        await Db.SaveChangesAsync(ct);

        if (request.AccountId is { } accountId)
        {
            var rel = new AccountContactRelationship
            {
                AccountId = accountId,
                ContactId = contact.Id,
                JobTitle = Clean(request.JobTitle) ?? "—",
                RelationshipType = request.RelationshipType,
                IsPrimaryContact = request.RelationshipType == RelationshipType.PrimaryContact,
                Status = RelationshipStatus.Active,
                StartDateUtc = DateTime.UtcNow
            };
            Db.Relationships.Add(rel);
        }

        Db.Activities.Add(Activity.Create(ActivityType.Created, "مخاطب جدید ایجاد شد", DateTime.UtcNow, ActorId,
            body: contact.FullName, contactId: contact.Id, accountId: request.AccountId));
        await Db.SaveChangesAsync(ct);
        return await GetAsync(contact.Id, ct);
    }

    public async Task<ContactDto> UpdateAsync(Guid id, UpdateContactRequest request, CancellationToken ct = default)
    {
        Require(Permissions.ContactsEdit);
        var contact = await Scoped(Db.Contacts).FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException(nameof(Contact), id);

        var email = Clean(request.Email)?.ToLowerInvariant();
        await EnsureEmailFreeAsync(email, id, ct);

        var before = contact.FullName;
        var owner = await ResolveOwnerAsync(request.OwnerId, ct);
        var statusChanged = contact.OwnerId != owner;

        contact.FirstName = request.FirstName.Trim();
        contact.LastName = request.LastName.Trim();
        contact.Email = email;
        contact.Phone = Clean(request.Phone);
        contact.Mobile = Clean(request.Mobile);
        contact.City = Clean(request.City);
        contact.PreferredChannel = Clean(request.PreferredChannel);
        contact.TimeZoneId = Clean(request.TimeZoneId);
        contact.OwnerId = owner;
        contact.LeadSourceId = request.LeadSourceId;
        contact.Notes = Clean(request.Notes);

        if (statusChanged)
            Db.Activities.Add(Activity.Create(ActivityType.StatusChange, "مالک مخاطب تغییر کرد", DateTime.UtcNow,
                ActorId, $"{before} → {contact.FullName}", contactId: contact.Id));

        await Db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.ContactsDelete);
        var contact = await Scoped(Db.Contacts).FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException(nameof(Contact), id);

        var openDeals = await Db.OpportunityContacts.CountAsync(oc => oc.ContactId == id &&
                                                                    oc.Opportunity!.Status ==
                                                                    OpportunityStatus.Open, ct);
        if (openDeals > 0)
            throw new DomainRuleException("این مخاطب در فرصت‌های باز درگیر است؛ ابتدا او را از آن‌ها خارج کنید.");

        foreach (var rel in await Db.Relationships.Where(r => r.ContactId == id).ToListAsync(ct))
        {
            rel.Status = RelationshipStatus.Ended;
            rel.EndDateUtc = DateTime.UtcNow;
        }

        contact.IsDeleted = true;
        contact.DeletedAtUtc = DateTime.UtcNow;
        contact.DeletedById = ActorId;
        await Db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ContactListItemDto>> FindSimilarAsync(string? email, string? name,
        CancellationToken ct = default)
    {
        Require(Permissions.ContactsView);
        var query = Scoped(Db.Contacts);
        var normalized = Clean(email)?.ToLowerInvariant();

        if (normalized is not null)
            query = query.Where(c => c.Email != null && c.Email.Contains(normalized));
        else if (Clean(name) is { } term)
            query = Search(query, term, c => c.FirstName, c => c.LastName, c => c.Email);
        else
            return [];

        var top = await query.OrderByDescending(c => c.CreatedAtUtc).Take(10).ToListAsync(ct);
        var ids = top.Select(c => c.Id).ToArray();
        var rows = await SummariesAsync(ids, ct);
        var names = await UserNamesAsync(ct);

        return top.Select(c =>
        {
            rows.TryGetValue(c.Id, out var row);
            return new ContactListItemDto(c.Id, c.FirstName, c.LastName, c.FullName, c.Email, c.Phone, c.Mobile,
                c.OwnerId, names.GetValueOrDefault(c.OwnerId, "—"), row?.CompanyLabel, row?.PrimaryRelationship,
                row?.CompanyCount ?? 0, c.CreatedAtUtc);
        }).ToList();
    }

    private IQueryable<Contact> Filtered(ContactFilters filters)
    {
        var query = Scoped(Db.Contacts);
        if (filters.AccountId is { } accountId)
            query = query.Where(c => c.Relationships.Any(r => r.AccountId == accountId));
        if (filters.RelationshipType is { } relType)
            query = query.Where(c => c.Relationships.Any(r => r.RelationshipType == relType));
        if (filters.OnlyKeyContacts)
            query = query.Where(c => c.Relationships.Any(r => r.IsPrimaryContact || r.CanApproveBudget));
        if (filters.RecentlyAdded)
        {
            var since = DayStartUtc(DateTime.UtcNow.AddDays(-30));
            query = query.Where(c => c.CreatedAtUtc >= since);
        }
        if (filters.OwnerId is { } ownerId) query = query.Where(c => c.OwnerId == ownerId);
        if (filters.OnlyMine) query = query.Where(c => c.OwnerId == ActorId);
        return Search(query, filters.Q, c => c.FirstName, c => c.LastName, c => c.Email, c => c.Phone, c => c.City);
    }

    private static IOrderedQueryable<Contact> Ordered(IQueryable<Contact> query, ContactFilters filters)
        => Sort(query, filters.Sort, filters.Dir, SortMap, Key<Contact, DateTime>(e => e.CreatedAtUtc));

    private sealed record CompanyRow(string? CompanyLabel, RelationshipType? PrimaryRelationship, int CompanyCount);

    /// <summary>Company badges for a whole page in two queries.</summary>
    private async Task<Dictionary<Guid, CompanyRow>> SummariesAsync(Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return [];

        var rows = await Db.Relationships.AsNoTracking()
            .Where(r => ids.Contains(r.ContactId) && r.Status != RelationshipStatus.Ended)
            .Select(r => new
            {
                r.ContactId,
                r.Account!.Name,
                r.JobTitle,
                r.RelationshipType,
                r.IsPrimaryContact,
                r.Status
            })
            .ToListAsync(ct);

        return rows.GroupBy(r => r.ContactId).ToDictionary(g => g.Key, g =>
        {
            var ordered = g.OrderByDescending(r => r.IsPrimaryContact)
                .ThenBy(r => r.Status == RelationshipStatus.Active ? 0 : 1)
                .ToList();
            var first = ordered[0];
            return new CompanyRow($"{first.Name} · {first.JobTitle}",
                first.IsPrimaryContact ? first.RelationshipType : null, ordered.Select(r => r.Name).Distinct().Count());
        });
    }

    private OpportunityListItemDto MapDeal(Opportunity deal, IReadOnlyList<RelationshipDto> companies,
        Dictionary<Guid, string> names)
        => new(deal.Id, deal.Title, deal.AccountId,
            companies.FirstOrDefault(c => c.AccountId == deal.AccountId)?.AccountName, deal.LeadId, null,
            deal.StageId, deal.Stage?.Name ?? "—", deal.Stage?.Color, deal.Status, deal.Amount, deal.CurrencyCode,
            money.ToDefault(deal.Amount, deal.CurrencyCode),
            money.ToDefaultWeighted(deal.Amount, deal.Probability, deal.CurrencyCode), deal.Probability,
            deal.ExpectedCloseDateUtc, deal.Priority, deal.OwnerId, names.GetValueOrDefault(deal.OwnerId, "—"),
            deal.NextAction, deal.NextActionDateUtc, deal.CreatedAtUtc);

    private async Task EnsureEmailFreeAsync(string? email, Guid? exceptId, CancellationToken ct)
    {
        if (email is null) return;
        if (await Db.Contacts.AnyAsync(c => c.Email == email && c.Id != exceptId, ct))
            throw new DomainRuleException("مخاطبی با این ایمیل از قبل ثبت شده است. برای جلوگیری از داده تکراری، همان رکورد را ویرایش کنید.");
    }

    private async Task<Guid> ResolveOwnerAsync(Guid? requested, CancellationToken ct)
    {
        if (requested is null || requested == ActorId) return ActorId;
        Require(Permissions.ContactsEdit);
        await EnsureUserAsync(requested.Value, ct);
        return requested.Value;
    }

    private async Task EnsureUserAsync(Guid userId, CancellationToken ct)
    {
        if (!await ActiveUsers().AnyAsync(u => u.Id == userId, ct))
            throw new DomainRuleException("عضو تیم انتخاب شده وجود ندارد یا غیرفعال است.");
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
