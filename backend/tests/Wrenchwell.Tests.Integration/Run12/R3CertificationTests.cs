using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Insp;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R3 (QA, red first): SAF-32 the certification record (Functional Spec Safety R3 3.2, 4 InspectionCertificationService; Addendum S5f,
/// S13, S27; forks F501, F502). The certification IS the slot 2 record_signature (no app.certification row); in its transaction the record is
/// locked (status locked, locked_at, closed_at, sealed), the open inspection task completes and the successor opens (due the inspection's
/// site-local date + 12 months); records.inspection.certified, records.packrecord.locked, records.packrecord.closed. Contract:
/// R12InspSupport.cs I4, I7. Red today: no lockout_inspection type, no successor, no certificate route.
/// </summary>
public sealed class R3CertificationTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Feb10 = Chi(2027, 2, 10, 13, 30);

    [Fact] // SAF-32-AC1: Bao certifies on 2027-02-10 15:42: one slot 2 signature (32-byte hash, sha256-jcs), locked and closed, the events, the task done and the successor due 2028-02-10
    public async Task SAF32_AC1_GivenCompleteRecord_WhenCertified_ThenLockedAndSuccessor()
    {
        var w = await WorldAsync(fx, "x-ac1");
        var rec = await RecordAsync(w, Feb10);
        await R3Sig.SignOkAsync(fx, w.Alice, rec, 1, what: "Alice acknowledges");
        await R3Sig.SignOkAsync(fx, w.Greg, rec, 1, what: "Greg acknowledges");
        Now = Chi(2027, 2, 10, 15, 42);
        await R3Sig.SignOkAsync(fx, w.Bao, rec, 2, what: "Bao certifies");

        var sig = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT octet_length(record_hash)::text, hash_alg FROM app.record_signature WHERE pack_record_id = @r AND slot_no = 2", ("r", rec)));
        Assert.Equal(["32|sha256-jcs"], sig);
        var row = await R12Rec.LockRowAsync(fx, w.Org, rec);
        Assert.True(row.Status == "locked" && row.LockedAt is not null && row.Closed && row.Sealed, $"locked and closed: {row}");
        Assert.Equal(await R3Sig.SigIdAsync(fx, w.Org, rec, 2), row.LockedBy);
        foreach (var e in new[] { Certified, R12Rec.Locked, PackClosed })
            Assert.True(await AuditNamingAsync(fx, w.Org, e, rec) == 1, $"{e} once");
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.certification"));
        Assert.Single(await TasksAsync(fx, w.Org, w.Headers), r => r.Split('|')[1] == "done");
        Assert.Equal("2028-02-10", (await OneTaskAsync(fx, w.Org, w.Headers))[2]);
    }

    [Fact] // SAF-32-AC2: PATCH 409 record_locked (text), reopen 409 record_sealed_regulated (text), no audit row for either; an addendum note is stored and /effective shows it
    public async Task SAF32_AC2_GivenCertified_WhenEditOrReopenOrAddendum_ThenLockedAndAddendumAccepted()
    {
        var w = await WorldAsync(fx, "x-ac2");
        var rec = await CertifiedAsync(fx, w, Feb10);
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        await R9Calc.RefusedAsync(await PatchFreshAsync(w.Bao.Client, rec, new() { ["result"] = "not_satisfactory" }), 409, R12Rec.RecordLocked, R12Rec.RecordLockedText, "edit");
        await R9Calc.RefusedAsync(await R2Pack.ReopenAsync(w.X.AdminA, rec), 409, "record_sealed_regulated", "A regulated record cannot be reopened.", "reopen");
        // Run 14 R6 (disclosed, Developer decision F1454, RS audit): a refused reopen of a regulated sealed record writes exactly one audited refusal row
        // (own unit); nothing else is written by the refused edit and reopen
        // Run 15 R6 (disclosed amendment, F1692): Run 15 R4 (REC-50, RC8; F1666 amended the sibling S5f/SAF18_AC2 pins) also audits the refused
        // locked edit with one records.regulatedaction.refused row (action edit, code record_locked): one row for the edit and one for the reopen
        var since = await R12Rec.AuditSinceAsync(fx, w.Org, seq);
        Assert.True(since.Count == 2 && since.All(s => s.StartsWith("records.regulatedaction.refused|", StringComparison.Ordinal))
                    && since.Count(s => s.Contains("\"action\": \"edit\"", StringComparison.Ordinal) && s.Contains("\"code\": \"record_locked\"", StringComparison.Ordinal)) == 1
                    && since.Count(s => s.Contains("\"action\": \"reopen\"", StringComparison.Ordinal) && s.Contains("\"code\": \"record_sealed_regulated\"", StringComparison.Ordinal)) == 1,
            "F1454 + REC-50: one refusal row for the edit and one for the reopen: " + string.Join(" || ", since));
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(w.Bao.Client, rec, null, null, "Press 5 removed from service 2027-06-01"), "addendum note");
        var eff = await R2Pack.EffectiveAsync(w.Bao.Client, rec);
        Assert.Contains("Press 5 removed from service 2027-06-01", eff.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("satisfactory", R2Pack.Field(eff, "result"));
    }

    [Theory] // SAF-32-AC3 / S27 / F502: a rule and an AI actor signing slot 2 are refused 403 regulated_action_person_only with one refusal row (actor kind); no signature
    [InlineData(ActorKind.Rule, "rule", "rule")]
    [InlineData(ActorKind.Ai, "ai", "ai")]
    public async Task SAF32_AC3_GivenNonPerson_WhenCertifies_ThenPersonOnly(ActorKind kind, string source, string dbKind)
    {
        var w = await WorldAsync(fx, "x-np-" + source);
        var rec = await RecordAsync(w, Feb10);
        await R3Sig.SignOkAsync(fx, w.Alice, rec, 1, what: "Alice acknowledges");
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var ex = await R12Rec.InvokeAsync(w.Org, kind, w.Bao.Id, source, "RecordSignatureService", "SignAsync", new { slotNo = 2, recordVersion = 1, password = fx.Password }, [rec]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"{source} certifies: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, dbKind, source + " certifies");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, w.Org, rec, 2));
    }

    [Fact] // SAF-32-AC3: at the Part 11 level a password-only certify is refused (factor required); with both factors it signs
    public async Task SAF32_AC3_GivenPart11_WhenPasswordOnly_ThenFactorRequired()
    {
        var w = await WorldAsync(fx, "x-p11");
        var rec = await RecordAsync(w, Feb10);
        await R3Sig.SignOkAsync(fx, w.Alice, rec, 1, what: "Alice acknowledges");
        await R3Sig.Part11Async(w.X, Inspection);
        await R3Sig.FactorRefusedAsync(await R3Sig.SignAsync(fx, w.Bao, rec, 2), "password only");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, w.Org, rec, 2));
        await R3Sig.SignOkAsync(fx, w.Bao, rec, 2, R3Sig.F.Both, "both factors");
    }

    [Fact] // SAF-32-AC4: the certificate (2027-02-12) shows equipment, date, employees, performer, hash and the open count; records.inspection.certificate_printed
    public async Task SAF32_AC4_GivenCertified_WhenCertificateOpened_ThenContentAndAudit()
    {
        var w = await WorldAsync(fx, "x-ac4");
        var rec = await CertifiedAsync(fx, w, Feb10);
        Now = Chi(2027, 2, 12, 9);
        var cert = await R9Calc.OkAsync(await w.Priti.Client.GetAsync($"{RecordPath(rec)}/certificate"), "certificate");
        var text = cert.ToJsonString();
        Assert.Contains("Press 4", text, StringComparison.Ordinal);
        Assert.Contains("Press 5", text, StringComparison.Ordinal);
        Assert.Equal("2027-02-10", R9Calc.S(cert, "inspectionDate"));
        Assert.Contains(w.Alice.Name, text, StringComparison.Ordinal);
        Assert.Contains(w.Bao.Name, R9Calc.S(cert, "performedBy") ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("sha256-jcs", R9Calc.S(cert, "hashAlg"));
        Assert.False(string.IsNullOrEmpty(R9Calc.S(cert, "hash")));
        Assert.Equal("0", R9Calc.S(cert, "openDeviationsAtCertification"));
        Assert.Equal("ECP-014", R9Calc.S(cert, "procedureIdentifier"));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, CertificatePrinted, rec));
    }

    [Fact] // SAF-32-AC5: the certificate and an addendum as Bravo's administrator and as an Alpha user outside Plant 1: 404 (unknown-id body), no hash; NC1 Priti 200
    public async Task SAF32_AC5_GivenOtherOrgOrSite_WhenCertificateOrAddendum_Then404()
    {
        var w = await WorldAsync(fx, "x-ac5");
        var rec = await CertifiedAsync(fx, w, Feb10);
        var bravo = await R12Pack.OrgAsync(fx, "x-ac5-bravo", Now);
        foreach (var c in new[] { bravo.AdminA, w.X.OutOfSite })
        {
            var body = await R12Rec.NotFoundAsync(await c.GetAsync($"{RecordPath(rec)}/certificate"), "someone else's certificate");
            Assert.Equal(await UnknownBodyAsync(c, id => $"{RecordPath(id)}/certificate"), body);
            Assert.DoesNotContain("sha256", body, StringComparison.Ordinal);
            await R12Rec.NotFoundAsync(await R2Pack.AddendumAsync(c, rec, null, null, "Probe addendum from outside"), "someone else's addendum");
        }

        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r", ("r", rec)));
        await R9Calc.OkAsync(await w.Priti.Client.GetAsync($"{RecordPath(rec)}/certificate"), "NC1");
    }

    [Fact] // SAF-32-AC6: the certify sent twice with one operation id: one signature and one lock; a second inspector then gets 409
    public async Task SAF32_AC6_GivenReplayAndSecondInspector_WhenCertified_ThenOneSignatureOneLock()
    {
        const string op = "0192f0aa-3200-7000-8000-000000000001";
        var w = await WorldAsync(fx, "x-ac6");
        var gina = await R4P.PersonAsync(fx, w.X, "Gina", [w.X.South], InspectorVerbs);
        await R12Proc.ScopedAsync(fx, w.L, gina.Id, w.OtherDoc, 1, "authorized", "2027-01-05");
        var rec = await RecordAsync(w, Feb10);
        await R3Sig.SignOkAsync(fx, w.Alice, rec, 1, what: "Alice acknowledges");
        var v = await R3Sig.VersionAsync(w.Bao.Client, rec);
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, w.Bao, rec, 2, version: v, op: op), "certify");
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, w.Bao, rec, 2, version: v, op: op), "replay");
        var second = await R3Sig.SignAsync(fx, gina, rec, 2);
        Assert.Equal(409, (int)second.StatusCode);
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, w.Org, rec, 2));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, R12Rec.Locked, rec));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, Certified, rec));
        Assert.Single(await TasksAsync(fx, w.Org, w.Headers), r => r.Split('|')[1] == "open");
    }

    [Fact] // SAF-32-AC6: when records.inspection.certified cannot be written there is no signature, the record is not locked and the task stays open
    public async Task SAF32_AC6_GivenAuditFailure_WhenCertified_ThenNothing()
    {
        var w = await WorldAsync(fx, "x-ac6f");
        var rec = await RecordAsync(w, Feb10);
        await R3Sig.SignOkAsync(fx, w.Alice, rec, 1, what: "Alice acknowledges");
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, Certified, () => R3Sig.SignAsync(fx, w.Bao, rec, 2));
        Assert.False(res.IsSuccessStatusCode);
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, w.Org, rec, 2));
        Assert.Null((await R12Rec.LockRowAsync(fx, w.Org, rec)).LockedAt);
        Assert.Single(await TasksAsync(fx, w.Org, w.Headers));
        await OneTaskAsync(fx, w.Org, w.Headers);
    }
}
