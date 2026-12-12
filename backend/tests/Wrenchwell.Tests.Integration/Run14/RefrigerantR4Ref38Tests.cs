using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R4, REF-38 (red first, PARTIAL; RR11, RR12, RR28, H3, H4; spec 3.1, 4.1): one exceedance record, one repair work order and one repair
/// clock per key exceedance:&lt;appliance&gt;:&lt;root run&gt;, whether the posting is replayed five times, raced by a confirm, synced twice or replayed
/// after a restore; a failing audit writer leaves nothing; non-persons are refused; the key is per organization.
/// </summary>
public sealed class RefrigerantR4Ref38Tests(TestDatabase fx)
{
    [Fact] // REF-38-AC1: 12 lb occurred 1 Mar 22:30 Central (04:30 UTC on 2 Mar) sent five times with operation id K: one record with source_ref exceedance:<appliance>:<root>, one work order, one repair clock 1 Mar -> 31 Mar, one created audit row; calls 2 to 5 answer 200 with the first body
    public async Task REF38_AC1_GivenPostingReplayedFiveTimes_WhenDone_ThenOneChain()
    {
        var l = await WorldR4Async(fx, "38a1");
        var op = Guid.NewGuid().ToString();
        var body = AddBody(l.A, l.Type, "12.0000", T(Date(3, 1), 22, 30));
        var first = await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body, op), "the first post");
        for (var i = 0; i < 4; i++)
        {
            var again = await PostAsync(l.Dana, body, op);
            Is(again, HttpStatusCode.OK, $"replay {i + 2}");
            Assert.Equal(TxId(first), TxId(await R9Calc.OkAsync(again, "replay")));
        }

        var tx = TxId(first);
        var record = await OneExAsync(fx, l.Org, l.A);
        var root = await RootOfAsync(fx, l.Org, l.A, tx);
        Assert.Equal(SourceRef(l.A, root), await SourceRefOfAsync(fx, l.Org, record));
        var orders = await OrdersAsync(fx, l.Org, record);
        Assert.Single(orders);
        var repair = await ChainClockAsync(fx, l.Org, record, Repair);
        Assert.Equal([Ds(Date(3, 1)), Ds(Date(3, 31)), "running"], [repair.Start, repair.Due, repair.Status]);
        Assert.Equal(1L, await AuditAsync(fx, l.Org, ExCreated));
        Assert.Equal(orders[0].Split('|')[0], await FieldAsync(fx, l.Org, record, "repair_work_order_id"));
    }

    [Fact] // REF-38-AC1 / spec 5: POST /refrigerant/exceedances for an existing key answers 200 replayed true with the same ids and writes nothing (one created row)
    public async Task REF38_AC1_GivenExistingKey_WhenCreateRouteCalled_ThenReplayedSameIds()
    {
        var c = await ChainWorldAsync(fx, "38a1b");
        var root = await RootOfAsync(fx, c.L.Org, c.L.A, c.Tx);
        for (var i = 0; i < 2; i++)
        {
            var res = await CreateExAsync(c.L.Dana, c.L.A, root);
            var j = await R9Calc.OkAsync(res, "create for an existing key");
            Assert.Equal(c.Record, R9Calc.G(j, "exceedanceId"));
            Assert.Equal("true", R9Calc.S(j, "replayed"));
        }

        Assert.Equal(1L, await ExCountAsync(fx, c.L.Org, c.L.A));
        Assert.Equal(1L, await AuditAsync(fx, c.L.Org, ExCreated));
        Assert.Single(await ChainAsync(fx, c.L.Org, c.Record), k => k.Code == Repair);
    }

    [Fact] // REF-38-AC2 / REF-36-AC7: two persons confirming the same candidate key at the same moment: one record, one work order, one clock; both answers carry the same ids, one replayed
    public async Task REF38_AC2_GivenConcurrentCreators_WhenBothArrive_ThenOneWinner()
    {
        var k = await CandidateWorldAsync(fx, "38a2");
        var elena = await ElenaAsync(fx, k.L);
        var both = await Task.WhenAll(CreateExAsync(k.L.Dana, k.L.A, k.Root, k.Task), CreateExAsync(elena.Client, k.L.A, k.Root, k.Task));
        var bodies = await Task.WhenAll(both.Select(r => R12Rec.CreatedAsync(r, "a racing confirm")));
        Assert.Equal(R9Calc.G(bodies[0], "exceedanceId"), R9Calc.G(bodies[1], "exceedanceId"));
        Assert.Contains(bodies, b => R9Calc.S(b, "replayed") == "true");
        var record = await OneExAsync(fx, k.L.Org, k.L.A);
        Assert.Single(await OrdersAsync(fx, k.L.Org, record));
        Assert.Single(await ChainAsync(fx, k.L.Org, record), x => x.Code == Repair);
        Assert.Equal(1L, await AuditAsync(fx, k.L.Org, ExCreated));
        Assert.Equal(1L, await OrderCountAsync(fx, k.L.Org)); // no orphan work order
    }

    [Fact] // REF-38-AC3: the offline queue delivers the posting, acknowledges late and delivers again (Run 8 contract: the same operation id from the device): one transaction, one chain, the stored result
    public async Task REF38_AC3_GivenDeviceSyncsTwice_WhenReplayed_ThenOneAdditionOneChain()
    {
        var l = await WorldR4Async(fx, "38a3");
        var marcus = await MarcusAsync(fx, l);
        var op = Guid.NewGuid().ToString();
        var body = AddBody(l.A, l.Type, "12.0000", T(Date(3, 1)));
        var first = await R12Rec.CreatedAsync(await PostAtAsync(marcus.Client, body, op), "the queued post");
        Now = T(Date(3, 1), 16); // reconnect later the same day
        var second = await PostAsync(marcus.Client, body, op);
        Is(second, HttpStatusCode.OK, "the second delivery is the stored result");
        Assert.Equal(TxId(first), TxId(await R9Calc.OkAsync(second, "second delivery")));
        Assert.Equal(1L, await TxCountAsync(fx, l.Org, l.A));
        var record = await OneExAsync(fx, l.Org, l.A);
        Assert.Single(await OrdersAsync(fx, l.Org, record));
        Assert.Single(await ChainAsync(fx, l.Org, record), x => x.Code == Repair);
    }

    [Fact] // REF-38-AC4: a restore recorded on the operations register after the record's creation and the device replaying its pre-restore operation: still one record, work order, clock; the detail shows the restore banner with the date
    public async Task REF38_AC4_GivenRestoreAfterCreation_WhenReplayedAndRead_ThenOneChainAndBanner()
    {
        var l = await WorldR4Async(fx, "38a4");
        var op = Guid.NewGuid().ToString();
        var body = AddBody(l.A, l.Type, "12.0000", T(Date(3, 1)));
        await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body, op), "the post before the backup");
        var record = await OneExAsync(fx, l.Org, l.A);
        // set-up (never asserted): a restore of this organization recorded after the record's creation (the operations register, PLT-03)
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO platform.backup_restore_record (id, org_id, kind, scope, started_at, finished_at, outcome, content_checksum, includes_files_and_audit, performed_by, created_by, updated_by)
            VALUES (uuidv7(), @o, 'restore', 'organization', now(), now(), 'succeeded', NULL, true, 'QA ops script', @a, @a)
            """, ("o", l.Org), ("a", l.W.DanaId));
        Is(await PostAsync(l.Dana, body, op), HttpStatusCode.OK, "the device replays its pre-restore operation");
        Assert.Equal(1L, await ExCountAsync(fx, l.Org, l.A));
        Assert.Single(await OrdersAsync(fx, l.Org, record));
        Assert.Single(await ChainAsync(fx, l.Org, record), x => x.Code == Repair);
        var detail = await DetailAsync(l.Dana, record);
        var gap = detail["restoreGap"];
        Assert.True(gap is not null && gap.ToJsonString() != "null", "spec 5 / REF-38: the detail carries restoreGap after a restore: " + detail.ToJsonString());
        Assert.Contains(Ds(DateOnly.FromDateTime(DateTime.UtcNow)), gap!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // REF-38-AC5 / spec 10: with refrigerant.exceedance.created refused the whole posting rolls back (no transaction, record, work order, clock, link or notification); the retry creates the chain once
    public async Task REF38_AC5_GivenFailingAudit_WhenPosting_ThenNothingThenRetryOnce()
    {
        var l = await WorldR4Async(fx, "38a5");
        var body = AddBody(l.A, l.Type, "12.0000", T(Date(3, 1)));
        var res = await R9Calc.WithAuditRefusedAsync(fx, l.Org, ExCreated, () => PostAtAsync(l.Dana, body));
        Assert.False(res.IsSuccessStatusCode, $"the posting fails with its exceedance audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Equal(0L, await ExCountAsync(fx, l.Org));
        Assert.Equal(0L, await OrderCountAsync(fx, l.Org));
        Assert.Empty(await ChainAsync(fx, l.Org));
        Assert.Equal(0L, await NoticesOfAsync(fx, l.Org, CreatedNotice));
        await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body), "the retry");
        Assert.Equal(1L, await ExCountAsync(fx, l.Org, l.A));
        Assert.Equal(1L, await OrderCountAsync(fx, l.Org));
    }

    [Fact] // REF-38-AC6: an import batch row, a sync replay, a rule, AI and an API key calling the create service or route are refused 403 regulated_action_person_only with refrigerant.exceedance.action_refused; no record exists
    public async Task REF38_AC6_GivenNonPersons_WhenCreating_ThenRefusedAudited()
    {
        var k = await CandidateWorldAsync(fx, "38a6");
        await NonPersonsRefusedAsync(k.L.Org, "ExceedanceService", "GetOrCreateAsync", new { applianceId = k.L.A, rootRunId = k.Root, confirmTaskId = k.Task }, [k.L.A, k.Root, k.Task],
            "create the exceedance");
        await KeyRefusedAsync(fx, k.L, Exceedances, new { applianceId = k.L.A, rootRunId = k.Root, confirmTaskId = k.Task }, "the create route");
        Assert.True(await AuditAsync(fx, k.L.Org, ActionRefused) >= 5, "refrigerant.exceedance.action_refused survives each refusal (own transaction)");
        Assert.Equal(0L, await ExCountAsync(fx, k.L.Org));
    }

    [Fact] // REF-38-AC7: Bravo posts its own exceeding addition and gets its own record (index per organization); Nadia reads Alpha's record: 404 with the unknown-id body; NC1 Marcus reads Alpha's record 200; NC2 Marcus replays his own call 200 replayed
    public async Task REF38_AC7_GivenBravo_WhenPostingAndReading_ThenOwnRecordAnd404()
    {
        var l = await WorldR4Async(fx, "38a7");
        var marcus = await MarcusAsync(fx, l);
        var op = Guid.NewGuid().ToString();
        var body = AddBody(l.A, l.Type, "12.0000", T(Date(3, 1)));
        await R12Rec.CreatedAsync(await PostAtAsync(marcus.Client, body, op), "Marcus posts");
        var record = await OneExAsync(fx, l.Org, l.A);
        var bravo = await WorldR4Async(fx, "38a7b");
        await PostExceedingAsync(bravo, Date(3, 1));
        Assert.Equal(1L, await ExCountAsync(fx, bravo.Org, bravo.A));
        await SameNotFoundAsync(() => bravo.Dana.GetAsync(ExPath(Guid.CreateVersion7())), () => bravo.Dana.GetAsync(ExPath(record)), "Nadia reads Alpha's exceedance");
        await DetailAsync(marcus.Client, record); // NC1
        Is(await PostAsync(marcus.Client, body, op), HttpStatusCode.OK, "NC2: Marcus replays his own call");
        Assert.Equal(1L, await ExCountAsync(fx, l.Org, l.A));
    }
}
