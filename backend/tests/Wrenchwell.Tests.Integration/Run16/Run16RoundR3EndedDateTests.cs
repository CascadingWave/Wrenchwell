using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R3, FX16-2 (F1728; ruling RS-R16-2, conservative; spec R3 4.2): a qualification is NOT held ON its ended date, on every path. Paths
/// exercised here: the qualification status/scope (QualificationsR4, GET /qualifications/{id} "ended") and the custody check-out qualification
/// warning (Custody.cs, 409 qualification_warning), both judged on the SITE-local date with the clock pinned. The return gate (EquipmentR12),
/// the inspection eligibility/record rules and the signing preconditions are held to the same rule by the structural pin in Run16RoundR3Tests
/// (no inline Qualification.EndedOn comparison outside QualificationEndedRule.cs / IdentityR6Contracts.cs) and by the unit table
/// Run16R3QualificationEndedRuleTests (Holds == the rule). Couplings keep their inclusive end (structural pin). Red first: the ended-date day
/// reads held today (inclusive rule) on both paths.
/// </summary>
public sealed class Run16RoundR3EndedDateTests(TestDatabase fx)
{
    private static readonly string[] HolderVerbs = ["assets.view", "custody.view", "custody.create", "checklists.execute"];

    private sealed record Custody(R12Eq.Eq E, R2Pack.Person Luc, Guid Qual, Guid TruckA, Guid TruckB);

    /// <summary>
    /// The Run 12 R4 equipment world (Plant 1, America/Chicago) at 2027-03-01: Luc (custody verbs) holds a valid Truck Operator qualification
    /// (evaluated 2026-03-01, expires 2029-02-28); two portable trucks of the class whose requirement row asks at check-out.
    /// </summary>
    private async Task<Custody> CustodyWorldAsync(string key)
    {
        var e = await R12Eq.WorldAsync(fx, "r16r3-" + key, R12Eq.Chi(2027, 3, 1, 9));
        var type = await R12Eq.QualTypeAsync(fx, e.Org, R12Eq.TruckOperator);
        var luc = await R4P.PersonAsync(fx, e.X, "Luc", [e.Site], HolderVerbs);
        await fx.MakePortableAsync(e.Org, e.Truck);
        var a = await R12Eq.AssetAsync(fx, e, e.Truck, "Truck T-161", "T161");
        var b = await R12Eq.AssetAsync(fx, e, e.Truck, "Truck T-162", "T162");
        var qual = await R12Eq.HoldsAsync(e.X.AdminA, luc.Id, type, "2026-03-01", "2029-02-28", evaluated: "2026-03-01");
        return new Custody(e, luc, qual, a, b);
    }

    private async Task MoveAsync(Guid org, DateTimeOffset to)
    {
        Now = to;
        await KeepSessionsAsync(fx, org);
    }

    [Fact] // FX16-2-AC1 (custody check-out path, red first): ended_on 2027-03-15: check-out on 03-14 is 201 with no warning (held); on 03-15 it is 409 qualification_warning (not held ON the ended date)
    public async Task FX16_2_AC1_GivenEndedQualification_WhenCheckingOutOnEndedDate_ThenWarning()
    {
        var c = await CustodyWorldAsync("ed1");
        await MoveAsync(c.E.Org, R12Eq.Chi(2027, 3, 14, 9));
        await R9Calc.OkAsync(await R4P.EndAsync(c.E.X.AdminA, c.Qual, "2027-03-15", "Moved to the dispatch office"), "end the qualification on 2027-03-15");

        var held = await R12Eq.CheckOutAsync(c.Luc.Client, c.TruckA, c.Luc.Id, null);
        Assert.True(held.StatusCode == HttpStatusCode.Created, $"03-14: held, no warning: {(int)held.StatusCode} {await held.Content.ReadAsStringAsync()}");

        await MoveAsync(c.E.Org, R12Eq.Chi(2027, 3, 15, 9));
        await R9Calc.RefusedAsync(await R12Eq.CheckOutAsync(c.Luc.Client, c.TruckB, c.Luc.Id, null), 409, R12Eq.QualificationWarning, null, "03-15: the ended date is not held");
    }

