using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using static Orbit.Infrastructure.Services.ConversionText;

namespace Orbit.Infrastructure.Services;

public class OpportunityService(OrbitDbContext db, ICurrentUser currentUser, IMoneyConverter money)
    : ServiceBase(db, currentUser), IOpportunityService
{
    private static readonly Dictionary<string, LambdaExpression> SortMap = new()
    {
        ["title"] = Key<Opportunity, string>(e => e.Title),
        ["amount"] = Key<Opportunity, decimal>(e => e.Amount),
        ["close"] = Key<Opportunity, DateTime?>(e => e.ExpectedCloseDateUtc),
        ["probability"] = Key<Opportunity, int>(e => e.Probability),
        ["created"] = Key<Opportunity, DateTime>(e => e.CreatedAtUtc),
        ["priority"] = Key<Opportunity, Priority>(e => e.Priority)
    };

    public async Task<PagedResult<OpportunityListItemDto>> ListAsync(OpportunityFilters filters,
        CancellationToken ct = default)
    {
        Require(Permissions.DealsView);
        var ordered = Sort(Filtered(filters), filters.Sort, filters.Dir, SortMap,
            Key<Opportunity, DateTime>(e => e.CreatedAtUtc));

        var page = await ToPagedAsync(ordered, filters, ct);
        var names = await UserNamesAsync(ct);
        var items = page.Items.Select(o => MapItem(o, names)).ToList();
        return new PagedResult<OpportunityListItemDto>(items, page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<OpportunityTabCounts> CountsAsync(OpportunityFilters filters, CancellationToken ct = default)
    {
        Require(Permissions.DealsView);
        var rows = await Filtered(filters).AsNoTracking()
            .Select(o => new { o.Status, o.Amount, o.Probability, o.CurrencyCode, o.ExpectedCloseDateUtc })
            .ToListAsync(ct);

        var monthEnd = DayStartUtc(DateTime.UtcNow).AddMonths(1);
        var open = rows.Where(r => r.Status == OpportunityStatus.Open).ToList();

        return new OpportunityTabCounts(
            rows.Count,
            open.Count,
            rows.Count(r => r.Status == OpportunityStatus.Won),
            rows.Count(r => r.Status == OpportunityStatus.Lost),
            Math.Round(open.Sum(r => money.ToDefault(r.Amount, r.CurrencyCode)), 2, MidpointRounding.AwayFromZero),
            Math.Round(open.Sum(r => money.ToDefaultWeighted(r.Amount, r.Probability, r.CurrencyCode)), 2,
                MidpointRounding.AwayFromZero),
            open.Count(r => r.ExpectedCloseDateUtc is not null && r.ExpectedCloseDateUtc < monthEnd));
    }

    public async Task<OpportunityDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.DealsView);
        var deal = await Scoped(Db.Opportunities).AsNoTracking()
            .Include(o => o.Stage)
            .Include(o => o.Account)
            .Include(o => o.Lead)
            .Include(o => o.LeadSource)
            .Include(o => o.Contacts).ThenInclude(oc => oc.Contact)
            .Include(o => o.Contacts).ThenInclude(oc => oc.Relationship)
            .FirstOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException(nameof(Opportunity), id);

        var names = await UserNamesAsync(ct);
        var committee = deal.Contacts.Select(oc => new CommitteeMemberDto(oc.Id, oc.ContactId,
            oc.Contact?.FullName ?? "—", oc.Contact?.Email, oc.Contact?.Phone ?? oc.Contact?.Mobile,
            oc.RelationshipId, oc.Relationship?.JobTitle, oc.DealRole, oc.Relationship?.RelationshipType,
            oc.IsDecisionMaker, oc.IsBlocker)).ToList();

        var createdByName = deal.CreatedById is { } author
            ? await Db.Users.Where(u => u.Id == author).Select(u => u.DisplayName).FirstOrDefaultAsync(ct)
            : null;

        return new OpportunityDto(deal.Id, deal.Title, deal.AccountId, deal.Account?.Name, deal.Account?.Type,
            deal.LeadId, deal.Lead?.FullName, deal.LeadSourceId, deal.LeadSource?.Name, deal.StageId,
            deal.Stage?.Name ?? "—", deal.Stage?.Color, deal.Status, deal.Amount, deal.CurrencyCode,
            money.Find(deal.CurrencyCode)?.Symbol, money.ToDefault(deal.Amount, deal.CurrencyCode),
            deal.WeightedAmount, money.ToDefaultWeighted(deal.Amount, deal.Probability, deal.CurrencyCode),
            deal.Probability, deal.ExpectedCloseDateUtc, deal.Priority, deal.OwnerId,
            names.GetValueOrDefault(deal.OwnerId, "—"), deal.Description, deal.NextAction, deal.NextActionDateUtc,
            deal.Competitors, deal.LostReason, deal.ClosedAtUtc, committee,
            committee.Select(c => c.ContactName).Distinct().ToList(), deal.CreatedAtUtc, deal.UpdatedAtUtc,
            createdByName);
    }

    public async Task<OpportunityDto> CreateAsync(CreateOpportunityRequest request, CancellationToken ct = default)
    {
        Require(Permissions.DealsCreate);
        var stage = await StageAsync(request.StageId, ct);
        var owner = await ResolveOwnerAsync(request.OwnerId, ct);
        await ValidateAsync(request.AccountId, request.LeadId, request.CurrencyCode, ct);

        var deal = new Opportunity
        {
            Title = RequireText(request.Title, "عنوان فرصت"),
            AccountId = request.AccountId,
            LeadId = request.LeadId,
            StageId = stage.Id,
            OwnerId = owner,
            LeadSourceId = request.LeadSourceId,
            Amount = Math.Max(0m, request.Amount),
            CurrencyCode = request.CurrencyCode.Trim().ToUpperInvariant(),
            Probability = request.Probability ?? stage.Probability,
            ExpectedCloseDateUtc = request.ExpectedCloseDateUtc,
            Priority = request.Priority,
            Status = stage.IsWon ? OpportunityStatus.Won : stage.IsLost ? OpportunityStatus.Lost : OpportunityStatus.Open,
            Description = Clean(request.Description),
            NextAction = Clean(request.NextAction),
            NextActionDateUtc = request.NextActionDateUtc,
            Competitors = Clean(request.Competitors)
        };

        Db.Opportunities.Add(deal);
        await Db.SaveChangesAsync(ct);

        await ReplaceCommitteeAsync(deal, ToMembers(request.ContactIds, request.ContactRoles), ct);

        Db.Activities.Add(Activity.Create(ActivityType.Created, "فرصت فروش جدید ایجاد شد", DateTime.UtcNow, ActorId,
            deal.Title, leadId: deal.LeadId, accountId: deal.AccountId, opportunityId: deal.Id,
            metadata: new { deal.Amount, deal.CurrencyCode, stage = stage.Name }));

        await Db.SaveChangesAsync(ct);
        return await GetAsync(deal.Id, ct);
    }

    public async Task<OpportunityDto> UpdateAsync(Guid id, UpdateOpportunityRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.DealsEdit);
        var deal = await Scoped(Db.Opportunities).FirstOrDefaultAsync(o => o.Id == id, ct)
            ?? throw new NotFoundException(nameof(Opportunity), id);

        var stage = await StageAsync(request.StageId, ct);
        var owner = await ResolveOwnerAsync(request.OwnerId, ct);
        await ValidateAsync(request.AccountId, request.LeadId, request.CurrencyCode, ct);

        var fromStage = deal.StageId;
        deal.Title = RequireText(request.Title, "عنوان فرصت");
        deal.AccountId = request.AccountId;
        deal.LeadId = request.LeadId;
        deal.LeadSourceId = request.LeadSourceId;
        deal.Amount = Math.Max(0m, request.Amount);
        deal.CurrencyCode = request.CurrencyCode.Trim().ToUpperInvariant();
        deal.ExpectedCloseDateUtc = request.ExpectedCloseDateUtc;
        deal.Priority = request.Priority;
        deal.Description = Clean(request.Description);
        deal.NextAction = Clean(request.NextAction);
        deal.NextActionDateUtc = request.NextActionDateUtc;
        deal.Competitors = Clean(request.Competitors);
        deal.OwnerId = owner;

        if (fromStage != stage.Id)
        {
            deal.MoveToStage(stage, DateTime.UtcNow, applyStageProbability: request.Probability is null);
            if (request.Probability is { } p) deal.SetProbability(p);
        }
        else if (request.Probability is { } prob)
        {
            deal.SetProbability(prob);
        }

        await ReplaceCommitteeAsync(deal, ToMembers(request.ContactIds, request.ContactRoles), ct);
        Db.Activities.Add(Activity.Create(ActivityType.DealUpdate, "فرصت به‌روزرسانی شد", DateTime.UtcNow, ActorId,
            deal.Title, leadId: deal.LeadId, accountId: deal.AccountId, opportunityId: deal.Id));

        await Db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.DealsDelete);
        var deal = await Scoped(Db.Opportunities).FirstOrDefaultAsync(o => o.Id == id, ct)
            ?? throw new NotFoundException(nameof(Opportunity), id);

        var now = DateTime.UtcNow;
        deal.IsDeleted = true;
        deal.DeletedAtUtc = now;
        deal.DeletedById = ActorId;

        Db.Activities.Add(Activity.Create(ActivityType.DealUpdate, "فرصت حذف شد", now, ActorId, deal.Title,
            leadId: deal.LeadId, accountId: deal.AccountId));
        await Db.SaveChangesAsync(ct);
    }

    public async Task<OpportunityDto> MoveStageAsync(Guid id, MoveStageRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.DealsEdit);
        var deal = await Scoped(Db.Opportunities).FirstOrDefaultAsync(o => o.Id == id, ct)
            ?? throw new NotFoundException(nameof(Opportunity), id);
        var stage = await StageAsync(request.StageId, ct);

        if (stage.IsLost && string.IsNullOrWhiteSpace(request.LostReason))
            throw new DomainRuleException("برای بستن فرصت به عنوان «باخته» دلیل آن الزامی است.");

        var from = deal.Stage?.Name ?? (await Db.PipelineStages.Where(s => s.Id == deal.StageId)
            .Select(s => s.Name).FirstOrDefaultAsync(ct)) ?? "—";

        if (stage.IsWon) Require(Permissions.DealsClose);

        var closedAt = request.ClosedAtUtc ?? DateTime.UtcNow;
        if (stage.IsLost) deal.MarkLost(RequireText(request.LostReason, "دلیل باخت"), closedAt, stage);
        else deal.MoveToStage(stage, closedAt, !request.KeepProbability);

        Db.Activities.Add(Activity.Create(ActivityType.DealUpdate,
            stage.IsWon ? "فرصت برنده شد" : stage.IsLost ? "فرصت باخته شد" : $"فرصت به مرحله «{stage.Name}» منتقل شد",
            DateTime.UtcNow, ActorId, $"{from} → {stage.Name}", leadId: deal.LeadId, accountId: deal.AccountId,
            opportunityId: deal.Id,
            metadata: new { from, to = stage.Name, deal.Probability, deal.Amount, deal.CurrencyCode,
                deal.LostReason }));

        await Db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<OpportunityDto> UpdateNextStepAsync(Guid id, UpdateNextStepRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.DealsEdit);
        var deal = await Scoped(Db.Opportunities).FirstOrDefaultAsync(o => o.Id == id, ct)
            ?? throw new NotFoundException(nameof(Opportunity), id);

        if (!deal.IsOpen) throw new DomainRuleException("فرصت بسته شده است؛ قدم بعدی قابل ثبت نیست.");

        deal.NextAction = RequireText(request.NextAction, "قدم بعدی");
        deal.NextActionDateUtc = request.NextActionDateUtc;

        Db.Activities.Add(Activity.Create(ActivityType.FollowUp, "قدم بعدی فرصت ثبت شد", DateTime.UtcNow, ActorId,
            deal.NextAction, leadId: deal.LeadId, accountId: deal.AccountId, opportunityId: deal.Id,
            metadata: new { due = request.NextActionDateUtc }));

        await Db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<OpportunityDto> SetCommitteeAsync(Guid id, UpdateCommitteeRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.DealsEdit);
        var deal = await Scoped(Db.Opportunities).FirstOrDefaultAsync(o => o.Id == id, ct)
            ?? throw new NotFoundException(nameof(Opportunity), id);

        var rows = await ReplaceCommitteeAsync(deal, request.Members, ct);

        Db.Activities.Add(Activity.Create(ActivityType.DealUpdate, "کمیته خرید فرصت به‌روزرسانی شد", DateTime.UtcNow,
            ActorId, $"{rows.Count} نفر", accountId: deal.AccountId, opportunityId: deal.Id));

        await Db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>
    /// Gives a deal its customer. The account is created from the deal's lead — or linked when one is
    /// named — the people already on the deal are attached to it, and the deal's history follows. It all
    /// happens in one transaction, so a half-converted deal can never be left behind.
    /// </summary>
    public async Task<ConvertOpportunityResult> ConvertToCustomerAsync(Guid id, ConvertOpportunityRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.DealsEdit);

        // The whole unit is handed to the retry strategy, read included: an attempt after a dropped connection
        // starts from an empty change tracker and has to find the deal again rather than edit an untracked one.
        return await InTransactionAsync(async token =>
        {
            var deal = await Scoped(Db.Opportunities)
                .Include(o => o.Lead)
                .Include(o => o.Contacts).ThenInclude(oc => oc.Contact)
                .FirstOrDefaultAsync(o => o.Id == id, token)
                ?? throw new NotFoundException(nameof(Opportunity), id);

            if (deal.AccountId is { } linkedAccountId && request.AccountId is null)
            {
                var linkedName = await Db.Accounts.AsNoTracking().Where(a => a.Id == linkedAccountId)
                                     .Select(a => a.Name).FirstOrDefaultAsync(token) ?? "—";
                throw new DomainRuleException(
                    $"این فرصت از قبل به مشتری «{linkedName}» وصل است؛ برای تغییر، مشتری دیگری را انتخاب کنید.");
            }

            return await ConvertIntoAsync(deal, request, token);
        }, ct);
    }

    /// <summary>
    /// The transactional half of giving a deal its customer. Everything follows from the tracked deal, so a
    /// retry rebuilds what the rolled-back attempt had started instead of adding a second copy of it.
    /// </summary>
    private async Task<ConvertOpportunityResult> ConvertIntoAsync(Opportunity deal,
        ConvertOpportunityRequest request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        // 1. Customer: the one asked for, else the one the lead already points at, else a new one.
        var lead = deal.Lead;
        Account account;
        var accountCreated = false;

        if ((request.AccountId ?? lead?.AccountId) is { } accountId)
        {
            account = await Scoped(Db.Accounts).FirstOrDefaultAsync(a => a.Id == accountId, ct)
                      ?? throw new NotFoundException(nameof(Account), accountId);
        }
        else
        {
            Require(Permissions.AccountsCreate);
            var companyName = Clean(lead?.CompanyName);
            account = new Account
            {
                Name = RequireText(Clean(request.AccountName) ?? companyName ?? lead?.FullName ?? deal.Title,
                    "نام مشتری"),
                Type = request.Type ?? (companyName is not null || lead?.Type == AccountType.Corporate
                    ? AccountType.Corporate
                    : AccountType.Individual),
                Status = AccountStatus.Active,
                Email = Lower(request.Email) ?? Lower(lead?.Email),
                Phone = Clean(request.Phone) ?? Clean(lead?.Phone),
                City = Clean(request.City) ?? Clean(lead?.City),
                LeadSourceId = deal.LeadSourceId ?? lead?.LeadSourceId,
                OwnerId = deal.OwnerId,
                Notes = Clean(request.Notes) ?? Clean(lead?.Notes) ?? Clean(deal.Description),
                CustomerSinceUtc = now,
                ConvertedFromLeadId = lead?.Id
            };
            Db.Accounts.Add(account);
            accountCreated = true;
        }

        // 2. The person: the one asked for, else the lead's, else a new one from the lead, else the committee.
        Contact? primary = null;
        var contactCreated = false;

        if (request.ContactId is { } requestedContactId)
        {
            primary = await Scoped(Db.Contacts).FirstOrDefaultAsync(c => c.Id == requestedContactId, ct)
                      ?? throw new NotFoundException(nameof(Contact), requestedContactId);
        }
        else if (lead is { } sourceLead)
        {
            if (sourceLead.ContactId is { } leadContactId)
                primary = await Db.Contacts.FirstOrDefaultAsync(c => c.Id == leadContactId, ct);

            primary ??= await FindContactAsync(sourceLead.FullName, sourceLead.Email, ct);

            if (primary is null)
            {
                Require(Permissions.ContactsCreate);
                var (first, last) = SplitName(sourceLead.FullName);
                primary = new Contact
                {
                    FirstName = first,
                    LastName = last,
                    Email = sourceLead.Email,
                    Phone = sourceLead.Phone,
                    Mobile = sourceLead.Phone,
                    City = sourceLead.City,
                    OwnerId = deal.OwnerId,
                    LeadSourceId = sourceLead.LeadSourceId,
                    ConvertedFromLeadId = sourceLead.Id
                };
                Db.Contacts.Add(primary);
                contactCreated = true;
            }
        }
        else
        {
            primary = deal.Contacts.Where(oc => oc.Contact is not null)
                .OrderByDescending(oc => oc.IsDecisionMaker)
                .Select(oc => oc.Contact)
                .FirstOrDefault();
        }

        await Db.SaveChangesAsync(ct);

        // 3. Attach the people to the customer and remember which link each committee seat came from.
        var linked = new HashSet<Guid>();
        AccountContactRelationship? primaryLink = null;
        if (primary is { } person)
        {
            primaryLink = await EnsureLinkAsync(account, person, request.RelationshipType,
                request.JobTitle ?? lead?.JobTitle, now, ct);
            linked.Add(person.Id);
            if (primaryLink.IsPrimaryContact) await DemoteOtherPrimariesAsync(account.Id, primaryLink.Id, ct);
        }

        foreach (var seat in deal.Contacts)
        {
            if (seat.Contact is not { } seatPerson) continue;

            var link = seat.ContactId == primary?.Id && primaryLink is not null
                ? primaryLink
                : await EnsureLinkAsync(account, seatPerson,
                    seat.IsDecisionMaker ? RelationshipType.DecisionMaker : RelationshipType.Influencer,
                    seat.DealRole, now, ct);

            seat.RelationshipId = link.Id;
            linked.Add(seatPerson.Id);
        }

        if (primary is { } main && deal.Contacts.All(oc => oc.ContactId != main.Id))
        {
            Db.OpportunityContacts.Add(new OpportunityContact
            {
                OpportunityId = deal.Id,
                ContactId = main.Id,
                RelationshipId = primaryLink?.Id,
                DealRole = primaryLink?.JobTitle,
                IsDecisionMaker = primaryLink?.RelationshipType == RelationshipType.DecisionMaker
            });
        }

        // 4. The deal and everything recorded on it now belong to the customer.
        deal.AccountId = account.Id;

        var movedNotes = await Db.Notes.Where(n => n.OpportunityId == deal.Id && n.AccountId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.AccountId, account.Id), ct);
        var movedCalls = await Db.Calls.Where(c => c.OpportunityId == deal.Id && c.AccountId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.AccountId, account.Id), ct);
        var movedTasks = await Db.Tasks.Where(t => t.OpportunityId == deal.Id && t.AccountId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.AccountId, account.Id), ct);
        var movedActivities = await Db.Activities.Where(a => a.OpportunityId == deal.Id && a.AccountId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.AccountId, account.Id), ct);

        // 5. A lead that became a deal only finally gets its customer, history included.
        if (lead is { } convertedLead && convertedLead.AccountId is null)
        {
            convertedLead.AccountId = account.Id;
            convertedLead.ConvertedAccountId ??= account.Id;
            if (primary is { } leadPerson && convertedLead.ContactId is null)
            {
                convertedLead.ContactId = leadPerson.Id;
                convertedLead.ConvertedContactId ??= leadPerson.Id;
            }

            movedNotes += await Db.Notes.Where(n => n.LeadId == convertedLead.Id && n.AccountId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.AccountId, account.Id), ct);
            movedCalls += await Db.Calls.Where(c => c.LeadId == convertedLead.Id && c.AccountId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.AccountId, account.Id), ct);
            movedTasks += await Db.Tasks.Where(t => t.LeadId == convertedLead.Id && t.AccountId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.AccountId, account.Id), ct);
            movedActivities += await Db.Activities.Where(a => a.LeadId == convertedLead.Id && a.AccountId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.AccountId, account.Id), ct);
        }

        var body = accountCreated
            ? $"مشتری «{account.Name}» ساخته شد و فرصت «{deal.Title}» به آن وصل شد"
            : $"فرصت «{deal.Title}» به مشتری موجود «{account.Name}» وصل شد";

        Db.Activities.Add(Activity.Create(ActivityType.Conversion, $"فرصت به مشتری تبدیل شد: {deal.Title}", now,
            ActorId, body + (primary is not null ? $" با مخاطب «{primary.FullName}»" : string.Empty) + ".",
            leadId: deal.LeadId, accountId: account.Id, contactId: primary?.Id, opportunityId: deal.Id,
            metadata: new { accountCreated, contactCreated, relationshipsLinked = linked.Count }));

        if (accountCreated)
        {
            Db.Activities.Add(Activity.Create(ActivityType.Created, $"مشتری «{account.Name}» ایجاد شد", now, ActorId,
                accountId: account.Id, contactId: primary?.Id, opportunityId: deal.Id));
        }

        await Db.SaveChangesAsync(ct);

        return new ConvertOpportunityResult(deal.Id, account.Id, account.Name, accountCreated, primary?.Id,
            primary?.FullName, linked.Count, movedNotes, movedCalls, movedTasks, movedActivities);
    }

    public async Task<PipelineBoardDto> BoardAsync(OpportunityFilters filters, CancellationToken ct = default)
    {
        Require(Permissions.DealsView);
        var stages = await Db.PipelineStages.AsNoTracking().Where(s => s.IsActive)
            .OrderBy(s => s.SortOrder).ToListAsync(ct);

        var query = Scoped(Db.Opportunities).AsNoTracking()
            .Where(o => o.Status == OpportunityStatus.Open);
        if (filters.AccountId is { } accountId) query = query.Where(o => o.AccountId == accountId);
        if (filters.Priority is { } priority) query = query.Where(o => o.Priority == priority);
        if (filters.OwnerId is { } ownerId) query = query.Where(o => o.OwnerId == ownerId);
        if (filters.OnlyMine) query = query.Where(o => o.OwnerId == ActorId);
        if (filters.CloseFromUtc is { } from) query = query.Where(o => o.ExpectedCloseDateUtc >= from);
        if (filters.CloseToUtc is { } to) query = query.Where(o => o.ExpectedCloseDateUtc <= to);
        if (!string.IsNullOrWhiteSpace(filters.Q))
            query = Search(query, filters.Q, o => o.Title, o => o.Account!.Name, o => o.NextAction);

        var deals = await query.Include(o => o.Account).Include(o => o.Lead).ToListAsync(ct);
        var names = await UserNamesAsync(ct);
        var byStage = deals.GroupBy(o => o.StageId).ToDictionary(g => g.Key, g => g.ToList());

        var columns = stages.Select(stage =>
        {
            var inStage = byStage.TryGetValue(stage.Id, out var list) ? list : [];
            var value = inStage.Sum(o => money.ToDefault(o.Amount, o.CurrencyCode));
            var weighted = inStage.Sum(o => money.ToDefaultWeighted(o.Amount, o.Probability, o.CurrencyCode));
            var summary = new StageSummaryDto(stage.Id, stage.Name, stage.Color, inStage.Count,
                Math.Round(inStage.Sum(o => o.Amount), 2), Math.Round(value, 2, MidpointRounding.AwayFromZero),
                Math.Round(weighted, 2, MidpointRounding.AwayFromZero), stage.Probability, stage.IsOpen, stage.IsWon,
                stage.IsLost, stage.SortOrder);
            return new PipelineColumnDto(summary, inStage
                .OrderByDescending(o => o.Amount).Select(o => MapItem(o, names)).ToList());
        }).ToList();

        var openDeals = columns.Where(c => c.Stage.IsOpen).ToList();
        return new PipelineBoardDto(columns, openDeals.Sum(c => c.Stage.Count),
            Math.Round(openDeals.Sum(c => c.Stage.ValueInDefault), 2),
            Math.Round(openDeals.Sum(c => c.Stage.WeightedInDefault), 2), money.DefaultCurrencyCode);
    }

    private IQueryable<Opportunity> Filtered(OpportunityFilters filters)
    {
        IQueryable<Opportunity> query = Scoped(Db.Opportunities).Include(o => o.Stage).Include(o => o.Account)
            .Include(o => o.Lead);
        if (filters.StageId is { } stageId) query = query.Where(o => o.StageId == stageId);
        if (filters.Status is { } status) query = query.Where(o => o.Status == status);
        if (filters.Priority is { } priority) query = query.Where(o => o.Priority == priority);
        if (filters.AccountId is { } accountId) query = query.Where(o => o.AccountId == accountId);
        if (filters.LeadSourceId is { } sourceId) query = query.Where(o => o.LeadSourceId == sourceId);
        if (filters.CloseFromUtc is { } from) query = query.Where(o => o.ExpectedCloseDateUtc >= from);
        if (filters.CloseToUtc is { } to) query = query.Where(o => o.ExpectedCloseDateUtc <= to);
        if (filters.OwnerId is { } ownerId) query = query.Where(o => o.OwnerId == ownerId);
        if (filters.OnlyMine) query = query.Where(o => o.OwnerId == ActorId);
        return Search(query, filters.Q, o => o.Title, o => o.Account!.Name, o => o.NextAction, o => o.Description);
    }

    private OpportunityListItemDto MapItem(Opportunity o, Dictionary<Guid, string> names)
        => new(o.Id, o.Title, o.AccountId, o.Account?.Name, o.LeadId, o.Lead?.FullName, o.StageId,
            o.Stage?.Name ?? "—", o.Stage?.Color, o.Status, o.Amount, o.CurrencyCode,
            money.ToDefault(o.Amount, o.CurrencyCode),
            money.ToDefaultWeighted(o.Amount, o.Probability, o.CurrencyCode), o.Probability,
            o.ExpectedCloseDateUtc, o.Priority, o.OwnerId, names.GetValueOrDefault(o.OwnerId, "—"), o.NextAction,
            o.NextActionDateUtc, o.CreatedAtUtc);

    /// <summary>
    /// Syncs the buying committee. Rows are tracked in memory so role flags apply before the save.
    /// </summary>
    private async Task<List<OpportunityContact>> ReplaceCommitteeAsync(Opportunity deal,
        IReadOnlyList<CommitteeMemberInput> members, CancellationToken ct)
    {
        var wanted = members.Select(m => m.ContactId).Distinct().ToArray();
        var existing = await Db.OpportunityContacts.Where(oc => oc.OpportunityId == deal.Id).ToListAsync(ct);

        foreach (var row in existing.Where(row => !wanted.Contains(row.ContactId)))
            Db.OpportunityContacts.Remove(row);

        if (wanted.Length == 0) return existing;

        var known = await Db.Contacts.AsNoTracking().Where(c => wanted.Contains(c.Id)).Select(c => c.Id)
            .ToListAsync(ct);
        var missing = wanted.Except(known).ToArray();
        if (missing.Length > 0) throw new NotFoundException("مخاطب", missing[0]);

        var relationships = deal.AccountId is { } accountId
            ? await Db.Relationships.AsNoTracking()
                .Where(r => r.AccountId == accountId && wanted.Contains(r.ContactId)).ToListAsync(ct)
            : [];

        var rows = new List<OpportunityContact>();
        foreach (var member in members)
        {
            var row = existing.FirstOrDefault(r => r.ContactId == member.ContactId);
            if (row is null)
            {
                row = new OpportunityContact { OpportunityId = deal.Id, ContactId = member.ContactId };
                Db.OpportunityContacts.Add(row);
            }

            var relationship = relationships.FirstOrDefault(r => r.ContactId == member.ContactId);
            row.RelationshipId = member.RelationshipId ?? relationship?.Id;
            row.DealRole = Clean(member.DealRole);
            row.IsDecisionMaker = member.IsDecisionMaker ||
                                  relationship?.RelationshipType == RelationshipType.DecisionMaker;
            row.IsBlocker = member.IsBlocker;
            rows.Add(row);
        }

        return rows;
    }

    private static IReadOnlyList<CommitteeMemberInput> ToMembers(IReadOnlyList<Guid> contactIds,
        IReadOnlyDictionary<Guid, string>? roles)
        => contactIds.Distinct()
            .Select(id => new CommitteeMemberInput
            {
                ContactId = id,
                DealRole = roles is not null && roles.TryGetValue(id, out var role) ? role : null
            })
            .ToList();

    private async Task<PipelineStage> StageAsync(Guid stageId, CancellationToken ct)
        => await Db.PipelineStages.AsNoTracking().FirstOrDefaultAsync(s => s.Id == stageId && s.IsActive, ct)
           ?? throw new NotFoundException("مرحله خطوط فروش", stageId);

    private async Task ValidateAsync(Guid? accountId, Guid? leadId, string currencyCode, CancellationToken ct)
    {
        if (accountId is { } id && !await Scoped(Db.Accounts).AnyAsync(a => a.Id == id, ct))
            throw new NotFoundException(nameof(Account), id);
        if (leadId is { } lead && !await Scoped(Db.Leads).AnyAsync(l => l.Id == lead, ct))
            throw new NotFoundException(nameof(Lead), lead);

        var code = currencyCode.Trim().ToUpperInvariant();
        if (money.Find(code) is null) throw new DomainRuleException($"واحد پول «{code}» در تنظیمات تعریف نشده است.");
    }

    private async Task<Guid> ResolveOwnerAsync(Guid? requested, CancellationToken ct)
    {
        if (requested is null || requested == ActorId) return ActorId;
        Require(Permissions.DealsEdit);
        if (!await ActiveUsers().AnyAsync(u => u.Id == requested.Value, ct))
            throw new DomainRuleException("عضو تیم انتخاب شده وجود ندارد یا غیرفعال است.");
        return requested.Value;
    }

    /// <summary>Links a person to the customer, reusing the link of the same role when one already exists.</summary>
    private async Task<AccountContactRelationship> EnsureLinkAsync(Account account, Contact contact,
        RelationshipType type, string? jobTitle, DateTime now, CancellationToken ct)
    {
        var relationship = await Db.Relationships.FirstOrDefaultAsync(
            r => r.AccountId == account.Id && r.ContactId == contact.Id && r.RelationshipType == type, ct);

        if (relationship is null)
        {
            relationship = new AccountContactRelationship
            {
                AccountId = account.Id,
                ContactId = contact.Id,
                JobTitle = Clean(jobTitle) ?? string.Empty,
                RelationshipType = type,
                Status = RelationshipStatus.Active,
                IsPrimaryContact = type == RelationshipType.PrimaryContact,
                StartDateUtc = now
            };
            Db.Relationships.Add(relationship);
        }
        else if (type == RelationshipType.PrimaryContact)
        {
            relationship.IsPrimaryContact = true;
        }

        return relationship;
    }

    /// <summary>A company keeps exactly one active primary contact.</summary>
    private async Task DemoteOtherPrimariesAsync(Guid accountId, Guid keepId, CancellationToken ct)
    {
        var others = await Db.Relationships
            .Where(r => r.AccountId == accountId && r.Id != keepId && r.IsPrimaryContact &&
                        r.Status == RelationshipStatus.Active)
            .ToListAsync(ct);

        foreach (var other in others) other.IsPrimaryContact = false;
    }

    private async Task<Contact?> FindContactAsync(string fullName, string? email, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(email))
        {
            var byEmail = await Db.Contacts.FirstOrDefaultAsync(c => c.Email == email, ct);
            if (byEmail is not null) return byEmail;
        }

        return await Db.Contacts.FirstOrDefaultAsync(c => (c.FirstName + " " + c.LastName) == fullName, ct);
    }

    private static string RequireText(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new DomainRuleException($"{label} الزامی است.");
        return value.Trim();
    }
}
