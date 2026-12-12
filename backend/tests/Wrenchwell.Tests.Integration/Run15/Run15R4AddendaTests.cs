using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15d;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R4 REC-50 (Must: addenda only, no reopen, no automated close; PD2, PD10, RC8, RC11, RS-6), QA red first. Contracts D6 and D7 of R15d.
/// AC1, AC2 run on the Run 12 regulated layout fixture (R12Rec: lock on signing, two required slots) and the R4 addenda fixture (R15d); AC3 and
/// AC5 on the addenda fixture in the R15c E1 world (regulated_records on, Dana and Rosalie attested, 2027-01-18). AC4 (a sole administrator
/// cannot lower a level alone) is built and pinned by Run9 R2SignatureLevelTests (proposer refused); not repeated here. Synthetic data.
/// </summary>
public sealed class Run15R4AddendaTests(TestDatabase fx)
{
    [Fact] // REC-50-AC1 (red first, RC8): Marcus edits a field of a signed and locked record: 409 record_locked with the addendum text, nothing changes, and ONE records.regulatedaction.refused row names action edit, code record_locked, actor kind user and the record type (today: no row)
    public async Task REC50_AC1_GivenLockedRecord_WhenPersonEdits_Then409AndOneRefusalRow()
    {
        var e = await R12Rec.FixtureOrgAsync(fx, "r15-50a1");
        var rec = await R12Rec.ClaimAsync(e.Marcus.Client, e);
        Now = R12Rec.Mar2;
        await R12Rec.SignBothAsync(fx, e, rec);
        var view = await R2Pack.GetAsync(e.Marcus.Client, rec);
        var seq = await SeqAsync(fx, e.X.Org);
        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(e.Marcus.Client, rec, new() { ["c1"] = "false" }, R2Pack.RowVersion(view)), 409, R12Rec.RecordLocked, R12Rec.RecordLockedText, "edit after the lock");
        var rows = await SinceAsync(fx, e.X.Org, seq);
        var refusal = Assert.Single(rows);
        var p = refusal.Split('|', 5);
        Assert.True(p[0] == R12Rec.RegulatedRefused && p[1] == "user", "one refusal row with actor kind user: " + refusal);
        foreach (var t in new[] { "edit", R12Rec.RecordLocked, e.Rt }) Assert.Contains(t, p[4], StringComparison.Ordinal);
        Assert.Equal("true", R2Pack.Field(await R2Pack.GetAsync(e.Marcus.Client, rec), "c1"));

