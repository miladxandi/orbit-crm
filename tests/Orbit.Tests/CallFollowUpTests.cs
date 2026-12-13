using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Domain.Common;

namespace Orbit.Tests;

/// <summary>
/// Calls and follow-ups: scheduling leaves a reminder, completing an outcome either chains the next
/// call or raises a task, and a follow-up that is not later than the call itself is rejected.
/// </summary>
public sealed class CallFollowUpTests : IAsyncLifetime
{
    private readonly CrmHarness _h = new();

    public Task InitializeAsync() => _h.InitializeAsync();
    public Task DisposeAsync() => _h.DisposeAsync();

    private ICallService Admin() => _h.Calls(_h.As("admin"));

    /// <summary>MySQL stores DATETIME(6); .NET ticks are finer, so expected instants are truncated.</summary>
    private static DateTime Micro(DateTime value) =>
        value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMicrosecond));

    private async Task<Guid> ContactAsync(string first, string last)
        => (await _h.Contacts(_h.As("admin")).CreateAsync(new CreateContactRequest
        {
            FirstName = first,
            LastName = last,
            OwnerId = _h.RepId,
        })).Id;

    private async Task<CallDto> ScheduleAsync(Guid contactId, DateTime at, int reminderMinutes = 15)
        => await Admin().ScheduleAsync(new ScheduleCallRequest
        {
            Purpose = "معرفی محصول",
            ContactId = contactId,
            ScheduledAtUtc = at,
            OwnerId = _h.RepId,
            Direction = CallDirection.Outbound,
            ReminderMinutesBefore = reminderMinutes,
        });

    [Fact]
    public async Task Scheduling_a_call_plans_it_and_creates_the_reminder()
    {
        var contact = await ContactAsync("ترانه", "فتحی");
        var at = DateTime.UtcNow.AddDays(1);
        var call = await ScheduleAsync(contact, at, reminderMinutes: 30);

        var row = await _h.RawCall(call.Id);
        Assert.Equal(CallStatus.Planned, row.Status);
        Assert.Equal(Micro(at), row.ScheduledAtUtc);
        Assert.Equal(30, row.ReminderMinutesBefore);
        Assert.Equal(_h.RepId, row.OwnerId);
        Assert.Null(row.CompletedAtUtc);

        var reminder = Assert.Single(_h.Db.Reminders.AsNoTracking().Where(r => r.CallId == call.Id).ToList());
        Assert.Equal(Micro(at).AddMinutes(-30), reminder.DueAtUtc);
        Assert.Equal(_h.RepId, reminder.UserId);
        Assert.False(reminder.IsSent);
    }

    [Fact]
    public async Task The_reminder_lead_time_is_clamped_to_a_day()
    {
        var contact = await ContactAsync("سینا", "کمالی");
        var call = await ScheduleAsync(contact, DateTime.UtcNow.AddDays(2), reminderMinutes: 9_999);

        Assert.Equal(1_440, call.ReminderMinutesBefore);
    }

    [Fact]
    public async Task Completing_a_call_stores_the_outcome_and_the_duration()
    {
        var contact = await ContactAsync("مهسا", "رحیمی");
        var call = await ScheduleAsync(contact, DateTime.UtcNow.AddHours(-2));

        var done = await Admin().CompleteAsync(call.Id, new CompleteCallRequest
        {
            Outcome = CallOutcome.Connected,
            DurationMinutes = 18,
            Notes = "به مرحله قرارداد رفت.",
        });

        var row = await _h.RawCall(call.Id);
        Assert.Equal(CallStatus.Completed, row.Status);
        Assert.Equal(CallOutcome.Connected, row.Outcome);
        Assert.Equal(18, row.DurationMinutes);
        Assert.NotNull(row.CompletedAtUtc);
        Assert.Null(row.FollowUpAtUtc);

        // no follow-up asked for: the chain stays a single call
        Assert.Equal(0, await _h.Db.Calls.CountAsync(c => c.FollowUpOfCallId == call.Id));
    }

    [Fact]
    public async Task Completing_with_a_follow_up_chains_a_second_call()
    {
        var contact = await ContactAsync("پریسا", "نوروزی");
        var scheduled = DateTime.UtcNow.AddHours(-1);
        var call = await ScheduleAsync(contact, scheduled);
        var followUpAt = DateTime.UtcNow.AddDays(3);

        await Admin().CompleteAsync(call.Id, new CompleteCallRequest
        {
            Outcome = CallOutcome.CallbackRequested,
            DurationMinutes = 7,
            Notes = "مشغول بود، سه روز دیگر.",
            FollowUpAtUtc = followUpAt,
            FollowUpNote = "قیمت نهایی را بپرس",
        });

        var next = await _h.Db.Calls.AsNoTracking()
            .SingleAsync(c => c.FollowUpOfCallId == call.Id);

        Assert.Equal(CallStatus.Planned, next.Status);
        Assert.Equal(Micro(followUpAt), next.ScheduledAtUtc);
        Assert.Equal(contact, next.ContactId);
        Assert.Equal(_h.RepId, next.OwnerId);
        Assert.Contains("قیمت نهایی را بپرس", next.Purpose);

        Assert.NotNull(_h.Db.Reminders.AsNoTracking()
            .FirstOrDefault(r => r.CallId == next.Id));
        Assert.Contains(_h.RawActivities(a => a.CallId == next.Id && a.Type == ActivityType.FollowUp),
            a => a.Title.Contains("پیگیری"));
    }

    [Fact]
    public async Task A_follow_up_earlier_than_the_call_is_rejected()
    {
        var contact = await ContactAsync("رضا", "بیات");
        var scheduled = DateTime.UtcNow.AddHours(-3);
        var call = await ScheduleAsync(contact, scheduled);

        var error = await Assert.ThrowsAsync<DomainRuleException>(() =>
            Admin().CompleteAsync(call.Id, new CompleteCallRequest
            {
                Outcome = CallOutcome.Connected,
                DurationMinutes = 5,
                Notes = "گفتگو کوتاه",
                FollowUpAtUtc = scheduled.AddHours(-1),
            }));

        Assert.Equal("زمان پیگیری باید بعد از زمان تماس باشد.", error.Message);
        Assert.Equal(CallStatus.Planned, (await _h.RawCall(call.Id)).Status);
    }

    [Fact]
    public async Task A_follow_up_can_be_a_task_instead_of_another_call()
    {
        var contact = await ContactAsync("سمانه", "قربانی");
        var call = await ScheduleAsync(contact, DateTime.UtcNow.AddHours(-1));
        var due = DateTime.UtcNow.AddDays(2);

        await Admin().CompleteAsync(call.Id, new CompleteCallRequest
        {
            Outcome = CallOutcome.Connected,
            DurationMinutes = 12,
            Notes = "نیاز به پیش‌فاکتور",
            FollowUpAtUtc = due,
            FollowUpNote = "ارسال پیش‌فاکتور",
            FollowUpAsTask = true,
        });

        var task = Assert.Single(_h.Db.Tasks.AsNoTracking().Where(t => t.CallId == call.Id).ToList());
        Assert.Equal(TaskItemStatus.Open, task.Status);
        Assert.Equal(Micro(due), task.DueAtUtc);
        Assert.Equal(contact, task.ContactId);
        Assert.Contains("پیگیری", task.Title);

        // the follow-up became work, not another phone slot
        Assert.Equal(0, await _h.Db.Calls.CountAsync(c => c.FollowUpOfCallId == call.Id));
        Assert.NotNull(_h.Db.Reminders.AsNoTracking().FirstOrDefault(r => r.TaskId == task.Id));
    }

    [Fact]
    public async Task A_completed_call_cannot_be_edited()
    {
        var contact = await ContactAsync("milad", "ذربی");
        var call = await ScheduleAsync(contact, DateTime.UtcNow.AddHours(-1));
        await Admin().CompleteAsync(call.Id, new CompleteCallRequest
        {
            Outcome = CallOutcome.Connected,
            DurationMinutes = 9,
            Notes = "انجام شد",
        });

        var error = await Assert.ThrowsAsync<DomainRuleException>(() => Admin().UpdateAsync(call.Id,
            new UpdateCallRequest
            {
                Purpose = "تماس مجدد",
                ScheduledAtUtc = DateTime.UtcNow.AddDays(1),
                Direction = CallDirection.Outbound,
                OwnerId = _h.RepId,
            }));

        Assert.Equal("تماس انجام شده قابل ویرایش نیست؛ برای اصلاح، تماس جدیدی ثبت کنید.", error.Message);
    }

    [Fact]
    public async Task Cancelling_a_call_dismisses_its_reminder()
    {
        var contact = await ContactAsync("نگار", "اسدی");
        var call = await ScheduleAsync(contact, DateTime.UtcNow.AddDays(1));

        var cancelled = await Admin().CancelAsync(call.Id, new CancelCallRequest
        {
            Reason = "مسافر است",
        });

        Assert.Equal(CallStatus.Cancelled, cancelled.Status);
        Assert.All(_h.Db.Reminders.AsNoTracking().Where(r => r.CallId == call.Id).ToList(),
            r => Assert.True(r.IsSent));
    }

    [Fact]
    public async Task A_missed_call_is_marked_and_stays_visible_for_follow_up()
    {
        var contact = await ContactAsync("فرزاد", "مهر");
        var call = await ScheduleAsync(contact, DateTime.UtcNow.AddHours(-5));

        var missed = await Admin().MarkMissedAsync(call.Id);
        Assert.Equal(CallStatus.Missed, missed.Status);
        Assert.Equal(0, await _h.Db.Calls.CountAsync(c => c.FollowUpOfCallId == call.Id));
    }

    [Fact]
    public async Task A_cancelled_call_cannot_be_completed()
    {
        var contact = await ContactAsync("شیرین", "بابایی");
        var call = await ScheduleAsync(contact, DateTime.UtcNow.AddDays(1));
        await Admin().CancelAsync(call.Id, new CancelCallRequest { Reason = "لغو" });

        // A refusal the domain wrote for a person, so it is the type that may travel to a screen — an ordinary
        // InvalidOperationException from a library would be a bug and would answer with the generic 500 instead.
        await Assert.ThrowsAsync<BusinessRuleException>(() => Admin().CompleteAsync(call.Id,
            new CompleteCallRequest
            {
                Outcome = CallOutcome.Connected,
                DurationMinutes = 4,
                Notes = "بی‌موضوع",
            }));
    }

    [Fact]
    public async Task Completing_a_call_without_a_write_permission_is_refused()
    {
        var contact = await ContactAsync("حامد", "طوقی");
        var call = await ScheduleAsync(contact, DateTime.UtcNow.AddHours(-1));

        var viewOnly = _h.Calls(CrmHarness.Acting(_h.RepId, UserRole.SalesRepresentative,
            Permissions.CallsView));

        await Assert.ThrowsAsync<ForbiddenException>(() => viewOnly.CompleteAsync(call.Id,
            new CompleteCallRequest
            {
                Outcome = CallOutcome.NoAnswer,
                DurationMinutes = 1,
                Notes = "پاسخ نداد",
            }));

        Assert.Equal(CallStatus.Planned, (await _h.RawCall(call.Id)).Status);
    }

    [Fact]
    public async Task Tasks_are_completed_once_and_their_reminders_are_dismissed()
    {
        var admin = _h.As("admin");
        var contact = await ContactAsync("الهام", "صادقی");
        var task = await _h.Tasks(admin).CreateAsync(new CreateTaskRequest
        {
            Title = "ارسال پیش‌فاکتور",
            ContactId = contact,
            DueAtUtc = DateTime.UtcNow.AddDays(1),
            OwnerId = _h.RepId,
            Priority = Priority.High,
            ReminderMinutesBefore = 20,
        });

        Assert.NotNull(_h.Db.Reminders.AsNoTracking().FirstOrDefault(r => r.TaskId == task.Id));

        var done = await _h.Tasks(admin).CompleteAsync(task.Id);
        Assert.Equal(TaskItemStatus.Completed, done.Status);
        Assert.NotNull(done.CompletedAtUtc);

        var reminder = _h.Db.Reminders.AsNoTracking().Single(r => r.TaskId == task.Id);
        Assert.True(reminder.IsSent);
        Assert.True(reminder.IsRead);

        // idempotent: completing again is a no-op, not a second timeline entry
        var again = await _h.Tasks(admin).CompleteAsync(task.Id);
        Assert.Equal(TaskItemStatus.Completed, again.Status);

        var reopened = await _h.Tasks(admin).ReopenAsync(task.Id);
        Assert.Equal(TaskItemStatus.Open, reopened.Status);
        Assert.Null(reopened.CompletedAtUtc);
    }

    [Fact]
    public async Task An_overdue_task_is_flagged_from_its_due_date()
    {
        var admin = _h.As("admin");
        var task = await _h.Tasks(admin).CreateAsync(new CreateTaskRequest
        {
            Title = "پیگیری معوق",
            DueAtUtc = DateTime.UtcNow.AddDays(-2),
            OwnerId = _h.RepId,
        });

        Assert.True(task.IsOverdue);

        var list = await _h.Tasks(admin).ListAsync(new TaskFilters { OnlyOverdue = true, PageSize = 50 });
        Assert.Contains(task.Id, list.Items.Select(t => t.Id));
    }
}
