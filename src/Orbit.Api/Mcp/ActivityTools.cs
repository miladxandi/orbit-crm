using System.ComponentModel;
using ModelContextProtocol.Server;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.Api.Mcp;

[McpServerToolType]
public sealed class ActivityTools(
    ICurrentUser current,
    ICallService calls,
    ITaskService tasks,
    INoteService notes,
    IActivityService activity) : OrbitMcpTools(current)
{
    public sealed record CallPage(PagedResult<CallListItemDto> Page, CallBucketCounts? Counts);

    [McpServerTool(Name = "orbit_call_agenda", ReadOnly = true)]
    [Description("The caller's calling day in one call: due today, overdue, upcoming, recently completed, " +
                 "plus open and overdue tasks. Start here when asked what to do today.")]
    public Task<ActivityAgendaDto> Agenda(
        [Description("Which day, ISO-8601 (2026-12-08 or a full UTC instant). Defaults to today.")]
        string? dayUtc = null,
        CancellationToken ct = default)
        => calls.AgendaAsync(OptionalDate(dayUtc, "dayUtc"), ct);

    [McpServerTool(Name = "orbit_list_calls", ReadOnly = true)]
    [Description("Call log: planned, completed, missed and cancelled calls with outcome and duration.")]
    public async Task<CallPage> ListCalls(
        [Description("Free text over purpose, contact and customer.")] string? query = null,
        [Description("Today | Upcoming | Overdue | Completed.")] string? bucket = null,
        [Description("Planned | Completed | Cancelled | Missed.")] string? status = null,
        [Description("Outbound | Inbound.")] string? direction = null,
        [Description("Connected | NoAnswer | Voicemail | Rescheduled | WrongPerson | CallbackRequested.")]
        string? outcome = null,
        [Description("Customer id (GUID).")] string? accountId = null,
        [Description("Person id (GUID).")] string? contactId = null,
        [Description("Lead id (GUID).")] string? leadId = null,
        [Description("Deal id (GUID).")] string? opportunityId = null,
        [Description("Only calls linked to the signed-in caller.")] bool onlyMine = false,
        [Description("Newest page of this window: start instant, ISO-8601 UTC.")] string? fromUtc = null,
        [Description("End instant, ISO-8601 UTC.")] string? toUtc = null,
        [Description("1-based page number.")] int page = 1,
        [Description("Rows per page, 1-50. Default 10.")] int? pageSize = null,
        [Description("Also return the due-today / overdue / completed-this-week / upcoming counters.")]
        bool includeCounts = false,
        CancellationToken ct = default)
    {
        var filters = new CallFilters
        {
            Q = Optional(query),
            Dir = DirArg(null),
            Page = Page(page),
            PageSize = Size(pageSize),
            Bucket = OptionalEnum<CallBucket>(bucket, "bucket"),
            Status = OptionalEnum<CallStatus>(status, "status"),
            Direction = OptionalEnum<CallDirection>(direction, "direction"),
            Outcome = OptionalEnum<CallOutcome>(outcome, "outcome"),
            AccountId = OptionalGuid(accountId, "accountId"),
            ContactId = OptionalGuid(contactId, "contactId"),
            LeadId = OptionalGuid(leadId, "leadId"),
            OpportunityId = OptionalGuid(opportunityId, "opportunityId"),
            OnlyMine = onlyMine,
            FromUtc = OptionalUtc(fromUtc, "fromUtc"),
            ToUtc = OptionalUtc(toUtc, "toUtc")
        };

        var result = await calls.ListAsync(filters, ct);
        return new CallPage(result, includeCounts ? await calls.CountsAsync(ct) : null);
    }

    [McpServerTool(Name = "orbit_schedule_call")]
    [Description("Books a call against a lead, customer, person or deal. purpose and scheduledAtUtc are " +
                 "required; ownerId defaults to the caller. It appears in orbit_call_agenda and on the " +
                 "record timeline.")]
    public async Task<CallDto> ScheduleCall(ScheduleCallRequest input, CancellationToken ct = default)
    {
        NormalizeStrings(input);
        input.OwnerId ??= ActorId;
        Validate(input);
        return await calls.ScheduleAsync(input, ct);
    }

    [McpServerTool(Name = "orbit_complete_call")]
    [Description("Records what happened on a planned call and optionally schedules the follow-up call or " +
                 "task in the same step. outcome and notes are required.")]
    public Task<CallDto> CompleteCall(
        [Description("Call id (GUID).")] string id,
        [Description("Connected | NoAnswer | Voicemail | Rescheduled | WrongPerson | CallbackRequested.")]
        string outcome,
        [Description("What was said and agreed. Required, max 4000 characters.")] string notes,
        [Description("Call length in minutes, 0-1440.")] int durationMinutes = 0,
        [Description("Follow-up moment, ISO-8601 UTC. Omit to schedule nothing.")] string? followUpAtUtc = null,
        [Description("What the follow-up is about.")] string? followUpNote = null,
        [Description("Create the follow-up as a task instead of another call.")] bool followUpAsTask = false,
        [Description("Minutes before the follow-up to remind. Default 15.")]
        int followUpReminderMinutesBefore = 15,
        CancellationToken ct = default)
        => calls.CompleteAsync(RequiredGuid(id, "id"), new CompleteCallRequest
        {
            Outcome = RequiredEnum(outcome, CallOutcome.Connected, "outcome"),
            Notes = RequiredText(notes, "notes"),
            DurationMinutes = Math.Clamp(durationMinutes, 0, 1440),
            FollowUpAtUtc = OptionalUtc(followUpAtUtc, "followUpAtUtc"),
            FollowUpNote = Optional(followUpNote),
            FollowUpAsTask = followUpAsTask,
            FollowUpReminderMinutesBefore = Math.Max(0, followUpReminderMinutesBefore)
        }, ct);

    [McpServerTool(Name = "orbit_cancel_call")]
    [Description("Cancels a planned call and keeps the reason on the timeline.")]
    public Task<CallDto> CancelCall(
        [Description("Call id (GUID).")] string id,
        [Description("Why the call is off, e.g. مشتری تماس گرفت.")] string? reason = null,
        CancellationToken ct = default)
        => calls.CancelAsync(RequiredGuid(id, "id"), new CancelCallRequest { Reason = Optional(reason) }, ct);

    [McpServerTool(Name = "orbit_list_tasks", ReadOnly = true)]
    [Description("Lists tasks the caller can see, open ones by due date.")]
    public Task<PagedResult<TaskDto>> ListTasks(
        [Description("Free text over task title and the record it points at.")] string? query = null,
        [Description("Open | InProgress | Completed | Cancelled. Omit for everything not completed.")]
        string? status = null,
        [Description("Low | Medium | High.")] string? priority = null,
        [Description("Only tasks past their due moment.")] bool onlyOverdue = false,
        [Description("Customer id (GUID).")] string? accountId = null,
        [Description("Person id (GUID).")] string? contactId = null,
        [Description("Lead id (GUID).")] string? leadId = null,
        [Description("Deal id (GUID).")] string? opportunityId = null,
        [Description("Only tasks owned by the signed-in caller.")] bool onlyMine = false,
        [Description("Due window start, ISO-8601 UTC.")] string? dueFromUtc = null,
        [Description("Due window end, ISO-8601 UTC.")] string? dueToUtc = null,
        [Description("1-based page number.")] int page = 1,
        [Description("Rows per page, 1-50. Default 10.")] int? pageSize = null,
        CancellationToken ct = default)
    {
        var filters = new TaskFilters
        {
            Q = Optional(query),
            Dir = DirArg(null, "asc"),
            Page = Page(page),
            PageSize = Size(pageSize),
            Status = OptionalEnum<TaskItemStatus>(status, "status"),
            Priority = OptionalEnum<Priority>(priority, "priority"),
            OnlyOverdue = onlyOverdue,
            AccountId = OptionalGuid(accountId, "accountId"),
            ContactId = OptionalGuid(contactId, "contactId"),
            LeadId = OptionalGuid(leadId, "leadId"),
            OpportunityId = OptionalGuid(opportunityId, "opportunityId"),
            OwnerId = null,
            OnlyMine = onlyMine,
            DueFromUtc = OptionalUtc(dueFromUtc, "dueFromUtc"),
            DueToUtc = OptionalUtc(dueToUtc, "dueToUtc")
        };

        return tasks.ListAsync(filters, ct);
    }

    [McpServerTool(Name = "orbit_create_task")]
    [Description("Creates a task with a due date. title and dueAtUtc are required; ownerId defaults to the " +
                 "caller. Link it to a lead/customer/person/deal so it shows on that record.")]
    public async Task<TaskDto> CreateTask(CreateTaskRequest input, CancellationToken ct = default)
    {
        NormalizeStrings(input);
        input.OwnerId ??= ActorId;
        Validate(input);
        return await tasks.CreateAsync(input, ct);
    }

    [McpServerTool(Name = "orbit_complete_task")]
    [Description("Marks a task done.")]
    public Task<TaskDto> CompleteTask(
        [Description("Task id (GUID).")] string id, CancellationToken ct = default)
        => tasks.CompleteAsync(RequiredGuid(id, "id"), ct);

    [McpServerTool(Name = "orbit_list_notes", ReadOnly = true)]
    [Description("Notes on a record, pinned first. Give exactly one of leadId, customerId, personId, dealId.")]
    public Task<IReadOnlyList<NoteDto>> ListNotes(
        [Description("Lead id (GUID).")] string? leadId = null,
        [Description("Customer id (GUID).")] string? accountId = null,
        [Description("Person id (GUID).")] string? contactId = null,
        [Description("Deal id (GUID).")] string? opportunityId = null,
        CancellationToken ct = default)
        => notes.ListForAsync(OptionalGuid(leadId, "leadId"), OptionalGuid(accountId, "accountId"),
            OptionalGuid(contactId, "contactId"), OptionalGuid(opportunityId, "opportunityId"), ct);

    [McpServerTool(Name = "orbit_add_note")]
    [Description("Writes a note on a lead, customer, person or deal. body and one record id are required.")]
    public async Task<NoteDto> AddNote(CreateNoteRequest input, CancellationToken ct = default)
    {
        NormalizeStrings(input);
        Validate(input);
        return await notes.CreateAsync(input, ct);
    }

    [McpServerTool(Name = "orbit_timeline", ReadOnly = true)]
    [Description("Everything that happened on one record, newest first: calls, notes, stage moves, edits.")]
    public Task<IReadOnlyList<ActivityDto>> Timeline(
        [Description("lead | account (customer) | contact (person) | opportunity (deal).")] string entityKind,
        [Description("Record id (GUID).")] string id,
        [Description("Entries to return, 1-100. Default 30.")] int take = 30,
        CancellationToken ct = default)
        => activity.TimelineAsync(RequiredText(entityKind, "entityKind"), RequiredGuid(id, "id"),
            Math.Clamp(take, 1, 100), ct);

    [McpServerTool(Name = "orbit_activity_feed", ReadOnly = true)]
    [Description("The team's recent activity stream with today's counters. Empty result set is normal, not " +
                 "an error.")]
    public Task<ActivityFeedDto> Feed(
        [Description("Free text over the activity title.")] string? query = null,
        [Description("Call | Meeting | Note | Email | StatusChange | DealUpdate | Task | FollowUp | " +
                     "Conversion | RelationshipChange | File | Created.")] string? type = null,
        [Description("Customer id (GUID).")] string? accountId = null,
        [Description("Deal id (GUID).")] string? opportunityId = null,
        [Description("Only activity by this user id (GUID).")] string? ownerId = null,
        [Description("Only the signed-in caller's activity.")] bool onlyMine = false,
        [Description("Window start, ISO-8601 UTC.")] string? fromUtc = null,
        [Description("Window end, ISO-8601 UTC.")] string? toUtc = null,
        [Description("1-based page number.")] int page = 1,
        [Description("Rows per page, 1-50. Default 10.")] int? pageSize = null,
        [Description("Also return the calls/emails/notes/deals counters for the window.")]
        bool includeCounts = false,
        CancellationToken ct = default)
        => activity.FeedAsync(new ActivityFilters
        {
            Q = Optional(query),
            Dir = DirArg("desc"),
            Page = Page(page),
            PageSize = Size(pageSize),
            Type = OptionalEnum<ActivityType>(type, "type"),
            AccountId = OptionalGuid(accountId, "accountId"),
            OpportunityId = OptionalGuid(opportunityId, "opportunityId"),
            OwnerId = OptionalGuid(ownerId, "ownerId"),
            OnlyMine = onlyMine,
            FromUtc = OptionalUtc(fromUtc, "fromUtc"),
            ToUtc = OptionalUtc(toUtc, "toUtc"),
            IncludeCounts = includeCounts
        }, ct);
}
