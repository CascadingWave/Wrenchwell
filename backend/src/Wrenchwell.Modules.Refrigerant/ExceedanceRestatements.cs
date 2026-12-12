using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using V4 = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantR4Values;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R4 (REF-36; spec 4.2 decision table; F1398, F1402): what a restated result means for the exceedance of its root. The job never moves
/// a regulated date: case (a) (the same exceedance, its date moved) proposes the move to a person (ProposeMove), or only flags it when a recorded
/// extension or an open pause exists (FlagForReview); case (c) (no longer exceeds) flags for a person's not-applicable decision; an exceedance
/// found where none was is a candidate (R3 H5) for the candidate job; the same date is an addendum the person's decision writes.
/// </summary>
public static class ExceedanceRestatement
{
    public const string AddendumOnly = "addendum_only";
    public const string ProposeMove = "propose_move";
    public const string FlagForReview = "flag_for_review";
    public const string FlagNotApplicable = "flag_not_applicable";
    public const string Candidate = "candidate";
    public const string None = "none";

    public static string Decide(string oldState, string newState, bool sameDate, bool recordExists, bool recordedExtensionOrPause)
    {
        var oldExceeds = oldState == LeakRateStates.Exceeds;
        var newExceeds = newState == LeakRateStates.Exceeds;
        if (oldExceeds && recordExists)
        {
            if (!newExceeds) return FlagNotApplicable;
            if (sameDate) return AddendumOnly;
            return recordedExtensionOrPause ? FlagForReview : ProposeMove;
        }

        if (!oldExceeds && newExceeds) return recordExists ? None : Candidate;
        return None;
    }
}

/// <summary>The restated start a person's start_record_move applies (from the job's start_record_changed row).</summary>
public sealed record StartRecordProposal(Guid RestatementId, Guid OldRunId, Guid NewRunId, DateOnly NewDate, string Case, DateOnly? OldDate = null);

