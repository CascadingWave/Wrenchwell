using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wrenchwell.Hosting;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R3 QA helpers (QA H10; Pack C round R3: REF-23 to 26, REF-29 to 35; Functional Spec Refrigerant R3; Addendum RR9 to RR14, RC2,
/// RC3, RC5 to RC7, RC11, RC14; Developer forks F1316, F1323 to F1335, F1345, F1346, F1352), written red first before the round exists: every
/// new route is JSON over HTTP, every new column or table is SQL text, every new type is found by name, so the classes compile against the R2
/// head 44dd4340. Synthetic data only. Builds on R14 (worlds, people, clock, posts) and R14R2 (leak-rate world, posts, runs, sets). QA seams
/// (each lives here once; the Developer builds to them or raises them at Gate 4):
/// T1. Time: the R2 base date B (Y-01-02) plus offsets, or R14.Date(month, day) of the scenario year Y for the entries' calendar dates (the
///     entries' "2027" is Y). Posts are made with the clock at occurredAt + 5 minutes (R14R2.PostAtAsync).
/// T2. Result read (F1346): ONE read, GET /refrigerant/transactions/{id}/calculation, gains state, stateReason (R2 vocabulary, F1324),
///     ratePercent, ratePercentExact, thresholdExact, ruleSet, category, isCurrent, steps{}, shadow {calculation, state, ratePercent, available,
///     label "not the record", reason} and restated [{oldRunId, newRunId, oldState, newState, actorKind, reason}]. A transaction with no run
///     (derived state, spec 3.1) answers 200 with state and stateReason and runId null (R2 answered 404). The post answer's calculation is
///     never null for an addition any more: {state "unknown", stateReason "parameters_not_approved"} when no set is approved (F1324 maps
///     "pending content approval" onto R2's reason; the deferred audit is R2's refrigerant.rate.not_run, F1345 earliest precedent).
/// T3. Catch-up is R2's refresh (F1325): POST /refrigerant/appliances/{id}/calculations/refresh with X-Client-Operation-Id; a replay answers the
///     first body; audit refrigerant.rate.refreshed per run stored (the caught_up precedent).
/// T4. Appliance series: GET /refrigerant/appliances/{id}/results?includeSuperseded=true answers {items:[{transactionId, runId, occurredOn,
///     state, ratePercent, ratePercentExact, superseded, supersededByRunId, actorKind, reason}]}.
/// T5. Restatement (spec 2.6, 3.2): app.refrigerant_restatement rows; the notice job is a Worker type whose name contains RestatementNotice
///     (ending Job or Jobs) with static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken); notification types ref_status_restated
///     and ref_exceedance_candidate; audits refrigerant.status.restated and refrigerant.exceedance.candidate_found.
/// T6. The exceedance record is R4's (RR11, H3); R3 resolves it through Retention.Contracts IExceedanceRecordLocator (a null implementation
///     ships). These tests run the Worker jobs on their OWN job services (AddWrenchwell, the R9Clk mutable clock) where the locator is a
///     DispatchProxy of the interface found by name: any FindAsync whose Guid arguments include an appliance registered in
///     <see cref="LocatorProxy.Records"/> answers the registered record id, otherwise null (no_record). The stand-in record is a
///     refrigerant_retrofit pack record of the appliance (asset_id = the appliance, so the pause resolver reaches it, spec 4).
/// T7. REF clocks are review-task clocks (RR12, F1333): review template ref84.&lt;x&gt;_review hosting clock template ref84.&lt;x&gt;; clock rows are read
///     from app.work_order_clock joined to app.clock_template by code (database truth); instance events workorders.clock.* (F1345).
/// T8. Mothball (spec 2.4, F1335): POST /assets/{id}/status {status, reasonText, confirmations[]} (mothballIntervalDays from the class content
///     default when absent); pause code appliance_mothballed with filter {"new.status":"mothballed"}, resume code refrigerant_added with filter
///     {direction: "add"}. The clocks panel GET /refrigerant/appliances/{id}/clocks answers {items:[{clockId, templateCode, templateVersion,
///     startLocalDate, dueLocalDate, siteTzId, status, daysLeft, pauses[]}], notPaused:[text]}.
/// T9. Entry events (H6) before R4's exceedance layout exists: a records.packentry.added audit row on the stand-in record with top-level payload
///     keys kind, status, occurred_at and normal_operation_date is appended to the organization's audit chain as set-up SQL (the Run 12 RF4
///     seeding pattern), never asserted.
/// T10. Self-test (spec 3.4, F1328): POST /calculations/self-test (calculations.administer, X-Client-Operation-Id) answers {id, outcome, reason,
///     casesTotal, casesPassed, casesFailed, vectorSetVersion, vectorSetHash, vectorStatus, resultHash, ranAt, cases[{calculation, version,
///     caseId, passed}]}; GET /calculations/self-test/runs and /runs/{id}; app.calc_selftest_run.
/// </summary>
public static class R14R3
{
    /// <summary>
    /// Developer (F1392, disclosed): a notice goes once to EACH recipient of its audience (the content audience role, else the site
    /// Administrators, IAudienceNotifier), so "written once" is: at least one, and no recipient holds it twice (a second job cycle adds none).
    /// </summary>
    public static async Task OneNoticePerRecipientAsync(TestDatabase fx, Guid org, string type)
    {
        const string From = " FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = @t";
        var total = await fx.CountAsync(org, "SELECT count(*)" + From, ("t", type));
        var people = await fx.CountAsync(org, "SELECT count(DISTINCT n.recipient_user_id)" + From, ("t", type));
        Assert.True(total >= 1, $"{type}: the notice is written");
        Assert.Equal(people, total);
    }

    public const string SelfTest = R14.V1 + "/calculations/self-test";
    public const string SelfTestRuns = SelfTest + "/runs";

    public static string ResultsPath(Guid appliance, bool superseded = true) => $"{Appliances}/{appliance}/results" + (superseded ? "?includeSuperseded=true" : string.Empty);

    public static string ClocksPath(Guid appliance) => $"{Appliances}/{appliance}/clocks";

    public static string ImpactPath(string code, string toVersion) => $"{Templates}/{code}/impact?toVersion={toVersion}";

    // clock templates (spec 2.2, RC2, RC5, RC7, F1331 to F1333)
    public const string Repair = "ref84.repair";
    public const string Followup = "ref84.followup";
    public const string ExtensionRequest = "ref84.extension_request";
    public const string ScheduleExtension = "ref84.schedule_extension_request";
    public const string EstimateNotice = "ref84.estimate_notice";
    public const string CapComponents = "ref84.extension_cap_components";
    public const string Plan = "ref84.plan";
    public const string PlanCompletion = "ref84.plan_completion";
    public const string ReliefRequest = "ref84.relief_request";
    public const string SecondIndustrial = "ref84.second_industrial_request";
    public const string AldCalculation = "ref84.ald_calculation";
    public const string AldInstall = "ref84.ald_install";
    public const string AldInstallLegacy = "ref84.ald_install_legacy";
    public const string ChronicReport = "ref84.chronic_report";

    public static readonly string[] Ref84 =
    [
        Repair, Followup, ExtensionRequest, ScheduleExtension, EstimateNotice, CapComponents, Plan, PlanCompletion, ReliefRequest, SecondIndustrial, AldCalculation, AldInstall,
        AldInstallLegacy, ChronicReport,
    ];

    public static string ReviewOf(string clockCode) => clockCode + "_review";

    public const string PauseCode = "appliance_mothballed";
    public const string ResumeCode = "refrigerant_added";
    public const string Evacuated = "evacuated_atmospheric";
    public const string ConfirmationRequired = "status_confirmation_required";

    // calculations (RR9, F1329)
    public const string AnnualizedShadow = "leak_rate_annualized_shadow";
    public const string RollingShadow = "leak_rate_rolling_shadow";
    public const string ProvisionalExceeds = "provisional_exceeds";

    // events (spec 6; F1345 earliest precedent)
    public const string StatusRestated = "refrigerant.status.restated";
    public const string CandidateFound = "refrigerant.exceedance.candidate_found";
    public const string SelftestCompleted = "calculations.selftest.completed";
    public const string SelftestRefused = "calculations.selftest.refused";
    public const string StartRefused = "clocks.clock.start_refused";
    public const string TemplateVersioned = "clocks.template.versioned"; // F1345: the spec's clocks.template.version_added is the existing event
    public const string RecomputeCompleted = "calculations.recompute.completed";
    public const string AssetStatusChanged = "asset.status_changed";

    public static readonly string[] R3Events = [StatusRestated, CandidateFound, SelftestCompleted, SelftestRefused, StartRefused];

    // notification types (spec 2.1)
    public const string RestatedNotice = "ref_status_restated";
    public const string StartRefusedNotice = "ref_clock_start_refused";
    public const string CandidateNotice = "ref_exceedance_candidate";

    // ------------------------------------------------------------------------------------------- worlds (T1, T6)

    /// <summary>
    /// The exceedance world: R14R2.LeakWorldAsync (annualizing, comfort cooling, full charge 100.000, rule set 84.106, the 84 annualizing set
    /// approved) plus the stand-in record registered for the appliance in the test locator (T6) unless <paramref name="withRecord"/> is false.
    /// </summary>
    public static async Task<(LW L, Guid Record)> ExWorldAsync(TestDatabase fx, string key, bool withRecord = true, string? method = "annualizing", string ruleSet = "rule_84_106",
        string[]? approve = null, bool alsoPlant2 = false)
    {
        var l = await LeakWorldAsync(fx, "3" + key, method: method, ruleSet: ruleSet, approve: approve, alsoPlant2: alsoPlant2);
        var record = withRecord ? await StandInAsync(fx, l.W, l.A) : Guid.Empty;
        return (l, record);
    }

    /// <summary>T6: a refrigerant_retrofit pack record of <paramref name="appliance"/> (the stand-in for R4's exceedance record), registered in the test locator.</summary>
    public static async Task<Guid> StandInAsync(TestDatabase fx, W w, Guid appliance, bool register = true)
    {
        var keep = Now;
        var from = Ds(B.AddDays(-2));
        var r404 = TypeChoice("404A");
        await SetAttrOkAsync(w.Dana, appliance, RefType, r404, from);
        var body = R2Pack.RecordBody(RetrofitType, w.Plant1, "Stand-in exceedance record " + Hex(4), new Dictionary<string, object?>
        {
            ["appliance"] = appliance.ToString(), ["retrofit_date"] = Ds(B.AddDays(-1)), ["from_refrigerant"] = r404, ["to_refrigerant"] = TypeChoice("448A"), ["to_gwp"] = "1387",
            ["to_category"] = null, ["edit_kind"] = "changed", ["reason"] = "QA stand-in record for the R3 test locator",
        }, appliance);
        var id = R9Calc.Id(await R12Rec.CreatedAsync(await R2Pack.CreateAsync(w.Dana, body), "the stand-in record (T6)"));
        Now = keep;
        if (register) LocatorProxy.Records[appliance] = id;
        return id;
    }

    /// <summary>An exceeding leak-service addition (12 lb on a 100 lb charge, first use: 12.00 percent against the limit 10) at <paramref name="at"/>.</summary>
    public static async Task<JsonObject> ExceedAsync(LW l, DateTimeOffset at, Guid? appliance = null, string lb = "12.0000", ApiClient? c = null, string? op = null, string? lateReason = null)
    {
        var body = AddBody(appliance ?? l.A, l.Type, lb, at, lateReason: lateReason);
        var res = await PostAtAsync(c ?? l.Dana, body, op, keepClock: lateReason is not null);
        return await R12Rec.CreatedAsync(res, $"post {lb} lb at {Iso(at)}");
    }

    /// <summary>A second appliance of the world with its own charge, rule set and category (from B - 1).</summary>
    public static Task<Guid> OtherApplianceAsync(TestDatabase fx, LW l, string name, string ruleSet = "rule_84_106", string? charge = "100.000", Guid? site = null) =>
        LeakApplianceAsync(fx, l.W, name, charge, ruleSet, Comfort, site);

    // ------------------------------------------------------------------------------------------- the test locator (T6)

    /// <summary>T6: a DispatchProxy of Retention.Contracts IExceedanceRecordLocator answering the registered stand-in record of an appliance.</summary>
    public class LocatorProxy : DispatchProxy
    {
        public static readonly ConcurrentDictionary<Guid, Guid> Records = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Guid? hit = null;
            foreach (var a in args ?? [])
            {
                if (a is Guid g && Records.TryGetValue(g, out var r))
                {
                    hit = r;
                    break;
                }
            }

            var rt = targetMethod!.ReturnType;
            if (rt == typeof(Task<Guid?>)) return Task.FromResult(hit);
            if (rt == typeof(ValueTask<Guid?>)) return new ValueTask<Guid?>(hit);
            if (rt.IsGenericType && rt.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var inner = rt.GetGenericArguments()[0];
                object? v = hit is null ? (inner.IsValueType && Nullable.GetUnderlyingType(inner) is null ? Activator.CreateInstance(inner) : null) : hit.Value;
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(inner).Invoke(null, [v]);
            }

            return rt == typeof(Task) ? Task.CompletedTask : null;
        }
    }

    public static Type? LocatorInterface()
    {
        foreach (var n in new[] { "Wrenchwell.Modules.Retention.Contracts", "Wrenchwell.Modules.Refrigerant.Contracts", "Wrenchwell.Modules.Work.Contracts" })
        {
            try
            {
                var t = Assembly.Load(n).GetTypes().FirstOrDefault(x => x.IsInterface && x.Name == "IExceedanceRecordLocator");
                if (t is not null) return t;
            }
            catch (FileNotFoundException)
            {
            }
        }

        return null;
    }

    private static readonly object Gate = new();
    private static ServiceProvider? _jobs;

    /// <summary>T6: the job services of these classes: the Wrenchwell registrations, the R9Clk mutable clock, the test locator.</summary>
    public static ServiceProvider Jobs
    {
        get
        {
            lock (Gate)
            {
                if (_jobs is not null) return _jobs;
                var iface = LocatorInterface();
                Assert.True(iface is not null, "spec 4 / H3 / C4: the R4 hand-off port IExceedanceRecordLocator exists in Retention.Contracts (R3 ships a null implementation; tests replace it, T6)");
                var services = new ServiceCollection();
                services.AddLogging();
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-run14-r3");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton(R9Clk.JobServices.GetRequiredService<IClock>()); // the ONE mutable clock (K1)
                services.RemoveAll(iface!);
                var proxy = DispatchProxy.Create(iface!, typeof(LocatorProxy));
                services.AddSingleton(iface!, proxy);
                _jobs = services.BuildServiceProvider();
                return _jobs;
            }
        }
    }

    private static readonly string[] JobAssemblies = ["Wrenchwell.Hosting", "Wrenchwell.Modules.Refrigerant", "Wrenchwell.Modules.Work", "Wrenchwell.Modules.Calculations"];

    public static Type? JobTypeLike(string part) => JobAssemblies.Select(n =>
    {
        try
        {
            return Assembly.Load(n);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }).OfType<Assembly>().SelectMany(a => a.GetTypes()).FirstOrDefault(t => t.IsClass && t.Name.Contains(part, StringComparison.Ordinal)
        && (t.Name.EndsWith("Job", StringComparison.Ordinal) || t.Name.EndsWith("Jobs", StringComparison.Ordinal)));

    /// <summary>Runs the Worker job whose type name contains <paramref name="part"/> for <paramref name="org"/> on <see cref="Jobs"/> (<paramref name="times"/> concurrent invocations).</summary>
    public static async Task RunJobAsync(string part, Guid org, DateTimeOffset? at = null, int times = 1, string? what = null)
    {
        var type = JobTypeLike(part);
        Assert.True(type is not null, what ?? $"the Worker job *{part}*Job exists (spec 4)");
        var run = type!.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]);
        var forced = type.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken), typeof(bool)]);
        Assert.True(run is not null || forced is not null, $"{type.Name} has a static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken)");
        if (at is { } t) Now = t;
        var scopes = Jobs.GetRequiredService<IServiceScopeFactory>();
        object[] args = run is not null ? [scopes, org, CancellationToken.None] : [scopes, org, CancellationToken.None, true];
        await Task.WhenAll(Enumerable.Range(0, times).Select(_ => Task.Run(() => (Task)(run ?? forced)!.Invoke(null, args)!)));
    }

    /// <summary>The clock event starter (Run 9 ClockEventStarterJob) on the R3 job services (T6).</summary>
    public static Task StartJobAsync(Guid org, DateTimeOffset? at = null, int times = 1) => RunJobAsync("ClockEventStarter", org, at, times, "Run 9 K506: ClockEventStarterJob exists");

    /// <summary>The recompute job (PEN-09) on the R3 job services.</summary>
    public static Task RecomputeJobAsync(Guid org, int times = 1) => RunJobAsync("CalculationRecompute", org, null, times, "PEN-09: CalculationRecomputeJob exists");

    /// <summary>The restatement notice job (T5).</summary>
    public static Task NoticeJobAsync(Guid org, int times = 1) => RunJobAsync("RestatementNotice", org, null, times, "spec 4 / T5: the per-organization RestatementNoticeJob exists (OrganizationJobs)");

    /// <summary>The daily day-clock breach job (WorkOrderClockJobs, built) at <paramref name="at"/>.</summary>
    public static Task BreachJobAsync(Guid org, DateTimeOffset at) => RunJobAsync("WorkOrderClock", org, at, 1, "the existing WorkOrderClockJobs");

    // ------------------------------------------------------------------------------------------- clocks (T7)

    public sealed record ClockRow(Guid Id, string Code, string Status, string Start, string Due, string Zone, string SubjectKind, string Subject, string StartRef, string Version,
        string SourceRun, bool Late, string Explanation);

    /// <summary>
    /// The organization's deadline clocks of the templates whose code starts with <paramref name="prefix"/> (database truth, T7). Disclosed edit (H12, Run 14
    /// R3): a review-task clock's subject is its task (ck_work_order_clock_subject_kind has no pack_record), so the subject read is the task's subject.
    /// </summary>
    public static async Task<List<ClockRow>> ClocksAsync(TestDatabase fx, Guid org, string prefix = "ref8")
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT k.id::text, t.code, coalesce(k.deadline_status, ''), coalesce(k.start_local_date::text, ''), coalesce(k.due_local_date::text, ''), coalesce(k.site_tz_id, ''),
                   coalesce(r.subject_kind, k.subject_kind, ''), coalesce(r.subject_id::text, k.subject_id::text, ''), coalesce(k.start_event_ref, ''), coalesce(k.clock_template_version::text, ''),
                   coalesce(k.source_run_id::text, ''), coalesce(k.late_entry, false)::text, coalesce(k.explanation::text, '')
            FROM app.work_order_clock k JOIN app.clock_template t ON t.org_id = k.org_id AND t.id = k.clock_template_id LEFT JOIN app.review_task r ON r.org_id = k.org_id AND r.clock_id = k.id AND k.subject_kind = 'review_task'
            WHERE k.rule_type = 'deadline' AND t.code LIKE @p ORDER BY k.created_at, k.id
            """, ("p", prefix + "%")));
        return [.. rows.Select(r => r.Split('|', 13)).Select(p => new ClockRow(Guid.Parse(p[0]), p[1], p[2], p[3], p[4], p[5], p[6], p[7], p[8], p[9], p[10], p[11] == "true", p[12]))];
    }

    public static async Task<ClockRow> OneClockAsync(TestDatabase fx, Guid org, string code)
    {
        var all = await ClocksAsync(fx, org);
        var rows = all.Where(r => r.Code == code).ToList();
        Assert.True(rows.Count == 1, $"one {code} clock, found {rows.Count}: {string.Join(" || ", all.Select(r => $"{r.Code} {r.Status} {r.Start}->{r.Due}"))}");
        return rows[0];
    }

    public static Task<long> ReviewTasksAsync(TestDatabase fx, Guid org, string clockCode) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.review_task r JOIN app.review_task_template t ON t.org_id = r.org_id AND t.id = r.template_id WHERE t.code = @c",
            ("c", ReviewOf(clockCode)));

    public static Task<List<string>> PausesAsync(TestDatabase fx, Guid org, Guid clock) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT p.paused_at::text, coalesce(p.resumed_at::text, ''), coalesce(p.days_shifted::text, ''), coalesce(p.due_before::text, ''), coalesce(p.due_after::text, '')
            FROM app.work_order_clock_pause p WHERE p.clock_id = @k ORDER BY p.paused_at
            """, ("k", clock)));

    /// <summary>Set-up SQL (never asserted): the organization's version <paramref name="version"/> of <paramref name="code"/> takes effect from <paramref name="from"/>.</summary>
    public static Task<int> VersionFromSqlAsync(TestDatabase fx, Guid org, string code, int version, DateOnly from) =>
        fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.clock_template_version v SET effective_from = @f FROM app.clock_template t
            WHERE t.org_id = v.org_id AND t.id = v.template_id AND t.org_id = @o AND t.code = @c AND v.version = @v
            """, ("f", from), ("o", org), ("c", code), ("v", version));

    public static Task<Guid> TemplateIdAsync(TestDatabase fx, Guid org, string code) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT coalesce((SELECT id FROM app.clock_template WHERE code = @c), '00000000-0000-0000-0000-000000000000'::uuid)", ("c", code)));

    /// <summary>"version|kind|unit|length|cap_days|cap_anchor|fixed_month|fixed_day|variant_length|pause_event_code|resume_event_code|pause_filter|resume_filter|effective_from|end_inclusive" of a template's versions.</summary>
    public static Task<List<string>> VersionsAsync(TestDatabase fx, Guid org, string code) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT v.version::text, v.kind, v.unit, v.length::text, coalesce(v.cap_days::text, ''), coalesce(v.cap_anchor, ''), coalesce(v.fixed_month::text, ''),
                   coalesce(v.fixed_day::text, ''), coalesce(to_jsonb(v)->>'variant_length', ''), coalesce(v.pause_event_code, ''), coalesce(v.resume_event_code, ''),
                   coalesce(to_jsonb(v)->>'pause_event_filter', ''), coalesce(to_jsonb(v)->>'resume_event_filter', ''), v.effective_from::text, v.end_inclusive::text
            FROM app.clock_template_version v JOIN app.clock_template t ON t.org_id = v.org_id AND t.id = v.template_id WHERE t.code = @c ORDER BY v.version
            """, ("c", code)));

    // ------------------------------------------------------------------------------------------- reads (T2, T4, T8)

    public static async Task<JsonObject> CalcOkAsync(ApiClient c, Guid tx) => await R9Calc.OkAsync(await CalcReadAsync(c, tx), $"GET the calculation of {tx}");

    public static async Task<JsonObject[]> SeriesAsync(ApiClient c, Guid appliance) => await R9Calc.ListAsync(c, ResultsPath(appliance));

    public static async Task<JsonObject> PanelAsync(ApiClient c, Guid appliance) => await R9Calc.OkAsync(await c.GetAsync(ClocksPath(appliance)), "GET the appliance clocks panel");

    public static JsonObject[] PanelItems(JsonObject panel) => R9Calc.Items(panel["items"] ?? panel);

    // ------------------------------------------------------------------------------------------- mothball (T8)

    public static Dictionary<string, object?> StatusBody(string status, string? reason = "Season closed; circuit evacuated", string[]? confirmations = null, int? interval = null) => new()
    {
        ["status"] = status, ["reasonText"] = reason, ["confirmations"] = confirmations, ["mothballIntervalDays"] = interval,
    };

    public static async Task<HttpResponseMessage> StatusAsync(ApiClient c, Guid asset, Dictionary<string, object?> body, string? op = null)
    {
        body["rowVersion"] = await R4Assets.RowVersionAsync(c, asset);
        return await R9Calc.OpPostAsync(c, $"{R14.Assets}/{asset}/status", body, op);
    }

    public static async Task MothballOkAsync(ApiClient c, Guid asset) =>
        Assert.True((await StatusAsync(c, asset, StatusBody("mothballed", confirmations: [Evacuated]))).IsSuccessStatusCode, "mothball with the evacuation confirmation");

    /// <summary>A small addition (resumes, never exceeds: 0.1000 lb on 100 lb long after the last addition) at <paramref name="at"/>.</summary>
    public static Task<JsonObject> SmallAddAsync(LW l, DateTimeOffset at, Guid? appliance = null, ApiClient? c = null) => ExceedAsync(l, at, appliance, "0.1000", c);

    // ------------------------------------------------------------------------------------------- entry events (T9)

    /// <summary>T9 set-up: a records.packentry.added row on <paramref name="record"/> appended to the organization's audit chain (never asserted).</summary>
    public static Task<int> EntryEventAsync(TestDatabase fx, Guid org, Guid site, Guid actor, Guid record, string kind, string status, DateOnly testDate, DateOnly? normalOperation = null,
        string actorKind = "user") =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, """
            INSERT INTO audit.audit_event (org_id, id, seq, site_id, actor_id, actor_kind, actor_name, occurred_at, action, entity_type, entity_id, new_value, request_id, source,
                                           prev_hash, row_hash)
            SELECT h.org_id, uuidv7(), h.last_seq + 1, @site, @actor, @kindOfActor, 'QA entry (T9)', @at, 'records.packentry.added', 'pack_record', @rec,
                   jsonb_build_object('entry_id', uuidv7()::text, 'record_id', @rec::text, 'kind', @kind::text, 'status', @status::text, 'occurred_at', @atText::text,
                                      'normal_operation_date', @nod::text), -- H12 disclosed fix: explicit casts (42P18, untyped parameters in jsonb_build_object)
                   uuidv7(), 'api', h.last_hash, sha256(convert_to(@salt, 'UTF8'))
            FROM audit.audit_chain_head h WHERE h.org_id = @o
            """, ("o", org), ("site", site), ("actor", actor), ("at", T(testDate, 10).ToUniversalTime()), ("rec", record), ("kind", kind), ("status", status),
            ("atText", Iso(T(testDate, 10))), ("nod", (object?)normalOperation?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DBNull.Value),
            ("salt", Guid.NewGuid().ToString("N")), ("kindOfActor", actorKind)), commit: true);

    // ------------------------------------------------------------------------------------------- self-test (T10)

    public static Task<HttpResponseMessage> SelfTestAsync(ApiClient c, string? op = null) => R9Calc.OpPostAsync(c, SelfTest, new { }, op);

    public static Task<long> SelfTestRowsAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.calc_selftest_run");

    public static Task<long> RestatementRowsAsync(TestDatabase fx, Guid org, Guid? appliance = null) =>
        appliance is { } a
            ? fx.CountAsync(org, "SELECT count(*) FROM app.refrigerant_restatement WHERE appliance_asset_id = @a", ("a", a))
            : fx.CountAsync(org, "SELECT count(*) FROM app.refrigerant_restatement");

    // ------------------------------------------------------------------------------------------- shadow sets (F1329)

    /// <summary>Ines approves every DRAFT set of a shadow calculation whose code names <paramref name="rule"/> and <paramref name="category"/> (or the undetermined sets).</summary>
    public static async Task ApproveShadowAsync(W w, string rule = "84_106", string category = Comfort)
    {
        var drafts = (await PackSetsAsync(w.Dana)).Where(s => (R9Calc.S(s, "calculation") ?? string.Empty).EndsWith("_shadow", StringComparison.Ordinal)).ToList();
        Assert.True(drafts.Count > 0, "F1329 / spec 2.1: the switch-on materialized DRAFT parameter sets for the shadow calculations (calculation leak_rate_*_shadow)");
        foreach (var s in drafts.Where(s => (R9Calc.S(s, "code") ?? string.Empty).Contains($"{rule}.{category}", StringComparison.Ordinal)))
            await R9Calc.OkAsync(await R9Calc.ApproveAsync(w.Ines, R9Calc.Id(s)), $"Ines approves the shadow set {R9Calc.S(s, "code")}");
    }

    // ------------------------------------------------------------------------------------------- adopt of clock content (REF-29, REF-31, REF-35)

    /// <summary>A newer copy (content 1.0.2, effective <paramref name="from"/>) whose <paramref name="code"/> clock item gets <paramref name="change"/>; its content version id.</summary>
    public static Task<Guid> NewerClockCopyAsync(TestDatabase fx, string copyCode, string code, string from, Action<JsonObject> change, string version = "1.0.2") =>
        NewerCopyAsync(fx, copyCode, version, from, root =>
        {
            var item = Item(root, "clock_templates", code);
            change(item);
        });

    /// <summary>Ines previews and adopts <paramref name="toVersion"/> at Plant 1 (R1 action; the preview hash); the raw answer.</summary>
    public static async Task<HttpResponseMessage> AdoptVersionAsync(W w, Guid toVersion, ApiClient? c = null, string? op = null)
    {
        var who = c ?? w.Ines;
        var p = await R9Calc.OkAsync(await PreviewAsync(who, w.PackId, w.Plant1, toVersion), "adopt preview");
        return await AdoptAsync(who, w.PackId, AdoptBody(w.Plant1, toVersion, R9Calc.S(p, "previewHash")), op);
    }

    /// <summary>
    /// H12 disclosed fix (REF-29-AC3, REF-35-AC6): the adopt sent AGAIN for the version already pinned: the preview answers 422 version_not_newer (R1, as
    /// built), so the repeat is that refusal, never a 5xx; a 2xx preview is adopted. The callers then assert that no further version was added.
    /// </summary>
    public static async Task RepeatAdoptAsync(W w, Guid toVersion)
    {
        var res = await PreviewAsync(w.Ines, w.PackId, w.Plant1, toVersion);
        if (res.IsSuccessStatusCode) { await AdoptVersionAsync(w, toVersion); return; }
        Assert.True((int)res.StatusCode == 422 && (await res.Content.ReadAsStringAsync()).Contains("version_not_newer", StringComparison.Ordinal), $"the repeat adopt is refused version_not_newer, got {(int)res.StatusCode}");
    }

    /// <summary>A running clock of the template <paramref name="code"/> started by hand on a fresh work order at <paramref name="startAt"/> (generic route); its id.</summary>
    public static async Task<Guid> HandClockAsync(TestDatabase fx, W w, string code, DateTimeOffset startAt)
    {
        var tid = await TemplateIdAsync(fx, w.Org, code);
        Assert.True(tid != Guid.Empty, $"the switch-on provisioned the clock template {code}");
        // H12 disclosed fix: a hand start cannot be in the future (422, as built); a test whose clock is still before the start moves it to an hour after
        if (Now < startAt) Now = startAt.AddHours(1);
        var wo = await OrderAsync(fx, w.X);
        return R9Calc.Id(await StartOkAsync(w.Dana, wo, tid, startAt));
    }

    // ------------------------------------------------------------------------------------------- misc

    public static Task<long> EmittedRowsAsync(TestDatabase fx, Guid org, Guid run) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'calculations.event.emitted' AND (entity_id = @r OR new_value->>'run_id' = @t)", ("r", run), ("t", run.ToString()));

    public static async Task<string> EmittedTextAsync(TestDatabase fx, Guid org, Guid run) =>
        await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(new_value::text, ' | '), '') FROM audit.audit_event WHERE action = 'calculations.event.emitted' AND (entity_id = @r OR new_value->>'run_id' = @t)
            """, ("r", run), ("t", run.ToString())));

    public static Guid RunOf(string[] cells) => Guid.Parse(cells[8]);

    public static void IsStatus(HttpResponseMessage res, int code, string what) => Is(res, (HttpStatusCode)code, what);
}
