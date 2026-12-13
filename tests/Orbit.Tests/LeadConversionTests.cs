using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Tests;

/// <summary>
/// Lead conversion writes across five tables in one transaction, so each test reads the rows back
/// rather than trusting the response: an existing account is reused instead of duplicated, an
/// individual lead becomes one person, and the lead's notes, calls and tasks end up on the customer.
/// </summary>
public sealed class LeadConversionTests : IAsyncLifetime
{
    private readonly CrmHarness _h = new();

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    private ILeadService Admin() => _h.Leads(_h.As("admin"));

    private async Task<LeadDto> NewLeadAsync(string fullName, AccountType type, decimal estimated = 500_000_000m,
        string? company = null, string? email = null)
        => await Admin().CreateAsync(new CreateLeadRequest
        {
            FullName = fullName,
            Type = type,
            CompanyName = company,
            Email = email,
            Phone = "0211234567",
            OwnerId = _h.RepId,
            EstimatedValue = estimated,
            CurrencyCode = "IRR",
            Priority = Priority.High,
        });

    [Fact]
    public async Task Individual_lead_becomes_one_person_instead_of_a_duplicate_contact()
    {
        var lead = await NewLeadAsync("مریم رضایی", AccountType.Individual, email: "maryam@example.test");
        var result = await Admin().ConvertAsync(lead.Id, new ConvertLeadRequest { CreateOpportunity = true });

        var account = await _h.RawAccount(result.AccountId!.Value);
        Assert.Equal(AccountType.Individual, account.Type);
        Assert.Equal("مریم رضایی", account.Name);
        Assert.Equal(lead.Id, account.ConvertedFromLeadId);
        Assert.Equal(AccountStatus.Active, account.Status);
        Assert.NotNull(account.CustomerSinceUtc);

        var contact = await _h.Db.Contacts.AsNoTracking().SingleAsync(c => c.Id == result.ContactId);
        Assert.Equal("مریم", contact.FirstName);
        Assert.Equal("رضایی", contact.LastName);
        Assert.Equal("maryam@example.test", contact.Email);
        Assert.Equal(lead.Id, contact.ConvertedFromLeadId);

        var link = await _h.Db.Relationships.AsNoTracking().SingleAsync(r => r.Id == result.RelationshipId);
        Assert.Equal(result.AccountId, link.AccountId);
        Assert.Equal(result.ContactId, link.ContactId);
        Assert.Equal(RelationshipType.PrimaryContact, link.RelationshipType);
        Assert.True(link.IsPrimaryContact);

        // One customer, one contact: the individual is not stored twice.
        Assert.Equal(1, await _h.Db.Accounts.CountAsync(a => a.ConvertedFromLeadId == lead.Id));
        Assert.Equal(1, await _h.Db.Contacts.CountAsync(c => c.ConvertedFromLeadId == lead.Id));
    }

    [Fact]
    public async Task Corporate_lead_keeps_the_company_and_the_person_apart()
    {
        var lead = await NewLeadAsync("علی محمدی", AccountType.Corporate, company: "شرکت پارس فولاد",
            email: "ali@parssteel.example.test");
        var result = await Admin().ConvertAsync(lead.Id, new ConvertLeadRequest
        {
            CreateOpportunity = true,
            RelationshipType = RelationshipType.DecisionMaker,
            JobTitle = "مدیر خرید",
        });

        var account = await _h.RawAccount(result.AccountId!.Value);
        Assert.Equal(AccountType.Corporate, account.Type);
        Assert.Equal("شرکت پارس فولاد", account.Name);

        var contact = await _h.Db.Contacts.AsNoTracking().SingleAsync(c => c.Id == result.ContactId);
        Assert.Equal("علی", contact.FirstName);
        Assert.Equal("محمدی", contact.LastName);

        var link = await _h.Db.Relationships.AsNoTracking().SingleAsync(r => r.Id == result.RelationshipId);
        Assert.Equal(RelationshipType.DecisionMaker, link.RelationshipType);
        Assert.Equal("مدیر خرید", link.JobTitle);

        // The decision-maker and the primary contact are different roles on the same link record:
        // only a PrimaryContact relationship sets the contact flag.
        Assert.False(link.IsPrimaryContact);
    }

