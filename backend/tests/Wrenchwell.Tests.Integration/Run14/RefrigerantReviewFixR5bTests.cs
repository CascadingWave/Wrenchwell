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
/// Run 14 R5 review nits (FXR5, Orchestrator; QA H27, red first where behaviour shows the defect). Test code only; set-up SQL is never
/// asserted. (a) SignPreconditions.OpenChainInWindowAsync: the query bound itself (record type, asset, state, date) is NOT observable through
/// behaviour beyond what the in-memory filter already decides (the record type and asset are already in the query; state and date are
/// filtered after the read), so the behavioural pin is "a record of ANOTHER type carrying the open state and an in-window date does not
/// refuse the release" (green expected: a regression pin, not a red test); the outside-window half needs a second exceedance chain of the
/// same appliance dated before the start, which the existing R5 chain cannot produce without set-up of the record type itself (reported, no
/// test invented). (b) DataPackageBuilder.RuleSetAsync reads ANY field whose value parses as a GUID and any record of the organization: two
/// red tests (an unrelated GUID field must not lend its record's rule set; a linked record the caller cannot see must not be read). (c) the
/// chronic batch view sum identity over a batch where every bucket is non-empty. (d) the reopen precedence pins exist already
/// (RefrigerantReviewFixR5Tests.FIX_R5_Reopen_GivenLockedAndLockedSealed_WhenReopened_ThenLockedOrSealedCode): confirmed, not duplicated.
/// </summary>
public sealed class RefrigerantReviewFixR5bTests(TestDatabase fx)
{
    private static readonly string[] ExportVerbs =
        ["refrigerant.view", "refrigerant.create", "refrigerant.edit", "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "records.export", "reports.export",
         "reports.view", "assets.view", "documents.view", "documents.create"];

    // ------------------------------------------------------------------------------------------- (a) open chain query bound

