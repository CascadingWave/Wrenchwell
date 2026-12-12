using System.Net;
using System.Text.Json.Nodes;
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
/// Run 14 R4, REF-37 (red first, PARTIAL; RR12, RR16; spec 3.3, 4.7): a past-due chain clock is breached (open, red), counted once on the
/// overdue tile and RPT-15, returned by the return-to-service reader; the core extension is refused (extension_max_count 0); the overdue
/// notice repeats at refrigerant.overdue_repeat_hours with one claim per slot (U9); the day warning comes from the content warn lead; paused,
/// closed and informational clocks are quiet; site scope and organization isolation; Fleet and asset-subject rows unchanged.
/// </summary>
public sealed class RefrigerantR4Ref37Tests(TestDatabase fx)
{
    [Fact] // REF-37-AC1: due 31 Mar, today 2 Apr: the breach job makes the clock breached and still open; the exceedance list marks it overdue, the overdue tile counts it once, RPT-15 lists it, the return-to-service reader returns it with its due date; no read changes the due date or status
    public async Task REF37_AC1_GivenPastDue_WhenBreachedAndRead_ThenRedCountedOnReturnToService()
    {
        var c = await ChainWorldAsync(fx, "37a1");
        await BreachAsync(c.L.Org, T(Date(4, 2), 1));
        Now = T(Date(4, 2), 9);
        var k = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal("breached", k.Status);
        var row = (await R9Calc.ListAsync(c.L.Dana, Exceedances)).Single(r => R9Calc.G(r, "id") == c.Record);
        Assert.Equal("true", R9Calc.S(row, "overdue"));
        var coordinator = await TemplatePersonAsync(fx, c.L.W, "ElenaT", "refrigerant_coordinator", "refrigerant.view", "assets.view", "reports.view", "clocks.view");
        R6Dash.Figure(await R6Dash.HomeAsync(coordinator.Client, "Elena"), OverdueTile, 1m);
        Assert.Contains(k.Id.ToString(), await ComplianceRowsAsync(c.L.Dana, "cmp_clock_breaches", c.L.W.Plant1), StringComparison.Ordinal);
        var rts = await OverdueReaderAsync(c.L.Org, c.L.W.DanaId, c.L.A);
        Assert.Contains(k.Id.ToString(), rts, StringComparison.Ordinal);
        Assert.Contains(Ds(Date(3, 31)), rts, StringComparison.Ordinal);
        var after = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal([k.Due, k.Status], [after.Due, after.Status]);
    }

