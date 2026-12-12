using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R3b, WOM-33a work order notices by email and in-app (spec 7.7, 10.3 WorkOrderOverdueJobs; contract F50, F52). REUSE
/// INotifier in the caller's transaction with recipients resolved by the caller; quiet hours and the emergency bypass are the
/// existing notification service (PLT-27). Types: work_order_assigned, work_order_status_changed (requester of the linked request
/// and the creator; status words only), work_order_approval_needed, work_order_overdue (assignee and the site's supervisors, once
/// per order per business day), work_order_emergency (emergency priority; overrides quiet hours), work_order_after_fact_due,
/// work_order.clock_breached (R1b code kept). Push is not built (33b).
/// QA assumptions: "supervisors" of an order are users holding the Supervisor role at its site; delivery_log_entry outcomes other
/// than failed/deferred count as delivered; the overdue job reads the due date against the site's business date.
/// </summary>
public sealed class WorkOrderNoticeTests(TestDatabase fx)
{
    private static readonly string[] NewTypes =
    [
        "work_order_assigned", "work_order_status_changed", "work_order_approval_needed", "work_order_overdue", "work_order_emergency",
        "work_order_after_fact_due", "request_new_for_triage", "request_held",
    ];

    [Fact] // F50: the new types are seeded (platform catalog) with work_order_emergency flagged emergency; the R1b breach type keeps its code
    public async Task WOM33_GivenCatalog_WhenRead_ThenNewTypesSeededAndEmergencyFlagged()
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        var rows = await Sql.RowsAsync(c, "SELECT code, emergency::text FROM platform.notification_type WHERE code = ANY(@c) OR code = 'work_order.clock_breached' ORDER BY code",
            ("c", NewTypes));
        foreach (var t in NewTypes) Assert.Contains(rows, r => r.StartsWith(t + "|", StringComparison.Ordinal));
        Assert.Contains("work_order_emergency|true", rows);
        Assert.Contains("work_order_assigned|false", rows);
        Assert.Contains(rows, r => r.StartsWith("work_order.clock_breached|", StringComparison.Ordinal));
    }

    [Fact] // WOM-33-AC1: an assignment gives the assignee one in-app notice and one email through the organization's mail server (one delivery per channel); dedupe: one notice for one assignment
    public async Task WOM33_AC1_GivenAssignment_WhenSaved_ThenInAppAndEmailOncePerChannel()
    {
        var x = await WoQa.SetupAsync(fx, "r3b-ntf-ac1");
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(x.Admin, sink);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "rec", x.O.Org.SiteId);
        var (wo, view) = await WoQa.OrderInAsync(fx, x, "approved");

        await R3bQa.AssignOkAsync(x.Admin, wo, [tec.Id]);
        await fx.MakeOutboxDueAsync(x.Org);
        await fx.DeliverAsync(x.Org);

        Assert.Equal(1L, await R3bQa.NoticesAsync(fx, x.Org, "work_order_assigned", tec.Id, wo));
        var deliveries = await R3bQa.DeliveriesAsync(fx, x.Org, "work_order_assigned", tec.Id, wo);
        Assert.Equal(1, deliveries.Count(d => d.StartsWith("in_app|", StringComparison.Ordinal) && !d.EndsWith("|failed", StringComparison.Ordinal)));
        Assert.Equal(1, deliveries.Count(d => d.StartsWith("email|", StringComparison.Ordinal) && !d.EndsWith("|failed", StringComparison.Ordinal) && !d.EndsWith("|deferred", StringComparison.Ordinal)));
        var number = (string)view["number"]!;
        Assert.Contains(sink.Messages, m => m.To.Any(t => string.Equals(t, tec.Email, StringComparison.OrdinalIgnoreCase)) && m.Unfold().Contains(number, StringComparison.Ordinal));

        var inbox = await WoQa.OkAsync(await tec.Client.GetAsync("/api/v1/notifications"), "inbox");
        Assert.Contains(inbox["items"]!.AsArray(), i => (string?)i!["subjectRecordId"] == wo.ToString());
    }

    [Fact] // WOM-33-AC2: during the assignee's quiet hours a Routine assignment is held (in-app deferred) and an Emergency-priority one is delivered at once (work_order_emergency)
    public async Task WOM33_AC2_GivenQuietHours_WhenRoutineAndEmergencyAssigned_ThenRoutineHeldEmergencyDelivered()
    {
        var x = await WoQa.SetupAsync(fx, "r3b-ntf-quiet");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "qui", x.O.Org.SiteId);
        var prefs = await WoQa.OkAsync(await tec.Client.GetAsync("/api/v1/notifications/preferences"), "preferences");
        var now = await fx.LocalTimeAsync((string)prefs["timeZone"]!);
        await WoQa.OkAsync(await tec.Client.PutAsync("/api/v1/notifications/preferences", new
        {
            types = Array.Empty<object>(), quietStart = now.AddHours(-1).ToString("HH:mm"), quietEnd = now.AddHours(1).ToString("HH:mm"), quietDays = Array.Empty<int>(), digest = "none",
            version = (int)prefs["version"]!,
        }), "set quiet hours");
        var (routine, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, type: x.TypeRoutinePm, priority: x.PrioRoutine));
        var (emergency, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, type: x.TypeRoutinePm, priority: x.PrioEmergency));

        await R3bQa.AssignOkAsync(x.Admin, routine, [tec.Id]);
        await R3bQa.AssignOkAsync(x.Admin, emergency, [tec.Id]);

        Assert.Contains("in_app|deferred", await R3bQa.DeliveriesAsync(fx, x.Org, "work_order_assigned", tec.Id, routine));
        Assert.Equal(1L, await R3bQa.NoticesAsync(fx, x.Org, "work_order_emergency", tec.Id, emergency));
        Assert.DoesNotContain("in_app|deferred", await R3bQa.DeliveriesAsync(fx, x.Org, "work_order_emergency", tec.Id, emergency));
        var inbox = await WoQa.OkAsync(await tec.Client.GetAsync("/api/v1/notifications"), "inbox");
        Assert.Contains(inbox["items"]!.AsArray(), i => (string?)i!["subjectRecordId"] == emergency.ToString() && (bool?)i["emergency"] == true);
    }

    [Fact] // WOM-33-AC3: past its due date the overdue job notifies the assignee and the site's supervisor once per business date (second run nothing); a supervisor of another site and organization B get nothing and cannot open the order (404)
    public async Task WOM33_AC3_GivenOverdueOrder_WhenJobRuns_ThenAssigneeAndSupervisorOncePerDay()
    {
        var x = await WoQa.SetupAsync(fx, "r3b-ntf-overdue");
        var b = await WoQa.SetupAsync(fx, "r3b-ntf-overdue-b");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "ovd", x.O.Org.SiteId);
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "sup", x.O.Org.SiteId);
        var far = await R3bQa.UserAsync(fx, x, "SUP", "far", x.S.Site2);
        var today = await fx.TodayAsync(x.Org);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, type: x.TypeRoutinePm, dueDate: today));
        await R3bQa.AssignOkAsync(x.Admin, wo, [tec.Id]);

        await R3bQa.RunJobAsync(R3bQa.OverdueJob, x.Org, TimeSpan.Zero); // due today: not overdue yet
        Assert.Equal(0L, await R3bQa.NoticesAsync(fx, x.Org, "work_order_overdue", tec.Id, wo));

        await R3bQa.RunJobAsync(R3bQa.OverdueJob, x.Org, TimeSpan.FromDays(2));
        await R3bQa.RunJobAsync(R3bQa.OverdueJob, x.Org, TimeSpan.FromDays(2).Add(TimeSpan.FromMinutes(5)));

        Assert.Equal(1L, await R3bQa.NoticesAsync(fx, x.Org, "work_order_overdue", tec.Id, wo));
        Assert.Equal(1L, await R3bQa.NoticesAsync(fx, x.Org, "work_order_overdue", sup.Id, wo));
        Assert.Equal(0L, await R3bQa.NoticesAsync(fx, x.Org, "work_order_overdue", far.Id, wo));
        await WoQa.RefusedAsync(await WoQa.GetAsync(far.Client, wo), HttpStatusCode.NotFound, null, "other site opens the order");
        await WoQa.RefusedAsync(await WoQa.GetAsync(b.Admin, wo), HttpStatusCode.NotFound, null, "organization B opens the order");
        Assert.Equal(0L, await fx.CountAsync(b.Org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = 'work_order_overdue'
            """));

        await R3bQa.RunJobAsync(R3bQa.OverdueJob, x.Org, TimeSpan.FromDays(3)); // the next business day: once more
        Assert.Equal(2L, await R3bQa.NoticesAsync(fx, x.Org, "work_order_overdue", tec.Id, wo));
    }

    [Fact] // spec 7.7 / F50 / R-8: a converted request's order changes status: the requester and the creator get work_order_status_changed; the email never carries the internal comment text
    public async Task WOM33_GivenConvertedOrderStatusChange_WhenNotified_ThenRequesterAndCreatorWithoutInternalText()
    {
        var t = await Tq.SetupAsync(fx, "r3b-ntf-status");
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(t.Admin, sink);
        var req = await R3bQa.UserAsync(fx, t.W, "REQ", "rqr");
        var request = await Tq.StaffRequestAsync(t, req.Client, description: "Door closer is broken on the east entrance");
        var secret = $"Internal: tenant owes rent {Guid.NewGuid():N}"[..36];
        await Tq.CommentOkAsync(t.Admin, request, secret, "internal");
        var wo = await Tq.ConvertOkAsync(t.Admin, request, Tq.ConvertBody(t));

        await Tq.DriveOrderAsync(t.Admin, wo, "in_progress");
        await fx.MakeOutboxDueAsync(t.Org);
        await fx.DeliverAsync(t.Org);

        // the creator here is the converting administrator, who is also the actor of every change (whether an actor is told of their
        // own change is not asserted); the creator recipient is asserted in WOM33_GivenPlannerCreatedOrder_WhenStatusChanges_ThenCreatorTold
        Assert.True(await R3bQa.NoticesAsync(fx, t.Org, "work_order_status_changed", req.Id, wo) >= 1, "the requester of the linked request is told");
        Assert.DoesNotContain(sink.Messages, m => m.Unfold().Contains(secret, StringComparison.Ordinal));
        Assert.Equal(0L, await fx.CountAsync(t.Org, "SELECT count(*) FROM app.notification WHERE body ILIKE '%' || @s || '%' OR subject ILIKE '%' || @s || '%'", ("s", secret)));
    }

    [Fact] // spec 7.7 / F50: the creator of an order (a planner) is told when someone else changes its status; a technician who neither created nor holds it is not
    public async Task WOM33_GivenPlannerCreatedOrder_WhenStatusChanges_ThenCreatorTold()
    {
        var x = await WoQa.SetupAsync(fx, "r3b-ntf-creator");
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "crt");
        var bystander = await R3bQa.UserAsync(fx, x, "TEC", "bys", x.O.Org.SiteId);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, type: x.TypeRoutinePm), pln.Client);

        await WoQa.StepAsync(x.Admin, wo, "start");

        Assert.True(await R3bQa.NoticesAsync(fx, x.Org, "work_order_status_changed", pln.Id, wo) >= 1, "the creator is told of the status change");
        Assert.Equal(0L, await R3bQa.NoticesAsync(fx, x.Org, "work_order_status_changed", bystander.Id, wo));
    }

    [Fact] // WOM-33-AC4 (API half) / F50: the preference listing shows the new types with in-app and email (K8-124: plus push since Run 8 WOM-33-R8; never sms) and the emergency type cannot be switched off
    public async Task WOM33_AC4_GivenPreferences_WhenListed_ThenNewTypesEmailAndInAppOnly()
    {
        var x = await WoQa.SetupAsync(fx, "r3b-ntf-prefs");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "prf", x.O.Org.SiteId);
        var prefs = await WoQa.OkAsync(await tec.Client.GetAsync("/api/v1/notifications/preferences"), "preferences");
        var types = prefs["types"]!.AsArray().Select(n => n!.AsObject()).ToList();

        foreach (var code in new[] { "work_order_assigned", "work_order_status_changed", "work_order_overdue", "work_order_emergency" })
        {
            var row = types.SingleOrDefault(r => (string?)r["typeCode"] == code);
            Assert.True(row is not null, $"{code} is listed on the preference screen");
            // K8-124 (disclosed): Run 8 WOM-33-R8 makes push a per-type preference (R8-46), so "no push field" is superseded; the SMS ban stays (WOM-33-R8-AC3).
            // Was: Assert.DoesNotContain(row!, p => p.Key.Contains("push", StringComparison.OrdinalIgnoreCase) || p.Key.Contains("sms", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(row!, p => p.Key.Contains("sms", StringComparison.OrdinalIgnoreCase));
            Assert.True((bool?)row!["inApp"] is not null && (bool?)row!["email"] is not null, $"{code} keeps its in-app and email preferences");
        }

        Assert.True((bool)types.Single(r => (string?)r["typeCode"] == "work_order_emergency")["emergency"]!);
        var saved = await WoQa.OkAsync(await tec.Client.PutAsync("/api/v1/notifications/preferences", new
        {
            types = new[] { new { typeCode = "work_order_emergency", inApp = false, email = false } }, quietStart = (string?)null, quietEnd = (string?)null,
            quietDays = Array.Empty<int>(), digest = "none", version = (int)prefs["version"]!,
        }), "switch the emergency type off");
        Assert.True((bool)saved["types"]!.AsArray().Select(n => n!.AsObject()).Single(r => (string?)r["typeCode"] == "work_order_emergency")["inApp"]!);
    }

    [Fact] // spec 7.7: assignment notices resolve recipients by the caller: a team assignment notifies the team's members, not other technicians
    public async Task WOM33_GivenTeamAssignment_WhenSaved_ThenMembersNotifiedOnly()
    {
        var x = await WoQa.SetupAsync(fx, "r3b-ntf-team");
        var member = await R3bQa.UserAsync(fx, x, "TEC", "mem", x.O.Org.SiteId);
        var outsider = await R3bQa.UserAsync(fx, x, "TEC", "out", x.O.Org.SiteId);
        var team = await Rb.TeamAsync(x.Admin, "Boiler crew", x.O.Org.SiteId, member.Id);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved");

        await R3bQa.AssignOkAsync(x.Admin, wo, team: team);

        Assert.Equal(1L, await R3bQa.NoticesAsync(fx, x.Org, "work_order_assigned", member.Id, wo));
        Assert.Equal(0L, await R3bQa.NoticesAsync(fx, x.Org, "work_order_assigned", outsider.Id, wo));
    }
}
