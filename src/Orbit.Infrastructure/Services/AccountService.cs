using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Services;

public class AccountService(OrbitDbContext db, ICurrentUser currentUser, IMoneyConverter money)
    : ServiceBase(db, currentUser), IAccountService
{
    private static readonly Dictionary<string, LambdaExpression> SortMap = new()
    {
        ["name"] = Key<Account, string>(e => e.Name),
        ["type"] = Key<Account, AccountType>(e => e.Type),
        ["status"] = Key<Account, AccountStatus>(e => e.Status),
        ["created"] = Key<Account, DateTime>(e => e.CreatedAtUtc),
        ["since"] = Key<Account, DateTime?>(e => e.CustomerSinceUtc)
    };

    public async Task<PagedResult<AccountListItemDto>> ListAsync(AccountFilters filters, CancellationToken ct = default)
    {
        Require(Permissions.AccountsView);
        var query = Filtered(filters);
        var ordered = Sort(query, filters.Sort, filters.Dir, SortMap,
            Key<Account, DateTime>(e => e.CreatedAtUtc));

        var page = await ToPagedAsync(ordered, filters, ct);
        var stats = await StatsAsync(page.Items.Select(a => a.Id).ToArray(), ct);
        var names = await UserNamesAsync(ct);

        var items = page.Items.Select(a =>
        {
            stats.TryGetValue(a.Id, out var s);
            s ??= new AccountStats(0, 0m, 0m, 0m, null);
            return new AccountListItemDto(a.Id, a.Name, a.Type, a.Status, a.Website, a.Email, a.Phone, a.Industry,
                a.OwnerId, names.GetValueOrDefault(a.OwnerId, "—"), s.People, s.LifetimeRevenue, s.OpenPipeline,
                s.LastInteraction, a.CreatedAtUtc);
        }).ToList();

        return new PagedResult<AccountListItemDto>(items, page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<AccountTabCounts> CountsAsync(AccountFilters filters, CancellationToken ct = default)
    {
        Require(Permissions.AccountsView);
        var query = Scoped(Db.Accounts);
        var all = await query.CountAsync(ct);
        var corporate = await query.CountAsync(a => a.Type == AccountType.Corporate, ct);
        var individual = await query.CountAsync(a => a.Type == AccountType.Individual, ct);
        var active = await query.CountAsync(a => a.Status == AccountStatus.Active, ct);
        return new AccountTabCounts(all, corporate, individual, active);
    }

    private IQueryable<Account> Filtered(AccountFilters filters)
    {
        var query = Scoped(Db.Accounts);
        if (filters.Type is { } type) query = query.Where(a => a.Type == type);
        if (filters.Status is { } status) query = query.Where(a => a.Status == status);
        if (filters.LeadSourceId is { } sourceId) query = query.Where(a => a.LeadSourceId == sourceId);
        if (filters.OnlyMine) query = query.Where(a => a.OwnerId == ActorId);
        if (filters.OwnerId is { } owner) query = query.Where(a => a.OwnerId == owner);

        return Search(query, filters.Q, a => a.Name, a => a.Website, a => a.Email, a => a.Phone, a => a.Industry,
            a => a.City, a => a.NationalId);
    }

    private sealed record AccountStats(int People, decimal LifetimeRevenue, decimal OpenPipeline,
        decimal ClosedWon, DateTime? LastInteraction);

    /// <summary>One aggregate pass for the whole page instead of N+1 per account.</summary>
    private async Task<Dictionary<Guid, AccountStats>> StatsAsync(Guid[] accountIds, CancellationToken ct)
    {
        if (accountIds.Length == 0) return [];

        var deals = await Db.Opportunities.AsNoTracking()
            .Where(o => o.AccountId != null && accountIds.Contains(o.AccountId.Value))
            .Select(o => new { AccountId = o.AccountId!.Value, o.Amount, o.CurrencyCode, o.Status })
            .ToListAsync(ct);

        var people = await Db.Relationships.AsNoTracking()
            .Where(r => accountIds.Contains(r.AccountId) && r.Status == RelationshipStatus.Active)
            .GroupBy(r => r.AccountId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var interactions = await Db.Activities.AsNoTracking()
            .Where(a => a.AccountId != null && accountIds.Contains(a.AccountId.Value))
            .GroupBy(a => a.AccountId!.Value)
            .Select(g => new { g.Key, Last = g.Max(a => a.OccurredAtUtc) })
            .ToListAsync(ct);

        var result = accountIds.ToDictionary(id => id, _ => new AccountStats(0, 0m, 0m, 0m, null));

        foreach (var group in deals.GroupBy(d => d.AccountId))
        {
            var lifetime = group.Where(d => d.Status == OpportunityStatus.Won)
                .Sum(d => money.ToDefault(d.Amount, d.CurrencyCode));
            var open = group.Where(d => d.Status == OpportunityStatus.Open)
                .Sum(d => money.ToDefault(d.Amount, d.CurrencyCode));
            var won = group.Count(d => d.Status == OpportunityStatus.Won);

            result[group.Key] = result[group.Key] with
            {
                LifetimeRevenue = Math.Round(lifetime, 2, MidpointRounding.AwayFromZero),
                OpenPipeline = Math.Round(open, 2, MidpointRounding.AwayFromZero),
                ClosedWon = won
            };
        }

        foreach (var row in people)
            result[row.Key] = result[row.Key] with { People = row.Count };

        foreach (var row in interactions)
            result[row.Key] = result[row.Key] with { LastInteraction = row.Last };

        return result;
    }

    public async Task<AccountDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.AccountsView);
        var account = await Db.Accounts.AsNoTracking()
                          .Include(a => a.LeadSource)
                          .Include(a => a.Owner)
                          .Include(a => a.Relationships).ThenInclude(r => r.Contact)
                          .Include(a => a.Opportunities).ThenInclude(o => o.Stage)
                          .FirstOrDefaultAsync(a => a.Id == id, ct)
                      ?? throw new NotFoundException(nameof(Account), id);

        RequireVisible(account.OwnerId, nameof(Account), id);

        var stats = await StatsAsync([account.Id], ct);
        stats.TryGetValue(account.Id, out var s);

        var people = account.Relationships
            .OrderByDescending(r => r.IsPrimaryContact)
            .ThenBy(r => r.JobTitle)
            .Select(r => MapRelationship(r))
            .ToList();

        var deals = account.Opportunities
            .OrderByDescending(o => o.CreatedAtUtc)
            .Select(o => new OpportunityListItemDto(o.Id, o.Title, o.AccountId, account.Name, o.LeadId, null,
                o.StageId, o.Stage?.Name ?? "—", o.Stage?.Color, o.Status, o.Amount, o.CurrencyCode,
                money.ToDefault(o.Amount, o.CurrencyCode),
                money.ToDefaultWeighted(o.Amount, o.Probability, o.CurrencyCode),
                o.Probability, o.ExpectedCloseDateUtc, o.Priority, o.OwnerId,
                account.Owner?.DisplayName ?? "—", o.NextAction, o.NextActionDateUtc, o.CreatedAtUtc))
            .ToList();

        var names = await UserNamesAsync(ct);

        return new AccountDto(account.Id, account.Name, account.Type, account.Status, account.Industry,
            account.Website, account.Phone, account.Email, account.City, account.Address, account.NationalId,
            account.EmployeeRange, account.TaxId, account.LeadSourceId, account.LeadSource?.Name, account.OwnerId,
            names.GetValueOrDefault(account.OwnerId, "—"), account.Notes, account.CustomerSinceUtc,
            account.ConvertedFromLeadId, s?.LifetimeRevenue ?? 0m, s?.OpenPipeline ?? 0m, s?.ClosedWon ?? 0,
            account.Opportunities.Count(o => o.Status == OpportunityStatus.Open), s?.LastInteraction, people, deals,
            account.CreatedAtUtc, account.UpdatedAtUtc);
    }

    public async Task<AccountDto> CreateAsync(CreateAccountRequest request, CancellationToken ct = default)
    {
        Require(Permissions.AccountsCreate);
        var owner = await ResolveOwnerAsync(request.OwnerId, ct);
        var name = request.Name.Trim();

        var duplicate = await Db.Accounts.AnyAsync(a => a.Name == name && a.Type == request.Type, ct);
        if (duplicate)
            throw new DomainRuleException($"مشتری با نام «{name}» از قبل وجود دارد؛ به‌جای ساخت رکورد تکراری، همان را پیوند بزنید.");

        var account = new Account
        {
            Name = name,
            Type = request.Type,
            Status = request.Status,
            Industry = Clean(request.Industry),
            Website = Clean(request.Website),
            Phone = Clean(request.Phone),
            Email = Lower(request.Email),
            City = Clean(request.City),
            Address = Clean(request.Address),
            NationalId = Clean(request.NationalId),
            EmployeeRange = Clean(request.EmployeeRange),
            TaxId = Clean(request.TaxId),
            LeadSourceId = request.LeadSourceId,
            OwnerId = owner,
            Notes = Clean(request.Notes),
            CustomerSinceUtc = request.Status == AccountStatus.Active ? DateTime.UtcNow : null
        };

        Db.Accounts.Add(account);
        Db.Activities.Add(Activity.Create(ActivityType.Created, $"مشتری «{account.Name}» ایجاد شد",
            DateTime.UtcNow, ActorId, accountId: account.Id));
        await Db.SaveChangesAsync(ct);

        return await GetAsync(account.Id, ct);
    }

    public async Task<AccountDto> UpdateAsync(Guid id, UpdateAccountRequest request, CancellationToken ct = default)
    {
        Require(Permissions.AccountsEdit);
        var account = await Db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct)
                      ?? throw new NotFoundException(nameof(Account), id);
        RequireVisible(account.OwnerId, nameof(Account), id);

        var owner = await ResolveOwnerAsync(request.OwnerId, ct);
        var previousStatus = account.Status;

        account.Name = request.Name.Trim();
        account.Type = request.Type;
        account.Status = request.Status;
        account.Industry = Clean(request.Industry);
        account.Website = Clean(request.Website);
        account.Phone = Clean(request.Phone);
        account.Email = Lower(request.Email);
        account.City = Clean(request.City);
        account.Address = Clean(request.Address);
        account.NationalId = Clean(request.NationalId);
        account.EmployeeRange = Clean(request.EmployeeRange);
        account.TaxId = Clean(request.TaxId);
        account.LeadSourceId = request.LeadSourceId;
        account.OwnerId = owner;
        account.Notes = Clean(request.Notes);
        if (request.Status == AccountStatus.Active && account.CustomerSinceUtc is null)
            account.CustomerSinceUtc = DateTime.UtcNow;

        if (previousStatus != request.Status)
        {
            Db.Activities.Add(Activity.Create(ActivityType.StatusChange,
                $"وضعیت مشتری: {StatusLabel(previousStatus)} → {StatusLabel(request.Status)}", DateTime.UtcNow, ActorId,
                accountId: account.Id,
                metadata: new { from = previousStatus.ToString(), to = request.Status.ToString() }));
        }

        await Db.SaveChangesAsync(ct);
        return await GetAsync(account.Id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.AccountsDelete);
        var account = await Db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct)
                      ?? throw new NotFoundException(nameof(Account), id);
        RequireVisible(account.OwnerId, nameof(Account), id);

        var openDeals = await Db.Opportunities.CountAsync(o => o.AccountId == id && o.Status == OpportunityStatus.Open, ct);
        if (openDeals > 0)
            throw new DomainRuleException($"این مشتری هنوز {openDeals} فرصت باز دارد؛ ابتدا آن‌ها را ببندید.");

        Db.Accounts.Remove(account);
        await Db.SaveChangesAsync(ct);
    }

    public async Task<AccountDto> AssignAsync(Guid id, Guid ownerId, CancellationToken ct = default)
    {
        Require(Permissions.AccountsEdit);
        var account = await Db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct)
                      ?? throw new NotFoundException(nameof(Account), id);
        RequireVisible(account.OwnerId, nameof(Account), id);
        await EnsureUserAsync(ownerId, ct);

        var from = account.OwnerId;
        account.OwnerId = ownerId;

        // Ownership moves with the people and the deals, otherwise the new owner
        // would see a customer they cannot act on.
        await Db.Relationships.Where(r => r.AccountId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.UpdatedAtUtc, DateTime.UtcNow), ct);
        await Db.Opportunities.Where(o => o.AccountId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.OwnerId, ownerId), ct);
        await Db.Calls.Where(c => c.AccountId == id && c.OpportunityId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.OwnerId, ownerId), ct);

        Db.Activities.Add(Activity.Create(ActivityType.StatusChange, "مشتری به مسئول دیگری منتقل شد", DateTime.UtcNow, ActorId,
            accountId: account.Id, metadata: new { from, to = ownerId }));
        await Db.SaveChangesAsync(ct);

        return await GetAsync(account.Id, ct);
    }

    public async Task<IReadOnlyList<AccountListItemDto>> FindSimilarAsync(string? name, string? email,
        string? nationalId, CancellationToken ct = default)
    {
        Require(Permissions.AccountsView);
        var query = Scoped(Db.Accounts);

        if (!string.IsNullOrWhiteSpace(name))
        {
            var needle = name.Trim();
            query = query.Where(a => a.Name.Contains(needle) || (a.NationalId != null && a.NationalId == needle));
        }
        else if (!string.IsNullOrWhiteSpace(email))
        {
            var domain = email.Trim().Split('@').LastOrDefault();
            query = query.Where(a => a.Email == email || (a.Website != null && domain != null && a.Website.Contains(domain)));
        }
        else if (!string.IsNullOrWhiteSpace(nationalId))
        {
            var nid = nationalId.Trim();
            query = query.Where(a => a.NationalId == nid);
        }
        else
        {
            return [];
        }

        var found = await query.AsNoTracking().OrderBy(a => a.Name).Take(10).ToListAsync(ct);
        var stats = await StatsAsync(found.Select(a => a.Id).ToArray(), ct);
        var names = await UserNamesAsync(ct);

        return found.Select(a =>
        {
            stats.TryGetValue(a.Id, out var s);
            s ??= new AccountStats(0, 0m, 0m, 0m, null);
            return new AccountListItemDto(a.Id, a.Name, a.Type, a.Status, a.Website, a.Email, a.Phone, a.Industry,
                a.OwnerId, names.GetValueOrDefault(a.OwnerId, "—"), s.People, s.LifetimeRevenue, s.OpenPipeline,
                s.LastInteraction, a.CreatedAtUtc);
        }).ToList();
    }

    internal static RelationshipDto MapRelationship(AccountContactRelationship r)
        => new(r.Id, r.AccountId, r.Account?.Name ?? string.Empty, r.Account?.Type ?? AccountType.Corporate,
            r.ContactId, r.Contact?.FullName ?? string.Empty, r.JobTitle, r.RelationshipType, r.Status,
            r.IsPrimaryContact, r.CanApproveBudget, r.Notes, r.StartDateUtc, r.EndDateUtc, r.Contact?.Email,
            r.Contact?.Phone ?? r.Contact?.Mobile);

    private async Task<Guid> ResolveOwnerAsync(Guid? requested, CancellationToken ct)
    {
        if (requested is null || requested == ActorId) return ActorId;
        Require(Permissions.AccountsEdit);
        await EnsureUserAsync(requested.Value, ct);
        return requested.Value;
    }

    private async Task EnsureUserAsync(Guid userId, CancellationToken ct)
    {
        if (!await ActiveUsers().AnyAsync(u => u.Id == userId, ct))
            throw new DomainRuleException("عضو تیم انتخاب شده وجود ندارد یا غیرفعال است.");
    }

    /// <summary>Persian display text for a status, so timeline titles read naturally in the UI.</summary>
    private static string StatusLabel(AccountStatus status) => status switch
    {
        AccountStatus.Prospect => "بالقوه",
        AccountStatus.Active => "فعال",
        AccountStatus.Inactive => "غیرفعال",
        AccountStatus.Churned => "از دست رفته",
        _ => status.ToString()
    };

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Lower(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
}
