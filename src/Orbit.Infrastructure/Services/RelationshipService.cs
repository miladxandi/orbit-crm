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

    /// <summary>Near-ring nodes the map draws at most. A company with more people than this says so in the caption.</summary>
    private const int NearRingCap = 14;

    /// <summary>Far-ring links per near node; past this the radial layout stops being readable.</summary>
    private const int FarRingPerNodeCap = 4;

    /// <summary>Distinct far-ring nodes overall, which is the real budget: one company may hang off several people.</summary>
    private const int FarRingTotalCap = 26;

    public async Task<RelationshipNetworkDto> AccountNetworkAsync(Guid accountId, CancellationToken ct = default)
    {
        Require(Permissions.AccountsView);
        var focus = await AccessibleAccountAsync(accountId, ct);

        var near = await Db.Relationships.AsNoTracking()
            .Where(r => r.AccountId == accountId)
            .OrderByDescending(r => r.IsPrimaryContact)
            .ThenByDescending(r => r.CanApproveBudget)
            .ThenBy(r => r.JobTitle)
            .Take(NearRingCap)
            .Select(r => new RingSide(r.ContactId, r.Contact!.FullName, r.JobTitle, r.RelationshipType, r.Status,
                r.IsPrimaryContact, r.CanApproveBudget))
            .ToListAsync(ct);

        var people = near.Select(n => n.Id).ToList();
        // The second hop is walked through the scope filter rather than after it: a company the viewer cannot open
        // is absent from the map entirely, not drawn grey or counted in the caption, because either one would
        // confirm that the record exists.
        var far = await Db.Relationships.AsNoTracking()
            .Where(r => people.Contains(r.ContactId) && r.AccountId != accountId)
            .Where(r => Scoped(Db.Accounts).Select(a => a.Id).Contains(r.AccountId))
            .Select(r => new RingCross(r.ContactId, r.AccountId, r.Account!.Name, r.Account!.Industry,
                r.RelationshipType, r.Status, r.JobTitle, r.IsPrimaryContact, r.CanApproveBudget))
            .ToListAsync(ct);

        var linkCount = await Db.Relationships.CountAsync(r => r.AccountId == accountId, ct);
        return Build(focus.Id, NetworkNodeKind.Account, focus.Name, focus.Industry, linkCount, near, far);
    }

    public async Task<RelationshipNetworkDto> ContactNetworkAsync(Guid contactId, CancellationToken ct = default)
    {
        Require(Permissions.ContactsView);
        var focus = await AccessibleContactAsync(contactId, ct);

        var near = await Db.Relationships.AsNoTracking()
            .Where(r => r.ContactId == contactId)
            .OrderByDescending(r => r.IsPrimaryContact)
            .ThenByDescending(r => r.CanApproveBudget)
            .ThenBy(r => r.JobTitle)
            .Take(NearRingCap)
            .Select(r => new RingSide(r.AccountId, r.Account!.Name, r.JobTitle, r.RelationshipType, r.Status,
                r.IsPrimaryContact, r.CanApproveBudget))
            .ToListAsync(ct);

        var companies = near.Select(n => n.Id).ToList();
        // Same rule as the other direction: a person outside the viewer's scope never reaches the map.
        var far = await Db.Relationships.AsNoTracking()
            .Where(r => companies.Contains(r.AccountId) && r.ContactId != contactId)
            .Where(r => Scoped(Db.Contacts).Select(c => c.Id).Contains(r.ContactId))
            .Select(r => new RingCross(r.AccountId, r.ContactId, r.Contact!.FullName, r.JobTitle,
                r.RelationshipType, r.Status, r.JobTitle, r.IsPrimaryContact, r.CanApproveBudget))
            .ToListAsync(ct);

        var linkCount = await Db.Relationships.CountAsync(r => r.ContactId == contactId, ct);
        return Build(focus.Id, NetworkNodeKind.Contact, focus.FullName, null, linkCount, near, far);
    }

    /// <summary>
    /// Turns the two query results into nodes and edges. Nothing in here is a database decision: the caps, the
    /// merge of a shared far record into one node, and the order the rings are walked in all exist so the drawing
    /// stays legible, and the links that were dropped travel out as <c>Omitted</c> instead of vanishing. A ring one
    /// row that the cap cut counts there too, because the reader cannot tell the two omissions apart.
    /// </summary>
    private static RelationshipNetworkDto Build(Guid focusId, NetworkNodeKind focusKind, string focusName,
        string? focusDetail, int focusLinks, IReadOnlyList<RingSide> near, IReadOnlyList<RingCross> far)
    {
        // The near ring is the opposite record type and the far ring is the same type as the focus: from a company
        // you reach people, and from those people you reach other companies. Writing that out keeps the far loop
        // below, which deliberately reuses focusKind, from looking like a mistake.
        var nearKind = focusKind == NetworkNodeKind.Account ? NetworkNodeKind.Contact : NetworkNodeKind.Account;

        // A company linked to two of these people is the most valuable node on the map, so the shared ones are
        // kept first: a cap must not cut a crossing while leaving a one-link neighbour in its place.
        var shared = far.GroupBy(f => f.Id).ToDictionary(g => g.Key, g => g.Count());
        var rank = new Dictionary<Guid, int>();
        for (var i = 0; i < near.Count; i++) rank[near[i].Id] = i;

        var kept = new List<RingCross>();
        var distinct = new HashSet<Guid>();
        var perNear = new Dictionary<Guid, int>();
        var omitted = Math.Max(0, focusLinks - near.Count);

        foreach (var link in far.OrderByDescending(f => shared[f.Id])
                     .ThenBy(f => rank.TryGetValue(f.NearId, out var r) ? r : int.MaxValue))
        {
            var used = perNear.TryGetValue(link.NearId, out var n) ? n : 0;
            var isNew = !distinct.Contains(link.Id);
            if (isNew && (used >= FarRingPerNodeCap || distinct.Count >= FarRingTotalCap))
            {
                omitted++;
                continue;
            }

            perNear[link.NearId] = used + 1;
            distinct.Add(link.Id);
            kept.Add(link);
        }

        var nodes = new List<NetworkNodeDto>(near.Count + distinct.Count + 1)
        {
            new(focusId, focusKind, focusName, focusDetail, true, false, false, null,
                RelationshipStatus.Active, focusLinks)
        };

        foreach (var side in near)
            nodes.Add(new NetworkNodeDto(side.Id, nearKind, side.Name, side.Detail, false, side.IsPrimary,
                side.CanApproveBudget, side.Role, side.Status, 1 + kept.Count(k => k.NearId == side.Id)));

        foreach (var group in kept.GroupBy(k => k.Id))
        {
            var first = group.First();
            nodes.Add(new NetworkNodeDto(group.Key, focusKind, first.Name, first.Detail, false,
                group.Any(g => g.IsPrimary), group.Any(g => g.CanApproveBudget), null,
                group.Any(g => g.Status == RelationshipStatus.Active) ? RelationshipStatus.Active : first.Status,
                group.Count()));
        }

        var edges = new List<NetworkEdgeDto>(near.Count + kept.Count);
        foreach (var side in near)
            edges.Add(new NetworkEdgeDto(focusId, side.Id, side.Role, side.Status, side.Detail));
        foreach (var link in kept)
            edges.Add(new NetworkEdgeDto(link.NearId, link.Id, link.Role, link.Status, link.JobTitle));

        return new RelationshipNetworkDto(focusId, focusKind, nodes, edges, omitted);
    }

    /// <summary>A node of the near ring: the record on the far side of a link that touches the focus.</summary>
    private sealed record RingSide(Guid Id, string Name, string? Detail, RelationshipType Role,
        RelationshipStatus Status, bool IsPrimary, bool CanApproveBudget);

    /// <summary>One second-hop link, read the same way from either side of the map.</summary>
    private sealed record RingCross(Guid NearId, Guid Id, string Name, string? Detail, RelationshipType Role,
        RelationshipStatus Status, string? JobTitle, bool IsPrimary, bool CanApproveBudget);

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
