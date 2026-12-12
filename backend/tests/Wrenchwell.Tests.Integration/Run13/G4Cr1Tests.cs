using System.Net;

using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run13.F4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 Gate 4, Developer self-review round 1 (code review of 4c78dc0c, 5 findings; red first). Synthetic data only. Set-ups are copied from
/// FleetR5Flt60Tests / G4CsSuppOfflineTests (CR1-1), G4CsIntegrityTests.CS13_6 (CR1-2, CR1-4), FleetR3Flt42Tests.FLT42_AC1 (CR1-3) and
/// G4CsIntegrityTests.CS13_4 (CR1-5).
/// CR1-1  FleetDriverService: the offline verdict and the bounds checks judge one instant, the capture (clientCapturedAt, else occurredAt).
/// CR1-2  FleetR4RecordRules: an order corrected from V1 to V2 leaves V1 out of service (no automatic return; a person returns it) and writes
///        records.oosorder.vehicle_moved naming both vehicles.
/// CR1-3  CloseoutOutOfService: verify-and-close (and remote verify, self-certify) carry the warn-mode overdueRegulatedReason.
/// CR1-4  PackRecordVehicles.CorrectedToAsync filters in SQL; a vehicle correction stored with an upper-case uuid still counts on the vehicle.
/// CR1-5  BadgePinCheck: runs only in an open unit of work; parallel wrong PINs whose units stay open after the check are all counted.
/// </summary>
public sealed class G4Cr1Tests(TestDatabase fx)
{
    private const string VehicleMoved = "records.oosorder.vehicle_moved";

    // ============================================================================ CR1-1

    private async Task<F2.Dv> DvirAsync(string key)
    {
        var d = await F2.DvirWorldAsync(fx, "cr1-1" + key);
        await F5.SetStalenessAsync(d.Dana, 60);
        return d;
    }

