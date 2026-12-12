using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R1, FLT-17 (red first, a foundation item): leaving the carrier's control (contract 13; Q7, Q9). The existing POST
/// /assets/{id}/dispose runs the class disposal guards (open_hold, open_out_of_service, open_regulated_clock) and answers 409 disposal_blocked
/// with the blockers; a clock or an out-of-service episode takes a recorded decision (POST /assets/{id}/disposal-decisions, new table
/// app.asset_disposal_decision, M212); a hold never does (422 decision_not_allowed: it clears only by its own path). QA reading of AC1 "after
/// the certification record lifts the hold": the hold reason of these tests has no clearance rule, so the hold's restore lifts it (the R1
/// guard reads only whether a hold is active; the DVIR certification path is R2). Dispose needs assets.edit and fleet.approve (contract 12)
/// and a person (a non-person is 403 regulated_action_person_only, contract 4).
/// </summary>
public sealed class FleetR1Flt17Tests(TestDatabase fx)
{
    // QA fix after green run 1: disposal dates are real site-local dates (RealDay): the service checks them against the business date of the database clock, not the scenario clock
    private async Task<(W W, R2Pack.Person Hannah)> DepotAsync(string key, DateTimeOffset? at = null)
    {
        var w = await WorldAsync(fx, key, at ?? At(5, 1, 9), alsoSouth: true);
        return (w, await HannahAsync(fx, w));
    }

    [Fact] // FLT-17-AC1: T-101 held since 2 May for a DVIR defect: on 8 May Hannah's dispose (date 8 May, Sold) is 409 disposal_blocked listing {kind hold, label "DVIR defect awaiting certification, held since 2 May", acceptsDecision false}; the asset stays active with no disposal date and assets.disposal.blocked is written; after the hold is lifted on 9 May the same request on 10 May succeeds
    public async Task FLT17_AC1_GivenOpenHold_WhenDisposed_ThenBlockedUntilLifted()
    {
        var (w, hannah) = await DepotAsync("17a1");
        var t101 = await VehicleAsync(fx, w, "T-101");
        Now = At(5, 2, 9);
        var hold = await HoldOnAsync(fx, w, t101);
        var sold = await ReasonAsync(fx, w, "sold");

        Now = At(5, 8, 10);
        var blockers = await BlockersAsync(await DisposeAsync(hannah.Client, w.Dana, t101, RealDay(-2), sold), "dispose with an open hold");
        var b = Assert.Single(blockers);
        Assert.Equal("hold", R9Calc.S(b, "kind"));
        Assert.Equal(hold, R9Calc.G(b, "id"));
        Assert.Equal("false", R9Calc.S(b, "acceptsDecision")?.ToLowerInvariant());
        Assert.Contains("DVIR defect awaiting certification", R9Calc.S(b, "label") ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("held since " + D(5, 2), R9Calc.S(b, "label") ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("in_service", await AssetColumnAsync(fx, w.Org, t101, "status"));
        Assert.Equal(string.Empty, await AssetColumnAsync(fx, w.Org, t101, "disposal_date"));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, DisposalBlockedEvent, t101));

        Now = At(5, 9, 9);
        await LiftAsync(w.Dana, hold);
        Now = At(5, 10, 9);
        await R9Calc.OkAsync(await DisposeAsync(hannah.Client, w.Dana, t101, RealDay(0), sold), "dispose after the hold is lifted");
        Assert.Equal("disposed", await AssetColumnAsync(fx, w.Org, t101, "status"));
        Assert.Equal(RealDay(0), await AssetColumnAsync(fx, w.Org, t101, "disposal_date"));
    }

