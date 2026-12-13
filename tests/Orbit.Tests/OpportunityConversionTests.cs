using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Tests;

/// <summary>
/// Giving a deal its customer: the account is built from the deal's lead (or linked when one is named),
/// the people already on the deal are attached to it, and the deal's history follows. Each test reads the
/// rows back, because the whole point is that a half-converted deal can never be left behind.
/// </summary>
public sealed class OpportunityConversionTests : IAsyncLifetime
{
    private readonly CrmHarness _h = new();

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    private IOpportunityService Admin() => _h.Opportunities(_h.As("admin"));

    private ILeadService Leads() => _h.Leads(_h.As("admin"));

    /// <summary>A deal with no customer, exactly as a deal-only lead conversion leaves it.</summary>
    private async Task<(LeadDto Lead, OpportunityDto Deal)> DealOnlyLeadAsync(string fullName, string? company = null,
        string? email = null)
    {
        var lead = await Leads().CreateAsync(new CreateLeadRequest
        {
            FullName = fullName,
            Type = company is null ? AccountType.Individual : AccountType.Corporate,
            CompanyName = company,
            Email = email,
            Phone = "0211234567",
            OwnerId = _h.RepId,
            EstimatedValue = 400_000_000m,
            CurrencyCode = "IRR",
            Priority = Priority.High,
        });

        var converted = await Leads().ConvertAsync(lead.Id, new ConvertLeadRequest
        {
            CreateCustomer = false,
            CreateOpportunity = true,
        });

        return (lead, await Admin().GetAsync(converted.OpportunityId!.Value));
    }

    [Fact]
    public async Task A_deal_without_a_customer_gets_one_built_from_its_lead()
    {
        var (lead, deal) = await DealOnlyLeadAsync("بهرام نادری", company: "شرکت نادری صنعت",
            email: "bahram@naderi.example.test");

        var result = await Admin().ConvertToCustomerAsync(deal.Id, new ConvertOpportunityRequest());

        Assert.True(result.AccountCreated);
        Assert.Equal(deal.Id, result.OpportunityId);
        Assert.Equal(1, result.RelationshipsLinked);

        var account = await _h.RawAccount(result.AccountId);
        Assert.Equal("شرکت نادری صنعت", account.Name);
        Assert.Equal(AccountType.Corporate, account.Type);
        Assert.Equal(AccountStatus.Active, account.Status);
        Assert.Equal(lead.Id, account.ConvertedFromLeadId);
        Assert.NotNull(account.CustomerSinceUtc);

        var contact = await _h.Db.Contacts.AsNoTracking().SingleAsync(c => c.Id == result.ContactId);
        Assert.Equal("بهرام", contact.FirstName);
        Assert.Equal("نادری", contact.LastName);
        Assert.Equal("bahram@naderi.example.test", contact.Email);
        Assert.Equal(lead.Id, contact.ConvertedFromLeadId);

        var link = await _h.Db.Relationships.AsNoTracking()
            .SingleAsync(r => r.AccountId == account.Id && r.ContactId == contact.Id);
        Assert.Equal(RelationshipType.PrimaryContact, link.RelationshipType);
        Assert.True(link.IsPrimaryContact);

        // The deal and its new committee seat both point at the customer now.
        Assert.Equal(account.Id, (await _h.RawOpportunity(deal.Id)).AccountId);
        var seat = await _h.Db.OpportunityContacts.AsNoTracking().SingleAsync(oc => oc.OpportunityId == deal.Id);
        Assert.Equal(contact.Id, seat.ContactId);
        Assert.Equal(link.Id, seat.RelationshipId);

        // The lead that only became a deal finally gets its customer, with the stamps a full conversion writes.
        var row = await _h.RawLead(lead.Id);
        Assert.Equal(account.Id, row.AccountId);
        Assert.Equal(account.Id, row.ConvertedAccountId);
        Assert.Equal(contact.Id, row.ContactId);
        Assert.Equal(contact.Id, row.ConvertedContactId);
    }

