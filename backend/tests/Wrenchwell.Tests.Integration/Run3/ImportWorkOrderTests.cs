using System.Net;
using System.Text;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R7aQa;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R7a, WOM-44 historical import of Closed work orders (AC1-AC5; spec 7.11; F130) through the existing import framework (kind
/// work_orders). Assumption H14 (R7aQa). This class is on its own so it can be set aside as a whole if WOM-44 is deferred (F130: the one
/// deferral candidate). Spec-accuracy notes: the permission is spec 7.11's imports.create + work_orders.import (the entry's
/// work_orders.administer is overruled by the contract); the duplicate key column is legacy_number.
/// </summary>
public sealed class ImportWorkOrderTests(TestDatabase fx)
{
    private async Task<(Ctx X, string Plain, string Site2)> SetupImportAsync(string key)
    {
        var x = await SetupAsync(fx, key);
        return (x, await ShortCodeAsync(x.Admin, x.PlainAsset), await ShortCodeAsync(x.Admin, x.Site2Asset));
    }

    private static ImportRow Row(string prefix, int i, string asset, string? title = null, string type = "corrective", string closedAt = "2025-03-03", string description = "Seal replaced") =>
        new($"{prefix}-{i:D3}", title ?? $"Historic job {i}", description, asset, type, "routine", ClosedAt: closedAt);

    // ============================================================================ AC1 valid rows load, invalid rows reported

    [Fact] // WOM-44-AC1: 20 rows, 3 invalid (unknown asset, bad date, missing type): 17 load, 3 in the error report with row and reason; one import.completed with counts and file name
    public async Task WOM44_AC1_GivenTwentyRowsThreeInvalid_WhenImported_ThenSeventeenLoadedThreeReported()
    {
        var (x, plain, _) = await SetupImportAsync("r7a-imp-ac1");
        var prefix = "H" + Stamp().ToUpperInvariant();
        var rows = Enumerable.Range(1, 20).Select(i => Row(prefix, i, plain)).ToList();
        rows[3] = rows[3] with { Assets = "NO-SUCH-ASSET" }; // file row 5
        rows[8] = rows[8] with { ClosedAt = "31/12/2025" }; // file row 10
        rows[14] = rows[14] with { Type = "" }; // file row 16
        var file = $"history-{prefix}.csv";
        var completed = await OrgAuditAsync(fx, x.Org, ImportCompleted);

        var batch = await R5Imports.StageAsync(x.Admin, ImportKind, ImportCsv(rows), file);
        var done = await R5Imports.CommitAsync(x.Admin, R5Imports.Id(batch), skip: true);

        Assert.Equal("committed", (string)done["status"]!);
        Assert.Equal(17, R5Imports.Count(done, "created"));
        Assert.Equal(17L, await LegacyAsync(fx, x.Org, prefix));
        var bad = (await R5Imports.RowsAsync(x.Admin, R5Imports.Id(batch))).Where(r => (string)r["outcome"]! is "error" or "skipped").ToList();
        Assert.Equal(new[] { 5, 10, 16 }, bad.Select(r => (int)r["rowNumber"]!).Order().ToArray());
        Assert.All(bad, r => Assert.NotEmpty(r["messages"]!.AsArray()));
        Assert.Equal(completed + 1, await OrgAuditAsync(fx, x.Org, ImportCompleted));
        var audit = await LastOrgAuditTextAsync(fx, x.Org, ImportCompleted);
        Assert.Contains(file, audit, StringComparison.Ordinal);
        Assert.Matches(@"\b17\b", audit);

        var errors = await x.Admin.GetAsync($"/api/v1/imports/{R5Imports.Id(batch)}/error-file");
        Assert.Equal(HttpStatusCode.OK, errors.StatusCode);
        var lines = (await errors.Content.ReadAsStringAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length); // header + 3
    }

    [Fact] // spec 7.11 "dry run then commit": the dry run gives the same outcome and writes nothing (no order, no event)
    public async Task WOM44_GivenDryRun_WhenRun_ThenNothingWritten()
    {
        var (x, plain, _) = await SetupImportAsync("r7a-imp-dry");
        var prefix = "D" + Stamp().ToUpperInvariant();
        var batch = await R5Imports.StageAsync(x.Admin, ImportKind, ImportCsv(Enumerable.Range(1, 3).Select(i => Row(prefix, i, plain))));
        var before = await OrgAuditAsync(fx, x.Org, ImportCompleted);

        var dry = await R5Imports.DryRunAsync(x.Admin, R5Imports.Id(batch), skip: true);

        Assert.Equal("dry_run_done", (string)dry["status"]!);
        Assert.Equal(3, R5Imports.Count(dry, "created"));
        Assert.Equal(0L, await LegacyAsync(fx, x.Org, prefix));
        Assert.Equal(before, await OrgAuditAsync(fx, x.Org, ImportCompleted));
    }

    // ============================================================================ AC2 imported, unsigned, Closed, read-only, KPI excluded

    [Fact] // WOM-44-AC2: the imported order is Closed, imported, kpi_excluded, source import, unsigned (no signature row), its status event by actor kind import; read-only (PATCH 409)
    public async Task WOM44_AC2_GivenImportedOrder_WhenRead_ThenClosedImportedUnsignedKpiExcludedReadOnly()
    {
        var (x, plain, _) = await SetupImportAsync("r7a-imp-ac2");
        var prefix = "A" + Stamp().ToUpperInvariant();
        var batch = await R5Imports.StageAsync(x.Admin, ImportKind, ImportCsv([Row(prefix, 1, plain, title: $"Imported belt {prefix}")]));
        await R5Imports.CommitAsync(x.Admin, R5Imports.Id(batch));
        var wo = await LegacyIdAsync(fx, x.Org, $"{prefix}-001");

        var v = await ViewAsync(x.Admin, wo);
        Assert.Equal("closed", (string?)v["status"]);
        Assert.True((bool)v["imported"]!);
        Assert.True((bool)v["kpiExcluded"]!);
        Assert.Equal("import", (string?)v["source"]);
        Assert.Equal(0L, await R6bQa.SignatureRowsAsync(fx, x.Org, wo));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_status_event WHERE work_order_id = @w AND actor_kind = 'import'", ("w", wo)));
        Assert.Empty(Allowed(v));
        var item = Items(await ListOkAsync(x.Admin, ("q", prefix), ("imported", true))).Single();
        Assert.True((bool)item["imported"]!);

        var patch = await PatchAsync(x.Admin, wo, new { title = "Edited after import", rowVersion = Rv(v) });
        Assert.Equal(HttpStatusCode.Conflict, patch.StatusCode); // corrections are addenda (WOM-30)
        Assert.Equal($"Imported belt {prefix}", (string?)(await ViewAsync(x.Admin, wo))["title"]);
    }

    [Fact] // spec 7.11: final status Cancelled imports as Cancelled; the "Imported total" cost line is stored as one other-cost line
    public async Task WOM44_GivenCancelledRowAndTotal_WhenImported_ThenCancelledAndOneOtherCostLine()
    {
        var (x, plain, _) = await SetupImportAsync("r7a-imp-cxl");
        var prefix = "C" + Stamp().ToUpperInvariant();
        var batch = await R5Imports.StageAsync(x.Admin, ImportKind, ImportCsv([Row(prefix, 1, plain) with { FinalStatus = "cancelled" }, Row(prefix, 2, plain) with { TotalCost = "310.25" }]));
        await R5Imports.CommitAsync(x.Admin, R5Imports.Id(batch));

        Assert.Equal("cancelled", await fx.DbStatusAsync(x.Org, await LegacyIdAsync(fx, x.Org, $"{prefix}-001")));
        var costed = await LegacyIdAsync(fx, x.Org, $"{prefix}-002");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_other_cost WHERE work_order_id = @w AND amount_usd = 310.25", ("w", costed)));
    }

    // ============================================================================ AC3 permission, site scope, tenant

    [Fact] // WOM-44-AC3: without work_orders.import (Planner holds imports.create) -> 403 at upload, nothing staged
    public async Task WOM44_AC3_GivenNoImportPermission_WhenUploaded_Then403()
    {
        var (x, plain, _) = await SetupImportAsync("r7a-imp-perm");
        var planner = await R3bQa.UserAsync(fx, x, "PLN", "r7aimpp");
        var batches = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.import_batch");

        var res = await UploadAsync(planner.Client, ImportCsv([Row("P" + Stamp(), 1, plain)]));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(batches, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.import_batch"));
    }

    [Fact] // WOM-44-AC3: an importer limited to site 1 importing a row for a site-2 asset gets that row rejected with a reason; the other row loads
    public async Task WOM44_AC3_GivenSiteLimitedImporter_WhenRowNamesOtherSiteAsset_ThenRowRejected()
    {
        var (x, plain, site2) = await SetupImportAsync("r7a-imp-site");
        var importer = await PermUserAsync(fx, x, "r7aimps", ["imports.view", "imports.create", "work_orders.view", "work_orders.create", "work_orders.import"], x.O.Org.SiteId);
        var prefix = "S" + Stamp().ToUpperInvariant();

        var batch = await R5Imports.StageAsync(importer.Client, ImportKind, ImportCsv([Row(prefix, 1, plain), Row(prefix, 2, site2)]));
        var done = await R5Imports.CommitAsync(importer.Client, R5Imports.Id(batch), skip: true);

        Assert.Equal(1, R5Imports.Count(done, "created"));
        var bad = (await R5Imports.RowsAsync(importer.Client, R5Imports.Id(batch))).Single(r => (string)r["outcome"]! is "error" or "skipped");
        Assert.Equal(3, (int)bad["rowNumber"]!);
        Assert.Equal(1L, await LegacyAsync(fx, x.Org, prefix));
    }

    [Fact] // WOM-44-AC3: organization B naming A's asset code gets a row error (not found); nothing ever attaches to A's asset
    public async Task WOM44_AC3_GivenOtherOrgAssetCode_WhenImported_ThenRowErrorAndNothingAttached()
    {
        var (x, _, _) = await SetupImportAsync("r7a-imp-iso");
        var b = await SetupAsync(fx, "r7a-imp-iso-b");
        var prefix = "B" + Stamp().ToUpperInvariant();
        // R7a disclosed QA edit: short codes are per organization (B has its own asset with A's early codes), so the row names a code that
        // exists only in A - assets are added in A until its newest code is absent from B (codes are server-minted and immutable)
        var (onlyInA, onlyInACode) = await CodeOnlyInAAsync(x, b);

        var batch = await R5Imports.StageAsync(b.Admin, ImportKind, ImportCsv([Row(prefix, 1, onlyInACode)]));
        var done = await R5Imports.CommitAsync(b.Admin, R5Imports.Id(batch), skip: true);

        Assert.Equal(0, R5Imports.Count(done, "created"));
        Assert.Equal(0L, await LegacyAsync(fx, b.Org, prefix));
        Assert.Equal(0L, await LegacyAsync(fx, x.Org, prefix));
        Assert.Equal(1, (await R5Imports.RowsAsync(b.Admin, R5Imports.Id(batch))).Count(r => (string)r["outcome"]! is "error" or "skipped"));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_asset l JOIN app.work_order w ON w.id = l.work_order_id WHERE l.asset_id = @a AND w.imported",
            ("a", onlyInA)));
    }

    /// <summary>An asset of A whose short code no asset of B has (superuser check across both organizations; at most 50 tries).</summary>
    private async Task<(Guid Asset, string Code)> CodeOnlyInAAsync(Ctx a, Ctx b)
    {
        for (var i = 0; i < 50; i++)
        {
            var asset = await R4Assets.CreateAssetAsync(a.Admin, R4Assets.NewAsset(a.S.PumpClass, a.S.Room1, "Only in A " + i, Tag("OA")));
            var code = await ShortCodeAsync(a.Admin, asset);
            await using var c = await fx.OpenAsync(DbRole.Super);
            if (await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.asset WHERE org_id = @b AND short_code = @s", ("b", b.Org), ("s", code)) == 0) return (asset, code);
        }

        throw new InvalidOperationException("no short code unique to organization A after 50 assets");
    }

    // ============================================================================ AC4 repeat import and edit

    [Fact] // WOM-44-AC4: the same file twice - the second is warned about duplicates by legacy_number, they are skipped and listed, nothing created twice; no undo (records are never deleted)
    public async Task WOM44_AC4_GivenSameFileTwice_WhenSecondImported_ThenDuplicatesWarnedSkippedAndNoUndo()
    {
        var (x, plain, _) = await SetupImportAsync("r7a-imp-ac4");
        var prefix = "R" + Stamp().ToUpperInvariant();
        var csv = ImportCsv(Enumerable.Range(1, 3).Select(i => Row(prefix, i, plain)));
        var first = await R5Imports.StageAsync(x.Admin, ImportKind, csv, "first.csv");
        await R5Imports.CommitAsync(x.Admin, R5Imports.Id(first));

        var second = await R5Imports.StageAsync(x.Admin, ImportKind, csv, "second.csv");
        Assert.NotEmpty(second["warnings"]!.AsArray());
        var done = await R5Imports.CommitAsync(x.Admin, R5Imports.Id(second), skip: true);
        Assert.Equal(0, R5Imports.Count(done, "created"));
        Assert.Equal(3L, await LegacyAsync(fx, x.Org, prefix));
        var rows = await R5Imports.RowsAsync(x.Admin, R5Imports.Id(second));
        Assert.Equal(3, rows.Count(r => (string)r["outcome"]! is "error" or "skipped" or "unchanged"));

        // spec 7.11 "a committed batch cannot be undone (records are never deleted)"
        var check = await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/imports/{R5Imports.Id(first)}/undo-check"));
        Assert.False((bool)check["canUndo"]!);
        var undo = await x.Admin.PostAsync($"/api/v1/imports/{R5Imports.Id(first)}/undo",
            new { reason = "Wrong file", rowVersion = (int)(await R5Imports.DetailAsync(x.Admin, R5Imports.Id(first)))["rowVersion"]! });
        Assert.True((int)undo.StatusCode is 409 or 422, $"undo refused: {(int)undo.StatusCode}");
        Assert.Equal(3L, await LegacyAsync(fx, x.Org, prefix));
    }

    // ============================================================================ AC5 formula text

    [Fact] // WOM-44-AC5: formula text is stored as written (plain text) and neutralised in the error file handed back
    public async Task WOM44_AC5_GivenFormulaText_WhenImported_ThenStoredPlainAndNeutralisedInErrorFile()
    {
        var (x, plain, _) = await SetupImportAsync("r7a-imp-ac5");
        var prefix = "F" + Stamp().ToUpperInvariant();
        var ok = Row(prefix, 1, plain, title: $"=1+1 {prefix}", description: "=HYPERLINK(\"http://x.invalid\")");
        var bad = Row(prefix, 2, "NO-SUCH-ASSET", title: $"@cmd {prefix}");

        var batch = await R5Imports.StageAsync(x.Admin, ImportKind, ImportCsv([ok, bad]));
        await R5Imports.CommitAsync(x.Admin, R5Imports.Id(batch), skip: true);

        var wo = await LegacyIdAsync(fx, x.Org, $"{prefix}-001");
        Assert.Equal($"=1+1 {prefix}", await OrderColumnAsync(fx, x.Org, wo, "title"));
        Assert.Equal("=HYPERLINK(\"http://x.invalid\")", await OrderColumnAsync(fx, x.Org, wo, "description"));

        var errorFile = Encoding.UTF8.GetString(await (await x.Admin.GetAsync($"/api/v1/imports/{R5Imports.Id(batch)}/error-file")).Content.ReadAsByteArrayAsync());
        Assert.Contains($"'@cmd {prefix}", errorFile, StringComparison.Ordinal);

        // and a later export of the imported order neutralises it too (WOM-44-AC5 "or a later export")
        var sheet = await SheetAsync(await ExportAsync(x.Admin, ("q", prefix), ("imported", true)), "export of imported");
        Assert.Contains(sheet.Rows, r => r.Contains($"'=1+1 {prefix}"));
    }

    [Fact] // checklist floor: no session 401; a file with a missing required column is refused at staging, nothing created
    public async Task WOM44_GivenNoSessionOrMissingColumn_WhenUploaded_Then401OrRefused()
    {
        var (x, plain, _) = await SetupImportAsync("r7a-imp-neg");
        Assert.Equal(HttpStatusCode.Unauthorized, (await UploadAsync(new ApiClient(fx.Api), ImportCsv([Row("N", 1, plain)]))).StatusCode);
        var res = await UploadAsync(x.Admin, "legacy_number,title\nN-1,No assets column\n");
        Assert.True((int)res.StatusCode is 400 or 422, $"missing columns refused: {(int)res.StatusCode} {await BodyAsync(res)}");
    }
}
