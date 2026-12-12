using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R7aQa;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R7a, WOM-38 CSV (AC2, AC3, AC4; spec 7.10), the WOM-40 custom columns in the CSV, and WRQ-12 AC4 (request list CSV; Requests
/// spec 13 and the new requests.export verb). Contract F124. Assumption H9 (R7aQa). One shared writer: every text cell starting with
/// = + - @ tab or CR is prefixed with a single quote; UTF-8 with BOM; the same filters and site scope as the list; cost columns only with
/// work_orders.view_costs; audited with the filter and the row count, never the rows.
/// </summary>
public sealed class ExportTests(TestDatabase fx)
{
    // ============================================================================ WOM-38-AC2 neutralisation and audit

    // R7a disclosed QA edit: the tab case is dropped here - create trims the title, so a leading tab never reaches the export; the tab and
    // carriage-return rule is proven on the shared writer by CsvNeutraliseTests (unit)
    [Fact] // WOM-38-AC2: titles starting = + - @ are neutralised, other cells unchanged; BOM; one exported event with the filter and the row count, no row content
    public async Task WOM38_AC2_GivenFormulaTitles_WhenExported_ThenNeutralisedAndAuditedWithFilterAndCount()
    {
        var x = await SetupAsync(fx, "r7a-csv-ac2");
        var tag = "CSV" + Stamp();
        var titles = new[] { $"=1+1 {tag}", $"+SUM(A1) {tag}", $"-2+3 {tag}", $"@cmd {tag}", $"Plain title {tag}" };
        foreach (var t in titles) await CreateOkAsync(x.Admin, NewWo(x, title: t, type: x.TypeRoutinePm));
        var before = await OrgAuditAsync(fx, x.Org, Exported);

        var res = await ExportAsync(x.Admin, ("q", tag), ("sort", "number"), ("dir", "asc"));
        var sheet = await SheetAsync(res, "export");

        Assert.True(HasBom(sheet.Bytes), "UTF-8 with a byte-order mark");
        Assert.Contains("attachment", res.Content.Headers.ContentDisposition?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".csv", res.Content.Headers.ContentDisposition?.FileNameStar ?? res.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? string.Empty, StringComparison.Ordinal);
        foreach (var h in new[] { "Number", "Title", "Status", "Priority", "Due" }) Assert.True(sheet.Col(h) >= 0, $"column {h}: {string.Join(",", sheet.Header)}");
        var title = sheet.Col("Title");
        var cells = sheet.Rows.Select(r => r[title]).ToList();
        Assert.Equal(5, cells.Count);
        Assert.Contains($"'=1+1 {tag}", cells);
        Assert.Contains($"'+SUM(A1) {tag}", cells);
        Assert.Contains($"'-2+3 {tag}", cells);
        Assert.Contains($"'@cmd {tag}", cells);
        Assert.Contains($"Plain title {tag}", cells); // other cells unchanged
        Assert.All(sheet.Rows, r => Assert.StartsWith("WO-", r[sheet.Col("Number")], StringComparison.Ordinal));

        Assert.Equal(before + 1, await OrgAuditAsync(fx, x.Org, Exported));
        var audit = await LastOrgAuditTextAsync(fx, x.Org, Exported);
        Assert.Contains(tag, audit, StringComparison.Ordinal); // the filter
        Assert.Matches(@"\b5\b", audit); // the row count
        Assert.DoesNotContain("SUM(A1)", audit, StringComparison.Ordinal); // never the rows
        Assert.DoesNotContain("Plain title", audit, StringComparison.Ordinal);
    }

    [Fact] // F124 / spec 7.10: the export applies the list filters (status) exactly as the list does
    public async Task WOM38_GivenFilters_WhenExported_ThenSameRowsAsTheList()
    {
        var x = await SetupAsync(fx, "r7a-csv-filter");
        var tag = "CSF" + Stamp();
        await OrderInAsync(fx, x, "approved", NewWo(x, title: $"{tag} approved", type: x.TypeRoutinePm));
        await OrderInAsync(fx, x, "draft", NewWo(x, title: $"{tag} draft", type: x.TypeRoutinePm));

        var listed = Items(await ListOkAsync(x.Admin, ("q", tag), ("status", "approved"))).Select(i => (string)i["number"]!).ToList();
        var sheet = await SheetAsync(await ExportAsync(x.Admin, ("q", tag), ("status", "approved")), "filtered export");
        Assert.Equal(listed, sheet.Rows.Select(r => r[sheet.Col("Number")]).ToList());
        Assert.Single(listed);
    }

    [Fact] // WOM-40 (R7 part) / spec 7.10 "custom fields included": a requested custom column is in the CSV under its label, its text neutralised
    public async Task WOM40_GivenCustomColumn_WhenExported_ThenColumnWithLabelAndNeutralisedValue()
    {
        var x = await SetupAsync(fx, "r7a-csv-cf");
        var tag = "CCF" + Stamp();
        var (field, label) = await Rb.CreateWoFieldAsync(x.Admin, "Contractor", "text");
        var body = Rb.WoWithValues(x, x.TypeRoutinePm, CustomValues((field, "@Acme Lifts")));
        body["title"] = $"{tag} custom";
        await CreateOkAsync(x.Admin, body);

        var sheet = await SheetAsync(await ExportAsync(x.Admin, ("q", tag), ("columns", field.ToString())), "export with custom column");
        var col = sheet.Col(label);
        Assert.True(col >= 0, $"custom column {label}: {string.Join(",", sheet.Header)}");
        Assert.Equal("'@Acme Lifts", sheet.Rows.Single()[col]);
    }

    // ============================================================================ WOM-38-AC3 permission and scope

    [Fact] // WOM-38-AC3: without work_orders.export (Technician) -> 403 and nothing audited; a site-limited exporter gets only their sites; organization B gets none of A's rows
    public async Task WOM38_AC3_GivenNoExportSiteLimitedAndOtherOrg_WhenExported_Then403OwnSitesOnlyAndNothingOfA()
    {
        var x = await SetupAsync(fx, "r7a-csv-ac3");
        var b = await SetupAsync(fx, "r7a-csv-ac3-b");
        var tag = "CSS" + Stamp();
        await CreateOkAsync(x.Admin, NewWo(x, title: $"{tag} site one", type: x.TypeRoutinePm));
        await CreateOkAsync(x.Admin, NewWo(x, title: $"{tag} site two", type: x.TypeRoutinePm, location: x.S.Site2Room, assets: [x.Site2Asset]));
        var audits = await OrgAuditAsync(fx, x.Org, Exported);

        var tec = await R3bQa.UserAsync(fx, x, "TEC", "r7acsvt");
        var refused = await ExportAsync(tec.Client, ("q", tag));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(audits, await OrgAuditAsync(fx, x.Org, Exported));

        var limited = await R3bQa.UserAsync(fx, x, "PLN", "r7acsvl", x.O.Org.SiteId); // Planner holds export (spec 8)
        var mine = await SheetAsync(await ExportAsync(limited.Client, ("q", tag)), "site-limited export");
        Assert.Single(mine.Rows);
        Assert.Contains("site one", mine.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("site two", mine.Text, StringComparison.Ordinal);
        var named = await SheetAsync(await ExportAsync(limited.Client, ("q", tag), ("siteId", x.S.Site2)), "site-limited export naming site 2");
        Assert.Empty(named.Rows);

        var fromB = await SheetAsync(await ExportAsync(b.Admin, ("q", tag)), "organization B export");
        Assert.Empty(fromB.Rows);
        Assert.DoesNotContain(tag, fromB.Text, StringComparison.Ordinal);
    }

    [Fact] // checklist floor: no session 401; a malformed filter 400/422 (the list's own rules)
    public async Task WOM38_GivenNoSessionOrBadSort_WhenExported_Then401Or422()
    {
        var x = await SetupAsync(fx, "r7a-csv-neg");
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync($"{Export}?q=x")).StatusCode);
        await FieldErrorAsync(await ExportAsync(x.Admin, ("sort", "nope")), "sort", "export with an unknown sort");
    }

    // ============================================================================ WOM-38-AC4 cost columns follow view_costs

    [Fact] // WOM-38-AC4: the administrator (view_costs) gets the cost column; a role with view and export but no view_costs does not (CSV as the screen)
    public async Task WOM38_AC4_GivenWithAndWithoutViewCosts_WhenExported_ThenCostColumnOnlyWithViewCosts()
    {
        var x = await SetupAsync(fx, "r7a-csv-ac4");
        var tag = "CSC" + Stamp();
        await CreateOkAsync(x.Admin, NewWo(x, title: $"{tag} costed", type: x.TypeRoutinePm, estimatedCost: 1234.5m));

        var withCosts = await SheetAsync(await ExportAsync(x.Admin, ("q", tag)), "export with view_costs");
        Assert.True(withCosts.Col("cost") >= 0, $"a cost column for view_costs: {string.Join(",", withCosts.Header)}");
        Assert.Contains("1234.5", withCosts.Text, StringComparison.Ordinal);

        var noCosts = await PermUserAsync(fx, x, "r7anocost", ["work_orders.view", "work_orders.export"]);
        var without = await SheetAsync(await ExportAsync(noCosts.Client, ("q", tag)), "export without view_costs");
        Assert.True(without.Col("cost") < 0, $"no cost column without view_costs: {string.Join(",", without.Header)}");
        Assert.DoesNotContain("1234.5", without.Text, StringComparison.Ordinal);
        Assert.Single(without.Rows);
    }

    // ============================================================================ WRQ-12-AC4 request list export

    [Fact] // WRQ-12-AC4: a description beginning =cmd|' /C calc'!A0 is neutralised in the request list CSV, and the export is audited with filter and count
    public async Task WRQ12_AC4_GivenFormulaDescription_WhenRequestListExported_ThenNeutralisedAndAudited()
    {
        var r = await RqQa.SetupAsync(fx, "r7a-rq-csv");
        var tag = "RQ" + Stamp();
        var payload = "=cmd|' /C calc'!A0 " + tag;
        await RqQa.StaffCreateOkAsync(r.Admin, RqQa.StaffRequest(r, description: payload));
        await RqQa.StaffCreateOkAsync(r.Admin, RqQa.StaffRequest(r, description: "Dripping tap " + tag));
        var before = await OrgAuditAsync(fx, r.Org, RequestExported);

        var sheet = await SheetAsync(await RequestExportAsync(r.Admin, ("q", tag)), "request export");

        Assert.True(HasBom(sheet.Bytes));
        Assert.Equal(2, sheet.Rows.Count);
        Assert.Contains(sheet.Rows, row => row.Contains("'" + payload));
        Assert.DoesNotContain(sheet.Rows, row => row.Contains(payload));
        Assert.Contains(sheet.Rows, row => row.Contains("Dripping tap " + tag));
        Assert.Equal(before + 1, await OrgAuditAsync(fx, r.Org, RequestExported));
        var audit = await LastOrgAuditTextAsync(fx, r.Org, RequestExported);
        Assert.Contains(tag, audit, StringComparison.Ordinal);
        Assert.Matches(@"\b2\b", audit);
        Assert.DoesNotContain("calc", audit, StringComparison.Ordinal);
    }

    [Theory] // Requests spec 13 / F124 RS: requests.export for Administrator, Supervisor/Approver and Auditor only; others 403 and nothing audited
    [InlineData("ADM", true)]
    [InlineData("SUP", true)]
    [InlineData("AUD", true)]
    [InlineData("PLN", false)]
    [InlineData("TEC", false)]
    [InlineData("REQ", false)]
    [InlineData("OPR", false)]
    public async Task WRQ12_AC4_GivenRole_WhenRequestListExported_ThenOnlyExportHoldersMay(string role, bool allowed)
    {
        var r = await RqQa.SetupAsync(fx, "r7a-rq-roles");
        var u = await R3bQa.UserAsync(fx, r.W, role, "r7arq" + role.ToLowerInvariant());
        var before = await OrgAuditAsync(fx, r.Org, RequestExported);

        var res = await RequestExportAsync(u.Client, ("q", "nothing-" + Stamp()));

        if (allowed)
        {
            await SheetAsync(res, $"{role} request export");
            Assert.Equal(before + 1, await OrgAuditAsync(fx, r.Org, RequestExported));
        }
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
            Assert.Equal(before, await OrgAuditAsync(fx, r.Org, RequestExported));
        }
    }

    [Fact] // WRQ-12-AC4 scope: organization B's export holds none of A's requests; a site-limited Supervisor only their sites; no session 401
    public async Task WRQ12_AC4_GivenOtherOrgAndSiteLimited_WhenRequestListExported_ThenOwnScopeOnly()
    {
        var r = await RqQa.SetupAsync(fx, "r7a-rq-scope");
        var b = await RqQa.SetupAsync(fx, "r7a-rq-scope-b");
        var tag = "RQS" + Stamp();
        await RqQa.StaffCreateOkAsync(r.Admin, RqQa.StaffRequest(r, description: $"Site one {tag}"));
        await RqQa.StaffCreateOkAsync(r.Admin, RqQa.StaffRequest(r, site: r.S.Site2, location: r.S.Site2Room, description: $"Site two {tag}"));

        Assert.Empty((await SheetAsync(await RequestExportAsync(b.Admin, ("q", tag)), "B export")).Rows);
        var sup = await R3bQa.UserAsync(fx, r.W, "SUP", "r7arqsl", r.Site);
        var mine = await SheetAsync(await RequestExportAsync(sup.Client, ("q", tag)), "site-limited request export");
        Assert.Single(mine.Rows);
        Assert.DoesNotContain("Site two", mine.Text, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync($"{RequestExport}?q=x")).StatusCode);
    }
}
