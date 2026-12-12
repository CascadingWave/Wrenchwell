using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Documents on an asset with revision history (AST-19, fn-ast-documents; owner of record for documents, INV-04
/// consumes them). A document is added with its first revision; a correction is a new revision, never an overwrite
/// (the earlier revision stays readable and downloadable and is marked superseded). A document is archived, never
/// deleted (no delete route; the database refuses a delete inside retention). Files go through the upload rules of
/// IFileService and are always downloaded as attachments. Every change writes one audit event (PLT-22).
/// Run 9 R5 (PEN-35, PEN-36, AM-08; D16, K537): each revision has a state (draft, approved, superseded), an approver and an effective date; a
/// document that requires approval takes new revisions as drafts that a second person (documents.approve) approves; an approved revision is
/// frozen in the database (tg_document_revision_frozen); a document links to more assets, locations and asset classes (ended, never deleted);
/// a register document (owner kind register, PEN-36) is read and changed by the site of its register row (organization-wide: any site).
/// </summary>
public sealed class DocumentService(AppDbContext db, IAuditWriter audit, IFileService files, IRetentionStamper retention, AssetRecordGuard guard, IClock clock,
    Wrenchwell.Modules.Identity.Contracts.IQualificationScopeRevisionPort scopeRevisions, AssetAccess access, IActorContext actor, IRefusalAudit refusals,
    IProcedureHeaders headers, Wrenchwell.Modules.Identity.Contracts.IProcedureRetraining retraining, // Run 12 R1d (S6, S9, F515): the procedure revision signature and retraining
    RestrictedDocuments restricted) // Run 15 R3 (REC-46): restricted register document types and the download audit row
{
    public const string RecordType = "document";
    public const string CategoryArea = "documents";
    public const string CategoryList = "document category";
    private const string Entity = "Document";

    /// <summary>The site scope of a document: the asset's site, the register row's site, or none (organization-wide; any site of the caller).</summary>
    internal sealed record DocScope(Document Doc, Asset? Asset, LocationFacts? Location, Guid? SiteId, ControlledDocument? Register);

    public async Task<AssetDocumentsView> ListAsync(Guid assetId, CancellationToken ct = default)
    {
        var (asset, loc) = await guard.ViewAsync(assetId, Areas.Documents, ct);
        var docs = await db.Set<Document>().Where(d => d.AssetId == assetId).ToListAsync(ct);
        // Run 9 R5 (PEN-35-AC4): documents of other owners linked to this asset by an open link
        var linkedIds = await db.Set<DocumentLink>().AsNoTracking().Where(l => l.TargetKind == R5Values.SubjectAsset && l.TargetId == assetId && l.EndedAt == null)
            .Select(l => l.DocumentId).ToListAsync(ct);
        // R5-FIX R5-3: a linked document is listed only when its own site is visible to the caller
        var visible = await VisibleDocumentsAsync(db.Set<Document>(), ct);
        var linked = await visible.Where(d => linkedIds.Contains(d.Id) && d.AssetId != assetId).ToListAsync(ct);
        var rows = (await RowsAsync(docs, ct)).Concat((await RowsAsync(linked, ct)).Select(r => r with { Linked = true })).ToList();
        var categories = await CategoriesAsync(ct);
        var rules = await files.UploadRulesAsync(ct);
        var canAdd = await guard.WhyNotAsync(asset, loc, Areas.Documents, Actions.Create, ct);
        var canRevise = await guard.WhyNotAsync(asset, loc, Areas.Documents, Actions.Edit, ct);
        return new AssetDocumentsView(assetId,
            rows.OrderBy(r => r.Status == "archived").ThenBy(r => r.Title, StringComparer.OrdinalIgnoreCase).ToList(),
            categories.Select(c => new LookupItem(c.Id, c.Label, c.Active, c.Code)).ToList(),
            new UploadRulesView(rules.Extensions, rules.ContentTypes, rules.MaxBytes, rules.Citation),
            new DocumentPermissions(canAdd is null, canRevise is null, canRevise is null, canAdd ?? canRevise));
    }

    /// <summary>AST-19 S1: a document with its first revision; the file hash, size, uploader and time are recorded.</summary>
    public async Task<DocumentRow> AddAsync(Guid assetId, NewDocument req, FileUpload upload, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var (asset, loc) = await guard.ViewAsync(assetId, Areas.Documents, ct);
        await guard.EnsureChangeAsync(asset, loc, Areas.Documents, Actions.Create, ct);

        var errors = new Dictionary<string, string[]>();
        var title = AssetRecordGuard.Clean(req.Title);
        if (title is null) errors["title"] = ["Title is required."];
        else if (title.Length > 200) errors["title"] = ["Keep the title to 200 characters."];
        if (req.CategoryValueId is not { } categoryId) errors["categoryValueId"] = ["Choose a category."];
        else if (!(await CategoriesAsync(ct)).Any(c => c.Id == categoryId && c.Active)) errors["categoryValueId"] = ["Choose a category from the list."];
        var description = AssetRecordGuard.Clean(req.Description);
        if (description is { Length: > 2000 }) errors["description"] = ["Keep the description to 2000 characters."];
        var note = AssetRecordGuard.Clean(req.RevisionNote);
        if (note is { Length: > 500 }) errors["revisionNote"] = ["Keep the revision note to 500 characters."];
        if (errors.Count > 0) throw new ValidationException(errors); // nothing is stored when the form is invalid

        var id = Ids.New();
        var stored = await files.StoreUploadAsync(upload, RecordType, id, "file", ct);
        var doc = new Document
        {
            OrgId = orgId, Id = id, OwnerKind = "asset", AssetId = assetId, Title = title!, CategoryValueId = req.CategoryValueId!.Value, CurrentRevisionNo = 1,
            Description = description, Status = "current",
        };
        db.Add(doc);
        await db.SaveChangesAsync(ct);
        db.Add(FirstRevision(orgId, id, stored.Id, note, req.EffectiveDate));
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("document.added", RecordType, id, null, new
        {
            asset_id = assetId, title, category_value_id = doc.CategoryValueId, description, revision_no = 1, file_id = stored.Id, file_name = stored.OriginalName,
            content_type = stored.ContentType, size_bytes = stored.SizeBytes, sha256 = stored.Sha256, revision_note = note, effective_date = req.EffectiveDate,
        }, SiteId: loc.SiteId), ct);
        return (await RowsAsync([doc], ct))[0];
    }

    /// <summary>
    /// Run 9 R5 (D16, K667): the first revision of a new document is approved at once by its uploader (a document starts without the approval
    /// setting); later revisions follow the document's approval setting.
    /// </summary>
    internal DocumentRevision FirstRevision(Guid orgId, Guid documentId, Guid fileId, string? note, DateOnly? effective) => new()
    {
        OrgId = orgId, Id = Ids.New(), DocumentId = documentId, RevisionNo = 1, FileObjectId = fileId, RevisionNote = note, EffectiveDate = effective,
        State = R5Values.RevisionApproved, ApprovedBy = Me, ApprovedAt = clock.UtcNow,
    };

    /// <summary>
    /// AST-19 S2: a new revision becomes current; every earlier revision stays readable (superseded, never overwritten). Run 9 R5 (PEN-35-AC3):
    /// when the document requires approval the new revision is a draft (not current) until a second person approves it.
    /// </summary>
    public async Task<DocumentRow> AddRevisionAsync(Guid documentId, NewRevision req, FileUpload upload, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await RegulatedActorDocumentAsync(documentId, null, "create_revision", ct); // Run 12 R1c (S27, F522): a person only, before anything else
        var scope = await LoadAsync(documentId, ct);
        var doc = scope.Doc;
        await EnsureChangeAsync(scope, Actions.Edit, ct);
        EnsureNoKind(doc); // Run 12 R1 review item 1: a procedure gets a revision through POST /procedures/{id}/revisions (with its header)
        if (doc.Status == "archived") throw new ConflictException("This document is archived. Its revisions stay readable; add a new document instead.");
        if (req.RowVersion is not { } rv || rv != doc.RowVersion) throw new ConcurrencyException();
        var note = AssetRecordGuard.Clean(req.RevisionNote);
        if (note is { Length: > 500 }) throw new ValidationException("revisionNote", "Keep the revision note to 500 characters.");

        var revisions = await db.Set<DocumentRevision>().Where(r => r.DocumentId == documentId).ToListAsync(ct);
        var previous = doc.CurrentRevisionNo ?? 0;
        var next = revisions.Count == 0 ? 1 : revisions.Max(r => r.RevisionNo) + 1;
        var stored = await files.StoreUploadAsync(upload, RecordType, documentId, "file", ct);
        var now = clock.UtcNow;
        var revision = new DocumentRevision
        {
            OrgId = orgId, Id = Ids.New(), DocumentId = documentId, RevisionNo = next, FileObjectId = stored.Id, RevisionNote = note, EffectiveDate = req.EffectiveDate,
        };
        if (doc.ApprovalRequired)
        {
            revision.State = R5Values.RevisionDraft;
            db.Add(revision);
            db.Entry(doc).Property(x => x.UpdatedBy).IsModified = true; // the document's row version moves with each revision
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(AssetR5Events.RevisionDrafted, AssetR5EntityTypes.DocumentRevision, revision.Id, null, new
            {
                document_id = documentId, revision_no = next, file_id = stored.Id, file_name = stored.OriginalName, sha256 = stored.Sha256, revision_note = note,
                effective_date = req.EffectiveDate,
            }, SiteId: scope.SiteId), ct);
            return (await RowsAsync([doc], ct))[0];
        }

        revision.State = R5Values.RevisionApproved;
        revision.ApprovedBy = Me;
        revision.ApprovedAt = now;
        var superseded = Supersede(revisions, now);
        doc.CurrentRevisionNo = next;
        db.Add(revision);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("document.revised", RecordType, documentId, new { current_revision_no = previous }, new
        {
            current_revision_no = next, file_id = stored.Id, file_name = stored.OriginalName, content_type = stored.ContentType, size_bytes = stored.SizeBytes,
            sha256 = stored.Sha256, revision_note = note, effective_date = req.EffectiveDate,
        }, SiteId: scope.SiteId, FieldName: "current_revision_no"), ct);
        await SupersededAuditAsync(doc, superseded, next, scope.SiteId, ct);
        // Run 9 R4 (PEN-29-AC2, D13): qualifications scoped to an earlier revision of this document are flagged for retraining in this transaction
        await scopeRevisions.RevisionRaisedAsync(Wrenchwell.Modules.Identity.Contracts.QualificationScopes.Document, documentId, next, doc.Title, ct);
        return (await RowsAsync([doc], ct))[0];
    }

    /// <summary>The revisions a newly current one replaces (approved or draft, not yet superseded): superseded now (the only change the freeze allows).</summary>
    private static List<DocumentRevision> Supersede(IEnumerable<DocumentRevision> revisions, DateTimeOffset now)
    {
        var replaced = revisions.Where(r => r.State != R5Values.RevisionSuperseded).ToList();
        foreach (var r in replaced)
        {
            r.State = R5Values.RevisionSuperseded;
            r.SupersededAt = now;
        }

        return replaced;
    }

    private async Task SupersededAuditAsync(Document doc, IEnumerable<DocumentRevision> superseded, int byRevision, Guid? siteId, CancellationToken ct)
    {
        foreach (var r in superseded)
        {
            await audit.WriteAsync(new AuditEntry(AssetR5Events.RevisionSuperseded, AssetR5EntityTypes.DocumentRevision, r.Id, new { state = "approved" },
                new { document_id = doc.Id, revision_no = r.RevisionNo, superseded_by_revision_no = byRevision, superseded_at = r.SupersededAt }, SiteId: siteId), ct);
        }
    }

    /// <summary>Archive ("retire") a document: it stays listed, readable and downloadable; nothing is deleted. Stamped for retention.</summary>
    public async Task<DocumentRow> ArchiveAsync(Guid documentId, ArchiveDocument req, CancellationToken ct = default)
    {
        var scope = await LoadAsync(documentId, ct);
        var doc = scope.Doc;
        await EnsureChangeAsync(scope, Actions.Edit, ct);
        EnsureNoKind(doc); // Run 12 R1 review item 1 (F660): a procedure is archived by its register row's retire (POST /controlled-documents/{id}/retire)
        if (req.RowVersion != doc.RowVersion) throw new ConcurrencyException();
        if (doc.Status == "archived") throw new ConflictException("This document is already archived.");
        var reason = AssetRecordGuard.Clean(req.Reason);
        if (reason is null) throw new ValidationException("reason", "Give a reason for archiving.");
        if (reason.Length > 500) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        await ArchiveCoreAsync(doc, reason, scope.SiteId, ct);
        return (await RowsAsync([doc], ct))[0];
    }

    internal async Task ArchiveCoreAsync(Document doc, string reason, Guid? siteId, CancellationToken ct)
    {
        doc.Status = "archived";
        doc.ArchivedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await retention.StampAsync(RecordType, doc.Id, doc.ArchivedAt.Value, ct);
        await audit.WriteAsync(new AuditEntry("document.archived", RecordType, doc.Id, new { status = "current" }, new { status = "archived" }, reason, siteId, "status"), ct);
    }

    /// <summary>
    /// AST-19 S5: the bytes of one revision (any revision stays downloadable). Another organization's document, or one
    /// outside the viewer's sites, is "not found" with no bytes. A file that no longer matches its recorded hash is refused.
    /// </summary>
    public async Task<DocumentFile> DownloadAsync(Guid documentId, int revisionNo, CancellationToken ct = default)
    {
        var scope = await LoadAsync(documentId, ct);
        var rev = await db.Set<DocumentRevision>().SingleOrDefaultAsync(r => r.DocumentId == scope.Doc.Id && r.RevisionNo == revisionNo, ct) ?? throw new NotFoundException(Entity);
        var file = await files.ReadAsync(rev.FileObjectId, ct) ?? throw new NotFoundException(Entity);
        if (Convert.ToHexStringLower(SHA256.HashData(file.Content)) != file.File.Sha256)
        {
            throw new ConflictException("The stored file no longer matches the hash recorded at upload. It is not served; contact your administrator.");
        }

        // Run 15 R3 (REC-46, PD20): every download of a register (controlled) document writes one row BEFORE the bytes are returned, in the
        // request's unit (a failed audit serves nothing); only while the regulated_records pack is on; an asset document writes no new row
        if (scope.Register is { } register && await restricted.PackOnAsync(ct))
        {
            var typeCode = await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == register.DocumentTypeValueId).Select(v => v.Code).SingleOrDefaultAsync(ct);
            await audit.WriteAsync(new AuditEntry(AssetR5Events.RevisionDownloaded, AssetR5EntityTypes.DocumentRevision, rev.Id, scope.SiteId,
                new { document_id = scope.Doc.Id, revision_no = rev.RevisionNo, document_type_code = typeCode, user_id = access.IsSystem ? (Guid?)null : access.ActorId }), ct);
        }

        return new DocumentFile(file.File.OriginalName, file.File.ContentType, file.Content, file.File.Sha256);
    }

    /// <summary>
    /// Documents follow their asset's retention: when the asset is retired or disposed, each of its documents is stamped
    /// from the same event (revisions follow their document through the record-type registry). No policy, no stamp (D32).
    /// </summary>
    public static async Task StampForAssetAsync(AppDbContext db, IRetentionStamper retention, Guid assetId, DateTimeOffset at, CancellationToken ct)
    {
        var ids = await db.Set<Document>().Where(d => d.AssetId == assetId).Select(d => d.Id).ToListAsync(ct);
        foreach (var id in ids) await retention.StampAsync(RecordType, id, at, ct);
    }

    // ------------------------------------------------------------------------------------------------ Run 9 R5: the document read (T6)

    /// <summary>GET /documents/{id}: the document with every revision's state, approver and effective date, and its links.</summary>
    public async Task<DocumentDetailView> DetailAsync(Guid documentId, CancellationToken ct = default)
    {
        var scope = await LoadAsync(documentId, ct, allowClass: true);
        return await DetailOfAsync(scope, ct);
    }

    private async Task<DocumentDetailView> DetailOfAsync(DocScope scope, CancellationToken ct)
    {
        var d = scope.Doc;
        var revs = await (from r in db.Set<DocumentRevision>().AsNoTracking()
                          join f in db.Set<FileObject>().AsNoTracking() on r.FileObjectId equals f.Id
                          where r.DocumentId == d.Id
                          orderby r.RevisionNo
                          select new { r, f.OriginalName }).ToListAsync(ct);
        var links = await LinkViewsAsync(d.Id, ct);
        var names = await AssetRecordGuard.NamesAsync(db, revs.Select(x => x.r.CreatedBy).Concat(revs.Where(x => x.r.ApprovedBy != null).Select(x => x.r.ApprovedBy!.Value)), ct);
        var canApprove = await HasAsync(scope.SiteId, Actions.Approve, ct);
        return new DocumentDetailView(d.Id, d.Title, d.OwnerKind, d.AssetId, d.AssetClassId, scope.Register?.Id, d.Status, d.ApprovalRequired, d.CurrentRevisionNo,
            [.. revs.Select(x => new DocumentRevisionStateView(x.r.Id, x.r.RevisionNo, x.r.State, x.r.ApprovedBy, x.r.ApprovedBy is { } a ? names.GetValueOrDefault(a) : null,
                x.r.ApprovedAt, x.r.EffectiveDate, x.r.SupersededAt, x.r.FileObjectId, x.OriginalName, x.r.CreatedBy, names.GetValueOrDefault(x.r.CreatedBy, "Unknown"), x.r.CreatedAt,
                x.r.RevisionNote))],
            links, canApprove, d.RowVersion);
    }

    // ------------------------------------------------------------------------------------------------ Run 9 R5: approval (PEN-35-AC3, AC5, AC6)

    /// <summary>
    /// PUT /documents/{id}/approval: whether new revisions need a second person's approval; audited assets.document.approval_setting_changed.
    /// Turning it on needs documents.edit; turning it off also needs documents.approve at the document's site (R5-FIX R5-2; else 403).
    /// </summary>
    public async Task<DocumentDetailView> SetApprovalAsync(Guid documentId, SetDocumentApproval req, CancellationToken ct = default)
    {
        await RegulatedActorDocumentAsync(documentId, null, "set_approval", ct); // Run 12 R1c (S27, F522): a person only, before anything else
        var scope = await LoadAsync(documentId, ct);
        await EnsureChangeAsync(scope, Actions.Edit, ct);
        EnsureNoKind(scope.Doc); // Run 12 R1 review item 1: a procedure's approval setting comes from its kind
        if (req.ApprovalRequired is not { } required) throw new ValidationException("approvalRequired", "Say whether revisions need approval.");
        var reason = AssetRecordGuard.Clean(req.Reason) ?? throw new ValidationException("reason", "Give the reason for the change.");
        if (reason.Length > 500) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        if (req.RowVersion is not { } rv || rv != scope.Doc.RowVersion) throw new ConcurrencyException();
        if (scope.Doc.ApprovalRequired == required) return await DetailOfAsync(scope, ct);
        // R5-FIX R5-2: turning the approval off removes the second person's check, so it needs documents.approve at the document's site
        if (!required) await EnsureChangeAsync(scope, Actions.Approve, ct, needsEditable: false);
        var before = scope.Doc.ApprovalRequired;
        scope.Doc.ApprovalRequired = required;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AssetR5Events.ApprovalSettingChanged, AssetR5EntityTypes.Document, scope.Doc.Id, new { approval_required = before },
            new { approval_required = required, title = scope.Doc.Title }, reason, scope.SiteId, "approval_required"), ct);
        return await DetailOfAsync(scope, ct);
    }

    /// <summary>
    /// POST /documents/{id}/revisions/{n}/approve: a second person (documents.approve at the site; never the uploader) approves a draft; it
    /// becomes current and the revisions it replaces are superseded in the same transaction. The document row is locked first, so two approvers
    /// at once give one approval and one 409 document_revision_already_approved.
    /// </summary>
    /// <remarks>
    /// Run 12 R1d (S6, S9; F503, F515, F518, F603; SAF-16-AC1, SAF-19, SAF-21): a document of a kind (a procedure) is approved by a signature:
    /// the header's certify check first (422 required_fields_missing "Complete these sections before approval: c."), then in the same
    /// transaction the effective date (the approval's site-local date), the optional waiver (10 to 500 characters), the superseded revisions
    /// stamped for retention by the kind's revision record type, one record_signature on the revision locking its header, and the retraining
    /// tasks of the scoped holders (none with a waiver). A document without a kind is approved as before and ignores the body.
    /// Run 13b Gate 4 (CSE-5): a procedure revision whose effective date (HCF-34 header field) is later than the approval's site-local date is
    /// approved and signed now but nothing is superseded and the current revision does not move (audit pending_effective_date); the Worker's
    /// DocumentEffectiveRevisionJob makes it current on that date (<see cref="SwitchDueRevisionsAsync"/>).
    /// </remarks>
    public async Task<DocumentDetailView> ApproveAsync(Guid documentId, int revisionNo, ApproveRevision? body = null, CancellationToken ct = default)
    {
        await RegulatedActorDocumentAsync(documentId, revisionNo, "approve", ct); // Run 12 R1c (S27, F522): a person only, before anything else
        var scope = await LoadAsync(documentId, ct);
        await EnsureChangeAsync(scope, Actions.Approve, ct, needsEditable: false);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM app.document WHERE id = {documentId} FOR UPDATE", ct);
        await db.Entry(scope.Doc).ReloadAsync(ct);
        var revisions = await db.Set<DocumentRevision>().Where(r => r.DocumentId == documentId).ToListAsync(ct);
        foreach (var r in revisions) await db.Entry(r).ReloadAsync(ct);
        var rev = revisions.SingleOrDefault(r => r.RevisionNo == revisionNo) ?? throw new NotFoundException("Document revision");
        if (rev.State == R5Values.RevisionApproved) throw new CodedException(409, AssetR5Codes.AlreadyApproved, $"Revision {revisionNo} is already approved.");
        if (rev.State != R5Values.RevisionDraft) throw new CodedException(409, AssetR5Codes.RevisionNotDraft, $"Revision {revisionNo} is {rev.State}; only a draft is approved.");
        if (await WroteDraftAsync(rev, access.ActorId, ct)) throw ApproverMustDiffer(rev.CreatedBy == access.ActorId); // Run 12 Gate 4 (CSE-19, F1062): uploader, header creator, editor or entry writer
        if (scope.Doc.Status == "archived") throw new ConflictException("This document is archived; its drafts are no longer approved.");
        var procedure = scope.Doc.DocumentKindCode is { } kindCode ? await ProcedureApprovalAsync(scope, rev, kindCode, body, ct) : null;
        var now = clock.UtcNow;
        // Run 13b Gate 4 (CSE-5, orchestrator ruling): a procedure revision whose effective date is LATER than the approval's site-local date is
        // approved now (state, approver, signature, audit) but is pending: the current revision stays current and approved, nothing is superseded
        // or stamped, and document.current_revision_no does not move until the effective date (DocumentEffectiveRevisionJob, SwitchDueRevisionsAsync)
        // review fix (G4 code review): pending only when an earlier revision is current to stay current (a FIRST revision takes effect at approval:
        // nothing earlier governs; its effective date is recorded) and the switch job can find the procedure's site (its controlled document row)
        var pending = procedure is not null && procedure.EffectiveDate > procedure.Today;
        // review fix (G4 r2, RS): a later effective date the switch job cannot act on (no controlled document row at the procedure's site) is
        // refused with nothing changed, never approved as an immediate switch that supersedes a revision still in force
        if (pending && !await db.Set<ControlledDocument>().AsNoTracking().AnyAsync(c => c.DocumentId == scope.Doc.Id && c.SiteId == procedure!.SiteId, ct))
            throw new CodedException(409, "effective_date_unschedulable", "This procedure has no site record, so a later effective date cannot be scheduled. Approve it effective today, or register the procedure at its site first.");
        var superseded = pending
            ? new List<DocumentRevision>()
            // orchestrator review (G4, CONFIRMED): a HIGHER revision approved and still pending (its effective date later than today) is never
            // superseded by an earlier draft approved today; it stays scheduled and DocumentEffectiveRevisionJob switches to it on its date
            : Supersede(revisions.Where(r => r.RevisionNo < revisionNo
                                             || (r.State == R5Values.RevisionApproved
                                                 && (procedure is null || r.EffectiveDate is null || r.EffectiveDate <= procedure.Today)))
                .Where(r => r.Id != rev.Id), now);
        rev.State = R5Values.RevisionApproved;
        rev.ApprovedBy = access.ActorId;
        rev.ApprovedAt = now;
        if (procedure is not null)
        {
            rev.EffectiveDate = procedure.EffectiveDate; // F603: the approval's site-local date (writable only while the revision was a draft, M118)
            if (procedure.Waiver is { } waiver)
            {
                rev.RetrainingWaivedReason = waiver;
                rev.RetrainingWaivedBy = access.ActorId;
                rev.RetrainingWaivedAt = now;
            }
        }

        var previous = scope.Doc.CurrentRevisionNo;
        if (!pending) scope.Doc.CurrentRevisionNo = revisionNo;
        // Run 15 final review (S2, F1693): a procedure approval signs below; its writes start here (a savepoint before the approval's audit rows),
        // so a signing refusal rolls them back and its required records.signature.refused row never waits on the audit chain head they locked
        var signingMark = procedure?.HeaderId is not null && await headers.MarkSigningAsync(ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AssetR5Events.RevisionApproved, AssetR5EntityTypes.DocumentRevision, rev.Id, new { state = R5Values.RevisionDraft, current_revision_no = previous },
            new
            {
                document_id = documentId, revision_no = revisionNo, state = rev.State, approved_by = rev.ApprovedBy, approved_at = now, uploaded_by = rev.CreatedBy,
                effective_date = rev.EffectiveDate, minor_edit = rev.MinorEdit,
                current_revision_no = scope.Doc.CurrentRevisionNo, pending_effective_date = pending ? rev.EffectiveDate : null, // CSE-5: current from the effective date
            },
            SiteId: scope.SiteId), ct);
        await SupersededAuditAsync(scope.Doc, superseded, revisionNo, scope.SiteId, ct);
        if (procedure is null)
        {
            await scopeRevisions.RevisionRaisedAsync(Wrenchwell.Modules.Identity.Contracts.QualificationScopes.Document, documentId, revisionNo, scope.Doc.Title, ct);
            return await DetailOfAsync(scope, ct);
        }

        await ProcedureApprovedAsync(scope, rev, superseded, procedure, body, ct);
        await headers.ReleaseSigningAsync(signingMark, ct);
        return await DetailOfAsync(scope, ct);
    }

    /// <summary>
    /// Run 12 R1 review item 1 (F660): a document of a kind (a procedure) is changed only through the procedure paths; the generic revision,
    /// approval-setting and archive routes answer 409 procedure_use_procedure_routes, after the visibility and permission checks, before any write.
    /// </summary>
    private static void EnsureNoKind(Document doc)
    {
        if (doc.DocumentKindCode is not null) throw UseProcedureRoutes();
    }

    private static CodedException UseProcedureRoutes() => new(409, ProcedureCodes.UseProcedureRoutes,
        "This document is a procedure. Change it through the procedure library (new revision, approval with its header, retire on the register).");

    /// <summary>What the approval of a procedure revision needs once its checks pass: the kind, the header, the effective date, the waiver.</summary>
    private sealed record ProcedureApproval(R12Procedures.KindInfo? Kind, Guid? HeaderId, Guid SiteId, DateOnly EffectiveDate, string? Waiver, DateOnly Today);

    /// <summary>F503 / S9: the header's approval check (the sections in layout order) and the waiver reason, before anything changes.</summary>
    private async Task<ProcedureApproval> ProcedureApprovalAsync(DocScope scope, DocumentRevision rev, string kindCode, ApproveRevision? body, CancellationToken ct)
    {
        var kind = await R12Procedures.KindAsync(db, kindCode, ct);
        if (scope.SiteId is not { } site) throw new CodedException(409, ProcedureCodes.KindInvalid, "This procedure has no site; it cannot be approved.");
        // Run 12 R1 review item 1: a procedure revision is approved only with its header (the certify check, the signature and the lock); a
        // headerless revision (left by the generic route before the fix) is refused with nothing changed; Run 12 RF (r1c item 3): its own code
        var header = (await R12Procedures.RevisionsAsync(db, [scope.Doc.Id], ct)).FirstOrDefault(r => r.Id == rev.Id)?.HeaderId
                     ?? throw new CodedException(409, ProcedureCodes.RevisionNoHeader,
                         "This procedure revision has no header (it was drafted outside the procedure library), so it cannot be approved. Reject it and create a new revision through the procedure route.");
        if (await headers.MissingAtApprovalAsync(header, ct) is { Count: > 0 } missing)
        {
            throw new CodedException(422, PackRecordR12Codes.RequiredFieldsMissing, ProcedureRevisionRules.SectionsMessage(missing),
                new Dictionary<string, object?> { ["fields"] = missing });
        }

        var waiver = body?.NoRetraining is { } nr ? ProcedureRevisionRules.WaiverReason(nr.Reason) : null;
        var today = await R5Reads.LocalDateAsync(db, site, clock.UtcNow, ct);
        var effective = today;
        // Run 13b R4 (HCF-34-AC1, spec 2.1; layout data): a header field marked effective_date_field names a LATER date the revision becomes current
        // from (the earlier revision stays current until then); a field marked required_from_revision n is needed from revision n on
        var (headerFields, headerLayout) = await HeaderAsync(header, ct);
        foreach (var f in (headerLayout?["fields"] as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>())
        {
            var code = (string?)f["code"];
            if (code is null) continue;
            if ((int?)f["required_from_revision"] is { } from && rev.RevisionNo >= from && string.IsNullOrWhiteSpace(headerFields.GetValueOrDefault(code)))
                throw new CodedException(422, PackRecordR12Codes.RequiredFieldsMissing, ProcedureRevisionRules.SectionsMessage([code]),
                    new Dictionary<string, object?> { ["fields"] = new[] { code } });
            if (f["effective_date_field"] is System.Text.Json.Nodes.JsonValue ef && ef.TryGetValue<bool>(out var isEffective) && isEffective
                && DateOnly.TryParse(headerFields.GetValueOrDefault(code), System.Globalization.CultureInfo.InvariantCulture, out var given) && given > effective
                && scope.Doc.CurrentRevisionNo is not null) // review fix (G4 r2): a FIRST revision takes effect at approval (its effective date is the approval date)
                effective = given;
        }

        return new ProcedureApproval(kind, header, site, effective, waiver, today);
    }

    /// <summary>Run 13b R4 (HCF-34): the header record's fields and its layout (the layout of its record type and version).</summary>
    private async Task<(Dictionary<string, string?> Fields, System.Text.Json.Nodes.JsonObject? Layout)> HeaderAsync(Guid headerId, CancellationToken ct)
    {
        var row = await (from r in db.Set<PackRecord>().AsNoTracking()
                         join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                         where r.Id == headerId
                         select new { r.Fields, r.LayoutVersion, t.Layouts }).SingleOrDefaultAsync(ct);
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (row is null) return (fields, null);
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(row.Fields ?? "{}") is System.Text.Json.Nodes.JsonObject o)
                foreach (var (k, v) in o) fields[k] = v is System.Text.Json.Nodes.JsonValue jv && jv.TryGetValue<string>(out var s) ? s : v?.ToJsonString();
            var layout = (System.Text.Json.Nodes.JsonNode.Parse(row.Layouts ?? "[]") as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>()
                .FirstOrDefault(l => (int?)l["layout_version"] == row.LayoutVersion);
            return (fields, layout);
        }
        catch (System.Text.Json.JsonException)
        {
            return (fields, null);
        }
    }

    /// <summary>
    /// S6 / S9 / F515: the signature on the revision (locking its header), the retention stamps of the superseded revisions by the kind's revision
    /// record type, the waiver audit or the retraining tasks; all in the approval's transaction.
    /// </summary>
    private async Task ProcedureApprovedAsync(DocScope scope, DocumentRevision rev, IReadOnlyList<DocumentRevision> superseded, ProcedureApproval p, ApproveRevision? body,
        CancellationToken ct)
    {
        if (p.Kind?.RevisionRecordType is { } revisionType)
        {
            foreach (var r in superseded.Where(r => r.SupersededAt is not null)) await retention.StampAsync(revisionType, r.Id, r.SupersededAt!.Value, ct);
        }

        if (p.HeaderId is { } header)
        {
            var meaning = AssetRecordGuard.Clean(body?.Meaning) ?? p.Kind?.SignatureMeaning ?? "approved";
            if (meaning.Length > 200) throw new ValidationException("meaning", "Keep the meaning to 200 characters.");
            await headers.SignRevisionAsync(new ProcedureRevisionSigning(scope.Doc.Id, rev.Id, rev.RevisionNo, header, p.SiteId, meaning,
                AssetRecordGuard.Clean(body?.Password) ?? AssetRecordGuard.Clean(body?.Credential), AssetRecordGuard.Clean(body?.SecondFactorCode)), ct);
        }

        if (p.Waiver is { } waiver)
        {
            await audit.WriteAsync(new AuditEntry(ProcedureEvents.RetrainingWaived, AssetR5EntityTypes.DocumentRevision, rev.Id, null,
                new { document_id = scope.Doc.Id, revision_no = rev.RevisionNo, waived_by = access.ActorId, waived_at = rev.RetrainingWaivedAt, minor_edit = rev.MinorEdit },
                waiver, scope.SiteId), ct);
            return;
        }

        // Run 9 R4 (PEN-29-AC2): the scoped qualifications of earlier revisions are flagged; R1d (S9): one retraining task per holder
        await scopeRevisions.RevisionRaisedAsync(Wrenchwell.Modules.Identity.Contracts.QualificationScopes.Document, scope.Doc.Id, rev.RevisionNo, scope.Doc.Title, ct);
        if (p.HeaderId is { } h && p.Kind?.RetrainingDueDays is { } days)
            await retraining.CreateForApprovalAsync(scope.Doc.Id, rev.RevisionNo, h, p.SiteId, p.EffectiveDate.AddDays(days), ct);
    }

    // ------------------------------------------------------------------------------------------------ Run 13b Gate 4 (CSE-5): the effective-date switch

    /// <summary>
    /// CSE-5 (DocumentEffectiveRevisionJob, every Worker cycle, per organization in its tenant scope as the system job): each procedure (a document
    /// of a kind, not archived) with an approved revision above its stored current revision whose effective date has come at the procedure's site
    /// (site-local date) becomes current: the earlier revisions are superseded exactly as an approval does (the same Supersede, the same
    /// superseded audit rows and the same retention stamp by the kind's revision record type), document.current_revision_no is set, and one
    /// assets.documentrevision.became_current row is written. Idempotent: once switched the stored number equals the computed one and nothing
    /// is done again; the document row is locked first, so two workers switch once. Returns the number of documents switched.
    /// </summary>
    public async Task<int> SwitchDueRevisionsAsync(CancellationToken ct = default)
    {
        var candidates = await (from d in db.Set<Document>().AsNoTracking()
                                join c in db.Set<ControlledDocument>().AsNoTracking() on d.Id equals c.DocumentId
                                where d.DocumentKindCode != null && d.Status != "archived" && c.SiteId != null
                                let earliest = db.Set<DocumentRevision>()
                                    .Where(r => r.DocumentId == d.Id && r.State == R5Values.RevisionApproved && r.EffectiveDate != null && r.RevisionNo > (d.CurrentRevisionNo ?? 0))
                                    .Min(r => r.EffectiveDate)
                                where earliest != null
                                select new { d.Id, SiteId = c.SiteId!.Value, Earliest = earliest!.Value }).ToListAsync(ct);
        if (candidates.Count == 0) return 0;
        var now = clock.UtcNow;
        var todays = await R5Reads.LocalDatesAsync(db, [.. candidates.Select(c => c.SiteId)], now, ct);
        var switched = 0;
        foreach (var c in candidates)
        {
            // a pending revision whose date has not come at its site is left alone without locking the document (the next cycle looks again)
            if (todays.TryGetValue(c.SiteId, out var today) && c.Earliest <= today && await SwitchDueAsync(c.Id, c.SiteId, today, now, ct)) switched++;
        }

        return switched;
    }

    private async Task<bool> SwitchDueAsync(Guid documentId, Guid siteId, DateOnly today, DateTimeOffset now, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM app.document WHERE id = {documentId} FOR UPDATE", ct);
        var doc = await db.Set<Document>().SingleAsync(d => d.Id == documentId, ct);
        await db.Entry(doc).ReloadAsync(ct);
        var revisions = await db.Set<DocumentRevision>().Where(r => r.DocumentId == documentId).ToListAsync(ct);
        foreach (var r in revisions) await db.Entry(r).ReloadAsync(ct);
        var target = DocumentCurrent.NoOn(revisions.Select(r => (r.RevisionNo, r.State, r.EffectiveDate)), today, doc.CurrentRevisionNo);
        if (target is not { } no || no == doc.CurrentRevisionNo || (doc.CurrentRevisionNo is { } stored && no < stored)) return false; // never back
        var rev = revisions.Single(r => r.RevisionNo == no);
        if (rev.State != R5Values.RevisionApproved) return false;
        var superseded = Supersede(revisions.Where(r => r.RevisionNo < no), now);
        var previous = doc.CurrentRevisionNo;
        doc.CurrentRevisionNo = no;
        await db.SaveChangesAsync(ct);
        if (doc.DocumentKindCode is { } kindCode && (await R12Procedures.KindAsync(db, kindCode, ct))?.RevisionRecordType is { } revisionType)
        {
            foreach (var r in superseded.Where(r => r.SupersededAt is not null)) await retention.StampAsync(revisionType, r.Id, r.SupersededAt!.Value, ct);
        }

        await audit.WriteAsync(new AuditEntry(DocumentCurrent.BecameCurrentEvent, AssetR5EntityTypes.DocumentRevision, rev.Id, new { current_revision_no = previous },
            new { document_id = documentId, revision_no = no, effective_date = rev.EffectiveDate, current_revision_no = no, switched_on = today, approved_at = rev.ApprovedAt },
            SiteId: siteId, FieldName: "current_revision_no"), ct);
        await SupersededAuditAsync(doc, superseded, no, siteId, ct);
        return true;
    }

    /// <summary>
    /// PEN-35-AC3: the person who uploaded a draft never approves it (409 document_approver_must_differ), checked before the route's permission
    /// so the uploader learns why. A document the caller cannot see is left to the route (its permission, then the unknown-id 404).
    /// </summary>
    public async Task EnsureNotUploaderAsync(Guid documentId, int revisionNo, CancellationToken ct = default)
    {
        if (access.IsSystem) return;
        try
        {
            await LoadAsync(documentId, ct);
        }
        catch (NotFoundException)
        {
            return;
        }

        var rev = await db.Set<DocumentRevision>().AsNoTracking().SingleOrDefaultAsync(r => r.DocumentId == documentId && r.RevisionNo == revisionNo, ct);
        // Run 12 Gate 4 (CSE-19, F1062, F1069): the widened check runs here too, before the route's permission (the author is told by name)
        if (rev is { State: R5Values.RevisionDraft } && await WroteDraftAsync(rev, access.ActorId, ct)) throw ApproverMustDiffer(rev.CreatedBy == access.ActorId);
    }

    private static CodedException ApproverMustDiffer(bool uploader) =>
        new(409, AssetR5Codes.ApproverMustDiffer, uploader
            ? "You uploaded this revision; another person with the approve permission approves it."
            : "You wrote this draft revision; another person with the approve permission approves it.");

    /// <summary>
    /// Run 12 Gate 4 (CSE-19, Developer ruling F1062; S6 two people): the caller wrote the draft revision: its uploader, or the creator or an
    /// editor of the revision's header record (created_by, updated_by), or the writer of one of the header's entries (an isolation point, an
    /// energy source: its actor or creator; F1097: a status move alone does not count). The approver must be someone else.
    /// </summary>
    private async Task<bool> WroteDraftAsync(DocumentRevision rev, Guid me, CancellationToken ct)
    {
        if (rev.CreatedBy == me) return true;
        var headers = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.LinkKind == Run12SafetyValues.LinkDocumentRevision && l.TargetId == rev.Id)
            .Select(l => l.PackRecordId).Distinct().ToListAsync(ct);
        if (headers.Count == 0) return false;
        if (await db.Set<PackRecord>().AsNoTracking().AnyAsync(r => headers.Contains(r.Id) && (r.CreatedBy == me || r.UpdatedBy == me), ct)) return true;
        // Run 12 Gate 4 self-close review (CR1-8, Developer ruling F1097): an entry counts by its writer (actor or creator); a status move alone
        // (StatusChangedBy, e.g. withdrawing a point during review) is not authoring
        return await db.Set<PackRecordEntry>().AsNoTracking().AnyAsync(e => headers.Contains(e.PackRecordId) && (e.ActorUserId == me || e.CreatedBy == me), ct);
    }

    // ------------------------------------------------------------------------------------------------ Run 9 R5: links (PEN-35-AC4, D16)

    public async Task<IReadOnlyList<DocumentLinkView>> LinksAsync(Guid documentId, CancellationToken ct = default)
    {
        var scope = await LoadAsync(documentId, ct, allowClass: true);
        return await LinkViewsAsync(scope.Doc.Id, ct);
    }

    /// <summary>POST /documents/{id}/links: the document shows on another asset, location node or asset class; audited assets.documentlink.added.</summary>
    public async Task<DocumentLinkView> LinkAsync(Guid documentId, AddDocumentLink req, CancellationToken ct = default)
    {
        await RegulatedActorDocumentAsync(documentId, null, "link", ct); // Run 12 Gate 4 (CSE-33, F1064): a regulated document's links are person-only (S27)
        var scope = await LoadAsync(documentId, ct, allowClass: true);
        await EnsureChangeAsync(scope, Actions.Edit, ct, needsEditable: false);
        var kind = AssetRecordGuard.Clean(req.TargetKind);
        if (kind is not ("asset" or "location_node" or "asset_class")) throw new ValidationException("targetKind", "Choose asset, location_node or asset_class.");
        if (req.TargetId is not { } target) throw new ValidationException("targetId", "Choose what the document is linked to.");
        var targetSite = await TargetSiteAsync(kind, target, ct);
        if (kind == "asset" && scope.Doc.AssetId == target) throw new CodedException(409, AssetR5Codes.LinkExists, "The document already belongs to this asset.");
        if (kind == "asset_class" && scope.Doc.AssetClassId == target) throw new CodedException(409, AssetR5Codes.LinkExists, "The document already belongs to this asset class.");
        if (targetSite is { } ts && !await access.HasForSiteAsync(Areas.Documents, Actions.Edit, ts, ct))
            throw new ForbiddenException("You cannot add documents at the target's site.");
        // Run 12 R1d (SAF-17): the link type (common or specific) and the location text (1 to 200 characters), write-once
        var linkType = AssetRecordGuard.Clean(req.LinkType);
        if (linkType is not null && !ProcedureLinkTypes.All.Contains(linkType, StringComparer.Ordinal))
            throw new CodedException(422, ProcedureCodes.LinkTypeInvalid, "The link type is common or specific.", Problem("linkType", "Choose common or specific."));
        var location = AssetRecordGuard.Clean(req.LocationText);
        if (location is { Length: > ProcedureLinkTypes.LocationMax }) throw new ValidationException("locationText", $"Keep the location to {ProcedureLinkTypes.LocationMax} characters.");
        var link = new DocumentLink { Id = Ids.New(), DocumentId = scope.Doc.Id, TargetKind = kind, TargetId = target, LinkType = linkType, LocationText = location };
        db.Add(link);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new CodedException(409, AssetR5Codes.LinkExists, "The document is already linked to it.");
        }

        await audit.WriteAsync(new AuditEntry(AssetR5Events.LinkAdded, AssetR5EntityTypes.Document, scope.Doc.Id, null,
            new { link_id = link.Id, target_kind = kind, target_id = target, title = scope.Doc.Title, link_type = linkType, location_text = location }, SiteId: scope.SiteId ?? targetSite), ct);
        return (await LinkViewsAsync(scope.Doc.Id, ct)).Single(l => l.Id == link.Id);
    }

    /// <summary>POST /documents/{id}/links/{linkId}/end: the link stops showing; the row stays with who and when (audited assets.documentlink.ended).</summary>
    public async Task<DocumentLinkView> EndLinkAsync(Guid documentId, Guid linkId, CancellationToken ct = default)
    {
        await RegulatedActorDocumentAsync(documentId, null, "link_end", ct); // Run 12 Gate 4 (CSE-33, F1064)
        var scope = await LoadAsync(documentId, ct, allowClass: true);
        await EnsureChangeAsync(scope, Actions.Edit, ct, needsEditable: false);
        var link = await db.Set<DocumentLink>().SingleOrDefaultAsync(l => l.Id == linkId && l.DocumentId == documentId, ct) ?? throw new NotFoundException("Document link");
        if (link.EndedAt is not null) throw new ConflictException("This link has already ended.");
        link.EndedAt = clock.UtcNow;
        link.EndedBy = Me;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AssetR5Events.LinkEnded, AssetR5EntityTypes.Document, scope.Doc.Id, new { link_id = link.Id, ended_at = (DateTimeOffset?)null },
            new { link_id = link.Id, target_kind = link.TargetKind, target_id = link.TargetId, ended_at = link.EndedAt }, SiteId: scope.SiteId), ct);
        return (await LinkViewsAsync(scope.Doc.Id, ct)).Single(l => l.Id == link.Id);
    }

    /// <summary>GET /locations/{id}/documents: the documents linked to a location node (documents.view at its site; another site's node answers 404).</summary>
    public async Task<LocationDocumentsView> LocationDocumentsAsync(Guid locationId, CancellationToken ct = default)
    {
        var site = await R5Reads.SiteOfLocationAsync(db, locationId, ct) ?? throw new NotFoundException("Location");
        await access.EnsureVisibleAsync(Areas.Documents, site, "Location", ct);
        var ids = await db.Set<DocumentLink>().AsNoTracking().Where(l => l.TargetKind == R5Values.SubjectLocation && l.TargetId == locationId && l.EndedAt == null)
            .Select(l => l.DocumentId).ToListAsync(ct);
        var docs = await (await VisibleDocumentsAsync(db.Set<Document>(), ct)).Where(d => ids.Contains(d.Id)).ToListAsync(ct); // R5-FIX R5-3
        return new LocationDocumentsView(locationId, [.. (await RowsAsync(docs, ct)).Select(r => r with { Linked = true }).OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase)]);
    }

    private async Task<List<DocumentLinkView>> LinkViewsAsync(Guid documentId, CancellationToken ct)
    {
        var links = await db.Set<DocumentLink>().AsNoTracking().Where(l => l.DocumentId == documentId).OrderBy(l => l.CreatedAt).ToListAsync(ct);
        var names = await AssetRecordGuard.NamesAsync(db, links.Select(l => l.CreatedBy).Concat(links.Where(l => l.EndedBy != null).Select(l => l.EndedBy!.Value)), ct);
        var assetIds = links.Where(l => l.TargetKind == "asset").Select(l => l.TargetId).ToList();
        var locationIds = links.Where(l => l.TargetKind == "location_node").Select(l => l.TargetId).ToList();
        var classIds = links.Where(l => l.TargetKind == "asset_class").Select(l => l.TargetId).ToList();
        var labels = new Dictionary<Guid, string>();
        foreach (var a in await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).Select(a => new { a.Id, a.Tag, a.Name }).ToListAsync(ct)) labels[a.Id] = $"{a.Tag} {a.Name}";
        foreach (var n in await db.Set<LocationNode>().AsNoTracking().Where(n => locationIds.Contains(n.Id)).Select(n => new { n.Id, n.Name }).ToListAsync(ct)) labels[n.Id] = n.Name;
        foreach (var c in await db.Set<AssetClass>().AsNoTracking().Where(c => classIds.Contains(c.Id)).Select(c => new { c.Id, c.Name }).ToListAsync(ct)) labels[c.Id] = c.Name;
        return [.. links.Select(l => new DocumentLinkView(l.Id, l.DocumentId, l.TargetKind, l.TargetId, labels.GetValueOrDefault(l.TargetId), l.CreatedAt,
            names.GetValueOrDefault(l.CreatedBy), l.EndedAt, l.EndedBy is { } e ? names.GetValueOrDefault(e) : null, l.LinkType, l.LocationText))];
    }

    /// <summary>The site of a link target the caller can see (asset or location: its site; asset class: none); else 404 document_link_target_not_found.</summary>
    private async Task<Guid?> TargetSiteAsync(string kind, Guid target, CancellationToken ct)
    {
        if (kind == "asset_class")
        {
            if (!await db.Set<AssetClass>().AsNoTracking().AnyAsync(c => c.Id == target, ct)) throw TargetNotFound();
            return null;
        }

        var site = kind == "asset" ? await R5Reads.SiteOfAssetAsync(db, target, ct) : await R5Reads.SiteOfLocationAsync(db, target, ct);
        if (site is not { } s || !await access.HasForSiteAsync(Areas.Documents, Actions.View, s, ct)) throw TargetNotFound();
        return s;
    }

    private static CodedException TargetNotFound() => new(404, AssetR5Codes.LinkTargetNotFound, "The asset, location or asset class was not found.");

    private static Dictionary<string, object?> Problem(string field, string message) =>
        new() { ["errors"] = new Dictionary<string, string[]> { [field] = [message] } };

    // ------------------------------------------------------------------------------------------------ scope

    private Guid Me => access.IsSystem ? SystemActor.Id : access.ActorId;

    /// <summary>
    /// The document and its site scope: an asset document by its asset (documents.view at the asset's site), a register document by its register
    /// row (documents.view at its site; organization-wide: documents.view at any site), an asset class document (only where <paramref name="allowClass"/>,
    /// documents.view at any site). Another organization's, a hidden and an unknown document answer the same 404.
    /// </summary>
    /// <summary>
    /// Run 12 R1c (S27, F502, F517, F522; SAF-23 AC1, AC3): a document of a regulated document kind (app.document.document_kind_code naming a
    /// manifest document_kinds item with regulated true) is created, edited and approved by a person only; the guard runs right after the document
    /// is read under RLS, before the site, permission and validation checks, and writes one records.regulatedaction.refused row in its own unit
    /// (IRefusalAudit). A document without a kind keeps today's behaviour. A kind no loaded content describes is treated as regulated (safe direction).
    /// </summary>
    private async Task RegulatedActorDocumentAsync(Guid documentId, int? revisionNo, string action, CancellationToken ct)
    {
        if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        var doc = await db.Set<Document>().AsNoTracking().Where(d => d.Id == documentId).Select(d => new { d.Id, d.DocumentKindCode }).SingleOrDefaultAsync(ct);
        if (doc?.DocumentKindCode is not { } kind || !await RegulatedKindAsync(kind, ct)) return;
        Guid entityId = doc.Id;
        var subject = RegulatedSubjects.DocumentRevision;
        if (revisionNo is { } n)
        {
            entityId = await db.Set<DocumentRevision>().AsNoTracking().Where(r => r.DocumentId == documentId && r.RevisionNo == n).Select(r => (Guid?)r.Id).SingleOrDefaultAsync(ct) ?? doc.Id;
        }
        else
        {
            subject = RecordType;
        }

        await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, revisionNo is null ? AssetR5EntityTypes.Document : AssetR5EntityTypes.DocumentRevision, entityId, null,
            new
            {
                actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action, subject_kind = subject, document_id = documentId, revision_no = revisionNo,
                document_kind = kind, reason = "human_only", code = RegulatedActorGuard.Code,
            }), ct);
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
    }

    /// <summary>Whether a document kind is regulated in the loaded pack content (no content naming it: regulated, the safe direction).</summary>
    private async Task<bool> RegulatedKindAsync(string kind, CancellationToken ct) =>
        await db.Database.SqlQuery<bool>($"""
            SELECT coalesce(bool_or(coalesce((k ->> 'regulated')::boolean, true)), true) AS "Value"
            FROM platform.pack_content_version v
            CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(v.content -> 'document_kinds') = 'array' THEN v.content -> 'document_kinds' ELSE '[]'::jsonb END) k
            WHERE k ->> 'code' = {kind}
            """).SingleAsync(ct);

    internal async Task<DocScope> LoadAsync(Guid documentId, CancellationToken ct, bool allowClass = false)
    {
        var doc = await db.Set<Document>().SingleOrDefaultAsync(d => d.Id == documentId, ct) ?? throw new NotFoundException(Entity);
        if (doc.AssetId is { } assetId)
        {
            try
            {
                var (asset, loc) = await guard.ViewAsync(assetId, Areas.Documents, ct);
                return new DocScope(doc, asset, loc, loc.SiteId, null);
            }
            catch (NotFoundException)
            {
                throw new NotFoundException(Entity); // outside the viewer's sites: the same answer as a missing document
            }
        }

        if (doc.OwnerKind == R5Values.OwnerRegister)
        {
            var register = await db.Set<ControlledDocument>().SingleOrDefaultAsync(c => c.DocumentId == doc.Id, ct) ?? throw new NotFoundException(Entity);
            if (!await HasAsync(register.SiteId, Actions.View, ct)) throw new NotFoundException(Entity);
            // Run 15 R3 (REC-46): a restricted type to a caller without a protected role is the same unknown-id 404
            if ((await restricted.HiddenTypeValueIdsAsync(ct)).Contains(register.DocumentTypeValueId)) throw new NotFoundException(Entity);
            return new DocScope(doc, null, null, register.SiteId, register);
        }

        if (!allowClass || !await access.HasAsync(Areas.Documents, Actions.View, ct)) throw new NotFoundException(Entity);
        return new DocScope(doc, null, null, null, null);
    }

    /// <summary>
    /// R5-FIX R5-3: the documents whose own site the caller can see (documents.view): an asset document by its asset's site, a register document
    /// by its register row's site (an organization-wide row: every documents.view holder), an asset class document to every documents.view holder.
    /// Set-based (one query with the caller's sites); the one predicate of the asset and location document lists and the document picker.
    /// </summary>
    internal async Task<IQueryable<Document>> VisibleDocumentsAsync(IQueryable<Document> docs, CancellationToken ct)
    {
        if (!await access.HasAsync(Areas.Documents, Actions.View, ct)) return docs.Where(_ => false);
        return VisibleAt(db, docs, await access.SitesAsync(Areas.Documents, Actions.View, ct), await restricted.HiddenTypeValueIdsAsync(ct));
    }

    /// <summary>
    /// The visible-documents predicate over the caller's documents.view sites (null: every site); Run 15 R3 (REC-46): register documents of the
    /// <paramref name="hiddenTypes"/> (restricted types the caller may not read) are left out.
    /// </summary>
    internal static IQueryable<Document> VisibleAt(AppDbContext db, IQueryable<Document> docs, IReadOnlyCollection<Guid>? sites, IReadOnlyCollection<Guid>? hiddenTypes = null)
    {
        if (hiddenTypes is { Count: > 0 })
        {
            var hide = hiddenTypes.ToList();
            docs = docs.Where(d => d.OwnerKind != R5Values.OwnerRegister || !db.Set<ControlledDocument>().Any(c => c.DocumentId == d.Id && hide.Contains(c.DocumentTypeValueId)));
        }

        if (sites is null) return docs;
        var scope = sites.ToList();
        return docs.Where(d =>
            d.AssetId != null
                ? db.Set<Asset>().Any(a => a.Id == d.AssetId && db.Set<LocationClosure>().Any(c => c.DescendantId == a.LocationId && scope.Contains(c.AncestorId)))
                : d.OwnerKind != R5Values.OwnerRegister
                  || db.Set<ControlledDocument>().Any(c => c.DocumentId == d.Id && (c.SiteId == null || scope.Contains(c.SiteId.Value))));
    }

    /// <summary>documents.{action} at the site, or at any site for a scope without one (organization-wide).</summary>
    internal async Task<bool> HasAsync(Guid? siteId, string action, CancellationToken ct) =>
        siteId is { } s ? await access.HasForSiteAsync(Areas.Documents, action, s, ct) : await access.HasAsync(Areas.Documents, action, ct);

    internal async Task EnsureChangeAsync(DocScope scope, string action, CancellationToken ct, bool needsEditable = true)
    {
        if (scope.Asset is { } asset && scope.Location is { } loc)
        {
            if (needsEditable) await guard.EnsureChangeAsync(asset, loc, Areas.Documents, action, ct);
            else await access.EnsureAsync(Areas.Documents, action, loc.SiteId, "You do not have permission to change this section at this site.", ct);
            return;
        }

        if (!await HasAsync(scope.SiteId, action, ct)) throw new ForbiddenException("You do not have permission to change this document.");
        if (scope.Register is { Status: R5Values.RegisterRetired } && needsEditable) throw new ConflictException("This controlled document is retired; its revisions stay readable.");
    }

    private async Task<List<ConfigListValue>> CategoriesAsync(CancellationToken ct) =>
        await (from v in db.Set<ConfigListValue>()
               join l in db.Set<ConfigList>() on v.ListId equals l.Id
               where l.OwningArea == CategoryArea && l.NameNormalized == CategoryList
               orderby v.SortOrder, v.Label
               select v).ToListAsync(ct);

    internal async Task<List<DocumentRow>> RowsAsync(IReadOnlyList<Document> docs, CancellationToken ct)
    {
        var ids = docs.Select(d => d.Id).ToList();
        var revs = await (from r in db.Set<DocumentRevision>()
                          join f in db.Set<FileObject>() on r.FileObjectId equals f.Id
                          where ids.Contains(r.DocumentId)
                          select new { r, f }).ToListAsync(ct);
        var categoryIds = docs.Select(d => d.CategoryValueId).Distinct().ToList();
        var labels = await db.Set<ConfigListValue>().Where(v => categoryIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        var names = await AssetRecordGuard.NamesAsync(db, revs.Select(x => x.r.CreatedBy), ct);
        return docs.Select(d => new DocumentRow(d.Id, d.Title, d.CategoryValueId, labels.GetValueOrDefault(d.CategoryValueId, "Unknown category"), d.Description, d.Status,
            d.CurrentRevisionNo, d.OfflineWanted, d.ArchivedAt, d.RowVersion,
            revs.Where(x => x.r.DocumentId == d.Id).OrderByDescending(x => x.r.RevisionNo)
                .Select(x => new DocumentRevisionRow(x.r.Id, x.r.RevisionNo, x.f.OriginalName, x.f.ContentType, x.f.SizeBytes, x.f.Sha256, x.r.RevisionNote, x.r.EffectiveDate,
                    x.r.CreatedAt, names.GetValueOrDefault(x.r.CreatedBy, "Unknown"), x.r.SupersededAt, x.r.RevisionNo == d.CurrentRevisionNo)).ToList(),
            ApprovalRequired: d.ApprovalRequired)).ToList();
    }
}
