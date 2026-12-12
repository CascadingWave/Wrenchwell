using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R5, REF-52 (red first, PARTIAL, Should Pack-2; RR19, RR12, RR7; spec 2.4 ald_alert, 3.3): ald_alert is the single NON-regulated R5
/// type (a service account with pack_records.create may create it; source stamped manual or api from the actor kind); its on_create effect
/// starts R3's ref84.ald_calculation (30 days from the shipped file, day 0, last day inclusive) once through IReviewClockStarter from the
/// alert_at site-local date (start key ald_alert:&lt;record id&gt;); POST /ald-alerts/{id}/resolve is person-only with refrigerant.approve and
/// needs a stored run of the alert's appliance occurred on or after alert_at. QA seams beyond the R14R5 header: the alert record's asset is
/// the ALD and its appliance field the coupled appliance; the clock is the review-task clock whose task subject is the alert (R14R4.ChainAsync);
/// the resolve outcome is the hosting task's outcome (calculated | repaired_then_calculated); the resolve service is AldAlertService.ResolveAsync
/// (found by name, V6); overdue repeats are R4's OverdueClock job with notice type ref_ald_overdue for this template; a late alert carries
/// late_reason. AC1's "stored leak_rate_rolling run" is the world's annualized run (the series follows the site method; R2).
/// </summary>
public sealed class RefrigerantR5Ref52Tests(TestDatabase fx)
{
    private sealed record Alerting(LW L, Guid Ald, R2Pack.Person Marcus);

    /// <summary>RC-204 (the leak world appliance) covered by ALD-7 from Y-1-05-01; Marcus with refrigerant view, create and approve.</summary>
    private async Task<Alerting> AlertWorldAsync(string key, bool alsoPlant2 = false)
    {
        var l = await LeakWorldAsync(fx, "5" + key, alsoPlant2: alsoPlant2);
        var ald = await AldAsync(fx, l.W, "ALD-7", Ds(Date(11, 1, -2)));
        await R12Rec.CreatedAsync(await CoverAsync(fx, l.Dana, l.Org, ald, l.A, Ds(Date(5, 1, -1))), "ALD-7 covers RC-204");
        return new Alerting(l, ald, await CoordAsync(fx, l, "MarcusB", release: false));
    }

    private static int Length => ContentInt(AldCalculation, "value");

    private Task<HttpResponseMessage> NewAlertAsync(ApiClient c, Alerting a, DateTimeOffset at, Guid? appliance = null, string? lateReason = null, string? op = null)
    {
        var f = AlertFields(appliance ?? a.L.A, at, "evaporator coil, circuit B");
        f["late_reason"] = lateReason;
        return NewRecAsync(c, AlertType, a.L.W.Plant1, a.Ald, f, "ALD alert", op);
    }

    private async Task<Guid> AlertOkAsync(Alerting a, DateTimeOffset at) => R9Calc.Id(await R12Rec.CreatedAsync(await NewAlertAsync(a.Marcus.Client, a, at), "Marcus saves the alert"));

    /// <summary>A key client of the ald-gateway service account (pack_records.create among its scopes) whose operation id is sent per request.</summary>
    private async Task<HttpClient> GatewayAsync(LW l)
    {
        var http = await KeyClientAsync(fx, l.W, "refrigerant.view", "refrigerant.create", "assets.view", "pack_records.view", "pack_records.create");
        http.DefaultRequestHeaders.Remove(R9Calc.OpHeader);
        return http;
    }

