using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 12 R1d (SAF-16, SAF-19, SAF-23 on the new write paths, SAF-24-AC1; Addendum S5, S6, S27; forks F515 to F517, F602, F605, F607): the
/// procedure library. A procedure is a register document of a manifest document kind (document_kind_code; approval_required from the kind),
/// its controlled register row at the site, and per revision one header pack record of the kind's header record type (the header holds the
/// procedure's structure: identifier, intended use, equipment, form, the section texts and the entries). Revision 1 is a draft; a new
/// revision is a draft copying the header and the active entries of the newest approved revision (reason for change 3 to 500, minor edit
/// recorded). A structured revision carries a generated placeholder file (the content is the header record); an attached one carries the
/// uploaded file. Creation and new revisions are person-only (RegulatedActorGuard, one records.regulatedaction.refused row in its own unit).
/// Everything of one call is in the request's transaction (a refused audit row leaves nothing).
/// </summary>
public sealed class ProcedureService(AppDbContext db, IAuditWriter audit, IFileService files, AssetAccess access, IActorContext actor, IRefusalAudit refusals, IClock clock,
    IProcedureHeaders headers, DocumentService documents, IPackSwitches packs, IRecordVisibility visibility)
{
    public const string Entity = "Procedure";
    private const int TitleMax = 200;
    private const int IdentifierMax = 40;
    private const int IntendedUseMax = 400;
    private const int ListMax = 1000;

    /// <summary>The register review interval when a kind names none (a product default for the register reminder, not a regulatory value, F612).</summary>
    private const int DefaultReviewMonths = 12;

    // ------------------------------------------------------------------------------------------------ create (SAF-16)

    public async Task<ProcedureCreated> CreateAsync(CreateProcedure req, FileUpload? upload, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var kindCode = req.Kind?.Trim();
        var kind = await R12Procedures.KindAsync(db, kindCode, ct);
        await RegulatedActorProcedureAsync(null, kindCode, kind, "create", ct); // S27 / F522: a person only, before anything else
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var errors = new Dictionary<string, string[]>();
        var title = AssetRecordGuard.Clean(req.Title);
        if (title is null) errors["title"] = ["Give the procedure a title."];
        else if (title.Length > TitleMax) errors["title"] = [$"Keep the title to {TitleMax} characters."];
        var identifier = AssetRecordGuard.Clean(req.Identifier);
        if (identifier is null) errors["identifier"] = ["Give the procedure identifier."];
        else if (identifier.Length > IdentifierMax) errors["identifier"] = [$"Keep the identifier to {IdentifierMax} characters."];
        var form = AssetRecordGuard.Clean(req.Form) ?? ProcedureForms.Structured;
        if (!ProcedureForms.All.Contains(form, StringComparer.Ordinal)) errors["form"] = ["Choose structured or attached."];
        var intended = AssetRecordGuard.Clean(req.IntendedUse);
        if (intended is { Length: > IntendedUseMax }) errors["intendedUse"] = [$"Keep the intended use to {IntendedUseMax} characters."];
        if (req.SiteId is not { } siteId || !await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == siteId, ct)) errors["siteId"] = ["Choose the site of the procedure."];
        if (kind is null || kind.HeaderRecordType is null || (req.SiteId is { } ks && !await packs.IsActiveAsync(kind.PackCode, ks, ct)))
            errors["kind"] = ["Choose a procedure kind of a pack switched on at the site."];
        if (form == ProcedureForms.Attached && upload is null) errors["file"] = ["Attach the procedure file."];
        if (errors.Count > 0) throw new ValidationException(errors); // nothing is stored
        var site = req.SiteId!.Value;
        if (!await access.HasForSiteAsync(Areas.Documents, Actions.Create, site, ct) || !await access.HasForSiteAsync(Areas.PackRecords, Actions.Create, site, ct))
            throw new ForbiddenException("You cannot write procedures at this site.");

        var docId = Ids.New();
        var stored = form == ProcedureForms.Attached
            ? await files.StoreUploadAsync(upload!, DocumentService.RecordType, docId, "file", ct)
            : await files.StoreAsync($"{FileSafe(identifier!)}-structured.pdf", "application/pdf",
                ProcedurePdf.Render([$"{identifier} {title}", "Structured procedure: the content is the header record of each revision in Wrenchwell."]),
                DocumentService.RecordType, docId, ct);
        var doc = new Document
        {
            OrgId = orgId, Id = docId, OwnerKind = R5Values.OwnerRegister, Title = title!, CategoryValueId = await TypeValueAsync(ct), CurrentRevisionNo = null, Status = "current",
            ApprovalRequired = kind!.ApprovalRequired, DocumentKindCode = kind.Code, Description = intended,
        };
        db.Add(doc);
        await db.SaveChangesAsync(ct);
        var today = await R5Reads.LocalDateAsync(db, site, clock.UtcNow, ct);
        var months = kind.ReviewIntervalMonths ?? DefaultReviewMonths;
        var register = new ControlledDocument
        {
            Id = Ids.New(), DocumentId = docId, DocumentTypeValueId = doc.CategoryValueId, SiteId = site, OwnerUserId = actor.ActorId, ReviewIntervalMonths = months,
            ReviewDueOn = today.AddMonths(months), Status = R5Values.RegisterActive,
        };
        db.Add(register);
        var revision = new DocumentRevision
        {
            OrgId = orgId, Id = Ids.New(), DocumentId = docId, RevisionNo = 1, FileObjectId = stored.Id, State = R5Values.RevisionDraft,
        };
        db.Add(revision);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("document.added", DocumentService.RecordType, docId, null, new
        {
            controlled_document_id = register.Id, title, owner_kind = R5Values.OwnerRegister, document_kind = kind.Code, revision_no = 1, file_id = stored.Id, file_name = stored.OriginalName,
            sha256 = stored.Sha256, form,
        }, SiteId: site), ct);
        await audit.WriteAsync(new AuditEntry(AssetR5Events.RegisterRegistered, AssetR5EntityTypes.ControlledDocument, register.Id, null, new
        {
            document_id = docId, title, document_type_value_id = register.DocumentTypeValueId, site_id = site, owner_user_id = register.OwnerUserId,
            review_interval_months = months, review_due_on = register.ReviewDueOn,
        }, SiteId: site), ct);
        await audit.WriteAsync(new AuditEntry(AssetR5Events.RevisionDrafted, AssetR5EntityTypes.DocumentRevision, revision.Id, null, new
        {
            document_id = docId, revision_no = 1, file_id = stored.Id, file_name = stored.OriginalName, sha256 = stored.Sha256, revision_note = (string?)null, minor_edit = false,
        }, SiteId: site), ct);
        var header = await headers.CreateAsync(kind.HeaderRecordType!, site, HeaderTitle(identifier!, 1), new Dictionary<string, string?>
        {
            ["identifier"] = identifier, ["intended_use"] = intended, ["form"] = form,
        }, revision.Id, 1, ct);
        await RequirementsAsync(doc, kind, site, ct);
        return new ProcedureCreated(docId, header, 1, identifier!, title!, kind.Code, site);
    }

    // ------------------------------------------------------------------------------------------------ revisions (SAF-19)

    public async Task<ProcedureRevisionCreated> CreateRevisionAsync(Guid documentId, NewProcedureRevision req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var kindCode = await db.Set<Document>().AsNoTracking().Where(d => d.Id == documentId).Select(d => d.DocumentKindCode).SingleOrDefaultAsync(ct);
        await RegulatedActorProcedureAsync(documentId, kindCode, await R12Procedures.KindAsync(db, kindCode, ct), "create_revision", ct); // S27 / F522
        var scope = await documents.LoadAsync(documentId, ct);
        if (scope.Doc.DocumentKindCode is null || scope.SiteId is not { } site) throw new NotFoundException(Entity);
        if (!await access.HasForSiteAsync(Areas.Documents, Actions.Edit, site, ct) || !await access.HasForSiteAsync(Areas.PackRecords, Actions.Create, site, ct))
            throw new ForbiddenException("You cannot revise procedures at this site.");
        if (scope.Doc.Status == "archived") throw new ConflictException("This procedure is archived; add a new procedure instead.");
        var note = ProcedureRevisionRules.RevisionNote(req.RevisionNote);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM app.document WHERE id = {documentId} FOR UPDATE", ct);
        var revisions = await R12Procedures.RevisionsAsync(db, [documentId], ct);
        if (revisions.Any(r => r.State == R5Values.RevisionDraft))
            throw new CodedException(409, ProcedureCodes.DraftExists, "A draft revision of this procedure is open; approve it before drafting another.");
        var source = R12Procedures.InForce(revisions);
        if (source?.HeaderId is not { } sourceHeader) throw new CodedException(409, ProcedureCodes.NothingApproved, "This procedure has no approved revision to revise yet.");
        var sourceFile = await db.Set<DocumentRevision>().AsNoTracking().Where(r => r.Id == source.Id).Select(r => r.FileObjectId).SingleAsync(ct);
        var next = revisions.Max(r => r.RevisionNo) + 1;
        var revision = new DocumentRevision
        {
            OrgId = scope.Doc.OrgId, Id = Ids.New(), DocumentId = documentId, RevisionNo = next, FileObjectId = sourceFile, RevisionNote = note, State = R5Values.RevisionDraft,
            MinorEdit = req.MinorEdit == true,
        };
        db.Add(revision);
        db.Entry(scope.Doc).Property(x => x.UpdatedBy).IsModified = true; // the document's row version moves with each revision
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AssetR5Events.RevisionDrafted, AssetR5EntityTypes.DocumentRevision, revision.Id, null, new
        {
            document_id = documentId, revision_no = next, file_id = sourceFile, revision_note = note, minor_edit = revision.MinorEdit, copied_from_revision_no = source.RevisionNo,
        }, SiteId: site), ct);
        var identifier = (await R12Procedures.IdentifiersAsync(db, [documentId], ct)).GetValueOrDefault(documentId) ?? scope.Doc.Title;
        var header = await headers.CopyAsync(sourceHeader, revision.Id, next, HeaderTitle(identifier, next), ct);
        return new ProcedureRevisionCreated(documentId, next, header);
    }

    // ------------------------------------------------------------------------------------------------ reads

    /// <summary>GET /procedures: the procedures of the caller's documents.view sites.</summary>
    public async Task<IReadOnlyList<ProcedureListItem>> ListAsync(CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Areas.Documents, Actions.View, ct);
        var q = from d in db.Set<Document>().AsNoTracking()
                join c in db.Set<ControlledDocument>().AsNoTracking() on d.Id equals c.DocumentId
                where d.DocumentKindCode != null
                select new { d, c.SiteId };
        if (sites is not null)
        {
            var list = sites.ToList();
            q = q.Where(x => x.SiteId != null && list.Contains(x.SiteId.Value));
        }

        var rows = await q.OrderBy(x => x.d.Title).ThenBy(x => x.d.Id).Take(ListMax).ToListAsync(ct);
        var ids = rows.Select(r => r.d.Id).ToList();
        var identifiers = await R12Procedures.IdentifiersAsync(db, ids, ct);
        var revisions = (await R12Procedures.RevisionsAsync(db, ids, ct)).ToLookup(x => x.DocumentId); // Run 12 R1 review item 8: one lookup, not a filter per row
        // Run 13b Gate 4 (CSE-5): the revision listed is the one current today at the procedure's site (DocumentCurrent), so an approved revision
        // whose effective date is still to come is not listed as in force before it
        var todays = await R5Reads.LocalDatesAsync(db, [.. rows.Where(r => r.SiteId != null).Select(r => r.SiteId!.Value)], clock.UtcNow, ct);
        return [.. rows.Select(r =>
        {
            var revs = revisions[r.d.Id].ToList();
            var inForce = r.SiteId is { } s && todays.TryGetValue(s, out var today)
                ? revs.FirstOrDefault(x => x.RevisionNo == DocumentCurrent.NoOn(revs.Select(y => (y.RevisionNo, y.State, y.EffectiveDate)), today, r.d.CurrentRevisionNo))
                : R12Procedures.InForce(revs);
            return new ProcedureListItem(r.d.Id, identifiers.GetValueOrDefault(r.d.Id) ?? r.d.Title, r.d.Title, r.d.DocumentKindCode!, r.SiteId, inForce?.RevisionNo, inForce?.EffectiveDate,
                r.d.Status);
        })];
    }

    /// <summary>
    /// GET /procedures/{id}[?on=D]: the procedure, its revisions, the revision current today at its site (or on D; CSE-5, by effective date) and the
    /// header and entries of the newest revision (with on: of the revision current on D, R4-1); another site's or organization's id is 404.
    /// </summary>
    public async Task<ProcedureView> GetAsync(Guid documentId, CancellationToken ct = default, DateOnly? on = null)
    {
        var scope = await LoadAsync(documentId, ct);
        var d = scope.Doc;
        var revisions = await R12Procedures.RevisionsAsync(db, [d.Id], ct);
        var people = revisions.Where(r => r.ApprovedBy != null).Select(r => r.ApprovedBy!.Value).ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        // Run 13b Gate 4 (CSE-5): the current revision is computed from the effective dates (DocumentCurrent, the one rule): without on, on
        // today's date at the procedure's site; with on, on that date. A read never writes; the stored number catches up through the Worker job.
        var day = on ?? (scope.SiteId is { } site ? await R5Reads.LocalDateAsync(db, site, clock.UtcNow, ct) : (DateOnly?)null);
        var currentNo = day is { } dd ? DocumentCurrent.NoOn(revisions.Select(r => (r.RevisionNo, r.State, r.EffectiveDate)), dd, d.CurrentRevisionNo) : d.CurrentRevisionNo;
        // Orchestrator review R4-1: with ?on=D the header and the entries are those of the revision current on D (none in force on D: none shown);
        // without on they stay the newest revision's (the draft workspace the procedure page edits, as the view has always answered)
        var shown = on is not null
            ? revisions.FirstOrDefault(r => r.RevisionNo == currentNo)
            : revisions.Where(r => r.HeaderId != null).OrderByDescending(r => r.RevisionNo).FirstOrDefault();
        IReadOnlyDictionary<string, string?> header = new Dictionary<string, string?>();
        IReadOnlyList<ProcedureEntryView> entries = [];
        if (shown?.HeaderId is { } h)
        {
            var headerRow = await db.Set<PackRecord>().AsNoTracking().Where(p => p.Id == h).Select(p => new { p.Fields, p.RecordTypeId }).SingleOrDefaultAsync(ct);
            header = Fields(headerRow?.Fields);
            // Run 12 R1h (F659, PEN-32-AC3): the procedure view masks the header fields hidden from the caller, as the print answer does (F654).
            IReadOnlySet<string> hidden = new HashSet<string>(StringComparer.Ordinal);
            if (headerRow is not null) (header, _, hidden) = await MaskHeaderAsync(headerRow.RecordTypeId, header, null, ct);
            // Run 12 RF (r1b item (a), F736): the entries' fields are masked by the same hidden set
            entries = [.. (await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == h).OrderBy(e => e.Seq).ToListAsync(ct))
                .Select(e => new ProcedureEntryView(e.Id, e.EntryKind, e.Seq, Masked(Fields(e.Fields), hidden), e.Status))];
        }

        var identifier = header.GetValueOrDefault("identifier") ?? (await R12Procedures.IdentifiersAsync(db, [d.Id], ct)).GetValueOrDefault(d.Id) ?? d.Title;
        return new ProcedureView(d.Id, identifier, d.Title, d.DocumentKindCode!, scope.SiteId, d.Status, currentNo,
            [.. revisions.Select(r => new ProcedureRevisionView(r.Id, r.RevisionNo, r.State, r.HeaderId, r.EffectiveDate, r.ApprovedBy, r.ApprovedBy is { } a ? names.GetValueOrDefault(a) : null,
                r.CreatedBy, r.MinorEdit, r.RevisionNote))],
            header, entries, await documents.LinksAsync(d.Id, ct));
    }

    // ------------------------------------------------------------------------------------------------ point of work (SAF-22)

    /// <summary>
    /// GET /documents/{id}/revisions/{n}/print[?workOrderId]: the print page data of a procedure revision (any revision stays printable: a
    /// superseded one shows the newer revision's banner); audited assets.documentrevision.printed naming the work order.
    /// </summary>
    public async Task<ProcedurePrintView> PrintAsync(Guid documentId, int revisionNo, Guid? workOrderId, CancellationToken ct = default)
    {
        var view = await PrintViewAsync(documentId, revisionNo, workOrderId, ct);
        await audit.WriteAsync(new AuditEntry(ProcedureEvents.RevisionPrinted, AssetR5EntityTypes.DocumentRevision, await RevisionIdAsync(documentId, revisionNo, ct), null,
            new { document_id = documentId, revision_no = revisionNo, work_order_id = workOrderId, printed_by = actor.ActorId, banner = view.Banner }, SiteId: await SiteOfAsync(documentId, ct)), ct);
        return view;
    }

    /// <summary>GET /documents/{id}/revisions/{n}/export: the revision as a PDF (the print data); audited assets.documentrevision.exported before the file is answered.</summary>
    public async Task<(string Name, byte[] Content)> ExportAsync(Guid documentId, int revisionNo, CancellationToken ct = default)
    {
        var view = await PrintViewAsync(documentId, revisionNo, null, ct);
        var lines = new List<string>
        {
            $"{view.Identifier}  {view.Title}", $"Revision {view.RevisionNo}  {view.State}  Effective {Day(view.EffectiveDate)}",
        };
        if (view.Banner is { } banner) lines.Add(banner);
        lines.AddRange(view.EnergySources.Select(e => "Energy source: " + string.Join(", ", e.Where(kv => kv.Value is not null).Select(kv => $"{kv.Key} {kv.Value}"))));
        lines.AddRange(view.IsolationPoints.Select(e => "Isolation point: " + string.Join(", ", e.Where(kv => kv.Value is not null).Select(kv => $"{kv.Key} {kv.Value}"))));
        lines.AddRange(view.Sections.Where(kv => kv.Value is not null).Select(kv => $"{kv.Key}: {kv.Value}"));
        var pdf = ProcedurePdf.Render(lines);
        await audit.WriteAsync(new AuditEntry(ProcedureEvents.RevisionExported, AssetR5EntityTypes.DocumentRevision, await RevisionIdAsync(documentId, revisionNo, ct), null,
            new { document_id = documentId, revision_no = revisionNo, exported_by = actor.ActorId, bytes = pdf.Length }, SiteId: await SiteOfAsync(documentId, ct)), ct);
        return ($"{FileSafe(view.Identifier)}-revision-{revisionNo.ToString(CultureInfo.InvariantCulture)}.pdf", pdf);
    }

    private async Task<ProcedurePrintView> PrintViewAsync(Guid documentId, int revisionNo, Guid? workOrderId, CancellationToken ct)
    {
        var scope = await LoadAsync(documentId, ct);
        var revisions = await R12Procedures.RevisionsAsync(db, [documentId], ct);
        var rev = revisions.FirstOrDefault(r => r.RevisionNo == revisionNo) ?? throw new NotFoundException("Document revision");
        // Run 12 Gate 4 (CSE-33): a work order at a site the caller cannot view (work_orders.view) answers like an unknown one and is never echoed
        if (workOrderId is { } wo
            && (await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == wo).Select(w => (Guid?)w.SiteId).SingleOrDefaultAsync(ct) is not { } woSite
                || !await access.HasForSiteAsync(Areas.WorkOrders, Actions.View, woSite, ct)))
            throw new NotFoundException("Work order");
        IReadOnlyDictionary<string, string?> header = new Dictionary<string, string?>();
        var sources = new List<IReadOnlyDictionary<string, string?>>();
        var points = new List<IReadOnlyDictionary<string, string?>>();
        JsonObject? layout = null;
        if (rev.HeaderId is { } h)
        {
            var headerRow = await db.Set<PackRecord>().AsNoTracking().Where(p => p.Id == h).Select(p => new { p.Fields, p.LayoutVersion, p.RecordTypeId }).SingleOrDefaultAsync(ct);
            header = Fields(headerRow?.Fields);
            layout = headerRow is { LayoutVersion: { } lv } ? await HeaderLayoutAsync(headerRow.RecordTypeId, lv, ct) : null; // Run 12 R1f (F629, F630)
            IReadOnlySet<string> hidden = new HashSet<string>(StringComparer.Ordinal);
            if (headerRow is not null) (header, layout, hidden) = await MaskHeaderAsync(headerRow.RecordTypeId, header, layout, ct);
            // Run 12 RF (r1b item (a), F736): the entries' fields (print answer and PDF) are masked by the same hidden set
            foreach (var e in await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == h && e.Status == "active").OrderBy(e => e.Seq).ToListAsync(ct))
            {
                if (e.EntryKind == "energy_source") sources.Add(Masked(Fields(e.Fields), hidden));
                else if (e.EntryKind == "isolation_point") points.Add(Masked(Fields(e.Fields), hidden));
            }
        }

        var facts = revisions.Select(r => new ProcedureRevisionFact(r.RevisionNo, r.State, r.EffectiveDate)).ToList();
        var newer = rev.State == R5Values.RevisionDraft ? null : ProcedurePinRules.NewerApproved(rev.RevisionNo, facts);
        var sections = header.Where(kv => kv.Key.EndsWith("_steps", StringComparison.Ordinal)).ToDictionary(kv => kv.Key, kv => kv.Value);
        var identifier = header.GetValueOrDefault("identifier") ?? scope.Doc.Title;
        return new ProcedurePrintView(documentId, identifier, scope.Doc.Title, rev.RevisionNo, rev.State, rev.EffectiveDate, sources, points, sections, header,
            newer is null ? null : ProcedurePinRules.NewerBanner(newer), workOrderId, clock.UtcNow, layout);
    }

    /// <summary>
    /// Run 12 R1g (F654, PEN-32-AC3): the header fields hidden from the caller (IRecordVisibility, the rule the record read applies,
    /// PackRecordService.MaskAsync) are absent from the header, from layout.fields and so from the sections (which are drawn from the header);
    /// the print answer and the PDF export both come through here.
    /// </summary>
    private async Task<(IReadOnlyDictionary<string, string?> Header, JsonObject? Layout, IReadOnlySet<string> Hidden)> MaskHeaderAsync(Guid recordTypeId,
        IReadOnlyDictionary<string, string?> header, JsonObject? layout, CancellationToken ct)
    {
        IReadOnlySet<string> none = new HashSet<string>(StringComparer.Ordinal);
        var code = await db.Set<RecordType>().AsNoTracking().Where(t => t.Id == recordTypeId).Select(t => t.Code).SingleOrDefaultAsync(ct);
        if (code is null) return (header, layout, none);
        var hidden = await visibility.HiddenFieldsAsync(code, ct);
        if (hidden.Count == 0) return (header, layout, none);
        return (Masked(header, hidden), PackLayoutJson.WithoutFields(layout, hidden), hidden);
    }

    /// <summary>Run 12 RF (r1b item (a), F736): the fields without the hidden ones (the header's and the entries' alike).</summary>
    private static IReadOnlyDictionary<string, string?> Masked(IReadOnlyDictionary<string, string?> fields, IReadOnlySet<string> hidden) =>
        hidden.Count == 0 ? fields : fields.Where(kv => !hidden.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

    /// <summary>Run 12 R1f (F629, F630): the header record's own layout version of its type, as the API answers a layout (camelCase keys).</summary>
    private async Task<JsonObject?> HeaderLayoutAsync(Guid recordTypeId, int layoutVersion, CancellationToken ct)
    {
        var layouts = await db.Set<RecordType>().AsNoTracking().Where(t => t.Id == recordTypeId).Select(t => t.Layouts).SingleOrDefaultAsync(ct);
        return layouts is not null && JsonNode.Parse(layouts) is JsonArray a && a.OfType<JsonObject>().FirstOrDefault(x => (int?)x["layout_version"] == layoutVersion) is { } stored
            ? PackLayoutJson.Answer(stored)
            : null;
    }

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>
    /// S27 / F522 / F597: a procedure of a regulated kind (or of a kind no loaded content describes: the safe direction) is created and revised by a
    /// person only; one records.regulatedaction.refused row in its own unit, then 403 regulated_action_person_only.
    /// </summary>
    private async Task RegulatedActorProcedureAsync(Guid? documentId, string? kindCode, R12Procedures.KindInfo? kind, string action, CancellationToken ct)
    {
        if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        if (documentId is not null && kindCode is null) return; // not a procedure: the caller's 404
        if (kind is not null && !kind.Regulated) return;
        await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, AssetR5EntityTypes.Document, documentId ?? Guid.Empty, null,
            new
            {
                actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action, subject_kind = RegulatedSubjects.DocumentRevision, document_id = documentId,
                document_kind = kindCode, reason = "human_only", code = RegulatedActorGuard.Code,
            }), ct);
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
    }

    /// <summary>A procedure the caller sees (documents.view at its register row's site); anything else is the unknown-id 404.</summary>
    private async Task<DocumentService.DocScope> LoadAsync(Guid documentId, CancellationToken ct)
    {
        DocumentService.DocScope scope;
        try
        {
            scope = await documents.LoadAsync(documentId, ct);
        }
        catch (NotFoundException)
        {
            throw new NotFoundException(Entity);
        }

        if (scope.Doc.DocumentKindCode is null) throw new NotFoundException(Entity);
        return scope;
    }

    /// <summary>
    /// The document-subject requirements of the kind (pack content qualification_requirements naming the kind) become rows of this procedure:
    /// subject document (this id), scope document, the role, the check points, warn (F505, F573; the switch-on provisioner leaves them to here).
    /// </summary>
    private async Task RequirementsAsync(Document doc, R12Procedures.KindInfo kind, Guid site, CancellationToken ct)
    {
        var content = await db.Database.SqlQuery<string>($"""
            SELECT v.content::text AS "Value" FROM platform.pack_content_version v JOIN platform.pack p ON p.id = v.pack_id
            WHERE p.code = {kind.PackCode} AND v.content IS NOT NULL ORDER BY v.effective_from DESC, v.created_at DESC LIMIT 1
            """).ToListAsync(ct);
        if (content.Count == 0 || JsonNode.Parse(content[0])?["qualification_requirements"] is not JsonArray items) return;
        foreach (var q in items.OfType<JsonObject>().Where(q => (string?)q["subject_kind"] == "document" && (string?)q["subject_ref"] == kind.Code))
        {
            var typeName = ((string?)q["qualification_type"]?["name"])?.Trim();
            if (string.IsNullOrEmpty(typeName)) continue;
            var normalized = typeName.ToLowerInvariant();
            var type = await db.Set<QualificationType>().FirstOrDefaultAsync(t => t.NameNormalized == normalized, ct);
            if (type is null)
            {
                type = new QualificationType { OrgId = doc.OrgId, Id = Ids.New(), Name = typeName, RequiresExpiry = false, RequiresEvidence = false, Status = "active" };
                db.Add(type);
                await db.SaveChangesAsync(ct);
            }

            string[] checkAt = q["check_at"] is JsonArray ca ? [.. ca.Select(c => (string)c!)] : ["assignment"];
            var row = new QualificationRequirement
            {
                Id = Ids.New(), SubjectKind = "document", SubjectId = doc.Id, QualificationTypeId = type.Id, ScopeKind = "document", ScopeRefId = doc.Id,
                RoleCode = (string?)q["role_code"], CheckAt = checkAt, Enforcement = "warn",
                PackProvisioned = true, // Run 14 R7 (FX14-5, M252): the durable pack-provisioned flag
            };
            db.Add(row);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(Wrenchwell.Modules.Identity.Contracts.QualificationRequirementPackEvents.Provisioned, "qualification_requirement", row.Id, null,
                new
                {
                    pack = kind.PackCode, code = (string?)q["code"], subject_kind = "document", subject_id = doc.Id, qualification_type = type.Name, check_at = checkAt, enforcement = "warn",
                    role_code = row.RoleCode,
                }, SiteId: site), ct);
        }
    }

    private async Task<Guid> TypeValueAsync(CancellationToken ct)
    {
        var values = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                            join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                            where v.Active && l.NameNormalized == ControlledDocumentService.TypeList
                            orderby v.SortOrder, v.Label
                            select new { v.Id, v.Code }).ToListAsync(ct);
        return values.FirstOrDefault(v => v.Code == "procedure")?.Id ?? values.FirstOrDefault(v => v.Code == "other")?.Id ?? values.FirstOrDefault()?.Id
               ?? throw new CodedException(409, ProcedureCodes.KindInvalid, "The controlled document type list has no value; ask an administrator to add one.");
    }

    private async Task<Guid> RevisionIdAsync(Guid documentId, int revisionNo, CancellationToken ct) =>
        await db.Set<DocumentRevision>().AsNoTracking().Where(r => r.DocumentId == documentId && r.RevisionNo == revisionNo).Select(r => r.Id).SingleAsync(ct);

    private async Task<Guid?> SiteOfAsync(Guid documentId, CancellationToken ct) =>
        await db.Set<ControlledDocument>().AsNoTracking().Where(c => c.DocumentId == documentId).Select(c => c.SiteId).SingleOrDefaultAsync(ct);

    private static IReadOnlyDictionary<string, string?> Fields(string? json)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (json is null || JsonNode.Parse(json) is not JsonObject o) return result;
        foreach (var (k, v) in o) result[k] = v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : v?.ToJsonString();
        return result;
    }

    private static string HeaderTitle(string identifier, int revisionNo) => $"{identifier} revision {revisionNo.ToString(CultureInfo.InvariantCulture)}";

    private static string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "not set";

    private static string FileSafe(string text) => new([.. text.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-')]);
}

/// <summary>
/// Run 12 R1d (SAF-17; Addendum S7, S10, S41; F611): GET /assets/no-procedure?siteId: the assets of the site flagged lockout required (an
/// uncleared flag) with no open link to a procedure (a document with a kind, not archived) and no locked exception claim on the asset that
/// is not withdrawn in the effective overlay (the newest withdrawn addendum, else the field). assets.view at the site; another site or
/// organization answers the unknown-site 404.
/// </summary>
public sealed class NoProcedureService(AppDbContext db, AssetAccess access) : INoProcedureCounts
{
    private const int ListMax = 2000;

    public sealed class Row
    {
        public Guid AssetId { get; init; }

        public string Name { get; init; } = string.Empty;

        public string Tag { get; init; } = string.Empty;

        public Guid FlaggedBy { get; init; }

        public DateTimeOffset FlaggedAt { get; init; }
    }

    public async Task<NoProcedureList> ListAsync(Guid? siteId, CancellationToken ct = default)
    {
        if (siteId is not { } site) throw new ValidationException("siteId", "Choose the site.");
        if (!await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == site, ct) || !await access.HasForSiteAsync(Areas.Assets, Actions.View, site, ct)) throw new NotFoundException("Site");
        var rows = await RowsAsync(site, ct);
        var items = rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.AssetId).Take(ListMax)
            .Select(r => new NoProcedureRow(r.AssetId, r.Name, r.Tag, site, r.FlaggedBy, r.FlaggedAt)).ToList();
        return new NoProcedureList(items, items.Count);
    }

    /// <summary>Run 12 R6 (SAF-70, D12): the dashboard figure is the count of the same rows (no access check: the dashboard decided the scope).</summary>
    public async Task<int> CountAsync(Guid siteId, CancellationToken ct = default) => (await RowsAsync(siteId, ct)).Count;

    private async Task<List<Row>> RowsAsync(Guid site, CancellationToken ct)
    {
        var flag = ProcedureSafetyCodes.LockoutRequiredFlag;
        var exception = ProcedureSafetyCodes.ExceptionRecordType;
        var withdrawn = ProcedureSafetyCodes.WithdrawnField;
        return await db.Database.SqlQuery<Row>($$"""
            SELECT DISTINCT ON (a.id) a.id AS "AssetId", a.name AS "Name", a.tag AS "Tag", f.created_by AS "FlaggedBy", f.created_at AS "FlaggedAt"
            FROM app.asset a
            JOIN app.location_closure c ON c.org_id = a.org_id AND c.descendant_id = a.location_id AND c.ancestor_id = {{site}}
            JOIN app.asset_pack_flag f ON f.org_id = a.org_id AND f.asset_id = a.id AND f.cleared_at IS NULL
            JOIN platform.pack_flag_definition d ON d.id = f.pack_flag_definition_id AND d.code = {{flag}}
            WHERE NOT EXISTS (SELECT 1 FROM app.document_link l JOIN app.document doc ON doc.org_id = l.org_id AND doc.id = l.document_id
                              WHERE l.org_id = a.org_id AND l.target_kind = 'asset' AND l.target_id = a.id AND l.ended_at IS NULL
                                AND doc.document_kind_code IS NOT NULL AND doc.status <> 'archived')
              AND NOT EXISTS (SELECT 1 FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id
                              WHERE p.org_id = a.org_id AND t.code = {{exception}} AND p.locked_at IS NOT NULL
                                AND (p.asset_id = a.id OR p.fields ->> 'equipment' = a.id::text)
                                AND coalesce((SELECT ad.new_value #>> '{}' FROM app.pack_record_addendum ad
                                              WHERE ad.org_id = p.org_id AND ad.pack_record_id = p.id AND ad.kind = 'field_change' AND ad.field_code = {{withdrawn}}
                                              ORDER BY ad.seq DESC LIMIT 1), p.fields ->> {{withdrawn}}, 'false') <> 'true')
            ORDER BY a.id, f.created_at DESC
            """).ToListAsync(ct);
    }
}

