using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R2, REF-13 (red first, NET-NEW): the seasonal_variance_check v1 series run stored for a seasonal removal (state recorded) and for an
/// addition requested as seasonal_variance (pass or check_failed); the effective code handed to the leak-rate run (leak_service with
/// reason_code_requested seasonal_variance on a failed or unavailable check, refrigerant.transaction.season_downgraded), the 12-month edge,
/// consumption, reversal of the removal, replay x5, the appliance lock and isolation. The transaction row keeps the requested code.
/// </summary>
public sealed class RefrigerantR2Ref13Tests(TestDatabase fx)
{
    private static readonly DateOnly R0 = D(300);

    private static async Task<Guid> RemovalAsync(LW l, DateOnly d, string lb = "10.0000", Guid? appliance = null) =>
        TxId(await AddOkAsync(l, d, lb, "seasonal_removal", "Season change, charge pulled for winter", appliance: appliance, direction: "recover"));

    private static async Task<Guid> SeasonalAsync(LW l, DateOnly d, string lb, bool? confirmed = true, Guid? appliance = null) =>
        TxId(await AddOkAsync(l, d, lb, "seasonal_variance", "Charge returned for the cooling season", appliance: appliance, confirmed: confirmed));

    [Fact] // REF-13-AC1: 10 lb removed, 12 lb added: check_failed / exceeds_removed (margin -2.0000), row keeps seasonal_variance, the leak run uses leak_service with reason_code_requested; 9 lb on a second appliance passes (margin 1.0000) and its leak run is not_required; season_downgraded once
    public async Task REF13_AC1_GivenTenRemoved_WhenTwelveAndNineAdded_ThenFailAndPass()
    {
        var l = await LeakWorldAsync(fx, "13a1");
        var b = await LeakApplianceAsync(fx, l.W, "WALKIN-5 circuit 1");
        var rem = await RemovalAsync(l, R0);
        await RemovalAsync(l, R0, appliance: b);
        Assert.Equal("recorded", (await OneCurrentAsync(fx, l.Org, l.A, rem, SeasonalCalc))[2]);
        var twelve = await SeasonalAsync(l, R0.AddDays(120), "12.0000");
        var nine = await SeasonalAsync(l, R0.AddDays(120), "9.0000", appliance: b);

        var failed = await OneCurrentAsync(fx, l.Org, l.A, twelve, SeasonalCalc);
        Assert.Equal(["check_failed", "exceeds_removed"], failed[2..4]);
        Assert.Equal("-2.0000", R9Calc.S(await ResultsAsync(fx, l.Org, Guid.Parse(failed[8])), "margin_pounds"));
        Assert.Equal("seasonal_variance", await TxColumnAsync(fx, l.Org, twelve, "reason_code"));
        var leak = await OneCurrentAsync(fx, l.Org, l.A, twelve, Annualized);
        Assert.Equal(["leak_service", "seasonal_variance"], leak[9..11]);
        Assert.NotEqual("not_required", leak[2]);

        var pass = await OneCurrentAsync(fx, l.Org, b, nine, SeasonalCalc);
        Assert.Equal("pass", pass[2]);
        Assert.Equal("1.0000", R9Calc.S(await ResultsAsync(fx, l.Org, Guid.Parse(pass[8])), "margin_pounds"));
        Assert.Equal(["not_required", "exempt_reason"], (await OneCurrentAsync(fx, l.Org, b, nine, Annualized))[2..4]);
        Assert.Equal(1L, await AuditAsync(fx, l.Org, SeasonDowngraded));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, SeasonDowngraded, twelve));
    }

    [Fact] // REF-13-AC2: a removal on R0: an addition on the day before the anniversary passes, one on the anniversary is check_failed / outside_period; both entries saved
    public async Task REF13_AC2_GivenTwelveMonthEdge_WhenAdded_ThenAnniversaryOutside()
    {
        var l = await LeakWorldAsync(fx, "13a2");
        var b = await LeakApplianceAsync(fx, l.W, "WALKIN-6 circuit 1");
        var d0 = D(60);
        await RemovalAsync(l, d0);
        await RemovalAsync(l, d0, appliance: b);
        var inside = await SeasonalAsync(l, d0.AddMonths(12).AddDays(-1), "5.0000");
        var edge = await SeasonalAsync(l, d0.AddMonths(12), "5.0000", appliance: b);
        Assert.Equal("pass", (await OneCurrentAsync(fx, l.Org, l.A, inside, SeasonalCalc))[2]);
        Assert.Equal(["check_failed", "outside_period"], (await OneCurrentAsync(fx, l.Org, b, edge, SeasonalCalc))[2..4]);
        Assert.Equal(2L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Equal(2L, await TxCountAsync(fx, l.Org, b));
    }

    [Fact] // REF-13-AC3: after a passed 6 lb, 5 lb fails exceeds_removed (available 4.0000) and 3 lb without the confirmation fails season_change_not_confirmed; both saved as leak service
    public async Task REF13_AC3_GivenConsumedRemovalAndNoConfirmation_WhenAdded_ThenBothFail()
    {
        var l = await LeakWorldAsync(fx, "13a3");
        await RemovalAsync(l, R0);
        var six = await SeasonalAsync(l, R0.AddDays(70), "6.0000");
        Assert.Equal("pass", (await OneCurrentAsync(fx, l.Org, l.A, six, SeasonalCalc))[2]);
        var five = await SeasonalAsync(l, R0.AddDays(92), "5.0000");
        var three = await SeasonalAsync(l, R0.AddDays(93), "3.0000", confirmed: false);
        var f5 = await OneCurrentAsync(fx, l.Org, l.A, five, SeasonalCalc);
        Assert.Equal(["check_failed", "exceeds_removed"], f5[2..4]);
        Assert.Equal("4.0000", R9Calc.S(await ResultsAsync(fx, l.Org, Guid.Parse(f5[8])), "available_pounds"));
        Assert.Equal(["check_failed", "season_change_not_confirmed"], (await OneCurrentAsync(fx, l.Org, l.A, three, SeasonalCalc))[2..4]);
        foreach (var tx in new[] { five, three }) Assert.Equal("leak_service", (await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized))[9]);
    }

    [Fact] // REF-13-AC4: reversing the removal: a new seasonal 1 lb is no_prior_removal; after the recompute job the earlier passed run is superseded by check_failed (old run kept); the earlier row is not edited
    public async Task REF13_AC4_GivenRemovalReversed_WhenRecomputed_ThenRestatedAndRowUnchanged()
    {
        var l = await LeakWorldAsync(fx, "13a4");
        var rem = await RemovalAsync(l, R0);
        var nine = await SeasonalAsync(l, R0.AddDays(30), "9.0000");
        var passRun = (await OneCurrentAsync(fx, l.Org, l.A, nine, SeasonalCalc))[8];
        Now = T(R0.AddDays(40), 9);
        Is(await ReverseAsync(l.Dana, rem, "Entered on the wrong appliance"), HttpStatusCode.Created, "reverse the removal");
        var one = await SeasonalAsync(l, R0.AddDays(41), "1.0000");
        Assert.Equal(["check_failed", "no_prior_removal"], (await OneCurrentAsync(fx, l.Org, l.A, one, SeasonalCalc))[2..4]);
        await RecomputeAsync(l.Org);
        var restated = await OneCurrentAsync(fx, l.Org, l.A, nine, SeasonalCalc);
        Assert.Equal("check_failed", restated[2]);
        Assert.NotEqual(passRun, restated[8]);
        Assert.Contains(await RunsAsync(fx, l.Org, l.A), r => Cells(r)[8] == passRun && Cells(r)[6] == "false");
        Assert.Equal("seasonal_variance", await TxColumnAsync(fx, l.Org, nine, "reason_code"));
    }

    [Fact] // REF-13-AC5: with refrigerant.seasonal still a draft the row saves, its leak run carries leak_service and season_downgraded names check_unavailable, no seasonal run; an import actor's post is refused with no seasonal run
    public async Task REF13_AC5_GivenSeasonalSetDraftAndImportActor_WhenAdded_ThenDowngradedAndRefused()
    {
        var l = await LeakWorldAsync(fx, "13a5", approve: [SetCode("84_106", Comfort, "annualizing")]);
        var tx = await SeasonalAsync(l, D(40), "4.0000");
        Assert.Empty(await CurrentAsync(fx, l.Org, l.A, tx, SeasonalCalc));
        Assert.Equal("leak_service", (await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized))[9]);
        Assert.Contains("check_unavailable", await AuditTextAsync(fx, l.Org, SeasonDowngraded, tx), StringComparison.Ordinal);
        var import = await R12Rec.InvokeAsync(l.Org, ActorKind.SystemJob, Guid.CreateVersion7(), "import_batch", "RefrigerantTransactionService", "PostAsync",
            AddBody(l.A, l.Type, "4.0000", T(D(41)), "seasonal_variance", "Charge returned for the cooling season", confirmed: true));
        Assert.True(Is403(import), "the import actor's post is refused: " + R12Rec.Show(import));
        Assert.Equal(1L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.calc_run WHERE calculation_name = @c", ("c", SeasonalCalc)));
    }

    [Fact] // REF-13-AC6: one key five times gives one row and one seasonal run; two seasonal additions of 6 lb racing against one 10 lb removal: one pass, the other exceeds_removed (the lock serializes them); Bravo gets the unknown-id 404
    public async Task REF13_AC6_GivenReplayRaceAndBravo_WhenAdded_ThenOneSerializedAnd404()
    {
        var l = await LeakWorldAsync(fx, "13a6");
        await RemovalAsync(l, R0);
        var op = Guid.NewGuid().ToString();
        var body = AddBody(l.A, l.Type, "2.0000", T(R0.AddDays(20)), "seasonal_variance", "Charge returned for the cooling season", confirmed: true);
        var first = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body, op), "K3"));
        for (var i = 0; i < 4; i++) Is(await PostAsync(l.Dana, body, op), HttpStatusCode.OK, "a K3 replay");
        Assert.Single(await CurrentAsync(fx, l.Org, l.A, first, SeasonalCalc));
        Assert.Equal(2L, await TxCountAsync(fx, l.Org, l.A));

        var tomas = await TomasAsync(fx, l.W);
        Now = T(R0.AddDays(30), 10, 5);
        var race = await Task.WhenAll(
            PostAsync(l.Dana, AddBody(l.A, l.Type, "6.0000", T(R0.AddDays(30)), "seasonal_variance", "Charge returned for the cooling season", confirmed: true)),
            PostAsync(tomas.Client, AddBody(l.A, l.Type, "6.0000", T(R0.AddDays(30), 10, 1), "seasonal_variance", "Charge returned for the cooling season", confirmed: true)));
        Assert.All(race, r => Is(r, HttpStatusCode.Created, "a racing seasonal post"));
        await RecomputeAsync(l.Org); // QA fix after r2_int1: the racing posts commit in either order; the later-occurring run is restated by the recompute job (PEN-09)
        var states = new List<string>();
        foreach (var r in race) states.Add((await OneCurrentAsync(fx, l.Org, l.A, TxId(await R9Calc.OkAsync(r, "race")), SeasonalCalc))[2]);
        Assert.Equal(["check_failed", "pass"], states.OrderBy(s => s, StringComparer.Ordinal).ToArray());

        var bravo = await BravoAsync(fx, "13a6");
        await SameNotFoundAsync(() => PostAsync(bravo.AdminA, AddBody(Guid.CreateVersion7(), l.Type, "1.0000", T(R0.AddDays(30)), "seasonal_variance", "Season", confirmed: true)),
            () => PostAsync(bravo.AdminA, AddBody(l.A, l.Type, "1.0000", T(R0.AddDays(30)), "seasonal_variance", "Season", confirmed: true)), "Bravo posts");
        Assert.Equal(4L, await TxCountAsync(fx, l.Org, l.A));
    }

    [Fact] // REF-13-AC6 NC1: Dana's seasonal addition on her own appliance is 201
    public async Task NC1_REF13_AC6_GivenOwnAppliance_WhenSeasonalPosted_ThenCreated()
    {
        var l = await LeakWorldAsync(fx, "13a6n");
        await RemovalAsync(l, R0);
        Is(await PostAtAsync(l.Dana, AddBody(l.A, l.Type, "2.0000", T(R0.AddDays(5)), "seasonal_variance", "Charge returned", confirmed: true)), HttpStatusCode.Created, "NC1");
    }

    [Fact] // RS audit: with refrigerant.transaction.season_downgraded refused, the downgraded post rolls back whole (no row, no run)
    public async Task REF13_AC1_GivenFailingDowngradeAudit_WhenPosted_ThenRolledBack()
    {
        var l = await LeakWorldAsync(fx, "13fa");
        var res = await R9Calc.WithAuditRefusedAsync(fx, l.Org, SeasonDowngraded,
            () => PostAtAsync(l.Dana, AddBody(l.A, l.Type, "3.0000", T(D(40)), "seasonal_variance", "Charge returned", confirmed: true)));
        Assert.False(res.IsSuccessStatusCode, $"the downgraded post fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Equal(0L, await RunCountAsync(fx, l.Org, l.A));
    }
}
