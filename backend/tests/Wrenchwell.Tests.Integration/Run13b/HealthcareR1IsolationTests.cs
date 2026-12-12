using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R1 tenant isolation (HCF-09-AC4, HCF-10-AC5, HCF-11-AC5, HCF-12-AC5, HCF-13-AC5, HCF-17-AC5, HCF-18-AC6): a Bravo caller reading or
/// writing an Alpha Healthcare id answers the 404 of an unknown id (same body, traceId removed); the four Healthcare reports return only the
/// caller's rows; a site the caller cannot see yields no rows and leaks no site name. Every negative has its positive control (NC1_ the
/// Alpha owner served, NC2_ Bravo served on its own data) so a route that answers 404 to everyone cannot pass.
/// </summary>
public sealed class HealthcareR1IsolationTests(TestDatabase fx)
{
    private static Dictionary<string, object?> EditionBody(W w, Guid doc) =>
        Body(Edition, w.Plant1, "Edition NFPA 101", EditionFields(w.Plant1, "nfpa_101", "2012", doc, Dy(1, 1)));

    private static Dictionary<string, object?> WaiverBody(W w, Guid doc) => Body(Waiver, w.Plant1, "CMS waiver", WaiverFields(w.Plant1, doc, Dy(12, 1)));

    private async Task<(W A, W B)> WorldsAsync(string key) => (await WorldAsync(fx, key), await BravoWorldAsync(fx, key));

