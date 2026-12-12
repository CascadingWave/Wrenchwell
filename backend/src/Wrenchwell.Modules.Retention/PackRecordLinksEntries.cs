using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R1c (S5b, F500; R1 spec sections 2.4, 5): the links of a pack record to other records by kind and id. The record is reached by the
/// detail rule of <see cref="PackRecordService"/> (the unknown-id 404 otherwise); the target must exist in the caller's organization (row-level
/// security makes another organization's id invisible, so a random id and a foreign id answer alike, 404). One open link per record, kind and
/// target (ux_pack_record_link_open: two people at once, one 201 and one 409 link_exists). A link ends once with a reason (3 to 500) and is
/// never deleted. records.packlink.added / ended in the same unit of work. A regulated record is changed by a person only (RegulatedActorGate).
/// </summary>
public sealed class PackRecordLinkService(AppDbContext db, IAuditWriter audit, PackRecordAccess access, PackRecordService records, PackWhenFollowUps followUps,
    RegulatedActorGate gate)
{
    public const string Entity = "Pack record link";
    public const string TargetEntity = "Link target";
    private const int ReasonMin = 3;
    private const int ReasonMax = 500;
    private const int ListMax = 500;

    public async Task<IReadOnlyList<PackRecordLinkView>> ListAsync(Guid recordId, CancellationToken ct = default)
    {
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct, requirePackOn: false);
        var rows = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == row.Id).OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).Take(ListMax).ToListAsync(ct);
        await records.SubReadViewedAsync(row, type, ct); // Run 12 review fix I5 (F1034): the read's viewed row
        // Run 12 Gate 4 (CSE-25): the role "incident" of a follow-up link says an incident exists; a reader an incident type is hidden from reads
        // the link with no role (the permit board hides the same fact)
        var neutral = rows.Any(l => l.Role == PackR6Values.IncidentLinkRole) && (await records.HiddenTypesAsync(ct)).Any(IsIncidentType);
        return [.. rows.Select(l => neutral && l.Role == PackR6Values.IncidentLinkRole ? View(l) with { Role = null } : View(l))];
    }

    public Task<PackRecordLinkView> AddAsync(Guid recordId, AddPackRecordLink req, CancellationToken ct = default) => AddAsync(recordId, req, postLockFollowUp: false, ct);

    /// <summary>
    /// Run 12 Gate 4 (CSE-1, F1056): the follow-up link of a post_lock entry (a deviation found after the certification: its corrective work
    /// order or retraining task) is still added to the locked record; the route never sets <paramref name="postLockFollowUp"/>.
    /// </summary>
    internal Task<PackRecordLinkView> AddFollowUpAsync(Guid recordId, AddPackRecordLink req, CancellationToken ct) => AddAsync(recordId, req, postLockFollowUp: true, ct);

    private async Task<PackRecordLinkView> AddAsync(Guid recordId, AddPackRecordLink req, bool postLockFollowUp, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        await records.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionLink, ct); // S27: a person only, before anything else
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct);
        access.EnsurePerson();
        await records.EnsureAsync(Actions.Edit, row.SiteId, ct);
        var kind = Clean(req.LinkKind);
        if (kind is null || !Run12SafetyValues.LinkKinds.Contains(kind))
            throw new ValidationException("linkKind", $"Choose a link kind: {string.Join(", ", Run12SafetyValues.LinkKinds)}.");
        if (req.TargetId is not { } target || target == Guid.Empty) throw new ValidationException("targetId", "Choose the record to link.");
        if (req.TargetRevisionNo is < 1) throw new ValidationException("targetRevisionNo", "A revision number starts at 1.");
        var role = Clean(req.Role);
        if (role is not null && !System.Text.RegularExpressions.Regex.IsMatch(role, "^[a-z][a-z0-9_]{0,39}$"))
            throw new ValidationException("role", "A link role is a lowercase code of up to 40 characters.");
        if (kind == Run12SafetyValues.LinkPackRecord && target == row.Id) throw new ValidationException("targetId", "A record is not linked to itself.");
        // Run 12 R3 (SAF-28-AC4, RS isolation) widened by Run 12 Gate 4 (CSE-23, F1056): a target of any kind at a site the caller cannot view,
        // a pack record the caller cannot read (the detail rule) and an incident link to a record that is not an incident answer like an
        // unknown target (no site or existence oracle, nothing stored)
        if (!await TargetAllowedAsync(kind, target, ct)) throw new NotFoundException(TargetEntity);
        if (!postLockFollowUp) await EnsureLinkableAsync(row, type, kind, RegulatedActorGate.ActionLink, ct); // Run 12 Gate 4 (CSE-1, F1056): not on a locked or closed record

        var link = await InsertAsync(db, audit, row, type.Code, kind, target, req.TargetRevisionNo, role, ct);
        // Run 13 R3 (FLT-39; layout component_set): a follow-up linked to its original with the layout's follow-up role
        if (kind == Run12SafetyValues.LinkPackRecord && PackComponentSets.ConfigOf(type, row.LayoutVersion) is { } cfg && role == cfg.FollowUpRole)
        {
            await audit.WriteAsync(new AuditEntry(FleetMaintenanceEvents.FollowupLinked, PackRecordEntityTypes.Record, row.Id, null,
                new { pack_record_id = row.Id, record_type = type.Code, original_record_id = target, link_id = link.Id, role }, null, SiteId: row.SiteId), ct);
        }

        await followUps.EvaluateAsync(row.Id, ct); // Run 12 R6 (SAF-66 AC3, F544, D9): the layout's follow-ups at link add
        return View(await db.Set<PackRecordLink>().AsNoTracking().SingleAsync(l => l.Id == link.Id, ct));
    }

    /// <summary>
    /// The one write of a pack record link and its records.packlink.added (the add route, the corrective work order of an incident and the
    /// follow-ups use it): one open link per record, kind and target (409 link_exists otherwise), in the caller's unit of work.
    /// </summary>
    internal static async Task<PackRecordLink> InsertAsync(AppDbContext db, IAuditWriter audit, PackRecord row, string typeCode, string kind, Guid target, int? targetRevisionNo,
        string? role, CancellationToken ct)
    {
        var link = new PackRecordLink { Id = Ids.New(), PackRecordId = row.Id, LinkKind = kind, TargetId = target, TargetRevisionNo = targetRevisionNo, Role = role };
        db.Add(link);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505", ConstraintName: Run12SafetyValues.LinkOpenUnique })
        {
            db.Entry(link).State = EntityState.Detached;
            throw new CodedException(409, PackRecordR12Codes.LinkExists, "This record is already linked to that record. End the open link first.");
        }

        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.LinkAdded, PackRecordR12EntityTypes.Link, link.Id, null,
            new { pack_record_id = row.Id, record_type = typeCode, link_kind = kind, target_id = target, target_revision_no = targetRevisionNo, role }, null, SiteId: row.SiteId), ct);
        return link;
    }

    public async Task<PackRecordLinkView> EndAsync(Guid recordId, Guid linkId, EndPackRecordLink req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await records.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionLinkEnd, ct); // S27: a person only, before anything else
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct);
        access.EnsurePerson();
        await records.EnsureAsync(Actions.Edit, row.SiteId, ct);
        var link = await db.Set<PackRecordLink>().SingleOrDefaultAsync(l => l.Id == linkId && l.PackRecordId == row.Id, ct) ?? throw new NotFoundException(Entity);
        var reason = Clean(req.Reason);
        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax) throw new ValidationException("reason", $"Say why the link ends, in {ReasonMin} to {ReasonMax} characters.");
        if (link.EndedAt is not null) throw new ConflictException("This link has already ended.");
        await EnsureLinkableAsync(row, type, link.LinkKind, RegulatedActorGate.ActionLinkEnd, ct); // Run 12 Gate 4 (CSE-1, F1056)
        link.EndedAt = await DbClock.NowAsync(db, ct);
        link.EndedBy = access.ActorId;
        link.EndedReason = reason;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("This link was changed by someone else. Reload and try again.");
        }

        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.LinkEnded, PackRecordR12EntityTypes.Link, link.Id, new { ended_at = (DateTimeOffset?)null },
            new { pack_record_id = row.Id, record_type = type.Code, link_kind = link.LinkKind, target_id = link.TargetId, ended_at = link.EndedAt }, reason, SiteId: row.SiteId), ct);
        return View(await db.Set<PackRecordLink>().AsNoTracking().SingleAsync(l => l.Id == link.Id, ct));
    }

    /// <summary>
    /// Run 12 Gate 4 (CSE-1, Developer ruling F1056; supersedes the F990 Tier 2 note): a link is added or ended only while the record is open.
    /// The record row is locked FOR UPDATE, so a final signature or a close at the same moment is decided before or after this request, never
    /// beside it. A locked record answers 409 record_locked, a closed one 409 record_sealed, each with exactly one records.regulatedaction.refused
    /// row in its own unit (the F980 precedent) and nothing else written; a link kind the layout keeps after the lock (post_lock_link_kinds)
    /// is allowed. Internal follow-ups write through <see cref="InsertAsync"/> and are not refused here.
    /// </summary>
    private async Task EnsureLinkableAsync(PackRecord row, RecordType type, string kind, string action, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {row.Id} FOR UPDATE", ct);
        var parent = await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == row.Id, ct);
        if (PackLayout.Of(type, parent.LayoutVersion) is { } layout && layout.PostLockLinkKinds.Contains(kind, StringComparer.Ordinal)) return;
        if (parent.LockedAt is not null)
        {
            await gate.SealedRefusalAsync(parent, type.Code, action, ct, PackRecordR12Codes.RecordLocked);
            throw PackRecordService.Locked();
        }

        if (parent.ClosedAt is not null || (PackRecordFields.Shape(type).Status(parent.Status)?.Closing ?? false))
        {
            await gate.SealedRefusalAsync(parent, type.Code, action, ct);
            throw new CodedException(409, PackRecordCodes.RecordSealed, PackRecordCodes.SealedText);
        }
    }

    /// <summary>
    /// The target of a kind exists in the caller's organization (row-level security: another organization's id is invisible) and, Run 12 Gate 4
    /// (CSE-23, F1056), the caller may see it: a target bound to a site (work order, asset, permit, asset document and its revisions, inspection
    /// instance, review task) needs pack_records.view at that site (the SAF-28-AC4 asset rule for every kind); a pack record target needs the
    /// record detail rule (hidden types, site, external scope); an incident link needs an incident record.
    /// </summary>
    private Task<bool> TargetAllowedAsync(string kind, Guid id, CancellationToken ct) => TargetAllowedAsync(kind, id, null, ct);

    /// <summary>
    /// Run 14 R4 review fix R4-1: the keyed link path of a module (<paramref name="recordSite"/> given; the module already decided the person and
    /// its own verb at the record's site): the target must exist in the organization AND be at the record's own site (a pack record target: a
    /// record of that site); a target of another site, or with no site where one is needed, answers like an unknown target. Without
    /// <paramref name="recordSite"/> it is the link route's rule (pack_records.view at the target's site, the record detail rule).
    /// </summary>
    internal async Task<bool> TargetAllowedAsync(string kind, Guid id, Guid? recordSite, CancellationToken ct)
    {
        if (kind is Run12SafetyValues.LinkPackRecord or Run12SafetyValues.LinkIncident)
        {
            if (recordSite is { } rs0)
            {
                var target = await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == id).Select(r => new { r.SiteId }).SingleOrDefaultAsync(ct);
                if (target is null || target.SiteId != rs0) return false;
            }
            else if (!(await records.VisibleIdsAsync([id], ct)).Contains(id)) return false;
            if (kind != Run12SafetyValues.LinkIncident) return true;
            var code = await (from r in db.Set<PackRecord>().AsNoTracking()
                              join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                              where r.Id == id
                              select t.Code).SingleAsync(ct);
            return IsIncidentType(code);
        }

        Guid? site;
        switch (kind)
        {
            case Run12SafetyValues.LinkWorkOrder:
                var wo = await db.Set<WorkOrder>().AsNoTracking().Where(x => x.Id == id).Select(x => new { x.SiteId }).SingleOrDefaultAsync(ct);
                if (wo is null) return false;
                site = wo.SiteId;
                break;
            case Run12SafetyValues.LinkAsset:
                if (!await db.Set<Asset>().AsNoTracking().AnyAsync(x => x.Id == id, ct)) return false;
                site = await records.SiteOfAssetAsync(id, ct);
                if (site is null) return false;
                break;
            case Run12SafetyValues.LinkPermit:
                var p = await db.Set<WorkOrderPermit>().AsNoTracking().Where(x => x.Id == id).Select(x => new { x.SiteId, x.WorkOrderId }).SingleOrDefaultAsync(ct);
                if (p is null) return false;
                site = p.SiteId ?? (p.WorkOrderId is { } pw
                    ? await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == pw).Select(w => (Guid?)w.SiteId).SingleOrDefaultAsync(ct)
                    : null);
                break;
            case Run12SafetyValues.LinkDocument:
            case Run12SafetyValues.LinkDocumentRevision:
                var docId = kind == Run12SafetyValues.LinkDocument
                    ? await db.Set<Document>().AsNoTracking().Where(x => x.Id == id).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct)
                    : await db.Set<DocumentRevision>().AsNoTracking().Where(x => x.Id == id).Select(x => (Guid?)x.DocumentId).SingleOrDefaultAsync(ct);
                if (docId is null) return false;
                var docAsset = await db.Set<Document>().AsNoTracking().Where(x => x.Id == docId).Select(x => x.AssetId).SingleOrDefaultAsync(ct);
                site = docAsset is { } da ? await records.SiteOfAssetAsync(da, ct) : null; // an organization-wide document has no site
                // Run 13 R5 FX13-4 CSE-23: a controlled document (a procedure) is at its register row's site; a document with neither an asset nor
                // a register site is organization-wide and is linked only by a person who views pack records at every site (its existence is not
                // proof of access); anyone else gets the unknown-target 404
                site ??= await db.Set<ControlledDocument>().AsNoTracking().Where(c => c.DocumentId == docId).Select(c => c.SiteId).FirstOrDefaultAsync(ct);
                // Fix delta nit (decision): an organization-wide document (no site) is linked, on the route AND on the keyed path, only by a
                // caller who views pack records at every site; anyone else gets the unknown-target 404 (its existence is not proof of access)
                if (site is null) return await access.SitesAsync(Actions.View, ct) is null;
                break;
            case Run12SafetyValues.LinkInspection:
                var instanceSite = await db.Set<InspectionInstance>().AsNoTracking().Where(x => x.Id == id).Select(x => (Guid?)x.SiteId).SingleOrDefaultAsync(ct);
                if (instanceSite is not null)
                {
                    site = instanceSite;
                    break;
                }

                // Run 12 Gate 4 self-close review (CR1-1): an inspection record has no site column; its site is its work order's (work_order_id
                // is NOT NULL), else its asset's. No derivable site is refused like an unknown id.
                var ir = await db.Set<InspectionRecord>().AsNoTracking().Where(x => x.Id == id).Select(x => new { x.WorkOrderId, x.AssetId }).SingleOrDefaultAsync(ct);
                if (ir is null) return false;
                site = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == ir.WorkOrderId).Select(w => (Guid?)w.SiteId).SingleOrDefaultAsync(ct)
                       ?? (ir.AssetId is { } ia ? await records.SiteOfAssetAsync(ia, ct) : null);
                if (site is null) return false;
                break;
            case Run12SafetyValues.LinkReviewTask:
                var taskSite = await db.Set<ReviewTask>().AsNoTracking().Where(x => x.Id == id).Select(x => (Guid?)x.SiteId).SingleOrDefaultAsync(ct);
                if (taskSite is null) return false;
                site = taskSite;
                break;
            case Run15R7Values.LinkCalibrationRecord:
                // Run 15 R7 (FDA-39, M279): a calibration record of the organization (RLS); its site is its instrument's
                var calAsset = await db.Set<CalibrationRecord>().AsNoTracking().Where(x => x.Id == id).Select(x => (Guid?)x.AssetId).SingleOrDefaultAsync(ct);
                if (calAsset is not { } ca) return false;
                site = await records.SiteOfAssetAsync(ca, ct);
                if (site is null) return false;
                break;
            case Run15R7Values.LinkWorkOrderStep:
                // Run 15 R7 (FDA-41, M279): a work order step of the organization (RLS); its site is its order's
                site = await (from st in db.Set<WorkOrderStep>().AsNoTracking()
                              join w in db.Set<WorkOrder>().AsNoTracking() on st.WorkOrderId equals w.Id
                              where st.Id == id
                              select (Guid?)w.SiteId).SingleOrDefaultAsync(ct);
                if (site is null) return false;
                break;
            case Run13FleetR4Values.LinkQualification:
                // Run 13 R4 (FLT-44, FLT-47; M219): a qualification of the organization (RLS); it has no site of its own, so the record's site decides
                if (!await db.Set<Qualification>().AsNoTracking().AnyAsync(x => x.Id == id, ct)) return false;
                site = null;
                break;
            default:
                return false;
        }

        if (recordSite is { } rs) return kind == Run13FleetR4Values.LinkQualification || site == rs;
        return site is not { } s || await access.SitesAsync(Actions.View, ct) is not { } sites || sites.Contains(s);
    }

    /// <summary>
    /// Run 12 Gate 4 (CSE-23, fork F1077): an incident record type: the shipped safety_incident, or a pack's own type whose code ends in
    /// _incident (the naming of the incident types; the catalog carries no other incident marker).
    /// </summary>
    internal static bool IsIncidentType(string code) => PackLinkRoleMask.IsIncidentType(code); // Run 13 R5 FX13-3 D1: the one rule (Wrenchwell.Data)

    private static PackRecordLinkView View(PackRecordLink l) =>
        new(l.Id, l.LinkKind, l.TargetId, l.TargetRevisionNo, l.Role, l.CreatedAt, l.CreatedBy, l.EndedAt, l.EndedBy, l.EndedReason);

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>
/// Run 12 R1c (S5c, F504, F590; R1 spec sections 2.4, 3.3, 5): the repeating entries of a pack record (isolation points, devices, steps). The
/// entry kind comes from the record's own layout; its fields are checked by the kind's own fields and never change after insert; only the
/// status moves along the kind's transitions, with a reason (3 to 500). The parent row is locked FOR UPDATE, so the seq and the unique_field
/// check (422 entry_duplicate) are decided on committed rows. On a locked parent an entry of a kind that is not post_lock is 409 record_locked,
/// on a closed parent 409 record_sealed (insert and status change). recorded_at and status_changed_at are the database clock; occurred_at is
/// the person's time. records.packentry.added / status_changed in the same unit of work. A person only (actor_kind human).
/// </summary>
public sealed class PackRecordEntryService(AppDbContext db, IAuditWriter audit, IClock clock, PackRecordAccess access, PackRecordService records, IEnumerable<IPackEntryHook> hooks)
{
    /// <summary>
    /// Run 14 R4 (REF-42-AC6, REF-43-AC7; spec 5): the verb an entry of <paramref name="kind"/> needs at the site: the kind's requires_verb, else
    /// the layout's access entry_verb, else pack_records.edit (as built). 403 naming the verb otherwise.
    /// </summary>
    private async Task EnsureEntryVerbAsync(PackLayout? layout, PackEntryKind? kind, Guid siteId, CancellationToken ct)
    {
        if ((kind?.RequiresVerb ?? layout?.AccessEntryVerb) is { } verb)
        {
            if (!await records.HasVerbAsync(verb, siteId, ct)) throw new ForbiddenException($"You need {verb} at this site.");
            return;
        }

        await records.EnsureAsync(Actions.Edit, siteId, ct);
    }

