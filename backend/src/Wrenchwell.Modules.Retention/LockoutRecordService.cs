using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R5 (per-job lockout record, SAF-37 to SAF-42; Functional Spec Safety R5 sections 3, 4, 5; Addendum S5, S16, S22, S27, S39, S41;
/// forks F501 to F504, F509, F590, F837, F838). A lockout record is a regulated pack_record of type lockout_record created through
/// <see cref="PackRecordService.CreateAsync"/> (records.packrecord.created of the type, F509) and linked to its work order, asset and (when
/// one applies) procedure revision; every mutable fact is an R1 pack_record_entry row (fields immutable at insert; a removal, a leave, a
/// transfer or the end of verification_continues is a STATUS move, F504) whose kinds, statuses, transitions, step sequence and close
/// requirements are layout data. Every write: the person-only guard first (S27, F502), the record's detail rule (the unknown-id 404 for another
/// organization, another site or a family that is off), pack_records.edit at the record's site, the parent row locked FOR UPDATE (two people
/// at once: one decision each on committed rows), then the entry and its records.packentry.* row in the same unit of work. Warnings never
/// block (D6); nothing here reads or changes the work order's state (D4).
/// </summary>
public sealed class LockoutRecordService(
    AppDbContext db, IAuditWriter audit, IClock clock, PackRecordAccess access, PackRecordService records, RegulatedActorGate gate, PackTypeCatalog catalog,
    ISiteCalendarReader calendars, IRecordVisibility visibility, IServiceProvider services, ILogger<LockoutRecordService> log)
{
    public const string EntryEntity = "Pack record entry";
    public const string WorkOrderEntity = "Work order";
    private const string ClosedOrder = "closed";
    private const string CancelledOrder = "cancelled";
    private const string ProcedureRole = "procedure";
    private const int ReasonMin = 3;
    private const int ReasonMax = 500;
    private const int NoProcedureReasonMin = 10;
    private const int CrewMax = 100;
    private const int HowMax = 100;
    private const int NameMax = 200;
    private const string Before = "before";
    private const string After = "after";

    // ------------------------------------------------------------------------------------------------ create

    /// <summary>
    /// POST /lockout-records (SAF-37-AC1, AC3, AC7): the record on a work order the caller may create pack records for (else the work order's
    /// unknown-id 404); a Closed or Cancelled order 409 work_order_closed; the revision is the order's loto pin, else procedureRevisionId (an
    /// approved revision in force; superseded 422 revision_superseded, a draft 422 revision_not_approved), else a no-procedure reason of 10 to
    /// 500 characters (none: 422 procedure_required). The order is never changed.
    /// </summary>
    public async Task<LockoutRecordView> CreateAsync(CreateLockoutRecord req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await gate.RegulatedActorTypeAsync(LockoutValues.RecordType, null, ct); // S27 / F502: a person only, before anything is looked up
        access.EnsurePerson();
        var wo = await OrderForCreateAsync(req.WorkOrderId, ct);
        var type = await catalog.ByCodeAsync(LockoutValues.RecordType, wo.SiteId, ct);
        if (wo.Status is ClosedOrder or CancelledOrder) throw new CodedException(409, LockoutCodes.WorkOrderClosed, LockoutCodes.WorkOrderClosedText);

        var revision = await RevisionForCreateAsync(wo.Id, req.ProcedureRevisionId, ct);
        var reason = Clean(req.NoProcedureReason);
        if (revision is null)
        {
            if (reason is null) throw new CodedException(422, LockoutCodes.ProcedureRequired, "Choose the procedure revision, or say why no procedure applies (10 to 500 characters).");
            if (reason.Length is < NoProcedureReasonMin or > ReasonMax)
                throw new CodedException(422, LockoutCodes.ProcedureRequired, $"Say why no procedure applies in {NoProcedureReasonMin} to {ReasonMax} characters.");
        }
        else
        {
            reason = null; // a record under a procedure carries no no-procedure reason
        }

        var asset = await db.Set<WorkOrderAsset>().AsNoTracking().Where(a => a.WorkOrderId == wo.Id && a.RemovedAt == null).OrderBy(a => a.Sequence).Select(a => (Guid?)a.AssetId)
            .FirstOrDefaultAsync(ct);
        var fields = new Dictionary<string, System.Text.Json.JsonElement>
        {
            ["group_mode"] = Json(req.GroupMode == true ? "true" : "false"),
        };
        if (Clean(req.WorkDescription) is { } description) fields["work_description"] = Json(description);
        if (reason is not null) fields["no_procedure_reason"] = Json(reason);
        var title = Bound($"Lockout record {wo.Number}" + (Clean(req.WorkDescription) is { } d ? $": {d}" : string.Empty), 200);
        var made = await records.CreateAsync(new CreatePackRecord(type.Code, wo.SiteId, asset, null, title, fields), ct);

        await LinkAsync(made.Id, type.Code, wo.SiteId, Run12SafetyValues.LinkWorkOrder, wo.Id, null, null, ct);
        if (asset is { } a) await LinkAsync(made.Id, type.Code, wo.SiteId, Run12SafetyValues.LinkAsset, a, null, null, ct);
        if (revision is { } r) await LinkAsync(made.Id, type.Code, wo.SiteId, Run12SafetyValues.LinkDocumentRevision, r.Id, r.RevisionNo, ProcedureRole, ct);
        return await GetAsync(made.Id, ct);
    }

    private sealed record Order(Guid Id, Guid SiteId, string Number, string Status);

    /// <summary>The order under RLS at a site where the caller creates pack records; else the work order's unknown-id 404 (no site oracle).</summary>
    private async Task<Order> OrderForCreateAsync(Guid? id, CancellationToken ct)
    {
        if (id is not { } woId || woId == Guid.Empty) throw new ValidationException("workOrderId", "Choose the work order.");
        var wo = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == woId).Select(w => new Order(w.Id, w.SiteId, w.Number, w.Status)).SingleOrDefaultAsync(ct);
        if (wo is null || !await access.HasAsync(Actions.Create, wo.SiteId, ct)) throw new NotFoundException(WorkOrderEntity);
        return wo;
    }

    internal sealed record RevisionRef(Guid Id, Guid DocumentId, int RevisionNo);

    private async Task<RevisionRef?> RevisionForCreateAsync(Guid workOrderId, Guid? requested, CancellationToken ct)
    {
        // the order's loto pin wins (SAF-37-AC1: the revision Ana acknowledged on the safety panel)
        var pinned = await db.Set<WorkOrderSafetyItem>().AsNoTracking()
            .Where(i => i.WorkOrderId == workOrderId && i.Kind == ChecklistValues.SafetyLoto && i.RemovedAt == null && i.DocumentRevisionId != null)
            .OrderBy(i => i.Sequence).Select(i => i.DocumentRevisionId).FirstOrDefaultAsync(ct);
        var id = pinned ?? requested;
        if (id is not { } revisionId) return null;
        var rev = await db.Set<DocumentRevision>().AsNoTracking().Where(r => r.Id == revisionId).Select(r => new { r.Id, r.DocumentId, r.RevisionNo, r.State }).SingleOrDefaultAsync(ct)
                  ?? throw new CodedException(422, PackRecordCodes.FieldsInvalid, "Choose a revision of a procedure.");
        if (pinned is null && rev.State != R5Values.RevisionApproved)
        {
            var identifier = (await R12Procedures.IdentifiersAsync(db, [rev.DocumentId], ct)).GetValueOrDefault(rev.DocumentId) ?? "this procedure";
            var inForce = R12Procedures.InForce(await R12Procedures.RevisionsAsync(db, [rev.DocumentId], ct));
            if (rev.State == R5Values.RevisionSuperseded && inForce is not null)
            {
                var n = inForce.RevisionNo.ToString(CultureInfo.InvariantCulture);
                throw new CodedException(422, Wrenchwell.Modules.Assets.Contracts.ProcedurePinRules.SupersededCode,
                    $"Revision {rev.RevisionNo.ToString(CultureInfo.InvariantCulture)} of {identifier} was superseded by revision {n}. Use revision {n}.");
            }

            throw new CodedException(422, LockoutCodes.RevisionNotApproved,
                $"Revision {rev.RevisionNo.ToString(CultureInfo.InvariantCulture)} of {identifier} is not approved. Use the approved revision in force.");
        }

        return new RevisionRef(rev.Id, rev.DocumentId, rev.RevisionNo);
    }

    private async Task LinkAsync(Guid recordId, string typeCode, Guid siteId, string kind, Guid target, int? revisionNo, string? role, CancellationToken ct)
    {
        var link = new PackRecordLink { Id = Ids.New(), PackRecordId = recordId, LinkKind = kind, TargetId = target, TargetRevisionNo = revisionNo, Role = role };
        db.Add(link);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.LinkAdded, PackRecordR12EntityTypes.Link, link.Id, null,
            new { pack_record_id = recordId, record_type = typeCode, link_kind = kind, target_id = target, target_revision_no = revisionNo, role }, null, SiteId: siteId), ct);
    }

    // ------------------------------------------------------------------------------------------------ devices (SAF-37, SAF-39, SAF-40)

    /// <summary>POST /lockout-records/{id}/devices: a device applied by the caller, with the warnings of the moment stored on the entry (never a block).</summary>
    public async Task<LockoutEntryView> ApplyDeviceAsync(Guid recordId, ApplyLockoutDevice req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var w = await WriteAsync(recordId, "lockout_device_apply", ct, lockParent: false);
        foreach (var named in new[] { req.AppliedBy, req.OnBehalfOf })
        {
            var d = LockoutEntryRules.ActorIsCaller(access.ActorId, named);
            if (!d.Allowed) throw new CodedException(d.Status, d.Code!, LockoutCodes.EntryActorIsCallerText);
        }

        var kind = w.Kind(LockoutValues.Device);
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [kind.CodeField] = Clean(req.DeviceId), ["device_kind"] = Clean(req.DeviceKind), ["point_label"] = Clean(req.PointLabel), ["energy_type"] = Clean(req.EnergyType),
        };
        Check(kind, fields);
        await LockAsync(w, ct);
        var entries = await EntriesAsync(w.Row.Id, ct);
        if (kind.UniqueField is { } uf && entries.Any(e => e.EntryKind == kind.Code && !Closing(kind, e.Status) && e.Value(uf) == fields[uf]))
            throw new CodedException(422, PackRecordR12Codes.EntryDuplicate, $"Device {fields[uf]} is already applied on this record.");

        var warnings = new List<string>();
        var shown = await AuthorizationWarningsAsync(w, access.ActorId, ct);
        if (shown.Count > 0) warnings.Add(LockoutCodes.NotAuthorizedForProcedure);
        if (!entries.Any(e => e.EntryKind == LockoutValues.Notification && e.Value("phase") == Before)) warnings.Add(LockoutCodes.AffectedNotNotifiedBefore);
        if (warnings.Count > 0) fields["warnings"] = string.Join(",", warnings);
        var entry = await InsertAsync(w, kind, kind.Statuses[0].Code, fields, null, clock.UtcNow, ct);
        await ShownAsync(w, access.ActorId, shown, "lockout_device", ct);
        return View(entry, warnings);
    }

    /// <summary>POST .../devices/{entryId}/remove (SAF-39-AC1, AC2, AC4, AC6): the applier's removal, a status move; release steps missing warn.</summary>
    public async Task<LockoutEntryView> RemoveDeviceAsync(Guid recordId, Guid entryId, RemoveLockoutDevice req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var w = await WriteAsync(recordId, "lockout_device_remove", ct);
        var kind = w.Kind(LockoutValues.Device);
        var entry = await TrackedEntryAsync(w.Row.Id, entryId, kind.Code, ct);
        var d = LockoutEntryRules.Remove(entry.Status, entry.ActorUserId, access.ActorId);
        if (!d.Allowed)
            throw new CodedException(d.Status, d.Code!, d.Code == LockoutCodes.RemovalByApplierOnly ? LockoutCodes.RemovalByApplierOnlyText : "This device was already removed.");
        var now = clock.UtcNow;
        var removedAt = req.RemovedAt ?? now;
        if (removedAt < entry.OccurredAt || removedAt > now)
            throw new CodedException(422, PackRecordCodes.FieldsInvalid, "removedAt needs a time between the application of the device and now.");
        EnsureTransition(kind, entry.Status, d.Outcome!);
        var warnings = new List<string>();
        var steps = await EntriesAsync(w.Row.Id, ct);
        if (LockoutValues.ReleaseSteps.Where(c => c != "affected_notified_after").Any(c => !StepRecorded(steps, c))) warnings.Add(LockoutCodes.ReleaseStepsIncomplete);
        await MoveAsync(w, entry, d.Outcome!, null, removedAt, ct);
        return View(entry, warnings);
    }

    /// <summary>
    /// POST .../devices/{entryId}/remove-by-other (SAF-40): pack_records.approve (403 forbidden), the pinned procedure's header defines the
    /// exception (409 removal_exception_not_defined), the device still applied (409 entry_already_removed), the three facts (422 fields_invalid);
    /// then in one unit: the removal_exception entry (ref the device), the device's move to removed_by_other, the notices and one review task.
    /// </summary>
    public async Task<LockoutEntryView> RemoveDeviceByOtherAsync(Guid recordId, Guid entryId, RemoveLockoutDeviceByOther req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var w = await WriteAsync(recordId, "lockout_device_remove_by_other", ct);
        var kind = w.Kind(LockoutValues.Device);
        var entry = await TrackedEntryAsync(w.Row.Id, entryId, kind.Code, ct);
        var d = LockoutEntryRules.RemoveByOther(entry.Status, await ExceptionDefinedAsync(w.Row.Id, ct), await access.HasAsync(Actions.Approve, w.Row.SiteId, ct));
        if (!d.Allowed)
        {
            throw new CodedException(d.Status, d.Code!, d.Code switch
            {
                LockoutCodes.Forbidden => "Removal by another person needs the approve permission for pack records at this site.",
                LockoutCodes.RemovalExceptionNotDefined => LockoutCodes.RemovalExceptionNotDefinedText,
                _ => "This device was already removed.",
            });
        }

        var now = clock.UtcNow;
        var facts = new RemovalFacts(req.ApplierNotAtFacility?.VerifiedBy, req.ApplierNotAtFacility?.VerifiedAt, req.ContactEfforts, req.ApplierInformed, req.InformedAt);
        var problems = LockoutEntryRules.FactsInvalid(facts, now);
        if (problems.Count > 0) throw new CodedException(422, PackRecordCodes.FieldsInvalid, string.Join("; ", problems) + ".", new Dictionary<string, object?> { ["problems"] = problems });
        EnsureTransition(kind, entry.Status, d.Outcome!);

        var exceptionKind = w.Kind(LockoutValues.RemovalException);
        var factFields = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [exceptionKind.CodeField] = entry.Id.ToString(), ["verified_by"] = facts.VerifiedBy!.Trim(), ["verified_at"] = Iso(facts.VerifiedAt!.Value),
            ["contact_efforts"] = facts.ContactEfforts!.Trim(), ["applier_informed"] = facts.ApplierInformed!.Trim(),
            ["informed_at"] = facts.InformedAt is { } informed ? Iso(informed) : null,
        };
        await InsertAsync(w, exceptionKind, exceptionKind.Statuses[0].Code, factFields, entry.Id, now, ct);
        await MoveAsync(w, entry, d.Outcome!, "Removed by another person under the procedure's documented exception", now, ct);

        var device = PackRecordFields.Read(entry.Fields).GetValueOrDefault(kind.CodeField) ?? "a device";
        await LockoutNotices.SendAsync(db, services, LockoutValues.RemovedByOtherType, await LockoutNotices.RecipientsAsync(db, services, w.Row.SiteId, clock.UtcNow, ct),
            new Dictionary<string, string>
            {
                ["subject"] = "A lockout device was removed by another person",
                ["body"] = $"Device {device} was removed by someone other than the person who applied it. Review the removal.",
                ["link"] = $"/safety/lockout/{w.Row.Id}",
            }, w.Row.Id, LockoutDedupeKeys.RemovedByOther(entry.Id), ct);
        // Run 12 R6 cluster G (fixitems_r5 3): the follow-up review is optional set-up like a notification type: a template that is missing,
        // retired or without the pack_record subject kind skips the task (one warning naming the template, no record content); the release
        // itself never depends on it. A failing write of a usable template's task still rolls the whole removal back.
        var engine = services.GetRequiredService<IReviewTaskEngine>();
        if (await engine.RoleTemplateUsableAsync(LockoutValues.RemovedByOtherReview, ReviewSubjectKinds.PackRecord, ct))
        {
            await engine.CreateRoleTaskAsync(LockoutValues.RemovedByOtherReview, ReviewSubjectKinds.PackRecord, w.Row.Id, w.Row.SiteId,
                LockoutValues.RemovedByOtherType, entry.Id, ct);
        }
        else
        {
            log.LogWarning("Lockout removal by another person on record {RecordId}: the review template {TemplateCode} is not set up for {SubjectKind} (missing, retired or without the subject kind); the follow-up review task was skipped",
                w.Row.Id, LockoutValues.RemovedByOtherReview, ReviewSubjectKinds.PackRecord);
        }

        return View(entry, []);
    }

    // ------------------------------------------------------------------------------------------------ steps and notices (SAF-38, SAF-39)

    /// <summary>
    /// POST .../steps (SAF-38): a step done, skipped with a reason (422 skip_reason_required) or verification_continues open; out of order is
    /// flagged against the kind's sequence (layout data, F838), never refused; {verification_continues, done, continuesReason} ends the open one.
    /// </summary>
    public async Task<(LockoutEntryView Entry, bool Created)> RecordStepAsync(Guid recordId, RecordLockoutStep req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var w = await WriteAsync(recordId, "lockout_step", ct, lockParent: false);
        var kind = w.Kind(LockoutValues.Step);
        var code = Clean(req.Code) ?? string.Empty;
        var status = Clean(req.Status) ?? LockoutValues.Done;
        var now = clock.UtcNow;
        if (code == LockoutValues.VerificationContinues && status == LockoutValues.Done)
        {
            if (LockoutStepRules.EndProblem(Clean(req.ContinuesReason)) is { } endProblem)
                throw new CodedException(422, endProblem, "End verification continues with continuesReason work_ended or hazard_ended.");
            await LockAsync(w, ct);
            var openId = (await EntriesAsync(w.Row.Id, ct)).Where(e => e.EntryKind == kind.Code && e.Value(kind.CodeField) == code && e.Status == LockoutValues.Open)
                .OrderByDescending(e => e.Seq).Select(e => (Guid?)e.Id).FirstOrDefault()
                ?? throw new CodedException(409, PackRecordCodes.StatusInvalid, "Verification continues is not open on this record.");
            var open = await TrackedEntryAsync(w.Row.Id, openId, kind.Code, ct);
            EnsureTransition(kind, open.Status, LockoutValues.Done);
            await MoveAsync(w, open, LockoutValues.Done, Clean(req.ContinuesReason), now, ct);
            return (View(open, []), false);
        }

        var problem = LockoutStepRules.Problem(code, status, req.Reason, Clean(req.Method), Clean(req.MethodNote), req.VerifiedAt, w.Row.CreatedAt, now);
        if (problem == LockoutCodes.SkipReasonRequired) throw new CodedException(422, problem, LockoutCodes.SkipReasonRequiredText);
        if (problem is not null) throw new CodedException(422, problem, StepProblemText(code, status));
        if (!kind.Statuses.Any(s => s.Code == status)) throw new CodedException(422, PackRecordCodes.FieldsInvalid, StepProblemText(code, status));
        await LockAsync(w, ct);
        var recorded = (await EntriesAsync(w.Row.Id, ct)).Where(e => e.EntryKind == kind.Code).Select(e => e.Value(kind.CodeField)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var outOfOrder = LockoutStepRules.IsOutOfOrder(code, kind.Sequence, recorded);
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [kind.CodeField] = code, ["method"] = Clean(req.Method), ["method_note"] = Clean(req.MethodNote), ["verified_at"] = req.VerifiedAt is { } v ? Iso(v) : null,
            ["out_of_order"] = outOfOrder ? "true" : "false", ["reason"] = status == LockoutValues.Skipped ? Clean(req.Reason) : null,
        };
        var entry = await InsertAsync(w, kind, status, fields, null, now, ct);
        return (View(entry, []), true);
    }

    private static string StepProblemText(string code, string status) =>
        status == LockoutValues.Open
            ? "Only verification_continues is recorded as open."
            : code == "verification_of_isolation"
                ? "Record how the isolation was verified (try_start, test_instrument, or other with a note) and when, between the opening and now."
                : "Choose a step of this record and a status of done, skipped or open, with any time between the opening and now.";

    /// <summary>POST .../notifications (SAF-37-AC4, SAF-39-AC1): the affected employees told before application or after release, and how.</summary>
    public async Task<LockoutEntryView> RecordNoticeAsync(Guid recordId, RecordLockoutNotice req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var w = await WriteAsync(recordId, "lockout_notice", ct, lockParent: false);
        var kind = w.Kind(LockoutValues.Notification);
        var phase = Clean(req.Phase);
        if (phase is not (Before or After)) throw new CodedException(422, PackRecordCodes.FieldsInvalid, "Choose the phase: before (application) or after (release).");
        var users = (req.NotifiedUserIds ?? []).Where(u => u != Guid.Empty).Distinct().ToList();
        var names = (req.NotifiedNames ?? []).Select(Clean).OfType<string>().ToList();
        if (users.Count == 0 && names.Count == 0) throw new CodedException(422, PackRecordCodes.FieldsInvalid, "Name the people who were told (notifiedUserIds or notifiedNames).");
        if (names.Any(n => n.Length > NameMax)) throw new CodedException(422, PackRecordCodes.FieldsInvalid, $"Keep each name to {NameMax} characters.");
        if (users.Count > 0 && await db.Set<AppUser>().AsNoTracking().CountAsync(u => users.Contains(u.Id), ct) != users.Count)
            throw new CodedException(422, PackRecordCodes.FieldsInvalid, "Choose people of this organization.");
        var how = Clean(req.How);
        if (how is null || how.Length > HowMax) throw new CodedException(422, PackRecordCodes.FieldsInvalid, $"Say how they were told (up to {HowMax} characters).");
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [kind.CodeField] = phase, ["notified_user_ids"] = users.Count == 0 ? null : string.Join(",", users), ["notified_names"] = names.Count == 0 ? null : string.Join("; ", names),
            ["how"] = how,
        };
        await LockAsync(w, ct);
        var entry = await InsertAsync(w, kind, kind.Statuses[0].Code, fields, null, clock.UtcNow, ct);
        return View(entry, []);
    }

    // ------------------------------------------------------------------------------------------------ group (SAF-41)

    /// <summary>POST .../participants: the caller joins (slots 2 and 3 of the roster in the same unit, records.slotassignment.assigned).</summary>
    public async Task<LockoutEntryView> JoinAsync(Guid recordId, JoinLockoutGroup req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var w = await WriteAsync(recordId, "lockout_participant", ct, lockParent: false);
        var d = LockoutEntryRules.ActorIsCaller(access.ActorId, req.UserId);
        if (!d.Allowed) throw new CodedException(d.Status, d.Code!, "A person joins the group as themself. Ask that person to join.");
        var crew = Clean(req.Crew);
        if (crew is { Length: > CrewMax }) throw new CodedException(422, PackRecordCodes.FieldsInvalid, $"Keep the crew to {CrewMax} characters.");
        var kind = w.Kind(LockoutValues.Participant);
        await LockAsync(w, ct);
        var me = access.ActorId.ToString();
        if ((await EntriesAsync(w.Row.Id, ct)).Any(e => e.EntryKind == kind.Code && e.Value(kind.CodeField) == me && !Closing(kind, e.Status)))
            throw new ConflictException("You are already in this group.");
        var entry = await InsertAsync(w, kind, kind.Statuses[0].Code, new Dictionary<string, string?>(StringComparer.Ordinal) { [kind.CodeField] = me, ["crew"] = crew },
            null, clock.UtcNow, ct);
        foreach (var slot in await GroupSlotsAsync(w.Type.Id, ct))
        {
            if (await db.Set<RecordSlotAssignment>().AnyAsync(a => a.PackRecordId == w.Row.Id && a.SlotNo == slot && a.AssignedUserId == access.ActorId && a.WithdrawnAt == null, ct))
                continue;
            var a = new RecordSlotAssignment { Id = Ids.New(), PackRecordId = w.Row.Id, SlotNo = slot, AssignedUserId = access.ActorId, AssignedBy = access.ActorId };
            db.Add(a);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(RecordSigningEvents.SlotAssigned, RecordSigningEntityTypes.SlotAssignment, a.Id, null,
                new { pack_record_id = w.Row.Id, slot_no = slot, assigned_user_id = access.ActorId, participant_entry_id = entry.Id }, null, SiteId: w.Row.SiteId), ct);
        }

        return View(entry, []);
    }

    /// <summary>POST .../participants/{entryId}/leave: the participant only, with no device applied (409 participant_has_applied_device); the slots withdrawn.</summary>
    public async Task<LockoutEntryView> LeaveAsync(Guid recordId, Guid entryId, LeaveLockoutGroup req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var w = await WriteAsync(recordId, "lockout_participant_leave", ct);
        var kind = w.Kind(LockoutValues.Participant);
        var entry = await TrackedEntryAsync(w.Row.Id, entryId, kind.Code, ct);
        if (entry.ActorUserId != access.ActorId) throw new CodedException(403, LockoutCodes.Forbidden, "Only the participant leaves the group.");
        if (Closing(kind, entry.Status)) throw new ConflictException("You already left this group.");
        var devices = w.Kind(LockoutValues.Device);
        var applied = (await EntriesAsync(w.Row.Id, ct)).Count(e => e.EntryKind == devices.Code && e.ActorUserId == access.ActorId && !Closing(devices, e.Status));
        var d = LockoutEntryRules.Leave(applied);
        if (!d.Allowed) throw new CodedException(d.Status, d.Code!, LockoutCodes.ParticipantHasAppliedDeviceText);
        var reason = Clean(req.Reason);
        if (reason is null || reason.Length is < ReasonMin or > ReasonMax) throw new ValidationException("reason", $"Say why you leave, in {ReasonMin} to {ReasonMax} characters.");
        EnsureTransition(kind, entry.Status, d.Outcome!);
        var now = clock.UtcNow;
        await MoveAsync(w, entry, d.Outcome!, reason, now, ct);
        var slots = await GroupSlotsAsync(w.Type.Id, ct);
        var rows = await db.Set<RecordSlotAssignment>()
            .Where(a => a.PackRecordId == w.Row.Id && a.AssignedUserId == access.ActorId && a.WithdrawnAt == null && slots.Contains(a.SlotNo)).ToListAsync(ct);
        foreach (var a in rows)
        {
            if (await db.Set<RecordSignature>().AsNoTracking().AnyAsync(s => s.PackRecordId == w.Row.Id && s.SlotNo == a.SlotNo && s.SignerUserId == a.AssignedUserId, ct)) continue;
            a.WithdrawnAt = now;
            a.WithdrawnBy = access.ActorId;
            a.WithdrawReason = reason;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(RecordSigningEvents.SlotWithdrawn, RecordSigningEntityTypes.SlotAssignment, a.Id, new { withdrawn = false },
                new { pack_record_id = w.Row.Id, slot_no = a.SlotNo, assigned_user_id = a.AssignedUserId, withdrawn = true }, reason, SiteId: w.Row.SiteId), ct);
        }

        return View(entry, []);
    }

    /// <summary>The group slots of the type's rules in force (signer_mode group: applied and removed), from data.</summary>
    private async Task<List<int>> GroupSlotsAsync(Guid typeId, CancellationToken ct) =>
        await db.Set<SignatureSlotRule>().AsNoTracking().Where(r => r.RecordTypeId == typeId && r.EffectiveTo == null && r.SignerMode == R3Values.GroupMode)
            .Select(r => r.SlotNo).Distinct().OrderBy(n => n).ToListAsync(ct);

    // ------------------------------------------------------------------------------------------------ responsible and handover (SAF-41, SAF-42)

    /// <summary>
    /// POST .../responsible: role responsible or coordinator, one current per role. With none current any editor names one (basis named); a
    /// current one is replaced only by a holder of pack_records.approve with a reason (basis named_by_supervisor; the old one transferred).
    /// The named person's authorization is checked (warning only).
    /// </summary>
    public async Task<LockoutEntryView> NameResponsibleAsync(Guid recordId, NameLockoutResponsible req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var w = await WriteAsync(recordId, "lockout_responsible", ct, lockParent: false);
        var role = Clean(req.Role);
        if (role is not (LockoutRoles.Responsible or LockoutRoles.Coordinator)) throw new CodedException(422, PackRecordCodes.FieldsInvalid, "Choose the role: responsible or coordinator.");
        if (req.UserId is not { } userId || userId == Guid.Empty || !await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == userId && u.Status == "active", ct))
            throw new CodedException(422, PackRecordCodes.FieldsInvalid, "Choose an active person of this organization.");
        var kind = w.Kind(LockoutValues.Responsible);
        await LockAsync(w, ct);
        var current = (await EntriesAsync(w.Row.Id, ct)).Where(e => e.EntryKind == kind.Code && e.Value(kind.CodeField) == role && e.Status == LockoutValues.Current)
            .OrderByDescending(e => e.Seq).FirstOrDefault();
        var reason = Clean(req.Reason);
        var basis = "named";
        if (current is not null)
        {
            if (!await access.HasAsync(Actions.Approve, w.Row.SiteId, ct))
                throw new CodedException(403, LockoutCodes.Forbidden, "Replacing the current person needs the approve permission for pack records at this site.");
            if (reason is null || reason.Length is < ReasonMin or > ReasonMax)
                throw new CodedException(422, PackRecordCodes.FieldsInvalid, $"Say why the current person is replaced, in {ReasonMin} to {ReasonMax} characters.");
            basis = "named_by_supervisor";
        }
        else if (reason is { Length: > ReasonMax })
        {
            throw new CodedException(422, PackRecordCodes.FieldsInvalid, $"Keep the reason to {ReasonMax} characters.");
        }

        var warnings = new List<string>();
        var shown = role == LockoutRoles.Responsible ? await AuthorizationWarningsAsync(w, userId, ct) : [];
        if (shown.Count > 0) warnings.Add(LockoutCodes.NotAuthorizedForProcedure);
        var now = clock.UtcNow;
        if (current is not null)
        {
            var old = await TrackedEntryAsync(w.Row.Id, current.Id, kind.Code, ct);
            EnsureTransition(kind, old.Status, LockoutValues.Transferred);
            await MoveAsync(w, old, LockoutValues.Transferred, reason, now, ct);
        }

        var fields = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [kind.CodeField] = role, ["user_id"] = userId.ToString(), ["basis"] = basis, ["reason"] = reason, ["warnings"] = warnings.Count == 0 ? null : string.Join(",", warnings),
        };
        var entry = await InsertAsync(w, kind, LockoutValues.Current, fields, current?.Id, now, ct);
        await ShownAsync(w, userId, shown, "lockout_responsible", ct);
        return View(entry, warnings);
    }

    /// <summary>
    /// POST .../handover (spec 3.4): offgoing by the current responsible naming another person (pending); oncoming by exactly that person, who
    /// becomes current in the same unit (the old entry transferred). Each acknowledgment is its own entry under its own user and time.
    /// </summary>
    public async Task<LockoutEntryView> HandoverAsync(Guid recordId, LockoutHandover req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var w = await WriteAsync(recordId, "lockout_handover", ct);
        var responsible = w.Kind(LockoutValues.Responsible);
        var acks = w.Kind(LockoutValues.HandoverAck);
        var entries = await EntriesAsync(w.Row.Id, ct);
        var current = entries.Where(e => e.EntryKind == responsible.Code && e.Value(responsible.CodeField) == LockoutRoles.Responsible && e.Status == LockoutValues.Current)
            .OrderByDescending(e => e.Seq).FirstOrDefault();
        var pending = PendingHandover(entries, acks, current);
        var side = Clean(req.Side) ?? string.Empty;
        var d = LockoutHandoverRules.Decide(current?.UserId, pending?.To, side, access.ActorId, req.ToUserId);
        if (!d.Allowed)
        {
            var name = pending is { } p ? await NameAsync(p.To, ct) : null;
            throw new CodedException(d.Status, d.Code!, d.Code switch
            {
                LockoutCodes.NotTheCurrentResponsible => "Only the current responsible person hands over.",
                LockoutCodes.HandoverSamePerson => "Hand over to another person.",
                LockoutCodes.NoHandoverPending => "No handover is waiting to be accepted.",
                LockoutCodes.NotTheIncomingEmployee => $"Only {name} can accept this handover.",
                _ => "Choose the side (offgoing or oncoming) and, off-going, the person taking over.",
            });
        }

        var now = clock.UtcNow;
        if (side == "offgoing")
        {
            var to = req.ToUserId!.Value;
            if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == to && u.Status == "active", ct))
                throw new CodedException(422, PackRecordCodes.FieldsInvalid, "Choose an active person of this organization.");
            var off = await InsertAsync(w, acks, acks.Statuses[0].Code,
                new Dictionary<string, string?>(StringComparer.Ordinal) { [acks.CodeField] = current!.Id.ToString(), ["side"] = side, ["to_user_id"] = to.ToString() }, current.Id, now, ct);
            return View(off, []);
        }

        var warnings = new List<string>();
        var shown = await AuthorizationWarningsAsync(w, access.ActorId, ct);
        if (shown.Count > 0) warnings.Add(LockoutCodes.NotAuthorizedForProcedure);
        var warningText = warnings.Count == 0 ? null : string.Join(",", warnings);
        var on = await InsertAsync(w, acks, acks.Statuses[0].Code,
            new Dictionary<string, string?>(StringComparer.Ordinal) { [acks.CodeField] = current!.Id.ToString(), ["side"] = side, ["to_user_id"] = access.ActorId.ToString(), ["warnings"] = warningText },
            pending!.AckId, now, ct);
        var old = await TrackedEntryAsync(w.Row.Id, current.Id, responsible.Code, ct);
        EnsureTransition(responsible, old.Status, LockoutValues.Transferred);
        await MoveAsync(w, old, LockoutValues.Transferred, "Handed over at a shift or personnel change", now, ct);
        await InsertAsync(w, responsible, LockoutValues.Current, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [responsible.CodeField] = LockoutRoles.Responsible, ["user_id"] = access.ActorId.ToString(), ["basis"] = "handover", ["warnings"] = warningText,
        }, current.Id, now, ct);
        await ShownAsync(w, access.ActorId, shown, "lockout_handover", ct);
        return View(on, warnings);
    }

    private sealed record Pending(Guid AckId, Guid From, Guid To, DateTimeOffset At);

    /// <summary>The off-going acknowledgment after the current responsible's entry with no on-coming acknowledgment after it.</summary>
    private static Pending? PendingHandover(IReadOnlyList<EntryRow> entries, PackEntryKind acks, EntryRow? current)
    {
        if (current is null) return null;
        var after = entries.Where(e => e.EntryKind == acks.Code && e.Seq > current.Seq && e.Value(acks.CodeField) == current.Id.ToString()).OrderBy(e => e.Seq).ToList();
        var off = after.LastOrDefault(e => e.Value("side") == "offgoing");
        if (off is null || after.Any(e => e.Seq > off.Seq && e.Value("side") == "oncoming")) return null;
        return Guid.TryParse(off.Value("to_user_id"), out var to) ? new Pending(off.Id, off.ActorUserId, to, off.OccurredAt) : null;
    }

    // ------------------------------------------------------------------------------------------------ reads

    /// <summary>GET /lockout-records/{id}: the record by the detail rule (readable while the family is off), its entries, exposure and warnings.</summary>
    public async Task<LockoutRecordView> GetAsync(Guid recordId, CancellationToken ct = default)
    {
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct, requirePackOn: false);
        if (type.Code != LockoutValues.RecordType) throw new NotFoundException(PackRecordService.Entity);
        var layout = PackLayout.Of(type, row.LayoutVersion) ?? throw new NotFoundException(PackRecordService.Entity);
        var entries = await EntriesAsync(row.Id, ct);
        var people = entries.Select(e => e.ActorUserId).Concat(entries.Select(e => e.StatusChangedBy ?? Guid.Empty))
            .Concat(entries.Select(e => Guid.TryParse(e.Value("user_id"), out var u) ? u : Guid.Empty))
            .Concat(entries.Where(e => e.EntryKind == LockoutValues.Participant).Select(e => Guid.TryParse(e.Value(layout.Entry(LockoutValues.Participant)?.CodeField ?? "code"), out var p) ? p : Guid.Empty))
            .Where(g => g != Guid.Empty).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var links = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == row.Id && l.EndedAt == null).ToListAsync(ct);
        var woId = links.FirstOrDefault(l => l.LinkKind == Run12SafetyValues.LinkWorkOrder)?.TargetId;
        var wo = woId is { } id ? await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == id).Select(w => new { w.Number, w.Status }).SingleOrDefaultAsync(ct) : null;
        var revisionLink = links.FirstOrDefault(l => l.LinkKind == Run12SafetyValues.LinkDocumentRevision);
        var revision = revisionLink is null ? null
            : await db.Set<DocumentRevision>().AsNoTracking().Where(r => r.Id == revisionLink.TargetId).Select(r => new { r.DocumentId, r.RevisionNo }).SingleOrDefaultAsync(ct);
        var identifier = revision is null ? null : (await R12Procedures.IdentifiersAsync(db, [revision.DocumentId], ct)).GetValueOrDefault(revision.DocumentId);
        var exceptionDefined = await ExceptionDefinedAsync(row.Id, ct);
        var fields = PackRecordFields.Read(row.Fields);
        var closingStatus = PackRecordFields.Shape(type).Status(row.Status)?.Closing ?? false;

        var deviceKind = layout.Entry(LockoutValues.Device);
        var devices = deviceKind is null ? [] : entries.Where(e => e.EntryKind == deviceKind.Code).Select(e => new LockoutDeviceView(e.Id, e.Value(deviceKind.CodeField) ?? string.Empty,
            e.Value("device_kind"), e.Value("point_label"), e.Value("energy_type"), e.Status, e.ActorUserId, names.GetValueOrDefault(e.ActorUserId), e.OccurredAt, e.StatusChangedBy,
            e.StatusChangedBy is { } by ? names.GetValueOrDefault(by) : null, e.StatusOccurredAt,
            exceptionDefined && !closingStatus && row.ClosedAt is null && !Closing(deviceKind, e.Status), Codes(e.Value("warnings")))).ToList();
        var stepKind = layout.Entry(LockoutValues.Step);
        var steps = stepKind is null ? [] : entries.Where(e => e.EntryKind == stepKind.Code).Select(e => new LockoutStepView(e.Id, e.Seq, e.Value(stepKind.CodeField) ?? string.Empty,
            e.Status, e.ActorUserId, names.GetValueOrDefault(e.ActorUserId), e.OccurredAt, e.Value("method"), e.Value("method_note"), e.Value("verified_at"),
            e.Value("out_of_order") == "true", e.Value("reason"), e.StatusReason)).ToList();
        var noticeKind = layout.Entry(LockoutValues.Notification);
        var notices = noticeKind is null ? [] : entries.Where(e => e.EntryKind == noticeKind.Code).Select(e => new LockoutNoticeView(e.Id, e.Value(noticeKind.CodeField) ?? string.Empty,
            [.. (e.Value("notified_user_ids") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty)],
            [.. (e.Value("notified_names") ?? string.Empty).Split("; ", StringSplitOptions.RemoveEmptyEntries)], e.Value("how"), e.ActorUserId, e.OccurredAt)).ToList();
        var participantKind = layout.Entry(LockoutValues.Participant);
        var appliedBy = deviceKind is null ? [] : entries.Where(e => e.EntryKind == deviceKind.Code && !Closing(deviceKind, e.Status)).Select(e => e.ActorUserId).ToHashSet();
        var participants = participantKind is null ? [] : entries.Where(e => e.EntryKind == participantKind.Code).Select(e =>
        {
            var user = Guid.TryParse(e.Value(participantKind.CodeField), out var u) ? u : e.ActorUserId;
            return new LockoutParticipantView(e.Id, user, names.GetValueOrDefault(user), e.Value("crew"), e.Status, appliedBy.Contains(user));
        }).ToList();
        var responsibleKind = layout.Entry(LockoutValues.Responsible);
        var responsible = responsibleKind is null ? [] : entries.Where(e => e.EntryKind == responsibleKind.Code).Select(e =>
        {
            var user = Guid.TryParse(e.Value("user_id"), out var u) ? u : Guid.Empty;
            return new LockoutResponsibleView(e.Id, e.Value(responsibleKind.CodeField) ?? string.Empty, user, names.GetValueOrDefault(user), e.Status, e.Value("basis"), e.ActorUserId);
        }).ToList();
        LockoutPendingHandoverView? pendingView = null;
        if (responsibleKind is not null && layout.Entry(LockoutValues.HandoverAck) is { } ackKind)
        {
            var current = entries.Where(e => e.EntryKind == responsibleKind.Code && e.Value(responsibleKind.CodeField) == LockoutRoles.Responsible && e.Status == LockoutValues.Current)
                .OrderByDescending(e => e.Seq).FirstOrDefault();
            if (PendingHandover(entries, ackKind, current) is { } p)
            {
                var toName = names.GetValueOrDefault(p.To) ?? await NameAsync(p.To, ct);
                pendingView = new LockoutPendingHandoverView(p.From, names.GetValueOrDefault(p.From), p.To, toName, p.At);
            }
        }

        var warnings = new List<string>();
        var crews = participants.Where(p => p.Status == LockoutValues.Active).Select(p => p.Crew ?? string.Empty).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (crews >= 2 && !responsible.Any(r => r.Role == LockoutRoles.Coordinator && r.Status == LockoutValues.Current)) warnings.Add(LockoutCodes.NoCoordinatorText);
        var shiftEnd = await ShiftEndAsync(row.SiteId, clock.UtcNow, ct);
        if (shiftEnd is null && row.ClosedAt is null) warnings.Add(LockoutCodes.ShiftEndNotSetText);

        return new LockoutRecordView(row.Id, row.Status, row.SiteId, woId, wo?.Number, wo?.Status, row.AssetId, revisionLink?.TargetId, revision?.DocumentId, revision?.RevisionNo,
            identifier, fields.GetValueOrDefault("group_mode") == "true", fields.GetValueOrDefault("work_description"), fields.GetValueOrDefault("no_procedure_reason"), row.CreatedAt,
            row.ClosedAt, row.SealedRegulated, row.RowVersion, exceptionDefined, shiftEnd, devices, steps, notices, participants, responsible, pendingView, warnings);
    }

    /// <summary>
    /// Run 12 R5b (R5-D1, F868, RS identity, conservative): GET /lockout-records/{id}/people - the people the record's person lists offer
    /// (responsible, handover, notices): the ACTIVE people holding a live role assignment whose site scope covers the record's site, each as id
    /// and display name only. The record is found by the same detail rule as <see cref="GetAsync"/> (another organization, another site, a
    /// record of another type or an unknown id: the unknown-id 404); pack_records.view is the route's permission. A read: no audit row, no
    /// users.view grant to any template, nothing else about a user. Run 12 review fix L1 (ruling DR-11, RS identity, conservative): the caller
    /// also needs a write right on the record type at the record's site (pack_records.edit, create or sign); a view-only reader gets the
    /// unknown-id 404. L2/L3 (F1036): the shared people query (<see cref="PackRecordPeople"/>: team-held roles count, a truncated flag at the
    /// cap, the people already named on the record always listed).
    /// </summary>
    public async Task<LockoutPeoplePage> PeopleAsync(Guid recordId, CancellationToken ct = default)
    {
        var (row, type) = await records.PeopleRecordWithTypeAsync(recordId, ct);
        if (type.Code != LockoutValues.RecordType) throw new NotFoundException(PackRecordService.Entity);
        var page = await PackRecordPeople.AtSiteAsync(db, row.SiteId, clock.UtcNow, await PackRecordPeople.NamedOnAsync(db, row, await visibility.HiddenFieldsAsync(type.Code, ct), ct), ct); // Gate 4 (CSE-33)
        return new LockoutPeoplePage([.. page.Items.Select(p => new LockoutPersonView(p.Id, p.Name))], page.Truncated);
    }

    /// <summary>The shift end of the site's local today from its calendar (S16), or null (no calendar or no period that day: no shift end).</summary>
    internal async Task<DateTimeOffset?> ShiftEndAsync(Guid siteId, DateTimeOffset now, CancellationToken ct)
    {
        var calendar = await calendars.ForSiteAsync(siteId, ct);
        if (calendar is null) return null;
        var today = Wrenchwell.Packs.Contracts.LayoutVersionResolver.LocalDate(now, calendar.TimeZone);
        return LockoutShiftRules.ShiftEndUtc(today, LockoutCalendar.PeriodsOf(calendar, today), calendar.TimeZone);
    }

    /// <summary>GET /lockout-records/open: the lockout records not closed at the caller's view sites (a siteId outside them: 404).</summary>
    public async Task<IReadOnlyList<LockoutOpenItem>> OpenAsync(Guid? siteId, CancellationToken ct = default)
    {
        var sites = await ListSitesAsync(siteId, ct);
        var rows = await RecordsAsync(sites, open: true, ct);
        if (rows.Count == 0) return [];
        var ids = rows.Select(r => r.Id).ToList();
        var entries = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => ids.Contains(e.PackRecordId)).OrderBy(e => e.Seq)
            .Select(e => new { e.PackRecordId, e.EntryKind, e.Status, e.Fields, e.Seq }).ToListAsync(ct);
        var orders = await OrdersOfAsync(ids, ct);
        var responsible = entries.Where(e => e.EntryKind == LockoutValues.Responsible && e.Status == LockoutValues.Current)
            .Select(e => new { e.PackRecordId, e.Seq, F = PackRecordFields.Read(e.Fields) }).Where(e => e.F.GetValueOrDefault("code") == LockoutRoles.Responsible)
            .GroupBy(e => e.PackRecordId).ToDictionary(g => g.Key, g => Guid.TryParse(g.OrderByDescending(x => x.Seq).First().F.GetValueOrDefault("user_id"), out var u) ? u : (Guid?)null);
        var people = responsible.Values.OfType<Guid>().Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return [.. rows.Select(r =>
        {
            var o = orders.GetValueOrDefault(r.Id);
            var who = responsible.GetValueOrDefault(r.Id);
            return new LockoutOpenItem(r.Id, r.SiteId, o?.Id, o?.Number, o?.Status, entries.Count(e => e.PackRecordId == r.Id && e.EntryKind == LockoutValues.Device && e.Status == LockoutValues.Applied),
                who, who is { } u ? names.GetValueOrDefault(u) : null, r.CreatedAt);
        })];
    }

    /// <summary>
    /// GET /lockout-records/skipped-steps: skipped and out-of-order steps at the caller's view sites in the site-local date range. Run 12 R6
    /// cluster G (fixitems_r5 2): the step entries are selected directly in SQL (lockout records of the sites, skipped or out of order, inside the
    /// range widened by a day on each side for the site zones) and capped newest first; the exact site-local range is then applied per site.
    /// The list reads oldest first as before. Run 12 review fix K4 (fixitems_r5c 4): the exact site-local range is applied IN SQL, per site (the
    /// UTC bounds of the first and the day after the last local day in the site's zone), and each site is capped on its own rows, so steps just
    /// outside the range can never push an in-range step out of the cap.
    /// </summary>
    public async Task<IReadOnlyList<LockoutSkippedItem>> SkippedAsync(Guid? siteId, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var sites = await ListSitesAsync(siteId, ct);
        if ((await visibility.HiddenTypesAsync(ct)).Contains(LockoutValues.RecordType)) return [];
        var zones = await db.Set<Site>().AsNoTracking().Where(s => sites.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.TimeZone, ct);
        var picked = new List<(PackRecordEntry Entry, Guid SiteId)>();
        foreach (var site in sites)
        {
            var zone = zones.GetValueOrDefault(site) ?? "UTC";
            var q = from e in db.Set<PackRecordEntry>().AsNoTracking()
                    join p in db.Set<PackRecord>().AsNoTracking() on e.PackRecordId equals p.Id
                    join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                    where t.Code == LockoutValues.RecordType && p.SiteId == site && e.EntryKind == LockoutValues.Step
                          && (e.Status == LockoutValues.Skipped || EF.Functions.JsonContains(e.Fields, OutOfOrderJson))
                    select e;
            if (from is { } lo)
            {
                var bound = SiteDateMath.StartOfLocalDay(lo, zone);
                q = q.Where(e => e.OccurredAt >= bound);
            }

            if (to is { } hi)
            {
                var bound = SiteDateMath.StartOfLocalDay(hi.AddDays(1), zone);
                q = q.Where(e => e.OccurredAt < bound);
            }

            picked.AddRange((await q.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Seq).ThenByDescending(e => e.Id).Take(ListCap).ToListAsync(ct))
                .Select(e => (e, site)));
        }

        var steps = picked.OrderByDescending(x => x.Entry.OccurredAt).ThenByDescending(x => x.Entry.Seq).ThenByDescending(x => x.Entry.Id).Take(ListCap)
            .OrderBy(x => x.Entry.OccurredAt).ThenBy(x => x.Entry.Seq).ToList();
        if (steps.Count == 0) return [];
        var orders = await OrdersOfAsync(steps.Select(x => x.Entry.PackRecordId).Distinct().ToList(), ct);
        var actors = steps.Select(x => x.Entry.ActorUserId).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => actors.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var result = new List<LockoutSkippedItem>();
        foreach (var (s, site) in steps.Select(x => (x.Entry, x.SiteId)))
        {
            var f = PackRecordFields.Read(s.Fields);
            var outOfOrder = f.GetValueOrDefault("out_of_order") == "true";
            if (s.Status != LockoutValues.Skipped && !outOfOrder) continue;
            var o = orders.GetValueOrDefault(s.PackRecordId);
            result.Add(new LockoutSkippedItem(s.Id, s.PackRecordId, site, o?.Id, o?.Number, f.GetValueOrDefault("code") ?? string.Empty, s.Status, f.GetValueOrDefault("reason"), outOfOrder,
                s.ActorUserId, names.GetValueOrDefault(s.ActorUserId), s.OccurredAt));
        }

        return result;
    }

    private const int ListCap = 1000;
    private const string OutOfOrderJson = "{\"out_of_order\":\"true\"}";

    private sealed record RecordRow(Guid Id, Guid SiteId, DateTimeOffset CreatedAt);

    /// <summary>The sites a list covers: the given site when the caller views pack records there (else the site's unknown-id 404), else the caller's view sites.</summary>
    private async Task<List<Guid>> ListSitesAsync(Guid? siteId, CancellationToken ct)
    {
        var view = await access.SitesAsync(Actions.View, ct);
        if (siteId is { } s)
        {
            if (!await db.Set<Site>().AsNoTracking().AnyAsync(x => x.Id == s, ct) || (view is not null && !view.Contains(s))) throw new NotFoundException("Site");
            return [s];
        }

        return view is null ? await db.Set<Site>().AsNoTracking().Select(x => x.Id).ToListAsync(ct) : [.. view];
    }

    /// <summary>
    /// The lockout records of the sites (open ones only when asked), filtered in SQL before the cap. Run 12 R6 cluster G (fixitems_r5 2): the cap
    /// keeps the NEWEST records (created_at descending); the list reads oldest first as before.
    /// </summary>
    private async Task<List<RecordRow>> RecordsAsync(IReadOnlyCollection<Guid> sites, bool open, CancellationToken ct)
    {
        if ((await visibility.HiddenTypesAsync(ct)).Contains(LockoutValues.RecordType)) return [];
        var q = from p in db.Set<PackRecord>().AsNoTracking()
                join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                where t.Code == LockoutValues.RecordType && sites.Contains(p.SiteId)
                select p;
        if (open) q = q.Where(p => p.ClosedAt == null);
        var newest = await q.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).Take(ListCap).Select(p => new RecordRow(p.Id, p.SiteId, p.CreatedAt)).ToListAsync(ct);
        return [.. newest.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)];
    }

    private sealed record OrderRef(Guid Id, string Number, string Status);

    private async Task<Dictionary<Guid, OrderRef>> OrdersOfAsync(IReadOnlyCollection<Guid> recordIds, CancellationToken ct)
    {
        var rows = await (from l in db.Set<PackRecordLink>().AsNoTracking()
                          join w in db.Set<WorkOrder>().AsNoTracking() on l.TargetId equals w.Id
                          where recordIds.Contains(l.PackRecordId) && l.LinkKind == Run12SafetyValues.LinkWorkOrder && l.EndedAt == null
                          select new { l.PackRecordId, w.Id, w.Number, w.Status }).ToListAsync(ct);
        return rows.GroupBy(r => r.PackRecordId).ToDictionary(g => g.Key, g => new OrderRef(g.First().Id, g.First().Number, g.First().Status));
    }

    // ------------------------------------------------------------------------------------------------ support

    internal sealed record Write(PackRecord Row, RecordType Type, PackLayout Layout)
    {
        public PackEntryKind Kind(string code) =>
            Layout.Entry(code) ?? throw new CodedException(422, PackRecordCodes.StatusInvalid, $"The record's layout has no entry kind {code}.");
    }

    /// <summary>The write path's checks in order: the person-only guard, the detail rule (404), lockout_record only (404), a person, edit at the site.</summary>
    private async Task<Write> WriteAsync(Guid recordId, string action, CancellationToken ct, bool lockParent = true)
    {
        await records.RegulatedActorRecordAsync(recordId, action, ct); // S27 / F502: a person only, before anything else
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct);
        if (type.Code != LockoutValues.RecordType) throw new NotFoundException(PackRecordService.Entity);
        access.EnsurePerson();
        await records.EnsureAsync(Actions.Edit, row.SiteId, ct);
        var layout = PackLayout.Of(type, row.LayoutVersion) ?? throw new NotFoundException(PackRecordService.Entity);
        await records.EnsureTemplateAsync(layout, row.SiteId, ct);
        var w = new Write(row, type, layout);
        if (lockParent) w = await LockAsync(w, ct);
        else EnsureOpen(row, type);
        return w;
    }

    /// <summary>The parent row FOR UPDATE, re-read: an entry or a status move is decided on committed rows; a closed record is sealed (F590).</summary>
    private async Task<Write> LockAsync(Write w, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {w.Row.Id} FOR UPDATE", ct);
        var parent = await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == w.Row.Id, ct);
        EnsureOpen(parent, w.Type);
        return w with { Row = parent };
    }

    private static void EnsureOpen(PackRecord parent, RecordType type)
    {
        if (parent.LockedAt is not null) throw PackRecordService.Locked();
        if (parent.ClosedAt is not null || (PackRecordFields.Shape(type).Status(parent.Status)?.Closing ?? false))
            throw new CodedException(409, PackRecordCodes.RecordSealed, "This lockout record is closed. Corrections are dated addenda.");
    }

    internal sealed record EntryRow(Guid Id, string EntryKind, int Seq, string Status, Guid ActorUserId, DateTimeOffset OccurredAt, Guid? StatusChangedBy,
        DateTimeOffset? StatusOccurredAt, string? StatusReason, IReadOnlyDictionary<string, string?> Fields)
    {
        public string? Value(string key) => Fields.GetValueOrDefault(key);

        public Guid? UserId => Guid.TryParse(Value("user_id"), out var u) ? u : null;
    }

    private async Task<List<EntryRow>> EntriesAsync(Guid recordId, CancellationToken ct) =>
        [.. (await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == recordId).OrderBy(e => e.Seq).ToListAsync(ct))
            .Select(e => new EntryRow(e.Id, e.EntryKind, e.Seq, e.Status, e.ActorUserId, e.OccurredAt, e.StatusChangedBy, e.StatusOccurredAt, e.StatusReason,
                PackRecordFields.Read(e.Fields)))];

    private async Task<PackRecordEntry> TrackedEntryAsync(Guid recordId, Guid entryId, string kind, CancellationToken ct)
    {
        var entry = await db.Set<PackRecordEntry>().SingleOrDefaultAsync(e => e.Id == entryId && e.PackRecordId == recordId && e.EntryKind == kind, ct)
                    ?? throw new NotFoundException(EntryEntity);
        await db.Entry(entry).ReloadAsync(ct); // the committed status after the parent lock
        return entry;
    }

    private static bool Closing(PackEntryKind kind, string status) => kind.Statuses.FirstOrDefault(s => s.Code == status).Closing;

    private static void EnsureTransition(PackEntryKind kind, string from, string to)
    {
        if (!kind.TransitionsOf(from).Contains(to, StringComparer.Ordinal))
            throw new CodedException(409, PackRecordCodes.StatusInvalid, $"An entry in {from} does not move to {to}.");
    }

    private static bool StepRecorded(IReadOnlyList<EntryRow> entries, string code)
    {
        var latest = entries.Where(e => e.EntryKind == LockoutValues.Step && e.Value("code") == code).MaxBy(e => e.Seq);
        return latest is not null && latest.Status is LockoutValues.Done or LockoutValues.Skipped;
    }

    /// <summary>The values of the kind's own fields (layout data): kind, choices and lengths (422 fields_invalid).</summary>
    private static void Check(PackEntryKind kind, IReadOnlyDictionary<string, string?> values)
    {
        foreach (var f in kind.Fields) PackRecordFields.Check(f, values.GetValueOrDefault(f.Code));
    }

    private async Task<PackRecordEntry> InsertAsync(Write w, PackEntryKind kind, string status, Dictionary<string, string?> fields, Guid? refEntry, DateTimeOffset occurredAt,
        CancellationToken ct)
    {
        var clean = fields.Where(f => f.Value is not null).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        var seq = (await db.Set<PackRecordEntry>().Where(e => e.PackRecordId == w.Row.Id).MaxAsync(e => (int?)e.Seq, ct) ?? 0) + 1;
        var entry = new PackRecordEntry
        {
            Id = Ids.New(), PackRecordId = w.Row.Id, EntryKind = kind.Code, Seq = seq, Fields = PackRecordFields.Write(clean), Status = status, RefEntryId = refEntry,
            PostLock = kind.PostLock, ActorUserId = access.ActorId, OccurredAt = occurredAt,
        };
        db.Add(entry);
        await SaveAsync(entry, ct);
        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.EntryAdded, PackRecordR12EntityTypes.Entry, entry.Id, null,
            new
            {
                pack_record_id = w.Row.Id, record_type = w.Type.Code, entry_kind = kind.Code, seq, status, fields = clean, occurred_at = occurredAt, post_lock = kind.PostLock,
                ref_entry_id = refEntry,
            }, null, SiteId: w.Row.SiteId), ct);
        await db.Entry(entry).ReloadAsync(ct);
        return entry;
    }

    /// <summary>A status move of a tracked entry (the person, the reason, the person's time; status_changed_at is the database clock).</summary>
    private async Task MoveAsync(Write w, PackRecordEntry entry, string to, string? reason, DateTimeOffset occurredAt, CancellationToken ct)
    {
        var old = entry.Status;
        entry.Status = to;
        entry.StatusChangedBy = access.ActorId;
        entry.StatusReason = reason;
        entry.StatusOccurredAt = occurredAt;
        entry.StatusChangedAt = await DbClock.NowAsync(db, ct);
        await SaveAsync(entry, ct);
        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.EntryStatusChanged, PackRecordR12EntityTypes.Entry, entry.Id, new { status = old },
            new { pack_record_id = w.Row.Id, record_type = w.Type.Code, entry_kind = entry.EntryKind, seq = entry.Seq, status = to, status_occurred_at = occurredAt }, reason,
            SiteId: w.Row.SiteId), ct);
        await db.Entry(entry).ReloadAsync(ct);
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
                { SqlState: "WW001", ConstraintName: Run12SafetyValues.EntryParentClosed } => new CodedException(409, PackRecordCodes.RecordSealed, "This lockout record is closed."),
                { SqlState: "23505" } => new ConflictException("Another entry was added at the same moment. Reload and try again."),
                _ => e,
            };
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("This entry was changed by someone else. Reload and try again.");
        }
    }

    /// <summary>
    /// F837 (the SAF-35 path): the R1 authorized-employee check of the person on the record's work order at start (scope-aware, warnings only):
    /// the not-authorized and retraining-due warnings of the procedures of the order's assets.
    /// </summary>
    private async Task<IReadOnlyList<ProcedureWarning>> AuthorizationWarningsAsync(Write w, Guid userId, CancellationToken ct)
    {
        var wo = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == w.Row.Id && l.LinkKind == Run12SafetyValues.LinkWorkOrder && l.EndedAt == null)
            .Select(l => (Guid?)l.TargetId).FirstOrDefaultAsync(ct);
        if (wo is not { } order) return [];
        var all = await services.GetRequiredService<IProcedureQualificationCheck>().ForWorkOrderAsync(order, userId, LockoutCheckPoint, ct);
        return [.. all.Where(x => x.Code is ScopedNotAuthorized or ScopedRetrainingDue)];
    }

    private const string LockoutCheckPoint = "start";
    private const string ScopedNotAuthorized = "not_authorized";
    private const string ScopedRetrainingDue = "retraining_due";

    /// <summary>identity.qualificationwarning.shown in the write's unit (the warnings report of SAF-35 lists it).</summary>
    private async Task ShownAsync(Write w, Guid userId, IReadOnlyList<ProcedureWarning> warnings, string checkAt, CancellationToken ct)
    {
        if (warnings.Count == 0) return;
        var wo = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == w.Row.Id && l.LinkKind == Run12SafetyValues.LinkWorkOrder && l.EndedAt == null)
            .Select(l => l.TargetId).FirstAsync(ct);
        await services.GetRequiredService<IProcedureQualificationCheck>().ShownAsync(wo, w.Row.SiteId, userId, checkAt, warnings, false, null, ct, ownUnit: false);
    }

    /// <summary>
    /// S16 / SAF-40: the procedure revision linked to the record has a header whose removal_exception_defined is true (a field of the header
    /// layout, set by a holder of approve before the approval; later drafts copy it).
    /// </summary>
    internal async Task<bool> ExceptionDefinedAsync(Guid recordId, CancellationToken ct)
    {
        var revision = await db.Set<PackRecordLink>().AsNoTracking()
            .Where(l => l.PackRecordId == recordId && l.LinkKind == Run12SafetyValues.LinkDocumentRevision && l.EndedAt == null).Select(l => (Guid?)l.TargetId).FirstOrDefaultAsync(ct);
        if (revision is not { } revId) return false;
        var doc = await db.Set<DocumentRevision>().AsNoTracking().Where(r => r.Id == revId).Select(r => (Guid?)r.DocumentId).SingleOrDefaultAsync(ct);
        if (doc is not { } documentId) return false;
        var header = (await R12Procedures.RevisionsAsync(db, [documentId], ct)).FirstOrDefault(r => r.Id == revId)?.HeaderId;
        if (header is not { } h) return false;
        var fields = await db.Set<PackRecord>().AsNoTracking().Where(p => p.Id == h).Select(p => p.Fields).SingleOrDefaultAsync(ct);
        return fields is not null && PackRecordFields.Read(fields).GetValueOrDefault(LockoutValues.RemovalExceptionField) == "true";
    }

    private async Task<string?> NameAsync(Guid userId, CancellationToken ct) =>
        await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == userId).Select(u => u.FullName).SingleOrDefaultAsync(ct);

    private static LockoutEntryView View(PackRecordEntry e, IReadOnlyList<string> warnings) =>
        new(e.Id, e.EntryKind, e.Seq, e.Status, PackRecordFields.Read(e.Fields), warnings, e.ActorUserId, e.OccurredAt, e.RecordedAt, e.RefEntryId, e.StatusChangedAt, e.StatusChangedBy,
            e.StatusReason, e.StatusOccurredAt);

    private static IReadOnlyList<string> Codes(string? csv) => [.. (csv ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static System.Text.Json.JsonElement Json(string value) => System.Text.Json.JsonSerializer.SerializeToElement(value);

    private static string Iso(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static string Bound(string s, int max) => s.Length <= max ? s : s[..max];

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>The roles of a responsible entry (its code).</summary>
public static class LockoutRoles
{
    public const string Responsible = "responsible";
    public const string Coordinator = "coordinator";
}

/// <summary>Run 12 R5 (S16): the working periods of a site-local day from the site calendar (an exception day first, then the weekly pattern).</summary>
internal static class LockoutCalendar
{
    public static IReadOnlyList<SitePeriod> PeriodsOf(CalendarView? calendar, DateOnly day)
    {
        if (calendar is null) return [];
        var ex = calendar.Exceptions.FirstOrDefault(e => e.State == "current" && (e.Date == day || (e.RepeatsYearly && e.Date.Month == day.Month && e.Date.Day == day.Day)));
        if (ex is not null)
        {
            if (ex.Kind == "closed") return [];
            if (ex.Kind == "extra_working_day")
                return Time(ex.Start) is { } s && Time(ex.End) is { } e && e > s ? [new SitePeriod(s, e)] : [];
        }

        var weekday = (int)day.DayOfWeek;
        return [.. calendar.Pattern.Where(p => p.Weekday == weekday).Select(p => (Start: Time(p.Start), End: Time(p.End)))
            .Where(p => p.Start is not null && p.End is not null && p.End > p.Start).Select(p => new SitePeriod(p.Start!.Value, p.End!.Value))];
    }

    private static TimeOnly? Time(string? s) =>
        TimeOnly.TryParseExact(s ?? string.Empty, ["HH:mm", "HH:mm:ss", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
}
