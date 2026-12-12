using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using Onb = Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 Gate 4 self-close code review round 2 (review of f82526b), QA qa22, red first. CR2_n is the n-th finding of the review list. Each
/// test owns its organization; rows are planted by SQL as the superuser (setup only); synthetic data only. The Developer's chosen behaviour:
/// - 1: GET /reports/catalog/{code}/export and /reports/saved/{id}/export ABOVE queue_rows queue only when the request carries
///   X-Requested-With: XMLHttpRequest (a header a cross-site navigation cannot send). Without it: 422 export_queue_required and nothing
///   stored (no report_export_request, no background_job_record, no reporting.* audit row). With it: 202 as today. Below queue_rows the
///   stream is unchanged with or without the header (sibling).
/// - 2: POST /jobs/{id}/cancel (JobMonitor.CancelAsync) of a queued report_export job answers 409 with a message pointing to My exports;
///   the job and its request stay queued, no job.cancelled. Sibling: a queued tenant_full_export job still cancels (200, cancelled).
/// - 3: a module export using the cap's return value (ExportPlan.EnsureCapAsync callers) never writes more rows than the counted total its
///   audit event states. Seam (deterministic, as qa20's G4_CSE_02): the host's IAuditWriter is decorated; right after the module's export
///   event two rows outside the export (retired assets / closed locations) are made exportable from a separate superuser connection
///   (committed), i.e. between the count and the read. Theory over assets and locations.
/// - 4: a location whose ANCESTOR (building, floor or site) is closed answers 404 on label preview and print like a missing one, nothing
///   audited; sibling: a room whose ancestors are all active previews and prints.
/// - 5: the location QR base is used only when it is an absolute http(s) URL: Labels:PublicBaseUrl "/app", "localhost:4400" or "   "
///   counts as not set (no QR encoded), and a blank Labels value does not hide a valid Notifications:PublicBaseUrl. Seam: a host per
///   configuration (UseSetting plus an in-memory source, as CR1_10), so the registration (LabelsRegistration) and the service are both
///   exercised. Sibling: an absolute https Labels base encodes {base}/locations/{id} (also the negative control of the seam).
/// </summary>
public sealed class CrR2Tests(TestDatabase fx)
{
    private static string G6() => Guid.NewGuid().ToString("N")[..6];

    private static string Trim(string s) => s.Length > 400 ? s[..400] : s;

    // ================================================================================================ 1 GET export queues only from the app

    private const string XrwHeader = "X-Requested-With";
    private const string XrwValue = "XMLHttpRequest";