    [Fact] // HCF-09-AC4 / HCF-10-AC5: Bravo reading an Alpha edition and an Alpha waiver gets the unknown-id 404; Lena (Plant 2 only) reading Plant 1's editions report gets no rows and no Plant 1 name
    public async Task HCF09_AC4_HCF10_AC5_GivenOtherOrgAndOtherSite_WhenReading_Then404AndEmpty()
    {
        var (a, b) = await WorldsAsync("iso1");
        var doc = await DocumentAsync(fx, a, "Life safety edition memo");
        var edition = await RecordAsync(a.Ines, EditionBody(a, doc), "Alpha edition");
        var waiver = await RecordAsync(a.Ines, WaiverBody(a, doc), "Alpha waiver");
        var unknown = await R2Pack.UnknownRecordBodyAsync(b.Dana);
        Assert.Equal(unknown, await NotFoundAsync(await b.Dana.GetAsync($"{PackRecords}/{edition}"), "Bravo reads the Alpha edition"));
        Assert.Equal(unknown, await NotFoundAsync(await b.Dana.GetAsync($"{PackRecords}/{waiver}"), "Bravo reads the Alpha waiver"));

        var res = await a.Lena.GetAsync(ReportPath(EditionsReport, a.Plant1));
        var text = await res.Content.ReadAsStringAsync();
        if (res.IsSuccessStatusCode) Assert.Empty(R9Calc.Items(System.Text.Json.Nodes.JsonNode.Parse(text)!["items"]));
        else Assert.True(res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"Lena is refused or answered empty: {(int)res.StatusCode}");
        Assert.DoesNotContain("South", text, StringComparison.Ordinal);
        Assert.DoesNotContain(edition.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // HCF-09-AC4 / HCF-10-AC5 NC1/NC2: Ines reads the Alpha edition and the Plant 1 report lists it; a Bravo user reads a Bravo edition and waiver
    public async Task NC1_HCF09_AC4_GivenOwnRecords_WhenReading_ThenServed()
    {
        var (a, b) = await WorldsAsync("iso1n");
        var edition = await RecordAsync(a.Ines, EditionBody(a, await DocumentAsync(fx, a, "Memo")), "Alpha edition");
        await GetRecordAsync(a.Ines, edition);
        var (_, rows) = await ReportAsync(a.Ines, EditionsReport, a.Plant1);
        Assert.NotNull(RowWith(rows, "recordId", edition.ToString()));
        var bdoc = await DocumentAsync(fx, b, "Bravo memo");
        await GetRecordAsync(b.Dana, await RecordAsync(b.Ines, EditionBody(b, bdoc), "Bravo edition")); // NC2
        await GetRecordAsync(b.Dana, await RecordAsync(b.Ines, WaiverBody(b, bdoc), "Bravo waiver")); // NC2
    }

    [Fact] // HCF-11-AC5 / HCF-12-AC5: Bravo reading an Alpha life-safety asset gets the unknown-id 404; the unflagged and emergency supply reports run by Bravo carry no Alpha row or location name
    public async Task HCF11_AC5_HCF12_AC5_GivenOtherOrg_WhenReadingAssetAndReports_Then404AndOwnRowsOnly()
    {
        var (a, b) = await WorldsAsync("iso2");
        var light = await AssetAsync(fx, a, LightingClass, "Exit light A1");
        var bay = await RoomAsync(fx, a, "ICU Bed Bay 2");
        var marking = await RecordAsync(a.Ines, Body(Supply, a.Plant1, "Marking", SupplyFields(bay, "yes"), location: bay), "Alpha marking");
        await SameNotFoundAsync(() => b.Dana.GetAsync($"{HR1.Assets}/{Guid.CreateVersion7()}"), () => b.Dana.GetAsync($"{HR1.Assets}/{light}"), "Bravo reads the Alpha asset");

        var (unflagged, _) = await ReportAsync(b.Dana, UnflaggedReport, null);
        Assert.DoesNotContain(light.ToString(), unflagged.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        var (supply, _) = await ReportAsync(b.Dana, SupplyReport, null);
        Assert.DoesNotContain(marking.ToString(), supply.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ICU Bed Bay 2", supply.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // HCF-11-AC5 / HCF-12-AC5 NC1/NC2: Alpha sees its unflagged asset and marking; Bravo reads its own asset and sees its own row
    public async Task NC2_HCF11_AC5_GivenOwnData_WhenReading_ThenServed()
    {
        var (a, b) = await WorldsAsync("iso2n");
        var light = await AssetAsync(fx, a, LightingClass, "Exit light A1");
        var (_, rows) = await ReportAsync(a.Ines, UnflaggedReport, a.Plant1);
        Assert.NotNull(RowWith(rows, "assetId", light.ToString())); // NC1
        var own = await AssetAsync(fx, b, LightingClass, "Exit light B1");
        await R9Calc.OkAsync(await b.Dana.GetAsync($"{HR1.Assets}/{own}"), "NC2: Bravo reads its asset");
        var (_, brows) = await ReportAsync(b.Dana, UnflaggedReport, b.Plant1);
        Assert.NotNull(RowWith(brows, "assetId", own.ToString()));
    }

    [Fact] // HCF-13-AC5: Bravo's class list carries no Alpha class; the Alpha gas template id answers the unknown-id 404 to Bravo; control: Alpha reads it
    public async Task HCF13_AC5_GivenOtherOrg_WhenListingClassesAndReadingTemplate_ThenOwnOnlyAnd404()
    {
        var (a, b) = await WorldsAsync("iso3");
        var alphaGas = await ClassAsync(fx, a, GasClass);
        var list = await R9Calc.OkAsync(await b.Dana.GetAsync($"{V1}/asset-classes?pageSize=200"), "Bravo lists classes");
        Assert.DoesNotContain(alphaGas.ToString(), list.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        var template = await Run13.F13.ChecklistAsync(fx, a.Org, TemplateOf(GasClass));
        await SameNotFoundAsync(() => b.Dana.GetAsync($"{V1}/checklists/templates/{Guid.CreateVersion7()}"), () => b.Dana.GetAsync($"{V1}/checklists/templates/{template}"),
            "Bravo reads the Alpha gas template");
        await R9Calc.OkAsync(await a.Dana.GetAsync($"{V1}/checklists/templates/{template}"), "NC1: Alpha reads its template");
    }

    [Fact] // HCF-17-AC5: Bravo setting the flag on an Alpha asset gets the unknown-id 404 and no refusal row is written in Alpha's data; control: Bravo flags its own asset
    public async Task HCF17_AC5_GivenOtherOrg_WhenFlagging_Then404NoRow()
    {
        var (a, b) = await WorldsAsync("iso4");
        var riser = await AssetAsync(fx, a, SprinklerClass, "Sprinkler riser A");
        var seq = await Run12.R12Rec.SeqAsync(fx, a.Org);
        await SameNotFoundAsync(() => FlagAsync(b.Dana, Guid.CreateVersion7()), () => FlagAsync(b.Dana, riser), "Bravo flags the Alpha asset");
        Assert.Equal(0L, await fx.CountAsync(a.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s", ("s", seq)));
        Assert.Equal(0L, await LiveFlagsAsync(fx, a, riser));
        await R9Calc.OkAsync(await FlagAsync(b.Dana, await AssetAsync(fx, b, SprinklerClass, "Sprinkler riser B")), "NC2: Bravo flags its own asset");
    }

    [Fact] // HCF-18-AC6: Bravo reading the Alpha outside test and its report document gets the unknown-id 404 for both; control: Bravo reads its own record
    public async Task HCF18_AC6_GivenOtherOrg_WhenReadingOutsideTestAndReport_Then404Both()
    {
        var (a, b) = await WorldsAsync("iso5");
        var gen = await AssetAsync(fx, a, PowerClass, "Generator G1");
        var report = await DocumentAsync(fx, a, "Vendor load test report");
        var outside = await RecordAsync(a.Ines, Body(Outside, a.Plant1, "Vendor load test", OutsideFields(gen, "pass", report, Wrenchwell.Tests.Integration.Run9.R9Clk.Now.AddHours(-1)), asset: gen),
            "Alpha outside test");
        Assert.Equal(await R2Pack.UnknownRecordBodyAsync(b.Dana), await NotFoundAsync(await b.Dana.GetAsync($"{PackRecords}/{outside}"), "Bravo reads the Alpha outside test"));
        await SameNotFoundAsync(() => b.Dana.GetAsync($"{V1}/documents/{Guid.CreateVersion7()}"), () => b.Dana.GetAsync($"{V1}/documents/{report}"), "Bravo reads the Alpha report document");

        var bgen = await AssetAsync(fx, b, PowerClass, "Generator G2");
        var own = await RecordAsync(b.Ines, Body(Outside, b.Plant1, "Vendor load test", OutsideFields(bgen, "pass", await DocumentAsync(fx, b, "Bravo report"),
            Wrenchwell.Tests.Integration.Run9.R9Clk.Now.AddHours(-1)), asset: bgen), "Bravo outside test");
        await GetRecordAsync(b.Dana, own); // NC2
    }
}