    private static Task<HttpResponseMessage> GatewayPostAsync(HttpClient http, string path, object body, string op)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        req.Headers.Add(R9Calc.OpHeader, op);
        return http.SendAsync(req);
    }

    private static Dictionary<string, object?> AlertBody(Alerting a, DateTimeOffset at, Guid? appliance = null, string? lateReason = null)
    {
        var f = AlertFields(appliance ?? a.L.A, at, "evaporator coil, circuit B");
        f["late_reason"] = lateReason;
        return R2Pack.RecordBody(AlertType, a.L.W.Plant1, "Gateway alert", f, a.Ald);
    }

    private async Task<XClock> AlertClockAsync(Guid org, Guid alert)
    {
        var all = await ChainAsync(fx, org, alert);
        var hit = all.Where(k => k.Code == AldCalculation).ToList();
        Assert.True(hit.Count == 1, $"spec 3.3: one {AldCalculation} clock on the alert, found {hit.Count}: {string.Join(" || ", all.Select(k => $"{k.Code} {k.Status} {k.Start}->{k.Due}"))}");
        return hit[0];
    }

    [Fact] // REF-52-AC1: Marcus saves an alert with alert_at 2027-03-05 and location "evaporator coil, circuit B": a review task and the clock ref84.ald_calculation exist for the record, due 2027-04-04 (start day 0, last day inclusive), source manual, the clock stores the site time zone and content version
    public async Task REF52_AC1_GivenManualAlert_WhenSaved_ThenClockDueThirtyDays()
    {
        var a = await AlertWorldAsync("2a1");
        Now = T(Date(3, 5), 10);
        var alert = await AlertOkAsync(a, T(Date(3, 5), 8));
        var k = await AlertClockAsync(a.L.Org, alert);
        Assert.Equal(30, Length);
        Assert.Equal([Ds(Date(3, 5)), Ds(Date(3, 5).AddDays(Length)), "running"], [k.Start, k.Due, k.Status]);
        Assert.Equal(Ds(Date(4, 4)), k.Due);
        Assert.Equal("manual", await FieldAsync(fx, a.L.Org, alert, "source"));
        var row = (await ClocksAsync(fx, a.L.Org)).Single(c => c.Id == k.Id);
        Assert.Equal("America/Chicago", row.Zone);
        Assert.False(string.IsNullOrEmpty(row.Version), "the clock stores the content (template) version");
        Assert.StartsWith("open|", await TaskStateAsync(fx, a.L.Org, k.Id), StringComparison.Ordinal);
        Assert.Contains($"ald_alert:{alert}", row.StartRef, StringComparison.Ordinal);
    }

    [Fact] // REF-52-AC2: the ald-gateway service account posts the same alert (key K1) five times and a second alert (K2) for 2027-03-06: one record (source api, audit actor kind service account), one task and one clock for K1, replays return the first record; K2 is a separate record and clock; no records.regulatedaction.refused for the create
    public async Task REF52_AC2_GivenGatewayReplays_WhenPosted_ThenOneRecordOneClock()
    {
        var a = await AlertWorldAsync("2a2");
        Now = T(Date(3, 6), 10);
        var gw = await GatewayAsync(a.L);
        var k1 = Guid.CreateVersion7().ToString();
        var answers = new List<HttpResponseMessage>();
        for (var i = 0; i < 5; i++) answers.Add(await GatewayPostAsync(gw, R2Pack.PackRecords, AlertBody(a, T(Date(3, 5), 8)), k1));
        var first = await R12Rec.CreatedAsync(answers[0], "the gateway's first alert");
        var id = R9Calc.Id(first);
        foreach (var r in answers.Skip(1))
        {
            Assert.True(r.IsSuccessStatusCode, "a replay answers the first record: " + await BodyAsync(r));
            Assert.Equal(id, R9Calc.Id(JsonNode.Parse(await BodyAsync(r))));
        }

        var second = R9Calc.Id(await R12Rec.CreatedAsync(await GatewayPostAsync(gw, R2Pack.PackRecords, AlertBody(a, T(Date(3, 6), 7)), Guid.CreateVersion7().ToString()), "K2"));
        Assert.Equal(2L, await RecCountAsync(fx, a.L.Org, AlertType));
        Assert.Equal("api", await FieldAsync(fx, a.L.Org, id, "source"));
        Assert.Contains("service_account", await AuditTextAsync(fx, a.L.Org, PackRecordCreated, id), StringComparison.Ordinal);
        Assert.Equal(Ds(Date(3, 5)), (await AlertClockAsync(a.L.Org, id)).Start);
        Assert.Equal(Ds(Date(3, 6)), (await AlertClockAsync(a.L.Org, second)).Start);
        Assert.Equal(2L, await ReviewTasksAsync(fx, a.L.Org, AldCalculation));
        Assert.Equal(0L, await AuditAsync(fx, a.L.Org, RegulatedRefused));
    }

    [Fact] // REF-52-AC3: the gateway and a rule action trying to resolve are 403 regulated_action_person_only; Marcus resolves with calculated and a stored exceeding run of RC-204 occurred 2027-03-20: the clock closes with reason calculated before 2027-04-04, records.aldalert.resolved and the entry resolution are written, the R4 exceedance is shown as linked
    public async Task REF52_AC3_GivenAlertAndRun_WhenResolved_ThenOnlyPersonCloses()
    {
        var a = await AlertWorldAsync("2a3");
        Now = T(Date(3, 5), 10);
        var alert = await AlertOkAsync(a, T(Date(3, 5), 8));
        var tx = await PostExceedingAsync(a.L, Date(3, 20));
        var run = RunOf(await OneCurrentAsync(fx, a.L.Org, a.L.A, tx, Annualized));
        var ex = await OneExAsync(fx, a.L.Org, a.L.A);
        Now = T(Date(3, 21), 9);

        var gw = await GatewayAsync(a.L);
        var byKey = await GatewayPostAsync(gw, ResolvePath(alert), new { closeReason = "calculated", calcRunId = run }, Guid.CreateVersion7().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, byKey.StatusCode); // a key cannot hold refrigerant.approve; the service refuses every non-person below
        foreach (var (kind, source) in new[] { (ActorKind.Rule, "rule"), (ActorKind.Ai, "ai"), (ActorKind.ServiceAccount, "api") })
        {
            var exn = await R12Rec.InvokeAsync(a.L.Org, kind, Guid.CreateVersion7(), source, "AldAlertService", "ResolveAsync", new { closeReason = "calculated", calcRunId = run }, [alert]);
            Assert.True(Is403(exn, PersonOnly), $"{kind}/{source} resolving is refused regulated_action_person_only: {R12Rec.Show(exn)}");
        }

        Assert.Equal("running", (await AlertClockAsync(a.L.Org, alert)).Status);
        var res = await R9Calc.OkAsync(await ResolveAsync(a.Marcus.Client, alert, "calculated", run), "Marcus resolves with the run");
        var k = await AlertClockAsync(a.L.Org, alert);
        Assert.NotEqual("running", k.Status);
        Assert.Contains("calculated", await TaskStateAsync(fx, a.L.Org, k.Id), StringComparison.Ordinal);
        Assert.Equal(Ds(Date(4, 4)), k.Due);
        Assert.Equal(1L, await AuditNamingAsync5(fx, a.L.Org, AlertResolved, alert));
        Assert.Single(await EntryRowsAsync(fx, a.L.Org, alert, "resolution"));
        Assert.Contains(ex.ToString(), res.ToJsonString() + (await R2Pack.GetAsync(a.Marcus.Client, alert)).ToJsonString(), StringComparison.Ordinal);
        await IsCodeAsync(await ResolveAsync(a.Marcus.Client, alert, "calculated", run), 409, "already", "a second resolve");
    }

    [Fact] // REF-52-AC4: repaired_then_calculated without a note is 422 note_required, with note "pump-down and braze, calculated after" it closes the clock; a run dated before alert_at is 422 run_before_alert; a run of another appliance is 422 run_not_for_appliance
    public async Task REF52_AC4_GivenRepairFirst_WhenResolved_ThenNoteAndRunChecks()
    {
        var a = await AlertWorldAsync("2a4");
        var before = await PostExceedingAsync(a.L, Date(3, 1));
        var early = RunOf(await OneCurrentAsync(fx, a.L.Org, a.L.A, before, Annualized));
        var other = await OtherApplianceAsync(fx, a.L, "RC-300 circuit");
        var otherTx = await PostExceedingAsync(a.L, Date(3, 9), appliance: other);
        var otherRun = RunOf(await OneCurrentAsync(fx, a.L.Org, other, otherTx, Annualized));
        // QA H23 (disclosed world fix, Developer relay): the AC has ONE exceedance (the leak) with its corrective order; the later 3 lb addition
        // exceeded again and opened a second record, so the corrective order is read while the one record exists and the run after alert_at
        // comes from a 0.1 lb addition that does not exceed (R14R3.SmallAddAsync); the appliance keeps exactly one exceedance (asserted)
        var order = Guid.Parse(await FieldAsync(fx, a.L.Org, await OneExAsync(fx, a.L.Org, a.L.A), "repair_work_order_id"));
        Now = T(Date(3, 5), 10);
        var alert = await AlertOkAsync(a, T(Date(3, 5), 8));
        var later = TxId(await SmallAddAsync(a.L, T(Date(3, 12))));
        var run = RunOf(await OneCurrentAsync(fx, a.L.Org, a.L.A, later, Annualized));
        Assert.Equal(1L, await ExCountAsync(fx, a.L.Org, a.L.A));
        Now = T(Date(3, 13), 9);

        await IsCodeAsync(await ResolveAsync(a.Marcus.Client, alert, "repaired_then_calculated", run, order, null), 422, NoteRequired, "no note");
        await IsCodeAsync(await ResolveAsync(a.Marcus.Client, alert, "calculated", early, null, null), 422, RunBeforeAlert, "a run occurred before alert_at");
        await IsCodeAsync(await ResolveAsync(a.Marcus.Client, alert, "calculated", otherRun, null, null), 422, RunNotForAppliance, "a run of another appliance");
        Assert.Equal("running", (await AlertClockAsync(a.L.Org, alert)).Status);
        await R9Calc.OkAsync(await ResolveAsync(a.Marcus.Client, alert, "repaired_then_calculated", run, order, "pump-down and braze, calculated after"), "with the note");
        var k = await AlertClockAsync(a.L.Org, alert);
        Assert.NotEqual("running", k.Status);
        Assert.Contains("repaired_then_calculated", await TaskStateAsync(fx, a.L.Org, k.Id), StringComparison.Ordinal);
    }

    [Fact] // REF-52-AC5: the open alert with no resolution: on 2027-04-05 the clock is breached, the notice repeats to the coordinator at the repeat interval, the due date and status never change by themselves, and a rule closing the clock is refused and logged
    public async Task REF52_AC5_GivenOpenAlert_WhenOverdue_ThenBreachedRepeatsNeverCloses()
    {
        var a = await AlertWorldAsync("2a5");
        Now = T(Date(3, 5), 10);
        var alert = await AlertOkAsync(a, T(Date(3, 5), 8));
        await BreachAsync(a.L.Org, T(Date(4, 5), 6));
        await OverdueJobAsync(a.L.Org, T(Date(4, 5), 7));
        var k = await AlertClockAsync(a.L.Org, alert);
        Assert.Equal(["breached", Ds(Date(4, 4))], [k.Status, k.Due]);
        var once = await NotificationsOfAsync(fx, a.L.Org, AldOverdueNotice);
        Assert.True(once >= 1, "spec 2.3: ref_ald_overdue is sent at breach");
        await OverdueJobAsync(a.L.Org, T(Date(4, 5), 8));
        Assert.Equal(once, await NotificationsOfAsync(fx, a.L.Org, AldOverdueNotice)); // within the interval: no second notice
        await OverdueJobAsync(a.L.Org, T(Date(4, 8), 8));
        Assert.True(await NotificationsOfAsync(fx, a.L.Org, AldOverdueNotice) > once, "the notice repeats after the admin interval");
        var refused = await AuditAsync(fx, a.L.Org, RegulatedRefused);
        var exn = await R12Rec.InvokeAsync(a.L.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "AldAlertService", "ResolveAsync", new { closeReason = "calculated" }, [alert]);
        Assert.True(Is403(exn, PersonOnly), "a rule closing the clock is refused: " + R12Rec.Show(exn));
        Assert.Equal(refused + 1, await AuditAsync(fx, a.L.Org, RegulatedRefused));
        var after = await AlertClockAsync(a.L.Org, alert);
        Assert.Equal(["breached", Ds(Date(4, 4))], [after.Status, after.Due]);
        Assert.Equal("open", await StatusOfAsync(fx, a.L.Org, alert));
    }

    [Fact] // REF-52-AC6: a gateway alert dated 2027-02-20 recorded on 2027-03-05 is saved with late_entry true and the clock due 2027-03-22 (from 2027-02-20); an alert dated tomorrow is 422 occurrence in the future; an alert naming an appliance not coupled to the ALD on that date is 422 ald_not_coupled; Bravo gets the unknown-id 404 body; NC1 Marcus reads 200; NC2 the gateway posts a valid alert 201; a failing audit writer rolls the create back (no record, no clock)
    public async Task REF52_AC6_GivenLateFutureUncoupledAndBravo_WhenPosted_ThenRules()
    {
        var a = await AlertWorldAsync("2a6");
        Now = T(Date(3, 5), 10);
        var gw = await GatewayAsync(a.L);
        var late = await GatewayPostAsync(gw, R2Pack.PackRecords, AlertBody(a, T(Date(2, 20), 8), lateReason: "Gateway backlog replayed"), Guid.CreateVersion7().ToString());
        var lateId = R9Calc.Id(await R12Rec.CreatedAsync(late, "the late gateway alert (NC2)"));
        Assert.Equal("true", await FieldAsync(fx, a.L.Org, lateId, "late_entry"));
        var k = await AlertClockAsync(a.L.Org, lateId);
        Assert.Equal([Ds(Date(2, 20)), Ds(Date(3, 22))], [k.Start, k.Due]);

        var future = await NewAlertAsync(a.Marcus.Client, a, T(Date(3, 6), 8));
        Assert.Equal(422, (int)future.StatusCode);
        var text = await BodyAsync(future);
        Assert.True(text.Contains("occurrence_in_future", StringComparison.Ordinal) || text.Contains(FutureTime, StringComparison.Ordinal), "an alert dated tomorrow: " + text);
        var other = await OtherApplianceAsync(fx, a.L, "RC-300 circuit");
        await IsCodeAsync(await NewAlertAsync(a.Marcus.Client, a, T(Date(3, 5), 7), other), 422, "ald_not_coupled", "an appliance not coupled to the ALD");

        var bravo = await BravoWorldAsync(fx, "52a6");
        await SameNotFoundAsync(() => bravo.Dana.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => bravo.Dana.GetAsync($"{R2Pack.PackRecords}/{lateId}"), "Bravo reads the alert");
        await SameNotFoundAsync(() => ResolveAsync(bravo.Dana, Guid.CreateVersion7(), "calculated"), () => ResolveAsync(bravo.Dana, lateId, "calculated"), "Bravo resolves the alert");
        await R2Pack.GetAsync(a.Marcus.Client, lateId); // NC1

        var records = await RecCountAsync(fx, a.L.Org, AlertType);
        var clocks = await ClockRowCountAsync(fx, a.L.Org);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, a.L.Org, PackRecordCreated, () => NewAlertAsync(a.Marcus.Client, a, T(Date(3, 5), 9)));
        Assert.False(failed.IsSuccessStatusCode, $"the create fails with its audit row: {(int)failed.StatusCode}");
        Assert.Equal(records, await RecCountAsync(fx, a.L.Org, AlertType));
        Assert.Equal(clocks, await ClockRowCountAsync(fx, a.L.Org));
    }
}
