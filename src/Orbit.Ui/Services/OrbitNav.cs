using Orbit.Application;
using Orbit.Application.Common;

namespace Orbit.Ui.Services;

public sealed record NavItem(string Key, string Href, string Icon, string? Permission = null)
{
    public string Label => OrbitLabels.NavSection(Key);

    /// <summary>The one-line form used by the phone's bottom tabs.</summary>
    public string ShortLabel => OrbitLabels.NavSectionShort(Key);
}

public sealed record NavGroup(string Title, IReadOnlyList<NavItem> Items);

/// <summary>
/// The whole navigation in one place: labels come from the Persian vocabulary, visibility comes from
/// the caller's permissions, and the phone shell reuses the first four entries as its bottom tabs.
/// </summary>
public static class OrbitNav
{
    public static readonly NavItem Dashboard = new("dashboard", "/", "dashboard", null);

    public static readonly IReadOnlyList<NavGroup> Groups =
    [
        new("فروش",
        [
            Dashboard,
            new("leads", "/leads", "leads", Permissions.LeadsView),
            new("customers", "/customers", "customers", Permissions.AccountsView),
            new("contacts", "/contacts", "contacts", Permissions.ContactsView),
            new("deals", "/deals", "deals", Permissions.DealsView),
            new("pipeline", "/pipeline", "pipeline", Permissions.DealsView)
        ]),
        new("کار روزانه",
        [
            new("calls", "/calls", "calls", Permissions.CallsView),
            new("telefonchy", "/telefonchy", "telefonchy", Permissions.TelefonchyView),
            new("tasks", "/tasks", "tasks", Permissions.TasksView),
            new("activities", "/activities", "activities", Permissions.ActivitiesView)
        ]),
        new("مدیریت",
        [
            new("reports", "/reports", "reports", Permissions.ReportsView),
            new("team", "/team", "team", Permissions.TeamManage),
            new("settings", "/settings", "settings", Permissions.SettingsManage)
        ])
    ];

    /// <summary>Bottom tabs for phones: the four screens used with one hand on the go.</summary>
    private static readonly string[] _bottomKeys = ["dashboard", "leads", "calls", "tasks"];

    public static readonly IReadOnlyList<NavItem> Bottom = _bottomKeys
        .Select(key => Groups.SelectMany(g => g.Items).First(i => i.Key == key))
        .ToList();

    public static bool IsVisible(NavItem item, ICurrentUser user)
        => item.Permission is null || user.Has(item.Permission);

    public static List<NavGroup> For(ICurrentUser user)
        => Groups.Select(g => new NavGroup(g.Title, g.Items.Where(i => IsVisible(i, user)).ToList()))
            .Where(g => g.Items.Count > 0)
            .ToList();

    /// <summary>Matches the current path to a nav key so the active item lights up.</summary>
    public static string? ActiveKey(string path, IReadOnlyList<NavItem> items)
    {
        var clean = "/" + path.Trim('/').Split('?')[0].Split('#')[0];

        // The root is only active on the exact dashboard path; everything else matches its prefix.
        if (clean == "/") return Dashboard.Key;

        return items
            .Where(i => i.Href != "/" && (clean == i.Href || clean.StartsWith(i.Href + "/", StringComparison.Ordinal)))
            .OrderByDescending(i => i.Href.Length)
            .Select(i => i.Key)
            .FirstOrDefault();
    }
}
