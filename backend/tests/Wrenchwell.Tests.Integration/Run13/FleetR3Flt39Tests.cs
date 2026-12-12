using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3, FLT-39 (red first): failed components and valid through (contract 9, FL16): the signing transaction opens the corrective work
/// order (setting per_report: one order, a step per failed component) before the lock with records.periodic.failure_orders_created; a
/// follow-up is a new report (report_kind follow_up) linked role follow_up_of, listing only component keys of the root set (422
/// component_not_in_original); the derivation earliest_component_plus_months takes the latest result per component across the linked set
/// and derives valid through = earliest passing date + 12 months only when all pass; the original is never edited; GET /assets/{id}/validity
/// shows not_passed while the latest set has a failed component (seam P8).
/// </summary>
public sealed class FleetR3Flt39Tests(TestDatabase fx)
{
    private sealed record Fw(Pi P, Guid Pm, Guid Original);

    /// <summary>TRK-101's report dated 2 March with Service brakes, Steering, Tires (fail) and Lighting, signed by Luis.</summary>
    private async Task<Fw> FailedWorldAsync(string key, (string, string)[]? components = null)
    {
        var p = await InspectionWorldAsync(fx, key);
        var pm = await PeriodicPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        var original = await SignedReportAsync(fx, p, Date(3, 2), components ?? TiresFail);
        return new Fw(p, pm, original);
    }

    [Fact] // FLT-39-AC1: signing the report with Tires failed: no derived validity row, "annual inspection: not passed" on the asset, one work order with a step Tires (per_report), records.periodic.failure_orders_created, and the PM not completed
    public async Task FLT39_AC1_GivenFailedComponent_WhenSigned_ThenNotPassedOrderAndNoCompletion()
    {
        var f = await FailedWorldAsync("39a1");
        Assert.Empty(await ValidityRowsAsync(fx, f.P.Org, f.P.Trk101, Report));
        Assert.Contains("not_passed", (await ValidityViewAsync(f.P.Dana, f.P.Trk101)).ToJsonString(), StringComparison.Ordinal);
        var wo = Assert.Single(await OrdersOfAsync(fx, f.P.Org, f.Original));
        Assert.Contains("Tires", await StepLabelsAsync(fx, f.P.Org, wo));
        Assert.Equal(1L, await AuditAboutAsync(fx, f.P.Org, FailureOrders, f.Original));
        Assert.Equal(0L, await CompletedCyclesAsync(fx, f.P.Org, f.Pm, f.P.Trk101));
    }

    [Fact] // FLT-39-AC2: a signed follow-up dated 20 March with Tires pass: valid through 2 March Y+1 (earliest passing date, not 20 March), assets.validity.derived, the PM completes with performed date 2 March, the original unchanged
    public async Task FLT39_AC2_GivenPassingFollowUp_WhenSigned_ThenValidThroughFromEarliestDate()
    {
        var f = await FailedWorldAsync("39a2");
        var follow = await FollowUpAsync(fx, f.P, f.Original, Date(3, 20), [("Tires", "pass")]);
        await SignOkAsync(fx, f.P.Luis, follow);
        Assert.Equal([R5.Iso(Date(3, 2, 1))], await CurrentValidityAsync(fx, f.P.Org, f.P.Trk101, Report));
        Assert.True(await AuditAboutAsync(fx, f.P.Org, ValidityDerived, f.P.Trk101) >= 1, "assets.validity.derived");
        Assert.Equal(R5.Iso(Date(3, 2)), (await InstanceOkAsync(fx, f.P.Org, f.Pm, f.P.Trk101)).LastCompletion);
        Assert.Contains("Tires|fail", await ComponentRowsAsync(fx, f.P.Org, f.Original));
        Assert.True(await AuditAboutAsync(fx, f.P.Org, FollowupLinked, follow) >= 1, "records.periodic.followup_linked");
    }

