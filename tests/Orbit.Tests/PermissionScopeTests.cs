using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Domain.Identity;

namespace Orbit.Tests;

/// <summary>
/// Authorization is enforced in the services, not in the pages: a permission gate answers with
/// Forbidden, and a record outside the caller's data scope answers with Not Found so that its
/// existence is not leaked either.
/// </summary>
public sealed class PermissionScopeTests : IAsyncLifetime
{
    private readonly CrmHarness _h = new();

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    private async Task<LeadDto> LeadAsync(string name, Guid owner)
        => await _h.Leads(_h.As("admin")).CreateAsync(new CreateLeadRequest
        {
            FullName = name,
            Type = AccountType.Individual,
            OwnerId = owner,
            EstimatedValue = 100_000_000m,
            CurrencyCode = "IRR",
        });

    [Fact]
    public async Task The_seeded_roles_have_the_documented_default_grants()
    {
        Assert.True(Permissions.IsAllowed(UserRole.Administrator, Permissions.SettingsManage));
        Assert.True(Permissions.IsAllowed(UserRole.SalesManager, Permissions.DealsClose));
        Assert.True(Permissions.IsAllowed(UserRole.SalesManager, Permissions.TeamManage));

        Assert.False(Permissions.IsAllowed(UserRole.SalesRepresentative, Permissions.DealsClose));
        Assert.False(Permissions.IsAllowed(UserRole.SalesRepresentative, Permissions.LeadsDelete));
        Assert.False(Permissions.IsAllowed(UserRole.SalesRepresentative, Permissions.TeamManage));
        Assert.False(Permissions.IsAllowed(UserRole.SalesManager, Permissions.SettingsManage));
        Assert.False(Permissions.IsAllowed(UserRole.SalesRepresentative, Permissions.ReportsExport));

        Assert.True(Permissions.IsAllowed(UserRole.SalesRepresentative, Permissions.LeadsConvert));
        Assert.True(Permissions.IsAllowed(UserRole.SalesRepresentative, Permissions.CallsManage));
    }

    [Fact]
    public async Task Each_role_maps_to_the_expected_data_scope()
    {
        Assert.Equal(DataScope.All, DataScopes.For(UserRole.Administrator));
        Assert.Equal(DataScope.Team, DataScopes.For(UserRole.SalesManager));
        Assert.Equal(DataScope.Own, DataScopes.For(UserRole.SalesRepresentative));
    }

    [Fact]
    public async Task A_representative_only_lists_their_own_leads()
    {
        var mine = await LeadAsync("سرنخ جیمی", _h.RepId);
        var theirs = await LeadAsync("سرنخ سم", _h.OtherRepId);

        var asRep = _h.Leads(_h.As("jamie.rivera"));
        var ids = (await asRep.ListAsync(new LeadFilters { PageSize = 200 })).Items.Select(l => l.Id);

        Assert.Contains(mine.Id, ids);
        Assert.DoesNotContain(theirs.Id, ids);
        await Assert.ThrowsAsync<NotFoundException>(() => asRep.GetAsync(theirs.Id));
    }

    [Fact]
    public async Task A_manager_sees_the_team_but_not_another_team()
    {
        // alex.morgan manages jamie.rivera and taylor.brooks; sam.wilson reports to jordan.ellis
        var underAlex = await LeadAsync("سرنخ تیم الکس", _h.RepId);
        var otherTeam = await LeadAsync("سرنخ تیم جردن", _h.OtherRepId);

        var asManager = _h.Leads(_h.As("alex.morgan"));
        var ids = (await asManager.ListAsync(new LeadFilters { PageSize = 200 })).Items.Select(l => l.Id);

        Assert.Contains(underAlex.Id, ids);
        Assert.DoesNotContain(otherTeam.Id, ids);
    }

    [Fact]
    public async Task An_administrator_sees_every_record()
    {
        var mine = await LeadAsync("سرنخ الف", _h.RepId);
        var theirs = await LeadAsync("سرنخ ب", _h.OtherRepId);

        var asAdmin = _h.Leads(_h.As("admin"));
        var ids = (await asAdmin.ListAsync(new LeadFilters { PageSize = 200 })).Items.Select(l => l.Id);

        Assert.Contains(mine.Id, ids);
        Assert.Contains(theirs.Id, ids);
    }

    [Fact]
    public async Task Editing_another_representatives_lead_reads_as_missing()
    {
        var theirs = await LeadAsync("سرنخ غیرقابل ویرایش", _h.OtherRepId);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            _h.Leads(_h.As("jamie.rivera")).UpdateAsync(theirs.Id, new UpdateLeadRequest
            {
                FullName = "تغییر غیرمجاز",
                Type = AccountType.Individual,
                OwnerId = _h.RepId,
            }));

