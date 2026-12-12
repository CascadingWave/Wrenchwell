using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run13.F4;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R6 regression P1 (F1693; Tier 1 candidate, caused by F1620): a refusal raised inside the signing transaction AFTER the signature's audit
/// rows were written (the final signature's PM completion refuses 422 pm_performed_date_in_future) is answered with its own code, and its
/// required records.signature.refused row is written exactly once (the signing's writes are rolled back to the signing mark first, so the
/// refusal row never waits on the audit chain head the signature's rows locked). Nothing is signed, locked or completed. Synthetic data only.
/// </summary>
public sealed class Run15R6RefusalAfterAuditTests(TestDatabase fx)
{
    private const string Refused = "records.signature.refused";
    private const string PerformedInFuture = "pm_performed_date_in_future";

    [Fact] // F1693: on 1 February Luis signs (final slot) a periodic report of TRK-101 dated 20 December: 422 pm_performed_date_in_future, one refusal row naming the record and the code, no signature, no lock, the PM unchanged
    public async Task F1693_GivenFuturePerformedDate_WhenFinalSigned_Then422AndOneRefusalRow()
    {
        var p = await InspectionWorldAsync(fx, "r15p1");
        var pm = await PeriodicPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        var before = await InstanceOkAsync(fx, p.Org, pm, p.Trk101);
        await MoveAsync(fx, p.W, At(2, 1, 10));
        var rec = await ReportAsync(p.Luis.Client, p.North, p.Trk101, ReportFields(p.Luis.Id, Date(12, 20), p.Trk101), "PIR-F1693");
        await ComponentsAsync(p.Luis.Client, rec, FourPass);

        var sign = await SignAsync(fx, p.Luis, rec, 1);
        var body = await sign.Content.ReadAsStringAsync();
        Assert.True((int)sign.StatusCode == 422, $"the refusal answers its own 422, never a 500: {(int)sign.StatusCode} {body}");
        Assert.Contains(PerformedInFuture, body, StringComparison.Ordinal);

        Assert.Equal(1L, await fx.CountAsync(p.Org,
            "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @r AND new_value ->> 'code' = @c", ("a", Refused), ("r", rec), ("c", PerformedInFuture)));
        Assert.Equal(1L, await fx.CountAsync(p.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @r", ("a", Refused), ("r", rec)));
        Assert.Equal(0L, await fx.CountAsync(p.Org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", rec)));
        Assert.Equal(0L, await fx.CountAsync(p.Org, "SELECT count(*) FROM app.pack_record WHERE id = @r AND locked_at IS NOT NULL", ("r", rec)));
        var after = await InstanceOkAsync(fx, p.Org, pm, p.Trk101);
        Assert.Equal(before.HardMax, after.HardMax);
        Assert.DoesNotContain(R5.Iso(Date(12, 20)), after.LastCompletion, StringComparison.Ordinal);
    }

    private const string AttemptFailed = "records.signature.attempt_failed";
    private const string CredentialInvalid = "signature_credential_invalid";
    private const string Overridden = "identity.qualification.signing_warning_overridden";
    private const string OverrideNoticeSent = "identity.qualification.override_notice_sent";

    [Fact] // F1695 (Developer ruling; Tier 1 candidate): Paul (no periodic inspector qualification: a warn row at slot 1) gives the override reason and a WRONG password at the slot route: the ordinary 422 signature_credential_invalid at once, the failed attempt recorded exactly once (throttle and signing-lock counting), no override row, no override notice and no signature (the override evidence is kept only for a signature that lands); then the right password signs with exactly one override row
    public async Task F1695_GivenQualificationOverride_WhenWrongPassword_ThenCredentialInvalidOneAttemptNoOverride()
    {
        var p = await R4WorldAsync(fx, "r15p1b");
        var paul = await InspectorAsync(fx, p.W, "Paul");
        await MoveAsync(fx, p.W, R5.Chi(Date(4, 14).Year, 4, 14, 14));
        var rec = await ReportAsync(paul.Client, p.North, p.Trk101, ReportFields(paul.Id, Date(4, 14), p.Trk101), "PIR-F1695");
        await ComponentsAsync(paul.Client, rec, FourPass);
        const string Reason = "Marcel was out; report reviewed by Gina on return";

        var body = R3Sig.SigBody(1, await R3Sig.VersionAsync(paul.Client, rec), "not-the-password-" + Guid.NewGuid().ToString("N")[..8], null);
        body["qualificationAckReason"] = Reason;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var wrong = await R3Sig.PostSigAsync(paul.Client, rec, body);
        watch.Stop();
        var text = await wrong.Content.ReadAsStringAsync();
        Assert.True((int)wrong.StatusCode == 422, $"the ordinary credential refusal, never a 500: {(int)wrong.StatusCode} {text}");
        Assert.Contains(CredentialInvalid, text, StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"answered without waiting on the audit chain head ({watch.Elapsed.TotalSeconds:0.0} s)");
        Assert.Equal(1L, await fx.CountAsync(p.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @r", ("a", AttemptFailed), ("r", rec)));
        Assert.Equal(0L, await fx.CountAsync(p.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @r", ("a", Overridden), ("r", rec)));
        Assert.Equal(0L, await fx.CountAsync(p.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", OverrideNoticeSent)));
        Assert.Equal(0L, await fx.CountAsync(p.Org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", rec)));

        await R9Calc.OkAsync(await SignSlotAsync(fx, paul, rec, Reason), "the right password with the reason signs");
        Assert.Equal(1L, await fx.CountAsync(p.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @r", ("a", Overridden), ("r", rec)));
        Assert.Equal(1L, await fx.CountAsync(p.Org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", rec)));
    }
}
