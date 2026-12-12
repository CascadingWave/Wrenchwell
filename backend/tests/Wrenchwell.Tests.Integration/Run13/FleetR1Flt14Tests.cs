using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R1, FLT-14 (red first): each unit of a combination is its own vehicle; the coupling (PEN-41, built) read as of a date through the
/// EXISTING GET /assets/{id}/couplings with ?on= (contract 6; Q6). A period covers startedOn through endedOn inclusive; changeoverDay is true
/// when the pair has a period ending or starting on that date. Coupling kinds come from the pack list fleet_coupling_kinds (found by label).
/// </summary>
public sealed class FleetR1Flt14Tests(TestDatabase fx)
{
    private sealed record Combo(W W, R2Pack.Person Hannah, Guid T101, Guid T205, Guid Tr220, Guid Dl3, Guid TractorKind, Guid DollyKind);

    private async Task<Combo> ComboAsync(string key)
    {
        var w = await WorldAsync(fx, key, At(2, 25, 9));
        var hannah = await HannahAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101");
        var t205 = await VehicleAsync(fx, w, "T-205");
        var tr220 = await VehicleAsync(fx, w, "TR-220");
        var dl3 = await VehicleAsync(fx, w, "DL-3");
        var tractor = await PackListLabelAsync(fx, w.Org, CouplingKinds, "Tractor and semitrailer");
        var dolly = await PackListLabelAsync(fx, w.Org, CouplingKinds, "Semitrailer and converter dolly");
        Now = At(3, 25, 9); // every coupling date of the entries lies in the past of the API clock (no future start)
        return new Combo(w, hannah, t101, t205, tr220, dl3, tractor, dolly);
    }

    [Fact] // FLT-14-AC1: on 1 March Hannah couples T-101 with TR-220 (Tractor and semitrailer) and TR-220 with DL-3 (Semitrailer and converter dolly): each unit keeps its own asset record, parent_asset_id stays null for all three, assets.coupling.started is written twice
    public async Task FLT14_AC1_GivenThreeVehicles_WhenCoupled_ThenOwnRecordsNoParentTwoStartedEvents()
    {
        var c = await ComboAsync("14a1");
        var first = await CoupledAsync(c.Hannah.Client, c.T101, c.Tr220, D(3, 1), null, c.TractorKind);
        var second = await CoupledAsync(c.Hannah.Client, c.Tr220, c.Dl3, D(3, 1), null, c.DollyKind);
        foreach (var a in new[] { c.T101, c.Tr220, c.Dl3 })
        {
            Assert.Equal(string.Empty, await AssetColumnAsync(fx, c.W.Org, a, "parent_asset_id"));
            Assert.Equal(c.W.VehicleClass.ToString(), await AssetColumnAsync(fx, c.W.Org, a, "asset_class_id"));
        }

        Assert.Equal(1L, await AuditAsync(fx, c.W.Org, CouplingStarted, first));
        Assert.Equal(1L, await AuditAsync(fx, c.W.Org, CouplingStarted, second));
    }

    [Fact] // FLT-14-AC2: TR-220 coupled to T-101 1 to 10 March and to T-205 from 10 March, DL-3 from 1 March: on 5 March T-101 (and DL-3); on 10 March T-101 and T-205 with changeoverDay true (and DL-3); on 20 March T-205 (and DL-3)
    public async Task FLT14_AC2_GivenTrailerOverTime_WhenReadAsOf_ThenUnitsAndChangeoverDay()
    {
        var c = await ComboAsync("14a2");
        await CoupledAsync(c.Hannah.Client, c.Tr220, c.T101, D(3, 1), D(3, 10), c.TractorKind);
        await CoupledAsync(c.Hannah.Client, c.Tr220, c.T205, D(3, 10), null, c.TractorKind);
        await CoupledAsync(c.Hannah.Client, c.Tr220, c.Dl3, D(3, 1), null, c.DollyKind);
        Now = At(3, 25, 9);

        var (asOf5, on5) = await UnitsOnAsync(c.Hannah.Client, c.Tr220, D(3, 5));
        Assert.StartsWith(D(3, 5), asOf5, StringComparison.Ordinal);
        Assert.Equal(["DL-3|false", "T-101|false"], on5);
        var (_, on10) = await UnitsOnAsync(c.Hannah.Client, c.Tr220, D(3, 10));
        Assert.Equal(["DL-3|false", "T-101|true", "T-205|true"], on10);
        var (_, on20) = await UnitsOnAsync(c.Hannah.Client, c.Tr220, D(3, 20));
        Assert.Equal(["DL-3|false", "T-205|false"], on20);
    }

    [Fact] // FLT-14-AC3: a second coupling T-101 with TR-220 from 5 March is refused by the existing overlap rule (409, same message as built); Omar (baseline Operator and Driver) starting a coupling is 403; Omar reads TR-220's couplings (200)
    public async Task FLT14_AC3_GivenOverlapAndBaselineDriver_WhenCoupling_Then409And403AndReadAllowed()
    {
        var c = await ComboAsync("14a3");
        await CoupledAsync(c.Hannah.Client, c.Tr220, c.T101, D(3, 1), D(3, 10), c.TractorKind);
        var tr300 = await VehicleAsync(fx, c.W, "TR-300");
        var omar = await OmarAsync(fx, c.W);
        await R9Calc.RefusedAsync(await CoupleAsync(c.Hannah.Client, c.T101, c.Tr220, D(3, 5), null, c.TractorKind), 409, "coupling_overlap",
            Wrenchwell.Modules.Assets.Contracts.AssetR6Codes.OverlapText(Date(3, 1)), "a second coupling of the same pair overlapping");
        Assert.Equal(HttpStatusCode.Forbidden, (await CoupleAsync(omar.Client, c.T205, tr300, D(3, 5), null, c.TractorKind)).StatusCode);
        await R9Calc.OkAsync(await CouplingsOnAsync(omar.Client, c.Tr220, D(3, 5)), "Omar reads TR-220's couplings");
    }

