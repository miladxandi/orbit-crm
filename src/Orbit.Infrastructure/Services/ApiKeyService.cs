using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Identity;
using Orbit.Infrastructure.Auth;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// Issues and retires the machine keys <see cref="ApiKeyHandler"/> accepts. The raw key exists in one response
/// only: the row keeps its SHA-256 fingerprint, so the list, the audit trail and a database copy never carry a
/// usable credential.
/// </summary>
public sealed class ApiKeyService(OrbitDbContext db, ICurrentUser currentUser, ApiKeyAuthenticator keys)
    : ServiceBase(db, currentUser), IApiKeyService
{
    private const int NameMax = 120;
    private const int KeyBytes = 32;
    private const int DisplayPrefixChars = 12;

    public async Task<IReadOnlyList<ApiKeyDto>> ListAsync(CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        var rows = await Db.ApiKeys.AsNoTracking().Include(k => k.User)
            .OrderByDescending(k => k.CreatedAtUtc)
            .ToListAsync(ct);

        return [.. rows.Select(r => Map(r, r.User))];
    }

    public async Task<CreatedApiKeyDto> CreateAsync(CreateApiKeyRequest request, string? ipAddress,
        CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        var name = RequireValue(request.Name, "نام کلید");
        if (name.Length > NameMax)
            throw new DomainRuleException($"نام کلید نباید بیشتر از {NameMax} نویسه باشد.");

        DateTime? expiresAtUtc = request.ExpiresInDays is { } days
            ? DateTime.UtcNow.AddDays(Math.Clamp(days, 1, 3650))
            : null;

        var owner = await Db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == ActorId, ct)
                    ?? throw new ForbiddenException("نشست کاربری فعال نیست.");

        var raw = ApiKeyAuthenticator.RawPrefix +
                  Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeyBytes))
                      .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var row = new ApiKey
        {
            UserId = owner.Id,
            Name = name,
            TokenHash = ApiKeyAuthenticator.Hash(raw),
            Prefix = raw[..DisplayPrefixChars],
            ExpiresAtUtc = expiresAtUtc,
            CreatedByIp = string.IsNullOrWhiteSpace(ipAddress) ? "unknown" : ipAddress.Trim()
        };

        Db.ApiKeys.Add(row);
        await Db.SaveChangesAsync(ct);

        return new CreatedApiKeyDto(Map(row, owner), raw);
    }

    public async Task RevokeAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        var row = await Db.ApiKeys.FirstOrDefaultAsync(k => k.Id == id, ct)
                  ?? throw new NotFoundException(nameof(ApiKey), id);

        if (row.RevokedAtUtc is not null) return;

        row.RevokedAtUtc = DateTime.UtcNow;
        row.UpdatedAtUtc = DateTime.UtcNow;
        row.UpdatedById = ActorId;
        await Db.SaveChangesAsync(ct);

        // The resolver caches a key for a minute; a revoked one must stop on the very next request.
        keys.Invalidate(row.TokenHash);
    }

    private static string RequireValue(string value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new DomainRuleException($"فیلد {field} الزامی است.");
        return value.Trim();
    }

    private static ApiKeyDto Map(ApiKey row, User? owner = null)
    {
        var now = DateTime.UtcNow;
        return new ApiKeyDto(row.Id, row.Name, row.Prefix, row.UserId, owner?.UserName ?? string.Empty,
            owner?.DisplayName ?? string.Empty, row.CreatedAtUtc, row.ExpiresAtUtc, row.LastUsedAtUtc,
            row.RevokedAtUtc, row.RevokedAtUtc is null && (row.ExpiresAtUtc is null || row.ExpiresAtUtc > now));
    }
}