    [Fact] // FLT-39-AC3: a follow-up of 25 March where Tires fails again keeps not_passed with no row; a second follow-up of 2 April where Tires passes completes the set: valid through 2 March Y+1
    public async Task FLT39_AC3_GivenChainOfFollowUps_WhenEachSigned_ThenNotPassedThenValid()
    {
        var f = await FailedWorldAsync("39a3");
        var first = await FollowUpAsync(fx, f.P, f.Original, Date(3, 25), [("Tires", "fail")], title: "PIR-0001-F1");
        await SignOkAsync(fx, f.P.Luis, first);
        Assert.Empty(await CurrentValidityAsync(fx, f.P.Org, f.P.Trk101, Report));
        Assert.Contains("not_passed", (await ValidityViewAsync(f.P.Dana, f.P.Trk101)).ToJsonString(), StringComparison.Ordinal);
        var second = await FollowUpAsync(fx, f.P, first, Date(4, 2), [("Tires", "pass")], title: "PIR-0001-F2");
        await SignOkAsync(fx, f.P.Luis, second);
        Assert.Equal([R5.Iso(Date(3, 2, 1))], await CurrentValidityAsync(fx, f.P.Org, f.P.Trk101, Report));
        Assert.DoesNotContain("not_passed", (await ValidityViewAsync(f.P.Dana, f.P.Trk101)).ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // FLT-39-AC4 (negative): editing the original's Tires result is refused (sealed); a follow-up listing Wipers (not in the original) is refused 422 component_not_in_original
    public async Task FLT39_AC4_GivenOriginalAndUnknownComponent_WhenEditedAndSaved_ThenRefused()
    {
        var f = await FailedWorldAsync("39a4");
        await RefusedAnyAsync(await ComponentAsync(f.P.Luis.Client, f.Original, "Tires", "pass"), 409, LockedCodes, "edit the original's Tires result");
        var follow = await ReportAsync(f.P.Luis.Client, f.P.North, f.P.Trk101, ReportFields(f.P.Luis.Id, Date(3, 20), f.P.Trk101, reportKind: "follow_up"), "PIR-0001-F1");
        await R12Rec.CreatedAsync(await LinkFollowUpAsync(f.P.Luis.Client, follow, f.Original), "link the follow-up");
        await RefusedAsync(await ComponentAsync(f.P.Luis.Client, follow, "Wipers", "pass"), 422, ComponentNotInOriginal, "a follow-up names Wipers");
        Assert.Empty(await ComponentRowsAsync(fx, f.P.Org, follow));
    }

    [Fact] // FLT-39-AC5 (concurrency): two follow-ups for different failed components signed at the same moment derive from the committed set: one current row, valid through 2 March Y+1, at most one superseded
    public async Task FLT39_AC5_GivenConcurrentFollowUps_WhenBothCommit_ThenOneCurrentRow()
    {
        var f = await FailedWorldAsync("39a5", [("Service brakes", "pass"), ("Steering", "pass"), ("Tires", "fail"), ("Lighting", "fail")]);
        var tires = await FollowUpAsync(fx, f.P, f.Original, Date(3, 20), [("Tires", "pass")], title: "PIR-F-TIRES");
        var lights = await FollowUpAsync(fx, f.P, f.Original, Date(3, 20), [("Lighting", "pass")], title: "PIR-F-LIGHTS");
        // Developer fix after green run 3: one ApiClient's headers are not safe for two requests at once (the operation id header); the second
        // signature runs in a second session of Luis (the Run 12 SAF18_AC7 pattern)
        var second = await R3Sig.SignInAgainAsync(fx, f.P.X, f.P.Luis);
        var both = await Task.WhenAll(SignAsync(fx, f.P.Luis, tires), R3Sig.SignAsync(fx, f.P.Luis, lights, 1, client: second));
        Assert.All(both, r => Assert.True(Ok(r), $"each follow-up signs: {(int)r.StatusCode}"));
        var rows = await ValidityRowsAsync(fx, f.P.Org, f.P.Trk101, Report);
        Assert.Equal([R5.Iso(Date(3, 2, 1))], await CurrentValidityAsync(fx, f.P.Org, f.P.Trk101, Report));
        Assert.True(rows.Count(r => r.Split('|')[1] == "superseded") <= 1, "at most one superseded row: " + string.Join(", ", rows));
    }

    [Fact] // FLT-39-AC6: Bravo and an Alpha user outside Depot North reading the validity of TRK-101 and linking a follow-up to the original get the unknown-id 404 bodies
    public async Task FLT39_AC6_GivenOtherOrgOrOutOfSite_WhenValidityAndLink_Then404()
    {
        var f = await FailedWorldAsync("39a6");
        var follow = await ReportAsync(f.P.Luis.Client, f.P.North, f.P.Trk101, ReportFields(f.P.Luis.Id, Date(3, 20), f.P.Trk101, reportKind: "follow_up"), "PIR-0001-F1");
        var bravo = await F2.BravoFleetAsync(fx, f.P.W, "39a6");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (f.P.X.OutOfSite, "out of site") })
        {
            await SameNotFoundAsync(() => c.GetAsync(ValidityPath(Guid.CreateVersion7())), () => c.GetAsync(ValidityPath(f.P.Trk101)), who + " validity");
            await SameNotFoundAsync(() => LinkFollowUpAsync(c, Guid.CreateVersion7(), f.Original), () => LinkFollowUpAsync(c, follow, f.Original), who + " link");
        }
    }

