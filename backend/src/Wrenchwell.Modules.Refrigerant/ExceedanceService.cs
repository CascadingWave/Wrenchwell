using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using V4 = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantR4Values;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R4 (REF-36, REF-38, REF-40, REF-41; spec 3.1, 3.3, 4.1, 4.6, 5; R3 H1 to H7; RR11, RR12, RR15, RR17; F1398, F1402): the exceedance
/// record and its chain. <see cref="GetOrCreateAsync"/> (the route, a person's confirm of a candidate) and the posting observer share one core:
/// under the key exceedance:&lt;appliance&gt;:&lt;root run&gt; ONE record (write-once source_ref), ONE repair clock started inline with the engine's
/// start key, ONE unassigned repair work order from the pack template with the pre-allocated id, the links, the notice and the audit, all in
/// the caller's transaction; a replay answers the existing ids and writes nothing. Decisions (shutdown variant, the start record's
/// not-applicable, keep and move) and work orders from templates are a person's acts with the verb at the record's site. Every refusal of a
/// non-person is audited refrigerant.exceedance.action_refused in its own unit. Nothing here assigns anyone (D5) or names a number.
/// </summary>
public sealed class ExceedanceService(
    AppDbContext db, RefrigerantAccess access, IActorContext actor, IRefusalAudit refusals, IAuditWriter audit, IAudienceNotifier notices, IKeyedPackRecords keyed,
    IReviewClockStarter starter, ISubjectClocks subjectClocks, IClockCorrections corrections, IClockVariants variants, IPackWorkOrders orders, ApplianceReads appliances,
    ExceedanceContent content, IPackRecordAddenda addenda, IReviewTaskEngine reviews, IClock clock)
{
    public const string EntityName = "Exceedance";
    public const string LimitExceededEvent = "limit_exceeded";
    public const string RecordEntity = "pack_record";
    private const int ReasonMin = 10;
    private const int ReasonMax = 500;
    private const string RunEntity = "calc_run";

    /// <summary>H3: the source key of the exceedance of an appliance's root run.</summary>
    public static string SourceRef(Guid applianceId, Guid rootRunId) => ExceedanceSourceRefs.Of(applianceId, rootRunId);

    // ------------------------------------------------------------------------------------------- person gate

    /// <summary>Spec 10: a non-person (rule, import, sync, API key, AI, system) is refused 403 with one action_refused row in its own unit.</summary>
    internal async Task EnsurePersonAsync(string route, string entityType, Guid entityId, CancellationToken ct)
    {
        if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        await refusals.WriteAsync(new AuditEntry(RefrigerantR4Events.ActionRefused, entityType, entityId, null,
            new { route, actor_kind = actor.ActorKind.ToString(), source = actor.Source, code = RegulatedActorGuard.Code }), ct);
        throw new CodedException(403, RegulatedActorGuard.Code, "Only a person can do this on a regulated refrigerant record.");
    }

    // ------------------------------------------------------------------------------------------- create (spec 3.1, 4.1)

    /// <summary>POST /refrigerant/exceedances: a person creates the record of an exceeding root run, or confirms a candidate task (late discovered).</summary>
    public async Task<ExceedanceCreatedView> GetOrCreateAsync(CreateExceedance req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsurePersonAsync("refrigerant.exceedances.create", RefrigerantEntityTypes.Asset, req.ApplianceId ?? Guid.Empty, ct);
        if (req.ApplianceId is not { } applianceId) throw new ValidationException("applianceId", "Choose the appliance.");
        if (req.RootRunId is not { } rootRunId) throw new ValidationException("rootRunId", "Choose the calculation run.");
        var a = await appliances.VisibleAsync(applianceId, ct);
        await access.EnsureVerbAsync(Actions.Create, a.SiteId, ct);
        if (await keyed.FindAsync(V4.ExceedanceType, SourceRef(a.Id, rootRunId), ct) is { } existing) return await ReplayAsync(existing, ct);
        var run = await HeadRunAsync(a.Id, rootRunId, ct) ?? throw new CodedException(422, RefrigerantR4Codes.RunNotFound, "No calculation run of this appliance has that root.");
        if (State(run) != LeakRateStates.Exceeds) throw new CodedException(422, RefrigerantR4Codes.RunNotExceeds, "The calculation run does not exceed; no exceedance record is made.");
        Guid? confirmClock = null;
        if (req.ConfirmTaskId is { } taskId)
        {
            var task = await db.Set<ReviewTask>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId && t.SiteId == a.SiteId, ct) ?? throw new NotFoundException("Review task");
            if (task.State != "open") throw new CodedException(409, RefrigerantR4Codes.TaskNotOpen, "This confirm task is already decided.");
            var taskRoot = task.SubjectId is { } sid ? await db.Set<CalcRun>().AsNoTracking().Where(r => r.Id == sid).Select(r => (Guid?)r.RootRunId).SingleOrDefaultAsync(ct) : null;
            if (taskRoot != rootRunId) throw new ValidationException("confirmTaskId", "The task is about another calculation run.");
            confirmClock = task.ClockId;
        }

        return await CreateCoreAsync(a.Id, a.SiteId, run, req.ConfirmTaskId is not null, confirmClock, ct);
    }

    /// <summary>The posting observer (spec 4.1): the record of a run this request produced (exceeds, current), in the posting transaction.</summary>
    // Run 14 R7 (REF-72-AC3): a post entered late (late_entry, its reason recorded) starts its clocks flagged late_discovered (written at insert, never changed)
    internal Task<ExceedanceCreatedView> CreateFromPostAsync(Guid applianceId, Guid siteId, CalcRun run, CancellationToken ct, bool lateEntry = false) =>
        CreateCoreAsync(applianceId, siteId, run, lateEntry, null, ct);

    private async Task<ExceedanceCreatedView> CreateCoreAsync(Guid applianceId, Guid siteId, CalcRun run, bool lateDiscovered, Guid? confirmClock, CancellationToken ct)
    {
        var sourceRef = SourceRef(applianceId, run.RootRunId);
        var inputs = LeakRateResultService.Map(run.Inputs);
        var results = LeakRateResultService.Map(run.Results);
        var parameters = LeakRateResultService.Map(await db.Set<CalcParameterSet>().AsNoTracking().Where(s => s.Id == run.ParameterSetId).Select(s => s.Parameters).SingleAsync(ct));
        var tx = Guid.TryParse(inputs.GetValueOrDefault("transaction_id"), out var txId)
            ? await db.Set<RefrigerantTransaction>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == txId, ct)
            : null;
        var zone = tx?.SiteTimeZone ?? await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleAsync(ct);
        var startAt = tx?.OccurredAt ?? run.OccurredAt;
        var exceedanceDate = tx?.ServiceDate ?? SiteDateMath.ToSiteLocalDate(startAt, zone);
        var ruleSet = ExceedanceContent.Prefixed(parameters.GetValueOrDefault("rule_set") ?? inputs.GetValueOrDefault("rule_set") ?? string.Empty);
        var workOrderId = Ids.New();
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["appliance"] = applianceId.ToString("D"), ["calc_run_id"] = run.Id.ToString("D"), ["root_run_id"] = run.RootRunId.ToString("D"), ["transaction_id"] = tx?.Id.ToString("D"),
            ["rate_percent_exact"] = results.GetValueOrDefault("rate_percent_exact"), ["rate_display"] = results.GetValueOrDefault("rate_percent"),
            ["threshold"] = parameters.GetValueOrDefault("limit"), ["exceedance_date"] = Ds(exceedanceDate), ["rule_set"] = ruleSet,
            ["late_discovered"] = lateDiscovered ? "true" : "false", ["shutdown_required"] = "false", ["repair_work_order_id"] = workOrderId.ToString("D"), ["chain_state"] = "open",
        };
        var made = await keyed.GetOrCreateAsync(new KeyedPackRecordRequest(V4.ExceedanceType, siteId, applianceId, "Refrigerant leak-rate exceedance " + Ds(exceedanceDate), fields, sourceRef), ct);
        if (!made.Created) return await ReplayAsync(made.Id, ct);

        var root = await content.ContentAsync(siteId, ct);
        var clockIds = new List<Guid>();
        DateOnly? due = null;
        if (ExceedanceContent.ClockCode(root, ruleSet, "repair") is { } repairCode)
        {
            // a start before the first version in force is refused by the engine (clk_not_effective): the record stands, no clock; the starter traces the refusal
            var tx0 = db.Database.CurrentTransaction;
            var point = "repair_start_" + made.Id.ToString("N");
            if (tx0 is not null) await tx0.CreateSavepointAsync(point, ct);
            Guid? clockId;
            try
            {
                clockId = await starter.StartAsync(new ReviewClockStart(repairCode, RecordEntity, made.Id, siteId, startAt, exceedanceDate, zone,
                    CalcEventCodes.StartRef(run.RootRunId, LimitExceededEvent), run.Id, lateDiscovered), ct);
            }
            catch (CodedException e) when (e.Code == ClockCodes.NotEffective && tx0 is not null)
            {
                await tx0.RollbackToSavepointAsync(point, ct);
                db.ChangeTracker.Clear();
                clockId = null;
            }

            if (clockId is { } k)
            {
                clockIds.Add(k);
                due = await db.Set<WorkOrderClock>().AsNoTracking().Where(c => c.Id == k).Select(c => c.DueLocalDate).SingleOrDefaultAsync(ct);
            }
        }

        var order = await orders.CreateFromTemplateAsync(access.Pack.PackCode, V4.LeakRepairTemplate, applianceId, due, workOrderId, ct);
        await keyed.LinkAsync(made.Id, Run12SafetyValues.LinkWorkOrder, order.Id, V4.RoleRepair, ct);
        await keyed.LinkAsync(made.Id, Run12SafetyValues.LinkAsset, applianceId, "appliance", ct);
        if (confirmClock is { } cc) await subjectClocks.SatisfyAsync(cc, "confirmed", "The possible exceedance was confirmed and its record made", ct);
        await notices.NotifyAudienceAsync(RefrigerantR4Notices.ExceedanceCreated, siteId, new Dictionary<string, string>
        {
            ["subject"] = "A refrigerant leak-rate exceedance was recorded", ["body"] = $"The leak rate of {Ds(exceedanceDate)} exceeds; a repair work order and its clock were opened.",
            ["exceedance_date"] = Ds(exceedanceDate),
        }, RecordEntity, made.Id, $"refrigerant.exceedance.created:{made.Id:N}", null, ct);
        await FailedHandOffAsync(applianceId, siteId, made.Id, run, exceedanceDate, ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR4Events.ExceedanceCreated, PackRecordEntityTypes.Record, made.Id, null,
            new
            {
                source_ref = sourceRef, appliance_id = applianceId, run_id = run.Id, root_run_id = run.RootRunId, rule_set = ruleSet, late_discovered = lateDiscovered,
                work_order_id = order.Id, clock_ids = clockIds, transaction_id = tx?.Id, exceedance_date = Ds(exceedanceDate),
            }, null, SiteId: siteId), ct);
        return new ExceedanceCreatedView(made.Id, order.Id, clockIds, false);
    }

    private async Task<ExceedanceCreatedView> ReplayAsync(Guid recordId, CancellationToken ct)
    {
        var fields = PackFields(await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == recordId).Select(r => r.Fields).SingleAsync(ct));
        var clocks = await ChainClockIdsAsync(recordId, ct);
        _ = Guid.TryParse(fields.GetValueOrDefault("repair_work_order_id"), out var wo);
        return new ExceedanceCreatedView(recordId, wo, clocks, true);
    }

    /// <summary>
    /// Spec 4.6 (RR17; REF-45-AC2): a new exceeding run of the appliance makes an earlier record's outcome failed when it is the first run after
    /// that record's anchor; the hand-off (outcome_failed, the notice) is written once per earlier record, in the posting person's request.
    /// The plan_trigger entry is R5's layout v2: R4 writes the event and the notice (spec 4.6 fallback).
    /// </summary>
    private async Task FailedHandOffAsync(Guid applianceId, Guid siteId, Guid newRecord, CalcRun run, DateOnly exceedanceDate, CancellationToken ct)
    {
        var reads = new ExceedanceOutcomeReads(db, content, clock);
        foreach (var earlier in await reads.RecordsOfApplianceAsync(applianceId, ct))
        {
            if (earlier.Id == newRecord) continue;
            var outcome = await reads.ComputeAsync(earlier, ct);
            if (outcome.State != V4.OutcomeFailed || outcome.NextRunId != run.Id) continue;
            await WriteOutcomeFailedAsync(earlier.Id, siteId, applianceId, newRecord, exceedanceDate, "next_calculation", ct);
        }
    }

    /// <summary>outcome_failed and its notice once per record (the person's outcome entry or the next calculation).</summary>
    internal async Task WriteOutcomeFailedAsync(Guid recordId, Guid siteId, Guid applianceId, Guid? cause, DateOnly triggerDate, string kind, CancellationToken ct)
    {
        var key = recordId.ToString("D");
        if (await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM audit.audit_event WHERE action = {RefrigerantR4Events.OutcomeFailed} AND entity_id = {recordId} LIMIT 1").AnyAsync(ct))
            return;
        await audit.WriteAsync(new AuditEntry(RefrigerantR4Events.OutcomeFailed, PackRecordEntityTypes.Record, recordId, null,
            new { exceedance_id = key, appliance_id = applianceId, cause_exceedance_id = cause, trigger_date = Ds(triggerDate), kind = "continues_to_leak", source = kind, recorded_by = actor.ActorId },
            null, SiteId: siteId), ct);
        await notices.NotifyAudienceAsync(RefrigerantR4Notices.OutcomeFailed, siteId, new Dictionary<string, string>
        {
            ["subject"] = "A refrigerant repair outcome is failed", ["body"] = $"The appliance continues to leak after its repair (from {Ds(triggerDate)}); record the plan trigger.",
        }, RecordEntity, recordId, $"refrigerant.outcome.failed:{recordId:N}", null, ct);
        // Run 14 R5 (spec 3.4, F1334; disclosed change of REF-45-AC2): on a layout with the plan_trigger entry kind (exceedance layout version 2)
        // the failed outcome also writes the trigger entry and starts ref84.plan once by the same key a person's trigger uses (the first wins)
        if (await PlanClocks.LayoutHasKindAsync(db, recordId, RefrigerantR5Values.KindPlanTrigger, ct))
        {
            var fields = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["trigger_kind"] = RefrigerantR5Values.TriggerRepairNotVerified, ["trigger_date"] = Ds(triggerDate), ["note"] = $"Written by the failed outcome ({kind})",
            };
            await keyed.AddEntryAsync(recordId, RefrigerantR5Values.KindPlanTrigger, null, fields, await DbClock.NowAsync(db, ct), null, ct);
            await PlanClocks.StartAsync(db, starter, new RefrigerantR5Support(db, clock), recordId, siteId, triggerDate, ct);
        }
    }

    // ------------------------------------------------------------------------------------------- decisions (spec 3.3, REF-36, REF-40, F1402)

    public async Task<ExceedanceDecisionView> DecideAsync(Guid id, DecideExceedance req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsurePersonAsync("refrigerant.exceedances.decide", PackRecordEntityTypes.Record, id, ct);
        var row = await VisibleRecordAsync(id, ct);
        await access.EnsureVerbAsync(Actions.Approve, row.SiteId, ct);
        var kind = req.DecisionKind?.Trim();
        if (kind is null || !V4.DecisionKinds.Contains(kind)) throw new ValidationException("decisionKind", $"Choose a decision: {string.Join(", ", V4.DecisionKinds)}.");
        var decision = req.Decision?.Trim();
        if (decision is not (V4.DecisionApproved or V4.DecisionRejected)) throw new ValidationException("decision", $"Choose {V4.DecisionApproved} or {V4.DecisionRejected}.");
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length is < ReasonMin or > ReasonMax) throw new ValidationException("reason", $"Say why, in {ReasonMin} to {ReasonMax} characters.");
        var before = await LastDecisionAsync(row.Id, kind, ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {row.Id} FOR UPDATE", ct);
        // REF-40-AC6, REF-36-AC7: a decision of the same pair made by someone else while this one waited is the winner (409 already_decided)
        if (await LastDecisionAsync(row.Id, kind, ct) != before)
            throw new CodedException(409, RefrigerantR4Codes.AlreadyDecided, "Another person decided this at the same moment. Reload to see the decision.");
        var fields = PackFields(row.Fields);
        var chain = await OpenChainClocksAsync(row.Id, ct);
        var touched = new List<Guid>();
        if (decision == V4.DecisionApproved)
        {
            switch (kind)
            {
                case V4.ShutdownRequired or V4.ShutdownNotRequired:
                    touched.AddRange(await ShutdownAsync(row, fields, kind == V4.ShutdownRequired, reason, ct));
                    break;
                case V4.StartRecordNotApplicable:
                    if (chain.All(c => c.ReviewSince is null)) throw NotUnderReview();
                    foreach (var c in chain)
                    {
                        await subjectClocks.CloseNotApplicableAsync(c.Id, reason, ct);
                        touched.Add(c.Id);
                    }

                    await CloseReviewTaskAsync(row.Id, reason, ct);
                    break;
                case V4.StartRecordKeep:
                    if (chain.All(c => c.ReviewSince is null)) throw NotUnderReview();
                    foreach (var c in chain.Where(c => c.ReviewSince is not null))
                        if (await subjectClocks.ClearStartReviewAsync(c.Id, reason, ct)) touched.Add(c.Id);
                    await CloseReviewTaskAsync(row.Id, reason, ct);
                    break;
                case V4.StartRecordMove:
                    touched.AddRange(await MoveStartAsync(row, chain, reason, ct));
                    break;
            }
        }

        var entry = await keyed.AddEntryAsync(row.Id, V4.KindDecision, decision, new Dictionary<string, string?>
        {
            ["decision_kind"] = kind, ["reason"] = reason, ["clock_ids"] = string.Join(",", touched),
        }, clock.UtcNow, null, ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR4Events.DecisionRecorded, PackRecordEntityTypes.Record, row.Id, null,
            new { exceedance_id = row.Id, entry_id = entry, decision_kind = kind, decision, reason, clock_ids = touched, decided_by = actor.ActorId }, reason, SiteId: row.SiteId), ct);
        return new ExceedanceDecisionView(row.Id, entry, kind, decision, touched);
    }

    private static CodedException NotUnderReview() => new(409, RefrigerantR4Codes.AlreadyDecided, "The start record of this chain is not under review.");

    private async Task<string?> LastDecisionAsync(Guid recordId, string kind, CancellationToken ct)
    {
        var group = kind is V4.ShutdownRequired or V4.ShutdownNotRequired ? new[] { V4.ShutdownRequired, V4.ShutdownNotRequired }
            : new[] { V4.StartRecordNotApplicable, V4.StartRecordKeep, V4.StartRecordMove };
        var rows = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == recordId && e.EntryKind == V4.KindDecision).OrderByDescending(e => e.Seq)
            .Select(e => new { e.Id, e.Fields }).ToListAsync(ct);
        return rows.FirstOrDefault(r => group.Contains(PackFields(r.Fields).GetValueOrDefault("decision_kind")))?.Id.ToString();
    }

    /// <summary>REF-40: the shutdown flag and the repair clock's variant (the content variant code of the repair template; pauses kept by the Work service).</summary>
    private async Task<List<Guid>> ShutdownAsync(PackRecord row, Dictionary<string, string?> fields, bool required, string reason, CancellationToken ct)
    {
        var touched = new List<Guid>();
        var root = await content.ContentAsync(row.SiteId, ct);
        var ruleSet = fields.GetValueOrDefault("rule_set") ?? string.Empty;
        var repairCode = ExceedanceContent.ClockCode(root, ruleSet, "repair");
        var variant = repairCode is null ? null : (ExceedanceContent.ClockItem(root, repairCode)?["variants"] as JsonArray ?? []).OfType<JsonObject>().Select(v => (string?)v["code"]).FirstOrDefault();
        var repair = repairCode is null ? null : (await OpenChainClocksAsync(row.Id, ct)).FirstOrDefault(c => c.Code == repairCode);
        if (repair is not null)
        {
            var want = required ? variant : null;
            if (want != repair.Variant)
            {
                await variants.ChangeVariantAsync(repair.Id, new ChangeClockVariant(want, reason), ct);
                touched.Add(repair.Id);
            }
        }

        await keyed.SetFieldAsync(row.Id, V4.ShutdownRequired, required ? "true" : "false", reason, ct);
        return touched;
    }

    /// <summary>
    /// F1398 / F1402 (REF-36-AC1): a person's start_record_move applies the restated start the restatement job proposed: every open clock of
    /// the chain that starts on the restated old date (R4-4, FX2-1) is corrected (kind start_record, cause restatement:&lt;row&gt;, corrected_by the person), the flag cleared, the record field kept
    /// with one calc_recompute addendum, the review task closed and ref_clock_start_corrected told. Nothing proposed: 409 already_decided.
    /// </summary>
    private async Task<List<Guid>> MoveStartAsync(PackRecord row, List<ChainClock> chain, string reason, CancellationToken ct)
    {
        var proposal = await ExceedanceRestatements.PendingMoveAsync(db, row.Id, ct);
        if (proposal is null || chain.All(c => c.ReviewSince is null)) throw NotUnderReview();
        var touched = new List<Guid>();
        var appliance = row.AssetId;
        var latest = await db.Set<RefrigerantRestatement>().AsNoTracking().Where(x => x.ApplianceAssetId == appliance).OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct) ?? proposal.RestatementId;
        var cause = ExceedanceRestatements.Cause(latest);
        // Run 14 R4 review fix R4-4: only the chain clocks that start on the date being restated move (a later clock of the chain, such as the
        // follow-up window from a held initial test, keeps its own start); a clock already on the new date is not corrected again.
        // Fix delta FX2-1: the date being restated is the proposal's old date (the start the previous move left), not the record's write-once
        // exceedance_date, so a second restatement moves the clocks the first one moved. When the dates differ and no clock of the chain is on
        // either date, nothing would move: 409 no_clock_moved, and the flags and the review task stay as they are (the unit rolls back).
        // Every flagged clock has its review cleared by an applied decision.
        var from = proposal.OldDate ?? ExceedanceOutcomeReads.Date(PackFields(row.Fields).GetValueOrDefault("exceedance_date"));
        var moving = chain.Where(c => c.Start is { } s0 && s0 == from && s0 != proposal.NewDate).Select(c => c.Id).ToHashSet();
        if (moving.Count == 0 && from != proposal.NewDate && !chain.Any(c => c.Start == proposal.NewDate))
            throw new CodedException(409, RefrigerantR4Codes.NoClockMoved,
                $"No clock of this chain starts on {(from is { } f ? Ds(f) : "the restated date")}; the start was not moved and the review stays open.");
        foreach (var c in chain)
        {
            var move = moving.Contains(c.Id);
            if (move) await corrections.CorrectSubjectClockAsync(c.Id, new CorrectSubjectClock(proposal.NewDate, reason, cause, ClockCorrectionKinds.StartRecord), ct);
            if (c.ReviewSince is not null) await subjectClocks.ClearStartReviewAsync(c.Id, reason, ct);
            if (move || c.ReviewSince is not null) touched.Add(c.Id);
        }

        await addenda.AddRecomputeAddendumAsync(row.Id, proposal.OldRunId, proposal.NewRunId, reason, ct);
        await CloseReviewTaskAsync(row.Id, reason, ct);
        await notices.NotifyAudienceAsync(RefrigerantR4Notices.StartCorrected, row.SiteId, new Dictionary<string, string>
        {
            ["subject"] = "The start of a refrigerant repair clock was corrected", ["body"] = $"The repair clock now starts on {Ds(proposal.NewDate)} after a restated calculation.",
        }, RecordEntity, row.Id, $"refrigerant.start_corrected:{row.Id:N}:{proposal.RestatementId:N}", null, ct);
        return touched;
    }

    /// <summary>The open restatement review task of the record (the confirm template on the record) is completed with the decision.</summary>
    private async Task CloseReviewTaskAsync(Guid recordId, string reason, CancellationToken ct)
    {
        var tasks = await (from t in db.Set<ReviewTask>().AsNoTracking()
                           join tp in db.Set<ReviewTaskTemplate>().AsNoTracking() on t.TemplateId equals tp.Id
                           where tp.Code == V4.ConfirmTemplate && t.SubjectId == recordId && t.State == "open"
                           select new { t.Id, t.ClockId }).ToListAsync(ct);
        foreach (var t in tasks)
        {
            if (t.ClockId is { } k) await subjectClocks.SatisfyAsync(k, "decided", reason, ct);
            else await reviews.CompleteFromRecordAsync(t.Id, "decided", clock.UtcNow, ct);
        }
    }

    // ------------------------------------------------------------------------------------------- work orders from templates (REF-41)

    public async Task<ExceedanceWorkOrderView> CreateWorkOrderAsync(Guid id, CreateExceedanceWorkOrder req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsurePersonAsync("refrigerant.exceedances.work_orders", PackRecordEntityTypes.Record, id, ct);
        var row = await VisibleRecordAsync(id, ct);
        await access.EnsureVerbAsync(Actions.Create, row.SiteId, ct);
        var code = req.TemplateCode?.Trim();
        if (code is null || !V4.TemplateRoles.TryGetValue(code, out var role) || !await orders.TemplateExistsAsync(access.Pack.PackCode, code, ct))
            throw new CodedException(422, RefrigerantR4Codes.TemplateNotInPack, "Choose a work order template of the pack.", new Dictionary<string, object?> { ["field"] = "templateCode" });
        var fields = PackFields(row.Fields);
        if (!Guid.TryParse(fields.GetValueOrDefault("appliance"), out var appliance)) throw new NotFoundException(EntityName);
        var workOrderId = req.Id ?? Ids.New();
        var exists = req.Id is not null && await db.Set<WorkOrder>().AsNoTracking().AnyAsync(w => w.Id == workOrderId, ct);
        // Run 14 R4 review fix R4-1: an existing order supplied as id replays only when it is already linked (open) to THIS record; any other
        // existing id (another record, appliance or site) answers like an unknown order: 404, nothing linked
        if (exists && !await db.Set<PackRecordLink>().AsNoTracking()
                .AnyAsync(l => l.PackRecordId == row.Id && l.LinkKind == Run12SafetyValues.LinkWorkOrder && l.TargetId == workOrderId && l.EndedAt == null, ct))
            throw new NotFoundException("Work order");
        if (!exists)
        {
            // REF-41-AC6: an open order of the same template and role on the record is the one to use (409 open_duplicate naming it)
            var open = await (from l in db.Set<PackRecordLink>().AsNoTracking()
                              join w in db.Set<WorkOrder>().AsNoTracking() on l.TargetId equals w.Id
                              join t in db.Set<WorkOrderTemplate>().AsNoTracking() on w.WorkOrderTemplateId equals t.Id
                              where l.PackRecordId == row.Id && l.LinkKind == Run12SafetyValues.LinkWorkOrder && l.EndedAt == null && l.Role == role && t.PackItemCode == code
                                    && w.Status != "completed" && w.Status != "closed" && w.Status != "cancelled"
                              select w.Id).FirstOrDefaultAsync(ct);
            if (open != Guid.Empty && role != V4.RoleRepair)
                throw new CodedException(409, RefrigerantR4Codes.OpenDuplicate, $"An open work order {open:D} of this template is already on the record.",
                    new Dictionary<string, object?> { ["workOrderId"] = open });
        }

        var repair = (await OpenChainClocksAsync(row.Id, ct)).FirstOrDefault(c => c.Due is not null && c.Code.EndsWith(".repair", StringComparison.Ordinal));
        var order = await orders.CreateFromTemplateAsync(access.Pack.PackCode, code, appliance, repair?.Due, workOrderId, ct);
        await keyed.LinkAsync(row.Id, Run12SafetyValues.LinkWorkOrder, order.Id, role, ct);
        return new ExceedanceWorkOrderView(order.Id, order.Id, order.Number, code, role, order.Replayed);
    }

    // ------------------------------------------------------------------------------------------- confirm tasks (REF-36 case b)

    public async Task<IReadOnlyList<ConfirmTaskRow>> ConfirmTasksAsync(CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        var q = from t in db.Set<ReviewTask>().AsNoTracking()
                join tp in db.Set<ReviewTaskTemplate>().AsNoTracking() on t.TemplateId equals tp.Id
                join r in db.Set<CalcRun>().AsNoTracking() on t.SubjectId equals r.Id
                where tp.Code == V4.ConfirmTemplate && t.State == "open" && t.SubjectKind == RunEntity
                select new { t.Id, t.SiteId, Run = r.Id, r.RootRunId, r.SeriesKey, r.Inputs, t.CreatedAt };
        if (sites is not null) q = q.Where(x => sites.Contains(x.SiteId));
        var rows = await q.OrderBy(x => x.CreatedAt).Take(500).ToListAsync(ct);
        var list = new List<ConfirmTaskRow>();
        var packOn = new Dictionary<Guid, bool>();
        foreach (var x in rows)
        {
            // Run 14 R7 review H1: only tasks at sites where the pack is on (EnsureVisibleAsync)
            if (!packOn.TryGetValue(x.SiteId, out var isOn)) packOn[x.SiteId] = isOn = await access.PackActiveAsync(x.SiteId, ct);
            if (!isOn) continue;
            if (x.SeriesKey is null || !Guid.TryParse(x.SeriesKey["appliance:".Length..], out var a)) continue;
            var name = await db.Set<Asset>().AsNoTracking().Where(s => s.Id == a).Select(s => s.Tag + " " + s.Name).SingleOrDefaultAsync(ct) ?? string.Empty;
            var on = LeakRateResultService.Map(x.Inputs).GetValueOrDefault("addition_date");
            list.Add(new ConfirmTaskRow(x.Id, a, name, x.Run, x.RootRunId, x.SiteId, on,
                $"A recalculation found that the result of {on} now exceeds. Confirm to record the exceedance (late discovered) or dismiss with a reason.", x.CreatedAt));
        }

        return list;
    }

    public async Task<ConfirmTaskRow> DismissConfirmTaskAsync(Guid taskId, DismissConfirmTask req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsurePersonAsync("refrigerant.confirm_tasks.dismiss", "review_task", taskId, ct);
        var row = (await ConfirmTaskOrNullAsync(taskId, ct)) ?? throw new NotFoundException("Confirm task");
        await access.EnsureVerbAsync(Actions.Approve, row.SiteId, ct);
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length is < ReasonMin or > ReasonMax) throw new ValidationException("reason", $"Say why, in {ReasonMin} to {ReasonMax} characters.");
        var task = await db.Set<ReviewTask>().AsNoTracking().SingleAsync(t => t.Id == taskId, ct);
        if (task.State != "open" || task.ClockId is not { } clockId) throw new CodedException(409, RefrigerantR4Codes.TaskNotOpen, "This confirm task is already decided.");
        await subjectClocks.CloseAsync(clockId, "not_applicable", reason, ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR4Events.ConfirmDismissed, "review_task", taskId, null,
            new { task_id = taskId, appliance_id = row.ApplianceId, run_id = row.RunId, root_run_id = row.RootRunId, reason, decided_by = actor.ActorId }, reason, SiteId: row.SiteId), ct);
        return row;
    }

    private async Task<ConfirmTaskRow?> ConfirmTaskOrNullAsync(Guid taskId, CancellationToken ct)
    {
        var x = await (from t in db.Set<ReviewTask>().AsNoTracking()
                       join tp in db.Set<ReviewTaskTemplate>().AsNoTracking() on t.TemplateId equals tp.Id
                       join r in db.Set<CalcRun>().AsNoTracking() on t.SubjectId equals r.Id
                       where t.Id == taskId && tp.Code == V4.ConfirmTemplate && t.SubjectKind == RunEntity
                       select new { t.Id, t.SiteId, Run = r.Id, r.RootRunId, r.SeriesKey, t.CreatedAt }).SingleOrDefaultAsync(ct);
        // Run 14 R7 review H1: refrigerant.view at the site AND the pack on there (EnsureVisibleAsync), else the unknown task
        if (x is null || !await access.HasAsync(Actions.View, x.SiteId, ct) || !await access.PackActiveAsync(x.SiteId, ct) || x.SeriesKey is null
            || !Guid.TryParse(x.SeriesKey["appliance:".Length..], out var a)) return null;
        return new ConfirmTaskRow(x.Id, a, string.Empty, x.Run, x.RootRunId, x.SiteId, null, string.Empty, x.CreatedAt);
    }

    // ------------------------------------------------------------------------------------------- support

    /// <summary>The exceedance record visible to the caller (refrigerant.view at its site, pack on); otherwise the unknown-id 404.</summary>
    internal async Task<PackRecord> VisibleRecordAsync(Guid id, CancellationToken ct)
    {
        var row = await (from r in db.Set<PackRecord>().AsNoTracking()
                         join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                         where r.Id == id && t.Code == V4.ExceedanceType
                         select r).SingleOrDefaultAsync(ct) ?? throw new NotFoundException(EntityName);
        await access.EnsureVisibleAsync(row.SiteId, EntityName, ct);
        return row;
    }

    internal sealed record ChainClock(Guid Id, string Code, string Status, DateOnly? Start, DateOnly? Due, string? Variant, DateTimeOffset? ReviewSince);

    /// <summary>The open (not terminal) review-task clocks whose task subject is the record (the confirm window left out).</summary>
    internal async Task<List<ChainClock>> OpenChainClocksAsync(Guid recordId, CancellationToken ct) =>
        await (from t in db.Set<ReviewTask>().AsNoTracking()
               join k in db.Set<WorkOrderClock>().AsNoTracking() on t.ClockId equals k.Id
               join tp in db.Set<ClockTemplate>().AsNoTracking() on k.ClockTemplateId equals tp.Id
               where t.SubjectId == recordId && tp.Code != V4.ConfirmClock && k.DeadlineStatus != "satisfied" && k.DeadlineStatus != "closed" && k.DeadlineStatus != "cancelled"
               orderby k.CreatedAt
               select new ChainClock(k.Id, tp.Code, k.DeadlineStatus ?? "running", k.StartLocalDate, k.DueLocalDate, k.Variant, k.StartRecordReviewSince)).ToListAsync(ct);

    internal async Task<List<Guid>> ChainClockIdsAsync(Guid recordId, CancellationToken ct) =>
        await db.Set<ReviewTask>().AsNoTracking().Where(t => t.SubjectId == recordId && t.ClockId != null).OrderBy(t => t.CreatedAt).Select(t => t.ClockId!.Value).ToListAsync(ct);

    /// <summary>The current (not superseded) official run of the appliance series with the root.</summary>
    internal async Task<CalcRun?> HeadRunAsync(Guid applianceId, Guid rootRunId, CancellationToken ct)
    {
        var series = LeakRateObserver.SeriesKey(applianceId);
        return await db.Set<CalcRun>().AsNoTracking()
            .Where(r => r.RootRunId == rootRunId && r.SeriesKey == series && LeakRateCalculations.Official.Contains(r.CalculationName)
                        && !db.Set<CalcRun>().Any(s => s.SupersedesRunId == r.Id))
            .OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(ct);
    }

    internal static string State(CalcRun run) => LeakRateResultService.Map(run.Results).GetValueOrDefault("state") ?? LeakRateStates.Unknown;

    internal static Dictionary<string, string?> PackFields(string json)
    {
        var d = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (JsonNode.Parse(json) is not JsonObject o) return d;
        foreach (var (k, v) in o) d[k] = v is JsonValue jv ? (jv.TryGetValue<string>(out var s) ? s : jv.ToJsonString()) : v?.ToJsonString();
        return d;
    }

    internal static string Ds(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
