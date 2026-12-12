using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3, FLT-21 (red first): vehicle file retention with two clocks (contract 4, FL6, FL36, F1203): two policy slots (clock_slot 1 and 2)
/// with the class filter applies_to_class_code vehicle on the core type work_order, slot 1 the order's own closed date + 12 months, slot 2
/// asset.disposed (relation work_order.asset) + 6 months, the longest applies; a missing anchor waits unstamped ("no end date", never
/// eligible). The anchored pass is extended to core tables; one stamp per (record, slot) in rules.retention_anchor_stamp (seam P6). Closing
/// and disposal dates are set by set-up SQL (the disposal date is checked against the database clock; never asserted). The stamp event is
/// records.retentionstamp.anchored (contract 2); the loader event of a policy on a core type is records.retentionpolicy.core_policy_added (a
/// platform job record, R12Pack L3).
/// </summary>
public sealed class FleetR3Flt21Tests(TestDatabase fx)
{
    private sealed record Rw(Pi P, Guid Wo);

    /// <summary>WO-2027-0388 on TRK-101 closed 10 March 15:00 Chicago; the pass on 11 March stamps slot 1.</summary>
    private async Task<Rw> RetentionWorldAsync(string key, bool pass = true)
    {
        var p = await InspectionWorldAsync(fx, key, At(3, 1, 8));
        var wo = await OrderAsync(fx, p.W, p.Trk101, await TypeAsync(fx, p.Org, "corrective"), "WO-2027-0388 Air leak repair");
        await ClosedAtAsync(fx, wo, At(3, 10, 15));
        if (pass) await PassAsync(p.Dana, At(3, 11, 6));
        return new Rw(p, wo);
    }

    [Fact] // FLT-21-AC1: closed 10 March, disposed 15 September of Y+1: slot 1 ends 10 March Y+1, slot 2 ends 15 March Y+2, the effective end is the later; while in service the record shows no end date and is never eligible
    public async Task FLT21_AC1_GivenClosedOrderAndLaterDisposal_WhenPassRuns_ThenLaterClockApplies()
    {
        var r = await RetentionWorldAsync("21a1");
        var inService = await WoRetentionAsync(r.P.Dana, r.Wo);
        Assert.Null(RetainUntil(inService));
        Assert.Contains("1|" + R5.Iso(Date(3, 10, 1)), Slots(inService));
        Assert.DoesNotContain(Slots(inService), s => s.StartsWith("2|2", StringComparison.Ordinal));

        await DisposedOnAsync(fx, r.P.Trk101, Date(9, 15, 1));
        await PassAsync(r.P.Dana, At(9, 16, 6, yearOffset: 1));
        var view = await WoRetentionAsync(r.P.Dana, r.Wo);
        Assert.Equal(["1|" + R5.Iso(Date(3, 10, 1)), "2|" + R5.Iso(Date(3, 15, 2))], Slots(view));
        Assert.Equal(R5.Iso(Date(3, 15, 2)), RetainUntil(view));
        Assert.NotEqual("eligible_kept", R9Calc.S(view, "status"));
    }

    [Fact] // Run 15 R6 triage (QA, red first, F1692): the slot read applies the class filter: with the shipped HVAC content loaded (its work_order slot 1 policy is 36 months for class refrigerant_appliance only), a vehicle's order still shows slot 1 ending 12 months after its close (seen as the order-dependent FLT21_AC1/AC2 failures of the R6 regression)
    public async Task FLT21_R6_GivenOtherClassSlotPolicyLoaded_WhenVehicleOrderRetentionRead_ThenOnlyVehicleClassPolicyEndsSlot()
    {
        await Wrenchwell.Tests.Integration.Run14.R14.LoadShippedAsync(fx);
        var r = await RetentionWorldAsync("21r6");
        var view = await WoRetentionAsync(r.P.Dana, r.Wo);
        Assert.Contains("1|" + R5.Iso(Date(3, 10, 1)), Slots(view));
        Assert.DoesNotContain("1|" + R5.Iso(Date(3, 10, 3)), Slots(view));
    }

