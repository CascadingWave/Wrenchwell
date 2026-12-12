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
using RV = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantValues;
using V4 = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantR4Values;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R4 (REF-38, REF-41; spec 4.1; R3 hand-off H1, H2; RC6): the posting observer after the leak-rate runner. A person's addition whose
/// current result exceeds, produced by this request (the run was made after the transaction, not a correction's or a refresh's), gets its
/// exceedance chain in the posting transaction (a failing step rolls the post back). An undetermined appliance likely covered whose presumed
/// result exceeds starts only the R1 provisional clock (source = the transaction). Nothing else is created.
/// </summary>
public sealed class ExceedanceCreationObserver(AppDbContext db, LeakRateResultService results, ExceedanceService exceedances, RefrigerantProvisionalService provisional, RefrigerantPostOutcome outcome,
    IActorContext actor) : IRefrigerantTransactionObserver
{
    public async Task<object?> OnPostedAsync(RefrigerantTransactionView row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Direction != RV.DirectionAdd || row.ReversesId is not null || row.CorrectsId is not null) return null;
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return null;
        LeakRateResultView result;
        try
        {
            result = await results.GetAsync(row.Id, ct);
        }
        catch (NotFoundException)
        {
            return null;
        }

        if (result.State == LeakRateStates.Exceeds && result.IsCurrent && result.RunId is { } runId)
        {
            var run = await db.Set<CalcRun>().AsNoTracking().SingleAsync(r => r.Id == runId, ct);
            // produced by this request: the first run of this transaction (a supersession is a recompute, a refresh or a correction, never this post)
            if (run.SupersedesRunId is not null || LeakRateResultService.Map(run.Inputs).GetValueOrDefault("transaction_id") != row.Id.ToString("D")) return null;
            var created = await exceedances.CreateFromPostAsync(row.ApplianceId, row.SiteId, run, ct, row.LateEntry);
            outcome.Created(row.Id, created.ExceedanceId); // Run 14 R7 (REF-71): the post answer names the record it started
            return null;
        }

        if (result.Provisional is { State: LeakRateStates.ProvisionalExceeds } && row.ServiceDate is { } day)
            await provisional.StartAsync(row.ApplianceId, day, row.Id.ToString("D"), ct);
        return null;
    }
}

/// <summary>
/// Run 14 R4 (REF-43-AC2, AC3, AC6; spec 4.4): before the creation observer, an addition to an appliance with an open chain that has no held
/// initial verification test gets one addition_warning entry per chain (unique by record and transaction), audited addition_flagged and told;
/// it never blocks the post.
/// </summary>
public sealed class ExceedanceWarningObserver(AppDbContext db, IKeyedPackRecords keyed, IAuditWriter audit, IAudienceNotifier notices, IActorContext actor) : IRefrigerantTransactionObserver
{
    public async Task<object?> OnPostedAsync(RefrigerantTransactionView row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Direction != RV.DirectionAdd || row.ReversesId is not null || row.CorrectsId is not null) return null;
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return null;
        var records = await (from r in db.Set<PackRecord>().AsNoTracking()
                             join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                             where t.Code == V4.ExceedanceType && r.AssetId == row.ApplianceId && r.ClosedAt == null
                             select new { r.Id, r.SiteId, r.Fields }).ToListAsync(ct);
        var tx = row.Id.ToString("D");
        foreach (var r in records)
        {
            if (ExceedanceService.PackFields(r.Fields).GetValueOrDefault("chain_state") != "open") continue;
            var entries = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == r.Id).Select(e => new { e.EntryKind, e.Status, e.Fields }).ToListAsync(ct);
            if (entries.Any(e => e.EntryKind == V4.KindInitialTest && e.Status == V4.Held)) continue;
            if (entries.Any(e => e.EntryKind == V4.KindAdditionWarning && ExceedanceService.PackFields(e.Fields).GetValueOrDefault("transaction_id") == tx)) continue;
            var on = row.ServiceDate is { } d ? ExceedanceService.Ds(d) : null;
            var entry = await keyed.AddEntryAsync(r.Id, V4.KindAdditionWarning, V4.WarningOpen, new Dictionary<string, string?>
            {
                ["transaction_id"] = tx, ["added_on"] = on, ["warning_code"] = V4.AddedBeforeInitialTest,
            }, row.OccurredAt, null, ct);
            await notices.NotifyAudienceAsync(RefrigerantR4Notices.AddedBeforeTest, r.SiteId, new Dictionary<string, string>
            {
                ["subject"] = "Refrigerant was added before the initial verification test", ["body"] = $"An addition on {on} was recorded while the repair has no held initial test.",
            }, ExceedanceService.RecordEntity, r.Id, $"refrigerant.addition_before_test:{r.Id:N}:{row.Id:N}", null, ct);
            await audit.WriteAsync(new AuditEntry(RefrigerantR4Events.AdditionFlagged, PackRecordEntityTypes.Record, r.Id, null,
                new { exceedance_id = r.Id, entry_id = entry, transaction_id = row.Id, added_on = on, warning_code = V4.AddedBeforeInitialTest }, null, SiteId: r.SiteId), ct);
        }

        return null;
    }
}

