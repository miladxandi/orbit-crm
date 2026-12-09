using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Services;

/// <summary>What Orbit managed to tie a phone number to.</summary>
public sealed record TelefonchyMatchResult(TelefonchyMatchState State, Guid? ContactId, Guid? AccountId,
    Guid? LeadId, Guid? OpportunityId, Guid? OwnerId);

/// <summary>
/// Turns a phone number coming off the wire into CRM records. Orbit stores numbers the way a person typed
/// them, so matching compares normalised national forms rather than raw text, and a masked or obviously
/// partial number is refused instead of guessed.
/// </summary>
public class TelefonchyMatcher(OrbitDbContext db)
{
    /// <summary>
    /// Persian and Arabic-Indic digits appear in hand-entered numbers, and the provider writes landlines
    /// with and without the trunk prefix.
    /// </summary>
    public static string? Digits(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var kept = new char[raw.Length];
        var length = 0;

        foreach (var ch in raw)
        {
            var digit = ch switch
            {
                >= '0' and <= '9' => ch - '0',
                >= '۰' and <= '۹' => ch - '۰',
                >= '٠' and <= '٩' => ch - '٠',
                _ => -1
            };

            if (digit < 0) continue;
            kept[length++] = (char)('0' + digit);
        }

        return length == 0 ? null : new string(kept, 0, length);
    }

    /// <summary>
    /// National form without a country or trunk prefix: 09123456789 and +989123456789 and 00982112345678
    /// all reduce to the same comparable string. Null when the input cannot be a complete number.
    /// </summary>
    public static string? National(string? raw)
    {
        // A masked number is not a number: the provider's own CDR sample prints 09*****5674.
        if (string.IsNullOrWhiteSpace(raw) || raw.Contains('*') || raw.Contains('×')) return null;

        var digits = Digits(raw);
        if (digits is null) return null;

        if (digits.StartsWith("0098", StringComparison.Ordinal)) digits = digits[4..];
        else if (digits.StartsWith("98", StringComparison.Ordinal) && digits.Length >= 12) digits = digits[2..];
        else if (digits.StartsWith("0", StringComparison.Ordinal) && digits.Length is >= 10 and <= 12)
            digits = digits[1..];

        // 10 digits is a mobile (9xxxxxxxxx) or a landline without the 0 (21xxxxxxxx); shorter is partial.
        return digits.Length >= 8 ? digits : null;
    }

    public static bool LooksMasked(string? raw) => !string.IsNullOrWhiteSpace(raw) && raw.Contains('*');

    public async Task<TelefonchyMatchResult> MatchAsync(string? number, string? extenNumber, CancellationToken ct)
    {
        var owner = extenNumber is null
            ? null
            : await db.TelefonchyExtensions.Where(x => x.Number == extenNumber && x.UserId != null)
                .Select(x => x.UserId).FirstOrDefaultAsync(ct);

        var national = National(number);
        if (national is null)
            return owner is { } mapped
                ? new TelefonchyMatchResult(TelefonchyMatchState.MatchedByExtension, null, null, null, null, mapped)
                : new TelefonchyMatchResult(TelefonchyMatchState.Unmatched, null, null, null, null, null);

        var contact = await ContactAsync(national, ct);
        if (contact is not null)
        {
            var accountId = await db.Relationships
                .Where(r => r.ContactId == contact.Id && r.Status == RelationshipStatus.Active)
                .OrderByDescending(r => r.IsPrimaryContact)
                .Select(r => (Guid?)r.AccountId).FirstOrDefaultAsync(ct);

            return new TelefonchyMatchResult(TelefonchyMatchState.MatchedByPhone, contact.Id, accountId, null, null,
                accountId is null ? contact.OwnerId : owner ?? contact.OwnerId);
        }

        var lead = await db.Leads.Where(l => l.Phone != null && l.Phone.EndsWith(national))
            .OrderByDescending(l => l.CreatedAtUtc)
            .Select(l => new { l.Id, l.OwnerId, l.AccountId })
            .FirstOrDefaultAsync(ct);

        if (lead is not null)
            return new TelefonchyMatchResult(TelefonchyMatchState.MatchedByPhone, null, lead.AccountId, lead.Id,
                null, owner ?? lead.OwnerId);

        var account = await db.Accounts.Where(a => a.Phone != null && a.Phone.EndsWith(national))
            .OrderByDescending(a => a.UpdatedAtUtc ?? a.CreatedAtUtc)
            .Select(a => new { a.Id, a.OwnerId })
            .FirstOrDefaultAsync(ct);

        if (account is not null)
            return new TelefonchyMatchResult(TelefonchyMatchState.MatchedByPhone, null, account.Id, null, null,
                owner ?? account.OwnerId);

        return owner is { } still
            ? new TelefonchyMatchResult(TelefonchyMatchState.MatchedByExtension, null, null, null, null, still)
            : new TelefonchyMatchResult(TelefonchyMatchState.Unmatched, null, null, null, null, null);
    }

    /// <summary>
    /// A stored number can be "0912-345 67 89" or "+98 912 345 6789", so the suffix test is only a
    /// candidate filter; the decision is made on normalised digits.
    /// </summary>
    private async Task<Contact?> ContactAsync(string national, CancellationToken ct)
    {
        var suffix = national.Length > 7 ? national[^7..] : national;

        var candidates = await db.Contacts
            .Where(c => (c.Phone ?? string.Empty).EndsWith(suffix) || (c.Mobile ?? string.Empty).EndsWith(suffix))
            .OrderByDescending(c => c.CreatedAtUtc)
            .Take(20)
            .ToListAsync(ct);

        return candidates.FirstOrDefault(c =>
            string.Equals(National(c.Phone), national, StringComparison.Ordinal) ||
            string.Equals(National(c.Mobile), national, StringComparison.Ordinal));
    }

    /// <summary>Stable short digest of a payload, used to collapse a redelivered webhook without swallowing a real second event.</summary>
    public static string PayloadHash(string payloadJson)
    {
        var compact = new StringBuilder(payloadJson.Length);
        foreach (var ch in payloadJson)
        {
            if (char.IsWhiteSpace(ch)) continue;
            compact.Append(ch);
        }

        var bytes = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(compact.ToString()));
        return Convert.ToHexString(bytes, 0, 8).ToLowerInvariant();
    }

    /// <summary>Jalali digits inside a provider string still parse; the wire never sends them, hand entry does.</summary>
    public static string? Latinize(string? raw) => raw is null ? null : Digits(raw);

    public static int ParseInt(string? raw)
        => int.TryParse(Latinize(raw), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
}