    [Fact]
    public async Task The_history_of_the_deal_and_of_its_lead_both_land_on_the_new_customer()
    {
        var (lead, deal) = await DealOnlyLeadAsync("سحر نوری", company: "نوری پخش");
        var admin = _h.As("admin");

        // One note sits on the lead, the rest on the deal: both passes have to pick their own rows up.
        await _h.Notes(admin).CreateAsync(new CreateNoteRequest { LeadId = lead.Id, Body = "یادداشت سرنخ" });
        await _h.Notes(admin).CreateAsync(new CreateNoteRequest { OpportunityId = deal.Id, Body = "یادداشت فرصت" });

        await _h.Calls(admin).ScheduleAsync(new ScheduleCallRequest
        {
            Purpose = "پیگیری پیش‌فاکتور",
            OpportunityId = deal.Id,
            ScheduledAtUtc = DateTime.UtcNow.AddHours(2),
            OwnerId = _h.RepId,
        });

        await _h.Tasks(admin).CreateAsync(new CreateTaskRequest
        {
            Title = "ارسال قرارداد",
            OpportunityId = deal.Id,
            DueAtUtc = DateTime.UtcNow.AddDays(1),
            OwnerId = _h.RepId,
        });

        var result = await Admin().ConvertToCustomerAsync(deal.Id, new ConvertOpportunityRequest());

        Assert.Equal(2, result.NotesMoved);
        Assert.Equal(1, result.CallsMoved);
        Assert.Equal(1, result.TasksMoved);

        // Nothing is counted twice and nothing keeps its old, customer-less state.
        Assert.Equal(2, await _h.Db.Notes.CountAsync(n => n.AccountId == result.AccountId));
        Assert.Equal(1, await _h.Db.Notes.CountAsync(n =>
            n.LeadId == lead.Id && n.OpportunityId == null && n.AccountId == result.AccountId));
        Assert.Equal(1, await _h.Db.Notes.CountAsync(n => n.OpportunityId == deal.Id && n.AccountId == result.AccountId));
        Assert.Equal(1, await _h.Db.Calls.CountAsync(c => c.OpportunityId == deal.Id && c.AccountId == result.AccountId));
        Assert.Equal(1, await _h.Db.Tasks.CountAsync(t => t.OpportunityId == deal.Id && t.AccountId == result.AccountId));
        Assert.Equal(0, await _h.Db.Notes.CountAsync(n => n.OpportunityId == deal.Id && n.AccountId == null));
    }

    [Fact]
    public async Task An_existing_customer_is_linked_instead_of_creating_a_second_one()
    {
        var (_, deal) = await DealOnlyLeadAsync("پریسا ملکی", company: "ملکی تجارت");
        var accountId = (await _h.Accounts(_h.As("admin")).CreateAsync(new CreateAccountRequest
        {
            Name = "ملکی تجارت",
            Type = AccountType.Corporate,
            Status = AccountStatus.Inactive,
            OwnerId = _h.RepId,
        })).Id;

        var result = await Admin().ConvertToCustomerAsync(deal.Id, new ConvertOpportunityRequest
        {
            AccountId = accountId,
        });

        Assert.False(result.AccountCreated);
        Assert.Equal(accountId, result.AccountId);
        Assert.Equal(accountId, (await _h.RawOpportunity(deal.Id)).AccountId);

        // The customer keeps its own status and gains no conversion stamp.
        var account = await _h.RawAccount(accountId);
        Assert.Equal(AccountStatus.Inactive, account.Status);
        Assert.Null(account.ConvertedFromLeadId);
        Assert.Equal(1, await _h.Db.Accounts.CountAsync(a => a.Name == "ملکی تجارت"));
    }

    [Fact]
    public async Task The_buying_committee_is_attached_to_the_new_customer()
    {
        var admin = _h.As("admin");
        var decisionMaker = await _h.Contacts(admin).CreateAsync(new CreateContactRequest
        {
            FirstName = "فرهاد",
            LastName = "امینی",
            OwnerId = _h.RepId,
        });
        var influencer = await _h.Contacts(admin).CreateAsync(new CreateContactRequest
        {
            FirstName = "نگین",
            LastName = "امینی",
            OwnerId = _h.RepId,
        });

        var deal = await Admin().CreateAsync(new CreateOpportunityRequest
        {
            Title = "پروژه بدون مشتری",
            StageId = _h.FirstOpenStage(),
            Amount = 250_000_000m,
            CurrencyCode = "IRR",
            OwnerId = _h.RepId,
        });

        await Admin().SetCommitteeAsync(deal.Id, new UpdateCommitteeRequest
        {
            Members =
            [
                new CommitteeMemberInput { ContactId = influencer.Id, DealRole = "ارزیاب فنی" },
                new CommitteeMemberInput
                {
                    ContactId = decisionMaker.Id,
                    DealRole = "تصویب بودجه",
                    IsDecisionMaker = true,
                },
            ],
        });

        var result = await Admin().ConvertToCustomerAsync(deal.Id, new ConvertOpportunityRequest
        {
            AccountName = "شرکت امینی",
            Type = AccountType.Corporate,
        });

        Assert.True(result.AccountCreated);
        Assert.Equal("شرکت امینی", result.AccountName);
        Assert.Equal(2, result.RelationshipsLinked);

        // Without a lead the committee decides who the main contact is.
        Assert.Equal(decisionMaker.Id, result.ContactId!.Value);

        var links = await _h.Db.Relationships.AsNoTracking()
            .Where(r => r.AccountId == result.AccountId).ToListAsync();
        Assert.Equal(2, links.Count);
        Assert.Contains(links, l =>
            l.ContactId == decisionMaker.Id && l.RelationshipType == RelationshipType.PrimaryContact);
        Assert.Contains(links, l =>
            l.ContactId == influencer.Id && l.RelationshipType == RelationshipType.Influencer);

        // Every seat now points at the company link it came from.
        var seats = await _h.Db.OpportunityContacts.AsNoTracking()
            .Where(oc => oc.OpportunityId == deal.Id).ToListAsync();
        Assert.Equal(2, seats.Count);
        Assert.All(seats, seat => Assert.NotNull(seat.RelationshipId));
    }

