using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R5 review fixes (QA H23, red first; the Orchestrator's R5 review items relayed by the Developer, main tree at b0071c66). One test per
/// item, named FIX_R5_&lt;n&gt;_..., test code only (set-up SQL is never asserted). Seams beyond R14R5: (X1) the schedule release read and the
/// release signature decide the same blockers (an OPEN exceedance record dated inside the window refuses both, with or without an exceeding
/// run); (X2) a resolved alert's linked exceedance is the record whose root_run_id or calc_run_id matches the resolving run, else none (response
/// linkedExceedance, field linked_exceedance); (X3) a resolve's repairWorkOrderId must be a work order at the alert's site carrying a line for
/// the alert's appliance, else the unknown 404 with nothing written; (X4) the chronic batch answer counts each covered appliance once
/// (appliances = stored runs + not-approved); (X5) the data package banner follows the record's FINAL state (locked), not "a signature exists";
/// (X6) a package whose rule set is missing or not a key of by_rule_set fails closed: 422 at the request, or a ready package labelled
/// unresolved with no field list of another rule set; (X7) a refusal answer carries only its own record's details.
/// </summary>
public sealed class RefrigerantReviewFixR5Tests(TestDatabase fx)
{
    private static readonly string[] ExportVerbs =
        ["refrigerant.view", "refrigerant.create", "refrigerant.edit", "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "records.export", "reports.export",
         "reports.view", "assets.view", "documents.view", "documents.create"];

    // ------------------------------------------------------------------------------------------- R5-1

    [Fact] // R5-1 (X1): an exceedance chain opened inside the release window whose exceeding addition was reversed (no exceeding run left) keeps the chain open: the read lists release_has_exceedance and the signature of the release is refused the same way; the release stays draft and the flag stays
    public async Task FIX_R5_1_GivenOpenChainInWindowWithoutExceedingRun_WhenReleaseSigned_ThenRefusedLikeTheRead()
    {
        var s = await QuarterlyWorldAsync(fx, "fx51");
        var marcus = await CoordAsync(fx, s.L);
        var start = await StartedAsync(fx, s, marcus, Quarterly, s.F.AddDays(2));
        var tx2 = await PostExceedingAsync(s.L, Date(6, 2), lb: "130.0000");
        Assert.Equal(2L, await ExCountAsync(fx, s.Org, s.A)); // set-up premise: the second chain E2 is dated inside the window
        var e2 = Guid.Parse((await ExRowsAsync(fx, s.Org, s.A))[1].Split('|')[0]);
        Now = T(Date(6, 5), 9);
        await R9Calc.OkAsync(await ReverseAsync(s.L.Dana, tx2, "Entered on the wrong circuit"), "reverse the exceeding addition");
        await RecomputeAndNoticeAsync(s.Org);
        Assert.Equal("open", await FieldAsync(fx, s.Org, e2, "chain_state")); // a person closes a chain, never the reversal (F1398)

        Now = T(s.F.AddMonths(12).AddDays(1), 8);
        var read = (await ScheduleReadAsync(marcus.Client, s.A)).ToJsonString();
        Assert.Contains(HasExceedance, read, StringComparison.Ordinal);
        var (res, rec) = await ReleaseAsync(fx, s, marcus, start, s.F.AddMonths(12).AddDays(1));
        await IsCodeAsync(res, 422, HasExceedance, "the release with an open chain in the window (as the read decides)");
        Assert.Equal("draft", await StatusOfAsync(fx, s.Org, rec));
        Assert.Equal(1L, await LiveFlagAsync(fx, s.Org, s.A, FlagQuarterly));
    }

    // ------------------------------------------------------------------------------------------- R5-2, R5-3 (ALD alerts)

    private sealed record Alerting(LW L, Guid Ald, R2Pack.Person Marcus);

    private async Task<Alerting> AlertWorldAsync(string key, bool alsoPlant2 = false)
    {
        var l = await LeakWorldAsync(fx, "5" + key, alsoPlant2: alsoPlant2);
        var ald = await AldAsync(fx, l.W, "ALD-7", Ds(Date(11, 1, -2)));
        await R12Rec.CreatedAsync(await CoverAsync(fx, l.Dana, l.Org, ald, l.A, Ds(Date(5, 1, -1))), "ALD-7 covers RC-204");
        return new Alerting(l, ald, await CoordAsync(fx, l, "MarcusB", release: false));
    }

    private static async Task<Guid> AlertOkAsync(Alerting a, DateTimeOffset at) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await NewRecAsync(a.Marcus.Client, AlertType, a.L.W.Plant1, a.Ald, AlertFields(a.L.A, at, "evaporator coil, circuit B"), "ALD alert"),
            "Marcus saves the alert"));

    [Fact] // R5-2 (X2): the appliance has an exceedance E1 (1 Mar); the alert of 5 Mar is resolved with a 0.1 lb run of 12 Mar that matches no exceedance: the alert links NO exceedance (null), never the newest chain of the appliance
    public async Task FIX_R5_2_GivenRunMatchingNoExceedance_WhenAlertResolved_ThenNoLinkedChain()
    {
        var a = await AlertWorldAsync("fx52");
        await PostExceedingAsync(a.L, Date(3, 1));
        Assert.Equal(1L, await ExCountAsync(fx, a.L.Org, a.L.A));
        Now = T(Date(3, 5), 10);
        var alert = await AlertOkAsync(a, T(Date(3, 5), 8));
        var later = TxId(await SmallAddAsync(a.L, T(Date(3, 12))));
        var run = RunOf(await OneCurrentAsync(fx, a.L.Org, a.L.A, later, Annualized));
        Assert.Equal(1L, await ExCountAsync(fx, a.L.Org, a.L.A)); // set-up premise: the 0.1 lb run opened no chain
        Now = T(Date(3, 13), 9);
        var j = await R9Calc.OkAsync(await ResolveAsync(a.Marcus.Client, alert, "calculated", run), "resolve with the 12 Mar run");
        Assert.Null(R9Calc.G(j, "linkedExceedance") ?? R9Calc.G(j, "linkedExceedanceId"));
        Assert.Equal(string.Empty, await FieldAsync(fx, a.L.Org, alert, "linked_exceedance"));
        Assert.DoesNotContain((await ExRowsAsync(fx, a.L.Org, a.L.A))[0].Split('|')[0], await AuditTextAsync(fx, a.L.Org, AlertResolved, alert), StringComparison.Ordinal);
    }

    [Fact] // R5-3 (X3): a repairWorkOrderId of another site and one of another appliance at the same site are the unknown 404 (same body as a random id) and write nothing; the appliance's own repair order is accepted (control)
    public async Task FIX_R5_3_GivenForeignRepairOrders_WhenAlertResolved_ThenUnknown404AndControl()
    {
        var a = await AlertWorldAsync("fx53", alsoPlant2: true);
        // QA H23 (disclosed set-up fix): the leak world approves the leak-rate method at Plant 1 only, so a Plant 2 appliance had no run and no
        // exceedance (and no repair order); the method is approved at Plant 2 too, at world time, before any posting
        await MethodOkAsync(a.L.W, a.L.W.Plant2, "annualizing", B);
        await PostExceedingAsync(a.L, Date(3, 1));
        var own = Guid.Parse(await FieldAsync(fx, a.L.Org, await OneExAsync(fx, a.L.Org, a.L.A), "repair_work_order_id"));
        var sameSite = await OtherApplianceAsync(fx, a.L, "RC-300 circuit");
        await PostExceedingAsync(a.L, Date(3, 2), appliance: sameSite);
        var sameSiteOrder = Guid.Parse(await FieldAsync(fx, a.L.Org, await OneExAsync(fx, a.L.Org, sameSite), "repair_work_order_id"));
        var north = await OtherApplianceAsync(fx, a.L, "DEPOT-N circuit 1", site: a.L.W.Plant2);
        await PostExceedingAsync(a.L, Date(3, 2), appliance: north);
        var otherSiteOrder = Guid.Parse(await FieldAsync(fx, a.L.Org, await OneExAsync(fx, a.L.Org, north), "repair_work_order_id"));
        Now = T(Date(3, 5), 10);
        var alert = await AlertOkAsync(a, T(Date(3, 5), 8));
        var later = TxId(await SmallAddAsync(a.L, T(Date(3, 12))));
        var run = RunOf(await OneCurrentAsync(fx, a.L.Org, a.L.A, later, Annualized));
        Now = T(Date(3, 13), 9);
        const string Note = "pump-down and braze, calculated after";
        await SameNotFoundAsync(() => ResolveAsync(a.Marcus.Client, alert, "repaired_then_calculated", run, Guid.CreateVersion7(), Note),
            () => ResolveAsync(a.Marcus.Client, alert, "repaired_then_calculated", run, otherSiteOrder, Note), "a repair order of another site");
        await SameNotFoundAsync(() => ResolveAsync(a.Marcus.Client, alert, "repaired_then_calculated", run, Guid.CreateVersion7(), Note),
            () => ResolveAsync(a.Marcus.Client, alert, "repaired_then_calculated", run, sameSiteOrder, Note), "a repair order of another appliance at the same site");
        Assert.Equal("open", await StatusOfAsync(fx, a.L.Org, alert));
        Assert.Empty(await EntryRowsAsync(fx, a.L.Org, alert, "resolution"));
        Assert.Equal(0L, await AuditNamingAsync5(fx, a.L.Org, AlertResolved, alert));
        await R9Calc.OkAsync(await ResolveAsync(a.Marcus.Client, alert, "repaired_then_calculated", run, own, Note), "control: the appliance's own repair order");
        Assert.Contains(own.ToString(), string.Join(" ", await EntryRowsAsync(fx, a.L.Org, alert, "resolution")), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- R5-4 (chronic batch counts)

    [Fact] // R5-4 (X4): one batch over a flagged appliance (stored run), a blank-charge appliance (stored unknown run) and an 82.157 appliance whose chronic set is not approved (no run): appliances 3 = 2 runs + 1 not approved, unknown 2, no double count
    public async Task FIX_R5_4_GivenRunsAndNotApproved_WhenBatchRun_ThenEachApplianceCountedOnce()
    {
        var l = await LeakWorldAsync(fx, "5fx54", approve: [SetCode("84_106", Comfort, "annualizing"), SeasonalSet, ChronicReport84Set, ChronicReport84Set + "_shadow"]);
        var coord = await CoordAsync(fx, l, "MarcusB", release: false);
        var blank = await OtherApplianceAsync(fx, l, "RC-306 circuit", charge: null);
        var rc82 = await OtherApplianceAsync(fx, l, "RC-82 circuit", ruleSet: "rule_82_157");
        await AddOkAsync(l, Date(2, 10), "130.0000");
        await AddOkAsync(l, Date(5, 6), "40.0000", appliance: blank);
        await AddOkAsync(l, Date(5, 7), "10.0000", appliance: rc82);
        Now = T(Date(1, 3, 1), 9);
        var j = await R9Calc.OkAsync(await ChronicRunAsync(coord.Client, l.W.Plant1, Date(1, 1).Year), "the batch");
        var runIds = j["runIds"] is JsonArray ids ? ids.Count : -1;
        Assert.Equal(2, runIds);
        Assert.Equal("3", R9Calc.S(j, "appliances"));
        Assert.Equal("2", R9Calc.S(j, "unknown"));
        Assert.Equal("1", R9Calc.S(j, "flagged"));
        // the view invariant (Developer request): every covered appliance is in exactly one state bucket
        int N(string k) => int.Parse(R9Calc.S(j, k) ?? "-1", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(N("appliances"), N("flagged") + N("notFlagged") + N("notRequired") + N("unknown"));
        Assert.Contains("1 appliance(s): unknown, parameter set not approved", R9Calc.S(j, "text") ?? j.ToJsonString(), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- R5-5, R5-6 (data package)

    private sealed record Pk(Chain C, R2Pack.Person Marcus, R2Pack.Person Official, Guid Request);

    private async Task<Pk> PackWorldAsync(string key)
    {
        var c = await ChainWorldAsync(fx, "5" + key);
        var marcus = await WithVerbsAsync(fx, c.L.W, "MarcusE", [c.L.W.Plant1], ExportVerbs);
        var official = await OfficialAsync(fx, c.L);
        Now = T(Date(3, 10), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, Components, Date(5, 30));
        return new Pk(c, marcus, official, req);
    }

    private static JsonObject? PackageJson(Dictionary<string, byte[]> zip) =>
        zip.TryGetValue("package.json", out var b) ? JsonNode.Parse(Encoding.UTF8.GetString(b)) as JsonObject : null;

    [Fact] // R5-6 (X5): the R4 extension request (layout v2, no lock on signing) signed in its official slot but NOT final (not locked) keeps the "not signed" banner and signed false in every file of the package
    public async Task FIX_R5_6_GivenSignedNotFinalRecord_WhenPackaged_ThenUnsignedBannerKept()
    {
        var p = await PackWorldAsync("fx56");
        await SignRecOkAsync(fx, p.Official, p.Request, 1, "the official signs slot 1");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, p.C.L.Org, p.Request)); // set-up premise: one signature
        Assert.Equal(0L, await LockedAsync(fx, p.C.L.Org, p.Request)); // set-up premise: not final
        var (_, job, zip) = await PackageZipAsync(p.C.L.Org, p.Marcus.Client, p.Request);
        Assert.True(zip is not null, "the package got ready: " + job.ToJsonString());
        var json = PackageJson(zip!);
        Assert.Equal("false", R9Calc.S(json, "signed"));
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(json, "banner")), "package.json carries the unsigned banner: " + json?.ToJsonString());
        Assert.Contains(R9Calc.S(json, "banner")!, Encoding.UTF8.GetString(zip!["index.html"]), StringComparison.Ordinal);
    }

    [Fact] // R5-5 (X6): a record whose rule set is missing, or not a key of epa_package.by_rule_set (undetermined), fails closed: the request is 422, or the package is labelled unresolved and lists no field of another rule set (never the 84_106 list by default)
    public async Task FIX_R5_5_GivenMissingOrUnknownRuleSet_WhenPackaged_ThenFailsClosed()
    {
        foreach (var (key, sql) in new[]
                 {
                     ("fx55a", "UPDATE app.pack_record SET fields = fields - 'rule_set' WHERE id = @r"),
                     ("fx55b", "UPDATE app.pack_record SET fields = jsonb_set(fields, '{rule_set}', '\"undetermined\"') WHERE id = @r"),
                 })
        {
            var p = await PackWorldAsync(key);
            await fx.SuperExecWithoutTriggersAsync(sql, ("r", p.C.Record)); // set-up SQL on the linked exceedance (never asserted)
            var res = await PackageAsync(p.Marcus.Client, p.Request);
            if ((int)res.StatusCode == 422) continue; // fail closed at the request
            R9Calc.Id(await R9Calc.OkAsync(res, $"{key}: the package request"));
            var (_, job, zip) = await PackageZipAsync(p.C.L.Org, p.Marcus.Client, p.Request);
            if (zip is null)
            {
                Assert.True(Run6.R4Fix.IsFailed(job), $"{key}: the package job fails closed: {job.ToJsonString()}");
                continue;
            }

            var json = PackageJson(zip);
            Assert.True(string.IsNullOrEmpty(R9Calc.S(json, "ruleSet")), $"{key}: no rule set is chosen by default: {json?.ToJsonString()}");
            Assert.Contains("unresolved", ZipText(zip), StringComparison.OrdinalIgnoreCase);
            Assert.True(json?["fields"] is not JsonArray { Count: > 0 }, $"{key}: no field list of another rule set: {json?.ToJsonString()}");
        }
    }

    // ------------------------------------------------------------------------------------------- R5-8 (no leak between refusals)

    [Fact] // R5-8 (X7): a release refused for an exceeding run in world A names A's run; the next refusal (a release before the window in world B) names only B's window and none of A's run ids
    public async Task FIX_R5_8_GivenTwoRefusals_WhenAnsweredInTurn_ThenNoDetailOfTheFirstInTheSecond()
    {
        var a = await QuarterlyWorldAsync(fx, "fx58a");
        var ma = await CoordAsync(fx, a.L);
        var startA = await StartedAsync(fx, a, ma, Quarterly, a.F.AddDays(2));
        var txA = await PostExceedingAsync(a.L, Date(6, 2), lb: "130.0000");
        var runA = RunOf(await OneCurrentAsync(fx, a.Org, a.A, txA, Annualized));
        var (resA, _) = await ReleaseAsync(fx, a, ma, startA, a.F.AddMonths(12).AddDays(1));
        await IsCodeAsync(resA, 422, HasExceedance, "world A: the exceeding run");
        Assert.Contains(runA.ToString(), await BodyAsync(resA), StringComparison.Ordinal);

        var b = await QuarterlyWorldAsync(fx, "fx58b");
        var mb = await CoordAsync(fx, b.L);
        var startB = await StartedAsync(fx, b, mb, Quarterly, b.F.AddDays(2));
        var (resB, _) = await ReleaseAsync(fx, b, mb, startB, Date(12, 14));
        await IsCodeAsync(resB, 422, WindowNotMet, "world B: before the window");
        var bodyB = await BodyAsync(resB);
        Assert.DoesNotContain(runA.ToString(), bodyB, StringComparison.Ordinal);
        Assert.DoesNotContain("runIds\":[\"", bodyB, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- FXR5-1 (fail closed without open_chain)

    [Fact] // FXR5-1 (Orchestrator; F1446 fail closed on a legal deadline): a release whose layout's calc_clear_window names no open_chain is refused 422 (fields_invalid naming open_chain) and stays a draft. Red first by reading: at 1a35e3c1 SignPreconditions.OpenChainInWindowAsync answered false for a missing open_chain ("no open chain"), so this clear four-quarter release signed
    public async Task FIX_FXR5_1_GivenReleaseWindowWithoutOpenChain_WhenSigned_ThenRefused()
    {
        var s = await QuarterlyWorldAsync(fx, "fxr51");
        var marcus = await CoordAsync(fx, s.L);
        var start = await StartedAsync(fx, s, marcus, Quarterly, s.F.AddDays(2));
        Now = T(s.F.AddMonths(12).AddDays(1), 9);
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await NewReleaseAsync(marcus.Client, s, start), "the release draft"));
        // set-up SQL (never asserted): append a copy of the release layout in force, without open_chain in calc_clear_window, as a version dated in the
        // far future (so no other record is created under it), and pin this draft to that version
        var version = 9000 + Random.Shared.Next(0, 900000);
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE rules.record_type t SET layouts = t.layouts || jsonb_build_array(
                jsonb_set(jsonb_set(jsonb_set(cur.e, '{layout_version}', to_jsonb(@v::int)), '{effective_from}', '"2999-01-01"'),
                          '{sign_preconditions}', (SELECT jsonb_agg(CASE WHEN p->>'kind' = 'calc_clear_window' THEN p - 'open_chain' ELSE p END) FROM jsonb_array_elements(cur.e->'sign_preconditions') p)))
            FROM (SELECT e FROM rules.record_type rt CROSS JOIN LATERAL jsonb_array_elements(rt.layouts) e
                  WHERE rt.code = @c AND (e->>'layout_version')::int = (SELECT p.layout_version FROM app.pack_record p WHERE p.id = @r)) cur
            WHERE t.code = @c
            """, ("v", version), ("c", ReleaseType), ("r", rec));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET layout_version = @v WHERE id = @r", ("v", version), ("r", rec));
        // QA H23 (disclosed set-up fix, Developer relay): the copy is taken from the draft's OWN layout version (the earlier current_layout_version match
        // found no element, so nothing was appended and the sign path kept the layout with open_chain); premises, never the result: the draft is pinned to
        // the copy and the copy's calc_clear_window item has no open_chain
        Assert.Equal((long)version, await fx.CountAsync(s.Org, "SELECT layout_version FROM app.pack_record WHERE id = @r", ("r", rec)));
        var copy = await fx.AsAppAsync(s.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce((SELECT e::text FROM rules.record_type t CROSS JOIN LATERAL jsonb_array_elements(t.layouts) e
                             WHERE t.code = @c AND (e->>'layout_version')::int = @v), '')
            """, ("c", ReleaseType), ("v", version)));
        Assert.Contains("calc_clear_window", copy, StringComparison.Ordinal);
        Assert.DoesNotContain("open_chain", copy, StringComparison.Ordinal);

        var res = await SignRecAsync(fx, marcus, rec);
        Assert.True((int)res.StatusCode == 422, $"the release without open_chain is refused 422: {(int)res.StatusCode} {await BodyAsync(res)} (status {await StatusOfAsync(fx, s.Org, rec)}, locked {await LockedAsync(fx, s.Org, rec)}, layout {await fx.CountAsync(s.Org, "SELECT coalesce(layout_version, -1) FROM app.pack_record WHERE id = @r", ("r", rec))}, types {await fx.CountAsync(s.Org, "SELECT count(*) FROM rules.record_type WHERE code = @c", ("c", ReleaseType))}, typeHasCopy {await fx.CountAsync(s.Org, "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id CROSS JOIN LATERAL jsonb_array_elements(t.layouts) e WHERE p.id = @r AND (e->>'layout_version')::int = p.layout_version AND NOT (e::text LIKE '%open_chain%')", ("r", rec))}, evidence {await FieldAsync(fx, s.Org, rec, "evidence")})");
        Assert.Contains("open_chain", await BodyAsync(res), StringComparison.Ordinal);
        Assert.Equal("draft", await StatusOfAsync(fx, s.Org, rec));
        Assert.Equal(0L, await LockedAsync(fx, s.Org, rec));
        Assert.Equal(1L, await LiveFlagAsync(fx, s.Org, s.A, FlagQuarterly));
    }

    // ------------------------------------------------------------------------------------------- reopen: lock and seal combinations

    [Fact] // reopen pin (Developer request; F1445): a locked record that is regulated-sealed answers 409 record_sealed_regulated and nothing changes. The "locked, not sealed" half is unreachable for a pack record: the final signature locks only a REGULATED type (RecordSigning: PackLockRule.LocksAt(type.Regulated, ...)) and every regulated type is addenda-only (AddendaOnlyAsync = Regulated), so the test pins that premise instead (a non-regulated type with lock_on_signing does not lock) and reports the record_locked branch of ReopenAsync as unreachable
    public async Task FIX_R5_Reopen_GivenLockedAndLockedSealed_WhenReopened_ThenLockedOrSealedCode()
    {
        // QA H23 (disclosed set-up, Developer relay): the Run 12 fixture pack under a fresh code (its own record type) made not regulated by set-up SQL
        // (never asserted); both slots signed: the record does not lock (the lock follows the regulated flag), so no locked non-sealed pack record exists
        var e = await R12Rec.FixtureOrgAsync(fx, "r5rop" + R9Calc.Hex(4));
        await fx.SuperExecWithoutTriggersAsync("UPDATE rules.record_type SET regulated = false WHERE code = @c", ("c", e.Rt));
        var plain = await R12Rec.ClaimAsync(e.Marcus.Client, e);
        await R12Rec.SignBothAsync(fx, e, plain);
        Assert.Equal(0L, await LockedAsync(fx, e.X.Org, plain));

        var l = await LeakWorldAsync(fx, "5fxrop");
        var tanya = await TanyaAsync(fx, l);
        var admin = await WithVerbsAsync(fx, l.W, "AdaRop", [l.W.Plant1], [.. CoordinatorVerbs, "pack_records.administer"]);
        var sealedRec = await InspectedAsync(fx, l, tanya, l.A, Date(3, 5));
        Assert.Equal(1L, await LockedAsync(fx, l.Org, sealedRec));
        await IsCodeAsync(await R2Pack.ReopenAsync(admin.Client, sealedRec), 409, "record_sealed_regulated", "reopen a locked, regulated-sealed record");
        Assert.Equal("final", await StatusOfAsync(fx, l.Org, sealedRec));
    }
}
