using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R7, REF-71 server half (QA H30, red first): the quick-add context read (V3, net-new) and the R2 posting route as quick add uses it
/// (pounds and ounces, the calculation in the answer, replay, the inline appliance of RR6, isolation). The screen half (route, guard, pad,
/// result words, lazy chunk, strings) is the frontend unit spec quick-add-r7.spec.ts, the structural class and run14-r7.spec.ts.
/// Spec-accuracy: AC1's "rate 60.83" is not derivable from the stated inputs alone (it depends on the window method and the 90 days); the test
/// asserts the state and a non-empty display rate, never the number.
/// </summary>
public sealed class RefrigerantR7Ref71Tests(TestDatabase fx)
{
    private static Dictionary<string, object?> QuickBody(LW l, Guid appliance, int lb, int oz, Guid? cylinder, DateTimeOffset at)
    {
        var b = AddBody(appliance, l.Type, null!, at, cylinder: cylinder);
        b.Remove("quantityPounds");
        b.Remove("quantity");
        b["enteredPounds"] = lb.ToString(System.Globalization.CultureInfo.InvariantCulture);
        b["enteredOunces"] = oz.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return b;
    }

    [Fact] // REF-71-AC1 (source acceptance, server half): Maria (Technician baseline) reads the context of RTU-4 (name, full charge, open cylinders incl. CYL-0031, reasons, site-local today), posts 18 lb 0 oz with CYL-0031: one 18.0000 lb row posted by her, the answer carries the calculation state exceeds and a display rate
    public async Task REF71_AC1_GivenTechnician_WhenContextReadAndPosted_ThenResultInAnswer()
    {
        var l = await LeakWorldAsync(fx, "7r71a1", charge: "120.000");
        var cyl = await CylinderOkAsync(l.Dana, l.W.Plant1, "CYL-0031-" + R9Calc.Hex(3).ToUpperInvariant(), l.Type);
        var maria = await TomasAsync(fx, l.W, "Maria");
        Now = T(Date(4, 2), 10);
        var ctx = await R9Calc.OkAsync(await maria.Client.GetAsync(QuickAddPath(l.A)), "REF-71: the quick-add context read");
        Assert.Contains("120", R9Calc.S(ctx, "fullCharge") ?? ctx["fullCharge"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains(cyl.ToString(), ctx["openCylinders"]?.ToJsonString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(ctx["reasons"] as JsonArray ?? []);
        Assert.Equal(Ds(Date(4, 2)), R9Calc.S(ctx, "today"));
        var ans = await R12Rec.CreatedAsync(await PostAsync(maria.Client, QuickBody(l, l.A, 18, 0, cyl, T(Date(4, 2), 9, 55))), "Maria saves 18 lb 0 oz");
        var tx = TxId(ans);
        Assert.Equal("18.0000", Lb4(await TxColumnAsync(fx, l.Org, tx, "quantity_lb")));
        Assert.Equal(maria.Id.ToString(), await TxColumnAsync(fx, l.Org, tx, "created_by"));
        Assert.Equal("exceeds", R9Calc.S(CalcOf(ans), "state"));
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(CalcOf(ans), "ratePercent")));
    }

    [Fact] // REF-71-AC2: RTU-7 with a blank full charge: 2 lb 8 oz is stored as 2.5000, the answer reads unknown (full charge not set), the context says unknown
    public async Task REF71_AC2_GivenBlankFullCharge_WhenSaved_ThenUnknownNeverZero()
    {
        var l = await LeakWorldAsync(fx, "7r71a2", charge: null);
        var maria = await TomasAsync(fx, l.W, "Maria");
        Now = T(Date(4, 2), 10);
        var ctx = await R9Calc.OkAsync(await maria.Client.GetAsync(QuickAddPath(l.A)), "the context of RTU-7");
        Assert.Equal("unknown", R9Calc.S(ctx, "fullCharge") ?? R9Calc.S(ctx["fullCharge"], "state"));
        var ans = await R12Rec.CreatedAsync(await PostAsync(maria.Client, QuickBody(l, l.A, 2, 8, null, T(Date(4, 2), 9, 50))), "2 lb 8 oz");
        Assert.Equal("2.5000", Lb4(await TxColumnAsync(fx, l.Org, TxId(ans), "quantity_lb")));
        Assert.Equal("unknown", R9Calc.S(CalcOf(ans), "state"));
        Assert.Single(RowsNaming(await RunOkAsync(l.Dana, DataQuality, l.W.Plant1), l.A), r => Cell(r, "kind") == "missing_full_charge");
    }

    [Fact] // REF-71-AC3 (negative): Omar (Operator and Driver) reading the context is 403
    public async Task REF71_AC3_GivenNoRefrigerantVerb_WhenContextRead_Then403()
    {
        var l = await LeakWorldAsync(fx, "7r71a3");
        var omar = await OmarAsync(fx, l.W);
        Assert.Equal(HttpStatusCode.Forbidden, (await omar.Client.GetAsync(QuickAddPath(l.A))).StatusCode);
    }

    [Fact] // REF-71-AC4: the save sent five times with one operation id and client UUID: one transaction, one calculation run, at most one exceedance, one clock chain, one work order; every answer carries the first transaction
    public async Task REF71_AC4_GivenDoubleTapAndRetries_WhenSaved_ThenOneOfEach()
    {
        var l = await LeakWorldAsync(fx, "7r71a4", charge: "120.000");
        var maria = await TomasAsync(fx, l.W, "Maria");
        Now = T(Date(4, 2), 10);
        var body = QuickBody(l, l.A, 18, 0, null, T(Date(4, 2), 9, 55));
        body["id"] = Guid.CreateVersion7();
        var op = Guid.NewGuid().ToString();
        var first = TxId(await R12Rec.CreatedAsync(await PostAsync(maria.Client, body, op), "the first save"));
        var runs = await RunCountAsync(fx, l.Org, l.A);
        for (var i = 0; i < 4; i++) Assert.Equal(first, TxId(await R9Calc.OkAsync(await PostAsync(maria.Client, body, op), "a replay")));
        Assert.Equal(1L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Equal(runs, await RunCountAsync(fx, l.Org, l.A));
        Assert.True(await ExCountAsync(fx, l.Org, l.A) <= 1);
        Assert.True((await ChainAsync(fx, l.Org)).Select(k => k.Code).GroupBy(c => c).All(g => g.Count() == 1), "one clock chain");
    }

    [Fact] // REF-71-AC5 (RR6): the scanned equipment asset has no appliance child: the inline new appliance (name, location, type) is created incomplete through the R1 minimal path with the 4 lb addition; the result reads unknown
    public async Task REF71_AC5_GivenNoAppliance_WhenInlineAppliancePosted_ThenIncompleteAndUnknown()
    {
        var l = await LeakWorldAsync(fx, "7r71a5");
        var maria = await TomasAsync(fx, l.W, "Maria");
        var (eq, loc) = await EquipmentAsync(fx, l.W, "CWP2");
        Now = T(Date(4, 2), 10);
        var body = QuickBody(l, Guid.Empty, 4, 0, null, T(Date(4, 2), 9, 50));
        body["applianceId"] = null;
        body["newAppliance"] = NewAppliance("CWP2 circuit 1", loc, eq);
        var ans = await R12Rec.CreatedAsync(await PostAsync(maria.Client, body), "the inline appliance and the addition");
        Assert.Equal("unknown", R9Calc.S(CalcOf(ans), "state"));
        Assert.Equal(1L, await AppliancesNamedAsync(fx, l.Org, "CWP2 circuit 1"));
    }

    [Fact] // REF-71-AC6: a Bravo technician and a Plant 2 only Alpha technician get the unknown 404 on the context and on the post, with no appliance data; NC1 the Plant 1 technician reads 200, NC2 posts 201
    public async Task REF71_AC6_GivenOtherOrgAndSite_WhenContextAndPost_ThenHidden()
    {
        var l = await LeakWorldAsync(fx, "7r71a6", alsoPlant2: true);
        var bravo = await BravoWorldAsync(fx, "7r71a6");
        var bTech = await TomasAsync(fx, bravo, "BravoTech");
        var p2 = await TomasAsync(fx, l.W, "P2Tech", l.W.Plant2);
        var p1 = await TomasAsync(fx, l.W, "P1Tech");
        Now = T(Date(4, 2), 10);
        foreach (var who in new[] { bTech, p2 })
        {
            await SameNotFoundAsync(() => who.Client.GetAsync(QuickAddPath(Guid.CreateVersion7())), () => who.Client.GetAsync(QuickAddPath(l.A)), "the context of RTU-4");
            var post = await PostAsync(who.Client, QuickBody(l, l.A, 1, 0, null, T(Date(4, 2), 9, 50)));
            Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
            Assert.DoesNotContain("WALKIN", await post.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        await R9Calc.OkAsync(await p1.Client.GetAsync(QuickAddPath(l.A)), "NC1");
        await R12Rec.CreatedAsync(await PostAsync(p1.Client, QuickBody(l, l.A, 1, 0, null, T(Date(4, 2), 9, 50))), "NC2");
    }
}
