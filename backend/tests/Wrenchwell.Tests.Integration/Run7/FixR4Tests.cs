using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using Onb = Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 fix round 3 (FR-R7-1, FR-R7-5, FR-R7-7, FR-R7-8), QA qa24, red first. FR_R7_n is the n-th item of the fix list. Each test owns its
/// organization; rows are planted by SQL as the superuser (setup only); synthetic data only. The Developer's chosen behaviour:
/// - 1: a sweep (the Worker cycle that already runs ReportExportRequestService.ExpireDueAsync) clears the stored FILE CONTENT of report exports
///   expired for at least reporting.export content_clear_days (default 0) days after expires_at: app.file_object.content_cleared_at (M082)
///   set, the bytes gone from the store, the request row unchanged (expired, file_id kept), ONE reporting.export.content_cleared per sweep
///   with counts only. An export under an active legal hold (scope record, the request id) is not cleared and not counted. The download of
///   an expired export answers 410 export_expired before and after. Seam S1: the sweep is reached through OrganizationJobs: its existing
///   ExpireReportExportsAsync(org, ct), then any other public OrganizationJobs method whose name contains "Clear" and takes (Guid,
///   CancellationToken) (reflection, so this file compiles whether the Developer adds a separate entry or clears inside the expiry entry).
///   Seam S2: "bytes gone" is read through IFileStore.ExistsAsync(file_object.storage_key) on the test services (the same store the queued
///   job wrote through).
/// - 5: GET /api/v1/jobs carries runtime { version, minimum "10.0.15", status ok|warn }; GET /healthz discloses no runtime.
/// - 7: GET catalog and saved export ABOVE queue_rows answer 422 export_queue_required whose detail names POST /reports/exports, nothing
///   stored, with or without X-Requested-With; POST /reports/exports without an operation id is refused 400 operation_id_required, with one
///   queues 202 and replays the same request.
/// - 8: the anonymous intake photo upload with a Content-Length above intake.max_photo_mb + 1 MB is refused 413 before any token check,
///   nothing stored; a small photo with a valid form token is 201.
/// </summary>
public sealed class FixR4Tests(TestDatabase fx)
{
    private static string G6() => Guid.NewGuid().ToString("N")[..6];

    private static string Trim(string s) => s.Length > 400 ? s[..400] : s;

    // ================================================================================================ FR-R7-1 expired export content cleared

    private const string ContentCleared = "reporting.export.content_cleared";

    private async Task<Rpt.Ctx> ExportOrgAsync(string key, int contentClearDays = 0)
    {
        var c = await Rpt.CtxAsync(fx, key + "-" + G6());
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", 50), ("queue_rows", 2), ("export_retention_days", 30), ("content_clear_days", contentClearDays));
        return c;
    }

    /// <summary>A queued saved-report export run to ready: (request id, file id, report title).</summary>
    private async Task<(Guid Id, Guid File, string Title)> ReadyExportAsync(Rpt.Ctx c)
    {
        var title = "Stock fr4 " + Onb.Hex(6);
        var report = await R3Fix.SaveOkAsync(c.Admin, title, R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
        var q = await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { savedReportId = report });
        var qText = await q.Content.ReadAsStringAsync();
        Assert.True(q.StatusCode == HttpStatusCode.Accepted, $"setup: queued export request: 202, got {(int)q.StatusCode}: {qText}");
        var id = Guid.Parse((string)(JsonNode.Parse(qText) as JsonObject)!["id"]!);
        await R4Fix.RunQueuedAsync(fx, c.Org);
        var row = await RequestRowAsync(c.Org, id);
        Assert.True(row.StartsWith("ready|", StringComparison.Ordinal), "setup: the export is ready: " + row);
        return (id, Guid.Parse(row.Split('|')[2]), title);
    }

