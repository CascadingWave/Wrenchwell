using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R1 verify, as-signed and bulk verify (QA, red first): REC-04 (D1), REC-06, REC-09 (v2 content, PD4), REC-10 (D2, the one classifier),
/// REC-12 (bulk verify, nightly), REC-14. Helpers and seams: R15 (Run15R1Support.cs). The entries' people map to the fixtures: Dana, Lena, Owen
/// are pack_records signers at South ("Plant 1"); Sam Reyes (audit.view) is administrator A; Ravi Menon (scoped to Plant 2) is the
/// out-of-site administrator; Nadia Cole is administrator A of a second organization (Bravo). Not tested here (reason): the work-order half of
/// the bulk run (needs the closeout world on the real clock; the classifier is unit-tested and the route answers both stores; Gate 4 regression),
/// the Tools audit-verify exit code (a separate process: structural REC12_AC3 pins the wiring) and the restore environment of REC-12-AC5.
/// </summary>
public sealed class Run15R1VerifyTests(TestDatabase fx)
{
    private async Task<(R9Calc.Ctx X, R2Pack.Person Dana, Guid Rec, Guid Sig)> HoldSignedAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await RecordAsync(dana.Client, x, Hold, "RR-1", new() { ["template"] = "standard", ["defect"] = "Brake lamp out" });
        Now = Day16(9);
        await SignOkAsync(fx, dana, rec, 1, what: "Dana signs slot 1 (authored)");
        return (x, dana, rec, await SigIdAsync(fx, x.Org, rec, 1));
    }

    private async Task<(R9Calc.Ctx X, R2Pack.Person Dana, Guid Rec, Guid Sig)> SlottedSignedAsync(string key, string title = "RR-1")
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await SlottedAsync(dana.Client, x, title, "worn seal");
        Now = Day16(9);
        await SignOkAsync(fx, dana, rec, 1);
        return (x, dana, rec, await SigIdAsync(fx, x.Org, rec, 1));
    }

    // ============================================================================ REC-04 / REC-14 (defect D1)

    [Fact] // REC-04-AC1 (red first, defect D1; spec 11 item 1): after the owning pack is switched off an old signature still lists its name, time and meaning, verify answers 200 verified and as-signed 200 with the stored content; today both answer 404
    public async Task REC04_AC1_D1_GivenSignedRecord_WhenPackSwitchedOff_ThenListVerifyAndAsSignedStillServed()
    {
        var (x, dana, rec, sig) = await HoldSignedAsync("r15-d1");
        Assert.Equal("verified", await ResultAsync(await VerifyRecAsync(x.AdminA, sig), "verify before the switch-off (control)"));
        Now = Day16(10);
        await R9Calc.OkAsync(await SwitchPackAsync(x.AdminA, R2Pack.PackCode, "off"), "Mara switches test_pack off (no pending required slot)");

        var block = (await R9Calc.ListAsync(x.AdminA, SignaturesPath(rec))).Single(r => R9Calc.G(r, "id") == sig);
        Assert.Equal(dana.Name, R9Calc.S(block, "signerName"));
        Assert.Equal("authored", R9Calc.S(block, "meaning"));
        Assert.False(string.IsNullOrEmpty(R9Calc.S(block, "signedAt")));
        var verify = await VerifyRecAsync(x.AdminA, sig);
        Assert.True(verify.StatusCode == HttpStatusCode.OK, $"D1: verify after the switch-off answers 200, got {(int)verify.StatusCode}: {await verify.Content.ReadAsStringAsync()}");
        Assert.Equal("verified", await ResultAsync(verify, "verify after the switch-off"));
        var asSigned = await AsSignedRecAsync(x.AdminA, sig);
        Assert.True(asSigned.StatusCode == HttpStatusCode.OK, $"D1 / REC-14-AC3: as-signed after the switch-off answers 200, got {(int)asSigned.StatusCode}");
        Assert.Contains("Brake lamp out", (await R9Calc.OkAsync(asSigned, "as-signed"))["signedContent"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // REC-04-AC3 / REC-14-AC3: after the switch-off, Bravo's administrator and the out-of-site administrator still meet the same 404 body as a random id on verify and as-signed (the visibility checks stay)
    public async Task REC14_AC3_GivenPackOff_WhenForeignOrOutOfSiteCallerVerifies_ThenSame404AsRandom()
    {
        var (a, _, _, sig) = await HoldSignedAsync("r15-14c");
        Now = Day16(10);
        await R9Calc.OkAsync(await SwitchPackAsync(a.AdminA, R2Pack.PackCode, "off"), "test_pack off");
        var b = await OrgAsync(fx, "r15-14cb");
        foreach (var (c, who) in new[] { (b.AdminA, "Nadia (Bravo)"), (a.OutOfSite, "Ravi (Plant 2 only)") })
        {
            var unknown = await NotFoundAsync(await VerifyRecAsync(c, Guid.CreateVersion7()), $"{who}: verify random id");
            Assert.Equal(unknown, await NotFoundAsync(await VerifyRecAsync(c, sig), $"{who}: verify Alpha's signature"));
            Assert.Equal(await NotFoundAsync(await AsSignedRecAsync(c, Guid.CreateVersion7()), $"{who}: as-signed random"), await NotFoundAsync(await AsSignedRecAsync(c, sig), $"{who}: as-signed Alpha"));
        }

        Assert.Equal(0L, await R9Calc.AuditAsync(fx, a.Org, RecVerified, sig));
    }

    // ============================================================================ REC-10 (defect D2 and the classifier)

    [Fact] // REC-10-AC4 (red first, defect D2; spec 11 item 2): a layout type with two slots and lock on signing, both signed so the record is locked at the signed version: each signature verifies; a status set to another value answers changed_after_signing; restored, a field changed answers changed_after_signing; today both answer changed_after_signing untouched
    public async Task REC10_AC4_D2_GivenLockedRecord_WhenVerified_ThenVerifiedUntouchedAndChangesDetected()
    {
        var e = await R12Rec.FixtureOrgAsync(fx, "r15d2");
        var rec = await R12Rec.ClaimAsync(e.Marcus.Client, e, "RR-L1");
        await R12Rec.SignBothAsync(fx, e, rec);
        Assert.Equal("locked", (await R12Rec.LockRowAsync(fx, e.X.Org, rec)).Status); // detector control: locked at the signed version
        var s1 = await SigIdAsync(fx, e.X.Org, rec, 1);
        var s2 = await SigIdAsync(fx, e.X.Org, rec, 2);
        Assert.Equal("verified", await ResultAsync(await VerifyRecAsync(e.X.AdminA, s1), "D2: slot 1 of the locked record"));
        Assert.Equal("verified", await ResultAsync(await VerifyRecAsync(e.X.AdminA, s2), "D2: slot 2 of the locked record"));

        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET status = 'closed' WHERE id = @r", ("r", rec));
        Assert.Equal("changed_after_signing", await ResultAsync(await VerifyRecAsync(e.X.AdminA, s1), "status changed to closed"));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET status = 'locked', fields = jsonb_set(fields, '{summary}', '\"Two cords (QA harness)\"') WHERE id = @r", ("r", rec));
        Assert.Equal("changed_after_signing", await ResultAsync(await VerifyRecAsync(e.X.AdminA, s2), "field changed on the locked record"));
    }

    [Fact] // REC-10-AC1: a copy of S1 (same stored content and hash) pointed at RR-2 answers signature_subject_mismatch (today changed_after_signing); the same copy aimed at a Bravo record is refused by the composite foreign key
    public async Task REC10_AC1_GivenCopiedSignatureRow_WhenVerified_ThenSubjectMismatchAndForeignCopyRefused()
    {
        var (x, dana, _, s1) = await SlottedSignedAsync("r15-10a1");
        var rr2 = await SlottedAsync(dana.Client, x, "RR-2", "cracked hose");
        var copy = Guid.CreateVersion7();
        var row = await RowAsync(fx, x.Org, "record_signature", s1);
        row["id"] = copy.ToString();
        row["pack_record_id"] = rr2.ToString();
        var insert = await R2Pack.InsertCopySqlAsync(fx, "app", "record_signature");
        await fx.SuperExecWithoutTriggersAsync(insert, ("j", row.ToJsonString()));
        Assert.Equal("signature_subject_mismatch", await ResultAsync(await VerifyRecAsync(x.AdminA, copy), "verify the copied row"));
        Assert.Equal("verified", await ResultAsync(await VerifyRecAsync(x.AdminA, s1), "control: the original still verifies"));

        var b = await OrgAsync(fx, "r15-10a1b");
        Now = Day16(10);
        var nadiaSigner = await SignerAsync(fx, b, "Nadia");
        var bravoRec = await SlottedAsync(nadiaSigner.Client, b, "RR-B1", "bravo seal");
        row["id"] = Guid.CreateVersion7().ToString();
        row["pack_record_id"] = bravoRec.ToString();
        var ex = await Record.ExceptionAsync(() => fx.SuperExecAsync(insert, ("j", row.ToJsonString())));
        Assert.True(ex is PostgresException { SqlState: "23503" }, $"a copy naming Bravo's record under Alpha's org_id is refused by the composite foreign key: {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Fact] // REC-10-AC2: a changed field, then (restored) a changed stored text, then no stored content answer changed_after_signing, stored_content_altered, content_not_stored in that order; untouched it verifies
    public async Task REC10_AC2_GivenThreeFaults_WhenVerified_ThenEachNamed()
    {
        var (x, _, rec, sig) = await SlottedSignedAsync("r15-10a2");
        Assert.Equal("verified", await ResultAsync(await VerifyRecAsync(x.AdminA, sig), "untouched"));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = jsonb_set(fields, '{root_cause}', '\"operator error\"') WHERE id = @r", ("r", rec));
        Assert.Equal("changed_after_signing", await ResultAsync(await VerifyRecAsync(x.AdminA, sig), "field changed"));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = jsonb_set(fields, '{root_cause}', '\"worn seal\"') WHERE id = @r", ("r", rec));
        var original = StoredText(await RowAsync(fx, x.Org, "record_signature", sig));
        var hash = (await RowAsync(fx, x.Org, "record_signature", sig))["record_hash"];
        await SetStoredAsync(fx, sig, original.Replace("worn seal", "worn gasket", StringComparison.Ordinal), R3Sig.JcsHash(original));
        Assert.Equal("stored_content_altered", await ResultAsync(await VerifyRecAsync(x.AdminA, sig), "stored text changed"));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.record_signature SET signed_content = NULL WHERE id = @s", ("s", sig));
        Assert.Equal("content_not_stored", await ResultAsync(await VerifyRecAsync(x.AdminA, sig), "no stored content"));
        _ = hash;
    }

    [Fact] // REC-10-AC3: a stored content_schema of "v9" (written with an honest hash by the harness) answers content_schema_unsupported, never verified; today the live compare answers changed_after_signing
    public async Task REC10_AC3_GivenUnknownContentSchema_WhenVerified_ThenUnsupported()
    {
        var (x, _, _, sig) = await SlottedSignedAsync("r15-10a3");
        await RewriteStoredAsync(fx, x.Org, sig, o => o["content_schema"] = "v9");
        Assert.Equal("content_schema_unsupported", await ResultAsync(await VerifyRecAsync(x.AdminA, sig), "verify a v9 signature"));
    }

    [Fact] // REC-10-AC5: Bravo's verify of an Alpha signature id is the random-id 404; Sam verifies S1 twice with one operation id: each verify writes its own records.signature.verified row and both answer identically
    public async Task REC10_AC5_GivenReplayAndForeignCaller_WhenVerified_ThenTwoRowsAndSame404()
    {
        var (x, _, _, sig) = await SlottedSignedAsync("r15-10a5");
        var b = await OrgAsync(fx, "r15-10a5b");
        Assert.Equal(await NotFoundAsync(await VerifyRecAsync(b.AdminA, Guid.CreateVersion7()), "random"), await NotFoundAsync(await VerifyRecAsync(b.AdminA, sig), "Nadia verifies Alpha's id"));
        var op = Guid.NewGuid().ToString();
        var first = await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{R2Pack.V1}/record-signatures/{sig}/verify", new { }, op), "verify 1");
        var second = await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{R2Pack.V1}/record-signatures/{sig}/verify", new { }, op), "verify 2 (same operation id)");
        Assert.Equal(R9Calc.S(first, "result"), R9Calc.S(second, "result"));
        Assert.Equal(R9Calc.S(first, "hash"), R9Calc.S(second, "hash"));
        // QA reading (disclosed): the existing operation-id replay answers the first result without a second row (green on main); "each verify
        // writes its own row" is read as each DISTINCT verify request (a new operation id)
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, RecVerified, sig));
        var third = await R9Calc.OkAsync(await VerifyRecAsync(x.AdminA, sig), "verify 3 (new operation id)");
        Assert.Equal(R9Calc.S(first, "result"), R9Calc.S(third, "result"));
        Assert.Equal(2L, await R9Calc.AuditAsync(fx, x.Org, RecVerified, sig));
    }

    // ============================================================================ REC-09 (content shape v2, PD4)

    [Fact] // REC-09-AC2 (new for v2; PD4): a slot signature of an entry-bearing layout record stores content_schema "v2" with the entries that are not post_lock (by seq); a later change of one entry's field answers changed_after_signing; today the entries are not signed and the change verifies
    public async Task REC09_AC2_GivenEntryBearingRecord_WhenSignedAndEntryChanged_ThenV2ContentAndChangeDetected()
    {
        var e = await R12Rec.FixtureOrgAsync(fx, "r15v2");
        var rec = await R12Rec.ClaimAsync(e.Marcus.Client, e, "RR-4");
        await R9Calc.OkAsync(await R12Rec.PointAsync(e.Marcus.Client, rec, "P-1"), "entry P-1");
        await R9Calc.OkAsync(await R12Rec.PointAsync(e.Marcus.Client, rec, "P-2", "pneumatic"), "entry P-2");
        await R3Sig.SignOkAsync(fx, e.Marcus, rec, 1, what: "Marcus signs slot 1 once (one signature covers the entries)");
        var sig = await SigIdAsync(fx, e.X.Org, rec, 1);
        var stored = (JsonNode.Parse(StoredText(await RowAsync(fx, e.X.Org, "record_signature", sig))) as JsonObject)!;
        Assert.Equal("v2", R9Calc.S(stored, "content_schema"));
        var entries = Arr(stored, "entries");
        Assert.Equal(["P-1", "P-2"], entries.Select(en => R9Calc.S(en["fields"], "code")));
        Assert.Equal([1, 2], entries.Select(en => (int)en["seq"]!));
        Assert.Equal("verified", await ResultAsync(await VerifyRecAsync(e.X.AdminA, sig), "untouched v2 signature"));

        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record_entry SET fields = jsonb_set(fields, '{code}', '\"P-9\"') WHERE pack_record_id = @r AND seq = 1", ("r", rec));
        Assert.Equal("changed_after_signing", await ResultAsync(await VerifyRecAsync(e.X.AdminA, sig), "an entry field changed after signing"));
    }

    [Fact] // PD4 proof (REC-09-AC2 control): an old v1 signature of an entry-bearing record (stored without content_schema and entries, honest hash) still verifies after the v2 builder lands; a Run 9 record without a layout keeps v1 content (no content_schema key)
    public async Task PD4_GivenOldV1SignatureOfEntryBearingRecord_WhenVerified_ThenStillVerified()
    {
        var e = await R12Rec.FixtureOrgAsync(fx, "r15pd4");
        var rec = await R12Rec.ClaimAsync(e.Marcus.Client, e, "RR-5");
        await R9Calc.OkAsync(await R12Rec.PointAsync(e.Marcus.Client, rec, "P-1"), "entry P-1");
        await R3Sig.SignOkAsync(fx, e.Marcus, rec, 1, what: "Marcus signs slot 1");
        var sig = await SigIdAsync(fx, e.X.Org, rec, 1);
        await RewriteStoredAsync(fx, e.X.Org, sig, o =>
        {
            o.Remove("content_schema");
            o.Remove("entries");
        });
        Assert.Equal("verified", await ResultAsync(await VerifyRecAsync(e.X.AdminA, sig), "an old v1 signature of an entry-bearing record"));

        var (x, _, _, s9) = await SlottedSignedAsync("r15-pd4b");
        var v1 = StoredText(await RowAsync(fx, x.Org, "record_signature", s9));
        Assert.DoesNotContain("content_schema", v1, StringComparison.Ordinal);
        Assert.Equal("verified", await ResultAsync(await VerifyRecAsync(x.AdminA, s9), "a Run 9 v1 signature"));
    }

    // ============================================================================ REC-06

    [Theory] // REC-06-AC1 / REC-02-AC2 / REC-05-AC3: an UPDATE of any stored column (the M264 columns included) of a record signature is refused WW001 by the frozen trigger (superuser probe, rolled back); the row is unchanged
    [InlineData("meaning_label = 'Approved by someone else'")]
    [InlineData("content_version_id = NULL")]
    [InlineData("signer_name_printed = 'Someone Else'")]
    [InlineData("signed_at = signed_at - interval '1 day'")]
    [InlineData("meaning = 'approved'")]
    public async Task REC06_AC1_GivenSignedSlot_WhenStoredColumnUpdated_ThenWW001(string set)
    {
        var (x, _, _, sig) = await SlottedSignedAsync("r15-06-" + Hex(4));
        var before = (await RowAsync(fx, x.Org, "record_signature", sig)).ToJsonString();
        await using (var super = await fx.OpenAsync(DbRole.Super))
        await using (var tx = await super.BeginTransactionAsync())
        {
            var ex = await R9Calc.TryAsync(super, $"UPDATE app.record_signature SET {set} WHERE id = @s", ("s", sig));
            Assert.True(ex?.SqlState == "WW001", $"{set}: refused WW001: {ex?.SqlState} {ex?.MessageText}");
            await tx.RollbackAsync();
        }

        Assert.Equal(before, (await RowAsync(fx, x.Org, "record_signature", sig)).ToJsonString());
    }

    [Fact] // REC-06-AC1: ww_app holds no DELETE (42501) and TRUNCATE is refused; the row stays
    public async Task REC06_AC1_GivenSignedSlot_WhenDeletedOrTruncated_ThenRefused()
    {
        var (x, _, rec, sig) = await SlottedSignedAsync("r15-06d");
        var del = await Record.ExceptionAsync(() => fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, "DELETE FROM app.record_signature WHERE id = @s", ("s", sig)), commit: true));
        Assert.True(del is PostgresException { SqlState: "42501" }, $"DELETE as ww_app: {(del as PostgresException)?.SqlState}");
        await using (var super = await fx.OpenAsync(DbRole.Super))
        await using (var tx = await super.BeginTransactionAsync())
        {
            Assert.NotNull(await R9Calc.TryAsync(super, "TRUNCATE app.record_signature"));
            await tx.RollbackAsync();
        }

        Assert.Equal(1L, await RecSigCountAsync(fx, x.Org, rec));
    }

    // ============================================================================ REC-12 (bulk verify)

    [Fact] // REC-12-AC1 (control that says yes): a locked record's two signatures, an untouched slot signature and a signature of a record edited after signing (older version) checked: checked 4, one superseded_by_later_version (not a mismatch), zero mismatches; one run row and one records.signature.verifiedall row; today the route is absent (404)
    public async Task REC12_AC1_GivenCleanSignatures_WhenVerifyAll_ThenCountsAndOneRunRow()
    {
        var e = await R12Rec.FixtureOrgAsync(fx, "r15-12a1");
        var locked = await R12Rec.ClaimAsync(e.Marcus.Client, e, "RR-A");
        await R12Rec.SignBothAsync(fx, e, locked);
        var plain = await R12Rec.ClaimAsync(e.Marcus.Client, e, "RR-B");
        await R3Sig.SignOkAsync(fx, e.Marcus, plain, 1);
        var older = await R12Rec.ClaimAsync(e.Marcus.Client, e, "RR-C");
        await R3Sig.SignOkAsync(fx, e.Marcus, older, 1);
        // "edited normally before the freeze existed": the harness moves the record to a later version with a changed field
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET record_version = record_version + 1, fields = jsonb_set(fields, '{summary}', '\"Edited later (QA)\"') WHERE id = @r", ("r", older));

        var run = await R9Calc.OkAsync(await VerifyAllAsync(e.X.AdminA), "Sam verifies every signature");
        Assert.Equal(4, Num(run, "checked", "checkedCount"));
        Assert.Equal(0, Num(run, "mismatchCount", "mismatches_count") ?? -1);
        Assert.Equal(1, CountOf(run, "superseded_by_later_version"));
        Assert.Equal(3, Num(run, "verified", "verifiedCount"));
        Assert.True(run["firstMismatch"] is null, "no first mismatch on a clean run");
        Assert.Equal(1L, await RunRowsAsync(fx, e.X.Org));
        Assert.Equal(1L, await AuditCountAsync(fx, e.X.Org, VerifiedAll));
    }

    private async Task<(R12Rec.Ext E, Guid Changed, Guid Altered, Guid Locked)> PlantedAsync(string key)
    {
        var e = await R12Rec.FixtureOrgAsync(fx, key);
        var locked = await R12Rec.ClaimAsync(e.Marcus.Client, e, "RR-A");
        await R12Rec.SignBothAsync(fx, e, locked);
        var changed = await R12Rec.ClaimAsync(e.Marcus.Client, e, "RR-B");
        await R3Sig.SignOkAsync(fx, e.Marcus, changed, 1);
        var altered = await R12Rec.ClaimAsync(e.Marcus.Client, e, "RR-C");
        await R3Sig.SignOkAsync(fx, e.Marcus, altered, 1);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = jsonb_set(fields, '{summary}', '\"Planted change (QA harness)\"') WHERE id = @r", ("r", changed));
        var sig = await SigIdAsync(fx, e.X.Org, altered, 1);
        var text = StoredText(await RowAsync(fx, e.X.Org, "record_signature", sig));
        await SetStoredAsync(fx, sig, text.Replace("Hand grinder", "Bench grinder", StringComparison.Ordinal), R3Sig.JcsHash(text));
        return (e, changed, altered, locked);
    }

    [Fact] // REC-12-AC2: a field changed at the signed version and a stored text edited are named by kind; the first mismatch names the record, signer and time; mismatches lists both; the locked untouched record verifies clean in the same run
    public async Task REC12_AC2_GivenPlantedEdits_WhenVerifyAll_ThenMismatchesNamed()
    {
        var (e, changed, altered, _) = await PlantedAsync("r15-12a2");
        var run = await R9Calc.OkAsync(await VerifyAllAsync(e.X.AdminA), "verify all");
        Assert.Equal(4, Num(run, "checked", "checkedCount"));
        Assert.Equal(2, Num(run, "mismatchCount"));
        Assert.Equal(1, CountOf(run, "changed_after_signing"));
        Assert.Equal(1, CountOf(run, "stored_content_altered"));
        Assert.Equal(2, CountOf(run, "verified")); // the locked record's two signatures (D2)
        var first = run["firstMismatch"] as JsonObject;
        Assert.True(first is not null, "the first mismatch is named: " + run.ToJsonString());
        Assert.Contains(R9Calc.G(first, "recordId"), new Guid?[] { changed, altered });
        Assert.Equal(e.Marcus.Id, R9Calc.G(first, "signerUserId"));
        Assert.False(string.IsNullOrEmpty(R9Calc.S(first, "signedAt")));
        var mismatches = Arr(run, "mismatches");
        Assert.Equal(2, mismatches.Length);
        Assert.Equal(["changed_after_signing", "stored_content_altered"], mismatches.Select(m => R9Calc.S(m, "result")).Order(StringComparer.Ordinal));
        var stored = await fx.AsAppAsync(e.X.Org, c => Sql.ScalarAsync<int>(c, "SELECT mismatch_count FROM app.signature_verification_run ORDER BY created_at DESC LIMIT 1"));
        Assert.Equal(2, stored);
    }

    [Fact] // REC-12-AC3 (negative control): the nightly job fails on a planted mismatch with a message of counts and no content; after the harness restores the data it succeeds; the run rows of both are kept
    public async Task REC12_AC3_GivenPlantedMismatch_WhenNightlyRuns_ThenFailedThenSucceeded()
    {
        var (e, changed, altered, _) = await PlantedAsync("r15-12a3");
        var (status, detail) = await NightlyAsync(fx, e.X.Org);
        Assert.True(status == "failed", $"the nightly job fails on a signature mismatch: {status} {detail}");
        Assert.DoesNotContain("Planted change", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Bench grinder", detail, StringComparison.Ordinal);
        Assert.Matches(@"\d", detail); // counts

        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = jsonb_set(fields, '{summary}', to_jsonb('Hand grinder: one cord and plug under the user''s control (QA)'::text)) WHERE id = @r", ("r", changed));
        var sig = await SigIdAsync(fx, e.X.Org, altered, 1);
        var text = StoredText(await RowAsync(fx, e.X.Org, "record_signature", sig));
        await SetStoredAsync(fx, sig, text.Replace("Bench grinder", "Hand grinder", StringComparison.Ordinal));
        var (again, detail2) = await NightlyAsync(fx, e.X.Org);
        Assert.True(again == "succeeded", $"after the restore the nightly job passes: {again} {detail2}");
        Assert.Equal(2L, await RunRowsAsync(fx, e.X.Org));
    }

    [Fact] // REC-12-AC4: Ravi (Plant 2 only) gets counts and, for the Plant 1 mismatch, "at sites you cannot see" without ids; Nadia's run reads Bravo only; a job-like and a manual run at the same instant append two rows
    public async Task REC12_AC4_GivenOtherSiteOrgAndConcurrency_WhenVerifyAll_ThenScopedAndTwoRows()
    {
        var (e, changed, altered, _) = await PlantedAsync("r15-12a4");
        var ravi = await R9Calc.OkAsync(await VerifyAllAsync(e.X.OutOfSite), "Ravi verifies");
        Assert.Equal(2, Num(ravi, "mismatchCount"));
        var text = ravi.ToJsonString();
        Assert.Contains("at sites you cannot see", text, StringComparison.Ordinal);
        Assert.DoesNotContain(changed.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(altered.ToString(), text, StringComparison.OrdinalIgnoreCase);

        var b = await OrgAsync(fx, "r15-12a4b");
        var nadia = await R9Calc.OkAsync(await VerifyAllAsync(b.AdminA), "Nadia verifies Bravo");
        Assert.Equal(0, Num(nadia, "checked", "checkedCount"));
        Assert.Equal(1L, await RunRowsAsync(fx, b.Org));

        var before = await RunRowsAsync(fx, e.X.Org);
        var both = await Task.WhenAll(VerifyAllAsync(e.X.AdminA), VerifyAllAsync(e.X.AdminB));
        Assert.All(both, r => Assert.True(Is2xx(r), $"concurrent run: {(int)r.StatusCode}"));
        Assert.Equal(before + 2, await RunRowsAsync(fx, e.X.Org));
    }

    [Fact] // REC-12-AC5: a run row is append-only: the superuser UPDATE is refused WW001 (frozen trigger), ww_app UPDATE and DELETE are refused (no grant, 42501); a second run appends a second row (idempotent)
    public async Task REC12_AC5_GivenRunRow_WhenChanged_ThenRefusedAndRunsAppend()
    {
        var (x, _, _, _) = await SlottedSignedAsync("r15-12a5");
        await R9Calc.OkAsync(await VerifyAllAsync(x.AdminA), "run 1");
        await R9Calc.OkAsync(await VerifyAllAsync(x.AdminA), "run 2");
        Assert.Equal(2L, await RunRowsAsync(fx, x.Org));
        await using (var super = await fx.OpenAsync(DbRole.Super))
        await using (var tx = await super.BeginTransactionAsync())
        {
            var ex = await R9Calc.TryAsync(super, "UPDATE app.signature_verification_run SET mismatch_count = mismatch_count WHERE org_id = @o", ("o", x.Org));
            Assert.True(ex?.SqlState == "WW001", $"superuser UPDATE: {ex?.SqlState} {ex?.MessageText}");
            await tx.RollbackAsync();
        }

        foreach (var sql in new[] { "UPDATE app.signature_verification_run SET trigger = 'job'", "DELETE FROM app.signature_verification_run" })
        {
            var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, sql), commit: true));
            Assert.True(ex is PostgresException { SqlState: "42501" }, $"{sql} as ww_app: {(ex as PostgresException)?.SqlState} {ex?.Message}");
        }

        Assert.Equal(2L, await RunRowsAsync(fx, x.Org));
    }

    [Fact] // REC-12 / spec 4.9: a person without audit.view (a pack_records signer) is refused the bulk verify (403) and no run row is written
    public async Task REC12_GivenSignerWithoutAuditView_WhenVerifyAll_Then403()
    {
        var (x, dana, _, _) = await SlottedSignedAsync("r15-12perm");
        var res = await VerifyAllAsync(dana.Client);
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"verify-signatures needs audit.view: {(int)res.StatusCode}");
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));
    }

    // ============================================================================ REC-14

    [Fact] // REC-14-AC1: after an addendum on a signed, locked record the as-signed copy shows the original values and signed version, its hash equals the stored record_hash, verify is verified, the live record shows the addendum
    public async Task REC14_AC1_GivenAddendumAfterLock_WhenAsSignedRead_ThenOriginalAndVerified()
    {
        var e = await R12Rec.FixtureOrgAsync(fx, "r15-14a1");
        var rec = await R12Rec.ClaimAsync(e.Marcus.Client, e, "RR-1");
        await R12Rec.SignBothAsync(fx, e, rec);
        var sig = await SigIdAsync(fx, e.X.Org, rec, 1);
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(e.Marcus.Client, rec, "summary", "Hand grinder and its spare cord (QA)", "Spare cord found on the shelf"), "Dana adds an addendum");
        var asSigned = await R9Calc.OkAsync(await AsSignedRecAsync(e.X.AdminA, sig), "as-signed");
        Assert.Contains("one cord and plug", asSigned["signedContent"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("spare cord", asSigned["signedContent"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        var row = await RowAsync(fx, e.X.Org, "record_signature", sig);
        Assert.Equal(Convert.ToHexString(R3Sig.JcsHash(StoredText(row))), Convert.ToHexString(Convert.FromHexString((R9Calc.S(row, "record_hash") ?? string.Empty).Replace("\\x", string.Empty, StringComparison.Ordinal))));
        Assert.Equal("verified", await ResultAsync(await VerifyRecAsync(e.X.AdminA, sig), "verify after the addendum (D2)"));
    }
}
