using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Domain.Identity;
using static Orbit.Infrastructure.Services.ConversionText;

namespace Orbit.Infrastructure.Services;

public class LeadService(OrbitDbContext db, ICurrentUser currentUser, IMoneyConverter money)
    : ServiceBase(db, currentUser), ILeadService
{
    private static readonly Dictionary<string, System.Linq.Expressions.LambdaExpression> SortMap = new()
    {
        ["name"] = Key<Lead, string>(e => e.FullName),
        ["company"] = Key<Lead, string?>(e => e.CompanyName),
        ["value"] = Key<Lead, decimal>(e => e.EstimatedValue),
        ["status"] = Key<Lead, LeadStatus>(e => e.Status),
        ["followUp"] = Key<Lead, DateTime?>(e => e.FollowUpAtUtc),
        ["created"] = Key<Lead, DateTime>(e => e.CreatedAtUtc),
        ["priority"] = Key<Lead, Priority>(e => e.Priority)
    };

    public async Task<PagedResult<LeadListItemDto>> ListAsync(LeadFilters filters, CancellationToken ct = default)
    {
        Require(Permissions.LeadsView);
        var query = Filtered(filters);
        var ordered = Sort(query, filters.Sort, filters.Dir, SortMap,
            Key<Lead, DateTime>(e => e.CreatedAtUtc));

        var page = await ToPagedAsync(ordered, filters, ct);
        var names = await UserNamesAsync(ct);
        return new PagedResult<LeadListItemDto>(
            page.Items.Select(e => MapItem(e, names)).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<LeadTabCounts> CountsAsync(LeadFilters filters, CancellationToken ct = default)
    {
        Require(Permissions.LeadsView);
        var now = DateTime.UtcNow;
        var baseQuery = Scoped(Db.Leads);

        var all = await CountAsync(baseQuery, filters, ct);
        var mine = await CountAsync(baseQuery.Where(l => l.OwnerId == ActorId), filters, ct);
        var needs = await CountAsync(
            baseQuery.Where(l => l.FollowUpAtUtc == null || l.FollowUpAtUtc < now), filters, ct);

        return new LeadTabCounts(all, mine, needs);
    }

    private static async Task<int> CountAsync(IQueryable<Lead> query, LeadFilters filters, CancellationToken ct)
    {
        // Tab counts ignore the tab-specific flag but keep every other filter.
        var q = query;
        if (filters.Status is { } status) q = q.Where(l => l.Status == status);
        if (filters.Priority is { } priority) q = q.Where(l => l.Priority == priority);
        if (filters.LeadSourceId is { } sourceId) q = q.Where(l => l.LeadSourceId == sourceId);
        if (filters.Qualification is { } qualification) q = q.Where(l => l.Qualification == qualification);
        if (filters.FollowUpFromUtc is { } from) q = q.Where(l => l.FollowUpAtUtc >= from);
        if (filters.FollowUpToUtc is { } to) q = q.Where(l => l.FollowUpAtUtc <= to);
        q = Search(q, filters.Q, l => l.FullName, l => l.CompanyName, l => l.Email, l => l.Phone);
        return await q.CountAsync(ct);
    }

    private IQueryable<Lead> Filtered(LeadFilters filters)
    {
        var now = DateTime.UtcNow;
        var query = Scoped(Db.Leads)
            .Include(l => l.LeadSource)
            .Include(l => l.Owner)
            .AsSplitQuery();

        if (filters.Status is { } status) query = query.Where(l => l.Status == status);
        if (filters.Priority is { } priority) query = query.Where(l => l.Priority == priority);
        if (filters.LeadSourceId is { } sourceId) query = query.Where(l => l.LeadSourceId == sourceId);
        if (filters.Qualification is { } qualification) query = query.Where(l => l.Qualification == qualification);
        if (filters.OwnerIdEq is { } ownerEq) query = query.Where(l => l.OwnerId == ownerEq);
        if (filters.OnlyMine) query = query.Where(l => l.OwnerId == ActorId);
        if (filters.NeedsFollowUp)
            query = query.Where(l => l.FollowUpAtUtc == null || l.FollowUpAtUtc < now);
        if (filters.FollowUpFromUtc is { } from) query = query.Where(l => l.FollowUpAtUtc >= from);
        if (filters.FollowUpToUtc is { } to) query = query.Where(l => l.FollowUpAtUtc <= to);

        return Search(query, filters.Q, l => l.FullName, l => l.CompanyName, l => l.Email, l => l.Phone,
            l => l.JobTitle);
    }

    public async Task<LeadDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.LeadsView);
        var lead = await Query().FirstOrDefaultAsync(l => l.Id == id, ct)
                   ?? throw new NotFoundException(nameof(Lead), id);
        RequireVisible(lead.OwnerId, nameof(Lead), id);
        return await MapDetail(lead, ct);
    }

    private IQueryable<Lead> Query() => Db.Leads
        .Include(l => l.LeadSource)
        .Include(l => l.Owner)
        .Include(l => l.Account)
        .Include(l => l.Contact)
        .Include(l => l.Opportunities);

    public async Task<LeadDto> CreateAsync(CreateLeadRequest request, CancellationToken ct = default)
    {
        Require(Permissions.LeadsCreate);
        var owner = await ResolveOwnerAsync(request.OwnerId, ct);
        await ValidateCurrencyAsync(request.CurrencyCode, ct);

        var lead = new Lead
        {
            FullName = request.FullName.Trim(),
            Type = request.Type,
            CompanyName = Clean(request.CompanyName),
            JobTitle = Clean(request.JobTitle),
            Email = Lower(request.Email),
            Phone = Clean(request.Phone),
            City = Clean(request.City),
            LeadSourceId = request.LeadSourceId,
            Channel = Clean(request.Channel),
            Status = LeadStatus.New,
            Qualification = request.Qualification,
            Priority = request.Priority,
            EstimatedValue = request.EstimatedValue,
            CurrencyCode = request.CurrencyCode,
            OwnerId = owner,
            Notes = Clean(request.Notes),
            FollowUpAtUtc = request.FollowUpAtUtc,
            AccountId = request.AccountId,
            ContactId = request.ContactId,
            RelationshipType = request.RelationshipType
        };

        Db.Leads.Add(lead);
        Db.Activities.Add(Activity.Create(ActivityType.Created, $"سرنخ «{lead.FullName}» ایجاد شد",
            DateTime.UtcNow, ActorId, leadId: lead.Id));
        await Db.SaveChangesAsync(ct);

        return await MapDetail(lead, ct);
    }

    public async Task<LeadDto> UpdateAsync(Guid id, UpdateLeadRequest request, CancellationToken ct = default)
    {
        Require(Permissions.LeadsEdit);
        var lead = await Db.Leads.FirstOrDefaultAsync(l => l.Id == id, ct)
                   ?? throw new NotFoundException(nameof(Lead), id);
        RequireVisible(lead.OwnerId, nameof(Lead), id);
        if (lead.IsConverted)
            throw new DomainRuleException("سرنخ تبدیل‌شده قابل ویرایش نیست؛ مشتری ساخته‌شده را ویرایش کنید.");

        var previousStatus = lead.Status;
        var newOwner = await ResolveOwnerAsync(request.OwnerId, ct);

        lead.FullName = request.FullName.Trim();
        lead.Type = request.Type;
        lead.CompanyName = Clean(request.CompanyName);
        lead.JobTitle = Clean(request.JobTitle);
        lead.Email = Lower(request.Email);
        lead.Phone = Clean(request.Phone);
        lead.City = Clean(request.City);
        lead.LeadSourceId = request.LeadSourceId;
        lead.Channel = Clean(request.Channel);
        lead.Qualification = request.Qualification;
        lead.Priority = request.Priority;
        lead.EstimatedValue = request.EstimatedValue;
        lead.CurrencyCode = request.CurrencyCode;
        lead.OwnerId = newOwner;
        lead.Notes = Clean(request.Notes);
        lead.FollowUpAtUtc = request.FollowUpAtUtc;
        lead.AccountId = request.AccountId;
        lead.ContactId = request.ContactId;
        lead.RelationshipType = request.RelationshipType;
        lead.Status = request.Status;

        if (previousStatus != request.Status)
        {
            Db.Activities.Add(Activity.Create(ActivityType.StatusChange,
                $"وضعیت سرنخ: {StatusLabel(previousStatus)} → {StatusLabel(request.Status)}", DateTime.UtcNow, ActorId, leadId: lead.Id,
                metadata: new { from = previousStatus.ToString(), to = request.Status.ToString() }));
        }

        await Db.SaveChangesAsync(ct);
        return await MapDetail(lead, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.LeadsDelete);
        var lead = await Db.Leads.FirstOrDefaultAsync(l => l.Id == id, ct)
                   ?? throw new NotFoundException(nameof(Lead), id);
        RequireVisible(lead.OwnerId, nameof(Lead), id);
        if (lead.IsConverted)
            throw new DomainRuleException("سرنخ‌های تبدیل‌شده برای تاریخچه می‌مانند و قابل حذف نیستند.");

        Db.Leads.Remove(lead);
        await Db.SaveChangesAsync(ct);
    }

    public async Task<LeadDto> AssignAsync(Guid id, Guid ownerId, CancellationToken ct = default)
    {
        Require(Permissions.LeadsAssign);
        var lead = await Db.Leads.FirstOrDefaultAsync(l => l.Id == id, ct)
                   ?? throw new NotFoundException(nameof(Lead), id);
        RequireVisible(lead.OwnerId, nameof(Lead), id);
        await EnsureUserAsync(ownerId, ct);

        var from = lead.OwnerId;
        lead.OwnerId = ownerId;
        Db.Activities.Add(Activity.Create(ActivityType.StatusChange, "سرنخ به مسئول دیگری منتقل شد", DateTime.UtcNow, ActorId,
            body: $"{from} → {ownerId}", leadId: lead.Id,
            metadata: new { from, to = ownerId }));
        await Db.SaveChangesAsync(ct);

        return await MapDetail(lead, ct);
    }

    public async Task<LeadDto> SetStatusAsync(Guid id, LeadStatus status, CancellationToken ct = default)
    {
        Require(Permissions.LeadsEdit);
        var lead = await Db.Leads.FirstOrDefaultAsync(l => l.Id == id, ct)
                   ?? throw new NotFoundException(nameof(Lead), id);
        RequireVisible(lead.OwnerId, nameof(Lead), id);
        if (lead.IsConverted) throw new DomainRuleException("این سرنخ قبلاً تبدیل شده است.");

        var previous = lead.Status;
        if (previous == status) return await MapDetail(lead, ct);

        lead.Status = status;
        Db.Activities.Add(Activity.Create(ActivityType.StatusChange,
            $"وضعیت سرنخ: {StatusLabel(previous)} → {StatusLabel(status)}", DateTime.UtcNow, ActorId, leadId: lead.Id,
            metadata: new { from = previous.ToString(), to = status.ToString() }));
        await Db.SaveChangesAsync(ct);
        return await MapDetail(lead, ct);
    }

    public async Task<LeadDto> SetFollowUpAsync(Guid id, DateTime? followUpAtUtc, CancellationToken ct = default)
    {
        Require(Permissions.LeadsEdit);
        var lead = await Db.Leads.FirstOrDefaultAsync(l => l.Id == id, ct)
                   ?? throw new NotFoundException(nameof(Lead), id);
        RequireVisible(lead.OwnerId, nameof(Lead), id);

        lead.FollowUpAtUtc = followUpAtUtc;
        if (followUpAtUtc is { } when)
        {
            Db.Reminders.Add(new Reminder
            {
                Message = $"پیگیری با {lead.FullName}",
                UserId = lead.OwnerId,
                DueAtUtc = when.AddMinutes(-15),
                LeadId = lead.Id,
                Channel = ReminderChannel.InApp
            });
        }

        await Db.SaveChangesAsync(ct);
        return await MapDetail(lead, ct);
    }

    /// <summary>
    /// Turns a lead into a customer and/or an opportunity without ever duplicating a person or a
    /// company, and without losing the lead's history: notes, calls, tasks and timeline entries are
    /// re-pointed at the new records inside one transaction. With <c>CreateCustomer</c> off the lead
    /// becomes a deal only — no account is created or matched — and the customer can still be made
    /// later from that deal.
    /// </summary>
    public async Task<ConvertLeadResult> ConvertAsync(Guid id, ConvertLeadRequest request, CancellationToken ct = default)
    {
        Require(Permissions.LeadsConvert);
        if (!request.CreateCustomer && !request.CreateOpportunity)
            throw new DomainRuleException("حداقل یکی از «ساخت مشتری» یا «ساخت فرصت فروش» باید انتخاب شود.");

        // The read that decides what gets written belongs inside the retried unit: an attempt after a dropped
        // connection starts from an empty change tracker, so it has to find the lead again rather than edit one
        // it no longer tracks.
        return await InTransactionAsync(async token =>
        {
            var lead = await Query().FirstOrDefaultAsync(l => l.Id == id, token)
                       ?? throw new NotFoundException(nameof(Lead), id);
            RequireVisible(lead.OwnerId, nameof(Lead), id);

            if (lead.IsConverted)
                throw new DomainRuleException("این سرنخ قبلاً تبدیل شده است.");

            return await ConvertIntoAsync(lead, request, token);
        }, ct);
    }

    /// <summary>
    /// The transactional half of a conversion. Everything in it follows from the tracked lead alone, so a
    /// retry rebuilds the same records instead of appending to the half of them the failed attempt rolled back.
    /// </summary>
    private async Task<ConvertLeadResult> ConvertIntoAsync(Lead lead, ConvertLeadRequest request,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        // 1. Company / individual customer -------------------------------------
        var reuseAccountId = request.AccountId ?? lead.AccountId;
        Account? account = null;
        var accountWasNew = false;

        if (reuseAccountId is { } existingAccountId)
        {
            account = await Db.Accounts.FirstOrDefaultAsync(a => a.Id == existingAccountId, ct)
                      ?? throw new NotFoundException(nameof(Account), existingAccountId);
        }
        else if (request.CreateCustomer)
        {
            account = await FindSimilarAccountAsync(lead, ct);
            if (account is null)
            {
                var corporateName = Clean(lead.CompanyName);
                var isCorporate = lead.Type == AccountType.Corporate || corporateName is not null;
                account = new Account
                {
                    Name = isCorporate ? corporateName! : lead.FullName,
                    Type = isCorporate ? AccountType.Corporate : AccountType.Individual,
                    Status = AccountStatus.Active,
                    Email = lead.Email,
                    Phone = lead.Phone,
                    City = lead.City,
                    Website = null,
                    LeadSourceId = lead.LeadSourceId,
                    OwnerId = lead.OwnerId,
                    Notes = lead.Notes,
                    CustomerSinceUtc = now,
                    ConvertedFromLeadId = lead.Id
                };
                Db.Accounts.Add(account);
                accountWasNew = true;
            }
        }

        // 2. Person -------------------------------------------------------------
        // An individual customer IS the person: one record, no duplicate, whichever type the lead is.
        Contact? contact = null;
        var contactWasNew = false;
        var reuseContactId = request.ContactId ?? lead.ContactId;

        if (reuseContactId is { } existingContactId)
        {
            contact = await Db.Contacts.FirstOrDefaultAsync(c => c.Id == existingContactId, ct)
                      ?? throw new NotFoundException(nameof(Contact), existingContactId);
        }
        else if (request.CreateCustomer && account is not null)
        {
            contact = await FindContactAsync(lead.FullName, lead.Email, ct);

            if (contact is null)
            {
                var (first, last) = SplitName(lead.FullName);
                contact = new Contact
                {
                    FirstName = first,
                    LastName = last,
                    Email = lead.Email,
                    Phone = lead.Phone,
                    Mobile = lead.Phone,
                    City = lead.City,
                    OwnerId = lead.OwnerId,
                    LeadSourceId = lead.LeadSourceId,
                    ConvertedFromLeadId = lead.Id
                };
                Db.Contacts.Add(contact);
                contactWasNew = true;
            }
        }

        await Db.SaveChangesAsync(ct);

        // 3. Relationship -------------------------------------------------------
        AccountContactRelationship? relationship = null;
        if (account is not null && contact is not null)
        {
            relationship = await Db.Relationships.FirstOrDefaultAsync(
                r => r.AccountId == account.Id && r.ContactId == contact.Id
                     && r.RelationshipType == request.RelationshipType, ct);

            if (relationship is null)
            {
                relationship = new AccountContactRelationship
                {
                    AccountId = account.Id,
                    ContactId = contact.Id,
                    JobTitle = Clean(request.JobTitle) ?? Clean(lead.JobTitle) ?? string.Empty,
                    RelationshipType = request.RelationshipType,
                    IsPrimaryContact = request.RelationshipType == RelationshipType.PrimaryContact,
                    Status = RelationshipStatus.Active,
                    StartDateUtc = now,
                    Notes = null
                };
                Db.Relationships.Add(relationship);
            }
            else if (request.RelationshipType == RelationshipType.PrimaryContact)
            {
                relationship.IsPrimaryContact = true;
            }
        }

        // 4. Opportunity --------------------------------------------------------
        Opportunity? opportunity = null;
        if (request.CreateOpportunity)
        {
            var stageId = request.StageId ?? await Db.PipelineStages
                              .OrderBy(s => s.SortOrder)
                              .Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct)
                          ?? throw new DomainRuleException("هیچ مرحله‌ای برای خطوط فروش تعریف نشده است.");

            opportunity = new Opportunity
            {
                Title = Clean(request.OpportunityTitle) ?? $"{lead.FullName} – فرصت فروش",
                AccountId = account?.Id,
                LeadId = lead.Id,
                StageId = stageId,
                Probability = await DefaultProbabilityAsync(stageId, ct),
                OwnerId = lead.OwnerId,
                LeadSourceId = lead.LeadSourceId,
                Amount = lead.EstimatedValue,
                CurrencyCode = lead.CurrencyCode,
                ExpectedCloseDateUtc = request.ExpectedCloseDateUtc ?? now.AddDays(30),
                Priority = lead.Priority,
                Description = Clean(request.Notes) ?? lead.Notes,
                Status = OpportunityStatus.Open
            };
            Db.Opportunities.Add(opportunity);

            if (contact is not null && relationship is not null)
            {
                Db.OpportunityContacts.Add(new OpportunityContact
                {
                    OpportunityId = opportunity.Id,
                    ContactId = contact.Id,
                    RelationshipId = relationship.Id,
                    DealRole = relationship.JobTitle,
                    IsDecisionMaker = relationship.RelationshipType == RelationshipType.DecisionMaker
                });
            }

            // The bulk updates below run outside the change tracker, so the deal has to be a real row
            // before history is pointed at it — otherwise the foreign key refuses the update.
            await Db.SaveChangesAsync(ct);
        }

        // 5. Move history over --------------------------------------------------
        // With a customer the history follows the customer; without one it follows the new deal, so
        // nothing is orphaned on a lead nobody works any more.
        var movedNotes = 0;
        var movedCalls = 0;
        var movedTasks = 0;
        var movedActivities = 0;

        if (account is { } customer)
        {
            movedNotes = await Db.Notes.Where(n => n.LeadId == lead.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.AccountId, customer.Id), ct);
            movedCalls = await Db.Calls.Where(c => c.LeadId == lead.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.AccountId, customer.Id), ct);
            movedTasks = await Db.Tasks.Where(t => t.LeadId == lead.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.AccountId, customer.Id), ct);
            movedActivities = await Db.Activities.Where(a => a.LeadId == lead.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.AccountId, customer.Id), ct);
        }
        else if (opportunity is { } deal)
        {
            movedNotes = await Db.Notes.Where(n => n.LeadId == lead.Id && n.OpportunityId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.OpportunityId, deal.Id), ct);
            movedCalls = await Db.Calls.Where(c => c.LeadId == lead.Id && c.OpportunityId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.OpportunityId, deal.Id), ct);
            movedTasks = await Db.Tasks.Where(t => t.LeadId == lead.Id && t.OpportunityId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.OpportunityId, deal.Id), ct);
            movedActivities = await Db.Activities.Where(a => a.LeadId == lead.Id && a.OpportunityId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.OpportunityId, deal.Id), ct);
        }

        // 6. Close the lead -----------------------------------------------------
        lead.IsConverted = true;
        lead.Status = LeadStatus.Converted;
        lead.ConvertedAtUtc = now;
        lead.ConvertedAccountId = account?.Id;
        lead.ConvertedContactId = contact?.Id;
        lead.ConvertedOpportunityId = opportunity?.Id;
        if (account is not null) lead.AccountId = account.Id;
        if (contact is not null) lead.ContactId = contact.Id;

        var body = account is null
            ? $"سرنخ {lead.FullName} به فرصت فروش «{opportunity!.Title}» تبدیل شد؛ مشتری بعداً از صفحهٔ فرصت ساخته می‌شود."
            : $"سرنخ {lead.FullName} به {(accountWasNew ? "مشتری جدید" : "مشتری موجود")} «{account.Name}» تبدیل شد" +
              (contact is not null ? $" با مخاطب «{contact.FullName}»" : string.Empty) +
              (opportunity is not null ? $" و فرصت «{opportunity.Title}»" : string.Empty) + ".";

        Db.Activities.Add(Activity.Create(ActivityType.Conversion, $"سرنخ تبدیل شد: {lead.FullName}", now, ActorId,
            body: body, leadId: lead.Id, accountId: account?.Id, contactId: contact?.Id,
            opportunityId: opportunity?.Id,
            metadata: new
            {
                accountCreated = accountWasNew,
                contactCreated = contactWasNew,
                opportunityCreated = opportunity is not null
            }));

        if (opportunity is not null)
        {
            Db.Activities.Add(Activity.Create(ActivityType.Created, $"فرصت فروش «{opportunity.Title}» ایجاد شد",
                now, ActorId, accountId: account?.Id, opportunityId: opportunity.Id));
        }

        await Db.SaveChangesAsync(ct);

        return new ConvertLeadResult(lead.Id, account?.Id, account?.Name, contact?.Id, contact?.FullName,
            relationship?.Id, opportunity?.Id, opportunity?.Title, movedActivities, movedNotes, movedCalls, movedTasks);
    }

    private async Task<Account?> FindSimilarAccountAsync(Lead lead, CancellationToken ct)
    {
        var companyName = Clean(lead.CompanyName);
        if (companyName is null) return null;

        // Match on exact name first, then on the email domain, so a lead from an
        // existing customer is linked instead of creating a second account.
        var byName = await Db.Accounts.FirstOrDefaultAsync(
            a => a.Type == AccountType.Corporate && a.Name == companyName, ct);
        if (byName is not null) return byName;

        var domain = DomainOf(lead.Email);
        if (domain is null) return null;

        return await Db.Accounts.FirstOrDefaultAsync(
            a => a.Type == AccountType.Corporate && a.Website != null && a.Website.Contains(domain), ct);
    }

    private async Task<Contact?> FindContactAsync(string fullName, string? email, CancellationToken ct)
    {
        Contact? byEmail = null;
        if (!string.IsNullOrWhiteSpace(email))
            byEmail = await Db.Contacts.FirstOrDefaultAsync(c => c.Email == email, ct);

        return byEmail ?? await Db.Contacts.FirstOrDefaultAsync(
            c => (c.FirstName + " " + c.LastName) == fullName, ct);
    }

    private async Task<int> DefaultProbabilityAsync(Guid stageId, CancellationToken ct)
        => await Db.PipelineStages.Where(s => s.Id == stageId).Select(s => s.Probability).FirstAsync(ct);

    private async Task<Guid> ResolveOwnerAsync(Guid? requested, CancellationToken ct)
    {
        // Only managers and administrators may hand records to somebody else.
        if (requested is null || requested == ActorId) return ActorId;
        Require(Permissions.LeadsAssign);
        await EnsureUserAsync(requested.Value, ct);
        return requested.Value;
    }

    private async Task EnsureUserAsync(Guid userId, CancellationToken ct)
    {
        var exists = await ActiveUsers().AnyAsync(u => u.Id == userId, ct);
        if (!exists) throw new DomainRuleException("عضو تیم انتخاب شده وجود ندارد یا غیرفعال است.");
    }

    private async Task ValidateCurrencyAsync(string code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code)) code = Currencies.Default;
        var known = await Db.Currencies.AnyAsync(c => c.Code == code && c.IsActive, ct);
        if (!known) throw new DomainRuleException($"ارز {code} برای این فضای کاری فعال نیست.");
    }

    private async Task<LeadDto> MapDetail(Lead lead, CancellationToken ct)
    {
        var ownerName = lead.Owner?.DisplayName ?? (await Db.Users
            .Where(u => u.Id == lead.OwnerId).Select(u => u.DisplayName).FirstAsync(ct));

        return new LeadDto(
            lead.Id, lead.FullName, lead.Type, lead.CompanyName, lead.JobTitle, lead.Email, lead.Phone, lead.City,
            lead.LeadSourceId, lead.LeadSource?.Name, lead.Channel, lead.Status, lead.Qualification, lead.Priority,
            lead.EstimatedValue, lead.CurrencyCode, money.ToDefault(lead.EstimatedValue, lead.CurrencyCode),
            lead.OwnerId, ownerName, lead.Notes, lead.FollowUpAtUtc,
            lead.AccountId, lead.Account?.Name, lead.ContactId, lead.Contact?.FullName,
            lead.RelationshipType, lead.IsConverted, lead.ConvertedAtUtc, lead.ConvertedAccountId,
            lead.ConvertedContactId, lead.ConvertedOpportunityId, lead.CreatedAtUtc, lead.UpdatedAtUtc,
            lead.CreatedById is { } createdById
                ? await Db.Users.Where(u => u.Id == createdById).Select(u => u.DisplayName).FirstOrDefaultAsync(ct)
                : null);
    }

    private LeadListItemDto MapItem(Lead lead, IReadOnlyDictionary<Guid, string> names)
        => new(lead.Id, lead.FullName, lead.CompanyName, lead.Type, lead.Email, lead.Phone, lead.JobTitle,
            lead.Status, lead.Qualification, lead.Priority, lead.EstimatedValue, lead.CurrencyCode,
            money.ToDefault(lead.EstimatedValue, lead.CurrencyCode), lead.OwnerId,
            names.GetValueOrDefault(lead.OwnerId, lead.Owner?.DisplayName ?? "—"), lead.LeadSourceId,
            lead.LeadSource?.Name, lead.FollowUpAtUtc, lead.IsConverted, lead.ConvertedAccountId,
            lead.ConvertedContactId, lead.CreatedAtUtc);

    /// <summary>Persian display text for a status, so timeline titles read naturally in the UI.</summary>
    private static string StatusLabel(LeadStatus status) => status switch
    {
        LeadStatus.New => "جدید",
        LeadStatus.Contacted => "تماس گرفته‌شده",
        LeadStatus.Qualified => "واجد شرایط",
        LeadStatus.Unqualified => "بدون شرایط",
        LeadStatus.Converted => "تبدیل‌شده",
        _ => status.ToString()
    };
}