/// <summary>A minimal PDF writer (one or more pages of plain Helvetica text, ASCII), enough for the procedure export and the structured placeholder; no outside library.</summary>
public static class ProcedurePdf
{
    private const int LinesPerPage = 48;
    private const int CharsPerLine = 95;

    public static byte[] Render(IEnumerable<string> lines)
    {
        var wrapped = lines.SelectMany(Wrap).ToList();
        if (wrapped.Count == 0) wrapped.Add(string.Empty);
        var pages = wrapped.Chunk(LinesPerPage).ToList();
        var objects = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>", string.Empty, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>" };
        var kids = new List<int>();
        foreach (var page in pages)
        {
            var text = new StringBuilder("BT /F1 10 Tf 50 760 Td 14 TL\n");
            foreach (var l in page) text.Append('(').Append(Escape(l)).Append(") Tj T*\n");
            text.Append("ET");
            var content = text.ToString();
            objects.Add($"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}\nendstream");
            var contentNo = objects.Count;
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {contentNo} 0 R >>");
            kids.Add(objects.Count);
        }

        objects[1] = $"<< /Type /Pages /Kids [{string.Join(' ', kids.Select(k => $"{k} 0 R"))}] /Count {kids.Count} >>";
        // Run 12 R1 review item 8: a running byte count for the xref offsets (the document is not re-stringified per object; the same bytes)
        var sb = new StringBuilder();
        var bytes = 0;
        void Append(string part)
        {
            sb.Append(part);
            bytes += Encoding.ASCII.GetByteCount(part);
        }

        Append("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(bytes);
            Append(string.Create(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n"));
        }

        var xref = bytes;
        sb.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        sb.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static IEnumerable<string> Wrap(string line)
    {
        var ascii = new string([.. line.Select(c => c is >= ' ' and <= '~' ? c : '?')]);
        if (ascii.Length == 0) yield return string.Empty;
        for (var i = 0; i < ascii.Length; i += CharsPerLine) yield return ascii.Substring(i, Math.Min(CharsPerLine, ascii.Length - i));
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal);
}