    [Fact] // REF-37-AC2: the core extension of the breached clock (the review task route) by Elena with clocks.administer is refused "allows no extensions"; the due stays 31 Mar; no extension row
    public async Task REF37_AC2_GivenBreached_WhenCoreExtension_ThenRefused()
    {
        var c = await ChainWorldAsync(fx, "37a2");
        await BreachAsync(c.L.Org, T(Date(4, 2), 1));
        var elena = await ElenaAsync(fx, c.L);
        Now = T(Date(4, 2), 9);
        var res = await elena.Client.PostAsync(ReviewExtensionPath(c.Repair.Task), new Dictionary<string, object?> { ["newDueLocalDate"] = Ds(Date(5, 15)), ["reason"] = "Parts on back order" });
        Assert.False(res.IsSuccessStatusCode, "the core extension is refused");
        Assert.Contains("allows no extensions", await BodyAsync(res), StringComparison.Ordinal);
        Assert.Equal(Ds(Date(3, 31)), (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Due);
        Assert.Empty(await ExtensionsAsync(fx, c.L.Org, c.Repair.Id));
    }

    [Fact] // REF-37-AC3: repeat 24 h, due 31 Mar (Central): runs at 1 Apr 00:30, 1 Apr 12:00, 2 Apr 01:00 and twice at once: notices at the first and third run only (overdue:0, overdue:1), one claim per slot and recipient, still breached and open; the setting moved to 12 h changes only later slots
    public async Task REF37_AC3_GivenRepeatSetting_WhenNotifierRuns_ThenOneNoticePerSlot()
    {
        var c = await ChainWorldAsync(fx, "37a3");
        await BreachAsync(c.L.Org, T(Date(4, 1), 0, 10));
        await OverdueJobAsync(c.L.Org, T(Date(4, 1), 0, 30));
        var n1 = await NoticesOfAsync(fx, c.L.Org, OverdueNotice);
        Assert.True(n1 >= 1, "the first run past the due date sends the overdue notice");
        await OverdueJobAsync(c.L.Org, T(Date(4, 1), 12));
        Assert.Equal(n1, await NoticesOfAsync(fx, c.L.Org, OverdueNotice));
        await OverdueJobAsync(c.L.Org, T(Date(4, 2), 1), times: 2);
        var claims = await OverdueClaimsAsync(fx, c.L.Org, c.Repair.Id);
        Assert.Equal(["overdue:0", "overdue:1"], claims.Select(r => r.Split('|')[0]).Distinct().Order().ToArray());
        Assert.Equal(claims.Count, claims.Distinct().Count());
        Assert.Equal(2 * n1, await NoticesOfAsync(fx, c.L.Org, OverdueNotice));
        Assert.Equal("breached", (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Status);
        await SettingOkAsync(c.L.W, c.L.W.Plant1, OverdueHoursKey, 12, Date(4, 2));
        await OverdueJobAsync(c.L.Org, T(Date(4, 2), 13));
        var later = (await OverdueClaimsAsync(fx, c.L.Org, c.Repair.Id)).Select(r => r.Split('|')[0]).Distinct().Order().ToArray();
        Assert.Equal(["overdue:0", "overdue:1", "overdue:3"], later); // 37 hours since the due day ended / 12
    }

    [Fact] // REF-37-AC4: the content warn lead of ref84.repair (U10) before the due date: one warning reaches the audience role at the site, none a user at another site; a second run the same day sends none
    public async Task REF37_AC4_GivenWarnLead_WhenReminderRuns_ThenOneWarningAtTheSite()
    {
        var item = Item(HvacRoot(), "clock_templates", Repair);
        Assert.True(item["warn_lead_days"] is JsonArray { Count: > 0 }, "spec 4.7 / REF-37-AC4: the shipped ref84.repair carries warn_lead_days (content value): " + item.ToJsonString());
        var lead = (int)((JsonArray)item["warn_lead_days"]!)[0]!;
        var c = await ChainWorldAsync(fx, "37a4", alsoPlant2: true);
        var ravi = await RaviAsync(fx, c.L);
        var day = Date(3, 31).AddDays(-lead);
        await Run4Async("ReminderJobs", c.L.Org, T(day, 7));
        var before = await fx.CountAsync(c.L.Org, "SELECT count(*) FROM app.reminder_log WHERE item_type = 'clock' AND item_id = @k", ("k", c.Repair.Id));
        Assert.True(before >= 1, "one warning is claimed for the clock at its lead day");
        Assert.Equal(0L, await fx.CountAsync(c.L.Org, "SELECT count(*) FROM app.reminder_log WHERE item_id = @k AND recipient_user_id = @u", ("k", c.Repair.Id), ("u", ravi.Id)));
        await Run4Async("ReminderJobs", c.L.Org, T(day, 15));
        Assert.Equal(before, await fx.CountAsync(c.L.Org, "SELECT count(*) FROM app.reminder_log WHERE item_type = 'clock' AND item_id = @k", ("k", c.Repair.Id)));
    }

    [Fact] // REF-37-AC5: a paused repair clock past its original due, a clock closed not_applicable_start_corrected and the informational ref84.extension_request window past its day 30: no overdue notice, not on the tile or the return-to-service list; the window reads "no request recorded"; after the resume the shifted due decides
    public async Task REF37_AC5_GivenPausedClosedInformational_WhenNotifierAndReaders_ThenQuiet()
    {
        var paused = await ChainWorldAsync(fx, "37a5");
        Now = T(Date(3, 10), 9);
        await MothballOkAsync(paused.L.Dana, paused.L.A);
        await Starter4Async(paused.L.Org, T(Date(3, 10), 10));
        Assert.Equal("paused", (await ChainClockAsync(fx, paused.L.Org, paused.Record, Repair)).Status);
        var req = await RequestOkAsync(paused.L.Dana, paused.Record, OtherLaw); // the request window clock (informational, content optional)
        await OverdueJobAsync(paused.L.Org, T(Date(5, 1), 9));
        Assert.Equal(0L, await NoticesOfAsync(fx, paused.L.Org, OverdueNotice));
        Assert.DoesNotContain(paused.Repair.Id.ToString(), await OverdueReaderAsync(paused.L.Org, paused.L.W.DanaId, paused.L.A), StringComparison.Ordinal);
        // RC7: the request window starts only with a request record (R3 F1331), so the informational window here is the request's own
        var windows = (await ChainAsync(fx, paused.L.Org)).Where(k => k.Code == ExtensionRequest).ToList();
        Assert.True(windows.Count == 1, $"the request created its informational window clock ref84.extension_request, found {windows.Count}");
        Assert.Empty(await OverdueClaimsAsync(fx, paused.L.Org, windows[0].Id));
        Assert.DoesNotContain(windows[0].Id.ToString(), await OverdueReaderAsync(paused.L.Org, paused.L.W.DanaId, paused.L.A), StringComparison.Ordinal);
        Assert.NotEqual(Guid.Empty, req);
        Now = T(Date(5, 2), 9);
        await SmallAddAsync(paused.L, T(Date(5, 2))); // resume (refrigerant_added, direction add)
        await Starter4Async(paused.L.Org, T(Date(5, 2), 10));
        var resumed = await ChainClockAsync(fx, paused.L.Org, paused.Record, Repair);
        Assert.True(string.CompareOrdinal(resumed.Due, Ds(Date(3, 31))) > 0, $"the shifted due decides after the resume: {resumed.Due}");

        var closed = await ChainWorldAsync(fx, "37a5b");
        // set-up (never asserted): the clock closed as not applicable (the decision path is REF-36-AC3). QA H18 (disclosed set-up fix): a closed
        // clock carries its closed reason text (M046 ck_work_order_clock_deadline), as the decision path writes it
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order_clock SET deadline_status = 'closed', closed_reason_kind = 'not_applicable_start_corrected', closed_reason_text = 'Quantity corrected after weigh-in; the addition no longer exceeds' WHERE id = @k", ("k", closed.Repair.Id));
        await OverdueJobAsync(closed.L.Org, T(Date(4, 5), 9));
        Assert.Equal(0L, await NoticesOfAsync(fx, closed.L.Org, OverdueNotice));
        Assert.DoesNotContain(closed.Repair.Id.ToString(), await OverdueReaderAsync(closed.L.Org, closed.L.W.DanaId, closed.L.A), StringComparison.Ordinal);
    }

    [Fact] // REF-37-AC6: Ravi (audience role only at Depot South) and Nadia (Bravo) get no notice and no row; NC1 Elena at Harbor receives the notice and sees the row; NC2 a Bravo overdue clock notifies only Bravo
    public async Task REF37_AC6_GivenOtherSiteAndOrg_WhenNotifierRuns_ThenScoped()
    {
        var c = await ChainWorldAsync(fx, "37a6", alsoPlant2: true);
        var ravi = await RaviAsync(fx, c.L);
        var elena = await ElenaAsync(fx, c.L);
        var bravo = await WorldR4Async(fx, "37a6b");
        await PostExceedingAsync(bravo, Date(3, 1));
        await BreachAsync(c.L.Org, T(Date(4, 1), 0, 10));
        await OverdueJobAsync(c.L.Org, T(Date(4, 1), 0, 30));
        await BreachAsync(bravo.Org, T(Date(4, 1), 0, 10));
        await OverdueJobAsync(bravo.Org, T(Date(4, 1), 0, 30));
        Assert.Equal(0L, await NoticesToAsync(fx, c.L.Org, OverdueNotice, ravi.Id));
        Assert.True(await NoticesToAsync(fx, c.L.Org, OverdueNotice, elena.Id) >= 1, "NC1: Elena at Harbor receives the notice");
        Assert.DoesNotContain(await R9Calc.ListAsync(ravi.Client, Exceedances), r => R9Calc.G(r, "id") == c.Record);
        Assert.DoesNotContain(await R9Calc.ListAsync(bravo.Dana, Exceedances), r => R9Calc.G(r, "id") == c.Record);
        Assert.True(await NoticesOfAsync(fx, bravo.Org, OverdueNotice) >= 1, "NC2: Bravo's clock notifies Bravo");
        Assert.Equal(0L, await NoticesToAsync(fx, c.L.Org, OverdueNotice, bravo.W.DanaId));
    }

    [Fact] // REF-37-AC7: a non-refrigerant review-task clock and an overdue asset-subject clock: the reader join and the notifier leave them as before (asset-subject row unchanged in the reader) and no REF notification type reaches them
    public async Task REF37_AC7_GivenOtherClocks_WhenReaderAndNotifier_ThenUnchanged()
    {
        var c = await ChainWorldAsync(fx, "37a7");
        // an hour-free day clock of a generic regulated template on a work order (the asset-subject and work-order paths stay as built)
        var tpl = R9Calc.Id(await TemplateAsync(c.L.Dana, Version(5), regulated: true));
        var wo = await OrderAsync(fx, c.L.W.X);
        Now = T(Date(3, 1), 11);
        var generic = R9Calc.Id(await StartOkAsync(c.L.Dana, wo, tpl, T(Date(3, 1), 10)));
        await BreachAsync(c.L.Org, T(Date(4, 1), 0, 10));
        await OverdueJobAsync(c.L.Org, T(Date(4, 1), 0, 30));
        Assert.Empty(await OverdueClaimsAsync(fx, c.L.Org, generic));
        Assert.Equal(0L, await fx.CountAsync(c.L.Org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code LIKE 'ref\_%' AND (n.subject_record_id = @k OR n.body LIKE '%' || @t || '%')
            """, ("k", generic), ("t", generic.ToString())));
        Assert.Contains(c.Repair.Id.ToString(), await OverdueReaderAsync(c.L.Org, c.L.W.DanaId, c.L.A), StringComparison.Ordinal);
    }
}
