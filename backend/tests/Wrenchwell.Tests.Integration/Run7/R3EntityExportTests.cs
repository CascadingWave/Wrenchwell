using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run6;
using static Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R3, ONB-R7-6 CSV export of assets, locations and asset classes on the export pipeline, red first. Gate 3: assets.export /
/// locations.export / asset_classes.export at the site; ExportPlan (count, cap max_rows of rule set "exports" before the first byte, one
/// event, stream); NO cost or price column at all (the assets template's purchase_cost and replacement_value are left out, so the export
/// header is the template header minus those); rows only at the caller's export sites. Seams: GET /assets/export.csv, /locations/export.csv,
/// /asset-classes/export.csv with siteId and includeRetired; events assets.export.created, locations.export.created,
/// catalog.assetclass.export_created with costs false. The 2 000-asset fixture is scaled down (3 + 3 assets, cap 2 then 50 000): the rule is
/// the same. Synthetic data only.
/// </summary>
public sealed class R3EntityExportTests(TestDatabase fx)
{
    private const string AssetsPath = ApiV1 + "/assets/export.csv";
    private const string LocationsPath = ApiV1 + "/locations/export.csv";
    private const string ClassesPath = ApiV1 + "/asset-classes/export.csv";
    private const string AssetsEvent = "assets.export.created";
    private const string LocationsEvent = "locations.export.created";
    private const string ClassesEvent = "catalog.assetclass.export_created";

    private static readonly string[] CostWords = ["cost", "price", "value"];

    private sealed record Fx(ApprovalOrg O, ApiClient Admin, R4Assets.Structure S, Guid[] AtA, Guid[] AtB);

    private async Task<Fx> SetupAsync(string key)
    {
        var (o, admin) = await OrgAsync(fx, key);
        var s = await fx.StructureAsync(o, " " + Hex(4).ToUpperInvariant());
        var atA = new Guid[3];
        var atB = new Guid[3];
        for (var i = 0; i < 3; i++)
        {
            atA[i] = await fx.AssetAsync(o.Org.OrgId, s.PumpClass, s.Room1, $"EXA-{i}-{Hex(4)}");
            atB[i] = await fx.AssetAsync(o.Org.OrgId, s.PumpClass, s.Site2Room, $"EXB-{i}-{Hex(4)}");
        }

        return new Fx(o, admin, s, atA, atB);
    }

    private Task<string> TagAsync(Guid org, Guid asset) => fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT tag FROM app.asset WHERE id = @i", ("i", asset)));

    private static async Task<string[]> TemplateHeaderAsync(ApiClient c, string kind) => Cells(Lines(await BodyAsync(await c.GetAsync($"{ImportsPath}/templates/{kind}/csv")))[0]);

    // ================================================================================================ AC1

    [Fact] // ONB-R7-6-AC1 (red): a Site A exporter: with the cap at 2 the export answers 422 export_too_large (rowCount 3, maxRows 2) before any byte and writes no event; at 50 000 it streams only Site A rows in the template's columns (no cost column), BOM and CRLF, and writes exactly one assets.export.created (filter and count, no rows)
    public async Task ONB_R7_6_AC1_GivenCapThenRaised_WhenExported_ThenRefusedThenStreamedSiteAOnly()
    {
        var f = await SetupAsync("r3ex-ac1");
        var org = f.O.Org.OrgId;
        var exporter = await PersonAsync(fx, f.O, f.Admin, "r3exa", [f.O.Org.SiteId], "assets.view", "assets.export");
        await R3Fix.RulesAsync(fx, org, f.O.Admin2Id, f.O.Org.AdminId, "exports", ("max_rows", 2));
        var seq = await SeqAsync(fx, org);

        await R3Fix.TooLargeAsync(await exporter.Client.GetAsync(AssetsPath), 3, 2, "assets export over the cap");
        Assert.Equal(0L, await AuditSinceAsync(fx, org, AssetsEvent, seq));

        await R3Fix.RulesAsync(fx, org, f.O.Admin2Id, f.O.Org.AdminId, "exports", ("max_rows", 50000));
        var sheet = await R3Fix.StreamedCsvAsync(exporter.Client, AssetsPath);
        Assert.Equal(3, sheet.DataRows);
        foreach (var a in f.AtA) Assert.Contains(await TagAsync(org, a), sheet.Text, StringComparison.Ordinal);
        foreach (var b in f.AtB) Assert.DoesNotContain(await TagAsync(org, b), sheet.Text, StringComparison.Ordinal);
        Assert.Contains("\r\n", sheet.Text, StringComparison.Ordinal);

        var header = Cells(sheet.Header);
        var template = await TemplateHeaderAsync(f.Admin, "assets");
        Assert.Contains("external_key", header);
        Assert.All(header, h => Assert.Contains(h, template));
        Assert.Equal(template.Where(t => !CostWords.Any(w => t.Contains(w, StringComparison.OrdinalIgnoreCase))).ToArray(), header);

        var events = await PayloadsSinceAsync(fx, org, AssetsEvent, seq);
        var one = Assert.Single(events);
        Assert.Contains("3", one, StringComparison.Ordinal);
        foreach (var a in f.AtA) Assert.DoesNotContain(await TagAsync(org, a), one, StringComparison.Ordinal);
    }

