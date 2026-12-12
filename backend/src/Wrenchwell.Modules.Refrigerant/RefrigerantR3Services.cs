using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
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
using RV = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantValues;
using V3 = Wrenchwell.Data.Entities.Run14RefrigerantR3Values;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>Run 14 R3 (RR9, F1329): the official and shadow calculation names of the module and the pairing of a method with its shadow.</summary>
public static class LeakRateCalculations
{
    public const string ShadowSuffix = "_shadow";
    public const string AnnualizedShadow = LeakRateObserver.CalcAnnualized + ShadowSuffix;
    public const string RollingShadow = LeakRateObserver.CalcRolling + ShadowSuffix;
    public static readonly string[] Official = [LeakRateObserver.CalcAnnualized, LeakRateObserver.CalcRolling];
    public static readonly string[] Shadows = [AnnualizedShadow, RollingShadow];

    public static bool IsOfficial(string? name) => name is not null && Official.Contains(name);

    public static bool IsShadow(string? name) => name is not null && Shadows.Contains(name);

    /// <summary>The shadow of the OTHER method (an annualizing site compares with the rolling average, and the reverse).</summary>
    public static string OtherShadow(string official) => official == LeakRateObserver.CalcAnnualized ? RollingShadow : AnnualizedShadow;

    /// <summary>The shadow of a site method (annualizing or rolling_average).</summary>
    public static string ShadowOfMethod(string method) => method == LeakRateObserver.MethodAnnualizing ? RollingShadow : AnnualizedShadow;

    /// <summary>The parameter-set suffix of a shadow (F1329: one item per calculation name, code ending _shadow).</summary>
    public static string ShadowSetSuffix(string shadow) => (shadow == AnnualizedShadow ? LeakRateObserver.MethodAnnualizing : "rolling") + ShadowSuffix;
}

/// <summary>
/// Run 14 R3 (RC6, F1326; unit seam U4): the provisional decision of an undetermined appliance. The presumed-rule-set run is never the record:
/// it answers <c>provisional_exceeds</c> only when the presumed result exceeds AND the advisory says likely covered; an exceeding presumed result
/// without that advisory is unknown; any other presumed state is passed through. It never answers <c>exceeds</c>.
/// </summary>
public static class ProvisionalResultRules
{
    public static string DecideState(string presumedState, bool likelyCovered)
    {
        if (presumedState == LeakRateStates.Exceeds) return likelyCovered ? LeakRateStates.ProvisionalExceeds : LeakRateStates.Unknown;
        return string.IsNullOrEmpty(presumedState) ? LeakRateStates.Unknown : presumedState;
    }
}

/// <summary>Run 14 R3 (spec 7): the result labels shown on screen (never "violation", "compliant" or "approved").</summary>
public static class LeakRateLabels
{
    public const string ShadowAvailable = "Shadow result, not the record";
    public const string ShadowNotAvailable = "Shadow result not available, content not approved (not the record)";
    public const string ShadowNoMethod = "Shadow result not available, no leak-rate method at the site (not the record)";
    public const string Provisional = "Provisional result under the presumed rule set, not the record";

    public static string State(string state) => state switch
    {
        LeakRateStates.Exceeds => "Exceeds",
        LeakRateStates.DoesNotExceed => "Does not exceed",
        LeakRateStates.NeedsReview => "Needs review",
        LeakRateStates.NotRequired => "Not required",
        LeakRateStates.ProvisionalExceeds => "Provisionally exceeds (not the record)",
        _ => "Unknown",
    };
}

/// <summary>
/// Run 14 R3 (REF-23, REF-24, REF-25; spec 3.1, 4 LeakRateResultService, 9 H2; F1323, F1324, F1326, F1346): the one result read of a transaction.
/// It interprets the stored run (the decision is the stored state and exceeds_flag; the display and exact rates are the run's own text, never
/// recomputed), derives the state of a transaction without a run (R2's reason vocabulary from refrigerant.rate.not_run), lists the restated
/// chain, and adds two sections that are never the record: the gray shadow result (RR9) and the provisional result of an undetermined appliance
/// likely covered (RC6). Read only. Site scope: a transaction outside the caller's sites or of another organization is the unknown-id 404.
/// </summary>
public sealed class LeakRateResultService(AppDbContext db, RefrigerantAccess access, ApplianceReads appliances, ICalculationRegistry registry)
{
    public const string EntityName = "Calculation";

    public async Task<LeakRateResultView> GetAsync(Guid transactionId, CancellationToken ct = default)
    {
        var tx = await db.Set<RefrigerantTransaction>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == transactionId, ct) ?? throw new NotFoundException(EntityName);
        if (!await access.HasAsync(Actions.View, tx.SiteId, ct)) throw new NotFoundException(EntityName);
        var runs = await RunsOfAsync(transactionId, ct);
        var official = runs.Where(r => LeakRateCalculations.IsOfficial(r.Calculation)).ToList();
        var shadow = ShadowOf(runs, official.Count == 0 ? null : official[^1].Calculation, await SiteMethodAsync(tx, ct));
        if (official.Count == 0)
        {
            if (tx.Direction != RV.DirectionAdd || tx.ReversesId is not null) throw new NotFoundException(EntityName);
            return await DeriveWithoutRunAsync(tx, shadow, ct);
        }