/// <summary>
/// Run 14 R4 (REF-43, REF-44, REF-45; spec 4.4; H6, H7): the entry hook of the exceedance record. Before a test is saved: the result is the
/// chosen status, a time in the future is refused, a test entered later than the content's late margin needs a late reason, a follow-up not at
/// normal operating conditions needs a reason from the list, the performed-on date (site-local) and the performer are derived. After a held
/// follow-up: followup_passed; with every leak resolved the repair and follow-up tasks are completed and the informational windows closed, else
/// the answer says leaks_unresolved with the open leaks; a recompute request resets the rolling window. After a failed follow-up: the linked
/// repaired leaks return to identified, the follow-up task completes failed_back_to_repair. A person's failed outcome writes the hand-off.
/// </summary>
public sealed class ExceedanceEntryHook(AppDbContext db, IAuditWriter audit, IKeyedPackRecords keyed, ISubjectClocks subjectClocks, ExceedanceContent content,
    IServiceProvider services) : IPackEntryHook
{
    private const int LateReasonMin = 3;
    private const int LateReasonMax = 500;
    private const int OutcomeReasonMin = 10;
    private const string FutureSetting = "refrigerant.future_tolerance_minutes";
    private const string LateSetting = "refrigerant.test_late_margin_days";

    public bool Handles(string recordTypeCode) => recordTypeCode == V4.ExceedanceType;

    public async Task<IReadOnlyDictionary<string, string?>?> PrepareAddAsync(PackEntryHookContext c, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (c.EntryKind == V4.KindOutcome)
        {
            var reason = c.Fields.GetValueOrDefault("reason")?.Trim();
            if (reason is null || reason.Length is < OutcomeReasonMin or > LateReasonMax) // R4-5: the layout max_length 500 also refuses; the hook bounds it too
                throw new ValidationException("reason", $"Say why, in {OutcomeReasonMin} to {LateReasonMax} characters.");
            return null;
        }

        if (c.EntryKind is not (V4.KindInitialTest or V4.KindFollowupTest)) return null;
        var future = await content.IntSettingAsync(c.SiteId, FutureSetting, c.Now, ct) ?? 0;
        if (c.OccurredAt > c.Now.AddMinutes(future))
            throw new CodedException(422, RefrigerantCodes.OccurrenceFuture, "The test is dated later than now. Give the time the test was performed.",
                new Dictionary<string, object?> { ["field"] = "occurredAt" });
        if (await content.IntSettingAsync(c.SiteId, LateSetting, c.Now, ct) is { } days && c.OccurredAt < c.Now.AddDays(-days))
        {
            var why = c.Fields.GetValueOrDefault("late_reason")?.Trim();
            if (why is null || why.Length is < LateReasonMin or > LateReasonMax)
                throw new CodedException(422, RefrigerantCodes.LateReasonRequired, $"This test is entered late. Say why in late_reason ({LateReasonMin} to {LateReasonMax} characters).",
                    new Dictionary<string, object?> { ["field"] = "late_reason" });
        }

        if (c.EntryKind == V4.KindFollowupTest && c.Fields.GetValueOrDefault("normal_operating_conditions") == "false" && string.IsNullOrEmpty(c.Fields.GetValueOrDefault("not_normal_reason")))
            throw new ValidationException("not_normal_reason", "Say why the test was not at normal operating conditions (unsafe or impossible).");
        if (c.Fields.GetValueOrDefault("leak_entry_id") is { Length: > 0 } leak
            && (!Guid.TryParse(leak, out var leakId) || !await db.Set<PackRecordEntry>().AsNoTracking().AnyAsync(e => e.Id == leakId && e.PackRecordId == c.RecordId && e.EntryKind == V4.KindLeak, ct)))
            throw new ValidationException("leak_entry_id", "Choose a leak of this record.");
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["status"] = c.Status, ["performed_on"] = ExceedanceService.Ds(SiteDateMath.ToSiteLocalDate(c.OccurredAt, c.SiteTimeZone)), ["performer"] = c.ActorId.ToString("D"),
            ["performer_cert"] = null,
        };
    }

    public async Task<PackEntryHookResult?> AddedAsync(PackEntryHookContext c, Guid entryId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (c.EntryKind == V4.KindOutcome && c.Fields.GetValueOrDefault("outcome_kind") == V4.PersonOutcomeFailed && c.AssetId is { } asset)
        {
            var svc = (ExceedanceService)services.GetService(typeof(ExceedanceService))!;
            await svc.WriteOutcomeFailedAsync(c.RecordId, c.SiteId, asset, null, SiteDateMath.ToSiteLocalDate(c.OccurredAt, c.SiteTimeZone), "person_outcome", ct);
            return null;
        }

        if (c.EntryKind != V4.KindFollowupTest) return null;
        var on = c.Fields.GetValueOrDefault("performed_on");
        var chain = await ChainAsync(c.RecordId, ct);
        var root = await content.ContentAsync(c.SiteId, ct);
        var fields = ExceedanceService.PackFields(await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == c.RecordId).Select(r => r.Fields).SingleAsync(ct));
        var ruleSet = fields.GetValueOrDefault("rule_set") ?? string.Empty;
        var repairCode = ExceedanceContent.ClockCode(root, ruleSet, "repair");
        var followCode = ExceedanceContent.ClockCode(root, ruleSet, "followup");
        if (c.Status == V4.Held)
        {
            await audit.WriteAsync(new AuditEntry(RefrigerantR4Events.FollowupPassed, PackRecordEntityTypes.Record, c.RecordId, null,
                new { appliance_id = c.AssetId, exceedance_id = c.RecordId, passed_on = on, entry_id = entryId },
                null, SiteId: c.SiteId), ct);
            if (c.AssetId is { } appliance) await RecomputeAsync(appliance, fields, ct);
            var open = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == c.RecordId && e.EntryKind == V4.KindLeak && e.Status == V4.LeakIdentified)
                .OrderBy(e => e.Seq).Select(e => e.Id).ToListAsync(ct);
            if (open.Count > 0)
                return new PackEntryHookResult(RefrigerantR4Codes.LeaksUnresolved, open, "The test is saved; the repair and follow-up stay open until every leak is repaired or recorded not repaired.");
            var optional = ExceedanceContent.Optional(root);
            foreach (var k in chain)
            {
                if (k.Code == repairCode || k.Code == followCode) await subjectClocks.SatisfyAsync(k.Id, "done", "Follow-up verification test held with every leak resolved", ct);
                else if (optional.Contains(k.Code)) await subjectClocks.CloseAsync(k.Id, "done", "The repair is verified; the informational window is closed", ct);
            }

            return null;
        }

        // a failed follow-up: the linked repaired leaks (all repaired leaks when none is named) return to identified; the follow-up task fails back to repair
        var leakIds = Guid.TryParse(c.Fields.GetValueOrDefault("leak_entry_id"), out var named) ? new List<Guid> { named }
            : await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == c.RecordId && e.EntryKind == V4.KindLeak && e.Status == V4.LeakRepaired).Select(e => e.Id).ToListAsync(ct);
        var reset = new List<Guid>();
        foreach (var id in leakIds)
        {
            if (!await db.Set<PackRecordEntry>().AsNoTracking().AnyAsync(e => e.Id == id && e.Status == V4.LeakRepaired, ct)) continue;
            await keyed.SetEntryStatusAsync(c.RecordId, id, V4.LeakIdentified, $"Follow-up verification test {entryId:D} failed on {on}", ct);
            reset.Add(id);
        }

        foreach (var k in chain.Where(k => k.Code == followCode))
            await subjectClocks.SatisfyAsync(k.Id, "failed_back_to_repair", $"Follow-up verification test {entryId:D} failed", ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR4Events.FollowupFailed, PackRecordEntityTypes.Record, c.RecordId, null,
            new { appliance_id = c.AssetId, exceedance_id = c.RecordId, failed_on = on, entry_id = entryId, leaks_reset = reset }, null, SiteId: c.SiteId), ct);
        return null;
    }

    public Task PrepareStatusAsync(PackEntryStatusContext context, CancellationToken ct = default) => Task.CompletedTask;

    public Task StatusChangedAsync(PackEntryStatusContext context, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>Spec 4.4 (R2): a recompute request for the appliance series so the rolling window follows the held follow-up.</summary>
    private async Task RecomputeAsync(Guid appliance, Dictionary<string, string?> fields, CancellationToken ct)
    {
        // the series' latest current run is the trigger (one request per trigger run, ux_calc_recompute_request_trigger): a pending or done request of it is enough
        var series = LeakRateObserver.SeriesKey(appliance);
        var latest = await db.Set<CalcRun>().AsNoTracking()
            .Where(r => r.SeriesKey == series && LeakRateCalculations.Official.Contains(r.CalculationName) && !db.Set<CalcRun>().Any(s => s.SupersedesRunId == r.Id))
            .OrderByDescending(r => r.OccurredAt).ThenByDescending(r => r.CreatedAt).Select(r => new { r.Id, r.CalculationName }).FirstOrDefaultAsync(ct);
        if (latest is null || await db.Set<CalcRecomputeRequest>().AsNoTracking().AnyAsync(q => q.TriggerRunId == latest.Id, ct)) return;
        db.Add(new CalcRecomputeRequest { Id = Ids.New(), TriggerRunId = latest.Id, CalculationName = latest.CalculationName, SeriesKey = series, State = "pending" });
        await db.SaveChangesAsync(ct);
    }

    private async Task<List<(Guid Id, string Code)>> ChainAsync(Guid recordId, CancellationToken ct) =>
        (await (from t in db.Set<ReviewTask>().AsNoTracking()
                join k in db.Set<WorkOrderClock>().AsNoTracking() on t.ClockId equals k.Id
                join tp in db.Set<ClockTemplate>().AsNoTracking() on k.ClockTemplateId equals tp.Id
                where t.SubjectId == recordId && k.DeadlineStatus != "satisfied" && k.DeadlineStatus != "closed" && k.DeadlineStatus != "cancelled"
                select new { k.Id, tp.Code }).ToListAsync(ct)).Select(x => (x.Id, x.Code)).ToList();
}

/// <summary>Run 14 R4 (spec 4.4, the R2 port IFollowUpTestDateSource): the earliest held follow-up of the appliance's latest exceedance record, or null.</summary>
public sealed class ExceedanceFollowUpDates(AppDbContext db) : IFollowUpTestDateSource
{
    public async Task<DateOnly?> LatestPassedFollowUpAsync(Guid applianceId, CancellationToken ct = default)
    {
        var record = await (from r in db.Set<PackRecord>().AsNoTracking()
                            join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                            where t.Code == V4.ExceedanceType && r.AssetId == applianceId
                            orderby r.CreatedAt descending
                            select (Guid?)r.Id).FirstOrDefaultAsync(ct);
        if (record is null) return null;
        var dates = (await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == record && e.EntryKind == V4.KindFollowupTest && e.Status == V4.Held)
                .Select(e => e.Fields).ToListAsync(ct))
            .Select(f => ExceedanceOutcomeReads.Date(ExceedanceService.PackFields(f).GetValueOrDefault("performed_on"))).Where(d => d is not null).Select(d => d!.Value).ToList();
        return dates.Count == 0 ? null : dates.Min();
    }
}
