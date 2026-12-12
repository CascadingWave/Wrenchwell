using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15f;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R6, out-of-tolerance handling (FDA-28): the approval of an out-of-tolerance record sets the instrument out of service (source calibration,
/// reason key out_of_calibration) and tells the food safety audience in ONE transaction; a return to service is refused 409
/// return_requires_calibration on ALL FIVE return paths (F1616: status route, reactivate, downtime back up, the work order's return to service, the
/// verify-and-close of the order holding the episode) until a passing or adjusted record is approved; no override; person only through the
/// out-of-service step. Red first. Contract: R15f F1, F3, F9, F10; PD26; RC7 (an adjusted record is its own passing evidence). Synthetic data only;
/// fixed dates (2027).
/// </summary>
public sealed class Run15R6OutOfToleranceTests(TestDatabase fx)
{
    private sealed record Oot(E.W W, R6Q.AssetRef Ref01, R6Q.AssetRef Th12, (Guid Id, ApiClient Client) Amara);

    private async Task<Oot> WorldAsync(string key, bool foodSafety = true)
    {
        var (w, ref01) = await CalWorldAsync(fx, key);
        var amara = foodSafety ? await E.FoodSafetyAsync(fx, w) : (Guid.Empty, w.Priya);
        return new Oot(w, ref01, await InstrumentAsync(fx, w, "TH-12"), amara);
    }

    private static async Task<Guid> FailApprovedAsync(Oot o)
    {
        var rec = await RecordOkAsync(o.W.Priya, FailBody(o.Th12.Id, o.W.PriyaId, o.Ref01.Id));
        await R9Calc.OkAsync(await ApproveAsync(o.W.Dana, rec), "Wei approves the out-of-tolerance record");
        return rec;
    }

    // ============================================================================ AC1

    [Fact] // FDA-28-AC1: Wei approves TH-12's out-of-tolerance record: it seals, TH-12 is out of service (source calibration, reason key out_of_calibration, the record number in the text), ONE food_calibration_out_of_tolerance notice reaches Amara, ONE corrective order, the approve answer says outOfTolerance with the status event id, and a custody check-out of TH-12 is 409
    public async Task FDA28_AC1_GivenOutOfToleranceRecord_WhenApproved_ThenOutOfServiceAndNoticeTogether()
    {
        var o = await WorldAsync("r6-28a1");
        var rec = await RecordOkAsync(o.W.Priya, FailBody(o.Th12.Id, o.W.PriyaId, o.Ref01.Id));
        var number = R9Calc.S(await ViewOkAsync(o.W.Priya, rec), "number")!;
        var answer = await R9Calc.OkAsync(await ApproveAsync(o.W.Dana, rec), "Wei approves");

        Assert.Equal("approved", R9Calc.S(await RecordRowAsync(fx, o.W.Org, rec), "state"));
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, o.W.Org, o.Th12.Id));
        var events = await OosEventsAsync(fx, o.W.Org, o.Th12.Id);
        Assert.Single(events);
        Assert.StartsWith("calibration|out_of_calibration|", events[0], StringComparison.Ordinal);
        Assert.Contains(number, events[0], StringComparison.Ordinal);
        Assert.Equal(1L, await E.NoticesAsync(fx, o.W.Org, OotNotice, o.Amara.Id));
        Assert.Equal(1L, await FollowUpsAsync(fx, o.W.Org));
        Assert.Equal(1L, await E.AuditNamingAsync(fx, o.W.Org, OosSet, rec));
        Assert.Equal("true", R9Calc.S(answer, "outOfTolerance"));
        Assert.True(R9Calc.G(answer, "statusEventId") is not null, "the approve answer names the status event: " + answer.ToJsonString());
        // Run 15 R6 (Developer F1688): TH-12's class is made portable first, so the check-out reaches the out-of-calibration refusal (not custody_not_portable)
        await Run2.CustodyQa.MakePortableAsync(fx, o.W.Org, o.Th12.Class);
        await R9Calc.RefusedAsync(await R12Eq.CheckOutAsync(o.W.Dana, o.Th12.Id, o.W.DanaId, "Needed on line 2"), 409, null, null, "check out TH-12 while out of calibration");
    }

    [Fact] // FDA-28 / RC7: an ADJUSTED approval (found out, left in) also sets TH-12 out of service and notices once, and is itself the passing evidence: the status route return then succeeds
    public async Task FDA28_RC7_GivenAdjustedRecord_WhenApprovedAndReturned_ThenOutThenReturns()
    {
        var o = await WorldAsync("r6-28rc7");
        var rec = await RecordOkAsync(o.W.Priya, Body(o.Th12.Id, o.W.PriyaId, Ext(Recently, o.Ref01.Id, adjusted: true), points: AdjustedPoint()));
        await R9Calc.OkAsync(await ApproveAsync(o.W.Dana, rec), "approve the adjusted record");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, o.W.Org, o.Th12.Id));
        Assert.Equal(1L, await E.NoticesAsync(fx, o.W.Org, OotNotice, o.Amara.Id));
        await R9Calc.OkAsync(await StatusRouteAsync(o.W.Dana, o.Th12.Id), "return after the adjusted record");
        Assert.Equal("in_service", await AssetStatusAsync(fx, o.W.Org, o.Th12.Id));
    }

    // ============================================================================ AC2 (F1616: five paths)

    public static TheoryData<string> Paths() => ["status", "reactivate", "downtime", "work_order_return", "verify_close"];

    [Theory] // FDA-28-AC2 / F1616: TH-12 out of service for calibration with no later approved record: the return by <path> is 409 return_requires_calibration with one assets.returntoservice.refused row and the status unchanged
    [MemberData(nameof(Paths))]
    public async Task FDA28_AC2_GivenOutOfCalibration_WhenReturnedByPath_Then409ReturnRequiresCalibration(string path)
    {
        var o = await WorldAsync("r6-28p-" + path, foodSafety: false);
        var w = o.W;
        Guid? wo = null;
        if (path is "downtime" or "work_order_return" or "verify_close") wo = await E.OpenOrderAsync(fx, w, o.Th12);
        if (path is "work_order_return" or "verify_close")
        {
            await R6aQa.OkOrCreatedAsync(await R6aQa.OutOfServiceAsync(w.Dana, wo!.Value, o.Th12.Id, await fx.ListValueAsync(w.Org, "Out-of-service reason", "breakdown")),
                "TH-12 out of service on the order (an episode)");
        }

        await FailApprovedAsync(o);
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, w.Org, o.Th12.Id));
        var refusals = await RefusalsAsync(fx, w.Org, o.Th12.Id);
        HttpResponseMessage res;
        switch (path)
        {
            case "status":
                res = await StatusRouteAsync(w.Dana, o.Th12.Id);
                break;
            case "reactivate":
                await R2Pm.AssetStatusAsync(fx, o.Th12.Id, "retired"); // set-up only: retired while out of calibration
                res = await ReactivateAsync(w.Dana, o.Th12.Id);
                break;
            case "downtime":
                res = await DowntimeUpAsync(w.Dana, wo!.Value, o.Th12.Id);
                break;
            case "work_order_return":
                res = await WorkOrderReturnAsync(w.Dana, wo!.Value, o.Th12.Id);
                break;
            default:
                var tomas = await R6Q.SupervisorAsync(fx, w.X, w.Plant1, "Tomas");
                var body = await R6aQa.CloseoutBodyForAsync(w.Dana, wo!.Value);
                res = await R6aQa.CompleteAsync(w.Dana, wo.Value, body);
                if (res.StatusCode == HttpStatusCode.UnprocessableEntity && (await res.Content.ReadAsStringAsync()).Contains("selfCertReason", StringComparison.Ordinal))
                {
                    body["selfCertReason"] = "Probe swapped on the bench; low risk";
                    res = await R6aQa.CompleteAsync(w.Dana, wo.Value, body);
                }

                if (res.IsSuccessStatusCode && (string?)(await R6aQa.CloseoutRowAsync(fx, w.Org, wo.Value))["verification_mode"] != "self_certify") res = await R6aQa.VerifyAsync(tomas.Client, wo.Value);
                break;
        }

        await R9Calc.RefusedAsync(res, 409, ReturnRequiresCalibration, null, $"return by {path} while out of calibration");
        Assert.Equal(path == "reactivate" ? "retired" : "out_of_service", await AssetStatusAsync(fx, w.Org, o.Th12.Id));
        Assert.Equal(refusals + 1, await RefusalsAsync(fx, w.Org, o.Th12.Id));
    }

    [Fact] // FDA-28-AC2: after only an unrelated approved record (another instrument) the return is still refused; after Dana records a new passing calibration and Wei approves it, the status route return succeeds
    public async Task FDA28_AC2_GivenPassAfterFail_WhenReturned_ThenRefusedUntilPassThenInService()
    {
        var o = await WorldAsync("r6-28a2p", foodSafety: false);
        Now = E.At(3, 2, 9);
        await FailApprovedAsync(o);
        var th13 = await InstrumentAsync(fx, o.W, "TH-13");
        Now = E.At(3, 2, 10);
        await R9Calc.OkAsync(await ApproveAsync(o.W.Dana, await RecordOkAsync(o.W.Priya, PassBody(th13.Id, o.W.PriyaId, o.Ref01.Id))), "an unrelated record (TH-13)");
        await R9Calc.RefusedAsync(await StatusRouteAsync(o.W.Dana, o.Th12.Id), 409, ReturnRequiresCalibration, null, "return after an unrelated record");

        Now = E.At(3, 2, 11);
        await R9Calc.OkAsync(await ApproveAsync(o.W.Dana, await RecordOkAsync(o.W.Priya, PassBody(o.Th12.Id, o.W.PriyaId, o.Ref01.Id))), "the new passing calibration");
        await R9Calc.OkAsync(await StatusRouteAsync(o.W.Dana, o.Th12.Id), "return after the pass");
        Assert.Equal("in_service", await AssetStatusAsync(fx, o.W.Org, o.Th12.Id));
    }

    [Fact] // spec 4.10 (no regression): a never-calibrated instrument out of service for another reason is not refused by this gate (the status route returns it)
    public async Task FDA28_Gate_GivenNeverCalibratedInstrumentOutForOtherReason_WhenReturned_ThenNotRefusedByCalibrationGate()
    {
        var o = await WorldAsync("r6-28nc", foodSafety: false);
        await R9Calc.OkAsync(await StatusRouteAsync(o.W.Dana, o.Th12.Id, "out_of_service", "Dropped on the floor"), "out of service for another reason");
        var res = await StatusRouteAsync(o.W.Dana, o.Th12.Id);
        Assert.DoesNotContain(ReturnRequiresCalibration, await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    // ============================================================================ AC3

    [Fact] // FDA-28-AC3: when the out-of-service step's audit cannot be written the whole approval rolls back (record still draft, TH-12 in service, no notice, no corrective order, no approval row); with no food safety holder the notice goes to the site's Administrators and the approval commits
    public async Task FDA28_AC3_GivenFailingStep_WhenApproved_ThenAllRolledBackAndAdminFallback()
    {
        var o = await WorldAsync("r6-28a3");
        var rec = await RecordOkAsync(o.W.Priya, FailBody(o.Th12.Id, o.W.PriyaId, o.Ref01.Id));
        var res = await R9Calc.WithAuditRefusedAsync(fx, o.W.Org, OosSet, () => ApproveAsync(o.W.Dana, rec));
        Assert.False(res.IsSuccessStatusCode, $"the approval fails as a whole: {(int)res.StatusCode}");
        Assert.Equal("draft", R9Calc.S(await RecordRowAsync(fx, o.W.Org, rec), "state"));
        Assert.Equal("in_service", await AssetStatusAsync(fx, o.W.Org, o.Th12.Id));
        Assert.Equal(0L, await E.NoticesOfTypeAsync(fx, o.W.Org, OotNotice));
        Assert.Equal(0L, await FollowUpsAsync(fx, o.W.Org));
        Assert.Equal(0L, await E.AuditAsync(fx, o.W.Org, Approved, rec));

        var p = await WorldAsync("r6-28a3f", foodSafety: false);
        var prec = await RecordOkAsync(p.W.Priya, FailBody(p.Th12.Id, p.W.PriyaId, p.Ref01.Id));
        await R9Calc.OkAsync(await ApproveAsync(p.W.Dana, prec), "approve with no food safety holder");
        Assert.Equal(1L, await E.NoticesAsync(fx, p.W.Org, OotNotice, p.W.PriyaId));
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, p.W.Org, p.Th12.Id));
    }

    // ============================================================================ AC4

    [Fact] // FDA-28-AC4: two approvals at once and a replay: one wins, the others 409 calibration_invalid_transition; ONE status event, ONE notice, ONE corrective order, ONE out_of_service_set row
    public async Task FDA28_AC4_GivenConcurrentApprovals_WhenSent_ThenOneOfEachEffect()
    {
        var o = await WorldAsync("r6-28a4");
        var rec = await RecordOkAsync(o.W.Priya, FailBody(o.Th12.Id, o.W.PriyaId, o.Ref01.Id));
        var (a, b) = await TogetherAsync(() => ApproveAsync(o.W.Dana, rec), () => ApproveAsync(o.W.Dana, rec));
        var replay = await ApproveAsync(o.W.Dana, rec);
        Assert.Equal(1, Ok(a, b, replay));
        foreach (var r in new[] { a, b, replay }.Where(r => !r.IsSuccessStatusCode)) await R9Calc.RefusedAsync(r, 409, InvalidTransition, null, "a second approval");
        Assert.Single(await OosEventsAsync(fx, o.W.Org, o.Th12.Id));
        Assert.Equal(1L, await E.NoticesAsync(fx, o.W.Org, OotNotice, o.Amara.Id));
        Assert.Equal(1L, await FollowUpsAsync(fx, o.W.Org));
        Assert.Equal(1L, await E.AuditNamingAsync(fx, o.W.Org, OosSet, rec));
    }

    [Fact] // FDA-28-AC4: TH-12 already out of service for another reason gets no second episode; the out_of_service_set row says already_out_of_service
    public async Task FDA28_AC4_GivenAlreadyOutOfService_WhenOotApproved_ThenNoSecondEpisode()
    {
        var o = await WorldAsync("r6-28a4b");
        await R9Calc.OkAsync(await StatusRouteAsync(o.W.Dana, o.Th12.Id, "out_of_service", "Dropped on the floor"), "out of service for another reason");
        var rec = await FailApprovedAsync(o);
        Assert.Single(await OosEventsAsync(fx, o.W.Org, o.Th12.Id));
        Assert.Contains("already_out_of_service", await E.AuditTextAsync(fx, o.W.Org, OosSet), StringComparison.Ordinal);
        _ = rec;
    }

    // ============================================================================ AC5

    [Fact] // FDA-28-AC5 (actors): an API key acting for Alpha approving the out-of-tolerance record is refused (the out-of-service step is person only) with one records.regulatedaction.refused row and nothing sealed
    public async Task FDA28_AC5_GivenMachineKey_WhenApprovingOot_ThenRefusedAndNothingSealed()
    {
        var o = await WorldAsync("r6-28a5k");
        var rec = await RecordOkAsync(o.W.Priya, FailBody(o.Th12.Id, o.W.PriyaId, o.Ref01.Id));
        var key = await R4P.MachineKeyAsync(o.W.X, "inventory.view", "inventory.edit");
        Assert.True(key is not null, "a machine key could be issued for the inventory scopes");
        var refusedBefore = await E.AuditAsync(fx, o.W.Org, RegulatedRefused);
        using var machine = R4P.Machine(fx, key!);
        var res = await machine.PostAsync($"{Calibration}/{rec}/approve", System.Net.Http.Json.JsonContent.Create(new { }));
        Assert.False(res.IsSuccessStatusCode, $"an API key cannot approve an out-of-tolerance record: {(int)res.StatusCode}");
        var resText = await res.Content.ReadAsStringAsync(); // Run 15 R6 (Developer F1688): the refusal body is carried into the audit assertion for diagnosis
        Assert.Equal("draft", R9Calc.S(await RecordRowAsync(fx, o.W.Org, rec), "state"));
        Assert.Equal("in_service", await AssetStatusAsync(fx, o.W.Org, o.Th12.Id));
        var refusedAfter = await E.AuditAsync(fx, o.W.Org, RegulatedRefused);
        Assert.True(refusedBefore + 1 == refusedAfter, $"one {RegulatedRefused} row (before {refusedBefore}, after {refusedAfter}); answer {(int)res.StatusCode} {resText}");
    }

    [Fact] // FDA-28-AC5 (isolation with a control): Nadia's out-of-tolerance approval affects only Bravo's instrument and notices only Bravo; Ravi gets the unknown-id 404 body on Alpha's TH-12; control: Priya reads TH-12 (200)
    public async Task FDA28_AC5_GivenBravoOot_WhenApproved_ThenOnlyBravoAffected()
    {
        var o = await WorldAsync("r6-28a5");
        var nadia = await E.BravoAsync(fx, "r6-28a5");
        await ApproveSetAsync(fx, nadia);
        var bref = await InstrumentAsync(fx, nadia, "REF-01", name: "Reference thermometer");
        var bth = await InstrumentAsync(fx, nadia, "TH-12");
        var brec = await RecordOkAsync(nadia.Priya, FailBody(bth.Id, nadia.PriyaId, bref.Id));
        await R9Calc.OkAsync(await ApproveAsync(nadia.Dana, brec), "Bravo approves its out-of-tolerance record");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, nadia.Org, bth.Id));
        Assert.Equal("in_service", await AssetStatusAsync(fx, o.W.Org, o.Th12.Id));
        Assert.Equal(0L, await E.NoticesOfTypeAsync(fx, o.W.Org, OotNotice));
        await E.SameNotFoundAsync(() => o.W.Ravi.GetAsync($"{AssetsApi}/{Guid.CreateVersion7()}"), () => o.W.Ravi.GetAsync($"{AssetsApi}/{o.Th12.Id}"), "Ravi reads TH-12");
        await R9Calc.OkAsync(await o.W.Priya.GetAsync($"{AssetsApi}/{o.Th12.Id}"), "control: Priya reads TH-12");
    }
}
