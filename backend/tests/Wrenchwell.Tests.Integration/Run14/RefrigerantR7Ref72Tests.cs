using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R7, REF-72 server half (QA H30, red first where not pinned): two offline additions synced in reverse order equal the in-order rate
/// (rolling method, compared on the stored rate of the current run), the clock from a late replay starts on the occurred date and is flagged,
/// concurrent posts enqueue one recompute per series, isolation of a replay with a copied client UUID. Pinned elsewhere (not repeated): AC2
/// replay one-of-each (REF09_AC6, REF38_AC1/AC3), AC4 sync source refused (REF38_AC6, REF36_AC4). Spec-accuracy: the recompute order is
/// (OccurredAt, RootRunId, Id) (CalculationServices.cs:743,748), not (occurred, created, id); the late margin is compared with the application
/// clock (F1364), not the DB clock; recompute requests are unique per trigger run (M084 ux_calc_recompute_request_trigger), not per series.
/// </summary>
public sealed class RefrigerantR7Ref72Tests(TestDatabase fx)
{
    private static Dictionary<string, object?> Offline(LW l, string lb, DateTimeOffset occurred) { var b = AddBody(l.A, l.Type, lb, occurred); b["id"] = Guid.CreateVersion7(); return b; }

    /// <summary>The rate_percent of the current (not superseded) runs of the series, by calculation name, in series order.</summary>
    private async Task<string> CurrentRatesAsync(Guid org, Guid appliance) =>
        string.Join(";", (await RunsAsync(fx, org, appliance)).Select(Cells).Where(c => c[6] == "true" && c[7] != "true").Select(c => c[0] + "=" + c[4]));

    [Fact] // REF-72-AC1 (source acceptance): A 6 lb at 10:00 and B 9 lb at 15:30 on Y-03-02; B syncs first then A: both rows, the series recomputed in occurred order, the final rates equal the in-order world's, the B-first result stays visible as superseded
    public async Task REF72_AC1_GivenReverseSync_WhenRecomputed_ThenEqualsInOrder()
    {
        var inOrder = await LeakWorldAsync(fx, "7r72a1i", method: "rolling_average", charge: "120.000");
        var reverse = await LeakWorldAsync(fx, "7r72a1r", method: "rolling_average", charge: "120.000");
        var tomasI = await TomasAsync(fx, inOrder.W);
        var tomasR = await TomasAsync(fx, reverse.W);
        Now = T(Date(3, 5), 9);
        await R12Rec.CreatedAsync(await PostAsync(inOrder.Dana, WithLate(Offline(inOrder, "6.0000", T(Date(3, 2), 10)))), "in order: A");
        await R12Rec.CreatedAsync(await PostAsync(tomasI.Client, WithLate(Offline(inOrder, "9.0000", T(Date(3, 2), 15, 30)))), "in order: B");
        await R12Rec.CreatedAsync(await PostAsync(tomasR.Client, WithLate(Offline(reverse, "9.0000", T(Date(3, 2), 15, 30)))), "reverse: B first");
        await R12Rec.CreatedAsync(await PostAsync(reverse.Dana, WithLate(Offline(reverse, "6.0000", T(Date(3, 2), 10)))), "reverse: A second");
        await RecomputeAsync(inOrder.Org);
        await RecomputeAsync(reverse.Org);
        Assert.Equal(2L, await TxCountAsync(fx, reverse.Org, reverse.A));
        Assert.Equal(await CurrentRatesAsync(inOrder.Org, inOrder.A), await CurrentRatesAsync(reverse.Org, reverse.A));
        Assert.Contains(await R14R3.SeriesAsync(reverse.Dana, reverse.A), r => (bool?)r["superseded"] == true);
    }

    private static Dictionary<string, object?> WithLate(Dictionary<string, object?> b) { b["lateReason"] = "No signal in the basement; entered offline"; return b; }


