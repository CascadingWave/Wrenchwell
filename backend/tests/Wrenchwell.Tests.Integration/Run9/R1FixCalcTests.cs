using System.Diagnostics;
using System.Net;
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
/// Run 9 R1-FIX (QA, red first): one test per calculation review fix item (F1 to F7 integration part, LOW-a, LOW-b, S1 runner half, CR1,
/// CR6, CR7) from the orchestrator's independent reviews. Series runs use R9Calc (pinned 2027-04-10 host, C1; series "unit-12" of
/// running_total v1); calculated steps use the Run 3 checklist harness (R4aQa, real-clock sessions) as ChecklistCalculatedStepTests does.
/// Synthetic data. QA readings (stated):
/// Q1. F2: the attempt cap is read from rule data (calculations.engine recompute_max_attempts) through RuleLookup on the job's pinned clock;
///     "a second small write after the savepoint rollback" is observed as attempts and last_error kept after a failed attempt.
/// Q2. F6: "site A" is South (the South technician holds calculations.create at South only), "site B" is Main Plant (runs posted by
///     administrator A). LOW-a: "a retry that skips an already superseded run" is simulated deterministically by a superseding row whose
///     series key differs (so the series read still sees the old run as current, as it would mid-race).
/// Q3. S1: a run naming a work order of another site that the caller cannot see answers 404 with the unknown-id body (chosen: 404).
/// Q4. LOW-b: SQL is counted through the EF Core DiagnosticListener (CommandExecuting) in the in-process test host; only commands touching a
///     calc_ table are counted (session and access reads are not the N+1); a zero count fails the detector control.
/// Q5. CR1: the "Operator and Driver" case is a custom role that records steps (work_orders.view, execute, assign) and views calculations but
///     lacks calculations.create, so the runner's refusal is the ForbiddenException path the item names.
/// </summary>
public sealed class R1FixCalcTests(TestDatabase fx)
{
    private const string Series = "unit-12";
    private const string Emitted = "calculations.event.emitted";
    private const string RecomputeFailed = "calculations.recompute.failed";
    private const string CalSet = "test_pack.calibration.default";

    private static Dictionary<string, object?> SeriesParamsWith(string limit = "10.000", string window = "365", string scale = "3") =>
        new() { ["window_days"] = window, ["limit"] = limit, ["rounding_mode"] = "half_away_from_zero", ["rounding_scale"] = scale };

    private static Task<Guid> SeriesLimitSetAsync(Ctx x, string limit) => ApprovedSetAsync(x, SetBody(SeriesCode, Total, 1, SeriesParamsWith(limit), "2027-01-01"));

    private static Task<JsonObject> SeriesAtAsync(ApiClient c, Guid site, string quantity, DateTimeOffset occurred, string series = Series) =>
        RunOkAsync(c, RunBody(Total, new Dictionary<string, object?> { ["quantity"] = quantity }, occurred, site, SeriesCode, series), $"series run {quantity} on {occurred:yyyy-MM-dd} at {site}");

    private static async Task<JsonObject[]> ChainAsync(ApiClient c) => await ListAsync(c, $"{Runs}?seriesKey={Series}");

    private static string Dump(IEnumerable<JsonObject> rows) => new JsonArray([.. rows.Select(r => r.DeepClone())]).ToJsonString();

    private Task<long> SupersessionsOfAsync(Guid org, Guid run) =>
        CountAsync(fx, org, "SELECT count(*) FROM app.calc_run WHERE supersedes_run_id = @r", ("r", run));

    // ============================================================================ F1 (High): a correction re-runs the later runs of its series

