using System.Net;
using System.Text;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using static Wrenchwell.Tests.Integration.Run7.R3Onb;
using PmCsv = Wrenchwell.Tests.Integration.Run4.R4Pm.Csv;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R3, ONB-R7-7 one refusal shape for size limits, PM import limits and the PM error file, red first. Gate 3 / RB-17: 422 with code
/// import_file_too_large | import_too_large | export_too_large, a plain detail with the numbers, extensions rowCount|bytes and
/// maxRows|maxBytes, plus errors.file for browsers (R3Onb.SizeRefusalAsync). PM error file: GET /scheduling/pm/import/{batchId}/error-file
/// (scheduling.create, the file's own headers plus row_number and error, BOM, CRLF, neutralised). The tenant limit import_rows
/// (platform.tenant_limit) is the "limit.import_rows" of the entry. NOTE for the Developer: the existing ImportTests
/// AST08_GivenRowLimit_WhenFileHasMoreRows_Then429 pins 429 for the same tenant limit; AC1 asks 422 import_too_large (surfaced in the report,
/// not edited here). Synthetic data only.
/// </summary>
public sealed class R3LimitShapeTests(TestDatabase fx)
{
    private const string PmImport = ApiV1 + "/scheduling/pm/import";

    private Task SetLimitAsync(Guid org, string kind, decimal value, string unit) =>
        fx.SuperExecAsync("""
            INSERT INTO platform.tenant_limit (org_id, id, limit_kind, limit_value, unit, effective_from, created_by, updated_by)
            VALUES (@o, uuidv7(), @k, @v, @u, current_date - 1, @o, @o)
            """, ("o", org), ("k", kind), ("v", value), ("u", unit));

    private static Task<HttpResponseMessage> PmPreviewAsync(ApiClient c, string csv, string fileName = "pm-r3.csv") => R4Pm.PreviewAsync(c, csv, fileName);

    private Task<long> PmBatchesAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.pm_import_batch");

    private Task<long> ImportBatchesAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.import_batch");

    private static string PmRows(int n) => "number,name\n" + string.Concat(Enumerable.Range(1, n).Select(i => $",QA bulk PM {i}\n"));

    // ================================================================================================ AC1

    [Fact] // ONB-R7-7-AC1 (red): a file over file.max_bytes (seed 26214400 bytes; the entry's 6 MB is an example) answers 422 import_file_too_large with bytes and maxBytes and errors.file; nothing stored or audited
    public async Task ONB_R7_7_AC1_GivenFileOverMaxBytes_WhenUploaded_Then422ImportFileTooLarge()
    {
        var (o, admin) = await OrgAsync(fx, "r3ls-bytes");
        var content = new byte[26214400 + 1];
        Encoding.ASCII.GetBytes("external_key,name\n").CopyTo(content, 0);
        Array.Fill(content, (byte)'a', 18, content.Length - 18);
        var before = await ImportBatchesAsync(o.Org.OrgId);
        var seq = await SeqAsync(fx, o.Org.OrgId);

        await SizeRefusalAsync(await R5Imports.UploadBytesAsync(admin, "asset_classes", content), "import_file_too_large", "file over file.max_bytes (25 MB seed)", count: content.Length, bytes: true);

        Assert.Equal(before, await ImportBatchesAsync(o.Org.OrgId));
        Assert.Equal(seq, await SeqAsync(fx, o.Org.OrgId));
    }

    [Fact] // ONB-R7-7-AC1 (red): a framework file over the tenant import_rows limit answers 422 import_too_large with rowCount and maxRows and errors.file (today: 429)
    public async Task ONB_R7_7_AC1_GivenFrameworkFileOverTenantRows_WhenUploaded_Then422ImportTooLarge()
    {
        var (o, admin) = await OrgAsync(fx, "r3ls-rows");
        await SetLimitAsync(o.Org.OrgId, "import_rows", 5, "rows");
        var csv = Csv("external_key,name", [.. Enumerable.Range(1, 6).Select(i => $"LS-{i}-{Hex(4)},Limit class {i} {Hex(4)}")]);
        var before = await ImportBatchesAsync(o.Org.OrgId);

        await SizeRefusalAsync(await R5Imports.UploadAsync(admin, "asset_classes", csv), "import_too_large", "framework file over import_rows", 6, 5);

        Assert.Equal(before, await ImportBatchesAsync(o.Org.OrgId));
    }

