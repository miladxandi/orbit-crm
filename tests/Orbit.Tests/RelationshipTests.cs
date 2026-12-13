using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Tests;

/// <summary>
/// The company / person / role triangle: a relationship carries the job title and the role, the same
/// person may hold several roles in one company, and the decision-maker is not assumed to be the
/// person we actually talk to.
/// </summary>
public sealed class RelationshipTests : IAsyncLifetime
{
    private readonly CrmHarness _h = new();

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    private async Task<(Guid Account, Guid Contact)> NewPairAsync(string company = "شرکت فولاد مبین",
        string first = "نگین", string last = "کارگر")
    {
        var admin = _h.As("admin");
        var account = (await _h.Accounts(admin).CreateAsync(new CreateAccountRequest
        {
            Name = company,
            Type = AccountType.Corporate,
            Industry = "فولاد",
            OwnerId = _h.RepId,
        })).Id;

        var contact = (await _h.Contacts(admin).CreateAsync(new CreateContactRequest
        {
            FirstName = first,
            LastName = last,
            Email = $"{first}.{last}@mabin.example.test",
            Mobile = "09120000000",
            OwnerId = _h.RepId,
        })).Id;

        return (account, contact);
    }

    private IRelationshipService Admin() => _h.Relationships(_h.As("admin"));

    [Fact]
    public async Task A_person_is_linked_to_a_company_with_a_job_title()
    {
        var (account, contact) = await NewPairAsync();
        var link = await Admin().CreateAsync(new UpsertRelationshipRequest
        {
            AccountId = account,
            ContactId = contact,
            JobTitle = "مدیر فنی",
            RelationshipType = RelationshipType.TechnicalEvaluator,
            CanApproveBudget = false,
            Notes = "در انتخاب محصول نظرمحور است.",
        });

        Assert.Equal(account, link.AccountId);
        Assert.Equal(contact, link.ContactId);
        Assert.Equal("مدیر فنی", link.JobTitle);
        Assert.Equal(RelationshipType.TechnicalEvaluator, link.RelationshipType);
        Assert.Equal(RelationshipStatus.Active, link.Status);
        Assert.False(link.IsPrimaryContact);
        Assert.NotNull(link.StartDateUtc);

        Assert.Equal(link.Id, Assert.Single(await Admin().ForAccountAsync(account)).Id);
        Assert.Equal(link.Id, Assert.Single(await Admin().ForContactAsync(contact)).Id);
    }

    [Fact]
    public async Task The_decision_maker_and_the_day_to_day_contact_are_two_different_people()
    {
        var admin = _h.As("admin");
        var (account, _) = await NewPairAsync(company: "شرکت صنعتی آرمان");

        var buyer = (await _h.Contacts(admin).CreateAsync(new CreateContactRequest
        {
            FirstName = "بهزاد",
            LastName = "موسوی",
            OwnerId = _h.RepId,
        })).Id;

        var clerk = (await _h.Contacts(admin).CreateAsync(new CreateContactRequest
        {
            FirstName = "مینا",
            LastName = "خرّام",
            OwnerId = _h.RepId,
        })).Id;

        await Admin().CreateAsync(new UpsertRelationshipRequest
        {
            AccountId = account,
            ContactId = buyer,
            JobTitle = "مدیرعامل",
            RelationshipType = RelationshipType.DecisionMaker,
        });

        var primary = await Admin().CreateAsync(new UpsertRelationshipRequest
        {
            AccountId = account,
            ContactId = clerk,
            JobTitle = "کارشناس خرید",
            RelationshipType = RelationshipType.PrimaryContact,
            IsPrimaryContact = true,
        });

        var links = await Admin().ForAccountAsync(account);
        Assert.Equal(2, links.Count);

        // One primary contact per company, and it is not the decision-maker in this scenario.
        Assert.Equal(clerk, Assert.Single(links, l => l.IsPrimaryContact).ContactId);
        Assert.Equal(primary.ContactId, clerk);
        Assert.Contains(links, l =>
            l.RelationshipType == RelationshipType.DecisionMaker && !l.IsPrimaryContact);
    }