        var successors = official.Where(r => r.SupersedesRunId is not null).ToDictionary(r => r.SupersedesRunId!.Value, r => r.Id);
        var head = official.Last(r => !successors.ContainsKey(r.Id));
        var results = Map(head.Results);
        var inputs = Map(head.Inputs);
        var parameters = Map(head.Parameters);
        var state = results.GetValueOrDefault("state") ?? LeakRateStates.Unknown;
        var steps = results.Where(p => p.Key.StartsWith("step", StringComparison.Ordinal)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var byId = official.ToDictionary(r => r.Id);
        var restated = new List<RestatedItemView>();
        foreach (var r in official.Where(r => r.SupersedesRunId is { } s && byId.ContainsKey(s)))
        {
            var o = Map(byId[r.SupersedesRunId!.Value].Results);
            var n = Map(r.Results);
            restated.Add(new RestatedItemView(r.SupersedesRunId!.Value, r.Id, o.GetValueOrDefault("state") ?? LeakRateStates.Unknown, n.GetValueOrDefault("state") ?? LeakRateStates.Unknown,
                o.GetValueOrDefault("rate_percent"), n.GetValueOrDefault("rate_percent"), r.ActorKind, r.Reason, r.RecordedAt));
        }

        ProvisionalResultView? provisional = null;
        if (inputs.GetValueOrDefault("rule_set") == ApplianceReads.RuleSetUndetermined && state != LeakRateStates.Exceeds)
            provisional = await ProvisionalAsync(tx, head, official.Where(r => r.Id != head.Id).ToList(), ct);

        return new LeakRateResultView(tx.Id, tx.ApplianceAssetId, tx.SiteId, head.Calculation, state, results.GetValueOrDefault("state_reason"),
            Number(results, "rate_percent"), Number(results, "rate_percent_exact"), parameters.GetValueOrDefault("limit"), parameters.GetValueOrDefault("rule_set") ?? inputs.GetValueOrDefault("rule_set"),
            inputs.GetValueOrDefault("category"), head.SetCode, head.SetVersion, head.Id, head.RootRunId, true, tx.OccurredAt, tx.ServiceDate, tx.SiteTimeZone, steps, results, inputs,
            [.. official.Select(r => new CalculationChainItem(r.Id, successors.TryGetValue(r.Id, out var nx) ? nx : null, r.ActorKind, r.Reason, r.RecordedAt))], restated, shadow,
            provisional, LeakRateLabels.State(state));
    }

    /// <summary>
    /// Spec 3.1 (no run): the derived state of an addition without a run, from the reason R2 audited (refrigerant.rate.not_run: method_not_chosen,
    /// parameters_not_approved, actor_not_permitted); never a zero rate.
    /// </summary>
    public async Task<LeakRateResultView> DeriveWithoutRunAsync(RefrigerantTransaction tx, ShadowResultView? shadow, CancellationToken ct)
    {
        var reason = await NotRunReasonAsync(tx.Id, ct) ?? LeakRateStates.NotRun;
        var empty = new Dictionary<string, string>(StringComparer.Ordinal);
        return new LeakRateResultView(tx.Id, tx.ApplianceAssetId, tx.SiteId, null, LeakRateStates.Unknown, reason, null, null, null, null, null, null, null, null, null, false,
            tx.OccurredAt, tx.ServiceDate, tx.SiteTimeZone, empty, empty, empty, [], [], shadow, null, LeakRateLabels.State(LeakRateStates.Unknown));
    }

    /// <summary>The R2 reason of the latest refrigerant.rate.not_run row of a transaction (null when none).</summary>
    public async Task<string?> NotRunReasonAsync(Guid transactionId, CancellationToken ct) =>
        await db.Database.SqlQuery<string>($"""
            SELECT a.new_value ->> 'reason' AS "Value" FROM audit.audit_event a
            WHERE a.action = {RefrigerantR2Events.RateNotRun} AND a.entity_id = {transactionId}
            ORDER BY a.occurred_at DESC, a.seq DESC LIMIT 1
            """).FirstOrDefaultAsync(ct);

    // ------------------------------------------------------------------------------------------- shadow (RR9, REF-25)

    private static ShadowResultView? ShadowOf(IReadOnlyList<RunRow> runs, string? official, string? siteMethod)
    {
        var shadows = runs.Where(r => LeakRateCalculations.IsShadow(r.Calculation)).ToList();
        var superseded = shadows.Where(r => r.SupersedesRunId is not null).Select(r => r.SupersedesRunId!.Value).ToHashSet();
        var current = shadows.LastOrDefault(r => !superseded.Contains(r.Id));
        if (current is not null)
        {
            var res = Map(current.Results);
            return new ShadowResultView(current.Calculation, true, res.GetValueOrDefault("state"), res.GetValueOrDefault("state_reason"), Number(res, "rate_percent"),
                Number(res, "rate_percent_exact"), current.Id, LeakRateLabels.ShadowAvailable, null);
        }

        var name = official is not null ? LeakRateCalculations.OtherShadow(official)
            : siteMethod is LeakRateObserver.MethodAnnualizing or LeakRateObserver.MethodRolling ? LeakRateCalculations.ShadowOfMethod(siteMethod) : null;
        return name is null
            ? new ShadowResultView(null, false, null, null, null, null, null, LeakRateLabels.ShadowNoMethod, RefrigerantR2Codes.NotRunMethod)
            : new ShadowResultView(name, false, null, null, null, null, null, LeakRateLabels.ShadowNotAvailable, RefrigerantR2Codes.NotRunParameters);
    }

    private async Task<string?> SiteMethodAsync(RefrigerantTransaction tx, CancellationToken ct) =>
        tx.ServiceDate is { } day ? (await PackSettingReads.ResolveAsync(db, access.Pack.PackCode, tx.SiteId, LeakRateObserver.MethodSetting, day, ct)).Text : null;

    // ------------------------------------------------------------------------------------------- provisional (RC6, F1326)

