using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15d;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R4 REC-53 (classification note: two protected settings and the definitions notice; RC2, RS-3), REC-51 (imported records: the meaning
/// import_review, F1619) and REC-49 (AI never signs a Pack D record; PD21), QA red first. World: R15c E1 (regulated_records on, 2027-01-18).
/// The wording scan, the notice shape and the AI allow-list scan are structural (Run15RoundR4Tests). Not tested here (reason): the work order CSV
/// import with an unknown signer column (REC-51-AC1) is built and pinned by Run 3 ImportWorkOrderTests (unknown columns ignored with a warning,
/// imported orders closed, unsigned, kpi_excluded; M045 seal WW001), and R4 adds no code to it; the addendum signature of an imported order with
/// the new meaning rides the built work order addendum path (Run 3 SignatureTests) once the value is in the list, which is what REC51 pins.
/// Synthetic data.
/// </summary>
public sealed class Run15R4ClassificationGuardTests(TestDatabase fx)
{
    private Task<List<string>> SettingRowsAsync(Guid org, string key) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text, status, value, drafted_by::text, coalesce(approved_by::text, ''), (approved_at IS NOT NULL)::text
            FROM app.pack_site_setting WHERE pack_code = 'regulated_records' AND setting_key = @k ORDER BY drafted_at
            """, ("k", key)));

    [Fact] // REC-53-AC1 (red first): Ravi (A) drafts closed with a reason and a start date, his own approval is refused 409 setting_approver_must_differ, Priya (B) approves: the row shows drafted_by A, approved_by B and approved_at, the value in force is closed, drafted and approved are audited; Dana (no administer verb) drafting is refused 403
    public async Task REC53_AC1_GivenClassificationDraft_WhenSecondAdministratorApproves_ThenInForceAndAudited()
    {
        var w = await R15c.WorldAsync(fx, "r15-53a1");
        var draft = R9Calc.Id(await R9Calc.OkAsync(await R15b.DraftSettingAsync(w.X.AdminA, KeyClassification, null, "closed", "2027-01-18", "Counsel memo on system access, 2027-01 (QA)"), "draft closed"));
        await R9Calc.RefusedAsync(await R15b.ApproveSettingAsync(w.X.AdminA, draft), 409, "approver_must_differ", null, "Ravi approves his own draft");
        await R9Calc.OkAsync(await R15b.ApproveSettingAsync(w.X.AdminB, draft), "Priya approves");
        var row = (await SettingRowsAsync(w.X.Org, KeyClassification)).Single().Split('|');
        Assert.Equal("approved", row[1]);
        Assert.Contains("closed", row[2], StringComparison.Ordinal);
        Assert.Equal(w.X.AdminAId.ToString(), row[3]);
        Assert.True(row[4].Length > 0 && row[4] != row[3] && row[5] == "true", "approved by a different administrator, with a time: " + string.Join('|', row));
        Assert.True(await R9Calc.AuditAsync(fx, w.X.Org, SettingDrafted) >= 1 && await R9Calc.AuditAsync(fx, w.X.Org, SettingApproved) >= 1, "drafted and approved are audited");
        await R9Calc.RefusedAsync(await R15b.DraftSettingAsync(w.Dana.Client, KeyClassificationNote, null, "Closed system per our counsel (QA)", "2027-01-18", "Signer drafts (QA)"), 403, null, null, "a non-administrator drafts");
    }

    [Fact] // REC-53-AC2 / RC2 (red first): the settings read carries the notice regulated_records.system_definitions with both citations and the two settings with not_decided as the default; no definition text
    public async Task REC53_AC2_GivenSettingsRead_WhenNoticeShown_ThenCitationsAndDefaultNotDecided()
    {
        var w = await R15c.WorldAsync(fx, "r15-53a2");
        var text = System.Text.RegularExpressions.Regex.Unescape((await R9Calc.OkAsync(await w.X.AdminA.GetAsync(R15.Settings), "settings")).ToJsonString());
        foreach (var t in new[] { "regulated_records.system_definitions", "21 CFR 11.3(b)(4)", "21 CFR 11.3(b)(9)", KeyClassification, KeyClassificationNote, "not_decided" })
            Assert.Contains(t, text, StringComparison.Ordinal);
        Assert.DoesNotContain("environment in which", text, StringComparison.OrdinalIgnoreCase); // no definition text ships (RC2)
    }

    [Fact] // REC-53-AC3 (red first): Alpha's approved classification; Nadia (Bravo) reads not_decided for Bravo, never sees Alpha's row, and approving Alpha's draft id is the unknown 404
    public async Task REC53_AC3_GivenAlphaClassification_WhenBravoReadsAndApproves_ThenOwnDefaultAnd404()
    {
        var w = await R15c.WorldAsync(fx, "r15-53a3");
        var alpha = R9Calc.Id(await R9Calc.OkAsync(await R15b.DraftSettingAsync(w.X.AdminA, KeyClassification, null, "open", "2027-01-18", "Counsel memo on remote access (QA)"), "Alpha draft"));
        var b = await R15c.WorldAsync(fx, "r15-53a3b");
        var bravo = (await R9Calc.OkAsync(await b.X.AdminA.GetAsync(R15.Settings), "Bravo settings")).ToJsonString();
        Assert.Contains("not_decided", bravo, StringComparison.Ordinal);
        Assert.DoesNotContain(alpha.ToString(), bravo, StringComparison.OrdinalIgnoreCase);
        var res = await R15b.ApproveSettingAsync(b.X.AdminA, alpha);
        Assert.Equal(404, (int)res.StatusCode);
        Assert.Equal("draft", (await SettingRowsAsync(w.X.Org, KeyClassification)).Single().Split('|')[1]);
    }

    [Fact] // REC-51-AC2 / F1619 (red first): with the pack on the Signature meaning list carries import_review "Review of imported record" (pack-added, active); without the pack it is absent
    public async Task REC51_AC2_GivenPackOn_WhenMeaningsRead_ThenImportReviewListed()
    {
        var w = await R15c.WorldAsync(fx, "r15-51a2");
        var v = await R15.MeaningAsync(fx, w.X.Org, ImportReview);
        Assert.Equal(ImportReviewLabel, v.Label);
        var off = await R15c.WorldAsync(fx, "r15-51a2o", rrOn: false);
        Assert.Equal(0L, await fx.CountAsync(off.X.Org, """
            SELECT count(*) FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id WHERE l.name = 'Signature meaning' AND v.code = @c
            """, ("c", ImportReview)));
    }

    [Fact] // REC-49-AC1 / AC3 (guard): on a part11 slot of a Pack D world each non-person actor (AI, a person through ai, an API key, a rule, an import batch, a sync replay, a system job) is refused 403 at the record signing service with no signature stored; Nadia (Bravo) reading Alpha's record is the unknown 404
    public async Task REC49_AC1_GivenNonPersonActors_WhenSigningPart11Slot_ThenRefusedAndNothingStored()
    {
        var w = await R15c.WorldAsync(fx, "r15-49a1");
        var rec = await Part11RecordAsync(w.X, w.Dana.Client, "CA-49");
        await AssignAsync(w.X.AdminA, rec, 1, w.Dana.Id);
        foreach (var (kind, source, _) in R12Rec.NonPersons().Append((ActorKind.User, "ai", "user")))
        {
            var ex = await InvokeAsActorAsync(w.X.Org, kind, w.Dana.Id, source, "RecordSignatureService", "SignAsync", rec, new { slotNo = 1, recordVersion = 1, password = fx.Password });
            Assert.True(ex is CodedException { Status: 403 } c && (c.Code == HumanOnly || c.Code == "regulated_action_person_only"), $"{kind}/{source}: 403 human only, got {Show(ex)}");
        }

        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
        var b = await R15c.WorldAsync(fx, "r15-49a1b");
        Assert.Equal(await R12Rec.UnknownRecordAsync(b.X.AdminA), await R15.NotFoundAsync(await b.X.AdminA.GetAsync($"{PackRecords}/{rec}"), "Nadia reads Alpha's record"));
    }
}