    [Fact] // FXR5 nit (a), regression pin: a leak inspection of the appliance carrying the open_chain state value and an in-window date in the open_chain field codes is not an exceedance: the clear four-quarter release still signs
    public async Task FIX_R5b_A_GivenOtherTypeWithOpenStateInWindow_WhenReleaseSigned_ThenNotCounted()
    {
        var s = await QuarterlyWorldAsync(fx, "fxb_a");
        var marcus = await CoordAsync(fx, s.L);
        var tanya = await TanyaAsync(fx, s.L);
        var start = await StartedAsync(fx, s, marcus, Quarterly, s.F.AddDays(2));
        var other = await InspectedAsync(fx, s.L, tanya, s.A, s.F.AddMonths(3));
        var chain = await fx.AsAppAsync(s.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce((SELECT p->'open_chain' FROM rules.record_type t CROSS JOIN LATERAL jsonb_array_elements(t.layouts) e CROSS JOIN LATERAL jsonb_array_elements(e->'sign_preconditions') p
                             WHERE t.code = @c AND p->>'kind' = 'calc_clear_window' AND p ? 'open_chain' LIMIT 1)::text, '')
            """, ("c", ReleaseType)));
        var oc = JsonNode.Parse(chain) as JsonObject;
        Assert.True(oc is not null, $"set-up premise: the release layout names open_chain: {chain}");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = fields || jsonb_build_object(@sf::text, @sv::text, @df::text, @dv::text) WHERE id = @r",
            ("sf", (string?)oc!["state_field"]), ("sv", (string?)oc["state_value"]), ("df", (string?)oc["date_field"]), ("dv", Ds(s.F.AddMonths(4))), ("r", other));
        var (res, rec) = await ReleaseAsync(fx, s, marcus, start, s.F.AddMonths(12).AddDays(1));
        Assert.True(res.IsSuccessStatusCode, $"a record of another type is not an open chain: {(int)res.StatusCode} {await BodyAsync(res)}");
        Assert.Equal(1L, await LockedAsync(fx, s.Org, rec));
    }

    // ------------------------------------------------------------------------------------------- (b) rule set through a named link with visibility

    private sealed record Pk(Chain C, R2Pack.Person Marcus, Guid Request);

    private async Task<Pk> PackWorldAsync(string key, bool alsoPlant2 = false)
    {
        var c = await ChainWorldAsync(fx, "5" + key, alsoPlant2: alsoPlant2);
        var marcus = await WithVerbsAsync(fx, c.L.W, "MarcusE", [c.L.W.Plant1], ExportVerbs);
        Now = T(Date(3, 10), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, Components, Date(5, 30));
        return new Pk(c, marcus, req);
    }

    /// <summary>The package fails closed (422 at the request, a failed job, or a ready package with no rule set and no field list), never taking <paramref name="foreignSet"/>.</summary>
    private async Task FailsClosedAsync(Pk p, string what, string? foreignSet = null)
    {
        var res = await PackageAsync(p.Marcus.Client, p.Request);
        if ((int)res.StatusCode is 422 or 404) return;
        R9Calc.Id(await R9Calc.OkAsync(res, $"{what}: the package request"));
        var (_, job, zip) = await PackageZipAsync(p.C.L.Org, p.Marcus.Client, p.Request);
        if (zip is null)
        {
            Assert.True(Run6.R4Fix.IsFailed(job), $"{what}: the job fails closed: {job.ToJsonString()}");
            return;
        }

        var json = zip.TryGetValue("package.json", out var b) ? JsonNode.Parse(Encoding.UTF8.GetString(b)) as JsonObject : null;
        Assert.True(string.IsNullOrEmpty(R9Calc.S(json, "ruleSet")), $"{what}: no rule set taken from an unrelated or hidden record: {json?.ToJsonString()}");
        if (foreignSet is not null) Assert.DoesNotContain(foreignSet, ZipText(zip), StringComparison.Ordinal);
    }

    [Fact] // FXR5 nit (b1), red: the request's linked exceedance has no rule_set; an unrelated field of the request holds the id of another exceedance that has one: the package must not take that rule set (only the named link field resolves)
    public async Task FIX_R5b_B1_GivenUnrelatedGuidField_WhenPackaged_ThenNoBorrowedRuleSet()
    {
        var p = await PackWorldAsync("fxb_b1");
        var otherA = await OtherApplianceAsync(fx, p.C.L, "RC-300 circuit");
        await PostExceedingAsync(p.C.L, Date(3, 2), appliance: otherA);
        var otherEx = await OneExAsync(fx, p.C.L.Org, otherA);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = fields - 'rule_set' WHERE id = @r", ("r", p.C.Record));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = fields - 'rule_set' || jsonb_build_object('qa_note_ref', @o::text) WHERE id = @r", ("o", otherEx.ToString()), ("r", p.Request));
        Assert.False(string.IsNullOrEmpty(await FieldAsync(fx, p.C.L.Org, otherEx, "rule_set")), "set-up premise: the unrelated exceedance has a rule set");
        await FailsClosedAsync(p, "an unrelated GUID field");
    }

    [Fact] // FXR5 nit (b2), red: the linked exceedance sits at Plant 2 where the requester has no right: the rule set is not read from it (fail closed or the unknown 404), never a package built on a record the caller cannot see
    public async Task FIX_R5b_B2_GivenLinkedRecordCallerCannotSee_WhenPackaged_ThenNotRead()
    {
        var p = await PackWorldAsync("fxb_b2", alsoPlant2: true);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = fields - 'rule_set' WHERE id = @r", ("r", p.Request));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET site_id = @s WHERE id = @r", ("s", p.C.L.W.Plant2), ("r", p.C.Record));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await p.Marcus.Client.GetAsync($"{R2Pack.PackRecords}/{p.C.Record}")).StatusCode); // set-up premise: hidden from Marcus
        await FailsClosedAsync(p, "a linked record the caller cannot see");
    }

    // ------------------------------------------------------------------------------------------- (c) chronic batch sum identity

    [Fact] // FXR5 nit (c): one batch with every state present (flagged 130 lb on 100, not flagged 5 lb on 100, not required on a 10 lb charge, unknown on a blank charge): appliances == flagged + notFlagged + notRequired + unknown, each bucket at least one
    public async Task FIX_R5b_C_GivenMixedBatch_WhenRun_ThenSumIdentityHolds()
    {
        var l = await LeakWorldAsync(fx, "5fxbc", approve: [SetCode("84_106", Comfort, "annualizing"), SeasonalSet, ChronicReport84Set, ChronicReport84Set + "_shadow"]);
        var coord = await CoordAsync(fx, l, "MarcusB", release: false);
        var small = await OtherApplianceAsync(fx, l, "RC-310 circuit", charge: "100.000");
        var tiny = await OtherApplianceAsync(fx, l, "RC-311 circuit", charge: "10.000");
        var blank = await OtherApplianceAsync(fx, l, "RC-312 circuit", charge: null);
        await AddOkAsync(l, Date(2, 10), "130.0000");
        await AddOkAsync(l, Date(2, 11), "5.0000", appliance: small);
        await AddOkAsync(l, Date(2, 12), "1.0000", appliance: tiny);
        await AddOkAsync(l, Date(2, 13), "4.0000", appliance: blank);
        Now = T(Date(1, 3, 1), 9);
        var j = await R9Calc.OkAsync(await ChronicRunAsync(coord.Client, l.W.Plant1, Date(1, 1).Year), "the batch");
        int N(string k) => int.Parse(R9Calc.S(j, k) ?? "-1", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var k in new[] { "flagged", "notFlagged", "notRequired", "unknown" }) Assert.True(N(k) >= 1, $"bucket {k} is non-empty: {j.ToJsonString()}");
        Assert.Equal(N("appliances"), N("flagged") + N("notFlagged") + N("notRequired") + N("unknown"));
        Assert.Equal(4, N("appliances"));
    }
}
