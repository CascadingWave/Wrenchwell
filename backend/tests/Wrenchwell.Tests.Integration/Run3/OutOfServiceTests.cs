using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6a, out of service and return to service (WOM-47 AC1-AC5; Closeout spec 10.1 OS1-OS3, 6.2 rows 2-3; contract F101): the
/// order-scoped "Take asset out of service" writes asset_status_event source out_of_service with the order id (the downtime record
/// for the interval); return to service needs a sign-off (at V2/V3, a low-risk self-certification, or "Return to service" by a
/// work_orders.verify holder) whose signature id goes to signoff_ref. Shared-surface regressions (F101 gates): while an episode is
/// open, POST /assets/{id}/status to in_service and the R5a order "Back in service" answer 409 signoff_required naming the order;
/// cancelling the order answers 409 wo_out_of_service_open. Shapes: <see cref="R6aQa"/> H8-H10.
/// </summary>
public sealed class OutOfServiceTests(TestDatabase fx)
{
    private async Task<(WoQa.Ctx X, R3bQa.U Tec, Guid Wo, Guid Asset)> OutAsync(string key, bool lowRisk = false)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await SignerAsync(fx, x, "TEC", "oos", x.O.Org.SiteId);
        var asset = lowRisk ? await LowRiskAssetAsync(fx, x, "Low-risk conveyor") : await CriticalAssetAsync(fx, x, "Critical boiler pump");
        var wo = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [asset]);
        await OutOfServiceOkAsync(fx, x, tec.Client, wo, asset);
        return (x, tec, wo, asset);
    }

    [Fact] // WOM-47-AC1 / OS1: a reason from the list is required (422 without, nothing written); then one asset_status_event with source out_of_service and the order; the asset is out of service; downtime starts as the single open interval of source out_of_service; closeout.out_of_service is audited
    public async Task WOM47_AC1_GivenInProgressOrder_WhenTakenOutOfService_ThenReasonRequiredEventWithOrderAndDowntimeStarts()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-oos-take");
        var tec = await SignerAsync(fx, x, "TEC", "take", x.O.Org.SiteId);
        var asset = await CriticalAssetAsync(fx, x);
        var wo = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [asset]);
        var events = await R5aQa.AssetEventsAsync(fx, x.Org, asset);

        await WoQa.FieldErrorAsync(await OutOfServiceAsync(tec.Client, wo, asset, null), "reasonId", "out of service without a reason");
        Assert.Equal(events, await R5aQa.AssetEventsAsync(fx, x.Org, asset));

        await OkOrCreatedAsync(await OutOfServiceAsync(tec.Client, wo, asset, await R5aQa.ReasonAsync(fx, x.Org)), "out of service");

        Assert.Equal(1L, await OosEventsAsync(fx, x.Org, wo, asset));
        var last = await LastAssetEventAsync(fx, x.Org, asset);
        Assert.Equal("out_of_service", (string?)last["to_status"]);
        Assert.Equal("out_of_service", (string?)last["source"]);
        Assert.Equal(wo.ToString(), (string?)last["work_order_id"]);
        Assert.Equal("out_of_service", await AssetStatusAsync(x, asset));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CloseoutOutOfService, wo));
        var interval = Assert.Single(await R5aQa.IntervalsAsync(x.Admin, wo, asset));
        Assert.Null(interval.End);
        Assert.Contains("out_of_service", interval.Sources);
    }

    [Fact] // WOM-47-AC2 / OS2 / OS3 / spec 6.2 row 3: on a not-low-risk asset the completion forces a separate verifier (return_pending audited); a different supervisor verifies: the asset is in service with signoff_ref = the verifier's signature, downtime ends at the sign-off, returned_to_service is audited
    public async Task WOM47_AC2_GivenOutOfServiceNotLowRisk_WhenVerified_ThenReturnedToServiceWithSignoffRef()
    {
        var (x, tec, wo, asset) = await OutAsync("r6a-oos-verify");
        var sup = await SignerAsync(fx, x, "SUP", "rts");

        await CompleteOkAsync(tec.Client, wo, Closeout("found"));
        Assert.Equal("separate_verifier", (string?)(await CloseoutRowAsync(fx, x.Org, wo))["verification_mode"]);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CloseoutReturnPending, wo));
        Assert.Equal("out_of_service", await AssetStatusAsync(x, asset));

        await VerifyOkAsync(sup.Client, wo);

        Assert.Equal("in_service", await AssetStatusAsync(x, asset));
        var last = await LastAssetEventAsync(fx, x.Org, asset);
        Assert.Equal("in_service", (string?)last["to_status"]);
        Assert.Equal((await SignatureIdAsync(fx, x.Org, wo, "verifier"))?.ToString(), (string?)last["signoff_ref"]);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CloseoutReturnedToService, wo));
        var interval = Assert.Single(await R5aQa.IntervalsAsync(x.Admin, wo, asset));
        Assert.NotNull(interval.End);
    }

    [Fact] // WOM-47-AC2 negative / OS3: return to service on the detail without a sign-off (422) or by a supervisor who did the repair on a not-low-risk asset (separation) is refused; the asset stays out
    public async Task WOM47_AC2_GivenNoSignoffOrRepairer_WhenReturningToService_ThenRefusedAndAssetStaysOut()
    {
        var (x, _, wo, asset) = await OutAsync("r6a-oos-noreturn");
        var repairer = await SignerAsync(fx, x, "SUP", "repairer");
        await R5aQa.AddTimeOkAsync(repairer.Client, wo, 1m);
        var other = await SignerAsync(fx, x, "SUP", "other");

        var noSig = await ReturnToServiceAsync(other.Client, wo, asset, sign: false);
        Assert.Equal((HttpStatusCode)422, noSig.StatusCode);
        var byRepairer = await ReturnToServiceAsync(repairer.Client, wo, asset);
        var text = await BodyAsync(byRepairer);
        Assert.True(byRepairer.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Conflict, $"repairer returns to service: {(int)byRepairer.StatusCode} {text}");
        Assert.Contains(SeparationCode, text, StringComparison.Ordinal);
        Assert.Equal("out_of_service", await AssetStatusAsync(x, asset));
    }

    [Fact] // OS3 detail path (defect report case): a work_orders.verify holder not on the order returns the asset with a sign-off while the order stays open; signoff_ref is set
    public async Task WOM47_GivenVerifyHolder_WhenReturnToServiceOnDetail_ThenInServiceWithSignoffAndOrderOpen()
    {
        var (x, _, wo, asset) = await OutAsync("r6a-oos-detail");
        var sup = await SignerAsync(fx, x, "SUP", "detail");

        await WoQa.OkAsync(await ReturnToServiceAsync(sup.Client, wo, asset), "return to service on the detail");

        Assert.Equal("in_service", await AssetStatusAsync(x, asset));
        var last = await LastAssetEventAsync(fx, x.Org, asset);
        Assert.NotNull((string?)last["signoff_ref"]);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.signature WHERE id = @s AND signer_user_id = @u", ("s", Guid.Parse((string)last["signoff_ref"]!)), ("u", sup.Id)));
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CloseoutReturnedToService, wo));
    }

    [Fact] // WOM-47-AC3 / D14: a manual "asset down" from the order (R5a, source work_order) overlapping the out-of-service interval merges into one interval listing both sources; the hours count once
    public async Task WOM47_AC3_GivenManualDowntimeOverlapping_WhenViewed_ThenOneMergedIntervalBothSources()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-oos-merge");
        var tec = await SignerAsync(fx, x, "TEC", "mrg", x.O.Org.SiteId);
        var asset = await CriticalAssetAsync(fx, x);
        var wo = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [asset]);
        var reason = await R5aQa.ReasonAsync(fx, x.Org);
        var t = DateTimeOffset.UtcNow;
        var threeAgo = new DateTimeOffset(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, TimeSpan.Zero).AddHours(-3);
        await R5aQa.DowntimeOkAsync(tec.Client, wo, asset, true, threeAgo, reason, "Logged after the breakdown");
        await OkOrCreatedAsync(await OutOfServiceAsync(tec.Client, wo, asset, reason), "out of service on top of the manual downtime");

        var merged = Assert.Single(await R5aQa.IntervalsAsync(x.Admin, wo, asset));
        Assert.Equal(threeAgo, merged.Start);
        Assert.Contains("work_order", merged.Sources);
        Assert.Contains("out_of_service", merged.Sources);
    }

    [Fact] // WOM-47-AC4: a user without the status permission (Auditor) is refused 403 on out of service and on return to service; organization B gets 404; the asset stays out
    public async Task WOM47_AC4_GivenAuditorAndOrgB_WhenTakingOutOrReturning_Then403And404()
    {
        var (x, _, wo, asset) = await OutAsync("r6a-oos-perm");
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "aud");
        var b = await WoQa.SetupAsync(fx, "r6a-oos-perm-b");
        var reason = await R5aQa.ReasonAsync(fx, x.Org);

        await WoQa.RefusedAsync(await OutOfServiceAsync(aud.Client, wo, asset, reason), HttpStatusCode.Forbidden, null, "auditor takes out of service");
        await WoQa.RefusedAsync(await ReturnToServiceAsync(aud.Client, wo, asset), HttpStatusCode.Forbidden, null, "auditor returns to service");
        await WoQa.RefusedAsync(await ReturnToServiceAsync(b.Admin, wo, asset), HttpStatusCode.NotFound, null, "org B returns to service");
        await WoQa.RefusedAsync(await OutOfServiceAsync(b.Admin, wo, asset, reason), HttpStatusCode.NotFound, null, "org B takes out of service");
        Assert.Equal("out_of_service", await AssetStatusAsync(x, asset));
        Assert.Equal(1L, await OosEventsAsync(fx, x.Org, wo, asset));
    }

    [Fact] // WOM-47-AC4: the repairing technician on a safety-flagged order cannot return the asset to service (403: no work_orders.verify)
    public async Task WOM47_AC4_GivenRepairingTechnician_WhenReturningToService_ThenRefused()
    {
        var (x, tec, wo, asset) = await OutAsync("r6a-oos-tec");

        var res = await ReturnToServiceAsync(tec.Client, wo, asset);
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Conflict, $"repairing technician: {(int)res.StatusCode} {await BodyAsync(res)}");
        Assert.Equal("out_of_service", await AssetStatusAsync(x, asset));
    }

    [Fact] // WOM-47-AC5 (server side): a retried out-of-service with the same client operation id writes one status event
    public async Task WOM47_AC5_GivenRetryWithSameOperationId_WhenTakenOutTwice_ThenOneEvent()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-oos-retry");
        var tec = await SignerAsync(fx, x, "TEC", "rty", x.O.Org.SiteId);
        var asset = await CriticalAssetAsync(fx, x);
        var wo = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [asset]);
        var reason = await R5aQa.ReasonAsync(fx, x.Org);
        var op = Op();

        await OkOrCreatedAsync(await OutOfServiceAsync(tec.Client, wo, asset, reason, op), "first");
        await OkOrCreatedAsync(await OutOfServiceAsync(tec.Client, wo, asset, reason, op), "retry");

        Assert.Equal(1L, await OosEventsAsync(fx, x.Org, wo, asset));
    }

    [Fact] // spec 6.2 row 2 / F101: a low-risk asset: the technician's self-certification is the sign-off: the asset returns to service with signoff_ref = the completer's signature
    public async Task WOM47_GivenLowRiskAsset_WhenSelfCertified_ThenReturnedWithCompleterSignoff()
    {
        var (x, tec, wo, asset) = await OutAsync("r6a-oos-lowrisk", lowRisk: true);

        await CompleteOkAsync(tec.Client, wo, Closeout("found", selfCertReason: "Low-risk conveyor; belt re-tensioned and run for ten minutes"));

        Assert.Equal("in_service", await AssetStatusAsync(x, asset));
        Assert.Equal((await SignatureIdAsync(fx, x.Org, wo, "completer"))?.ToString(), (string?)(await LastAssetEventAsync(fx, x.Org, asset))["signoff_ref"]);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CloseoutReturnedToService, wo));
    }

    [Fact] // F98: the low-risk rank is rule data: with closeout.low_risk_excluded_rank_max 0 a criticality-A asset counts as low-risk and self-certifies; a safety-flagged asset never does
    public async Task WOM47_GivenLowRiskRankSetting_WhenModeComputed_ThenRankDrivesItAndSafetyFlagOverrides()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-oos-rank");
        await CloseoutRulesAsync(fx, x, lowRiskRankMax: 0);
        var tec = await SignerAsync(fx, x, "TEC", "rank", x.O.Org.SiteId);
        var critA = await CriticalAssetAsync(fx, x);
        var safety = await RiskAssetAsync(x, "Safety hoist", true, await LevelOfRankAsync(fx, x, 3));
        var woA = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [critA]);
        var woS = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [safety], title: "Hoist brake check");
        await OutOfServiceOkAsync(fx, x, tec.Client, woA, critA);
        await OutOfServiceOkAsync(fx, x, tec.Client, woS, safety);

        Assert.Equal("self_certify", (string?)(await CloseoutOkAsync(tec.Client, woA))["verificationMode"]);
        Assert.Equal("separate_verifier", (string?)(await CloseoutOkAsync(tec.Client, woS))["verificationMode"]);
    }

    // ============================================================================ shared-surface regressions (F101 gates)

    [Fact] // F101 regression (R1 asset status path): while the order's out-of-service episode is open, POST /assets/{id}/status to in_service answers 409 signoff_required naming the order; the asset stays out
    public async Task WOM47_Regression_GivenOpenEpisode_WhenAssetStatusSetInService_Then409SignoffRequired()
    {
        var (x, _, wo, asset) = await OutAsync("r6a-oos-gate-asset");
        var number = (string)(await WoQa.ViewAsync(x.Admin, wo))["number"]!;

        var res = await x.Admin.PostAsync($"/api/v1/assets/{asset}/status", new
        {
            status = "in_service", reasonValueId = (Guid?)null, effectiveAt = DateTimeOffset.UtcNow, backdateReason = (string?)null, rowVersion = await R4Assets.RowVersionAsync(x.Admin, asset),
        });
        var json = await WoQa.RefusedAsync(res, HttpStatusCode.Conflict, SignoffRequiredCode, "asset status to in_service with an open episode");
        Assert.Contains(number, json!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("out_of_service", await AssetStatusAsync(x, asset));
    }

    [Fact] // F101 regression (R5a "Back in service"): the order's downtime "up" while the episode is open answers 409 signoff_required naming the order; no event is written
    public async Task WOM47_Regression_GivenOpenEpisode_WhenR5aBackInService_Then409SignoffRequired()
    {
        var (x, tec, wo, asset) = await OutAsync("r6a-oos-gate-r5a");
        var number = (string)(await WoQa.ViewAsync(x.Admin, wo))["number"]!;
        var events = await R5aQa.AssetEventsAsync(fx, x.Org, asset);

        var json = await WoQa.RefusedAsync(await R5aQa.DowntimeAsync(tec.Client, wo, asset, false), HttpStatusCode.Conflict, SignoffRequiredCode, "R5a back in service with an open episode");
        Assert.Contains(number, json!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(events, await R5aQa.AssetEventsAsync(fx, x.Org, asset));
        Assert.Equal("out_of_service", await AssetStatusAsync(x, asset));
    }

    [Fact] // F101 regression control: the R5a down/up from the order with no out-of-service episode still works (source work_order, no sign-off)
    public async Task WOM47_Regression_GivenNoEpisode_WhenR5aDownAndUp_ThenStillAllowed()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-oos-gate-control");
        var tec = await SignerAsync(fx, x, "TEC", "ctl", x.O.Org.SiteId);
        var asset = await CriticalAssetAsync(fx, x);
        var wo = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [asset]);
        var reason = await R5aQa.ReasonAsync(fx, x.Org);

        await R5aQa.DowntimeOkAsync(tec.Client, wo, asset, true, reasonId: reason);
        await R5aQa.DowntimeOkAsync(tec.Client, wo, asset, false);

        Assert.Equal("in_service", await AssetStatusAsync(x, asset));
        Assert.Equal(0L, await OosEventsAsync(fx, x.Org, wo, asset));
    }

    [Fact] // F101 / WO16: cancelling an order whose out-of-service episode is open answers 409 wo_out_of_service_open; the order is not cancelled
    public async Task WOM47_Regression_GivenOpenEpisode_WhenOrderCancelled_Then409()
    {
        var (x, _, wo, _) = await OutAsync("r6a-oos-cancel");
        var reason = await R4Assets.ListValueAsync(fx, x.Org, WoQa.ListCancel, "duplicate");

        await WoQa.RefusedAsync(await WoQa.MoveAsync(x.Admin, wo, WoQa.Transition("cancel", await R3bQa.RvAsync(x.Admin, wo), reasonId: reason)),
            HttpStatusCode.Conflict, OutOfServiceOpenCode, "cancel with an open episode");
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));
    }
}