    [Fact] // FLT-17-AC2: T-102 disposed on 10 May with Lease returned (pack list) and "Returned to lessor": asset.disposed carries reasonCode lease_returned, the anchor (disposal date) is 10 May, nothing is deleted; a future date, a missing reason and a core retirement reason are each 422
    public async Task FLT17_AC2_GivenNoBlockers_WhenDisposedWithPackReason_ThenAnchoredAndNothingDeleted()
    {
        var (w, hannah) = await DepotAsync("17a2");
        var t102 = await VehicleAsync(fx, w, "T-102");
        var t103 = await VehicleAsync(fx, w, "T-103");
        Now = At(5, 3, 9);
        var hold = await HoldOnAsync(fx, w, t102);
        await LiftAsync(w.Dana, hold); // a past hold: history that must survive the disposal
        Now = At(5, 10, 9);
        async Task<string> CountsAsync() => string.Join("|", await Task.WhenAll(
            fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset WHERE id = @a", ("a", t102)),
            fx.CountAsync(w.Org, "SELECT count(*) FROM app.hold WHERE target_id = @a", ("a", t102)),
            fx.CountAsync(w.Org, "SELECT count(*) FROM app.attribute_value_history WHERE subject_id = @a", ("a", t102)),
            fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset_tag_history WHERE asset_id = @a", ("a", t102)),
            fx.CountAsync(w.Org, "SELECT count(*) FROM app.meter WHERE asset_id = @a", ("a", t102))));
        var before = await CountsAsync();

        var leaseReturned = await ReasonAsync(fx, w, "lease_returned");
        await R9Calc.OkAsync(await DisposeAsync(hannah.Client, w.Dana, t102, RealDay(0), leaseReturned, "Returned to lessor"), "dispose T-102");
        Assert.Contains("lease_returned", await AuditTextAsync(fx, w.Org, AssetDisposed, t102), StringComparison.Ordinal);
        Assert.Equal(RealDay(0), await AssetColumnAsync(fx, w.Org, t102, "disposal_date"));
        Assert.Equal(before, await CountsAsync());
        await R9Calc.OkAsync(await w.Dana.GetAsync($"{F13.Assets}/{t102}"), "the disposed vehicle is still readable");
        await R9Calc.OkAsync(await w.Dana.GetAsync($"{Holds}/{hold}"), "its hold history is still readable");

        await R9Calc.RefusedAsync(await DisposeAsync(hannah.Client, w.Dana, t103, RealDay(30), leaseReturned), 422, null, null, "a future disposal date");
        await R9Calc.RefusedAsync(await DisposeAsync(hannah.Client, w.Dana, t103, RealDay(0), null), 422, null, "Choose a reason for disposal.", "a missing reason");
        var core = await fx.ListValueAsync(w.Org, "Retirement reason", "end_of_life");
        await R9Calc.RefusedAsync(await DisposeAsync(hannah.Client, w.Dana, t103, RealDay(0), core), 422, null, null, "a core retirement reason");
        Assert.Equal("in_service", await AssetColumnAsync(fx, w.Org, t103, "status"));
    }