    private async Task<string> ZoneAsync(Guid siteId, CancellationToken ct) =>
        await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleAsync(ct);

    public const string Entity = "Pack record entry";
    private const int ReasonMin = 3;
    private const int ReasonMax = 500;
    private const int ListMax = 1000;

    public async Task<IReadOnlyList<PackRecordEntryView>> ListAsync(Guid recordId, CancellationToken ct = default)
    {
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct, requirePackOn: false);
        var rows = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id).OrderBy(e => e.Seq).Take(ListMax).ToListAsync(ct);
        await records.SubReadViewedAsync(row, type, ct); // Run 12 review fix I5 (F1034): the read's viewed row
        // Run 12 Gate 4 (CSE-13): an entry field hidden from the reader by a field rule of the record type is masked, as on /procedures/{id}
        var hidden = await records.HiddenFieldsAsync(type.Code, ct);
        return [.. rows.Select(e => hidden.Count == 0 ? View(e) : View(e) with { Fields = View(e).Fields.Where(f => !hidden.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value) })];
    }

    public Task<PackRecordEntryView> AddAsync(Guid recordId, AddPackRecordEntry req, CancellationToken ct = default) => AddAsync(recordId, req, owner: false, ct);

    /// <summary>
    /// Run 12 Gate 4 (CSE-10): the write of an entry kind kept by its own service (the inspection deviation: DeviationService, with the SAF-31
    /// deviations_found check and the approve verb for accepted); <paramref name="owner"/> is set only by that service, never by the route.
    /// </summary>
    internal Task<PackRecordEntryView> AddOwnedAsync(Guid recordId, AddPackRecordEntry req, CancellationToken ct) => AddAsync(recordId, req, owner: true, ct);

    private async Task<PackRecordEntryView> AddAsync(Guid recordId, AddPackRecordEntry req, bool owner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        // Run 14 R5 (REF-53-AC6; F1105 order, as RecordSigning.VisibleBeforeGuardAsync; H25): a person acting through a refused source meets visibility
        // first (unseen = the unknown 404, no row); non-person actor kinds keep the guard first (403)
        if (access.Kind == ActorKind.User && RegulatedActorGuard.IsRefusedSource(access.Source)) _ = await records.VisibleAsync(recordId, track: false, ct);
        await records.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionEntry, ct); // S27: a person only, before anything else
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct);
        access.EnsurePerson();
        var layout = PackLayout.Of(type, row.LayoutVersion);
        var kindCode = req.EntryKind?.Trim();
        var kind = string.IsNullOrEmpty(kindCode) ? null : layout?.Entry(kindCode);
        await EnsureEntryVerbAsync(layout, kind, row.SiteId, ct); // Run 14 R4: the kind's verb (or the layout's access verb), else pack_records.edit
        await records.EnsureTemplateAsync(layout, row.SiteId, ct); // S22 / SAF-24 AC4: the template restriction holds for entries too
        if (kind is null) throw new CodedException(422, PackRecordCodes.FieldsInvalid, "Choose an entry kind of this record's layout.");
        if (kind.DedicatedRoute) throw DedicatedRoute(); // Run 12 R5 (F504): kept by its own routes
        if (!owner && IsOwnedKind(type, kind.Code)) throw DedicatedRoute(); // Run 12 Gate 4 (CSE-10): a deviation is recorded through its own route
        if (kind.Statuses.Count == 0) throw new CodedException(422, PackRecordCodes.StatusInvalid, "This entry kind has no statuses.");
        var shape = new PackTypeShape(type, kind.Fields, []);
        var fields = PackRecordFields.Merge(shape, new Dictionary<string, string?>(), req.Fields);
        await records.CheckLayoutValuesAsync(shape, null, fields, ct);
        // Run 14 R4 (H6): a kind with initial_statuses is created in the status the person chose (a test held or failed)
        var initial = kind.Statuses[0].Code;
        if (kind.InitialStatuses.Count > 0)
        {
            initial = req.Status?.Trim() ?? string.Empty;
            if (!kind.InitialStatuses.Contains(initial))
                throw new CodedException(422, PackRecordCodes.StatusInvalid, $"Choose the result: {string.Join(", ", kind.InitialStatuses)}.", new Dictionary<string, object?> { ["field"] = "status" });
        }

        // Run 14 R4 (spec 4.4): the entry hooks of the record type check and derive fields before the insert (same transaction)
        var occurredAt = req.OccurredAt ?? clock.UtcNow;
        var mine = hooks.Where(h => h.Handles(type.Code)).ToList();
        PackEntryHookContext? hookContext = null;
        if (mine.Count > 0)
        {
            hookContext = new PackEntryHookContext(row.Id, type.Code, row.SiteId, row.AssetId, kind.Code, initial, fields, occurredAt, req.RefEntryId, access.ActorId,
                await ZoneAsync(row.SiteId, ct), clock.UtcNow);
            foreach (var h in mine)
                if (await h.PrepareAddAsync(hookContext, ct) is { } derived)
                    foreach (var (k, v) in derived) fields[k] = v;
            hookContext = hookContext with { Fields = fields };
        }
        // Run 13 R3 (FLT-39 AC4; layout component_set): a follow-up lists only components of its original's set
        if (PackComponentSets.ConfigOf(type, row.LayoutVersion) is { } cfg && cfg.EntryKind == kind.Code && fields.GetValueOrDefault(cfg.KeyField) is { Length: > 0 } key
            && await PackComponentSets.RootOfAsync(db, row.Id, cfg, ct) is var root && root != row.Id)
        {
            var set = await PackComponentSets.SetAsync(db, root, cfg, ct, serialize: false);
            if (!set.Latest.Any(c => c.Key == key))
                throw new CodedException(422, FleetMaintenanceCodes.ComponentNotInOriginal, $"The component {key} is not on the original report; a follow-up lists the original's components only.",
                    new Dictionary<string, object?> { ["field"] = cfg.KeyField });
        }

        // the parent row is locked: seq, the unique field and the lock are decided on committed rows (two people at once: one entry, one refusal)
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {row.Id} FOR UPDATE", ct);
        var parent = await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == row.Id, ct);
        EnsureParentOpen(parent, type, kind.PostLock);
        // Run 12 Gate 4 (CSE-7, F1067): an entry of a kind not kept after the lock is not added once a slot is signed (409 record_partially_signed)
        if (!kind.PostLock) await records.EnsureNotPartiallySignedAsync(parent, type, RegulatedActorGate.ActionEntry, ct);
        if (kind.UniqueField is { } uf && fields.GetValueOrDefault(uf) is { } unique)
        {
            var open = kind.Statuses.Where(s => !s.Closing).Select(s => s.Code).ToList();
            var match = JsonSerializer.Serialize(new Dictionary<string, string?> { [uf] = unique });
            if (await db.Set<PackRecordEntry>().AsNoTracking().AnyAsync(e => e.PackRecordId == row.Id && e.EntryKind == kind.Code && open.Contains(e.Status)
                                                                               && EF.Functions.JsonContains(e.Fields, match), ct))
                throw new CodedException(422, PackRecordR12Codes.EntryDuplicate,
                    kind.DuplicateMessage is { } text ? text.Replace("{value}", unique, StringComparison.Ordinal) : $"An active {kind.Code} with {uf} {unique} is already on this record.");
        }

        if (req.RefEntryId is { } refId && !await db.Set<PackRecordEntry>().AsNoTracking().AnyAsync(e => e.Id == refId && e.PackRecordId == row.Id, ct))
            throw new ValidationException("refEntryId", "Choose an entry of this record.");
        var seq = (await db.Set<PackRecordEntry>().Where(e => e.PackRecordId == row.Id).MaxAsync(e => (int?)e.Seq, ct) ?? 0) + 1;
        var stored = PackRecordFields.Write(fields);
        // Run 13 R4 (FLT-48-AC5; layout flag_open_entries): the entry records whether entries of the named kind were still open (a boolean)
        var flag = layout?.Entry(kind.Code) is not null ? FlagOf(type, row.LayoutVersion, kind.Code) : null;
        bool? flagged = null;
        if (flag is { } fl)
        {
            var kindOfLayout = layout!.Entry(fl.EntryKind);
            var openCodes = kindOfLayout?.Statuses.Where(s => !s.Closing).Select(s => s.Code).ToList() ?? [];
            flagged = await db.Set<PackRecordEntry>().AsNoTracking().AnyAsync(e => e.PackRecordId == row.Id && e.EntryKind == fl.EntryKind && openCodes.Contains(e.Status), ct);
            stored = FleetR4LayoutRules.WithBoolean(stored, fl.Field, flagged.Value);
        }

        var entry = new PackRecordEntry
        {
            Id = Ids.New(), PackRecordId = row.Id, EntryKind = kind.Code, Seq = seq, Fields = stored, Status = initial,
            RefEntryId = req.RefEntryId, PostLock = kind.PostLock, ActorUserId = access.ActorId, OccurredAt = occurredAt,
        };
        db.Add(entry);
        await SaveAsync(entry, ct);
        // Run 14 R4 (R3 H6): kind and status are top-level for an engine start filter such as {kind, status}. Entry fields stay ONLY under "fields",
        // where the audit masking of hidden layout fields applies (F1412, RS: copying them top-level leaked hidden values to the audit viewer and exports)
        var payload = new Dictionary<string, object?>
        {
            ["pack_record_id"] = row.Id, ["record_type"] = type.Code, ["entry_kind"] = kind.Code, ["kind"] = kind.Code, ["seq"] = seq, ["status"] = entry.Status, ["fields"] = fields,
            ["occurred_at"] = entry.OccurredAt, ["post_lock"] = kind.PostLock,
        };
        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.EntryAdded, PackRecordR12EntityTypes.Entry, entry.Id, null, payload, null, SiteId: row.SiteId), ct);
        if (flag is { } f2)
        {
            await audit.WriteAsync(new AuditEntry(RecordsFleetR4Events.StickerRecorded, PackRecordEntityTypes.Record, row.Id, null,
                new Dictionary<string, object?>
                {
                    ["pack_record_id"] = row.Id, ["entry_id"] = entry.Id, ["entry_kind"] = kind.Code, ["fields"] = fields, [f2.Field] = flagged, ["recorded_by"] = access.ActorId,
                    ["occurred_at"] = entry.OccurredAt,
                }, null, SiteId: row.SiteId), ct);
        }

        PackEntryHookResult? said = null;
        if (hookContext is not null)
            foreach (var h in mine)
                said = await h.AddedAsync(hookContext, entry.Id, ct) ?? said; // Run 14 R4 (spec 4.4): in the entry's transaction
        return View(await db.Set<PackRecordEntry>().AsNoTracking().SingleAsync(e => e.Id == entry.Id, ct)) with { Hook = said };
    }

    public Task<PackRecordEntryView> ChangeStatusAsync(Guid recordId, Guid entryId, ChangePackRecordEntryStatus req, CancellationToken ct = default) =>
        ChangeStatusAsync(recordId, entryId, req, owner: false, ct);

    /// <summary>Run 12 Gate 4 (CSE-10): the status move of an owned entry kind by its own service (see <see cref="AddOwnedAsync"/>).</summary>
    internal Task<PackRecordEntryView> ChangeOwnedStatusAsync(Guid recordId, Guid entryId, ChangePackRecordEntryStatus req, CancellationToken ct) =>
        ChangeStatusAsync(recordId, entryId, req, owner: true, ct);

    private async Task<PackRecordEntryView> ChangeStatusAsync(Guid recordId, Guid entryId, ChangePackRecordEntryStatus req, bool owner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        await records.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionEntryStatus, ct); // S27: a person only, before anything else
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct);
        access.EnsurePerson();
        var layout = PackLayout.Of(type, row.LayoutVersion);
        var entry = await db.Set<PackRecordEntry>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == entryId && e.PackRecordId == row.Id, ct);
        await EnsureEntryVerbAsync(layout, entry is null ? null : layout?.Entry(entry.EntryKind), row.SiteId, ct); // Run 14 R4: the kind's verb, else pack_records.edit
        await records.EnsureTemplateAsync(layout, row.SiteId, ct);
        if (entry is null) throw new NotFoundException(Entity);
        // Run 14 R6 (REF-65-AC1, spec 4.4; F1445): an entry of a closed or locked record (not of a kind kept after closing) never moves, before the
        // transition check: a regulated sealed record answers 409 record_sealed_regulated, any other closed or locked one its established code,
        // each with one records.regulatedaction.refused row in its own unit
        if (row.LockedAt is not null && !entry.PostLock)
        {
            // a record locked by its final signature keeps the established answer (record_locked; a post-lock kind still moves)
            await records.Gate.SealedRefusalAsync(row, type.Code, RegulatedActorGate.ActionEntryStatus, ct, PackRecordR12Codes.RecordLocked);
            throw PackRecordService.Locked();
        }

        if (row.LockedAt is null && row.SealedRegulated)
        {
            await records.Gate.SealedRefusalAsync(row, type.Code, RegulatedActorGate.ActionEntryStatus, ct, PackRecordCodes.SealedRegulated);
            throw new CodedException(409, PackRecordCodes.SealedRegulated, PackRecordCodes.SealedRegulatedText);
        }

        if (!entry.PostLock && (row.ClosedAt is not null || (PackRecordFields.Shape(type).Status(row.Status)?.Closing ?? false)))
        {
            await records.Gate.SealedRefusalAsync(row, type.Code, RegulatedActorGate.ActionEntryStatus, ct, PackRecordCodes.RecordSealed);
            throw new CodedException(409, PackRecordCodes.RecordSealed, PackRecordCodes.SealedText);
        }
        // Run 13 R4 (FLT-48-AC4; layout completion): the move into the completion status is decided by the repair's work order or its note
        var completion = CompletionOf(type, row.LayoutVersion, entry.EntryKind);
        string? completionNote = null;
        var kind = layout?.Entry(entry.EntryKind) ?? throw new CodedException(422, PackRecordCodes.StatusInvalid, "This entry kind is not in the record's layout.");
        // Run 14 R4 (REF-42-AC2, REF-47-AC5): the status fields the layout lists for the target status (kept on the audit row)
        var statusFields = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (completion is { } cfg && req.Status?.Trim() == cfg.Status)
            completionNote = await CompletionAsync(row, entry, cfg, req.Fields, ct);
        else if (req.Status?.Trim() is { } target && kind.StatusFields.TryGetValue(target, out var allowed))
            statusFields = StatusFieldsOf(req.Fields, allowed.Required, allowed.Optional);
        else if (req.Fields is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
            throw new CodedException(422, PackRecordR12Codes.EntryImmutable, "The fields of an entry never change. Withdraw it and add a new entry instead.");
        // Run 13 R2 (FLT-31 AC6): an append-only entry (a driver review) never changes once written
        if (kind.AppendOnly) throw new CodedException(409, PackRecordR12Codes.EntryAppendOnly, "This entry is kept as written; it never changes.");
        if (kind.DedicatedRoute) throw DedicatedRoute(); // Run 12 R5 (F504, QA22 A17): a device moves only through its own routes (applier, or removal by another)
        if (!owner && IsOwnedKind(type, kind.Code)) throw DedicatedRoute(); // Run 12 Gate 4 (CSE-10): a deviation is resolved through its own route
        var to = req.Status?.Trim();
        var current = kind.Statuses.FirstOrDefault(s => s.Code == entry.Status);
        if (to is null || current.Transitions is null || !current.Transitions.Contains(to))
            throw new CodedException(422, PackRecordCodes.StatusInvalid, $"An entry in {entry.Status} moves to: {string.Join(", ", current.Transitions ?? [])}.");
        var reason = req.Reason?.Trim();
        if (completion is not null && string.IsNullOrEmpty(reason)) reason = completionNote; // Run 13 R4: the completion note (or the work order's completion) is the reason
        if (string.IsNullOrEmpty(reason) || reason.Length < ReasonMin || reason.Length > ReasonMax)
            throw new ValidationException("reason", $"Say why the status changes, in {ReasonMin} to {ReasonMax} characters.");

        var mine = hooks.Where(h => h.Handles(type.Code)).ToList();
        var statusContext = new PackEntryStatusContext(row.Id, type.Code, row.SiteId, entry.Id, entry.EntryKind, entry.Status, to, reason, statusFields, access.ActorId);
        foreach (var h in mine) await h.PrepareStatusAsync(statusContext, ct); // Run 14 R4 (spec 4.4)

        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {row.Id} FOR UPDATE", ct);
        var parent = await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == row.Id, ct);
        EnsureParentOpen(parent, type, entry.PostLock);
        var tracked = await db.Set<PackRecordEntry>().SingleAsync(e => e.Id == entryId, ct);
        await db.Entry(tracked).ReloadAsync(ct);
        if (tracked.Status != entry.Status) throw new ConflictException("This entry was changed by someone else. Reload and try again.");
        var old = tracked.Status;
        // Run 14 R4 (REF-47-AC5): a move to the same status (the layout allows it to carry new status fields, such as the leak flags) changes no column:
        // the database keeps the status columns with the status (M113); the change is the audit row with its fields, reason and person
        if (to != old || statusFields.Count == 0)
        {
            tracked.Status = to;
            tracked.StatusChangedBy = access.ActorId;
            tracked.StatusReason = reason;
            tracked.StatusOccurredAt = req.OccurredAt;
            tracked.StatusChangedAt = await DbClock.NowAsync(db, ct);
            await SaveAsync(tracked, ct);
        }
        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.EntryStatusChanged, PackRecordR12EntityTypes.Entry, tracked.Id, new { status = old },
            new
            {
                pack_record_id = row.Id, entry_id = tracked.Id, record_type = type.Code, entry_kind = tracked.EntryKind, seq = tracked.Seq, status = to, status_occurred_at = req.OccurredAt,
                fields = statusFields.Count == 0 ? null : statusFields, changed_by = access.ActorId,
            }, reason,
            SiteId: row.SiteId), ct);
        foreach (var h in mine) await h.StatusChangedAsync(statusContext, ct); // Run 14 R4 (spec 4.4): same transaction
        if (completion is { } done && to == done.Status)
        {
            await audit.WriteAsync(new AuditEntry(RecordsFleetR4Events.RepairCompleted, PackRecordEntityTypes.Record, row.Id, null,
                new { pack_record_id = row.Id, entry_id = tracked.Id, seq = tracked.Seq, entry_kind = tracked.EntryKind, completion_note = completionNote, completed_by = access.ActorId }, reason,
                SiteId: row.SiteId), ct);
        }

        return View(await db.Set<PackRecordEntry>().AsNoTracking().SingleAsync(e => e.Id == entryId, ct));
    }

    private sealed record CompletionRule(string Status, string NoteField, int NoteMin, int NoteMax, bool WorkOrderLink);

    private sealed record FlagRule(string Field, string EntryKind);

    private static JsonObject? EntryKindJson(RecordType type, int? layoutVersion, string kindCode) =>
        (PackLayout.Of(type, layoutVersion)?.Json["entry_kinds"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(k => (string?)k["code"] == kindCode);

    private static CompletionRule? CompletionOf(RecordType type, int? layoutVersion, string kindCode) =>
        EntryKindJson(type, layoutVersion, kindCode)?[FleetR4LayoutRules.CompletionKey] is JsonObject c && (string?)c["status"] is { } s
            ? new CompletionRule(s, (string?)c["note_field"] ?? "completion_note", (int?)c["note_min"] ?? ReasonMin, (int?)c["note_max"] ?? ReasonMax, (bool?)c["work_order_link"] == true)
            : null;

    private static FlagRule? FlagOf(RecordType type, int? layoutVersion, string kindCode) =>
        EntryKindJson(type, layoutVersion, kindCode)?[FleetR4LayoutRules.FlagOpenEntriesKey] is JsonObject f && (string?)f["field"] is { } field && (string?)f["entry_kind"] is { } ek
            ? new FlagRule(field, ek)
            : null;

    /// <summary>
    /// Run 13 R4 (FLT-48-AC4): a repair with its own work order (the link of role entry_&lt;seq&gt;) completes only when that order is completed
    /// (409 repair_work_order_not_completed); a repair without one completes with a note of the layout's length (422 otherwise). The body may
    /// carry only the note field. The note (or "Work order completed") is the status reason.
    /// </summary>
    private async Task<string> CompletionAsync(PackRecord row, PackRecordEntry entry, CompletionRule cfg, JsonElement? body, CancellationToken ct)
    {
        string? note = null;
        if (body is { ValueKind: JsonValueKind.Object } b)
        {
            foreach (var p in b.EnumerateObject())
            {
                if (p.Name != cfg.NoteField) throw new CodedException(422, PackRecordR12Codes.EntryImmutable, "The fields of an entry never change; only the completion note is given here.");
                note = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()?.Trim() : null;
            }
        }

        var role = FleetR4LayoutRules.EntryRole(entry.Seq);
        var order = cfg.WorkOrderLink
            ? await (from l in db.Set<PackRecordLink>().AsNoTracking()
                     join w in db.Set<WorkOrder>().AsNoTracking() on l.TargetId equals w.Id
                     where l.PackRecordId == row.Id && l.LinkKind == Run12SafetyValues.LinkWorkOrder && l.Role == role && l.EndedAt == null
                     select new { w.Number, w.Status }).FirstOrDefaultAsync(ct)
            : null;
        if (order is not null)
        {
            if (order.Status is not ("completed" or "closed"))
                throw new CodedException(409, RecordsFleetR4Codes.RepairWorkOrderNotCompleted, $"Work order {order.Number} of this repair is not completed yet.",
                    new Dictionary<string, object?> { ["workOrderNumber"] = order.Number, ["workOrderStatus"] = order.Status });
            return string.IsNullOrEmpty(note) ? $"Work order {order.Number} completed" : note;
        }

        if (string.IsNullOrEmpty(note) || note.Length < cfg.NoteMin || note.Length > cfg.NoteMax)
            throw new CodedException(422, PackRecordCodes.FieldsInvalid, $"Say where and how the repair was done, in {cfg.NoteMin} to {cfg.NoteMax} characters.",
                new Dictionary<string, object?> { ["field"] = cfg.NoteField });
        return note;
    }

    /// <summary>Run 14 R4 (REF-42-AC2): the status fields of a change: every required one non-empty (422 naming it), nothing outside the list (entry_immutable).</summary>
    private static Dictionary<string, string?> StatusFieldsOf(JsonElement? body, IReadOnlyList<string> required, IReadOnlyList<string> optional)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (body is { ValueKind: JsonValueKind.Object } b)
        {
            foreach (var p in b.EnumerateObject())
            {
                if (!required.Contains(p.Name) && !optional.Contains(p.Name))
                    throw new CodedException(422, PackRecordR12Codes.EntryImmutable, $"The field {p.Name} is not changed with this status.", new Dictionary<string, object?> { ["field"] = p.Name });
                values[p.Name] = p.Value.ValueKind switch
                {
                    JsonValueKind.Null or JsonValueKind.Undefined => null,
                    JsonValueKind.String => string.IsNullOrWhiteSpace(p.Value.GetString()) ? null : p.Value.GetString()!.Trim(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => p.Value.GetRawText(),
                };
            }
        }

        foreach (var r in required)
            if (values.GetValueOrDefault(r) is null) throw new ValidationException(r, $"Give {r.Replace('_', ' ')} with this status.");
        return values;
    }

    private static CodedException DedicatedRoute() =>
        new(409, PackRecordR12Codes.EntryDedicatedRoute, "Entries of this kind are recorded and moved on their own screen, not here.");

    /// <summary>
    /// Run 12 Gate 4 (CSE-10): the entry kinds a module service owns although the shipped layout does not mark them dedicated_route (changing
    /// the shipped layout would need a new layout version): the deviation of the lockout inspection (DeviationService: deviations_found must be
    /// yes before the certification, accepted needs pack_records.approve).
    /// </summary>
    private static bool IsOwnedKind(RecordType type, string kindCode) =>
        type.Code == InspectionR12Values.InspectionType && kindCode == InspectionR12Values.DeviationKind;

    /// <summary>F504 / F590: a locked parent takes post_lock kinds only (409 record_locked); a closed parent the same (409 record_sealed).</summary>
    private static void EnsureParentOpen(PackRecord parent, RecordType type, bool postLock)
    {
        if (postLock) return;
        if (parent.LockedAt is not null) throw PackRecordService.Locked();
        var closing = PackRecordFields.Shape(type).Status(parent.Status)?.Closing ?? false;
        if (parent.ClosedAt is not null || closing)
            throw new CodedException(409, PackRecordCodes.RecordSealed, "This record is closed. Only entries of a kind kept after closing are added.");
    }

    private async Task SaveAsync(PackRecordEntry entry, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException p)
        {
            db.Entry(entry).State = EntityState.Detached;
            throw p switch
            {
                { SqlState: "WW001", ConstraintName: Run12SafetyValues.EntryParentClosed } => PackRecordService.Locked(),
                { SqlState: "WW001", ConstraintName: Run12SafetyValues.EntryImmutable } => new CodedException(422, PackRecordR12Codes.EntryImmutable, "The fields of an entry never change."),
                { SqlState: "23505" } => new ConflictException("Another entry was added at the same moment. Reload and try again."),
                _ => e,
            };
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("This entry was changed by someone else. Reload and try again.");
        }
    }

    private static PackRecordEntryView View(PackRecordEntry e) =>
        new(e.Id, e.EntryKind, e.Seq, PackRecordFields.Read(e.Fields), e.Status, e.ActorUserId, e.OccurredAt, e.RecordedAt, e.PostLock, e.RefEntryId, e.StatusChangedAt,
            e.StatusChangedBy, e.StatusReason, e.StatusOccurredAt);
}
