using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R4, REF-46 (red first, NET-NEW; RR16, RC7; spec 2.3, 3.3, 4.8): the extension request record, the cap clock started by the
/// delivery entry (length from the second input, cap from the start, the chain's variant cap), the estimate notice clock, and the recorded
/// submission that moves the repair due with NO approver (work_order_clock_extension status recorded) when on time and within the cap; late
/// is flagged and moves nothing; beyond the cap is 422; other conditions carry no cap; the core flow stays refused; person-only, replay,
/// race and isolation. Wording: "no EPA notice recorded", never approved.
/// </summary>
public sealed class RefrigerantR4Ref46Tests(TestDatabase fx)
{
    private static JsonLines Lines(System.Text.Json.Nodes.JsonObject j) => new(j.ToJsonString());

    private sealed record JsonLines(string Text)
    {
        public bool Has(string s) => Text.Contains(s, StringComparison.Ordinal);
    }

    [Fact] // REF-46-AC1: components_unavailable: promised 20 May gives cap 19 Jun "based on promised date"; delivered 18 May stores the lines length 17 Jun (18 May + 30), cap 28 Aug (1 Mar + 180, content), applies 17 Jun, the rule that won; the lines are on the delivery entry
    public async Task REF46_AC1_GivenComponents_WhenPromisedThenDelivered_ThenCapLines()
    {
        var c = await ChainWorldAsync(fx, "46a1");
        Now = T(Date(3, 10), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, Components);
        var promised = Lines(await R9Calc.OkAsync(await DeliveryAsync(c.L.Dana, req, Date(5, 20), null), "promised"));
        Assert.True(promised.Has(Ds(Date(5, 20).AddDays(ContentInt(CapComponents, "value")))) && promised.Has("based on promised date"), promised.Text);
        Now = T(Date(5, 18), 15);
        var delivered = Lines(await R9Calc.OkAsync(await DeliveryAsync(c.L.Dana, req, Date(5, 20), Date(5, 18)), "delivered"));
        Assert.True(delivered.Has(Ds(Date(6, 17))) && delivered.Has(Ds(Date(3, 1).AddDays(ContentInt(CapComponents, "cap_days")))), delivered.Text);
        Assert.Equal(Ds(Date(8, 28)), Ds(Date(3, 1).AddDays(ContentInt(CapComponents, "cap_days"))));
        var entries = await EntryRowsAsync(fx, c.L.Org, req, "delivery");
        Assert.Contains(entries, e => e.Contains(Ds(Date(6, 17)), StringComparison.Ordinal) && e.Contains(Ds(Date(8, 28)), StringComparison.Ordinal));
        var cap = (await ChainAsync(fx, c.L.Org, req)).Single(k => k.Code == CapComponents);
        Assert.Equal([Ds(Date(3, 1)), Ds(Date(5, 18)), Ds(Date(6, 17))], [cap.Start, cap.SecondInput, cap.Due]);
        Assert.True(await AuditAsync(fx, c.L.Org, DeliveryRecorded) >= 2, "each delivery entry is audited");
    }