    /// <summary>
    /// RC6 / F1326: an undetermined appliance whose advisory says likely covered on the service date is evaluated under the presumed rule set (the
    /// approved set of that rule set, category and method in force on the date), purely (no run, no event, nothing stored): a non-record result.
    /// Null when the advisory names no single likely set, no set is approved, or the calculation cannot evaluate the inputs.
    /// </summary>
    private async Task<ProvisionalResultView?> ProvisionalAsync(RefrigerantTransaction tx, RunRow head, IReadOnlyList<RunRow> others, CancellationToken ct)
    {
        if (tx.ServiceDate is not { } day) return null;
        var values = await appliances.ValuesAsync(tx.ApplianceAssetId, day, ct);
        var advisory = await appliances.AdvisoryCoreAsync(values, day, ct);
        if (advisory.LikelyRuleSet is not { } presumed) return null;
        var inputs = Map(head.Inputs);
        var category = inputs.GetValueOrDefault("category");
        if (string.IsNullOrEmpty(category) || category == "unknown") return null;
        var suffix = head.Calculation == LeakRateObserver.CalcRolling ? "rolling" : LeakRateObserver.MethodAnnualizing;
        var code = $"{LeakRateObserver.SetPrefix}{presumed}.{category}.{suffix}";
        var set = await db.Set<CalcParameterSet>().AsNoTracking()
            .Where(s => s.Code == code && s.Status == CalcParameterSetStates.Approved && s.EffectiveFrom <= day && (s.EffectiveTo == null || s.EffectiveTo > day))
            .OrderByDescending(s => s.SetVersion).FirstOrDefaultAsync(ct);
        var calc = registry.Find(head.Calculation, head.Version);
        if (set is null || calc is null) return null;
        inputs = new Dictionary<string, string>(inputs, StringComparer.Ordinal) { ["rule_set"] = ApplianceReads.RuleSetPrefixValue + presumed };
        var current = others.Where(r => !others.Any(s => s.SupersedesRunId == r.Id) && r.OccurredAt < head.OccurredAt).OrderBy(r => r.OccurredAt).ThenBy(r => r.Id)
            .Select(r => new CalcPriorRun(r.Id, r.OccurredAt, Map(r.Inputs), Map(r.Results))).ToList();
        IReadOnlyDictionary<string, string> res;
        try
        {
            res = calc.Calculate(new CalcArgs(inputs, calc.Descriptor.Inputs), new CalcArgs(Map(set.Parameters), calc.Descriptor.Parameters), current);
        }
        catch (Exception e) when (e is CalcInputException or DomainException or FormatException)
        {
            return null;
        }

        var state = ProvisionalResultRules.DecideState(res.GetValueOrDefault("state") ?? LeakRateStates.Unknown, true);
        return new ProvisionalResultView(state, presumed, Number(res, "rate_percent"), Number(res, "rate_percent_exact"), LeakRateLabels.Provisional);
    }

    // ------------------------------------------------------------------------------------------- support

    private static string? Number(IReadOnlyDictionary<string, string> d, string key) => d.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v) ? v : null;

    public static Dictionary<string, string> Map(string json)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        if (JsonNode.Parse(json) is not JsonObject o) return d;
        foreach (var p in o)
        {
            if (p.Value is null) continue;
            d[p.Key] = p.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : p.Value.ToJsonString();
        }

        return d;
    }

    /// <summary>Every leak-rate run (official and shadow; never the seasonal check) whose input transaction_id names the transaction.</summary>
    internal async Task<List<RunRow>> RunsOfAsync(Guid transactionId, CancellationToken ct)
    {
        var key = transactionId.ToString("D");
        return await db.Database.SqlQuery<RunRow>($"""
            SELECT r.id AS "Id", r.calculation_name AS "Calculation", r.calculation_version AS "Version", r.inputs::text AS "Inputs", r.results::text AS "Results",
                   r.supersedes_run_id AS "SupersedesRunId", r.root_run_id AS "RootRunId", r.actor_kind AS "ActorKind", r.correction_reason AS "Reason", r.created_at AS "RecordedAt",
                   r.occurred_at AS "OccurredAt", s.code AS "SetCode", s.set_version AS "SetVersion", s.parameters::text AS "Parameters"
            FROM app.calc_run r JOIN app.calc_parameter_set s ON s.org_id = r.org_id AND s.id = r.parameter_set_id
            WHERE r.inputs ->> 'transaction_id' = {key} AND r.calculation_name <> {LeakRateObserver.CalcSeasonal}
            ORDER BY r.created_at, r.id
            """).ToListAsync(ct);
    }

    internal sealed class RunRow
    {
        public Guid Id { get; set; }
        public string Calculation { get; set; } = "";
        public int Version { get; set; }
        public string Inputs { get; set; } = "{}";
        public string Results { get; set; } = "{}";
        public Guid? SupersedesRunId { get; set; }
        public Guid RootRunId { get; set; }
        public string ActorKind { get; set; } = "";
        public string? Reason { get; set; }
        public DateTimeOffset RecordedAt { get; set; }
        public DateTimeOffset OccurredAt { get; set; }
        public string SetCode { get; set; } = "";
        public int SetVersion { get; set; }
        public string Parameters { get; set; } = "{}";
    }
}

