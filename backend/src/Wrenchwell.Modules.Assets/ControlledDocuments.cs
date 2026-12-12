using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 9 R5 controlled register (PEN-36, D16; contract R5Support T7): a non-asset document (a plan, a policy) registered with its type, its
/// site (or organization-wide), an owner (required) and a review interval and due date. The register row's document has owner kind register
/// and the same revision rules as an asset document (approved revision 1, later revisions supersede, approved revisions frozen). A review
/// moves the due date by the interval; a retired row keeps its document and every revision readable and gets no more reminders; nothing is
/// deleted. Reads and changes are by the row's site (organization-wide: documents.* at any site); outside them the unknown-id 404.
/// </summary>
public sealed class ControlledDocumentService(AppDbContext db, IAuditWriter audit, IFileService files, IRetentionStamper retention, AssetAccess access, IClock clock,
    DocumentService documents, RestrictedDocuments restricted)
{
    public const string TypeList = "controlled document type";
    private const string Entity = "Controlled document";

    /// <summary>POST /controlled-documents (multipart): the register row, its document and revision 1 (approved); audited assets.controlleddocument.registered.</summary>
    public async Task<ControlledDocumentView> RegisterAsync(NewControlledDocument req, FileUpload upload, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (req.SiteId is { } site0) await access.EnsureAsync(Areas.Documents, Actions.Create, site0, "You cannot register documents at this site.", ct);
        else if (!await access.HasAsync(Areas.Documents, Actions.Create, ct)) throw new ForbiddenException("You cannot register documents.");
        if (req.OwnerUserId is null) throw new CodedException(422, AssetR5Codes.OwnerRequired, "Choose the owner of the document; every controlled document has one.",
            new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["ownerUserId"] = ["Choose the owner."] } });
        var errors = new Dictionary<string, string[]>();
        var title = AssetRecordGuard.Clean(req.Title);
        if (title is null) errors["title"] = ["Title is required."];
        else if (title.Length > 200) errors["title"] = ["Keep the title to 200 characters."];
        if (req.DocumentTypeValueId is not { } typeId || !await TypeExistsAsync(typeId, ct)) errors["documentTypeValueId"] = ["Choose a document type from the list."];
        if (req.SiteId is { } s && !await db.Set<Site>().AsNoTracking().AnyAsync(x => x.Id == s, ct)) errors["siteId"] = ["Choose a site."];
        if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == req.OwnerUserId && u.Status == "active", ct)) errors["ownerUserId"] = ["Choose an active person as the owner."];
        if (req.ReviewIntervalMonths is not (>= 1 and <= 120)) errors["reviewIntervalMonths"] = ["Use 1 to 120 months."];
        if (req.ReviewDueOn is null) errors["reviewDueOn"] = ["Give the first review date."];
        var description = AssetRecordGuard.Clean(req.Description);
        if (description is { Length: > 2000 }) errors["description"] = ["Keep the description to 2000 characters."];
        if (errors.Count > 0) throw new ValidationException(errors); // nothing is stored

        var docId = Ids.New();
        var stored = await files.StoreUploadAsync(upload, DocumentService.RecordType, docId, "file", ct);
        var doc = new Document
        {
            OrgId = orgId, Id = docId, OwnerKind = R5Values.OwnerRegister, Title = title!, CategoryValueId = req.DocumentTypeValueId!.Value, CurrentRevisionNo = 1,
            Description = description, Status = "current",
        };
        db.Add(doc);
        await db.SaveChangesAsync(ct);
        db.Add(documents.FirstRevision(orgId, docId, stored.Id, null, req.EffectiveDate));
        var row = new ControlledDocument
        {
            Id = Ids.New(), DocumentId = docId, DocumentTypeValueId = req.DocumentTypeValueId!.Value, SiteId = req.SiteId, OwnerUserId = req.OwnerUserId!.Value,
            ReviewIntervalMonths = req.ReviewIntervalMonths!.Value, ReviewDueOn = req.ReviewDueOn!.Value, Status = R5Values.RegisterActive,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("document.added", DocumentService.RecordType, docId, null, new
        {
            controlled_document_id = row.Id, title, owner_kind = R5Values.OwnerRegister, revision_no = 1, file_id = stored.Id, file_name = stored.OriginalName, sha256 = stored.Sha256,
        }, SiteId: req.SiteId), ct);
        await audit.WriteAsync(new AuditEntry(AssetR5Events.RegisterRegistered, AssetR5EntityTypes.ControlledDocument, row.Id, null, new
        {
            document_id = docId, title, document_type_value_id = row.DocumentTypeValueId, site_id = row.SiteId, owner_user_id = row.OwnerUserId,
            review_interval_months = row.ReviewIntervalMonths, review_due_on = row.ReviewDueOn,
        }, SiteId: req.SiteId), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    /// <summary>GET /controlled-documents[?overdue=true]: the register rows of the caller's sites (organization-wide rows to any documents.view holder).</summary>
    public async Task<IReadOnlyList<ControlledDocumentView>> ListAsync(bool? overdue, CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Areas.Documents, Actions.View, ct);
        if (sites is { Count: 0 }) return [];
        var q = db.Set<ControlledDocument>().AsNoTracking();
        if (sites is not null) q = q.Where(c => c.SiteId == null || sites.Contains(c.SiteId.Value));
        var hidden = (await restricted.HiddenTypeValueIdsAsync(ct)).ToList(); // Run 15 R3 (REC-46): restricted types are never listed (no existence oracle)
        if (hidden.Count > 0) q = q.Where(c => !hidden.Contains(c.DocumentTypeValueId));
        var rows = await q.OrderBy(c => c.ReviewDueOn).ThenBy(c => c.Id).Take(1000).ToListAsync(ct);
        var views = await ViewsAsync(rows, ct);
        return overdue == true ? [.. views.Where(v => v.Overdue)] : views;
    }

    public async Task<ControlledDocumentView> GetAsync(Guid id, CancellationToken ct = default) => (await ViewsAsync([await VisibleAsync(id, track: false, ct)], ct))[0];

    /// <summary>POST /controlled-documents/{id}/review {reviewedOn, rowVersion}: the next due date is the review date plus the interval; audited assets.controlleddocument.reviewed.</summary>
    public async Task<ControlledDocumentView> ReviewAsync(Guid id, ReviewControlledDocument req, CancellationToken ct = default)
    {
        var row = await VisibleAsync(id, track: true, ct);
        await EnsureAsync(row, Actions.Edit, ct);
        if (row.Status != R5Values.RegisterActive) throw new CodedException(409, AssetR5Codes.RegisterRetired, "This controlled document is retired; it is no longer reviewed.");
        if (req.ReviewedOn is not { } on) throw new ValidationException("reviewedOn", "Give the date of the review.");
        // R5-FIX R5-8: the row version is required (stale: 409) and a review is not dated before the last one; nothing is stored otherwise
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != row.RowVersion)
            throw new CodedException(409, AssetR5Codes.ConcurrentUpdate, "This controlled document was reviewed or changed by someone else. Reload and try again.");
        if (on > await TodayAsync(row, ct)) throw new ValidationException("reviewedOn", "The review date cannot be in the future.");
        if (row.LastReviewedOn is { } last && on < last)
            throw new ValidationException("reviewedOn", $"The review date cannot be before the last review ({last.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}).");
        var before = new { review_due_on = row.ReviewDueOn, last_reviewed_on = row.LastReviewedOn };
        row.LastReviewedOn = on;
        row.LastReviewedBy = access.ActorId;
        row.ReviewDueOn = on.AddMonths(row.ReviewIntervalMonths);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AssetR5Events.RegisterReviewed, AssetR5EntityTypes.ControlledDocument, row.Id, before,
            new { review_due_on = row.ReviewDueOn, last_reviewed_on = on, reviewed_by = access.ActorId }, SiteId: row.SiteId, FieldName: "review_due_on"), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    /// <summary>POST /controlled-documents/{id}/retire {reason}: retired (no more reminders); the document is archived, its revisions stay readable and frozen.</summary>
    public async Task<ControlledDocumentView> RetireAsync(Guid id, RetireControlledDocument req, CancellationToken ct = default)
    {
        var row = await VisibleAsync(id, track: true, ct);
        await EnsureAsync(row, Actions.Administer, ct);
        if (row.Status != R5Values.RegisterActive) throw new CodedException(409, AssetR5Codes.RegisterRetired, "This controlled document is already retired.");
        var reason = AssetRecordGuard.Clean(req.Reason) ?? throw new ValidationException("reason", "Give the reason for retiring.");
        if (reason.Length > 1000) throw new ValidationException("reason", "Keep the reason to 1000 characters.");
        var now = clock.UtcNow;
        row.Status = R5Values.RegisterRetired;
        row.RetiredAt = now;
        row.RetiredBy = access.ActorId;
        row.RetireReason = reason;
        await db.SaveChangesAsync(ct);
        await retention.StampAsync(AssetR5EntityTypes.ControlledDocument, row.Id, now, ct);
        await audit.WriteAsync(new AuditEntry(AssetR5Events.RegisterRetired, AssetR5EntityTypes.ControlledDocument, row.Id, new { status = R5Values.RegisterActive },
            new { status = row.Status, document_id = row.DocumentId, retired_at = now }, reason, row.SiteId, "status"), ct);
        var doc = await db.Set<Document>().SingleAsync(d => d.Id == row.DocumentId, ct);
        if (doc.Status != "archived") await documents.ArchiveCoreAsync(doc, reason, row.SiteId, ct);
        return (await ViewsAsync([row], ct))[0];
    }

    /// <summary>PUT /controlled-documents/{id}/owner: a new owner (an active person); audited assets.controlleddocument.owner_changed (A15).</summary>
    public async Task<ControlledDocumentView> ChangeOwnerAsync(Guid id, ChangeControlledDocumentOwner req, CancellationToken ct = default)
    {
        var row = await VisibleAsync(id, track: true, ct);
        await EnsureAsync(row, Actions.Edit, ct);
        if (row.Status != R5Values.RegisterActive) throw new CodedException(409, AssetR5Codes.RegisterRetired, "This controlled document is retired.");
        if (req.OwnerUserId is not { } owner) throw new CodedException(422, AssetR5Codes.OwnerRequired, "Choose the owner of the document; every controlled document has one.");
        if (req.RowVersion is not { } rv || rv != row.RowVersion) throw new ConcurrencyException();
        if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == owner && u.Status == "active", ct)) throw new ValidationException("ownerUserId", "Choose an active person as the owner.");
        if (owner == row.OwnerUserId) return (await ViewsAsync([row], ct))[0];
        var before = row.OwnerUserId;
        row.OwnerUserId = owner;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AssetR5Events.RegisterOwnerChanged, AssetR5EntityTypes.ControlledDocument, row.Id, new { owner_user_id = before },
            new { owner_user_id = owner }, SiteId: row.SiteId, FieldName: "owner_user_id"), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    private async Task<ControlledDocument> VisibleAsync(Guid id, bool track, CancellationToken ct)
    {
        var q = track ? db.Set<ControlledDocument>() : db.Set<ControlledDocument>().AsNoTracking();
        var row = await q.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (!await documents.HasAsync(row.SiteId, Actions.View, ct)) throw new NotFoundException(Entity);
        if ((await restricted.HiddenTypeValueIdsAsync(ct)).Contains(row.DocumentTypeValueId)) throw new NotFoundException(Entity); // Run 15 R3 (REC-46)
        return row;
    }

    private async Task EnsureAsync(ControlledDocument row, string action, CancellationToken ct)
    {
        if (!await documents.HasAsync(row.SiteId, action, ct)) throw new ForbiddenException("You do not have permission to change this controlled document.");
    }

    private async Task<DateOnly> TodayAsync(ControlledDocument row, CancellationToken ct) =>
        row.SiteId is { } s ? await R5Reads.LocalDateAsync(db, s, clock.UtcNow, ct) : await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);

    private Task<bool> TypeExistsAsync(Guid valueId, CancellationToken ct) =>
        (from v in db.Set<ConfigListValue>().AsNoTracking()
         join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
         where v.Id == valueId && v.Active && l.NameNormalized == TypeList
         select v.Id).AnyAsync(ct);

    private async Task<List<ControlledDocumentView>> ViewsAsync(IReadOnlyList<ControlledDocument> rows, CancellationToken ct)
    {
        var docIds = rows.Select(r => r.DocumentId).ToList();
        var docs = await db.Set<Document>().AsNoTracking().Where(d => docIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        var typeIds = rows.Select(r => r.DocumentTypeValueId).Distinct().ToList();
        var types = await db.Set<ConfigListValue>().AsNoTracking().Where(v => typeIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        var names = await AssetRecordGuard.NamesAsync(db, rows.Select(r => r.OwnerUserId), ct);
        var siteIds = rows.Where(r => r.SiteId != null).Select(r => r.SiteId!.Value).Distinct().ToList();
        var siteNames = await db.Set<LocationNode>().AsNoTracking().Where(n => siteIds.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var orgToday = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var todays = await R5Reads.LocalDatesAsync(db, siteIds, clock.UtcNow, ct);
        return [.. rows.Select(r =>
        {
            var today = r.SiteId is { } s ? todays.GetValueOrDefault(s, orgToday) : orgToday;
            var d = docs.GetValueOrDefault(r.DocumentId);
            return new ControlledDocumentView(r.Id, r.DocumentId, d?.Title ?? string.Empty, r.DocumentTypeValueId, types.GetValueOrDefault(r.DocumentTypeValueId), r.SiteId,
                r.SiteId is { } sid ? siteNames.GetValueOrDefault(sid) : null, r.OwnerUserId, names.GetValueOrDefault(r.OwnerUserId), r.ReviewIntervalMonths, r.ReviewDueOn,
                r.LastReviewedOn, r.Status, r.Status == R5Values.RegisterActive && r.ReviewDueOn < today, d?.CurrentRevisionNo, r.RetiredAt, r.RowVersion);
        })];
    }
}

/// <summary>
/// Run 9 R5 ControlledDocumentReminderJobs work (PEN-36-AC2, K536, T4): for each active register row, each lead day of
/// documents.review_reminder_days (lead_days, default 30 and 7) whose day has come and whose review date has not passed is claimed once in
/// app.reminder_log (item type controlled_document, threshold = the lead days) to the owner; R5-FIX R5-7: one controlled_document_review_due
/// notice and one assets.controlleddocument.review_reminder_sent row per sweep for the smallest lead due, the larger due leads claimed silently. The claim's site is the row's site, else the owner's primary site, else the
/// organization's first site (K536); the day is that site's local date.
/// </summary>
public sealed class ControlledDocumentReminders(AppDbContext db, IAuditWriter audit, IClock clock, RuleLookup rules, INotifier notifier, ILogger<ControlledDocumentReminders> log)
{
    public const string ItemType = "controlled_document";
    public const string RuleSet = "documents.review_reminder_days";
    public const string LeadKey = "lead_days";

    [RuleGoverned] // lead days from documents.review_reminder_days
    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var now = clock.UtcNow;
        var leads = await LeadsAsync(now, ct);
        if (leads.Count == 0) return 0;
        var rows = await (from c in db.Set<ControlledDocument>().AsNoTracking()
                          join d in db.Set<Document>().AsNoTracking() on c.DocumentId equals d.Id
                          join u in db.Set<AppUser>().AsNoTracking() on c.OwnerUserId equals u.Id
                          where c.Status == R5Values.RegisterActive && u.Status == "active"
                          select new { c.Id, c.SiteId, c.OwnerUserId, c.ReviewDueOn, d.Title, u.PrimarySiteId }).ToListAsync(ct);
        if (rows.Count == 0) return 0;
        var firstSite = await db.Set<Site>().AsNoTracking().OrderBy(s => s.CreatedAt).ThenBy(s => s.Id).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        var sited = rows.Select(r => (Row: r, Site: r.SiteId ?? r.PrimarySiteId ?? firstSite)).Where(x => x.Site is not null).ToList();
        var todays = await R5Reads.LocalDatesAsync(db, [.. sited.Select(x => x.Site!.Value)], now, ct); // one read for every site (R5-FIX R5-7)
        var sent = 0;
        foreach (var (r, siteOf) in sited)
        {
            var site = siteOf!.Value;
            if (!todays.TryGetValue(site, out var today) || today > r.ReviewDueOn) continue;
            // R5-FIX R5-7: one notice per sweep for the smallest lead due; the larger leads due are claimed silently (suppressed: covered by it)
            var dueLeads = leads.Where(l => today >= r.ReviewDueOn.AddDays(-l)).OrderBy(l => l).ToList();
            for (var i = 0; i < dueLeads.Count; i++)
            {
                var lead = dueLeads[i];
                var threshold = lead.ToString(CultureInfo.InvariantCulture);
                var id = Ids.New();
                var me = SystemActor.Id;
                var claimed = await db.Database.SqlQuery<Guid>($"""
                    INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
                    VALUES ({org}, {id}, {ItemType}, {r.Id}, {threshold}, {r.ReviewDueOn}, {r.OwnerUserId}, {site}, {today}, 'immediate', {now}, {me}, {me})
                    ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
                    RETURNING id AS "Value"
                    """).ToListAsync(ct);
                if (claimed.Count == 0) continue;
                var row = await db.Set<ReminderLog>().SingleAsync(x => x.Id == claimed[0], ct);
                if (i > 0)
                {
                    row.State = "suppressed";
                    await db.SaveChangesAsync(ct);
                    continue;
                }

                var day = r.ReviewDueOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var result = await notifier.NotifyAsync(new NotifyRequest(AssetR5NoticeTypes.ReviewDue, [r.OwnerUserId],
                    new Dictionary<string, string> { ["title"] = r.Title, ["date"] = day }, AssetR5EntityTypes.ControlledDocument, r.Id,
                    $"{AssetR5NoticeTypes.ReviewDue}:{r.Id:N}:{day}:{threshold}"), ct);
                var notice = result.Recipients.FirstOrDefault(x => x.UserId == r.OwnerUserId);
                row.State = notice is null ? "suppressed" : "sent";
                row.SentAt = notice is null ? null : now;
                row.NotificationId = notice?.NotificationId;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(AssetR5Events.RegisterReminderSent, AssetR5EntityTypes.ControlledDocument, r.Id, null,
                    new { lead_days = lead, review_due_on = r.ReviewDueOn, recipient_user_id = r.OwnerUserId, site_id = site, notified = notice is not null }, SiteId: r.SiteId), ct);
                sent++;
            }
        }

        if (sent > 0) log.LogInformation("Controlled document review reminders: {Count} sent", sent);
        return sent;
    }

    private async Task<List<int>> LeadsAsync(DateTimeOffset now, CancellationToken ct)
    {
        var rule = await rules.TryGetAsync(RuleSet, LeadKey, DateOnly.FromDateTime(now.UtcDateTime), ct);
        if (rule?.Json is not { } json) return [];
        try
        {
            return [.. (System.Text.Json.JsonSerializer.Deserialize<int[]>(json) ?? []).Where(l => l >= 0).Distinct()];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }
}
