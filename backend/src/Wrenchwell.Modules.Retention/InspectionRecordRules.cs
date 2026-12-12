using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>What a type rule is given: the record type, the site, the record being edited (null at create) and its fields before the edit.</summary>
public sealed record PackRecordRuleContext(RecordType Type, Guid SiteId, PackRecord? Existing, IReadOnlyDictionary<string, string?>? Before);

/// <summary>
/// Run 12 R3: the per-type rules a pack record type adds to the generic create and edit (registered by the round that ships the type, called
/// by <see cref="PackRecordService"/> in its transaction): derive and check fields before the save, and act once the record exists. A type
/// the rule does not know is left alone.
/// </summary>
public interface IPackRecordTypeRules
{
    Task PrepareAsync(PackRecordRuleContext context, Dictionary<string, string?> fields, CancellationToken ct = default);

    Task CreatedAsync(PackRecord row, RecordType type, CancellationToken ct = default);

    /// <summary>Run 13 Gate 4 (CS13-11): a field_change addendum was added to the record (open or closed), in the addendum's transaction.</summary>
    Task FieldAmendedAsync(PackRecord row, RecordType type, string fieldCode, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>
/// Run 12 R3 (SAF-26, SAF-28 to SAF-30; Functional Spec Safety R3 sections 2, 3.2, 3.3, 3.5; Addendum S5, S12, S13; forks F503, F739): the
/// rules of the lockout_inspection record and the procedure_inspection_marker.
/// <list type="bullet">
/// <item>Create and edit: the date of inspection is never after the site's today (422 fields_invalid); the procedure of an inspection is set
/// when it is opened; uses_tagout and full_protection_prompt are derived from the isolation points of the revision in force on the inspection
/// date (any active point tag_only; any lockable point recorded with method tag); performed_by names an eligible inspector (S12: never a person
/// of the procedure-user set, never one without the inspector qualification), else 409 inspector_not_eligible with
/// records.inspection.inspector_refused in its own unit.</item>
/// <item>At create: the revision in force on the inspection date is stamped (pack_record_link document_revision, records.packlink.added) and
/// the slot 1 roster is seeded from the qualifications scoped to the procedure in force on that date (role authorized; affected too when the
/// procedure uses tags), records.slotassignment.assigned per person.</item>
/// <item>Slot signed: an inspection's slot 1 acknowledgment writes records.inspection.reviewed (also after the lock, S36, never a record
/// change); the marker's approval moves it to active (records.packrecord.status_changed, records.inspectionmarker.activated).</item>
/// <item>Closed: an ended marker writes records.inspectionmarker.ended.</item>
/// </list>
/// Every row is written in the caller's transaction except the inspector refusal (its own unit, the refusal stands).
/// </summary>
public sealed class InspectionRecordRules(AppDbContext db, IAuditWriter audit, IClock clock, InspectionEligibilityService eligibility, RecordsSideEffects side, IActorContext actor,
    RegulatedActorGate gate)
    : IPackRecordTypeRules, IPackRecordLifecycle
{
    public async Task PrepareAsync(PackRecordRuleContext context, Dictionary<string, string?> fields, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(fields);
        // review fix cluster F (fixitems_r3b 2): a marker is created at its procedure's site (as ruling F759 for the inspection), so the marker
        // the reminders and the compliance report key by (site, procedure) is the one the inspection triggers read
        if (context.Type.Code == InspectionR12Values.MarkerType && context.Existing is null
            && Guid.TryParse(fields.GetValueOrDefault(InspectionR12Values.FieldProcedure), out var markerProcedure)
            && await ProcedureSiteAsync(markerProcedure, null, ct) is { } markerSite && markerSite != context.SiteId)
            throw new CodedException(422, SafetyInspectionCodes.MarkerSiteMismatch, SafetyInspectionCodes.MarkerSiteMismatchText, new Dictionary<string, object?> { ["field"] = "siteId" });
        if (context.Type.Code != InspectionR12Values.InspectionType) return;
        var zone = await eligibility.ZoneAsync(context.SiteId, ct);
        // Run 12 RF D (fixitems_r3 item 7): the procedure is immutable unconditionally on an edit (also setting one on a stored record without it)
        if (context.Before is { } before
            && !string.Equals(before.GetValueOrDefault(InspectionR12Values.FieldProcedure), fields.GetValueOrDefault(InspectionR12Values.FieldProcedure), StringComparison.Ordinal))
            throw PackRecordFields.Invalid("The procedure of an inspection is set when the inspection is opened.");
        var date = SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone);
        if (fields.GetValueOrDefault(InspectionR12Values.FieldOccurredAt) is { } at
            && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var occurred))
        {
            date = SiteDateMath.ToSiteLocalDate(occurred, zone);
            if (date > SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone))
                throw new CodedException(422, PackRecordCodes.FieldsInvalid, SafetyInspectionCodes.FutureDate, new Dictionary<string, object?> { ["field"] = InspectionR12Values.FieldOccurredAt });
        }