    [Fact]
    public async Task One_person_can_hold_several_roles_in_the_same_company()
    {
        var (account, contact) = await NewPairAsync(company: "شرکت چندنقشی");

        await Admin().CreateAsync(new UpsertRelationshipRequest
        {
            AccountId = account,
            ContactId = contact,
            JobTitle = "مدیر پروژه",
            RelationshipType = RelationshipType.Influencer,
        });

        var second = await Admin().CreateAsync(new UpsertRelationshipRequest
        {
            AccountId = account,
            ContactId = contact,
            JobTitle = "مالک",
            RelationshipType = RelationshipType.Procurement,
            CanApproveBudget = true,
        });

        Assert.Equal(2, (await Admin().ForContactAsync(contact)).Count);
        Assert.True(second.CanApproveBudget);
    }

    [Fact]
    public async Task The_same_person_and_role_in_one_company_is_rejected()
    {
        var (account, contact) = await NewPairAsync(company: "شرکت تکرار");
        await Admin().CreateAsync(new UpsertRelationshipRequest
        {
            AccountId = account,
            ContactId = contact,
            JobTitle = "مدیر خرید",
            RelationshipType = RelationshipType.PrimaryContact,
        });

        var error = await Assert.ThrowsAsync<DomainRuleException>(() => Admin().CreateAsync(
            new UpsertRelationshipRequest
            {
                AccountId = account,
                ContactId = contact,
                JobTitle = "سرپرست خرید",
                RelationshipType = RelationshipType.PrimaryContact,
            }));

        Assert.Equal("این شخص با همین نقش از قبل در این شرکت ثبت شده است.", error.Message);
        Assert.Equal(1, await _h.Db.Relationships.CountAsync(r => r.AccountId == account));
    }

    [Fact]
    public async Task Making_somebody_the_primary_contact_demotes_the_previous_one()
    {
        var admin = _h.As("admin");
        var (account, first) = await NewPairAsync(company: "شرکت جانشینی");
        var second = (await _h.Contacts(admin).CreateAsync(new CreateContactRequest
        {
            FirstName = "شبنم",
            LastName = "قاسمی",
            OwnerId = _h.RepId,
        })).Id;

        await Admin().CreateAsync(new UpsertRelationshipRequest
        {
            AccountId = account,
            ContactId = first,
            JobTitle = "کارشناس",
            RelationshipType = RelationshipType.PrimaryContact,
            IsPrimaryContact = true,
        });

        await Admin().CreateAsync(new UpsertRelationshipRequest
        {
            AccountId = account,
            ContactId = second,
            JobTitle = "مدیر بازرگانی",
            RelationshipType = RelationshipType.DecisionMaker,
            IsPrimaryContact = true,
        });

        var links = await Admin().ForAccountAsync(account);
        Assert.Equal(1, links.Count(l => l.IsPrimaryContact));
        Assert.Equal(second, links.Single(l => l.IsPrimaryContact).ContactId);
    }

    [Fact]
    public async Task A_blank_job_title_is_refused()
    {
        var (account, contact) = await NewPairAsync(company: "شرکت بی‌عنوان");

        var error = await Assert.ThrowsAsync<DomainRuleException>(() => Admin().CreateAsync(
            new UpsertRelationshipRequest
            {
                AccountId = account,
                ContactId = contact,
                JobTitle = "   ",
                RelationshipType = RelationshipType.Influencer,
            }));

        Assert.Equal("عنوان شغلی الزامی است.", error.Message);
    }

    [Fact]
    public async Task An_ended_relationship_keeps_its_dates_and_can_be_marked_inactive()
    {
        var (account, contact) = await NewPairAsync(company: "شرکت سابق");
        var start = new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);

        var link = await Admin().CreateAsync(new UpsertRelationshipRequest
        {
            AccountId = account,
            ContactId = contact,
            JobTitle = "مشاور",
            RelationshipType = RelationshipType.Other,
            Status = RelationshipStatus.Inactive,
            StartDateUtc = start,
            EndDateUtc = end,
        });

