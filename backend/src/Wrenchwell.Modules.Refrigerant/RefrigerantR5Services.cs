using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using RV = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantValues;
using V4 = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantR4Values;
using V5 = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantR5Values;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R5 (REF-52; spec 3.3, 5; RR19): a person resolves an ALD alert. Person-only (403 regulated_action_person_only, refusal audited in its
/// own unit), refrigerant.approve at the alert's site; an alert of another organization or site, or another record type, answers the unknown
/// 404. The close reason comes from the content list; repaired_then_calculated needs a note; the run is a stored official leak-rate run of the
/// alert's appliance occurred on or after alert_at. The alert's clock is satisfied with the reason as the task outcome, the resolution entry and
/// records.aldalert.resolved are written in the same unit; the R4 exceedance of the run is named as linked. A rule, AI or key never closes it.
/// </summary>
public sealed class AldAlertService(AppDbContext db, RefrigerantAccess access, IKeyedPackRecords keyed, ISubjectClocks subjectClocks, IAuditWriter audit, RefrigerantR5Support s,
    ExceedanceContent content)
{
    public const string Route = "POST /ald-alerts/{recordId}/resolve";
    private const string Entity = "Pack record";

    public async Task<AldAlertResolvedView> ResolveAsync(Guid recordId, ResolveAldAlert req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync(Route, ExceedanceService.RecordEntity, recordId, ct);
        var rec = await s.RecordAsync(recordId, ct);
        if (rec is not { } r || r.Type != V5.AlertType) throw new NotFoundException(Entity);
        await access.EnsureVisibleAsync(r.Row.SiteId, Entity, ct);
        await access.EnsureVerbAsync(Actions.Approve, r.Row.SiteId, ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {recordId} FOR UPDATE", ct);
        var row = await db.Set<PackRecord>().SingleAsync(x => x.Id == recordId, ct);
        if (row.Status != V5.AlertOpen) throw new CodedException(409, RefrigerantR5Codes.AlreadyResolved, "This alert is already resolved.");
        var f = RefrigerantR5Support.Fields(row.Fields);
        var root = await content.ContentAsync(row.SiteId, ct);
        var reason = req.CloseReason?.Trim();
        if (!RefrigerantR5Support.InList(root, V5.CloseReasonsList, reason)) throw new ValidationException("closeReason", "Choose how the alert was resolved.");
        var note = req.Note?.Trim();
        if (reason == V5.CloseRepairedThenCalculated && string.IsNullOrEmpty(note))
            throw new CodedException(422, RefrigerantR5Codes.NoteRequired, "Say what was repaired before the calculation.", new Dictionary<string, object?> { ["field"] = "note" });
        if (note is { Length: > 1000 }) throw new ValidationException("note", "Keep the note to 1000 characters.");
        var appliance = RefrigerantR5Support.Id(f.GetValueOrDefault("appliance")) ?? throw new NotFoundException(Entity);
        if (req.CalcRunId is not { } runId) throw new ValidationException("calcRunId", "Choose the stored calculation run.");
        var run = await db.Set<CalcRun>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == runId, ct);
        if (run is null || run.SeriesKey != LeakRateObserver.SeriesKey(appliance) || !LeakRateCalculations.Official.Contains(run.CalculationName))
            throw new CodedException(422, RefrigerantR5Codes.RunNotForAppliance, "Choose a calculation run of the alert's appliance.", new Dictionary<string, object?> { ["field"] = "calcRunId" });
        if (!DateTimeOffset.TryParse(f.GetValueOrDefault("alert_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var alertAt) || run.OccurredAt < alertAt.ToUniversalTime())
            throw new CodedException(422, RefrigerantR5Codes.RunBeforeAlert, "Choose a calculation made on or after the alert.", new Dictionary<string, object?> { ["field"] = "calcRunId" });
        // R5-3 (pattern of R4-1): the repair order is an order of the alert's site with a line for the alert's appliance, else it answers as an unknown order (404)
        if (req.RepairWorkOrderId is { } wo && !await db.Set<WorkOrder>().AsNoTracking()
                .AnyAsync(w => w.Id == wo && w.SiteId == row.SiteId && db.Set<WorkOrderAsset>().Any(l => l.WorkOrderId == w.Id && l.AssetId == appliance), ct))
            throw new NotFoundException("Work order");

        var clock = (await s.ClocksOfAsync(recordId, ct)).FirstOrDefault(k => k.Code == V5.ClockAldCalculation && RefrigerantR5Support.Open(k));
        if (clock is not null) await subjectClocks.SatisfyAsync(clock.Id, reason!, $"Alert resolved by a person: {reason} (run {runId:D})", ct);
        var now = await DbClock.NowAsync(db, ct);
        await keyed.AddEntryAsync(recordId, V5.KindResolution, null, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["close_reason"] = reason, ["calc_run_id"] = runId.ToString("D"), ["repair_work_order_id"] = req.RepairWorkOrderId?.ToString("D"), ["note"] = note,
        }, now, null, ct);
        var linked = await LinkedExceedanceAsync(appliance, run, ct);
        row = await db.Set<PackRecord>().SingleAsync(x => x.Id == recordId, ct);
        f = RefrigerantR5Support.Fields(row.Fields);
        f["resolved_reason"] = reason;
        f["resolved_run_id"] = runId.ToString("D");
        f["linked_exceedance"] = linked?.ToString("D");
        row.Fields = RefrigerantR5Support.Write(f);
        row.Status = V5.AlertResolved;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR5Events.AlertResolved, PackRecordEntityTypes.Record, recordId, new { status = V5.AlertOpen },
            new
            {
                status = V5.AlertResolved, close_reason = reason, calc_run_id = runId, repair_work_order_id = req.RepairWorkOrderId, clock_id = clock?.Id, appliance_id = appliance,
                linked_exceedance_id = linked,
            }, null, SiteId: row.SiteId), ct);
        var after = clock is null ? null : (await s.ClocksOfAsync(recordId, ct)).FirstOrDefault(k => k.Id == clock.Id);
        return new AldAlertResolvedView(recordId, row.Status, reason!, runId, clock?.Id, after?.Status, linked);
    }

    private async Task<Guid?> LinkedExceedanceAsync(Guid appliance, CalcRun run, CancellationToken ct)
    {
        var rows = await (from p in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                          where t.Code == V4.ExceedanceType && p.AssetId == appliance
                          orderby p.CreatedAt descending
                          select new { p.Id, p.Fields }).ToListAsync(ct);
        var root = run.RootRunId.ToString("D");
        var id = run.Id.ToString("D");
        // R5-2: only the chain the run made is linked; no newest-exceedance fallback (a run that made no chain links none)
        return rows.FirstOrDefault(x => RefrigerantR5Support.Fields(x.Fields) is var f && (f.GetValueOrDefault("root_run_id") == root || f.GetValueOrDefault("calc_run_id") == id))?.Id;
    }
}

/// <summary>
/// Run 14 R5 (REF-48; spec 3.1, 5; RR18): GET /assets/{id}/inspection-schedule. The appliance's schedule as recorded: the active start record (a
/// signed start with no signed release), its band and follow-up test date, the PM instance of the band (database truth), the next due and
/// whether it is overdue on the site's today, the last inspection, the mothball state (the schedule never pauses), the release window from the
/// content (periods with the count and states of the stored official results) and the release blockers decided the way the signature decides
/// them. A foreign, out-of-site or non-appliance id answers the unknown 404.
/// </summary>
public sealed class InspectionScheduleReads(AppDbContext db, ApplianceReads appliances, RefrigerantAccess access, ExceedanceContent content, RefrigerantR5RecordHook hook)
{
    public const string ScheduleText = "Starts at the follow-up test date and continues while the appliance is mothballed; only a signed release record ends it.";
    public const string NoCalculation = "no calculation in period";
    private const string Mothballed = "mothballed";


    public Task<InspectionScheduleView> ReadAsync(Guid assetId, CancellationToken ct = default) => ReadCoreAsync(assetId, ct);
    private async Task<InspectionScheduleView> ReadCoreAsync(Guid assetId, CancellationToken ct)
    {
        // site scope before verb (Developer relay): an asset or refrigerant viewer of another site, another organization or an unknown id gets the unknown
        // 404; an in-scope viewer without refrigerant.view at the site gets 403
        var a = await appliances.FindAsync(assetId, ct) ?? throw new NotFoundException(ApplianceReads.EntityName);
        // the refrigerant scope is the site where the caller holds refrigerant.view (an organization-wide asset viewer is not in it: ISO NC, Ravi)
        if (!await access.HasAsync(Actions.View, a.SiteId, ct) || !await access.PackActiveAsync(a.SiteId, ct)) throw new NotFoundException(ApplianceReads.EntityName);
        if (!await access.HasAsync(Areas.Assets, Actions.View, a.SiteId, ct)) throw new ForbiddenException($"You need {Areas.Assets}.{Actions.View} at this site.");
        var today = appliances.LocalToday(a.SiteTimeZone);
        var active = (await hook.ActiveStartsAsync(a.Id, null, ct)).LastOrDefault();
        var anyFinal = active is not null || await AnyFinalStartAsync(a.Id, ct);
        var state = active is not null ? "active" : anyFinal ? "released" : "not_started";
        if (active is null)
        {
            // the suggestion the start form shows before a start exists (content rows, today's attributes; never a zero for an unknown value)
            var values = await appliances.ValuesAsync(a.Id, today, ct);
            var set = ApplianceReads.SetCode(ApplianceReads.RuleSetOf(values));
            var suggestion = set is null ? null
                : InspectionBandRules.Suggest(InspectionBandRules.Rows(await content.ContentAsync(a.SiteId, ct), set), ApplianceReads.Text(values, ApplianceReads.AttrCategory),
                    ApplianceReads.Decimal(values, ApplianceReads.AttrFullCharge));
            return new InspectionScheduleView(state, null, suggestion, null, null, null, null, false, null, a.Status == Mothballed, ScheduleText, null, [], null);
        }

        var f = RefrigerantR5Support.Fields(active.Fields);
        var band = f.GetValueOrDefault("band");
        var start = RefrigerantR5Support.Date(f.GetValueOrDefault("follow_up_test_date"));
        var root = await content.ContentAsync(a.SiteId, ct);
        var (n, m) = WindowOf(root, band);
        var inst = m is { } months ? await InstanceAsync(a.Id, months, ct) : null;
        var next = inst?.HardMaxDueLocalDate ?? inst?.NextDueLocalDate;
        var overdue = next is { } nd && nd < today;
        InspectionWindowView? window = null;
        var blockers = new List<ReleaseBlockerView>();
        if (start is { } s0 && n is { } periods && m is { } pm)
        {
            var results = await ResultsAsync(a.Id, a.SiteTimeZone, ct);
            var views = new List<InspectionPeriodView>();
            foreach (var p in ReleaseWindowMath.Periods(s0, periods, pm))
            {
                var inside = results.Where(r => r.On >= p.From && r.On < p.To).ToList();
                views.Add(new InspectionPeriodView(RefrigerantR5Support.Ds(p.From), RefrigerantR5Support.Ds(p.To), inside.Count, [.. inside.Select(r => r.State).Distinct()],
                    inside.Count == 0 ? NoCalculation : $"{inside.Count} calculation result(s)"));
            }

            var end = ReleaseWindowMath.End(s0, periods, pm);
            window = new InspectionWindowView(RefrigerantR5Support.Ds(s0), RefrigerantR5Support.Ds(end), views);
            var openEx = await OpenExceedanceInWindowAsync(a.Id, f.GetValueOrDefault("exceedance_record"), s0, end, ct);
            var code = ReleaseWindowMath.Decide(s0, periods, pm, today, [.. results.Select(r => $"{RefrigerantR5Support.Ds(r.On)}|{r.State}")], openEx);
            if (code is not null)
            {
                var named = code == ReleaseWindowMath.HasExceedance ? results.Where(r => r.On >= s0 && r.On < end && ReleaseWindowMath.ExceedingStates.Contains(r.State))
                    : code == ReleaseWindowMath.ResultsUnknown ? results.Where(r => r.On >= s0 && r.On < end && ReleaseWindowMath.UnknownStates.Contains(r.State)) : [];
                blockers.Add(new ReleaseBlockerView(code, [.. named.Select(r => r.RunId)], code == ReleaseWindowMath.WindowNotMet
                    ? $"The window ends on {RefrigerantR5Support.Ds(end)}; a release is possible from that date."
                    : code == ReleaseWindowMath.HasExceedance ? "A result in the window exceeds, or an exceedance of the window is open." : "A result in the window is unknown or needs review."));
            }
        }

        return new InspectionScheduleView(state, band, f.GetValueOrDefault("suggested_band"), active.Id, f.GetValueOrDefault("follow_up_test_date"), inst?.Id,
            next is { } d ? RefrigerantR5Support.Ds(d) : null, overdue, inst?.LastCompletionLocalDate is { } lc ? RefrigerantR5Support.Ds(lc) : null, a.Status == Mothballed,
            ScheduleText, window, blockers, next is null ? null : overdue ? "overdue" : "due");
    }

    /// <summary>
    /// GET /refrigerant/r5-options?siteId: the content lists the R5 forms show (code, label and, for the methods, locates_leak) at a site the caller
    /// reads (the unknown 404 otherwise); data only, no rule.
    /// </summary>
    public async Task<JsonObject> OptionsAsync(Guid? siteId, CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        var site = siteId ?? (await access.ActiveSitesAsync(sites, ct)).FirstOrDefault();
        if (site == Guid.Empty || !await db.Set<Site>().AsNoTracking().AnyAsync(x => x.Id == site, ct)) throw new NotFoundException("Site");
        await access.EnsureVisibleAsync(site, "Site", ct);
        var root = await content.ContentAsync(site, ct);
        JsonArray List(string code) => [.. RefrigerantR5Support.ListItems(root, code).Select(i => (JsonNode)new JsonObject
        {
            ["code"] = (string?)i["code"], ["label"] = (string?)i["label"], ["locatesLeak"] = i["locates_leak"]?.DeepClone(),
        })];
        return new JsonObject
        {
            ["siteId"] = site.ToString("D"), ["methods"] = List(V5.MethodsList), ["partCategories"] = List(V5.PartsList), ["triggerKinds"] = List(V5.TriggerKindsList),
            ["closeReasons"] = List(V5.CloseReasonsList), ["noticeKinds"] = List("ref_epa_notice_kinds"), ["channels"] = List("ref_submission_channels"),
        };
    }

    /// <summary>The periods and period months of the band from the content's release_window table, or nulls.</summary>
    public static (int? Periods, int? Months) WindowOf(JsonObject? root, string? band)
    {
        var name = $"{LeakRateObserver.SetPrefix}rule.84_106.release_window";
        var set = (root?["ruleSets"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(x => (string?)x["name"] == name);
        var table = (set?["values"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault()?["value"] as JsonObject;
        var b = band is null ? null : table?[band] as JsonObject;
        return ((int?)b?["periods"], (int?)b?["period_months"]);
    }

    private async Task<PmInstance?> InstanceAsync(Guid asset, int months, CancellationToken ct)
    {
        var rows = await (from i in db.Set<PmInstance>().AsNoTracking()
                          join p in db.Set<PmSchedule>().AsNoTracking() on i.PmScheduleId equals p.Id
                          where i.AssetId == asset && p.HardMaxValue == months && p.CompletionSources != null
                          orderby i.CreatedAt descending
                          select new { i, p.CompletionSources }).ToListAsync(ct);
        var mine = rows.Where(r => r.CompletionSources!.Contains(V5.InspectionType, StringComparison.Ordinal)).Select(r => r.i).ToList(); // jsonb text, filtered here
        return mine.FirstOrDefault(i => i.State != "retired") ?? mine.FirstOrDefault();
    }

    private Task<bool> AnyFinalStartAsync(Guid asset, CancellationToken ct) =>
        (from r in db.Set<PackRecord>().AsNoTracking()
         join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
         where t.Code == V5.StartType && r.AssetId == asset && r.Status == V5.Final
         select r.Id).AnyAsync(ct);

    /// <summary>The current (not superseded) official leak-rate results of the appliance's series: run id, site-local occurred-on, state.</summary>
    public async Task<List<(Guid RunId, DateOnly On, string State)>> ResultsAsync(Guid appliance, string zone, CancellationToken ct)
    {
        var series = LeakRateObserver.SeriesKey(appliance);
        var rows = await db.Set<CalcRun>().AsNoTracking()
            .Where(r => r.SeriesKey == series && LeakRateCalculations.Official.Contains(r.CalculationName) && !db.Set<CalcRun>().Any(x => x.SupersedesRunId == r.Id))
            .Select(r => new { r.Id, r.OccurredAt, r.Results }).ToListAsync(ct);
        return [.. rows.Select(r => (r.Id, SiteDateMath.ToSiteLocalDate(r.OccurredAt, zone),
            JsonNode.Parse(r.Results)?["state"]?.GetValue<string>() ?? "unknown")).OrderBy(r => r.Item2)];
    }

    private async Task<bool> OpenExceedanceInWindowAsync(Guid appliance, string? own, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var rows = await (from p in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                          where t.Code == V4.ExceedanceType && p.AssetId == appliance
                          select new { p.Id, p.Fields }).ToListAsync(ct);
        return rows.Any(r => r.Id.ToString("D") != own && RefrigerantR5Support.Fields(r.Fields) is var f && f.GetValueOrDefault("chain_state") == "open"
                             && RefrigerantR5Support.Date(f.GetValueOrDefault("exceedance_date")) is { } d && d >= from && d < to);
    }
}

/// <summary>
/// Run 14 R5 (REF-55; spec 3.6, 4, 5; RR7, RR11, RR12; F1420; deviation 3): the person-run chronic-leaker batch of a site and a closed calendar
/// year. Only a person runs it (a rule, AI, key, import or sync is refused 403 calculation_actor_not_allowed with calculations.run.refused in its
/// own unit, K507); record mode needs refrigerant.approve (F1420, the stricter reading) besides refrigerant.create and calculations.create, and a
/// closed year (422 year_not_closed); the preview runs the shadow, labelled not the record, with no event, statement or clock. Each covered
/// appliance (rule set 84.106 or 82.157 in force at year end) is run through ICalculationRunner with the year's additions (not reversed) and the
/// full charge at year end; an unchanged input set returns the stored run, a changed one supersedes it (the clock is never restarted or closed). A
/// flagged result gets one statement draft (source_ref chronic:&lt;appliance&gt;:&lt;year&gt;) and R3's chronic report clock from 31 December
/// (start key chronic:&lt;root run id&gt;). One unit; idempotent under an advisory lock of (site, year, mode).
/// </summary>
public sealed class ChronicLeakerBatchService(AppDbContext db, RefrigerantAccess access, ICalculationRunner runner, IKeyedPackRecords keyed, IReviewClockStarter starter,
    IAuditWriter audit, IRefusalAudit refusals, IActorContext actor, ApplianceReads appliances, RefrigerantR5Support s)
{
    public const string Route = "POST /refrigerant/chronic-leakers/runs";
    private const string SiteEntity = "Site";
    private const string NotApproved = "parameter set not approved";
    private const string Pounds4 = "F4";

    public async Task<ChronicRunView> RunAsync(Guid siteId, ChronicRunRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source) || actor.ActorKind != ActorKind.User)
        {
            await refusals.WriteAsync(new AuditEntry(CalculationEvents.RunRefused, "calc_run", siteId, null,
                new { route = Route, calculation = V5.ChronicCalculation, actor_kind = actor.ActorKind.ToString(), source = actor.Source, code = CalculationCodes.ActorNotAllowed }), ct);
            throw new CodedException(403, CalculationCodes.ActorNotAllowed, "Only a person runs the chronic-leaker calculation.");
        }

        if (!await db.Set<Site>().AsNoTracking().AnyAsync(x => x.Id == siteId, ct)) throw new NotFoundException(SiteEntity);
        await access.EnsureVisibleAsync(siteId, SiteEntity, ct);
        var mode = string.IsNullOrWhiteSpace(req.Mode) ? V5.ModeRecord : req.Mode.Trim();
        if (mode is not (V5.ModeRecord or V5.ModeShadow)) throw new ValidationException("mode", "Choose record or shadow.");
        if (req.Year is not { } year || year < 2000 || year > 2999) throw new ValidationException("year", "Give the calendar year.");
        await access.EnsureVerbAsync(Actions.Create, siteId, ct);
        if (!await access.HasAsync(Areas.Calculations, Actions.Create, siteId, ct)) throw new ForbiddenException($"You need {Areas.Calculations}.{Actions.Create} at this site.");
        var record = mode == V5.ModeRecord;
        if (record) await access.EnsureVerbAsync(Actions.Approve, siteId, ct);
        var zone = await s.ZoneAsync(siteId, ct);
        var now = s.Now; // the application clock decides the closed year (the run instant of a calculation is the runner's own)
        var today = SiteDateMath.ToSiteLocalDate(now, zone);
        var yearEnd = new DateOnly(year, 12, 31);
        if (record && today <= yearEnd)
            throw new CodedException(422, RefrigerantR5Codes.YearNotClosed, $"The year {year.ToString(CultureInfo.InvariantCulture)} is not closed; run the preview instead (not the record).",
                new Dictionary<string, object?> { ["field"] = "year" });
        await s.LockAsync($"chronic:{db.ScopeOrgId}:{siteId:D}:{year.ToString(CultureInfo.InvariantCulture)}:{mode}", ct);

        var calc = record ? V5.ChronicCalculation : V5.ChronicShadow;
        var asOf = yearEnd <= today ? yearEnd : today;
        var occurred = OccurredOf(asOf, zone, now);
        var runIds = new List<Guid>();
        var statements = new List<Guid>();
        int flagged = 0, notFlagged = 0, notRequired = 0, unknown = 0, notApproved = 0;
        foreach (var appliance in await AppliancesAsync(siteId, ct))
        {
            var values = await appliances.ValuesAsync(appliance, asOf, ct);
            var set = ApplianceReads.SetCode(ApplianceReads.RuleSetOf(values));
            if (set is null) continue; // not covered: rule set none or undetermined
            var inputs = await InputsAsync(appliance, year, set, ApplianceReads.Text(values, ApplianceReads.AttrFullCharge), asOf, zone, ct);
            var code = $"{LeakRateObserver.SetPrefix}{set}.{V5.ChronicSetSuffix}{(record ? string.Empty : LeakRateCalculations.ShadowSuffix)}";
            CalcRunView run;
            try
            {
                run = await RunOrReuseAsync(calc, appliance, year, inputs, occurred, siteId, code, ct);
            }
            catch (CodedException e) when (e.Code == CalculationCodes.NoParameterSet)
            {
                unknown++;
                notApproved++;
                continue;
            }

            runIds.Add(run.Id);
            var state = run.Results.GetValueOrDefault("state");
            switch (state)
            {
                case "flagged": flagged++; break;
                case "not_flagged": notFlagged++; break;
                case "not_required": notRequired++; break;
                default: unknown++; break;
            }

            if (record && state == "flagged") statements.Add(await StatementAsync(appliance, siteId, year, set, run, zone, ct));
        }

        var text = record ? "The calendar-year results are recorded; flagged appliances have a statement draft and a report clock."
            : "Preview of an open or closed year, not the record: no event, statement or clock.";
        // REF-55-AC3: an appliance whose rule set has no approved parameter set is unknown, "parameter set not approved" (no run is stored: the runner needs an approved set, RR7)
        if (notApproved > 0) text += $" {notApproved.ToString(CultureInfo.InvariantCulture)} appliance(s): unknown, {NotApproved}.";
        await audit.WriteAsync(new AuditEntry(RefrigerantR5Events.ChronicBatchRun, "site", siteId, null,
            new { site_id = siteId, year, mode, flagged, not_flagged = notFlagged, not_required = notRequired, unknown, run_ids = runIds, statement_ids = statements },
            null, SiteId: siteId), ct);
        return new ChronicRunView(siteId, year, mode, runIds.Count + notApproved, flagged, notFlagged, notRequired, unknown, runIds, statements, text); // R5-4: each appliance once
    }

    /// <summary>A stored current run of the appliance and year with the same inputs, else a new run, else (inputs changed) a superseding run.</summary>
    private async Task<CalcRunView> RunOrReuseAsync(string calc, Guid appliance, int year, Dictionary<string, string> inputs, DateTimeOffset occurred, Guid siteId, string code,
        CancellationToken ct)
    {
        var series = LeakRateObserver.SeriesKey(appliance);
        var y = year.ToString(CultureInfo.InvariantCulture);
        var current = (await db.Set<CalcRun>().AsNoTracking()
                .Where(r => r.CalculationName == calc && r.SeriesKey == series && !db.Set<CalcRun>().Any(x => x.SupersedesRunId == r.Id))
                .Select(r => new { r.Id, r.Inputs, r.CreatedAt }).ToListAsync(ct))
            .Where(r => JsonNode.Parse(r.Inputs)?["year"]?.GetValue<string>() == y).OrderByDescending(r => r.CreatedAt).FirstOrDefault();
        var json = inputs.ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value), StringComparer.Ordinal);
        if (current is null)
            return await runner.RunAsync(new CalcRunRequest(calc, 1, json, occurred, siteId, "asset", appliance, series, code), ct);
        var stored = RefrigerantR5Support.Fields(current.Inputs);
        if (inputs.All(p => stored.GetValueOrDefault(p.Key) == p.Value) && stored.ContainsKey("full_charge_pounds") == inputs.ContainsKey("full_charge_pounds"))
            return await runner.GetAsync(current.Id, ct);
        return await runner.SupersedeAsync(current.Id, new CalcSupersedeRequest(json, "The year's additions or the full charge at year end changed; a person reran the batch"), ct);
    }

    private async Task<Dictionary<string, string>> InputsAsync(Guid appliance, int year, string set, string? fullCharge, DateOnly asOf, string zone, CancellationToken ct)
    {
        var from = new DateOnly(year, 1, 1);
        var to = new DateOnly(year, 12, 31);
        var rows = await db.Set<RefrigerantTransaction>().AsNoTracking()
            .Where(t => t.ApplianceAssetId == appliance && t.Direction == RV.DirectionAdd && t.ReversesId == null && !db.Set<RefrigerantTransaction>().Any(x => x.ReversesId == t.Id))
            .Select(t => new { t.QuantityLb, t.ServiceDate, t.OccurredAt, t.SiteTimeZone }).ToListAsync(ct);
        var inYear = rows.Where(t => (t.ServiceDate ?? SiteDateMath.ToSiteLocalDate(t.OccurredAt, t.SiteTimeZone)) is var d && d >= from && d <= to).ToList();
        var added = inYear.Sum(t => t.QuantityLb);
        _ = zone;
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["year"] = year.ToString(CultureInfo.InvariantCulture), ["added_pounds"] = added.ToString(Pounds4, CultureInfo.InvariantCulture),
            ["rule_set"] = set, ["appliance_id"] = appliance.ToString("D"), ["period_end"] = RefrigerantR5Support.Ds(asOf),
            ["additions_count"] = inYear.Count.ToString(CultureInfo.InvariantCulture),
        };
        if (fullCharge is { Length: > 0 }) inputs["full_charge_pounds"] = fullCharge; // an unknown full charge is absent, never a zero
        return inputs;
    }

    /// <summary>The statement draft of a flagged appliance and year (once) and R3's report clock on it from 31 December (once by the root run).</summary>
    private async Task<Guid> StatementAsync(Guid appliance, Guid siteId, int year, string set, CalcRunView run, string zone, CancellationToken ct)
    {
        var y = year.ToString(CultureInfo.InvariantCulture);
        var made = await keyed.GetOrCreateAsync(new KeyedPackRecordRequest(V5.StatementType, siteId, appliance, $"Chronically leaking appliance statement {y}",
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["appliance"] = appliance.ToString("D"), ["year"] = y, ["calc_run_id"] = run.Id.ToString("D"), ["added_lb"] = run.Results.GetValueOrDefault("added_lb_exact"),
                ["rule_set"] = ApplianceReads.RuleSetPrefixValue + set, // R5-5: the package of the statement resolves its rule set
                ["full_charge_lb"] = run.Results.GetValueOrDefault("full_charge_lb"), ["percent"] = run.Results.GetValueOrDefault("percent_display"), ["signature_mode"] = "in_product",
            }, $"chronic:{appliance:D}:{y}"), ct);
        var root = (await db.Set<CalcRun>().AsNoTracking().Where(r => r.Id == run.Id).Select(r => r.RootRunId).SingleAsync(ct)).ToString("D");
        var template = $"ref{set[..2]}.{V5.ChronicReportClock}";
        var start = new DateOnly(year, 12, 31);
        var existing = (await s.ClocksOfAsync(made.Id, ct)).FirstOrDefault(k => k.Code == template);
        if (existing is null)
        {
            var at = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            await starter.StartAsync(new ReviewClockStart(template, ExceedanceService.RecordEntity, made.Id, siteId, at, start, zone, $"chronic:{root}", run.Id), ct);
        }

        return made.Id;
    }

    private static DateTimeOffset OccurredOf(DateOnly asOf, string zone, DateTimeOffset now)
    {
        // F1425: the last instant of the site-local day (31 December for a closed year), in the site zone stored on the site; never later than now
        var at = SiteDateMath.StartOfLocalDay(asOf.AddDays(1), zone).AddSeconds(-1); // a second, not a tick: the database keeps microseconds
        return at > now ? now : at;
    }

    /// <summary>The appliances of the pack's class located under the site.</summary>
    public async Task<List<Guid>> AppliancesAsync(Guid siteId, CancellationToken ct) =>
        await (from a in db.Set<Asset>().AsNoTracking()
               join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
               join l in db.Set<LocationClosure>().AsNoTracking() on a.LocationId equals l.DescendantId
               where c.PackItemCode == access.Pack.ApplianceClassItemCode && l.AncestorId == siteId && a.Status != "retired"
               orderby a.CreatedAt
               select a.Id).ToListAsync(ct);
}

