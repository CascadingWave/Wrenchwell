using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.R4Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R4b sibling tests of ruling K329 (builder B4; the server owns the decisions the UI shows): the RPT-21 recorded send
/// POST /reports/exec-summary/send records one delivery per recipient (method in_app, schedule and run null) and refuses a non-user with
/// nothing recorded; every link the server emits starts with the frontend routes (/reports/schedules/deliveries/{id},
/// /reports/exec-summary?month=); GET /reports/packets lists only the caller's own record packets. Synthetic data only.
/// </summary>
public sealed class R4bServerTests(TestDatabase fx)
{
    private const string Send = Base + "/exec-summary/send";
    private const string Packets = Base + "/packets";

    private static string LastMonth() => Month(new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddMonths(-1));

    private Task<long> SendRowsAsync(Guid org, Guid user) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.report_delivery WHERE recipient_user_id = @u AND schedule_id IS NULL AND method = 'in_app' AND status = 'delivered'", ("u", user));

    [Fact] // K329 (3): one in_app delivery row per recipient, reporting.delivery.recorded per recipient; a non-user id is 422 and nothing is recorded
    public async Task K329_GivenSend_WhenRecipientsGiven_ThenOneDeliveryPerRecipientAndNonUserRefused()
    {
        var c = await CtxAsync(fx, "r6r4b-send");
        var before = await SendRowsAsync(c.Org, c.Admin2Id);
        var seq = await SeqAsync(fx, c.Org);
        var result = await Ok2xxAsync(await WriteAsync(c.Admin, Send, new Dictionary<string, object?> { ["month"] = LastMonth(), ["recipientIds"] = new[] { c.Admin2Id } }), "send");
        Assert.Equal(before + 1, await SendRowsAsync(c.Org, c.Admin2Id));
        Assert.True(await AuditSinceAsync(fx, c.Org, DeliveryRecorded, seq) >= 1, "reporting.delivery.recorded");
        Assert.Single(ItemsOf(result["recipients"]));

        var stranger = Guid.CreateVersion7();
        var total = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_delivery");
        await RefusedAnyAsync(await WriteAsync(c.Admin, Send, new Dictionary<string, object?> { ["month"] = LastMonth(), ["recipientIds"] = new[] { c.Admin2Id, stranger } }),
            422, "a non-user recipient", "schedule_recipient_invalid");
        Assert.Equal(total, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_delivery"));
    }

    [Fact] // K329 (1, 2): the notice link and the delivery log link are /reports/schedules/deliveries/{id}; the summary printLink is /reports/exec-summary?month=; canSend is exposed
    public async Task K329_GivenServerLinks_WhenRead_ThenFrontendRoutes()
    {
        var c = await CtxAsync(fx, "r6r4b-links");
        var month = LastMonth();
        var summary = await Ok2xxAsync(await c.Admin.GetAsync($"{ExecSummary}?month={month}"), "GET summary");
        Assert.Equal($"/reports/exec-summary?month={month}", S(summary, "printLink"));
        Assert.True(B(summary, "canSend") == true, "an administrator may send: " + summary.ToJsonString());

        var result = await Ok2xxAsync(await WriteAsync(c.Admin, Send, new Dictionary<string, object?> { ["month"] = month, ["recipientIds"] = new[] { c.Admin2Id } }), "send");
        var delivery = S(ItemsOf(result["recipients"]).Single(), "deliveryId") ?? throw new Xunit.Sdk.XunitException("a delivery id: " + result.ToJsonString());
        var text = await NoticeTextAsync(fx, c.Org, c.Admin2Id, ScheduleNoticeLike);
        Assert.Contains($"/reports/schedules/deliveries/{delivery}", text, StringComparison.OrdinalIgnoreCase);
        var log = ItemsOf(await JsonOfAsync(await c.Admin2.GetAsync($"{Deliveries}?mine=true")));
        Assert.Contains(log, d => (S(d, "link") ?? string.Empty).StartsWith("/reports/schedules/deliveries/", StringComparison.Ordinal));
    }

    [Fact] // K329 (4): GET /reports/packets lists the caller's own packets only (another administrator does not see them)
    public async Task K329_GivenPacketRequested_WhenListed_ThenOnlyTheRequestersPackets()
    {
        var c = await CtxAsync(fx, "r6r4b-packets");
        var wo = await OrderAtAsync(fx, c, siteB: false);
        var id = Inv.Id(await Ok2xxAsync(await WriteAsync(c.Admin, Exports, new Dictionary<string, object?>
        {
            ["kind"] = "record_packet", ["entityType"] = "work_order", ["entityId"] = wo, ["formats"] = new[] { "readable", "electronic" },
        }), "request packet"));
        var mine = ItemsOf(await JsonOfAsync(await c.Admin.GetAsync(Packets)));
        Assert.Contains(mine, p => S(p, "id") == id.ToString());
        var theirs = await c.Admin2.GetAsync(Packets);
        Assert.Equal(HttpStatusCode.OK, theirs.StatusCode);
        Assert.DoesNotContain(ItemsOf(await JsonOfAsync(theirs)), p => S(p, "id") == id.ToString());
    }

    // ================================================================================================ K330: asset and PM schedule packets

    private static Dictionary<string, object?> PacketBody(string type, Guid id) => new()
    {
        ["kind"] = "record_packet", ["entityType"] = type, ["entityId"] = id, ["formats"] = new[] { "readable", "electronic" },
    };

    /// <summary>Requests a packet as the administrator, runs the queue (bounded) and returns the ZIP entries.</summary>
    private async Task<Dictionary<string, byte[]>> PacketZipAsync(Ctx c, string type, Guid id)
    {
        var packet = Inv.Id(await Ok2xxAsync(await WriteAsync(c.Admin, Exports, PacketBody(type, id)), $"request {type} packet"));
        JsonObject? job = null;
        for (var i = 0; i < 5 && (job is null || !IsReady(job)); i++)
        {
            await RunQueuedAsync(fx, c.Org);
            job = await Ok2xxAsync(await c.Admin.GetAsync($"{Exports}/{packet}"), "GET packet");
            Assert.False(IsFailed(job), $"the {type} packet did not fail: " + job.ToJsonString());
        }

        Assert.True(job is not null && IsReady(job), $"the {type} packet is ready: " + job?.ToJsonString());
        return await UnzipAsync(await DownloadPacketAsync(c.Admin, packet));
    }

    [Fact] // K330: an asset packet holds the record, its status history, its work orders (number and status), attachments list, audit trail, index.html and a manifest
    public async Task K330_GivenAsset_WhenPacketRequested_ThenZipHoldsItsParts()
    {
        var c = await CtxAsync(fx, "r6r4b-asset-pk");
        var wo = await OrderAtAsync(fx, c, siteB: false); // an order on the plain asset of Site A
        var detail = await Ok2xxAsync(await c.Admin.GetAsync($"/api/v1/assets/{c.X.PlainAsset}"), "GET asset");
        Assert.True(B(detail, "canRequestPacket") == true, "the asset view carries the server decision: " + detail.ToJsonString());
        var zip = await PacketZipAsync(c, "asset", c.X.PlainAsset);
        foreach (var part in new[] { "records/asset.json", "records/asset.csv", "records/history.json", "records/work_orders.json", "records/attachments.csv", "records/audit_trail.json",
                     "index.html", "manifest.json" })
            Assert.True(zip.ContainsKey(part), $"{part} in the asset packet: {string.Join(", ", zip.Keys)}");
        Assert.Contains(wo.ToString(), System.Text.Encoding.UTF8.GetString(zip["records/work_orders.json"]), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(c.X.PlainAsset.ToString(), System.Text.Encoding.UTF8.GetString(zip["records/asset.json"]), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // K330: a PM schedule packet holds the record, its versions, its cycles, the audit trail, index.html and a manifest; the PM view carries canRequestPacket
    public async Task K330_GivenPmSchedule_WhenPacketRequested_ThenZipHoldsItsParts()
    {
        var c = await CtxAsync(fx, "r6r4b-pm-pk");
        var schedule = Guid.CreateVersion7();
        var number = "PM-" + Hex(8);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_schedule (org_id, id, number, name, state, work_order_type_id, priority_id, lead_time_days, early_completion_rule, created_by, updated_by)
            VALUES (@o, @id, @num, 'Monthly pump service (QA K330)', 'active', @type, @prio, 7, 'from_previous_due', @a, @a)
            """, ("o", c.Org), ("id", schedule), ("num", number), ("type", c.X.TypeRoutinePm), ("prio", c.X.PrioRoutine), ("a", c.AdminId));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_instance (org_id, id, pm_schedule_id, asset_id, site_id, site_tz_id, activated_local_date, created_by, updated_by)
            VALUES (@o, @id, @p, @asset, @site, 'America/Chicago', DATE '2025-01-01', @a, @a)
            """, ("o", c.Org), ("id", Guid.CreateVersion7()), ("p", schedule), ("asset", c.X.PlainAsset), ("site", c.SiteA), ("a", c.AdminId));
        var view = await Ok2xxAsync(await c.Admin.GetAsync($"/api/v1/scheduling/pm/{schedule}"), "GET PM schedule");
        Assert.True(B(view, "canRequestPacket") == true, "the PM view carries the server decision: " + view.ToJsonString());
        var zip = await PacketZipAsync(c, "pm_schedule", schedule);
        foreach (var part in new[] { "records/pm_schedule.json", "records/history.json", "records/cycles.json", "records/cycles.csv", "records/audit_trail.json", "index.html", "manifest.json" })
            Assert.True(zip.ContainsKey(part), $"{part} in the PM packet: {string.Join(", ", zip.Keys)}");
        Assert.Contains(number, System.Text.Encoding.UTF8.GetString(zip["records/pm_schedule.json"]), StringComparison.Ordinal);
    }

    [Fact] // K330: an Auditor whose records.export is limited to Site A gets 403 packet_needs_all_sites for an asset and a PM schedule packet; nothing is queued; canRequestPacket is false
    public async Task K330_GivenAuditorWithoutAllSites_WhenRequesting_Then403PacketNeedsAllSites()
    {
        var c = await CtxAsync(fx, "r6r4b-aud-pk");
        var auditor = await c.BaselineAsync(fx, "k330aud", Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Auditor, c.SiteA);
        var jobs = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'record_packet'");
        await RefusedAnyAsync(await WriteAsync(auditor.Client, Exports, PacketBody("asset", c.X.PlainAsset)), 403, "asset packet, Site A export only", "packet_needs_all_sites");
        await RefusedAnyAsync(await WriteAsync(auditor.Client, Exports, PacketBody("pm_schedule", Guid.CreateVersion7())), 403, "PM packet, Site A export only", "packet_needs_all_sites");
        Assert.Equal(jobs, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'record_packet'"));
        var detail = await auditor.Client.GetAsync($"/api/v1/assets/{c.X.PlainAsset}");
        if (detail.StatusCode == HttpStatusCode.OK) Assert.False(B(await JsonOfAsync(detail), "canRequestPacket") == true, "no packet action without export on every site");
    }

    // ================================================================================================ K332: the run completes and the next slot is stored

    private async Task<(Ctx C, Guid Schedule)> DueScheduleAsync(string key)
    {
        var c = await CtxAsync(fx, key);
        var report = await SaveOkAsync(c.Admin, "K332 orders (QA) " + Hex(4), Spec("ds_work_orders", ["number", "status"]));
        var schedule = await ScheduleOkAsync(c.Admin, ScheduleBody("K332 weekly (QA) " + Hex(6), report, [c.Admin2Id]));
        Assert.Equal(1, await MakeDueAsync(fx, c.Org, schedule));
        return (c, schedule);
    }

    private Task<string> RunStateAsync(Guid org, Guid schedule) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn, "SELECT string_agg(status || ':' || attempt, ',' ORDER BY claimed_at) FROM app.report_schedule_run WHERE schedule_id = @s", ("s", schedule)));

    /// <summary>True when next_run_local is after the organization-zone wall time now (America/Chicago in the fixture).</summary>
    private Task<string> NextRunAheadAsync(Guid org, Guid schedule) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn,
            "SELECT (next_run_local > (now() AT TIME ZONE 'America/Chicago'))::text || '|' || (extract(isodow FROM next_run_local))::int || '|' || to_char(next_run_local, 'HH24:MI') FROM app.report_schedule WHERE id = @s",
            ("s", schedule)));

