using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Domain.Common;

namespace Orbit.Infrastructure.Services;

public class ActivityService(OrbitDbContext db, ICurrentUser currentUser)
    : ServiceBase(db, currentUser), IActivityService
{
    private const int TitleLimit = 200;
    private const int BodyLimit = 4000;
    private const int TimelineLimit = 200;

    private static readonly Dictionary<string, LambdaExpression> SortMap = new()
    {
        ["occurred"] = Key<Activity, DateTime>(a => a.OccurredAtUtc),
        ["created"] = Key<Activity, DateTime>(a => a.CreatedAtUtc),
        ["type"] = Key<Activity, ActivityType>(a => a.Type),
        ["title"] = Key<Activity, string>(a => a.Title)
    };

    public async Task<ActivityFeedDto> FeedAsync(ActivityFilters filters, CancellationToken ct = default)
    {
        Require(Permissions.ActivitiesView);
        var filtered = Filtered(filters);

        // Counts describe the whole filtered feed, not just the visible page.
        var counts = filters.IncludeCounts ? await CountsAsync(filtered, ct) : null;

        var ordered = Sort(filtered, filters.Sort, filters.Dir, SortMap,
            Key<Activity, DateTime>(a => a.OccurredAtUtc));
        var page = await ToPagedAsync(ordered, filters, ct);

        var names = await ResolveNamesAsync(page.Items, ct);
        var items = page.Items.Select(a => Map(a, names)).ToList();
        return new ActivityFeedDto(items, new PagedResult<ActivityDto>(items, page.Page, page.PageSize,
            page.TotalCount), counts);
    }

    public async Task<IReadOnlyList<ActivityDto>> TimelineAsync(string entityKind, Guid id, int take = 50,
        CancellationToken ct = default)
    {
        Require(Permissions.ActivitiesView);
        var kind = (entityKind ?? string.Empty).Trim().ToLowerInvariant();

        var owner = kind switch
        {
            "lead" => await Db.Leads.Where(e => e.Id == id).Select(e => (Guid?)e.OwnerId).FirstOrDefaultAsync(ct),
            "account" or "customer" => await Db.Accounts.Where(e => e.Id == id)
                .Select(e => (Guid?)e.OwnerId).FirstOrDefaultAsync(ct),
            "contact" => await Db.Contacts.Where(e => e.Id == id).Select(e => (Guid?)e.OwnerId)
                .FirstOrDefaultAsync(ct),
            "opportunity" or "deal" => await Db.Opportunities.Where(e => e.Id == id)
                .Select(e => (Guid?)e.OwnerId).FirstOrDefaultAsync(ct),
            _ => throw new DomainRuleException($"نوع رکورد خط زمانی ناشناخته است: {entityKind}")
        } ?? throw new NotFoundException(kind, id);

        RequireVisible(owner, kind, id);

        var query = Visible();
        query = kind switch
        {
            "lead" => query.Where(a => a.LeadId == id),
            "account" or "customer" => query.Where(a => a.AccountId == id),
            "contact" => query.Where(a => a.ContactId == id),
            _ => query.Where(a => a.OpportunityId == id)
        };

        var rows = await query
            .OrderByDescending(a => a.OccurredAtUtc)
            .ThenByDescending(a => a.Id)
            .Take(Math.Clamp(take, 1, TimelineLimit))
            .ToListAsync(ct);

        var names = await ResolveNamesAsync(rows, ct);
        return rows.Select(a => Map(a, names)).ToList();
    }

    public async Task<ActivityDto> AddAsync(CreateActivityRequest request, CancellationToken ct = default)
    {
        Require(Permissions.ActivitiesView);
        if (request.LeadId is null && request.AccountId is null && request.ContactId is null &&
            request.OpportunityId is null)
            throw new DomainRuleException("رویداد باید به سرنخ، مشتری، مخاطب یا فرصت متصل باشد.");

        if (request.LeadId is not null) Require(Permissions.LeadsEdit);
        if (request.AccountId is not null) Require(Permissions.AccountsEdit);
        if (request.ContactId is not null) Require(Permissions.ContactsEdit);
        if (request.OpportunityId is not null) Require(Permissions.DealsEdit);
        await EnsureTargetsAsync(request.LeadId, request.AccountId, request.ContactId, request.OpportunityId, ct);

        var title = Clean(request.Title) ?? throw new DomainRuleException("برای رویداد خط زمانی یک عنوان بنویسید.");
        if (title.Length > TitleLimit)
            throw new DomainRuleException($"عنوان رویداد خط زمانی حداکثر {TitleLimit} نویسه است.");

        // An unset or system written kind never reaches this route; a person leaves notes and touches records.
        var type = Enum.IsDefined(request.Type) && ManualTypes.Contains(request.Type)
            ? request.Type
            : ActivityType.Note;

        var now = DateTime.UtcNow;
        var activity = Activity.Create(type, title, request.OccurredAtUtc ?? now, ActorId,
            body: Clip(Clean(request.Body), BodyLimit), leadId: request.LeadId, accountId: request.AccountId,
            contactId: request.ContactId, opportunityId: request.OpportunityId);

        Db.Activities.Add(activity);
        await Db.SaveChangesAsync(ct);

        var names = await ResolveNamesAsync([activity], ct);
        return Map(activity, names);
    }

    private static readonly ActivityType[] ManualTypes =
    [
        ActivityType.Note, ActivityType.Call, ActivityType.Meeting, ActivityType.Email, ActivityType.FollowUp,
        ActivityType.Task, ActivityType.DealUpdate
    ];

    private IQueryable<Activity> Filtered(ActivityFilters filters)
    {
        var query = Visible();

        if (filters.Type is { } type) query = query.Where(a => a.Type == type);
        if (filters.LeadId is { } leadId) query = query.Where(a => a.LeadId == leadId);
        if (filters.AccountId is { } accountId) query = query.Where(a => a.AccountId == accountId);
        if (filters.ContactId is { } contactId) query = query.Where(a => a.ContactId == contactId);
        if (filters.OpportunityId is { } dealId) query = query.Where(a => a.OpportunityId == dealId);
        if (filters.FromUtc is { } from) query = query.Where(a => a.OccurredAtUtc >= from);
        if (filters.ToUtc is { } to) query = query.Where(a => a.OccurredAtUtc <= to);

        // A timeline entry has no owner column: the actor stands in for it.
        if (filters.OnlyMine) query = query.Where(a => a.PerformedById == ActorId);
        if (filters.OwnerId is { } actorId) query = query.Where(a => a.PerformedById == actorId);

        return Search(query, filters.Q, a => a.Title, a => a.Body);
    }

    /// <summary>
    /// Data scope has no column on Activity, so an entry is visible when ANY record it
    /// links to is owned by somebody inside the caller's scope.
    /// </summary>
    private IQueryable<Activity> Visible()
    {
        var query = Db.Activities.AsNoTracking();
        if (Current.Scope == DataScope.All) return query;

        var owners = Current.Scope == DataScope.Own
            ? new[] { ActorId }
            : Current.TeamOwnerIds.Append(ActorId).ToArray();

        return query.Where(a =>
            (a.Lead != null && owners.Contains(a.Lead.OwnerId))
            || (a.Account != null && owners.Contains(a.Account.OwnerId))
            || (a.Contact != null && owners.Contains(a.Contact.OwnerId))
            || (a.Opportunity != null && owners.Contains(a.Opportunity.OwnerId))
            // A task or a call can be the only record an entry points at.
            || (a.Call != null && owners.Contains(a.Call.OwnerId))
            || (a.Task != null && owners.Contains(a.Task.OwnerId)));
    }

    private static async Task<ActivityCounts> CountsAsync(IQueryable<Activity> query, CancellationToken ct)
    {
        var rows = await query.GroupBy(a => a.Type)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);

        int Of(ActivityType type) => rows.FirstOrDefault(r => r.Key == type)?.Count ?? 0;

        // A Call entry is written together with its outcome and a DealUpdate entry with
        // every stage move, so the timeline rows answer the four counters directly.
        return new ActivityCounts(Of(ActivityType.Call), Of(ActivityType.Email), Of(ActivityType.Note),
            Of(ActivityType.DealUpdate));
    }

    private async Task EnsureTargetsAsync(Guid? leadId, Guid? accountId, Guid? contactId, Guid? opportunityId,
        CancellationToken ct)
    {
        await RequireTargetAsync(Db.Leads, leadId, nameof(Lead), ct);
        await RequireTargetAsync(Db.Accounts, accountId, nameof(Account), ct);
        await RequireTargetAsync(Db.Contacts, contactId, nameof(Contact), ct);
        await RequireTargetAsync(Db.Opportunities, opportunityId, nameof(Opportunity), ct);
    }

    private async Task RequireTargetAsync<TEntity>(DbSet<TEntity> set, Guid? id, string name, CancellationToken ct)
        where TEntity : EntityBase, IOwned
    {
        if (id is not { } target) return;
        var owner = await set.Where(e => e.Id == target).Select(e => (Guid?)e.OwnerId).FirstOrDefaultAsync(ct)
                    ?? throw new NotFoundException(name, target);
        RequireVisible(owner, name, target);
    }

    /// <summary>Five dictionary queries for the whole page instead of a lookup per row.</summary>
    private async Task<Names> ResolveNamesAsync(IReadOnlyList<Activity> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return Names.Empty;

        var userIds = Distinct(rows, a => a.PerformedById);
        var leadIds = Distinct(rows, a => a.LeadId);
        var accountIds = Distinct(rows, a => a.AccountId);
        var contactIds = Distinct(rows, a => a.ContactId);
        var dealIds = Distinct(rows, a => a.OpportunityId);

        var users = await Db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var leads = await Db.Leads.AsNoTracking().Where(l => leadIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => l.FullName, ct);
        var accounts = await Db.Accounts.AsNoTracking().Where(a => accountIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var people = await Db.Contacts.AsNoTracking().Where(c => contactIds.Contains(c.Id))
            .Select(c => new { c.Id, c.FirstName, c.LastName }).ToListAsync(ct);
        var contacts = people.ToDictionary(c => c.Id, c => $"{c.FirstName} {c.LastName}".Trim());
        var deals = await Db.Opportunities.AsNoTracking().Where(o => dealIds.Contains(o.Id))
            .ToDictionaryAsync(o => o.Id, o => o.Title, ct);

        return new Names(users, leads, accounts, contacts, deals);
    }

    private static Guid[] Distinct(IReadOnlyList<Activity> rows, Func<Activity, Guid?> selector)
        => rows.Select(selector).Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToArray();

    private static ActivityDto Map(Activity a, Names n)
        => new(a.Id, a.Type, a.Title, a.Body, a.OccurredAtUtc, a.PerformedById,
            a.PerformedById is { } actor ? n.Users.GetValueOrDefault(actor, "—") : null,
            a.LeadId, a.LeadId is { } lead ? n.Leads.GetValueOrDefault(lead) : null,
            a.AccountId, a.AccountId is { } account ? n.Accounts.GetValueOrDefault(account) : null,
            a.ContactId, a.ContactId is { } contact ? n.Contacts.GetValueOrDefault(contact) : null,
            a.OpportunityId, a.OpportunityId is { } deal ? n.Deals.GetValueOrDefault(deal) : null,
            a.CallId, a.TaskId, a.NoteId, a.MetadataJson);

    private sealed record Names(
        IReadOnlyDictionary<Guid, string> Users,
        IReadOnlyDictionary<Guid, string> Leads,
        IReadOnlyDictionary<Guid, string> Accounts,
        IReadOnlyDictionary<Guid, string> Contacts,
        IReadOnlyDictionary<Guid, string> Deals)
    {
        public static Names Empty { get; } = new(
            new Dictionary<Guid, string>(), new Dictionary<Guid, string>(), new Dictionary<Guid, string>(),
            new Dictionary<Guid, string>(), new Dictionary<Guid, string>());
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Clip(string? value, int max)
        => string.IsNullOrEmpty(value) || value.Length <= max ? value! : value[..max];
}