    [Fact] // FLT-21-AC2: disposal on 1 June of Y: the record clock wins (10 March Y+1, slot 2 would end 1 December Y); TRK-102 disposed 31 August Y+1 with an order closed 1 February Y ends 28 February Y+2 (month-end clamp)
    public async Task FLT21_AC2_GivenEarlyDisposalAndMonthEnd_WhenPassRuns_ThenRecordClockWinsAndClamped()
    {
        var r = await RetentionWorldAsync("21a2", pass: false);
        var trk102 = await VehicleAsync(fx, r.P.W, "TRK-102");
        var wo2 = await OrderAsync(fx, r.P.W, trk102, await TypeAsync(fx, r.P.Org, "corrective"), "WO-2027-0120 Mirror bracket");
        await ClosedAtAsync(fx, wo2, At(2, 1, 15));
        await DisposedOnAsync(fx, r.P.Trk101, Date(6, 1));
        await DisposedOnAsync(fx, trk102, Date(8, 31, 1));
        await PassAsync(r.P.Dana, At(9, 2, 6, yearOffset: 1));

        var first = await WoRetentionAsync(r.P.Dana, r.Wo);
        Assert.Equal(["1|" + R5.Iso(Date(3, 10, 1)), "2|" + R5.Iso(Date(12, 1))], Slots(first));
        Assert.Equal(R5.Iso(Date(3, 10, 1)), RetainUntil(first));
        var second = await WoRetentionAsync(r.P.Dana, wo2);
        var clamped = R5.Iso(new DateOnly(R5.Y + 1, 8, 31).AddMonths(6)); // 28 or 29 February of Y+2 (DateOnly.AddMonths clamps)
        Assert.Equal(["1|" + R5.Iso(Date(2, 1, 1)), "2|" + clamped], Slots(second));
        Assert.Equal(clamped, RetainUntil(second));
    }

    [Fact] // FLT-21-AC3: the shipped retention_policies item for work_order (slot 2 on work_order.asset, class vehicle) is accepted and records.retentionpolicy.core_policy_added is written; a pump's order is not stamped by it; a slot 2 with no relation is refused anchor_relation_required
    public async Task FLT21_AC3_GivenCoreTypePolicy_WhenLoadedAndPassRuns_ThenAcceptedScopedAndRelationRequired()
    {
        var r = await RetentionWorldAsync("21a3", pass: false);
        var rows = await PolicyRowsAsync(fx, r.P.Org, "work_order");
        Assert.Contains(rows, x => x.Split('|')[0] == "pack_default" && x.Split('|')[3] == "1" && x.Split('|')[4] == ClassCode);
        Assert.Contains(rows, x => x.Split('|')[0] == "pack_default" && x.Split('|')[3] == "2" && x.Split('|')[4] == ClassCode);
        Assert.True(await JobsAsync(fx, CorePolicyAdded, "work_order") >= 1, "the loader wrote records.retentionpolicy.core_policy_added for work_order");

        var pump = await R2Pack.AssetAsync(fx, r.P.X, r.P.North, "Coolant pump", "PMP-3");
        var pumpWo = await OrderAsync(fx, r.P.W, pump, await TypeAsync(fx, r.P.Org, "corrective"), "Pump seal");
        await ClosedAtAsync(fx, pumpWo, At(3, 10, 15));
        await PassAsync(r.P.Dana, At(3, 11, 6));
        Assert.Empty(await SlotStampsAsync(fx, r.P.Org, pumpWo));
        Assert.NotEmpty(await SlotStampsAsync(fx, r.P.Org, r.Wo)); // control: the vehicle's order is stamped

        var code = NewCode();
        var o = await CopyAsync(code, "1.0.3", ["retention_policies"], root =>
        {
            var item = Items(root, "retention_policies").FirstOrDefault(i => ((string?)i["record_type"] ?? (string?)i["record_type_code"]) == "work_order"
                && ((int?)i["clock_slot"] ?? 1) == 2);
            Assert.True(item is not null, "the shipped file carries a slot 2 retention_policies item for work_order");
            foreach (var k in item!.Select(p => p.Key).Where(k => k.Contains("relation", StringComparison.Ordinal)).ToList()) item.Remove(k);
        });
        Assert.True(o.Outcome == PackFileOutcome.Refused, "a slot 2 policy with no relation is refused: " + R12Pack.Show(o));
        Assert.Contains(AnchorRelationRequired, R12Pack.Show(o), StringComparison.Ordinal);
    }

