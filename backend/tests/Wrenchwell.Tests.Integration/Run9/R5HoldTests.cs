using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R5 PEN-37 (light hold and location impairment; D17, K535, A13), AM-06-AC2 and PEN-31-AC8/AC9 (hold status for the Operator and
/// Driver), red first. Contract: R5Support.cs T1, T8, T10. test_pack and the holds fixture pack are on; the entries' December 2026 runs in
/// February 2027 (R4P.Feb). Synthetic data only.
/// </summary>
public sealed class R5HoldTests(TestDatabase fx)
{
    private sealed record H(R9Calc.Ctx X, Guid Truck, Guid TruckLocation, Guid Brake, Guid Yard, Guid Sprinkler, R2Pack.Person Ivan);

    private async Task<H> SetupAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, "r5h-" + key);
        await HoldsPackAsync(fx, x);
        var brake = await ListValueAsync(fx, x, "Hold reason", BrakeDefect, "Brake defect, certify before use");
        var yard = await ListValueAsync(fx, x, "Hold reason", YardCheck, "Yard check");
        var sprinkler = await ListValueAsync(fx, x, "Hold reason", Sprinkler, "Sprinkler impairment");
        var yardLoc = await fx.LocationAsync(x.Org, x.South, "Truck yard " + Hex(4));
        var truck = await AssetInAsync(fx, x, yardLoc, "TRK-204", "TRK");
        var ivan = await R4P.PersonAsync(fx, x, "Ivan", [x.South], "assets.view", "assets.edit", "assets.approve", "locations.view");
        Now = R4P.Feb(4, 8);
        return new H(x, truck, yardLoc, brake, yard, sprinkler, ivan);
    }

    private async Task<Guid> CertifyAsync(R9Calc.Ctx x, Guid hold, string outcome)
    {
        var eli = await R3Sig.SignerAsync(fx, x, "Eli");
        return R9Calc.Id(await R9Calc.OkAsync(await R3Sig.CertifyAsync(eli.Client,
            R3Sig.CertBody(outcome, "hold", hold, "Brake lines replaced and road tested (QA)", fx.Password, R3Sig.CodeOf(eli))), $"certify the hold {outcome}"));
    }

    private async Task<Guid> RestoredAsync(H h, Guid reason, DateTimeOffset placed, DateTimeOffset restored)
    {
        Now = placed;
        var hold = await HoldAsync(h.X.AdminA, HoldBody("asset", h.Truck, reason, "Driver reported soft pedal"));
        Now = restored;
        await R9Calc.OkAsync(await RestoreAsync(h.X.AdminA, hold), "restore the truck");
        return hold;
    }

    // ============================================================================ AC1, AM-06-AC2

    [Fact] // PEN-37-AC1: a hold on TRK-204 at 08:15 ("Brake defect, certify before use"): downtime stays 0, status in service, no asset_status_event row; the hold shows on the asset detail, its location and the QR landing (scan by short code)
    public async Task PEN37_AC1_GivenHeldVehicle_WhenDowntimeAndStatusRead_ThenNoDowntimeAndHoldVisible()
    {
        var h = await SetupAsync("ac1");
        var events = await StatusEventsAsync(fx, h.X.Org, h.Truck);
        Now = R4P.Feb(4, 8, 15);
        var placed = await R9Calc.OkAsync(await PlaceAsync(h.X.AdminA, HoldBody("asset", h.Truck, h.Brake, "Soft brake pedal")), "place the hold");
        var hold = R9Calc.Id(placed);
        Assert.Equal("active", R9Calc.S(placed, "state"));
        Assert.Equal(1L, await AuditAsync(fx, h.X.Org, HoldPlaced, hold));

        Now = R4P.Feb(28, 12);
        var detail = await R4Assets.DetailAsync(h.X.AdminA, h.Truck);
        Assert.Equal("in_service", (string?)detail["status"]);
        Assert.Equal(0m, (decimal)detail["totalDowntimeHours"]!);
        Assert.Equal(events, await StatusEventsAsync(fx, h.X.Org, h.Truck));
        Assert.Contains(hold, HoldIds(detail));
        Assert.Contains(hold, HoldIds(await R9Calc.OkAsync(await h.X.AdminA.GetAsync($"{ApiV1}/locations/{h.TruckLocation}"), "location detail")));
        var scan = await R9Calc.OkAsync(await ScanAsync(h.X.AdminA, await ShortCodeAsync(h.X.AdminA, h.Truck)), "QR landing");
        Assert.Contains(hold, HoldIds(scan));
        Assert.NotNull(scan["asOf"]); // the PEN-53 cache field (D17)
    }

    [Fact] // AM-06-AC2: with the hold in place the asset reads in service with 0 downtime and no new status event; an out-of-service change on the same asset still opens downtime (the hold is separate)
    public async Task AM06_AC2_GivenHold_WhenOutOfServiceSetAfterwards_ThenOutOfServiceKeepsItsMeaning()
    {
        var h = await SetupAsync("am06");
        Now = R4P.Feb(4, 8, 15);
        await HoldAsync(h.X.AdminA, HoldBody("asset", h.Truck, h.Brake, "Soft brake pedal"));
        var events = await StatusEventsAsync(fx, h.X.Org, h.Truck);
        Assert.Equal("in_service", (string?)(await R4Assets.DetailAsync(h.X.AdminA, h.Truck))["status"]);
        Now = R4P.Feb(5, 10);
        var breakdown = await fx.ListValueAsync(h.X.Org, "Out-of-service reason", "breakdown");
        var oos = await R9Calc.OkAsync(await StatusAsync(h.X.AdminA, h.Truck, new() { ["status"] = "out_of_service", ["reasonValueId"] = breakdown }), "out of service");
        Assert.Equal("out_of_service", (string?)oos["status"]);
        Assert.Equal(events + 1, await StatusEventsAsync(fx, h.X.Org, h.Truck));
        Assert.Single((JsonArray)oos["downtime"]!); // out of service opens its derived downtime interval as before
    }

    // ============================================================================ AC2, AC3, AC8

    [Fact] // PEN-37-AC2: clearance rule on brake_defect and a certification certified for the hold: the inspector's clear on 09:40 clears it in one call, the certification id stored, assets.hold.cleared written (restored audited before)
    public async Task PEN37_AC2_GivenCertifiedHold_WhenCleared_ThenOneStep()
    {
        var h = await SetupAsync("ac2");
        var hold = await RestoredAsync(h, h.Brake, R4P.Feb(4, 8, 15), R4P.Feb(5, 7));
        Assert.Equal("restored_awaiting_signoff", await HoldStateAsync(fx, h.X.Org, hold));
        Assert.Equal(1L, await AuditAsync(fx, h.X.Org, HoldRestored, hold));
        Now = R4P.Feb(5, 9, 30);
        var cert = await CertifyAsync(h.X, hold, "certified");
        Now = R4P.Feb(5, 9, 40);
        await R9Calc.OkAsync(await ClearAsync(h.Ivan.Client, hold, cert), "the inspector clears");
        Assert.Equal("cleared", await HoldStateAsync(fx, h.X.Org, hold));
        Assert.Equal(cert, await fx.AsAppAsync(h.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT clear_certification_id FROM app.hold WHERE id = @h", ("h", hold))));
        Assert.Equal(1L, await AuditAsync(fx, h.X.Org, HoldCleared, hold));
    }

    [Fact] // PEN-37-AC3: without a certification, then with one not_certified, clear is 409 hold_clearance_certification_required and the hold stays restored_awaiting_signoff; the rule allows no override, so an override reason is refused too
    public async Task PEN37_AC3_GivenNoOrFailedCertification_WhenCleared_Then409AndStillAwaiting()
    {
        var h = await SetupAsync("ac3");
        var hold = await RestoredAsync(h, h.Brake, R4P.Feb(4, 8, 15), R4P.Feb(5, 7));
        Now = R4P.Feb(5, 9);
        await R9Calc.RefusedAsync(await ClearAsync(h.Ivan.Client, hold), 409, CertRequired, null, "clear without a certification");
        var failed = await CertifyAsync(h.X, hold, "not_certified");
        Now = R4P.Feb(5, 9, 10);
        await R9Calc.RefusedAsync(await ClearAsync(h.Ivan.Client, hold, failed), 409, CertRequired, null, "clear with not_certified");
        var overridden = await ClearAsync(h.Ivan.Client, hold, null, "Supervisor says it is fine");
        Assert.True((int)overridden.StatusCode is 409 or 422 or 403, $"override with the rule's override off: {(int)overridden.StatusCode}");
        Assert.Equal("restored_awaiting_signoff", await HoldStateAsync(fx, h.X.Org, hold));
        Assert.Equal(0L, await AuditAsync(fx, h.X.Org, HoldCleared, hold));
        Assert.Equal(0L, await AuditAsync(fx, h.X.Org, HoldClearedOverride, hold));
    }

    [Fact] // PEN-37 clear step: a rule that allows an override (yard_check) clears with an override reason (cleared_with_override); a reason with no rule (sprinkler) is cleared by the restore itself (one step); clear needs assets.approve (an edit-only user 403, K535)
    public async Task PEN37_ClearStep_GivenOverrideRuleAndNoRule_WhenRestoredAndCleared_ThenOverrideAuditedAndOneStep()
    {
        var h = await SetupAsync("clr");
        var yard = await RestoredAsync(h, h.Yard, R4P.Feb(4, 8, 15), R4P.Feb(5, 7));
        var editor = await R4P.PersonAsync(fx, h.X, "Ed", [h.X.South], "assets.view", "assets.edit");
        Assert.Equal(HttpStatusCode.Forbidden, (await ClearAsync(editor.Client, yard, null, "Moved within the yard only")).StatusCode);
        await R9Calc.OkAsync(await ClearAsync(h.Ivan.Client, yard, null, "Moved within the yard only"), "override clear");
        Assert.Equal("cleared", await HoldStateAsync(fx, h.X.Org, yard));
        Assert.Equal(1L, await AuditAsync(fx, h.X.Org, HoldClearedOverride, yard));

        var plain = await RestoredAsync(h, h.Sprinkler, R4P.Feb(6, 8), R4P.Feb(6, 9));
        Assert.Equal("cleared", await HoldStateAsync(fx, h.X.Org, plain));
    }

    [Fact] // PEN-37-AC8: two clear calls at the same moment on a certified restored hold: one succeeds, the other 409 hold_already_cleared; one cleared audit row; a cleared hold is frozen (WW001 on an owner-context update)
    public async Task PEN37_AC8_GivenDoubleClick_WhenTwoClears_ThenOneWinsAndFrozen()
    {
        var h = await SetupAsync("ac8");
        var hold = await RestoredAsync(h, h.Brake, R4P.Feb(4, 8, 15), R4P.Feb(5, 7));
        Now = R4P.Feb(5, 9, 30);
        var cert = await CertifyAsync(h.X, hold, "certified");
        Now = R4P.Feb(5, 9, 40);
        var both = await Task.WhenAll(ClearAsync(h.Ivan.Client, hold, cert), ClearAsync(h.Ivan.Client, hold, cert));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(both.Single(r => !r.IsSuccessStatusCode), 409, AlreadyCleared, null, "the second clear");
        Assert.Equal(1L, await AuditAsync(fx, h.X.Org, HoldCleared, hold));
        var ex = await fx.AsAppAsync(h.X.Org, c => R9Calc.TryAsync(c, "UPDATE app.hold SET reason_note = 'changed', row_version = row_version + 1 WHERE id = @h", ("h", hold)));
        Assert.True(ex?.SqlState == "WW001", $"a cleared hold is frozen: {ex?.SqlState} {ex?.MessageText}");
    }

    // ============================================================================ AC4

    [Fact] // PEN-37-AC4: active, restored awaiting since 07:00 and cleared holds: GET /holds?state=restored_awaiting_signoff lists only the middle one with its age (120 minutes at 09:00); the out-of-site user's list never includes it
    public async Task PEN37_AC4_GivenThreeHolds_WhenRestoredFilter_ThenOnlyAwaitingWithAge()
    {
        var h = await SetupAsync("ac4");
        Now = R4P.Feb(4, 8);
        var active = await HoldAsync(h.X.AdminA, HoldBody("asset", h.Truck, h.Brake, "Active hold"));
        var awaiting = await RestoredAsync(h, h.Brake, R4P.Feb(4, 9), R4P.Feb(5, 7));
        var cleared = await RestoredAsync(h, h.Sprinkler, R4P.Feb(4, 10), R4P.Feb(5, 7, 30));
        Now = R4P.Feb(5, 9);
        var list = await R9Calc.ListAsync(h.X.AdminA, $"{Holds}?state=restored_awaiting_signoff&siteId={h.X.South}");
        Assert.Equal(new[] { awaiting }, list.Select(R9Calc.Id).ToArray());
        Assert.Equal(120, (int)list[0]["ageMinutes"]!);
        Assert.DoesNotContain(active, list.Select(R9Calc.Id));
        Assert.DoesNotContain(cleared, list.Select(R9Calc.Id));
        var outside = await h.X.OutOfSite.GetAsync($"{Holds}?state=restored_awaiting_signoff");
        Assert.DoesNotContain(awaiting.ToString(), await TextAsync(outside), StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ AC5

    [Fact] // PEN-37-AC5: a hold marked as downtime 08:00 to 12:00 (marking audited assets.hold.downtime_marked) and an out-of-service interval 10:00 to 14:00: derived downtime is 6 hours, not 8; the only status events are the two out-of-service changes
    public async Task PEN37_AC5_GivenMarkedHoldOverlappingOutOfService_WhenDerived_ThenCountedOnce()
    {
        var h = await SetupAsync("ac5");
        var events = await StatusEventsAsync(fx, h.X.Org, h.Truck);
        Now = R4P.Feb(6, 8);
        var hold = await HoldAsync(h.X.AdminA, HoldBody("asset", h.Truck, h.Sprinkler, "Body shop check"));
        var seen = await GetHoldAsync(h.X.AdminA, hold);
        await R9Calc.OkAsync(await h.X.AdminA.PutAsync($"{Holds}/{hold}", new { countsAsDowntime = true, expectedEndOn = (string?)null, reasonNote = "Body shop check", rowVersion = (int)seen["rowVersion"]! }), "mark as downtime");
        Assert.Equal(1L, await AuditAsync(fx, h.X.Org, HoldDowntimeMarked, hold));
        Now = R4P.Feb(6, 10);
        var breakdown = await fx.ListValueAsync(h.X.Org, "Out-of-service reason", "breakdown");
        await R9Calc.OkAsync(await StatusAsync(h.X.AdminA, h.Truck, new() { ["status"] = "out_of_service", ["reasonValueId"] = breakdown }), "out of service at 10:00");
        Now = R4P.Feb(6, 12);
        await R9Calc.OkAsync(await RestoreAsync(h.X.AdminA, hold), "restore at 12:00 (no rule: cleared)");
        Now = R4P.Feb(6, 14);
        var back = await R9Calc.OkAsync(await StatusAsync(h.X.AdminA, h.Truck, new() { ["status"] = "in_service", ["reasonText"] = "Repaired" }), "back at 14:00");
        Assert.Equal(6m, (decimal)back["totalDowntimeHours"]!);
        Assert.Equal(events + 2, await StatusEventsAsync(fx, h.X.Org, h.Truck));
    }

    // ============================================================================ AC6

    [Fact] // PEN-37-AC6: "Sprinkler impairment" on Warehouse B, east bay (a child location): shown on the bay and on Warehouse B as a child hold, not on an asset sitting in the bay
    public async Task PEN37_AC6_GivenPortionOfBuilding_WhenHeld_ThenOnBayAndParentNotAssets()
    {
        var h = await SetupAsync("ac6");
        var warehouse = await fx.LocationAsync(h.X.Org, h.X.South, "Warehouse B " + Hex(4));
        var bay = await fx.LocationAsync(h.X.Org, warehouse, "East bay " + Hex(4));
        var forklift = await AssetInAsync(fx, h.X, bay, "Forklift 3", "FL");
        Now = R4P.Feb(7, 8);
        var hold = await HoldAsync(h.X.AdminA, HoldBody("location_node", bay, h.Sprinkler, "Riser valve closed for repair"));
        Assert.Contains(hold, HoldIds(await R9Calc.OkAsync(await h.X.AdminA.GetAsync($"{ApiV1}/locations/{bay}"), "bay")));
        var parent = await R9Calc.OkAsync(await h.X.AdminA.GetAsync($"{ApiV1}/locations/{warehouse}"), "warehouse");
        Assert.Contains(hold, HoldIds(parent, "childHolds"));
        Assert.DoesNotContain(hold, HoldIds(parent));
        Assert.DoesNotContain(hold, HoldIds(await R4Assets.DetailAsync(h.X.AdminA, forklift)));
    }

    [Fact] // PEN-37 negatives: an unknown target is 404 hold_target_not_found; a missing reason is 422; an unauthenticated call 401; nothing is stored
    public async Task PEN37_Negative_GivenBadHold_WhenPlaced_ThenRefusedNothingStored()
    {
        var h = await SetupAsync("neg");
        var before = await fx.CountAsync(h.X.Org, "SELECT count(*) FROM app.hold");
        await R9Calc.RefusedAsync(await PlaceAsync(h.X.AdminA, HoldBody("asset", Guid.CreateVersion7(), h.Brake, "x")), 404, HoldTargetNotFound, null, "unknown target");
        var noReason = HoldBody("asset", h.Truck, h.Brake, "x");
        noReason["reasonValueId"] = null;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PlaceAsync(h.X.AdminA, noReason)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(Host(fx)).PostAsync(Holds, HoldBody("asset", h.Truck, h.Brake, "x"))).StatusCode);
        Assert.Equal(before, await fx.CountAsync(h.X.Org, "SELECT count(*) FROM app.hold"));
    }

    // ============================================================================ PEN-31-AC8, AC9

    [Fact] // PEN-31-AC8: the South Operator and Driver opens Truck 14 and scans its QR: the hold status and reason are shown and no cost or rate field appears; an Operator and Driver of another site gets the unknown-id 404
    public async Task PEN31_AC8_GivenOperatorAndDriver_WhenReadingHeldAsset_ThenHoldShownNoCostOtherSite404()
    {
        var h = await SetupAsync("p31-ac8");
        Now = R4P.Feb(1, 9);
        var hold = await HoldAsync(h.X.AdminA, HoldBody("asset", h.Truck, h.Brake, "Soft brake pedal"));
        var opal = await R2Pack.BaselinePersonAsync(fx, h.X, BaselineRoles.OperatorDriver, "Opal", h.X.South);
        var view = await R9Calc.OkAsync(await opal.Client.GetAsync($"{ApiV1}/assets/{h.Truck}"), "operator reads the asset");
        var row = (view["holds"] as JsonArray)?.OfType<JsonObject>().SingleOrDefault(o => R9Calc.Id(o) == hold);
        Assert.True(row is not null, "the hold is on the operator's asset view");
        Assert.Equal(("active", "Brake defect, certify before use"), (R9Calc.S(row, "state"), R9Calc.S(row, "reasonLabel")));
        Assert.Empty(R4bQa.MoneyKeys(view));
        var scan = await R9Calc.OkAsync(await ScanAsync(opal.Client, await ShortCodeAsync(h.X.AdminA, h.Truck)), "operator scans");
        Assert.Contains(hold, HoldIds(scan));
        Assert.Empty(R4bQa.MoneyKeys(scan));

        var raceland = await R4P.SiteAsync(fx, h.X, "Raceland", "RL");
        var rex = await R2Pack.BaselinePersonAsync(fx, h.X, BaselineRoles.OperatorDriver, "Rex", raceland);
        Assert.Equal(await NotFoundAsync(await rex.Client.GetAsync($"{ApiV1}/assets/{Guid.CreateVersion7()}"), "unknown"),
            await NotFoundAsync(await rex.Client.GetAsync($"{ApiV1}/assets/{h.Truck}"), "other-site operator"));
    }

    [Fact] // PEN-31-AC9: the Operator and Driver acknowledges the hold review twice with one client operation id: one acknowledgment row, review_acknowledged once, the second answer equals the first; a service account is 403 person_only
    public async Task PEN31_AC9_GivenOperator_WhenAcknowledgingTwice_ThenOnceAndServiceAccountRefused()
    {
        var h = await SetupAsync("p31-ac9");
        Now = R4P.Feb(1, 9);
        var hold = await HoldAsync(h.X.AdminA, HoldBody("asset", h.Truck, h.Brake, "Soft brake pedal"));
        var opal = await R2Pack.BaselinePersonAsync(fx, h.X, BaselineRoles.OperatorDriver, "Opal", h.X.South);
        var op = Guid.NewGuid().ToString();
        var first = await R9Calc.OkAsync(await R9Calc.OpPostAsync(opal.Client, $"{Holds}/{hold}/acknowledge", new { }, op), "acknowledge");
        var second = await R9Calc.OkAsync(await R9Calc.OpPostAsync(opal.Client, $"{Holds}/{hold}/acknowledge", new { }, op), "acknowledge again (same operation id)");
        Assert.Equal(R9Calc.Id(first), R9Calc.Id(second));
        Assert.Equal(1L, await fx.CountAsync(h.X.Org, "SELECT count(*) FROM app.hold_acknowledgment WHERE hold_id = @h", ("h", hold)));
        Assert.Equal(1L, await AuditNamingAsync(fx, h.X.Org, HoldAcknowledged, hold));

        var key = await R4P.MachineKeyAsync(h.X, "assets.view");
        Assert.True(key is not null, "a service account key with assets.view (set-up)");
        var res = await R4P.Machine(fx, key!).PostAsync($"{Holds}/{hold}/acknowledge", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden && body.Contains(PersonOnly, StringComparison.Ordinal), $"service account: {(int)res.StatusCode} {body}");
        Assert.Equal(1L, await fx.CountAsync(h.X.Org, "SELECT count(*) FROM app.hold_acknowledgment WHERE hold_id = @h", ("h", hold)));
    }
}
