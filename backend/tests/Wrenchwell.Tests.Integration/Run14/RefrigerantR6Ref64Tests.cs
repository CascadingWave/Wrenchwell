using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R6;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R6, REF-64 (QA H27, red first): retention defaults as content anchored on the source-retire date (Z7): the asset.attribute:
/// source_retire_date anchor on the app.asset target, own-date transactions (late entries count from occurred-at, Q-R6-8), reactivation keeps
/// the anchor, corrections move it later only (F1417), slot 2 on the retrofit record, the floor, the organization period (the existing
/// acknowledgment route), legal hold, isolation, replay and rollback. Dates: the entries' 2027 is Y, 2030 is Y + 3.
/// </summary>
public sealed class RefrigerantR6Ref64Tests(TestDatabase fx)
{
    private sealed record Rw(LW L, R2Pack.Person Hannah);

    private async Task<Rw> RetentionWorldAsync(string key)
    {
        var l = await LeakWorldAsync(fx, "6" + key);
        return new Rw(l, await WithVerbsAsync(fx, l.W, "HannahR", [l.W.Plant1], CoordinatorVerbs));
    }

    private static string Anchor(List<string> rows, int slot = 1) => rows.FirstOrDefault(r => r.StartsWith(slot + "|", StringComparison.Ordinal)) ?? string.Empty;

    [Fact] // REF-64-AC1 (source acceptance): before the date the appliance has no end date; Hannah sets source_retire_date 2027-05-10, the pass anchors asset.attribute:source_retire_date on 2027-05-10 with retain-until 2030-05-10 and one records.retentionstamp.anchored
    public async Task REF64_AC1_GivenSourceRetireDate_WhenPassRuns_ThenApplianceAnchoredThreeYears()
    {
        var r = await RetentionWorldAsync("64a1");
        await PassAsync(r.L.Dana, T(Date(5, 1), 9));
        Assert.Empty(await SlotRowsAsync(fx, r.L.Org, r.L.A));
        Assert.Equal(string.Empty, await RetainUntilAsync(fx, r.L.Org, r.L.A));
        Now = T(Date(5, 12), 9);
        await R9Calc.OkAsync(await SourceRetireAsync(r.Hannah.Client, r.L.A, Date(5, 10)), "Hannah sets the source-retire date");
        await PassAsync(r.L.Dana, T(Date(5, 12), 10));
        Assert.Equal($"1|asset.attribute:{R14R5.SourceRetireDate}|{Ds(Date(5, 10))}", Anchor(await SlotRowsAsync(fx, r.L.Org, r.L.A)));
        Assert.Equal(Ds(Date(5, 10, 3)), await RetainUntilAsync(fx, r.L.Org, r.L.A));
        Assert.Equal(1L, await R14R5.AuditNamingAsync5(fx, r.L.Org, Anchored, r.L.A));
    }

    [Fact] // REF-64-AC2 (source acceptance): a transaction occurring 2027-03-01 retains until 2030-03-01; no delete route, the SQL delete as the application role is refused, and the appliance cannot be deleted either
    public async Task REF64_AC2_GivenTransaction_WhenRetentionReadAndDeleted_ThenOwnDateAndRefused()
    {
        var r = await RetentionWorldAsync("64a2");
        var tx = TxId(await AddOkAsync(r.L, Date(3, 1), "2.0000"));
        await PassAsync(r.L.Dana, T(Date(3, 2), 9));
        Assert.Equal(Ds(Date(3, 1, 3)), await RetainUntilAsync(fx, r.L.Org, tx));
        var api = await r.L.Dana.SendAsync(HttpMethod.Delete, $"{Transactions}/{tx}", new { });
        Assert.True((int)api.StatusCode is 404 or 405 or 403, $"no delete route for a transaction: {(int)api.StatusCode}");
        Assert.NotNull(await Record.ExceptionAsync(() => fx.AsAppAsync(r.L.Org, c => Sql.ExecAsync(c, "DELETE FROM app.refrigerant_transaction WHERE id = @t", ("t", tx)), commit: true)));
        Assert.Equal(1L, await TxCountAsync(fx, r.L.Org, r.L.A));
        var asset = await r.L.Dana.SendAsync(HttpMethod.Delete, $"{R14.Assets}/{r.L.A}", new { });
        Assert.False(asset.IsSuccessStatusCode, $"the appliance delete is refused: {(int)asset.StatusCode}");
        Assert.NotNull(await Record.ExceptionAsync(() => fx.AsAppAsync(r.L.Org, c => Sql.ExecAsync(c, "DELETE FROM app.asset WHERE id = @a", ("a", r.L.A)), commit: true)));
    }