    [Fact] // REF-72-AC3: margin 240 minutes; an exceeding addition occurred Y-03-02 synced Y-03-05: late_entry with the person's reason, refrigerant.transaction.late_entry written, the repair clock starts on the site-local Y-03-02 and is flagged late
    public async Task REF72_AC3_GivenLateSync_WhenClockProvisioned_ThenStartsOnOccurredAndFlagged()
    {
        var l = await LeakWorldAsync(fx, "7r72a3");
        await SettingOkAsync(l.W, l.W.Plant1, "refrigerant.late_margin_minutes", 240, B);
        Now = T(Date(3, 5), 9);
        var tx = TxId(await R12Rec.CreatedAsync(await PostAsync(l.Dana, WithLate(Offline(l, "12.0000", T(Date(3, 2), 10)))), "the late exceeding replay"));
        Assert.Equal("true", await TxColumnAsync(fx, l.Org, tx, "late_entry"));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, LateEntry, tx));
        var record = await OneExAsync(fx, l.Org, l.A);
        var repair = await ChainClockAsync(fx, l.Org, record, R14R3.Repair);
        Assert.StartsWith(Ds(Date(3, 2)), repair.Start, StringComparison.Ordinal);
        Assert.True(repair.LateDiscovered, $"REF-72-AC3: the clock from a late entry is flagged late: {repair}");
    }

    [Fact] // REF-72-AC5: Maria and Tomas post to RTU-4 at the same moment: two rows with distinct ids, at most one pending recompute request for the series, no result edited in place
    public async Task REF72_AC5_GivenConcurrentPosts_WhenCommitted_ThenBothAndOneRecompute()
    {
        var l = await LeakWorldAsync(fx, "7r72a5", method: "rolling_average");
        var maria = await TomasAsync(fx, l.W, "Maria");
        var tomas = await TomasAsync(fx, l.W);
        Now = T(Date(3, 10), 12);
        await AddOkAsync(l, Date(3, 9), "1.0000");
        var both = await Task.WhenAll(PostAsync(maria.Client, WithLate(Offline(l, "2.0000", T(Date(3, 2), 10)))), PostAsync(tomas.Client, WithLate(Offline(l, "3.0000", T(Date(3, 2), 11)))));
        Assert.All(both, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(3L, await TxCountAsync(fx, l.Org, l.A));
        Assert.True(await fx.CountAsync(l.Org, "SELECT count(*) FROM app.calc_recompute_request WHERE series_key = @k AND state = 'pending'", ("k", "appliance:" + l.A)) <= 1,
            "REF-72-AC5: one pending recompute request for the series (idempotent enqueue)");
    }

    [Fact] // REF-72-AC6: a Bravo user replaying with a copied client UUID and a Plant 2 only Alpha technician get the unknown 404, nothing stored; NC1 the Plant 1 technician's replay 200, NC2 the first-time post 201
    public async Task REF72_AC6_GivenCopiedUuidFromOtherOrgAndSite_WhenReplayed_ThenHidden()
    {
        var l = await LeakWorldAsync(fx, "7r72a6", alsoPlant2: true);
        var p1 = await TomasAsync(fx, l.W, "P1Tech");
        var p2 = await TomasAsync(fx, l.W, "P2Tech", l.W.Plant2);
        var bravo = await BravoWorldAsync(fx, "7r72a6");
        var bTech = await TomasAsync(fx, bravo, "BravoTech");
        Now = T(Date(3, 5), 9);
        var body = WithLate(Offline(l, "1.0000", T(Date(3, 4), 10)));
        var op = Guid.NewGuid().ToString();
        await R12Rec.CreatedAsync(await PostAsync(p1.Client, body, op), "NC2: the first-time post");
        await R9Calc.OkAsync(await PostAsync(p1.Client, body, op), "NC1: the Plant 1 replay");
        foreach (var who in new[] { bTech, p2 })
        {
            var res = await PostAsync(who.Client, body, op);
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }

        Assert.Equal(1L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Equal(0L, await TxCountAsync(fx, bravo.Org));
    }
}