    [Fact]
    public async Task A_deal_that_already_has_a_customer_is_refused_and_changes_nothing()
    {
        var admin = _h.As("admin");
        var accountId = (await _h.Accounts(admin).CreateAsync(new CreateAccountRequest
        {
            Name = "شرکت موجود",
            Type = AccountType.Corporate,
            OwnerId = _h.RepId,
        })).Id;

        var deal = await Admin().CreateAsync(new CreateOpportunityRequest
        {
            Title = "قرارداد موجود",
            AccountId = accountId,
            StageId = _h.FirstOpenStage(),
            Amount = 100_000_000m,
            CurrencyCode = "IRR",
            OwnerId = _h.RepId,
        });

        var error = await Assert.ThrowsAsync<DomainRuleException>(() =>
            Admin().ConvertToCustomerAsync(deal.Id, new ConvertOpportunityRequest()));

        Assert.Contains("از قبل به مشتری", error.Message);
        Assert.Equal(accountId, (await _h.RawOpportunity(deal.Id)).AccountId);
        Assert.Empty(_h.RawActivities(a => a.OpportunityId == deal.Id && a.Type == ActivityType.Conversion));
    }

    [Fact]
    public async Task The_timeline_records_the_conversion_on_the_customer_and_the_deal()
    {
        var (lead, deal) = await DealOnlyLeadAsync("مازیار فرهادی", company: "فرهادی تک");

        var result = await Admin().ConvertToCustomerAsync(deal.Id, new ConvertOpportunityRequest());

        var conversion = Assert.Single(
            _h.RawActivities(a => a.AccountId == result.AccountId && a.Type == ActivityType.Conversion),
            a => a.Title.StartsWith("فرصت به مشتری تبدیل شد"));
        Assert.Equal(deal.Id, conversion.OpportunityId);
        Assert.Equal(lead.Id, conversion.LeadId);
        Assert.Contains("فرهادی تک", conversion.Body!);

        // The customer itself is announced, and the deal's own creation row follows it.
        Assert.Contains(_h.RawActivities(a => a.AccountId == result.AccountId), a => a.Type == ActivityType.Created);
    }

    [Fact]
    public async Task Without_the_edit_permission_nothing_is_written()
    {
        var (lead, deal) = await DealOnlyLeadAsync("رامین ذوالفقاری", company: "ذوالفقاری صنعت");
        var limited = _h.Opportunities(CrmHarness.Acting(_h.RepId, UserRole.SalesRepresentative,
            Permissions.DealsView));

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            limited.ConvertToCustomerAsync(deal.Id, new ConvertOpportunityRequest()));

        Assert.Null((await _h.RawOpportunity(deal.Id)).AccountId);
        Assert.Equal(0, await _h.Db.Accounts.CountAsync(a => a.ConvertedFromLeadId == lead.Id));
    }

    [Fact]
    public async Task A_deal_outside_the_callers_scope_reads_as_missing()
    {
        var (_, deal) = await DealOnlyLeadAsync("الهام سلیمانی", company: "سلیمانی گروپ");

        // sam.wilson can edit deals but not this row: it must read as missing, never as forbidden.
        await Assert.ThrowsAsync<NotFoundException>(() =>
            _h.Opportunities(_h.As("sam.wilson")).ConvertToCustomerAsync(deal.Id, new ConvertOpportunityRequest()));

        Assert.Null((await _h.RawOpportunity(deal.Id)).AccountId);
    }
}
