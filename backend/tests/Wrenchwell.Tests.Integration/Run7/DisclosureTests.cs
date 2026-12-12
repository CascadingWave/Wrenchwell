using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.R4Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R1a, CO-R7-7 (report and export disclosure; rulings register rows CO-R7-7/CSE-R6-45, /CSE-R6-41, /CSE-R6-42, /S1 and the S2 Gate 3
/// note), red first:
/// CSE-R6-45 the three inventory CSV exports carry cost columns only when work_orders.view_costs covers EVERY export site (a mixed-site holder
///   gets the cost-free layout, not a refusal; the audit payload says costs false; on-screen reads unchanged).
/// CSE-R6-41 a PM audit packet lists only the cycles of sites where the requester holds scheduling.view, and the manifest states the filtered
///   count without site names (QA seam: the phrase "cycles of 1 sites shown of 2" in manifest.json or index.html, or manifest numbers whose
///   keys contain "shown" = 1 and "total" = 2).
/// CSE-R6-42 packet rights (records.export at all sites, reports.export) are rechecked when the job assembles (job failed, no stored file) and
///   at download (403, no bytes, no reporting.packet.downloaded row).
/// S1 cmp_legal_holds needs records.view at every site (403 report_source_forbidden, the dataset's refusal); S2 a shared saved-report tile on an
///   AllSites dataset does not show the report name to a role-share recipient without all-sites visibility ("You cannot see this report").
/// Each test owns its organization (Rpt.CtxAsync key). PM schedules, instances and cycles are planted as the superuser (the R4bServerTests
/// K330 way; setup only). Synthetic data only.
/// </summary>
public sealed class DisclosureTests(TestDatabase fx)
{
    private const string PartsCsv = Inv.Api + "/inventory/parts/export.csv";
    private const string StockCsv = Inv.Api + "/inventory/stock/export.csv";
    private const string LedgerCsv = Inv.Api + "/inventory/ledger/export.csv";
    private const string Compliance = Base + "/compliance";
    private const string PacketDownloaded = "reporting.packet.downloaded";
    private const string PacketCreated = "reporting.packet.created";

    private static readonly string[] CsvPaths = [PartsCsv, StockCsv, LedgerCsv];

    // ================================================================================================ CSE-R6-45 (AC1, AC2)

    private async Task<(Ctx C, string NumberA, string NumberB)> CostStockAsync(string key)
    {
        var c = await CtxAsync(fx, key);
        var (pa, _, _) = await Inv.StockedAsync(fx, c.I, c.SiteA, 3m, cost: 7.3456m);
        var (pb, _, _) = await Inv.StockedAsync(fx, c.I, c.SiteB, 4m, cost: 8.6543m);
        return (c, S(await Inv.GetPartAsync(c.Admin, pa), "partNumber")!, S(await Inv.GetPartAsync(c.Admin, pb), "partNumber")!);
    }

    private static bool HasCostHeader(string header) =>
        header.Contains("cost", StringComparison.OrdinalIgnoreCase) || header.Contains("Value (USD)", StringComparison.Ordinal) || header.Contains("Last receipt", StringComparison.Ordinal);

    [Fact] // CO-R7-7-AC1: inventory.export at sites A and B, work_orders.view_costs at site A only, stock with costs at both: the parts, stock-by-bin and ledger CSVs carry no cost header or value, each is header-identical to the no-cost layout, and the three audit payloads record costs false
    public async Task CO_R7_7_AC1_GivenMixedSiteCostHolder_WhenInventoryExported_ThenNoCostColumns()
    {
        var (c, numberA, numberB) = await CostStockAsync("r7d-cost-mixed");
        var mixed = await c.MixedAsync(fx, "r7costmix", ["inventory.view", "inventory.export"], ["work_orders.view", "work_orders.view_costs"]);
        var plain = await c.PermsAsync(fx, "r7costnone", [], "inventory.view", "inventory.export");
        var seq = await SeqAsync(fx, c.Org);

        foreach (var path in CsvPaths)
        {
            var csv = await Inv.CsvAsync(mixed.Client, path);
            var none = await Inv.CsvAsync(plain.Client, path);
            Assert.Equal(HttpStatusCode.OK, csv.Status);
            Assert.False(HasCostHeader(csv.Header), $"{path}: no cost column for view_costs at site A only (export covers A and B): {csv.Header}");
            Assert.DoesNotContain("7.3456", csv.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("8.6543", csv.Text, StringComparison.Ordinal);
            Assert.Equal(none.Header, csv.Header);
        }

        Assert.Contains(numberA, (await Inv.CsvAsync(mixed.Client, PartsCsv)).Text, StringComparison.Ordinal);
        Assert.Contains(numberB, (await Inv.CsvAsync(mixed.Client, PartsCsv)).Text, StringComparison.Ordinal);
        var audit = await Inv.AuditTextSinceAsync(fx, c.Org, Inv.ExportCreated, seq);
        Assert.DoesNotMatch(new Regex("\"costs\"\\s*:\\s*true"), audit);
        Assert.True(Regex.Matches(audit, "\"costs\"\\s*:\\s*false").Count >= 6, "every export audit records costs false: " + audit);
    }

    [Fact] // CO-R7-7-AC2: view_costs at every export site gets cost columns; no view_costs gets none; inventory.export AND view_costs at site A only gets cost columns (the export covers only A); the on-screen part list still shows the average cost to the mixed-site holder
    public async Task CO_R7_7_AC2_GivenSiblingHolders_WhenInventoryExported_ThenCostColumnsByEverySiteRule()
    {
        var (c, numberA, _) = await CostStockAsync("r7d-cost-sib");
        var all = await c.PermsAsync(fx, "r7costall", [], "inventory.view", "inventory.export", "work_orders.view", "work_orders.view_costs");
        var none = await c.PermsAsync(fx, "r7costnone", [], "inventory.view", "inventory.export");
        var onlyA = await c.PermsAsync(fx, "r7costa", [c.SiteA], "inventory.view", "inventory.export", "work_orders.view", "work_orders.view_costs");
        var mixed = await c.MixedAsync(fx, "r7costmix2", ["inventory.view", "inventory.export"], ["work_orders.view", "work_orders.view_costs"]);

        foreach (var path in CsvPaths)
        {
            Assert.True(HasCostHeader((await Inv.CsvAsync(all.Client, path)).Header), $"{path}: view_costs everywhere has cost columns");
            Assert.False(HasCostHeader((await Inv.CsvAsync(none.Client, path)).Header), $"{path}: no view_costs, no cost columns");
            Assert.True(HasCostHeader((await Inv.CsvAsync(onlyA.Client, path)).Header), $"{path}: export and view_costs at site A only has cost columns");
        }

        var row = (await Inv.ListAsync(mixed.Client, $"{Inv.Parts}?q={Uri.EscapeDataString(numberA)}")).Single(r => S(r, "partNumber") == numberA);
        Assert.True(Inv.Num(row, "averageUnitCostUsd") is not null, "the on-screen part list keeps its per-site cost gate: " + row.ToJsonString());
    }

    // ================================================================================================ CSE-R6-41 (AC3)

    private sealed record PmFx(Ctx C, Guid Schedule, string WoA, string WoB, string SiteBName);

    /// <summary>A planted ACTIVE PM schedule with instances at sites A (plain asset) and B (depot asset) and one cycle each, each cycle linked to a work order of its site.</summary>
    private async Task<PmFx> TwoSitePmAsync(string key)
    {
        var c = await CtxAsync(fx, key);
        var schedule = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_schedule (org_id, id, number, name, state, work_order_type_id, priority_id, lead_time_days, early_completion_rule, created_by, updated_by)
            VALUES (@o, @id, @num, 'Two-site pump service (QA CO-R7-7)', 'active', @type, @prio, 7, 'from_previous_due', @a, @a)
            """, ("o", c.Org), ("id", schedule), ("num", "PM-" + R2Fix.Hex(8)), ("type", c.X.TypeRoutinePm), ("prio", c.X.PrioRoutine), ("a", c.AdminId));
        var woA = await OrderAtAsync(fx, c, siteB: false);
        var woB = await OrderAtAsync(fx, c, siteB: true);
        var i = 0;
        foreach (var (asset, site, wo) in new[] { (c.X.PlainAsset, c.SiteA, woA), (c.X.Site2Asset, c.SiteB, woB) })
        {
            var instance = Guid.CreateVersion7();
            await fx.SuperExecWithoutTriggersAsync("""
                INSERT INTO app.pm_instance (org_id, id, pm_schedule_id, asset_id, site_id, site_tz_id, activated_local_date, created_by, updated_by)
                VALUES (@o, @id, @p, @asset, @site, 'America/Chicago', DATE '2025-01-01', @a, @a)
                """, ("o", c.Org), ("id", instance), ("p", schedule), ("asset", asset), ("site", site), ("a", c.AdminId));
            await fx.SuperExecWithoutTriggersAsync("""
                INSERT INTO app.pm_cycle (org_id, id, instance_id, pm_schedule_id, cycle_key, trigger_kind, due_local_date, regulated, site_tz_id, work_order_id, created_by, updated_by)
                VALUES (@o, @id, @i, @p, @k, 'calendar', DATE '2025-02-01' + @n, false, 'America/Chicago', @w, @a, @a)
                """, ("o", c.Org), ("id", Guid.CreateVersion7()), ("i", instance), ("p", schedule), ("k", $"cal:qa:{++i}"), ("n", i), ("w", wo), ("a", c.AdminId));
        }

        var numbers = await fx.AsAppAsync(c.Org, cn => Sql.RowsAsync(cn, "SELECT id::text || '|' || number FROM app.work_order WHERE id = ANY(@w)", ("w", new[] { woA, woB })));
        var byId = numbers.Select(s => s.Split('|', 2)).ToDictionary(p => Guid.Parse(p[0]), p => p[1]);
        var siteB = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT name FROM app.location_node WHERE id = @s", ("s", c.SiteB)));
        return new PmFx(c, schedule, byId[woA], byId[woB], siteB);
    }

    private static Dictionary<string, object?> PacketBody(string type, Guid id) => new()
    {
        ["kind"] = "record_packet", ["entityType"] = type, ["entityId"] = id, ["formats"] = new[] { "readable", "electronic" },
    };

    private async Task<Guid> RequestPacketAsync(ApiClient c, string type, Guid id) => Inv.Id(await Ok2xxAsync(await WriteAsync(c, Exports, PacketBody(type, id)), $"request {type} packet"));

    private async Task<JsonObject> RunToEndAsync(Ctx c, ApiClient requester, Guid packet)
    {
        JsonObject? job = null;
        for (var i = 0; i < 5 && (job is null || !(IsReady(job) || IsFailed(job))); i++)
        {
            await RunQueuedAsync(fx, c.Org);
            job = await Ok2xxAsync(await requester.GetAsync($"{Exports}/{packet}"), "GET packet");
        }

        return job!;
    }

    private static string ZipText(Dictionary<string, byte[]> zip) =>
        string.Join("\n", zip.Where(e => !e.Key.StartsWith("files/", StringComparison.Ordinal)).Select(e => e.Key + ":" + Encoding.UTF8.GetString(e.Value)));

    private static bool ManifestStatesFilter(Dictionary<string, byte[]> zip)
    {
        var text = Encoding.UTF8.GetString(zip["manifest.json"]) + "\n" + (zip.TryGetValue("index.html", out var h) ? Encoding.UTF8.GetString(h) : string.Empty);
        if (Regex.IsMatch(text, @"(?i)cycles of 1 sites? shown of 2")) return true;
        if (JsonNode.Parse(zip["manifest.json"]) is not JsonObject m) return false;
        var nums = AllNumbers(m).ToList();
        return nums.Any(kv => kv.Key.Contains("shown", StringComparison.OrdinalIgnoreCase) && kv.Value == 1m)
            && nums.Any(kv => kv.Key.Contains("total", StringComparison.OrdinalIgnoreCase) && kv.Value == 2m);
    }

    private static IEnumerable<KeyValuePair<string, decimal>> AllNumbers(JsonObject o)
    {
        foreach (var (k, v) in o)
        {
            if (v is JsonValue jv && jv.TryGetValue<decimal>(out var d)) yield return new(k, d);
            else if (v is JsonObject child)
                foreach (var x in AllNumbers(child)) yield return new(k + "." + x.Key, x.Value);
        }
    }

    [Fact] // CO-R7-7-AC3: a PM with instances and cycles at sites A and B; a requester with scheduling.view at A only (records.export all sites, reports.export): cycles JSON and CSV hold only the site A cycle, no site B work-order number appears anywhere in the ZIP, the manifest states the filtered count without the site name
    public async Task CO_R7_7_AC3_GivenSiteASchedulingViewer_WhenPmPacketAssembled_ThenOnlySiteACycles()
    {
        var f = await TwoSitePmAsync("r7d-pm-cycles");
        var requester = await f.C.MixedAsync(fx, "r7pmreq", ["records.view", "records.export", "reports.view", "reports.export", "work_orders.view", "assets.view"], ["scheduling.view"]);

        var packet = await RequestPacketAsync(requester.Client, "pm_schedule", f.Schedule);
        var job = await RunToEndAsync(f.C, requester.Client, packet);
        Assert.True(IsReady(job), "the PM packet is ready for a one-site viewer (filtered, never refused): " + job.ToJsonString());
        var zip = await UnzipAsync(await DownloadPacketAsync(requester.Client, packet));

        var cycles = JsonNode.Parse(zip["records/cycles.json"])!.AsArray();
        Assert.Single(cycles);
        Assert.Equal(f.WoA, (string?)cycles[0]!["work_order_number"]);
        var csv = Encoding.UTF8.GetString(zip["records/cycles.csv"]);
        Assert.Contains(f.WoA, csv, StringComparison.Ordinal);
        Assert.DoesNotContain(f.WoB, csv, StringComparison.Ordinal);
        Assert.DoesNotContain(f.WoB, ZipText(zip), StringComparison.Ordinal);
        Assert.True(ManifestStatesFilter(zip), "the manifest states the filtered count (cycles of 1 sites shown of 2): " + Encoding.UTF8.GetString(zip["manifest.json"]));
        Assert.DoesNotContain(f.SiteBName, Encoding.UTF8.GetString(zip["manifest.json"]), StringComparison.Ordinal);
    }

    [Fact] // CO-R7-7-AC3 control: the administrator (scheduling.view at both sites) gets both cycles, both work-order numbers
    public async Task CO_R7_7_AC3_GivenAllSitesViewer_WhenPmPacketAssembled_ThenEveryCycle()
    {
        var f = await TwoSitePmAsync("r7d-pm-cycles-all");

        var packet = await RequestPacketAsync(f.C.Admin, "pm_schedule", f.Schedule);
        var job = await RunToEndAsync(f.C, f.C.Admin, packet);
        Assert.True(IsReady(job), "ready: " + job.ToJsonString());
        var zip = await UnzipAsync(await DownloadPacketAsync(f.C.Admin, packet));

        var cycles = JsonNode.Parse(zip["records/cycles.json"])!.AsArray();
        Assert.Equal(2, cycles.Count);
        var text = Encoding.UTF8.GetString(zip["records/cycles.csv"]);
        Assert.Contains(f.WoA, text, StringComparison.Ordinal);
        Assert.Contains(f.WoB, text, StringComparison.Ordinal);
    }

    // ================================================================================================ CSE-R6-42 (AC4)

    private sealed record Requester(Inv.U User, Guid ExportRole, Guid ExportAssignment, Guid ReportsExportAssignment);

    /// <summary>
    /// A requester with a base role (work_orders.view, reports.view; all sites), an export role (records.view, records.export) and a
    /// reports.export role, each assigned on ALL sites through its own assignment (so either right can be taken away alone).
    /// </summary>
    private async Task<Requester> RequesterAsync(Ctx c, string key)
    {
        var baseRole = await RoleAsync(c.Admin, key + "-base", "work_orders.view", "reports.view");
        var exportRole = await RoleAsync(c.Admin, key + "-rec", "records.view", "records.export");
        var reportsRole = await RoleAsync(c.Admin, key + "-rpt", "reports.view", "reports.export");
        var email = $"{key}.{Guid.NewGuid():N}"[..20].ToLowerInvariant() + $"@{c.I.Code}.test";
        var name = $"{key} {R2Fix.Hex(4)}";
        var id = await fx.CreateUserWithRoleAsync(c.Org, name, email, baseRole);
        var exportAssignment = await AssignAsync(c, id, exportRole, null);
        var reportsAssignment = await AssignAsync(c, id, reportsRole, null);
        return new Requester(new Inv.U(id, await fx.SessionAsync(c.I.Code, email), name, email), exportRole, exportAssignment, reportsAssignment);
    }

    private static async Task<Guid> AssignAsync(Ctx c, Guid user, Guid role, Guid[]? sites) =>
        Inv.Id(await Inv.OkAsync(await c.Admin.PostAsync($"/api/v1/users/{user}/role-assignments",
            new { roleId = role, allSites = sites is null, siteIds = sites, reason = "Packet rights (QA CO-R7-7)" }), "assign role"));

    /// <summary>
    /// Setup: the assignment is revoked as the service's RevokeAssignmentAsync records it (effective_to, revoked_by, revoke_reason), planted as
    /// the superuser. The API revoke also ends the user's sessions (role_changed), and a re-sign-in needs the user's TOTP secret, which the test
    /// harness does not keep; the planted revoke stands for "the rights changed and the requester signed in again".
    /// </summary>
    private async Task RevokeAsync(Ctx c, Guid assignment)
    {
        var n = await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.role_assignment SET effective_to = now(), revoked_by = @a, revoke_reason = 'Rights narrowed (QA CO-R7-7)', row_version = row_version + 1
            WHERE org_id = @o AND id = @r AND effective_to IS NULL
            """, ("a", c.AdminId), ("o", c.Org), ("r", assignment));
        Assert.Equal(1, n);
    }

    private Task<long> StoredFilesAsync(Guid org, Guid job) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.file_object WHERE attached_to_type = 'background_job_record' AND attached_to_id = @j AND status = 'stored'", ("j", job));

    [Fact] // CO-R7-7-AC4: a queued work-order packet whose requester's records.export is then narrowed from all sites to site A: the job ends failed, no file is stored, no reporting.packet.created
    public async Task CO_R7_7_AC4_GivenRecordsExportNarrowedAfterRequest_WhenJobRuns_ThenFailedNoFile()
    {
        var c = await CtxAsync(fx, "r7d-pk-run");
        var wo = await OrderAtAsync(fx, c, siteB: false);
        var r = await RequesterAsync(c, "r7pkrun");
        var packet = await RequestPacketAsync(r.User.Client, "work_order", wo);
        await RevokeAsync(c, r.ExportAssignment);
        await AssignAsync(c, r.User.Id, r.ExportRole, [c.SiteA]); // records.export narrowed to one site
        var client = r.User.Client; // the session stays (planted revoke, see RevokeAsync)
        var seq = await SeqAsync(fx, c.Org);

        var job = await RunToEndAsync(c, client, packet);

        Assert.True(IsFailed(job), "the job ends failed when the requester no longer holds records.export at all sites: " + job.ToJsonString());
        Assert.Equal(0L, await StoredFilesAsync(c.Org, packet));
        Assert.Equal(0L, await AuditSinceAsync(fx, c.Org, PacketCreated, seq));
    }

    [Fact] // CO-R7-7-AC4: a READY packet (control: assembly and a first download succeed with the rights intact) whose requester then loses reports.export: the download answers 403 with no ZIP bytes and no reporting.packet.downloaded row; another user's packet stays 404
    public async Task CO_R7_7_AC4_GivenReportsExportLostAfterReady_WhenDownloaded_Then403NoBytesNoAudit()
    {
        var c = await CtxAsync(fx, "r7d-pk-dl");
        var wo = await OrderAtAsync(fx, c, siteB: false);
        var r = await RequesterAsync(c, "r7pkdl");
        var packet = await RequestPacketAsync(r.User.Client, "work_order", wo);
        var job = await RunToEndAsync(c, r.User.Client, packet);
        Assert.True(IsReady(job), "control: with the rights intact the packet assembles: " + job.ToJsonString());
        Assert.NotEmpty(await DownloadPacketAsync(r.User.Client, packet)); // control: the download succeeds
        Assert.Equal(HttpStatusCode.NotFound, (await c.Admin2.GetAsync($"{Exports}/{packet}/file")).StatusCode);

        await RevokeAsync(c, r.ReportsExportAssignment);
        var client = r.User.Client; // the session stays (planted revoke, see RevokeAsync)
        var seq = await SeqAsync(fx, c.Org);

        var res = await client.GetAsync($"{Exports}/{packet}/file");
        var bytes = await res.Content.ReadAsByteArrayAsync();

        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"download without reports.export: 403, got {(int)res.StatusCode}");
        Assert.False(bytes.Length >= 2 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K', "no ZIP bytes in the refusal");
        Assert.NotEqual("application/zip", res.Content.Headers.ContentType?.MediaType);
        Assert.Equal(0L, await AuditSinceAsync(fx, c.Org, PacketDownloaded, seq));
    }

    // ================================================================================================ S1 (AC5)

    private static async Task<Guid> HoldAsync(Ctx c) =>
        Inv.Id(await Ok2xxAsync(await c.Admin.PostAsync("/api/v1/records/holds",
            new { scopeKind = "user", scopeRecordId = c.Admin2Id, reason = "Litigation hold on a former contractor's records (QA CO-R7-7)" }), "place a legal hold"));

    [Fact] // CO-R7-7-AC5: records.view at ONE site is refused cmp_legal_holds with the same 403 report_source_forbidden the legal-holds dataset gives (screen route, catalog RW-CM-07 run and CSV export); a holder at all sites reads the hold; another compliance report (clock breaches) still runs for the one-site holder
    public async Task CO_R7_7_AC5_GivenRecordsViewAtOneSite_WhenLegalHoldsRun_Then403AndAllSitesHolderReads()
    {
        var c = await CtxAsync(fx, "r7d-holds");
        var hold = await HoldAsync(c);
        var one = await c.PermsAsync(fx, "r7holdone", [c.SiteA], "reports.view", "reports.export", "records.view", "records.export", "work_orders.view", "work_orders.export");
        var all = await c.PermsAsync(fx, "r7holdall", [], "reports.view", "reports.export", "records.view", "records.export");

        await RefusedCodeAsync(await one.Client.GetAsync($"{Compliance}/cmp_legal_holds?page=1&pageSize=200"), 403, "report_source_forbidden", "cmp_legal_holds, records.view at one site");
        await RefusedCodeAsync(await one.Client.GetAsync(RunPath("RW-CM-07")), 403, "report_source_forbidden", "RW-CM-07 run (dataset), records.view at one site");
        await RefusedCodeAsync(await one.Client.GetAsync(ExportPath("RW-CM-07")), 403, "report_source_forbidden", "RW-CM-07 CSV (dataset), records.view at one site");

        var report = await Inv.StatusAsync(await all.Client.GetAsync($"{Compliance}/cmp_legal_holds?page=1&pageSize=200"), HttpStatusCode.OK, "cmp_legal_holds, all sites");
        Assert.Contains(hold.ToString(), report.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, (await one.Client.GetAsync($"{Compliance}/cmp_clock_breaches?page=1&pageSize=50")).StatusCode);
    }

    // ================================================================================================ S2 (AC6)

    private async Task<Inv.U> RoleHolderAsync(Ctx c, Guid role, string key, Guid[]? sites)
    {
        var email = $"{key}.{Guid.NewGuid():N}"[..20].ToLowerInvariant() + $"@{c.I.Code}.test";
        var id = await fx.CreateUserWithRoleAsync(c.Org, $"{key} {R2Fix.Hex(4)}", email, role, sites);
        return new Inv.U(id, await fx.SessionAsync(c.I.Code, email), key, email);
    }

    private sealed record TileFx(Ctx C, Guid Dashboard, Guid Saved, string Name, Guid Role);

    private async Task<TileFx> SharedHoldsTileAsync(string key)
    {
        var c = await CtxAsync(fx, key);
        var name = "Legal hold list - Plant 4 (QA) " + R2Fix.Hex(4);
        var saved = await SaveOkAsync(c.Admin, name, Spec("ds_legal_holds", ["record_type", "placed_at"]));
        var role = await RoleAsync(c.Admin, key + "-tile", "reports.view", "reports.export", "records.view");
        await Inv.OkAsync(await ShareAsync(c.Admin, $"{Saved}/{saved}", [role]), "share the saved report with the role");
        var dashboard = await DashboardOkAsync(c.Admin, "Holds review (QA) " + R2Fix.Hex(4), Tile("report", saved.ToString()));
        await Inv.OkAsync(await ShareAsync(c.Admin, $"{Dashboards}/{dashboard}", [role]), "share the dashboard with the role");
        return new TileFx(c, dashboard, saved, name, role);
    }

    private static JsonObject SavedTile(JsonObject dashboard, Guid saved) => Tiles(dashboard).Single(t => t.ToJsonString().Contains(saved.ToString(), StringComparison.OrdinalIgnoreCase));

    [Fact] // CO-R7-7-AC6: a saved report on ds_legal_holds shared by role and a dashboard tile of it; a role-share recipient holding the role at site A only (no records.view at every site) reads "You cannot see this report" with no name and no link
    public async Task CO_R7_7_AC6_GivenRecipientWithoutAllSites_WhenDashboardOpened_ThenTileHidesName()
    {
        var f = await SharedHoldsTileAsync("r7d-tile");
        var narrow = await RoleHolderAsync(f.C, f.Role, "r7tilenarrow", [f.C.SiteA]);

        var tile = SavedTile(await DashboardViewAsync(narrow.Client, f.Dashboard), f.Saved);

        Assert.Equal("You cannot see this report", S(tile, "title"));
        Assert.DoesNotContain(f.Name, tile.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("/reports/saved/", tile.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // CO-R7-7-AC6 controls: the owner and a recipient holding the role at ALL sites still see the report name and the /reports/saved link
    public async Task CO_R7_7_AC6_GivenOwnerOrAllSitesRecipient_WhenDashboardOpened_ThenNameAndLink()
    {
        var f = await SharedHoldsTileAsync("r7d-tile-ok");
        var wide = await RoleHolderAsync(f.C, f.Role, "r7tilewide", null);

        foreach (var (who, client) in new[] { ("owner", f.C.Admin), ("all-sites recipient", wide.Client) })
        {
            var tile = SavedTile(await DashboardViewAsync(client, f.Dashboard), f.Saved);
            Assert.True(S(tile, "title") == f.Name, $"{who} sees the name: {tile.ToJsonString()}");
            Assert.Contains($"/reports/saved/{f.Saved}", tile.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    // ================================================================================================ AC7 isolation

    [Fact] // CO-R7-7-AC7: organization B's administrator calling A's packet (status, file), A's dashboard and the legal-holds report gets 404 for A's ids and no row, name or file of A
    public async Task CO_R7_7_AC7_GivenOtherOrganization_WhenCallingWithAIds_Then404AndNothingOfA()
    {
        var f = await SharedHoldsTileAsync("r7d-iso-a");
        var a = f.C;
        var b = await CtxAsync(fx, "r7d-iso-b");
        var hold = await HoldAsync(a);
        var wo = await OrderAtAsync(fx, a, siteB: false);
        var packet = await RequestPacketAsync(a.Admin, "work_order", wo);
        Assert.True(IsReady(await RunToEndAsync(a, a.Admin, packet)), "A's packet is ready");

        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Exports}/{packet}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Exports}/{packet}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Dashboards}/{f.Dashboard}")).StatusCode);
        var holds = await Inv.StatusAsync(await b.Admin.GetAsync($"{Compliance}/cmp_legal_holds?page=1&pageSize=200"), HttpStatusCode.OK, "B's legal holds");
        Assert.DoesNotContain(hold.ToString(), holds.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(f.Name, await (await b.Admin.GetAsync(Dashboards)).Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
