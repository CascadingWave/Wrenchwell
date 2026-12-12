using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.R4Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;
using Onb = Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R3, ONB-R7-8 queued report exports above queue_rows, red first. Gate 3: replaces 422 export_queue_required for INTERACTIVE exports
/// only (scheduled delivery keeps failing; EnsureCapAsync is split); app.report_export_request rows for the requester only; access rechecked
/// when the job runs and at download (a failed job or a 404); export_retention_days (new seed data) then 410 export_expired; ONE
/// reporting.export.created when the file is made; events reporting.export.queued / .downloaded / .expired. Seams: R3Q1 and R3Q5. The
/// 12 000-row fixture is scaled down through rule data (queue_rows 2, max_rows 50, three stock rows): the thresholds are what is tested.
/// The cost-gate half of AC4 (a saved report with cost columns requested by a holder of the cost verb at one site of two) is not driven
/// here: the saved report would have to be shared to that user first; it is listed in the report as owed. Synthetic data only.
/// </summary>
public sealed class R3QueuedExportTests(TestDatabase fx)
{
    private const string Queued = "reporting.export.queued";
    private const string Downloaded = "reporting.export.downloaded";
    private const string Created = "reporting.export.created";

    private async Task<(Ctx C, Guid Report)> FixtureAsync(string key, int queueRows = 2, int maxRows = 50)
    {
        var c = await CtxAsync(fx, key);
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        var report = await SaveOkAsync(c.Admin, "Stock R3 queue " + Onb.Hex(6), Spec("ds_stock", ["part", "site", "on_hand"]));
        await RulesAsync(fx, c, "reporting.export", ("max_rows", maxRows), ("queue_rows", queueRows), ("export_retention_days", 30));
        return (c, report);
    }

    private static Task<HttpResponseMessage> RequestAsync(ApiClient c, Guid report, string? op = null) => Onb.OpPostAsync(c, Onb.ReportExports, new { savedReportId = report }, op);