    [Fact] // REF-46-AC2: the request clock due 31 Mar and a request submission on 3 Apr (day 33) with estimate 15 Jun: late true, moved false, the repair due still 31 Mar, the request clock closed with the lateness, submission_recorded late true, the read says "no EPA notice recorded"
    public async Task REF46_AC2_GivenLateSubmission_WhenRecorded_ThenFlaggedNotMoved()
    {
        var c = await ChainWorldAsync(fx, "46a2");
        Now = T(Date(3, 10), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, OtherLaw);
        var window = (await ChainAsync(fx, c.L.Org)).Single(k => k.Code == ExtensionRequest);
        Assert.Equal(Ds(Date(3, 31)), window.Due);
        Now = T(Date(4, 3), 9);
        var j = await R9Calc.OkAsync(await SubmitAsync(c.L.Dana, req, "request", Date(4, 3), Date(6, 15)), "the late submission");
        Assert.Equal(["true", "false"], [R9Calc.S(j, "late"), R9Calc.S(j, "movedDue")]);
        Assert.Equal(Ds(Date(3, 31)), (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Due);
        Assert.Contains((await ChainAsync(fx, c.L.Org)).Single(k => k.Id == window.Id).Status, new[] { "closed", "satisfied" });
        Assert.Contains("true", await AuditTextAsync(fx, c.L.Org, SubmissionRecorded), StringComparison.Ordinal);
        var read = (await R9Calc.OkAsync(await c.L.Dana.GetAsync(RequestPath(req)), "the request read")).ToJsonString();
        Assert.Contains(NoEpaNotice, read, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?i)\bapproved\b|\bgranted\b", read);
    }

    [Fact] // REF-46-AC3: on 25 Mar an on-time request submission (channel the EPA reporting portal, no EPA notice) with estimate 15 Jun inside the cap: the repair due moves to 15 Jun, one extension row status recorded, submitted_on 25 Mar, the request record, no approver, clocks.extension.recorded, the old due visible, the request clock satisfied, no "approved"
    public async Task REF46_AC3_GivenOnTimeSubmission_WhenRecorded_ThenDueMovedNoApprover()
    {
        var c = await ChainWorldAsync(fx, "46a3");
        Now = T(Date(3, 20), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, Components);
        await R9Calc.OkAsync(await DeliveryAsync(c.L.Dana, req, Date(5, 20), null), "promised (cap 19 Jun from the promised date)");
        Now = T(Date(3, 25), 9);
        var j = await R9Calc.OkAsync(await SubmitAsync(c.L.Dana, req, "request", Date(3, 25), Date(6, 15)), "the on-time submission");
        Assert.Equal(["false", "true", Ds(Date(6, 15))], [R9Calc.S(j, "late"), R9Calc.S(j, "movedDue"), R9Calc.S(j, "newDue")]);
        var repair = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal(Ds(Date(6, 15)), repair.Due);
        var ext = (await ExtensionsAsync(fx, c.L.Org, repair.Id)).Single().Split('|');
        Assert.Equal(["recorded", Ds(Date(6, 15)), req.ToString(), Ds(Date(3, 25)), string.Empty], ext[..5]);
        // M239 (QA H18): the cap the new due was checked against (promised 20 May + the content length, the lesser of the two) and the request window clock
        Assert.Equal(Ds(Date(5, 20).AddDays(ContentInt(CapComponents, "value"))), ext[5]);
        Assert.Equal((await ChainAsync(fx, c.L.Org)).Single(k => k.Code == ExtensionRequest).Id.ToString(), ext[6]);
        Assert.Equal(1L, await AuditAsync(fx, c.L.Org, ExtensionRecorded));
        Assert.Contains(Ds(Date(3, 31)), ClockOf(await DetailAsync(c.L.Dana, c.Record), Repair)!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("satisfied", (await ChainAsync(fx, c.L.Org)).Single(k => k.Code == ExtensionRequest).Status);
        Assert.DoesNotMatch(@"(?i)\bapproved\b", (await R9Calc.OkAsync(await c.L.Dana.GetAsync(RequestPath(req)), "read")).ToJsonString());
    }

    [Fact] // REF-46-AC4: an on-time submission beyond the cap is 422 beyond_cap naming the cap date, no move, no extension row; with the shutdown variant (cap 270 from content: 26 Nov) and delivery on 10 Nov the cap that applies is 26 Nov and an estimate of 26 Nov is accepted
    public async Task REF46_AC4_GivenBeyondCap_WhenSubmitted_ThenRefusedVariantCap()
    {
        var c = await ChainWorldAsync(fx, "46a4");
        Now = T(Date(3, 20), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, Components);
        await R9Calc.OkAsync(await DeliveryAsync(c.L.Dana, req, Date(5, 20), null), "promised");
        Now = T(Date(3, 25), 9);
        var res = await SubmitAsync(c.L.Dana, req, "request", Date(3, 25), Date(6, 30));
        await IsCodeAsync(res, 422, BeyondCap, "beyond the cap");
        Assert.Contains(Ds(Date(6, 19)), await BodyAsync(res), StringComparison.Ordinal);
        Assert.Equal(Ds(Date(3, 31)), (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Due);
        Assert.Empty(await ExtensionsAsync(fx, c.L.Org, c.Repair.Id));

        var v = await ChainWorldAsync(fx, "46a4b");
        await R12Rec.CreatedAsync(await DecideExAsync(v.L.Dana, v.Record, "shutdown_required", "approved", "Rack feeds the blast freezer; shutdown required for the repair"), "variant");
        Now = T(Date(3, 20), 9);
        var vreq = await RequestOkAsync(v.L.Dana, v.Record, Components);
        Now = T(Date(11, 10), 15);
        var lines = await R9Calc.OkAsync(await DeliveryAsync(v.L.Dana, vreq, null, Date(11, 10)), "delivered 10 Nov");
        Assert.Contains(Ds(Date(11, 26)), lines.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(Ds(Date(12, 10)), lines.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(Ds(Date(11, 26)), (await ChainAsync(fx, v.L.Org, vreq)).Single(k => k.Code == CapComponents).Due);
        await R9Calc.OkAsync(await SubmitAsync(v.L.Dana, vreq, "request", Date(6, 20), Date(11, 26)), "an estimate on the cap");
        Assert.Equal(Ds(Date(11, 26)), (await ChainClockAsync(fx, v.L.Org, v.Record, Repair)).Due);
    }

    [Fact] // REF-46-AC5: condition other_law_makes_repair_impossible: an on-time submission with estimate 30 Sep computes no cap ("to the extent needed"), the repair due moves to 30 Sep; the delivery route is 422
    public async Task REF46_AC5_GivenOtherCondition_WhenSubmitted_ThenNoCap()
    {
        var c = await ChainWorldAsync(fx, "46a5");
        Now = T(Date(3, 20), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, OtherLaw);
        Is(await DeliveryAsync(c.L.Dana, req, Date(5, 20), null), HttpStatusCode.UnprocessableEntity, "the delivery route for another condition");
        var j = await R9Calc.OkAsync(await SubmitAsync(c.L.Dana, req, "request", Date(3, 20), Date(9, 30)), "on time");
        Assert.True(j["capDate"] is null || R9Calc.S(j, "capDate") == "null", "no cap: " + j.ToJsonString());
        Assert.Equal(Ds(Date(9, 30)), (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Due);
        Assert.Contains("to the extent needed", (await R9Calc.OkAsync(await c.L.Dana.GetAsync(RequestPath(req)), "read")).ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // REF-46-AC6: an extension recorded to 15 Jun, an estimate_change to 10 Jul on 1 Jun: the notice clock starts 1 Jun, due 1 Jul (content); an estimate_notice submission on 20 Jun inside the notice clock moves the repair due to 10 Jul
    public async Task REF46_AC6_GivenEstimateChange_WhenNoticeSubmitted_ThenMoved()
    {
        var c = await ChainWorldAsync(fx, "46a6");
        Now = T(Date(3, 20), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, OtherLaw);
        await R9Calc.OkAsync(await SubmitAsync(c.L.Dana, req, "request", Date(3, 20), Date(6, 15)), "to 15 Jun");
        Now = T(Date(6, 1), 9);
        await R12Rec.CreatedAsync(await EstimateAsync(c.L.Dana, req, Date(7, 10)), "the estimate change");
        var notice = (await ChainAsync(fx, c.L.Org)).Single(k => k.Code == EstimateNotice);
        Assert.Equal([Ds(Date(6, 1)), Ds(Date(6, 1).AddDays(ContentInt(EstimateNotice, "value")))], [notice.Start, notice.Due]);
        Now = T(Date(6, 20), 9);
        await R9Calc.OkAsync(await SubmitAsync(c.L.Dana, req, "estimate_notice", Date(6, 20), Date(7, 10)), "the notice");
        Assert.Equal(Ds(Date(7, 10)), (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Due);
        Assert.Equal(1L, await AuditAsync(fx, c.L.Org, EstimateChanged));
    }

    [Fact] // REF-46-AC7: Tom (no refrigerant.edit) gets 403 on a submission; an API key and a rule are refused with action_refused; the core review-task extension is refused "allows no extensions"; no due moves
    public async Task REF46_AC7_GivenNoVerbKeyRuleCore_WhenSubmitting_ThenRefused()
    {
        var c = await ChainWorldAsync(fx, "46a7");
        Now = T(Date(3, 20), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, OtherLaw);
        var tom = await TomAsync(fx, c.L);
        Is(await SubmitAsync(tom.Client, req, "request", Date(3, 20), Date(6, 15)), HttpStatusCode.Forbidden, "Tom");
        await KeyRefusedAsync(fx, c.L, $"{RequestPath(req)}/submissions", new { submissionKind = "request", submittedOn = Ds(Date(3, 20)), channel = "gateway", estimatedCompletionOn = Ds(Date(6, 15)) },
            "an API key");
        await NonPersonsRefusedAsync(c.L.Org, "ExtensionRequestService", "RecordSubmissionAsync",
            new { submissionKind = "request", submittedOn = Ds(Date(3, 20)), channel = "rule", estimatedCompletionOn = Ds(Date(6, 15)) }, [req], "record a submission");
        Assert.True(await AuditAsync(fx, c.L.Org, ActionRefused) >= 5, "action_refused per refusal");
        var core = await c.L.Dana.PostAsync(ReviewExtensionPath(c.Repair.Task), new Dictionary<string, object?> { ["newDueLocalDate"] = Ds(Date(6, 15)), ["reason"] = "Core flow" });
        Assert.Contains("allows no extensions", await BodyAsync(core), StringComparison.Ordinal);
        Assert.Equal(Ds(Date(3, 31)), (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Due);
    }

    [Fact] // REF-46-AC8: the submission sent twice with one operation id: one extension row (stored result); two persons recording the same submission at once: one row, the other 409 duplicate_submission; Ravi and Nadia the same 404 body on the submission and the read; NC1 Elena records 200; NC2 Marcus reads the request 200
    public async Task REF46_AC8_GivenReplayRaceOtherSiteOrg_WhenSubmitting_ThenOnceAnd404()
    {
        var c = await ChainWorldAsync(fx, "46a8", alsoPlant2: true);
        Now = T(Date(3, 20), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, OtherLaw);
        var op = Guid.NewGuid().ToString();
        await R9Calc.OkAsync(await SubmitAsync(c.L.Dana, req, "request", Date(3, 20), Date(6, 15), op: op), "first");
        Is(await SubmitAsync(c.L.Dana, req, "request", Date(3, 20), Date(6, 15), op: op), HttpStatusCode.OK, "replay");
        Assert.Single(await ExtensionsAsync(fx, c.L.Org, c.Repair.Id));

        var r = await ChainWorldAsync(fx, "46a8b");
        Now = T(Date(3, 20), 9);
        var rreq = await RequestOkAsync(r.L.Dana, r.Record, OtherLaw);
        var elena = await ElenaAsync(fx, r.L);
        var both = await Task.WhenAll(SubmitAsync(r.L.Dana, rreq, "request", Date(3, 20), Date(6, 15)), SubmitAsync(elena.Client, rreq, "request", Date(3, 20), Date(6, 15)));
        Assert.Single(both, x => x.IsSuccessStatusCode);
        await IsCodeAsync(both.Single(x => !x.IsSuccessStatusCode), 409, DuplicateSubmission, "the second recorder");
        Assert.Single(await ExtensionsAsync(fx, r.L.Org, r.Repair.Id));

        var ravi = await RaviAsync(fx, c.L);
        var bravo = await BravoWorldAsync(fx, "46a8");
        foreach (var (who, client) in new[] { ("Ravi", ravi.Client), ("Nadia", bravo.Dana) })
        {
            await SameNotFoundAsync(() => client.GetAsync(RequestPath(Guid.CreateVersion7())), () => client.GetAsync(RequestPath(req)), $"{who} reads the request");
            await SameNotFoundAsync(() => SubmitAsync(client, Guid.CreateVersion7(), "estimate_notice", Date(3, 21), Date(6, 20)), () => SubmitAsync(client, req, "estimate_notice", Date(3, 21), Date(6, 20)),
                $"{who} records a submission");
        }

        var elenaA = await ElenaAsync(fx, c.L);
        await R12Rec.CreatedAsync(await EstimateAsync(elenaA.Client, req, Date(7, 1)), "NC1: Elena records at Harbor");
        var marcus = await MarcusAsync(fx, c.L);
        await R9Calc.OkAsync(await marcus.Client.GetAsync(RequestPath(req)), "NC2: Marcus reads the request");
    }
}
