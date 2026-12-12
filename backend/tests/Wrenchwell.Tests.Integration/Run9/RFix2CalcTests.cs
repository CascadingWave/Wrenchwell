using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Hosting;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run9.R9Calc;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R-FIX2 (QA, red first): one test per calculation item of the orchestrator's R1 fix round 2 review (SEC-1 two cases, CR-a, CR-b,
/// CR-c). Calculated steps use the Run 3 checklist harness on the REAL clock (as R1FixCalcTests CR6/CR7): back-dated readings carry a late
/// reason and every date is in 2026 (before the real date). The recompute (CR-c) uses R9Calc (pinned 2027-04-10 host and job services).
/// Synthetic data. QA readings (stated):
/// Q1. SEC-1: "a Planner without calculation grants" is a custom role holding work_orders.view, execute and assign and no calculations verb
///     (SPEC-ACCURACY: the baseline Planner/Scheduler lacks work_orders.execute, so the step route answers it 403 before any recalculation;
///     no baseline role records steps without a calculations grant). The first reading is recorded by administrator A (the item's "Technician"; the defect is the Planner's revision).
///     The reset audit row is a checklists.step.revised row on the calculated step whose new value carries "recalculation_refused".
/// Q2. SEC-1 case 2 / CR-b: the calibration set is approved only from 2026-04-01; a revision of the source to 2026-03-15 has no set in force.
/// Q3. CR-c: the failing write is forced by a temporary unique index on app.calc_run (root_run_id) for this organization alone (superuser,
///     dropped in finally): the recompute's replacement run repeats the replaced run's root and hits 23505 (a DbUpdateException whose inner
///     error names the key). last_error and the calculations.recompute.failed payload must hold the exception type name only.
/// </summary>
public sealed class RFix2CalcTests(TestDatabase fx)
{
    private const string CalSet = "test_pack.calibration.default";
    private const string Revised = "checklists.step.revised";
    private const string RecomputeFailed = "calculations.recompute.failed";
    private const string Late = "Entered from the paper calibration sheet";

    private static DateTimeOffset At(int y, int m, int d) => new(y, m, d, 15, 0, 0, TimeSpan.Zero);

    private static Dictionary<string, object?> Calculated(string label) => new(R4aQa.Step("calculated", label))
    {
        ["calculationName"] = "difference_from_reference", ["calculationVersion"] = 1, ["parameterSetCode"] = CalSet,
        ["inputMap"] = new Dictionary<string, object?> { ["reference"] = "step:1", ["reading"] = "step:2" },
        ["resultName"] = "difference", ["passResultName"] = "within_tolerance",
    };

    private async Task<Guid> CalibrationSetAsync(WoQa.Ctx x, string from, string? to = null, string tolerance = "0.10")
    {
        var set = Id(await OkAsync(await DraftAsync(x.Admin, SetBody(CalSet, "difference_from_reference", 1,
            new Dictionary<string, object?> { ["tolerance"] = tolerance, ["rounding_mode"] = "half_away_from_zero", ["rounding_scale"] = "2" }, from, to)), $"draft the calibration set from {from}"));
        await OkAsync(await ApproveAsync(await fx.Admin2Async(x.O), set), $"approve the calibration set from {from}");
        return set;
    }

