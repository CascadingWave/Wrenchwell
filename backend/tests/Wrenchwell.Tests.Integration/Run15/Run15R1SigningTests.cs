using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R1 signing write paths (QA, red first): REC-02 (content version), REC-05 (label snapshot, defect D3), REC-07 (print), REC-08 (meaning
/// list, defect D4), REC-09 (policy fields), REC-11 (PD2 Option A freeze, F1604), REC-13 (work-order source refusal). Every new write path has a
/// red-first case, a cross-organization case (another organization's id = the random-id 404) and a replay or concurrency case. Helpers: R15.
/// Not tested here (reason): REC-02-AC1's second half (adopting content version 2 needs a second pack content version of the shared test_pack;
/// the column read is proven on version 1, the adopt flow is Run 14's), REC-02-AC3 (forcing another organization's version id into an insert
/// needs a service seam: the id is never input, so the API cannot carry it; Gate 4 review), the certification and permit-slot insert sites of
/// REC-05-AC3 (the structural writer scan REC05_AC3 pins all of them), REC-09-AC1's dialog (frontend ng test).
/// </summary>
public sealed class Run15R1SigningTests(TestDatabase fx)
{
    private sealed record W(R9Calc.Ctx X, R2Pack.Person Dana, R2Pack.Person Lena, R2Pack.Person Owen);

    private async Task<W> WorldAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(8);
        return new W(x, await SignerAsync(fx, x, "Dana"), await SignerAsync(fx, x, "Lena"), await SignerAsync(fx, x, "Owen"));
    }

    private async Task<Guid> PackVersionIdAsync(string pack, string version)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        return await Sql.ScalarAsync<Guid>(owner, "SELECT v.id FROM platform.pack_content_version v JOIN platform.pack p ON p.id = v.pack_id WHERE p.code = @c AND v.version = @v",
            ("c", pack), ("v", version));
    }

    // ============================================================================ REC-02

    [Fact] // REC-02-AC1: Dana's slot signature stores content_version_id = the in-force test_pack content version (1) and the records.signature.signed payload carries content_version; today the column is absent / null
    public async Task REC02_AC1_GivenPackOn_WhenSlotSigned_ThenContentVersionStoredAndAudited()
    {
        var w = await WorldAsync("r15-02a1");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "RR-1");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, rec, 1);
        var sig = await SigIdAsync(fx, w.X.Org, rec, 1);
        var row = await RowAsync(fx, w.X.Org, "record_signature", sig);
        Assert.Equal(await PackVersionIdAsync(R2Pack.PackCode, "1"), R9Calc.G(row, "content_version_id"));
        Assert.Contains("content_version", await R2Pack.AuditTextAsync(fx, w.X.Org, Signed, sig) + await AuditTextAboutAsync(fx, w.X.Org, Signed, rec), StringComparison.Ordinal);
    }

    [Fact] // REC-02-AC2: a work-order step signed with regulated_records off stores content_version_id null (a core subject; RC13); the column exists on app.signature
    public async Task REC02_AC2_GivenRegulatedRecordsOff_WhenStepSigned_ThenContentVersionNull()
    {
        var x = await WoQa.SetupAsync(fx, "r15-02a2");
        await R4bQa.SignatureRulesAsync(fx, x, throttleCount: 10, noticeCount: 10);
        var tec = await R4bQa.PersonAsync(fx, x, "TEC", "dana", false, x.O.Org.SiteId);
        var (t, _) = await R4bQa.TemplateAsync(x, "R15 step " + Hex(4), [R4aQa.Step("check", "Guard refitted"), R4aQa.Step("signature", "Technician sign-off", meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, tec.Id);
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start");
        var step = await R4aQa.StepIdAsync(x.Admin, wo, "Technician sign-off");
        var sig = WoQa.Id(await R4bQa.SignedAsync(await R4bQa.SignStepAsync(tec.Client, step), "sign the step"));
        var row = await RowAsync(fx, x.Org, "signature", sig);
        Assert.True(row.ContainsKey("content_version_id"), "app.signature has content_version_id (M264)");
        Assert.Null(R9Calc.S(row, "content_version_id"));
    }

    // ============================================================================ REC-05 (defect D3)

    [Fact] // REC-05-AC2 (red first, defect D3; spec 11 item 3): slot 2 signed with meaning reviewed (label "Reviewed"); an administrator relabels the value "Checked (QA)": RR-1's list, print and row still show "Reviewed", RR-2 signed after shows "Checked (QA)"; today the pack views read the live label
    public async Task REC05_AC2_D3_GivenRelabelledMeaning_WhenOldSignatureRead_ThenStoredLabelShown()
    {
        var w = await WorldAsync("r15-05a2");
        var rr1 = await SlottedAsync(w.Dana.Client, w.X, "RR-1");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, rr1, 1);
        await SignOkAsync(fx, w.Lena, rr1, 2);
        var s2 = await SigIdAsync(fx, w.X.Org, rr1, 2);
        Assert.Equal("Reviewed", R9Calc.S(await RowAsync(fx, w.X.Org, "record_signature", s2), "meaning_label"));

        await RelabelAsync(fx, w.X, "reviewed", "Checked (QA)");
        var listed = (await R9Calc.ListAsync(w.X.AdminA, SignaturesPath(rr1))).Single(r => R9Calc.G(r, "id") == s2);
        Assert.Equal("Reviewed", R9Calc.S(listed, "meaningLabel"));
        var print = await R9Calc.OkAsync(await PrintAsync(w.X.AdminA, rr1), "print RR-1");
        Assert.Equal("Reviewed", R9Calc.S(Arr(print, "signatures").Single(s => (int?)s["slotNo"] == 2), "meaningLabel"));
        Assert.Equal("Reviewed", R9Calc.S(await RowAsync(fx, w.X.Org, "record_signature", s2), "meaning_label"));

        Now = Day16(10);
        var rr2 = await SlottedAsync(w.Dana.Client, w.X, "RR-2");
        await SignOkAsync(fx, w.Dana, rr2, 1);
        await SignOkAsync(fx, w.Lena, rr2, 2);
        Assert.Equal("Checked (QA)", R9Calc.S(await RowAsync(fx, w.X.Org, "record_signature", await SigIdAsync(fx, w.X.Org, rr2, 2)), "meaning_label"));
    }

    [Fact] // REC-05-AC3 (API half): every new signature row carries a non-null label snapshot on the slot path and the record-level path
    public async Task REC05_AC3_GivenSlotAndRecordLevelSignatures_WhenRowsRead_ThenLabelSnapshot()
    {
        var w = await WorldAsync("r15-05a3");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "RR-1");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, rec, 1);
        Assert.Equal("Authored", R9Calc.S(await RowAsync(fx, w.X.Org, "record_signature", await SigIdAsync(fx, w.X.Org, rec, 1)), "meaning_label"));
        var ca = R9Calc.Id(await R2Pack.CorrectiveActionAsync(w.Dana.Client, w.X, "CA-0501"));
        await R9Calc.OkAsync(await R2Pack.SignAsync(w.Dana.Client, ca, "approved", fx.Password), "record-level sign");
        var label = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(meaning_label, '') FROM app.record_signature WHERE pack_record_id = @r", ("r", ca)));
        Assert.Equal("Approved", label);
    }

    [Fact] // REC-05-AC4: Nadia (Bravo) verifies an Alpha signature id: the random-id 404; Dana signs the same slot twice with one operation id: the replay returns the first signature and writes no second row
    public async Task REC05_AC4_GivenReplayAndForeignCaller_WhenSigned_ThenOneRowAndSame404()
    {
        var w = await WorldAsync("r15-05a4");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "RR-1");
        Now = Day16(9);
        var op = Guid.NewGuid().ToString();
        var first = await R9Calc.OkAsync(await SignAsync(fx, w.Dana, rec, 1, op: op), "sign");
        var again = await R9Calc.OkAsync(await SignAsync(fx, w.Dana, rec, 1, op: op), "replay");
        Assert.Equal(R9Calc.Id(first), R9Calc.Id(again));
        Assert.Equal(1L, await RecSigCountAsync(fx, w.X.Org, rec));
        var b = await OrgAsync(fx, "r15-05a4b");
        Assert.Equal(await NotFoundAsync(await VerifyRecAsync(b.AdminA, Guid.CreateVersion7()), "random"), await NotFoundAsync(await VerifyRecAsync(b.AdminA, R9Calc.Id(first)), "Nadia"));
    }

    // ============================================================================ REC-07 (print)

    [Fact] // REC-07-AC1 (red first): RR-3 with three slots signed by Dana (authored), Lena (reviewed) and Owen (approved): the print page lists three blocks in slot order, each with printed name, time, meaning label and level, and records.packrecord.printed is written; today only the newest signer and no meaning
    public async Task REC07_AC1_GivenThreeSlotsSigned_WhenPrinted_ThenThreeBlocksInSlotOrder()
    {
        var w = await WorldAsync("r15-07a1");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "RR-3");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, rec, 1);
        await SignOkAsync(fx, w.Lena, rec, 2);
        await SignOkAsync(fx, w.Owen, rec, 3);
        var before = await AuditCountAsync(fx, w.X.Org, Printed);
        var print = await R9Calc.OkAsync(await PrintAsync(w.X.AdminA, rec), "Sam prints RR-3");
        var blocks = Arr(print, "signatures");
        Assert.Equal([1, 2, 3], blocks.Select(b => (int?)b["slotNo"] ?? 0));
        Assert.Equal([w.Dana.Name, w.Lena.Name, w.Owen.Name], blocks.Select(b => R9Calc.S(b, "signerName")));
        Assert.Equal(["Authored", "Reviewed", "Approved"], blocks.Select(b => R9Calc.S(b, "meaningLabel")));
        Assert.All(blocks, b => Assert.Equal("simple", R9Calc.S(b, "level")));
        Assert.All(blocks, b => Assert.False(string.IsNullOrEmpty(R9Calc.S(b, "signedAt"))));
        Assert.Equal(before + 1, await AuditCountAsync(fx, w.X.Org, Printed));
    }

    [Fact] // REC-07-AC4: Nadia opens the print page for the Alpha id: the random-id 404; Sam's two opens with one operation id each write a printed row (a read is not deduplicated) and show identical signature blocks
    public async Task REC07_AC4_GivenForeignCallerAndRepeat_WhenPrinted_ThenSame404AndTwoRows()
    {
        var w = await WorldAsync("r15-07a4");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "RR-3");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, rec, 1);
        var b = await OrgAsync(fx, "r15-07a4b");
        Assert.Equal(await NotFoundAsync(await PrintAsync(b.AdminA, Guid.CreateVersion7()), "random"), await NotFoundAsync(await PrintAsync(b.AdminA, rec), "Nadia prints Alpha"));
        var before = await AuditCountAsync(fx, w.X.Org, Printed);
        var one = await R9Calc.OkAsync(await PrintAsync(w.X.AdminA, rec), "print 1");
        var two = await R9Calc.OkAsync(await PrintAsync(w.X.AdminA, rec), "print 2");
        Assert.Equal(before + 2, await AuditCountAsync(fx, w.X.Org, Printed));
        Assert.Equal(one["signatures"]?.ToJsonString(), two["signatures"]?.ToJsonString());
        Assert.Single(Arr(one, "signatures"));
    }

    // ============================================================================ REC-08 (meanings; defect D4)

    [Fact] // REC-08-AC1: slot 2 stores its own meaning: no meaning and "reviewed" store reviewed; "review" on another record is refused 422 signature_meaning_not_allowed with no row
    public async Task REC08_AC1_GivenSlotMeaning_WhenSignedWithOtherMeaning_Then422()
    {
        var w = await WorldAsync("r15-08a1");
        var rr1 = await SlottedAsync(w.Dana.Client, w.X, "RR-1");
        var rr2 = await SlottedAsync(w.Dana.Client, w.X, "RR-2");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, rr1, 1);
        await SignOkAsync(fx, w.Dana, rr2, 1);
        var ok = await R9Calc.OkAsync(await SignAsync(fx, w.Lena, rr1, 2, meaning: "reviewed"), "slot 2 with its own meaning");
        Assert.Equal("reviewed", R9Calc.S(ok, "meaning"));
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Lena, rr2, 2, meaning: "review"), 422, MeaningNotAllowed, null, "slot 2 with another meaning");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rr2, 2));
    }

    [Fact] // REC-08-AC2 (F1618: a pack-added value): reviewed set inactive; Lena's slot 2 on RR-2 is refused 422 signature_meaning_retired naming "Reviewed" with one records.signature.refused row and no signature; RR-1 still shows its meaning and label; today the signing proceeds
    public async Task REC08_AC2_GivenRetiredMeaning_WhenSlotSigned_Then422RetiredAndOldReadable()
    {
        var w = await WorldAsync("r15-08a2");
        var rr1 = await SlottedAsync(w.Dana.Client, w.X, "RR-1");
        var rr2 = await SlottedAsync(w.Dana.Client, w.X, "RR-2");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, rr1, 1);
        await SignOkAsync(fx, w.Lena, rr1, 2);
        await SignOkAsync(fx, w.Dana, rr2, 1);
        await DeactivateAsync(fx, w.X, "reviewed");

        var before = await AuditAboutAsync(fx, w.X.Org, Refused, rr2);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Lena, rr2, 2), 422, MeaningRetired, "Reviewed", "slot 2 with a retired meaning");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rr2, 2));
        Assert.Equal(before + 1, await AuditAboutAsync(fx, w.X.Org, Refused, rr2));
        var old = (await R9Calc.ListAsync(w.X.AdminA, SignaturesPath(rr1))).Single(r => (int?)r["slotNo"] == 2);
        Assert.Equal("reviewed", R9Calc.S(old, "meaning"));
        Assert.Equal("Reviewed", R9Calc.S(old, "meaningLabel"));
    }

    [Fact] // REC-08-AC3 (red first, defect D4; spec 11 item 4): on a no-slot type the record-level path refuses free text and an inactive code with 422 signature_meaning_not_allowed and no row; the active code acknowledged is stored with its label snapshot; today the free text is stored as the meaning
    public async Task REC08_AC3_D4_GivenRecordLevelPath_WhenFreeTextOrInactiveCode_Then422AndListCodeStored()
    {
        var w = await WorldAsync("r15-08a3");
        var ca = R9Calc.Id(await R2Pack.CorrectiveActionAsync(w.Dana.Client, w.X, "CA-0801"));
        Now = Day16(9);
        await R9Calc.RefusedAsync(await R2Pack.SignAsync(w.Dana.Client, ca, "I approve this and accept the risk", fx.Password), 422, MeaningNotAllowed, null, "free text meaning");
        Assert.Equal(0L, await RecSigCountAsync(fx, w.X.Org, ca));
        await DeactivateAsync(fx, w.X, "responsible");
        await R9Calc.RefusedAsync(await R2Pack.SignAsync(w.Dana.Client, ca, "responsible", fx.Password), 422, MeaningNotAllowed, null, "inactive list code");
        Assert.Equal(0L, await RecSigCountAsync(fx, w.X.Org, ca));
        await R9Calc.OkAsync(await R2Pack.SignAsync(w.Dana.Client, ca, "ACKNOWLEDGED", fx.Password), "active list code (case-insensitive)");
        var row = await fx.AsAppAsync(w.X.Org, c => Sql.RowsAsync(c, "SELECT meaning, coalesce(meaning_label, '') FROM app.record_signature WHERE pack_record_id = @r", ("r", ca)));
        Assert.Equal(["acknowledged|Acknowledged"], row);
    }

    [Fact] // REC-08-AC4: Mara adds the customer meaning "Lab release"; Dana's record-level signature with lab_release stores the code and the label; Nadia (Bravo) lists her own meaning list only (no lab_release)
    public async Task REC08_AC4_GivenCustomerMeaning_WhenSigned_ThenCodeAndLabelStoredAndBravoUnaffected()
    {
        var w = await WorldAsync("r15-08a4");
        var list = (await MeaningAsync(fx, w.X.Org, "approved")).List;
        await R9Calc.OkAsync(await w.X.AdminA.PostAsync($"{R2Pack.V1}/config/lists/{list}/values", new { code = "lab_release", label = "Lab release", sortOrder = (int?)null, note = "Customer meaning (QA)" }), "add Lab release");
        var ca = R9Calc.Id(await R2Pack.CorrectiveActionAsync(w.Dana.Client, w.X, "CA-0802"));
        Now = Day16(9);
        await R9Calc.OkAsync(await R2Pack.SignAsync(w.Dana.Client, ca, "lab_release", fx.Password), "sign with Lab release");
        var row = await fx.AsAppAsync(w.X.Org, c => Sql.RowsAsync(c, "SELECT meaning, coalesce(meaning_label, '') FROM app.record_signature WHERE pack_record_id = @r", ("r", ca)));
        Assert.Equal(["lab_release|Lab release"], row);
        var b = await OrgAsync(fx, "r15-08a4b");
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.config_list_value WHERE code = 'lab_release'"));
    }

    [Fact] // REC-08-AC5: a retire and a signing of the same slot meaning at the same instant: either the signature is written with its stored label, or it is refused signature_meaning_retired; never a signature without a label
    public async Task REC08_AC5_GivenConcurrentRetireAndSign_WhenBothArrive_ThenOneOfTwoOutcomes()
    {
        var w = await WorldAsync("r15-08a5");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "RR-1");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, rec, 1);
        var v = await MeaningAsync(fx, w.X.Org, "reviewed");
        var sign = SignAsync(fx, w.Lena, rec, 2);
        var retire = w.X.AdminA.PostAsync($"{R2Pack.V1}/config/values/{v.Id}/deactivate", new { note = "Retired (QA)" });
        await Task.WhenAll(sign, retire);
        var res = await sign;
        if (Is2xx(res))
        {
            Assert.Equal("Reviewed", await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(meaning_label, '') FROM app.record_signature WHERE pack_record_id = @r AND slot_no = 2", ("r", rec))));
        }
        else
        {
            await R9Calc.RefusedAsync(res, 422, MeaningRetired, null, "retire first");
            Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec, 2));
        }

        Assert.Equal(0L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.record_signature WHERE meaning_label IS NULL AND signed_at > now() - interval '1 hour'"));
    }

    // ============================================================================ REC-09 (policy fields)

    [Fact] // REC-09-AC1 (API half; Q4): the slot policy read gains signerName (the caller), recordVersion, recordTitle, contentSummary (no field values), statement (null: no supplied statement in force) and meanings [{code, label}] of active values
    public async Task REC09_AC1_GivenSlotPolicy_WhenRead_ThenSigningScreenFields()
    {
        var w = await WorldAsync("r15-09a1");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "RR-4", "worn seal on line 2");
        var policy = await R9Calc.OkAsync(await w.Dana.Client.GetAsync($"{PackRecords}/{rec}/signature-policy?slotNo=1"), "policy");
        Assert.Equal(w.Dana.Name, R9Calc.S(policy, "signerName"));
        Assert.Equal(await VersionAsync(w.Dana.Client, rec), (int?)policy["recordVersion"]);
        Assert.Equal("RR-4", R9Calc.S(policy, "recordTitle"));
        Assert.True(policy["contentSummary"] is not null, "contentSummary: " + policy.ToJsonString());
        Assert.DoesNotContain("worn seal on line 2", policy["contentSummary"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.True(policy.ContainsKey("statement") && policy["statement"] is null, "no supplied statement: statement is null, never placeholder text");
        var meanings = Arr(policy, "meanings");
        Assert.Contains(meanings, m => R9Calc.S(m, "code") == "authored" && R9Calc.S(m, "label") == "Authored");
    }

    [Fact] // REC-09-AC3: Dana edits RR-4 before any slot is signed while Lena holds version 1: Lena's submit is 409 record_version_changed with no row; Nadia's policy read of the Alpha record is the random-id 404
    public async Task REC09_AC3_GivenStaleVersionAndForeignCaller_WhenSubmitted_Then409And404()
    {
        var w = await WorldAsync("r15-09a3");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "RR-4");
        var held = await VersionAsync(w.Lena.Client, rec);
        var view = await R2Pack.GetAsync(w.Dana.Client, rec);
        await R9Calc.OkAsync(await R2Pack.PatchAsync(w.Dana.Client, rec, new() { ["root_cause"] = "worn seal and cracked housing" }, R2Pack.RowVersion(view)), "edit before signing");
        Now = Day16(9);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Dana, rec, 1, version: held), 409, VersionChanged, null, "stale version");
        Assert.Equal(0L, await RecSigCountAsync(fx, w.X.Org, rec));
        var b = await OrgAsync(fx, "r15-09a3b");
        Assert.Equal(await NotFoundAsync(await b.AdminA.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}/signature-policy?slotNo=1"), "random"),
            await NotFoundAsync(await b.AdminA.GetAsync($"{PackRecords}/{rec}/signature-policy?slotNo=1"), "Nadia"));
    }

    // ============================================================================ REC-11 (PD2 Option A, F1604)

    [Fact] // REC-11-AC1: on a Run 9 type (no layout) Dana signs slot 1 of RN-1; her edit before slot 2 is refused 409 record_partially_signed with exactly one records.regulatedaction.refused row naming Dana and the actor kind; the version stays and signedVersionCurrent stays true; before this round the edit was accepted
    public async Task REC11_AC1_GivenRun9TypeSlotSigned_WhenEdited_Then409PartiallySigned()
    {
        var w = await WorldAsync("r15-11a1");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "RN-1");
        Now = Day16(9);
        await SignOkAsync(fx, w.Dana, rec, 1);
        var version = await VersionAsync(w.Dana.Client, rec);
        var seq = await Wrenchwell.Tests.Integration.Run12.R12Rec.SeqAsync(fx, w.X.Org);
        var view = await R2Pack.GetAsync(w.Dana.Client, rec);
        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(w.Dana.Client, rec, new() { ["root_cause"] = "operator error" }, R2Pack.RowVersion(view)), 409, PartiallySigned, null, "edit after slot 1");
        var rows = await Wrenchwell.Tests.Integration.Run12.R12Rec.AuditSinceAsync(fx, w.X.Org, seq);
        Assert.True(rows.Count(r => r.StartsWith(RegulatedRefused + "|", StringComparison.Ordinal)) == 1, "one refusal row: " + string.Join(" || ", rows));
        var refusal = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT actor_id::text || '|' || coalesce(actor_kind, '') FROM audit.audit_event WHERE action = @a AND seq > @s ORDER BY seq LIMIT 1", ("a", RegulatedRefused), ("s", seq)));
        Assert.Equal($"{w.Dana.Id}|user", refusal);
        var after = await R2Pack.GetAsync(w.Dana.Client, rec);
        Assert.Equal(version, (int)after["recordVersion"]!);
        Assert.Equal("worn seal", R2Pack.Field(after, "root_cause"));
        var sig = R1b.Items(after, "signatures").Single();
        Assert.True((bool?)sig["signedVersionCurrent"] == true, sig.ToJsonString());
    }

    [Fact] // F1604 (record-level path): a Run 9 type signed on the record-level path refuses an edit the same way (409 record_partially_signed, one refusal row)
    public async Task REC11_F1604_GivenRecordLevelSignature_WhenEdited_Then409PartiallySigned()
    {
        var w = await WorldAsync("r15-11f");
        var ca = R9Calc.Id(await R2Pack.CorrectiveActionAsync(w.Dana.Client, w.X, "CA-1101"));
        Now = Day16(9);
        await R9Calc.OkAsync(await R2Pack.SignAsync(w.Dana.Client, ca, "approved", fx.Password), "record-level sign");
        var before = await AuditCountAsync(fx, w.X.Org, RegulatedRefused);
        var view = await R2Pack.GetAsync(w.Dana.Client, ca);
        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(w.Dana.Client, ca, new() { ["cause"] = "Seal cracked" }, R2Pack.RowVersion(view)), 409, PartiallySigned, null, "edit after the record-level signature");
        Assert.Equal(before + 1, await AuditCountAsync(fx, w.X.Org, RegulatedRefused));
    }

    [Fact] // REC-11-AC3: the same slot 1 signing sent three times with OP-9 (two at the same instant) leaves one signature (replays return it); Lena and Owen sign slot 2 at the same instant: one wins, the other 409 signature_already_signed
    public async Task REC11_AC3_GivenReplayAndParallelSigners_WhenSigned_ThenOneRowEach()
    {
        var w = await WorldAsync("r15-11a3");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "RN-1");
        Now = Day16(9);
        var op = Guid.NewGuid().ToString();
        var body = SigBody(1, await VersionAsync(w.Dana.Client, rec), fx.Password, null);
        var first = await R9Calc.OkAsync(await PostSigAsync(w.Dana.Client, rec, body, op), "sign OP-9");
        var replays = await Task.WhenAll(PostSigAsync(w.Dana.Client, rec, body, op), PostSigAsync(w.Dana.Client, rec, body, op));
        foreach (var r in replays) Assert.Equal(R9Calc.Id(first), R9Calc.Id(await R9Calc.OkAsync(r, "replay")));
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, rec, 1));

        var v = await VersionAsync(w.Lena.Client, rec);
        var both = await Task.WhenAll(PostSigAsync(w.Lena.Client, rec, SigBody(2, v, fx.Password, null)), PostSigAsync(w.Owen.Client, rec, SigBody(2, v, fx.Password, null)));
        Assert.Equal(1, both.Count(Is2xx));
        var loser = both.Single(r => !Is2xx(r));
        await R9Calc.RefusedAsync(loser, 409, AlreadySigned, null, "the second signer of slot 2");
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, rec, 2));
    }

    [Fact] // REC-11-AC4: Nadia edits and signs the Alpha record by id: the random-id 404 and nothing changes
    public async Task REC11_AC4_GivenForeignCaller_WhenEditingOrSigning_ThenSame404()
    {
        var w = await WorldAsync("r15-11a4");
        var rec = await SlottedAsync(w.Dana.Client, w.X, "RN-1");
        var b = await OrgAsync(fx, "r15-11a4b");
        var nadia = await SignerAsync(fx, b, "Nadia");
        Now = Day16(9);
        var unknown = await NotFoundAsync(await R2Pack.PatchAsync(nadia.Client, Guid.CreateVersion7(), new() { ["root_cause"] = "x" }, 1), "random edit");
        Assert.Equal(unknown, await NotFoundAsync(await R2Pack.PatchAsync(nadia.Client, rec, new() { ["root_cause"] = "x" }, 1), "Nadia edits Alpha"));
        Assert.Equal(await NotFoundAsync(await PostSigAsync(nadia.Client, Guid.CreateVersion7(), SigBody(1, 1, fx.Password, null)), "random sign"),
            await NotFoundAsync(await PostSigAsync(nadia.Client, rec, SigBody(1, 1, fx.Password, null)), "Nadia signs Alpha"));
        Assert.Equal(0L, await RecSigCountAsync(fx, w.X.Org, rec));
        Assert.Equal("worn seal", R2Pack.Field(await R2Pack.GetAsync(w.Dana.Client, rec), "root_cause"));
    }

    // ============================================================================ REC-13 (work-order source refusal)

    private async Task<(WoQa.Ctx X, R4bQa.Person Tec, Guid Step)> StepAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        await R4bQa.SignatureRulesAsync(fx, x, throttleCount: 10, noticeCount: 10);
        var tec = await R4bQa.PersonAsync(fx, x, "TEC", "dana", false, x.O.Org.SiteId);
        var (t, _) = await R4bQa.TemplateAsync(x, "R15 source " + Hex(4), [R4aQa.Step("check", "Guard refitted"), R4aQa.Step("signature", "Technician sign-off", meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, tec.Id);
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start");
        return (x, tec, await R4aQa.StepIdAsync(x.Admin, wo, "Technician sign-off"));
    }

    [Fact] // REC-13-AC2 (red first): Dana's person actor carrying the refused source rule signs the work-order step through SignatureService.SignAsync: 403 signature_human_only, workorders.signature.refused written in its own unit naming the source, no signature row; today the step signing proceeds (it fails later on the session, never human_only)
    public async Task REC13_AC2_GivenPersonWithRuleSource_WhenStepSigned_Then403HumanOnlyAndAudited()
    {
        var (x, tec, step) = await StepAsync("r15-13a2");
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.signature.refused'");
        var ex = await InvokeAsActorAsync(x.Org, ActorKind.User, tec.Id, "rule", "SignatureService", "SignAsync", null,
            new { subjectType = "work_order_step", subjectId = step, meaning = "Completed", credential = fx.Password });
        Assert.True(IsHumanOnly(ex), $"a person under the refused source rule is refused human_only: {ex?.GetType().Name} {(ex as CodedException)?.Code} {ex?.Message}");
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, x.Org, step));
        Assert.Equal(before + 1, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.signature.refused'"));
        var payload = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(new_value::text, '') || ' ' || coalesce(source, '') FROM audit.audit_event WHERE action = 'workorders.signature.refused' ORDER BY seq DESC LIMIT 1"));
        Assert.Contains("rule", payload, StringComparison.Ordinal);
        Assert.DoesNotContain(fx.Password, payload, StringComparison.Ordinal);
    }

    [Fact] // REC-13-AC2 control: the same call with an ordinary person source (ui) is never refused human_only (it may stop on the session)
    public async Task REC13_AC2_Control_GivenPersonWithUiSource_WhenStepSigned_ThenNotHumanOnly()
    {
        var (x, tec, step) = await StepAsync("r15-13c");
        var ex = await InvokeAsActorAsync(x.Org, ActorKind.User, tec.Id, "ui", "SignatureService", "SignAsync", null,
            new { subjectType = "work_order_step", subjectId = step, meaning = "Completed", credential = fx.Password });
        Assert.False(IsHumanOnly(ex), $"a person source is not refused human_only: {ex?.Message}");
    }

    [Theory] // REC-13-AC1 (slot path): a person under each refused source is refused 403 on the slot path and nothing is stored; on main the session check answers first (Unauthenticated): finding for the Developer (the slot path refuses the source only after the session, or not at all)
    [InlineData("rule")]
    [InlineData("import_batch")]
    [InlineData("sync")]
    [InlineData("ai")]
    public async Task REC13_AC1_GivenPersonWithRefusedSource_WhenSlotSigned_ThenRefused(string source)
    {
        var w = await WorldAsync("r15-13a1-" + source[..2]);
        var rec = await SlottedAsync(w.Dana.Client, w.X, "RR-1");
        var ex = await InvokeAsActorAsync(w.X.Org, ActorKind.User, w.Dana.Id, source, "RecordSignatureService", "SignAsync", rec, new { slotNo = 1, recordVersion = 1, password = fx.Password });
        Assert.True(ex is CodedException { Status: 403 } c && (c.Code == HumanOnly || c.Code == "regulated_action_person_only"), $"{source}: {ex?.GetType().Name} {(ex as CodedException)?.Code} {ex?.Message}");
        Assert.Equal(0L, await RecSigCountAsync(fx, w.X.Org, rec));
    }
}