    [Fact] // REF-64-AC3: occurred-at 2027-03-01 entered 2027-06-04 with a late reason retains until 2030-03-01 (not 2030-06-04), stamped once over two passes
    public async Task REF64_AC3_GivenLateEntry_WhenRetentionRead_ThenCountsFromOccurredAt()
    {
        var r = await RetentionWorldAsync("64a3");
        Now = T(Date(6, 4), 9);
        var body = AddBody(r.L.A, r.L.Type, "2.0000", T(Date(3, 1), 10), lateReason: "Paper sheet found in the van");
        var tx = TxId(await R12Rec.CreatedAsync(await PostAsync(r.L.Dana, body), "the late entry"));
        await PassAsync(r.L.Dana, T(Date(6, 4), 10));
        await PassAsync(r.L.Dana, T(Date(6, 4), 11));
        Assert.Equal(Ds(Date(3, 1, 3)), await RetainUntilAsync(fx, r.L.Org, tx));
        Assert.Equal(1L, await fx.CountAsync(r.L.Org, "SELECT count(*) FROM rules.retention_stamp WHERE record_id = @t", ("t", tx)));
    }

    [Fact] // REF-64-AC4: reactivation (RetiredAt cleared) keeps the 2027-05-10 anchor; a correction to 2027-06-20 moves it later (2030-06-20), a correction to 2027-04-01 leaves 2030-06-20; both moves are audited
    public async Task REF64_AC4_GivenReactivationAndCorrections_WhenPassRuns_ThenAnchorOnlyGrows()
    {
        var r = await RetentionWorldAsync("64a4");
        Now = T(Date(5, 12), 9);
        await R9Calc.OkAsync(await SourceRetireAsync(r.Hannah.Client, r.L.A, Date(5, 10)), "source-retire 2027-05-10");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET retired_at = NULL WHERE id = @a", ("a", r.L.A)); // set-up: the reactivation clears RetiredAt (never asserted)
        await PassAsync(r.L.Dana, T(Date(5, 12), 10));
        Assert.Equal(Ds(Date(5, 10, 3)), await RetainUntilAsync(fx, r.L.Org, r.L.A));
        Now = T(Date(6, 22), 9);
        await R9Calc.OkAsync(await SetAttrAsync(r.Hannah.Client, r.L.A, R14R5.SourceRetireDate, Ds(Date(6, 20)), Ds(Date(5, 10)), "correction", "Work log showed the later date"), "correct to 2027-06-20");
        await PassAsync(r.L.Dana, T(Date(6, 22), 10));
        Assert.Equal(Ds(Date(6, 20, 3)), await RetainUntilAsync(fx, r.L.Org, r.L.A));
        Now = T(Date(6, 23), 9);
        var earlier = await SetAttrAsync(r.Hannah.Client, r.L.A, R14R5.SourceRetireDate, Ds(Date(4, 1)), Ds(Date(5, 10)), "correction", "Typed the wrong month earlier");
        if (earlier.IsSuccessStatusCode) await PassAsync(r.L.Dana, T(Date(6, 23), 10));
        Assert.Equal(Ds(Date(6, 20, 3)), await RetainUntilAsync(fx, r.L.Org, r.L.A));
        Assert.Equal(2L, await R14R5.AuditNamingAsync5(fx, r.L.Org, Anchored, r.L.A));
    }