    private async Task<(Rpt.Ctx C, Guid Report)> ExportCtxAsync(string key, int queueRows)
    {
        var c = await Rpt.CtxAsync(fx, key + "-" + G6());
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock cr2 " + Onb.Hex(6), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", 50), ("queue_rows", queueRows), ("export_retention_days", 30));
        return (c, report);
    }

    private static string ExportRoute(string kind, Guid report) => kind == "saved" ? $"{R3Fix.Saved}/{report}/export" : R3Fix.ExportPath("RW-PT-01");

    private static async Task<HttpResponseMessage> GetExportAsync(ApiClient admin, string path, bool header, bool crossSite = false)
    {
        if (header) admin.Headers[XrwHeader] = XrwValue;
        // Developer (disclosed edit, review round 2 item 1): the server tells a browser's cross-site navigation apart by Fetch Metadata
        // (what a link or redirect on another site sends with the Lax cookie); a client sending none (a script, these tests) is unchanged
        if (crossSite)
        {
            admin.Headers["Sec-Fetch-Site"] = "cross-site";
            admin.Headers["Sec-Fetch-Mode"] = "navigate";
        }

        try
        {
            return await admin.GetAsync(path);
        }
        finally
        {
            admin.Headers.Remove(XrwHeader);
            admin.Headers.Remove("Sec-Fetch-Site");
            admin.Headers.Remove("Sec-Fetch-Mode");
        }
    }

    private Task<long> RequestRowsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.report_export_request");

    private Task<long> ExportJobsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'report_export'");

    private Task<long> ReportingAuditSinceAsync(Guid org, long seq) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action LIKE 'reporting.%'", ("s", seq));

    [Theory] // CR2 1: above queue_rows a GET export WITHOUT X-Requested-With (a cross-site navigation carrying the Lax cookie) answers 422 export_queue_required; no request row, no job, no reporting.* audit row (RED today: 202, a queued request, a job and reporting.export.queued)
    [InlineData("saved")]
    [InlineData("catalog")]
    public async Task CR2_1_GivenAboveQueueRowsWithoutXRequestedWith_WhenGetExport_Then422QueueRequiredAndNothingStored(string kind)
    {
        var (c, report) = await ExportCtxAsync($"r7cr2-1-{kind}", queueRows: 2);
        var seq = await Onb.SeqAsync(fx, c.Org);
        var requests = await RequestRowsAsync(c.Org);
        var jobs = await ExportJobsAsync(c.Org);

        var res = await GetExportAsync(c.Admin, ExportRoute(kind, report), header: false, crossSite: true);

        var body = await res.Content.ReadAsStringAsync();
        var state = $"{kind} GET export without {XrwHeader}: {(int)res.StatusCode} {Trim(body)}";
        Assert.True((int)res.StatusCode == 422 && R3Fix.HasCode(body, "export_queue_required"), "422 export_queue_required: " + state);
        Assert.True(await RequestRowsAsync(c.Org) == requests, "no report_export_request stored: " + state);
        Assert.True(await ExportJobsAsync(c.Org) == jobs, "no report_export job stored: " + state);
        Assert.True(await ReportingAuditSinceAsync(c.Org, seq) == 0, "no reporting.* audit row: " + state);
    }

    // QA qa24, fix round 3 FR-R7-7 (disclosed amendment): was ..._Then202Queued (the app header queued the GET). Since fix round 3 a GET export never queues: above queue_rows it
    // answers 422 export_queue_required WITH the app header too, and nothing is stored (the queue is POST /reports/exports only). What it still
    // proves: the app's own header does not open a queueing GET.
    [Theory] // CR2 1 sibling: above queue_rows the same GET WITH X-Requested-With: XMLHttpRequest answers 422 export_queue_required; no request row, no job, no reporting.* audit row
    [InlineData("saved")]
    [InlineData("catalog")]
    public async Task CR2_1_GivenAboveQueueRowsWithXRequestedWith_WhenGetExport_Then422SinceFixRound3(string kind)
    {
        var (c, report) = await ExportCtxAsync($"r7cr2-1s-{kind}", queueRows: 2);
        var seq = await Onb.SeqAsync(fx, c.Org);
        var requests = await RequestRowsAsync(c.Org);
        var jobs = await ExportJobsAsync(c.Org);

        var res = await GetExportAsync(c.Admin, ExportRoute(kind, report), header: true);

        var body = await res.Content.ReadAsStringAsync();
        var state = $"{kind} GET export with {XrwHeader}: {(int)res.StatusCode} {Trim(body)}";
        Assert.True((int)res.StatusCode == 422 && R3Fix.HasCode(body, "export_queue_required"), "422 export_queue_required: " + state);
        Assert.Equal(requests, await RequestRowsAsync(c.Org));
        Assert.Equal(jobs, await ExportJobsAsync(c.Org));
        Assert.Equal(0L, await ReportingAuditSinceAsync(c.Org, seq));
    }

    [Theory] // CR2 1 sibling: below queue_rows the GET export streams the CSV (200, header plus 3 rows) with or without the header (unchanged)
    [InlineData("saved", false)]
    [InlineData("saved", true)]
    [InlineData("catalog", false)]
    [InlineData("catalog", true)]
    public async Task CR2_1_GivenBelowQueueRows_WhenGetExportWithOrWithoutHeader_ThenStreamed(string kind, bool header)
    {
        var (c, report) = await ExportCtxAsync($"r7cr2-1b-{kind}-{(header ? "h" : "n")}", queueRows: 1000);
        var requests = await RequestRowsAsync(c.Org);

        var res = await GetExportAsync(c.Admin, ExportRoute(kind, report), header);

        var text = new UTF8Encoding(false).GetString(await res.Content.ReadAsByteArrayAsync()).TrimStart('﻿');
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{kind} export under queue_rows (header {header}): 200, got {(int)res.StatusCode}: {Trim(text)}");
        Assert.Equal(4, Onb.Lines(text).Length);
        Assert.Equal(requests, await RequestRowsAsync(c.Org));
    }

    // ================================================================================================ 2 the job monitor cancel of a queued export

    private Task<string> RequestRowAsync(Guid org, Guid id) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn,
            "SELECT coalesce(status, '') || '|' || coalesce(failure_code, '-') || '|' || coalesce(file_id::text, '-') FROM app.report_export_request WHERE id = @i", ("i", id)));

    private Task<string> JobStatusAsync(Guid org, Guid job) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn, "SELECT status FROM app.background_job_record WHERE id = @j", ("j", job)));

    [Fact] // CR2 2: an administrator cancels a queued report_export job on the job monitor: 409 with a message pointing to My exports; the job and the request stay queued; no job.cancelled (RED today: 200, the job cancelled and the request stuck queued)
    public async Task CR2_2_GivenQueuedReportExportJob_WhenCancelledOnJobMonitor_Then409PointingToMyExportsAndNothingChanges()
    {
        var c = await Rpt.CtxAsync(fx, "r7cr2-2-" + G6());
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", 50), ("queue_rows", 2), ("export_retention_days", 30));
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock cr2 " + Onb.Hex(6), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
        var q = await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { savedReportId = report });
        var qText = await q.Content.ReadAsStringAsync();
        Assert.True(q.StatusCode == HttpStatusCode.Accepted, $"setup: queued export request: 202, got {(int)q.StatusCode}: {qText}");
        var id = Guid.Parse((string)(JsonNode.Parse(qText) as JsonObject)!["id"]!);
        var job = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<Guid>(cn, "SELECT background_job_id FROM app.report_export_request WHERE id = @i", ("i", id)));
        Assert.Equal("queued", await JobStatusAsync(c.Org, job)); // setup
        var seq = await Onb.SeqAsync(fx, c.Org);

        var res = await c.Admin.PostAsync($"/api/v1/jobs/{job}/cancel", new { reason = "QA cr2 cancel (synthetic)" });

        var body = await res.Content.ReadAsStringAsync();
        var state = $"cancel {(int)res.StatusCode} {Trim(body)}; job {await JobStatusAsync(c.Org, job)}; request {await RequestRowAsync(c.Org, id)}";
        Assert.True(res.StatusCode == HttpStatusCode.Conflict, "the job monitor refuses the cancel of a queued report export: 409: " + state);
        Assert.True(body.Contains("My exports", StringComparison.OrdinalIgnoreCase), "the message points to My exports: " + state);
        Assert.Equal("queued", await JobStatusAsync(c.Org, job));
        Assert.True((await RequestRowAsync(c.Org, id)).StartsWith("queued|", StringComparison.Ordinal), "the request stays queued: " + state);
        Assert.Equal(0L, await Onb.AuditSinceAsync(fx, c.Org, "job.cancelled", seq));
    }

    [Fact] // CR2 2 sibling: a queued job of another kind (tenant_full_export) still cancels on the job monitor (200, cancelled, one job.cancelled)
    public async Task CR2_2_GivenQueuedOtherKindJob_WhenCancelledOnJobMonitor_ThenCancelled()
    {
        var c = await Rpt.CtxAsync(fx, "r7cr2-2s-" + G6());
        var job = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO app.background_job_record (org_id, id, job_kind, status, queued_at, attempts, created_by, updated_by)
            VALUES (@o, @j, 'tenant_full_export', 'queued', now(), 0, @o, @o)
            """, ("o", c.Org), ("j", job)); // setup: a queued job of another kind
        var seq = await Onb.SeqAsync(fx, c.Org);

        var res = await c.Admin.PostAsync($"/api/v1/jobs/{job}/cancel", new { reason = "QA cr2 cancel (synthetic)" });

        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"cancel of a queued tenant_full_export: 200, got {(int)res.StatusCode}: {Trim(body)}");
        Assert.Equal("cancelled", await JobStatusAsync(c.Org, job));
        Assert.Equal(1L, await Onb.AuditSinceAsync(fx, c.Org, "job.cancelled", seq));
    }

    // ================================================================================================ 3 module exports never exceed the counted total

    /// <summary>Runs <see cref="OnExport"/> once, right after the first audit row of <see cref="Action"/> is written.</summary>
    private sealed class ExportHook(string action)
    {
        private int _fired;

        public string Action { get; } = action;

        public Func<Task>? OnExport { get; set; }

        public bool Fired => Volatile.Read(ref _fired) == 1;

        public async Task AfterAsync(AuditEntry entry)
        {
            if (entry.Action != Action || OnExport is null) return;
            if (Interlocked.Exchange(ref _fired, 1) == 1) return;
            await OnExport();
        }
    }

    private sealed class HookedAuditWriter(IAuditWriter inner, ExportHook hook) : IAuditWriter
    {
        public async Task<AuditRef> WriteAsync(AuditEntry entry, CancellationToken ct = default)
        {
            var r = await inner.WriteAsync(entry, ct);
            await hook.AfterAsync(entry);
            return r;
        }
    }

    private WebApplicationFactory<Program> HookHost(ExportHook hook)
    {
        _ = fx.Api;
        return fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddScoped<IAuditWriter>(sp => new HookedAuditWriter(ActivatorUtilities.CreateInstance<AuditWriter>(sp), hook))));
    }

    [Theory] // CR2 3: three exportable rows counted; between the count and the read (decorated audit writer, after the module's export event) two rows outside the export (retired assets / closed locations) become exportable: the file holds exactly the counted rows, the rowCount of the export event (RED today: 5 data rows under a rowCount of 3, the read is bounded by max_rows only)
    [InlineData("assets")]
    [InlineData("locations")]
    public async Task CR2_3_GivenRowsBecomeExportableAfterTheCount_WhenModuleExported_ThenFileRowsEqualCountedTotal(string module)
    {
        var (o, admin) = await Onb.OrgAsync(fx, $"r7cr2-3-{module}-" + G6());
        var org = o.Org.OrgId;
        await R3Fix.RulesAsync(fx, org, o.Admin2Id, o.Org.AdminId, "exports", ("max_rows", 50000));
        var late = new List<Guid>();
        string action, route, flip, exportable;
        if (module == "assets")
        {
            var cls = await fx.ClassAsync(org, "Pump cr2 " + Onb.Hex(4));
            var room = await fx.LocationAsync(org, o.Org.SiteId, "Room cr2 " + Onb.Hex(4));
            for (var i = 0; i < 3; i++) await fx.AssetAsync(org, cls, room, $"CR2A-{i}-{Onb.Hex(4)}");
            for (var i = 0; i < 2; i++) late.Add(await fx.AssetAsync(org, cls, room, $"CR2L-{i}-{Onb.Hex(4)}"));
            // setup: the two late assets retired before the count (outside the export without includeRetired)
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET status = 'retired', retired_at = now() WHERE org_id = @o AND id = ANY(@i)", ("o", org), ("i", late.ToArray()));
            (action, route) = ("assets.export.created", Onb.ApiV1 + "/assets/export.csv");
            flip = "UPDATE app.asset SET status = 'in_service', retired_at = NULL WHERE org_id = @o AND id = ANY(@i)";
            exportable = "SELECT count(*) FROM app.asset WHERE status NOT IN ('retired', 'disposed')";
        }
        else
        {
            for (var i = 0; i < 3; i++) await fx.LocationAsync(org, o.Org.SiteId, $"Room cr2 {i} {Onb.Hex(4)}");
            for (var i = 0; i < 2; i++) late.Add(await fx.LocationAsync(org, o.Org.SiteId, $"Late cr2 {i} {Onb.Hex(4)}", status: "closed"));
            (action, route) = ("locations.export.created", Onb.ApiV1 + "/locations/export.csv");
            flip = "UPDATE app.location_node SET status = 'active' WHERE org_id = @o AND id = ANY(@i)";
            exportable = "SELECT count(*) FROM app.location_node WHERE NOT is_root AND status <> 'closed'";
        }

        var before = await fx.CountAsync(org, exportable);
        var hook = new ExportHook(action);
        await using var host = HookHost(hook);
        var client = admin.Clone(host);
        var seq = await Onb.SeqAsync(fx, org);
        hook.OnExport = () => fx.SuperExecWithoutTriggersAsync(flip, ("o", org), ("i", late.ToArray()));

        var sheet = await R3Fix.StreamedCsvAsync(client, route);

        Assert.True(hook.Fired, $"setup: the hook ran after {action} (between the count and the read)");
        Assert.Equal(before + 2, await fx.CountAsync(org, exportable)); // setup: the two rows are exportable now
        var created = Assert.Single(await Onb.PayloadsSinceAsync(fx, org, action, seq));
        var node = JsonNode.Parse(created);
        var counted = (long)(R3Fix.FindNumber(node, "rowCount") ?? R3Fix.FindNumber(node, "row_count") ?? -1);
        Assert.Equal(before, counted);
        Assert.True(sheet.DataRows == counted,
            $"{module} export: the file holds {sheet.DataRows} data rows; {action} states rowCount {counted}: never more rows than counted. File:\n{sheet.Text}");
    }

    // ================================================================================================ 4 location labels under a closed ancestor

    private sealed record Chain(Guid Org, ApiClient Admin, Guid Site, Guid Building, Guid Floor, Guid Room, Guid Qr);

    private async Task<Chain> ChainAsync(string key, bool ownSite)
    {
        var o = await R2.OrgAsync(fx, key + "-" + G6());
        var admin = await ApiClient.SignInWithEnrolmentAsync(fx.Api, o.Org.Code, o.Org.AdminEmail, fx.Password);
        var org = o.Org.OrgId;
        var site = ownSite ? await fx.CreateSiteAsync(org, "Depot cr2 " + Onb.Hex(4), "C2" + Onb.Hex(3).ToUpperInvariant()) : o.Org.SiteId;
        var building = await fx.LocationAsync(org, site, "Building cr2 " + Onb.Hex(4));
        var floor = await fx.LocationAsync(org, building, "Floor cr2 " + Onb.Hex(4));
        var room = await fx.LocationAsync(org, floor, "Room cr2 " + Onb.Hex(4));
        var qr = await R5Labels.FormatIdAsync(admin, "label_printer", "qr");
        return new Chain(org, admin, site, building, floor, room, qr);
    }

    private static Task<HttpResponseMessage> PreviewAsync(ApiClient c, IEnumerable<Guid> ids, Guid format) =>
        c.PostAsync($"{Onb.LocationLabels}/preview", new { locationIds = ids.ToArray(), formatId = format });

    private static Task<HttpResponseMessage> PrintAsync(ApiClient c, IEnumerable<Guid> ids, Guid format) =>
        c.PostAsync($"{Onb.LocationLabels}/print", new { locationIds = ids.ToArray(), formatId = format, copies = 1, output = "html" });

    [Theory] // CR2 4: a room whose building, floor or site is closed (the room itself active) previewed or printed answers 404 like a missing id; nothing audited (RED today: 200, a label for a location inside a closed building)
    [InlineData("building")]
    [InlineData("floor")]
    [InlineData("site")]
    public async Task CR2_4_GivenClosedAncestor_WhenRoomPreviewedOrPrinted_Then404LikeMissing(string closed)
    {
        var f = await ChainAsync("r7cr2-4-" + closed, ownSite: closed == "site");
        var ancestor = closed switch { "building" => f.Building, "floor" => f.Floor, _ => f.Site };
        // setup: the ancestor closed (the room keeps status active, as LocationService.CloseAsync leaves its descendants)
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.location_node SET status = 'closed' WHERE org_id = @o AND id = @i", ("o", f.Org), ("i", ancestor));
        var seq = await Onb.SeqAsync(fx, f.Org);

        await Onb.StatusAsync(await PreviewAsync(f.Admin, [f.Room], f.Qr), HttpStatusCode.NotFound, $"preview of a room under a closed {closed}");
        await Onb.StatusAsync(await PrintAsync(f.Admin, [f.Room], f.Qr), HttpStatusCode.NotFound, $"print of a room under a closed {closed}");

        Assert.Equal(0L, await Onb.AuditSinceAsync(fx, f.Org, "labels.location.printed", seq));
    }

    [Fact] // CR2 4 sibling: the same room with site, building and floor all active previews and prints (200, one labels.location.printed)
    public async Task CR2_4_GivenAllAncestorsActive_WhenRoomPreviewedAndPrinted_Then200()
    {
        var f = await ChainAsync("r7cr2-4s", ownSite: true);
        var seq = await Onb.SeqAsync(fx, f.Org);

        await Onb.OkAsync(await PreviewAsync(f.Admin, [f.Room], f.Qr), "preview of a room with active ancestors");
        await Onb.OkAsync(await PrintAsync(f.Admin, [f.Room], f.Qr), "print of a room with active ancestors");

        Assert.Equal(1L, await Onb.AuditSinceAsync(fx, f.Org, "labels.location.printed", seq));
    }

    // ================================================================================================ 5 the location QR base is an absolute http(s) URL

    private WebApplicationFactory<Program> LabelHost(string? labels, string? notifications)
    {
        _ = fx.Api;
        var values = new Dictionary<string, string?>();
        if (labels is not null) values["Labels:PublicBaseUrl"] = labels;
        if (notifications is not null) values["Notifications:PublicBaseUrl"] = notifications;
        return fx.Api.WithWebHostBuilder(b =>
        {
            foreach (var kv in values) b.UseSetting(kv.Key, kv.Value);
            b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(values));
        });
    }

    private async Task<(string Text, string? Payload, Guid Room)> PreviewOnHostAsync(WebApplicationFactory<Program> host, string key)
    {
        var o = await R2.OrgAsync(fx, key + "-" + G6());
        var admin = await ApiClient.SignInWithEnrolmentAsync(host, o.Org.Code, o.Org.AdminEmail, fx.Password);
        var room = await fx.LocationAsync(o.Org.OrgId, o.Org.SiteId, "Room qr cr2 " + Onb.Hex(4));
        var qr = await R5Labels.FormatIdAsync(admin, "label_printer", "qr");
        var preview = await Onb.OkAsync(await PreviewAsync(admin, [room], qr), "QR preview");
        var label = Assert.Single(Onb.Objects(preview["labels"]));
        return (preview.ToJsonString(), Onb.S(label, "payload"), room);
    }

    [Theory] // CR2 5: Labels:PublicBaseUrl that is no absolute http(s) URL ("/app", "localhost:4400", whitespace) and no Notifications value: counts as not set, no QR payload is encoded and no /locations/ address appears (RED today: "/app/locations/{id}" and "localhost:4400/locations/{id}" encoded; whitespace is already not encoded)
    [InlineData("/app")]
    [InlineData("localhost:4400")]
    [InlineData("   ")]
    public async Task CR2_5_GivenLabelsBaseNotAbsolute_WhenQrPreviewed_ThenNoPayloadEncoded(string labels)
    {
        await using var host = LabelHost(labels, notifications: string.Empty);
        Assert.Equal(labels, host.Services.GetRequiredService<IConfiguration>()["Labels:PublicBaseUrl"]); // setup: the host carries the value

        var (text, payload, _) = await PreviewOnHostAsync(host, "r7cr2-5");

        Assert.True(payload is null, $"Labels:PublicBaseUrl \"{labels}\" counts as not set: no QR payload, got \"{payload}\"");
        Assert.DoesNotContain("/locations/", text, StringComparison.Ordinal);
    }

    [Fact] // CR2 5: a whitespace Labels:PublicBaseUrl does not hide a valid Notifications:PublicBaseUrl: the QR encodes {notifications base}/locations/{id} (RED today: the whitespace wins in LabelsRegistration, no QR)
    public async Task CR2_5_GivenBlankLabelsBaseAndValidNotificationsBase_WhenQrPreviewed_ThenNotificationsBaseEncoded()
    {
        const string notify = "https://notify-cr2.example.test";
        await using var host = LabelHost("   ", notify);

        var (_, payload, room) = await PreviewOnHostAsync(host, "r7cr2-5n");

        Assert.Equal($"{notify}/locations/{room}", payload);
    }

    [Fact] // CR2 5 sibling (and the seam's negative control): an absolute https Labels:PublicBaseUrl encodes {base}/locations/{id}
    public async Task CR2_5_GivenAbsoluteHttpsLabelsBase_WhenQrPreviewed_ThenBaseEncoded()
    {
        await using var host = LabelHost("https://labels-cr2.example.test/", notifications: string.Empty);

        var (_, payload, room) = await PreviewOnHostAsync(host, "r7cr2-5s");

        Assert.Equal($"https://labels-cr2.example.test/locations/{room}", payload);
    }
}
