using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R2, restoration and its verification (HCF-24) and the offline restoration (HCF-29-AC3), red first: the restoration entry moves the
/// record to restored and stops the clock satisfied at the entered instant (not the receipt), slot 1 restoration_verified excludes the repairer
/// set (RC6: the user who recorded the restoration, plus the doers of linked and prompt-source orders; the creator is NOT excluded), the remote
/// on-call path is refused to the repairer (403 separation_of_duties) and refused 409 verifier_available while another active healthcare.sign
/// holder at the site exists, preconditions (restored, a closed restoration_test link), one signature under two signers, one restoration under
/// two writers, and the person-only refusal on restoration and sign.
/// </summary>
public sealed class HealthcareR2RestorationTests(TestDatabase fx)
{
    private static readonly string[] SignerVerbs = [.. DanaVerbs, "healthcare.sign", "healthcare.verify_remote", "pack_records.sign"];

    private static readonly string[] RemoteVerbs = ["healthcare.view", "healthcare.verify_remote", "pack_records.view", "pack_records.sign"]; // F1543 ruling: the route needs verify_remote, the signature itself pack_records.sign

    /// <summary>Deactivates every user of the organization except <paramref name="keep"/> (set-up SQL; makes "no other eligible signer" true).</summary>
    private Task<int> OnlyAsync(Guid org, params Guid[] keep) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.app_user SET status = 'deactivated', deactivated_at = now() WHERE org_id = @o AND status = 'active' AND NOT (id = ANY(@k))",
            ("o", org), ("k", keep));

    [Fact] // HCF-24-AC1: Dana recorded the restoration and holds healthcare.sign and verify_remote by an assignment error: the slot signature and the remote sign are both 403 separation_of_duties, sign_refused audited, still restored, no signature
    public async Task HCF24_AC1_GivenRepairer_WhenSigningEitherPath_Then403Both()
    {
        var i = await ImpWorldAsync(fx, "24a1");
        var dana = await VerbPersonAsync(fx, i, "DanaSigner", i.Site, SignerVerbs);
        var id = await RestoredAsync(fx, i, At(6, 15, 8), At(6, 15, 17, 40), restorer: dana);
        Now = At(6, 15, 17, 50);
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, dana, id, 1), 403, SeparationOfDuties, null, "the repairer signs slot 1");
        // QA alignment (R2 review fix D, F1545 revised, disclosed): the remote sign body names the record version it signs (recordVersion)
        await R9Calc.RefusedAsync(await SignRemoteAsync(dana.Client, id, await VersionedAsync(dana.Client, id, RemoteBody(fx, "phone", "Only person on shift", At(6, 15, 17, 45)))), 403, SeparationOfDuties, null,
            "the repairer signs remotely");
        // Developer ruling 7 (aligned): the slot path refuses through the generic signing refusal (records.signature.refused, separation_of_duties);
        // the remote path writes healthcare.impairment.sign_refused; each in its own unit (it survives the refused request)
        Assert.Equal(1L, await AuditAboutAsync(fx, i.Org, SignRefused, id));
        Assert.True(await AuditAboutAsync(fx, i.Org, "records.signature.refused", id) >= 1, "the slot refusal is audited (records.signature.refused)");
        Assert.Equal("restored", (await RowAsync(fx, i.Org, id)).Status);
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, i.Org, id));
    }

    [Fact] // RC6: the record creator is NOT excluded: Ravi opens the record, Dana restores, Ravi signs slot 1 and the record closes
    public async Task HCF24_RC6_GivenCreatorNotRepairer_WhenSigning_ThenAllowed()
    {
        var i = await ImpWorldAsync(fx, "24rc6");
        var officer = await VerbPersonAsync(fx, i, "RaviCreator", i.Site, [.. OfficerVerbs, "healthcare.create", "pack_records.create"]);
        Now = At(6, 15, 8, 2);
        var id = await OpenOkAsync(officer.Client, OpenBody(i, At(6, 15, 8)), "the life-safety officer opens the record");
        Now = At(6, 15, 12, 2);
        await R9Calc.OkAsync(await RestoreAsync(i.Dana.Client, id, RestoreBody(At(6, 15, 12))), "Dana records the restoration");
        await R9Calc.OkAsync(await LinkTestAsync(i.Admin, id, await ClosedTestAsync(fx, i, i.Sprinkler)), "link the restoration test"); // CSE-14 alignment: a test of the system asset
        Now = At(6, 15, 12, 10);
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, officer, id, 1), "the creator (not the repairer) signs");
        Assert.Equal("closed", (await RowAsync(fx, i.Org, id)).Status);
    }

    [Fact] // HCF-24-AC2: Ravi (not a doer) signs slot 1 at 18:05: stored, closed, restored_at 17:40 and elapsed from the stored instants, restoration_signed (mode slot) audited, addenda only afterwards
    public async Task HCF24_AC2_GivenDifferentPerson_WhenSigned_ThenClosedAddendaOnly()
    {
        var i = await ImpWorldAsync(fx, "24a2");
        var id = await RestoredAsync(fx, i, At(6, 15, 8), At(6, 15, 17, 40));
        Now = At(6, 15, 18, 5);
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, i.Ravi, id, 1), "Ravi verifies");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, i.Org, id, 1));
        var row = await RowAsync(fx, i.Org, id);
        Assert.Equal("closed", row.Status);
        Assert.StartsWith(Iso(At(6, 15, 17, 40))[..16], F(row.Fields, "restored_at") ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal((long)(At(6, 15, 17, 40) - At(6, 15, 8)).TotalSeconds, long.Parse(F(row.Fields, "elapsed_seconds") ?? "-1", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("slot", await R3Sig.AuditTextAboutAsync(fx, i.Org, RestorationSigned, id), StringComparison.Ordinal);
        Assert.Equal(1L, await AuditAboutAsync(fx, i.Org, Closed, id));
        var view = await R2Pack.GetAsync(i.Admin, id);
        var edit = await R2Pack.PatchAsync(i.Admin, id, new Dictionary<string, object?> { ["reason"] = "Changed after close" }, R2Pack.RowVersion(view));
        Assert.False(edit.IsSuccessStatusCode, $"a closed impairment takes no edit: {(int)edit.StatusCode}");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(i.Admin, id, "reason", "Valve 3B, not 3A", "Valve number corrected from the log"), "an addendum is accepted");
    }

    [Fact] // HCF-24-AC3: one-person shift: Priya (verify_remote, on call) signs remotely by video with a reason at 18:10 while no other healthcare.sign holder is active at the site: closed, mode remote_on_call, method and reason stored, the audit names Priya and the mode
    public async Task HCF24_AC3_GivenNoOtherSigner_WhenRemoteOnCall_ThenClosedRecorded()
    {
        var i = await ImpWorldAsync(fx, "24a3");
        var priya = await VerbPersonAsync(fx, i, "Priya", i.Site, RemoteVerbs);
        var id = await RestoredAsync(fx, i, At(6, 15, 8), At(6, 15, 17, 40));
        await OnlyAsync(i.Org, priya.Id, i.Dana.Id);
        Now = At(6, 15, 18, 12);
        const string reason = "Only technician on site; verified by video of the flow switch test";
        // QA alignment (R2 review fix D, F1545 revised, disclosed): the remote sign body names the record version it signs (recordVersion)
        await R9Calc.OkAsync(await SignRemoteAsync(priya.Client, id, await VersionedAsync(priya.Client, id, RemoteBody(fx, "video", reason, At(6, 15, 18, 10)))), "Priya signs on call");
        Assert.Equal("closed", (await RowAsync(fx, i.Org, id)).Status);
        var text = (await RowAsync(fx, i.Org, id)).Fields.ToJsonString() + " " + await R3Sig.AuditTextAboutAsync(fx, i.Org, RestorationSigned, id);
        Assert.Contains("remote_on_call", text, StringComparison.Ordinal);
        Assert.Contains("video", text, StringComparison.Ordinal);
        Assert.Contains(reason, text, StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(i.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @u", ("a", RestorationSigned), ("u", priya.Id)));
    }

    [Fact] // HCF-24-AC3 (negative): the same remote call while Ravi (healthcare.sign, at the site, not a repairer) is active is refused 409 verifier_available and nothing is signed
    public async Task HCF24_AC3_GivenAnotherEligibleSigner_WhenRemoteOnCall_Then409()
    {
        var i = await ImpWorldAsync(fx, "24a3n");
        var priya = await VerbPersonAsync(fx, i, "Priya", i.Site, RemoteVerbs);
        var id = await RestoredAsync(fx, i, At(6, 15, 8), At(6, 15, 17, 40));
        await OnlyAsync(i.Org, priya.Id, i.Dana.Id, i.Ravi.Id);
        Now = At(6, 15, 18, 12);
        // QA alignment (R2 review fix D, F1545 revised, disclosed): the remote sign body names the record version it signs (recordVersion)
        await R9Calc.RefusedAsync(await SignRemoteAsync(priya.Client, id, await VersionedAsync(priya.Client, id, RemoteBody(fx, "video", "Only technician on site", At(6, 15, 18, 10)))), 409, VerifierAvailable, null,
            "remote signing while Ravi is available");
        Assert.Equal("restored", (await RowAsync(fx, i.Org, id)).Status);
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, i.Org, id));
    }

    [Fact] // checklist (remote): no reason 422, an unknown method 422, an "at" before the restoration 422, an "at" in the future 422; nothing signed
    public async Task HCF24_GivenMalformedRemote_WhenPosted_Then422()
    {
        var i = await ImpWorldAsync(fx, "24rm");
        var priya = await VerbPersonAsync(fx, i, "Priya", i.Site, RemoteVerbs);
        var id = await RestoredAsync(fx, i, At(6, 15, 8), At(6, 15, 17, 40));
        await OnlyAsync(i.Org, priya.Id, i.Dana.Id);
        Now = At(6, 15, 18, 12);
        // QA alignment (R2 review fix D, F1545 revised, disclosed): the remote sign body names the record version it signs (recordVersion)
        await R9Calc.RefusedAsync(await SignRemoteAsync(priya.Client, id, await VersionedAsync(priya.Client, id, RemoteBody(fx, "video", null, At(6, 15, 18, 10)))), 422, null, "reason", "no reason");
        await R9Calc.RefusedAsync(await SignRemoteAsync(priya.Client, id, await VersionedAsync(priya.Client, id, RemoteBody(fx, "carrier_pigeon", "Only technician", At(6, 15, 18, 10)))), 422, null, "method", "an unknown method");
        await R9Calc.RefusedAsync(await SignRemoteAsync(priya.Client, id, await VersionedAsync(priya.Client, id, RemoteBody(fx, "video", "Only technician", At(6, 15, 16)))), 422, null, "at", "before the restoration");
        await R9Calc.RefusedAsync(await SignRemoteAsync(priya.Client, id, await VersionedAsync(priya.Client, id, RemoteBody(fx, "video", "Only technician", At(6, 15, 19)))), 422, null, "at", "in the future");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, i.Org, id));
    }

    [Fact] // HCF-24-AC4 (negative): restored with no restoration_test link: 422 naming the link; open with no restoration entry: 422 naming the restoration; a restoration before start_at: 422; nothing written
    public async Task HCF24_AC4_GivenMissingPreconditions_WhenSigned_Then422Naming()
    {
        var i = await ImpWorldAsync(fx, "24a4");
        var unlinked = await RestoredAsync(fx, i, At(6, 15, 8), At(6, 15, 12), link: false);
        Now = At(6, 15, 12, 30);
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, i.Ravi, unlinked, 1), 422, null, "restoration_test", "signing with no linked test");
        Now = At(6, 15, 13);
        var open = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 12, 55), asset: await SystemAsync(fx, i.W, i.Level3, "SP-E3C")));
        Now = At(6, 15, 13, 5);
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, i.Ravi, open, 1), 422, null, "restoration", "signing an open record");
        await R9Calc.RefusedAsync(await RestoreAsync(i.Dana.Client, open, RestoreBody(At(6, 15, 12, 50))), 422, null, null, "a restoration before start_at");
        await R9Calc.RefusedAsync(await RestoreAsync(i.Dana.Client, open, RestoreBody(At(6, 15, 13, 30))), 422, null, null, "a restoration in the future");
        await R9Calc.RefusedAsync(await RestoreAsync(i.Dana.Client, open, new Dictionary<string, object?> { ["occurredAt"] = At(6, 15, 13), ["restoredAt"] = At(6, 15, 13), ["restored_at"] = Iso(At(6, 15, 13)), ["fields"] = new Dictionary<string, object?> { ["restored_at"] = Iso(At(6, 15, 13)) } }), 422, null, null,
            "a request that sends restored_at");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, i.Org, unlinked) + await R3Sig.SigCountAsync(fx, i.Org, open));
        Assert.Empty(await EntryRowsAsync(fx, i.Org, open, "restoration"));
        Assert.Equal("open", (await RowAsync(fx, i.Org, open)).Status);
    }

    [Fact] // HCF-24-AC5 (concurrency): Ravi and Tom sign at the same instant: one signature, the other 409 (slot already signed)
    public async Task HCF24_AC5_GivenTwoSigners_WhenSignedAtOnce_ThenOneSignature()
    {
        var i = await ImpWorldAsync(fx, "24a5");
        var id = await RestoredAsync(fx, i, At(6, 15, 8), At(6, 15, 12));
        Now = At(6, 15, 12, 30);
        var both = await Task.WhenAll(R3Sig.SignAsync(fx, i.Ravi, id, 1), R3Sig.SignAsync(fx, i.Tom, id, 1));
        Assert.Single(both, r => r.IsSuccessStatusCode);
        var loser = both.Single(r => !r.IsSuccessStatusCode);
        var body = await R9Calc.RefusedAsync(loser, 409, null, null, "the second signer");
        Assert.True(body.Contains("slot_signed", StringComparison.Ordinal) || body.Contains(R12Rec.AlreadySigned, StringComparison.Ordinal) || body.Contains("record_locked", StringComparison.Ordinal)
            || body.Contains("record_sealed", StringComparison.Ordinal), "the slot is taken: " + body);
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, i.Org, id));
    }

    [Fact] // spec 9.2 (concurrency): two restorations at once by two writers holding healthcare.create: one wins, the other 409 restoration_exists; one entry, the stored elapsed of the winner
    public async Task Spec92_GivenTwoRestorations_WhenAtOnce_ThenOneWins409()
    {
        var i = await ImpWorldAsync(fx, "rs2");
        var second = await VerbPersonAsync(fx, i, "SecondTech", i.Site, DanaVerbs); // QA self-correction (ruling 5): the second writer holds healthcare.create at the site
        Now = At(6, 15, 8, 2);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        Now = At(6, 15, 14, 2);
        var both = await Task.WhenAll(RestoreAsync(i.Dana.Client, id, RestoreBody(At(6, 15, 14))), RestoreAsync(second.Client, id, RestoreBody(At(6, 15, 14, 1))));
        Assert.Single(both, r => r.IsSuccessStatusCode);
        await R9Calc.RefusedAsync(both.Single(r => !r.IsSuccessStatusCode), 409, "restoration_exists", null, "the second restoration");
        Assert.Single(await EntryRowsAsync(fx, i.Org, id, "restoration"));
        _ = await StoredElapsedMatchesAsync(fx, i.Org, id); // F1537: no calc_run; the stored values are the winner's instants
    }

    [Theory] // HCF-24-AC5 / contract: rule, import_batch, sync, ai, system job and API key recording a restoration: 403 person-only with one refusal row; nothing recorded
    [MemberData(nameof(HR2.NonPersons), MemberType = typeof(HR2))]
    public async Task HCF24_AC5_GivenNonPerson_WhenRecordingRestoration_ThenRefused(ActorKind kind, string source, string dbKind)
    {
        var i = await ImpWorldAsync(fx, "24rr" + K(source));
        Now = At(6, 15, 8, 2);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        Now = At(6, 15, 12, 2);
        var seq = await R12Rec.SeqAsync(fx, i.Org);
        var ex = await InvokeHcAsync(i.Org, kind, ActorIdFor(kind, i), source, RestoreWords, RestoreBody(At(6, 15, 12)), [id]);
        IsPersonOnly(ex, source + " records a restoration");
        await OneHcRefusalAsync(fx, i.Org, seq, dbKind, source + " records a restoration");
        Assert.Empty(await EntryRowsAsync(fx, i.Org, id, "restoration"));
        Assert.Equal("open", (await RowAsync(fx, i.Org, id)).Status);
    }

    [Theory] // HCF-24-AC5 / contract: the same non-person actors signing slot 1 through the signature service: 403 person-only with one refusal row; no signature
    [MemberData(nameof(HR2.NonPersons), MemberType = typeof(HR2))]
    public async Task HCF24_AC5_GivenNonPerson_WhenSigning_ThenRefused(ActorKind kind, string source, string dbKind)
    {
        var i = await ImpWorldAsync(fx, "24rs" + K(source));
        var id = await RestoredAsync(fx, i, At(6, 15, 8), At(6, 15, 12));
        var seq = await R12Rec.SeqAsync(fx, i.Org);
        var ex = await R12Rec.InvokeAsync(i.Org, kind, kind == ActorKind.User ? i.Ravi.Id : Guid.CreateVersion7(), source, "RecordSignatureService", "SignAsync",
            new { slotNo = 1, recordVersion = 1, password = fx.Password }, [id]);
        Assert.True(ex is CodedException { Status: 403 }, $"{source} signing is refused 403: {R12Rec.Show(ex)}");
        Assert.True(ex is CodedException c && (c.Code == PersonOnly || c.Code == "signature_human_only"), $"{source}: the person-only code: {R12Rec.Show(ex)}");
        await OneHcRefusalAsync(fx, i.Org, seq, dbKind, source + " signs slot 1");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, i.Org, id));
    }

    [Theory] // contract: the same non-person actors on the remote path are refused person-only
    [MemberData(nameof(HR2.NonPersons), MemberType = typeof(HR2))]
    public async Task HCF24_GivenNonPerson_WhenSigningRemote_ThenRefused(ActorKind kind, string source, string dbKind)
    {
        var i = await ImpWorldAsync(fx, "24rmn" + K(source));
        var id = await RestoredAsync(fx, i, At(6, 15, 8), At(6, 15, 12));
        var seq = await R12Rec.SeqAsync(fx, i.Org);
        var ex = await InvokeHcAsync(i.Org, kind, ActorIdFor(kind, i), source, RemoteWords, RemoteBody(fx, "video", "Automated verification", At(6, 15, 12, 10)), [id]);
        IsPersonOnly(ex, source + " signs remotely");
        await OneHcRefusalAsync(fx, i.Org, seq, dbKind, source + " signs remotely");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, i.Org, id));
    }

    // ============================================================================ HCF-29-AC3

    [Fact] // HCF-29-AC3: restored offline at 17:50, synced 19:30 with clientCapturedAt 17:50 and a reason: over_limit false, clock satisfied at 17:50, the entry late with its reason, elapsed 590 minutes
    public async Task HCF29_AC3_GivenOfflineRestorationSyncedAfterDue_WhenRecorded_ThenWithinFromStoredInstants()
    {
        var i = await ImpWorldAsync(fx, "29a3");
        Now = At(6, 15, 8, 2);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        Now = At(6, 15, 19, 30);
        await R9Calc.RefusedAsync(await RestoreAsync(i.Dana.Client, id, RestoreBody(At(6, 15, 17, 50), captured: At(6, 15, 17, 50))), 422, null, "late_reason",
            "a late restoration without its reason");
        await R9Calc.OkAsync(await RestoreAsync(i.Dana.Client, id, RestoreBody(At(6, 15, 17, 50), lateReason: "No signal in the riser room", captured: At(6, 15, 17, 50))), "the synced restoration");
        var view = await ViewAsync(i.Dana.Client, id);
        Assert.False(B(view, "over_limit"), "within the limit from the stored instants");
        Assert.Equal(590L, L(view, "elapsed_minutes") ?? (L(view, "elapsed_seconds") / 60));
        var clock = await ClockAsync(fx, i.Org, id);
        Assert.Equal(Iso(At(6, 15, 17, 50)), clock.SatisfiedAt);
        Assert.NotEqual("breached", clock.Status);
        var entry = Assert.Single(await EntryRowsAsync(fx, i.Org, id, "restoration"));
        Assert.Contains("No signal in the riser room", entry, StringComparison.Ordinal);
        Assert.Contains("late_entry", entry, StringComparison.Ordinal);
        Assert.Contains("client_captured_at", entry, StringComparison.Ordinal);
    }
}
