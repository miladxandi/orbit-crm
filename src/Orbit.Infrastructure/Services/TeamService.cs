using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Identity;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// Workspace members: who is on the team, what they may do, and the change trail behind it.
/// </summary>
public class TeamService(OrbitDbContext db, ICurrentUser currentUser, IMoneyConverter money)
    : ServiceBase(db, currentUser), ITeamService
{
    private static readonly PasswordHasher<User> Hasher = new();

    public async Task<IReadOnlyList<TeamMemberDto>> ListAsync(bool includeInactive = false,
        CancellationToken ct = default)
    {
        // Every assignee picker needs the roster, so any signed-in user may read it;
        // deactivated accounts stay visible to team managers only.
        var showInactive = includeInactive && Current.Has(Permissions.TeamManage);

        var users = await Db.Users.AsNoTracking().Include(u => u.Manager)
            .Where(u => showInactive || u.IsActive)
            .OrderByDescending(u => u.Role).ThenBy(u => u.DisplayName)
            .ToListAsync(ct);

        var openDeals = await Scoped(Db.Opportunities).Where(o => o.Status == OpportunityStatus.Open)
            .Select(o => new { o.OwnerId, o.Amount, o.CurrencyCode }).ToListAsync(ct);
        var stats = openDeals.GroupBy(o => o.OwnerId).ToDictionary(
            g => g.Key,
            g => (Count: g.Count(), Value: g.Sum(o => money.ToDefault(o.Amount, o.CurrencyCode))));

        return users.Select(u =>
        {
            var (count, value) = stats.GetValueOrDefault(u.Id);
            return new TeamMemberDto(u.Id, u.UserName, u.Email, u.DisplayName, u.Role, RoleLabel(u.Role), u.JobTitle,
                u.PhoneNumber, u.IsActive, u.AvatarColor, u.ManagerId, u.Manager?.DisplayName, count,
                Math.Round(value, 2, MidpointRounding.AwayFromZero));
        }).ToList();
    }

    public async Task<TeamMemberDto> CreateAsync(UpsertTeamMemberRequest request, CancellationToken ct = default)
    {
        Require(Permissions.TeamManage);

        var userName = RequireValue(request.UserName, "نام کاربری");
        var email = RequireValue(request.Email, "ایمیل").ToLowerInvariant();
        var displayName = RequireValue(request.DisplayName, "نام نمایشی");
        var role = RequireRole(request.Role);

        if (string.IsNullOrWhiteSpace(request.Password))
            throw new DomainRuleException("برای افزودن عضو تیم رمز عبور الزامی است.");

        await EnsureUniqueAsync(userName, email, exceptId: null, ct);
        await EnsureManagerAsync(request.ManagerId, selfId: Guid.Empty, ct);

        var user = new User
        {
            UserName = userName,
            Email = email,
            DisplayName = displayName,
            Role = role,
            JobTitle = Clean(request.JobTitle),
            PhoneNumber = Clean(request.PhoneNumber),
            ManagerId = request.ManagerId,
            IsActive = request.IsActive,
            PasswordHash = string.Empty
        };
        user.PasswordHash = Hasher.HashPassword(user, request.Password);

        Db.Users.Add(user);
        await Db.SaveChangesAsync(ct);
        return await MapAsync(user, ct);
    }

    public async Task<TeamMemberDto> UpdateAsync(Guid id, UpsertTeamMemberRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.TeamManage);
        var user = await Db.Users.FirstOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw new NotFoundException(nameof(User), id);

        var userName = RequireValue(request.UserName, "نام کاربری");
        var email = RequireValue(request.Email, "ایمیل").ToLowerInvariant();
        var displayName = RequireValue(request.DisplayName, "نام نمایشی");
        var role = RequireRole(request.Role);

        await EnsureUniqueAsync(userName, email, exceptId: id, ct);
        await EnsureManagerAsync(request.ManagerId, id, ct);

        if (user.Id == ActorId && !request.IsActive)
            throw new DomainRuleException("حساب خود را نمی‌توانید غیرفعال کنید.");

        var losesAdmin = user.Role == UserRole.Administrator &&
                         (role != UserRole.Administrator || !request.IsActive);
        if (losesAdmin && await OtherAdministratorCountAsync(id, ct) == 0)
            throw new DomainRuleException(
                $"{user.DisplayName} آخرین مدیر سیستم فعال است؛ پیش از تغییر این حساب، شخص دیگری را به مدیر سیستم ارتقا دهید.");

        user.UserName = userName;
        user.Email = email;
        user.DisplayName = displayName;
        user.Role = role;
        user.JobTitle = Clean(request.JobTitle);
        user.PhoneNumber = Clean(request.PhoneNumber);
        user.ManagerId = request.ManagerId;
        user.IsActive = request.IsActive;
        // A blank password means "leave the credentials alone", never "clear them".
        if (!string.IsNullOrWhiteSpace(request.Password)) user.PasswordHash = Hasher.HashPassword(user, request.Password);

        await Db.SaveChangesAsync(ct);
        return await MapAsync(user, ct);
    }

    public async Task<TeamMemberDto> SetRoleAsync(Guid id, UserRole role, CancellationToken ct = default)
    {
        Require(Permissions.TeamManage);
        var user = await Db.Users.FirstOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw new NotFoundException(nameof(User), id);
        RequireRole(role);

        if (user.Id == ActorId)
            throw new DomainRuleException("نقش خود را نمی‌توانید تغییر دهید؛ از مدیر دیگری بخواهید.");

        if (user.Role == UserRole.Administrator && role != UserRole.Administrator &&
            await OtherAdministratorCountAsync(id, ct) == 0)
            throw new DomainRuleException(
                $"{user.DisplayName} آخرین مدیر سیستم فعال است؛ پیش از تغییر نقش او، شخص دیگری را به مدیر سیستم ارتقا دهید.");

        user.Role = role;
        await Db.SaveChangesAsync(ct);
        return await MapAsync(user, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.TeamManage);
        var user = await Db.Users.FirstOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw new NotFoundException(nameof(User), id);

        if (user.Id == ActorId)
            throw new DomainRuleException("حساب خود را نمی‌توانید حذف کنید.");

        if (user.Role == UserRole.Administrator && user.IsActive && await OtherAdministratorCountAsync(id, ct) == 0)
            throw new DomainRuleException(
                $"{user.DisplayName} آخرین مدیر سیستم فعال است؛ پیش از حذف او، شخص دیگری را به مدیر سیستم ارتقا دهید.");

        // Ownership deliberately stays where it is: history must not silently move to somebody else.
        Db.Users.Remove(user);
        await Db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<AuditLogDto>> AuditAsync(AuditLogFilters filters, CancellationToken ct = default)
    {
        Require(Permissions.AuditView);

        var query = Db.AuditLogs.AsNoTracking();
        if (filters.EntityType is { Length: > 0 } entityType)
            query = query.Where(a => a.EntityType == entityType);
        if (filters.EntityId is { } entityId) query = query.Where(a => a.EntityId == entityId);
        if (filters.UserId is { } userId) query = query.Where(a => a.UserId == userId);
        if (filters.FromUtc is { } from) query = query.Where(a => a.CreatedAtUtc >= from);
        if (filters.ToUtc is { } to) query = query.Where(a => a.CreatedAtUtc <= to);
        query = Search(query, filters.Q, a => a.UserName, a => a.Action, a => a.EntityType);

        var size = Math.Clamp(filters.PageSize, 1, ListQuery.MaxPageSize);
        var page = Math.Max(filters.Page, 1);

        return await query.OrderByDescending(a => a.CreatedAtUtc).ThenByDescending(a => a.Id)
            .Skip((page - 1) * size).Take(size)
            .Select(a => new AuditLogDto(a.Id, a.UserName, a.Action, a.EntityType, a.EntityId, a.ChangesJson,
                a.IpAddress, a.CreatedAtUtc))
            .ToListAsync(ct);
    }

    private async Task EnsureUniqueAsync(string userName, string email, Guid? exceptId, CancellationToken ct)
    {
        // The unique indexes cover soft-deleted rows as well, so the lookup must ignore the filter.
        var clash = await Db.Users.IgnoreQueryFilters()
            .Where(u => (u.UserName == userName || u.Email == email) && (exceptId == null || u.Id != exceptId))
            .Select(u => new { u.UserName, u.Email, u.IsDeleted })
            .FirstOrDefaultAsync(ct);
        if (clash is null) return;

        var field = string.Equals(clash.UserName, userName, StringComparison.OrdinalIgnoreCase)
            ? $"نام کاربری «{userName}»"
            : $"ایمیل {email}";
        throw new DomainRuleException(clash.IsDeleted
            ? $"{field} مربوط به یک حساب حذف‌شده است؛ به‌جای ساخت رکورد تکراری، آن حساب را بازگردانی کنید."
            : $"{field} قبلاً گرفته شده است.");
    }

    private async Task EnsureManagerAsync(Guid? managerId, Guid selfId, CancellationToken ct)
    {
        if (managerId is not { } id) return;
        if (id == selfId) throw new DomainRuleException("عضو تیم نمی‌تواند مدیر خودش باشد.");

        var manager = await ActiveUsers().FirstOrDefaultAsync(u => u.Id == id, ct)
                      ?? throw new DomainRuleException("مدیر انتخاب شده وجود ندارد یا غیرفعال است.");
        if (manager.Role == UserRole.SalesRepresentative)
            throw new DomainRuleException("فقط مدیر فروش یا مدیر سیستم می‌تواند سرپرست باشد.");
    }

    private async Task<int> OtherAdministratorCountAsync(Guid exceptId, CancellationToken ct)
        => await Db.Users.CountAsync(u => u.Id != exceptId && u.IsActive && u.Role == UserRole.Administrator, ct);

    private async Task<TeamMemberDto> MapAsync(User user, CancellationToken ct)
    {
        var deals = await Scoped(Db.Opportunities)
            .Where(o => o.OwnerId == user.Id && o.Status == OpportunityStatus.Open)
            .Select(o => new { o.Amount, o.CurrencyCode }).ToListAsync(ct);

        var managerName = user.ManagerId is { } managerId
            ? await Db.Users.Where(u => u.Id == managerId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct)
            : null;

        return new TeamMemberDto(user.Id, user.UserName, user.Email, user.DisplayName, user.Role,
            RoleLabel(user.Role), user.JobTitle, user.PhoneNumber, user.IsActive, user.AvatarColor, user.ManagerId,
            managerName, deals.Count,
            Math.Round(deals.Sum(d => money.ToDefault(d.Amount, d.CurrencyCode)), 2, MidpointRounding.AwayFromZero));
    }

    private static UserRole RequireRole(UserRole role)
    {
        if (!Enum.IsDefined(role)) throw new DomainRuleException("نقش انتخاب شده پشتیبانی نمی‌شود.");
        return role;
    }

    private static string RoleLabel(UserRole role) => role switch
    {
        UserRole.Administrator => "مدیر سیستم",
        UserRole.SalesManager => "مدیر فروش",
        _ => "کارشناس فروش"
    };

    private static string RequireValue(string value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new DomainRuleException($"فیلد {field} الزامی است.");
        return value.Trim();
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