    [Fact] // FLT-17-AC3: T-103 with an open regulated clock and an open hold: the hold decision is 422 decision_not_allowed; the clock decision writes assets.disposal.decision_recorded; disposal stays blocked by the hold; once the hold is lifted disposal succeeds, the clock ends and the decision row is immutable
    public async Task FLT17_AC3_GivenClockAndHold_WhenDecisionsAndDispose_ThenClockDecisionOnlyAndHoldBlocks()
    {
        var (w, hannah) = await DepotAsync("17a3");
        var t103 = await VehicleAsync(fx, w, "T-103");
        var clock = await RegulatedClockAsync(fx, w, t103);
        Now = At(5, 2, 9);
        var hold = await HoldOnAsync(fx, w, t103);
        var sold = await ReasonAsync(fx, w, "sold");
        Now = At(5, 8, 10);

        var first = await BlockersAsync(await DisposeAsync(hannah.Client, w.Dana, t103, RealDay(-2), sold), "dispose with a clock and a hold");
        var clockBlocker = Assert.Single(first, x => R9Calc.S(x, "kind") == "clock");
        Assert.Equal("true", R9Calc.S(clockBlocker, "acceptsDecision")?.ToLowerInvariant());
        Assert.Single(first, x => R9Calc.S(x, "kind") == "hold");

        await R9Calc.RefusedAsync(await DecideAsync(hannah.Client, t103, "hold", hold, "Vehicle sold; the hold goes with it"), 422, DecisionNotAllowed, null, "a decision for a hold");
        var decision = R9Calc.Id(await R12Rec.CreatedAsync(await DecideAsync(hannah.Client, t103, "clock", R9Calc.G(clockBlocker, "id") ?? clock,
            "Vehicle sold; periodic report no longer owed"), "the clock decision"));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, DecisionRecorded, t103));

        var still = await BlockersAsync(await DisposeAsync(hannah.Client, w.Dana, t103, RealDay(-2), sold), "dispose with the hold still open");
        Assert.Equal("hold", R9Calc.S(Assert.Single(still), "kind"));

        await LiftAsync(w.Dana, hold);
        await R9Calc.OkAsync(await DisposeAsync(hannah.Client, w.Dana, t103, RealDay(-2), sold), "dispose once the hold is lifted");
        // QA fix after green run 4: a deadline clock ends as deadline_status closed with the decision's reason (its state stays not_started)
        Assert.Equal("closed", await ClockStateAsync(fx, w.Org, clock));
        Assert.Equal("Vehicle sold; periodic report no longer owed|true", await ClockCloseAsync(fx, w.Org, clock));
        Assert.Contains(decision.ToString(), await AuditTextAsync(fx, w.Org, AssetDisposed, t103), StringComparison.OrdinalIgnoreCase);
        var ex = await fx.AsAppAsync(w.Org, c => R9Calc.TryAsync(c, "UPDATE app.asset_disposal_decision SET reason = 'Changed after the fact by QA' WHERE id = @d", ("d", decision)));
        Assert.True(ex is not null, "the decision row is immutable (no UPDATE for ww_app, tg_reject_update)");
    }

    [Fact] // FLT-17-AC4: transferring T-104 (open hold) from Depot North to Depot South completes and runs no guard (no disposal row or event); Luis (assets.edit, no fleet.approve) disposing T-105 is 403; an API key with both verbs disposing T-105 is 403 regulated_action_person_only with one assets.protectedfield.refused row, T-105 unchanged
    public async Task FLT17_AC4_GivenTransferAndMissingVerbAndKey_WhenDisposing_ThenNoGuardAnd403s()
    {
        var (w, _) = await DepotAsync("17a4");
        var t104 = await VehicleAsync(fx, w, "T-104");
        var t105 = await VehicleAsync(fx, w, "T-105");
        Now = At(5, 2, 9);
        await HoldOnAsync(fx, w, t104);
        var reason = await fx.ListValueAsync(w.Org, "Transfer reason", "relocation");
        var southYard = await YardAsync(fx, w, w.South);
        var t = await R12Rec.CreatedAsync(await w.Dana.PostAsync($"{F13.V1}/transfers", new { assetId = t104, toLocationId = southYard, reasonValueId = reason, childrenFollow = false }), "request the transfer");
        // QA fix after green run 4: the transfer create answer carries no rowVersion; the approve takes the version of the transfer detail
        var requested = await R9Calc.OkAsync(await w.Dana.GetAsync($"{F13.V1}/transfers/{R9Calc.Id(t)}"), "the requested transfer");
        var approved = await R9Calc.OkAsync(await w.X.AdminB.PostAsync($"{F13.V1}/transfers/{R9Calc.Id(t)}/approve", new { rowVersion = (int?)requested["rowVersion"] ?? 1 }), "approve");
        await R9Calc.OkAsync(await w.X.AdminB.PostAsync($"{F13.V1}/transfers/{R9Calc.Id(t)}/complete", new { rowVersion = (int)approved["rowVersion"]! }), "complete");
        Assert.Equal(southYard.ToString(), await AssetColumnAsync(fx, w.Org, t104, "location_id"));
        Assert.Equal(0L, await AuditNamingAsync(fx, w.Org, DisposalBlockedEvent, t104));
        Assert.Equal(0L, await AuditNamingAsync(fx, w.Org, AssetDisposed, t104));
        Assert.Equal(0L, await DecisionRowsAsync(fx, w.Org, t104));

        var sold = await ReasonAsync(fx, w, "sold");
        Now = At(5, 8, 10);
        var luis = await LuisAsync(fx, w);
        Assert.Equal(HttpStatusCode.Forbidden, (await DisposeAsync(luis.Client, w.Dana, t105, RealDay(-2), sold)).StatusCode);

        // Developer fix after green run 5: a service account cannot hold an approve scope (person-only verbs, as built); the person-only refusal
        // of the dispose comes before the class verb check, so the key holds assets.view and assets.edit
        var key = await KeyClientAsync(fx, w, "assets.view", "assets.edit");
        var res = await KeySendAsync(key, HttpMethod.Post, $"{F13.Assets}/{t105}/dispose", DisposeBody(RealDay(-2), sold, await R4Assets.RowVersionAsync(w.Dana, t105)));
        await R9Calc.RefusedAsync(res, 403, ActionPersonOnly, null, "the key disposes");
        Assert.Equal(1L, await RefusalsAsync(fx, w.Org, t105, KeyKinds));
        Assert.Equal("in_service", await AssetColumnAsync(fx, w.Org, t105, "status"));
        Assert.Equal(string.Empty, await AssetColumnAsync(fx, w.Org, t105, "disposal_date"));
    }

    [Fact] // FLT-17-AC5: Bravo's administrator and an Alpha user whose fleet.approve is at Depot South only posting dispose and a decision for T-101 get the unknown-asset 404 and no decision or audit row exists
    public async Task FLT17_AC5_GivenOtherOrgOrOutOfSite_WhenDisposingOrDeciding_Then404NothingWritten()
    {
        var (w, _) = await DepotAsync("17a5");
        var t101 = await VehicleAsync(fx, w, "T-101");
        var clock = await RegulatedClockAsync(fx, w, t101);
        var sold = await ReasonAsync(fx, w, "sold");
        var bravo = await BravoAsync(fx, "17a5");
        var southApprover = await R4P.PersonAsync(fx, w.X, "Sam", [w.South], "assets.view", "assets.edit", "fleet.view", "fleet.approve");
        var rv = await R4Assets.RowVersionAsync(w.Dana, t101);
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (southApprover.Client, "Depot South approver") })
        {
            var unknownDispose = await NotFoundAsync(await c.PostAsync($"{F13.Assets}/{Guid.CreateVersion7()}/dispose", DisposeBody(RealDay(0), sold, rv)), "dispose an unknown asset");
            Assert.Equal(unknownDispose, await NotFoundAsync(await c.PostAsync($"{F13.Assets}/{t101}/dispose", DisposeBody(RealDay(0), sold, rv)), who + " disposes T-101"));
            var unknownDecide = await NotFoundAsync(await DecideAsync(c, Guid.CreateVersion7(), "clock", clock, "Vehicle sold; periodic report no longer owed"), "decide on an unknown asset");
            Assert.Equal(unknownDecide, await NotFoundAsync(await DecideAsync(c, t101, "clock", clock, "Vehicle sold; periodic report no longer owed"), who + " decides for T-101"));
        }

        Assert.Equal(0L, await DecisionRowsAsync(fx, w.Org, t101));
        Assert.Equal(0L, await AuditNamingAsync(fx, w.Org, DecisionRecorded, t101));
        Assert.Equal(0L, await AuditNamingAsync(fx, w.Org, DisposalBlockedEvent, t101));
        Assert.Equal("in_service", await AssetColumnAsync(fx, w.Org, t101, "status"));
    }

    [Fact] // FLT-17-AC5 NC1/NC2: Hannah records a decision for her own vehicle's clock (201) and lists the decisions (200, the decision listed)
    public async Task NC2_FLT17_AC5_GivenHannah_WhenDecidingAndListing_ThenServed()
    {
        var (w, hannah) = await DepotAsync("17a5n");
        var t101 = await VehicleAsync(fx, w, "T-101");
        var clock = await RegulatedClockAsync(fx, w, t101);
        var decision = R9Calc.Id(await R12Rec.CreatedAsync(await DecideAsync(hannah.Client, t101, "clock", clock, "Vehicle sold; periodic report no longer owed"), "NC2: Hannah decides"));
        var list = await R9Calc.ListAsync(hannah.Client, DecisionsPath(t101));
        Assert.Contains(list, d => R9Calc.Id(d) == decision); // NC1
    }

    [Fact] // FLT-17-AC6: two disposers send the same dispose of T-106 while a hold is placed at the same moment: the asset row lock serializes them: at most one dispose succeeds, never with the hold also placed, the rest are refused (409 or the hold refusal), never a server error
    public async Task FLT17_AC6_GivenConcurrentDisposalsAndHold_WhenRun_ThenSerializedByRowLock()
    {
        var (w, hannah) = await DepotAsync("17a6");
        var t106 = await VehicleAsync(fx, w, "T-106");
        var sold = await ReasonAsync(fx, w, "sold");
        var reason = await DefectReasonAsync(fx, w);
        var rv = await R4Assets.RowVersionAsync(w.Dana, t106);
        Now = At(5, 8, 10);
        var results = await Task.WhenAll(
            hannah.Client.PostAsync($"{F13.Assets}/{t106}/dispose", DisposeBody(RealDay(-2), sold, rv)),
            w.Dana.PostAsync($"{F13.Assets}/{t106}/dispose", DisposeBody(RealDay(-2), sold, rv)),
            R5.PlaceAsync(w.X.AdminB, R5.HoldBody("asset", t106, reason, "Defect reported at the same moment")));
        Assert.All(results, r => Assert.True((int)r.StatusCode < 500, $"never a server error: {(int)r.StatusCode}"));
        var disposed = results.Take(2).Count(r => r.IsSuccessStatusCode);
        Assert.True(disposed <= 1, "at most one dispose succeeds");
        Assert.False(disposed == 1 && results[2].IsSuccessStatusCode && await fx.CountAsync(w.Org, "SELECT count(*) FROM app.hold WHERE target_id = @a AND state = 'active'", ("a", t106)) > 0
            && await AssetColumnAsync(fx, w.Org, t106, "status") == "disposed", "a disposed vehicle never carries an active hold placed at the same moment");
        Assert.All(results.Take(2).Where(r => !r.IsSuccessStatusCode), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
    }

    [Fact] // FLT-17-AC6 rollback: with asset.disposed refused at the database the dispose fails and nothing changes: no disposal date or reason, the clock keeps running, the decision recorded before stays the only one, no disposal audit row
    public async Task FLT17_AC6_GivenFailingWriter_WhenDisposed_ThenDateReasonClockEndRolledBack()
    {
        var (w, hannah) = await DepotAsync("17a6r");
        var t107 = await VehicleAsync(fx, w, "T-107");
        var clock = await RegulatedClockAsync(fx, w, t107);
        Now = At(5, 8, 10);
        await R12Rec.CreatedAsync(await DecideAsync(hannah.Client, t107, "clock", clock, "Vehicle sold; periodic report no longer owed"), "the clock decision");
        var sold = await ReasonAsync(fx, w, "sold");
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, AssetDisposed, () => DisposeAsync(hannah.Client, w.Dana, t107, RealDay(-2), sold));
        Assert.False(res.IsSuccessStatusCode, $"the dispose fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal("in_service", await AssetColumnAsync(fx, w.Org, t107, "status"));
        Assert.Equal(string.Empty, await AssetColumnAsync(fx, w.Org, t107, "disposal_date"));
        Assert.Equal(string.Empty, await AssetColumnAsync(fx, w.Org, t107, "retirement_reason_id"));
        Assert.NotEqual("closed", await ClockStateAsync(fx, w.Org, clock)); // QA fix after green run 4: the end of a deadline clock is deadline_status closed
        Assert.Equal(1L, await DecisionRowsAsync(fx, w.Org, t107));
        Assert.Equal(0L, await AuditNamingAsync(fx, w.Org, AssetDisposed, t107));
    }
}