    [Fact] // CR1-1 (red): clientCapturedAt 14:10, occurredAt three days earlier, holdCheckAsOf 13:10, a hold placed 13:30 and lifted 13:40 (between the check and the capture): flagged, one offline_flagged row, and that row's captured_at is the capture 14:10 (today the verdict judges occurredAt)
    public async Task CR1_1_GivenCaptureAfterOccurred_WhenReplayed_ThenVerdictJudgesCapture()
    {
        var d = await DvirAsync("a");
        var captured = At(3, 2, 14, 10);
        await F2.MoveAsync(fx, d.W, At(3, 2, 13, 30));
        var hold = await HoldOnAsync(fx, d.W, d.T114);
        await F2.MoveAsync(fx, d.W, At(3, 2, 13, 40));
        await LiftAsync(d.Dana, hold);
        await F2.MoveAsync(fx, d.W, At(3, 2, 14, 30));
        var body = F5.OfflineDvir(d.T114, captured, At(3, 2, 13, 10), [F2.TireBulge], d.Jamal.Pin, b =>
        {
            b["occurredAt"] = Iso(captured.AddDays(-3));
            b["lateReason"] = "No signal at the yard";
        });
        var id = F2.IdOf(await F2.PostedAsync(d.Jamal.Client, body, "replay with an earlier occurredAt"));
        Assert.Equal("true", (await F5.OfflineRowAsync(fx, d.Org, id)).Split('|')[0]);
        Assert.Equal(1L, await F2.AuditAboutAsync(fx, d.Org, F5.OfflineFlagged, id));
        var capturedAt = await fx.AsAppAsync(d.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT new_value->>'captured_at' FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", F5.OfflineFlagged), ("e", id)));
        Assert.Equal(captured, DateTimeOffset.Parse(capturedAt, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact] // CR1-1 (red): staleness 60; clientCapturedAt 14:10 with holdCheckAsOf 12:30 (100 minutes stale at the capture) but occurredAt 13:00 (30 minutes): flagged stale_hold_cache (today judged at occurredAt: not flagged)
    public async Task CR1_1_GivenStaleAtCaptureOnly_WhenReplayed_ThenFlaggedStale()
    {
        var d = await DvirAsync("b");
        await F2.MoveAsync(fx, d.W, At(3, 2, 14, 30));
        var body = F5.OfflineDvir(d.T114, At(3, 2, 14, 10), At(3, 2, 12, 30), null, d.Jamal.Pin, b =>
        {
            b["occurredAt"] = Iso(At(3, 2, 13));
            b["lateReason"] = "No signal at the yard";
        });
        var id = F2.IdOf(await F2.PostedAsync(d.Jamal.Client, body, "replay stale at the capture"));
        Assert.Equal("true", (await F5.OfflineRowAsync(fx, d.Org, id)).Split('|')[0]);
        Assert.Contains("stale_hold_cache", await F2.PayloadAsync(fx, d.Org, F5.OfflineFlagged, id), StringComparison.Ordinal);
    }

    [Fact] // CR1-1 control (F1294 kept): no clientCapturedAt and no holdCheckAsOf is a web entry: not flagged, no offline_flagged row
    public async Task CR1_1_NC_GivenWebEntry_WhenPosted_ThenNotFlagged()
    {
        var d = await DvirAsync("nc");
        await F2.MoveAsync(fx, d.W, At(3, 2, 14, 30));
        var id = F2.IdOf(await F2.PostedAsync(d.Jamal.Client, F2.DvirBody(d.T114, At(3, 2, 14, 20), null, d.Jamal.Pin), "web entry"));
        Assert.Equal("false", (await F5.OfflineRowAsync(fx, d.Org, id)).Split('|')[0]);
        Assert.Equal(0L, await F2.AuditAboutAsync(fx, d.Org, F5.OfflineFlagged, id));
    }

    // ============================================================================ CR1-2 and CR1-4

    private sealed record Mw(Pi P, R2Pack.Person Gina, Guid T114, Guid T115, Guid Order);

    private async Task<Mw> MovedWorldAsync(string key, Func<Guid, string>? asText = null)
    {
        var p = await R4WorldAsync(fx, "cr1" + key);
        var gina = await GinaAsync(fx, p.W);
        var t114 = await F2.TruckAsync(fx, p.W, "T-114");
        var t115 = await F2.TruckAsync(fx, p.W, "T-115", company: "AF-115");
        await MoveAsync(fx, p.W, At(3, 10, 8, 15));
        var order = await RecordAsync(gina.Client, OosOrder, p.North, "OOS-CR1" + key, OrderFields(t114, At(3, 10, 8, 15)), t114);
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, p.Org, t114));
        await R9Calc.OkAsync(await F5.AddendumAsync(gina.Client, order, F5.VehicleField, (asText ?? (g => g.ToString()))(t115), "Officer wrote the wrong unit number"),
            "vehicle corrected to T-115");
        return new Mw(p, gina, t114, t115, order);
    }

    private Task<R2Pack.Person> PatAsync(Pi p) =>
        R4P.PersonAsync(fx, p.X, "Pat", [p.North], "assets.view", "assets.edit", "assets.administer", "work_orders.view", "work_orders.override");

    [Fact] // CR1-2 (red; ruling F1295, fail safe): order on T-114 corrected to T-115: T-115 out of service under the order; T-114 stays out of service (no automatic return), records.oosorder.vehicle_moved names both; no open order names T-114 any more, yet a plain status-route return of T-114 is still refused 409 signoff_required (the WOM-47 sign-off is never loosened); T-115 is refused 409 official_order_open while the order is open
    public async Task CR1_2_GivenOrderCorrectedToAnotherVehicle_WhenMoved_ThenFirstStaysOutAuditedAndSignoffStillRequired()
    {
        var m = await MovedWorldAsync("2");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, m.P.Org, m.T115));
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, m.P.Org, m.T114));
        Assert.Equal(1L, await F2.AuditAboutAsync(fx, m.P.Org, VehicleMoved, m.Order));
        var payload = await F2.PayloadAsync(fx, m.P.Org, VehicleMoved, m.Order);
        Assert.Contains(m.T114.ToString(), payload, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(m.T115.ToString(), payload, StringComparison.OrdinalIgnoreCase);

        await MoveAsync(fx, m.P.W, At(3, 11, 9));
        var pat = await PatAsync(m.P);
        // the order gate runs first on the status route: signoff_required (not official_order_open) shows no open order names T-114 any more
        await RefusedAsync(await ReturnAsync(pat.Client, m.T114, "T-114 was named on the order by mistake; checked in the yard"), 409, SignoffRequired, "T-114 still needs its sign-off");
        Assert.Equal(0L, await F2.AuditAboutAsync(fx, m.P.Org, ReturnRefusedOrder, m.T114));
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, m.P.Org, m.T114));
        await RefusedAsync(await ReturnAsync(pat.Client, m.T115, "Shop lead approves"), 409, OfficialOrderOpen, "T-115 is under the order");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, m.P.Org, m.T115));
    }

    [Fact] // CR1-2 / F1295 item 3 (red): order on T-114 corrected to T-115, then a repair entry with its corrective work order on T-115; the work order completes, the repair completes and the order is signed (closed): T-115 returns through that repair work order's "Return to service" with its sign-off (today 409 not_out_of_service: the repair link is matched on the order's asset_id, T-114)
    public async Task CR1_2_GivenCorrectedOrderCleared_WhenRepairWorkOrderReturnsSecondVehicle_ThenInService()
    {
        var m = await MovedWorldAsync("2b");
        var entry = R9Calc.Id(await R12Rec.CreatedAsync(await R12Rec.EntryAsync(m.Gina.Client, m.Order, R12Rec.EntryBody("required_repair",
            new Dictionary<string, object?> { ["description"] = Chamber })), "repair entry"));
        var made = await R12Rec.CreatedAsync(await R9Calc.OpPostAsync(m.Gina.Client, CorrectivePath(m.Order), new Dictionary<string, object?>
        {
            ["title"] = Chamber, ["description"] = "Repair required by the out-of-service order (CR1)", ["priorityId"] = await fx.ListValueAsync(m.P.Org, "Work order priority", "routine"),
            ["assetId"] = m.T115, ["dueOn"] = null, ["entryId"] = entry,
        }), "work order of the repair on T-115");
        var wo = R9Calc.G(made, "workOrderId") ?? R9Calc.Id(made);
        await MoveAsync(fx, m.P.W, At(3, 12, 10));
        await F2.OrderStatusAsync(fx, wo, "completed");
        await R9Calc.OkAsync(await CompleteRepairAsync(m.Gina.Client, m.Order, entry), "complete the repair");
        await R9Calc.OkAsync(await SignSlotAsync(fx, m.Gina, m.Order), "Gina signs the order cleared");
        await R6aQa.OkOrCreatedAsync(await R6aQa.ReturnToServiceAsync(m.P.Dana, wo, m.T115), "T-115 returned with the sign-off on the repair work order");
        Assert.Equal("in_service", await AssetStatusAsync(fx, m.P.Org, m.T115));
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, m.P.Org, m.T114)); // F1295: the vehicle first named stays out (fails safe)
    }

    [Fact] // CR1-4: the vehicle correction is sent with the uuid in upper case: the order still counts on T-115 (its return refused 409 official_order_open) and no longer on T-114
    public async Task CR1_4_GivenUpperCaseVehicleCorrection_WhenReturned_ThenOrderCountsOnCorrectedVehicle()
    {
        var m = await MovedWorldAsync("4", g => g.ToString().ToUpperInvariant());
        Assert.Contains(m.T115.ToString().ToUpperInvariant(), string.Join("\n", await F5.AddendumRowsAsync(fx, m.P.Org, m.Order)), StringComparison.Ordinal);
        await MoveAsync(fx, m.P.W, At(3, 11, 9));
        var pat = await PatAsync(m.P);
        await RefusedAsync(await ReturnAsync(pat.Client, m.T115, "Shop lead approves"), 409, OfficialOrderOpen, "T-115 is under the order (upper-case correction)");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, m.P.Org, m.T115));
        // F1295: T-114 is no longer held by the order (signoff_required, not official_order_open) and keeps its sign-off
        await RefusedAsync(await ReturnAsync(pat.Client, m.T114, "T-114 was named on the order by mistake; checked in the yard"), 409, SignoffRequired, "T-114 is no longer held by the order");
    }

    // ============================================================================ CR1-3

    private const string OverdueReason = "Inspection booked 2027-12-22 at Pelican Truck Repair";

    private static async Task<HttpResponseMessage> VerifyWithReasonAsync(ApiClient c, Guid wo, string? reason)
    {
        var rv = await R3bQa.RvAsync(c, wo);
        return await c.PostAsync($"{WorkOrders}/{wo}/verify", new Dictionary<string, object?> { ["signature"] = R6aQa.Sig("Verified"), ["rowVersion"] = rv, ["overdueRegulatedReason"] = reason });
    }

    [Fact] // CR1-3 (red): warn mode, TRK-101's periodic PM 5 days overdue, out of service on a work order; the return at the closeout without a reason is 409 overdue_regulated_reason_required; with overdueRegulatedReason it closes, TRK-101 is in service, assets.returntoservice.warned keeps the reason and the supervisor notice is sent (today these routes take no reason: always 409). TRK-101 is low risk here, so the completion self-certifies and carries the reason
    public Task CR1_3_GivenWarnModeOverdue_WhenVerifiedAndClosedWithReason_ThenReturnedAndNoticeSent() => OverdueAtCloseoutAsync("cr1-3", safety: false);

    [Fact] // CR1-3 (red): the same with TRK-101 flagged safety-critical (set-up SQL), so the completion needs a separate verifier: verify-and-close without a reason is 409 overdue_regulated_reason_required, with it the vehicle returns, warned row and notice
    public Task CR1_3_GivenSeparateVerifier_WhenVerifiedAndClosedWithReason_ThenReturnedAndNoticeSent() => OverdueAtCloseoutAsync("cr1-3v", safety: true);

    private async Task OverdueAtCloseoutAsync(string key, bool safety)
    {
        var p = await InspectionWorldAsync(fx, key);
        if (safety) await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET safety_critical = true WHERE id = @a", ("a", p.Trk101));
        var pm = await PeriodicPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        var inst = await InstanceOkAsync(fx, p.Org, pm, p.Trk101);
        await InstanceDueAsync(fx, inst.Id, Date(12, 15));
        var supervisor = await R6Q.SupervisorAsync(fx, p.X, p.North, "Sam");
        var manager = await F2.FleetManagerAsync(fx, p.W, "Harriet");
        await MoveAsync(fx, p.W, At(11, 20, 9));
        var wo = await OrderAsync(fx, p.W, p.Trk101, await TypeAsync(fx, p.Org, "corrective"), "Air system repair");
        await StartAsync(p.Dana, wo);
        await R6aQa.OkOrCreatedAsync(await R6aQa.OutOfServiceAsync(p.Dana, wo, p.Trk101, await fx.ListValueAsync(p.Org, "Out-of-service reason", "breakdown")), "out of service on the order");
        await MoveAsync(fx, p.W, At(12, 20, 10));

        var body = await R6aQa.CloseoutBodyForAsync(p.Dana, wo, "found");
        var complete = await R6aQa.CompleteAsync(p.Dana, wo, body);
        if ((int)complete.StatusCode == 422 && (await complete.Content.ReadAsStringAsync()).Contains("selfCertReason", StringComparison.Ordinal))
        {
            body["selfCertReason"] = "Low-risk air line fitting replaced and leak-checked";
            complete = await R6aQa.CompleteAsync(p.Dana, wo, body);
        }

        if (safety) Assert.True(complete.IsSuccessStatusCode, $"a safety-critical order completes awaiting a separate verifier: {(int)complete.StatusCode}");
        if (complete.StatusCode == HttpStatusCode.Conflict)
        {
            // a self-certifying order returns the vehicle at the completion: the same reason rides in the completion
            await RefusedAsync(complete, 409, OverdueReasonRequired, "self-certification without a reason");
            body["overdueRegulatedReason"] = OverdueReason;
            await R6aQa.OkOrCreatedAsync(await R6aQa.CompleteAsync(p.Dana, wo, body), "self-certification with the reason");
        }
        else
        {
            await R6aQa.OkOrCreatedAsync(complete, "complete the work order");
            Assert.Equal("separate_verifier", (string?)(await R6aQa.CloseoutRowAsync(fx, p.Org, wo))["verification_mode"]);
            var pat = await R4P.PersonAsync(fx, p.X, "Pat", [p.North], "assets.view", "work_orders.view", "work_orders.edit", "work_orders.verify");
            await RefusedAsync(await VerifyWithReasonAsync(pat.Client, wo, null), 409, OverdueReasonRequired, "verify and close without a reason");
            Assert.Equal("out_of_service", await AssetStatusAsync(fx, p.Org, p.Trk101));
            await R9Calc.OkAsync(await VerifyWithReasonAsync(pat.Client, wo, OverdueReason), "verify and close with the reason");
        }

        Assert.Equal("in_service", await AssetStatusAsync(fx, p.Org, p.Trk101));
        Assert.Equal(1L, await AuditAboutAsync(fx, p.Org, RtsWarned, p.Trk101));
        Assert.Contains(OverdueReason, await PayloadAsync(fx, p.Org, RtsWarned, p.Trk101), StringComparison.Ordinal);
        Assert.True(await NoticesAsync(fx, p.Org, OverdueNotice, supervisor.Id) + await NoticesAsync(fx, p.Org, OverdueNotice, manager.Id) >= 1, "the supervisor notice is sent");
    }

    // ============================================================================ CR1-5

    [Fact] // CR1-5 (red): the badge PIN check outside an open unit of work refuses to run (InvalidOperationException naming the unit of work); today it reads with no lock held
    public async Task CR1_5_GivenNoOpenUnitOfWork_WhenPinChecked_ThenRefusesToRun()
    {
        var d = await F2.DvirWorldAsync(fx, "cr1-5a");
        using var scope = R9Clk.Host(fx).Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<Wrenchwell.SharedKernel.ActorContext>().OrgId = d.Org;
        Assert.False(scope.ServiceProvider.GetRequiredService<AppDbContext>().InTenantScope);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IBadgePinCheck>().CheckAsync(d.Jamal.Id, "0000"));
        Assert.Contains("unit of work", e.Message, StringComparison.Ordinal);
    }

    [Fact] // CR1-5: threshold + 2 wrong PINs checked at once, each in its own unit of work held open 250 ms after the check: no concurrency failure, the counter reaches the threshold, the badge locks, and every refusal before the lock wrote its sign_in_failed row
    public async Task CR1_5_GivenParallelWrongPinsWithUnitsHeldOpen_WhenChecked_ThenCountedAndLocked()
    {
        var d = await F2.DvirWorldAsync(fx, "cr1-5b");
        var threshold = await fx.AsAppAsync(d.Org, c => Sql.ScalarAsync<int>(c, "SELECT lockout_threshold::int FROM app.tenant_configuration"));
        var tries = threshold + 2;
        var host = R9Clk.Host(fx);
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var guesses = Enumerable.Range(0, tries).Select(i => (1000 + i).ToString("0000", System.Globalization.CultureInfo.InvariantCulture)).Where(g => g != d.Jamal.Pin).ToList();
        var work = guesses.Select(async pin =>
        {
            await go.Task;
            using var scope = host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().RunAsync(d.Org, async sp =>
            {
                var outcome = await sp.GetRequiredService<IBadgePinCheck>().CheckAsync(d.Jamal.Id, pin);
                await Task.Delay(250); // the session stays open after the check: a lock released early would let the next guess read the same row version
                return outcome;
            });
        }).ToList();
        go.SetResult();
        var outcomes = await Task.WhenAll(work);
        Assert.DoesNotContain(outcomes, o => o == BadgePinOutcome.Valid);
        var attempts = await fx.AsAppAsync(d.Org, c => Sql.ScalarAsync<int>(c,
            "SELECT coalesce(max(failed_pin_attempts), 0)::int FROM app.badge_token WHERE user_id = @u AND revoked_at IS NULL", ("u", d.Jamal.Id)));
        var locked = await fx.CountAsync(d.Org, "SELECT count(*) FROM app.badge_token WHERE user_id = @u AND locked_until IS NOT NULL", ("u", d.Jamal.Id));
        var audited = await fx.CountAsync(d.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.sign_in_failed' AND entity_type = 'badge_token' AND new_value->>'path' = 'signature'");
        Assert.True(attempts >= threshold, $"{guesses.Count} parallel wrong PINs count to the threshold {threshold}; counted {attempts}");
        Assert.Equal(1L, locked);
        Assert.True(audited >= threshold, $"each wrong PIN up to the lock is audited: {audited} rows, threshold {threshold}");
        Assert.Contains(outcomes, o => o == BadgePinOutcome.Locked);
    }
}
