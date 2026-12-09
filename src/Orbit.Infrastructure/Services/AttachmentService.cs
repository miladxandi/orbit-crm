using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// Files kept on the local disk under a configurable root, linked to one CRM record.
/// The database stores a path relative to that root, so the storage can be moved
/// without rewriting rows.
/// </summary>
public class AttachmentService(OrbitDbContext db, ICurrentUser currentUser, IConfiguration config)
    : ServiceBase(db, currentUser), IAttachmentService
{
    private const long MaxBytes = 20L * 1024 * 1024;
    private const int BufferSize = 81920;

    private static readonly Dictionary<string, string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".doc"] = "application/msword",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xls"] = "application/vnd.ms-excel",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ppt"] = "application/vnd.ms-powerpoint",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".zip"] = "application/zip",
        [".csv"] = "text/csv",
        [".txt"] = "text/plain"
    };

    private readonly string root = ResolveRoot(config);

    private enum EntityKind
    {
        Lead,
        Account,
        Contact,
        Opportunity
    }

    private sealed record Target(EntityKind Kind, Guid Id, string Folder, string ViewPermission,
        string EditPermission, Guid OwnerId, string Label);

    public async Task<IReadOnlyList<AttachmentDto>> ListForAsync(Guid? leadId, Guid? accountId, Guid? contactId,
        Guid? opportunityId, CancellationToken ct = default)
    {
        if (CountTargets(leadId, accountId, contactId, opportunityId) == 0) return [];

        // Reading a file list follows the record's view permission; uploads need edit.
        var target = await ResolveAsync(leadId, accountId, contactId, opportunityId, ct);
        Require(target.ViewPermission);
        RequireVisible(target.OwnerId, target.Kind.ToString(), target.Id);

        var rows = target.Kind switch
        {
            EntityKind.Lead => await Db.Attachments.AsNoTracking().Where(a => a.LeadId == target.Id)
                .OrderByDescending(a => a.CreatedAtUtc).ToListAsync(ct),
            EntityKind.Account => await Db.Attachments.AsNoTracking().Where(a => a.AccountId == target.Id)
                .OrderByDescending(a => a.CreatedAtUtc).ToListAsync(ct),
            EntityKind.Contact => await Db.Attachments.AsNoTracking().Where(a => a.ContactId == target.Id)
                .OrderByDescending(a => a.CreatedAtUtc).ToListAsync(ct),
            _ => await Db.Attachments.AsNoTracking().Where(a => a.OpportunityId == target.Id)
                .OrderByDescending(a => a.CreatedAtUtc).ToListAsync(ct)
        };

        var names = await UserNamesAsync(ct);
        return rows.Select(a => Map(a, a.CreatedById is { } by ? names.GetValueOrDefault(by) : null)).ToList();
    }

    public async Task<AttachmentDto> UploadAsync(Guid? leadId, Guid? accountId, Guid? contactId,
        Guid? opportunityId, string fileName, string contentType, Stream content, CancellationToken ct = default)
    {
        var target = await ResolveAsync(leadId, accountId, contactId, opportunityId, ct);
        Require(target.EditPermission);
        RequireVisible(target.OwnerId, target.Kind.ToString(), target.Id);

        var original = DisplayFileName(fileName);
        var extension = Path.GetExtension(original).ToLowerInvariant();
        // contentType is deliberately ignored: the type we store comes from the extension.
        if (!AllowedExtensions.TryGetValue(extension, out var storedType))
            throw new DomainRuleException(
                $"فایل با نوع «{(extension.Length > 1 ? extension[1..] : "ناشناخته")}» قابل بارگذاری نیست.");

        Directory.CreateDirectory(Path.Combine(root, target.Folder));
        var storedPath = Path.Combine(target.Folder, $"{Guid.NewGuid():N}{extension}");
        var absolute = Path.Combine(root, storedPath);

        long size;
        string sha256;
        try
        {
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var output = new FileStream(absolute, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                BufferSize, FileOptions.Asynchronous);

            var buffer = new byte[BufferSize];
            var total = 0L;
            int read;
            while ((read = await content.ReadAsync(buffer, ct)) > 0)
            {
                total += read;
                if (total > MaxBytes)
                    throw new DomainRuleException("حجم فایل بیشتر از سقف ۲۰ مگابایت است.");

                hasher.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
            }

            size = total;
            sha256 = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        }
        catch
        {
            TryDeletePhysical(absolute);
            throw;
        }

        var attachment = new Attachment
        {
            FileName = original,
            ContentType = storedType,
            SizeBytes = size,
            StoragePath = storedPath,
            Sha256 = sha256,
            LeadId = target.Id,
            AccountId = target.Id,
            ContactId = target.Id,
            OpportunityId = target.Id
        };
        ClearOtherLinks(attachment, target.Kind);

        var now = DateTime.UtcNow;
        Db.Attachments.Add(attachment);
        Db.Activities.Add(Activity.Create(ActivityType.File, $"فایل بارگذاری شد: {attachment.FileName}", now, ActorId,
            body: $"{OriginalSize(size)} به {target.Label} پیوست شد.", leadId: attachment.LeadId,
            accountId: attachment.AccountId, contactId: attachment.ContactId,
            opportunityId: attachment.OpportunityId,
            metadata: new { fileName = attachment.FileName, sizeBytes = size, sha256 }));

        await Db.SaveChangesAsync(ct);
        return Map(attachment, Current.DisplayName);
    }

    public async Task<(AttachmentDto Meta, Stream Content)> OpenAsync(Guid id, CancellationToken ct = default)
    {
        var attachment = await Db.Attachments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct)
                         ?? throw new NotFoundException(nameof(Attachment), id);

        var target = await TargetOfAsync(attachment, ct);
        Require(target.ViewPermission);
        RequireVisible(target.OwnerId, target.Kind.ToString(), target.Id);

        var absolute = PhysicalPath(attachment.StoragePath);
        if (!File.Exists(absolute)) throw new NotFoundException(nameof(Attachment), attachment.FileName);

        var creator = attachment.CreatedById is { } createdById
            ? await Db.Users.Where(u => u.Id == createdById).Select(u => u.DisplayName).FirstOrDefaultAsync(ct)
            : null;

        Stream stream = new FileStream(absolute, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return (Map(attachment, creator), stream);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var attachment = await Db.Attachments.FirstOrDefaultAsync(a => a.Id == id, ct)
                         ?? throw new NotFoundException(nameof(Attachment), id);

        var target = await TargetOfAsync(attachment, ct);
        Require(target.EditPermission);
        RequireVisible(target.OwnerId, target.Kind.ToString(), target.Id);

        var absolute = PhysicalPath(attachment.StoragePath);
        Db.Attachments.Remove(attachment);
        await Db.SaveChangesAsync(ct);

        // The row is hidden first; a leftover file is cleaned up best-effort and must never
        // turn a successful delete into an error.
        TryDeletePhysical(absolute);
    }

    private async Task<Target> ResolveAsync(Guid? leadId, Guid? accountId, Guid? contactId, Guid? opportunityId,
        CancellationToken ct)
    {
        if (CountTargets(leadId, accountId, contactId, opportunityId) != 1)
            throw new DomainRuleException("هر فایل فقط به یک رکورد متصل می‌شود: سرنخ، مشتری، مخاطب یا فرصت.");

        if (leadId is { } lead) return await LeadAsync(lead, ct);
        if (accountId is { } account) return await AccountAsync(account, ct);
        if (contactId is { } contact) return await ContactAsync(contact, ct);
        return await OpportunityAsync(opportunityId!.Value, ct);
    }

    private async Task<Target> TargetOfAsync(Attachment attachment, CancellationToken ct)
    {
        if (attachment.LeadId is { } lead) return await LeadAsync(lead, ct);
        if (attachment.AccountId is { } account) return await AccountAsync(account, ct);
        if (attachment.ContactId is { } contact) return await ContactAsync(contact, ct);
        if (attachment.OpportunityId is { } opportunity) return await OpportunityAsync(opportunity, ct);

        throw new DomainRuleException("این فایل به هیچ رکوردی متصل نیست.");
    }

    private async Task<Target> LeadAsync(Guid id, CancellationToken ct)
    {
        var row = await Db.Leads.Where(l => l.Id == id).Select(l => new { l.OwnerId, l.FullName })
            .FirstOrDefaultAsync(ct) ?? throw new NotFoundException(nameof(Lead), id);
        return new Target(EntityKind.Lead, id, "leads", Permissions.LeadsView, Permissions.LeadsEdit, row.OwnerId,
            row.FullName);
    }

    private async Task<Target> AccountAsync(Guid id, CancellationToken ct)
    {
        var row = await Db.Accounts.Where(a => a.Id == id).Select(a => new { a.OwnerId, a.Name })
            .FirstOrDefaultAsync(ct) ?? throw new NotFoundException(nameof(Account), id);
        return new Target(EntityKind.Account, id, "accounts", Permissions.AccountsView, Permissions.AccountsEdit,
            row.OwnerId, row.Name);
    }

    private async Task<Target> ContactAsync(Guid id, CancellationToken ct)
    {
        var row = await Db.Contacts.Where(c => c.Id == id)
            .Select(c => new { c.OwnerId, FullName = c.FirstName + " " + c.LastName })
            .FirstOrDefaultAsync(ct) ?? throw new NotFoundException(nameof(Contact), id);
        return new Target(EntityKind.Contact, id, "contacts", Permissions.ContactsView, Permissions.ContactsEdit,
            row.OwnerId, row.FullName);
    }

    private async Task<Target> OpportunityAsync(Guid id, CancellationToken ct)
    {
        var row = await Db.Opportunities.Where(o => o.Id == id).Select(o => new { o.OwnerId, o.Title })
            .FirstOrDefaultAsync(ct) ?? throw new NotFoundException(nameof(Opportunity), id);
        return new Target(EntityKind.Opportunity, id, "deals", Permissions.DealsView, Permissions.DealsEdit,
            row.OwnerId, row.Title);
    }

    private static int CountTargets(Guid? leadId, Guid? accountId, Guid? contactId, Guid? opportunityId)
        => new[] { leadId, accountId, contactId, opportunityId }.Count(x => x is not null);

    private static void ClearOtherLinks(Attachment attachment, EntityKind keep)
    {
        if (keep != EntityKind.Lead) attachment.LeadId = null;
        if (keep != EntityKind.Account) attachment.AccountId = null;
        if (keep != EntityKind.Contact) attachment.ContactId = null;
        if (keep != EntityKind.Opportunity) attachment.OpportunityId = null;
    }

    private static AttachmentDto Map(Attachment attachment, string? createdByName)
        => new(attachment.Id, attachment.FileName, attachment.ContentType, attachment.SizeBytes, attachment.LeadId,
            attachment.AccountId, attachment.ContactId, attachment.OpportunityId, attachment.CreatedAtUtc,
            createdByName, $"/api/attachments/{attachment.Id}/content");

    private static string ResolveRoot(IConfiguration config)
    {
        var configured = config["Orbit:Storage:Attachments"];
        var root = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(AppContext.BaseDirectory, "storage", "attachments")
            : configured;
        return Path.GetFullPath(root);
    }

    /// <summary>
    /// Turns the stored value into an absolute path and refuses anything escaping the root.
    /// </summary>
    private string PhysicalPath(string storedPath)
    {
        if (string.IsNullOrWhiteSpace(storedPath))
            throw new DomainRuleException("محل ذخیره این فایل ثبت نشده است.");

        var candidate = Path.IsPathRooted(storedPath) ? storedPath : Path.Combine(root, storedPath);
        var full = Path.GetFullPath(candidate);
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(full, root, comparison) || !full.StartsWith(prefix, comparison))
            throw new DomainRuleException("مسیر فایل ذخیره‌شده خارج از پوشه پیوست‌ها است.");

        return full;
    }

    /// <summary>
    /// Keeps the name readable for the user while removing anything that could act as a
    /// path. Letters of every script survive because the product is bilingual.
    /// </summary>
    private static string DisplayFileName(string? fileName)
    {
        var raw = (fileName ?? string.Empty).Trim();
        var separator = raw.LastIndexOfAny(['/', '\\']);
        var name = Path.GetFileName(separator >= 0 ? raw[(separator + 1)..] : raw);

        var kept = new char[name.Length];
        var length = 0;

        foreach (var ch in name)
        {
            if (char.IsControl(ch) || Array.IndexOf(Path.GetInvalidFileNameChars(), ch) >= 0) continue;
            kept[length++] = ch;
        }

        name = new string(kept, 0, length).Replace("..", ".", StringComparison.Ordinal).Trim().Trim('.');
        if (name.Length == 0) throw new DomainRuleException("فایل ارسالی نام قابل استفاده ندارد.");

        return name.Length <= 255 ? name : name[..255];
    }

    private static string OriginalSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024.0):0.#} MB"
    };

    private static void TryDeletePhysical(string absolute)
    {
        try
        {
            if (File.Exists(absolute)) File.Delete(absolute);
        }
        catch (IOException)
        {
            // The record is already gone; the orphan file is harmless and can be swept later.
        }
    }
}