        if (!Guid.TryParse(fields.GetValueOrDefault(InspectionR12Values.FieldProcedure), out var doc)) return;
        var revision = await RevisionInForceAsync(doc, date, ct);
        if (revision is null) throw new CodedException(422, PackRecordCodes.FieldsInvalid, SafetyInspectionCodes.NoRevisionInForce,
            new Dictionary<string, object?> { ["field"] = InspectionR12Values.FieldProcedure });
        // Run 12 RF D (ruling F759): an inspection is recorded at its procedure's site, so its certification never completes another site's clock
        if (context.Existing is null && await ProcedureSiteAsync(doc, revision.Value.HeaderId, ct) is { } procedureSite && procedureSite != context.SiteId)
            throw new CodedException(422, SafetyInspectionCodes.SiteMismatch, SafetyInspectionCodes.SiteMismatchText, new Dictionary<string, object?> { ["field"] = "siteId" });
        // Run 12 RF D (fixitems_r3 item 7): an occurred_at edit may not move the inspection under another revision than the one stamped at create
        if (context.Existing is { } existing && context.Before?.GetValueOrDefault(InspectionR12Values.FieldOccurredAt) != fields.GetValueOrDefault(InspectionR12Values.FieldOccurredAt)
            && await StampedRevisionAsync(existing.Id, ct) is { } stamped && stamped != revision.Value.Id)
            throw new CodedException(409, SafetyInspectionCodes.RevisionChanged, SafetyInspectionCodes.RevisionChangedText,
                new Dictionary<string, object?> { ["field"] = InspectionR12Values.FieldOccurredAt });
        var (tagOnly, tagged) = await TagFactsAsync(revision.Value.HeaderId, ct);
        fields[InspectionR12Values.FieldUsesTagout] = tagOnly ? "true" : "false";
        fields[InspectionR12Values.FieldFullProtectionPrompt] = tagged ? "true" : "false";