    [Fact] // FLT-39-AC6 negative controls: NC1 an Alpha user reads validity 2 March Y+1 after the set passes; NC2 the Alpha inspector signs a follow-up (200)
    public async Task FLT39_AC6_NC_GivenAlpha_WhenFollowUpSignedAndValidityRead_ThenServed()
    {
        var f = await FailedWorldAsync("39a6n");
        var follow = await FollowUpAsync(fx, f.P, f.Original, Date(3, 20), [("Tires", "pass")]);
        await SignOkAsync(fx, f.P.Luis, follow, what: "NC2");
        Assert.Contains(R5.Iso(Date(3, 2, 1)), (await ValidityViewAsync(f.P.Dana, f.P.Trk101)).ToJsonString(), StringComparison.Ordinal); // NC1
    }

    [Fact] // FLT-39-AC7: with the audit writer failing during signing no signature, lock or work order exists; on success the failure-orders and followup-linked events are written with their changes
    public async Task FLT39_AC7_GivenAuditFailure_WhenFailedReportSigned_ThenNothingThenEvents()
    {
        var p = await InspectionWorldAsync(fx, "39a7");
        await MoveAsync(fx, p.W, At(3, 2, 14));
        var rec = await ReportAsync(p.Luis.Client, p.North, p.Trk101, ReportFields(p.Luis.Id, Date(3, 2), p.Trk101));
        await ComponentsAsync(p.Luis.Client, rec, TiresFail);
        var res = await WithAuditRefusedAsync(fx, p.Org, FailureOrders, () => SignAsync(fx, p.Luis, rec));
        Assert.False(Ok(res), "the signature fails with the audit writer");
        Assert.Equal(0L, await SignaturesAsync(fx, p.Org, rec));
        Assert.Equal("open|false|false", await RecordStateAsync(fx, p.Org, rec));
        Assert.Empty(await OrdersOfAsync(fx, p.Org, rec));

        await SignOkAsync(fx, p.Luis, rec);
        Assert.Equal(1L, await AuditAboutAsync(fx, p.Org, FailureOrders, rec));
        var follow = await FollowUpAsync(fx, p, rec, Date(3, 20), [("Tires", "pass")]);
        Assert.Equal(1L, await AuditAboutAsync(fx, p.Org, FollowupLinked, follow));
    }
}