    /// <summary>Reference (number), Reading (number), Difference (calculated); an order in progress with that checklist (no parameter set yet).</summary>
    private async Task<(WoQa.Ctx X, Guid Wo)> OrderAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var bar = await R4aQa.BarAsync(fx, x);
        var (t, _) = await R4aQa.PublishedAsync(x.Admin, R4aQa.Unique("Gauge calibration"),
            [R4aQa.Step("number", "Reference", unit: bar), R4aQa.Step("number", "Reading", required: false, unit: bar), Calculated("Difference")]);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", R4aQa.With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));
        return (x, wo);
    }

    private static async Task ReadAsync(ApiClient c, Guid wo, Guid step, string value, DateTimeOffset? at, ApiClient rvFrom)
    {
        var res = await R4aQa.RecordAsync(c, wo, step, "done", value: value, occurredAt: at, lateReason: at is null ? null : Late, rvFrom: rvFrom);
        await OkAsync(res, $"record {value}" + (at is { } d ? $" at {d:yyyy-MM-dd}" : string.Empty));
    }

    private Task<long> ResetAuditAsync(Guid org, Guid step) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @s AND new_value::text LIKE '%recalculation_refused%'", ("a", Revised), ("s", step));

    private static void AssertPending(JsonObject step, string why)
    {
        Assert.True((string?)step["result"] == "pending", $"{why}: the calculated step returns to pending: {step.ToJsonString()}");
        Assert.Null((string?)step["valueText"]);
        Assert.Null((string?)step["calculationRunId"]);
        Assert.NotEqual(true, (bool?)step["outOfTolerance"]);
    }

    // ============================================================================ SEC-1 (Medium, RS): no stale PASS after a refused recalculation

    [Fact] // RFIX2 SEC-1 (a): A records 10.00 / 10.05 (pass 0.05); a planner role without any calculations grant revises the reading to 10.12 (out of tolerance): 2xx, the calculated step is pending with no value and no run id, and a checklists.step.revised row carries recalculation_refused
    public async Task RFIX2_SEC1_GivenPlannerWithoutCalculationRights_WhenSourceRevised_ThenCalculatedStepResetToPending()
    {
        var (x, wo) = await OrderAsync("rf2-sec1a");
        await CalibrationSetAsync(x, "2026-01-01");
        await ReadAsync(x.Admin, wo, await R4aQa.StepIdAsync(x.Admin, wo, "Reference"), "10.00", null, x.Admin);
        var reading = await R4aQa.StepIdAsync(x.Admin, wo, "Reading");
        await ReadAsync(x.Admin, wo, reading, "10.05", null, x.Admin);
        var calc = await R4aQa.StepAsync(x.Admin, wo, "Difference");
        Assert.Equal("pass", (string?)calc["result"]); // control: the first calculation passed
        Assert.Equal("0.05", (string?)calc["valueText"]);

        var email = $"planner.{Guid.NewGuid():N}"[..20] + $"@{x.O.Org.Code}.test";
        var role = await CustodyQa.CustomRoleAsync(x.Admin, "Planner without calculations", "work_orders.view", "work_orders.execute", "work_orders.assign");
        await fx.CreateUserWithRoleAsync(x.Org, "Pat Planner", email, role);
        var planner = await fx.SessionAsync(x.O.Org.Code, email);
        var res = await R4aQa.RecordAsync(planner, wo, reading, "done", value: "10.12", rvFrom: x.Admin);
        Assert.True(res.IsSuccessStatusCode, $"the Planner's revision of the source is recorded: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("10.12", (string?)(await R4aQa.StepAsync(x.Admin, wo, "Reading"))["valueText"]);

        AssertPending(await R4aQa.StepAsync(x.Admin, wo, "Difference"), "the recalculation was refused (no calculations grant), so the stale 0.05 pass must not stay");
        Assert.Equal(1L, await ResetAuditAsync(x.Org, WoQa.Id(calc)));
        Assert.Equal(1L, await RunRowsAsync(fx, x.Org)); // the stored run is kept as history
    }

    [Fact] // RFIX2 SEC-1 (b): the set is in force from 2026-04-01; 10.00 / 10.05 recorded at 2026-04-15 (pass); the reading revised to 10.07 at 2026-03-15 (no approved set in force then): 2xx, the calculated step is pending with no value and no run id, reset audited
    public async Task RFIX2_SEC1_GivenNoParameterSetAtRevisedDate_WhenSourceRevised_ThenCalculatedStepResetToPending()
    {
        var (x, wo) = await OrderAsync("rf2-sec1b");
        await CalibrationSetAsync(x, "2026-04-01");
        await ReadAsync(x.Admin, wo, await R4aQa.StepIdAsync(x.Admin, wo, "Reference"), "10.00", null, x.Admin);
        var reading = await R4aQa.StepIdAsync(x.Admin, wo, "Reading");
        await ReadAsync(x.Admin, wo, reading, "10.05", At(2026, 4, 15), x.Admin);
        var calc = await R4aQa.StepAsync(x.Admin, wo, "Difference");
        Assert.Equal("pass", (string?)calc["result"]); // control

        await ReadAsync(x.Admin, wo, reading, "10.07", At(2026, 3, 15), x.Admin);

        AssertPending(await R4aQa.StepAsync(x.Admin, wo, "Difference"), "no approved parameter set is in force on 2026-03-15");
        Assert.Equal(1L, await ResetAuditAsync(x.Org, WoQa.Id(calc)));
    }

    // ============================================================================ CR-a: the source revision supersedes the head of the chain

    [Fact] // RFIX2 CR-a: the step's run R1 is corrected through POST /calculations/runs/{id}/supersede (R2); then the source reading is revised: 2xx and the step names a new current run that supersedes R2 (value 0.08)
    public async Task RFIX2_CRa_GivenStepRunSupersededThroughApi_WhenSourceRevised_Then2xxAndStepOnNewestRun()
    {
        var (x, wo) = await OrderAsync("rf2-cra");
        await CalibrationSetAsync(x, "2026-01-01");
        await ReadAsync(x.Admin, wo, await R4aQa.StepIdAsync(x.Admin, wo, "Reference"), "10.00", null, x.Admin);
        var reading = await R4aQa.StepIdAsync(x.Admin, wo, "Reading");
        await ReadAsync(x.Admin, wo, reading, "10.05", null, x.Admin);
        var r1 = Guid.Parse((string)(await R4aQa.StepAsync(x.Admin, wo, "Difference"))["calculationRunId"]!);
        var r2 = Id(await OkAsync(await SupersedeAsync(x.Admin, r1, new Dictionary<string, object?> { ["reading"] = "10.06" }, "Gauge reading transcribed wrongly"), "supersede R1 through the API"));

        var res = await R4aQa.RecordAsync(x.Admin, wo, reading, "done", value: "10.08");
        Assert.True(res.IsSuccessStatusCode, $"the source revision succeeds although the step's run was already superseded: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");

        var step = await R4aQa.StepAsync(x.Admin, wo, "Difference");
        Assert.Equal("0.08", (string?)step["valueText"]);
        var current = Guid.Parse((string)step["calculationRunId"]!);
        Assert.NotEqual(r1, current);
        Assert.NotEqual(r2, current);
        var view = await GetRunAsync(x.Admin, current);
        Assert.Equal(r2, G(view, "supersedesRunId")); // the head of the chain was superseded
        Assert.Null(G(view, "supersededByRunId"));
    }

    // ============================================================================ CR-b: the superseding run takes the source's date and set

    [Fact] // RFIX2 CR-b: set A until 2026-03-31 (effectiveTo 04-01) and set B from 2026-04-01; reading recorded at 2026-03-31 (run on A); revised to 2026-04-02: the new run is on set B with as-of 2026-04-02 and occurred_at the source's new time
    public async Task RFIX2_CRb_GivenSourceDateRevisedAcrossSets_WhenRecalculated_ThenRunOnNewSetAndAsOf()
    {
        var (x, wo) = await OrderAsync("rf2-crb");
        var setA = await CalibrationSetAsync(x, "2026-01-01", "2026-04-01");
        var setB = await CalibrationSetAsync(x, "2026-04-01", tolerance: "0.20");
        await ReadAsync(x.Admin, wo, await R4aQa.StepIdAsync(x.Admin, wo, "Reference"), "10.00", null, x.Admin);
        var reading = await R4aQa.StepIdAsync(x.Admin, wo, "Reading");
        await ReadAsync(x.Admin, wo, reading, "10.05", At(2026, 3, 31), x.Admin);
        var first = await GetRunAsync(x.Admin, Guid.Parse((string)(await R4aQa.StepAsync(x.Admin, wo, "Difference"))["calculationRunId"]!));
        Assert.Equal(setA, G(first, "parameterSetId")); // control
        Assert.Equal("2026-03-31", S(first, "asOfDate"));

        await ReadAsync(x.Admin, wo, reading, "10.05", At(2026, 4, 2), x.Admin);

        var run = await GetRunAsync(x.Admin, Guid.Parse((string)(await R4aQa.StepAsync(x.Admin, wo, "Difference"))["calculationRunId"]!));
        Assert.True(G(run, "parameterSetId") == setB, $"the superseding run uses the set in force on the source's new date (set B): {run.ToJsonString()}");
        Assert.Equal("2026-04-02", S(run, "asOfDate"));
        Assert.Equal(At(2026, 4, 2), DateTimeOffset.Parse(S(run, "occurredAt")!, System.Globalization.CultureInfo.InvariantCulture));
    }

    // ============================================================================ CR-c (RS audit): last_error holds the type name only

    [Fact] // RFIX2 CR-c: a recompute whose replacement run hits a forced 23505 (key value in the inner error): last_error and the calculations.recompute.failed payload hold only the exception type name
    public async Task RFIX2_CRc_GivenDbUpdateExceptionWithKeyValue_WhenAttemptFails_ThenOnlyTypeNameStored()
    {
        var x = await CtxAsync(fx, "rf2crc");
        await SeriesSetAsync(x);
        await SeriesRunAsync(x, "5.000", On(2027, 2, 1));
        var r2 = Id(await SeriesRunAsync(x, "4.000", On(2027, 4, 1)));
        var late = Id(await SeriesRunAsync(x, "3.000", On(2027, 3, 1))); // queues the recompute that replaces R2
        var request = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.calc_recompute_request WHERE trigger_run_id = @t", ("t", late)));
        Assert.NotEqual(Guid.Empty, request);
        var root = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT root_run_id FROM app.calc_run WHERE id = @r", ("r", r2)));
        var cap = await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(x.Org, async sp =>
            (await sp.GetRequiredService<RuleLookup>().TryGetAsync("calculations.engine", "recompute_max_attempts"))?.Number);
        Assert.True(cap is >= 1m, $"rule calculations.engine recompute_max_attempts is seeded: {cap}");

        var index = "qa_rfix2_crc_" + Hex(8);
        await fx.SuperExecAsync($"CREATE UNIQUE INDEX {index} ON app.calc_run (root_run_id) WHERE org_id = '{x.Org}'::uuid");
        try
        {
            for (var i = 0; i < (int)cap!.Value; i++) await RecomputeAsync(x.Org);
        }
        finally
        {
            await fx.SuperExecAsync($"DROP INDEX IF EXISTS app.{index}");
        }

        var state = Assert.Single(await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT state || '|' || coalesce(last_error, '') FROM app.calc_recompute_request WHERE id = @i", ("i", request)))).Split('|', 2);
        Assert.Equal("failed", state[0]); // control: the forced failure happened cap times
        Assert.DoesNotContain(root.ToString(), state[1], StringComparison.OrdinalIgnoreCase);
        Assert.True(state[1] == "DbUpdateException", $"last_error holds the exception type name only: '{state[1]}'");
        var payload = JsonNode.Parse(Assert.Single(await AuditPayloadsAsync(fx, x.Org, RecomputeFailed, request)))!;
        Assert.True((string?)payload["last_error"] == "DbUpdateException", $"the failed audit holds the type name only: {payload.ToJsonString()}");
    }
}
