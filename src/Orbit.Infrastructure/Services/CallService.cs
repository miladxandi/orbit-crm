using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// Calls and their follow-ups. Completing a call is the moment the CRM earns its keep:
/// the outcome, the next step and the reminder are written together or not at all.
/// </summary>
public class CallService(OrbitDbContext db, ICurrentUser currentUser)
    : ServiceBase(db, currentUser), ICallService
{
    private static readonly Dictionary<string, LambdaExpression> SortMap = new()
    {
        ["scheduled"] = Key<Call, DateTime>(e => e.ScheduledAtUtc),
        ["purpose"] = Key<Call, string>(e => e.Purpose),
        ["created"] = Key<Call, DateTime>(e => e.CreatedAtUtc),
        ["status"] = Key<Call, CallStatus>(e => e.Status)
    };

    public async Task<PagedResult<CallListItemDto>> ListAsync(CallFilters filters, CancellationToken ct = default)
    {
        Require(Permissions.CallsView);
        var now = DateTime.UtcNow;
        var query = Bucketed(Filtered(filters), filters.Bucket, now);
        var ordered = Sort(query, filters.Sort ?? "scheduled", filters.Dir, SortMap,
            Key<Call, DateTime>(e => e.ScheduledAtUtc));

        var page = await ToPagedAsync(ordered.AsNoTracking(), filters, ct);
        var names = await UserNamesAsync(ct);
        var phones = await PhoneReportsAsync(page.Items, ct);
        var items = page.Items.Select(c => MapItem(c, names, now, phones.GetValueOrDefault(c.Id))).ToList();
        return new PagedResult<CallListItemDto>(items, page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<CallBucketCounts> CountsAsync(CancellationToken ct = default)
    {
        Require(Permissions.CallsView);
        var now = DateTime.UtcNow;
        var dayStart = DayStartUtc(now);
        var dayEnd = dayStart.AddDays(1);
        var weekStart = dayStart.AddDays(-(int)dayStart.DayOfWeek);
        var rows = await Scoped(Db.Calls).AsNoTracking()
            .Where(c => c.Status != CallStatus.Cancelled)
            .Select(c => new { c.Status, c.ScheduledAtUtc, c.CompletedAtUtc }).ToListAsync(ct);

        return new CallBucketCounts(
            rows.Count(r => r.Status == CallStatus.Planned && r.ScheduledAtUtc >= dayStart && r.ScheduledAtUtc < dayEnd),
            rows.Count(r => r.Status == CallStatus.Planned && r.ScheduledAtUtc < now),
            rows.Count(r => r.Status == CallStatus.Completed && r.CompletedAtUtc >= weekStart),
            rows.Count(r => r.Status == CallStatus.Planned && r.ScheduledAtUtc >= dayEnd));
    }

    public async Task<CallDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.CallsView);
        var call = await Scoped(Db.Calls).AsNoTracking()
            .Include(c => c.Lead).Include(c => c.Account).Include(c => c.Contact)
            .Include(c => c.Opportunity).ThenInclude(o => o!.Stage)
            .Include(c => c.FollowUpOfCall)
            .FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException(nameof(Call), id);

        var names = await UserNamesAsync(ct);
        var phone = await Db.TelefonchyCalls.AsNoTracking()
            .FirstOrDefaultAsync(t => t.CallId == id, ct);

        return Map(call, names, phone);
    }

    public async Task<CallDto> ScheduleAsync(ScheduleCallRequest request, CancellationToken ct = default)
    {
        Require(Permissions.CallsManage);
        var owner = await ResolveOwnerAsync(request.OwnerId, ct);
        await ValidateLinksAsync(request.LeadId, request.AccountId, request.ContactId, request.OpportunityId, ct);

        var call = new Call
        {
            Purpose = RequireText(request.Purpose, "موضوع تماس"),
            ScheduledAtUtc = request.ScheduledAtUtc,
            Direction = request.Direction,
            Status = CallStatus.Planned,
            LeadId = request.LeadId,
            AccountId = request.AccountId,
            ContactId = request.ContactId,
            OpportunityId = request.OpportunityId,
            OwnerId = owner,
            Notes = Clean(request.Notes),
            ReminderMinutesBefore = Math.Clamp(request.ReminderMinutesBefore, 0, 1440)
        };

        Db.Calls.Add(call);
        Db.Activities.Add(Activity.Create(ActivityType.Call, "تماس برنامه‌ریزی شد", DateTime.UtcNow, ActorId,
            call.Purpose, leadId: call.LeadId, accountId: call.AccountId, contactId: call.ContactId,
            opportunityId: call.OpportunityId, callId: call.Id,
            metadata: new { scheduled = call.ScheduledAtUtc, direction = call.Direction.ToString() }));
        AddReminder(call, owner, call.ScheduledAtUtc);

        await Db.SaveChangesAsync(ct);
        return await GetAsync(call.Id, ct);
    }

    public async Task<CallDto> UpdateAsync(Guid id, UpdateCallRequest request, CancellationToken ct = default)
    {
        Require(Permissions.CallsManage);
        var call = await Scoped(Db.Calls).FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException(nameof(Call), id);

        if (call.Status == CallStatus.Completed)
            throw new DomainRuleException("تماس انجام شده قابل ویرایش نیست؛ برای اصلاح، تماس جدیدی ثبت کنید.");

        var owner = await ResolveOwnerAsync(request.OwnerId, ct);
        await ValidateLinksAsync(request.LeadId, request.AccountId, request.ContactId, request.OpportunityId, ct);

        call.Purpose = RequireText(request.Purpose, "موضوع تماس");
        call.ScheduledAtUtc = request.ScheduledAtUtc;
        call.Direction = request.Direction;
        call.LeadId = request.LeadId;
        call.AccountId = request.AccountId;
        call.ContactId = request.ContactId;
        call.OpportunityId = request.OpportunityId;
        call.OwnerId = owner;
        call.Notes = Clean(request.Notes);
        call.ReminderMinutesBefore = Math.Clamp(request.ReminderMinutesBefore, 0, 1440);
        call.ReminderSent = false;

        Db.Activities.Add(Activity.Create(ActivityType.Call, "زمان/جزئیات تماس تغییر کرد", DateTime.UtcNow, ActorId,
            call.Purpose, leadId: call.LeadId, accountId: call.AccountId, contactId: call.ContactId,
            opportunityId: call.OpportunityId, callId: call.Id));
        await Db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Records the outcome and, when asked, schedules the next follow-up in the same transaction.</summary>
    public async Task<CallDto> CompleteAsync(Guid id, CompleteCallRequest request, CancellationToken ct = default)
    {
        Require(Permissions.CallsManage);
        var call = await Scoped(Db.Calls).FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException(nameof(Call), id);

        var completedAt = request.CompletedAtUtc ?? DateTime.UtcNow;
        if (request.FollowUpAtUtc is { } due && request.FollowUpAsTask == false && due <= call.ScheduledAtUtc)
            throw new DomainRuleException("زمان پیگیری باید بعد از زمان تماس باشد.");

        call.Complete(request.Outcome, request.DurationMinutes, request.Notes, completedAt,
            request.FollowUpAtUtc, request.FollowUpNote);

        Db.Activities.Add(Activity.Create(ActivityType.Call, "تماس انجام شد", completedAt, ActorId,
            $"{call.Purpose} · {OutcomeLabel(request.Outcome)}", leadId: call.LeadId, accountId: call.AccountId,
            contactId: call.ContactId, opportunityId: call.OpportunityId, callId: call.Id,
            metadata: new { outcome = request.Outcome.ToString(), request.DurationMinutes }));

        if (request.FollowUpAtUtc is { } followUpAt)
        {
            if (request.FollowUpAsTask)
            {
                var task = new TaskItem
                {
                    Title = Clean(request.FollowUpNote) is { } note ? $"پیگیری: {note}" : $"پیگیری: {call.Purpose}",
                    Description = request.FollowUpNote,
                    DueAtUtc = followUpAt,
                    Priority = Priority.Medium,
                    Status = TaskItemStatus.Open,
                    OwnerId = call.OwnerId,
                    LeadId = call.LeadId,
                    AccountId = call.AccountId,
                    ContactId = call.ContactId,
                    OpportunityId = call.OpportunityId,
                    CallId = call.Id,
                    ReminderMinutesBefore = Math.Clamp(request.FollowUpReminderMinutesBefore, 0, 1440)
                };
                Db.Tasks.Add(task);
                Db.Reminders.Add(new Reminder
                {
                    Message = task.Title,
                    UserId = task.OwnerId,
                    DueAtUtc = followUpAt.AddMinutes(-task.ReminderMinutesBefore),
                    TaskId = task.Id,
                    Channel = ReminderChannel.InApp
                });
            }
            else
            {
                var followUp = new Call
                {
                    Purpose = Clean(request.FollowUpNote) is { } note ? $"پیگیری: {note}" : $"پیگیری: {call.Purpose}",
                    ScheduledAtUtc = followUpAt,
                    Direction = call.Direction,
                    Status = CallStatus.Planned,
                    LeadId = call.LeadId,
                    AccountId = call.AccountId,
                    ContactId = call.ContactId,
                    OpportunityId = call.OpportunityId,
                    OwnerId = call.OwnerId,
                    FollowUpOfCallId = call.Id,
                    Notes = request.FollowUpNote,
                    ReminderMinutesBefore = Math.Clamp(request.FollowUpReminderMinutesBefore, 0, 1440)
                };
                Db.Calls.Add(followUp);
                Db.Activities.Add(Activity.Create(ActivityType.FollowUp, "پیگیری بعدی زمان‌بندی شد", completedAt,
                    ActorId, followUp.Purpose, leadId: followUp.LeadId, accountId: followUp.AccountId,
                    contactId: followUp.ContactId, opportunityId: followUp.OpportunityId, callId: followUp.Id));
                AddReminder(followUp, followUp.OwnerId, followUpAt);
            }
        }

        await Db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<CallDto> CancelAsync(Guid id, CancelCallRequest request, CancellationToken ct = default)
    {
        Require(Permissions.CallsManage);
        var call = await Scoped(Db.Calls).FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException(nameof(Call), id);

        call.Cancel(request.Reason, DateTime.UtcNow);
        Db.Reminders.Where(r => r.CallId == id).ToList().ForEach(r => r.IsDeleted = true);

        Db.Activities.Add(Activity.Create(ActivityType.Call, "تماس لغو شد", DateTime.UtcNow, ActorId,
            Clean(request.Reason) ?? call.Purpose, leadId: call.LeadId, accountId: call.AccountId,
            contactId: call.ContactId, opportunityId: call.OpportunityId, callId: call.Id));

        await Db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<CallDto> MarkMissedAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.CallsManage);
        var call = await Scoped(Db.Calls).FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException(nameof(Call), id);

        call.MarkMissed(DateTime.UtcNow);
        Db.Activities.Add(Activity.Create(ActivityType.Call, "تماس بی‌پاسخ ماند", DateTime.UtcNow, ActorId,
            call.Purpose, leadId: call.LeadId, accountId: call.AccountId, contactId: call.ContactId,
            opportunityId: call.OpportunityId, callId: call.Id));
        await Db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.CallsManage);
        var call = await Scoped(Db.Calls).FirstOrDefaultAsync(c => c.Id == id, ct)
            ?? throw new NotFoundException(nameof(Call), id);

        var now = DateTime.UtcNow;
        call.IsDeleted = true;
        call.DeletedAtUtc = now;
        call.DeletedById = ActorId;
        foreach (var reminder in await Db.Reminders.Where(r => r.CallId == id).ToListAsync(ct))
        {
            reminder.IsDeleted = true;
            reminder.DeletedAtUtc = now;
        }

        await Db.SaveChangesAsync(ct);
    }

    public async Task<ActivityAgendaDto> AgendaAsync(DateOnly? dayUtc, CancellationToken ct = default)
    {
        Require(Permissions.CallsView);
        var now = DateTime.UtcNow;
        var day = (dayUtc ?? DateOnly.FromDateTime(now)).ToDateTime(new TimeOnly(0, 0), DateTimeKind.Utc);
        var dayStart = day.Date;
        var dayEnd = dayStart.AddDays(1);
        var weekStart = dayStart.AddDays(-6);

        var calls = await Scoped(Db.Calls).AsNoTracking()
            .Include(c => c.Lead).Include(c => c.Account).Include(c => c.Contact).Include(c => c.Opportunity)
            .Where(c => c.Status != CallStatus.Cancelled && c.ScheduledAtUtc < dayEnd.AddDays(14))
            .OrderBy(c => c.ScheduledAtUtc).Take(400).ToListAsync(ct);

        var names = await UserNamesAsync(ct);
        var planned = calls.Where(c => c.Status == CallStatus.Planned).ToList();

        var tasks = await Scoped(Db.Tasks).AsNoTracking()
            .Include(t => t.Lead).Include(t => t.Account).Include(t => t.Contact).Include(t => t.Opportunity)
            .Where(t => t.Status == TaskItemStatus.Open || t.Status == TaskItemStatus.InProgress)
            .OrderBy(t => t.DueAtUtc).Take(200).ToListAsync(ct);

        return new ActivityAgendaDto(
            await CountsAsync(ct),
            planned.Where(c => c.ScheduledAtUtc >= dayStart && c.ScheduledAtUtc < dayEnd)
                .Select(c => MapItem(c, names, now)).ToList(),
            planned.Where(c => c.ScheduledAtUtc < now).Select(c => MapItem(c, names, now)).ToList(),
            planned.Where(c => c.ScheduledAtUtc >= dayEnd).Select(c => MapItem(c, names, now)).Take(50).ToList(),
            calls.Where(c => c.Status == CallStatus.Completed && c.CompletedAtUtc >= weekStart)
                .Select(c => MapItem(c, names, now)).ToList(),
            tasks.Select(MapTask).ToList(),
            tasks.Where(t => t.DueAtUtc < now).Select(MapTask).ToList());
    }

    private IQueryable<Call> Filtered(CallFilters filters)
    {
        IQueryable<Call> query = Scoped(Db.Calls).Include(c => c.Lead).Include(c => c.Account)
            .Include(c => c.Contact).Include(c => c.Opportunity);
        if (filters.Status is { } status) query = query.Where(c => c.Status == status);
        if (filters.Direction is { } direction) query = query.Where(c => c.Direction == direction);
        if (filters.Outcome is { } outcome) query = query.Where(c => c.Outcome == outcome);
        if (filters.AccountId is { } accountId) query = query.Where(c => c.AccountId == accountId);
        if (filters.ContactId is { } contactId) query = query.Where(c => c.ContactId == contactId);
        if (filters.LeadId is { } leadId) query = query.Where(c => c.LeadId == leadId);
        if (filters.OpportunityId is { } dealId) query = query.Where(c => c.OpportunityId == dealId);
        if (filters.OwnerId is { } ownerId) query = query.Where(c => c.OwnerId == ownerId);
        if (filters.OnlyMine) query = query.Where(c => c.OwnerId == ActorId);
        if (filters.FromUtc is { } from) query = query.Where(c => c.ScheduledAtUtc >= from);
        if (filters.ToUtc is { } to) query = query.Where(c => c.ScheduledAtUtc <= to);
        return Search(query, filters.Q, c => c.Purpose, c => c.Notes, c => c.Account!.Name, c => c.Contact!.FullName);
    }

    private static IQueryable<Call> Bucketed(IQueryable<Call> query, CallBucket? bucket, DateTime now)
    {
        var dayStart = DayStartUtc(now);
        var dayEnd = dayStart.AddDays(1);
        var weekStart = dayStart.AddDays(-(int)dayStart.DayOfWeek);

        return bucket switch
        {
            CallBucket.Today => query.Where(c => c.Status == CallStatus.Planned && c.ScheduledAtUtc >= dayStart &&
                                                 c.ScheduledAtUtc < dayEnd),
            CallBucket.Upcoming => query.Where(c => c.Status == CallStatus.Planned && c.ScheduledAtUtc >= dayEnd),
            CallBucket.Overdue => query.Where(c => c.Status == CallStatus.Planned && c.ScheduledAtUtc < now),
            CallBucket.Completed => query.Where(c => c.Status == CallStatus.Completed && c.CompletedAtUtc >= weekStart),
            _ => query
        };
    }

    private CallListItemDto MapItem(Call c, Dictionary<Guid, string> names, DateTime now,
        TelefonchyCall? phone = null)
        => new(c.Id, c.Purpose, c.ScheduledAtUtc, c.Direction, c.Status, c.Outcome, c.DurationMinutes, c.Notes,
            c.FollowUpAtUtc, c.ReminderMinutesBefore, c.OwnerId, names.GetValueOrDefault(c.OwnerId, "—"), c.LeadId,
            c.Lead?.FullName, c.AccountId, c.Account?.Name, c.ContactId, c.Contact?.FullName, c.OpportunityId,
            c.Opportunity?.Title, c.Opportunity?.Amount, c.Opportunity?.CurrencyCode, c.IsOverdue(now),
            c.CreatedAtUtc, phone?.Id, phone?.AnalysisState, phone?.AnalysisSummary);

    /// <summary>
    /// The cloud-phone report behind a page of calls, in one query. Only the columns the card shows are read;
    /// a call nobody phoned has no row, so the UI leaves the analysis block out.
    /// </summary>
    private async Task<Dictionary<Guid, TelefonchyCall>> PhoneReportsAsync(IReadOnlyCollection<Call> calls,
        CancellationToken ct)
    {
        var ids = calls.Select(c => c.Id).ToList();
        if (ids.Count == 0) return [];

        var rows = await Db.TelefonchyCalls.AsNoTracking()
            .Where(t => t.CallId != null && ids.Contains(t.CallId.Value)).ToListAsync(ct);

        return rows.ToDictionary(t => t.CallId!.Value);
    }

    private CallDto Map(Call c, Dictionary<Guid, string> names, TelefonchyCall? phone = null)
        => new(c.Id, c.Purpose, c.ScheduledAtUtc, c.Direction, c.Status, c.Outcome, c.DurationMinutes, c.Notes,
            c.CompletedAtUtc, c.FollowUpAtUtc, c.FollowUpNote, c.ReminderMinutesBefore, c.ReminderSent, c.OwnerId,
            names.GetValueOrDefault(c.OwnerId, "—"), c.LeadId, c.Lead?.FullName, c.AccountId, c.Account?.Name,
            c.ContactId, c.Contact?.FullName, c.OpportunityId, c.Opportunity?.Title, c.Opportunity?.Amount,
            c.Opportunity?.CurrencyCode, c.Opportunity?.Stage?.Name, c.FollowUpOfCallId,
            c.FollowUps.FirstOrDefault()?.Id, c.CreatedAtUtc, c.UpdatedAtUtc, phone?.Id, phone?.AnalysisState,
            phone?.AnalysisSummary, phone?.AnalysisOutcome, phone?.AnalysisSentiment);

    private static TaskDto MapTask(TaskItem t)
        => new(t.Id, t.Title, t.Description, t.DueAtUtc, t.Priority, t.Status, t.OwnerId,
            t.Owner?.DisplayName ?? "—", t.LeadId, t.Lead?.FullName, t.AccountId, t.Account?.Name, t.ContactId,
            t.Contact?.FullName, t.OpportunityId, t.Opportunity?.Title, t.CallId, t.CompletedAtUtc,
            t.IsOverdue(DateTime.UtcNow), t.CreatedAtUtc);

    private void AddReminder(Call call, Guid userId, DateTime scheduledAtUtc)
    {
        var dueAt = scheduledAtUtc.AddMinutes(-call.ReminderMinutesBefore);
        if (dueAt <= DateTime.UtcNow) return;

        Db.Reminders.Add(new Reminder
        {
            Message = $"تماس: {call.Purpose}",
            UserId = userId,
            DueAtUtc = dueAt,
            CallId = call.Id,
            LeadId = call.LeadId,
            AccountId = call.AccountId,
            ContactId = call.ContactId,
            OpportunityId = call.OpportunityId,
            Channel = ReminderChannel.InApp
        });
    }

    private async Task ValidateLinksAsync(Guid? leadId, Guid? accountId, Guid? contactId, Guid? opportunityId,
        CancellationToken ct)
    {
        if (leadId is null && accountId is null && contactId is null && opportunityId is null)
            throw new DomainRuleException("تماس باید به یک سرنخ، مشتری، مخاطب یا فرصت متصل باشد.");

        if (leadId is { } lead && !await Scoped(Db.Leads).AnyAsync(l => l.Id == lead, ct))
            throw new NotFoundException(nameof(Lead), lead);
        if (accountId is { } account && !await Scoped(Db.Accounts).AnyAsync(a => a.Id == account, ct))
            throw new NotFoundException(nameof(Account), account);
        if (contactId is { } contact && !await Scoped(Db.Contacts).AnyAsync(c => c.Id == contact, ct))
            throw new NotFoundException(nameof(Contact), contact);
        if (opportunityId is { } deal && !await Scoped(Db.Opportunities).AnyAsync(o => o.Id == deal, ct))
            throw new NotFoundException(nameof(Opportunity), deal);
    }

    private async Task<Guid> ResolveOwnerAsync(Guid? requested, CancellationToken ct)
    {
        if (requested is null || requested == ActorId) return ActorId;
        Require(Permissions.CallsManage);
        if (!await ActiveUsers().AnyAsync(u => u.Id == requested.Value, ct))
            throw new DomainRuleException("عضو تیم انتخاب شده وجود ندارد یا غیرفعال است.");
        return requested.Value;
    }

    private static string OutcomeLabel(CallOutcome outcome) => outcome switch
    {
        CallOutcome.Connected => "ارتباط برقرار شد",
        CallOutcome.NoAnswer => "پاسخ داده نشد",
        CallOutcome.Voicemail => "پیام صوتی ثبت شد",
        CallOutcome.Rescheduled => "تماس جابه‌جا شد",
        CallOutcome.WrongPerson => "فرد اشتباه",
        CallOutcome.CallbackRequested => "درخواست تماس مجدد",
        _ => outcome.ToString()
    };

    private static string RequireText(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new DomainRuleException($"{label} الزامی است.");
        return value.Trim();
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