    [Fact] // FLT-14-AC4: Bravo's administrator and an Alpha administrator limited to Depot South reading and posting TR-220's couplings get the unknown-asset 404 and see no partner tag; a coupling of an Alpha asset with a Bravo asset id is 404
    public async Task FLT14_AC4_GivenOtherOrgOrOutOfSite_WhenReadingOrCoupling_Then404()
    {
        var c = await ComboAsync("14a4");
        await CoupledAsync(c.Hannah.Client, c.Tr220, c.T101, D(3, 1), null, c.TractorKind);
        var bravo = await BravoAsync(fx, "14a4");
        foreach (var (cl, who) in new[] { (bravo.AdminA, "Bravo"), (c.W.X.OutOfSite, "out of site") })
        {
            var unknown = await NotFoundAsync(await CouplingsOnAsync(cl, Guid.CreateVersion7(), D(3, 5)), "unknown asset couplings");
            var read = await NotFoundAsync(await CouplingsOnAsync(cl, c.Tr220, D(3, 5)), who + " reads");
            Assert.Equal(unknown, read);
            Assert.DoesNotContain("T-101", read, StringComparison.Ordinal);
            var unknownPost = await NotFoundAsync(await CoupleAsync(cl, Guid.CreateVersion7(), c.T205, D(3, 5), null, null), "unknown asset coupling");
            Assert.Equal(unknownPost, await NotFoundAsync(await CoupleAsync(cl, c.Tr220, c.T205, D(3, 5), null, null), who + " couples"));
        }

        var cls = await fx.ClassAsync(bravo.Org, "Trailer " + Hex(4));
        var loc = await fx.LocationAsync(bravo.Org, bravo.South, "Bravo yard " + Hex(4));
        var bravoTrailer = await R4Assets.CreateAssetAsync(bravo.AdminA, R4Assets.NewAsset(cls, loc, "Bravo trailer", "BT-1-" + Hex(4).ToUpperInvariant()));
        Assert.Equal(HttpStatusCode.NotFound, (await CoupleAsync(c.Hannah.Client, c.T205, bravoTrailer, D(3, 5), null, null)).StatusCode);
    }

    [Fact] // FLT-14-AC4 NC1/NC2: Omar at Depot North reads the couplings (200); Hannah starts a coupling (201)
    public async Task NC2_FLT14_AC4_GivenInSiteUsers_WhenReadingAndCoupling_ThenServed()
    {
        var c = await ComboAsync("14a4n");
        var omar = await OmarAsync(fx, c.W);
        await CoupledAsync(c.Hannah.Client, c.Tr220, c.T101, D(3, 1), null, c.TractorKind); // NC2
        var (_, units) = await UnitsOnAsync(omar.Client, c.Tr220, D(3, 5)); // NC1
        Assert.Equal(["T-101|false"], units);
    }

    [Fact] // FLT-14-AC5: two supervisors ending the same coupling with endedOn 10 March at once: one succeeds and writes one assets.coupling.ended, the other gets the existing 409; a coupling started with a kind value outside the pack list and the core list is 422
    public async Task FLT14_AC5_GivenConcurrentEndAndForeignKind_WhenSent_ThenOneEnd409And422()
    {
        var c = await ComboAsync("14a5");
        var coupling = await CoupledAsync(c.Hannah.Client, c.Tr220, c.T101, D(3, 1), null, c.TractorKind);
        var rv = await fx.AsAppAsync(c.W.Org, cn => Sql.ScalarAsync<int>(cn, "SELECT row_version FROM app.asset_coupling WHERE id = @c", ("c", coupling)));
        var body = new Dictionary<string, object?> { ["endedOn"] = D(3, 10), ["reason"] = "Trailer dropped at the customer", ["rowVersion"] = rv };
        var both = await Task.WhenAll(
            c.Hannah.Client.PutAsync($"{F13.Assets}/{c.Tr220}/couplings/{coupling}/end", body),
            c.W.Dana.PutAsync($"{F13.Assets}/{c.Tr220}/couplings/{coupling}/end", body));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        // Developer fix after green run 3: the existing concurrency answer of the coupling end is 412 (row version), as built
        Assert.Equal(HttpStatusCode.PreconditionFailed, both.Single(r => !r.IsSuccessStatusCode).StatusCode);
        Assert.Equal(1L, await AuditAsync(fx, c.W.Org, CouplingEnded, coupling));

        var foreignKind = await fx.ListValueAsync(c.W.Org, "Work order type", "corrective");
        await R9Calc.RefusedAsync(await CoupleAsync(c.Hannah.Client, c.T205, c.Dl3, D(3, 12), null, foreignKind), 422, null, null, "a kind value of another list");
    }
}
