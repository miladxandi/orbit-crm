using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Services;

public class TaskService(OrbitDbContext db, ICurrentUser currentUser)
    : ServiceBase(db, currentUser), ITaskService
{
    private const int TitleLimit = 200;
    private const int ReminderLimit = 300;

    private static readonly Dictionary<string, LambdaExpression> SortMap = new()
    {
        ["due"] = Key<TaskItem, DateTime>(t => t.DueAtUtc),
        ["created"] = Key<TaskItem, DateTime>(t => t.CreatedAtUtc),
        ["priority"] = Key<TaskItem, Priority>(t => t.Priority),
        ["title"] = Key<TaskItem, string>(t => t.Title)
    };

    public async Task<PagedResult<TaskDto>> ListAsync(TaskFilters filters, CancellationToken ct = default)
    {
        Require(Permissions.TasksView);

        var ordered = Sort(Filtered(filters), filters.Sort, filters.Dir, SortMap,
            Key<TaskItem, DateTime>(t => t.DueAtUtc));

        var page = await ToPagedAsync(ordered, filters, ct);
        var names = await UserNamesAsync(ct);
        var now = DateTime.UtcNow;

        return new PagedResult<TaskDto>(page.Items.Select(t => Map(t, names, now)).ToList(),
            page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<TaskDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.TasksView);
        var task = await Query().FirstOrDefaultAsync(t => t.Id == id, ct)
                   ?? throw new NotFoundException(nameof(TaskItem), id);
        RequireVisible(task.OwnerId, nameof(TaskItem), id);

        var names = await UserNamesAsync(ct);
        return Map(task, names, DateTime.UtcNow);
    }

    public async Task<TaskDto> CreateAsync(CreateTaskRequest request, CancellationToken ct = default)
    {
        Require(Permissions.TasksManage);

        var owner = await ResolveOwnerAsync(request.OwnerId, ct);
        var title = ValidatedTitle(request.Title);
        ValidateDueDate(request.DueAtUtc);
        await EnsureLinksAsync(request.LeadId, request.AccountId, request.ContactId, request.OpportunityId,
            request.CallId, ct);

        var task = new TaskItem
        {
            Title = title,
            Description = Clean(request.Description),
            DueAtUtc = request.DueAtUtc,
            Priority = request.Priority,
            Status = TaskItemStatus.Open,
            OwnerId = owner,
            LeadId = request.LeadId,
            AccountId = request.AccountId,
            ContactId = request.ContactId,
            OpportunityId = request.OpportunityId,
            CallId = request.CallId,
            ReminderMinutesBefore = Math.Clamp(request.ReminderMinutesBefore, 0, 1440)
        };

        var now = DateTime.UtcNow;
        Db.Tasks.Add(task);
        AddTimeline(task, $"کار ایجاد شد: {task.Title}", now, task.Description);
        await SyncReminderAsync(task, now, ct);
        await Db.SaveChangesAsync(ct);

        return await GetAsync(task.Id, ct);
    }

    public async Task<TaskDto> UpdateAsync(Guid id, UpdateTaskRequest request, CancellationToken ct = default)
    {
        Require(Permissions.TasksManage);
        var task = await Db.Tasks.FirstOrDefaultAsync(t => t.Id == id, ct)
                   ?? throw new NotFoundException(nameof(TaskItem), id);
        RequireVisible(task.OwnerId, nameof(TaskItem), id);

        var previousStatus = task.Status;
        var title = ValidatedTitle(request.Title);
        ValidateDueDate(request.DueAtUtc);
        await EnsureLinksAsync(request.LeadId, request.AccountId, request.ContactId, request.OpportunityId,
            request.CallId, ct);

        // An omitted owner keeps the current one: unlike creation it does not mean "me".
        if (request.OwnerId is { } requested && requested != task.OwnerId)
            task.OwnerId = await ResolveOwnerAsync(requested, ct);

        var now = DateTime.UtcNow;
        task.Title = title;
        task.Description = Clean(request.Description);
        task.DueAtUtc = request.DueAtUtc;
        task.Priority = request.Priority;
        task.Status = request.Status;
        task.CompletedAtUtc = request.Status == TaskItemStatus.Completed ? task.CompletedAtUtc ?? now : null;
        task.LeadId = request.LeadId;
        task.AccountId = request.AccountId;
        task.ContactId = request.ContactId;
        task.OpportunityId = request.OpportunityId;
        task.CallId = request.CallId;
        task.ReminderMinutesBefore = Math.Clamp(request.ReminderMinutesBefore, 0, 1440);

        if (previousStatus != request.Status)
        {
            AddTimeline(task, $"وضعیت کار: {StatusLabel(previousStatus)} → {StatusLabel(request.Status)}", now, task.Description);
        }

        await SyncReminderAsync(task, now, ct);
        await Db.SaveChangesAsync(ct);

        return await GetAsync(id, ct);
    }

    public async Task<TaskDto> CompleteAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.TasksManage);
        var task = await Db.Tasks.FirstOrDefaultAsync(t => t.Id == id, ct)
                   ?? throw new NotFoundException(nameof(TaskItem), id);
        RequireVisible(task.OwnerId, nameof(TaskItem), id);
        if (task.Status == TaskItemStatus.Completed) return await GetAsync(id, ct);

        var now = DateTime.UtcNow;
        task.Complete(now);
        AddTimeline(task, $"کار انجام شد: {task.Title}", now, task.Description);
        await SyncReminderAsync(task, now, ct);
        await Db.SaveChangesAsync(ct);

        return await GetAsync(id, ct);
    }

    public async Task<TaskDto> ReopenAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.TasksManage);
        var task = await Db.Tasks.FirstOrDefaultAsync(t => t.Id == id, ct)
                   ?? throw new NotFoundException(nameof(TaskItem), id);
        RequireVisible(task.OwnerId, nameof(TaskItem), id);
        if (task.Status is TaskItemStatus.Open or TaskItemStatus.InProgress) return await GetAsync(id, ct);

        var now = DateTime.UtcNow;
        task.Status = TaskItemStatus.Open;
        task.CompletedAtUtc = null;
        AddTimeline(task, $"کار دوباره باز شد: {task.Title}", now, task.Description);
        await SyncReminderAsync(task, now, ct);
        await Db.SaveChangesAsync(ct);

        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.TasksManage);
        var task = await Db.Tasks.FirstOrDefaultAsync(t => t.Id == id, ct)
                   ?? throw new NotFoundException(nameof(TaskItem), id);
        RequireVisible(task.OwnerId, nameof(TaskItem), id);

        // Remove keeps history, so the pending notification is voided explicitly.
        await DismissRemindersAsync(task.Id, DateTime.UtcNow, ct);
        Db.Tasks.Remove(task);
        await Db.SaveChangesAsync(ct);
    }

    private IQueryable<TaskItem> Filtered(TaskFilters filters)
    {
        var now = DateTime.UtcNow;
        var query = Scoped(Query());

        if (filters.Status is { } status) query = query.Where(t => t.Status == status);
        if (filters.Priority is { } priority) query = query.Where(t => t.Priority == priority);
        if (filters.OnlyOverdue)
            query = query.Where(t => (t.Status == TaskItemStatus.Open || t.Status == TaskItemStatus.InProgress)
                                      && t.DueAtUtc < now);
        if (filters.LeadId is { } leadId) query = query.Where(t => t.LeadId == leadId);
        if (filters.AccountId is { } accountId) query = query.Where(t => t.AccountId == accountId);
        if (filters.ContactId is { } contactId) query = query.Where(t => t.ContactId == contactId);
        if (filters.OpportunityId is { } opportunityId) query = query.Where(t => t.OpportunityId == opportunityId);
        if (filters.DueFromUtc is { } from) query = query.Where(t => t.DueAtUtc >= from);
        if (filters.DueToUtc is { } to) query = query.Where(t => t.DueAtUtc <= to);
        if (filters.OnlyMine) query = query.Where(t => t.OwnerId == ActorId);
        if (filters.OwnerId is { } owner) query = query.Where(t => t.OwnerId == owner);

        return Search(query, filters.Q, t => t.Title, t => t.Description);
    }

    private IQueryable<TaskItem> Query() => Db.Tasks
        .Include(t => t.Owner)
        .Include(t => t.Lead)
        .Include(t => t.Account)
        .Include(t => t.Contact)
        .Include(t => t.Opportunity)
        .AsSplitQuery();

    private void AddTimeline(TaskItem task, string title, DateTime now, string? body)
        => Db.Activities.Add(Activity.Create(ActivityType.Task, Clip(title, TitleLimit), now, ActorId,
            body: Clip(body, 4000), leadId: task.LeadId, accountId: task.AccountId, contactId: task.ContactId,
            opportunityId: task.OpportunityId, callId: task.CallId, taskId: task.Id,
            metadata: new { status = task.Status.ToString(), priority = task.Priority.ToString(), due = task.DueAtUtc }));

    /// <summary>
    /// Keeps one pending reminder per open task, ringing the lead time before the due date.
    /// A closed task keeps its row but is marked as delivered, so it never fires again.
    /// </summary>
    private async Task SyncReminderAsync(TaskItem task, DateTime now, CancellationToken ct)
    {
        if (!task.IsOpen)
        {
            await DismissRemindersAsync(task.Id, now, ct);
            return;
        }

        var message = Clip($"سررسید کار: {task.Title}", ReminderLimit);
        var pending = await Db.Reminders.FirstOrDefaultAsync(r => r.TaskId == task.Id && !r.IsSent, ct);
        if (pending is not null)
        {
            pending.Message = message;
            pending.UserId = task.OwnerId;
            pending.DueAtUtc = task.DueAtUtc.AddMinutes(-task.ReminderMinutesBefore);
            return;
        }

        Db.Reminders.Add(new Reminder
        {
            Message = message,
            UserId = task.OwnerId,
            DueAtUtc = task.DueAtUtc.AddMinutes(-task.ReminderMinutesBefore),
            LeadId = task.LeadId,
            AccountId = task.AccountId,
            ContactId = task.ContactId,
            OpportunityId = task.OpportunityId,
            CallId = task.CallId,
            TaskId = task.Id,
            Channel = ReminderChannel.InApp
        });
    }

    private async Task DismissRemindersAsync(Guid taskId, DateTime now, CancellationToken ct)
    {
        var pending = await Db.Reminders.Where(r => r.TaskId == taskId && !r.IsSent).ToListAsync(ct);
        foreach (var reminder in pending)
        {
            reminder.IsSent = true;
            reminder.SentAtUtc = now;
            reminder.IsRead = true;
        }
    }

    /// <summary>Default owner is the caller; only the data scope decides who else may be picked.</summary>
    private async Task<Guid> ResolveOwnerAsync(Guid? requested, CancellationToken ct)
    {
        if (requested is null || requested == ActorId) return ActorId;
        RequireAccess(requested);
        await EnsureUserAsync(requested.Value, ct);
        return requested.Value;
    }

    private async Task EnsureUserAsync(Guid userId, CancellationToken ct)
    {
        if (!await ActiveUsers().AnyAsync(u => u.Id == userId, ct))
            throw new DomainRuleException("عضو تیم انتخاب شده وجود ندارد یا غیرفعال است.");
    }

    private async Task EnsureLinksAsync(Guid? leadId, Guid? accountId, Guid? contactId, Guid? opportunityId,
        Guid? callId, CancellationToken ct)
    {
        if (leadId is { } lead && !await Db.Leads.AnyAsync(l => l.Id == lead, ct))
            throw new NotFoundException(nameof(Lead), lead);
        if (accountId is { } account && !await Db.Accounts.AnyAsync(a => a.Id == account, ct))
            throw new NotFoundException(nameof(Account), account);
        if (contactId is { } contact && !await Db.Contacts.AnyAsync(c => c.Id == contact, ct))
            throw new NotFoundException(nameof(Contact), contact);
        if (opportunityId is { } deal && !await Db.Opportunities.AnyAsync(o => o.Id == deal, ct))
            throw new NotFoundException(nameof(Opportunity), deal);
        if (callId is { } call && !await Db.Calls.AnyAsync(c => c.Id == call, ct))
            throw new NotFoundException(nameof(Call), call);
    }

    private static string ValidatedTitle(string? title)
    {
        var trimmed = Clean(title) ?? throw new DomainRuleException("برای کار یک عنوان بنویسید.");
        if (trimmed.Length > TitleLimit)
            throw new DomainRuleException($"عنوان کار حداکثر {TitleLimit} نویسه است.");
        return trimmed;
    }

    private static void ValidateDueDate(DateTime dueAtUtc)
    {
        var horizon = DateTime.UtcNow.AddYears(5);
        if (dueAtUtc > horizon)
            throw new DomainRuleException("سررسید بسیار دور است؛ حداکثر پنج سال برنامه‌ریزی مجاز است.");
        if (dueAtUtc < DateTime.UtcNow.AddYears(-5))
            throw new DomainRuleException("سررسید در گذشته است؛ تاریخی نزدیک به امروز انتخاب کنید.");
    }

    private TaskDto Map(TaskItem task, IReadOnlyDictionary<Guid, string> names, DateTime now)
        => new(task.Id, task.Title, task.Description, task.DueAtUtc, task.Priority, task.Status, task.OwnerId,
            names.GetValueOrDefault(task.OwnerId, task.Owner?.DisplayName ?? "—"), task.LeadId, task.Lead?.FullName,
            task.AccountId, task.Account?.Name, task.ContactId, task.Contact?.FullName, task.OpportunityId,
            task.Opportunity?.Title, task.CallId, task.CompletedAtUtc, task.IsOverdue(now), task.CreatedAtUtc);

    /// <summary>Persian display text for a status, so timeline titles read naturally in the UI.</summary>
    private static string StatusLabel(TaskItemStatus status) => status switch
    {
        TaskItemStatus.Open => "باز",
        TaskItemStatus.InProgress => "در حال انجام",
        TaskItemStatus.Completed => "انجام شده",
        TaskItemStatus.Cancelled => "لغو شده",
        _ => status.ToString()
    };

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Clip(string? value, int max)
        => string.IsNullOrEmpty(value) || value.Length <= max ? value! : value[..max];
}
