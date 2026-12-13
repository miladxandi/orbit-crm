using Orbit.Domain;
using Orbit.Domain.Identity;

namespace Orbit.Application;

/// <summary>
/// Permission codes used by API policies, UI visibility rules and role defaults.
/// Codes are stable strings because they are persisted in user overrides.
/// </summary>
public static class Permissions
{
    public const string LeadsView = "leads.view";
    public const string LeadsCreate = "leads.create";
    public const string LeadsEdit = "leads.edit";
    public const string LeadsDelete = "leads.delete";
    public const string LeadsAssign = "leads.assign";
    public const string LeadsConvert = "leads.convert";
    public const string LeadsImport = "leads.import";

    public const string AccountsView = "accounts.view";
    public const string AccountsCreate = "accounts.create";
    public const string AccountsEdit = "accounts.edit";
    public const string AccountsDelete = "accounts.delete";

    public const string ContactsView = "contacts.view";
    public const string ContactsCreate = "contacts.create";
    public const string ContactsEdit = "contacts.edit";
    public const string ContactsDelete = "contacts.delete";
    public const string RelationshipsManage = "relationships.manage";

    public const string DealsView = "deals.view";
    public const string DealsCreate = "deals.create";
    public const string DealsEdit = "deals.edit";
    public const string DealsDelete = "deals.delete";
    public const string DealsClose = "deals.close";
    public const string PipelineManage = "pipeline.manage";

    public const string CallsView = "calls.view";
    public const string CallsManage = "calls.manage";
    public const string TasksView = "tasks.view";
    public const string TasksManage = "tasks.manage";
    public const string ActivitiesView = "activities.view";

    public const string ReportsView = "reports.view";
    public const string ReportsExport = "reports.export";

    public const string SettingsManage = "settings.manage";
    public const string TeamManage = "team.manage";
    public const string AuditView = "audit.view";

    /// <summary>Read the phone system's call records; manage covers the connection and outbound calls.</summary>
    public const string TelefonchyView = "telefonchy.view";
    public const string TelefonchyManage = "telefonchy.manage";

    /// <summary>
    /// Read the message history on a record card; send covers composing new SMS/email, including campaigns.
    /// Separate because a team may be allowed to read what colleagues sent without being allowed to send.
    /// </summary>
    public const string MessagesView = "messages.view";
    public const string MessagesSend = "messages.send";

    public static readonly string[] All =
    [
        LeadsView, LeadsCreate, LeadsEdit, LeadsDelete, LeadsAssign, LeadsConvert, LeadsImport,
        AccountsView, AccountsCreate, AccountsEdit, AccountsDelete,
        ContactsView, ContactsCreate, ContactsEdit, ContactsDelete, RelationshipsManage,
        DealsView, DealsCreate, DealsEdit, DealsDelete, DealsClose, PipelineManage,
        CallsView, CallsManage, TasksView, TasksManage, ActivitiesView,
        ReportsView, ReportsExport, SettingsManage, TeamManage, AuditView,
        TelefonchyView, TelefonchyManage,
        MessagesView, MessagesSend
    ];

    private static readonly string[] RepresentativePermissions =
    [
        LeadsView, LeadsCreate, LeadsEdit, LeadsConvert,
        AccountsView, AccountsCreate, AccountsEdit,
        ContactsView, ContactsCreate, ContactsEdit, RelationshipsManage,
        DealsView, DealsCreate, DealsEdit,
        CallsView, CallsManage, TasksView, TasksManage, ActivitiesView,
        ReportsView, TelefonchyView,
        MessagesView, MessagesSend
    ];

    private static readonly string[] ManagerPermissions =
    [
        .. RepresentativePermissions,
        LeadsDelete, LeadsAssign, LeadsImport,
        AccountsDelete, ContactsDelete,
        DealsDelete, DealsClose, PipelineManage,
        ReportsExport, TeamManage, TelefonchyManage
    ];

    public static IReadOnlyList<string> For(UserRole role) => role switch
    {
        UserRole.Administrator => All,
        UserRole.SalesManager => ManagerPermissions,
        _ => RepresentativePermissions
    };

    public static bool IsAllowed(UserRole role, string code) => For(role).Contains(code);

    /// <summary>
    /// Role defaults with the per-user overrides applied on top, returned in <see cref="All"/> order so the same
    /// user always produces an identical claim set. Both the access token and an API key are built from this.
    /// </summary>
    public static IReadOnlyList<string> Merge(UserRole role, IEnumerable<UserPermission> overrides)
    {
        var granted = new HashSet<string>(For(role), StringComparer.Ordinal);

        foreach (var row in overrides)
        {
            if (!All.Contains(row.Code, StringComparer.Ordinal)) continue;
            if (row.Granted) granted.Add(row.Code);
            else granted.Remove(row.Code);
        }

        return [.. All.Where(granted.Contains)];
    }
}

/// <summary>
/// Which rows a user may read or write. Representatives are limited to records
/// they own or take part in; managers add their team; administrators see all.
/// </summary>
public enum DataScope
{
    Own,
    Team,
    All
}

public static class DataScopes
{
    public static DataScope For(UserRole role) => role switch
    {
        UserRole.Administrator => DataScope.All,
        UserRole.SalesManager => DataScope.Team,
        _ => DataScope.Own
    };

    /// <summary>
    /// True when the user may touch a record owned by <paramref name="ownerId"/>.
    /// <paramref name="teamOwnerIds"/> is resolved by the caller: empty for Own scope,
    /// the manager's reports for Team scope, ignored for All.
    /// </summary>
    public static bool CanAccess(DataScope scope, Guid currentUserId, Guid? ownerId, IReadOnlyCollection<Guid> teamOwnerIds)
    {
        if (scope == DataScope.All) return true;
        if (ownerId == currentUserId) return true;
        return scope == DataScope.Team && ownerId is Guid id && teamOwnerIds.Contains(id);
    }
}