/// <summary>Run 14 R5 (REF-55; spec 5): GET /refrigerant/chronic-leakers?siteId&amp;year: the current results of the year per appliance (the unknown 404 for a site the caller cannot read).</summary>
public sealed class ChronicLeakerReads(AppDbContext db, RefrigerantAccess access, RefrigerantR5Support s, ChronicLeakerBatchService batch, ApplianceReads appliances)
{
    public async Task<IReadOnlyList<ChronicRowView>> ListAsync(Guid? siteId, int? year, CancellationToken ct = default)
    {
        if (siteId is not { } site || !await db.Set<Site>().AsNoTracking().AnyAsync(x => x.Id == site, ct)) throw new NotFoundException("Site");
        await access.EnsureVisibleAsync(site, "Site", ct);
        if (year is not { } y) throw new ValidationException("year", "Give the calendar year.");
        var ys = y.ToString(CultureInfo.InvariantCulture);
        var list = new List<ChronicRowView>();
        foreach (var appliance in await batch.AppliancesAsync(site, ct))
        {
            var series = LeakRateObserver.SeriesKey(appliance);
            var runs = (await db.Set<CalcRun>().AsNoTracking()
                    .Where(r => (r.CalculationName == V5.ChronicCalculation || r.CalculationName == V5.ChronicShadow) && r.SeriesKey == series
                                && !db.Set<CalcRun>().Any(x => x.SupersedesRunId == r.Id))
                    .Select(r => new { r.Id, r.CalculationName, r.Inputs, r.Results, r.CreatedAt }).ToListAsync(ct))
                .Where(r => JsonNode.Parse(r.Inputs)?["year"]?.GetValue<string>() == ys).OrderBy(r => r.CalculationName == V5.ChronicShadow).ThenByDescending(r => r.CreatedAt).ToList();
            if (runs.FirstOrDefault() is not { } run)
            {
                // F1439 (conservative): a covered appliance with no stored result for the year is listed unknown with its reason, never left out
                var values = await appliances.ValuesAsync(appliance, new DateOnly(y, 12, 31), ct);
                if (ApplianceReads.SetCode(ApplianceReads.RuleSetOf(values)) is not { } set) continue;
                var code = $"{LeakRateObserver.SetPrefix}{set}.{V5.ChronicSetSuffix}";
                var approved = await db.Set<CalcParameterSet>().AsNoTracking().AnyAsync(p => p.Code == code && p.CalculationName == V5.ChronicCalculation && p.Status == CalcParameterSetStates.Approved, ct);
                var missingName = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == appliance).Select(a => a.Name).SingleOrDefaultAsync(ct);
                list.Add(new ChronicRowView(appliance, missingName, "unknown", approved ? "no calculation for the year yet" : "parameter set not approved", null,
                    ApplianceReads.Text(values, ApplianceReads.AttrFullCharge), null, false, null, null, false, null));
                continue;
            }
            var res = RefrigerantR5Support.Fields(run.Results);
            var name = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == appliance).Select(a => a.Name).SingleOrDefaultAsync(ct);
            var statement = await (from p in db.Set<PackRecord>().AsNoTracking()
                                   join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                                   where t.Code == V5.StatementType && p.SourceRef == $"chronic:{appliance:D}:{ys}"
                                   select (Guid?)p.Id).FirstOrDefaultAsync(ct);
            var due = statement is { } st ? (await s.ClocksOfAsync(st, ct)).FirstOrDefault(k => k.Code.EndsWith(V5.ChronicReportClock, StringComparison.Ordinal))?.Due : null;
            list.Add(new ChronicRowView(appliance, name, res.GetValueOrDefault("state") ?? "unknown", res.GetValueOrDefault("state_reason"), res.GetValueOrDefault("added_lb_exact"),
                res.GetValueOrDefault("full_charge_lb"), res.GetValueOrDefault("percent_exact"), res.GetValueOrDefault("flagged") == "true", due is { } d ? RefrigerantR5Support.Ds(d) : null,
                statement, run.CalculationName == V5.ChronicShadow, run.Id));
        }

        return list;
    }
}