    [Fact]
    public async Task An_existing_account_id_is_reused_and_keeps_its_own_status()
    {
        var accountId = (await _h.Accounts(_h.As("admin")).CreateAsync(new CreateAccountRequest
        {
            Name = "شرکت آریا",
            Type = AccountType.Corporate,
            Status = AccountStatus.Inactive,
            OwnerId = _h.RepId,
        })).Id;

        var lead = await NewLeadAsync("سارا احمدی", AccountType.Corporate, company: "شرکت آریا نوین");
        var result = await Admin().ConvertAsync(lead.Id, new ConvertLeadRequest
        {
            AccountId = accountId,
            CreateOpportunity = true,
        });

        Assert.Equal(accountId, result.AccountId);
        var account = await _h.RawAccount(accountId);
        Assert.Equal(AccountStatus.Inactive, account.Status);
        Assert.Null(account.ConvertedFromLeadId);
        Assert.Equal(0, await _h.Db.Accounts.CountAsync(a => a.Name == "شرکت آریا نوین"));
    }

    [Fact]
    public async Task The_same_company_name_is_matched_instead_of_creating_a_second_customer()
    {
        var accountId = (await _h.Accounts(_h.As("admin")).CreateAsync(new CreateAccountRequest
        {
            Name = "شرکت همنام",
            Type = AccountType.Corporate,
            OwnerId = _h.RepId,
        })).Id;

        var lead = await NewLeadAsync("رضا کریمی", AccountType.Corporate, company: "شرکت همنام");
        var result = await Admin().ConvertAsync(lead.Id, new ConvertLeadRequest { CreateOpportunity = false });

        Assert.Equal(accountId, result.AccountId);
        Assert.Equal(1, await _h.Db.Accounts.CountAsync(a => a.Name == "شرکت همنام"));
        Assert.Equal(0, await _h.Db.Accounts.CountAsync(a => a.ConvertedFromLeadId == lead.Id));
    }

    [Fact]
    public async Task A_second_relationship_between_the_same_pair_is_not_added_again()
    {
        var first = await NewLeadAsync("نگار سلامی", AccountType.Corporate, company: "شرکت تکراری");
        var result = await Admin().ConvertAsync(first.Id, new ConvertLeadRequest { CreateOpportunity = false });

        var second = await NewLeadAsync("نگار سلامی", AccountType.Corporate, company: "شرکت تکراری");
        var again = await Admin().ConvertAsync(second.Id, new ConvertLeadRequest
        {
            AccountId = result.AccountId,
            ContactId = result.ContactId,
            CreateOpportunity = false,
        });

        Assert.Equal(result.RelationshipId, again.RelationshipId);
        Assert.Equal(1, await _h.Db.Relationships.CountAsync(r => r.AccountId == result.AccountId));
    }

    [Fact]
    public async Task The_opportunity_inherits_the_lead_value_and_links_back_to_it()
    {
        var lead = await NewLeadAsync("حمید توکلی", AccountType.Corporate, 800_000_000m, company: "پارس انرژی");
        var result = await Admin().ConvertAsync(lead.Id, new ConvertLeadRequest { CreateOpportunity = true });

        var deal = await _h.RawOpportunity(result.OpportunityId!.Value);
        Assert.Equal(800_000_000m, deal.Amount);
        Assert.Equal("IRR", deal.CurrencyCode);
        Assert.Equal(lead.Id, deal.LeadId);
        Assert.Equal(result.AccountId, deal.AccountId);
        Assert.Equal(OpportunityStatus.Open, deal.Status);
        Assert.Equal(_h.FirstOpenStage(), deal.StageId);
        Assert.Equal($"{lead.FullName} – فرصت فروش", deal.Title);
        Assert.InRange(deal.ExpectedCloseDateUtc!.Value, DateTime.UtcNow.AddDays(29), DateTime.UtcNow.AddDays(31));

        var committee = await _h.Db.OpportunityContacts.AsNoTracking()
            .SingleAsync(c => c.OpportunityId == deal.Id);
        Assert.Equal(result.ContactId, committee.ContactId);
        Assert.Equal(result.RelationshipId, committee.RelationshipId);
    }

    [Fact]
    public async Task Conversion_without_an_opportunity_leaves_the_pipeline_empty()
    {
        var lead = await NewLeadAsync("شیدا کاظمی", AccountType.Individual);
        var result = await Admin().ConvertAsync(lead.Id, new ConvertLeadRequest { CreateOpportunity = false });

        Assert.Null(result.OpportunityId);
        Assert.Equal(0, await _h.Db.Opportunities.CountAsync(o => o.LeadId == lead.Id));
    }