    [Fact] // R1FIX F1: series R1 5, R2 10, R3 20 (limit 30): R1 corrected to 50 by supersede, then the recompute job: R2 and R3 are replaced with totals 60.000 and 80.000 over the corrected R1, and each replacement emits the limit event
    public async Task R1FIX_F1_GivenEarlierRunCorrected_WhenRecomputeRuns_ThenLaterRunsReplacedOverTheCorrection()
    {
        var x = await CtxAsync(fx, "f1sup");
        await SeriesLimitSetAsync(x, "30.000");
        var r1 = Id(await SeriesAtAsync(x.AdminA, x.South, "5.000", On(2027, 2, 1)));
        var r2 = Id(await SeriesAtAsync(x.AdminA, x.South, "10.000", On(2027, 3, 1)));
        var r3v = await SeriesAtAsync(x.AdminA, x.South, "20.000", On(2027, 4, 1));
        Assert.Equal("35.000", Result(r3v, "total"));
        var r3 = Id(r3v);

        var r1b = await OkAsync(await SupersedeAsync(x.AdminA, r1, new Dictionary<string, object?> { ["quantity"] = "50.000" }, "Meter misread; corrected from the paper log"), "supersede R1");
        Assert.Equal("50.000", Result(r1b, "total"));

        await RecomputeAsync(x.Org);

        var chain = await ChainAsync(x.AdminA);
        var r2b = chain.SingleOrDefault(r => G(r, "supersedesRunId") == r2);
        var r3b = chain.SingleOrDefault(r => G(r, "supersedesRunId") == r3);
        Assert.True(r2b is not null && r3b is not null, $"R2 and R3 are replaced after R1 was corrected: {Dump(chain)}");
        Assert.Equal("60.000", Result(r2b!, "total"));
        Assert.Equal("80.000", Result(r3b!, "total"));
        Assert.Contains(Id(r1b), Guids(r2b["priorRunIds"]));
        Assert.DoesNotContain(r1, Guids(r2b["priorRunIds"])); // never the stale prior
        Assert.Equal(new[] { Id(r1b), Id(r2b) }.Order(), Guids(r3b["priorRunIds"]).Order());
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Emitted, Id(r2b))); // 60 > 30
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Emitted, Id(r3b))); // 80 > 30
    }

    // ============================================================================ F2: a failing request is not retried forever

    [Fact] // R1FIX F2: a pending request whose trigger run names an unregistered calculation: each job run counts an attempt and keeps a short last_error; at recompute_max_attempts it is failed (calculations.recompute.failed audited) and later runs leave it alone
    public async Task R1FIX_F2_GivenRequestThatAlwaysFails_WhenJobRunsPastTheCap_ThenAttemptsCountedFailedAndAudited()
    {
        var x = await CtxAsync(fx, "f2cap");
        await SeriesSetAsync(x);
        var r1 = Id(await SeriesRunAsync(x, "5.000", On(2027, 2, 1)));
        var json = await RowCopyAsync(fx, x.Org, "calc_run", o =>
        {
            o["calculation_name"] = "qa_unregistered";
            o["root_run_id"] = o["id"]!.DeepClone();
            o["supersedes_run_id"] = null;
            o["correction_reason"] = null;
        }, "id = @r", ("r", r1));
        var bad = Guid.Parse((string)JsonNode.Parse(json)!["id"]!);
        var insert = await InsertCopySqlAsync(fx, "calc_run");
        await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, insert, ("j", json)), commit: true);
        var request = Guid.CreateVersion7();
        await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, """
            INSERT INTO app.calc_recompute_request (org_id, id, trigger_run_id, calculation_name, series_key, state, attempts, created_by, updated_by)
            VALUES (@o, @i, @t, 'qa_unregistered', @s, 'pending', 0, @u, @u)
            """, ("o", x.Org), ("i", request), ("t", bad), ("s", Series), ("u", x.AdminAId)), commit: true);
        Task<List<string>> StateAsync() => fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT state || '|' || attempts::text || '|' || coalesce(last_error, '') || '|' || row_version::text FROM app.calc_recompute_request WHERE id = @i", ("i", request)));

        await RecomputeAsync(x.Org);
        var first = Assert.Single(await StateAsync()).Split('|');
        Assert.True(first[1] == "1" && first[2].Length is > 0 and <= 500, $"after one failed attempt: attempts 1 and a short last_error are kept (state|attempts|last_error|rv): {string.Join('|', first)}");
        Assert.Equal("pending", first[0]);

        var cap = await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(x.Org, async sp =>
            (await sp.GetRequiredService<RuleLookup>().TryGetAsync(CalcRunServiceEngine, "recompute_max_attempts"))?.Number);
        Assert.True(cap is >= 2m, $"rule {CalcRunServiceEngine} recompute_max_attempts is seeded (>= 2): {cap}");
        for (var i = 2; i <= (int)cap!.Value; i++) await RecomputeAsync(x.Org);

        var capped = Assert.Single(await StateAsync()).Split('|');
        Assert.Equal("failed", capped[0]);
        Assert.Equal(((int)cap.Value).ToString(System.Globalization.CultureInfo.InvariantCulture), capped[1]);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, RecomputeFailed, request));

        await RecomputeAsync(x.Org); // cap + 1: not touched
        Assert.Equal(string.Join('|', capped), Assert.Single(await StateAsync()));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, RecomputeFailed, request));
    }

    private const string CalcRunServiceEngine = "calculations.engine";

    // ============================================================================ F3: ties on occurred_at keep the original order

    [Fact] // R1FIX F3: A 1.000 and B 2.000 with the same occurred_at (A first), then a late L 4.000 earlier than both: after recompute A' is 5.000 and B' is 7.000 (A' before B', as A before B)
    public async Task R1FIX_F3_GivenTwoRunsWithSameOccurredAt_WhenLateEntryRecomputed_ThenReplacementsKeepTheOriginalOrder()
    {
        var x = await CtxAsync(fx, "f3tie");
        await SeriesSetAsync(x);
        var aView = await SeriesRunAsync(x, "1.000", On(2027, 3, 1));
        var bView = await SeriesRunAsync(x, "2.000", On(2027, 3, 1));
        Assert.Equal("3.000", Result(bView, "total")); // B came after A
        var l = Id(await SeriesRunAsync(x, "4.000", On(2027, 2, 1)));

        await RecomputeAsync(x.Org);

        var chain = await ChainAsync(x.AdminA);
        var a2 = chain.Single(r => G(r, "supersedesRunId") == Id(aView));
        var b2 = chain.Single(r => G(r, "supersedesRunId") == Id(bView));
        Assert.Equal("5.000", Result(a2, "total"));
        Assert.True(Result(b2, "total") == "7.000", $"B' counts L and A' (the original A-then-B order): {Dump([a2, b2])}");
        Assert.Equal(new[] { l, Id(a2) }.Order(), Guids(b2["priorRunIds"]).Order());
    }

    // ============================================================================ F4 / F5: parameter set validation

    [Fact] // R1FIX F4: a parameter-set code already used by ratio_annualized v1 cannot be drafted for running_total v1: 422 on code; nothing stored; control: a new version of the same code for the same calculation drafts
    public async Task R1FIX_F4_GivenCodeOfAnotherCalculation_WhenDrafted_Then422OnCode()
    {
        var x = await CtxAsync(fx, "f4code");
        await OkAsync(await DraftAsync(x.AdminA, SetBody(LeakCode, Ratio, 1, LeakParams(), "2027-01-01")), "draft the leak set");
        var body = await RefusedAsync(await DraftAsync(x.AdminA, SetBody(LeakCode, Total, 1, SeriesParams(), "2027-01-01")), 422, null, null, "same code, another calculation");
        Assert.Contains("\"code\"", body, StringComparison.Ordinal);
        Assert.Equal(1L, await CountAsync(fx, x.Org, "SELECT count(*) FROM app.calc_parameter_set"));
        await OkAsync(await DraftAsync(x.AdminA, SetBody(LeakCode, Ratio, 1, LeakParams("15.00"), "2027-03-15")), "control: same calculation, next version");
    }

    [Theory] // R1FIX F5: rounding_scale outside 0..12 and window_days below 1 are refused at draft 422 on the field; nothing stored
    [InlineData("rounding_scale")]
    [InlineData("window_days")]
    public async Task R1FIX_F5_GivenOutOfRangeScaleOrWindow_WhenDrafted_Then422OnTheField(string field)
    {
        var x = await CtxAsync(fx, "f5" + field[..4]);
        var body = field == "rounding_scale"
            ? SetBody(LeakCode, Ratio, 1, LeakParams(scale: "13"), "2027-01-01")
            : SetBody(SeriesCode, Total, 1, SeriesParamsWith(window: "0"), "2027-01-01");
        var text = await RefusedAsync(await DraftAsync(x.AdminA, body), 422, null, null, $"{field} out of range");
        Assert.Contains(field, text, StringComparison.Ordinal);
        Assert.Equal(0L, await CountAsync(fx, x.Org, "SELECT count(*) FROM app.calc_parameter_set"));
    }

    // ============================================================================ F6 / S2 (RS): the series is per site

    [Fact] // R1FIX F6 (negative control): Main Plant runs B1 (02-01) and B2 (04-01) share the series key with South; the South technician's back-dated South run (03-01) counts only South's earlier A1, queues no recompute for B2, and B2 is never superseded; positive control: A1 (South, 01-15) is counted
    public async Task R1FIX_F6_GivenSameSeriesKeyAtTwoSites_WhenBackdatedRunAtOneSite_ThenOtherSiteRunsUntouched()
    {
        var x = await CtxAsync(fx, "f6site");
        await SeriesSetAsync(x);
        var a1 = Id(await SeriesAtAsync(x.AdminA, x.South, "2.000", On(2027, 1, 15)));
        var b1 = Id(await SeriesAtAsync(x.AdminA, x.Main, "5.000", On(2027, 2, 1)));
        var b2 = Id(await SeriesAtAsync(x.AdminA, x.Main, "4.000", On(2027, 4, 1)));

        var late = await SeriesAtAsync(x.SouthTech, x.South, "3.000", On(2027, 3, 1));

        Assert.True(Result(late, "total") == "5.000", $"South's run counts South's A1 only (3 + 2), never Main's B1: {late.ToJsonString()}");
        Assert.Equal(new[] { a1 }, Guids(late["priorRunIds"]));
        Assert.DoesNotContain(b1, Guids(late["priorRunIds"]));
        Assert.Equal(0L, await CountAsync(fx, x.Org, "SELECT count(*) FROM app.calc_recompute_request"));
        await RecomputeAsync(x.Org);
        Assert.Equal(0L, await SupersessionsOfAsync(x.Org, b2));
        Assert.Equal(0L, await SupersessionsOfAsync(x.Org, b1));
    }

    // ============================================================================ LOW-a: the completed audit lists what was replaced

    [Fact] // R1FIX LOW-a: R4 already has a supersession the series read does not see (mid-race retry, simulated): the job skips R4, and calculations.recompute.completed lists only R3 as superseded
    public async Task R1FIX_LOWa_GivenAlreadySupersededRun_WhenJobSkipsIt_ThenCompletedAuditListsOnlyReplacedRuns()
    {
        var x = await CtxAsync(fx, "lowa");
        await SeriesSetAsync(x);
        await SeriesRunAsync(x, "5.000", On(2027, 2, 1));
        var r3 = Id(await SeriesRunAsync(x, "4.000", On(2027, 4, 1)));
        var r4 = Id(await SeriesRunAsync(x, "1.000", On(2027, 4, 5)));
        var r2 = Id(await SeriesRunAsync(x, "3.000", On(2027, 3, 1)));
        var request = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.calc_recompute_request WHERE trigger_run_id = @t", ("t", r2)));
        Assert.NotEqual(Guid.Empty, request);
        var json = await RowCopyAsync(fx, x.Org, "calc_run", o =>
        {
            o["supersedes_run_id"] = r4.ToString();
            o["correction_reason"] = "QA: superseded elsewhere before the retry";
            o["series_key"] = "qa-elsewhere";
        }, "id = @r", ("r", r4));
        var insert = await InsertCopySqlAsync(fx, "calc_run");
        await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, insert, ("j", json)), commit: true);

        await RecomputeAsync(x.Org);

        Assert.Equal(1L, await SupersessionsOfAsync(x.Org, r3));
        var payload = JsonNode.Parse(Assert.Single(await AuditPayloadsAsync(fx, x.Org, RecomputeCompleted, request)))!;
        var listed = Guids(payload["superseded"]);
        Assert.True(listed.SequenceEqual([r3]), $"superseded lists only the runs replaced in this job (R3, not the skipped R4): {payload.ToJsonString()}");
    }

    // ============================================================================ LOW-b: the run list is not N+1

    private sealed class CalcSqlCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly List<IDisposable> _subscriptions = [];
        private int _count;

        public CalcSqlCounter() => _subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this));

        public bool On { get; set; }

        public int Count => Volatile.Read(ref _count);

        public void OnNext(DiagnosticListener value)
        {
            if (value.Name != "Microsoft.EntityFrameworkCore") return;
            lock (_subscriptions) _subscriptions.Add(value.Subscribe(this));
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (!On || !value.Key.EndsWith("CommandExecuting", StringComparison.Ordinal)) return;
            if (value.Value is Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData d && d.Command.CommandText.Contains("calc_", StringComparison.Ordinal)) Interlocked.Increment(ref _count);
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void Dispose()
        {
            lock (_subscriptions)
            {
                foreach (var s in _subscriptions) s.Dispose();
                _subscriptions.Clear();
            }
        }
    }

    [Fact] // R1FIX LOW-b (performance): listing 50 runs reads the calculation tables in at most 4 SQL statements (today one per run for the set and one for the superseding run)
    public async Task R1FIX_LOWb_GivenFiftyRuns_WhenListed_ThenAtMostFourCalcQueries()
    {
        var x = await CtxAsync(fx, "lowb");
        await LeakSetAsync(x);
        for (var i = 0; i < 50; i++) await LeakRunAsync(x, charge: (100 + i).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
        using var counter = new CalcSqlCounter();
        counter.On = true;
        var rows = await ListAsync(x.AdminA, $"{Runs}?calculation={Ratio}");
        counter.On = false;
        Assert.Equal(50, rows.Length);
        Assert.True(counter.Count >= 1, "detector control: the list's own calc_run query was counted");
        Assert.True(counter.Count <= 4, $"listing 50 runs used {counter.Count} SQL statements on the calc_ tables (at most 4)");
    }

    // ============================================================================ S1: the subject belongs to the run's site

    [Fact] // R1FIX S1: the South technician (calculations.create at South only) names a Main Plant work order as the subject of a South run: 404 with the body of an unknown order id, nothing stored; control: a South order is accepted
    public async Task R1FIX_S1_GivenSubjectOfAnotherSite_WhenRunPosted_Then404AndNothingStored()
    {
        var x = await CtxAsync(fx, "s1subj");
        await LeakSetAsync(x);
        var mainOrder = await R9Clk.OrderAsync(fx, x, x.Main, "Main plant chiller leak check");
        var southOrder = await R9Clk.OrderAsync(fx, x, x.South, "South chiller leak check");
        var body = RunBody(Ratio, LeakInputs(), On(2027, 3, 16), x.South, LeakCode);
        body["subjectKind"] = "work_order";
        body["subjectId"] = mainOrder;

        var res = await PostRunAsync(x.SouthTech, body);
        Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"a run naming another site's order is refused 404: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        var foreign = await Run5.Inv.NotFoundBodyAsync(res, "another site's order");
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));
        body["subjectId"] = Guid.CreateVersion7();
        Assert.Equal(await Run5.Inv.NotFoundBodyAsync(await PostRunAsync(x.SouthTech, body), "an unknown order id"), foreign); // the same body as an unknown id
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));

        body["subjectId"] = southOrder;
        await OkAsync(await PostRunAsync(x.SouthTech, body), "control: the South order");
        Assert.Equal(1L, await RunRowsAsync(fx, x.Org));
    }

    // ============================================================================ calculated steps (CR1, CR6, CR7)

    private static Dictionary<string, object?> Calculated(string label, Dictionary<string, object?>? map = null) => new(R4aQa.Step("calculated", label))
    {
        ["calculationName"] = "difference_from_reference", ["calculationVersion"] = 1, ["parameterSetCode"] = CalSet,
        ["inputMap"] = map ?? new Dictionary<string, object?> { ["reference"] = "step:1", ["reading"] = "step:2" },
        ["resultName"] = "difference", ["passResultName"] = "within_tolerance",
    };

    private async Task CalibrationSetAsync(WoQa.Ctx x)
    {
        var set = Id(await OkAsync(await DraftAsync(x.Admin, SetBody(CalSet, "difference_from_reference", 1,
            new Dictionary<string, object?> { ["tolerance"] = "0.10", ["rounding_mode"] = "half_away_from_zero", ["rounding_scale"] = "2" }, "2026-01-01")), "draft the calibration set"));
        await OkAsync(await ApproveAsync(await fx.Admin2Async(x.O), set), "approve the calibration set");
    }

    /// <summary>Reference (number), Reading (number, optional so it can be skipped), Difference (calculated); an order in progress with that checklist.</summary>
    private async Task<(WoQa.Ctx X, Guid Wo)> CalibrationOrderAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var bar = await R4aQa.BarAsync(fx, x);
        await CalibrationSetAsync(x);
        var (t, _) = await R4aQa.PublishedAsync(x.Admin, R4aQa.Unique("Gauge calibration"),
            [R4aQa.Step("number", "Reference", unit: bar), R4aQa.Step("number", "Reading", required: false, unit: bar), Calculated("Difference")]);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", R4aQa.With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));
        return (x, wo);
    }

    private Task<List<string>> RunsOfOrgAsync(Guid org) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text || '|' || root_run_id::text || '|' || coalesce(supersedes_run_id::text, '') || '|' || coalesce(correction_reason, '')
              || '|' || (NOT EXISTS (SELECT 1 FROM app.calc_run n WHERE n.supersedes_run_id = r.id))::text
            FROM app.calc_run r ORDER BY created_at, id
            """));

    [Fact] // R1FIX CR6 (High): the source reading revised twice: one current run (the earlier ones superseded "Source step revised"), one root run id across the three, the step names the current run
    public async Task R1FIX_CR6_GivenSourceRevisedTwice_WhenRecalculated_ThenOneCurrentRunOneRoot()
    {
        var (x, wo) = await CalibrationOrderAsync("r1fix-cr6");
        await R4aQa.RecordOkAsync(x.Admin, wo, await R4aQa.StepIdAsync(x.Admin, wo, "Reference"), "done", value: "10.00");
        var reading = await R4aQa.StepIdAsync(x.Admin, wo, "Reading");
        await R4aQa.RecordOkAsync(x.Admin, wo, reading, "done", value: "10.12");
        var firstRun = Guid.Parse((string)(await R4aQa.StepAsync(x.Admin, wo, "Difference"))["calculationRunId"]!);
        await R4aQa.RecordOkAsync(x.Admin, wo, reading, "done", value: "10.05");
        await R4aQa.RecordOkAsync(x.Admin, wo, reading, "done", value: "10.08");

        var step = await R4aQa.StepAsync(x.Admin, wo, "Difference");
        Assert.Equal("0.08", (string?)step["valueText"]);
        var current = Guid.Parse((string)step["calculationRunId"]!);
        var runs = (await RunsOfOrgAsync(x.Org)).Select(r => r.Split('|')).ToList();
        Assert.Equal(3, runs.Count);
        var live = runs.Where(r => r[4] == "true").ToList();
        Assert.True(live.Count == 1, $"exactly one current run after two revisions (id|root|supersedes|reason|current): {string.Join(" ; ", runs.Select(r => string.Join('|', r)))}");
        Assert.Equal(current.ToString(), live[0][0]);
        Assert.Single(runs.Select(r => r[1]).Distinct());
        Assert.Equal(firstRun.ToString(), runs[0][1]); // the root is the first run
        Assert.All(runs.Skip(1), r => Assert.Equal("Source step revised", r[3]));
    }

    [Fact] // R1FIX CR7 (RS): the source reading revised to skipped: the calculated step returns to pending (value, out_of_tolerance and run id cleared) with a checklists.step.revised row keeping the old value
    public async Task R1FIX_CR7_GivenSourceRevisedToSkipped_WhenRecalculated_ThenCalculatedStepPendingAndRevisionAudited()
    {
        var (x, wo) = await CalibrationOrderAsync("r1fix-cr7");
        await R4aQa.RecordOkAsync(x.Admin, wo, await R4aQa.StepIdAsync(x.Admin, wo, "Reference"), "done", value: "10.00");
        var reading = await R4aQa.StepIdAsync(x.Admin, wo, "Reading");
        await R4aQa.RecordOkAsync(x.Admin, wo, reading, "done", value: "10.12");
        var calc = await R4aQa.StepAsync(x.Admin, wo, "Difference");
        Assert.Equal("fail", (string?)calc["result"]);

        await R4aQa.RecordOkAsync(x.Admin, wo, reading, "skipped", skipReason: "Gauge removed for repair");

        var after = await R4aQa.StepAsync(x.Admin, wo, "Difference");
        Assert.True((string?)after["result"] == "pending", $"the calculated step is pending again once its source has no reading: {after.ToJsonString()}");
        Assert.Null((string?)after["valueText"]);
        Assert.Null((string?)after["calculationRunId"]);
        Assert.NotEqual(true, (bool?)after["outOfTolerance"]);
        var old = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT coalesce(old_value::text, '') FROM audit.audit_event WHERE action = 'checklists.step.revised' AND entity_id = @s ORDER BY seq", ("s", WoQa.Id(calc))));
        Assert.Contains(old, o => o.Contains("0.12", StringComparison.Ordinal));
    }

    [Fact] // R1FIX CR1: a person who records steps but lacks calculations.create records the source reading (2xx); the calculated step stays pending and no run is stored
    public async Task R1FIX_CR1_GivenRecorderWithoutCalculationsCreate_WhenSourceRecorded_Then2xxAndCalculatedStepPending()
    {
        var (x, wo) = await CalibrationOrderAsync("r1fix-cr1a");
        var role = await CustodyQa.CustomRoleAsync(x.Admin, "Calibration recorder", "work_orders.view", "work_orders.execute", "work_orders.assign", "calculations.view");
        var email = $"rec.{Guid.NewGuid():N}"[..20] + $"@{x.O.Org.Code}.test";
        await fx.CreateUserWithRoleAsync(x.Org, "Rae Recorder", email, role);
        var recorder = await fx.SessionAsync(x.O.Org.Code, email);
        await R4aQa.RecordOkAsync(x.Admin, wo, await R4aQa.StepIdAsync(x.Admin, wo, "Reference"), "done", value: "10.00");

        var res = await R4aQa.RecordAsync(recorder, wo, await R4aQa.StepIdAsync(x.Admin, wo, "Reading"), "done", value: "10.12", rvFrom: x.Admin);
        Assert.True(res.IsSuccessStatusCode, $"the reading is recorded although the recorder cannot run calculations: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("10.12", (string?)(await R4aQa.StepAsync(x.Admin, wo, "Reading"))["valueText"]);
        Assert.Equal("pending", (string?)(await R4aQa.StepAsync(x.Admin, wo, "Difference"))["result"]);
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));
    }

    [Fact] // R1FIX CR1: a mapped value the calculation cannot read (a non-numeric constant reference) leaves the calculated step pending and the source reading is recorded (2xx); a refusal of the map at template save is also accepted
    public async Task R1FIX_CR1_GivenNonNumericMappedValue_WhenSourceRecorded_Then2xxAndCalculatedStepPending()
    {
        var x = await WoQa.SetupAsync(fx, "r1fix-cr1b");
        var bar = await R4aQa.BarAsync(fx, x);
        await CalibrationSetAsync(x);
        var created = await R3.CreatedJsonAsync(await R4aQa.CreateTemplateAsync(x.Admin, R4aQa.NewTemplate(R4aQa.Unique("Gauge calibration"))));
        var template = WoQa.Id(created);
        var version = R4aQa.DraftId(await R4aQa.TemplateAsync(x.Admin, template));
        var put = await R4aQa.PutVersionAsync(x.Admin, template, version,
            [R4aQa.Step("number", "Reading", unit: bar), Calculated("Difference", new Dictionary<string, object?> { ["reference"] = "n/a", ["reading"] = "step:1" })]);
        if (put.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            Assert.Contains("inputMap", await put.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase); // refused at save: the alternative fix
            return;
        }

        await WoQa.OkAsync(put, "PUT version steps");
        await WoQa.OkAsync(await R4aQa.PublishAsync(x.Admin, template, version), "publish");
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", R4aQa.With(WoQa.NewWo(x, type: x.TypeRoutinePm), template));

        var res = await R4aQa.RecordAsync(x.Admin, wo, await R4aQa.StepIdAsync(x.Admin, wo, "Reading"), "done", value: "10.12");
        Assert.True(res.IsSuccessStatusCode, $"the reading is recorded although the constant reference is not a number: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("pending", (string?)(await R4aQa.StepAsync(x.Admin, wo, "Difference"))["result"]);
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));
    }
}
