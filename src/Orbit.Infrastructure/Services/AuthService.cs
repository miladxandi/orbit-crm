using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Identity;
using Orbit.Infrastructure.Auth;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// Sign-in, token sessions and password changes. The password hash never leaves this class:
/// it is verified and rewritten, but no DTO carries it and nothing writes it to a log.
/// </summary>
public class AuthService(
    OrbitDbContext db,
    ICurrentUser currentUser,
    TokenService tokens,
    IDemoMode demo,
    IOptions<AuthOptions> options) : ServiceBase(db, currentUser), IAuthService
{
    /// <summary>One message for "no such user" and "wrong password", so accounts cannot be probed.</summary>
    private const string InvalidCredentials = "نام کاربری یا رمز عبور نادرست است.";

    private const string StaleSession = "این نشست دیگر معتبر نیست؛ لطفاً دوباره وارد شوید.";

    /// <summary>
    /// Only reachable when <c>IS_DEMO</c> is on but the database holds no active account to hand out. It is a
    /// deployment mistake, not something a visitor can fix, so it says who has to act.
    /// </summary>
    private const string DemoUnprepared = "این پایگاه داده برای نسخه نمایشی آماده نشده است؛ با مدیر سیستم تماس بگیرید.";

    private const int MinPasswordLength = 8;

    /// <summary>Entropy of a refresh token; only its SHA-256 fingerprint is stored.</summary>
    private const int RefreshTokenBytes = 64;

    /// <summary>A phone session is short and keeps itself alive through refresh rotation.</summary>
    private const int MobileAccessTokenMinutes = 60;

    // An unknown account is charged the same expensive hash as a known one, so response time
    // does not reveal which user names exist.
    private static readonly string DummyPasswordHash =
        new PasswordHasher<User>().HashPassword(new User(), Guid.NewGuid().ToString("N"));

    private readonly AuthOptions _options = options.Value;
    private readonly PasswordHasher<User> _hasher = new();
    private readonly IDemoMode _demo = demo;

    public async Task<LoginResponseDto> LoginAsync(LoginRequest request, string ipAddress,
        CancellationToken ct = default)
    {
        var identifier = (request.UserNameOrEmail ?? string.Empty).Trim().ToLowerInvariant();

        if (_demo.Enabled)
        {
            // A demo visitor has no credential to prove, so the form only picks a seat: a name that matches a
            // real account opens that account, anything else opens the role chosen on the login screen. The
            // session row is the single write a demo is allowed, and it is exempt in the save guard.
            var guest = await DemoUserAsync(request.DemoRole, identifier, ct)
                        ?? throw new ForbiddenException(DemoUnprepared);

            return await IssueSessionAsync(guest, ipAddress, AccessTokenMinutesFor(request.Client), null, ct);
        }

        if (identifier.Length == 0) throw new ForbiddenException(InvalidCredentials);

        // Comparison on both columns in one round trip; LOWER() keeps sign-in case insensitive
        // whatever collation the deployment uses, and the user table is small enough not to care.
        var user = await UsersWithPermissions()
            .FirstOrDefaultAsync(u => u.UserName.ToLower() == identifier || u.Email.ToLower() == identifier, ct);

        var verification = _hasher.VerifyHashedPassword(user ?? new User(),
            string.IsNullOrEmpty(user?.PasswordHash) ? DummyPasswordHash : user!.PasswordHash,
            request.Password);

        if (user is null || verification == PasswordVerificationResult.Failed)
            throw new ForbiddenException(InvalidCredentials);

        // Only somebody holding the real password is told the account is switched off.
        if (!user.IsActive)
            throw new ForbiddenException("این حساب غیرفعال است؛ با مدیر سیستم تماس بگیرید.");

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = _hasher.HashPassword(user, request.Password);
            await Db.SaveChangesAsync(ct);
        }

        return await IssueSessionAsync(user, ipAddress, AccessTokenMinutesFor(request.Client), null, ct);
    }

    /// <summary>
    /// The seat a demo visitor is given. Known accounts win over the role choice so that typing a teammate's
    /// name still shows that teammate's workspace, and the role decides the fallback: the three seeded seats
    /// deliberately own different slices of the data, which is the only way a visitor can see how scoping
    /// changes the same pages.
    /// </summary>
    private async Task<User?> DemoUserAsync(string? requestedRole, string identifier, CancellationToken ct)
    {
        if (identifier.Length > 0)
        {
            var named = await UsersWithPermissions()
                .FirstOrDefaultAsync(u => u.IsActive && (u.UserName.ToLower() == identifier ||
                                                         u.Email.ToLower() == identifier), ct);
            if (named is not null) return named;
        }

        var role = DemoSeatRole(requestedRole);
        return await UsersWithPermissions().FirstOrDefaultAsync(u => u.IsActive && u.Role == role, ct)
               ?? await UsersWithPermissions().FirstOrDefaultAsync(u => u.IsActive, ct);
    }

    /// <summary>What the login screen's role picker sends; anything unrecognised is the smallest seat.</summary>
    private static UserRole DemoSeatRole(string? requested) => requested?.Trim().ToLowerInvariant() switch
    {
        "administrator" or "admin" => UserRole.Administrator,
        "manager" or "salesmanager" or "sales-manager" => UserRole.SalesManager,
        _ => UserRole.SalesRepresentative
    };

    /// <summary>
    /// Hands out a new refresh token and retires the presented one. Rotation means a leaked token
    /// is discovered the moment its owner uses it again: the replay hits an already revoked row.
    /// </summary>
    public async Task<LoginResponseDto> RefreshAsync(string refreshToken, string ipAddress,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) throw new ForbiddenException(StaleSession);

        var hash = TokenService.HashToken(refreshToken);
        var presented = await Db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (presented is null) throw new ForbiddenException(StaleSession);

        if (presented.RevokedAtUtc is not null)
        {
            // A client discards the token it exchanged, so a revoked value coming back means it
            // was read somewhere. Burn every live session of that user and force a sign in.
            await Db.RefreshTokens
                .Where(t => t.UserId == presented.UserId && t.RevokedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow), ct);

            throw new ForbiddenException(StaleSession);
        }

        if (presented.ExpiresAtUtc <= DateTime.UtcNow) throw new ForbiddenException(StaleSession);

        // The user is re-read on every refresh, so a disabled account or a changed role stops
        // working before the old access token expires.
        var user = await UsersWithPermissions()
                       .FirstOrDefaultAsync(u => u.Id == presented.UserId && u.IsActive, ct)
                   ?? throw new ForbiddenException(StaleSession);

        return await IssueSessionAsync(user, ipAddress, AccessTokenMinutesFor(null), presented, ct);
    }

    public async Task LogoutAsync(string refreshToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return;

        var hash = TokenService.HashToken(refreshToken);

        // An unknown or already revoked token is a successful logout from the caller's point of
        // view; the client's session is over either way, so nothing is thrown.
        await Db.RefreshTokens
            .Where(t => t.TokenHash == hash && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow), ct);
    }

    public async Task<AuthUserDto> MeAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await UsersWithPermissions().FirstOrDefaultAsync(u => u.Id == userId, ct)
                   ?? throw new NotFoundException(nameof(User), userId);

        return ToDto(user, MergePermissions(user.Role, user.Permissions));
    }

    /// <summary>
    /// Nothing is secret here and nothing needs a session: the login screen asks before it decides whether a
    /// password field is worth filling in.
    /// </summary>
    public Task<AuthInfoDto> InfoAsync(CancellationToken ct = default)
        => Task.FromResult(new AuthInfoDto(_demo.Enabled, _demo.Enabled ? _demo.Notice : null));

    /// <summary>
    /// Self-service password change. Other devices lose their refresh tokens on purpose: the new
    /// password has to be typed again everywhere once the current access token runs out.
    /// </summary>
    public async Task ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct = default)
    {
        var user = await Db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct)
                   ?? throw new NotFoundException(nameof(User), userId);

        if (string.IsNullOrEmpty(user.PasswordHash) ||
            _hasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword) ==
            PasswordVerificationResult.Failed)
            throw new ForbiddenException(InvalidCredentials);

        var newPassword = request.NewPassword;
        if (string.IsNullOrEmpty(newPassword) || newPassword.Length < MinPasswordLength)
            throw new DomainRuleException($"رمز جدید باید حداقل {MinPasswordLength} نویسه باشد.");

        if (string.Equals(newPassword, request.CurrentPassword, StringComparison.Ordinal))
            throw new DomainRuleException("رمز جدید باید با رمز فعلی متفاوت باشد.");

        user.PasswordHash = _hasher.HashPassword(user, newPassword);

        // Loaded and revoked as tracked entities so the new hash and the token revocation land in
        // one transaction: a session is never killed by a change that then failed.
        var liveTokens = await Db.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAtUtc == null)
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        foreach (var token in liveTokens) token.RevokedAtUtc = now;

        await Db.SaveChangesAsync(ct);
    }

    private async Task<LoginResponseDto> IssueSessionAsync(User user, string ipAddress, int accessMinutes,
        RefreshToken? replaced, CancellationToken ct)
    {
        var permissions = MergePermissions(user.Role, user.Permissions);
        var access = tokens.CreateAccessToken(user, permissions, TimeSpan.FromMinutes(accessMinutes));

        // The window restarts on every rotation: an actively used desk session is never
        // interrupted, while an idle device drops out after RefreshTokenDays.
        var refreshExpiresAtUtc = DateTime.UtcNow.AddDays(_options.RefreshTokenDays);
        var rawRefreshToken = NewRawToken();

        Db.RefreshTokens.Add(NewRefreshToken(user.Id, rawRefreshToken, ipAddress, refreshExpiresAtUtc));

        if (replaced is not null)
        {
            var now = DateTime.UtcNow;
            replaced.RevokedAtUtc = now;
            replaced.ReplacedByTokenHash = TokenService.HashToken(rawRefreshToken);
        }

        await Db.SaveChangesAsync(ct);

        return new LoginResponseDto(ToDto(user, permissions), access.Token, access.ExpiresAtUtc,
            rawRefreshToken, refreshExpiresAtUtc);
    }

    private IQueryable<User> UsersWithPermissions() => Db.Users.Include(u => u.Permissions);

    private static RefreshToken NewRefreshToken(Guid userId, string rawToken, string ipAddress,
        DateTime expiresAtUtc) => new()
    {
        UserId = userId,
        TokenHash = TokenService.HashToken(rawToken),
        ExpiresAtUtc = expiresAtUtc,
        CreatedByIp = string.IsNullOrWhiteSpace(ipAddress) ? "unknown" : ipAddress.Trim()
    };

    /// <summary>base64url keeps the value safe to put in a JSON body and a cookie alike.</summary>
    private static string NewRawToken()
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(RefreshTokenBytes))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private int AccessTokenMinutesFor(string? client)
        => client?.Trim().ToLowerInvariant() is "mobile" or "maui" or "app"
            ? Math.Min(MobileAccessTokenMinutes, _options.AccessTokenMinutes)
            : _options.AccessTokenMinutes;

    /// <summary>
    /// Role defaults with the per-user overrides applied on top. One source of truth, shared with the API key
    /// handler, so a key can never carry a wider grant than the person it belongs to.
    /// </summary>
    private static IReadOnlyList<string> MergePermissions(UserRole role, IEnumerable<UserPermission> overrides)
        => Permissions.Merge(role, overrides);

    private static AuthUserDto ToDto(User user, IReadOnlyList<string> permissions)
        => new(user.Id, user.UserName, user.Email, user.DisplayName, user.Role, RoleLabel(user.Role),
            user.JobTitle, user.AvatarColor, user.TimeZoneId, user.Language, user.ManagerId, permissions,
            DataScopes.For(user.Role));

    /// <summary>The role name shown in the UI shell, next to the avatar.</summary>
    public static string RoleLabel(UserRole role) => role switch
    {
        UserRole.Administrator => "مدیر سیستم",
        UserRole.SalesManager => "مدیر فروش",
        _ => "کارشناس فروش"
    };
}
