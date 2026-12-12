using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R9Calc;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1a (QA, red first): the calculation registry through the API and at the database floor (PEN-06-AC1 to AC5, AC7 to AC9, PEN-08-AC4).
/// Each test builds its own organization (R9Calc.CtxAsync: administrators A and B, site South, a South technician, a Main-only administrator)
/// on the pinned 2027-04-10 host (R9Calc C1). Synthetic data only. Red until R1 (404 on the routes, missing tables, missing services).
/// </summary>
public sealed class CalcRunTests(TestDatabase fx)
{
    private const string NotAllowed = CalculationCodes.ActorNotAllowed;
    private const string AlreadySuperseded = CalculationCodes.AlreadySuperseded;

    // ============================================================================ PEN-06-AC1: replay gives the same result

    [Fact] // PEN-06-AC1: the stored run of ratio_annualized v1 has rate_percent "25.00"; the replay answers match true with the equal result hash, and stores no run
    public async Task PEN06_AC1_GivenApprovedSetAndRun_WhenReplayed_ThenSameResultAndNoNewRun()
    {
        var x = await CtxAsync(fx, "ac1");
        var set = await LeakSetAsync(x);
        var run = await LeakRunAsync(x);
        Assert.Equal("25.00", Result(run, "rate_percent"));
        Assert.Equal(Ratio, S(run, "calculation"));
        Assert.Equal("1", S(run, "version"));
        Assert.Equal(set, G(run, "parameterSetId"));
        Assert.Equal("6.000", S(run["inputs"], "quantity_added"));
        Assert.Equal("120.000", S(run["inputs"], "charge"));
        Assert.False(string.IsNullOrEmpty(S(run, "resultHash")), "the run stores a result hash");
        var runId = Id(run);
        var rowsBefore = await RunRowsAsync(fx, x.Org);
        Assert.Equal(1L, rowsBefore);

        var replay = await OkAsync(await OpPostAsync(x.AdminA, $"{Runs}/{runId}/replay", new { }), "replay");
        Assert.True((bool?)replay["match"] == true, $"replay match true: {replay.ToJsonString()}");
        Assert.Equal(S(run, "resultHash"), S(replay, "replayedResultHash"));
        Assert.Equal(S(replay, "storedResultHash"), S(replay, "replayedResultHash"));
        Assert.Equal("25.00", S(replay["replayedResults"], "rate_percent"));
        Assert.Equal("25.00", S(replay["storedResults"], "rate_percent"));
        Assert.Equal(rowsBefore, await RunRowsAsync(fx, x.Org)); // the replay stores no run

        // the stored row itself: version, inputs and results are strings in jsonb (D3)
        var stored = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT calculation_name, calculation_version, results->>'rate_percent', jsonb_typeof(results->'rate_percent'), jsonb_typeof(inputs->'charge') FROM app.calc_run WHERE id = @i", ("i", runId)));
        Assert.Equal(["ratio_annualized|1|25.00|string|string"], stored);
    }

    [Fact] // PEN-06-AC1 (list): GET /calculations lists the registered calculations with name, version and citation
    public async Task PEN06_AC1_GivenRegistry_WhenListed_ThenThreeShippedCalculations()
    {
        var x = await CtxAsync(fx, "list");
        var items = await ListAsync(x.AdminA, Calcs);
        foreach (var name in new[] { Ratio, "difference_from_reference", Total })
        {
            var hit = items.SingleOrDefault(i => S(i, "name") == name && S(i, "version") == "1");
            Assert.True(hit is not null, $"{name} v1 is listed: {new JsonArray([.. items.Select(i => i.DeepClone())]).ToJsonString()}");
            Assert.False(string.IsNullOrWhiteSpace(S(hit, "citation")), $"{name}: a citation");
        }
    }

    // ============================================================================ PEN-06-AC2: never edited; correction is a new run

