using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R4, HCF-37 (agency inspection companion record, certificate replacement keeps the original), HCF-38 (agency findings with the generic
/// close_preconditions hook) and HCF-42 (addenda only on the R4 regulated types); spec 2.3, 2.4, 2.8, 4.2, 4.3; HR23, HR28; F1512 (RC14a). Red
/// first: hcf_agency_inspection and hcf_agency_finding do not exist before content 1.0.3, and no close precondition is evaluated today.
/// CONTRACT: HR4 L4, L5, L9. QA alignments (disclosed): HCF-37-AC2 (a tracker pass without certificate number is 422) is the built WOM-50 rule
/// pinned by the Run 4 inspection tests and is not repeated here; HCF-37-AC4's "licensee creates the tracker PM" is the F1512 fallback, so the
/// typed source is pinned on the companion record (required at filing); HCF-42-AC2's "wrong work order link" correction is a field_change on
/// licensee_due_date (links are not record fields); the linked order is completed through its closeout and moved to closed by set-up SQL.
/// </summary>
public sealed class HealthcareR4AgencyTests(TestDatabase fx)
{
    // ============================================================================ HCF-37

    [Fact] // HCF-37-AC1: Hannah replaces the certificate of the filed record (reason "Original scan missed page 2"): the original value stays in the record, one addendum carries the new file and the reason, one addendum audit row
    public async Task HCF37_AC1_GivenFiledRecord_WhenCertificateReplaced_ThenBothKept()
    {
        var r = await R4WorldAsync(fx, "37a1");
        var original = await CertificateAsync(fx, r.W, "AGY-2026-0113 scan");
        var id = await FiledAgencyAsync(fx, r, original);
        Assert.Equal("filed", await StatusOfAsync(fx, r.Org, id));
        var replacement = await CertificateAsync(fx, r.W, "AGY-2026-0113 full scan");
        Now = At(11, 2, 10);
        var res = await AddendumAsync(r.Hannah.Client, id, "certificate_file", replacement.ToString(), "Original scan missed page 2");
        Assert.True(res.IsSuccessStatusCode, $"the replacement addendum is accepted: {(int)res.StatusCode} {await TextAsync(res)}");
        Assert.Equal(original.ToString(), (string?)(await FieldsOfAsync(fx, r.Org, id))["certificate_file"]);
        Assert.Equal(1L, await AddendaAsync(fx, r.Org, id));
        Assert.Equal(1L, await AddendumAuditsAsync(fx, r.Org, id));
        var view = await GetRecordAsync(r.Hannah.Client, id);
        Assert.Contains(replacement.ToString(), view.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(original.ToString(), view.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // HCF-37 content: the authority starter reads "State or local fire control agency"; the visible requirement label avoids the CFR words (they live in citation only)
    public void HCF37_GivenContent_ThenStarterAuthority()
    {
        var layout = Items(Root(), "record_layouts").FirstOrDefault(l => (string?)l["record_type_code"] == AgencyInspection);
        Assert.True(layout is not null, "the agency inspection layout ships");
        Assert.Contains(StarterAuthority, layout!.ToJsonString(), StringComparison.Ordinal);
        Assert.True((bool?)Item(Root(), "record_types", AgencyInspection)["regulated"] == true, "hcf_agency_inspection is regulated");
    }

    [Theory] // HCF-37-AC3 / HCF-42-AC3: rule, import, sync, AI and system filing a draft agency record: 403 regulated_action_person_only, one refusal row each, the record stays a draft
    [MemberData(nameof(ServiceNonPersons), MemberType = typeof(HR4))]
    public async Task HCF37_AC3_GivenNonPerson_WhenFiling_ThenPersonOnlyOneRow(ActorKind kind, string source, string dbKind)
    {
        var r = await R4WorldAsync(fx, "37a3" + HR2.K(source));
        var id = await RecordOkAsync(r.Hannah.Client, AgencyInspection, r.Main, "Agency inspection", AgencyFields(await CertificateAsync(fx, r.W)));
        var before = await StatusOfAsync(fx, r.Org, id);
        var seq = await R12Rec.SeqAsync(fx, r.Org);
        var ex = await HR2.InvokeServiceAsync(r.Org, kind, ActorIdFor(kind, r.Hannah), source, "PackRecordService", ["ChangeStatus"],
            new { toStatus = "filed", reason = "Filed by automation (QA)" }, [id]);
        HR2.IsPersonOnly(ex, source + " files the agency record");
        await HR2.OneHcRefusalAsync(fx, r.Org, seq, dbKind, source + " files the agency record");
        Assert.Equal(before, await StatusOfAsync(fx, r.Org, id));
    }

    [Theory] // HCF-37-AC3: the same sources adding a certificate addendum to a FILED record: 403 person-only, one row each, no addendum
    [MemberData(nameof(ServiceNonPersons), MemberType = typeof(HR4))]
    public async Task HCF37_AC3_GivenNonPerson_WhenCertificateAddendum_ThenPersonOnlyOneRow(ActorKind kind, string source, string dbKind)
    {
        var r = await R4WorldAsync(fx, "37ad" + HR2.K(source));
        var id = await FiledAgencyAsync(fx, r, await CertificateAsync(fx, r.W));
        var other = await CertificateAsync(fx, r.W, "Automated scan");
        var seq = await R12Rec.SeqAsync(fx, r.Org);
        var ex = await HR2.InvokeServiceAsync(r.Org, kind, ActorIdFor(kind, r.Hannah), source, "PackRecordService", ["AddAddendum"],
            new { fieldCode = "certificate_file", newValue = other.ToString(), reason = "Automated replacement (QA)" }, [id]);
        HR2.IsPersonOnly(ex, source + " replaces the certificate");
        await HR2.OneHcRefusalAsync(fx, r.Org, seq, dbKind, source + " replaces the certificate");
        Assert.Equal(0L, await AddendaAsync(fx, r.Org, id));
    }

    [Fact] // HCF-37-AC3 (API key over HTTP): an organization key with the record verbs filing the agency record is 403 regulated_action_person_only; the record stays a draft
    public async Task HCF37_AC3_GivenApiKey_WhenFiling_ThenPersonOnly()
    {
        var r = await R4WorldAsync(fx, "37key");
        var id = await RecordOkAsync(r.Hannah.Client, AgencyInspection, r.Main, "Agency inspection", AgencyFields(await CertificateAsync(fx, r.W)));
        using var key = await HR3.KeyClientAsync(fx, r.W, "pack_records.view", "pack_records.edit");
        var res = await HR3.KeyPostAsync(key, $"{PackRecords}/{id}/status", new { toStatus = "filed", reason = "Gateway filing" });
        var text = await TextAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden && text.Contains(PersonOnly, StringComparison.Ordinal), $"403 {PersonOnly}: {(int)res.StatusCode} {text}");
        Assert.NotEqual("filed", await StatusOfAsync(fx, r.Org, id));
    }

    [Fact] // HCF-37-AC4 (F1512): filing with licensee_frequency_source empty is 422 required_fields_missing naming it; with "Facility policy FP-12 (typed)" it files
    public async Task HCF37_AC4_GivenNoFrequencySource_WhenFiled_Then422ThenTypedFiles()
    {
        var r = await R4WorldAsync(fx, "37a4");
        var id = await RecordOkAsync(r.Hannah.Client, AgencyInspection, r.Main, "Agency inspection", AgencyFields(await CertificateAsync(fx, r.W), source: null));
        var res = await StatusAsync(r.Hannah.Client, id, "filed");
        var body = await TextAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity && body.Contains("licensee_frequency_source", StringComparison.Ordinal), $"422 naming the source: {(int)res.StatusCode} {body}");
        Assert.NotEqual("filed", await StatusOfAsync(fx, r.Org, id));
        await R9Calc.OkAsync(await PatchAsync(r.Hannah.Client, id, new() { ["licensee_frequency_source"] = "Facility policy FP-12 (typed)" }), "type the source");
        await R9Calc.OkAsync(await StatusAsync(r.Hannah.Client, id, "filed"), "file with the typed source");
        Assert.Equal("filed", await StatusOfAsync(fx, r.Org, id));
    }

    [Fact] // HCF-37-AC5: Bravo's administrator, Omar (North Annex only) and an unknown id reading Alpha's record: one identical 404; Bravo's document as the certificate: 422 naming certificate_file, nothing stored; NC1 Hannah reads; NC2 Bravo reads its own
    public async Task HCF37_AC5_GivenForeignCallersAndFile_When404And422()
    {
        var r = await R4WorldAsync(fx, "37a5");
        var id = await FiledAgencyAsync(fx, r, await CertificateAsync(fx, r.W));
        var b = await BravoR4Async(fx, "37a5");
        await SameNotFoundAsync(() => b.Admin.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}"), () => b.Admin.GetAsync($"{PackRecords}/{id}"), "Bravo reads the agency record");
        await SameNotFoundAsync(() => r.Omar.Client.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}"), () => r.Omar.Client.GetAsync($"{PackRecords}/{id}"), "Omar reads the agency record");
        var bravoDoc = await CertificateAsync(fx, b.W, "Bravo scan");
        var before = await RecordsOfTypeAsync(fx, r.W, AgencyInspection);
        var res = await CreateRecordAsync(r.Hannah.Client, Body(AgencyInspection, r.Main, "Agency inspection with a foreign file", AgencyFields(bravoDoc)));
        var body = await TextAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity && body.Contains("certificate_file", StringComparison.Ordinal), $"422 naming certificate_file: {(int)res.StatusCode} {body}");
        Assert.Equal(before, await RecordsOfTypeAsync(fx, r.W, AgencyInspection));
        await R9Calc.OkAsync(await r.Hannah.Client.GetAsync($"{PackRecords}/{id}"), "NC1");
        var own = await FiledAgencyAsync(fx, b, await CertificateAsync(fx, b.W));
        await R9Calc.OkAsync(await b.Hannah.Client.GetAsync($"{PackRecords}/{own}"), "NC2");
    }

    [Fact] // HCF-37-AC6: a certificate replacement sent three times with operation id OP-9: one addendum and one audit row; the later answers equal the first
    public async Task HCF37_AC6_GivenReplacementReplayed_ThenOneAddendum()
    {
        var r = await R4WorldAsync(fx, "37a6");
        var id = await FiledAgencyAsync(fx, r, await CertificateAsync(fx, r.W));
        var replacement = await CertificateAsync(fx, r.W, "Full scan");
        var op = Guid.NewGuid().ToString();
        var answers = new List<string>();
        for (var n = 0; n < 3; n++)
        {
            var res = await AddendumAsync(r.Hannah.Client, id, "certificate_file", replacement.ToString(), "Original scan missed page 2", op);
            Assert.True(res.IsSuccessStatusCode, $"send {n + 1}: {(int)res.StatusCode} {await TextAsync(res)}");
            answers.Add(R9Calc.S(JsonNode.Parse(await TextAsync(res)), "id") ?? string.Empty);
        }

        Assert.Single(answers.Distinct());
        Assert.Equal(1L, await AddendaAsync(fx, r.Org, id));
        Assert.Equal(1L, await AddendumAuditsAsync(fx, r.Org, id));
    }

    // ============================================================================ HCF-38

    [Fact] // HCF-38-AC1: WO-4412 completed with its closeout; Hannah closes F-1 with the note "Lamp replaced, sign tested": F-1 is closed and sealed (an edit is refused)
    public async Task HCF38_AC1_GivenOrderClosedWithCloseoutAndNote_WhenClosed_ThenClosedSealed()
    {
        var r = await R4WorldAsync(fx, "38a1");
        var parent = await FiledAgencyAsync(fx, r, await CertificateAsync(fx, r.W));
        var wo = await OrderAsync(fx, r);
        var f1 = await FindingAsync(r, wo, parent);
        await CloseWithCloseoutAsync(fx, r, wo);
        await R9Calc.OkAsync(await NoteAsync(r.Hannah.Client, f1, "Lamp replaced, sign tested"), "Hannah writes the closing note");
        await R9Calc.OkAsync(await StatusAsync(r.Hannah.Client, f1, "closed"), "Hannah closes F-1");
        Assert.Equal("closed", await StatusOfAsync(fx, r.Org, f1));
        Assert.Equal(HttpStatusCode.Conflict, (await PatchAsync(r.Hannah.Client, f1, new() { ["licensee_due_date"] = Dy(12, 9) })).StatusCode);
    }

    [Fact] // HCF-38-AC2: WO-4412 still in progress: closing F-1 (with a note) is 422 close_precondition_failed naming the linked order item; F-1 stays open; ONE records.packrecord.close_refused row and nothing else
    public async Task HCF38_AC2_GivenOrderInProgress_WhenClosingFinding_Then422AndOneRow()
    {
        var r = await R4WorldAsync(fx, "38a2");
        var wo = await OrderAsync(fx, r);
        var f1 = await FindingAsync(r, wo);
        await R9Calc.OkAsync(await NoteAsync(r.Hannah.Client, f1, "Lamp replaced, sign tested"), "note");
        var seq = await R12Rec.SeqAsync(fx, r.Org);
        var body = await R9Calc.RefusedAsync(await StatusAsync(r.Hannah.Client, f1, "closed"), 422, PreconditionFailed, null, "close before the closeout");
        Assert.Contains("linked_order_closed_with_closeout", body, StringComparison.Ordinal);
        Assert.Equal("open", await StatusOfAsync(fx, r.Org, f1));
        var rows = await R12Rec.AuditSinceAsync(fx, r.Org, seq);
        Assert.Single(rows, x => x.StartsWith(CloseRefused + "|", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, x => x.StartsWith(RecordClosed + "|", StringComparison.Ordinal));
    }

    [Fact] // HCF-38 spec 2.4: an order whose status is closed WITHOUT a closeout (set-up SQL) does not satisfy the precondition: 422 close_precondition_failed
    public async Task HCF38_GivenOrderClosedWithoutCloseout_WhenClosingFinding_Then422()
    {
        var r = await R4WorldAsync(fx, "38nc");
        var wo = await OrderAsync(fx, r);
        var f1 = await FindingAsync(r, wo);
        await Run3.R5bQa.CloseInDbAsync(fx, r.Org, wo);
        await R9Calc.OkAsync(await NoteAsync(r.Hannah.Client, f1, "Lamp replaced, sign tested"), "note");
        await R9Calc.RefusedAsync(await StatusAsync(r.Hannah.Client, f1, "closed"), 422, PreconditionFailed, null, "an order closed without a closeout");
        Assert.Equal("open", await StatusOfAsync(fx, r.Org, f1));
    }

    [Fact] // HCF-38-AC3: WO-4412 closed with its closeout: an empty note and a 9-character note are each 422 close_precondition_failed naming closing_note; a 10-character note closes
    public async Task HCF38_AC3_GivenShortNote_WhenClosing_Then422ThenTenCharactersClose()
    {
        var r = await R4WorldAsync(fx, "38a3");
        var wo = await OrderAsync(fx, r);
        var f1 = await FindingAsync(r, wo);
        await CloseWithCloseoutAsync(fx, r, wo);
        foreach (var note in new string?[] { null, "Lamp done" })
        {
            await R9Calc.OkAsync(await NoteAsync(r.Hannah.Client, f1, note), $"note '{note}'");
            var body = await R9Calc.RefusedAsync(await StatusAsync(r.Hannah.Client, f1, "closed"), 422, PreconditionFailed, null, $"close with note '{note}'");
            Assert.Contains("closing_note", body, StringComparison.Ordinal);
            Assert.Equal("open", await StatusOfAsync(fx, r.Org, f1));
        }

        await R9Calc.OkAsync(await NoteAsync(r.Hannah.Client, f1, "Lamp fixed"), "a 10-character note");
        await R9Calc.OkAsync(await StatusAsync(r.Hannah.Client, f1, "closed"), "close with 10 characters");
    }

    [Theory] // HCF-38-AC4 / HCF-42-AC3: rule, import, sync, AI and system closing a ready finding: 403 regulated_action_person_only, one refusal row each, F-1 stays open
    [MemberData(nameof(ServiceNonPersons), MemberType = typeof(HR4))]
    public async Task HCF38_AC4_GivenNonPerson_WhenClosingFinding_ThenPersonOnlyOneRow(ActorKind kind, string source, string dbKind)
    {
        var r = await R4WorldAsync(fx, "38a4" + HR2.K(source));
        var wo = await OrderAsync(fx, r);
        var f1 = await FindingAsync(r, wo);
        await CloseWithCloseoutAsync(fx, r, wo);
        await R9Calc.OkAsync(await NoteAsync(r.Hannah.Client, f1, "Lamp replaced, sign tested"), "note");
        var seq = await R12Rec.SeqAsync(fx, r.Org);
        var ex = await HR2.InvokeServiceAsync(r.Org, kind, ActorIdFor(kind, r.Hannah), source, "PackRecordService", ["ChangeStatus"],
            new { toStatus = "closed", reason = "Closed by automation (QA)" }, [f1]);
        HR2.IsPersonOnly(ex, source + " closes the finding");
        await HR2.OneHcRefusalAsync(fx, r.Org, seq, dbKind, source + " closes the finding");
        Assert.Equal("open", await StatusOfAsync(fx, r.Org, f1));
    }

    [Fact] // HCF-38-AC5: Bravo's administrator and an unknown id reading or closing F-1: one identical 404 body, nothing written in Alpha; the close sent three times with operation id OP-21: one closed row and one close audit row; NC1 Hannah reads; NC2 Bravo closes its own
    public async Task HCF38_AC5_GivenBravoAndReplay_ThenNotFoundAndOneClose()
    {
        var r = await R4WorldAsync(fx, "38a5");
        var wo = await OrderAsync(fx, r);
        var f1 = await FindingAsync(r, wo);
        await CloseWithCloseoutAsync(fx, r, wo);
        await R9Calc.OkAsync(await NoteAsync(r.Hannah.Client, f1, "Lamp replaced, sign tested"), "note");
        var b = await BravoR4Async(fx, "38a5");
        var seq = await R12Rec.SeqAsync(fx, r.Org);
        await SameNotFoundAsync(() => b.Admin.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}"), () => b.Admin.GetAsync($"{PackRecords}/{f1}"), "Bravo reads F-1");
        await SameNotFoundAsync(() => StatusAsync(b.Admin, Guid.CreateVersion7(), "closed"), () => StatusAsync(b.Admin, f1, "closed"), "Bravo closes F-1");
        Assert.Equal(0L, await AlphaWritesAsync(fx, r.Org, seq));
        var op = Guid.NewGuid().ToString();
        for (var n = 0; n < 3; n++) Assert.True((await StatusAsync(r.Hannah.Client, f1, "closed", op)).IsSuccessStatusCode, $"close send {n + 1}");
        Assert.Equal("closed", await StatusOfAsync(fx, r.Org, f1));
        Assert.Equal(1L, await AuditAsync(fx, r.W, RecordClosed, f1));
        await R9Calc.OkAsync(await r.Hannah.Client.GetAsync($"{PackRecords}/{f1}"), "NC1");
        var bWo = await OrderAsync(fx, b);
        var bF = await FindingAsync(b, bWo);
        await CloseWithCloseoutAsync(fx, b, bWo);
        await R9Calc.OkAsync(await NoteAsync(b.Hannah.Client, bF, "Bravo lamp replaced"), "Bravo note");
        await R9Calc.OkAsync(await StatusAsync(b.Hannah.Client, bF, "closed"), "NC2: Bravo closes its own finding");
    }

    [Fact] // HCF-38-AC6 (D4a): with F-1 open, WO-4412 completes through its closeout normally; only F-1's own close is gated
    public async Task HCF38_AC6_GivenOpenFinding_WhenOrderCompleted_ThenNotBlocked()
    {
        var r = await R4WorldAsync(fx, "38a6");
        var wo = await OrderAsync(fx, r);
        var f1 = await FindingAsync(r, wo);
        var done = await Run3.R6aQa.CompleteViaCloseoutAsync(r.Admin, wo);
        Assert.True(done.IsSuccessStatusCode, $"the order completes with the finding open: {(int)done.StatusCode} {await TextAsync(done)}");
        Assert.Equal("open", await StatusOfAsync(fx, r.Org, f1));
    }

    // ============================================================================ HCF-42

    private async Task<(R4W R, Guid F1)> ClosedFindingAsync(string key)
    {
        var r = await R4WorldAsync(fx, key);
        var wo = await OrderAsync(fx, r);
        var f1 = await FindingAsync(r, wo);
        await CloseWithCloseoutAsync(fx, r, wo);
        await R9Calc.OkAsync(await NoteAsync(r.Hannah.Client, f1, "Lamp replaced, sign tested"), "note");
        await R9Calc.OkAsync(await StatusAsync(r.Hannah.Client, f1, "closed"), "close F-1");
        return (r, f1);
    }

    [Fact] // HCF-42-AC1: closed F-1: editing the due date is 409 record_sealed and setting it back to open is 409 record_sealed_regulated; unchanged; the reopen refusal is audited
    public async Task HCF42_AC1_GivenClosedFinding_WhenEditOrReopen_ThenRefused()
    {
        var (r, f1) = await ClosedFindingAsync("42a1");
        var due = (string?)(await FieldsOfAsync(fx, r.Org, f1))["licensee_due_date"];
        await R9Calc.RefusedAsync(await PatchAsync(r.Hannah.Client, f1, new() { ["licensee_due_date"] = Dy(12, 9) }), 409, null, null, "edit of a sealed finding");
        var seq = await R12Rec.SeqAsync(fx, r.Org);
        await R9Calc.RefusedAsync(await StatusAsync(r.Hannah.Client, f1, "open"), 409, "record_sealed_regulated", null, "reopen through the status route");
        Assert.NotEmpty(await R12Rec.AuditSinceAsync(fx, r.Org, seq));
        Assert.Equal("closed", await StatusOfAsync(fx, r.Org, f1));
        Assert.Equal(due, (string?)(await FieldsOfAsync(fx, r.Org, f1))["licensee_due_date"]);
    }

    [Fact] // HCF-42-AC2: a dated field_change addendum (reason "Agency extended the date") keeps the original due date visible beside it
    public async Task HCF42_AC2_GivenClosedFinding_WhenAddendum_ThenOriginalKept()
    {
        var (r, f1) = await ClosedFindingAsync("42a2");
        var due = (string?)(await FieldsOfAsync(fx, r.Org, f1))["licensee_due_date"];
        Assert.True((await AddendumAsync(r.Hannah.Client, f1, "licensee_due_date", Dy(12, 19), "Agency extended the date")).IsSuccessStatusCode, "the addendum is accepted");
        Assert.Equal(due, (string?)(await FieldsOfAsync(fx, r.Org, f1))["licensee_due_date"]);
        Assert.Equal(1L, await AddendaAsync(fx, r.Org, f1));
    }

    [Fact] // HCF-42-AC5: Bravo's administrator adding an addendum to Alpha's F-1: the unknown-id 404 body, nothing written; Hannah's addendum sent three times with OP-42: one addendum and one audit row (NC1); NC2 Bravo adds one to its own
    public async Task HCF42_AC5_GivenBravoAndReplay_WhenAddendum_Then404AndOne()
    {
        var (r, f1) = await ClosedFindingAsync("42a5");
        var b = await BravoR4Async(fx, "42a5");
        var seq = await R12Rec.SeqAsync(fx, r.Org);
        await SameNotFoundAsync(() => AddendumAsync(b.Admin, Guid.CreateVersion7(), "licensee_due_date", Dy(12, 19), "Bravo change"),
            () => AddendumAsync(b.Admin, f1, "licensee_due_date", Dy(12, 19), "Bravo change"), "Bravo adds an addendum to F-1");
        Assert.Equal(0L, await AlphaWritesAsync(fx, r.Org, seq));
        var op = Guid.NewGuid().ToString();
        for (var n = 0; n < 3; n++) Assert.True((await AddendumAsync(r.Hannah.Client, f1, "licensee_due_date", Dy(12, 19), "Agency extended the date", op)).IsSuccessStatusCode, $"send {n + 1}");
        Assert.Equal(1L, await AddendaAsync(fx, r.Org, f1));
        Assert.Equal(1L, await AddendumAuditsAsync(fx, r.Org, f1));
        var own = await FiledAgencyAsync(fx, b, await CertificateAsync(fx, b.W));
        Assert.True((await AddendumAsync(b.Hannah.Client, own, "inspector", "Inspector R. Vale (corrected)", "Name spelled wrong")).IsSuccessStatusCode, "NC2");
    }
}