        // S12 / SAF-27-AC1: the inspector named on the record is eligible on the inspection date (checked when it is set or changes)
        var performer = fields.GetValueOrDefault(InspectionR12Values.FieldPerformedBy);
        if (!Guid.TryParse(performer, out var inspector) || (context.Before?.GetValueOrDefault(InspectionR12Values.FieldPerformedBy) == performer
                                                              && context.Before?.GetValueOrDefault(InspectionR12Values.FieldOccurredAt) == fields.GetValueOrDefault(InspectionR12Values.FieldOccurredAt)))
            return;
        var reason = await eligibility.ReasonAsync(inspector, doc, context.SiteId, date, ct)
                     ?? (!(await eligibility.QualifiedAsync(date, ct)).Contains(inspector) ? "not_qualified" : null);
        if (reason is null) return;
        await side.AuditAsync(new AuditEntry(SafetyInspectionEvents.InspectorRefused, PackRecordEntityTypes.Record, context.Existing?.Id ?? context.Type.Id, null,
            new
            {
                pack_record_id = context.Existing?.Id, record_type = context.Type.Code, inspector_user_id = inspector, document_id = doc, inspection_date = date, reason_set = reason,
                code = SafetyInspectionCodes.InspectorNotEligible,
            }, null, SiteId: context.SiteId), ct);
        throw new CodedException(409, SafetyInspectionCodes.InspectorNotEligible, SafetyInspectionCodes.InspectorNotEligibleText,
            new Dictionary<string, object?> { ["reason_set"] = reason, ["field"] = InspectionR12Values.FieldPerformedBy });
    }

    public async Task CreatedAsync(PackRecord row, RecordType type, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(type);
        if (type.Code != InspectionR12Values.InspectionType) return;
        // S27 / F522: the stamped link and the seeded roster are regulated writes (the create ran the guard first; this is the writer's own check)
        if (await gate.RegulatedActorRecordAsync(row.Id, RegulatedActorGate.ActionLink, ct) == RegulatedActorGate.Outcome.Run9SourceRefused)
            throw new CodedException(403, PackRecordCodes.ActorNotAllowed, "Only a person can change or sign a pack record.");
        var values = PackRecordFields.Read(row.Fields);
        if (!Guid.TryParse(values.GetValueOrDefault(InspectionR12Values.FieldProcedure), out var doc)) return;
        var date = await eligibility.InspectionDateAsync(row, ct);
        var revision = await RevisionInForceAsync(doc, date, ct) ?? throw new CodedException(422, PackRecordCodes.FieldsInvalid, SafetyInspectionCodes.NoRevisionInForce);
        var link = new PackRecordLink
        {
            Id = Ids.New(), PackRecordId = row.Id, LinkKind = Run12SafetyValues.LinkDocumentRevision, TargetId = revision.Id, TargetRevisionNo = revision.No,
        };
        db.Add(link);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.LinkAdded, PackRecordR12EntityTypes.Link, link.Id, null,
            new { pack_record_id = row.Id, record_type = type.Code, link_kind = link.LinkKind, target_id = link.TargetId, target_revision_no = link.TargetRevisionNo, role = (string?)null, stamped = true },
            null, SiteId: row.SiteId), ct);

        var roles = values.GetValueOrDefault(InspectionR12Values.FieldUsesTagout) == "true"
            ? new[] { InspectionR12Values.RoleAuthorized, InspectionR12Values.RoleAffected }
            : new[] { InspectionR12Values.RoleAuthorized };
        var people = await db.Set<Qualification>().AsNoTracking()
            .Where(q => q.ScopeKind == InspectionR12Values.DocumentScope && q.ScopeRefId == doc && q.RoleCode != null && roles.Contains(q.RoleCode)
                        && Wrenchwell.Modules.Identity.Contracts.QualificationHolding.NotWithdrawn.Contains(q.Status) /* Run 14 R6 (R6-1): suspended is not held */ && (q.IssuedOn == null || q.IssuedOn <= date) && (q.EndedOn == null || q.EndedOn >= Wrenchwell.SharedKernel.QualificationEndedRule.CurrentEndedFloor(date) /* Run 16 R3 (FX16-2): exclusive, the shared rule */)
                        && (q.ExpiresOn == null || q.ExpiresOn >= date))
            .Select(q => q.UserId).Distinct().ToListAsync(ct);
        var active = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id) && u.Status == "active" && u.Id != SystemActor.Id).Select(u => u.Id)
            .OrderBy(u => u).ToListAsync(ct);
        foreach (var user in active)
        {
            var a = new RecordSlotAssignment { Id = Ids.New(), PackRecordId = row.Id, SlotNo = InspectionR12Values.RosterSlot, AssignedUserId = user, AssignedBy = Me };
            db.Add(a);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(RecordSigningEvents.SlotAssigned, RecordSigningEntityTypes.SlotAssignment, a.Id, null,
                new { pack_record_id = row.Id, slot_no = a.SlotNo, assigned_user_id = user, seeded = true }, null, SiteId: row.SiteId), ct);
        }
    }

    // ------------------------------------------------------------------------------------------------ lifecycle (IPackRecordLifecycle)

    public Task ClosedAsync(Guid packRecordId, CancellationToken ct = default) => MarkerEndedAsync(packRecordId, ct);

    public Task FieldAmendedAsync(Guid packRecordId, string fieldCode, CancellationToken ct = default) => Task.CompletedTask;

    public async Task SlotSignedAsync(Guid packRecordId, int slotNo, Guid signatureId, bool afterLock, CancellationToken ct = default)
    {
        var row = await (from r in db.Set<PackRecord>().AsNoTracking()
                         join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                         where r.Id == packRecordId
                         select new { r.Id, r.SiteId, r.Status, r.RecordVersion, t.Code }).SingleOrDefaultAsync(ct);
        if (row is null) return;
        if (row.Code == InspectionR12Values.InspectionType && slotNo == InspectionR12Values.RosterSlot)
        {
            await audit.WriteAsync(new AuditEntry(SafetyInspectionEvents.Reviewed, PackRecordEntityTypes.Record, row.Id, null,
                new { pack_record_id = row.Id, slot_no = slotNo, signature_id = signatureId, signer_user_id = Me, after_certification = afterLock }, null, SiteId: row.SiteId), ct);
            return;
        }

        // Run 12 RF D (fixitems_r3 item 7): only the approval (slot 1) activates a proposed marker
        if (row.Code != InspectionR12Values.MarkerType || row.Status != InspectionR12Values.MarkerProposed || slotNo != MarkerApprovalSlot) return;
        var me = Me;
        var active = InspectionR12Values.MarkerActive;
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE app.pack_record SET status = {active}, record_version = record_version + 1, updated_by = {me}, row_version = row_version + 1
            WHERE id = {row.Id} AND status = {InspectionR12Values.MarkerProposed}
            """, ct);
        if (changed != 1) throw new ConflictException("This marker was changed by someone else. Reload and try again.");
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.StatusChanged, PackRecordEntityTypes.Record, row.Id, new { status = row.Status },
            new { status = active, record_version = row.RecordVersion + 1 }, null, SiteId: row.SiteId), ct);
        await audit.WriteAsync(new AuditEntry(SafetyInspectionEvents.MarkerActivated, PackRecordEntityTypes.Record, row.Id, new { status = row.Status },
            new { pack_record_id = row.Id, status = active, signature_id = signatureId, approver_user_id = me }, null, SiteId: row.SiteId), ct);
    }

    private async Task MarkerEndedAsync(Guid packRecordId, CancellationToken ct)
    {
        var row = await (from r in db.Set<PackRecord>().AsNoTracking()
                         join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                         where r.Id == packRecordId
                         select new { r.Id, r.SiteId, r.Status, t.Code }).SingleOrDefaultAsync(ct);
        if (row is null || row.Code != InspectionR12Values.MarkerType) return;
        await audit.WriteAsync(new AuditEntry(SafetyInspectionEvents.MarkerEnded, PackRecordEntityTypes.Record, row.Id, null,
            new { pack_record_id = row.Id, status = row.Status, ended_by = Me }, null, SiteId: row.SiteId), ct);
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private const int MarkerApprovalSlot = 1;

    /// <summary>
    /// The site of the procedure: the header of the revision in force, else the newest header of the document; review fix cluster F
    /// (fixitems_r3b 4): without any header (legacy data) the document's register site (controlled_document.site_id); null when none is known.
    /// </summary>
    private async Task<Guid?> ProcedureSiteAsync(Guid documentId, Guid? headerId, CancellationToken ct)
    {
        var header = headerId ?? (await R12Procedures.RevisionsAsync(db, [documentId], ct)).Where(r => r.HeaderId != null)
            .OrderByDescending(r => r.RevisionNo).Select(r => r.HeaderId).FirstOrDefault();
        if (header is { } h) return await db.Set<PackRecord>().AsNoTracking().Where(p => p.Id == h).Select(p => (Guid?)p.SiteId).SingleOrDefaultAsync(ct);
        return await db.Set<ControlledDocument>().AsNoTracking().Where(c => c.DocumentId == documentId && c.SiteId != null)
            .OrderBy(c => c.CreatedAt).Select(c => c.SiteId).FirstOrDefaultAsync(ct);
    }

    /// <summary>The document revision stamped on the inspection at create (the open document_revision link), or null.</summary>
    private async Task<Guid?> StampedRevisionAsync(Guid packRecordId, CancellationToken ct) =>
        await db.Set<PackRecordLink>().AsNoTracking()
            .Where(l => l.PackRecordId == packRecordId && l.LinkKind == Run12SafetyValues.LinkDocumentRevision && l.EndedAt == null)
            .OrderBy(l => l.CreatedAt).Select(l => (Guid?)l.TargetId).FirstOrDefaultAsync(ct);

    /// <summary>The revision in force on the date: the highest approved (or since superseded) revision effective on or before it, with its header.</summary>
    internal async Task<(Guid Id, int No, Guid? HeaderId)?> RevisionInForceAsync(Guid documentId, DateOnly date, CancellationToken ct)
    {
        var revisions = await R12Procedures.RevisionsAsync(db, [documentId], ct);
        var hit = revisions.Where(r => r.EffectiveDate is { } d && d <= date && r.State != R5Values.RevisionDraft && r.ApprovedBy != null)
            .OrderByDescending(r => r.RevisionNo).FirstOrDefault();
        return hit is null ? null : (hit.Id, hit.RevisionNo, hit.HeaderId);
    }

    /// <summary>SAF-30: (any active isolation point is tag_only, any active lockable point is recorded with method tag) on the revision's header.</summary>
    private async Task<(bool TagOnly, bool Tagged)> TagFactsAsync(Guid? headerId, CancellationToken ct)
    {
        if (headerId is not { } header) return (false, false);
        var points = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == header && e.EntryKind == InspectionR12Values.IsolationPointKind && e.Status == "active")
            .Select(e => e.Fields).ToListAsync(ct);
        var tagOnly = false;
        var tagged = false;
        foreach (var f in points.Select(PackRecordFields.Read))
        {
            var capability = f.GetValueOrDefault("lock_capability");
            if (capability == "tag_only") tagOnly = true;
            if (capability == "lockable" && f.GetValueOrDefault(InspectionR12Values.FieldMethod) == "tag") tagged = true;
        }

        return (tagOnly, tagged);
    }

    private Guid Me => actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;

    internal static JsonObject? Parse(string? text) => text is null ? null : JsonNode.Parse(text) as JsonObject;
}