    [Fact]
    public async Task Notes_calls_and_tasks_are_reowned_by_the_new_customer()
    {
        var lead = await NewLeadAsync("پیمان رستمی", AccountType.Individual);
        var admin = _h.As("admin");

        await _h.Notes(admin).CreateAsync(new CreateNoteRequest
        {
            LeadId = lead.Id,
            Body = "قیمت را پرسید و منتظر پیش‌فاکتور است.",
        });

        await _h.Calls(admin).ScheduleAsync(new ScheduleCallRequest
        {
            Purpose = "پیگیری پیش‌فاکتور",
            LeadId = lead.Id,
            ScheduledAtUtc = DateTime.UtcNow.AddHours(2),
            OwnerId = _h.RepId,
        });

        await _h.Tasks(admin).CreateAsync(new CreateTaskRequest
        {
            Title = "ارسال قرارداد",
            LeadId = lead.Id,
            DueAtUtc = DateTime.UtcNow.AddDays(1),
            OwnerId = _h.RepId,
        });

        var result = await Admin().ConvertAsync(lead.Id, new ConvertLeadRequest { CreateOpportunity = true });

        Assert.Equal(1, result.NotesMoved);
        Assert.Equal(1, result.CallsMoved);
        Assert.Equal(1, result.TasksMoved);

        // The history keeps its lead stamp for provenance and gains the customer, so nothing is lost.
        Assert.Equal(1, await _h.Db.Notes.CountAsync(n =>
            n.LeadId == lead.Id && n.AccountId == result.AccountId));
        Assert.Equal(1, await _h.Db.Calls.CountAsync(c =>
            c.LeadId == lead.Id && c.AccountId == result.AccountId));
        Assert.Equal(1, await _h.Db.Tasks.CountAsync(t =>
            t.LeadId == lead.Id && t.AccountId == result.AccountId));
    }

    [Fact]
    public async Task The_lead_is_closed_and_carries_every_new_id()
    {
        var lead = await NewLeadAsync("فرهاد صادقی", AccountType.Individual);
        var result = await Admin().ConvertAsync(lead.Id, new ConvertLeadRequest { CreateOpportunity = true });

        var row = await _h.RawLead(lead.Id);
        Assert.True(row.IsConverted);
        Assert.Equal(LeadStatus.Converted, row.Status);
        Assert.NotNull(row.ConvertedAtUtc);
        Assert.Equal(result.AccountId, row.ConvertedAccountId);
        Assert.Equal(result.ContactId, row.ConvertedContactId);
        Assert.Equal(result.OpportunityId, row.ConvertedOpportunityId);
    }

    [Fact]
    public async Task Converting_twice_is_refused_and_changes_nothing()
    {
        var lead = await NewLeadAsync("امیر نجفی", AccountType.Individual);
        var result = await Admin().ConvertAsync(lead.Id, new ConvertLeadRequest { CreateOpportunity = false });

        var error = await Assert.ThrowsAsync<DomainRuleException>(() =>
            Admin().ConvertAsync(lead.Id, new ConvertLeadRequest { CreateOpportunity = false }));
        Assert.Equal("این سرنخ قبلاً تبدیل شده است.", error.Message);

        Assert.Equal(result.AccountId, (await _h.RawLead(lead.Id)).ConvertedAccountId);
        Assert.Equal(1, await _h.Db.Accounts.CountAsync(a => a.ConvertedFromLeadId == lead.Id));
    }

    [Fact]
    public async Task The_timeline_records_the_conversion_and_the_new_deal()
    {
        var lead = await NewLeadAsync("لیلا یوسفی", AccountType.Corporate, company: "راه آهن پارس");
        var result = await Admin().ConvertAsync(lead.Id, new ConvertLeadRequest { CreateOpportunity = true });

        var conversion = Assert.Single(_h.RawActivities(a =>
            a.AccountId == result.AccountId && a.Type == ActivityType.Conversion));
        Assert.Equal(lead.Id, conversion.LeadId);
        Assert.Equal(result.OpportunityId, conversion.OpportunityId);
        Assert.Contains("راه آهن پارس", conversion.Body!);

        Assert.Contains(_h.RawActivities(a => a.OpportunityId == result.OpportunityId),
            a => a.Type == ActivityType.Created);
    }

    [Fact]
    public async Task A_lead_that_was_never_touched_still_converts_cleanly()
    {
        var lead = await NewLeadAsync("وحید میرزایی", AccountType.Individual, estimated: 0m);
        var result = await Admin().ConvertAsync(lead.Id, new ConvertLeadRequest { CreateOpportunity = true });

        Assert.Equal(0, result.NotesMoved);
        Assert.Equal(0m, (await _h.RawOpportunity(result.OpportunityId!.Value)).Amount);
    }

    [Fact]
    public async Task Without_the_convert_permission_nothing_is_written()
    {
        var lead = await NewLeadAsync("بهرام شریفی", AccountType.Individual);
        var limited = _h.Leads(CrmHarness.Acting(_h.RepId, UserRole.SalesRepresentative,
            Permissions.LeadsView, Permissions.LeadsEdit));

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            limited.ConvertAsync(lead.Id, new ConvertLeadRequest { CreateOpportunity = true }));