    private Task<string> RequestRowAsync(Guid org, Guid id) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn,
            "SELECT coalesce(status, '') || '|' || coalesce(failure_code, '-') || '|' || coalesce(file_id::text, '-') FROM app.report_export_request WHERE id = @i", ("i", id)));

    private async Task ExpireAsync(Guid org, Guid id, int daysAgo)
    {
        await fx.SuperExecWithoutTriggersAsync(
            $"UPDATE app.report_export_request SET expires_at = now() - interval '{daysAgo} days', updated_at = now() - interval '{daysAgo + 30} days' WHERE org_id = @o AND id = @i",
            ("o", org), ("i", id)); // setup: the export is past its retention (superuser, triggers off), as ONB_R7_8_AC5
        // Developer, fix round 3 (disclosed setup amendment, CSE-FR3-4 a): the sweep also requires the export's retention stamp to have
        // passed (the longest applicable policy), so the setup ages the stamp the same way as expires_at
        await fx.SuperExecWithoutTriggersAsync(
            $"UPDATE rules.retention_stamp SET retain_until = current_date - {daysAgo + 1} WHERE org_id = @o AND record_id = @i", // F1938: one day more (the sweep compares with the business date)
            ("o", org), ("i", id));
    }

    private Task<string> StorageKeyAsync(Guid org, Guid file) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn, "SELECT storage_key FROM app.file_object WHERE id = @f", ("f", file)));

    private Task<string> OriginalNameAsync(Guid org, Guid file) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn, "SELECT original_name FROM app.file_object WHERE id = @f", ("f", file)));

    /// <summary>Seam S2: whether the store still holds the file's bytes.</summary>
    private async Task<bool> StoredAsync(Guid org, Guid file)
    {
        var key = await StorageKeyAsync(org, file);
        await using var scope = fx.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IFileStore>().ExistsAsync(key);
    }

    /// <summary>app.file_object.content_cleared_at is set (the M082 column; a missing column throws, which is the red today).</summary>
    private Task<bool> ClearedAtSetAsync(Guid org, Guid file) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<bool>(cn, "SELECT content_cleared_at IS NOT NULL FROM app.file_object WHERE id = @f", ("f", file)));

    /// <summary>Seam S1: the expiry entry, then any separate public "Clear" entry of OrganizationJobs taking (Guid org, CancellationToken).</summary>
    private async Task SweepAsync(Guid org)
    {
        await using var scope = fx.Services.CreateAsyncScope();
        var jobs = scope.ServiceProvider.GetRequiredService<Wrenchwell.Hosting.OrganizationJobs>();
        await jobs.ExpireReportExportsAsync(org, CancellationToken.None);
        foreach (var m in typeof(Wrenchwell.Hosting.OrganizationJobs).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                     .Where(m => m.Name.Contains("Clear", StringComparison.Ordinal) && m.GetParameters().Select(p => p.ParameterType).SequenceEqual([typeof(Guid), typeof(CancellationToken)])))
        {
            if (m.Invoke(jobs, [org, CancellationToken.None]) is Task t) await t;
        }
    }

    /// <summary>Every numeric value of a property whose name contains "count" (any depth) in the payload.</summary>
    private static List<decimal> Counts(JsonNode? n)
    {
        var found = new List<decimal>();
        void Walk(JsonNode? x)
        {
            switch (x)
            {
                case JsonObject o:
                    foreach (var (k, v) in o)
                    {
                        if (k.Contains("count", StringComparison.OrdinalIgnoreCase) && v is JsonValue jv && jv.TryGetValue<decimal>(out var d)) found.Add(d);
                        Walk(v);
                    }

                    break;
                case JsonArray a:
                    foreach (var v in a) Walk(v);
                    break;
            }
        }

        Walk(n);
        return found;
    }

    private async Task Assert410Async(ApiClient c, Guid id, string what) =>
        await R3Fix.RefusedCodeAsync(await c.GetAsync($"{Onb.ReportExports}/{id}/file"), 410, "export_expired", what);

    [Fact] // FR-R7-1 (red): an export expired past content_clear_days (0) is swept: bytes gone from the store, file_object.content_cleared_at set, the request row unchanged (expired, file_id kept), ONE reporting.export.content_cleared with a count of 1 and no names, no file name, no storage key, no content; 410 export_expired before and after
    public async Task FR_R7_1_GivenExpiredExport_WhenSwept_ThenContentClearedRowKeptAndOneCountOnlyEvent()
    {
        var c = await ExportOrgAsync("r7fr4-1");
        var (id, file, title) = await ReadyExportAsync(c);
        await ExpireAsync(c.Org, id, daysAgo: 1);
        await Assert410Async(c.Admin, id, "download of an expired export before the sweep");
        var key = await StorageKeyAsync(c.Org, file);
        var name = await OriginalNameAsync(c.Org, file);
        Assert.True(await StoredAsync(c.Org, file), "setup: the bytes are in the store before the sweep");
        var seq = await Onb.SeqAsync(fx, c.Org);

        await SweepAsync(c.Org);

        Assert.False(await StoredAsync(c.Org, file), "the stored bytes of the expired export are gone from the store after the sweep");
        Assert.True(await ClearedAtSetAsync(c.Org, file), "app.file_object.content_cleared_at is set");
        Assert.Equal($"expired|-|{file}", await RequestRowAsync(c.Org, id));
        var payload = Assert.Single(await Onb.PayloadsSinceAsync(fx, c.Org, ContentCleared, seq));
        Assert.Contains(1m, Counts(JsonNode.Parse(payload)));
        Assert.DoesNotContain(name, payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(key, payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(title, payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("on_hand", payload, StringComparison.OrdinalIgnoreCase);
        await Assert410Async(c.Admin, id, "download of an expired export after its content was cleared");
    }

    [Fact] // FR-R7-1 (red): of two expired exports, the one under an active legal hold (scope record, the request id) keeps its bytes and content_cleared_at null; the other is cleared; the one event counts 1
    public async Task FR_R7_1_GivenOneExpiredExportUnderLegalHold_WhenSwept_ThenHeldKeptAndNotCounted()
    {
        var c = await ExportOrgAsync("r7fr4-1h");
        var (held, heldFile, _) = await ReadyExportAsync(c);
        var (free, freeFile, _) = await ReadyExportAsync(c);
        var hold = await c.Admin.PostAsync("/api/v1/records/holds", new { scopeKind = "record", scopeRecordId = held, reason = "QA fr4 hold on a queued export (synthetic)" });
        Assert.True(hold.IsSuccessStatusCode, $"setup: legal hold on the export request: {(int)hold.StatusCode} {Trim(await hold.Content.ReadAsStringAsync())}");
        await ExpireAsync(c.Org, held, daysAgo: 1);
        await ExpireAsync(c.Org, free, daysAgo: 1);
        var seq = await Onb.SeqAsync(fx, c.Org);

        await SweepAsync(c.Org);

        Assert.False(await StoredAsync(c.Org, freeFile), "the export without a hold is cleared (bytes gone)");
        Assert.True(await StoredAsync(c.Org, heldFile), "the export under a legal hold keeps its bytes");
        Assert.False(await ClearedAtSetAsync(c.Org, heldFile), "the held export's content_cleared_at stays null");
        Assert.Equal($"expired|-|{heldFile}", await RequestRowAsync(c.Org, held));
        var payload = Assert.Single(await Onb.PayloadsSinceAsync(fx, c.Org, ContentCleared, seq));
        Assert.Contains(1m, Counts(JsonNode.Parse(payload)));
        Assert.DoesNotContain(2m, Counts(JsonNode.Parse(payload)));
    }

    [Fact] // FR-R7-1 (red): a second sweep after the clear clears nothing more and writes no new reporting.export.content_cleared
    public async Task FR_R7_1_GivenAlreadyCleared_WhenSweptAgain_ThenNothingMoreAndNoNewEvent()
    {
        var c = await ExportOrgAsync("r7fr4-1x");
        var (id, file, _) = await ReadyExportAsync(c);
        await ExpireAsync(c.Org, id, daysAgo: 1);
        var seq0 = await Onb.SeqAsync(fx, c.Org);
        await SweepAsync(c.Org);
        Assert.Equal(1L, await Onb.AuditSinceAsync(fx, c.Org, ContentCleared, seq0)); // the first sweep cleared it
        var seq = await Onb.SeqAsync(fx, c.Org);

        await SweepAsync(c.Org);

        Assert.Equal(0L, await Onb.AuditSinceAsync(fx, c.Org, ContentCleared, seq));
        Assert.True(await ClearedAtSetAsync(c.Org, file));
        Assert.Equal($"expired|-|{file}", await RequestRowAsync(c.Org, id));
    }

    [Fact] // FR-R7-1 (red, second half): content_clear_days 3: an export expired 1 day ago is not yet cleared (no event); once expired 4 days ago it is cleared
    public async Task FR_R7_1_GivenContentClearDays3_WhenExpiredOneThenFourDaysAgo_ThenClearedOnlyAfterTheDays()
    {
        var c = await ExportOrgAsync("r7fr4-1d", contentClearDays: 3);
        var (id, file, _) = await ReadyExportAsync(c);
        await ExpireAsync(c.Org, id, daysAgo: 1);
        var seq = await Onb.SeqAsync(fx, c.Org);

        await SweepAsync(c.Org);

        Assert.True(await StoredAsync(c.Org, file), "expired 1 day ago with content_clear_days 3: the bytes stay");
        Assert.Equal(0L, await Onb.AuditSinceAsync(fx, c.Org, ContentCleared, seq));

        await ExpireAsync(c.Org, id, daysAgo: 4);
        await SweepAsync(c.Org);

        Assert.False(await StoredAsync(c.Org, file), "expired 4 days ago with content_clear_days 3: the bytes are gone");
        Assert.Equal(1L, await Onb.AuditSinceAsync(fx, c.Org, ContentCleared, seq));
    }

    [Fact] // FR-R7-1 sibling: a ready export not yet expired keeps its content after the sweep (still downloads 200, bytes in the store, no event)
    public async Task FR_R7_1_GivenReadyNotExpiredExport_WhenSwept_ThenContentKept()
    {
        var c = await ExportOrgAsync("r7fr4-1r");
        var (id, file, _) = await ReadyExportAsync(c);
        var seq = await Onb.SeqAsync(fx, c.Org);

        await SweepAsync(c.Org);

        Assert.True(await StoredAsync(c.Org, file), "a ready export keeps its bytes");
        Assert.StartsWith("ready|", await RequestRowAsync(c.Org, id), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await c.Admin.GetAsync($"{Onb.ReportExports}/{id}/file")).StatusCode);
        Assert.Equal(0L, await Onb.AuditSinceAsync(fx, c.Org, ContentCleared, seq));
    }

    // ================================================================================================ FR-R7-5 runtime status on the jobs answer

    private const string MinimumRuntime = "10.0.15";

    [Fact] // FR-R7-5 (red): GET /api/v1/jobs carries runtime { version, minimum "10.0.15", status }; status is "warn" below 10.0.15 and "ok" at or above, judged on the running runtime (Environment.Version)
    public async Task FR_R7_5_GivenJobsAnswer_WhenRead_ThenRuntimeVersionMinimumAndStatus()
    {
        var c = await Rpt.CtxAsync(fx, "r7fr4-5-" + G6());

        var res = await c.Admin.GetAsync("/api/v1/jobs");

        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET /jobs: 200, got {(int)res.StatusCode}: {Trim(body)}");
        var runtime = (JsonNode.Parse(body) as JsonObject)?["runtime"] as JsonObject;
        Assert.True(runtime is not null, "the jobs answer carries a runtime object: " + Trim(body));
        var version = (string?)runtime!["version"];
        Assert.False(string.IsNullOrWhiteSpace(version), "runtime.version: " + runtime.ToJsonString());
        Assert.Matches(@"\d+\.\d+\.\d+", version!);
        Assert.Equal(MinimumRuntime, (string?)runtime["minimum"]);
        var expected = Environment.Version >= Version.Parse(MinimumRuntime) ? "ok" : "warn";
        Assert.Equal(expected, (string?)runtime["status"]);
    }

    [Fact] // FR-R7-5 sibling: GET /healthz (public) discloses no runtime: no runtime field and not the running runtime version
    public async Task FR_R7_5_GivenHealthz_WhenRead_ThenNoRuntimeDisclosed()
    {
        _ = fx.Api;
        var res = await new ApiClient(fx.Api).GetAsync("/healthz");

        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"healthz: {(int)res.StatusCode} {Trim(body)}");
        var o = JsonNode.Parse(body) as JsonObject;
        Assert.False(o?.ContainsKey("runtime") ?? false, "healthz has no runtime field: " + body);
        Assert.DoesNotContain(Environment.Version.ToString(), body, StringComparison.Ordinal);
    }

    // ================================================================================================ FR-R7-7 queue only via POST

    private const string XrwHeader = "X-Requested-With";

    private async Task<(Rpt.Ctx C, Guid Report)> QueueCtxAsync(string key, int queueRows)
    {
        var c = await Rpt.CtxAsync(fx, key + "-" + G6());
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock fr4 " + Onb.Hex(6), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", 50), ("queue_rows", queueRows), ("export_retention_days", 30));
        return (c, report);
    }

    private static string ExportRoute(string kind, Guid report) => kind == "saved" ? $"{R3Fix.Saved}/{report}/export" : R3Fix.ExportPath("RW-PT-01");

    private static async Task<HttpResponseMessage> GetExportAsync(ApiClient admin, string path, bool header)
    {
        if (header) admin.Headers[XrwHeader] = "XMLHttpRequest";
        try
        {
            return await admin.GetAsync(path);
        }
        finally
        {
            admin.Headers.Remove(XrwHeader);
        }
    }

    private Task<long> RequestRowsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.report_export_request");

    private Task<long> ExportJobsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'report_export'");

    private Task<long> ReportingAuditSinceAsync(Guid org, long seq) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action LIKE 'reporting.%'", ("s", seq));

    [Theory] // FR-R7-7 (red): above queue_rows a GET export answers 422 export_queue_required whose detail names POST /reports/exports, with or without X-Requested-With; no request row, no job, no reporting.* audit row (RED today: 202 and a queued request)
    [InlineData("saved", false)]
    [InlineData("saved", true)]
    [InlineData("catalog", false)]
    [InlineData("catalog", true)]
    public async Task FR_R7_7_GivenAboveQueueRows_WhenGetExportWithOrWithoutXRequestedWith_Then422QueueRequiredNamingPostAndNothingStored(string kind, bool header)
    {
        var (c, report) = await QueueCtxAsync($"r7fr4-7-{kind}-{(header ? "h" : "n")}", queueRows: 2);
        var seq = await Onb.SeqAsync(fx, c.Org);
        var requests = await RequestRowsAsync(c.Org);
        var jobs = await ExportJobsAsync(c.Org);

        var res = await GetExportAsync(c.Admin, ExportRoute(kind, report), header);

        var body = await res.Content.ReadAsStringAsync();
        var state = $"{kind} GET export above queue_rows (X-Requested-With {header}): {(int)res.StatusCode} {Trim(body)}";
        Assert.True((int)res.StatusCode == 422 && R3Fix.HasCode(body, "export_queue_required"), "422 export_queue_required: " + state);
        var detail = (string?)(JsonNode.Parse(body) as JsonObject)?["detail"] ?? string.Empty;
        Assert.True(detail.Contains("POST", StringComparison.Ordinal) && detail.Contains("/reports/exports", StringComparison.Ordinal), "the detail names POST /reports/exports: " + state);
        Assert.True(await RequestRowsAsync(c.Org) == requests, "no report_export_request stored: " + state);
        Assert.True(await ExportJobsAsync(c.Org) == jobs, "no report_export job stored: " + state);
        Assert.True(await ReportingAuditSinceAsync(c.Org, seq) == 0, "no reporting.* audit row: " + state);
    }

    [Theory] // FR-R7-7 sibling: at or below queue_rows the GET export streams the CSV (200, header plus 3 rows) with the app header, nothing queued
    [InlineData("saved")]
    [InlineData("catalog")]
    public async Task FR_R7_7_GivenAtOrBelowQueueRows_WhenGetExport_ThenStreamed(string kind)
    {
        var (c, report) = await QueueCtxAsync($"r7fr4-7b-{kind}", queueRows: 1000);
        var requests = await RequestRowsAsync(c.Org);

        var res = await GetExportAsync(c.Admin, ExportRoute(kind, report), header: true);

        var text = new UTF8Encoding(false).GetString(await res.Content.ReadAsByteArrayAsync()).TrimStart('﻿');
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{kind} export under queue_rows: 200, got {(int)res.StatusCode}: {Trim(text)}");
        Assert.Equal(4, Onb.Lines(text).Length);
        Assert.Equal(requests, await RequestRowsAsync(c.Org));
    }

    [Fact] // FR-R7-7 sibling (regression net): POST /reports/exports WITHOUT X-Client-Operation-Id is refused 400 operation_id_required; nothing stored
    public async Task FR_R7_7_GivenPostWithoutOperationId_WhenRequested_Then400OperationIdRequiredAndNothingStored()
    {
        var (c, report) = await QueueCtxAsync("r7fr4-7p0", queueRows: 2);
        var requests = await RequestRowsAsync(c.Org);

        var res = await c.Admin.PostAsync(Onb.ReportExports, new { savedReportId = report });

        await R3Fix.RefusedCodeAsync(res, 400, "operation_id_required", "POST /reports/exports without an operation id");
        Assert.Equal(requests, await RequestRowsAsync(c.Org));
    }

    [Fact] // FR-R7-7 sibling (regression net): POST /reports/exports WITH an operation id queues (202 with an id); a repeat with the same operation id returns the same request and stores one row
    public async Task FR_R7_7_GivenPostWithOperationId_WhenRepeated_Then202SameRequest()
    {
        var (c, report) = await QueueCtxAsync("r7fr4-7p1", queueRows: 2);
        var requests = await RequestRowsAsync(c.Org);
        var op = Guid.NewGuid().ToString();

        var first = await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { savedReportId = report }, op);
        var firstText = await first.Content.ReadAsStringAsync();
        Assert.True(first.StatusCode == HttpStatusCode.Accepted, $"POST with an operation id: 202, got {(int)first.StatusCode}: {Trim(firstText)}");
        var again = await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { savedReportId = report }, op);
        var againText = await again.Content.ReadAsStringAsync();

        Assert.True(again.IsSuccessStatusCode, $"repeat: {(int)again.StatusCode} {Trim(againText)}");
        Assert.Equal((string?)(JsonNode.Parse(firstText) as JsonObject)?["id"], (string?)(JsonNode.Parse(againText) as JsonObject)?["id"]);
        Assert.Equal(requests + 1, await RequestRowsAsync(c.Org));
    }

    // ================================================================================================ FR-R7-8 anonymous intake upload size

    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _hold;

    /// <summary>The Development host with the holding scanner (photos accepted), as R2aPublicIntakeTests.HoldHost; client addresses per client.</summary>
    private WebApplicationFactory<Program> HoldHost()
    {
        lock (HostGate)
        {
            _ = fx.Api;
            return _hold ??= fx.Api.WithWebHostBuilder(b =>
            {
                b.UseSetting("Files:AnonymousScanner", "hold");
                b.ConfigureAppConfiguration(cfg => cfg.AddInMemoryCollection(new Dictionary<string, string?> { ["Files:AnonymousScanner"] = "hold" }));
                b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, AddressFilter>());
            });
        }
    }

    private sealed class AddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(R6.RemoteIpHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    private static Task<HttpResponseMessage> UploadAsync(ApiClient c, string token, string formToken, byte[] bytes)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
        content.Add(file, "file", "p.jpg");
        content.Add(new StringContent(formToken), "formToken");
        return c.SendAsync(HttpMethod.Post, $"{RqQa.Public}/intake/{token}/attachments", content);
    }

    /// <summary>The platform default of intake.max_photo_mb (rule data, the platform rule set).</summary>
    private Task<long> MaxPhotoMbAsync(Guid org) =>
        fx.CountAsync(org, """
            SELECT v.value_number::bigint FROM rules.rule_value v JOIN rules.rule_set s ON s.id = v.rule_set_id
            WHERE s.org_id IS NULL AND s.status = 'approved' AND v.rule_key = 'intake.max_photo_mb' ORDER BY s.version DESC LIMIT 1
            """);

    private Task<long> FilesAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.file_object");

    [Theory] // FR-R7-8 (red): an upload whose Content-Length is above intake.max_photo_mb + 1 MB is refused 413 BEFORE any token check (an unknown link token, a bad form token, or a valid one) and nothing is stored (RED today: the body is buffered, then 404 / a bot refusal / 422 attachment_too_large)
    [InlineData("unknown-link")]
    [InlineData("bad-form-token")]
    [InlineData("valid-form-token")]
    public async Task FR_R7_8_GivenBodyAboveMaxPhotoPlusOverhead_WhenUploaded_Then413BeforeTokenCheckAndNothingStored(string tokens)
    {
        var x = await Tq.SetupAsync(fx, "r7fr4-8-" + tokens + "-" + G6());
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var maxMb = await MaxPhotoMbAsync(x.Org);
        Assert.True(maxMb > 0, "setup: the platform intake.max_photo_mb is read from rule data");
        var c = RqQa.PublicClient(fx, HoldHost());
        var f = await RqQa.FormAsync(c, link.Token);
        var files = await FilesAsync(x.Org);
        var big = Images.Jpeg(withExif: false, padding: (int)((maxMb + 2) * 1024 * 1024)); // above max + 1 MB in either MB unit
        var (linkToken, formToken) = tokens switch
        {
            "unknown-link" => ("not-a-link-" + Onb.Hex(16), f.FormToken),
            "bad-form-token" => (link.Token, "not-a-form-token"),
            _ => (link.Token, f.FormToken),
        };

        var res = await UploadAsync(c, linkToken, formToken, big);

        var body = await res.Content.ReadAsStringAsync();
        // qa28 amendment (review item 3, Developer contract change): the bound is now the LINK's organization's own intake.max_photo_mb, so the
        // link is resolved from the path token first; an unknown link answers its usual neutral 404 (intake_unavailable) without the body being
        // read, not 413. A known link with a bad or valid form token keeps the 413 (this organization has no override: the platform value).
        var expected = tokens == "unknown-link" ? HttpStatusCode.NotFound : HttpStatusCode.RequestEntityTooLarge;
        Assert.True(res.StatusCode == expected, $"{tokens}: an upload of {big.Length} bytes (max {maxMb} MB + 1 MB): {(int)expected}, got {(int)res.StatusCode}: {Trim(body)}");
        Assert.Equal(files, await FilesAsync(x.Org));
    }

    [Fact] // FR-R7-8 sibling: a small photo with a valid form token is accepted (201 with an attachment id)
    public async Task FR_R7_8_GivenSmallPhotoWithValidFormToken_WhenUploaded_Then201()
    {
        var x = await Tq.SetupAsync(fx, "r7fr4-8s-" + G6());
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var c = RqQa.PublicClient(fx, HoldHost());
        var f = await RqQa.FormAsync(c, link.Token);

        var res = await UploadAsync(c, link.Token, f.FormToken, Images.Jpeg(withExif: false));

        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"small photo: 201, got {(int)res.StatusCode}: {Trim(body)}");
        Assert.True(Guid.TryParse((string?)(JsonNode.Parse(body) as JsonObject)?["attachmentId"], out _), body);
    }
}