/// <summary>
/// Run 14 R3 (REF-24; spec 5, 8 screen 2, T4): GET /refrigerant/appliances/{id}/results: the appliance's official leak-rate series, "as calculated"
/// and "restated" side by side (a superseded run stays listed with the run that restated it, who and why). asCalculatedOn shows the series as it
/// stood at the end of that site-local day. Read only; the appliance's site scope (unknown-id 404).
/// </summary>
public sealed class ApplianceResultReads(AppDbContext db, ApplianceReads appliances)
{
    public async Task<IReadOnlyList<ApplianceResultItem>> ListAsync(Guid applianceId, DateOnly? asCalculatedOn, bool includeSuperseded, CancellationToken ct = default)
    {
        var a = await appliances.VisibleAsync(applianceId, ct);
        var series = LeakRateObserver.SeriesKey(a.Id);
        var rows = await db.Database.SqlQuery<SeriesRow>($"""
            SELECT r.id AS "Id", r.calculation_name AS "Calculation", r.inputs::text AS "Inputs", r.results::text AS "Results", r.supersedes_run_id AS "SupersedesRunId",
                   r.actor_kind AS "ActorKind", r.correction_reason AS "Reason", r.created_at AS "RecordedAt", r.occurred_at AS "OccurredAt", r.as_of_date AS "AsOfDate"
            FROM app.calc_run r
            WHERE r.series_key = {series} AND r.calculation_name = ANY({LeakRateCalculations.Official})
            ORDER BY r.occurred_at, r.created_at, r.id
            """).ToListAsync(ct);
        if (asCalculatedOn is { } day)
        {
            var end = SiteDateMath.ResolveLocalTime(day.AddDays(1), TimeOnly.MinValue, a.SiteTimeZone);
            rows = rows.Where(r => r.RecordedAt < end).ToList();
        }

        var successor = rows.Where(r => r.SupersedesRunId is not null).GroupBy(r => r.SupersedesRunId!.Value).ToDictionary(g => g.Key, g => g.First());
        var list = new List<ApplianceResultItem>();
        foreach (var r in rows)
        {
            // a superseded run is shown "restated by" its successor: who restated it (actor kind) and why (reason); a current run shows its own
            var superseded = successor.TryGetValue(r.Id, out var next);
            var by = next?.Id;
            var actorKind = next?.ActorKind ?? r.ActorKind;
            var reason = next is not null ? next.Reason : r.Reason;
            if (superseded && !includeSuperseded) continue;
            var inputs = LeakRateResultService.Map(r.Inputs);
            var results = LeakRateResultService.Map(r.Results);
            _ = Guid.TryParse(inputs.GetValueOrDefault("transaction_id"), out var tx);
            list.Add(new ApplianceResultItem(tx, r.Id, r.AsOfDate, r.OccurredAt, r.Calculation, results.GetValueOrDefault("state") ?? LeakRateStates.Unknown, results.GetValueOrDefault("state_reason"),
                results.GetValueOrDefault("rate_percent"), results.GetValueOrDefault("rate_percent_exact"), superseded, by, r.SupersedesRunId, actorKind, reason, r.RecordedAt,
                r.ActorKind));
        }

        return list;
    }

    private sealed class SeriesRow
    {
        public Guid Id { get; set; }
        public string Calculation { get; set; } = "";
        public string Inputs { get; set; } = "{}";
        public string Results { get; set; } = "{}";
        public Guid? SupersedesRunId { get; set; }
        public string ActorKind { get; set; } = "";
        public string? Reason { get; set; }
        public DateTimeOffset RecordedAt { get; set; }
        public DateTimeOffset OccurredAt { get; set; }
        public DateOnly AsOfDate { get; set; }
    }
}

/// <summary>
/// Run 14 R3 (REF-31 to REF-35; spec 5, 8 screen 3, T8): GET /refrigerant/appliances/{id}/clocks: the deadline clocks hanging from the appliance's
/// pack records (the review-task clocks of its exceedance records, RR12) and the appliance's own clocks, with the template version and its
/// effective date, the zone stored at the start, days left in that zone, the pause history (both dates) and the lines saying what does not
/// pause. Read only (database truth); the appliance's site scope.
/// </summary>
public sealed class ApplianceClockReads(AppDbContext db, ApplianceReads appliances, IClock clock, ExceedanceContent content)
{
    /// <summary>Spec 7 content line (counsel to confirm, Q8): the leak inspection schedule keeps running while the appliance is mothballed (RR18).</summary>
    public const string InspectionNotPaused = "The leak inspection schedule is not paused by mothballing (counsel to confirm).";

    public async Task<ApplianceClocksView> GetAsync(Guid applianceId, CancellationToken ct = default)
    {
        var a = await appliances.VisibleAsync(applianceId, ct);
        var rows = await db.Database.SqlQuery<ClockRow>($"""
            SELECT k.id AS "Id", t.code AS "Code", t.name AS "Name", k.clock_template_version AS "Version", v.effective_from AS "EffectiveFrom", k.start_local_date AS "StartLocalDate",
                   k.due_local_date AS "DueLocalDate", k.site_tz_id AS "Zone", coalesce(k.deadline_status, k.state) AS "Status", coalesce(v.pause_allowed, false) AS "PauseAllowed",
                   v.pause_event_code AS "PauseCode", k.subject_kind AS "SubjectKind", k.subject_id AS "SubjectId", k.second_input_local_date AS "SecondInput"
            FROM app.work_order_clock k
            JOIN app.clock_template t ON t.org_id = k.org_id AND t.id = k.clock_template_id
            LEFT JOIN app.clock_template_version v ON v.org_id = t.org_id AND v.template_id = t.id AND v.version = k.clock_template_version
            WHERE k.rule_type = 'deadline'
              AND ((k.subject_kind = 'asset' AND k.subject_id = {a.Id})
                   OR (k.subject_kind = 'pack_record' AND EXISTS (SELECT 1 FROM app.pack_record p WHERE p.org_id = k.org_id AND p.id = k.subject_id AND p.asset_id = {a.Id}))
                   OR (k.subject_kind = 'review_task' AND EXISTS (SELECT 1 FROM app.review_task r JOIN app.pack_record p ON p.org_id = r.org_id AND p.id = r.subject_id
                       WHERE r.org_id = k.org_id AND r.clock_id = k.id AND r.subject_kind = 'pack_record' AND p.asset_id = {a.Id})))
            ORDER BY k.created_at, k.id
            """).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToArray();
        List<PauseRow> pauses = ids.Length == 0 ? new List<PauseRow>() : await db.Database.SqlQuery<PauseRow>($"""
            SELECT p.clock_id AS "ClockId", p.paused_at AS "PausedAt", p.resumed_at AS "ResumedAt", p.days_shifted AS "DaysShifted", p.due_before::text AS "DueBefore",
                   p.due_after::text AS "DueAfter"
            FROM app.work_order_clock_pause p WHERE p.clock_id = ANY({ids}) ORDER BY p.paused_at
            """).ToListAsync(ct);
        var items = new List<ApplianceClockItem>();
        var root = await content.ContentAsync(a.SiteId, ct);
        var notPaused = new List<string> { InspectionNotPaused };
        foreach (var r in rows)
        {
            var zone = r.Zone ?? a.SiteTimeZone;
            var item = ExceedanceContent.ClockItem(root, r.Code);
            int? left = r.DueLocalDate is { } due ? due.DayNumber - SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone).DayNumber : null;
            var history = pauses.Where(p => p.ClockId == r.Id)
                .Select(p => new ApplianceClockPause(p.PausedAt, p.ResumedAt, p.DaysShifted, DateOf(p.DueBefore), DateOf(p.DueAfter))).ToList();
            var pausable = r.PauseAllowed && r.PauseCode is not null;
            if (!pausable && r.Status is not ("closed" or "satisfied" or "cancelled")) notPaused.Add($"{r.Name} ({r.Code}) does not pause when the appliance is mothballed.");
            items.Add(new ApplianceClockItem(r.Id, r.Code, r.Name, r.Version, r.EffectiveFrom, r.StartLocalDate, r.DueLocalDate, zone, r.Status ?? "running", left, pausable,
                r.SubjectKind, r.SubjectId, history, (string?)item?["citation"], (string?)item?["counting_status"], Lines(item, r)));
        }