        var row = await _h.RawLead(lead.Id);
        Assert.False(row.IsConverted);
        Assert.Equal(0, await _h.Db.Accounts.CountAsync(a => a.ConvertedFromLeadId == lead.Id));
    }

    [Fact]
    public async Task A_lead_outside_the_callers_scope_reads_as_missing_when_converting()
    {
        var lead = await NewLeadAsync("سمیرا عباسی", AccountType.Individual);

        // sam.wilson has the convert grant but not this row: it must read as missing, not as forbidden,
        // so the API never confirms that another representative owns the id.
        await Assert.ThrowsAsync<NotFoundException>(() =>
            _h.Leads(_h.As("sam.wilson")).ConvertAsync(lead.Id, new ConvertLeadRequest()));

        Assert.False((await _h.RawLead(lead.Id)).IsConverted);
    }

    [Fact]
    public async Task A_deal_only_conversion_creates_no_customer_and_moves_the_history_to_the_deal()
    {
        var lead = await NewLeadAsync("کاوه رادمنش", AccountType.Corporate, company: "صنایع کاوه");
        var admin = _h.As("admin");

        await _h.Notes(admin).CreateAsync(new CreateNoteRequest
        {
            LeadId = lead.Id,
            Body = "درخواست دمو ثبت شد.",
        });

        await _h.Calls(admin).ScheduleAsync(new ScheduleCallRequest
        {
            Purpose = "پیگیری دمو",
            LeadId = lead.Id,
            ScheduledAtUtc = DateTime.UtcNow.AddHours(3),
            OwnerId = _h.RepId,
        });

        await _h.Tasks(admin).CreateAsync(new CreateTaskRequest
        {
            Title = "ارسال دمو",
            LeadId = lead.Id,
            DueAtUtc = DateTime.UtcNow.AddDays(2),
            OwnerId = _h.RepId,
        });

        var result = await Admin().ConvertAsync(lead.Id, new ConvertLeadRequest
        {
            CreateCustomer = false,
            CreateOpportunity = true,
        });

        Assert.Null(result.AccountId);
        Assert.Null(result.AccountName);
        Assert.Null(result.ContactId);
        Assert.Null(result.RelationshipId);
        Assert.NotNull(result.OpportunityId);

        var deal = await _h.RawOpportunity(result.OpportunityId!.Value);
        Assert.Null(deal.AccountId);
        Assert.Equal(lead.Id, deal.LeadId);

        // Nothing customer-shaped is written when the customer switch is off.
        Assert.Equal(0, await _h.Db.Accounts.CountAsync(a => a.ConvertedFromLeadId == lead.Id));
        Assert.Equal(0, await _h.Db.Contacts.CountAsync(c => c.ConvertedFromLeadId == lead.Id));

        // The history follows the deal instead, so a lead nobody works any more leaves nothing orphaned.
        Assert.Equal(1, result.NotesMoved);
        Assert.Equal(1, result.CallsMoved);
        Assert.Equal(1, result.TasksMoved);
        Assert.Equal(1, await _h.Db.Notes.CountAsync(n =>
            n.LeadId == lead.Id && n.OpportunityId == deal.Id && n.AccountId == null));
        Assert.Equal(1, await _h.Db.Calls.CountAsync(c =>
            c.LeadId == lead.Id && c.OpportunityId == deal.Id && c.AccountId == null));
        Assert.Equal(1, await _h.Db.Tasks.CountAsync(t =>
            t.LeadId == lead.Id && t.OpportunityId == deal.Id && t.AccountId == null));

        var row = await _h.RawLead(lead.Id);
        Assert.True(row.IsConverted);
        Assert.Null(row.ConvertedAccountId);
        Assert.Null(row.ConvertedContactId);
        Assert.Equal(deal.Id, row.ConvertedOpportunityId);
    }

    [Fact]
    public async Task Turning_both_switches_off_is_refused_and_writes_nothing()
    {
        var lead = await NewLeadAsync("مهناز پاکدل", AccountType.Individual);

        var error = await Assert.ThrowsAsync<DomainRuleException>(() => Admin().ConvertAsync(lead.Id,
            new ConvertLeadRequest { CreateCustomer = false, CreateOpportunity = false }));

        Assert.Equal("حداقل یکی از «ساخت مشتری» یا «ساخت فرصت فروش» باید انتخاب شود.", error.Message);

        Assert.False((await _h.RawLead(lead.Id)).IsConverted);
        Assert.Equal(0, await _h.Db.Opportunities.CountAsync(o => o.LeadId == lead.Id));
        Assert.Equal(0, await _h.Db.Accounts.CountAsync(a => a.ConvertedFromLeadId == lead.Id));
    }
}
