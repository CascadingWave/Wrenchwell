using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-20 (Run 15 fix-diff review L1; F1620; spec R4 section 4; extends the Run15FinalReviewTests S2 fixture): the catch filter of the
/// procedure revision approval (ProcedureHeaders.SignRevisionAsync) and of the record-level signature (PackRecordService.SignAsync, grounding
/// correction SA-R16-15: it reaches record_locked at PackRecordService.cs:753 through the same filter) excludes the two non-refusals
/// document_revision_already_approved (AssetR5Codes.AlreadyApproved) and record_locked (PackRecordR12Codes.RecordLocked): both still answer 409,
/// but no records.signature.refused row is written for them. Every real refusal keeps exactly one row.
/// QA reading (stated): through the document route the duplicate race is decided by Documents.ApproveAsync (document row FOR UPDATE, the
/// revision reloaded, 409 document_revision_already_approved at Documents.cs:329) BEFORE SignRevisionAsync, so AC1 is a pin of the outcome
/// (one signature, no refusal row). The locked-header case is reached with a set-up seam: procedure P2's header is locked (owner SQL) by the
/// signature that approved P1 (a real signature of the same organization), while P2's revision 1 is still a draft; approving it reaches
/// SignRevisionAsync's lock check. Red first: AC2 (procedure) and the SignAsync record_locked case (a row is written today). AC1, AC3, AC4 pins.
/// </summary>
public sealed class Run16RoundR4ProcedureRefusalFilterTests(TestDatabase fx)
{
    private const string Refused = "records.signature.refused";
    private const string AlreadyApproved = "document_revision_already_approved";
    private const string RecordLocked = "record_locked";
    private const string RevisionSigned = R12Proc.RevSigned;