        Assert.Equal(RelationshipStatus.Inactive, link.Status);
        Assert.Equal(start, link.StartDateUtc);
        Assert.Equal(end, link.EndDateUtc);
    }

    [Fact]
    public async Task A_relationship_used_in_a_buying_committee_cannot_be_deleted()
    {
        var (account, contact) = await NewPairAsync(company: "شرکت کمیته");
        var link = await Admin().CreateAsync(new UpsertRelationshipRequest
        {
            AccountId = account,
            ContactId = contact,
            JobTitle = "مدیر مالی",
            RelationshipType = RelationshipType.Procurement,
        });

        var deal = await _h.Opportunities(_h.As("admin")).CreateAsync(new CreateOpportunityRequest
        {
            Title = "خرید دستگاه برش",
            AccountId = account,
            StageId = _h.NegotiationStage(),
            Amount = 1_200_000_000m,
            CurrencyCode = "IRR",
            OwnerId = _h.RepId,
            ContactIds = [contact],
        });

        var committee = await _h.Db.OpportunityContacts.AsNoTracking()
            .FirstOrDefaultAsync(c => c.OpportunityId == deal.Id && c.ContactId == contact);
        if (committee?.RelationshipId is null)
        {
            await _h.Opportunities(_h.As("admin")).SetCommitteeAsync(deal.Id, new UpdateCommitteeRequest
            {
                Members = [new CommitteeMemberInput
                {
                    ContactId = contact,
                    RelationshipId = link.Id,
                    DealRole = "تصمیم‌گیرنده",
                    IsDecisionMaker = true,
                }],
            });
        }

        var error = await Assert.ThrowsAsync<DomainRuleException>(() => Admin().DeleteAsync(link.Id));
        Assert.Equal(
            "این ارتباط در کمیته خرید یک فرصت ثبت شده است؛ ابتدا آن را از فرصت خارج کنید.", error.Message);

        Assert.False((await _h.Db.Relationships.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(r => r.Id == link.Id)).IsDeleted);
    }

    [Fact]
    public async Task Deleting_a_relationship_hides_it_without_losing_the_row()
    {
        var (account, contact) = await NewPairAsync(company: "شرکت حذف");
        var link = await Admin().CreateAsync(new UpsertRelationshipRequest
        {
            AccountId = account,
            ContactId = contact,
            JobTitle = "کارشناس",
            RelationshipType = RelationshipType.Influencer,
        });

        await Admin().DeleteAsync(link.Id);

        Assert.Empty(await Admin().ForAccountAsync(account));
        var row = await _h.Db.Relationships.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(r => r.Id == link.Id);
        Assert.True(row.IsDeleted);
        Assert.NotNull(row.DeletedAtUtc);
    }

    [Fact]
    public async Task Moving_a_relationship_to_another_company_is_refused()
    {
        var admin = _h.As("admin");
        var (account, contact) = await NewPairAsync(company: "شرکت مبدأ");
        var other = (await _h.Accounts(admin).CreateAsync(new CreateAccountRequest
        {
            Name = "شرکت مقصد",
            Type = AccountType.Corporate,
            OwnerId = _h.RepId,
        })).Id;

        var link = await Admin().CreateAsync(new UpsertRelationshipRequest
        {
            AccountId = account,
            ContactId = contact,
            JobTitle = "کارشناس",
            RelationshipType = RelationshipType.Influencer,
        });

        var error = await Assert.ThrowsAsync<DomainRuleException>(() => Admin().UpdateAsync(link.Id,
            new UpsertRelationshipRequest
            {
                AccountId = other,
                ContactId = contact,
                JobTitle = "کارشناس",
                RelationshipType = RelationshipType.Influencer,
            }));

        Assert.Equal("برای جابه‌جایی ارتباط میان شرکت‌ها یا مخاطب‌ها، ارتباط را حذف و دوباره بسازید.",
            error.Message);
    }

    [Fact]
    public async Task A_representative_cannot_link_a_company_outside_their_scope()
    {
        var (account, contact) = await NewPairAsync(company: "شرکت غیرمجاز");

        // owned by the other representative, so jamie.rivera cannot see it
        var foreign = (await _h.Accounts(_h.As("admin")).CreateAsync(new CreateAccountRequest
        {
            Name = "شرکت دیگری",
            Type = AccountType.Corporate,
            OwnerId = _h.OtherRepId,
        })).Id;

        await Assert.ThrowsAsync<NotFoundException>(() =>
            _h.Relationships(_h.As("jamie.rivera")).CreateAsync(new UpsertRelationshipRequest
            {
                AccountId = foreign,
                ContactId = contact,
                JobTitle = "کارشناس",
                RelationshipType = RelationshipType.Influencer,
            }));

        Assert.Equal(0, await _h.Db.Relationships.CountAsync(r => r.AccountId == foreign));
        Assert.Equal(0, await _h.Db.Relationships.CountAsync(r => r.ContactId == contact));
    }

    // ── the relationship map ──────────────────────────────────────────────────────────────────────
    // Two hops around one record. The value of the shape is entirely in the second hop — it is the warm path
    // nobody wrote down — so the tests below are mostly about whether that hop is honest: complete where the
    // viewer may see it, silent where they may not, and never drawn twice.

    private async Task<Guid> CompanyAsync(string name, Guid? owner = null)
        => (await _h.Accounts(_h.As("admin")).CreateAsync(new CreateAccountRequest
        {
            Name = name,
            Type = AccountType.Corporate,
            Industry = "تجهیزات",
            OwnerId = owner ?? _h.RepId,
        })).Id;

    private async Task<Guid> PersonAsync(string first, string last, string mobile)
        => (await _h.Contacts(_h.As("admin")).CreateAsync(new CreateContactRequest
        {
            FirstName = first,
            LastName = last,
            Mobile = mobile,
            OwnerId = _h.RepId,
        })).Id;

    private async Task<RelationshipDto> AddAsync(Guid account, Guid contact, RelationshipType role,
        string title = "کارشناس")
        => await Admin().CreateAsync(new UpsertRelationshipRequest
        {
            AccountId = account,
            ContactId = contact,
            JobTitle = title,
            RelationshipType = role,
        });

    [Fact]
    public async Task The_map_walks_one_hop_further_than_the_relationship_list()
    {
        var steel = await CompanyAsync("فولاد مبین");
        var negin = await PersonAsync("نگین", "کارگر", "09121110001");
        var shipping = await CompanyAsync("بازرگانی پارس");

        await AddAsync(steel, negin, RelationshipType.PrimaryContact, "کارشناس خرید");
        await AddAsync(shipping, negin, RelationshipType.DecisionMaker, "مدیر بازرگانی");

        var map = await Admin().AccountNetworkAsync(steel);

        var focus = Assert.Single(map.Nodes, n => n.IsFocus);
        Assert.Equal(steel, focus.Id);
        Assert.Equal(NetworkNodeKind.Account, focus.Kind);
        Assert.Equal("تجهیزات", focus.Detail);

        // Near ring: the person. Far ring: the other company she also works at, reached through her.
        Assert.Equal(NetworkNodeKind.Contact, map.Nodes.Single(n => n.Id == negin).Kind);
        var bridge = map.Nodes.Single(n => n.Id == shipping);
        Assert.Equal(NetworkNodeKind.Account, bridge.Kind);
        Assert.False(bridge.IsFocus);
        Assert.Equal(0, map.Omitted);

        Assert.Contains(map.Edges, e => e.From == steel && e.To == negin);
        Assert.Contains(map.Edges, e => e.From == negin && e.To == shipping &&
                                        e.Role == RelationshipType.DecisionMaker);
    }

    [Fact]
    public async Task A_company_two_people_both_belong_to_is_one_node_with_two_lines()
    {
        var steel = await CompanyAsync("فولاد اهواز");
        var holding = await CompanyAsync("هلدینگ توسعه");
        var negin = await PersonAsync("نگین", "صادقی", "09121110002");
        var behrooz = await PersonAsync("بهزاد", "موسوی", "09121110003");

        await AddAsync(steel, negin, RelationshipType.PrimaryContact);
        await AddAsync(steel, behrooz, RelationshipType.TechnicalEvaluator);
        await AddAsync(holding, negin, RelationshipType.Champion);
        await AddAsync(holding, behrooz, RelationshipType.Procurement);

        var map = await Admin().AccountNetworkAsync(steel);

        // The crossing is the whole insight, so it has to be a single node carrying both edges: two copies of
        // "هلدینگ توسعه" would read as two different companies.
        var shared = Assert.Single(map.Nodes, n => n.Id == holding);
        Assert.Equal(NetworkNodeKind.Account, shared.Kind);
        Assert.False(shared.IsFocus);
        Assert.Equal(2, shared.Links);
        Assert.Equal(2, map.Edges.Count(e => e.To == holding));
        Assert.DoesNotContain(map.Nodes, n => n.Kind == NetworkNodeKind.Account && n.Id != steel && n.Id != holding);
    }

    [Fact]
    public async Task The_person_view_finds_the_other_people_at_her_companies()
    {
        var steel = await CompanyAsync("فولاد تبریز");
        var negin = await PersonAsync("نگین", "اکبری", "09121110004");
        var clerk = await PersonAsync("مینا", "خرام", "09121110005");

        await AddAsync(steel, negin, RelationshipType.DecisionMaker, "مدیرعامل");
        await AddAsync(steel, clerk, RelationshipType.User, "کارشناس");

        var map = await Admin().ContactNetworkAsync(negin);

        var focus = Assert.Single(map.Nodes, n => n.IsFocus);
        Assert.Equal(NetworkNodeKind.Contact, focus.Kind);
        Assert.Equal("نگین اکبری", focus.Name);

        // From a person the near ring is companies, the far ring is the colleagues sitting beside her.
        Assert.Equal(NetworkNodeKind.Account, map.Nodes.Single(n => n.Id == steel).Kind);
        var colleague = map.Nodes.Single(n => n.Id == clerk);
        Assert.Equal(NetworkNodeKind.Contact, colleague.Kind);
        Assert.Equal("کارشناس", colleague.Detail);
        Assert.Contains(map.Edges, e => e.From == steel && e.To == clerk);
    }

    [Fact]
    public async Task The_map_omits_a_company_the_viewer_is_not_allowed_to_open()
    {
        var steel = await CompanyAsync("فولاد اصفهان");
        var rival = await CompanyAsync("صنایع شرق", owner: _h.OtherRepId);
        var negin = await PersonAsync("نگین", "رستمی", "09121110006");

        await AddAsync(steel, negin, RelationshipType.PrimaryContact);
        await AddAsync(rival, negin, RelationshipType.DecisionMaker);

        var map = await _h.Relationships(_h.As("jamie.rivera")).AccountNetworkAsync(steel);

        // Not greyed out and not counted in the caption: an invisible record must not even be confirmed to exist.
        Assert.DoesNotContain(map.Nodes, n => n.Id == rival);
        Assert.DoesNotContain(map.Edges, e => e.From == rival || e.To == rival);
        Assert.Equal(0, map.Omitted);
    }

    [Fact]
    public async Task A_crowded_company_reports_how_many_links_stayed_off_the_map()
    {
        var steel = await CompanyAsync("گروه صنایع بزرگ");
        for (var i = 0; i < 16; i++)
        {
            var person = await PersonAsync($"شخص{i}", "رضایی", $"0912111{i:X4}");
            await AddAsync(steel, person, RelationshipType.Influencer, "کارشناس");
        }

        var map = await Admin().AccountNetworkAsync(steel);

        // Drawing everything would turn the ring into confetti; claiming that nothing was left out would lie.
        const int drawn = 14;
        Assert.Equal(drawn, map.Edges.Count(e => e.From == steel));
        Assert.Equal(16, Assert.Single(map.Nodes, n => n.IsFocus).Links);
        Assert.Equal(2, map.Omitted);
    }

    [Fact]
    public async Task A_record_without_links_still_returns_itself()
    {
        var lonely = await CompanyAsync("شرکت بی‌همسایه");

        var map = await Admin().AccountNetworkAsync(lonely);

        Assert.Equal(lonely, map.FocusId);
        Assert.Equal(NetworkNodeKind.Account, map.FocusKind);
        Assert.Single(map.Nodes);
        Assert.Empty(map.Edges);
        Assert.Equal(0, map.Omitted);
    }

    [Fact]
    public async Task Asking_for_a_map_of_an_unreachable_record_says_it_is_missing()
    {
        var foreign = await CompanyAsync("فولاد بیگانه", owner: _h.OtherRepId);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            _h.Relationships(_h.As("jamie.rivera")).AccountNetworkAsync(foreign));
    }
}
