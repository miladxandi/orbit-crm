using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// The company ↔ person link. Roles, seniority and budget authority live here, never on
/// the person, so a decision-maker and our day-to-day contact can be different people.
/// </summary>
public class RelationshipService(OrbitDbContext db, ICurrentUser currentUser)
    : ServiceBase(db, currentUser), IRelationshipService
{
    public async Task<RelationshipDto> CreateAsync(UpsertRelationshipRequest request, CancellationToken ct = default)
    {
        Require(Permissions.RelationshipsManage);
        var account = await AccessibleAccountAsync(request.AccountId, ct);
        var contact = await AccessibleContactAsync(request.ContactId, ct);
        await EnsureNoDuplicateAsync(request.AccountId, request.ContactId, request.RelationshipType, null, ct);

        var now = DateTime.UtcNow;
        var relationship = new AccountContactRelationship
        {
            AccountId = account.Id,
            ContactId = contact.Id,
            JobTitle = RequireText(request.JobTitle, "عنوان شغلی"),
            RelationshipType = request.RelationshipType,
            Status = request.Status,
            IsPrimaryContact = request.IsPrimaryContact,
            CanApproveBudget = request.CanApproveBudget,
            Notes = Clean(request.Notes),
            StartDateUtc = request.StartDateUtc ?? now,
            EndDateUtc = request.EndDateUtc
        };

        Db.Relationships.Add(relationship);
        await NormalizePrimaryAsync(account.Id, null, request.IsPrimaryContact, ct);

        Db.Activities.Add(Activity.Create(ActivityType.RelationshipChange,
            $"مخاطب به شرکت متصل شد: {contact.FullName}", now, ActorId,
            $"{account.Name} · {relationship.JobTitle}", accountId: account.Id, contactId: contact.Id,
            metadata: new { relationshipType = relationship.RelationshipType.ToString(), relationship.IsPrimaryContact }));

        await Db.SaveChangesAsync(ct);
        return await ReadAsync(relationship.Id, ct);
    }

    public async Task<RelationshipDto> UpdateAsync(Guid id, UpsertRelationshipRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.RelationshipsManage);
        var relationship = await Db.Relationships.Include(r => r.Account).Include(r => r.Contact)
            .FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("ارتباط", id);

        await AccessibleAccountAsync(relationship.AccountId, ct);
        if (relationship.ContactId != request.ContactId || relationship.AccountId != request.AccountId)
            throw new DomainRuleException("برای جابه‌جایی ارتباط میان شرکت‌ها یا مخاطب‌ها، ارتباط را حذف و دوباره بسازید.");

        await EnsureNoDuplicateAsync(relationship.AccountId, relationship.ContactId, request.RelationshipType, id, ct);

        var now = DateTime.UtcNow;
        relationship.JobTitle = RequireText(request.JobTitle, "عنوان شغلی");
        relationship.RelationshipType = request.RelationshipType;
        relationship.Status = request.Status;
        relationship.IsPrimaryContact = request.IsPrimaryContact;
        relationship.CanApproveBudget = request.CanApproveBudget;
        relationship.Notes = Clean(request.Notes);
        relationship.StartDateUtc = request.StartDateUtc ?? relationship.StartDateUtc ?? now;
        relationship.EndDateUtc = request.EndDateUtc;

        if (request.Status == RelationshipStatus.Ended && relationship.EndDateUtc is null)
            relationship.EndDateUtc = now;

        await NormalizePrimaryAsync(relationship.AccountId, id, request.IsPrimaryContact, ct);

        Db.Activities.Add(Activity.Create(ActivityType.RelationshipChange,
            $"نقش {relationship.Contact?.FullName} در {relationship.Account?.Name} به‌روزرسانی شد", now, ActorId,
            relationship.JobTitle, accountId: relationship.AccountId, contactId: relationship.ContactId,
            metadata: new { relationship.RelationshipType, relationship.IsPrimaryContact,
                canApproveBudget = relationship.CanApproveBudget }));

        await Db.SaveChangesAsync(ct);
        return await ReadAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.RelationshipsManage);
        var relationship = await Db.Relationships.Include(r => r.Account).Include(r => r.Contact)
            .FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("ارتباط", id);

        await AccessibleAccountAsync(relationship.AccountId, ct);

        var inDeals = await Db.OpportunityContacts.CountAsync(oc => oc.RelationshipId == id, ct);
        if (inDeals > 0)
            throw new DomainRuleException("این ارتباط در کمیته خرید یک فرصت ثبت شده است؛ ابتدا آن را از فرصت خارج کنید.");

        var now = DateTime.UtcNow;
        relationship.IsDeleted = true;
        relationship.DeletedAtUtc = now;
        relationship.DeletedById = ActorId;

        Db.Activities.Add(Activity.Create(ActivityType.RelationshipChange,
            $"ارتباط قطع شد: {relationship.Contact?.FullName} از {relationship.Account?.Name}", now, ActorId,
            accountId: relationship.AccountId, contactId: relationship.ContactId));

        await Db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<RelationshipDto>> ForAccountAsync(Guid accountId, CancellationToken ct = default)
    {
        Require(Permissions.AccountsView);
        await AccessibleAccountAsync(accountId, ct);
        return await Query().Where(r => r.AccountId == accountId).Select(Map).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<RelationshipDto>> ForContactAsync(Guid contactId, CancellationToken ct = default)
    {
        Require(Permissions.ContactsView);
        await AccessibleContactAsync(contactId, ct);
        return await Query().Where(r => r.ContactId == contactId).Select(Map).ToListAsync(ct);
    }

    private IQueryable<AccountContactRelationship> Query()
        => Db.Relationships.Include(r => r.Account).Include(r => r.Contact)
            .OrderByDescending(r => r.IsPrimaryContact)
            .ThenBy(r => r.Status == RelationshipStatus.Active ? 0 : 1)
            .ThenBy(r => r.JobTitle);

    private static Expression<Func<AccountContactRelationship, RelationshipDto>> Map =>
        r => new RelationshipDto(r.Id, r.AccountId, r.Account!.Name, r.Account.Type, r.ContactId,
            r.Contact!.FullName, r.JobTitle, r.RelationshipType, r.Status, r.IsPrimaryContact, r.CanApproveBudget,
            r.Notes, r.StartDateUtc, r.EndDateUtc, r.Contact.Email, r.Contact.Phone ?? r.Contact.Mobile);

    private async Task<RelationshipDto> ReadAsync(Guid id, CancellationToken ct)
        => await Query().Where(r => r.Id == id).Select(Map).FirstOrDefaultAsync(ct)
           ?? throw new NotFoundException("ارتباط", id);

    /// <summary>A company keeps exactly one active primary contact.</summary>
    private async Task NormalizePrimaryAsync(Guid accountId, Guid? keepId, bool makePrimary, CancellationToken ct)
    {
        if (!makePrimary) return;
        var others = await Db.Relationships
            .Where(r => r.AccountId == accountId && r.Id != keepId && r.IsPrimaryContact &&
                        r.Status == RelationshipStatus.Active)
            .ToListAsync(ct);

        foreach (var other in others) other.IsPrimaryContact = false;
    }

    private async Task EnsureNoDuplicateAsync(Guid accountId, Guid contactId, RelationshipType type, Guid? exceptId,
        CancellationToken ct)
    {
        if (await Db.Relationships.AnyAsync(r => r.AccountId == accountId && r.ContactId == contactId &&
                                                 r.RelationshipType == type && r.Id != exceptId, ct))
            throw new DomainRuleException("این شخص با همین نقش از قبل در این شرکت ثبت شده است.");
    }

    private async Task<Account> AccessibleAccountAsync(Guid accountId, CancellationToken ct)
    {
        var account = await Scoped(Db.Accounts).FirstOrDefaultAsync(a => a.Id == accountId, ct)
            ?? throw new NotFoundException(nameof(Account), accountId);
        return account;
    }

    private async Task<Contact> AccessibleContactAsync(Guid contactId, CancellationToken ct)
    {
        var contact = await Scoped(Db.Contacts).FirstOrDefaultAsync(c => c.Id == contactId, ct)
            ?? throw new NotFoundException(nameof(Contact), contactId);
        return contact;
    }

    private static string RequireText(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new DomainRuleException($"{label} الزامی است.");
        return value.Trim();
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
