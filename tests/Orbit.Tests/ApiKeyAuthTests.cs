using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Identity;
using Orbit.Infrastructure.Auth;
using Xunit;

namespace Orbit.Tests;

/// <summary>
/// Machine keys: what a key lets a caller do, and what must never be true. The handler that reads the header
/// lives in the web host, so these tests cover the half that decides access — the resolver that turns a raw
/// key into a claim set, and the service that issues and retires keys. The claim set is the whole contract:
/// every policy, permission check and data scope in the product is built from it.
/// </summary>
public sealed class ApiKeyAuthTests : IAsyncLifetime
{
    private readonly CrmHarness _h = new();

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    /// <summary>A raw key in the shape the service hands out: prefix plus enough entropy to hash.</summary>
    private static string Raw(string tag) => ApiKeyAuthenticator.RawPrefix + tag.PadRight(40, 'x');

    private static List<string> PermissionsOf(ClaimsPrincipal principal)
        => principal.FindAll(TokenService.PermissionClaim).Select(c => c.Value).ToList();

    // ---------------------------------------------------------------- happy path

    [Fact]
    public async Task A_key_signs_in_as_the_person_who_created_it()
    {
        var created = await _h.ApiKeys(_h.As("admin"))
            .CreateAsync(new CreateApiKeyRequest { Name = "همگام‌ساز" }, "203.0.113.7");

        var principal = await _h.Keys().ResolveAsync(created.RawKey);

        Assert.NotNull(principal);
        Assert.True(principal!.Identity!.IsAuthenticated);
        Assert.Equal(ApiKeyAuthenticator.Scheme, principal.Identity!.AuthenticationType);
        Assert.Equal(_h.AdminId.ToString(), principal.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.Equal("admin", principal.FindFirstValue(ClaimTypes.Name));
        Assert.Equal(UserRole.Administrator.ToString(), principal.FindFirstValue(ClaimTypes.Role));
        Assert.Equal(created.Key.Id.ToString(), principal.FindFirstValue(ApiKeyAuthenticator.KeyIdClaim));
        Assert.Contains(Permissions.SettingsManage, PermissionsOf(principal));
    }

    [Fact]
    public async Task A_key_carries_the_owners_overrides_and_no_more()
    {
        // The whole point of the override table: a key must not widen what its owner may do, and must not
        // quietly drop what they were given by hand.
        _h.Db.UserPermissions.Add(new UserPermission
        {
            UserId = _h.RepId,
            Code = Permissions.LeadsDelete,
            Granted = true
        });
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        var (_, raw) = await _h.SeedKeyAsync(_h.RepId, Raw("rep"));
        var principal = await _h.Keys().ResolveAsync(raw);

        Assert.NotNull(principal);
        var granted = PermissionsOf(principal!);

        Assert.Contains(Permissions.LeadsDelete, granted);
        Assert.DoesNotContain(Permissions.SettingsManage, granted);
        Assert.Equal(UserRole.SalesRepresentative.ToString(), principal!.FindFirstValue(ClaimTypes.Role));
        Assert.Equal(DataScope.Own, DataScopes.For(UserRole.SalesRepresentative));

        var owner = await _h.Db.Users.Include(u => u.Permissions).AsNoTracking()
            .SingleAsync(u => u.Id == _h.RepId, CancellationToken.None);
        Assert.Equal(Permissions.Merge(owner.Role, owner.Permissions), granted);
    }

    [Fact]
    public async Task Only_the_fingerprint_of_a_key_is_stored()
    {
        var created = await _h.ApiKeys(_h.As("admin"))
            .CreateAsync(new CreateApiKeyRequest { Name = "وب‌سایت" }, null);

        var row = await _h.Db.ApiKeys.AsNoTracking().SingleAsync(k => k.Id == created.Key.Id,
            CancellationToken.None);

        Assert.Equal(ApiKeyAuthenticator.Hash(created.RawKey), row.TokenHash);
        Assert.NotEqual(created.RawKey, row.TokenHash);
        Assert.False(row.TokenHash.Contains(created.RawKey, StringComparison.Ordinal));
        Assert.Equal(created.RawKey[..12], row.Prefix);
        Assert.Equal("unknown", row.CreatedByIp);

        // Nothing in the table, read as text, replays as a credential.
        var anyLeak = await _h.Db.ApiKeys.AsNoTracking()
            .AnyAsync(k => k.TokenHash == created.RawKey || k.Prefix == created.RawKey, CancellationToken.None);
        Assert.False(anyLeak);
    }

    [Fact]
    public async Task The_list_shows_a_key_without_showing_it()
    {
        var created = await _h.ApiKeys(_h.As("admin"))
            .CreateAsync(new CreateApiKeyRequest { Name = "گزارش‌گیر" }, "198.51.100.9");

        var listed = Assert.Single(await _h.ApiKeys(_h.As("admin")).ListAsync());

        Assert.Equal(created.Key.Id, listed.Id);
        Assert.Equal(created.Key.Prefix, listed.Prefix);
        Assert.Equal(created.RawKey[..12], listed.Prefix);
        Assert.Equal("admin", listed.UserName);
        Assert.Equal("مدیر سیستم", listed.OwnerName);
        Assert.True(listed.IsActive);
        Assert.DoesNotContain(created.RawKey, listed.Name);
        Assert.DoesNotContain(created.RawKey, listed.Prefix);
    }

    // ---------------------------------------------------------------- refusals

    [Fact]
    public async Task A_revoked_key_stops_on_the_next_request()
    {
        var keys = _h.ApiKeys(_h.As("admin"));
        var created = await keys.CreateAsync(new CreateApiKeyRequest { Name = "موقت" }, null);

        // Warm the resolver first: a cached grant is exactly what a revocation must defeat.
        Assert.NotNull(await _h.Keys().ResolveAsync(created.RawKey));

        await keys.RevokeAsync(created.Key.Id);

        Assert.Null(await _h.Keys().ResolveAsync(created.RawKey));

        var row = await _h.Db.ApiKeys.AsNoTracking().SingleAsync(k => k.Id == created.Key.Id,
            CancellationToken.None);
        Assert.NotNull(row.RevokedAtUtc);
        Assert.False(row.IsValid);
    }

    [Fact]
    public async Task An_expired_key_is_refused_and_a_future_dated_one_is_not()
    {
        var past = await _h.SeedKeyAsync(_h.AdminId, Raw("past"),
            expiresAtUtc: DateTime.UtcNow.AddMinutes(-1));
        var open = await _h.SeedKeyAsync(_h.AdminId, Raw("future"),
            expiresAtUtc: DateTime.UtcNow.AddDays(3));
        var gone = await _h.SeedKeyAsync(_h.AdminId, Raw("gone"), revokedAtUtc: DateTime.UtcNow.AddDays(-2));

        Assert.Null(await _h.Keys().ResolveAsync(past.Raw));
        Assert.Null(await _h.Keys().ResolveAsync(gone.Raw));
        Assert.NotNull(await _h.Keys().ResolveAsync(open.Raw));

        // The service computes the same verdict the resolver reached, so the list cannot contradict the gate.
        var listed = await _h.ApiKeys(_h.As("admin")).ListAsync();
        Assert.Equal(3, listed.Count);
        Assert.Equal(2, listed.Count(k => !k.IsActive));
        Assert.NotNull(listed.Single(k => k.IsActive).ExpiresAtUtc);
    }

    [Fact]
    public async Task A_key_whose_owner_was_disabled_is_refused()
    {
        var (_, raw) = await _h.SeedKeyAsync(_h.RepId, Raw("owner"));

        var user = await _h.Db.Users.SingleAsync(u => u.Id == _h.RepId, CancellationToken.None);
        user.IsActive = false;
        await _h.Db.SaveChangesAsync(CancellationToken.None);

        Assert.Null(await _h.Keys().ResolveAsync(raw));
    }

    [Fact]
    public async Task Values_that_are_not_keys_are_answered_with_no_identity()
    {
        var keys = _h.Keys();

        Assert.Null(await keys.ResolveAsync(null));
        Assert.Null(await keys.ResolveAsync(""));
        Assert.Null(await keys.ResolveAsync("   "));
        Assert.Null(await keys.ResolveAsync("orbit_short"));
        Assert.Null(await keys.ResolveAsync(Raw("unknown").ToUpperInvariant()));
        Assert.Null(await keys.ResolveAsync("eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9." + Raw("jwt")));

        // A value that looks like a key but was never issued resolves to nothing, not to an error.
        Assert.Null(await keys.ResolveAsync(Raw("never-issued")));
    }

    [Fact]
    public async Task Both_transports_are_read_and_a_bearer_json_token_is_not()
    {
        var raw = Raw("header");

        Assert.Equal(raw, ApiKeyAuthenticator.ReadFrom(raw, null));
        Assert.Equal(raw, ApiKeyAuthenticator.ReadFrom(null, $"Bearer {raw}"));
        Assert.Equal(raw, ApiKeyAuthenticator.ReadFrom(null, $"bearer {raw} "));

        // The JWT of a desk session keeps its own scheme; the key handler must not claim it.
        Assert.Null(ApiKeyAuthenticator.ReadFrom(null, "Bearer eyJhbGciOiJIUzI1NiJ9.payload.signature"));
        Assert.Null(ApiKeyAuthenticator.ReadFrom(null, null));
        Assert.Null(ApiKeyAuthenticator.ReadFrom("orbit_too_short", null));
    }

    // ---------------------------------------------------------------- the service

    [Fact]
    public async Task Only_somebody_who_manages_settings_makes_a_key()
    {
        await Assert.ThrowsAsync<ForbiddenException>(() => _h.ApiKeys(_h.As("jamie.rivera"))
            .CreateAsync(new CreateApiKeyRequest { Name = "قفل‌شکسته" }, null));

        await Assert.ThrowsAsync<ForbiddenException>(() => _h.ApiKeys(_h.As("jamie.rivera")).ListAsync());
        await Assert.ThrowsAsync<ForbiddenException>(() => _h.ApiKeys(_h.As("jamie.rivera"))
            .RevokeAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task A_key_needs_a_name_and_its_lifetime_is_clamped()
    {
        var keys = _h.ApiKeys(_h.As("admin"));

        await Assert.ThrowsAsync<DomainRuleException>(() =>
            keys.CreateAsync(new CreateApiKeyRequest { Name = "   " }, null));

        var shortOne = await keys.CreateAsync(new CreateApiKeyRequest { Name = "یک‌روزه", ExpiresInDays = -40 }, null);
        var longOne = await keys.CreateAsync(new CreateApiKeyRequest { Name = "نامحدود", ExpiresInDays = 9999 }, null);

        Assert.InRange(shortOne.Key.ExpiresAtUtc!.Value,
            DateTime.UtcNow.AddDays(0.9), DateTime.UtcNow.AddDays(1.1));
        Assert.InRange(longOne.Key.ExpiresAtUtc!.Value,
            DateTime.UtcNow.AddDays(3649), DateTime.UtcNow.AddDays(3651));

        var open = await keys.CreateAsync(new CreateApiKeyRequest { Name = "بدون تاریخ" }, null);
        Assert.Null(open.Key.ExpiresAtUtc);
    }

    [Fact]
    public async Task Revoking_is_idempotent_and_an_unknown_key_is_not_found()
    {
        var keys = _h.ApiKeys(_h.As("admin"));
        var created = await keys.CreateAsync(new CreateApiKeyRequest { Name = "دوبار" }, null);

        await keys.RevokeAsync(created.Key.Id);
        await keys.RevokeAsync(created.Key.Id);

        await Assert.ThrowsAsync<NotFoundException>(() => keys.RevokeAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task A_key_is_stamped_when_used_and_not_again_within_the_minute()
    {
        var created = await _h.ApiKeys(_h.As("admin"))
            .CreateAsync(new CreateApiKeyRequest { Name = "بازدید" }, null);

        Assert.Equal(default, created.Key.LastUsedAtUtc);

        await _h.Keys().ResolveAsync(created.RawKey);
        var first = await UsedAtAsync(created.Key.Id);

        // The cache hides the second read; forcing it re-reads the row, which is where the stamp would move.
        _h.Keys().Invalidate(ApiKeyAuthenticator.Hash(created.RawKey));
        await _h.Keys().ResolveAsync(created.RawKey);
        var second = await UsedAtAsync(created.Key.Id);

        Assert.InRange(first, DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow.AddMinutes(2));
        Assert.Equal(first, second);

        // Push the stamp outside the window and the next use refreshes it.
        await _h.Db.ApiKeys.Where(k => k.Id == created.Key.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedAtUtc, DateTime.UtcNow.AddMinutes(-5)),
                CancellationToken.None);

        _h.Keys().Invalidate(ApiKeyAuthenticator.Hash(created.RawKey));
        await _h.Keys().ResolveAsync(created.RawKey);

        Assert.True(await UsedAtAsync(created.Key.Id) > second);
    }

    private async Task<DateTime> UsedAtAsync(Guid keyId)
        => await _h.Db.ApiKeys.AsNoTracking().Where(k => k.Id == keyId)
            .Select(k => k.LastUsedAtUtc).SingleAsync(CancellationToken.None);
}
