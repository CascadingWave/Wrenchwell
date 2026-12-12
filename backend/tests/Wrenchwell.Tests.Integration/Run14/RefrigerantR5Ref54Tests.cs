using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R5;
using static Wrenchwell.Tests.Integration.Run14.R14R5Plan;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R5, REF-54 (red first, PARTIAL; RR12, RR20; spec 2.4, 3.5): the schedule extension request (number 1 shows the clock R3's engine
/// started from the exceedance, number 2 starts ref84.second_industrial_request once from the exceedance date, number 3 is 422), the relief
/// request (ref84.relief_request 180 days from the plan date, started at draft create, late_flag after the due, never blocked); recording a
/// request moves no date and never says approved; official signing; replay, race and failing audit (seams P1 to P4 in R14R5Plan).
/// Lengths come from the shipped content (ContentInt), never a typed source number.
/// </summary>
public sealed class RefrigerantR5Ref54Tests(TestDatabase fx)
{
    [Fact] // REF-54-AC1: exceedance 31 Mar (R3's engine clock ref84.schedule_extension_request at the exceedance); Marcus drafts request number 1 on 10 Apr: no second clock, the draft shows the existing clock due 31 Oct (from 31 Mar, not 10 Apr); exceedance 31 Jul is due 7 months later with the month-end clamp
    public async Task REF54_AC1_GivenNumberOne_WhenDrafted_ThenExistingSevenMonthClock()
    {
        var p = await PlanWorldAsync(fx, "54a1", start: Date(3, 31));
        var months = ContentInt(ScheduleExtension, "value");
        var before = await OfCodeAsync(fx, p.Org, ScheduleExtension);
        var req = await RequestOk5Async(p, ScheduleExtType, Date(4, 10), number: 1);
        var after = await OfCodeAsync(fx, p.Org, ScheduleExtension);
        Assert.True(after.Count == 1, $"spec 3.5: one {ScheduleExtension} clock for the exceedance (number 1 starts nothing), before {before.Count}, after {after.Count}");
        Assert.Equal(p.Ex.ToString(), after[0].Subject);
        Assert.Equal([Ds(Date(3, 31)), Ds(Date(3, 31).AddMonths(months))], [after[0].Start, after[0].Due]);
        Assert.Contains(Ds(Date(3, 31).AddMonths(months)), await RecordTextAsync(p.Coord.Client, req), StringComparison.Ordinal);
        Assert.DoesNotContain(await ChainAsync(fx, p.Org, req), k => k.Code == ScheduleExtension);

        var q = await PlanWorldAsync(fx, "54a1b", start: Date(7, 31));
        _ = await RequestOk5Async(q, ScheduleExtType, Date(8, 5), number: 1);
        var k = (await OfCodeAsync(fx, q.Org, ScheduleExtension)).Single();
        Assert.Equal(Ds(Date(7, 31).AddMonths(months)), k.Due); // 29 Feb when Y + 1 is a leap year, else 28 Feb (AddMonths clamps to the month end)
    }

    [Fact] // REF-54-AC2: the plan signed 20 May; a relief draft on 1 Jun: ref84.relief_request due 16 Nov (180 days, day 0, last day inclusive) from the plan date; a draft on 20 Nov is accepted with late_flag true and a required late reason; nothing blocked
    public async Task REF54_AC2_GivenSignedPlan_WhenReliefDrafted_ThenDueFromPlanDateAndLateFlag()
    {
        var p = await PlanWorldAsync(fx, "54a2");
        var plan = await SignedPlanAsync(fx, p, Date(5, 20));
        var relief = await RequestOk5Async(p, ReliefType, Date(6, 1), plan: plan);
        var k = await ChainClockAsync(fx, p.Org, relief, ReliefRequest);
        Assert.Equal([Ds(Date(5, 20)), Ds(Date(5, 20).AddDays(ContentInt(ReliefRequest, "value")))], [k.Start, k.Due]);
        Assert.Contains($"relief:{plan}", (await OfCodeAsync(fx, p.Org, ReliefRequest)).Single().StartRef, StringComparison.Ordinal);
        Assert.NotEqual("true", await FieldAsync(fx, p.Org, relief, "late_flag"));

        var q = await PlanWorldAsync(fx, "54a2b");
        var plan2 = await SignedPlanAsync(fx, q, Date(5, 20));
        await IsCodeAsync(await NewRequestAsync(q.Coord.Client, q, ReliefType, Date(11, 20), plan: plan2), 422, "late_reason", "a late relief draft without a reason");
        var late = await RequestOk5Async(q, ReliefType, Date(11, 20), plan: plan2, lateReason: "Engineering review of the conversion ran long");
        Assert.Equal("true", await FieldAsync(fx, q.Org, late, "late_flag"));
        Assert.Equal(Ds(Date(5, 20).AddDays(ContentInt(ReliefRequest, "value"))), (await ChainClockAsync(fx, q.Org, late, ReliefRequest)).Due);
    }

    [Fact] // REF-54-AC3: exceedance 31 Jan and request number 1; a number 2 draft starts ref84.second_industrial_request once (start key second_request:<exceedance>, replays return it) due 9 months from 31 Jan (31 Oct, end_inclusive false); the first request's clock unchanged; number 3 is 422
    public async Task REF54_AC3_GivenSecondRequest_WhenDrafted_ThenNineMonthClockOnce()
    {
        var p = await PlanWorldAsync(fx, "54a3", start: Date(1, 31));
        _ = await RequestOk5Async(p, ScheduleExtType, Date(2, 5), number: 1);
        var first = await OfCodeAsync(fx, p.Org, ScheduleExtension);
        const string Op = "0192f0aa-5403-7000-8000-000000000001";
        Now = T(Date(2, 6), 9);
        var two = R9Calc.Id(await R12Rec.CreatedAsync(await NewRequestAsync(p.Coord.Client, p, ScheduleExtType, Date(2, 6), number: 2, op: Op), "request number 2"));
        Is(await NewRequestAsync(p.Coord.Client, p, ScheduleExtType, Date(2, 6), number: 2, op: Op), HttpStatusCode.OK, "the replay of number 2");
        var second = await OfCodeAsync(fx, p.Org, SecondIndustrial);
        Assert.True(second.Count == 1, $"spec 3.5: one {SecondIndustrial} clock, found {second.Count}");
        Assert.Contains($"second_request:{p.Ex}", second[0].StartRef, StringComparison.Ordinal);
        Assert.Equal(two.ToString(), second[0].Subject);
        // F1432 (Developer decision, disclosed test alignment): ref84.second_industrial_request is end_inclusive false ("before the end of the ninth
        // month", R3 spec 2.2): the last valid day is the day before 9 months from 31 Jan, as the unit pin
        Assert.Equal([Ds(Date(1, 31)), Ds(Date(1, 31).AddMonths(ContentInt(SecondIndustrial, "value")).AddDays(-1))], [second[0].Start, second[0].Due]);
        Assert.Equal(first.Select(k => k.Due), (await OfCodeAsync(fx, p.Org, ScheduleExtension)).Select(k => k.Due));
        Assert.Equal(2L, await RecCountAsync(fx, p.Org, ScheduleExtType));
        Assert.Equal(422, (int)(await NewRequestAsync(p.Coord.Client, p, ScheduleExtType, Date(2, 7), number: 3)).StatusCode);
    }

    [Fact] // REF-54-AC4: a signed relief request and a signed schedule extension request: the repair clock, the plan completion clock and the inspection schedule keep their due dates; the records read "no EPA notice recorded" and never "approved" or "granted"
    public async Task REF54_AC4_GivenSignedRequests_WhenRecorded_ThenNothingMovesNoApprovalWords()
    {
        var p = await PlanWorldAsync(fx, "54a4");
        var plan = await SignedPlanAsync(fx, p, Date(5, 20));
        var dues = (await ClocksAsync(fx, p.Org)).ToDictionary(k => k.Id, k => k.Due);
        var instances = string.Join(",", (await InstancesAsync(fx, p.Org, p.L.A, InspectionRecType)).Select(i => i.Next));
        var relief = await RequestOk5Async(p, ReliefType, Date(6, 1), plan: plan);
        await R9Calc.OkAsync(await OfficialSignAsync(fx, p.Official, relief, Date(6, 2)), "Rita signs the relief request");
        var ext = await RequestOk5Async(p, ScheduleExtType, Date(6, 3), number: 1);
        await R9Calc.OkAsync(await OfficialSignAsync(fx, p.Official, ext, Date(6, 4)), "Rita signs the extension request");
        foreach (var k in await ClocksAsync(fx, p.Org))
            if (dues.TryGetValue(k.Id, out var due)) Assert.True(due == k.Due, $"spec 3.5: {k.Code} keeps its due {due}, now {k.Due}");
        Assert.Equal(instances, string.Join(",", (await InstancesAsync(fx, p.Org, p.L.A, InspectionRecType)).Select(i => i.Next)));
        foreach (var r in new[] { relief, ext })
        {
            var text = await RecordTextAsync(p.Coord.Client, r);
            Assert.Contains(NoEpaNoticeText, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("approved", text.Replace("\"approve\"", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("granted", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // REF-54-AC5: Dev (pack_records.sign) signs a request: 403 template_required; Rita signs: locked; Bravo and Ravi (Plant 2 only) open the request: the unknown 404 body; NC1 Marcus reads 200, NC2 Rita signs 200
    public async Task REF54_AC5_GivenPlannerOfficialAndOtherOrg_WhenSigningReading_ThenTemplateAndSame404()
    {
        var p = await PlanWorldAsync(fx, "54a5", alsoPlant2: true);
        var ext = await RequestOk5Async(p, ScheduleExtType, Date(4, 10), number: 1);
        var dev = await DevAsync(fx, p.L);
        await IsCodeAsync(await OfficialSignAsync(fx, dev, ext, Date(4, 11)), 403, R12Rec.TemplateRequired, "Dev signs the request");
        Assert.Equal(0L, await LockedAsync(fx, p.Org, ext));
        await R9Calc.OkAsync(await OfficialSignAsync(fx, p.Official, ext, Date(4, 11)), "NC2: Rita signs");
        Assert.Equal(1L, await LockedAsync(fx, p.Org, ext));
        var bravo = await BravoWorldAsync(fx, "54a5");
        // Developer (disclosed, F1447): the AC is a SIGNER of another site getting the unknown 404 on a Plant 1 request; a person with no sign verb at all
        // is refused 403 at the route (F1444, the SAF-43 AC2 / Run 9 R4-C rule), so Ravi holds pack_records.sign at Plant 2 in this test's own role
        var ravi = await WithVerbsAsync(fx, p.L.W, "RaviSigner", [p.L.W.Plant2], [.. CoordinatorVerbs, "clocks.view", "work_orders.view", "pack_records.sign"]);
        foreach (var (who, client) in new[] { ("Bravo", bravo.Dana), ("Ravi", ravi.Client) })
        {
            await SameNotFoundAsync(() => client.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => client.GetAsync($"{R2Pack.PackRecords}/{ext}"), $"{who} opens the request");
            await SameNotFoundAsync(() => R3Sig.PostSigAsync(client, Guid.CreateVersion7(), R3Sig.SigBody(1, 1, fx.Password, null)), () => R3Sig.PostSigAsync(client, ext, R3Sig.SigBody(1, 1, fx.Password, null)),
                $"{who} signs the request");
        }

        _ = await R2Pack.GetAsync(p.Coord.Client, ext); // NC1
        // F1437 (Developer decision, disclosed test alignment; F1430 = F1105): a sync or import replay under a person's id that cannot see the request gets the unknown 404; non-person kinds stay 403
        await NonPersonsRefusedOrHiddenAsync(p.Org, "RecordSignatureService", "SignAsync", new { slotNo = 1, password = fx.Password }, [ext], "sign a request");
    }

    [Fact] // REF-54-AC6: the create five times with one client operation key: one record and one clock; two coordinators create number 1 for the same exceedance at once: one record, the other 409 request_exists; with records.packrecord.created refused the relief draft and its clock are rolled back
    public async Task REF54_AC6_GivenReplayRaceAndFailingAudit_WhenCreating_ThenOnce()
    {
        var p = await PlanWorldAsync(fx, "54a6");
        var plan = await SignedPlanAsync(fx, p, Date(5, 20));
        const string Op = "0192f0aa-5406-7000-8000-000000000001";
        var answers = new List<HttpResponseMessage>();
        for (var i = 0; i < 5; i++) answers.Add(await NewRequestAsync(p.Coord.Client, p, ReliefType, Date(6, 1), plan: plan, op: Op));
        Assert.Equal(HttpStatusCode.Created, answers[0].StatusCode);
        Assert.All(answers.Skip(1), r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1L, await RecCountAsync(fx, p.Org, ReliefType));
        Assert.Single(await OfCodeAsync(fx, p.Org, ReliefRequest));

        var coord2 = await CoordAsync(fx, p.L, "Elena5");
        Now = T(Date(6, 2), 9);
        var both = await Task.WhenAll(NewRequestAsync(p.Coord.Client, p, ScheduleExtType, Date(6, 2), number: 1), NewRequestAsync(coord2.Client, p, ScheduleExtType, Date(6, 2), number: 1));
        Assert.Single(both, r => r.IsSuccessStatusCode);
        var loser = both.Single(r => !r.IsSuccessStatusCode);
        await IsCodeAsync(loser, 409, RequestExists, "the second number-1 request");
        Assert.Equal(1L, await RecCountAsync(fx, p.Org, ScheduleExtType));
        Assert.Contains($"request:{p.Ex}:1", (await RecRowsAsync(fx, p.Org, ScheduleExtType)).Single(), StringComparison.Ordinal);

        var q = await PlanWorldAsync(fx, "54a6b");
        var plan2 = await SignedPlanAsync(fx, q, Date(5, 20));
        var clocks = await ClockRowCountAsync(fx, q.Org);
        var res = await R9Calc.WithAuditRefusedAsync(fx, q.Org, PackRecordCreated, () => NewRequestAsync(q.Coord.Client, q, ReliefType, Date(6, 1), plan: plan2));
        Assert.False(res.IsSuccessStatusCode, $"the create fails with its audit row refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await RecCountAsync(fx, q.Org, ReliefType));
        Assert.Equal(clocks, await ClockRowCountAsync(fx, q.Org));
    }
}