    [Fact] // ONB-R7-7-AC1 (red): a parts file over 5000 rows answers 422 import_too_large with rowCount, maxRows and errors.file (today: code and detail but no extensions, no errors.file)
    public async Task ONB_R7_7_AC1_GivenPartsFileOver5000_WhenUploaded_Then422WithOneShape()
    {
        var (o, admin) = await OrgAsync(fx, "r3ls-parts");
        var template = Lines(await BodyAsync(await admin.GetAsync($"{ImportsPath}/templates/parts/csv")));
        var header = Cells(template[0]);
        var example = Cells(template[1]);
        var number = Array.IndexOf(header, "part_number");
        var rows = Enumerable.Range(1, 5001).Select(i =>
        {
            var r = (string[])example.Clone();
            if (number >= 0) r[number] = $"LS-{i:D5}";
            return string.Join(",", r.Select(c => c.Contains(',', StringComparison.Ordinal) ? "\"" + c + "\"" : c));
        }).ToArray();

        await SizeRefusalAsync(await R5Imports.UploadAsync(admin, "parts", Csv(template[0], rows)), "import_too_large", "5001-row parts file", 5001, 5000);
    }

    [Fact] // ONB-R7-7-AC1 (red): a PM file over import_max_rows answers 422 import_too_large with rowCount, maxRows and errors.file (today: a ValidationException on file without code); no pm_import_batch row
    public async Task ONB_R7_7_AC1_GivenPmFileOverImportMaxRows_WhenPreviewed_Then422ImportTooLarge()
    {
        var (o, admin) = await OrgAsync(fx, "r3ls-pmmax");
        var max = await R4Pm.RuleIntAsync(fx, o.Org.OrgId, PmRuleKeys.ImportMaxRows);
        var before = await PmBatchesAsync(o.Org.OrgId);

        await SizeRefusalAsync(await PmPreviewAsync(admin, PmRows(max + 1)), "import_too_large", "PM file over import_max_rows", max + 1, max);

        Assert.Equal(before, await PmBatchesAsync(o.Org.OrgId));
    }

