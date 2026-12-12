using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R3 review fixes (QA H14, second batch, red first against b9ca1702), integration layer. Synthetic data only, fixed scenario dates
/// (R14.Date / Dy of the scenario year Y). Reuses R14R3 (exceedance world, test locator, job services, clock reads, adopt of clock content).
/// QA seams (the Developer builds to them or raises them at Gate 4):
/// H6. R3-1: start refusals are kept apart per subject: set-up SQL makes ref84.followup's repeat policy earliest_wins (the 'first' policy whose
///     start key is event:&lt;code&gt;), and version 1 takes effect 1 Apr, so two held initial tests on two appliances' records in March are both
///     refused not_effective (the no_record reason cannot be reached for an entry event: the event's own record is always a subject).
/// H7. R3-2: a pair the sweep can never record (set-up: 501 superseding pairs copied with series key appliance:qa-rejected, older than the real
///     pair) never starves a later good pair.
/// H8. R3-7: the self-test reads the vector set of every content version pinned at a site of the organization (VectorSetVersion names each).
/// </summary>
public sealed class RefrigerantReviewFixR3Tests(TestDatabase fx)
{
    // ================================================================================================ R3-1 refusal dedupe per subject

    [Fact] // R3-1: two appliances' held initial tests (13 and 14 Mar) before ref84.followup takes effect (1 Apr), policy first: two clocks.clock.start_refused rows and two ref_clock_start_refused notices to Dana, no clock. Red now: the refusal is deduped on template, start key event:pack_entry_added and reason without the subject, so B's refusal is never audited or told
    public async Task FIX_R3_1_GivenTwoSubjectsRefused_WhenStarterRuns_ThenEachRefusalAuditedAndTold()
    {
        var (l, recordA) = await ExWorldAsync(fx, "fx31");
        var b = await OtherApplianceAsync(fx, l, "CH-31 circuit 2");
        var recordB = await StandInAsync(fx, l.W, b);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.clock_template SET repeat_event_policy = 'earliest_wins' WHERE org_id = @o AND code = @c", ("o", l.Org), ("c", Followup));
        await VersionFromSqlAsync(fx, l.Org, Followup, 1, Date(4, 1));
        await EntryEventAsync(fx, l.Org, l.W.Plant1, l.W.DanaId, recordA, "initial_test", "held", Date(3, 13));
        await EntryEventAsync(fx, l.Org, l.W.Plant1, l.W.DanaId, recordB, "initial_test", "held", Date(3, 14));
        await StartJobAsync(l.Org, T(Date(3, 14), 12));
        Assert.DoesNotContain(await ClocksAsync(fx, l.Org), k => k.Code == Followup);
        Assert.Equal(2L, await AuditAsync(fx, l.Org, StartRefused));
        Assert.Equal(2L, await NoticesToAsync(fx, l.Org, StartRefusedNotice, l.W.DanaId));
    }

    // ================================================================================================ R3-3 content A, B, A

    [Fact] // R3-3: repair content A (30 days) then B (25 days from 1 Jul, adopted 21 Jun) then A again (1.0.3, adopted 21 Jul): a third version is published and the version in force carries A's 30 days. Red now: the changed item is compared with SameRule against ALL versions, A matches version 1, and B stays in force
    public async Task FIX_R3_3_GivenContentABA_WhenAdopted_ThenAInForceAgain()
    {
        var (w, code) = await CopyWorldAsync(fx, "fx33", At(3, 1, 9));
        var v2 = await NewerClockCopyAsync(fx, code, Repair, Dy(6, 20), i => { i["value"] = 25; i["effective_from"] = Dy(7, 1); });
        Now = At(6, 21, 9);
        Assert.True((await AdoptVersionAsync(w, v2)).IsSuccessStatusCode, "adopt B");
        Assert.Equal(2, (await VersionsAsync(fx, w.Org, Repair)).Count); // set-up: B is version 2
        var v3 = await NewerClockCopyAsync(fx, code, Repair, Dy(7, 20), _ => { }, "1.0.3"); // the shipped item unchanged: A
        Now = At(7, 21, 9);
        Assert.True((await AdoptVersionAsync(w, v3)).IsSuccessStatusCode, "adopt A again");
        var versions = await VersionsAsync(fx, w.Org, Repair);
        Assert.True(versions.Count == 3, "a third version is published: " + string.Join(" || ", versions));
        var last = versions[^1].Split('|');
        Assert.Equal(["3", "30"], [last[0], last[3]]);
        Assert.Equal("3", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT current_version::text FROM app.clock_template WHERE code = @c", ("c", Repair))));
    }

    // ================================================================================================ R3-4 template-level start keys on adopt

    [Fact] // R3-4: adopted content changing ref84.followup's start_event_filter (status held -> passed) leaves the template carrying the new filter and an audit row naming it. Red now: the adopt changes version rules only; start_event_code, start_event_filter and repeat_event_policy of an existing template are never updated
    public async Task FIX_R3_4_GivenChangedStartFilter_WhenAdopted_ThenTemplateCarriesItAndAudited()
    {
        var (w, code) = await CopyWorldAsync(fx, "fx34", At(3, 1, 9));
        var v2 = await NewerClockCopyAsync(fx, code, Followup, Dy(6, 20), i => i["start_event_filter"] = new JsonObject { ["kind"] = "initial_test", ["status"] = "passed" });
        Now = At(6, 21, 9);
        Assert.True((await AdoptVersionAsync(w, v2)).IsSuccessStatusCode, "the adopt");
        var tid = await TemplateIdAsync(fx, w.Org, Followup);
        var filter = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(start_event_filter::text, '') FROM app.clock_template WHERE id = @t", ("t", tid)));
        Assert.Contains("passed", filter, StringComparison.Ordinal);
        Assert.DoesNotContain("held", filter, StringComparison.Ordinal);
        Assert.True(await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @t AND new_value::text LIKE '%start_event_filter%' AND new_value::text LIKE '%passed%'",
            ("t", tid)) >= 1, "an audit row on the template records the new start filter");
    }

