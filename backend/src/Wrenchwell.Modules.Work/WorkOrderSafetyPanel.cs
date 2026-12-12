using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The safety panel and the start gate of a work order (Run 3 R4b: WOM-26, WOM-27; Functional Spec Checklists v1 section 8;
/// D8; contract F65). The panel is the order's work_order_safety_item snapshot (copied from the template at creation, R4a)
/// plus the planner's edits before start; no asset class default list exists in this build, so none is added (F65 "if not,
/// state it"). The lockout/tagout item names a pinned document revision (never "latest"); the panel says when a newer
/// revision exists. The acknowledgement is append-only with a snapshot of what was acknowledged. The gate runs inside WO9
/// (<see cref="StartGate"/>): a hard item refuses the start with no override, a soft one needs a reason and tells the
/// supervisors; a gate that cannot be evaluated refuses (fail closed). A refused start is recorded (start_blocked) outside the
/// refused transaction.
/// </summary>
public sealed partial class WorkOrderService
{
    private const int GateConflict = 409;
    private const int GateUnprocessable = 422;
    private const int AckSnapshotMax = 200; // ck_work_order_safety_ack_snapshot (M038)
    private const int SafetyTextMax = 500;
    private const string PanelLocked = "safety_panel_locked";
    private const string AckRefused = "safety_ack_refused";
    private const string GateSavepoint = "work_order_start_gate";

    private static readonly string[] PassedResults = [StepResults.Passed, StepResults.Done, StepResults.NothingFound];

    /// <summary>The statuses before the work started, in which the planner may still change the panel.</summary>
    private static readonly string[] BeforeStart = [S.Draft, S.PendingApproval, S.Approved, S.Planned, S.Scheduled];

    // ------------------------------------------------------------------------------------------------ the view's safety block (D6)

    private sealed record SafetyData(
        List<WorkOrderSafetyItem> Items, List<WorkOrderPermit> Permits, List<WorkOrderSafetyAck> Acks, Dictionary<Guid, PermitTemplate> Templates,
        Dictionary<Guid, (Guid DocumentId, int RevisionNo, string Title)> Revisions, HashSet<Guid> Superseded, Dictionary<Guid, string> Ppe, List<WorkOrderStep> BeforeStartSteps,
        HashSet<Guid> GatePermits)
    {
        /// <summary>Run 12 R1d (F519): the revisions of the procedures the panel names (document id: revisions by number).</summary>
        public Dictionary<Guid, List<R12Procedures.RevisionRow>> Procedures { get; init; } = [];

        /// <summary>Run 12 R1d: the identifier of each procedure (the header's identifier field).</summary>
        public Dictionary<Guid, string> Identifiers { get; init; } = [];

        /// <summary>
        /// Run 12 Gate 4 (CSE-5; S17j): a panel item's permit template of a selector group, replaced by the group's template the order's asset
        /// flag selects (item template id: selected template id), when they differ. The start gate reads the selected one.
        /// </summary>
        public Dictionary<Guid, Guid> Selected { get; init; } = [];
    }

    /// <summary>
    /// Run 9 Gate 4 H4 (K749): the database-clock instant of a permit timing decision (issue, current, minimum wait, cancel, panel, start gate):
    /// permit times are stamped by the database clock, so the host clock never decides them. Review R1-6: read fresh for each operation (the
    /// caller keeps it in a local for the one operation); never cached on the scoped service, so an instant read for an earlier order or before
    /// a lock wait is never reused.
    /// </summary>
    private Task<DateTimeOffset> PermitNowAsync(CancellationToken ct) => DbClock.NowAsync(db, ct);

    private async Task<SafetyData> SafetyDataAsync(WorkOrder w, CancellationToken ct)
    {
        var workOrderId = w.Id;
        var items = await db.Set<WorkOrderSafetyItem>().AsNoTracking().Where(i => i.WorkOrderId == workOrderId && i.RemovedAt == null)
            .OrderBy(i => i.Sequence).ToListAsync(ct);
        // Run 9 R5 (D15, K533, T3): the order's own permits and the permits linked to it by an open permit link (gate and view)
        var linked = db.Set<PermitLink>().AsNoTracking().Where(l => l.TargetWorkOrderId == workOrderId && l.EndedAt == null).Select(l => l.PermitId);
        var permits = await db.Set<WorkOrderPermit>().AsNoTracking().Where(p => p.WorkOrderId == workOrderId || linked.Contains(p.Id))
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(ct);
        var gatePermits = await GatePermitsAsync(w, permits, ct);
        var acks = await db.Set<WorkOrderSafetyAck>().AsNoTracking().Where(a => a.WorkOrderId == workOrderId)
            .OrderByDescending(a => a.RecordedAt).ThenByDescending(a => a.Id).ToListAsync(ct);
        var templateIds = items.Where(i => i.PermitTemplateId != null).Select(i => i.PermitTemplateId!.Value).Concat(permits.Select(p => p.PermitTemplateId)).Distinct().ToList();
        var templates = await db.Set<PermitTemplate>().AsNoTracking().Where(t => templateIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var selected = await SelectedTemplatesAsync(w, items, templates, ct);
        var revisionIds = items.Where(i => i.DocumentRevisionId != null).Select(i => i.DocumentRevisionId!.Value).Distinct().ToList();
        var revisions = await (from r in db.Set<DocumentRevision>().AsNoTracking()
                               join d in db.Set<Document>().AsNoTracking() on r.DocumentId equals d.Id
                               where revisionIds.Contains(r.Id)
                               select new { r.Id, r.DocumentId, r.RevisionNo, d.Title }).ToListAsync(ct);
        var documentIds = revisions.Select(r => r.DocumentId).Distinct().ToList();
        // Run 12 R1d (F519, SAF-20-AC3): "newer" is the newest APPROVED revision (a draft is never newer); the Run 3 read counted every state
        var approved = R5Values.RevisionApproved;
        var newest = await db.Set<DocumentRevision>().AsNoTracking().Where(r => documentIds.Contains(r.DocumentId) && r.State == approved)
            .GroupBy(r => r.DocumentId).Select(g => new { DocumentId = g.Key, Max = g.Max(r => r.RevisionNo) }).ToDictionaryAsync(x => x.DocumentId, x => x.Max, ct);
        var superseded = revisions.Where(r => newest.GetValueOrDefault(r.DocumentId) > r.RevisionNo).Select(r => r.Id).ToHashSet();
        // Run 12 R1d (S8): the procedures named by the loto items (pinned or not yet pinned) and their revisions
        var procedureIds = items.Where(i => i.DocumentId != null).Select(i => i.DocumentId!.Value).Concat(documentIds).Distinct().ToList();
        var kinded = procedureIds.Count == 0 ? [] : await db.Set<Document>().AsNoTracking().Where(x => procedureIds.Contains(x.Id) && x.DocumentKindCode != null).Select(x => x.Id).ToListAsync(ct);
        var procedureRevisions = (await R12Procedures.RevisionsAsync(db, kinded, ct)).GroupBy(r => r.DocumentId).ToDictionary(g => g.Key, g => g.ToList());
        var identifiers = await R12Procedures.IdentifiersAsync(db, kinded, ct);
        var ppeIds = items.Where(i => i.PpeValueId != null).Select(i => i.PpeValueId!.Value).Distinct().ToList();
        var ppe = await db.Set<ConfigListValue>().AsNoTracking().Where(v => ppeIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        var steps = await db.Set<WorkOrderStep>().AsNoTracking().Where(s => s.WorkOrderId == workOrderId && s.BeforeStart && s.BlockMode != null)
            .OrderBy(s => s.Sequence).ToListAsync(ct);
        return new SafetyData(items, permits, acks, templates, revisions.ToDictionary(r => r.Id, r => (r.DocumentId, r.RevisionNo, r.Title)), superseded, ppe, steps,
            gatePermits) { Procedures = procedureRevisions, Identifiers = identifiers, Selected = selected };
    }

    /// <summary>
    /// Run 12 Gate 4 (CSE-5, legal hard stop; S17j): the hot-work selector decides the gate. A panel permit item whose template belongs to a
    /// selector group is read as the group's template the order's asset flag selects (the PermitService rule: the flag set on an asset of the
    /// order): an internal item on an order of a flagged asset is the covered permit (a hard stop), a covered item on an unflagged asset is
    /// met by the internal permit. The selected templates are added to <paramref name="templates"/>. Items outside a group are unchanged.
    /// </summary>
    private async Task<Dictionary<Guid, Guid>> SelectedTemplatesAsync(WorkOrder w, List<WorkOrderSafetyItem> items, Dictionary<Guid, PermitTemplate> templates, CancellationToken ct)
    {
        var grouped = items.Where(i => i.Kind == ChecklistSafetyKinds.Permit && i.PermitTemplateId is { } t && templates.TryGetValue(t, out var pt)
                                       && pt.SelectorGroup is not null && pt.SelectorFlagCode is not null)
            .Select(i => templates[i.PermitTemplateId!.Value]).DistinctBy(t => t.Id).ToList();
        var result = new Dictionary<Guid, Guid>();
        if (grouped.Count == 0) return result;
        var groups = grouped.Select(t => t.SelectorGroup!).Distinct().ToList();
        var members = await db.Set<PermitTemplate>().AsNoTracking().Where(t => t.SelectorGroup != null && groups.Contains(t.SelectorGroup) && t.Active && t.RetiredAt == null)
            .ToListAsync(ct);
        var assets = await db.Set<WorkOrderAsset>().AsNoTracking().Where(a => a.WorkOrderId == w.Id).Select(a => a.AssetId).ToListAsync(ct);
        foreach (var t in grouped)
        {
            var group = members.Where(m => m.SelectorGroup == t.SelectorGroup && m.SelectorFlagCode == t.SelectorFlagCode).ToList();
            var flagSet = assets.Count > 0 && await (from f in db.Set<AssetPackFlag>().AsNoTracking()
                                                     join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                                                     where d.Code == t.SelectorFlagCode && f.ClearedAt == null && assets.Contains(f.AssetId)
                                                     select f.Id).AnyAsync(ct);
            var picked = PermitR12Rules.SelectByFlag([.. group.Select(g => new PermitSelectorFact(g.Id, g.SelectorWhenFlag == true))], flagSet);
            if (picked is not { } p || p == t.Id) continue;
            result[t.Id] = p;
            templates.TryAdd(p, group.Single(g => g.Id == p));
        }

        return result;
    }

    /// <summary>
    /// Run 12 R1d (S8, F519; SAF-20, SAF-22): the procedure facts of a loto item: its document, the revision it shows (the pinned one, or the
    /// revision in force while unpinned), the newer approved revision of a pinned item, and the entries' sentences.
    /// </summary>
    private static (Guid? DocumentId, int? RevisionNo, DateOnly? Effective, bool Newer, string? Banner, string? PinNote) ProcedureOf(WorkOrderSafetyItem i, SafetyData d)
    {
        var docId = i.DocumentId ?? (i.DocumentRevisionId is { } r && d.Revisions.TryGetValue(r, out var rev) ? rev.DocumentId : null);
        if (docId is not { } doc || !d.Procedures.TryGetValue(doc, out var revisions)) return (docId, null, null, false, null, null);
        var facts = revisions.Select(x => new ProcedureRevisionFact(x.RevisionNo, x.State, x.EffectiveDate)).ToList();
        var pinned = i.DocumentRevisionId is { } pid ? revisions.FirstOrDefault(x => x.Id == pid) : null;
        if (pinned is null)
        {
            var inForce = ProcedurePinRules.InForce(facts);
            return (doc, inForce?.RevisionNo, inForce?.EffectiveDate, false, null, null);
        }

        var newer = ProcedurePinRules.NewerApproved(pinned.RevisionNo, facts);
        var pinnedFact = new ProcedureRevisionFact(pinned.RevisionNo, pinned.State, pinned.EffectiveDate);
        return (doc, pinned.RevisionNo, pinned.EffectiveDate, newer is not null, newer is null ? null : ProcedurePinRules.NewerBanner(newer),
            pinned.EffectiveDate is null ? null : ProcedurePinRules.AcknowledgedBanner(pinnedFact));
    }

    /// <summary>
    /// Run 9 Gate 4 H6: the permits the start gate may count. The order's own permits count; a permit LINKED to the order counts only at the
    /// order's site and, when it names a subject, only when the subject is one of the order's assets (or an asset above one), or the order's
    /// location or the location of one of its assets (or a node above them). Display is not filtered by this (the panel lists every link).
    /// </summary>
    private async Task<HashSet<Guid>> GatePermitsAsync(WorkOrder w, List<WorkOrderPermit> permits, CancellationToken ct)
    {
        var counted = permits.Where(p => p.WorkOrderId == w.Id).Select(p => p.Id).ToHashSet();
        var linked = permits.Where(p => p.WorkOrderId != w.Id).ToList();
        if (linked.Count == 0) return counted;
        var otherOrders = linked.Where(p => p.SiteId is null && p.WorkOrderId is not null).Select(p => p.WorkOrderId!.Value).Distinct().ToList();
        var orderSites = otherOrders.Count == 0
            ? []
            : await db.Set<WorkOrder>().AsNoTracking().Where(o => otherOrders.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.SiteId, ct);
        var assetIds = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == w.Id && l.RemovedAt == null).Select(l => l.AssetId).ToListAsync(ct);
        HashSet<Guid> assets = [.. await db.Set<AssetClosure>().AsNoTracking().Where(c => assetIds.Contains(c.DescendantId)).Select(c => c.AncestorId).ToListAsync(ct), .. assetIds];
        var locationIds = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).Select(a => a.LocationId).ToListAsync(ct);
        locationIds.Add(w.LocationId);
        HashSet<Guid> locations = [.. await db.Set<LocationClosure>().AsNoTracking().Where(c => locationIds.Contains(c.DescendantId)).Select(c => c.AncestorId).ToListAsync(ct), .. locationIds];
        foreach (var p in linked)
        {
            var site = p.SiteId ?? (p.WorkOrderId is { } o && orderSites.TryGetValue(o, out var s) ? (Guid?)s : null);
            if (site != w.SiteId) continue;
            var subjectOk = p.SubjectId switch
            {
                null => true,
                { } sid when p.SubjectKind == R5Values.SubjectAsset => assets.Contains(sid),
                { } sid when p.SubjectKind == R5Values.SubjectLocation => locations.Contains(sid),
                _ => false,
            };
            if (subjectOk) counted.Add(p.Id);
        }

        return counted;
    }

    private static bool IsCurrent(WorkOrderPermit p, DateTimeOffset now) => PermitRules.IsCurrent(p, now);

    /// <summary>The newest acknowledgement whose snapshot covers every live item (a panel changed after it needs a new one).</summary>
    private static WorkOrderSafetyAck? CoveringAck(SafetyData d)
    {
        var live = d.Items.Select(i => i.Id).ToHashSet();
        foreach (var ack in d.Acks)
        {
            var acknowledged = AckItemIds(ack.Snapshot);
            if (live.IsSubsetOf(acknowledged)) return ack;
        }

        return null;
    }

    private static HashSet<Guid> AckItemIds(string snapshot)
    {
        var ids = new HashSet<Guid>();
        if (JsonNode.Parse(snapshot) is not JsonArray array) return ids;
        foreach (var node in array)
        {
            if (node?["id"]?.GetValue<string>() is { } text && Guid.TryParse(text, out var id)) ids.Add(id);
        }

        return ids;
    }

    /// <summary>
    /// The gate's input at <paramref name="at"/> (Run 9 Gate 4 H5: the start's occurred time, or the database clock of the request when the start
    /// is not back-dated): a required permit item is met by a permit the gate may count (H6) that was in force at that instant.
    /// </summary>
    private static GateInput GateInputOf(SafetyData d, DateTimeOffset at, bool backdated)
    {
        var permits = d.Items.Where(i => i.Kind == ChecklistSafetyKinds.Permit && i.Required && i.PermitTemplateId != null).Select(i =>
        {
            // Run 12 Gate 4 (CSE-5): an item of a selector group is read as the template the order's asset flag selects (its name, its legal
            // stop and its permits); the item's own snapshot of legally_required applies only to its own template
            var selectedId = d.Selected.TryGetValue(i.PermitTemplateId!.Value, out var s) ? s : i.PermitTemplateId!.Value;
            var replaced = selectedId != i.PermitTemplateId!.Value;
            var template = d.Templates.GetValueOrDefault(selectedId);
            return new GatePermit(selectedId, template?.Name ?? i.Text ?? ChecklistSafetyKinds.Permit,
                replaced ? template?.LegallyRequired ?? true : i.LegallyRequired ?? template?.LegallyRequired ?? true,
                d.Permits.Any(p => p.PermitTemplateId == selectedId && d.GatePermits.Contains(p.Id) && PermitRules.CountsAt(p, at, backdated)));
        }).ToList();
        var steps = d.BeforeStartSteps.Select(s => new GateStep(s.Id, s.Label, s.BlockMode!, PassedResults.Contains(s.Result))).ToList();
        return new GateInput(d.Items.Count > 0, CoveringAck(d) is not null, permits, steps, true);
    }

    private async Task<WorkOrderSafetyView> SafetyViewAsync(WorkOrder w, CancellationToken ct)
    {
        // Run 9 R5 (PEN-34-AC2, PD4): when the panel or its permits cannot be read the order still reads, its gate shows "Cannot confirm the
        // permit, try again" (not ready) and no permit is shown as current; the read runs in a savepoint so the request's transaction stays usable
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(GateSavepoint, ct);
        SafetyData d;
        DateTimeOffset now;
        try
        {
            now = await PermitNowAsync(ct); // Run 9 Gate 4 H4 (K749): "current" and the gate shown read the database clock
            d = await SafetyDataAsync(w, ct);
            if (tx is not null) await tx.ReleaseSavepointAsync(GateSavepoint, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not DomainException)
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(GateSavepoint, CancellationToken.None);
            log.LogError(ex, "Safety panel of work order {WorkOrderId} could not be read; shown as unavailable", w.Id);
            var unavailable = StartGate.Evaluate(new GateInput(false, false, [], [], false));
            return new WorkOrderSafetyView([], false, null, null, null, [], new GateView(unavailable.Ready, unavailable.Missing));
        }

        var ack = CoveringAck(d);
        var userIds = d.Permits.Select(p => p.EnteredBy).Distinct().ToList();
        if (ack is not null) userIds.Add(ack.UserId);
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var items = d.Items.Select(i =>
        {
            var template = i.PermitTemplateId is { } t ? d.Templates.GetValueOrDefault(t) : null;
            var revision = i.DocumentRevisionId is { } r && d.Revisions.TryGetValue(r, out var rev) ? $"{rev.Title} (revision {rev.RevisionNo})" : null;
            var proc = ProcedureOf(i, d); // Run 12 R1d (S8, F519)
            return new SafetyPanelItemView(i.Id, i.Sequence, i.Kind, i.Text ?? template?.Name ?? (i.PpeValueId is { } pv ? d.Ppe.GetValueOrDefault(pv) : null), i.Required, i.Origin,
                i.PpeValueId, i.PpeValueId is { } p ? d.Ppe.GetValueOrDefault(p) : null, i.PermitTemplateId, template?.Name, i.LegallyRequired ?? template?.LegallyRequired,
                i.DocumentRevisionId, revision, i.DocumentRevisionId is { } dr && d.Superseded.Contains(dr), proc.DocumentId, proc.RevisionNo, proc.Effective, proc.Banner, proc.PinNote);
        }).ToList();
        // R5-FIX R5-4: the panel DISPLAYS only the permits whose own site the caller can see; the gate below reads every permit (never filtered)
        var shown = await PermitSiteVisibility.VisibleIdsAsync(db, access, d.Permits, ct);
        var permits = d.Permits.Where(p => shown.Contains(p.Id))
            .Select(p => PermitView(p, d.Templates.GetValueOrDefault(p.PermitTemplateId), names.GetValueOrDefault(p.EnteredBy), now)).ToList();
        var gate = StartGate.Evaluate(GateInputOf(d, now, false));
        return new WorkOrderSafetyView(items, ack is not null, ack is null ? null : names.GetValueOrDefault(ack.UserId), ack?.UserId, ack?.OccurredAt, permits,
            new GateView(gate.Ready, gate.Missing));
    }

    private static WorkOrderPermitView PermitView(WorkOrderPermit p, PermitTemplate? t, string? enteredBy, DateTimeOffset now, PermitTemplateVersion? v = null) =>
        new(p.Id, p.PermitTemplateId, t?.Name ?? string.Empty, v?.HardStop ?? t?.LegallyRequired ?? true, p.PermitNumber, p.IssuedAt, p.ExpiresAt, p.Status, IsCurrent(p, now),
            p.EnteredBy, enteredBy, p.CancelledAt, p.CancelReason, p.ExpiredAt, p.RowVersion, p.PermitTemplateVersionId, v?.VersionNo, p.WorkOrderId);

    // ------------------------------------------------------------------------------------------------ the gate inside WO9 (F65)

    /// <summary>
    /// Evaluates the start gate (spec 8 table). Returns null when nothing is missing, or the soft result the reason overrides.
    /// A refusal (409 wo_gate_blocked listing exactly what is missing) is recorded as workorders.workorder.start_blocked in its
    /// own unit of work, so the record stays although the start is rolled back. Fails closed when the gate cannot be read.
    /// </summary>
    private async Task<GateResult?> EnsureStartGateAsync(WorkOrder w, string? gateReason, DateTimeOffset? occurredAt, CancellationToken ct)
    {
        GateResult gate;
        // Run 9 R5 (PEN-34-AC2, PD4): the gate reads inside a savepoint, so a read that fails leaves the request's transaction usable for the
        // fail-closed refusal (409 "Cannot confirm the permit, try again") instead of a server error
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(GateSavepoint, ct);
        try
        {
            // Run 9 Gate 4 H7: the permit rows the gate may count are read FOR SHARE (held to the end of the start's transaction): a cancel or
            // change of one of them in flight is waited for and the gate decides on the committed row; a later cancel waits for the start
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT p.id FROM app.work_order_permit p
                WHERE p.work_order_id = {w.Id}
                   OR p.id IN (SELECT l.permit_id FROM app.permit_link l WHERE l.target_work_order_id = {w.Id} AND l.ended_at IS NULL)
                FOR SHARE OF p
                """, ct);
            // Run 9 Gate 4 H4 and H5: the gate is judged at the start's occurred time when one is given (back-dated), otherwise at the database
            // clock read fresh here, after the lock. Review R1-6: no instant is cached on the service any more, so neither path can reuse one read
            // before the wait or for an earlier order; every later "now" of the request (the order's view: current, expiry) is read fresh too
            var at = occurredAt ?? await PermitNowAsync(ct);
            gate = StartGate.Evaluate(GateInputOf(await SafetyDataAsync(w, ct), at, occurredAt is not null));
            if (tx is not null) await tx.ReleaseSavepointAsync(GateSavepoint, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not DomainException)
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(GateSavepoint, CancellationToken.None);
            log.LogError(ex, "Start gate of work order {WorkOrderId} could not be evaluated; the start is refused", w.Id);
            gate = StartGate.Evaluate(new GateInput(false, false, [], [], false));
        }

        if (StartGate.StartRefusal(gate, gateReason) is not { } code) return gate.Ready ? null : gate;
        var missing = gate.Missing.Select(m => new { kind = m.Kind, name = m.Name, hard = m.Hard }).ToArray();
        var reasonGiven = !string.IsNullOrWhiteSpace(gateReason);
        await side.RunAsync(sp => sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(SignatureEvents.StartBlocked, WorkEntityTypes.WorkOrder, w.Id, null,
            new { number = w.Number, status = w.Status, missing, hard = gate.HasHard, reason_given = reasonGiven }, null, SiteId: w.SiteId), ct), ct);
        log.LogInformation("Work order {WorkOrderId} start blocked by the gate ({Missing} item(s) missing)", w.Id, gate.Missing.Count);
        throw new CodedException(GateConflict, code, StartGate.RefusalMessage(gate),
            new Dictionary<string, object?> { ["missing"] = gate.Missing, ["hard"] = gate.HasHard });
    }

    /// <summary>A soft item started past with a reason: audited workorders.workorder.gate_overridden and the site's supervisors told.</summary>
    private async Task GateOverriddenAsync(WorkOrder w, GateResult gate, string reason, CancellationToken ct)
    {
        var names = gate.Missing.Select(m => m.Name).ToArray();
        await audit.WriteAsync(new AuditEntry(SignatureEvents.GateOverridden, WorkEntityTypes.WorkOrder, w.Id, null,
            new { number = w.Number, missing = gate.Missing.Select(m => new { kind = m.Kind, name = m.Name }).ToArray(), gate_reason = reason }, reason, SiteId: w.SiteId), ct);
        await notices.GateOverrideAsync(w, actor.ActorName, string.Join(", ", names), reason, ct);
        log.LogInformation("Work order {WorkOrderId} started past {Count} soft safety item(s) with a reason", w.Id, names.Length);
    }

    // ------------------------------------------------------------------------------------------------ planner edits before start (F65)

    /// <summary>
    /// PUT /work-orders/{id}/safety-items: the whole panel (work_orders.edit at the site; before the work started; the order's
    /// row version). Items kept are matched by id or by content; items not listed are removed (removed_at, never deleted); new
    /// items are added with origin planner. A lockout item names a pinned revision (never "latest"). Audited once.
    /// </summary>
    public async Task<WorkOrderView> EditSafetyItemsAsync(Guid id, SaveSafetyItems req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Edit, w.SiteId, "You cannot change the safety panel at this site.", ct);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != w.RowVersion) throw new ConcurrencyException(await ViewAsync(w, ct));
        if (!BeforeStart.Contains(w.Status)) throw new CodedException(GateConflict, PanelLocked, "The work has started; the safety panel can no longer change.");

        var inputs = req.Items ?? [];
        var errors = new Dictionary<string, string[]>();
        var permitIds = inputs.Where(i => i.PermitTemplateId != null).Select(i => i.PermitTemplateId!.Value).Distinct().ToList();
        var templates = await db.Set<PermitTemplate>().AsNoTracking().Where(t => permitIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var revisionIds = inputs.Where(i => i.DocumentRevisionId != null).Select(i => i.DocumentRevisionId!.Value).Distinct().ToList();
        var revisions = await db.Set<DocumentRevision>().AsNoTracking().Where(r => revisionIds.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            var at = $"items[{i}]";
            var kind = input.Kind?.Trim();
            var text = Clean(input.Text);
            if (kind is null || !ChecklistSafetyKinds.All.Contains(kind)) { errors[$"{at}.kind"] = ["Choose hazard, PPE, permit or lockout/tagout."]; continue; }
            if (text is { Length: > SafetyTextMax }) errors[$"{at}.text"] = [$"Keep the text to {SafetyTextMax} characters."];
            if (kind == ChecklistSafetyKinds.Hazard && text is null) errors[$"{at}.text"] = ["Describe the hazard."];
            if (kind == ChecklistSafetyKinds.Permit && (input.PermitTemplateId is not { } pt || !templates.ContainsKey(pt))) errors[$"{at}.permitTemplateId"] = ["Choose a permit template."];
            if (kind == ChecklistSafetyKinds.Loto && (input.DocumentRevisionId is not { } dr || !revisions.Contains(dr)))
            {
                errors[$"{at}.documentRevisionId"] = ["Choose the document revision the lockout/tagout procedure is pinned to (never \"latest\")."];
            }

            if (kind != ChecklistSafetyKinds.Permit && input.PermitTemplateId is not null) errors[$"{at}.permitTemplateId"] = ["Only a permit item names a permit template."];
            if (kind != ChecklistSafetyKinds.Loto && input.DocumentRevisionId is not null) errors[$"{at}.documentRevisionId"] = ["Only a lockout/tagout item names a document revision."];
            if (kind != ChecklistSafetyKinds.Ppe && input.PpeValueId is not null) errors[$"{at}.ppeValueId"] = ["Only a PPE item names a PPE value."];
        }

        if (errors.Count > 0) throw new ValidationException(errors);

        var live = await db.Set<WorkOrderSafetyItem>().Where(x => x.WorkOrderId == w.Id && x.RemovedAt == null).OrderBy(x => x.Sequence).ToListAsync(ct);
        // Run 12 R1d (F519, SAF-20-AC3): a lockout item newly saved on a procedure revision that is not the one in force is refused (422
        // revision_superseded, nothing saved); an item already on the panel keeps its pin (it moves at acknowledgment)
        await EnsureProcedurePinsAsync(inputs.Where(i => i.DocumentRevisionId is { } r && !live.Any(x => x.DocumentRevisionId == r)).Select(i => i.DocumentRevisionId!.Value).ToList(), ct);
        var before = live.Select(SafetySnapshot).ToArray();
        var wasRequired = live.ToDictionary(x => x.Id, x => x.Required);
        var kept = new HashSet<Guid>();
        var added = new List<WorkOrderSafetyItem>();
        var sequence = await db.Set<WorkOrderSafetyItem>().Where(x => x.WorkOrderId == w.Id).Select(x => (int?)x.Sequence).MaxAsync(ct) ?? 0;
        var changed = false;
        foreach (var input in inputs)
        {
            var kind = input.Kind!.Trim();
            var text = Clean(input.Text);
            var required = input.Required ?? true;
            var match = live.FirstOrDefault(x => !kept.Contains(x.Id) && input.Id is { } iid && x.Id == iid && x.Kind == kind && x.PermitTemplateId == input.PermitTemplateId)
                        ?? live.FirstOrDefault(x => !kept.Contains(x.Id) && x.Kind == kind && x.Text == text && x.PpeValueId == input.PpeValueId
                                                    && x.PermitTemplateId == input.PermitTemplateId && x.DocumentRevisionId == input.DocumentRevisionId);
            if (match is not null)
            {
                kept.Add(match.Id);
                if (match.Text != text || match.Required != required || match.PpeValueId != input.PpeValueId || match.DocumentRevisionId != input.DocumentRevisionId)
                {
                    match.Text = text;
                    match.Required = required;
                    match.PpeValueId = input.PpeValueId;
                    match.DocumentRevisionId = input.DocumentRevisionId;
                    changed = true;
                }

                continue;
            }

            var item = new WorkOrderSafetyItem
            {
                Id = Ids.New(), WorkOrderId = w.Id, Sequence = ++sequence, Origin = ChecklistValues.OriginPlanner, Kind = kind, Text = text, PpeValueId = input.PpeValueId,
                PermitTemplateId = input.PermitTemplateId, LegallyRequired = input.PermitTemplateId is { } p ? templates[p].LegallyRequired : null,
                DocumentRevisionId = input.DocumentRevisionId, Required = required,
            };
            db.Add(item);
            added.Add(item);
            changed = true;
        }

        // Run 9 Gate 4 H8 (K762): a legally required permit item (the hard stop, domain rule 4: no override) is neither removed from the panel nor
        // made optional by a planner edit; the whole edit is refused and nothing changes
        var legalIds = live.Where(x => x.Kind == ChecklistSafetyKinds.Permit && x.PermitTemplateId != null).Select(x => x.PermitTemplateId!.Value).Distinct().ToList();
        var legalTemplates = await db.Set<PermitTemplate>().AsNoTracking().Where(t => legalIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.LegallyRequired, ct);
        var weakened = live.Where(x => x.Kind == ChecklistSafetyKinds.Permit && x.PermitTemplateId is { } pt && (x.LegallyRequired ?? legalTemplates.GetValueOrDefault(pt, true)))
            .FirstOrDefault(x => !kept.Contains(x.Id) || (wasRequired[x.Id] && !x.Required));
        if (weakened is not null)
        {
            var name = weakened.Text ?? templates.GetValueOrDefault(weakened.PermitTemplateId!.Value)?.Name ?? ChecklistSafetyKinds.Permit;
            throw new CodedException(GateConflict, PermitR5Codes.ItemLegallyRequired,
                $"The permit {name} is legally required: it stays on the safety panel and stays required.",
                new Dictionary<string, object?> { ["itemId"] = weakened.Id, ["permitTemplateId"] = weakened.PermitTemplateId });
        }

        var now = clock.UtcNow;
        foreach (var gone in live.Where(x => !kept.Contains(x.Id)))
        {
            gone.RemovedAt = now;
            gone.RemovedBy = ActorUserId;
            changed = true;
        }

        if (!changed) return await ViewAsync(w, ct);
        await db.SaveChangesAsync(ct);
        var after = live.Where(x => kept.Contains(x.Id)).Concat(added).Select(SafetySnapshot).ToArray();
        await audit.WriteAsync(new AuditEntry(SignatureEvents.SafetyPanelEdited, WorkEntityTypes.WorkOrder, w.Id, new { items = before },
            new { number = w.Number, items = after, added = added.Count, removed = live.Count(x => !kept.Contains(x.Id)) }, SiteId: w.SiteId), ct);
        log.LogInformation("Work order {WorkOrderId} safety panel edited ({Added} added)", w.Id, added.Count);
        return await ViewAsync(w, ct);
    }

    /// <summary>F519: each revision of a procedure (a document with a kind) must be the revision in force (ProcedurePinRules.EnsurePinnable).</summary>
    private async Task EnsureProcedurePinsAsync(IReadOnlyList<Guid> revisionIds, CancellationToken ct)
    {
        if (revisionIds.Count == 0) return;
        var docs = await (from r in db.Set<DocumentRevision>().AsNoTracking()
                          join x in db.Set<Document>().AsNoTracking() on r.DocumentId equals x.Id
                          where revisionIds.Contains(r.Id) && x.DocumentKindCode != null
                          select new { r.Id, r.DocumentId, r.RevisionNo }).ToListAsync(ct);
        if (docs.Count == 0) return;
        var all = await R12Procedures.RevisionsAsync(db, [.. docs.Select(x => x.DocumentId).Distinct()], ct);
        foreach (var pin in docs)
        {
            ProcedurePinRules.EnsurePinnable(pin.RevisionNo, [.. all.Where(r => r.DocumentId == pin.DocumentId).Select(r => new ProcedureRevisionFact(r.RevisionNo, r.State, r.EffectiveDate))]);
        }
    }

    /// <summary>
    /// Run 12 R1d (S8, F519; SAF-20-AC1, AC4): at acknowledgment every lockout item of a procedure is pinned to the revision in force (the newest
    /// APPROVED one; nothing is pinned while none is approved); each move is audited assets.documentpin.moved (old and new revision numbers) in
    /// the acknowledgment's transaction, so a refused audit row refuses the acknowledgment. Answers whether a pin moved.
    /// </summary>
    private async Task<bool> PinProceduresAsync(WorkOrder w, SafetyData d, CancellationToken ct)
    {
        var moved = false;
        foreach (var i in d.Items.Where(x => x.Kind == ChecklistSafetyKinds.Loto))
        {
            var docId = i.DocumentId ?? (i.DocumentRevisionId is { } r && d.Revisions.TryGetValue(r, out var rev) ? rev.DocumentId : null);
            if (docId is not { } doc || !d.Procedures.TryGetValue(doc, out var revisions)) continue;
            var inForce = R12Procedures.InForce(revisions);
            if (inForce is null || inForce.Id == i.DocumentRevisionId) continue;
            var old = i.DocumentRevisionId is { } o ? revisions.FirstOrDefault(x => x.Id == o) : null;
            var tracked = await db.Set<WorkOrderSafetyItem>().SingleAsync(x => x.Id == i.Id, ct);
            tracked.DocumentRevisionId = inForce.Id;
            tracked.DocumentId ??= doc;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(ProcedureEvents.PinMoved, WorkEntityTypes.WorkOrder, w.Id, new { document_revision_id = old?.Id, revision_no = old?.RevisionNo },
                new
                {
                    work_order_id = w.Id, number = w.Number, item_id = i.Id, document_id = doc, old_revision_no = old?.RevisionNo, new_revision_no = inForce.RevisionNo,
                    document_revision_id = inForce.Id, effective_date = inForce.EffectiveDate,
                }, SiteId: w.SiteId), ct);
            moved = true;
        }

        return moved;
    }

    private static object SafetySnapshot(WorkOrderSafetyItem i) => new
    {
        id = i.Id, kind = i.Kind, text = i.Text, required = i.Required, origin = i.Origin, ppe_value_id = i.PpeValueId, permit_template_id = i.PermitTemplateId,
        legally_required = i.LegallyRequired, document_revision_id = i.DocumentRevisionId,
    };

    // ------------------------------------------------------------------------------------------------ acknowledgement (WOM-26)

    /// <summary>
    /// POST /work-orders/{id}/safety-ack: the person (work_orders.execute at the site) confirms "I have read this". Stores who,
    /// when (occurred and recorded) and a snapshot of the items and pinned revisions; append-only; audited
    /// workorders.safety.acknowledged. Idempotent by the client operation id. Not on a completed, closed or cancelled order.
    /// </summary>
    public async Task<WorkOrderView> AcknowledgeSafetyAsync(Guid id, SafetyAckRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, "You cannot acknowledge the safety panel at this site.", ct);
        if (!IsPerson) throw new ForbiddenException("Only a person can acknowledge the safety panel.");
        if (S.IsSealed(w.Status) || w.Status == S.Completed)
        {
            throw new CodedException(GateConflict, AckRefused, "The work is finished; the safety panel is no longer acknowledged. A correction is an addendum.");
        }

        if (Clean(req.LateReason) is { Length: > LongTextMax }) throw new ValidationException("lateReason", $"Keep the reason to {LongTextMax} characters.");
        var timing = await TimingAsync(req.OccurredAt, Clean(req.LateReason), clock.UtcNow, ct);
        var d = await SafetyDataAsync(w, ct);
        if (await PinProceduresAsync(w, d, ct)) d = await SafetyDataAsync(w, ct); // Run 12 R1d (S8, F519): the pins move first; the snapshot names them
        if (d.Items.Count > AckSnapshotMax) throw new CodedException(GateUnprocessable, AckRefused, "The safety panel has too many items to acknowledge at once.");
        var snapshot = new JsonArray(d.Items.Select(i =>
        {
            var template = i.PermitTemplateId is { } t ? d.Templates.GetValueOrDefault(t) : null;
            var revision = i.DocumentRevisionId is { } r && d.Revisions.TryGetValue(r, out var rev) ? rev : default;
            return (JsonNode)new JsonObject
            {
                ["id"] = i.Id.ToString(), ["kind"] = i.Kind, ["text"] = i.Text, ["required"] = i.Required,
                ["ppeValueId"] = i.PpeValueId?.ToString(), ["ppeLabel"] = i.PpeValueId is { } p ? d.Ppe.GetValueOrDefault(p) : null,
                ["permitTemplateId"] = i.PermitTemplateId?.ToString(), ["permitName"] = template?.Name, ["legallyRequired"] = i.LegallyRequired ?? template?.LegallyRequired,
                ["documentRevisionId"] = i.DocumentRevisionId?.ToString(), ["documentId"] = i.DocumentRevisionId is null ? null : revision.DocumentId.ToString(),
                ["revisionNo"] = i.DocumentRevisionId is null ? null : revision.RevisionNo, ["documentTitle"] = i.DocumentRevisionId is null ? null : revision.Title,
                // Run 12 R1d (SAF-20-AC1): the procedure's effective date of the pinned revision
                ["effectiveDate"] = ProcedureOf(i, d).Effective?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            };
        }).ToArray());
        var now = clock.UtcNow;
        var ack = new WorkOrderSafetyAck
        {
            Id = Ids.New(), WorkOrderId = w.Id, UserId = actor.ActorId, OccurredAt = timing.Occurred, RecordedAt = now, LateEntry = timing.Late, LateReason = timing.LateReason,
            Snapshot = snapshot.ToJsonString(),
        };
        db.Add(ack);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SignatureEvents.SafetyAcknowledged, SignatureEntityTypes.SafetyAck, ack.Id, null,
            new
            {
                work_order_id = w.Id, number = w.Number, items = d.Items.Count, item_ids = d.Items.Select(i => i.Id).ToArray(),
                document_revision_ids = d.Items.Where(i => i.DocumentRevisionId != null).Select(i => i.DocumentRevisionId).ToArray(), occurred_at = timing.Occurred,
                late_entry = timing.Late,
            }, timing.LateReason, SiteId: w.SiteId), ct);
        log.LogInformation("Work order {WorkOrderId} safety panel acknowledged ({Items} item(s))", w.Id, d.Items.Count);
        return await ViewAsync(w, ct);
    }
}