        var again = await SeqAsync(fx, e.X.Org);
        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(e.Marcus.Client, rec, new() { ["c1"] = "false" }, R2Pack.RowVersion(view)), 409, R12Rec.RecordLocked, null, "second edit");
        Assert.Single(await SinceOfAsync(fx, e.X.Org, again, R12Rec.RegulatedRefused)); // one row per attempt, never coalesced
    }

    /// <summary>Exactly one audit row after <paramref name="seq"/>: records.regulatedaction.refused with <paramref name="actorKind"/>, its payload naming each text.</summary>
    private async Task OneRowAsync(Guid org, long seq, string actorKind, string what, params string[] payload)
    {
        // F592 (as R12Rec.OneRefusalAsync): an API key request writes its own security.api_key_used row first; set aside for service_account callers only
        var rows = (await SinceAsync(fx, org, seq)).Where(r => actorKind != "service_account" || !r.StartsWith("security.api_key_used|", StringComparison.Ordinal)).ToList();
        Assert.True(rows.Count == 1, $"{what}: exactly one audit row for the refused attempt, got {rows.Count}: {string.Join(" || ", rows)}");
        var p = rows[0].Split('|', 5);
        Assert.True(p[0] == R12Rec.RegulatedRefused && p[1] == actorKind, $"{what}: {R12Rec.RegulatedRefused} with actor_kind {actorKind}: {rows[0]}");
        foreach (var t in payload) Assert.True(p[4].Contains(t, StringComparison.Ordinal), $"{what}: the refusal payload names {t}: {p[4]}");
    }

    [Fact] // REC-50-AC2 (red first, RC8): an API key, a rule, an import batch and an AI actor try to change the signature level of the type and to approve a pending lowering: each is refused 403 pack_record_actor_not_allowed (code kept) with ONE records.regulatedaction.refused row (subject record_type_level, the actor kind); no level row is stored or approved
    public async Task REC50_AC2_GivenNonPersons_WhenLevelChangedOrApproved_ThenRefusedWithOneRowEach()
    {
        var e = await R12Rec.FixtureOrgAsync(fx, "r15-50a2");
        await R9Calc.OkAsync(await R2Pack.SaveLevelAsync(e.X.AdminA, e.Rt, "part11", Day(3, 2)), "raise to part11 from tomorrow (the switch-on wrote today's row)");
        var lower = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.SaveLevelAsync(e.X.AdminA, e.Rt, "simple", Day(3, 10)), "propose simple (pending a second person)"));
        var levelsBefore = await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.record_type_signature_level");
        foreach (var (kind, source, db) in new[] { (ActorKind.ServiceAccount, "api", "service_account"), (ActorKind.Rule, "rule", "rule"), (ActorKind.SystemJob, "import_batch", "system_job"), (ActorKind.Ai, "ai", "ai") })
        {
            var seq = await SeqAsync(fx, e.X.Org);
            var ex = await ActAsync(e.X.Org, kind, e.X.AdminAId, source, "PackRecordSignatureLevelService", "SaveAsync",
                new { level = "simple", effectiveFrom = "2027-03-12", reason = "Lower the level (machine attempt, QA)" }, strings: [e.Rt]);
            Assert.True(Is(ex, 403, ActorNotAllowed), $"{kind}/{source} SaveAsync: 403 {ActorNotAllowed}, got {Show(ex)}");
            await OneRowAsync(e.X.Org, seq, db, $"{kind} level change", "record_type_level", e.Rt);

            seq = await SeqAsync(fx, e.X.Org);
            ex = await ActAsync(e.X.Org, kind, e.X.AdminAId, source, "PackRecordSignatureLevelService", "ApproveAsync", null, [lower], [e.Rt]);
            Assert.True(Is(ex, 403, ActorNotAllowed), $"{kind}/{source} ApproveAsync: 403 {ActorNotAllowed}, got {Show(ex)}");
            await OneRowAsync(e.X.Org, seq, db, $"{kind} level approval", "record_type_level", e.Rt);
        }

        Assert.Equal(levelsBefore, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.record_type_signature_level"));
        Assert.Equal(0L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.record_type_signature_level WHERE id = @i AND approved_at IS NOT NULL", ("i", lower)));
    }

    [Fact] // REC-50-AC3 (red first, RC11 / RS-6): a Part 11 type whose layout has addendum_signature: the addendum without the ceremony is 422 addendum_signature_required and nothing is stored; with password and code ONE addendum and ONE signature of subject pack_record_addendum are stored, the signature verifies, records.packaddendum.signed is audited, the record's own signatures and hash are unchanged; a type without the key takes an unsigned addendum as today; reopen is refused with one row
    public async Task REC50_AC3_GivenAddendumSignatureType_WhenAddendumWithoutThenWithCeremony_ThenRefusedThenSigned()
    {
        var w = await R15c.WorldAsync(fx, "r15-50a3");
        var pack = await AddendaPackAsync(fx, w.X);
        var rec = await LockedAsync(fx, w.X, w.Rosalie, w.Dana, pack.Signed, "CAL");
        var own = await OwnSigsAsync(fx, w.X.Org, rec);

        await R9Calc.RefusedAsync(await AddendumAsync(w.Dana.Client, rec, AddendumBody("Re-read of gauge 7 after the visit (QA)")), 422, AddendumSigRequired, null, "no ceremony");
        Assert.Equal(0L, await AddendaAsync(fx, w.X.Org, rec));
        var wrong = await AddendumAsync(w.Dana.Client, rec, AddendumBody("Re-read of gauge 7 after the visit (QA)", R15c.WrongPassword, CodeOf(w.Dana)));
        Assert.True((int)wrong.StatusCode is >= 400 and < 500, $"a wrong password is refused: {(int)wrong.StatusCode} {await wrong.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await AddendaAsync(fx, w.X.Org, rec));

        var signed = await R9Calc.OkAsync(await AddendumAsync(w.Dana.Client, rec, AddendumBody("Re-read of gauge 7 after the visit (QA)", fx.Password, CodeOf(w.Dana))), "signed addendum");
        Assert.Equal(1L, await AddendaAsync(fx, w.X.Org, rec));
        Assert.Equal(1L, await AddendumSigsAsync(fx, w.X.Org, rec));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.X.Org, AddendumSigned));
        Assert.Equal(own, await OwnSigsAsync(fx, w.X.Org, rec));
        var sig = R9Calc.G(signed, "signatureId") ?? await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.record_signature WHERE subject_kind = 'pack_record_addendum' ORDER BY signed_at DESC LIMIT 1"));
        Assert.Equal("verified", await ResultAsync(await VerifyRecAsync(w.X.AdminA, sig), "verify the addendum signature"));

        var plain = await LockedAsync(fx, w.X, w.Rosalie, w.Dana, pack.Plain, "BR");
        await R9Calc.OkAsync(await AddendumAsync(w.Dana.Client, plain, AddendumBody("Batch number corrected on the label (QA)")), "a type without the key: unsigned addendum");
        Assert.Equal(0L, await AddendumSigsAsync(fx, w.X.Org, plain));
        var seq = await SeqAsync(fx, w.X.Org);
        // F1669 (Developer): reopen needs pack_records.administer, so the refusal of a locked regulated record is asserted for an administrator
        await R9Calc.RefusedAsync(await R2Pack.ReopenAsync(w.X.AdminA, rec), 409, "record_sealed_regulated", null, "reopen a locked record");
        Assert.Single(await SinceOfAsync(fx, w.X.Org, seq, R12Rec.RegulatedRefused));
    }

    [Fact] // REC-50-AC5 (red first): the signed addendum sent twice with one operation id stores one addendum and one signature; the final slot signature sent again gives one signature and 409 signature_already_signed; Nadia (Bravo) editing, adding an addendum to or raising the level of Alpha's record gets the unknown 404 and no Alpha row is written
    public async Task REC50_AC5_GivenReplayAndForeignAdministrator_WhenActing_ThenOneRowAnd404()
    {
        var w = await R15c.WorldAsync(fx, "r15-50a5");
        var pack = await AddendaPackAsync(fx, w.X);
        var rec = R9Calc.Id(await R2Pack.CreateOkAsync(w.Rosalie.Client, R2Pack.RecordBody(pack.Signed, w.X.South, "CAL-R-" + Hex(4), new() { ["note"] = "Gauge 9 checked (QA)" }), "create"));
        var v = await VersionAsync(w.Dana.Client, rec);
        var body = SigBody(1, v, fx.Password, CodeOf(w.Dana));
        var op = Guid.NewGuid().ToString();
        await R9Calc.OkAsync(await PostSigAsync(w.Dana.Client, rec, body), "the final slot signature");
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Dana, rec, 1, F.Both), 409, AlreadySigned, null, "the final signature sent again (sequential replay; deterministic, role rule)");
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, rec, 1));

        var addendum = AddendumBody("Re-read of gauge 9 after the visit (QA)", fx.Password, CodeOf(w.Dana));
        await R9Calc.OkAsync(await AddendumAsync(w.Dana.Client, rec, addendum, op), "the signed addendum");
        var replay = await AddendumAsync(w.Dana.Client, rec, addendum, op);
        Assert.True(replay.IsSuccessStatusCode || (int)replay.StatusCode == 409, $"the replay answers the first result or 409: {(int)replay.StatusCode}");
        Assert.Equal(1L, await AddendaAsync(fx, w.X.Org, rec));
        Assert.Equal(1L, await AddendumSigsAsync(fx, w.X.Org, rec));

        var b = await R15c.WorldAsync(fx, "r15-50a5b");
        var seq = await SeqAsync(fx, w.X.Org);
        var random = await R15.NotFoundAsync(await R2Pack.AddendumAsync(b.X.AdminA, Guid.CreateVersion7(), "note", "x", "Foreign attempt (QA)"), "random");
        Assert.Equal(random, await R15.NotFoundAsync(await AddendumAsync(b.X.AdminA, rec, AddendumBody("Foreign attempt (QA)", fx.Password, null)), "Nadia adds an addendum"));
        Assert.Equal(404, (int)(await R2Pack.PatchAsync(b.X.AdminA, rec, new() { ["note"] = "changed" }, 1)).StatusCode);
        Assert.Equal(404, (int)(await R2Pack.SaveLevelAsync(b.X.AdminA, pack.Signed, "part11", Day(1, 19))).StatusCode);
        Assert.Empty(await SinceAsync(fx, w.X.Org, seq));
    }
}
