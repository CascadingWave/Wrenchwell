using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.R4Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R4a, RPT-03 (scheduled report delivery; r4_contract.md section 0 RPT-03, digest R4.1): per RECIPIENT access through
/// IAccessEvaluator.ForUserAsync (R1 with inventory.view at Site A only and no cost verb gets Site A rows and no cost column; R2, an administrator,
/// gets all sites and the cost column; R1 cannot open R2's file), recipients are USERS only (422 otherwise), a recipient who lost access or was
/// deactivated is skipped and logged without content while the others are delivered, the email carries a LINK and never the rows (enqueued
/// through INotifier, outbox only), a claim row per schedule and period so a retried run (and two workers at once) delivers nothing twice, the
/// delivery log never holds rows, pause / resume / retire are audited and a paused schedule delivers nothing, DELETE is refused. R4Q2, R4Q3.
/// Red until R4.
/// </summary>
public sealed class R4ScheduleTests(TestDatabase fx)
{
    private sealed record Fx(Ctx C, string PartA, string PartB, Guid Report, Inv.U R1);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Fx? _f;
    private static readonly SmtpSink Sink = new(); // kept for the run (the fixture organization mails to it)

    private async Task<Fx> FAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_f is not null) return _f;
            var c = await CtxAsync(fx, "r6r4-sched");
            var (pa, _, _) = await Inv.StockedAsync(fx, c.I, c.SiteA, 3m);
            var (pb, _, _) = await Inv.StockedAsync(fx, c.I, c.SiteB, 4m);
            var report = await SaveOkAsync(c.Admin, "Stock on hand (QA R4) " + Hex(4), Spec("ds_stock", ["part", "site", "on_hand", "average_unit_cost"]));
            var r1 = await c.PermsAsync(fx, "r6r4-r1", [c.SiteA], "reports.view", "reports.export", "inventory.view", "inventory.export"); // K327: a CSV recipient needs the source export verb
            await R3.UseSinkAsync(c.Admin, Sink); // K318: the organization's mail server, so the email is enqueued
            _f = new Fx(c, (string)(await Inv.GetPartAsync(c.Admin, pa))["partNumber"]!, (string)(await Inv.GetPartAsync(c.Admin, pb))["partNumber"]!, report, r1);
            return _f;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<Guid> ScheduleAsync(Fx f, params Guid[] recipients) =>
        await ScheduleOkAsync(f.C.Admin, ScheduleBody("Weekly stock (QA) " + Hex(6), f.Report, recipients));

    private async Task RunDueAsync(Fx f, Guid schedule, int workers = 1)
    {
        Assert.Equal(1, await MakeDueAsync(fx, f.C.Org, schedule));
        await RunScheduleJobAsync(fx, f.C.Org, workers);
    }

    private static async Task<string> FileAsync(ApiClient c, Guid delivery, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var res = await c.GetAsync($"{Deliveries}/{delivery}/file");
        var text = new UTF8Encoding(false).GetString(await res.Content.ReadAsByteArrayAsync()).TrimStart('﻿');
        Assert.True(res.StatusCode == expected, $"GET delivery file: {(int)expected} expected, got {(int)res.StatusCode}: {text[..Math.Min(300, text.Length)]}");
        return text;
    }

    [Fact] // RPT-03-AC1: weekly, Monday 06:00, csv, two recipients: 2xx, reporting.schedule.created audited with the recipients' ids, the next run stored
    public async Task RPT03_AC1_GivenOwner_WhenSavingWeeklySchedule_ThenActiveAuditedNextRun()
    {
        var f = await FAsync();
        var id = await ScheduleAsync(f, f.R1.Id, f.C.Admin2Id);
        var row = await fx.AsAppAsync(f.C.Org, c => Sql.ScalarAsync<string>(c, "SELECT state || '|' || (next_run_local IS NOT NULL) FROM app.report_schedule WHERE id = @s", ("s", id)));
        Assert.Equal("active|true", row);
        Assert.Equal(2L, await fx.CountAsync(f.C.Org, "SELECT count(*) FROM app.report_schedule_recipient WHERE schedule_id = @s AND removed_at IS NULL", ("s", id)));
        var audit = await fx.AsAppAsync(f.C.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(new_value::text, '') FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", ScheduleCreated), ("e", id)));
        Assert.Contains(f.R1.Id.ToString(), audit, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(f.C.Admin2Id.ToString(), audit, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // RPT-03-AC1 / users only: a recipient without reports.view is 422 naming the person; a non-user id and an email address are refused; nothing is stored
    public async Task RPT03_AC1_GivenInvalidRecipients_WhenSaving_ThenRefused()
    {
        var f = await FAsync();
        var noView = await f.C.PermsAsync(fx, "r6r4-noview", [], "inventory.view");
        var before = await fx.CountAsync(f.C.Org, "SELECT count(*) FROM app.report_schedule");
        var body = await RefusedAnyAsync(await CreateScheduleAsync(f.C.Admin, ScheduleBody("QA bad " + Hex(6), f.Report, [noView.Id])), 422, "recipient without reports.view",
            "recipient_no_access", "schedule_recipient_invalid");
        Assert.Contains(noView.Id.ToString(), body, StringComparison.OrdinalIgnoreCase);
        await RefusedAnyAsync(await CreateScheduleAsync(f.C.Admin, ScheduleBody("QA bad " + Hex(6), f.Report, [Guid.CreateVersion7()])), 422, "a non-user id");
        var email = ScheduleBody("QA bad " + Hex(6), f.Report, []);
        email["recipients"] = new[] { "someone.outside@example.test" };
        var res = await CreateScheduleAsync(f.C.Admin, email);
        Assert.True((int)res.StatusCode is 400 or 422, $"an email address as recipient is refused, got {(int)res.StatusCode}");
        Assert.Equal(before, await fx.CountAsync(f.C.Org, "SELECT count(*) FROM app.report_schedule"));
    }

    [Fact] // K327 sibling: a CSV recipient holding reports.view + reports.export + inventory.view but NOT inventory.export (the source export verb) is refused at save 422 recipient_no_access naming the person; nothing is stored
    public async Task RPT03_K327_GivenRecipientWithoutSourceExportVerb_WhenSaving_Then422()
    {
        var f = await FAsync();
        var noExport = await f.C.PermsAsync(fx, "r6r4-noexport", [f.C.SiteA], "reports.view", "reports.export", "inventory.view");
        var before = await fx.CountAsync(f.C.Org, "SELECT count(*) FROM app.report_schedule");
        var body = await RefusedAnyAsync(await CreateScheduleAsync(f.C.Admin, ScheduleBody("QA no export " + Hex(6), f.Report, [noExport.Id])), 422,
            "recipient without inventory.export", "recipient_no_access");
        Assert.Contains(noExport.Id.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await fx.CountAsync(f.C.Org, "SELECT count(*) FROM app.report_schedule"));
    }

    [Fact] // RPT-03-AC2 / AC3: one run: one claim row; R1's file holds Site A rows only and NO cost column; R2's file holds both sites and the cost column; R1 cannot open R2's file (404); in-app notice + enqueued email with a link and no rows; reporting.delivery.recorded per recipient
    public async Task RPT03_AC2_AC3_GivenDueSchedule_WhenJobRuns_ThenPerRecipientContentLinkEmailAndClaim()
    {
        var f = await FAsync();
        var id = await ScheduleAsync(f, f.R1.Id, f.C.Admin2Id);
        var seq = await SeqAsync(fx, f.C.Org);
        await RunDueAsync(f, id);

        Assert.Equal(1L, await fx.CountAsync(f.C.Org, "SELECT count(*) FROM app.report_schedule_run WHERE schedule_id = @s", ("s", id)));
        var d1 = await CsvDeliveryAsync(fx, f.C.Org, id, f.R1.Id) ?? throw new Xunit.Sdk.XunitException("R1 has a csv_file delivery");
        var d2 = await CsvDeliveryAsync(fx, f.C.Org, id, f.C.Admin2Id) ?? throw new Xunit.Sdk.XunitException("R2 has a csv_file delivery");

        var r1 = await FileAsync(f.R1.Client, d1);
        Assert.Contains(f.PartA, r1, StringComparison.Ordinal);
        Assert.DoesNotContain(f.PartB, r1, StringComparison.Ordinal);
        Assert.Empty(CostHeaders(r1.Split("\r\n")[0]));
        var r2 = await FileAsync(f.C.Admin2, d2);
        Assert.Contains(f.PartA, r2, StringComparison.Ordinal);
        Assert.Contains(f.PartB, r2, StringComparison.Ordinal);
        Assert.NotEmpty(CostHeaders(r2.Split("\r\n")[0]));
        await FileAsync(f.R1.Client, d2, HttpStatusCode.NotFound);

        foreach (var who in new[] { f.R1.Id, f.C.Admin2Id })
        {
            Assert.True(await NoticesAsync(fx, f.C.Org, who, ScheduleNoticeLike) >= 1, "an in-app notice per recipient");
            Assert.True(await EmailsAsync(fx, f.C.Org, who, ScheduleNoticeLike) >= 1, "an enqueued email per recipient");
            var text = await NoticeTextAsync(fx, f.C.Org, who, ScheduleNoticeLike);
            Assert.Contains("/reports/schedules/deliveries/", text, StringComparison.Ordinal); // Run 6 K329: the delivery link is the frontend route (ReportingDeliveryLinks)
            Assert.DoesNotContain(f.PartA, text, StringComparison.Ordinal); // a link, never the rows
        }

        Assert.True(await AuditSinceAsync(fx, f.C.Org, DeliveryRecorded, seq) >= 2, "reporting.delivery.recorded per recipient");
        Assert.Equal("false", await fx.AsAppAsync(f.C.Org, c => Sql.ScalarAsync<string>(c, "SELECT cost_included::text FROM app.report_delivery WHERE id = @d", ("d", d1))));
    }

    [Fact] // RPT-03-AC4: R3 deactivated and R4 whose role lost reports.view after the save are skipped (status skipped, a reason, no file, no notice, no email); the other recipient is delivered
    public async Task RPT03_AC4_GivenLostAccessAndDeactivated_WhenJobRuns_ThenSkippedAndLoggedOthersDelivered()
    {
        var f = await FAsync();
        var role = await RoleAsync(f.C.Admin, "r6r4-r4", "reports.view", "reports.export", "inventory.view", "inventory.export");
        var r3 = await fx.CreateUserWithRoleAsync(f.C.Org, "Rita Three", $"r3.{Hex(8)}@{f.C.I.Code}.test".ToLowerInvariant(), role);
        var r4 = await fx.CreateUserWithRoleAsync(f.C.Org, "Rob Four", $"r4.{Hex(8)}@{f.C.I.Code}.test".ToLowerInvariant(), await RoleAsync(f.C.Admin, "r6r4-r4b", "reports.view", "reports.export", "inventory.view", "inventory.export"));
        var id = await ScheduleAsync(f, r3, r4, f.C.Admin2Id);

        var u3 = await Inv.StatusAsync(await f.C.Admin.GetAsync($"/api/v1/users/{r3}"), HttpStatusCode.OK, "GET R3");
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await f.C.Admin.PostAsync($"/api/v1/users/{r3}/deactivate", new { reason = "Left the company (QA)", rowVersion = I(u3, "rowVersion") }));
        var r4Role = await fx.AsAppAsync(f.C.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT role_id FROM app.role_assignment WHERE user_id = @u LIMIT 1", ("u", r4)));
        var rv = await Inv.StatusAsync(await f.C.Admin.GetAsync($"/api/v1/roles/{r4Role}"), HttpStatusCode.OK, "GET R4 role");
        await Inv.OkAsync(await f.C.Admin.PutAsync($"/api/v1/roles/{r4Role}", new
        {
            name = S(rv, "name"), description = (string?)null, sessionTimeoutOverrideMinutes = (int?)null, permissions = new[] { "inventory.view" }, rowVersion = I(rv, "rowVersion"),
        }), "remove reports.view from R4's role");

        await RunDueAsync(f, id);

        foreach (var gone in new[] { r3, r4 })
        {
            Assert.True(await DeliveriesAsync(fx, f.C.Org, id, gone, skipped: true) >= 1, "a skipped delivery row");
            Assert.Equal(0L, await DeliveriesAsync(fx, f.C.Org, id, gone, skipped: false));
            Assert.Equal(0L, await NoticesAsync(fx, f.C.Org, gone, ScheduleNoticeLike));
            Assert.Equal(0L, await EmailsAsync(fx, f.C.Org, gone, ScheduleNoticeLike));
            Assert.Equal(0L, await fx.CountAsync(f.C.Org, "SELECT count(*) FROM app.report_delivery WHERE schedule_id = @s AND recipient_user_id = @u AND (reason_code IS NULL OR file_id IS NOT NULL)",
                ("s", id), ("u", gone)));
        }

        Assert.NotNull(await CsvDeliveryAsync(fx, f.C.Org, id, f.C.Admin2Id));
    }

    [Fact] // RPT-03-AC5: a completed run, then the job again and two workers at once: the claim row blocks them; no second file, notice, email or delivery row
    public async Task RPT03_AC5_GivenCompletedRun_WhenRetriedAndRaced_ThenNothingDeliveredTwice()
    {
        var f = await FAsync();
        var id = await ScheduleAsync(f, f.C.Admin2Id);
        await RunDueAsync(f, id);
        var deliveries = await DeliveriesAsync(fx, f.C.Org, id);
        var notices = await NoticesAsync(fx, f.C.Org, f.C.Admin2Id, ScheduleNoticeLike);
        var emails = await EmailsAsync(fx, f.C.Org, f.C.Admin2Id, ScheduleNoticeLike);
        Assert.True(deliveries >= 1);

        // the same period again: put next_run back to the claimed slot (a retried cycle) and run with two workers
        var period = await fx.AsAppAsync(f.C.Org, c => Sql.ScalarAsync<string>(c, "SELECT period_key FROM app.report_schedule_run WHERE schedule_id = @s", ("s", id)));
        await AppExecAsync(fx, f.C.Org, "UPDATE app.report_schedule SET next_run_local = to_timestamp(@p, 'YYYY-MM-DD\"T\"HH24:MI')::timestamp, row_version = row_version + 1 WHERE id = @s",
            ("p", period), ("s", id));
        await RunScheduleJobAsync(fx, f.C.Org, 2);

        Assert.Equal(1L, await fx.CountAsync(f.C.Org, "SELECT count(*) FROM app.report_schedule_run WHERE schedule_id = @s AND period_key = @p", ("s", id), ("p", period)));
        Assert.Equal(deliveries, await DeliveriesAsync(fx, f.C.Org, id));
        Assert.Equal(notices, await NoticesAsync(fx, f.C.Org, f.C.Admin2Id, ScheduleNoticeLike));
        Assert.Equal(emails, await EmailsAsync(fx, f.C.Org, f.C.Admin2Id, ScheduleNoticeLike));
    }

    [Fact] // RPT-03 / R 10.2: the delivery log never holds rows: no report_delivery row carries a part number or a CSV line; no column holds content
    public async Task RPT03_GivenDeliveredRun_WhenLogRead_ThenNoRowContent()
    {
        var f = await FAsync();
        var id = await ScheduleAsync(f, f.C.Admin2Id);
        await RunDueAsync(f, id);
        var text = await fx.AsAppAsync(f.C.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(string_agg(to_jsonb(d)::text, ' '), '') FROM app.report_delivery d WHERE schedule_id = @s", ("s", id)));
        Assert.False(string.IsNullOrEmpty(text));
        Assert.DoesNotContain(f.PartA, text, StringComparison.Ordinal);
        Assert.DoesNotContain(f.PartB, text, StringComparison.Ordinal);
    }

    [Fact] // RPT-03-AC8: pause (audited), a due paused schedule delivers nothing; resume and retire audited; a retired schedule stays listed; DELETE is refused
    public async Task RPT03_AC8_GivenActiveSchedule_WhenPausedResumedRetired_ThenAuditedAndPausedDeliversNothing()
    {
        var f = await FAsync();
        var id = await ScheduleAsync(f, f.C.Admin2Id);
        async Task<int?> RvAsync() => I(await Inv.StatusAsync(await f.C.Admin.GetAsync($"{Schedules}/{id}"), HttpStatusCode.OK, "GET schedule"), "rowVersion");

        await Ok2xxAsync(await WriteAsync(f.C.Admin, $"{Schedules}/{id}/pause", new { reason = "Stocktake week (QA)", rowVersion = await RvAsync() }), "pause");
        Assert.Equal(1, await MakeDueAsync(fx, f.C.Org, id));
        await RunScheduleJobAsync(fx, f.C.Org);
        Assert.Equal(0L, await DeliveriesAsync(fx, f.C.Org, id));
        await Ok2xxAsync(await WriteAsync(f.C.Admin, $"{Schedules}/{id}/resume", new { reason = "Stocktake done (QA)", rowVersion = await RvAsync() }), "resume");
        await Ok2xxAsync(await WriteAsync(f.C.Admin, $"{Schedules}/{id}/retire", new { reason = "No longer reviewed (QA)", rowVersion = await RvAsync() }), "retire");

        foreach (var a in new[] { SchedulePaused, ScheduleResumed, ScheduleRetired }) Assert.Equal(1L, await fx.AuditCountAsync(f.C.Org, a, id));
        Assert.Equal("retired", await fx.AsAppAsync(f.C.Org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.report_schedule WHERE id = @s", ("s", id))));
        var del = await R3Fix.DeleteAsync(f.C.Admin, $"{Schedules}/{id}");
        Assert.True(del.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound, $"DELETE refused, got {(int)del.StatusCode}");
        Assert.Equal(1L, await fx.CountAsync(f.C.Org, "SELECT count(*) FROM app.report_schedule WHERE id = @s", ("s", id)));
    }

    [Fact] // RPT-03-AC9: organization B gets 404 for A's schedule; a user without reports.view gets 403 on the list
    public async Task RPT03_AC9_GivenOtherOrgAndNoVerb_WhenReading_Then404And403()
    {
        var f = await FAsync();
        var id = await ScheduleAsync(f, f.C.Admin2Id);
        var b = await CtxAsync(fx, "r6r4-sched-b");
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Schedules}/{id}")).StatusCode);
        var noView = await f.C.PermsAsync(fx, "r6r4-noview", [], "inventory.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await noView.Client.GetAsync(Schedules)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.C.Admin.GetAsync($"{Schedules}/{id}")).StatusCode); // control
    }
}