    [Fact] // ONB-R7-7-AC1 (red): a report export over max_rows answers 422 export_too_large with rowCount, maxRows AND errors.file (today: no errors.file)
    public async Task ONB_R7_7_AC1_GivenReportExportOverCap_WhenExported_Then422WithErrorsFile()
    {
        var c = await Rpt.CtxAsync(fx, "r7r3-ls-export");
        await Inv.StockedAsync(fx, c.I, c.SiteA, 2m);
        await Inv.StockedAsync(fx, c.I, c.SiteA, 3m);
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock R3 limit " + Hex(6), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", 1), ("queue_rows", 10000));

        await SizeRefusalAsync(await c.Admin.GetAsync($"{R3Fix.Saved}/{report}/export"), "export_too_large", "report export over the cap", max: 1);
    }

    // ================================================================================================ AC3

    [Fact] // ONB-R7-7-AC3 (red): the PM import takes the tenant import_rows limit: 100, a file of 150 rows answers 422 import_too_large (rowCount 150, maxRows 100); no pm_import_batch row
    public async Task ONB_R7_7_AC3_GivenTenantRowLimit_WhenPmPreviewed_Then422ImportTooLarge()
    {
        var (o, admin) = await OrgAsync(fx, "r3ls-pmrows");
        await SetLimitAsync(o.Org.OrgId, "import_rows", 100, "rows");
        var before = await PmBatchesAsync(o.Org.OrgId);

        await SizeRefusalAsync(await PmPreviewAsync(admin, PmRows(150)), "import_too_large", "PM file over import_rows", 150, 100);

        Assert.Equal(before, await PmBatchesAsync(o.Org.OrgId));
    }

    [Fact] // ONB-R7-7-AC3 (red): a tenant whose file storage is full: the PM preview gets the existing storage-limit refusal (the same status the framework upload gets) and no pm_import_batch row
    public async Task ONB_R7_7_AC3_GivenStorageFull_WhenPmPreviewed_ThenStorageRefusalAndNoBatch()
    {
        var (o, admin) = await OrgAsync(fx, "r3ls-pmstore");
        await SetLimitAsync(o.Org.OrgId, "file_storage_bytes", 0, "bytes");
        var framework = await R5Imports.UploadAsync(admin, "asset_classes", Csv("external_key,name", $"ST-1,Storage class {Hex(4)}"));
        Assert.False(framework.IsSuccessStatusCode, "the framework upload is refused by the storage limit (control)");
        var before = await PmBatchesAsync(o.Org.OrgId);

        var pm = await PmPreviewAsync(admin, PmRows(2));

        Assert.Equal(framework.StatusCode, pm.StatusCode);
        Assert.Equal(before, await PmBatchesAsync(o.Org.OrgId));
    }

    // ================================================================================================ AC4 / AC5

    private sealed record PmFx(R2Pm.Ctx C, Guid Batch, string[] Header, string Bad);

    private async Task<PmFx> PmErrorBatchAsync(string key)
    {
        var c = await R3Pm.CtxAsync(fx, key);
        var source = "QAR3" + Hex(8);
        await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: source, targets: [R2Pm.AssetTarget(await R3Pm.NewAssetAsync(c), c.Site)]));
        var exported = PmCsv.Parse(await R4Pm.ExportOkAsync(c.Admin, q: source));
        var header = exported[0];
        var row = exported.Skip(1).Single(r => r.Length > 1);
        var name = PmCsv.Col(header, R4Pm.ColName);
        var tag = PmCsv.Col(header, R4Pm.ColAssetTag);
        var interval = PmCsv.Col(header, R4Pm.ColInterval);
        string[] New(string n, Action<string[]>? change = null)
        {
            var copy = (string[])row.Clone();
            copy[PmCsv.Col(header, R4Pm.ColNumber)] = string.Empty;
            copy[name] = n;
            change?.Invoke(copy);
            return copy;
        }

        var bad = "=BAD " + source;
        var csv = PmCsv.Write([
            header,
            New(source + " ok 1"), New(source + " ok 2"),
            New(bad, r => r[tag] = "NO-SUCH-TAG-QA"),
            New(source + " ok 3"),
            New(source + " bad interval", r => r[interval] = "-3"),
            New(source + " ok 4"),
        ]);
        var report = await R4Pm.PreviewOkAsync(c.Admin, csv);
        return new PmFx(c, R4Pm.BatchId(report), header, bad);
    }

    [Fact] // ONB-R7-7-AC4 (red): a PM file of 6 rows with 2 bad rows (one named "=..."): the error file holds the original headers plus row_number and error, exactly the 2 failed rows, BOM and CRLF, every cell neutralised; a second download returns the same bytes
    public async Task ONB_R7_7_AC4_GivenPmPreviewWithTwoBadRows_WhenErrorFileDownloaded_ThenFailedRowsOnly()
    {
        var f = await PmErrorBatchAsync("r7r3-pm-errfile");
        var res = await f.C.Admin.GetAsync($"{PmImport}/{f.Batch}/error-file");
        var bytes = await res.Content.ReadAsByteArrayAsync();
        var text = Encoding.UTF8.GetString(bytes).TrimStart('﻿');
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"PM error file: {(int)res.StatusCode} {text}");
        Assert.True(HasBom(bytes), "UTF-8 with BOM");
        Assert.Contains("\r\n", text, StringComparison.Ordinal);
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(string.Join(",", f.Header) + ",row_number,error", lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.Contains("'" + f.Bad, text, StringComparison.Ordinal);
        Assert.DoesNotContain(" ok 1", text, StringComparison.Ordinal);

        var again = await (await f.C.Admin.GetAsync($"{PmImport}/{f.Batch}/error-file")).Content.ReadAsByteArrayAsync();
        Assert.True(again.AsSpan().SequenceEqual(bytes), "a second download returns the same bytes");
    }

    [Fact] // ONB-R7-7-AC5 (red): a scheduling.view-only user gets 403 on the PM error file and organization B gets 404
    public async Task ONB_R7_7_AC5_GivenViewerAndOtherOrganization_WhenErrorFileRequested_Then403And404()
    {
        var f = await PmErrorBatchAsync("r7r3-pm-erracc");
        var o = f.C.X.O;
        var viewer = await PersonAsync(fx, o, f.C.Admin, "r3pmview", [], "scheduling.view");
        var (_, adminB) = await OrgAsync(fx, "r3ls-pm-b");

        await StatusAsync(await viewer.Client.GetAsync($"{PmImport}/{f.Batch}/error-file"), HttpStatusCode.Forbidden, "scheduling.view only");
        await StatusAsync(await adminB.GetAsync($"{PmImport}/{f.Batch}/error-file"), HttpStatusCode.NotFound, "organization B");
    }

    [Fact] // NC1_ (negative control for AC5): the creator (A's administrator) downloads the same error file (200)
    public async Task NC1_ONB_R7_7_AC5_GivenCreator_WhenErrorFileRequested_Then200()
    {
        var f = await PmErrorBatchAsync("r7r3-pm-errnc1");
        await StatusAsync(await f.C.Admin.GetAsync($"{PmImport}/{f.Batch}/error-file"), HttpStatusCode.OK, "creator");
    }
}