    [Fact] // FX16-2-AC3 (the site date decides, red first): host clock 2027-03-15 23:30 UTC, ended_on 2027-03-16: at Plant 1 in Chicago (03-15 17:30) the check-out is 201; with Plant 1 moved to Pacific/Auckland (03-16 12:30 local) the same instant is 409 qualification_warning
    public async Task FX16_2_AC3_GivenSiteAheadOfHost_WhenCheckingOut_ThenSiteDateDecides()
    {
        var c = await CustodyWorldAsync("ed3");
        await MoveAsync(c.E.Org, new DateTimeOffset(2027, 3, 15, 23, 30, 0, TimeSpan.Zero));
        await R9Calc.OkAsync(await R4P.EndAsync(c.E.X.AdminA, c.Qual, "2027-03-16", "Moved to the dispatch office"), "end the qualification on 2027-03-16");

        var chicago = await R12Eq.CheckOutAsync(c.Luc.Client, c.TruckA, c.Luc.Id, null);
        Assert.True(chicago.StatusCode == HttpStatusCode.Created, $"Chicago 03-15: held: {(int)chicago.StatusCode} {await chicago.Content.ReadAsStringAsync()}");

        await fx.SuperExecWithoutTriggersAsync("UPDATE app.site SET time_zone = 'Pacific/Auckland' WHERE id = @s", ("s", c.E.Site));
        await R9Calc.RefusedAsync(await R12Eq.CheckOutAsync(c.Luc.Client, c.TruckB, c.Luc.Id, null), 409, R12Eq.QualificationWarning, null, "Auckland 03-16: the ended date is not held");
    }

    [Fact] // FX16-2-AC1 (qualification status/scope path, red first): Marcel's qualification ended 15 September is current on 14 September and "ended" ON 15 September and on 16 September (QualificationsR4 scope; reverses the Run 13 FLT-47-AC3 inclusive pin, amended and disclosed by the Developer)
    public async Task FX16_2_AC1_GivenEndedOn_WhenStatusReadOnAndAfter_ThenEndedFromTheEndedDate()
    {
        var p = await F4.R4WorldAsync(fx, "r16ed");
        var marcel = await F4.TechAsync(fx, p.W, "Marcel");
        var qual = await F4.QualifyAsync(fx, p.W, marcel.Id);
        // K4: ended_on lies in [issued_on, the holder's site today plus one day], so the end is recorded on 14 September
        await F3.MoveAsync(fx, p.W, F13.At(9, 14, 12));
        await R9Calc.OkAsync(await R4P.EndAsync(p.W.Dana, qual, F13.D(9, 15), "Moved to dispatch"), "end on 15 September");
        Assert.NotEqual("ended", await F4.QualStatusAsync(p.W.Dana, qual));
        await F3.MoveAsync(fx, p.W, F13.At(9, 15, 12));
        Assert.Equal("ended", await F4.QualStatusAsync(p.W.Dana, qual));
        await F3.MoveAsync(fx, p.W, F13.At(9, 16, 12));
        Assert.Equal("ended", await F4.QualStatusAsync(p.W.Dana, qual));
    }

    [Fact] // FX16-2-AC4 (isolation with a control): Bravo's person with the same qualification type ended the same day is invisible to Alpha (RLS: 0 Bravo rows under Alpha); Alpha's own ended person still reads not held (409 warning on the ended date)
    public async Task FX16_2_AC4_GivenBravoEndedQualification_WhenAlphaChecks_ThenNoBravoRowsAndAlphaNotHeld()
    {
        var a = await CustodyWorldAsync("ed4a");
        var b = await CustodyWorldAsync("ed4b");
        await MoveAsync(a.E.Org, R12Eq.Chi(2027, 3, 14, 9));
        await KeepSessionsAsync(fx, b.E.Org);
        await R9Calc.OkAsync(await R4P.EndAsync(a.E.X.AdminA, a.Qual, "2027-03-15", "Moved to the dispatch office"), "Alpha ends Luc's qualification");
        await R9Calc.OkAsync(await R4P.EndAsync(b.E.X.AdminA, b.Qual, "2027-03-15", "Moved to the dispatch office"), "Bravo ends its Luc's qualification");
        Assert.Equal(0L, await fx.CountAsync(a.E.Org, "SELECT count(*) FROM app.qualification WHERE org_id = @o", ("o", b.E.Org)));
        Assert.Equal(1L, await fx.CountAsync(b.E.Org, "SELECT count(*) FROM app.qualification WHERE id = @q", ("q", b.Qual))); // control: Bravo sees its own row

        await MoveAsync(a.E.Org, R12Eq.Chi(2027, 3, 15, 9));
        await R9Calc.RefusedAsync(await R12Eq.CheckOutAsync(a.Luc.Client, a.TruckB, a.Luc.Id, null), 409, R12Eq.QualificationWarning, null, "Alpha 03-15: not held");
    }
}