    private static async Task<Guid> QueuedIdAsync(ApiClient c, Guid report, string? op = null)
    {
        var res = await RequestAsync(c, report, op);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Accepted, $"queued export request: 202, got {(int)res.StatusCode}: {text}");
        return Guid.Parse((string)(JsonNode.Parse(text) as JsonObject)!["id"]!);
    }

    private Task<string> RequestRowAsync(Guid org, Guid id) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn, "SELECT coalesce(status, '') || '|' || coalesce(failure_code, '-') || '|' || coalesce(file_id::text, '-') FROM app.report_export_request WHERE id = @i", ("i", id)));

    private Task<long> RequestsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.report_export_request");

    // ================================================================================================ AC1

    [Fact] // ONB-R7-8-AC1 (red): over queue_rows the request answers 202 with an id; the retry with the same operation id returns the same id (Idempotent-Replayed); one request row and one reporting.export.queued; the job ends ready with a stored file of every row plus header (BOM, CRLF), one reporting.export.created when the file is made, and the event row count equals the file
    public async Task ONB_R7_8_AC1_GivenOverQueueRows_WhenRequestedAndRun_ThenQueuedThenReadyFile()
    {
        var (c, report) = await FixtureAsync("r7r3-q-ac1");
        var seq = await SeqAsync(fx, c.Org);
        var op = Guid.NewGuid().ToString();

        var id = await QueuedIdAsync(c.Admin, report, op);
        var retry = await RequestAsync(c.Admin, report, op);
        var retryText = await retry.Content.ReadAsStringAsync();
        Assert.True(retry.IsSuccessStatusCode, $"retry: {(int)retry.StatusCode} {retryText}");
        Assert.Equal(id.ToString(), (string?)(JsonNode.Parse(retryText) as JsonObject)?["id"]);
        Assert.True(retry.Headers.Contains("Idempotent-Replayed"), "the retry carries Idempotent-Replayed");
        Assert.Equal(1L, await RequestsAsync(c.Org));
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, Queued, seq));
        Assert.Equal(0L, await AuditSinceAsync(fx, c.Org, Created, seq)); // Gate 3: created when the file is made

        await RunQueuedAsync(fx, c.Org);

        Assert.StartsWith("ready|", await RequestRowAsync(c.Org, id), StringComparison.Ordinal);
        var file = await c.Admin.GetAsync($"{Onb.ReportExports}/{id}/file");
        var bytes = await file.Content.ReadAsByteArrayAsync();
        Assert.True(file.StatusCode == HttpStatusCode.OK, $"download: {(int)file.StatusCode}");
        Assert.True(Onb.HasBom(bytes), "UTF-8 with BOM");
        var text = new UTF8Encoding(false).GetString(bytes).TrimStart('﻿');
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var created = Assert.Single(await Onb.PayloadsSinceAsync(fx, c.Org, Created, seq));
        var count = (int)FindNumber(JsonNode.Parse(created), "row_count")!.Value;
        Assert.True(count >= 3, "the export holds the three stock rows: " + created);
        Assert.Equal(count + 1, lines.Length);
        var queued = Assert.Single(await Onb.PayloadsSinceAsync(fx, c.Org, Queued, seq));
        Assert.Equal(count, (int)FindNumber(JsonNode.Parse(queued), "row_count")!.Value);
    }

    // ================================================================================================ AC2

    [Fact] // ONB-R7-8-AC2 (red-adjacent): over max_rows the request is 422 export_too_large with rowCount and maxRows before anything is queued; no row and no event
    public async Task ONB_R7_8_AC2_GivenOverMaxRows_WhenRequested_Then422AndNothingQueued()
    {
        var (c, report) = await FixtureAsync("r7r3-q-ac2", queueRows: 1, maxRows: 2);
        var seq = await SeqAsync(fx, c.Org);
        var res = await RequestAsync(c.Admin, report);
        await RefusedCodeAsync(res, 422, "export_too_large", "queued request over max_rows");
        Assert.Equal(0L, await AuditSinceAsync(fx, c.Org, Queued, seq));
        Assert.Equal(0L, await RequestsAsync(c.Org));
    }

    // ================================================================================================ AC3

    [Fact] // ONB-R7-8-AC3 (red): the requester's right is removed before the job starts: the request becomes failed with failure_code access_changed, no file is stored
    public async Task ONB_R7_8_AC3_GivenRightRemovedBeforeRun_WhenJobRuns_ThenFailedAccessChanged()
    {
        var (c, report) = await FixtureAsync("r7r3-q-ac3");
        var user = await c.PermsAsync(fx, "r7r3-q-req", [], "reports.view", "reports.create", "reports.export", "inventory.view", "inventory.export");
        var mine = await SaveOkAsync(user.Client, "Stock mine R3 " + Onb.Hex(6), Spec("ds_stock", ["part", "site", "on_hand"]));
        _ = report;
        var id = await QueuedIdAsync(user.Client, mine);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.role_assignment SET effective_from = now() - interval '2 minutes', effective_to = now() - interval '1 minute' WHERE org_id = @o AND user_id = @u", ("o", c.Org), ("u", user.Id)); // setup: the right is gone (Developer, disclosed: effective_from moved back so ck_role_assignment_range holds)

        await RunQueuedAsync(fx, c.Org);

        Assert.Equal("failed|access_changed|-", await RequestRowAsync(c.Org, id));
    }

    // ================================================================================================ AC4

    [Fact] // ONB-R7-8-AC4 (red): another user holding reports.export and the second Administrator get 404 for view, file and cancel of the requester's export
    public async Task ONB_R7_8_AC4_GivenOtherUsers_WhenReadingOrCancelling_Then404()
    {
        var (c, report) = await FixtureAsync("r7r3-q-ac4");
        var other = await c.PermsAsync(fx, "r7r3-q-other", [], "reports.view", "reports.export", "inventory.view", "inventory.export");
        var id = await QueuedIdAsync(c.Admin, report);
        foreach (var who in new[] { other.Client, c.Admin2 })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await who.GetAsync($"{Onb.ReportExports}/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await who.GetAsync($"{Onb.ReportExports}/{id}/file")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Onb.OpPostAsync(who, $"{Onb.ReportExports}/{id}/cancel", new { })).StatusCode);
        }

        Assert.StartsWith("queued|", await RequestRowAsync(c.Org, id), StringComparison.Ordinal);
    }

    [Fact] // NC1_ (negative control for AC4): the requester views their own export (200)
    public async Task NC1_ONB_R7_8_AC4_GivenRequester_WhenViewing_Then200()
    {
        var (c, report) = await FixtureAsync("r7r3-q-nc1");
        var id = await QueuedIdAsync(c.Admin, report);
        Assert.Equal(HttpStatusCode.OK, (await c.Admin.GetAsync($"{Onb.ReportExports}/{id}")).StatusCode);
    }

    // ================================================================================================ AC5

    [Fact] // ONB-R7-8-AC5 (red): a ready export within retention downloads and audits reporting.export.downloaded; past export_retention_days the download answers 410 export_expired and the request row and its events remain
    public async Task ONB_R7_8_AC5_GivenReadyExport_WhenWithinAndPastRetention_ThenDownloadThen410()
    {
        var (c, report) = await FixtureAsync("r7r3-q-ac5");
        var id = await QueuedIdAsync(c.Admin, report);
        await RunQueuedAsync(fx, c.Org);
        var seq = await SeqAsync(fx, c.Org);
        Assert.Equal(HttpStatusCode.OK, (await c.Admin.GetAsync($"{Onb.ReportExports}/{id}/file")).StatusCode);
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, Downloaded, seq));

        // setup: the export is older than its retention (superuser, triggers off)
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.report_export_request SET expires_at = now() - interval '1 day', updated_at = now() - interval '31 days' WHERE org_id = @o AND id = @i", ("o", c.Org), ("i", id));
        await RefusedCodeAsync(await c.Admin.GetAsync($"{Onb.ReportExports}/{id}/file"), 410, "export_expired", "download past retention");
        Assert.Equal(1L, await RequestsAsync(c.Org));
        Assert.True(await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", Queued)) >= 1, "the queued event remains");
    }

    // ================================================================================================ AC6

    [Fact] // ONB-R7-8-AC6 (red): cancel works only while queued (a second cancel is 409 export_not_cancellable) and a cancelled export never produces a file
    public async Task ONB_R7_8_AC6_GivenQueuedExport_WhenCancelled_ThenCancelledAndNoFile()
    {
        var (c, report) = await FixtureAsync("r7r3-q-ac6");
        var id = await QueuedIdAsync(c.Admin, report);
        var cancel = await Onb.OpPostAsync(c.Admin, $"{Onb.ReportExports}/{id}/cancel", new { });
        Assert.True(cancel.IsSuccessStatusCode, $"cancel: {(int)cancel.StatusCode} {await cancel.Content.ReadAsStringAsync()}");
        await RefusedCodeAsync(await Onb.OpPostAsync(c.Admin, $"{Onb.ReportExports}/{id}/cancel", new { }), 409, "export_not_cancellable", "second cancel");

        await RunQueuedAsync(fx, c.Org);

        Assert.Equal("cancelled|-|-", await RequestRowAsync(c.Org, id));
    }

    // ================================================================================================ AC8

    // QA qa24, fix round 3 FR-R7-7 (disclosed amendment): over queue_rows the GET export now answers 422 export_queue_required again (fix round 3: the queue is POST
    // /reports/exports only) and stores no request; the at-or-under half is unchanged.
    [Fact] // ONB-R7-8-AC8 (regression net): at or under queue_rows the saved export streams as in Run 6 with one reporting.export.created; over queue_rows the GET export answers 422 export_queue_required and stores no request (fix round 3)
    public async Task ONB_R7_8_AC8_GivenStreamedExport_WhenAtOrOverQueueRows_ThenStreamsOrNoQueueRequired()
    {
        var (c, report) = await FixtureAsync("r7r3-q-ac8", queueRows: 10000, maxRows: 50000);
        var seq = await SeqAsync(fx, c.Org);
        Assert.Equal(HttpStatusCode.OK, (await c.Admin.GetAsync($"{Saved}/{report}/export")).StatusCode);
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, Created, seq));

        await RulesAsync(fx, c, "reporting.export", ("max_rows", 50000), ("queue_rows", 1), ("export_retention_days", 30));
        var requests = await RequestsAsync(c.Org);
        var over = await c.Admin.GetAsync($"{Saved}/{report}/export");
        var body = await over.Content.ReadAsStringAsync();
        Assert.True((int)over.StatusCode == 422 && HasCode(body, "export_queue_required"), $"GET export over queue_rows: 422 export_queue_required, got {(int)over.StatusCode}: {body}");
        Assert.Equal(requests, await RequestsAsync(c.Org));
    }

    [Fact] // ONB-R7-8-AC8 (regression net): a scheduled delivery over queue_rows still delivers no CSV (never truncates, never queues)
    public async Task ONB_R7_8_AC8_GivenScheduledDeliveryOverQueueRows_WhenRun_ThenRunFails()
    {
        var (c, report) = await FixtureAsync("r7r3-q-ac8s", queueRows: 1, maxRows: 50000);
        var schedule = await ScheduleOkAsync(c.Admin, ScheduleBody("Queue R3 " + Onb.Hex(6), report, [c.Admin2Id], frequency: "daily", timeOfDay: "00:00"));
        Assert.Equal(1, await MakeDueAsync(fx, c.Org, schedule));
        await RunScheduleJobAsync(fx, c.Org);
        Assert.Null(await CsvDeliveryAsync(fx, c.Org, schedule, c.Admin2Id)); // no delivered CSV: the run never truncates and never queues
    }
}