    // ================================================================================================ R3-7 self-test per site pin

    [Fact] // R3-7: an hvac-shaped copy with its test vectors on at Plant 1 and Plant 2 (1.0.1); Plant 1 adopts 1.0.2: the self-test runs the vector set of each pinned version (vectorSetVersion names code@1.0.1 and code@1.0.2). Red now: only the organization-wide pin is read (no organization row: the newest content), so Plant 2's 1.0.1 set is not run
    public async Task FIX_R3_7_GivenSitesPinnedToDifferentVersions_WhenSelfTestRuns_ThenEachPinnedSetRuns()
    {
        _ = await LoadShippedAsync(fx);
        var code = NewCode();
        var keep = CopyKeys.Append(PackVectorSets.Key).ToArray();
        var o = await CopyAsync(code, "1.0.1", keep);
        Assert.True(o.Outcome == PackFileOutcome.Loaded, "set-up: the copy with vectors loads: " + R12Pack.Show(o));
        var packId = await R12Pack.PackIdAsync(fx, code);
        var x = await CtxAsync(fx, "r14c-fx37", At(3, 1, 9));
        var root = HvacRoot();
        foreach (var n in Items(root, "notices")) n["family_pack_code"] = code;
        await SwitchOnAsync(x, packId, x.South, root);
        await SwitchOnAsync(x, packId, x.Main, root);
        var w = new W(x, packId, await ApplianceClassAsync(fx, x.Org));
        var o2 = await CopyAsync(code, "1.0.2", [.. keep.Where(k => k != "notices")], effectiveFrom: Dy(6, 20));
        Assert.True(o2.Outcome == PackFileOutcome.Loaded, "set-up: 1.0.2 loads: " + R12Pack.Show(o2));
        var v2 = await R12Pack.ContentVersionIdAsync(fx, code, "1.0.2");
        Now = At(6, 21, 9);
        Assert.True((await AdoptVersionAsync(w, v2)).IsSuccessStatusCode, "Plant 1 adopts 1.0.2");

        var answer = await R12Rec.CreatedAsync(await SelfTestAsync(w.Dana), "the self-test");
        var version = R9Calc.S(answer, "vectorSetVersion") ?? string.Empty;
        Assert.Contains(code + "@1.0.1", version, StringComparison.Ordinal);
        Assert.Contains(code + "@1.0.2", version, StringComparison.Ordinal);
    }

    // ================================================================================================ R3-2 restatement sweep starvation

    [Fact] // R3-2: 501 superseding pairs the sweep can never record (H7, older) and one real pair (a reversal superseding the leak-rate run): the notice job records the real pair. Red now: the sweep reads LIMIT 500 in created order with no cursor, so the rejected pairs fill every page
    public async Task FIX_R3_2_GivenOver500RejectedPairs_WhenSweepRuns_ThenGoodPairWritten()
    {
        var l = await LeakWorldAsync(fx, "3fx32");
        var tx = TxId(await AddOkAsync(l, D(30), "5.0000"));
        Now = T(D(31));
        await R9Calc.OkAsync(await ReverseAsync(l.Dana, tx), "the reversal (the real pair)");
        var pair = await fx.AsAppAsync(l.Org, c => Sql.RowsAsync(c, """
            SELECT n.id::text, n.supersedes_run_id::text FROM app.calc_run n WHERE n.series_key = @k AND n.supersedes_run_id IS NOT NULL AND n.calculation_name = @c
            """, ("k", "appliance:" + l.A), ("c", Annualized)));
        Assert.True(pair.Count == 1, "set-up: one superseding leak-rate pair: " + string.Join(" || ", pair));
        var (newId, oldId) = (Guid.Parse(pair[0].Split('|')[0]), Guid.Parse(pair[0].Split('|')[1]));
        await fx.SuperExecWithoutTriggersAsync("""
            WITH g AS MATERIALIZED (SELECT gs, uuidv7() AS oid, uuidv7() AS nid FROM generate_series(1, 501) gs),
            ins_old AS (
              INSERT INTO app.calc_run
              SELECT (jsonb_populate_record(NULL::app.calc_run, to_jsonb(o) || jsonb_build_object('id', g.oid, 'series_key', 'appliance:qa-rejected',
                       'created_at', o.created_at - make_interval(secs => 5000 + g.gs)))).*
              FROM app.calc_run o, g WHERE o.id = @o
              RETURNING id)
            INSERT INTO app.calc_run
            SELECT (jsonb_populate_record(NULL::app.calc_run, to_jsonb(n) || jsonb_build_object('id', g.nid, 'supersedes_run_id', g.oid, 'series_key', 'appliance:qa-rejected',
                     'created_at', n.created_at - make_interval(secs => 2000 + g.gs)))).*
            FROM app.calc_run n, g WHERE n.id = @n
            """, ("o", oldId), ("n", newId));
        await NoticeJobAsync(l.Org);
        Assert.Equal(1L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.refrigerant_restatement WHERE old_run_id = @o AND new_run_id = @n", ("o", oldId), ("n", newId)));
    }
}