/// <summary>
/// Run 14 R5 (REF-50-AC2; spec 4 PackReportSources.Served; RR19): report source pack_ald_advisory. Information only: appliances of the content's
/// advisory categories whose full charge in force today is at or above the content minimum with no ALD coupled today ("no ALD recorded", with
/// the content install-by dates), and those with an unknown full charge in their own group ("full charge unknown, advisory not evaluated").
/// </summary>
public sealed class AldAdvisoryRows(AppDbContext db, ApplianceReads appliances, ExceedanceContent content, RefrigerantAccess access, RefrigerantR5Support s) : IPackRowSource
{
    public string Source => "pack_ald_advisory";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("appliance", "Appliance", "text"), new("tag", "Tag", "text"), new("category", "Category", "text"), new("full_charge_lb", "Full charge (lb)", "text"),
        new("group", "Group", "text"), new("note", "Note", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.Refrigerant, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        var list = new List<JsonObject>();
        // R5-9: the caller's sites filter in the query (a site is the root of its location tree), never after loading every appliance
        var query = from a in db.Set<Asset>().AsNoTracking()
                    join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                    where c.PackItemCode == access.Pack.ApplianceClassItemCode && a.Status != "retired"
                    select a;
        if (sites is not null)
        {
            var ids = sites.ToList();
            query = query.Where(a => db.Set<LocationClosure>().Any(l => l.DescendantId == a.LocationId && ids.Contains(l.AncestorId)));
        }

        var rows = await query.Select(a => new { a.Id, a.Tag }).ToListAsync(ct);
        // Run 13b R4 (FX13b-11): the couplings of the page in ONE query (judged per appliance on its site date below); each partner's class once
        var pageIds = rows.Select(r => r.Id).ToList();
        var couplings = await db.Set<AssetCoupling>().AsNoTracking().Where(c => pageIds.Contains(c.AssetLoId) || pageIds.Contains(c.AssetHiId))
            .Select(c => new { c.AssetLoId, c.AssetHiId, c.StartedOn, c.EndedOn }).ToListAsync(ct);
        var partnerClass = new Dictionary<Guid, string?>();
        foreach (var r in rows)
        {
            var facts = await appliances.FindAsync(r.Id, ct);
            if (facts is null || (sites is not null && !sites.Contains(facts.SiteId))) continue;
            var root = await content.ContentAsync(facts.SiteId, ct);
            var min = ExceedanceContent.RuleValue(root, "84_106", "ald", "advisory_min_full_charge_lb") is JsonValue mv && mv.TryGetValue<decimal>(out var m) ? m : (decimal?)null;
            var cats = (ExceedanceContent.RuleValue(root, "84_106", "ald", "advisory_categories") as JsonArray ?? []).Select(x => (string?)x).ToHashSet(StringComparer.Ordinal);
            var installBy = ExceedanceContent.RuleValue(root, "84_106", "ald", "install_by")?.ToJsonString();
            if (min is null) continue;
            var today = appliances.LocalToday(facts.SiteTimeZone);
            var values = await appliances.ValuesAsync(r.Id, today, ct);
            var category = ApplianceReads.Text(values, ApplianceReads.AttrCategory);
            if (!cats.Contains(category)) continue;
            var charge = ApplianceReads.Decimal(values, ApplianceReads.AttrFullCharge);
            if (charge is null)
            {
                list.Add(Row(r.Id, r.Tag, category, null, "full charge unknown, advisory not evaluated", "Record the full charge to evaluate the advisory."));
                continue;
            }

            if (charge < min) continue;
            var coupled = false;
            foreach (var c in couplings.Where(c => (c.AssetLoId == r.Id || c.AssetHiId == r.Id) && c.StartedOn <= today && (c.EndedOn == null || c.EndedOn >= today)))
            {
                var partner = c.AssetLoId == r.Id ? c.AssetHiId : c.AssetLoId;
                if (!partnerClass.TryGetValue(partner, out var cls)) partnerClass[partner] = cls = await s.ClassItemOfAsync(partner, ct);
                if (cls == V5.AldClassItem)
                {
                    coupled = true;
                    break;
                }
            }

            if (coupled) continue;
            list.Add(Row(r.Id, r.Tag, category, charge, "no ALD recorded", $"No automatic leak detection unit is recorded for this appliance; install-by dates from the content: {installBy} (information only)."));
        }

        return list;
    }