    [Fact] // K332: one job cycle: the run is completed (not failed) and next_run_local is advanced to the next slot (Monday 06:00, organization zone)
    public async Task K332_GivenDueSchedule_WhenOneCycle_ThenRunCompletedAndNextSlotStored()
    {
        var (c, schedule) = await DueScheduleAsync("r6r4b-k332a");
        await RunScheduleJobAsync(fx, c.Org);
        Assert.Equal("completed:1", await RunStateAsync(c.Org, schedule));
        Assert.Equal("true|1|06:00", await NextRunAheadAsync(c.Org, schedule));
        Assert.True(await DeliveriesAsync(fx, c.Org, schedule, c.Admin2Id) >= 1, "the recipient was delivered");
    }

    [Fact] // K332: a second cycle (the schedule is no longer due) delivers nothing new and claims nothing new
    public async Task K332_GivenCompletedCycle_WhenSecondCycle_ThenNothingNew()
    {
        var (c, schedule) = await DueScheduleAsync("r6r4b-k332b");
        await RunScheduleJobAsync(fx, c.Org);
        var deliveries = await DeliveriesAsync(fx, c.Org, schedule);
        var notices = await NoticesAsync(fx, c.Org, c.Admin2Id, ScheduleNoticeLike);
        await RunScheduleJobAsync(fx, c.Org, 2);
        Assert.Equal(deliveries, await DeliveriesAsync(fx, c.Org, schedule));
        Assert.Equal(notices, await NoticesAsync(fx, c.Org, c.Admin2Id, ScheduleNoticeLike));
        Assert.Equal("completed:1", await RunStateAsync(c.Org, schedule));
    }

