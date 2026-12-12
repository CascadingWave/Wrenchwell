using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3, FLT-36 (red first): the periodic_inspection_report record (pack data only): six items required at signing (inspector,
/// carrier, date, vehicle, at least one component with a result, the certification tick), the first empty one named in 422
/// required_fields_missing (contract 3); create with empty fields allowed; the identification snapshot as of inspection_date; zero shipped
/// component template items; lock on signing, corrections by addendum only. QA reading (Gate 4): when inspector_user is empty there is no
/// slot signer yet, so the required-items check must run before the slot-signer check (else the answer would be 409 not_slot_signer).
/// FLT-36-AC4's "signed import loads three components" names no route; the import half is owed until the Developer names it (the test
/// asserts the shipped zero-item layout and a record created without a list has no entries).
/// </summary>
public sealed class FleetR3Flt36Tests(TestDatabase fx)
{
    [Fact] // FLT-36-AC1: inspector_user empty is refused at signing naming inspector_user; with no component entry the answer names component; the record stays open and nothing is locked
    public async Task FLT36_AC1_GivenMissingItem_WhenSigned_Then422NamingTheFirstEmpty()
    {
        var p = await InspectionWorldAsync(fx, "36a1");
        await MoveAsync(fx, p.W, At(3, 2, 14));
        var rec = await ReportAsync(p.Luis.Client, p.North, p.Trk101, ReportFields(null, Date(3, 2), p.Trk101));
        await ComponentsAsync(p.Luis.Client, rec, ("Service brakes", "pass"), ("Steering", "pass"), ("Tires", "pass"));
        await RefusedAsync(await SignAsync(fx, p.Luis, rec), 422, RequiredMissing, "sign with inspector_user empty", "inspector_user");
        var bare = await ReportAsync(p.Luis.Client, p.North, p.Trk101, ReportFields(p.Luis.Id, Date(3, 2), p.Trk101), "PIR-0002");
        await RefusedAsync(await SignAsync(fx, p.Luis, bare), 422, RequiredMissing, "sign with no component entry", "component");
        foreach (var r in new[] { rec, bare })
        {
            Assert.Equal("false|false", string.Join('|', (await RecordStateAsync(fx, p.Org, r)).Split('|')[1..]));
            Assert.Equal(0L, await SignaturesAsync(fx, p.Org, r));
        }
    }

    [Fact] // FLT-36-AC2: Luis creates an empty form on 2 March (status open), completes the six items and signs: certified and locked, with records.packrecord.created, records.packsignature.signed and records.packrecord.locked
    public async Task FLT36_AC2_GivenEmptyCreate_WhenCompletedAndSigned_ThenCertifiedLockedAudited()
    {
        var p = await InspectionWorldAsync(fx, "36a2");
        await MoveAsync(fx, p.W, At(3, 2, 14));
        var made = await R12Rec.CreatedAsync(await CreateReportAsync(p.Luis.Client, p.North, p.Trk101, new Dictionary<string, object?>()), "create with empty fields");
        var rec = R9Calc.Id(made);
        Assert.Equal("open", R9Calc.S(made, "status"));
        var seen = await R2Pack.GetAsync(p.Luis.Client, rec);
        await R9Calc.OkAsync(await R2Pack.PatchAsync(p.Luis.Client, rec, ReportFields(p.Luis.Id, Date(3, 2), p.Trk101), R2Pack.RowVersion(seen)), "complete the items");
        await ComponentsAsync(p.Luis.Client, rec, FourPass);
        await SignOkAsync(fx, p.Luis, rec);
        Assert.Equal("true|true", string.Join('|', (await RecordStateAsync(fx, p.Org, rec)).Split('|')[1..]));
        foreach (var e in new[] { Created, Signed, Locked }) Assert.True(await AuditAboutAsync(fx, p.Org, e, rec) >= 1, $"{e} exists");
    }

    [Fact] // FLT-36-AC3: the company number T-101 on 2 March, changed to T-0101 from 20 March: the report dated 2 March read on 1 April shows T-101; a correction is an addendum with a reason, the original stays
    public async Task FLT36_AC3_GivenLaterRetag_WhenReportRead_ThenSnapshotAsOfInspectionDate()
    {
        var p = await InspectionWorldAsync(fx, "36a3");
        var hannah = await HannahAsync(fx, p.W);
        var rec = await SignedReportAsync(fx, p, Date(3, 2), FourPass);
        await MoveAsync(fx, p.W, At(3, 20, 9));
        await R9Calc.OkAsync(await BatchAsync(hannah.Client, p.Trk101, BatchBody(D(3, 20), "changed", null, (CompanyNumber, "T-0101"))), "T-0101 from 20 March");
        await MoveAsync(fx, p.W, At(4, 1, 9));
        Assert.Equal("T-101", Str(await StoredFieldsAsync(fx, p.Org, rec), "company_number"));
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(p.Luis.Client, rec, "company_number", "T-0101", "Company number renumbered on the unit"), "addendum");
        Assert.Equal("T-101", Str(await StoredFieldsAsync(fx, p.Org, rec), "company_number"));
        Assert.True(await AuditAboutAsync(fx, p.Org, AddendumAdded, rec) >= 1, "the addendum is audited");
    }

    [Fact] // FLT-36-AC4 (pack rule): the shipped layout carries zero component template items (empty_allowed), and a record created with no loaded list has no component entries
    public async Task FLT36_AC4_GivenShippedLayout_WhenRecordCreated_ThenNoShippedComponents()
    {
        var layout = Items(FleetRoot(), "record_layouts").FirstOrDefault(l => (string?)l["record_type_code"] == Report);
        Assert.True(layout is not null, "the shipped file carries the periodic_inspection_report layout");
        var text = layout!.ToJsonString();
        Assert.Contains("\"empty_allowed\":true", text.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("\"template_items\":[{", text.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        var p = await InspectionWorldAsync(fx, "36a4");
        await MoveAsync(fx, p.W, At(3, 2, 14));
        var rec = await ReportAsync(p.Luis.Client, p.North, p.Trk101, ReportFields(p.Luis.Id, Date(3, 2), p.Trk101));
        Assert.Empty(await ComponentRowsAsync(fx, p.Org, rec));
    }

    [Fact] // FLT-36-AC5: a PATCH of carrier_name on the certified report is refused (record_locked or record_sealed_regulated); the addendum "carrier name misspelled" succeeds and the original value stays beside it
    public async Task FLT36_AC5_GivenCertifiedReport_WhenPatchedAndAddended_ThenRefusedAndAddendumOnly()
    {
        var p = await InspectionWorldAsync(fx, "36a5");
        var rec = await SignedReportAsync(fx, p, Date(3, 2), FourPass);
        var seen = await R2Pack.GetAsync(p.Luis.Client, rec);
        await RefusedAnyAsync(await R2Pack.PatchAsync(p.Luis.Client, rec, new() { ["carrier_name"] = "Alpha Freight Company" }, R2Pack.RowVersion(seen)), 409, LockedCodes, "edit a certified report");
        var before = await AuditAboutAsync(fx, p.Org, AddendumAdded, rec);
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(p.Luis.Client, rec, "carrier_name", "Alpha Freight Company", "carrier name misspelled"), "addendum");
        Assert.Equal(before + 1, await AuditAboutAsync(fx, p.Org, AddendumAdded, rec));
        Assert.Equal(Carrier, Str(await StoredFieldsAsync(fx, p.Org, rec), "carrier_name"));
    }

    [Fact] // FLT-36-AC6: Bravo and an Alpha user outside Depot North reading the report and linking a document to it get the unknown-id 404 bodies
    public async Task FLT36_AC6_GivenOtherOrgOrOutOfSite_WhenReadAndLinked_Then404()
    {
        var p = await InspectionWorldAsync(fx, "36a6", alsoSouth: true);
        var rec = await SignedReportAsync(fx, p, Date(3, 2), FourPass);
        var doc = await ScanAsync(fx, p.W, p.Trk101, "PIR-0001 scan");
        var bravo = await F2.BravoFleetAsync(fx, p.W, "36a6");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (p.X.OutOfSite, "out of site") })
        {
            await SameNotFoundAsync(() => c.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{R2Pack.PackRecords}/{rec}"), who + " read");
            await SameNotFoundAsync(() => R12Rec.LinkAsync(c, Guid.CreateVersion7(), "document", doc), () => R12Rec.LinkAsync(c, rec, "document", doc), who + " link a document");
        }
    }

    [Fact] // FLT-36-AC6 negative controls: NC1 an Alpha user reads the report; NC2 the Alpha inspector signs a report (200)
    public async Task FLT36_AC6_NC_GivenAlphaUsers_WhenReadAndSign_ThenServed()
    {
        var p = await InspectionWorldAsync(fx, "36a6n");
        var rec = await SignedReportAsync(fx, p, Date(3, 2), FourPass); // NC2
        var read = await R2Pack.GetAsync(p.Dana, rec); // NC1
        Assert.Equal(Carrier, R2Pack.Field(read, "carrier_name"));
    }
}
