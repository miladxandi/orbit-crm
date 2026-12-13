using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Orbit.Application.Common;
using Orbit.Domain;
using Orbit.Domain.Common;
using Orbit.Domain.Identity;
using Orbit.Application;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// Shared plumbing for the CRM services: permission guards, data scope, search,
/// sorting and paging. Keeping it here means every module answers the same way.
/// </summary>
public abstract class ServiceBase(OrbitDbContext db, ICurrentUser currentUser)
{
    /// <summary>
    /// Types a sort key as an expression without a cast, so the provider translates ORDER BY
    /// against the real column type.
    /// </summary>
    protected static Expression<Func<TEntity, TKey>> Key<TEntity, TKey>(Expression<Func<TEntity, TKey>> expression)
        => expression;

    protected OrbitDbContext Db { get; } = db;
    protected ICurrentUser Current { get; } = currentUser;

    protected Guid ActorId => Current.UserId ?? throw new ForbiddenException("نشست کاربری فعال نیست.");

    protected void Require(string permission)
    {
        if (!Current.Has(permission))
            throw new ForbiddenException($"مجوز دسترسی ندارید: {permission}");
    }

    /// <summary>
    /// Guard for a record the caller wants to hand to somebody else: the target user is real, the
    /// caller is simply not allowed to use it, so this stays a 403.
    /// </summary>
    protected void RequireAccess(Guid? ownerId)
    {
        if (DataScopes.CanAccess(Current.Scope, ActorId, ownerId, Current.TeamOwnerIds)) return;
        throw new ForbiddenException();
    }

    /// <summary>
    /// Visibility guard for a row that was just read by id. A record outside the caller's data scope
    /// answers as missing rather than denied, so the API never confirms that somebody else's row
    /// exists. A missing permission is still a 403 from <see cref="Require"/>.
    /// </summary>
    protected void RequireVisible(Guid? ownerId, string entity, object key)
    {
        if (DataScopes.CanAccess(Current.Scope, ActorId, ownerId, Current.TeamOwnerIds)) return;
        throw new NotFoundException(entity, key);
    }

    /// <summary>Narrows a query to the rows the caller is allowed to see.</summary>
    protected IQueryable<T> Scoped<T>(IQueryable<T> query) where T : IOwned
    {
        switch (Current.Scope)
        {
            case DataScope.All:
                return query;
            case DataScope.Own:
                return query.Where(e => e.OwnerId == ActorId);
            default:
            {
                var ids = Current.TeamOwnerIds.Append(ActorId).ToArray();
                return query.Where(e => ids.Contains(e.OwnerId));
            }
        }
    }

    protected static IQueryable<T> Search<T>(IQueryable<T> query, string? term,
        params Expression<Func<T, string?>>[] selectors)
    {
        if (string.IsNullOrWhiteSpace(term) || selectors.Length == 0) return query;

        var needle = Expression.Constant(term.Trim(), typeof(string));
        var empty = Expression.Constant(string.Empty, typeof(string));
        var param = Expression.Parameter(typeof(T), "e");

        Expression? body = null;
        foreach (var selector in selectors)
        {
            var access = new ParameterReplacer(selector.Parameters[0], param).Replace(selector.Body);
            var condition = Expression.Call(
                Expression.Coalesce(access, empty), nameof(string.Contains), null, needle);
            body = body is null ? condition : Expression.OrElse(body, condition);
        }

        return query.Where(Expression.Lambda<Func<T, bool>>(body!, param));
    }

    /// <summary>Rewrites a lambda body onto a shared parameter so ORs stay translatable.</summary>
    private sealed class ParameterReplacer(ParameterExpression oldParameter, ParameterExpression newParameter)
        : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == oldParameter ? newParameter : base.VisitParameter(node);

        public Expression Replace(Expression expression) => Visit(expression);
    }

    /// <summary>
    /// Sorting is limited to a whitelist, and the key type is preserved so the
    /// provider can translate the ORDER BY without a cast.
    /// </summary>
    protected static IOrderedQueryable<T> Sort<T>(IQueryable<T> query, string? sort, string dir,
        IReadOnlyDictionary<string, LambdaExpression> map, LambdaExpression fallback)
    {
        var lambda = sort is not null && map.TryGetValue(sort, out var found) ? found : fallback;
        var name = dir.Equals("asc", StringComparison.OrdinalIgnoreCase)
            ? nameof(Queryable.OrderBy)
            : nameof(Queryable.OrderByDescending);

        var keyType = lambda.ReturnType;
        var generic = typeof(Queryable).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .First(m => m.Name == name && m.GetParameters().Length == 2)
            .MakeGenericMethod(typeof(T), keyType);

        return (IOrderedQueryable<T>)generic.Invoke(null, [query, lambda])!;
    }

    protected static async Task<PagedResult<T>> ToPagedAsync<T>(IQueryable<T> query, ListQuery list,
        CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        var size = Math.Clamp(list.PageSize, 1, ListQuery.MaxPageSize);
        var page = Math.Max(list.Page, 1);
        var items = await query.Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<T>(items, page, size, total);
    }

    /// <summary>
    /// Runs a unit of work as one retriable block inside a transaction this method owns and commits.
    /// <para>
    /// The context is configured to retry a transient MySQL failure, and such a strategy refuses
    /// <c>BeginTransaction</c> unless the whole transactional unit is handed to it — so this is the only place
    /// a service should open a transaction. The delegate has to be self-contained for that to be safe: the
    /// change tracker is emptied before every attempt, because the entities a failed attempt had already added
    /// stay tracked, and writing them again is exactly how a half-finished conversion becomes two customers.
    /// </para>
    /// </summary>
    protected async Task<TResult> InTransactionAsync<TResult>(Func<CancellationToken, Task<TResult>> operation,
        CancellationToken ct)
    {
        var strategy = Db.Database.CreateExecutionStrategy();

        // Named rather than inline: handed to the strategy as a bare lambda, overload resolution prefers its
        // plain Task overload and refuses the return value. A delegate of this type picks the retriable one.
        async Task<TResult> Attempt(CancellationToken token)
        {
            Db.ChangeTracker.Clear();
            await using var transaction = await Db.Database.BeginTransactionAsync(token);
            var answer = await operation(token);
            await transaction.CommitAsync(token);
            return answer;
        }

        Func<CancellationToken, Task<TResult>> attempt = Attempt;

        return await strategy.ExecuteAsync(attempt, ct);
    }

    protected Task<Dictionary<Guid, string>> UserNamesAsync(CancellationToken ct)
        => Db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);

    protected IQueryable<User> ActiveUsers() => Db.Users.Where(u => u.IsActive);

    protected static DateTime DayStartUtc(DateTime utc) => utc.Date;

    protected static DateTime DayEndUtc(DateTime utc) => utc.Date.AddDays(1);
}
