using Microsoft.EntityFrameworkCore;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Domain.Common;

namespace Orbit.Infrastructure.Services;

public class NoteService(OrbitDbContext db, ICurrentUser currentUser)
    : ServiceBase(db, currentUser), INoteService
{
    private const int BodyLimit = 8000;

    /// <summary>A note row is longer than a timeline body, so the mirror is clipped.</summary>
    private const int TimelineBodyLimit = 4000;

    public async Task<IReadOnlyList<NoteDto>> ListForAsync(Guid? leadId, Guid? accountId, Guid? contactId,
        Guid? opportunityId, CancellationToken ct = default)
    {
        if (leadId is null && accountId is null && contactId is null && opportunityId is null) return [];

        RequireView(leadId, accountId, contactId, opportunityId);
        await EnsureTargetsAsync(leadId, accountId, contactId, opportunityId, ct);

        // One wall per screen: the note is linked to every record it touches, so a
        // record panel asks for one id and a combined view asks for several.
        var notes = await Db.Notes.AsNoTracking()
            .Where(n => (leadId != null && n.LeadId == leadId)
                        || (accountId != null && n.AccountId == accountId)
                        || (contactId != null && n.ContactId == contactId)
                        || (opportunityId != null && n.OpportunityId == opportunityId))
            .OrderByDescending(n => n.CreatedAtUtc)
            .Take(ListQuery.MaxPageSize)
            .ToListAsync(ct);

        var names = await UserNamesAsync(ct);
        return notes.Select(n => Map(n, names)).ToList();
    }

    public async Task<NoteDto> CreateAsync(CreateNoteRequest request, CancellationToken ct = default)
    {
        if (request.LeadId is null && request.AccountId is null && request.ContactId is null &&
            request.OpportunityId is null)
            throw new DomainRuleException("یادداشت باید به سرنخ، مشتری، مخاطب یا فرصت متصل باشد.");

        var body = ValidatedBody(request.Body);
        RequireEdit(request.LeadId, request.AccountId, request.ContactId, request.OpportunityId);
        await EnsureTargetsAsync(request.LeadId, request.AccountId, request.ContactId, request.OpportunityId, ct);

        var note = new Note
        {
            Body = body,
            AuthorId = ActorId,
            LeadId = request.LeadId,
            AccountId = request.AccountId,
            ContactId = request.ContactId,
            OpportunityId = request.OpportunityId,
            IsPinned = request.Pin
        };

        var now = DateTime.UtcNow;
        Db.Notes.Add(note);
        AddTimeline(note, "یادداشت اضافه شد", now);
        await Db.SaveChangesAsync(ct);

        return await GetAsync(note.Id, ct);
    }

    public async Task<NoteDto> UpdateAsync(Guid id, CreateNoteRequest request, CancellationToken ct = default)
    {
        var note = await Db.Notes.FirstOrDefaultAsync(n => n.Id == id, ct)
                   ?? throw new NotFoundException(nameof(Note), id);
        RequireNoteAccess(note);

        // Links are fixed at creation: moving a note between records would split its history.
        var body = ValidatedBody(request.Body);
        var now = DateTime.UtcNow;
        note.Body = body;
        note.IsPinned = request.Pin;
        AddTimeline(note, "یادداشت بروزرسانی شد", now);
        await Db.SaveChangesAsync(ct);

        return await GetAsync(note.Id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var note = await Db.Notes.FirstOrDefaultAsync(n => n.Id == id, ct)
                   ?? throw new NotFoundException(nameof(Note), id);
        RequireNoteAccess(note);

        Db.Notes.Remove(note);

        // The timeline entry repeats the text, so it goes away with the note.
        var now = DateTime.UtcNow;
        await Db.Activities.Where(a => a.NoteId == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.IsDeleted, true)
                .SetProperty(a => a.DeletedAtUtc, now), ct);
        await Db.SaveChangesAsync(ct);
    }

    private async Task<NoteDto> GetAsync(Guid id, CancellationToken ct)
    {
        var note = await Db.Notes.AsNoTracking().Include(n => n.Author).FirstOrDefaultAsync(n => n.Id == id, ct)
                   ?? throw new NotFoundException(nameof(Note), id);
        var names = await UserNamesAsync(ct);
        return Map(note, names);
    }

    private void AddTimeline(Note note, string title, DateTime now)
        => Db.Activities.Add(Activity.Create(ActivityType.Note, title, now, ActorId,
            body: Clip(note.Body, TimelineBodyLimit), leadId: note.LeadId, accountId: note.AccountId,
            contactId: note.ContactId, opportunityId: note.OpportunityId, noteId: note.Id));

    private void RequireView(Guid? leadId, Guid? accountId, Guid? contactId, Guid? opportunityId)
    {
        if (leadId is not null) Require(Permissions.LeadsView);
        if (accountId is not null) Require(Permissions.AccountsView);
        if (contactId is not null) Require(Permissions.ContactsView);
        if (opportunityId is not null) Require(Permissions.DealsView);
    }

    private void RequireEdit(Guid? leadId, Guid? accountId, Guid? contactId, Guid? opportunityId)
    {
        if (leadId is not null) Require(Permissions.LeadsEdit);
        if (accountId is not null) Require(Permissions.AccountsEdit);
        if (contactId is not null) Require(Permissions.ContactsEdit);
        if (opportunityId is not null) Require(Permissions.DealsEdit);
    }

    private void RequireNoteAccess(Note note)
    {
        var linked = note.LeadId is not null || note.AccountId is not null || note.ContactId is not null ||
                     note.OpportunityId is not null;
        if (linked)
        {
            RequireEdit(note.LeadId, note.AccountId, note.ContactId, note.OpportunityId);
            return;
        }

        // A note that lost every record is invisible in the UI: only its author
        // or somebody who manages the team may clean it up.
        if (note.AuthorId != ActorId) Require(Permissions.TeamManage);
    }

    private async Task EnsureTargetsAsync(Guid? leadId, Guid? accountId, Guid? contactId, Guid? opportunityId,
        CancellationToken ct)
    {
        await RequireTargetAsync(Db.Leads, leadId, nameof(Lead), ct);
        await RequireTargetAsync(Db.Accounts, accountId, nameof(Account), ct);
        await RequireTargetAsync(Db.Contacts, contactId, nameof(Contact), ct);
        await RequireTargetAsync(Db.Opportunities, opportunityId, nameof(Opportunity), ct);
    }

    /// <summary>A note may only point at a record the caller is allowed to see.</summary>
    private async Task RequireTargetAsync<TEntity>(DbSet<TEntity> set, Guid? id, string name, CancellationToken ct)
        where TEntity : EntityBase, IOwned
    {
        if (id is not { } target) return;
        var owner = await set.Where(e => e.Id == target).Select(e => (Guid?)e.OwnerId).FirstOrDefaultAsync(ct)
                    ?? throw new NotFoundException(name, target);
        RequireVisible(owner, name, target);
    }

    private string ValidatedBody(string? value)
    {
        var body = Clean(value) ?? throw new DomainRuleException("قبل از ذخیره یادداشت، متنی بنویسید.");
        if (body.Length > BodyLimit)
            throw new DomainRuleException($"متن یادداشت حداکثر {BodyLimit} نویسه است.");
        return body;
    }

    private static NoteDto Map(Note note, IReadOnlyDictionary<Guid, string> names)
        => new(note.Id, note.Body, note.AuthorId, names.GetValueOrDefault(note.AuthorId, "—"), note.IsPinned,
            note.LeadId, note.AccountId, note.ContactId, note.OpportunityId, note.CreatedAtUtc, note.UpdatedAtUtc);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Clip(string? value, int max)
        => string.IsNullOrEmpty(value) || value.Length <= max ? value! : value[..max];
}
