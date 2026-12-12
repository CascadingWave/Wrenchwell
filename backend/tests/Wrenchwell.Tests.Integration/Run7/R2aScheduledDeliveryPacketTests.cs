using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Files;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.R4Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R2a, CO-R7-11 (scheduled delivery and packet correctness; rulings register rows CO-R7-11/F4, /CSE-R6-22, /CSE-R6-25, /CSE-R6-39,
/// /CSE-R6-40, /CSE-R6-43 (unit file R2aPacketCsvTypedCellsTests), /CSE-R6-44), red first. QA seams (each lives here once):
/// R2aQ1. A schedule's first attempt is PLANTED (superuser, triggers off; setup only): a report_schedule_run row status failed attempt 1 for the
///        period key the claim computes (daily at 00:00 in the organization zone: "yyyy-MM-ddT00:00" of the organization's local date) and one
///        report_delivery row per recipient with the first attempt's status; the job then takes the failed run over (ClaimAsync, same run id).
/// R2aQ2. A "site that is not active" is a site whose location_node.status is 'closed' (CHECK active/closed); an exclusion filter (op "ne")
///        on the site column is planted into the stored spec with jsonb_set because the API refuses it (422 operator_invalid).
/// R2aQ3. The KPI effective-date bound uses zones 24 hours apart (organization Pacific/Honolulu UTC-10, one site Pacific/Kiritimati UTC+14,
///        neither has daylight saving), so the site's local date is ALWAYS the organization date plus one.
/// R2aQ4. The packet manifest key of a withheld attachment list is "files_withheld" (an array; each element carries the file name, the scan
///        status and the FileScan.HeldReason words); attachments_listed / attachments_shipped keep their names.
/// R2aQ5. The forced file-store failure (AC10) is a decorator over FileService registered last as IFileService in a private service provider
///        (AddWrenchwell, the CSE-9 pattern of Run3/Gate4SecurityFixTests); it throws only for attachedToType "report_delivery" while armed.
/// Each test owns its organization (CtxAsync key). Synthetic data only.
/// </summary>
public sealed class R2aScheduledDeliveryPacketTests(TestDatabase fx)
{
    private const string ExportCreated = "reporting.export.created";
    private const string Packets = Base + "/packets";

    // ------------------------------------------------------------------------------------------- helpers

    private static string Hex4() => Hex(4);

    private async Task<Guid> ClosedSiteAsync(Ctx c, string label)
    {
        var site = await fx.CreateSiteAsync(c.Org, $"R2a {label} {Hex4()}", "R2" + Hex(4).ToUpperInvariant());
        return site;
    }

    private Task CloseSiteAsync(Ctx c, Guid site) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.location_node SET status = 'closed' WHERE org_id = @o AND id = @s", ("o", c.Org), ("s", site)); // setup: the site is no longer active

    private Task<string> RunRowAsync(Guid org, Guid schedule) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn, """
            SELECT coalesce(string_agg(status || '|' || coalesce(error_type, '-') || '|' || delivered_count || '|' || skipped_count || '|' || failed_count, ' ; '), 'none')
            FROM app.report_schedule_run WHERE schedule_id = @s
            """, ("s", schedule)));

    private Task<string> CountsAsync(Guid org, Guid schedule) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn,
            "SELECT coalesce(string_agg(delivered_count || '/' || skipped_count || '/' || failed_count, ' ; '), 'none') FROM app.report_schedule_run WHERE schedule_id = @s",
            ("s", schedule)));

    private async Task<Guid> StockReportAsync(Ctx c, object[]? filters = null)
    {
        await Inv.StockedAsync(fx, c.I, c.SiteA, 3m);
        return await SaveOkAsync(c.Admin, "Stock R2a " + Hex(6), Spec("ds_stock", ["part", "site", "on_hand"], filters));
    }

    private static Dictionary<string, object?> Daily(string name, Guid report, params Guid[] recipients) =>
        ScheduleBody(name + " " + Hex(6), report, recipients, frequency: "daily", timeOfDay: "00:00");

    // ================================================================================================ F4 (AC1, AC2)

    [Fact] // CO-R7-11-AC1: a stored spec with a site filter op "ne" naming a closed site does NOT fail the run (the guard ignores exclusion operators); the same closed site under "eq" still fails the run site_unknown and tells the owner
    public async Task CO_R7_11_AC1_GivenExclusionFilterOnClosedSite_WhenScheduleRuns_ThenRunNotFailedButEqStillFails()
    {
        var c = await CtxAsync(fx, "r7r2a-f4-ne");
        var siteC = await ClosedSiteAsync(c, "F4 C");
        await Inv.StockedAsync(fx, c.I, c.SiteA, 3m);
        var neReport = await SaveOkAsync(c.Admin, "Not site C R2a " + Hex(6), Spec("ds_stock", ["part", "site", "on_hand"], [F("site", "eq", c.SiteA)]));
        var eqReport = await SaveOkAsync(c.Admin, "Site C R2a " + Hex(6), Spec("ds_stock", ["part", "site", "on_hand"], [F("site", "eq", siteC)]));
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.saved_report SET spec = jsonb_set(jsonb_set(spec, '{filters,0,op}', '"ne"'), '{filters,0,value}', to_jsonb(@c::text)), row_version = row_version + 1
            WHERE org_id = @o AND id = @r
            """, ("c", siteC.ToString()), ("o", c.Org), ("r", neReport))); // R2aQ2 setup: the API refuses ne on a Ref column, so the stored spec is planted
        Assert.Equal("ne|" + siteC, await SuperScalarAsync(fx, "SELECT (spec->'filters'->0->>'op') || '|' || (spec->'filters'->0->>'value') FROM app.saved_report WHERE id = @r", ("r", neReport)));
        await CloseSiteAsync(c, siteC);
        var ne = await ScheduleOkAsync(c.Admin, Daily("F4 ne", neReport, c.Admin2Id));
        var eq = await ScheduleOkAsync(c.Admin, Daily("F4 eq", eqReport, c.Admin2Id));
        Assert.Equal(1, await MakeDueAsync(fx, c.Org, ne));
        Assert.Equal(1, await MakeDueAsync(fx, c.Org, eq));
        var failNotices = await NoticesAsync(fx, c.Org, c.AdminId, "%fail%");

        await RunScheduleJobAsync(fx, c.Org);

        var neRun = await RunRowAsync(c.Org, ne);
        Assert.False(neRun.StartsWith("failed|site_unknown", StringComparison.Ordinal), "an exclusion filter on a closed site never fails the run site_unknown (the report can be built): " + neRun);
        Assert.StartsWith("completed|", neRun, StringComparison.Ordinal);
        var eqRun = await RunRowAsync(c.Org, eq);
        Assert.StartsWith("failed|site_unknown", eqRun, StringComparison.Ordinal); // eq still names a site that must be active (as on main)
        Assert.Equal(failNotices + 1, await NoticesAsync(fx, c.Org, c.AdminId, "%fail%")); // the owner is told once (the eq schedule), not for the ne one
    }

    [Fact] // CO-R7-11-AC2: compile and save of a saved report with site op "ne" answer 422 operator_invalid naming "eq, in" (unchanged); an "in" filter naming two sites of which one is closed still fails the run site_unknown
    public async Task CO_R7_11_AC2_GivenSiteExclusionOperatorOrInWithClosedSite_WhenSavedOrRun_Then422AndRunFailed()
    {
        var c = await CtxAsync(fx, "r7r2a-f4-in");
        var spec = Spec("ds_stock", ["part", "site", "on_hand"], [F("site", "ne", c.SiteA)]);
        var built = await RefusedAnyAsync(await BuildAsync(c.Admin, spec), 422, "builder run with site ne", "operator_invalid");
        Assert.Contains("eq, in", built, StringComparison.Ordinal);
        var saved = await RefusedAnyAsync(await SaveAsync(c.Admin, "Site ne R2a " + Hex(6), spec), 422, "save with site ne", "operator_invalid");
        Assert.Contains("eq, in", saved, StringComparison.Ordinal);

        var siteC = await ClosedSiteAsync(c, "F4 in C");
        var report = await StockReportAsync(c, [F("site", "in", new[] { c.SiteA, siteC })]);
        await CloseSiteAsync(c, siteC);
        var schedule = await ScheduleOkAsync(c.Admin, Daily("F4 in", report, c.Admin2Id));
        Assert.Equal(1, await MakeDueAsync(fx, c.Org, schedule));
        await RunScheduleJobAsync(fx, c.Org);
        Assert.StartsWith("failed|site_unknown", await RunRowAsync(c.Org, schedule), StringComparison.Ordinal);
    }

    // ================================================================================================ CSE-R6-22 (AC3, AC4)

    [Fact] // CO-R7-11-AC3: a first attempt (delivered / skipped_no_access / failed export_too_large) that failed before completion is retried with the same run id: delivered_count 1, skipped_count 1, failed_count 1; nothing new is delivered, notified or recorded
    public async Task CO_R7_11_AC3_GivenFailedFirstAttempt_WhenRetried_ThenEachRecipientKeepsItsFirstOutcome()
    {
        var c = await CtxAsync(fx, "r7r2a-retry");
        var report = await StockReportAsync(c);
        var skipped = await c.PermsAsync(fx, "r7r2a-retry-s", [], "reports.view", "reports.export", "inventory.view", "inventory.export");
        var failed = await c.PermsAsync(fx, "r7r2a-retry-f", [], "reports.view", "reports.export", "inventory.view", "inventory.export");
        var schedule = await ScheduleOkAsync(c.Admin, Daily("Retry", report, c.Admin2Id, skipped.Id, failed.Id));

        // R2aQ1 setup: the first attempt, planted
        var period = await SuperScalarAsync(fx, "SELECT to_char((now() AT TIME ZONE o.default_time_zone)::date, 'YYYY-MM-DD') || 'T00:00' FROM platform.organization o WHERE o.id = @o",
            ("o", c.Org));
        var run = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.report_schedule_run (org_id, id, schedule_id, period_key, status, attempt, claimed_at, finished_at, error_type, created_by, updated_by)
            VALUES (@o, @id, @s, @p, 'failed', 1, now() - interval '10 minutes', now() - interval '9 minutes', 'InvalidOperationException', @a, @a)
            """, ("o", c.Org), ("id", run), ("s", schedule), ("p", period), ("a", c.AdminId));
        const string Insert = """
            INSERT INTO app.report_delivery (org_id, id, schedule_id, run_id, recipient_user_id, saved_report_id, period_key, method, status, reason_code, row_count, content_hash, created_by)
            VALUES (@o, @id, @s, @run, @u, @r, @p, @m, @st, @rc, @rows, @h, @a)
            """;
        async Task PlantAsync(Guid user, string? method, string status, string? reason, int? rows, string? hash) =>
            await fx.SuperExecWithoutTriggersAsync(Insert, ("o", c.Org), ("id", Guid.CreateVersion7()), ("s", schedule), ("run", run), ("u", user), ("r", report), ("p", period),
                ("m", method), ("st", status), ("rc", reason), ("rows", rows), ("h", hash), ("a", c.AdminId));
        await PlantAsync(c.Admin2Id, "in_app", "delivered", null, 1, new string('a', 64));
        await PlantAsync(skipped.Id, null, "skipped_no_access", "access_lost", null, null);
        await PlantAsync(failed.Id, null, "failed", "export_too_large", null, null);
        var noticesBefore = await NoticesAsync(fx, c.Org, c.Admin2Id, ScheduleNoticeLike);

        Assert.Equal(1, await MakeDueAsync(fx, c.Org, schedule));
        await RunScheduleJobAsync(fx, c.Org);

        var row = await RunRowAsync(c.Org, schedule);
        Assert.StartsWith("completed|", row, StringComparison.Ordinal); // the failed first attempt was taken over (same run id) and completed
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_schedule_run WHERE schedule_id = @s AND id = @r AND attempt = 2", ("s", schedule), ("r", run)));
        Assert.Equal("1/1/1", await CountsAsync(c.Org, schedule)); // delivered / skipped / failed follow the first attempt (main: 3/0/0)
        foreach (var u in new[] { c.Admin2Id, skipped.Id, failed.Id })
            Assert.Equal(1L, await DeliveriesAsync(fx, c.Org, schedule, u)); // no new row for anyone
        Assert.Equal(noticesBefore, await NoticesAsync(fx, c.Org, c.Admin2Id, ScheduleNoticeLike)); // nothing delivered twice
    }

    [Fact] // CO-R7-11-AC4: a first-time run with two deliverable recipients and one deactivated recipient counts 2 delivered, 1 skipped, 0 failed exactly as on main
    public async Task CO_R7_11_AC4_GivenFirstTimeRun_WhenCompleted_ThenCountsAsBefore()
    {
        var c = await CtxAsync(fx, "r7r2a-first");
        var report = await StockReportAsync(c);
        var reader = await c.PermsAsync(fx, "r7r2a-first-r", [], "reports.view", "reports.export", "inventory.view", "inventory.export");
        var role = await RoleAsync(c.Admin, "r7r2a-first-gone", "reports.view", "reports.export", "inventory.view", "inventory.export");
        var gone = await fx.CreateUserWithRoleAsync(c.Org, "Gina Gone", $"gone.{Hex(8)}@{c.I.Code}.test".ToLowerInvariant(), role);
        var schedule = await ScheduleOkAsync(c.Admin, Daily("First", report, c.Admin2Id, reader.Id, gone));
        var user = await Inv.StatusAsync(await c.Admin.GetAsync($"/api/v1/users/{gone}"), HttpStatusCode.OK, "GET the leaving user");
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await c.Admin.PostAsync($"/api/v1/users/{gone}/deactivate", new { reason = "Left the company (QA R2a)", rowVersion = I(user, "rowVersion") }));

        Assert.Equal(1, await MakeDueAsync(fx, c.Org, schedule));
        await RunScheduleJobAsync(fx, c.Org);

        Assert.StartsWith("completed|", await RunRowAsync(c.Org, schedule), StringComparison.Ordinal);
        Assert.Equal("2/1/0", await CountsAsync(c.Org, schedule));
    }

    // ================================================================================================ CSE-R6-25 (AC5, AC6)

    /// <summary>R2aQ3: the organization and every site in Pacific/Honolulu (superuser, triggers off; setup only).</summary>
    private async Task HonoluluAsync(Ctx c)
    {
        await fx.SuperExecWithoutTriggersAsync("UPDATE platform.organization SET default_time_zone = 'Pacific/Honolulu' WHERE id = @o", ("o", c.Org));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.site SET time_zone = 'Pacific/Honolulu' WHERE org_id = @o", ("o", c.Org));
    }

    private Task SiteZoneAsync(Ctx c, Guid site, string zone) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.site SET time_zone = @z WHERE org_id = @o AND id = @s", ("z", zone), ("o", c.Org), ("s", site));

    [Fact] // CO-R7-11-AC5: a site 24 h ahead of the organization zone (its local date is organization date + 1): a draft effective on the organization date is 422 kpi_effective_date_past; a draft effective on the site's local date is accepted
    public async Task CO_R7_11_AC5_GivenSiteAheadOfOrgZone_WhenDraftingOnOrgDate_Then422AndSiteDateAccepted()
    {
        var c = await CtxAsync(fx, "r7r2a-kpi-ahead");
        await HonoluluAsync(c);
        await SiteZoneAsync(c, c.SiteA, "Pacific/Kiritimati");
        var orgToday = await TodayAsync(fx, c.Org);
        var versions = await VersionCountAsync(fx, c.Org, Overdue);

        await Inv.RefusedAsync(await DraftAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 2), orgToday), 422, EffectivePast,
            "effective on the organization date, already closed at the site ahead (main: accepted)");
        Assert.Equal(versions, await VersionCountAsync(fx, c.Org, Overdue)); // nothing drafted
        await DraftOkAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 2), orgToday.AddDays(1)); // the furthest-ahead site's today is still open
    }

    [Fact] // CO-R7-11-AC5: a draft made for the organization date while every site shared the organization zone is refused on approve 409 kpi_effective_date_passed once a site is 24 h ahead; it stays a draft
    public async Task CO_R7_11_AC5_GivenDraftOnOrgDate_WhenSiteMovesAheadThenApproved_Then409Passed()
    {
        var c = await CtxAsync(fx, "r7r2a-kpi-approve");
        await HonoluluAsync(c);
        var orgToday = await TodayAsync(fx, c.Org);
        var draft = await DraftOkAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 3), orgToday); // allowed: every site is on the organization date
        var no = I(draft, "versionNo") ?? 2;
        await SiteZoneAsync(c, c.SiteA, "Pacific/Kiritimati");

        await Inv.RefusedAsync(await ApproveAsync(c.Admin2, Overdue, no), 409, EffectivePassed, "approve a draft whose date is closed at the site ahead (main: approved)");
        var v = await VersionIdAsync(fx, c.Org, Overdue, no);
        Assert.Equal("draft", await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT status FROM app.kpi_definition_version WHERE id = @id", ("id", v))));
    }

    [Fact] // CO-R7-11-AC6: a site BEHIND the organization zone does not move the bound (latest, not earliest): a draft effective on the organization date is accepted and approved (single-zone cases stay in Run6/R1KpiLibraryTests)
    public async Task CO_R7_11_AC6_GivenSiteBehindOrgZone_WhenDraftingOnOrgDate_ThenAcceptedAndApproved()
    {
        var c = await CtxAsync(fx, "r7r2a-kpi-behind");
        await SiteZoneAsync(c, c.SiteA, "Pacific/Honolulu"); // the organization stays America/Chicago (ahead of the site)
        var orgToday = await TodayAsync(fx, c.Org);
        var draft = await DraftOkAsync(c.Admin, Overdue, await ParamsWithAsync(c.Admin, Overdue, "grace_days", 4), orgToday);
        await Inv.OkAsync(await ApproveAsync(c.Admin2, Overdue, I(draft, "versionNo") ?? 2), "approve on the organization date with a site behind");
    }

    // ================================================================================================ packets (AC7, AC8)

    private async Task<Dictionary<string, byte[]>> PacketZipAsync(Ctx c, string type, Guid id)
    {
        var packet = Inv.Id(await Ok2xxAsync(await WriteAsync(c.Admin, Exports, new Dictionary<string, object?>
        {
            ["kind"] = "record_packet", ["entityType"] = type, ["entityId"] = id, ["formats"] = new[] { "readable", "electronic" },
        }), $"request {type} packet"));
        JsonObject? job = null;
        for (var i = 0; i < 6 && (job is null || !IsReady(job)); i++)
        {
            await RunQueuedAsync(fx, c.Org);
            job = await Ok2xxAsync(await c.Admin.GetAsync($"{Exports}/{packet}"), "GET packet");
            Assert.False(IsFailed(job), $"the {type} packet did not fail: " + job.ToJsonString());
        }

        Assert.True(job is not null && IsReady(job), $"the {type} packet is ready: " + job?.ToJsonString());
        return await UnzipAsync(await DownloadPacketAsync(c.Admin, packet));
    }

    [Fact] // CO-R7-11-AC7: four attachments not_scanned, clean, pending_scan, infected: the ZIP holds the first two files only; manifest files_withheld lists the other two with name, scan status and the FileScan.HeldReason words; attachments_listed 4, attachments_shipped 2
    public async Task CO_R7_11_AC7_GivenHeldAttachments_WhenPacketGenerated_ThenWithheldListedInManifest()
    {
        var c = await CtxAsync(fx, "r7r2a-held");
        var wo = await OrderAtAsync(fx, c, siteB: false, status: "in_progress");
        var states = new[] { "not_scanned", "clean", "pending_scan", "infected" };
        var bytes = new Dictionary<string, byte[]>();
        foreach (var s in states)
        {
            var name = $"r2a-held-{s.Replace('_', '-')}.pdf";
            bytes[s] = PaddedPdf($"QA R2a held {s} {Hex(6)}", 4096);
            await R5aQa.CreatedOrOkAsync(await R5aQa.AttachAsync(c.Admin, wo, bytes[s], name, "application/pdf"), $"attach {s}");
            await fx.SuperExecWithoutTriggersAsync("""
                UPDATE app.file_object SET scan_status = @st WHERE org_id = @o AND original_name = @n
                  AND id IN (SELECT file_id FROM app.work_order_attachment WHERE org_id = @o AND work_order_id = @w)
                """, ("st", s), ("o", c.Org), ("n", name), ("w", wo)); // setup: the file's scan state
        }

        var zip = await PacketZipAsync(c, "work_order", wo);

        var hashes = zip.Where(e => e.Key.StartsWith("files/", StringComparison.Ordinal)).Select(e => Sha256Hex(e.Value)).ToHashSet();
        Assert.Contains(Sha256Hex(bytes["not_scanned"]), hashes);
        Assert.Contains(Sha256Hex(bytes["clean"]), hashes);
        Assert.DoesNotContain(Sha256Hex(bytes["pending_scan"]), hashes);
        Assert.DoesNotContain(Sha256Hex(bytes["infected"]), hashes);
        var manifest = JsonNode.Parse(Encoding.UTF8.GetString(zip["manifest.json"])) as JsonObject ?? [];
        Assert.Equal(4, I(manifest, "attachments_listed"));
        Assert.Equal(2, I(manifest, "attachments_shipped"));
        var withheld = manifest["files_withheld"] as JsonArray;
        Assert.True(withheld is not null, "manifest.json carries a files_withheld array (main: no such key): " + manifest.ToJsonString());
        Assert.Equal(2, withheld!.Count);
        var pending = withheld.Select(n => n?.ToJsonString() ?? string.Empty).SingleOrDefault(t => t.Contains("r2a-held-pending-scan.pdf", StringComparison.Ordinal));
        var infected = withheld.Select(n => n?.ToJsonString() ?? string.Empty).SingleOrDefault(t => t.Contains("r2a-held-infected.pdf", StringComparison.Ordinal));
        Assert.True(pending is not null && pending.Contains("\"pending_scan\"", StringComparison.Ordinal) && pending.Contains("Waiting for the safety check", StringComparison.Ordinal),
            "the pending file is listed with its scan status and reason: " + withheld.ToJsonString());
        Assert.True(infected is not null && infected.Contains("\"infected\"", StringComparison.Ordinal) && infected.Contains("Failed the safety check", StringComparison.Ordinal),
            "the infected file is listed with its scan status and reason: " + withheld.ToJsonString());
        Assert.DoesNotContain(withheld, n => (n?.ToJsonString() ?? string.Empty).Contains("not-scanned", StringComparison.Ordinal) || (n?.ToJsonString() ?? string.Empty).Contains("r2a-held-clean", StringComparison.Ordinal));
    }

    [Fact] // CO-R7-11-AC8: an asset linked to two work orders, one asset line removed (removed_at set): the asset packet's work_orders part (JSON and CSV) lists only the still-linked order
    public async Task CO_R7_11_AC8_GivenRemovedAssetLink_WhenAssetPacketGenerated_ThenOnlyLinkedOrderListed()
    {
        var c = await CtxAsync(fx, "r7r2a-unlinked");
        var kept = await OrderAtAsync(fx, c, siteB: false);
        var removed = await OrderAtAsync(fx, c, siteB: false);
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.work_order_asset SET removed_at = now(), removed_by = @a, removal_reason = 'Wrong asset picked (QA R2a)'
            WHERE org_id = @o AND work_order_id = @w AND asset_id = @asset AND removed_at IS NULL
            """, ("a", c.AdminId), ("o", c.Org), ("w", removed), ("asset", c.X.PlainAsset))); // setup: the asset line is removed

        var zip = await PacketZipAsync(c, "asset", c.X.PlainAsset);

        var json = Encoding.UTF8.GetString(zip["records/work_orders.json"]);
        var csv = Encoding.UTF8.GetString(zip["records/work_orders.csv"]);
        Assert.Contains(kept.ToString(), json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(removed.ToString(), json, StringComparison.OrdinalIgnoreCase); // main: the removed link is listed
        Assert.Contains(kept.ToString(), csv, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(removed.ToString(), csv, StringComparison.OrdinalIgnoreCase);
    }

    // ================================================================================================ CSE-R6-44 (AC10, AC11)

    /// <summary>R2aQ5: StoreAsync throws for a scheduled delivery file while <see cref="Armed"/>; everything else goes to the real FileService.</summary>
    private sealed class FailingDeliveryFiles(FileService inner, FailSwitch sw) : IFileService
    {
        public Task<StoredFile> StoreAsync(string originalName, string contentType, byte[] content, string? attachedToType, Guid? attachedToId, CancellationToken ct = default) =>
            sw.Armed && attachedToType == "report_delivery"
                ? throw new IOException("QA R2a: the file store failed after the export step")
                : inner.StoreAsync(originalName, contentType, content, attachedToType, attachedToId, ct);

        public Task<(StoredFile File, byte[] Content)?> ReadAsync(Guid fileId, CancellationToken ct = default) => inner.ReadAsync(fileId, ct);

        public Task<StoredFile> StoreUploadAsync(FileUpload upload, string attachedToType, Guid attachedToId, string field = "file", CancellationToken ct = default) =>
            inner.StoreUploadAsync(upload, attachedToType, attachedToId, field, ct);

        public Task<UploadRules> UploadRulesAsync(CancellationToken ct = default) => inner.UploadRulesAsync(ct);

        // Developer, fix round 3 FR-R7-1 (disclosed): the new IFileService member, passed through
        public Task<bool> ClearContentAsync(Guid fileId, string attachedToType, CancellationToken ct = default) => inner.ClearContentAsync(fileId, attachedToType, ct);

        public Task<int> RemoveClearedContentAsync(string attachedToType, CancellationToken ct = default) => inner.RemoveClearedContentAsync(attachedToType, ct);
    }

    private sealed class FailSwitch
    {
        public bool Armed { get; set; } = true;
    }

    [Fact] // CO-R7-11-AC10: a scheduled CSV whose file store throws after the export step: zero reporting.export.created rows, no delivery row, the recipient counted failed; with the failure removed and the schedule run again, exactly ONE export event in total and the delivery rows exist (main: one event on the failed attempt, a second on the next)
    public async Task CO_R7_11_AC10_GivenFileStoreFailsAfterExport_WhenDelivered_ThenNoExportEventAndOneAfterRetry()
    {
        var c = await CtxAsync(fx, "r7r2a-export-commit");
        var report = await StockReportAsync(c);
        var schedule = await ScheduleOkAsync(c.Admin, Daily("Commit", report, c.Admin2Id));
        var sw = new FailSwitch();
        var services = new ServiceCollection();
        services.AddLogging();
        var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-r7r2a-commit");
        Assert.True(problems.Count == 0, "Missing settings: " + string.Join(", ", problems));
        services.AddSingleton(sw);
        services.AddScoped<FileService>();
        services.AddScoped<IFileService>(sp => new FailingDeliveryFiles(sp.GetRequiredService<FileService>(), sp.GetRequiredService<FailSwitch>()));
        await using var sp = services.BuildServiceProvider();
        var scopes = sp.GetRequiredService<IServiceScopeFactory>();
        var seq = await SeqAsync(fx, c.Org);

        Assert.Equal(1, await MakeDueAsync(fx, c.Org, schedule));
        await ReportScheduleJob.RunInScopeAsync(scopes, c.Org, CancellationToken.None);

        Assert.Equal("0/0/1", await CountsAsync(c.Org, schedule)); // the recipient is counted failed
        Assert.Equal(0L, await DeliveriesAsync(fx, c.Org, schedule, c.Admin2Id)); // no delivery row
        Assert.Equal(0L, await AuditSinceAsync(fx, c.Org, ExportCreated, seq)); // main: 1 (ExportPlan.StreamAsync committed it mid-delivery)

        // the failure removed, the schedule runs again for a new slot (00:01 today): exactly one export event in total and the delivery rows
        sw.Armed = false;
        Assert.Equal(1, await AppExecAsync(fx, c.Org, """
            UPDATE app.report_schedule SET time_of_day = '00:01', next_run_local = (now() AT TIME ZONE 'America/Chicago') - interval '1 day', row_version = row_version + 1 WHERE id = @s
            """, ("s", schedule)));
        await ReportScheduleJob.RunInScopeAsync(scopes, c.Org, CancellationToken.None);

        Assert.NotNull(await CsvDeliveryAsync(fx, c.Org, schedule, c.Admin2Id));
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, ExportCreated, seq)); // main: 2
    }

    [Fact] // CO-R7-11-AC11: an interactive saved-report export still writes and keeps exactly one reporting.export.created (default commit path); over the cap it answers 422 export_too_large and writes no event (abort mid-stream: Run6 R3 streaming suite, see report)
    public async Task CO_R7_11_AC11_GivenInteractiveExport_WhenStreamedOrCapped_ThenEventAsBefore()
    {
        var c = await CtxAsync(fx, "r7r2a-export-interactive");
        var report = await StockReportAsync(c);
        await Inv.StockedAsync(fx, c.I, c.SiteB, 2m);
        var seq = await SeqAsync(fx, c.Org);
        var res = await c.Admin.GetAsync($"{Saved}/{report}/export");
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"saved report export: 200, got {(int)res.StatusCode}");
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, ExportCreated, seq));

        await RulesAsync(fx, c, "reporting.export", ("max_rows", 1), ("queue_rows", 10000));
        var seq2 = await SeqAsync(fx, c.Org);
        await RefusedAnyAsync(await c.Admin.GetAsync($"{Saved}/{report}/export"), 422, "export over the cap", "export_too_large");
        Assert.Equal(0L, await AuditSinceAsync(fx, c.Org, ExportCreated, seq2));
    }
}