    [Fact] // PEN-06-AC2: UPDATE and DELETE of a stored run are refused by the database as ww_app (no grant) and by the frozen trigger (as the superuser); the row is unchanged
    public async Task PEN06_AC2_GivenStoredRun_WhenUpdatedOrDeleted_ThenRefusedByDatabase()
    {
        var x = await CtxAsync(fx, "ac2db");
        await LeakSetAsync(x);
        var runId = Id(await LeakRunAsync(x));
        string Row() => "SELECT results::text || '|' || coalesce(correction_reason, '') FROM app.calc_run WHERE id = @i";
        var before = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, Row(), ("i", runId)));

        var upd = await fx.AsAppAsync(x.Org, c => TryAsync(c, "UPDATE app.calc_run SET correction_reason = 'tampered' WHERE id = @i", ("i", runId)));
        Assert.True(upd?.SqlState == Npgsql.PostgresErrorCodes.InsufficientPrivilege, $"ww_app UPDATE refused 42501 (no grant): {upd?.SqlState} {upd?.MessageText}");
        var del = await fx.AsAppAsync(x.Org, c => TryAsync(c, "DELETE FROM app.calc_run WHERE id = @i", ("i", runId)));
        Assert.True(del?.SqlState == Npgsql.PostgresErrorCodes.InsufficientPrivilege, $"ww_app DELETE refused 42501 (no grant): {del?.SqlState} {del?.MessageText}");

        // the frozen trigger holds even for a role that has the privilege (the superuser bypasses grants and RLS, not triggers)
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            var ex = await Sql.RaisesAsync(super, "UPDATE app.calc_run SET correction_reason = 'tampered' WHERE id = @i", ("i", runId));
            Assert.NotEqual(Npgsql.PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        }

        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await Sql.RaisesAsync(super, "DELETE FROM app.calc_run WHERE id = @i", ("i", runId));
        }

        Assert.Equal(before, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, Row(), ("i", runId))));
    }

    [Fact] // PEN-06-AC2: a supersede with charge "125.000" and a reason stores a NEW run "24.00" pointing at the old one; the old run is unchanged; a second supersede is 409; run.superseded is audited
    public async Task PEN06_AC2_GivenStoredRun_WhenSuperseded_ThenNewRunOldUnchangedSecondRefused409()
    {
        var x = await CtxAsync(fx, "ac2");
        await LeakSetAsync(x);
        var old = await LeakRunAsync(x);
        var oldId = Id(old);

        var corrected = await OkAsync(await SupersedeAsync(x.AdminA, oldId, LeakInputs("125.000"), "Charge corrected from nameplate"), "supersede");
        var newId = Id(corrected);
        Assert.NotEqual(oldId, newId);
        Assert.Equal("24.00", Result(corrected, "rate_percent"));
        Assert.Equal(oldId, G(corrected, "supersedesRunId"));
        Assert.Equal("Charge corrected from nameplate", S(corrected, "correctionReason"));

        var reread = await GetRunAsync(x.AdminA, oldId);
        Assert.Equal("25.00", Result(reread, "rate_percent"));
        Assert.Equal("120.000", S(reread["inputs"], "charge"));
        Assert.Equal(S(old, "resultHash"), S(reread, "resultHash"));
        Assert.Equal(newId, G(reread, "supersededByRunId"));
        Assert.Equal(1L, await CountAsync(fx, x.Org, "SELECT count(*) FROM app.calc_run WHERE supersedes_run_id = @o", ("o", oldId)));

        await RefusedAsync(await SupersedeAsync(x.AdminB, oldId, LeakInputs("126.000"), "A second correction"), 409, AlreadySuperseded, null, "second supersede of the old run");
        Assert.Equal(2L, await RunRowsAsync(fx, x.Org));
        Assert.True(await AuditAsync(fx, x.Org, RunSuperseded, newId) + await AuditAsync(fx, x.Org, RunSuperseded, oldId) >= 1, "calculations.run.superseded is audited");
    }

    [Fact] // PEN-06-AC2 (negative): a supersede without a reason is refused 422 and stores nothing
    public async Task PEN06_AC2_GivenNoReason_WhenSuperseded_Then422NothingStored()
    {
        var x = await CtxAsync(fx, "ac2r");
        await LeakSetAsync(x);
        var oldId = Id(await LeakRunAsync(x));
        await RefusedAsync(await SupersedeAsync(x.AdminA, oldId, LeakInputs("125.000"), "   "), 422, null, null, "supersede without a reason");
        Assert.Equal(1L, await RunRowsAsync(fx, x.Org));
    }

    // ============================================================================ PEN-06-AC3: decimals are strings with a declared scale

    [Theory] // PEN-06-AC3 (negative): a JSON number, a string at the wrong scale, or a missing input is refused 422 "Send quantities as text with 3 decimals" (or a field message) and nothing is stored
    [InlineData("number", true)]
    [InlineData("120.5000", true)]
    [InlineData("120.5", true)]
    [InlineData("missing", false)]
    public async Task PEN06_AC3_GivenChargeNotAScaledString_WhenPosted_Then422NothingStored(string charge, bool scaleMessage)
    {
        var x = await CtxAsync(fx, "ac3");
        await LeakSetAsync(x);
        var inputs = LeakInputs();
        if (charge == "number") inputs["charge"] = 120.5m;
        else if (charge == "missing") inputs.Remove("charge");
        else inputs["charge"] = charge;

        await RefusedAsync(await PostRunAsync(x.AdminA, RunBody(Ratio, inputs, On(2027, 3, 16), x.South, LeakCode)), 422, null,
            scaleMessage ? "Send quantities as text with 3 decimals" : null, $"charge {charge}");
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));
    }

    [Fact] // PEN-06-AC3 / PEN-08 structural half: a direct insert of a JSON number into calc_run.inputs (or results) is refused by the CHECK (23514); control: the same row with strings inserts (rolled back)
    public async Task PEN06_AC3_GivenJsonNumberInInputs_WhenInsertedDirectly_ThenRefusedByCheck()
    {
        var x = await CtxAsync(fx, "ac3db");
        await LeakSetAsync(x);
        await LeakRunAsync(x);
        string row;
        await using (var super = await fx.OpenAsync(DbRole.Super))
            row = await Sql.ScalarAsync<string>(super, "SELECT to_jsonb(t)::text FROM app.calc_run t WHERE org_id = @o LIMIT 1", ("o", x.Org));
        Assert.False(string.IsNullOrEmpty(row), "a seeded run row");
        var cols = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'calc_run' AND is_generated <> 'ALWAYS' ORDER BY ordinal_position"));
        var list = string.Join(", ", cols);
        var insert = $"INSERT INTO app.calc_run ({list}) SELECT {list} FROM jsonb_populate_record(NULL::app.calc_run, @j::jsonb)";

        JsonObject Copy(Action<JsonObject> change)
        {
            var o = (JsonNode.Parse(row) as JsonObject)!;
            o["id"] = Guid.CreateVersion7().ToString();
            o["supersedes_run_id"] = null;
            change(o);
            return o;
        }

        var numberInput = Copy(o => o["inputs"]!["charge"] = 120.5m).ToJsonString();
        var numberResult = Copy(o => o["results"]!["rate_percent"] = 25m).ToJsonString();
        var strings = Copy(_ => { }).ToJsonString();

        var e1 = await fx.AsAppAsync(x.Org, c => TryAsync(c, insert, ("j", numberInput)));
        Assert.True(e1?.SqlState == Npgsql.PostgresErrorCodes.CheckViolation, $"a JSON number in inputs is refused by the CHECK: {e1?.SqlState} {e1?.MessageText}");
        var e2 = await fx.AsAppAsync(x.Org, c => TryAsync(c, insert, ("j", numberResult)));
        Assert.True(e2?.SqlState == Npgsql.PostgresErrorCodes.CheckViolation, $"a JSON number in results is refused by the CHECK: {e2?.SqlState} {e2?.MessageText}");
        var ok = await fx.AsAppAsync(x.Org, c => TryAsync(c, insert, ("j", strings)));
        Assert.True(ok is null, $"control: the same row with strings inserts (rolled back): {ok?.SqlState} {ok?.MessageText}");
    }

    // ============================================================================ PEN-06-AC4: parameter set by as-of date, two-person approval

    [Fact] // PEN-06-AC4: v2 (limit "15.00", from 2027-03-15) drafted by A: A's approval is refused 403 with the plain rule; B approves (audited); a run on 2027-03-12 uses v1 and one on 2027-03-15 uses v2
    public async Task PEN06_AC4_GivenV2DraftedByA_WhenApproved_ThenOtherPersonOnlyAndRunsPickSetByAsOfDate()
    {
        var x = await CtxAsync(fx, "ac4");
        var v1 = await LeakSetAsync(x);
        var v2 = Id(await OkAsync(await DraftAsync(x.AdminA, SetBody(LeakCode, Ratio, 1, LeakParams("15.00"), "2027-03-15")), "draft v2"));
        var draft = await ListAsync(x.AdminA, Sets);
        Assert.Equal("draft", S(draft.Single(s => G(s, "id") == v2), "status"));

        await RefusedAsync(await ApproveAsync(x.AdminA, v2), 403, null, "You drafted this set; another administrator must approve it", "A approves A's own draft");
        Assert.Equal(0L, await AuditAsync(fx, x.Org, SetApproved, v2));
        await OkAsync(await ApproveAsync(x.AdminB, v2), "B approves v2");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, SetApproved, v2));

        var early = await RunOkAsync(x.AdminA, RunBody(Ratio, LeakInputs(), On(2027, 3, 12), x.South, LeakCode), "run on 2027-03-12");
        var onDay = await RunOkAsync(x.AdminA, RunBody(Ratio, LeakInputs(), On(2027, 3, 15), x.South, LeakCode), "run on 2027-03-15");
        Assert.Equal(v1, G(early, "parameterSetId"));
        Assert.Equal(v2, G(onDay, "parameterSetId"));
        Assert.Equal("2027-03-12", S(early, "asOfDate"));
        Assert.Equal("2027-03-15", S(onDay, "asOfDate"));
        Assert.Equal("25.00", Result(early, "rate_percent"));
        Assert.Equal("25.00", Result(onDay, "rate_percent"));
    }

    [Fact] // PEN-06-AC4 (negative): an approved set overlapping an existing approved set of the same code (same start as v2, to the year end) is refused 409 calc_parameter_overlap, at save or at approval
    public async Task PEN06_AC4_GivenOverlappingSet_WhenApproved_Then409Overlap()
    {
        var x = await CtxAsync(fx, "ac4o");
        await LeakSetAsync(x);
        var v2 = Id(await OkAsync(await DraftAsync(x.AdminA, SetBody(LeakCode, Ratio, 1, LeakParams("15.00"), "2027-03-15")), "draft v2"));
        await OkAsync(await ApproveAsync(x.AdminB, v2), "B approves v2");

        var res = await DraftAsync(x.AdminA, SetBody(LeakCode, Ratio, 1, LeakParams("12.00"), "2027-03-15", "2027-12-31"));
        if (res.StatusCode == HttpStatusCode.Conflict)
        {
            await RefusedAsync(res, 409, CalculationCodes.ParameterOverlap, null, "overlapping set refused at save");
            return;
        }

        var v3 = Id(await OkAsync(res, "draft v3"));
        await RefusedAsync(await ApproveAsync(x.AdminB, v3), 409, CalculationCodes.ParameterOverlap, null, "approve an overlapping set");
        Assert.Equal(0L, await AuditAsync(fx, x.Org, SetApproved, v3));
    }

    [Theory] // PEN-06-AC4 / PEN-08-AC4 (negative): a parameter set that does not match the calculation's parameter spec is refused 422 at save (unknown rounding mode, a JSON number, a missing limit, an unknown calculation, no citation)
    [InlineData("mode")]
    [InlineData("number")]
    [InlineData("missing")]
    [InlineData("calc")]
    [InlineData("citation")]
    public async Task PEN08_AC4_GivenInvalidParameterSet_WhenSaved_Then422(string what)
    {
        var x = await CtxAsync(fx, "set422");
        var p = LeakParams();
        var body = SetBody(LeakCode, Ratio, 1, p, "2027-01-01");
        switch (what)
        {
            case "mode": p["rounding_mode"] = "half_up"; break;
            case "number": p["limit"] = 20m; break;
            case "missing": p.Remove("limit"); break;
            case "calc": body["calculation"] = "no_such_calc"; break;
            case "citation": body["citation"] = " "; break;
        }

        await RefusedAsync(await DraftAsync(x.AdminA, body), 422, null, null, $"parameter set with {what}");
        Assert.Equal(0L, await CountAsync(fx, x.Org, "SELECT count(*) FROM app.calc_parameter_set"));
    }

    [Fact] // PEN-08-AC4: one set rounds half_away_from_zero at scale 3, another half_even; the stored runs answer "0.003" and "0.002" and the rounding is in the run's parameter set
    public async Task PEN08_AC4_GivenTwoRoundingSets_WhenRunsStored_ThenThreeAndTwoThousandthsAndModeStored()
    {
        var x = await CtxAsync(fx, "pen08");
        var away = await ApprovedSetAsync(x, SetBody("test_pack.round.away", Ratio, 1, LeakParams("20.000", "half_away_from_zero", "3"), "2027-01-01"));
        var even = await ApprovedSetAsync(x, SetBody("test_pack.round.even", Ratio, 1, LeakParams("20.000", "half_even", "3"), "2027-01-01"));
        var inputs = new Dictionary<string, object?> { ["quantity_added"] = "0.001", ["charge"] = "40.000", ["period_start"] = "2027-01-01", ["period_end"] = "2028-01-01" };

        var a = await RunOkAsync(x.AdminA, RunBody(Ratio, inputs, On(2027, 3, 16), x.South, "test_pack.round.away"), "half away run");
        var e = await RunOkAsync(x.AdminA, RunBody(Ratio, inputs, On(2027, 3, 16), x.South, "test_pack.round.even"), "half even run");
        Assert.Equal("0.003", Result(a, "rate_percent"));
        Assert.Equal("0.002", Result(e, "rate_percent"));
        Assert.Equal(away, G(a, "parameterSetId"));
        Assert.Equal(even, G(e, "parameterSetId"));

        var sets = await ListAsync(x.AdminA, Sets);
        Assert.Equal("half_away_from_zero", S(sets.Single(s => G(s, "id") == away)["parameters"], "rounding_mode"));
        Assert.Equal("half_even", S(sets.Single(s => G(s, "id") == even)["parameters"], "rounding_mode"));
        Assert.Equal("3", S(sets.Single(s => G(s, "id") == even)["parameters"], "rounding_scale"));
    }

    [Fact] // PEN-06 (negative): a run on a date no approved set covers (before the first set starts) is refused 422 and stores nothing
    public async Task PEN06_AC4_GivenNoSetInForce_WhenRun_Then422NothingStored()
    {
        var x = await CtxAsync(fx, "noset");
        await LeakSetAsync(x, from: "2027-03-01");
        await RefusedAsync(await PostRunAsync(x.AdminA, RunBody(Ratio, LeakInputs(), On(2027, 2, 15), x.South, LeakCode)), 422, null, null, "run before the first set");
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));
    }

    // ============================================================================ PEN-06-AC5: actor kinds (RS identity, K507)

    [Fact] // PEN-06-AC5 / K507: a service account (API key holding calculations.create) posting a run is refused 403 calculation_actor_not_allowed and nothing is stored
    public async Task PEN06_AC5_GivenServiceAccount_WhenRunPosted_Then403ActorNotAllowed()
    {
        var x = await CtxAsync(fx, "ac5sa");
        await LeakSetAsync(x);
        var account = Guid.Parse((string)(await OkAsync(await OpPostAsync(x.AdminA, "/api/v1/service-accounts",
            new { name = "Calc feed " + Hex(4), purpose = "QA machine client", ownerUserId = x.AdminAId, scopes = new[] { "calculations.create", "calculations.view" } }), "service account"))["id"]!);
        var key = (string)(await OkAsync(await OpPostAsync(x.AdminA, $"/api/v1/service-accounts/{account}/keys",
            new { label = "qa key", scopes = new[] { "calculations.create", "calculations.view" }, expiresOn = new DateOnly(2027, 6, 1) }), "key"))["key"]!;

        using var http = Host(fx).CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-Api-Key", key);
        http.DefaultRequestHeaders.Add(OpHeader, Guid.NewGuid().ToString());
        var res = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, Runs, RunBody(Ratio, LeakInputs(), On(2027, 3, 16), x.South, LeakCode));
        await RefusedAsync(res, 403, NotAllowed, null, "service account run");
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));
    }

    [Theory] // PEN-06-AC5 / K507 / D30: through ICalculationRunner (the Contracts seam other modules use) an AI, rule, contact or operator actor, or a service account, is refused 403 calculation_actor_not_allowed and nothing is stored
    [InlineData(ActorKind.Ai)]
    [InlineData(ActorKind.Rule)]
    [InlineData(ActorKind.ServiceAccount)]
    [InlineData(ActorKind.Contact)]
    [InlineData(ActorKind.Operator)]
    public async Task PEN06_AC5_GivenNonPersonActor_WhenRunnerCalled_Then403ActorNotAllowed(ActorKind kind)
    {
        var x = await CtxAsync(fx, "ac5k");
        await LeakSetAsync(x);
        var inputs = LeakInputs().ToDictionary(k => k.Key, k => System.Text.Json.JsonSerializer.SerializeToElement((string)k.Value!));
        var ex = await Record.ExceptionAsync(() => JobServices.GetRequiredService<IUnitOfWork>().RunAsync(x.Org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorKind = kind;
            actor.ActorId = Ids.New();
            actor.ActorName = "QA " + kind;
            return await sp.GetRequiredService<ICalculationRunner>().RunAsync(new CalcRunRequest(Ratio, 1, inputs, On(2027, 3, 16), x.South, null, null, null, LeakCode));
        }));

        Assert.True(ex is CodedException { Status: 403 } ce && ce.Code == NotAllowed, $"{kind}: 403 {NotAllowed}, got {ex?.GetType().Name}: {ex?.Message}");
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));
    }

    [Fact] // PEN-06-AC5 control: a person (the South technician, calculations.create at South) is allowed through the API
    public async Task PEN06_AC5_Control_GivenPerson_WhenRunPosted_ThenStored()
    {
        var x = await CtxAsync(fx, "ac5p");
        await LeakSetAsync(x);
        var run = await LeakRunAsync(x, x.SouthTech);
        Assert.Equal("user", S(run, "actorKind"));
        Assert.Equal(1L, await RunRowsAsync(fx, x.Org));
    }

    // ============================================================================ PEN-06-AC7: audit in the same transaction

    [Fact] // PEN-06-AC7: calculations.run.completed carries calculation, version, parameter set and result hash; with a forced audit failure no run row exists; control: the same request then succeeds
    public async Task PEN06_AC7_GivenForcedAuditFailure_WhenRunPosted_ThenNoRunRow()
    {
        var x = await CtxAsync(fx, "ac7");
        var set = await LeakSetAsync(x);
        var body = RunBody(Ratio, LeakInputs(), On(2027, 3, 16), x.South, LeakCode);

        var refused = await WithAuditRefusedAsync(fx, x.Org, RunCompleted, () => PostRunAsync(x.AdminA, body));
        Assert.False(refused.IsSuccessStatusCode, $"the run fails when its audit row cannot be written, got {(int)refused.StatusCode}");
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));

        var run = await OkAsync(await PostRunAsync(x.AdminA, body), "control: the same run once the audit can be written");
        var payloads = await AuditPayloadsAsync(fx, x.Org, RunCompleted, Id(run));
        Assert.True(payloads.Count == 1, $"one calculations.run.completed row for the run ({payloads.Count})");
        var p = payloads[0];
        Assert.Contains(Ratio, p, StringComparison.Ordinal);
        Assert.Contains(set.ToString(), p, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(S(run, "resultHash")!, p, StringComparison.Ordinal);
        var json = JsonNode.Parse(p);
        Assert.Contains(Leaves(json), kv => kv.Key.Contains("version", StringComparison.OrdinalIgnoreCase) && kv.Value == "1");
    }

    private static IEnumerable<KeyValuePair<string, string>> Leaves(JsonNode? n)
    {
        switch (n)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                {
                    if (v is JsonValue jv) yield return new(k, jv.ToString());
                    foreach (var inner in Leaves(v)) yield return inner;
                }

                break;
            case JsonArray a:
                foreach (var item in a)
                foreach (var inner in Leaves(item))
                    yield return inner;
                break;
        }
    }

    // ============================================================================ PEN-06-AC8: idempotent run, concurrent supersede

    [Fact] // PEN-06-AC8: the same run request twice with one X-Client-Operation-Id stores one run and the second answer is the first
    public async Task PEN06_AC8_GivenSameOperationIdTwice_WhenPosted_ThenOneRunSameAnswer()
    {
        var x = await CtxAsync(fx, "ac8i");
        await LeakSetAsync(x);
        var op = "op-" + Guid.NewGuid().ToString("N");
        var body = RunBody(Ratio, LeakInputs(), On(2027, 3, 16), x.South, LeakCode);
        var first = await OkAsync(await PostRunAsync(x.AdminA, body, op), "first");
        var second = await OkAsync(await PostRunAsync(x.AdminA, body, op), "replayed");
        Assert.Equal(Id(first), Id(second));
        Assert.Equal(1L, await RunRowsAsync(fx, x.Org));
    }

    [Fact] // PEN-06-AC8: POST /calculations/runs without X-Client-Operation-Id is refused 400 operation_id_required and stores nothing
    public async Task PEN06_AC8_GivenNoOperationId_WhenPosted_Then400()
    {
        var x = await CtxAsync(fx, "ac8n");
        await LeakSetAsync(x);
        await RefusedAsync(await x.AdminA.PostAsync(Runs, RunBody(Ratio, LeakInputs(), On(2027, 3, 16), x.South, LeakCode)), 400, "operation_id_required", null, "no operation id");
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));
    }

    [Fact] // PEN-06-AC8: two people supersede the same run at once: exactly one supersession exists and the loser gets 409 calc_run_already_superseded
    public async Task PEN06_AC8_GivenConcurrentSupersede_WhenBothCommit_ThenOneWinsOther409()
    {
        var x = await CtxAsync(fx, "ac8c");
        await LeakSetAsync(x);
        var oldId = Id(await LeakRunAsync(x));

        var answers = await Task.WhenAll(
            SupersedeAsync(x.AdminA, oldId, LeakInputs("125.000"), "Charge corrected from nameplate"),
            SupersedeAsync(x.AdminB, oldId, LeakInputs("124.000"), "Charge corrected by the second person"));
        Assert.Equal(1, answers.Count(r => r.IsSuccessStatusCode));
        var loser = answers.Single(r => !r.IsSuccessStatusCode);
        await RefusedAsync(loser, 409, AlreadySuperseded, null, "the losing supersede");
        Assert.Equal(1L, await CountAsync(fx, x.Org, "SELECT count(*) FROM app.calc_run WHERE supersedes_run_id = @o", ("o", oldId)));
    }

    // ============================================================================ PEN-06-AC9: unknown calculation

    [Theory] // PEN-06-AC9 (negative): a run naming an unknown calculation (or an unknown version) is refused 422 "Unknown calculation" and nothing is stored
    [InlineData("no_such_calc", 1)]
    [InlineData("ratio_annualized", 9)]
    public async Task PEN06_AC9_GivenUnknownCalculation_WhenPosted_Then422NothingStored(string name, int version)
    {
        var x = await CtxAsync(fx, "ac9");
        await LeakSetAsync(x);
        await RefusedAsync(await PostRunAsync(x.AdminA, RunBody(name, LeakInputs(), On(2027, 3, 16), x.South, LeakCode, version: version)), 422, null, "Unknown calculation", name);
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));
    }

    [Fact] // PEN-06 (negative, checklist floor): an unauthenticated run is refused 401; an Auditor (calculations.view only) is refused 403; neither stores a run
    public async Task PEN06_GivenUnauthenticatedOrViewOnly_WhenRunPosted_ThenRefused()
    {
        var x = await CtxAsync(fx, "auth");
        await LeakSetAsync(x);
        var anon = new ApiClient(Host(fx));
        var res = await OpPostAsync(anon, Runs, RunBody(Ratio, LeakInputs(), On(2027, 3, 16), x.South, LeakCode));
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);

        var email = $"aud.{Hex(8)}@{x.O.Org.Code}.test";
        await fx.CreateUserAsync(x.Org, "Ava Auditor", email, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Auditor);
        var auditor = await SignInAsync(fx, x.O.Org.Code, email);
        await RefusedAsync(await PostRunAsync(auditor, RunBody(Ratio, LeakInputs(), On(2027, 3, 16), x.South, LeakCode)), 403, null, null, "auditor run");
        Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync(Calcs)).StatusCode); // control: view is granted
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));
    }

    [Fact] // PEN-06 (negative): a malformed body (no inputs object) is refused 4xx and stores nothing
    public async Task PEN06_GivenMalformedBody_WhenPosted_Then4xx()
    {
        var x = await CtxAsync(fx, "malformed");
        await LeakSetAsync(x);
        var res = await PostRunAsync(x.AdminA, new Dictionary<string, object?> { ["calculation"] = Ratio, ["inputs"] = "not an object", ["parameterSetCode"] = LeakCode });
        Assert.True((int)res.StatusCode is 400 or 422, $"malformed body refused 400 or 422, got {(int)res.StatusCode}");
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));
    }
}
