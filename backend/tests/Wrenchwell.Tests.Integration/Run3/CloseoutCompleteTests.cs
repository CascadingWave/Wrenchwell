using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6a, completion through the closeout service (WO12 + V1): the closeout level drives the required data (WOM-03 AC2, AC5),
/// failure data per asset line at breakdown (WOM-20 AC1-AC5), the explicit finding, the "what is missing" list in words. Contract
/// F91, F93, F97, F99; Closeout spec 4, 5, 8, 13. Routes and shapes: <see cref="R6aQa"/> H1-H3, H12, H16.
/// </summary>
public sealed class CloseoutCompleteTests(TestDatabase fx)
{
    private async Task<(WoQa.Ctx X, R3bQa.U Tec, Guid Wo, Guid Line)> CorrectiveAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await SignerAsync(fx, x, "TEC", "cor", x.O.Org.SiteId);
        var (asset, _) = await R4aQa.AssetAsync(x, "Corrective pump");
        var wo = await InProgressAsync(fx, x, tec, x.TypeCorrective, [asset]);
        var line = R5aQa.LineOf(await WoQa.ViewAsync(x.Admin, wo), asset);
        return (x, tec, wo, line);
    }

    [Fact] // WOM-20-AC1 / WOM-03-AC2 / F97: breakdown level (type corrective, unplanned): complete without the five required failure fields is refused naming each; nothing stored; once all are chosen it completes and exactly one failure_recorded is audited
    public async Task WOM20_AC1_GivenBreakdownOrder_WhenCompletedWithoutFailureData_ThenEachFieldNamedThenOneFailureRecorded()
    {
        var (x, tec, wo, line) = await CorrectiveAsync("r6a-co-fail");
        var picks = await PicksAsync(tec.Client, x.S.PumpClass);

        await RefusedMissingAsync(await CompleteAsync(tec.Client, wo, Closeout()), "complete with no failure data", [FailureRequiredCode, CloseoutMissingCode],
            "observed", "cause", "component", "detected", "remedy");
        await RefusedMissingAsync(await CompleteAsync(tec.Client, wo, Closeout(failures: [Failure(line, picks, kinds: ["observed_failure", "cause", "remedy"])])),
            "complete with three of five", [FailureRequiredCode, CloseoutMissingCode], "component", "detected");
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));
        Assert.Equal(0L, await CloseoutRowsAsync(fx, x.Org, wo));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, WoFailureRecorded, wo));

        await CompleteOkAsync(tec.Client, wo, Closeout(failures: [Failure(line, picks)]));

        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoFailureRecorded, wo));
        var row = await LineRowAsync(fx, x.Org, line);
        Assert.Equal(picks.First["observed_failure"].ToString(), (string?)row["observed_failure_id"]);
        Assert.Equal(picks.First["cause"].ToString(), (string?)row["cause_id"]);
        Assert.Equal(picks.First["failed_component"].ToString(), (string?)row["failed_component_id"]);
        Assert.Equal(picks.First["how_detected"].ToString(), (string?)row["how_detected_id"]);
        Assert.Equal(picks.First["remedy"].ToString(), (string?)row["remedy_id"]);
        Assert.Null((string?)row["mechanism_id"]); // optional, nothing pre-selected
        Assert.True((bool?)row["failure_time_unknown"] ?? false, "Unknown failure time recorded explicitly");
        var c = await CloseoutRowAsync(fx, x.Org, wo);
        Assert.Equal("breakdown", (string?)c["level"]);
        Assert.Equal("found", (string?)c["finding"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)c["what_was_done"]));
    }

    [Fact] // WOM-03-AC2 / closeout spec 5: breakdown also requires what was done; the refusal names it
    public async Task WOM03_AC2_GivenBreakdownOrder_WhenWhatWasDoneBlank_ThenRefusedNamingIt()
    {
        var (x, tec, wo, line) = await CorrectiveAsync("r6a-co-wwd");
        var picks = await PicksAsync(tec.Client, x.S.PumpClass);

        var res = await CompleteAsync(tec.Client, wo, Closeout(whatWasDone: "   ", failures: [Failure(line, picks)]));
        var text = await BodyAsync(res);
        Assert.True(res.StatusCode is HttpStatusCode.Conflict or (HttpStatusCode)422, $"what was done blank: {(int)res.StatusCode} {text}");
        Assert.Contains("whatWasDone", text.Replace("what_was_done", "whatWasDone", StringComparison.Ordinal).Replace("What was done", "whatWasDone", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));
    }

    [Fact] // WOM-20-AC2 / WOM-03-AC2 / AC5 / PD2: routine level asks no failure coding: the closeout view requires none and lists nothing missing; completion stores no failure value and no failure_recorded
    public async Task WOM20_AC2_GivenRoutineOrder_WhenCompleted_ThenNoFailureFieldRequiredOrStored()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-co-routine");
        var tec = await SignerAsync(fx, x, "TEC", "rtn", x.O.Org.SiteId);
        var (asset, _) = await R4aQa.AssetAsync(x, "Routine fan");
        var wo = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [asset]);
        var line = R5aQa.LineOf(await WoQa.ViewAsync(x.Admin, wo), asset);

        var before = await CloseoutOkAsync(tec.Client, wo);
        Assert.False((bool?)before["failureRequired"] ?? false, "routine: failure data not required");
        Assert.Equal("routine", (string?)before["level"]);
        Assert.DoesNotContain("observed", MissingText(before), StringComparison.OrdinalIgnoreCase);

        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found", whatWasDone: null));

        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
        var row = await LineRowAsync(fx, x.Org, line);
        foreach (var col in new[] { "observed_failure_id", "cause_id", "mechanism_id", "failed_component_id", "how_detected_id", "remedy_id" }) Assert.Null((string?)row[col]);
        Assert.Equal(0L, await AuditAsync(fx, x.Org, WoFailureRecorded, wo));
        var c = await CloseoutRowAsync(fx, x.Org, wo);
        Assert.Equal("routine", (string?)c["level"]);
        Assert.Equal("nothing_found", (string?)c["finding"]);
        Assert.Equal(tec.Id.ToString(), (string?)c["completed_by"]);
    }

    [Fact] // WOM-20-AC3 / closeout spec 8.3: a class with no list falls back to the generic list plus "other" for every kind; "other" text over 200 characters is refused inline; at 200 it is stored on the line
    public async Task WOM20_AC3_GivenClassWithoutList_WhenCloseoutOpens_ThenGenericPlusOtherAndOtherTextCapped()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-co-other");
        var tec = await SignerAsync(fx, x, "TEC", "oth", x.O.Org.SiteId);
        var (cls, asset, _) = await R4aQa.ClassAssetAsync(fx, x, "Unlisted class");
        var codes = await FailureCodesAsync(tec.Client, cls);
        foreach (var kind in RequiredKinds)
        {
            var ofKind = codes.Where(v => (string?)v["kind"] == kind).ToList();
            Assert.True(ofKind.Count >= 2, $"{kind}: the generic list plus other ({ofKind.Count})");
            Assert.Contains(ofKind, v => (string?)v["code"] == "other");
            Assert.All(ofKind, v => Assert.True(v["assetClassId"] is null || (string?)v["assetClassId"] is null, $"{kind}: generic values only for a class without a list"));
            Assert.DoesNotContain(ofKind, v => ((bool?)v["selected"] ?? false) || ((bool?)v["default"] ?? false)); // nothing pre-selected
        }

        var wo = await InProgressAsync(fx, x, tec, x.TypeCorrective, [asset]);
        var line = R5aQa.LineOf(await WoQa.ViewAsync(x.Admin, wo), asset);
        var picks = await PicksAsync(tec.Client, cls);
        var tooLong = new string('x', OtherTextMax + 1);
        var res = await CompleteAsync(tec.Client, wo, Closeout(failures: [Failure(line, picks, otherText: new() { ["cause"] = tooLong })]));
        var text = await BodyAsync(res);
        Assert.True(res.StatusCode == (HttpStatusCode)422, $"other text over the cap: expected 422, got {(int)res.StatusCode}: {text}");
        Assert.Contains("OtherText", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));

        var atCap = new string('y', OtherTextMax);
        await CompleteOkAsync(tec.Client, wo, Closeout(failures: [Failure(line, picks, otherText: new() { ["cause"] = atCap })]));
        var row = await LineRowAsync(fx, x.Org, line);
        Assert.Equal(picks.Other["cause"].ToString(), (string?)row["cause_id"]);
        Assert.Equal(atCap, (string?)row["cause_other_text"]);
    }

    [Fact] // WOM-20-AC4: an Auditor and a view-only role cannot write failure data (403); organization B gets 404; a class-specific list of organization A is never offered to B
    public async Task WOM20_AC4_GivenAuditorViewOnlyAndOrgB_WhenWritingOrReadingFailureData_ThenRefusedAndIsolated()
    {
        var (x, tec, wo, line) = await CorrectiveAsync("r6a-co-perm");
        var picks = await PicksAsync(tec.Client, x.S.PumpClass);
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "aud");
        var viewer = await R3bQa.RoleUserAsync(fx, x, "view", "work_orders.view");
        var classCode = await R3.CreatedJsonAsync(await x.Admin.PostAsync(AdminFailureCodes,
            new { kind = "cause", code = "qa_" + Guid.NewGuid().ToString("N")[..6], label = "Org A class cause " + Guid.NewGuid().ToString("N")[..4], assetClassId = x.S.PumpClass }));
        var classCodeId = WoQa.Id(classCode);

        await WoQa.RefusedAsync(await CompleteAsync(aud.Client, wo, Closeout(failures: [Failure(line, picks)])), HttpStatusCode.Forbidden, null, "auditor completes");
        await WoQa.RefusedAsync(await CompleteAsync(viewer.Client, wo, Closeout(failures: [Failure(line, picks)])), HttpStatusCode.Forbidden, null, "view-only completes");
        var b = await WoQa.SetupAsync(fx, "r6a-co-perm-b");
        await WoQa.RefusedAsync(await CompleteAsync(b.Admin, wo, Closeout(failures: [Failure(line, picks)])), HttpStatusCode.NotFound, null, "org B completes");
        await WoQa.RefusedAsync(await CloseoutViewAsync(b.Admin, wo), HttpStatusCode.NotFound, null, "org B reads the closeout");
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));

        Assert.Contains(await FailureCodesAsync(tec.Client, x.S.PumpClass), v => WoQa.Id(v) == classCodeId);
        var bRes = await b.Admin.GetAsync($"{FailureCodes}?assetClassId={x.S.PumpClass}");
        Assert.True(bRes.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound, $"org B with A's class: {(int)bRes.StatusCode}");
        Assert.DoesNotContain(classCodeId.ToString(), await BodyAsync(bRes), StringComparison.Ordinal);
        Assert.DoesNotContain(classCodeId.ToString(), await BodyAsync(await b.Admin.GetAsync(FailureCodes)), StringComparison.Ordinal);
    }

    [Fact] // WOM-20-AC5 (server side) / MOB-24-AC3: a retried complete with the same client operation id answers the first result; one closeout row, one completed status event, one failure_recorded
    public async Task WOM20_AC5_GivenRetryWithSameOperationId_WhenCompletedTwice_ThenOneRecord()
    {
        var (x, tec, wo, line) = await CorrectiveAsync("r6a-co-retry");
        var picks = await PicksAsync(tec.Client, x.S.PumpClass);
        var op = Op();
        var body = Closeout(failures: [Failure(line, picks)]);

        await CompleteOkAsync(tec.Client, wo, body, op);
        await CompleteOkAsync(tec.Client, wo, body, op);

        Assert.Equal(1L, await CloseoutRowsAsync(fx, x.Org, wo));
        Assert.Equal(1L, await fx.StatusEventsAsync(x.Org, wo, "complete"));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoFailureRecorded, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoCompleted, wo));
    }

    [Fact] // MOB-24-AC3 / PD15 / closeout spec 4: the finding is explicit: no finding is pre-selected in the view and a complete without one is a 422 on "finding"
    public async Task MOB24_AC3_GivenNoFinding_WhenCompleted_ThenRefusedAndNothingPreselected()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-co-finding");
        var tec = await SignerAsync(fx, x, "TEC", "fnd", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [x.PlainAsset]);

        var view = await CloseoutOkAsync(tec.Client, wo);
        Assert.Null(Current(view));
        Assert.True(view["finding"] is null || (string?)view["finding"] is null, $"no pre-selected finding: {view.ToJsonString()}");

        await WoQa.FieldErrorAsync(await CompleteAsync(tec.Client, wo, Closeout(finding: null)), "finding", "complete without a finding");
        await WoQa.FieldErrorAsync(await CompleteAsync(tec.Client, wo, Closeout(finding: "maybe")), "finding", "complete with an unknown finding");
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));
        Assert.Equal(0L, await CloseoutRowsAsync(fx, x.Org, wo));
    }

    [Fact] // closeout spec 2(4) / 13 "What is missing": before completing a breakdown order the view lists the missing failure fields in words; a required step still pending is named and blocks the complete
    public async Task WOM03_AC2_GivenMissingData_WhenCloseoutViewed_ThenMissingListedInWordsAndPendingStepNamed()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-co-missing");
        var tec = await SignerAsync(fx, x, "TEC", "mis", x.O.Org.SiteId);
        var (t, _) = await R4aQa.PublishedAsync(x.Admin, R4aQa.Unique("Seal checklist"), [R4aQa.Step("check", "Leak test passed")]);
        var body = WoQa.NewWo(x, type: x.TypeCorrective, description: "Seal leaking at drive end");
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved", R4aQa.With(body, t));
        await R3bQa.AssignOkAsync(x.Admin, wo, [tec.Id], ack: true, reason: "QA set-up");
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start");

        var view = await CloseoutOkAsync(tec.Client, wo);
        Assert.True((bool?)view["failureRequired"] ?? false, "breakdown: failure data required");
        var missing = MissingText(view);
        foreach (var word in new[] { "observed", "cause", "component", "detected", "remedy", "Leak test passed" }) Assert.Contains(word, missing, StringComparison.OrdinalIgnoreCase);

        var line = R5aQa.LineOf(await WoQa.ViewAsync(x.Admin, wo), x.PlainAsset);
        var picks = await PicksAsync(tec.Client, x.S.PumpClass);
        await RefusedMissingAsync(await CompleteAsync(tec.Client, wo, Closeout(failures: [Failure(line, picks)])), "complete with a pending required step",
            [CloseoutMissingCode, "steps_incomplete", "wo_steps_incomplete"], "Leak test passed");
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));
    }

    [Fact] // closeout spec 8.1 / F97: regulated_inspection requires failure data only for an asset whose outcome is failed; the other line needs none
    public async Task WOM20_GivenRegulatedInspectionWithOneFailedAsset_WhenCompleted_ThenFailureDataRequiredForThatLineOnly()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-co-regulated");
        var tec = await SignerAsync(fx, x, "TEC", "ins", x.O.Org.SiteId);
        var (good, _) = await R4aQa.AssetAsync(x, "Inspected hoist ok");
        var (bad, _) = await R4aQa.AssetAsync(x, "Inspected hoist failed");
        var wo = await InProgressAsync(fx, x, tec, x.TypeInspection, [good, bad]);
        var view = await WoQa.ViewAsync(x.Admin, wo);
        var goodLine = R5aQa.LineOf(view, good);
        var badLine = R5aQa.LineOf(view, bad);
        await WoQa.OkAsync(await R5aQa.OutcomeAsync(fx, tec.Client, x.Org, wo, badLine, "failed", failureTimeUnknown: true), "outcome failed");
        var picks = await PicksAsync(tec.Client, x.S.PumpClass);

        var refused = await RefusedMissingAsync(await CompleteAsync(tec.Client, wo, Closeout()), "regulated inspection with a failed asset", [FailureRequiredCode, CloseoutMissingCode], "observed");
        Assert.Contains(badLine.ToString(), refused, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(goodLine.ToString(), refused, StringComparison.OrdinalIgnoreCase);

        await CompleteOkAsync(tec.Client, wo, Closeout(failures: [Failure(badLine, picks)]));
        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
        Assert.Null((string?)(await LineRowAsync(fx, x.Org, goodLine))["observed_failure_id"]);
    }

    [Fact] // contract "Existing complete transition": the closeout level guards always apply: the old POST /transitions complete on a breakdown order without failure data never completes it (409 use_closeout, or delegated and refused for the missing data)
    public async Task WOM03_AC2_GivenOldCompleteTransition_WhenBreakdownWithoutFailureData_ThenNotCompleted()
    {
        var (x, tec, wo, _) = await CorrectiveAsync("r6a-co-legacy");

        // the OLD transition route itself (R4aQa.CompleteAsync now goes through /closeout, F103)
        var res = await WoQa.MoveAsync(tec.Client, wo, WoQa.Transition("complete", WoQa.Rv(await WoQa.ViewAsync(tec.Client, wo))));
        var text = await BodyAsync(res);
        Assert.True(res.StatusCode is HttpStatusCode.Conflict or (HttpStatusCode)422, $"old complete route: expected 409/422, got {(int)res.StatusCode}: {text}");
        var code = (string?)(JsonNode.Parse(text) as JsonObject)?["code"];
        Assert.True(code is UseCloseoutCode or FailureRequiredCode or CloseoutMissingCode, $"old complete route code: {text}");
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));
        Assert.Equal(0L, await CloseoutRowsAsync(fx, x.Org, wo));
    }

    [Fact] // F97 / closeout spec 8.4: retired failure codes are not offered for new picks but stay on old orders; the admin list has a retire action and no delete
    public async Task WOM20_GivenRetiredCode_WhenListed_ThenNotOfferedButKeptOnOldOrder()
    {
        var (x, tec, wo, line) = await CorrectiveAsync("r6a-co-retire");
        var made = WoQa.Id(await R3.CreatedJsonAsync(await x.Admin.PostAsync(AdminFailureCodes,
            new { kind = "remedy", code = "qa_" + Guid.NewGuid().ToString("N")[..6], label = "Replaced the gland packing " + Guid.NewGuid().ToString("N")[..4], assetClassId = (Guid?)null })));
        var picks = await PicksAsync(tec.Client, x.S.PumpClass);
        var f = Failure(line, picks);
        f["remedyId"] = made;
        await CompleteOkAsync(tec.Client, wo, Closeout(failures: [f]));

        await WoQa.OkAsync(await x.Admin.PostAsync($"{AdminFailureCodes}/{made}/retire", new { reason = "Merged into Repacked" }), "retire");
        Assert.DoesNotContain(await FailureCodesAsync(tec.Client, x.S.PumpClass), v => WoQa.Id(v) == made && ((bool?)v["active"] ?? true));
        Assert.Equal(made.ToString(), (string?)(await LineRowAsync(fx, x.Org, line))["remedy_id"]);
        var del = await x.Admin.SendAsync(HttpMethod.Delete, $"{AdminFailureCodes}/{made}", null);
        Assert.True(del.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"no delete route: {(int)del.StatusCode}");
        await WoQa.RefusedAsync(await tec.Client.PostAsync($"{AdminFailureCodes}/{made}/retire", new { reason = "x" }), HttpStatusCode.Forbidden, null, "technician retires");
    }
}