    // ================================================================================================ AC2

    [Fact] // ONB-R7-6-AC2 (red): an asset named =HYPERLINK(...), a location named @cmd and a class description starting with a tab are each neutralised with one leading single quote; no file has a cost, price, purchase value or custom field column; the audit payloads carry costs false
    public async Task ONB_R7_6_AC2_GivenFormulaCells_WhenExported_ThenNeutralisedAndNoCostColumns()
    {
        var f = await SetupAsync("r3ex-ac2");
        var org = f.O.Org.OrgId;
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET name = '=HYPERLINK(\"http://x\")' WHERE org_id = @o AND id = @i", ("o", org), ("i", f.AtA[0]));
        await fx.LocationAsync(org, f.O.Org.SiteId, "@cmd " + Hex(4));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset_class SET description = E'\\tTabbed class' WHERE org_id = @o AND id = @i", ("o", org), ("i", f.S.MotorClass));
        var seq = await SeqAsync(fx, org);

        var assets = await R3Fix.StreamedCsvAsync(f.Admin, AssetsPath);
        var locations = await R3Fix.StreamedCsvAsync(f.Admin, LocationsPath);
        var classes = await R3Fix.StreamedCsvAsync(f.Admin, ClassesPath);

        Assert.Contains("'=HYPERLINK", assets.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("''=HYPERLINK", assets.Text, StringComparison.Ordinal);
        Assert.Contains("'@cmd", locations.Text, StringComparison.Ordinal);
        Assert.Contains("'\tTabbed class", classes.Text, StringComparison.Ordinal);
        foreach (var sheet in new[] { assets, locations, classes })
        {
            Assert.All(Cells(sheet.Header), h => Assert.False(CostWords.Any(w => h.Contains(w, StringComparison.OrdinalIgnoreCase)) || h.Contains("custom", StringComparison.OrdinalIgnoreCase),
                "no cost, price, value or custom field column: " + sheet.Header));
        }

        foreach (var ev in new[] { AssetsEvent, LocationsEvent, ClassesEvent })
        {
            var p = Assert.Single(await PayloadsSinceAsync(fx, org, ev, seq));
            Assert.Matches("\"costs\"\\s*:\\s*false", p);
        }
    }

    // ================================================================================================ AC3

    [Fact] // ONB-R7-6-AC3 (red): an export of imported assets and locations uploaded unchanged in update mode reports every row unchanged (no format error; a neutralised cell is restored by the import)
    public async Task ONB_R7_6_AC3_GivenExport_WhenReimportedInUpdateMode_ThenUnchanged()
    {
        var (o, admin) = await OrgAsync(fx, "r3ex-ac3");
        var org = o.Org.OrgId;
        var cls = "Pumps RT " + Hex(4);
        var suffix = "RT" + Hex(3).ToUpperInvariant();
        await fx.LocationsAsync(o, admin, suffix);
        await fx.ClassAsync(org, cls);
        var prefix = "RT" + Hex(4).ToUpperInvariant();
        await R5Imports.CommitAsync(admin, R5Imports.Id(await R5Imports.StageAsync(admin, "assets", R5Imports.AssetsCsv(prefix, cls, $"LOC-{suffix}-1", 4))));

        var assets = await R3Fix.StreamedCsvAsync(admin, AssetsPath);
        var back = R5Imports.Id(await R3.CreatedJsonAsync(await R5Imports.UploadBytesAsync(admin, "assets", assets.Bytes, "assets-export.csv")));
        await R5Imports.DryRunAsync(admin, back, mode: "update");
        var rows = await R5Imports.RowsAsync(admin, back);
        var ours = rows.Where(r => (S(r, "externalKey") ?? string.Empty).StartsWith(prefix, StringComparison.Ordinal)).ToList();
        Assert.Equal(4, ours.Count);
        Assert.All(ours, r => Assert.True(S(r, "outcome") == "unchanged", "re-imported asset row unchanged: " + r.ToJsonString()));

        var locations = await R3Fix.StreamedCsvAsync(admin, LocationsPath);
        var backL = R5Imports.Id(await R3.CreatedJsonAsync(await R5Imports.UploadBytesAsync(admin, "locations", locations.Bytes, "locations-export.csv")));
        await R5Imports.DryRunAsync(admin, backL, mode: "update");
        var lrows = (await R5Imports.RowsAsync(admin, backL)).Where(r => (S(r, "externalKey") ?? string.Empty).StartsWith($"LOC-{suffix}-", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, lrows.Count);
        Assert.All(lrows, r => Assert.True(S(r, "outcome") == "unchanged", "re-imported location row unchanged: " + r.ToJsonString()));
    }

    // ================================================================================================ AC4

    [Fact] // ONB-R7-6-AC4 (red): a Site A exporter asking for a Site B filter gets 404; assets.view without assets.export gets 403; a service account key without the export verb is refused; nothing audited on a refusal
    public async Task ONB_R7_6_AC4_GivenRefusedCallers_WhenExporting_Then404Or403AndNoEvent()
    {
        var f = await SetupAsync("r3ex-ac4");
        var org = f.O.Org.OrgId;
        var exporter = await PersonAsync(fx, f.O, f.Admin, "r3exa4", [f.O.Org.SiteId], "assets.view", "assets.export");
        var viewer = await PersonAsync(fx, f.O, f.Admin, "r3exv4", [], "assets.view");
        var (_, key, _) = await R4Fix.KeyAsync(f.Admin, f.O.Org.AdminId, "R3 asset reader", "assets.view");
        var seq = await SeqAsync(fx, org);

        await StatusAsync(await exporter.Client.GetAsync($"{AssetsPath}?siteId={f.S.Site2}"), HttpStatusCode.NotFound, "Site B filter");
        await StatusAsync(await viewer.Client.GetAsync(AssetsPath), HttpStatusCode.Forbidden, "view without export");
        using (var http = R6.Machine(fx, key))
        {
            var res = await http.GetAsync(AssetsPath);
            Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, $"key without the export verb: {(int)res.StatusCode}");
        }

        Assert.Equal(0L, await AuditSinceAsync(fx, org, AssetsEvent, seq));
    }

    [Fact] // NC2_ (negative control for AC4): the same Site A exporter with its own Site A filter gets 200 and one event
    public async Task NC2_ONB_R7_6_AC4_GivenOwnSiteFilter_WhenExporting_Then200()
    {
        var f = await SetupAsync("r3ex-nc2");
        var exporter = await PersonAsync(fx, f.O, f.Admin, "r3exa5", [f.O.Org.SiteId], "assets.view", "assets.export");
        var seq = await SeqAsync(fx, f.O.Org.OrgId);
        var sheet = await R3Fix.StreamedCsvAsync(exporter.Client, $"{AssetsPath}?siteId={f.O.Org.SiteId}");
        Assert.Equal(3, sheet.DataRows);
        Assert.Equal(1L, await AuditSinceAsync(fx, f.O.Org.OrgId, AssetsEvent, seq));
    }

    // ================================================================================================ AC7

    [Fact] // ONB-R7-6-AC7 (red): organization B exporting gets only B rows (no A tag), and A's site id as a filter is 404
    public async Task ONB_R7_6_AC7_GivenOtherOrganization_WhenExporting_ThenOwnRowsAndAFilter404()
    {
        var a = await SetupAsync("r3ex-ac7-a");
        var b = await SetupAsync("r3ex-ac7-b");
        var sheet = await R3Fix.StreamedCsvAsync(b.Admin, AssetsPath);
        Assert.Equal(6, sheet.DataRows);
        foreach (var id in a.AtA.Concat(a.AtB)) Assert.DoesNotContain(await TagAsync(a.O.Org.OrgId, id), sheet.Text, StringComparison.Ordinal);
        await StatusAsync(await b.Admin.GetAsync($"{AssetsPath}?siteId={a.O.Org.SiteId}"), HttpStatusCode.NotFound, "B filters by A's site");
        await StatusAsync(await b.Admin.GetAsync($"{LocationsPath}?siteId={a.O.Org.SiteId}"), HttpStatusCode.NotFound, "B filters locations by A's site");
    }

    [Fact] // NC1_ (negative control for AC7): A's export holds A's six tags
    public async Task NC1_ONB_R7_6_AC7_GivenOwnOrganization_WhenExporting_ThenOwnRows()
    {
        var a = await SetupAsync("r3ex-nc1");
        var sheet = await R3Fix.StreamedCsvAsync(a.Admin, AssetsPath);
        foreach (var id in a.AtA.Concat(a.AtB)) Assert.Contains(await TagAsync(a.O.Org.OrgId, id), sheet.Text, StringComparison.Ordinal);
    }
}