    [Fact] // REF-64-AC5: a refrigerant_retrofit record closed 2027-02-01 on RA-114 in service has no end date (slot 2 unanchored, never eligible); after source_retire_date 2028-02-29 its end is 2031-02-28 (the longer slot); a leak work order closed 2027-02-02 ends 2030-02-02
    public async Task REF64_AC5_GivenSlotTwo_WhenRetireDateSet_ThenLongerSlotWins()
    {
        var c = await ChainWorldAsync(fx, "664a5");
        var hannah = await WithVerbsAsync(fx, c.L.W, "HannahR", [c.L.W.Plant1], CoordinatorVerbs);
        var retrofit = await R14R5.NewRecOkAsync(c.L.Dana, RetrofitType, c.L.W.Plant1, c.L.A, new()
        {
            ["appliance"] = c.L.A.ToString(), ["retrofit_date"] = Ds(Date(2, 1)), ["to_refrigerant"] = "R-448A", ["edit_kind"] = "changed",
        }, "the retrofit draft");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET status = 'recorded', closed_at = @t, closed_by = created_by WHERE id = @r", ("t", T(Date(2, 1), 15)), ("r", retrofit)); // set-up close
        var wo = await LeakOrderAsync(c.L.Dana, c.Record);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET status = 'closed', first_closed_at = @t, last_closed_at = @t WHERE id = @w", ("t", T(Date(2, 2), 15)), ("w", wo));
        await PassAsync(c.L.Dana, T(Date(3, 5), 9));
        Assert.Equal(string.Empty, await RetainUntilAsync(fx, c.L.Org, retrofit));
        var leapYear = DateTime.IsLeapYear(Date(1, 1, 1).Year);
        var retire = leapYear ? Date(2, 29, 1) : Date(2, 28, 1);
        Now = T(Date(3, 6), 9);
        await R9Calc.OkAsync(await SourceRetireAsync(hannah.Client, c.L.A, retire), "source-retire on 29 Feb of Y + 1");
        await PassAsync(c.L.Dana, T(Date(3, 6), 10));
        Assert.Equal(Ds(Date(2, 28, 4)), await RetainUntilAsync(fx, c.L.Org, retrofit)); // 29 Feb + 36 months = 28 Feb (calendar months)
        Assert.Equal(Ds(Date(2, 2, 3)), await RetainUntilAsync(fx, c.L.Org, wo));
    }

