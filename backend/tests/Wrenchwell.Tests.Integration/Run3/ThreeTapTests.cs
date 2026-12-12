using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6a, the 3-tap routine closeout, server side (MOB-24 AC1-AC5; Closeout spec 11; contract F99): "Nothing found - all steps
/// pass" (ST4) on an Approved routine order with nothing to acknowledge performs the start implicitly (started status event flagged
/// implicit_start), the closeout with finding nothing_found and the simple signature completes; the explicit finding is stored; the path
/// is not offered at breakdown or when a signature or verification is required, and the closeout view says what is missing in words;
/// the same client operation id completes once. The tap count itself is measured in E2E run3-r6a.spec.ts. Shapes: <see cref="R6aQa"/>
/// H1, H3, H14.
/// </summary>
public sealed class ThreeTapTests(TestDatabase fx)
{
    private async Task<(WoQa.Ctx X, R3bQa.U Tec, Guid Wo)> RoutineFromTemplateAsync(string key, Guid? type = null, Guid? asset = null)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await SignerAsync(fx, x, "TEC", "tap", x.O.Org.SiteId);
        var (t, _) = await R4aQa.PublishedAsync(x.Admin, R4aQa.Unique("Monthly fan check"), [R4aQa.Step("check", "Belt tension ok"), R4aQa.Step("check", "Guard in place")]);
        var wo = await AssignedAsync(fx, x, tec, type ?? x.TypeRoutinePm, [asset ?? await LowRiskAssetAsync(fx, x)], title: "Monthly fan check", template: t);
        return (x, tec, wo);
    }

    [Fact] // MOB-24-AC1 / F99 / spec 11: Approved routine order from a template, assigned: Nothing found (implicit start flagged), then the closeout (nothing_found + simple signature) completes; finding stored, completed by the technician, completed audited; no failure data asked
    public async Task MOB24_AC1_GivenRoutineFromTemplate_WhenNothingFoundThenConfirm_ThenImplicitStartAndCompleted()
    {
        var (x, tec, wo) = await RoutineFromTemplateAsync("r6a-tap-happy");
        Assert.Equal("approved", await WoQa.DbStatusAsync(fx, x.Org, wo));

        await WoQa.OkAsync(await R4aQa.NothingFoundAsync(tec.Client, wo), "tap 1: nothing found");
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_status_event WHERE work_order_id = @w AND transition = 'start' AND implicit_start", ("w", wo)));

        var view = await CloseoutOkAsync(tec.Client, wo);
        Assert.True((bool?)view["threeTap"] ?? false, $"the 3-tap path is offered: {view.ToJsonString()}");
        Assert.False((bool?)view["failureRequired"] ?? false);
        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found", whatWasDone: null)); // tap 3: Confirm (the simple signature)

        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
        var round = await CloseoutRowAsync(fx, x.Org, wo);
        Assert.Equal("nothing_found", (string?)round["finding"]);
        Assert.Equal(tec.Id.ToString(), (string?)round["completed_by"]);
        Assert.NotNull((string?)round["completed_at"]);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoCompleted, wo));
        Assert.Equal(tec.Id, await AuditActorAsync(fx, x.Org, WoCompleted, wo));
        Assert.Equal(1L, await CloseoutSignaturesAsync(fx, x.Org, wo, "completer"));
    }

    [Fact] // F99 / spec 11: Mark complete -> Confirm straight from Approved (no steps, nothing to acknowledge) performs the implicit start first (flagged), then completes; with required steps still pending the closeout is refused and nothing is started
    public async Task MOB24_AC1_GivenApprovedRoutine_WhenClosedOutDirectly_ThenImplicitStartThenCompleted()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-tap-direct");
        var tec = await SignerAsync(fx, x, "TEC", "dir", x.O.Org.SiteId);
        var plain = await AssignedAsync(fx, x, tec, x.TypeRoutinePm, [await LowRiskAssetAsync(fx, x)], title: "Grease the fan bearings");

        await CompleteOkAsync(tec.Client, plain, Closeout("nothing_found", whatWasDone: null));

        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, plain));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_status_event WHERE work_order_id = @w AND transition = 'start' AND implicit_start", ("w", plain)));

        var (x2, tec2, pending) = await RoutineFromTemplateAsync("r6a-tap-direct");
        Assert.All(await R4aQa.StepsAsync(tec2.Client, pending), s => Assert.Equal("pending", (string?)s["result"]));
        var refused = await CompleteAsync(tec2.Client, pending, Closeout("nothing_found", whatWasDone: null));
        Assert.True(refused.StatusCode is HttpStatusCode.Conflict or (HttpStatusCode)422, $"required steps pending: {(int)refused.StatusCode}");
        Assert.Equal("approved", await WoQa.DbStatusAsync(fx, x2.Org, pending)); // a refused completion starts nothing
    }

    [Fact] // MOB-24-AC2: a corrective order is not offered the 3-tap path (failure data required); a safety-flagged order lists "Signature needed" and "Verification by a different person" in words
    public async Task MOB24_AC2_GivenCorrectiveAndSafetyOrders_WhenCloseoutOpened_ThenNoThreeTapAndMissingInWords()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-tap-other");
        var tec = await SignerAsync(fx, x, "TEC", "oth", x.O.Org.SiteId);
        var corrective = await InProgressAsync(fx, x, tec, x.TypeCorrective, [x.PlainAsset]);
        var safety = await SafetyInProgressAsync(fx, x, tec);

        var c = await CloseoutOkAsync(tec.Client, corrective);
        Assert.False((bool?)c["threeTap"] ?? true, "corrective: no 3-tap path");
        Assert.True((bool?)c["failureRequired"] ?? false);

        var s = await CloseoutOkAsync(tec.Client, safety);
        Assert.False((bool?)s["threeTap"] ?? true, "safety-flagged: no 3-tap path");
        var missing = MissingText(s);
        Assert.Contains("Signature needed", missing, StringComparison.Ordinal);
        Assert.Contains("Verification by a different person", missing, StringComparison.Ordinal);
    }

    [Fact] // MOB-24-AC3 / AC5: nothing completes without the explicit confirm (no finding = 422); a retried confirm with the same client operation id completes once (one complete status event, one round)
    public async Task MOB24_AC3_GivenRetryAndNoFinding_WhenConfirmed_ThenCompletesOnce()
    {
        var (x, tec, wo) = await RoutineFromTemplateAsync("r6a-tap-retry");
        await WoQa.OkAsync(await R4aQa.NothingFoundAsync(tec.Client, wo), "nothing found");

        await WoQa.FieldErrorAsync(await CompleteAsync(tec.Client, wo, Closeout(finding: null, whatWasDone: null)), "finding", "confirm without a finding");
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));

        var op = Op();
        var body = Closeout("nothing_found", whatWasDone: null);
        await CompleteOkAsync(tec.Client, wo, body, op);
        await CompleteOkAsync(tec.Client, wo, body, op);
        Assert.Equal(1L, await fx.StatusEventsAsync(x.Org, wo, "complete"));
        Assert.Equal(1L, await CloseoutRowsAsync(fx, x.Org, wo));
    }

    [Fact] // MOB-24-AC4: a technician who is not assigned and cannot pick the order, and an Auditor, are refused (403); organization B gets 404; the status is unchanged
    public async Task MOB24_AC4_GivenUnassignedTechAuditorAndOrgB_WhenCompleting_ThenRefused()
    {
        var (x, tec, wo) = await RoutineFromTemplateAsync("r6a-tap-perm");
        await WoQa.OkAsync(await R4aQa.NothingFoundAsync(tec.Client, wo), "nothing found");
        var stranger = await SignerAsync(fx, x, "TEC", "stranger", x.O.Org.SiteId);
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "aud");
        var b = await WoQa.SetupAsync(fx, "r6a-tap-perm-b");

        await WoQa.RefusedAsync(await CompleteAsync(stranger.Client, wo, Closeout("nothing_found", whatWasDone: null)), HttpStatusCode.Forbidden, null, "unassigned technician");
        await WoQa.RefusedAsync(await CompleteAsync(aud.Client, wo, Closeout("nothing_found", whatWasDone: null)), HttpStatusCode.Forbidden, null, "auditor");
        await WoQa.RefusedAsync(await CompleteAsync(b.Admin, wo, Closeout("nothing_found", whatWasDone: null)), HttpStatusCode.NotFound, null, "org B");
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));
        Assert.Equal(0L, await CloseoutRowsAsync(fx, x.Org, wo));
    }

    [Fact] // spec 11 "not offered when any required number, photo or signature step is empty": a routine template with a required number step still empty is not 3-tap; nothing found refuses naming the step
    public async Task MOB24_AC2_GivenRequiredNumberStepEmpty_WhenCloseoutOpened_ThenNoThreeTap()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-tap-number");
        var tec = await SignerAsync(fx, x, "TEC", "num", x.O.Org.SiteId);
        var bar = await R4aQa.BarAsync(fx, x);
        var (t, _) = await R4aQa.PublishedAsync(x.Admin, R4aQa.Unique("Gauge check"), [R4aQa.Step("check", "Guard in place"), R4aQa.Step("number", "Discharge pressure", unit: bar, min: 0m, max: 10m)]);
        var wo = await AssignedAsync(fx, x, tec, x.TypeRoutinePm, [await LowRiskAssetAsync(fx, x)], template: t);
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start");

        Assert.False((bool?)(await CloseoutOkAsync(tec.Client, wo))["threeTap"] ?? true, "a required number step is empty");
        var res = await R4aQa.NothingFoundAsync(tec.Client, wo);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains("Discharge pressure", await BodyAsync(res), StringComparison.Ordinal);
    }
}
