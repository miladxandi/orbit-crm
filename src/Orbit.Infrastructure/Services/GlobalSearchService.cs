using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// The ⌘K palette: one query across customers, people, leads and deals.
/// </summary>
public class GlobalSearchService(OrbitDbContext db, ICurrentUser currentUser)
    : ServiceBase(db, currentUser), IGlobalSearchService
{
    // The palette must always answer, so a missing module permission hides that section
    // instead of failing the whole request.
    public async Task<GlobalSearchDto> SearchAsync(string query, int take = 5, CancellationToken ct = default)
    {
        var term = (query ?? string.Empty).Trim();
        if (term.Length == 0) return new GlobalSearchDto(string.Empty, [], [], [], [], 0);

        var limit = Math.Clamp(take, 1, 25);

        var accounts = await AccountsAsync(term, limit, ct);
        var contacts = await ContactsAsync(term, limit, ct);
        var leads = await LeadsAsync(term, limit, ct);
        var deals = await DealsAsync(term, limit, ct);

        return new GlobalSearchDto(term, accounts, contacts, leads, deals,
            accounts.Count + contacts.Count + leads.Count + deals.Count);
    }

    private async Task<IReadOnlyList<SearchHitDto>> AccountsAsync(string term, int limit, CancellationToken ct)
    {
        if (!Current.Has(Permissions.AccountsView)) return [];

        var rows = await Search(Scoped(Db.Accounts), term, a => a.Name, a => a.Website, a => a.Email, a => a.Industry)
            .OrderBy(a => a.Name)
            .Select(a => new { a.Id, a.Name, a.Industry, a.City, a.Website })
            .Take(limit).ToListAsync(ct);

        return rows.Select(a => new SearchHitDto("company", a.Name, Join(a.Industry, a.City) ?? "",
            a.Website, a.Id, $"/customers/{a.Id}")).ToList();
    }

    private async Task<IReadOnlyList<SearchHitDto>> ContactsAsync(string term, int limit, CancellationToken ct)
    {
        if (!Current.Has(Permissions.ContactsView)) return [];

        var rows = await Search(Scoped(Db.Contacts), term,
                c => c.FirstName + " " + c.LastName, c => c.Email, c => c.Phone, c => c.Mobile)
            .OrderBy(c => c.LastName).ThenBy(c => c.FirstName)
            .Select(c => new
            {
                c.Id,
                c.FirstName,
                c.LastName,
                c.Email,
                c.Phone,
                // The current employer and role come from the active relationship, primary contact first.
                Company = c.Relationships.Where(r => r.Status == RelationshipStatus.Active)
                    .OrderByDescending(r => r.IsPrimaryContact)
                    .Select(r => r.Account!.Name + " · " + r.JobTitle)
                    .FirstOrDefault()
            })
            .Take(limit).ToListAsync(ct);

        return rows.Select(c => new SearchHitDto("person", $"{c.FirstName} {c.LastName}".Trim(),
            Join(c.Email, c.Phone) ?? "", c.Company, c.Id, $"/contacts/{c.Id}")).ToList();
    }

    private async Task<IReadOnlyList<SearchHitDto>> LeadsAsync(string term, int limit, CancellationToken ct)
    {
        if (!Current.Has(Permissions.LeadsView)) return [];

        var rows = await Search(Scoped(Db.Leads), term, l => l.FullName, l => l.CompanyName, l => l.Email)
            .OrderByDescending(l => l.CreatedAtUtc)
            .Select(l => new
            {
                l.Id,
                l.FullName,
                l.CompanyName,
                l.JobTitle,
                l.Email,
                Source = l.LeadSource != null ? l.LeadSource.Name : null,
                l.Status
            })
            .Take(limit).ToListAsync(ct);

        return rows.Select(l => new SearchHitDto("lead", l.FullName,
            Join(l.CompanyName, l.JobTitle, l.Email) ?? string.Empty, Join(l.Source, l.Status.ToString()), l.Id,
            $"/leads/{l.Id}")).ToList();
    }

    private async Task<IReadOnlyList<SearchHitDto>> DealsAsync(string term, int limit, CancellationToken ct)
    {
        if (!Current.Has(Permissions.DealsView)) return [];

        var rows = await Search(Scoped(Db.Opportunities), term, o => o.Title, o => o.Description)
            .OrderByDescending(o => o.CreatedAtUtc)
            .Select(o => new
            {
                o.Id,
                o.Title,
                o.Amount,
                o.CurrencyCode,
                Owner = o.Owner != null ? o.Owner.DisplayName : null,
                Stage = o.Stage != null ? o.Stage.Name : null,
                Company = o.Account != null ? o.Account.Name : null
            })
            .Take(limit).ToListAsync(ct);

        return rows.Select(o => new SearchHitDto("opportunity", o.Title ?? "—", o.Owner ?? "",
            // Raw amount plus code keeps the line locale-neutral; the UI formats it.
            Join(Amount(o.Amount, o.CurrencyCode), o.Stage, o.Company), o.Id, $"/deals/{o.Id}")).ToList();
    }

    private static string Amount(decimal amount, string currencyCode)
        => $"{amount.ToString("N0", CultureInfo.InvariantCulture)} {currencyCode}";

    private static string? Join(params string?[] parts)
    {
        var kept = parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()).ToArray();
        return kept.Length == 0 ? null : string.Join(" · ", kept);
    }
}