        return new ApplianceClocksView(a.Id, items, notPaused);
    }

    /// <summary>Run 14 R5 (REF-53-AC3): a capped month clock names both dates (the length from the start, the cap from the second input), from content.</summary>
    private static List<string>? Lines(System.Text.Json.Nodes.JsonObject? item, ClockRow r)
    {
        if (item is null || (string?)item["kind"] != "capped" || r.StartLocalDate is not { } start || (string?)item["unit"] != "months") return null;
        var lines = new List<string>();
        if ((int?)item["value"] is { } months) lines.Add($"Length: {start.AddMonths(months).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        if ((int?)item["cap_months"] is { } cap && r.SecondInput is { } second) lines.Add($"Cap: {second.AddMonths(cap).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        return lines;
    }

    private static DateOnly? DateOf(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        var text = s.Length >= "yyyy-MM-dd".Length ? s[.."yyyy-MM-dd".Length] : s;
        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    private sealed class ClockRow
    {
        public Guid Id { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public int? Version { get; set; }
        public DateOnly? EffectiveFrom { get; set; }
        public DateOnly? StartLocalDate { get; set; }
        public DateOnly? DueLocalDate { get; set; }
        public string? Zone { get; set; }
        public string? Status { get; set; }
        public bool PauseAllowed { get; set; }
        public string? PauseCode { get; set; }

        public DateOnly? SecondInput { get; set; }
        public string SubjectKind { get; set; } = "";
        public Guid? SubjectId { get; set; }
    }

    private sealed class PauseRow
    {
        public Guid ClockId { get; set; }
        public DateTimeOffset PausedAt { get; set; }
        public DateTimeOffset? ResumedAt { get; set; }
        public int? DaysShifted { get; set; }
        public string? DueBefore { get; set; }
        public string? DueAfter { get; set; }
    }
}

/// <summary>
/// Run 14 R3 (H5; RR11, F1352): a run that exceeds and was produced by a recompute or a catch-up (no person posted it) becomes a CANDIDATE only:
/// when the exceedance record locator finds no record for exceedance:&lt;appliance&gt;:&lt;root run&gt;, refrigerant.exceedance.candidate_found is
/// written and the audience of ref_exceedance_candidate is told, in the caller's transaction. Nothing is created on the regulated side (no record,
/// work order, clock or addendum); a person confirms in R4. Once per root run (an earlier candidate row of the root is never repeated).
/// </summary>
public sealed class ExceedanceCandidates(AppDbContext db, IExceedanceRecordLocator locator, IAuditWriter audit, IAudienceNotifier notices)
{
    public const string ReasonRecompute = "recompute";
    public const string ReasonCatchUp = "catch_up";

    public async Task<bool> RaiseAsync(Guid applianceId, Guid siteId, Guid runId, Guid rootRunId, string? occurredOn, string reason, CancellationToken ct)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (await locator.FindAsync(orgId, applianceId, rootRunId, ct) is not null) return false;
        var root = rootRunId.ToString("D");
        var seen = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM audit.audit_event a WHERE a.action = {RefrigerantR3Events.CandidateFound} AND a.new_value ->> 'root_run_id' = {root} LIMIT 1
            """).AnyAsync(ct);
        if (seen) return false;
        var sourceRef = ExceedanceSourceRefs.Of(applianceId, rootRunId);
        await audit.WriteAsync(new AuditEntry(RefrigerantR3Events.CandidateFound, RefrigerantEntityTypes.Asset, applianceId, null,
            new { appliance_id = applianceId, run_id = runId, root_run_id = rootRunId, source_ref = sourceRef, occurred_on = occurredOn, reason }, null, SiteId: siteId), ct);
        await notices.SendAsync(RefrigerantR3Notices.ExceedanceCandidate, siteId, new Dictionary<string, string>
        {
            ["subject"] = "A recalculation found a possible exceedance to review", ["body"] = $"Appliance result of {occurredOn} now exceeds; a person reviews and confirms it.",
            ["occurred_on"] = occurredOn ?? string.Empty,
        }, RefrigerantEntityTypes.Asset, applianceId, $"refrigerant.candidate:{rootRunId:N}", null, ct);
        return true;
    }
}

/// <summary>
/// Run 14 R3 (REF-24; spec 2.6, 3.2, 4 RestatementNoticeJob; F1323, F1352): the restatement read model and its notice, run per organization by the
/// Worker as the system job. Each (old run, new run) supersession of an appliance's official leak-rate series not yet recorded gets ONE
/// app.refrigerant_restatement row (the unique pair is the idempotency claim) with the trigger (late entry, charge correction, reversal or
/// content), the PEN-09 request that produced it, both states and exact rates. A pair whose state changed is audited refrigerant.status.restated
/// and told to the audience of ref_status_restated; a new run that now exceeds where the old did not is a candidate only (H5). Everything of a
/// cycle is one transaction (a refused audit row rolls the rows and notices back; the next cycle writes them). It never writes on a regulated
/// record (F1352: a person's confirm does, in R4).
/// </summary>
public sealed class RestatementNotices(AppDbContext db, IAuditWriter audit, IAudienceNotifier notices, ExceedanceCandidates candidates, IActorContext actor,
    ILogger<RestatementNotices> log)
{
    private const int MaxPairs = 500;
    private const string LateEntryReasonPrefix = "Recomputed after late entry ";

    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var written = 0;
        // Run 14 review fix R3-2: keyset pages (created_at, id) past the pairs that cannot be recorded (an unparseable series key, a pair the
        // database refuses), so a recordable pair behind a full page of them is still written; at most MaxPairs rows are written per cycle
        var afterAt = DateTimeOffset.MinValue;
        var afterId = Guid.Empty;
        while (written < MaxPairs)
        {
            var pairs = await db.Database.SqlQuery<PairRow>($"""
                SELECT n.id AS "NewId", o.id AS "OldId", n.calculation_name AS "Calculation", n.series_key AS "SeriesKey", n.site_id AS "SiteId", n.root_run_id AS "RootRunId",
                       n.results::text AS "NewResults", o.results::text AS "OldResults", n.inputs::text AS "NewInputs", o.inputs::text AS "OldInputs", n.correction_reason AS "Reason",
                       n.created_at AS "CreatedAt"
                FROM app.calc_run n JOIN app.calc_run o ON o.org_id = n.org_id AND o.id = n.supersedes_run_id
                WHERE n.calculation_name = ANY({LeakRateCalculations.Official}) AND n.series_key LIKE 'appliance:%'
                  AND (n.created_at, n.id) > ({afterAt}, {afterId})
                  AND NOT EXISTS (SELECT 1 FROM app.refrigerant_restatement x WHERE x.org_id = n.org_id AND x.old_run_id = o.id AND x.new_run_id = n.id)
                ORDER BY n.created_at, n.id
                LIMIT {MaxPairs}
                """).ToListAsync(ct);
            if (pairs.Count == 0) break;
            (afterAt, afterId) = (pairs[^1].CreatedAt, pairs[^1].NewId);
            written += await PageAsync(orgId, pairs, MaxPairs - written, ct);
            if (pairs.Count < MaxPairs) break;
        }

        return written;
    }

    private async Task<int> PageAsync(Guid orgId, List<PairRow> pairs, int room, CancellationToken ct)
    {
        var written = 0;
        foreach (var p in pairs)
        {
            if (written >= room) break;
            if (!Guid.TryParse(p.SeriesKey["appliance:".Length..], out var appliance)) continue;
            var oldResults = LeakRateResultService.Map(p.OldResults);
            var newResults = LeakRateResultService.Map(p.NewResults);
            var newInputs = LeakRateResultService.Map(p.NewInputs);
            var (kind, requestId, triggerRef) = await TriggerAsync(p, LeakRateResultService.Map(p.OldInputs), newInputs, ct);
            var oldState = State(oldResults);
            var newState = State(newResults);
            var site = p.SiteId ?? await db.Set<RefrigerantTransaction>().AsNoTracking().Where(t => t.ApplianceAssetId == appliance).Select(t => t.SiteId).FirstAsync(ct);
            var now = await DbClock.NowAsync(db, ct);
            var row = new RefrigerantRestatement
            {
                OrgId = orgId, Id = Ids.New(), RecomputeRequestId = requestId, ApplianceAssetId = appliance, SiteId = site, OldRunId = p.OldId, NewRunId = p.NewId,
                OldState = oldState, NewState = newState, OldRateExact = Exact(oldResults), NewRateExact = Exact(newResults), StatusChanged = oldState != newState,
                TriggerKind = kind, TriggerRef = triggerRef, CreatedAt = now, CreatedBy = actor.ActorId, UpdatedAt = now, UpdatedBy = actor.ActorId,
            };
            if (!await InsertAsync(row, ct)) continue;
            written++;
            if (row.StatusChanged)
            {
                await audit.WriteAsync(new AuditEntry(RefrigerantR3Events.StatusRestated, V3.RestatementEntityType, row.Id, new { state = oldState, rate_exact = row.OldRateExact },
                    new
                    {
                        appliance_id = appliance, old_state = oldState, new_state = newState, old_rate_exact = row.OldRateExact, new_rate_exact = row.NewRateExact,
                        old_rate = oldResults.GetValueOrDefault("rate_percent"), new_rate = newResults.GetValueOrDefault("rate_percent"), trigger_kind = kind, trigger_ref = triggerRef,
                        old_run_id = p.OldId, new_run_id = p.NewId, recompute_request_id = requestId, transaction_id = newInputs.GetValueOrDefault("transaction_id"),
                        occurred_on = newInputs.GetValueOrDefault("addition_date"),
                    }, null, SiteId: site), ct);
                await notices.SendAsync(RefrigerantR3Notices.StatusRestated, site, new Dictionary<string, string>
                {
                    ["subject"] = "A refrigerant leak-rate result was restated",
                    ["body"] = $"The result of {newInputs.GetValueOrDefault("addition_date")} changed from {LeakRateLabels.State(oldState)} to {LeakRateLabels.State(newState)} after a recalculation.",
                }, RefrigerantEntityTypes.Asset, appliance, $"refrigerant.restated:{p.OldId:N}:{p.NewId:N}", null, ct);
            }

            if (newState == LeakRateStates.Exceeds && oldState != LeakRateStates.Exceeds)
                await candidates.RaiseAsync(appliance, site, p.NewId, p.RootRunId, newInputs.GetValueOrDefault("addition_date"), ExceedanceCandidates.ReasonRecompute, ct);
        }

        return written;
    }

    /// <summary>
    /// The trigger of a pair: a PEN-09 recompute names its trigger run in the reason (a reversal when that run is voided, a charge correction when it
    /// superseded a run with another full charge, else a late entry); a direct supersession is a reversal (voided), a charge correction (another
    /// full charge) or content. The request is the PEN-09 request of the trigger run (or the one this run queued).
    /// </summary>
    private async Task<(string Kind, Guid? Request, Guid? Ref)> TriggerAsync(PairRow p, Dictionary<string, string> oldInputs, Dictionary<string, string> newInputs, CancellationToken ct)
    {
        static Guid? TxOf(Dictionary<string, string> i) => Guid.TryParse(i.GetValueOrDefault("transaction_id"), out var g) ? g : null;
        if (p.Reason is { } reason && reason.StartsWith(LateEntryReasonPrefix, StringComparison.Ordinal) && Guid.TryParse(reason[LateEntryReasonPrefix.Length..].Trim(), out var trigger))
        {
            var request = await db.Set<CalcRecomputeRequest>().AsNoTracking().Where(r => r.TriggerRunId == trigger && r.SeriesKey == p.SeriesKey).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
            var t = await db.Set<CalcRun>().AsNoTracking().Where(r => r.Id == trigger).Select(r => new { r.Inputs, r.SupersedesRunId }).SingleOrDefaultAsync(ct);
            var ti = t is null ? [] : LeakRateResultService.Map(t.Inputs);
            var kind = V3.TriggerLateEntry;
            if (ti.GetValueOrDefault("voided") == "true") kind = V3.TriggerReversal;
            else if (t?.SupersedesRunId is { } prior)
            {
                var pi = LeakRateResultService.Map(await db.Set<CalcRun>().AsNoTracking().Where(r => r.Id == prior).Select(r => r.Inputs).SingleAsync(ct));
                if (pi.GetValueOrDefault("full_charge_pounds") != ti.GetValueOrDefault("full_charge_pounds")) kind = V3.TriggerChargeCorrection;
            }

            return (kind, request, TxOf(ti));
        }

        var own = await db.Set<CalcRecomputeRequest>().AsNoTracking().Where(r => r.TriggerRunId == p.NewId).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
        if (newInputs.GetValueOrDefault("voided") == "true" && oldInputs.GetValueOrDefault("voided") != "true") return (V3.TriggerReversal, own, TxOf(newInputs));
        if (newInputs.GetValueOrDefault("full_charge_pounds") != oldInputs.GetValueOrDefault("full_charge_pounds")) return (V3.TriggerChargeCorrection, own, TxOf(newInputs));
        return (V3.TriggerContent, own, TxOf(newInputs));
    }

    /// <summary>
    /// Inserts the pair under a savepoint. A pair the database refuses only because it has no recompute request (ck_refrigerant_restatement_request:
    /// a direct charge correction or reversal without later runs) is skipped and logged, never half-written; it is retried each cycle.
    /// </summary>
    private async Task<bool> InsertAsync(RefrigerantRestatement row, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction;
        var point = "restatement_" + row.Id.ToString("N");
        if (tx is not null) await tx.CreateSavepointAsync(point, ct);
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23514", ConstraintName: "ck_refrigerant_restatement_request" } or PostgresException { SqlState: "23505" })
        {
            db.Entry(row).State = EntityState.Detached;
            if (tx is not null) await tx.RollbackToSavepointAsync(point, ct);
            log.LogWarning("Restatement pair {OldRunId} -> {NewRunId} not recorded ({SqlState})", row.OldRunId, row.NewRunId, (e.InnerException as PostgresException)?.SqlState);
            return false;
        }
    }

    private static string State(Dictionary<string, string> results)
    {
        var s = results.GetValueOrDefault("state");
        return s is not null && V3.ResultStates.Contains(s) ? s : LeakRateStates.Unknown;
    }

    private static string? Exact(Dictionary<string, string> results) =>
        results.TryGetValue("rate_percent_exact", out var v) && decimal.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _) ? v : null;

    private sealed class PairRow
    {
        public Guid NewId { get; set; }
        public Guid OldId { get; set; }
        public string Calculation { get; set; } = "";
        public string SeriesKey { get; set; } = "";
        public Guid? SiteId { get; set; }
        public Guid RootRunId { get; set; }
        public string NewResults { get; set; } = "{}";
        public string OldResults { get; set; } = "{}";
        public string NewInputs { get; set; } = "{}";
        public string OldInputs { get; set; } = "{}";
        public string? Reason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
    }
}

/// <summary>
/// Run 14 R3 (REF-23-AC3; spec 4 LeakRateCatchUpService; F1325: R2's refresh flow wins): after content is approved, a person runs the pending
/// (run-less) additions of an appliance in occurred-at order through R2's refresh; an exceeding run it produced is a candidate only (H5).
/// Person only (the refresher's guard); never called by a rule, import, sync or the Worker.
/// </summary>
public sealed class LeakRateCatchUpService(RefrigerantCalculationRefresher refresher)
{
    public Task<IReadOnlyList<Guid>> CatchUpAsync(Guid applianceId, CancellationToken ct = default) => refresher.RefreshAsync(applianceId, ct);
}

/// <summary>
/// Run 14 R3 (spec 4 RefrigerantReviewSubjects, 9 H4, H6; RR12, RR13; F1351): the review-event subjects of the pack's review-task clocks.
/// A calculation event of an appliance series: the subject is the exceedance record the locator finds for exceedance:&lt;appliance&gt;:&lt;root&gt;
/// (none: an empty list, the starter refuses no_record), the start is the addition's occurred-at, and the site-local start date and zone come
/// from the transaction stamp (never the site's zone of today, RR13). An entry event of a pack record (records.packentry.added): the subject is
/// the record and the start date is the earlier of the test date and the normal-operation date (OQ2). Templates of another pack: null.
/// </summary>
public sealed class RefrigerantReviewSubjects(AppDbContext db, RefrigerantPackIdentity pack, IExceedanceRecordLocator locator) : IReviewEventSubjects
{
    private const string EntryAdded = "records.packentry.added";
    private const string PackRecordKind = "pack_record";

    public async Task<IReadOnlyList<ReviewEventSubject>?> SubjectsAsync(ReviewEventTemplate template, ReviewEventRow row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(row);
        var payload = string.IsNullOrEmpty(row.Payload) ? [] : LeakRateResultService.Map(row.Payload);
        // the pack's templates; a calculation event of the pack's own parameter sets is decided here too (its review templates are the pack's)
        var ours = template.PackCode == pack.PackCode
                   || (template.PackCode is null && row.Action == ClockEventCodes.CalculationEmitted
                       && (payload.GetValueOrDefault("parameter_set_code") ?? string.Empty).StartsWith(LeakRateObserver.SetPrefix, StringComparison.Ordinal));
        if (!ours) return null;
        if (row.Action == ClockEventCodes.CalculationEmitted) return await CalcSubjectsAsync(row, payload, ct);
        if (row.Action == EntryAdded) return await EntrySubjectsAsync(row, payload, ct);
        return null;
    }

    private async Task<IReadOnlyList<ReviewEventSubject>> CalcSubjectsAsync(ReviewEventRow row, Dictionary<string, string> payload, CancellationToken ct)
    {
        if (payload.GetValueOrDefault("subject_kind") != "asset" || !Guid.TryParse(payload.GetValueOrDefault("subject_id"), out var appliance)
            || !Guid.TryParse(payload.GetValueOrDefault("root_run_id"), out var root) || !Guid.TryParse(payload.GetValueOrDefault("run_id"), out var run)) return [];
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (await locator.FindAsync(orgId, appliance, root, ct) is not { } record) return [];
        var inputs = await db.Set<CalcRun>().AsNoTracking().Where(r => r.Id == run).Select(r => r.Inputs).SingleOrDefaultAsync(ct);
        var tx = inputs is not null && Guid.TryParse(LeakRateResultService.Map(inputs).GetValueOrDefault("transaction_id"), out var txId)
            ? await db.Set<RefrigerantTransaction>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == txId, ct)
            : null;
        var start = DateTimeOffset.TryParse(payload.GetValueOrDefault("occurred_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : tx?.OccurredAt ?? row.OccurredAt;
        var site = await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == record).Select(r => (Guid?)r.SiteId).SingleOrDefaultAsync(ct) ?? tx?.SiteId ?? row.SiteId;
        if (site is not { } siteId) return [];
        return [new ReviewEventSubject(PackRecordKind, record, siteId, start, row.Action, root, null, null, tx?.ServiceDate, tx?.SiteTimeZone)];
    }

    private async Task<IReadOnlyList<ReviewEventSubject>?> EntrySubjectsAsync(ReviewEventRow row, Dictionary<string, string> payload, CancellationToken ct)
    {
        // Run 14 R4 (H6): the entry event names its record in the payload (the audit entity is the entry)
        var recordId = Guid.TryParse(payload.GetValueOrDefault("pack_record_id"), out var pr) ? pr : row.EntityId;
        var rec = await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == recordId).Select(r => new { r.Id, r.SiteId }).SingleOrDefaultAsync(ct);
        if (rec is null) return null;
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == rec.SiteId).Select(s => s.TimeZone).SingleAsync(ct);
        var at = DateTimeOffset.TryParse(payload.GetValueOrDefault("occurred_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var o) ? o : row.OccurredAt;
        var local = SiteDateMath.ToSiteLocalDate(at, zone);
        if (DateOnly.TryParseExact(payload.GetValueOrDefault("normal_operation_date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var normal) && normal < local)
            local = normal; // OQ2 [U]: the earlier of the test date and the normal-operation date
        return [new ReviewEventSubject(PackRecordKind, rec.Id, rec.SiteId, at, row.Action, row.AuditId, null, null, local, zone)];
    }
}

/// <summary>Run 14 R3 (REF-24; spec 8 screen 7): GET /refrigerant/restatements: the restated appliances (state changed) of the caller's refrigerant.view sites, newest first. Read only.</summary>
public sealed class RestatementReads(AppDbContext db, RefrigerantAccess access)
{
    private const int MaxRows = 500;

    public async Task<IReadOnlyList<RestatementRow>> ListAsync(Guid? siteId, bool changedOnly, CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        if (siteId is { } want && sites is not null && !sites.Contains(want)) throw new NotFoundException("Site");
        var q = from r in db.Set<RefrigerantRestatement>().AsNoTracking()
                join a in db.Set<Asset>().AsNoTracking() on r.ApplianceAssetId equals a.Id
                select new { r, a.Tag, a.Name };
        if (sites is not null) q = q.Where(x => sites.Contains(x.r.SiteId));
        if (siteId is { } s) q = q.Where(x => x.r.SiteId == s);
        if (changedOnly) q = q.Where(x => x.r.StatusChanged);
        var rows = await q.OrderByDescending(x => x.r.CreatedAt).ThenByDescending(x => x.r.Id).Take(MaxRows).ToListAsync(ct);
        return [.. rows.Select(x => new RestatementRow(x.r.Id, x.r.ApplianceAssetId, x.Tag, x.Name, x.r.SiteId, x.r.OldState, x.r.NewState, x.r.OldRateExact, x.r.NewRateExact,
            x.r.TriggerKind, x.r.OldRunId, x.r.NewRunId, x.r.CreatedAt))];
    }
}