    [Fact] // REF-64-AC6 (F1455, disclosed alignment): refrigerant_transaction follows asset, so the organization period is set on the PARENT type asset (proposal by Dana, approval by Ines): 12 months is refused below the 36-month floor, 48 months is accepted and the appliance ends 48 months after its source-retire date; a proposal naming the transaction type itself is 422 recordTypeId; the transaction keeps its floor end (2030-03-01), is kept after it (purge unsupported), and with a legal hold is not eligible
    public async Task REF64_AC6_GivenFloorPeriodAndHold_WhenSetAndPassed_ThenFloorKeepAndHold()
    {
        var r = await RetentionWorldAsync("64a6");
        var tx = TxId(await AddOkAsync(r.L, Date(3, 1), "2.0000"));
        var tx2 = TxId(await AddOkAsync(r.L, Date(3, 1), "1.0000", hour: 11));
        Task<string> TypeIdAsync(string code) => fx.AsAppAsync(r.L.Org, c => Sql.ScalarAsync<string>(c, "SELECT id::text FROM rules.record_type WHERE code = @c", ("c", code)));
        var txType = Guid.Parse(await TypeIdAsync("refrigerant_transaction"));
        var assetType = Guid.Parse(await TypeIdAsync("asset"));
        static Dictionary<string, object?> Proposal(Guid t, int months) => new()
        {
            ["recordTypeId"] = t, ["periodValue"] = months, ["periodUnit"] = "month", ["basis"] = "company_policy", ["sourceCitation"] = null, ["effectiveFrom"] = null, ["acknowledgment"] = null,
            // PRODUCT QUESTION (F1455 follow-up): ProposeAsync allows an own-event anchor only on the type's trigger event (asset: retired), so a customer
            // period on asset cannot keep the pack's asset.attribute:source_retire_date anchor (RR22); sent without an anchor, the appliance has no end date
        };
        var own = await R9Calc.OpPostAsync(r.L.Dana, R2Pack.Proposals, Proposal(txType, 48));
        var ownBody = await own.Content.ReadAsStringAsync();
        Assert.True((int)own.StatusCode == 422 && ownBody.Contains("recordTypeId", StringComparison.Ordinal), $"F1455: a following type takes no period of its own: {(int)own.StatusCode} {ownBody}");
        var shorter = await R9Calc.OpPostAsync(r.L.Dana, R2Pack.Proposals, Proposal(assetType, 12));
        var body = await shorter.Content.ReadAsStringAsync();
        Assert.True((int)shorter.StatusCode == 422 && new[] { BelowFloor, R6Ret.BelowFloor, R6Ret.AckRequired, "retention_period_below_floor" }.Any(x => body.Contains(x, StringComparison.Ordinal)),
            $"12 months under the 36-month floor of the parent type is refused as below the floor: {(int)shorter.StatusCode} {body}");
        var longer = R9Calc.G(await R9Calc.OkAsync(await R9Calc.OpPostAsync(r.L.Dana, R2Pack.Proposals, Proposal(assetType, 48)), "propose 48 months on asset"), "id")!.Value;
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(r.L.Ines, $"{R2Pack.Proposals}/{longer}/approve", new { }), "a second person approves 48 months");
        await R9Calc.OkAsync(await R6Ret.HoldAsync(r.L.Dana, tx2, "Litigation hold on RA-114 (QA)"), "hold the second transaction");
        Now = T(Date(5, 12), 9);
        await R9Calc.OkAsync(await SourceRetireAsync(r.Hannah.Client, r.L.A, Date(5, 10)), "source-retire 2027-05-10");
        await PassAsync(r.L.Dana, T(Date(5, 12), 10));
        Assert.Equal(Ds(Date(5, 10, 4)), await RetainUntilAsync(fx, r.L.Org, r.L.A)); // the longer customer period wins over the 36-month pack default
        Assert.Equal(Ds(Date(3, 1, 3)), await RetainUntilAsync(fx, r.L.Org, tx)); // the floor end of the transaction is kept
        await PassAsync(r.L.Dana, T(Date(3, 2, 3), 9));
        Assert.NotEqual("purged", await fx.AsAppAsync(r.L.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce((SELECT max(status) FROM rules.retention_stamp WHERE record_id = @t), '')", ("t", tx))));
        Assert.Equal(2L, await TxCountAsync(fx, r.L.Org, r.L.A)); // both rows kept (purge unsupported)
        Assert.NotEqual("eligible_kept", await fx.AsAppAsync(r.L.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce((SELECT max(status) FROM rules.retention_stamp WHERE record_id = @t), '')", ("t", tx2))));
    }

    [Fact] // REF-64-AC7: a Bravo administrator reading /records/stamps?assetId= for RA-114 gets the unknown answer; NC1 Alpha reads (200), NC2 Bravo reads its own appliance (200); five passes and two concurrent passes leave one stamp per slot; a failing audit writer rolls the stamp and its event back
    public async Task REF64_AC7_GivenBravoReplayRaceAndFailingAudit_WhenPassed_ThenIsolatedOnceAndRollback()
    {
        var r = await RetentionWorldAsync("64a7");
        Now = T(Date(5, 12), 9);
        await R9Calc.OkAsync(await SourceRetireAsync(r.Hannah.Client, r.L.A, Date(5, 10)), "source-retire");
        var res = await R9Calc.WithAuditRefusedAsync(fx, r.L.Org, Anchored, async () => { Now = T(Date(5, 12), 10); return await r.L.Dana.PostAsync(R2Pack.EligibilityRun, null); });
        Assert.Empty(await SlotRowsAsync(fx, r.L.Org, r.L.A));
        Assert.Equal(0L, await R14R5.AuditNamingAsync5(fx, r.L.Org, Anchored, r.L.A));
        _ = res;
        for (var i = 0; i < 5; i++) await PassAsync(r.L.Dana, T(Date(5, 12), 11));
        await Task.WhenAll(r.L.Dana.PostAsync(R2Pack.EligibilityRun, null), r.L.Ines.PostAsync(R2Pack.EligibilityRun, null));
        Assert.Single(await SlotRowsAsync(fx, r.L.Org, r.L.A));
        var bravo = await BravoWorldAsync(fx, "64a7");
        string Stamps(Guid a) => $"{R14.V1}/records/stamps?assetId={a}";
        var unknown = await (await bravo.Dana.GetAsync(Stamps(Guid.CreateVersion7()))).Content.ReadAsStringAsync();
        var foreign = await bravo.Dana.GetAsync(Stamps(r.L.A));
        Assert.Equal(System.Text.RegularExpressions.Regex.Replace(unknown, "\"traceId\":\"[^\"]*\"", string.Empty),
            System.Text.RegularExpressions.Regex.Replace(await foreign.Content.ReadAsStringAsync(), "\"traceId\":\"[^\"]*\"", string.Empty));
        Assert.DoesNotContain(r.L.A.ToString(), await foreign.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await r.L.Dana.GetAsync(Stamps(r.L.A))).StatusCode); // NC1
        var (beq, _) = await EquipmentAsync(fx, bravo, "BRA-1");
        Assert.Equal(HttpStatusCode.OK, (await bravo.Dana.GetAsync(Stamps(await ApplianceAsync(fx, bravo, "BRA-1 circuit", beq)))).StatusCode); // NC2
    }
}