/// <summary>
/// Run 14 R4 (REF-36, spec 4.2): the per-organization restatement and candidate sweeps, run by the Worker as the system job in one unit each
/// (Hosting ExceedanceRestatementJob, ExceedanceCandidateJob). Idempotent: a restatement row is handled once (its start_record_changed row), a
/// candidate's confirm task once (its start key candidate:&lt;root&gt;); two workers are serialized by an advisory lock of the organization. The
/// sweeps never create an exceedance record, never close, move or delete a clock and never cancel a work order (F1352, F1398).
/// </summary>
public sealed class ExceedanceRestatements(AppDbContext db, IAuditWriter audit, IAudienceNotifier notices, IKeyedPackRecords keyed, IReviewClockStarter starter,
    ISubjectClocks subjectClocks, IReviewTaskEngine reviews, IClock clock)
{
    private const int MaxRows = 500;
    private const string CausePrefix = "restatement:";
    private const string CandidatePrefix = "candidate:";

    public static string Cause(Guid restatementId) => CausePrefix + restatementId.ToString("D");

    public async Task<int> SweepRestatementsAsync(CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"refrigerant.restatement:" + orgId.ToString("N")}, 0))", ct);
        var handled = 0;
        // Run 14 R4 review fix R4-2: keyset pages of (created_at, id) over the rows with no start_record_changed row yet, until the last page,
        // so rows the sweep skips (no action, a closed chain) never starve a later actionable row
        (DateTimeOffset At, Guid Id)? after = null;
        while (true)
        {
            var rows = await UnhandledPageAsync(after, ct);
            if (rows.Count == 0) break;
            after = (rows[^1].CreatedAt, rows[^1].Id);
            foreach (var r in rows)
            {
                var key = r.Id.ToString("D");
                if (await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM audit.audit_event WHERE action = {RefrigerantR4Events.StartRecordChanged} AND new_value ->> 'restatement_id' = {key} LIMIT 1")
                        .AnyAsync(ct)) continue;
                var oldRun = await db.Set<CalcRun>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.OldRunId, ct);
                var newRun = await db.Set<CalcRun>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.NewRunId, ct);
                if (oldRun is null || newRun is null)
                {
                    await MarkSweptAsync(r, SweepRestatement, "runs_missing", ct);
                    continue;
                }

                // fix delta FX2-1: after a correction the corrected addition's run is its own root, so the record (write-once source_ref of the
                // original root) is also found through the correction lineage of the old run's transaction
                var record = await keyed.FindAsync(V4.ExceedanceType, ExceedanceService.SourceRef(r.ApplianceAssetId, oldRun.RootRunId), ct)
                             ?? await LineageRecordAsync(r.ApplianceAssetId, oldRun, ct);
                var oldDate = LeakRateResultService.Map(oldRun.Inputs).GetValueOrDefault("addition_date") ?? ExceedanceService.Ds(oldRun.AsOfDate);
                (newRun, var newState) = await EffectiveAsync(oldRun, newRun, r.NewState, ct);
                var newDate = LeakRateResultService.Map(newRun.Inputs).GetValueOrDefault("addition_date") ?? ExceedanceService.Ds(newRun.AsOfDate);
                List<ExceedanceService.ChainClock> chain = [];
                var held = false;
                if (record is { } rec)
                {
                    chain = await OpenChainAsync(rec, ct);
                    var ids = chain.Select(c => c.Id).ToArray();
                    held = chain.Any(c => c.Status == "paused")
                           || (ids.Length > 0 && await db.Set<WorkOrderClockExtension>().AsNoTracking().AnyAsync(e => ids.Contains(e.ClockId) && e.Status == Run14RefrigerantR4Values.ExtensionRecorded, ct));
                }

                var action = ExceedanceRestatement.Decide(r.OldState, newState, oldDate == newDate, record is not null, held);
                if (record is not { } recordId || action is not (ExceedanceRestatement.ProposeMove or ExceedanceRestatement.FlagForReview or ExceedanceRestatement.FlagNotApplicable))
                {
                    await MarkSweptAsync(r, SweepRestatement, record is null ? "no_record:" + action : action, ct);
                    continue;
                }

                var row = await db.Set<PackRecord>().AsNoTracking().SingleAsync(x => x.Id == recordId, ct);
                if (ExceedanceService.PackFields(row.Fields).GetValueOrDefault("chain_state") != "open")
                {
                    await MarkSweptAsync(r, SweepRestatement, "chain_not_open", ct);
                    continue;
                }
                var caseCode = action == ExceedanceRestatement.FlagNotApplicable ? "c" : "a";
                foreach (var c in chain) await subjectClocks.FlagStartReviewAsync(c.Id, Cause(r.Id), ct);
                // one task for the roles, no due clock (F1398: the review is a person's decision; no clock row is added to the chain)
                await reviews.CreateRoleTaskAsync(V4.ConfirmTemplate, ExceedanceService.RecordEntity, recordId, row.SiteId, RefrigerantR4Events.StartRecordChanged, r.Id, ct);
                await notices.NotifyAudienceAsync(RefrigerantR4Notices.UnderReview, row.SiteId, new Dictionary<string, string>
                {
                    ["subject"] = "A refrigerant repair clock start is under review",
                    ["body"] = caseCode == "a"
                        ? $"A recalculation moved the exceedance date from {oldDate} to {newDate}; a person decides whether the clock start moves."
                        : $"A recalculation shows the result of {oldDate} no longer exceeds; a person decides whether the clocks are not applicable.",
                }, ExceedanceService.RecordEntity, recordId, $"refrigerant.under_review:{r.Id:N}", null, ct);
                await audit.WriteAsync(new AuditEntry(RefrigerantR4Events.StartRecordChanged, PackRecordEntityTypes.Record, recordId, null,
                    new Dictionary<string, object?>
                    {
                        ["case"] = caseCode, ["moved"] = false, ["action"] = action, ["restatement_id"] = key, ["exceedance_id"] = recordId, ["old_run_id"] = r.OldRunId,
                        ["new_run_id"] = newRun.Id, ["restated_run_id"] = r.NewRunId, ["old_state"] = r.OldState, ["new_state"] = newState, ["old_date"] = oldDate, ["new_date"] = newDate,
                        ["clock_ids"] = chain.Select(c => c.Id).ToArray(),
                    }, null, SiteId: row.SiteId), ct);
                handled++;
            }

            if (rows.Count < MaxRows) break;
        }

        return handled;
    }

    private const string SweepRestatement = "restatement";
    private const string SweepCandidate = "candidate";
    private const int LineageMax = 64; // a loop bound only (not a source number: 50 is a regulated threshold the source scan forbids in code)

    /// <summary>
    /// Fix delta FX2-3: a restatement row a sweep evaluated without acting on it is marked once (refrigerant.exceedance.restatement_swept, the
    /// sweep and the outcome), so the next cycle's page query leaves it out. Every outcome marked is final for that row: its runs, states and
    /// dates do not change, and a record or confirm task that exists stays.
    /// </summary>
    private Task MarkSweptAsync(RefrigerantRestatement r, string sweep, string outcome, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(RefrigerantR4Events.RestatementSwept, "refrigerant_restatement", r.Id, null,
            new Dictionary<string, object?> { ["restatement_id"] = r.Id.ToString("D"), ["sweep"] = sweep, ["outcome"] = outcome, ["appliance_id"] = r.ApplianceAssetId },
            null, SiteId: r.SiteId), ct);

    /// <summary>
    /// Fix delta FX2-1: the exceedance record of the appliance whose transaction_id field names the old run's transaction or a transaction it
    /// corrects (CorrectsId, back to the original addition); the record's write-once source_ref is never rewritten. Null when none.
    /// </summary>
    private async Task<Guid?> LineageRecordAsync(Guid appliance, CalcRun oldRun, CancellationToken ct)
    {
        if (!Guid.TryParse(LeakRateResultService.Map(oldRun.Inputs).GetValueOrDefault("transaction_id"), out var tx)) return null;
        var lineage = new HashSet<string>(StringComparer.Ordinal);
        Guid? at = tx;
        while (at is { } cur && lineage.Count < LineageMax && lineage.Add(cur.ToString("D")))
            at = await db.Set<RefrigerantTransaction>().AsNoTracking().Where(t => t.Id == cur).Select(t => t.CorrectsId).SingleOrDefaultAsync(ct);
        var prefix = "exceedance:" + appliance.ToString("D") + ":";
        var records = await db.Set<PackRecord>().AsNoTracking().Where(p => p.AssetId == appliance && p.SourceRef != null && p.SourceRef.StartsWith(prefix))
            .OrderBy(p => p.CreatedAt).Select(p => new { p.Id, p.Fields }).ToListAsync(ct);
        return records.Where(p => lineage.Contains(ExceedanceService.PackFields(p.Fields).GetValueOrDefault("transaction_id") ?? string.Empty)).Select(p => (Guid?)p.Id).FirstOrDefault();
    }

    /// <summary>R4-2: one keyset page (created_at, id) of the restatement rows the sweep has not handled (no start_record_changed row names them).</summary>
    private Task<List<RefrigerantRestatement>> UnhandledPageAsync((DateTimeOffset At, Guid Id)? after, CancellationToken ct)
    {
        var action = RefrigerantR4Events.StartRecordChanged;
        var swept = RefrigerantR4Events.RestatementSwept;
        var q = after is { } a
            ? db.Set<RefrigerantRestatement>().FromSqlInterpolated($"""
                SELECT r.* FROM app.refrigerant_restatement r
                WHERE (r.created_at, r.id) > ({a.At}, {a.Id})
                  AND NOT EXISTS (SELECT 1 FROM audit.audit_event e WHERE e.new_value ->> 'restatement_id' = r.id::text
                                  AND (e.action = {action} OR (e.action = {swept} AND e.new_value ->> 'sweep' = {SweepRestatement})))
                ORDER BY r.created_at, r.id LIMIT {MaxRows}
                """)
            : db.Set<RefrigerantRestatement>().FromSqlInterpolated($"""
                SELECT r.* FROM app.refrigerant_restatement r
                WHERE NOT EXISTS (SELECT 1 FROM audit.audit_event e WHERE e.new_value ->> 'restatement_id' = r.id::text
                                  AND (e.action = {action} OR (e.action = {swept} AND e.new_value ->> 'sweep' = {SweepRestatement})))
                ORDER BY r.created_at, r.id LIMIT {MaxRows}
                """);
        return q.AsNoTracking().OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(ct);
    }

    /// <summary>
    /// Case (b) (REF-36-AC2; R3 H5; RR11): each refrigerant.exceedance.candidate_found row without a record becomes ONE confirm task
    /// (ref.exceedance_confirm on the new run, start key candidate:&lt;root&gt;), audited confirm_task_opened and told to the audience.
    /// </summary>
    public async Task<int> SweepCandidatesAsync(CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"refrigerant.candidate:" + orgId.ToString("N")}, 0))", ct);
        var opened = 0;
        // Run 14 R4 review fix R4-2: keyset pages by seq until the last page (a skipped row never starves a later one)
        long afterSeq = long.MinValue;
        while (true)
        {
            var rows = await db.Set<AuditEvent>().AsNoTracking().Where(a => a.Action == RefrigerantR3Events.CandidateFound && a.Seq > afterSeq).OrderBy(a => a.Seq).Take(MaxRows)
                .Select(a => new { a.Id, a.Seq, a.NewValue, a.SiteId }).ToListAsync(ct);
            if (rows.Count == 0) break;
            afterSeq = rows[^1].Seq;
            foreach (var r in rows)
            {
                var p = string.IsNullOrEmpty(r.NewValue) ? [] : LeakRateResultService.Map(r.NewValue);
                if (!Guid.TryParse(p.GetValueOrDefault("appliance_id"), out var appliance) || !Guid.TryParse(p.GetValueOrDefault("run_id"), out var run)
                    || !Guid.TryParse(p.GetValueOrDefault("root_run_id"), out var root) || r.SiteId is not { } site) continue;
                if (await keyed.FindAsync(V4.ExceedanceType, ExceedanceService.SourceRef(appliance, root), ct) is not null) continue;
                if (await OpenConfirmAsync(appliance, run, root, site, p.GetValueOrDefault("occurred_on"), r.Id, ct)) opened++;
            }

            if (rows.Count < MaxRows) break;
        }

        (DateTimeOffset At, Guid Id)? after = null;
        while (true)
        {
            var page = await NotExceedingPageAsync(after, ct);
            if (page.Count == 0) break;
            after = (page[^1].CreatedAt, page[^1].Id);
            foreach (var r in page)
            {
                if (r.OldState == LeakRateStates.Exceeds) continue;
                var oldRun = await db.Set<CalcRun>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.OldRunId, ct);
                var newRun = await db.Set<CalcRun>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.NewRunId, ct);
                // fix delta FX2-3: a definitive outcome is marked once (runs missing, no new exceedance, the record exists, the task opened); a
                // confirm task that could not open (the clock refused) is evaluated again next cycle
                if (oldRun is null || newRun is null)
                {
                    await MarkSweptAsync(r, SweepCandidate, "runs_missing", ct);
                    continue;
                }

                var (run, state) = await EffectiveAsync(oldRun, newRun, r.NewState, ct);
                if (state != LeakRateStates.Exceeds || run.Id == r.NewRunId) // a pair that exceeds itself is R3's candidate_found row (above)
                {
                    await MarkSweptAsync(r, SweepCandidate, "no_candidate", ct);
                    continue;
                }

                if (await keyed.FindAsync(V4.ExceedanceType, ExceedanceService.SourceRef(r.ApplianceAssetId, run.RootRunId), ct) is not null)
                {
                    await MarkSweptAsync(r, SweepCandidate, "record_exists", ct);
                    continue;
                }

                if (await OpenConfirmAsync(r.ApplianceAssetId, run.Id, run.RootRunId, r.SiteId, LeakRateResultService.Map(run.Inputs).GetValueOrDefault("addition_date"), r.Id, ct))
                {
                    opened++;
                    await MarkSweptAsync(r, SweepCandidate, "confirm_opened", ct);
                }
            }

            if (page.Count < MaxRows) break;
        }

        return opened;
    }

    /// <summary>R4-2: one keyset page (created_at, id) of the restatement rows whose old result did not exceed (the candidate half).</summary>
    private Task<List<RefrigerantRestatement>> NotExceedingPageAsync((DateTimeOffset At, Guid Id)? after, CancellationToken ct)
    {
        var exceeds = LeakRateStates.Exceeds;
        var swept = RefrigerantR4Events.RestatementSwept;
        var q = after is { } a
            ? db.Set<RefrigerantRestatement>().FromSqlInterpolated($"""
                SELECT r.* FROM app.refrigerant_restatement r WHERE (r.created_at, r.id) > ({a.At}, {a.Id}) AND r.old_state <> {exceeds}
                  AND NOT EXISTS (SELECT 1 FROM audit.audit_event e WHERE e.action = {swept} AND e.new_value ->> 'restatement_id' = r.id::text AND e.new_value ->> 'sweep' = {SweepCandidate})
                ORDER BY r.created_at, r.id LIMIT {MaxRows}
                """)
            : db.Set<RefrigerantRestatement>().FromSqlInterpolated($"""
                SELECT r.* FROM app.refrigerant_restatement r WHERE r.old_state <> {exceeds}
                  AND NOT EXISTS (SELECT 1 FROM audit.audit_event e WHERE e.action = {swept} AND e.new_value ->> 'restatement_id' = r.id::text AND e.new_value ->> 'sweep' = {SweepCandidate})
                ORDER BY r.created_at, r.id LIMIT {MaxRows}
                """);
        return q.AsNoTracking().OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(ct);
    }

    /// <summary>One confirm task per root (start key candidate:&lt;root&gt;; subject the run), its notice and confirm_task_opened; false when it already exists.</summary>
    private async Task<bool> OpenConfirmAsync(Guid appliance, Guid run, Guid root, Guid site, string? occurredOn, Guid cause, CancellationToken ct)
    {
        var key = CandidatePrefix + root.ToString("D");
        if (await db.Set<ReviewTask>().AsNoTracking().AnyAsync(t => t.SourceEventRef == key, ct)) return false;
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == site).Select(s => s.TimeZone).SingleAsync(ct);
        var now = clock.UtcNow;
        var clockId = await starter.StartAsync(new ReviewClockStart(V4.ConfirmClock, "calc_run", run, site, now, SiteDateMath.ToSiteLocalDate(now, zone), zone, key, run, false, null,
            null, RefrigerantR3Events.CandidateFound, cause), ct);
        if (clockId is null) return false;
        var task = await db.Set<ReviewTask>().AsNoTracking().Where(t => t.ClockId == clockId).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        await notices.NotifyAudienceAsync(RefrigerantR4Notices.ConfirmExceedance, site, new Dictionary<string, string>
        {
            ["subject"] = "Confirm or dismiss a possible refrigerant exceedance",
            ["body"] = $"A recalculation found that the result of {occurredOn} now exceeds. A person confirms it or dismisses it with a reason.",
        }, "review_task", task, $"refrigerant.confirm:{root:N}", null, ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR4Events.ConfirmTaskOpened, "review_task", task ?? Guid.Empty, null,
            new { task_id = task, appliance_id = appliance, run_id = run, root_run_id = root, cause_id = cause, source_ref = ExceedanceService.SourceRef(appliance, root) }, null, SiteId: site), ct);
        return true;
    }

    /// <summary>
    /// The restated result that stands for the old run: a correction voids the original's run and posts the corrected addition as its own entry
    /// (R2 reversal and new entry), so the corrected transaction's current run is the new result of the restatement.
    /// </summary>
    private async Task<(CalcRun Run, string State)> EffectiveAsync(CalcRun oldRun, CalcRun newRun, string newState, CancellationToken ct)
    {
        if (LeakRateResultService.Map(newRun.Inputs).GetValueOrDefault("voided") != "true" || !Guid.TryParse(LeakRateResultService.Map(oldRun.Inputs).GetValueOrDefault("transaction_id"), out var oldTx))
            return (newRun, newState);
        var corrected = await db.Set<RefrigerantTransaction>().AsNoTracking().Where(t => t.CorrectsId == oldTx).OrderByDescending(t => t.CreatedAt).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        if (corrected is not { } c) return (newRun, newState);
        var key = c.ToString("D");
        var runs = await db.Set<CalcRun>().AsNoTracking()
            .Where(x => x.SeriesKey == newRun.SeriesKey && LeakRateCalculations.Official.Contains(x.CalculationName) && !db.Set<CalcRun>().Any(s => s.SupersedesRunId == x.Id))
            .OrderByDescending(x => x.CreatedAt).ToListAsync(ct);
        var head = runs.FirstOrDefault(x => LeakRateResultService.Map(x.Inputs).GetValueOrDefault("transaction_id") == key);
        return head is null ? (newRun, newState) : (head, ExceedanceService.State(head));
    }

    /// <summary>The case (a) proposal of the record's latest start_record_changed row, or null.</summary>
    public static async Task<StartRecordProposal?> PendingMoveAsync(AppDbContext db, Guid recordId, CancellationToken ct)
    {
        var text = await db.Set<AuditEvent>().AsNoTracking().Where(a => a.Action == RefrigerantR4Events.StartRecordChanged && a.EntityId == recordId)
            .OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.Seq).Select(a => a.NewValue).FirstOrDefaultAsync(ct);
        if (text is null || JsonNode.Parse(text) is not JsonObject o || (string?)o["case"] != "a") return null;
        if (!Guid.TryParse((string?)o["restatement_id"], out var id) || !Guid.TryParse((string?)o["old_run_id"], out var oldRun) || !Guid.TryParse((string?)o["new_run_id"], out var newRun)
            || ExceedanceOutcomeReads.Date((string?)o["new_date"]) is not { } date) return null;
        return new StartRecordProposal(id, oldRun, newRun, date, "a", ExceedanceOutcomeReads.Date((string?)o["old_date"]));
    }

    private async Task<List<ExceedanceService.ChainClock>> OpenChainAsync(Guid recordId, CancellationToken ct) =>
        await (from t in db.Set<ReviewTask>().AsNoTracking()
               join k in db.Set<WorkOrderClock>().AsNoTracking() on t.ClockId equals k.Id
               join tp in db.Set<ClockTemplate>().AsNoTracking() on k.ClockTemplateId equals tp.Id
               where t.SubjectId == recordId && tp.Code != V4.ConfirmClock && k.DeadlineStatus != "satisfied" && k.DeadlineStatus != "closed" && k.DeadlineStatus != "cancelled"
               orderby k.CreatedAt
               select new ExceedanceService.ChainClock(k.Id, tp.Code, k.DeadlineStatus ?? "running", k.StartLocalDate, k.DueLocalDate, k.Variant, k.StartRecordReviewSince)).ToListAsync(ct);
}