    private static JsonObject Row(Guid id, string tag, string? category, decimal? charge, string group, string note) => new()
    {
        ["appliance"] = id.ToString("D"), ["tag"] = tag, ["category"] = category, ["full_charge_lb"] = charge?.ToString(CultureInfo.InvariantCulture), ["group"] = group, ["note"] = note,
    };
}

/// <summary>Run 14 R5 (REF-55; spec 4): report source pack_chronic_leakers: the current chronic-leaker results per appliance and year (record runs only).</summary>
public sealed class ChronicLeakerRows(AppDbContext db) : IPackRowSource
{
    public string Source => "pack_chronic_leakers";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("appliance", "Appliance", "text"), new("year", "Year", "text"), new("state", "State", "text"), new("percent", "Percent", "text"), new("flagged", "Flagged", "bool"),
    ];

    public (string Area, string Action) Permission => (Areas.Refrigerant, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        var runs = await db.Set<CalcRun>().AsNoTracking()
            .Where(r => r.CalculationName == V5.ChronicCalculation && !db.Set<CalcRun>().Any(x => x.SupersedesRunId == r.Id))
            .Select(r => new { r.SiteId, r.SubjectId, r.Inputs, r.Results }).ToListAsync(ct);
        return [.. runs.Where(r => sites is null || (r.SiteId is { } sid && sites.Contains(sid))).Select(r =>
        {
            var res = RefrigerantR5Support.Fields(r.Results);
            return new JsonObject
            {
                ["appliance"] = r.SubjectId?.ToString("D"), ["year"] = RefrigerantR5Support.Fields(r.Inputs).GetValueOrDefault("year"), ["state"] = res.GetValueOrDefault("state"),
                ["percent"] = res.GetValueOrDefault("percent_display"), ["flagged"] = res.GetValueOrDefault("flagged") == "true",
            };
        })];
    }
}