        Assert.Equal("سرنخ غیرقابل ویرایش", (await _h.RawLead(theirs.Id)).FullName);
    }

    [Fact]
    public async Task A_representative_cannot_delete_a_lead()
    {
        var lead = await LeadAsync("سرنخ حذف‌شدنی", _h.RepId);

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _h.Leads(_h.As("jamie.rivera")).DeleteAsync(lead.Id));

        Assert.False((await _h.RawLead(lead.Id)).IsDeleted);

        await _h.Leads(_h.As("alex.morgan")).DeleteAsync(lead.Id);
        Assert.True((await _h.RawLead(lead.Id)).IsDeleted);
    }

    [Fact]
    public async Task Assigning_a_lead_to_somebody_else_needs_the_assign_permission()
    {
        var lead = await LeadAsync("سرنخ واگذاری", _h.RepId);

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _h.Leads(_h.As("jamie.rivera")).AssignAsync(lead.Id, _h.OtherRepId));

        Assert.Equal(_h.RepId, (await _h.RawLead(lead.Id)).OwnerId);

        var moved = await _h.Leads(_h.As("alex.morgan")).AssignAsync(lead.Id, _h.OtherRepId);
        Assert.Equal(_h.OtherRepId, moved.OwnerId);
        Assert.Equal(_h.OtherRepId, (await _h.RawLead(lead.Id)).OwnerId);
    }

    [Fact]
    public async Task Creating_a_lead_for_another_user_needs_the_assign_permission()
    {
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _h.Leads(_h.As("jamie.rivera")).CreateAsync(new CreateLeadRequest
            {
                FullName = "سرنخ دیگری",
                Type = AccountType.Individual,
                OwnerId = _h.OtherRepId,
            }));

        Assert.Equal(0, await _h.Db.Leads.CountAsync(l => l.FullName == "سرنخ دیگری"));
    }

    [Fact]
    public async Task An_explicit_permission_override_beats_the_role_default()
    {
        var lead = await LeadAsync("سرنخ با override", _h.RepId);

        // a representative granted delete by an override, and nothing else
        var overridden = _h.Leads(CrmHarness.Acting(_h.RepId, UserRole.SalesRepresentative,
            Permissions.LeadsView, Permissions.LeadsDelete));

        await overridden.DeleteAsync(lead.Id);
        Assert.True((await _h.RawLead(lead.Id)).IsDeleted);

        // a manager with the grant revoked cannot export
        var restricted = _h.Reports(CrmHarness.Acting(_h.ManagerId, UserRole.SalesManager,
            Permissions.ReportsView));

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            restricted.ExportAsync("leads-by-source", new ReportQuery(), ExportFormat.Csv));
    }

    [Fact]
    public async Task A_revoked_grant_hides_records_the_role_would_otherwise_see()
    {
        var lead = await LeadAsync("سرنخ بی‌مجوز", _h.RepId);

        var noView = _h.Leads(CrmHarness.Acting(_h.RepId, UserRole.SalesRepresentative));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            noView.ListAsync(new LeadFilters()));

        Assert.False((await _h.RawLead(lead.Id)).IsDeleted);
    }

    [Fact]
    public async Task Notes_follow_the_same_scope_rule()
    {
        var admin = _h.As("admin");
        var theirs = (await _h.Accounts(admin).CreateAsync(new CreateAccountRequest
        {
            Name = "حساب سم",
            Type = AccountType.Corporate,
            OwnerId = _h.OtherRepId,
        })).Id;

        var note = await _h.Notes(admin).CreateAsync(new CreateNoteRequest
        {
            AccountId = theirs,
            Body = "یادداشت خصوصی مدیر",
        });

        // the account reads as missing, so its notes cannot be listed either
        await Assert.ThrowsAsync<NotFoundException>(() =>
            _h.Notes(_h.As("jamie.rivera")).ListForAsync(null, theirs, null, null));

        Assert.Contains(note.Id, (await _h.Notes(admin).ListForAsync(null, theirs, null, null))
            .Select(n => n.Id));
    }

    [Fact]
    public async Task Soft_deleted_rows_stay_in_the_table_and_leave_every_query()
    {
        var admin = _h.As("admin");
        var lead = await LeadAsync("سرنخ حذف نرم", _h.RepId);
        await _h.Leads(admin).DeleteAsync(lead.Id);

        var row = await _h.RawLead(lead.Id);
        Assert.True(row.IsDeleted);
        Assert.NotNull(row.DeletedAtUtc);
        Assert.Equal(_h.RepId, row.OwnerId);

        Assert.DoesNotContain(lead.Id, (await _h.Leads(admin)
            .ListAsync(new LeadFilters { PageSize = 200 })).Items.Select(l => l.Id));
    }

    [Fact]
    public async Task Every_write_leaves_an_audit_trail()
    {
        var lead = await LeadAsync("سرنخ ممیزی", _h.RepId);

        var created = await _h.Db.AuditLogs.AsNoTracking().SingleAsync(a =>
            a.EntityType == nameof(Lead) && a.EntityId == lead.Id);
        Assert.Equal("create", created.Action);
        Assert.Equal(_h.AdminId, created.UserId);
        Assert.Equal("admin", created.UserName);

        await _h.Leads(_h.As("alex.morgan")).SetStatusAsync(lead.Id, LeadStatus.Qualified);
        Assert.True(await _h.Db.AuditLogs.AnyAsync(a =>
            a.EntityType == nameof(Lead) && a.EntityId == lead.Id && a.Action == "update" &&
            a.UserId == _h.ManagerId));
    }

    [Fact]
    public async Task A_representative_may_list_the_team_but_not_change_it()
    {
        // owner pickers need the roster, so reading it is open to every role; writing is not
        var roster = await _h.Team(_h.As("jamie.rivera")).ListAsync();
        Assert.Contains(_h.RepId, roster.Select(m => m.Id));

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _h.Team(_h.As("jamie.rivera")).CreateAsync(new UpsertTeamMemberRequest
            {
                UserName = "night.shift",
                Email = "night@example.test",
                DisplayName = "شیفت شب",
                Role = UserRole.SalesRepresentative,
            }));

        Assert.Equal(0, await _h.Db.Users.CountAsync(u => u.UserName == "night.shift"));
    }

    [Fact]
    public async Task Only_an_administrator_reads_the_audit_log()
    {
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _h.Team(_h.As("alex.morgan")).AuditAsync(new AuditLogFilters()));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _h.Team(_h.As("jamie.rivera")).AuditAsync(new AuditLogFilters()));

        Assert.NotNull(await _h.Team(_h.As("admin")).AuditAsync(new AuditLogFilters { PageSize = 5 }));
    }
}