    [Fact] // FLT-21-AC4 (negative): ww_app cannot delete the order, a purge policy for work_order is refused (the type cannot be purged), and a legal hold keeps the record after its end date
    public async Task FLT21_AC4_GivenStampedOrder_WhenDeletedPurgedAndHeld_ThenRefusedAndKept()
    {
        var r = await RetentionWorldAsync("21a4");
        await DisposedOnAsync(fx, r.P.Trk101, Date(9, 15, 1));
        await PassAsync(r.P.Dana, At(9, 16, 6, yearOffset: 1));
        var err = await fx.AsAppAsync(r.P.Org, c => R9Calc.TryAsync(c, "DELETE FROM app.work_order WHERE id = @w", ("w", r.Wo)));
        Assert.True(err is not null, "the delete is refused");
        Assert.Equal(1L, await fx.CountAsync(r.P.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", r.Wo)));
        var purge = await PurgePolicyAsync(r.P.Dana, await fx.RecordTypeIdAsync(r.P.Org, "work_order"));
        Assert.False(Ok(purge), "no purge policy for work_order");
        Assert.Contains("cannot be purged", await purge.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        await R9Calc.OkAsync(await HoldRecordAsync(r.P.Dana, r.Wo), "legal hold on the vehicle's order");
        await PassAsync(r.P.Dana, At(3, 16, 6, yearOffset: 2));
        var view = await WoRetentionAsync(r.P.Dana, r.Wo);
        Assert.True((bool?)view["legalHold"] == true, "the hold keeps the record after 15 March Y+2: " + view.ToJsonString());
        Assert.Equal(1L, await fx.CountAsync(r.P.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", r.Wo)));
    }

    [Fact] // FLT-21-AC5: Bravo's administrator and an Alpha user outside the order's site reading the effective retention of WO-2027-0388 get the unknown-id 404 body
    public async Task FLT21_AC5_GivenOtherOrgOrOutOfSite_WhenRetentionRead_Then404()
    {
        var r = await RetentionWorldAsync("21a5");
        var bravo = await F2.BravoFleetAsync(fx, r.P.W, "21a5");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (r.P.X.OutOfSite, "out of site") })
            await SameNotFoundAsync(() => c.GetAsync(WoRetentionPath(Guid.CreateVersion7())), () => c.GetAsync(WoRetentionPath(r.Wo)), who + " retention");
    }

    [Fact] // FLT-21-AC5 negative controls: NC1 the Alpha administrator reads slot 1 and slot 2; NC2 the Alpha administrator places a hold (200)
    public async Task FLT21_AC5_NC_GivenAlphaAdministrator_WhenReadAndHold_ThenServed()
    {
        var r = await RetentionWorldAsync("21a5n");
        await DisposedOnAsync(fx, r.P.Trk101, Date(9, 15, 1));
        await PassAsync(r.P.Dana, At(9, 16, 6, yearOffset: 1));
        Assert.Equal(2, Slots(await WoRetentionAsync(r.P.Dana, r.Wo)).Count); // NC1
        await R9Calc.OkAsync(await HoldRecordAsync(r.P.Dana, r.Wo), "NC2: hold");
    }

    [Fact] // FLT-21-AC6: the rerun writes no second stamp and no second audit row; the disposal then stamps slot 2 once with records.retentionstamp.anchored from the same transaction; a forced audit failure leaves no stamp
    public async Task FLT21_AC6_GivenStampedSlot1_WhenRerunAndDisposed_ThenIdempotentAndAtomic()
    {
        var r = await RetentionWorldAsync("21a6");
        Assert.Equal(["1|closed|" + R5.Iso(Date(3, 10))], await SlotStampsAsync(fx, r.P.Org, r.Wo));
        var audits = await AuditAboutAsync(fx, r.P.Org, StampAnchored, r.Wo);
        Assert.Equal(1L, audits);
        await PassAsync(r.P.Dana, At(3, 12, 6));
        Assert.Single(await SlotStampsAsync(fx, r.P.Org, r.Wo));
        Assert.Equal(1L, await AuditAboutAsync(fx, r.P.Org, StampAnchored, r.Wo));

        await DisposedOnAsync(fx, r.P.Trk101, Date(9, 15, 1));
        await WithAuditRefusedAsync(fx, r.P.Org, StampAnchored, async () =>
        {
            Now = At(9, 16, 6, yearOffset: 1);
            await r.P.Dana.PostAsync(R2Pack.EligibilityRun, null);
            return 0;
        });
        Assert.Single(await SlotStampsAsync(fx, r.P.Org, r.Wo)); // the slot 2 stamp rolled back with its audit row
        await PassAsync(r.P.Dana, At(9, 16, 7, yearOffset: 1));
        await PassAsync(r.P.Dana, At(9, 17, 6, yearOffset: 1));
        var stamps = await SlotStampsAsync(fx, r.P.Org, r.Wo);
        Assert.Equal(2, stamps.Count);
        Assert.StartsWith("2|", stamps[1], StringComparison.Ordinal);
        Assert.EndsWith(R5.Iso(Date(9, 15, 1)), stamps[1], StringComparison.Ordinal);
        Assert.Equal(2L, await AuditAboutAsync(fx, r.P.Org, StampAnchored, r.Wo));
    }
}