    private Task<long> RefusedAboutAsync(Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @h", ("a", Refused), ("h", record));

    private Task<long> RefusedWithCodeAsync(Guid org, Guid record, string code) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @h AND new_value ->> 'code' = @c", ("a", Refused), ("h", record), ("c", code));

    private async Task<(R12Proc.Lib L, R12Proc.Proc P, string Identifier)> ProcedureAsync(string key, R12Proc.Lib? lib = null)
    {
        var l = lib ?? await R12Proc.LibAsync(fx, key);
        var identifier = "LOTO-R4-" + R9Calc.Hex(4).ToUpperInvariant();
        var p = await R12Proc.CreateOkAsync(l.Marcus.Client, l.X.South, identifier);
        await R12Proc.CompleteAsync(l, p, identifier);
        Now = Now.AddMinutes(5);
        return (l, p, identifier);
    }

    private static string ApprovePath(R12Proc.Proc p, int n = 1) => $"{R12Proc.Documents}/{p.Doc}/revisions/{n}/approve";

    // ============================================================================ AC1 (pin)

    [Fact] // FX16-20-AC1 (pin): Dana approves revision 1 twice at the same instant: one approved revision, one signature, one revision-signed row; the loser answers 409 (document_revision_already_approved, or record_locked) and NO records.signature.refused row is written about the header
    public async Task FX16_20_AC1_GivenDuplicateApprovalRace_WhenBothRun_ThenOneSignatureAndNoRefusalRow()
    {
        var (l, p, _) = await ProcedureAsync("r16r4-l1-1");
        var results = await Task.WhenAll(
            R9Calc.OpPostAsync(l.Dana.Client, ApprovePath(p), R12Proc.ApproveBody(fx)),
            R9Calc.OpPostAsync(l.Dana.Client, ApprovePath(p), R12Proc.ApproveBody(fx)));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        var loser = results.Single(r => !r.IsSuccessStatusCode);
        var body = await loser.Content.ReadAsStringAsync();
        Assert.True(loser.StatusCode == HttpStatusCode.Conflict && (body.Contains(AlreadyApproved, StringComparison.Ordinal) || body.Contains(RecordLocked, StringComparison.Ordinal)),
            $"the loser answers 409 already approved or locked: {(int)loser.StatusCode} {body}");
        Assert.StartsWith("approved|", await R12Proc.RevRowAsync(fx, l.X.Org, p.Doc, 1), StringComparison.Ordinal);
        Assert.Equal(1L, await R12Proc.SignaturesOfAsync(fx, l.X.Org, p.Doc));
        var revision = await R12Proc.RevisionIdAsync(fx, l.X.Org, p.Doc, 1);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, l.X.Org, RevisionSigned, revision));
        Assert.Equal(0L, await RefusedAboutAsync(l.X.Org, p.Header));
    }

    // ============================================================================ AC2 (red first)

    [Fact] // FX16-20-AC2 (red first: a refused row is written today): P2's header is locked (seam: by P1's approval signature) while its revision 1 is a draft; Dana approves it: 409 record_locked, no records.signature.refused row about P2's header, nothing approved or signed
    public async Task FX16_20_AC2_GivenLockedHeader_WhenApproved_Then409LockedAndNoRefusalRow()
    {
        var (l, p1, _) = await ProcedureAsync("r16r4-l1-2");
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(l.Dana.Client, ApprovePath(p1), R12Proc.ApproveBody(fx)), "Dana approves P1");
        var (_, p2, _) = await ProcedureAsync("r16r4-l1-2", l);
        // F1860 (disclosed same-round test fix): the harness state "header locked" is set without triggers (the lock trigger rightly refuses a lock
        // that names another record's signature; this seam only needs the header to read as locked when P2 is approved)
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.pack_record SET locked_at = clock_timestamp(), row_version = row_version + 1,
              locked_by_signature_id = (SELECT s.id FROM app.record_signature s JOIN app.document_revision r ON r.id = s.document_revision_id WHERE r.document_id = @d1 LIMIT 1)
            WHERE org_id = @o AND id = @h2
            """, ("o", l.X.Org), ("d1", p1.Doc), ("h2", p2.Header));
        Assert.Equal(1L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM app.pack_record WHERE id = @h2 AND locked_at IS NOT NULL", ("h2", p2.Header)));

        Now = Now.AddMinutes(1);
        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(l.Dana.Client, ApprovePath(p2), R12Proc.ApproveBody(fx)), 409, RecordLocked, null, "approve P2 with its header locked");
        Assert.Equal(0L, await RefusedAboutAsync(l.X.Org, p2.Header));
        Assert.StartsWith("draft|", await R12Proc.RevRowAsync(fx, l.X.Org, p2.Doc, 1), StringComparison.Ordinal);
        Assert.Equal(0L, await R12Proc.SignaturesOfAsync(fx, l.X.Org, p2.Doc));
    }

    // ============================================================================ AC3 (pin: the S2 path keeps exactly one row)

    private static Dictionary<string, object?> Part11ApproveBody(TestDatabase fx, R2Pack.Person by) => new()
    {
        ["meaning"] = "approved", ["password"] = fx.Password, ["credential"] = fx.Password, ["secondFactorCode"] = R3Sig.CodeOf(by),
    };

    [Fact] // FX16-20-AC3 (control, pin): Part 11, regulated_records on, the e-signature policy unacknowledged: 409 policy_ack_required and exactly one records.signature.refused row naming the code; after acknowledgment the approval succeeds and the refusal count stays one
    public async Task FX16_20_AC3_GivenUnacknowledgedApprover_WhenApproved_ThenOneRefusalRowThenApproved()
    {
        var l = await R12Proc.LibAsync(fx, "r16r4-l1-3");
        await R15.RrOnAsync(fx, l.X);
        await R15b.AttestAsync(l.X.AdminB, l.Dana.Id);
        await R3Sig.Part11Async(l.X, R12Proc.Kind);
        var policy = await R15d.PolicyAsync(fx, l.X);
        var (_, p, _) = await ProcedureAsync("r16r4-l1-3", l);

        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(l.Dana.Client, ApprovePath(p), Part11ApproveBody(fx, l.Dana)), 409, R15d.AckRequired, null, "the unacknowledged approver");
        Assert.Equal(1L, await RefusedWithCodeAsync(l.X.Org, p.Header, R15d.AckRequired));
        await R15d.AckOkAsync(fx, l.X, l.Dana, policy, 1);
        Now = Now.AddMinutes(1);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(l.Dana.Client, ApprovePath(p), Part11ApproveBody(fx, l.Dana)), "Dana approves after acknowledging");
        Assert.Equal(1L, await RefusedAboutAsync(l.X.Org, p.Header));
    }

    // ============================================================================ AC4 (isolation, pin)

    [Fact] // FX16-20-AC4 (isolation, pin): Bravo's approver (approver verbs at Bravo's Plant 1) approving Alpha's revision gets the unknown-id 404 (the body of a random document id); no refusal row and no signature in either organization
    public async Task FX16_20_AC4_GivenBravoApprover_WhenApprovingAlphaRevision_Then404AndNoRow()
    {
        var (l, p, _) = await ProcedureAsync("r16r4-l1-4");
        var keep = Now;
        var b = await R12Proc.LibAsync(fx, "r16r4-l1-4b");
        Now = keep;
        var random = await R15.NotFoundAsync(await R9Calc.OpPostAsync(b.Dana.Client, $"{R12Proc.Documents}/{Guid.CreateVersion7()}/revisions/1/approve", R12Proc.ApproveBody(fx)), "a random document");
        Assert.Equal(random, await R15.NotFoundAsync(await R9Calc.OpPostAsync(b.Dana.Client, ApprovePath(p), R12Proc.ApproveBody(fx)), "Bravo's Dana approves Alpha's revision"));
        Assert.Equal(0L, await RefusedAboutAsync(l.X.Org, p.Header));
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", Refused)));
        Assert.Equal(0L, await R12Proc.SignaturesOfAsync(fx, l.X.Org, p.Doc));
        Assert.StartsWith("draft|", await R12Proc.RevRowAsync(fx, l.X.Org, p.Doc, 1), StringComparison.Ordinal);
    }

    // ============================================================================ SA-R16-15: PackRecordService.SignAsync, the same filter

    /// <summary>CA-0001 by the clerk (R2Rec.LifeAsync, not closed), moved to in_review, signed once on 2027-03-05, then locked by that signature (owner SQL, as Run12SafetyR1IsolationTests).</summary>
    private async Task<R2Rec.Life> LockedRecordAsync(string key)
    {
        var l = await R2Rec.LifeAsync(fx, key, close: false);
        Now = Utc(2027, 3, 2);
        await R2Pack.StatusOkAsync(l.Clerk.Client, l.Record, "in_review");
        Now = Utc(2027, 3, 5);
        await R9Calc.OkAsync(await R2Pack.SignAsync(l.Clerk.Client, l.Record, "approved", fx.Password), "sign before the lock");
        await using var super = await fx.OpenAsync(DbRole.Super);
        await Sql.ExecAsync(super, """
            UPDATE app.pack_record SET locked_at = clock_timestamp(), row_version = row_version + 1,
              locked_by_signature_id = (SELECT s.id FROM app.record_signature s WHERE s.org_id = @o AND s.pack_record_id = @r ORDER BY s.signed_at DESC LIMIT 1)
            WHERE org_id = @o AND id = @r
            """, ("o", l.X.Org), ("r", l.Record));
        return l;
    }

    [Fact] // SA-R16-15 (red first: a refused row is written today): signing the locked CA-0001 again through POST /pack-records/{id}/sign answers 409 record_locked and writes NO records.signature.refused row; still one signature
    public async Task FX16_20_SignAsync_GivenLockedRecord_WhenSignedAgain_Then409LockedAndNoRefusalRow()
    {
        var l = await LockedRecordAsync("r16r4-l1-s1");
        var before = await RefusedAboutAsync(l.X.Org, l.Record);
        Now = Utc(2027, 3, 6);
        await R9Calc.RefusedAsync(await R2Pack.SignAsync(l.Clerk.Client, l.Record, "approved", fx.Password), 409, RecordLocked, null, "sign the locked record");
        Assert.Equal(before, await RefusedAboutAsync(l.X.Org, l.Record));
        Assert.Equal(0L, await RefusedWithCodeAsync(l.X.Org, l.Record, RecordLocked));
        Assert.Equal(1L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", l.Record)));
    }

    [Fact] // SA-R16-15 (control, pin): on an unlocked record a real refusal of SignAsync (a meaning outside the Signature meaning list: 422) still writes exactly one records.signature.refused row naming its code
    public async Task FX16_20_SignAsync_GivenRealRefusal_WhenSigned_ThenExactlyOneRow()
    {
        var l = await R2Rec.LifeAsync(fx, "r16r4-l1-s2", close: false);
        Now = Utc(2027, 3, 2);
        await R2Pack.StatusOkAsync(l.Clerk.Client, l.Record, "in_review");
        Now = Utc(2027, 3, 5);
        var before = await RefusedAboutAsync(l.X.Org, l.Record);
        var res = await R2Pack.SignAsync(l.Clerk.Client, l.Record, "qa_not_a_meaning", fx.Password);
        Assert.True((int)res.StatusCode is >= 400 and < 500 && res.StatusCode != HttpStatusCode.NotFound, $"an unknown meaning is refused: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(before + 1, await RefusedAboutAsync(l.X.Org, l.Record));
    }

    [Fact] // SA-R16-15 (isolation, pin): Bravo's clerk signing Alpha's locked record gets the unknown-id 404; no refused row in either organization
    public async Task FX16_20_SignAsync_GivenBravoClerk_WhenSigningAlphaRecord_Then404AndNoRow()
    {
        var l = await LockedRecordAsync("r16r4-l1-s3");
        var before = await RefusedAboutAsync(l.X.Org, l.Record);
        var keep = Now;
        var b = await R2Rec.LifeAsync(fx, "r16r4-l1-s3b", close: false);
        Now = keep;
        var random = await R15.NotFoundAsync(await R2Pack.SignAsync(b.Clerk.Client, Guid.CreateVersion7(), "approved", fx.Password), "a random record");
        Assert.Equal(random, await R15.NotFoundAsync(await R2Pack.SignAsync(b.Clerk.Client, l.Record, "approved", fx.Password), "Bravo's clerk signs Alpha's record"));
        Assert.Equal(before, await RefusedAboutAsync(l.X.Org, l.Record));
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", Refused)));
    }
}
