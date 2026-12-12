using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R1, the four Healthcare record types on the generic pack-record routes (H3): HCF-09 hcf_code_edition (regulated, document required,
/// in force on a date through report hcf_code_editions), HCF-10 hcf_waiver (regulated, one non-regulated review clock hcf.waiver_review, report
/// hcf_waivers with reviewPassed, no coverage verdict), HCF-12 hcf_emergency_supply (not regulated, one open record per location: 409
/// record_exists, report hcf_emergency_supply findings), HCF-18 hcf_outside_party_test (regulated, slot 1 "Accepted by" excludes the
/// creator, report required to sign, signing closes, fail opens a linked follow-up work order). Disclosed narrowings: HCF-10-AC4 asserts the
/// addendum-only rule on an open regulated waiver (the close path of a waiver is not in the contract); HCF-10-AC2's "a notice reaches the
/// named role once" is not asserted (the overdue notifier of a non-regulated day clock is the as-built Run 9 path; the role is a pack setting).
/// Cross-organization negatives live in HealthcareR1IsolationTests.
/// </summary>
public sealed class HealthcareR1RecordTests(TestDatabase fx)
{
    private static Dictionary<string, object?> EditionBody(W w, Guid? doc, string year = "2012", string? from = null) =>
        Body(RecordType(w, Edition), w.Plant1, "Edition NFPA 101 " + year, EditionFields(w.Plant1, "nfpa_101", year, doc, from ?? Dy(1, 1), "TIA 12-1"));

    private static Dictionary<string, object?> WaiverBody(W w, Guid? doc, string? review = null) =>
        Body(RecordType(w, Waiver), w.Plant1, "CMS waiver east wing", WaiverFields(w.Plant1, doc, review ?? Dy(12, 1)));

    private static Dictionary<string, object?> SupplyBody(W w, Guid location, string? supply, Guid? source = null, Guid[]? lamps = null) =>
        Body(RecordType(w, Supply), w.Plant1, "Emergency supply marking", SupplyFields(location, supply, source, lamps), location: location);

    private static Dictionary<string, object?> OutsideBody(W w, Guid asset, string? result, Guid? report, DateTimeOffset performedAt, string? lateReason = null) =>
        Body(RecordType(w, Outside), w.Plant1, "Vendor load test", OutsideFields(asset, result, report, performedAt, lateReason), asset: asset);

    // ============================================================================ HCF-09

    [Fact] // HCF-09-AC1: Ines records NFPA 101 edition 2012 with "TIA 12-1" and her document: 201, layout version 1, one records.packrecord.created, the document linked in the field
    public async Task HCF09_AC1_GivenDocument_WhenEditionRecorded_ThenCreatedWithLayoutAndAudit()
    {
        var w = await WorldAsync(fx, "09a1");
        var doc = await DocumentAsync(fx, w, "Life safety edition memo");
        var res = await CreateRecordAsync(w.Ines, EditionBody(w, doc));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var id = R9Calc.Id(await R12Rec.CreatedAsync(res, "the edition record"));
        var view = await GetRecordAsync(w.Ines, id);
        Assert.Equal(1, (int?)view["layoutVersion"]);
        Assert.Equal(doc.ToString(), R2Pack.Field(view, "document"));
        Assert.Equal("2012", R2Pack.Field(view, "edition_year"));
        Assert.Equal(1L, await AuditAsync(fx, w, RecordCreated, id));
    }

    [Fact] // HCF-09-AC2: two entries for Plant 1 and NFPA 101 (2012 from 01-01, 2018 from 09-01): as of 06-01 the report gives 2012, as of 10-01 2018; a direct edit of the first is refused; the first stays readable
    public async Task HCF09_AC2_GivenTwoEditions_WhenReadAsOfAndEdited_ThenInForceAndEditRefused()
    {
        var w = await WorldAsync(fx, "09a2");
        var doc = await DocumentAsync(fx, w, "Life safety edition memo");
        var first = await RecordAsync(w.Ines, EditionBody(w, doc, "2012", Dy(1, 1)), "2012 edition");
        _ = await RecordAsync(w.Ines, EditionBody(w, doc, "2018", Dy(9, 1)), "2018 edition");

        var (_, june) = await ReportAsync(w.Ines, EditionsReport, w.Plant1, Dy(6, 1));
        Assert.Equal("2012", S(Assert.Single(june, r => S(r, "code") == "nfpa_101"), "editionYear"));
        var (_, october) = await ReportAsync(w.Ines, EditionsReport, w.Plant1, Dy(10, 1));
        Assert.Equal("2018", S(Assert.Single(october, r => S(r, "code") == "nfpa_101"), "editionYear"));

        var view = await GetRecordAsync(w.Ines, first);
        var edit = await R2Pack.PatchAsync(w.Ines, first, new Dictionary<string, object?> { ["edition_year"] = "2015" }, R2Pack.RowVersion(view));
        Assert.False(edit.IsSuccessStatusCode, $"a direct edit of a regulated edition record is refused: {(int)edit.StatusCode}");
        Assert.Equal("2012", R2Pack.Field(await GetRecordAsync(w.Ines, first), "edition_year"));
    }

    [Fact] // HCF-09-AC3 (negative): no document is 422 naming document; an empty effective_from is 422 naming effective_from; nothing is stored
    public async Task HCF09_AC3_GivenMissingRequired_WhenSaved_Then422NamingField()
    {
        var w = await WorldAsync(fx, "09a3");
        var doc = await DocumentAsync(fx, w, "Life safety edition memo");
        await R9Calc.RefusedAsync(await CreateRecordAsync(w.Ines, EditionBody(w, null)), 422, null, "document", "no document");
        var body = EditionBody(w, doc);
        ((Dictionary<string, object?>)body["fields"]!)["effective_from"] = null;
        await R9Calc.RefusedAsync(await CreateRecordAsync(w.Ines, body), 422, null, "effective_from", "no effective date");
        Assert.Equal(0L, await RecordsOfTypeAsync(fx, w, Edition));
    }

    [Theory] // HCF-09-AC3 (non-person): an API key and an import creating an edition record are 403 regulated_action_person_only with one records.regulatedaction.refused row
    [InlineData(ActorKind.ServiceAccount, "api", "service_account")]
    [InlineData(ActorKind.User, "import_batch", "user")]
    public async Task HCF09_AC3_GivenNonPerson_WhenCreatingEdition_Then403OneRefusal(ActorKind kind, string source, string dbKind)
    {
        var w = await WorldAsync(fx, "09a3" + source[..3]);
        var doc = await DocumentAsync(fx, w, "Life safety edition memo");
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var ex = await R12Rec.InvokeAsync(w.Org, kind, kind == ActorKind.User ? w.DanaId : Guid.CreateVersion7(), source, "PackRecordService", "CreateAsync", EditionBody(w, doc));
        Assert.True(ex is CodedException { Status: 403, Code: PersonOnly }, $"{source} is refused person-only: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, dbKind, source + " creates an edition");
        Assert.Equal(0L, await RecordsOfTypeAsync(fx, w, Edition));
    }

    [Fact] // HCF-09-AC5: a create sent three times with one operation key makes one record and one audit row; the resends answer the first record
    public async Task HCF09_AC5_GivenCreate_WhenReplayed_ThenOneRecord()
    {
        var w = await WorldAsync(fx, "09a5");
        var doc = await DocumentAsync(fx, w, "Life safety edition memo");
        var op = Guid.NewGuid().ToString();
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++) ids.Add(R9Calc.Id(await R12Rec.CreatedAsync(await CreateRecordAsync(w.Ines, EditionBody(w, doc), op), $"send {i + 1}")));
        Assert.Single(ids.Distinct());
        Assert.Equal(1L, await RecordsOfTypeAsync(fx, w, Edition));
        Assert.Equal(1L, await AuditAsync(fx, w, RecordCreated, ids[0]));
    }

    // ============================================================================ HCF-10

    [Fact] // HCF-10-AC1: Ines files a CMS waiver with review date 12-01: 201, audited, the waiver report lists it with that review date; one hcf.waiver_review clock started
    public async Task HCF10_AC1_GivenWaiver_WhenFiled_ThenListedWithReviewDateAndOneClock()
    {
        var w = await WorldAsync(fx, "10a1");
        var doc = await DocumentAsync(fx, w, "CMS waiver letter");
        var id = await RecordAsync(w.Ines, WaiverBody(w, doc), "the waiver");
        Assert.Equal(1L, await AuditAsync(fx, w, RecordCreated, id));
        var (_, rows) = await ReportAsync(w.Ines, WaiversReport, w.Plant1);
        var row = RowWith(rows, "recordId", id.ToString());
        Assert.True(row is not null, "the waiver report lists the waiver: " + string.Join(", ", rows.Select(r => r.ToJsonString())));
        Assert.Equal(Dy(12, 1), S(row, "reviewDate"));
        Assert.Equal("cms_waiver", S(row, "kind"));
        Assert.Equal(1L, await WaiverClocksAsync(fx, w));
    }

    [Fact] // HCF-10-AC2: after the review date the row reads reviewPassed true; the review clock is not regulated, so switch-off and other saves are not blocked
    public async Task HCF10_AC2_GivenReviewDatePassed_WhenListed_ThenReviewPassedAndNothingBlocked()
    {
        var w = await WorldAsync(fx, "10a2");
        var doc = await DocumentAsync(fx, w, "CMS waiver letter");
        var id = await RecordAsync(w.Ines, WaiverBody(w, doc, Dy(12, 1)), "the waiver");
        var (_, before) = await ReportAsync(w.Ines, WaiversReport, w.Plant1, Dy(11, 30));
        Assert.Equal("false", S(RowWith(before, "recordId", id.ToString()), "reviewPassed"));
        Now = At(12, 2, 9);
        var (_, after) = await ReportAsync(w.Ines, WaiversReport, w.Plant1, Dy(12, 2));
        Assert.Equal("true", S(RowWith(after, "recordId", id.ToString()), "reviewPassed"));
        Assert.Equal(0L, await fx.CountAsync(w.Org, """
            SELECT count(*) FROM app.work_order_clock k JOIN app.clock_template t ON t.org_id = k.org_id AND t.id = k.clock_template_id WHERE t.code = @c AND t.regulated
            """, ("c", WaiverClock)));
        _ = await RecordAsync(w.Ines, WaiverBody(w, doc, Dy(3, 1, 1)), "another save is not blocked");
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Ines, w.PackId, "off", w.Plant1, "Wing closed for refit"), "switch-off is not blocked by the review clock");
    }

    [Fact] // HCF-10-AC3 (negative): no coverage verdict exists: the waiver report has no covered column and no claim word
    public async Task HCF10_AC3_GivenWaiver_WhenReportRead_ThenNoCoverageVerdict()
    {
        var w = await WorldAsync(fx, "10a3");
        _ = await RecordAsync(w.Ines, WaiverBody(w, await DocumentAsync(fx, w, "CMS waiver letter")), "the waiver");
        var (body, _) = await ReportAsync(w.Ines, WaiversReport, w.Plant1);
        var text = body.ToJsonString();
        Assert.DoesNotContain("covered", text, StringComparison.OrdinalIgnoreCase);
        NoClaim(text, "the waiver report");
    }

    [Fact] // HCF-10-AC4: a direct change of period_end is refused (regulated, addenda only); an addendum "Extended ..." is stored dated with its author; the original value stays visible
    public async Task HCF10_AC4_GivenWaiver_WhenChangedThenAddendum_ThenAddendumOnly()
    {
        var w = await WorldAsync(fx, "10a4");
        var id = await RecordAsync(w.Ines, WaiverBody(w, await DocumentAsync(fx, w, "CMS waiver letter")), "the waiver");
        var view = await GetRecordAsync(w.Ines, id);
        var edit = await R2Pack.PatchAsync(w.Ines, id, new Dictionary<string, object?> { ["period_end"] = Dy(3, 1, 2) }, R2Pack.RowVersion(view));
        Assert.False(edit.IsSuccessStatusCode, $"a direct change is refused: {(int)edit.StatusCode}");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(w.Ines, id, "period_end", Dy(3, 1, 2), "Extended per letter of 11-01"), "the addendum");
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @u AND new_value::text LIKE '%' || @r || '%'",
            ("a", AddendumAdded), ("u", w.InesId), ("r", id.ToString())));
        Assert.Equal(Dy(3, 1, 1), R2Pack.Field(await GetRecordAsync(w.Ines, id), "period_end"));
    }

    [Fact] // HCF-10-AC6: a create sent three times with one operation key: one record, one audit row, one review clock
    public async Task HCF10_AC6_GivenCreate_WhenReplayed_ThenOneRecordOneClock()
    {
        var w = await WorldAsync(fx, "10a6");
        var body = WaiverBody(w, await DocumentAsync(fx, w, "CMS waiver letter"));
        var op = Guid.NewGuid().ToString();
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++) ids.Add(R9Calc.Id(await R12Rec.CreatedAsync(await CreateRecordAsync(w.Ines, body, op), $"send {i + 1}")));
        Assert.Single(ids.Distinct());
        Assert.Equal(1L, await RecordsOfTypeAsync(fx, w, Waiver));
        Assert.Equal(1L, await AuditAsync(fx, w, RecordCreated, ids[0]));
        Assert.Equal(1L, await WaiverClocksAsync(fx, w));
    }

    // ============================================================================ HCF-12

    [Fact] // HCF-12-AC1 (source acceptance): "ICU Bed Bay 2" marked yes with no source asset shows finding "supply source missing"; the report says "per the customer's own marking"
    public async Task HCF12_AC1_GivenYesWithoutSource_WhenReportRun_ThenSupplySourceMissing()
    {
        var w = await WorldAsync(fx, "12a1");
        var bay = await RoomAsync(fx, w, "ICU Bed Bay 2");
        var id = await RecordAsync(w.Ines, SupplyBody(w, bay, "yes"), "the marking");
        var (body, rows) = await ReportAsync(w.Ines, SupplyReport, w.Plant1);
        Assert.Equal("supply source missing", S(RowWith(rows, "recordId", id.ToString()), "finding"));
        Assert.Contains("per the customer's own marking", body.ToJsonString().Replace("\\u0027", "'", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        NoClaim(body.ToJsonString(), "the emergency supply report");
    }

    [Fact] // HCF-12-AC2: "Stair B" marked no without lamps shows "no lamp listed"; after an addendum adding "Flashlight cabinet 3" (class Battery lamp) no finding; the record is not edited, the addendum is visible
    public async Task HCF12_AC2_GivenNoWithoutLamp_WhenLampAddedByAddendum_ThenFindingClears()
    {
        var w = await WorldAsync(fx, "12a2");
        var stair = await RoomAsync(fx, w, "Stair B");
        var id = await RecordAsync(w.Ines, SupplyBody(w, stair, "no"), "the marking");
        var (_, first) = await ReportAsync(w.Ines, SupplyReport, w.Plant1);
        Assert.Equal("no lamp listed", S(RowWith(first, "recordId", id.ToString()), "finding"));
        var lamp = await AssetAsync(fx, w, LampClass, "Flashlight cabinet 3");
        var version = (int?)(await GetRecordAsync(w.Ines, id))["recordVersion"];
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(w.Ines, id, "battery_lamp", lamp.ToString(), "Cabinet installed at the stair door"), "the addendum");
        var (_, second) = await ReportAsync(w.Ines, SupplyReport, w.Plant1);
        Assert.True(string.IsNullOrEmpty(S(RowWith(second, "recordId", id.ToString()), "finding")), "no finding once a lamp is listed");
        Assert.Equal(version, (int?)(await GetRecordAsync(w.Ines, id))["recordVersion"]);
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value::text LIKE '%' || @r || '%'", ("a", AddendumAdded), ("r", id.ToString())));
    }

    [Fact] // HCF-12-AC3 (negative): supply blank is 422 naming supply; unknown saves and reads "unknown"; the product never writes yes on its own
    public async Task HCF12_AC3_GivenBlankSupply_WhenSaved_Then422ThenUnknownSaves()
    {
        var w = await WorldAsync(fx, "12a3");
        var recovery = await RoomAsync(fx, w, "Recovery 1");
        await R9Calc.RefusedAsync(await CreateRecordAsync(w.Ines, SupplyBody(w, recovery, null)), 422, null, "supply", "blank supply");
        Assert.Equal(0L, await RecordsOfTypeAsync(fx, w, Supply));
        var id = await RecordAsync(w.Ines, SupplyBody(w, recovery, "unknown"), "unknown");
        Assert.Equal("unknown", R2Pack.Field(await GetRecordAsync(w.Ines, id), "supply"));
        var (_, rows) = await ReportAsync(w.Ines, SupplyReport, w.Plant1);
        var row = RowWith(rows, "recordId", id.ToString());
        Assert.Equal("unknown", S(row, "finding"));
        Assert.Equal("unknown", S(row, "supply"));
    }

    [Fact] // HCF-12-AC4: a source_asset of another organization answers the unknown-asset 404 and stores nothing; control: an Alpha emergency power source asset is accepted
    public async Task HCF12_AC4_GivenForeignSourceAsset_WhenSaved_Then404ElseAccepted()
    {
        var w = await WorldAsync(fx, "12a4");
        var b = await BravoWorldAsync(fx, "12a4");
        var bravoGen = await AssetAsync(fx, b, PowerClass, "Generator G1");
        var or3 = await RoomAsync(fx, w, "OR 3");
        await SameNotFoundAsync(() => CreateRecordAsync(w.Ines, SupplyBody(w, or3, "yes", Guid.CreateVersion7())), () => CreateRecordAsync(w.Ines, SupplyBody(w, or3, "yes", bravoGen)),
            "an Alpha marking naming a Bravo generator");
        Assert.Equal(0L, await RecordsOfTypeAsync(fx, w, Supply));
        var alphaGen = await AssetAsync(fx, w, PowerClass, "Generator G1");
        _ = await RecordAsync(w.Ines, SupplyBody(w, or3, "yes", alphaGen), "control: an Alpha emergency power source");
    }

    [Fact] // HCF-12-AC6: two users marking "OR 3" at once: one record, the other 409 record_exists; three resends of one operation answer the first record; one audit row per write
    public async Task HCF12_AC6_GivenTwoWriters_WhenMarkingSameLocation_ThenOneRecordAnd409()
    {
        var w = await WorldAsync(fx, "12a6");
        var or3 = await RoomAsync(fx, w, "OR 3");
        var both = await Task.WhenAll(CreateRecordAsync(w.Ines, SupplyBody(w, or3, "yes")), CreateRecordAsync(w.Dana, SupplyBody(w, or3, "no")));
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.Created);
        var loser = Assert.Single(both, r => r.StatusCode != HttpStatusCode.Created);
        await R9Calc.RefusedAsync(loser, 409, RecordExists, null, "the second open record for OR 3");
        Assert.Equal(1L, await RecordsOfTypeAsync(fx, w, Supply));
        Assert.Equal(1L, await AuditAsync(fx, w, RecordCreated));

        var stair = await RoomAsync(fx, w, "Stair C");
        var op = Guid.NewGuid().ToString();
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++) ids.Add(R9Calc.Id(await R12Rec.CreatedAsync(await CreateRecordAsync(w.Ines, SupplyBody(w, stair, "unknown"), op), $"send {i + 1}")));
        Assert.Single(ids.Distinct());
        Assert.Equal(2L, await AuditAsync(fx, w, RecordCreated));
    }

    // ============================================================================ HCF-18

    private async Task<(W W, R2Pack.Person Marcus, R2Pack.Person Ines, Guid Gen, Guid Report)> OutsideWorldAsync(string key, bool workOrderCreate = false)
    {
        var w = await WorldAsync(fx, key, At(11, 27, 10));
        // ruling F1532 (QA self-correction, item 8): the follow-up work order of a failed test is created as the recorder, so a recorder of a
        // failed result needs work_orders.create at the site
        var marcus = await PersonAsync(fx, w, "Marcus", workOrderCreate ? RecorderVerbs.Concat(new[] { "work_orders.view", "work_orders.create" }).ToArray() : RecorderVerbs);
        var ines = await AdminPersonAsync(fx, w, "Ines");
        var gen = await AssetAsync(fx, w, PowerClass, "Generator G1");
        await R9Calc.OkAsync(await FlagAsync(w.Dana, gen), "G1 carries the life-safety flag");
        var report = await DocumentAsync(fx, w, "Vendor load test report");
        return (w, marcus, ines, gen, report);
    }

    [Fact] // HCF-18-AC1: Marcus records the 11-24 vendor test on 11-27 (late reason given), Ines signs "Accepted by": the record closes; created, signed and closed audited; occurred-at is 11-24 with the late flag
    public async Task HCF18_AC1_GivenOutsideTest_WhenRecordedAndAccepted_ThenClosedAndAudited()
    {
        var (w, marcus, ines, gen, report) = await OutsideWorldAsync("18a1");
        var performed = At(11, 24, 9);
        await R9Calc.RefusedAsync(await CreateRecordAsync(marcus.Client, OutsideBody(w, gen, "pass", report, performed)), 422, null, null, "a late entry without its reason");
        var id = await RecordAsync(marcus.Client, OutsideBody(w, gen, "pass", report, performed, "Vendor report arrived by mail on 11-27"), "the outside test");
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, ines, id, 1), "Ines accepts");

        var row = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT to_char(occurred_at AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"') || '|' || late_entry::text FROM app.pack_record WHERE id = @r", ("r", id)));
        Assert.Equal(Iso(performed) + "|true", row);
        Assert.True((await R12Rec.LockRowAsync(fx, w.Org, id)).Closed, "signing closes the record");
        Assert.Equal(1L, await AuditAsync(fx, w, RecordCreated, id));
        Assert.True(await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value::text LIKE '%' || @r || '%'", ("a", SignatureSigned), ("r", id.ToString())) == 1,
            "one records.signature.signed row");
        Assert.Equal(1L, await AuditAsync(fx, w, RecordClosed, id));
        Assert.Equal(report.ToString(), R2Pack.Field(await GetRecordAsync(ines.Client, id), "report"));
    }

    [Fact] // HCF-18-AC2: the recorder cannot accept: Marcus signing "Accepted by" is refused and the record stays open
    public async Task HCF18_AC2_GivenRecorder_WhenSigningAcceptedBy_ThenRefusedOpen()
    {
        var (w, marcus, _, gen, report) = await OutsideWorldAsync("18a2");
        var id = await RecordAsync(marcus.Client, OutsideBody(w, gen, "pass", report, At(11, 27, 9)), "the outside test");
        var res = await R3Sig.SignAsync(fx, marcus, id, 1);
        Assert.True((int)res.StatusCode is 403 or 409 or 422, $"the recorder is refused: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.False((await R12Rec.LockRowAsync(fx, w.Org, id)).Closed, "the record stays open");
    }

    [Fact] // HCF-18-AC3 (negative): with no report Ines's signature is 422 naming report and the record stays open
    public async Task HCF18_AC3_GivenNoReport_WhenSigned_Then422Open()
    {
        var (w, marcus, ines, gen, _) = await OutsideWorldAsync("18a3");
        var id = await RecordAsync(marcus.Client, OutsideBody(w, gen, "pass", null, At(11, 27, 9)), "the outside test without a report");
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, ines, id, 1), 422, null, "report", "signing without the report");
        Assert.False((await R12Rec.LockRowAsync(fx, w.Org, id)).Closed, "the record stays open");
    }

    [Fact] // HCF-18-AC4: result fail opens a linked follow-up work order; after closing the record accepts no edit, only an addendum
    public async Task HCF18_AC4_GivenFail_WhenSaved_ThenLinkedWorkOrderAndAddendumOnly()
    {
        var (w, marcus, ines, gen, report) = await OutsideWorldAsync("18a4", workOrderCreate: true);
        var id = await RecordAsync(marcus.Client, OutsideBody(w, gen, "fail", report, At(11, 27, 9)), "a failed outside test");
        Assert.True(await LinksAsync(fx, w, id, "%work_order%") >= 1, "a follow-up work order is linked to the failed outside test");
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, ines, id, 1), "Ines accepts");
        var view = await GetRecordAsync(ines.Client, id);
        var edit = await R2Pack.PatchAsync(ines.Client, id, new Dictionary<string, object?> { ["company"] = "Other vendor" }, R2Pack.RowVersion(view));
        Assert.False(edit.IsSuccessStatusCode, $"a closed outside test accepts no edit: {(int)edit.StatusCode}");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(ines.Client, id, "note", "Vendor re-test booked", "Follow-up agreed with the vendor"), "an addendum is accepted");
    }

    [Fact] // HCF-18-AC4 (ruling F1532, negative): a recorder without work_orders.create saving a failed outside test is refused 403 and nothing is written
    public async Task HCF18_AC4_GivenRecorderWithoutWorkOrderCreate_WhenFailSaved_Then403NothingWritten()
    {
        var (w, marcus, _, gen, report) = await OutsideWorldAsync("18a4n");
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        await R9Calc.RefusedAsync(await CreateRecordAsync(marcus.Client, OutsideBody(w, gen, "fail", report, At(11, 27, 9))), 403, null, "work_orders.create", "a failed test by a recorder without work_orders.create");
        Assert.Equal(0L, await RecordsOfTypeAsync(fx, w, Outside));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order"));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = @a", ("s", seq), ("a", RecordCreated)));
    }

    [Theory] // HCF-18-AC5: an API key and a rule creating an outside test are refused 403 person-only with one refusal row; no record exists
    [InlineData(ActorKind.ServiceAccount, "api", "service_account")]
    [InlineData(ActorKind.Rule, "rule", "rule")]
    public async Task HCF18_AC5_GivenNonPerson_WhenCreating_ThenRefused(ActorKind kind, string source, string dbKind)
    {
        var (w, _, _, gen, report) = await OutsideWorldAsync("18a5" + source[..3]);
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var ex = await R12Rec.InvokeAsync(w.Org, kind, Guid.CreateVersion7(), source, "PackRecordService", "CreateAsync", OutsideBody(w, gen, "pass", report, At(11, 27, 9)));
        Assert.True(ex is CodedException { Status: 403, Code: PersonOnly }, $"{source} is refused: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, dbKind, source + " creates an outside test");
        Assert.Equal(0L, await RecordsOfTypeAsync(fx, w, Outside));
    }

    [Fact] // HCF-18-AC7: a create sent three times with one operation key makes one record
    public async Task HCF18_AC7_GivenCreate_WhenReplayed_ThenOneRecord()
    {
        var (w, marcus, _, gen, report) = await OutsideWorldAsync("18a7");
        var op = Guid.NewGuid().ToString();
        var body = OutsideBody(w, gen, "pass", report, At(11, 27, 9));
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++) ids.Add(R9Calc.Id(await R12Rec.CreatedAsync(await CreateRecordAsync(marcus.Client, body, op), $"send {i + 1}")));
        Assert.Single(ids.Distinct());
        Assert.Equal(1L, await RecordsOfTypeAsync(fx, w, Outside));
    }
}