    [Fact] // K332 sibling guard: a run that failed AFTER its recipients were delivered is retried once (attempt 2) and re-delivers nothing (no row, notice or file)
    public async Task K332_GivenFailureAfterDelivery_WhenRetried_ThenNothingRedelivered()
    {
        var (c, schedule) = await DueScheduleAsync("r6r4b-k332c");
        await RunScheduleJobAsync(fx, c.Org);
        var deliveries = await DeliveriesAsync(fx, c.Org, schedule);
        var notices = await NoticesAsync(fx, c.Org, c.Admin2Id, ScheduleNoticeLike);
        var files = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.file_object WHERE attached_to_type = 'report_delivery'");
        // force the failure the live E2E saw (setup only, triggers off): the run failed after delivery and the schedule is due for the same period again
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.report_schedule_run SET status = 'failed', error_type = 'ArgumentException' WHERE schedule_id = @s", ("s", schedule));
        var period = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT period_key FROM app.report_schedule_run WHERE schedule_id = @s", ("s", schedule)));
        await AppExecAsync(fx, c.Org, "UPDATE app.report_schedule SET next_run_local = to_timestamp(@p, 'YYYY-MM-DD\"T\"HH24:MI')::timestamp, row_version = row_version + 1 WHERE id = @s",
            ("p", period), ("s", schedule));
        await RunScheduleJobAsync(fx, c.Org);
        Assert.Equal("completed:2", await RunStateAsync(c.Org, schedule));
        Assert.Equal(deliveries, await DeliveriesAsync(fx, c.Org, schedule));
        Assert.Equal(notices, await NoticesAsync(fx, c.Org, c.Admin2Id, ScheduleNoticeLike));
        Assert.Equal(files, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.file_object WHERE attached_to_type = 'report_delivery'"));
        Assert.Equal("true|1|06:00", await NextRunAheadAsync(c.Org, schedule));
    }
}
