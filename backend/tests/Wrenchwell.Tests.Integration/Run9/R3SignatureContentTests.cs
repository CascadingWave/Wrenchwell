using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R3, PEN-19 signature record content (AC1 to AC7), red first. Record signatures (app.record_signature, D36) carry record_version, hash_alg
/// and the stored canonical content (R2 column signed_content); work-order signatures (app.signature, sealed) gain hash_alg (default sha256-jcs),
/// signer_actor_kind (default person) and a nullable record_version, and their signed content goes to the NEW append-only app.signature_content
/// (K519, D33). Verify and as-signed are audit.view (D38); a signature without stored content answers content_not_stored, never verified (K521).
/// Routes and shapes: R3Sig Q2, Q4. Rows are read with to_jsonb so a column spelling (signer_name vs signer_name_printed) is not part of the
/// contract. Not tested here (reason): the closeout kinds (completion, verification, return to service, addendum) of AC4 need the full closeout
/// chain (their verify is the same SignatureVerifier path; covered by the Gate 4 regression of the closeout suites); the superseded state of
/// AC4 (no superseding route is reachable for a record signature in this run; a work-order supersede is pre-existing behaviour); print and
/// export of AC7 (frontend and E2E).
/// </summary>
public sealed class R3SignatureContentTests(TestDatabase fx)
{
    private async Task<(R9Calc.Ctx X, R2Pack.Person Dana, Guid Record, Guid Sig)> SignedAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await SlottedAsync(dana.Client, x, "CA-0419", "worn seal");
        Now = Day16(9, 30);
        _signedFrom = await R7.DbNowAsync(fx); // K741: the database clock read before and after the signing request
        await SignOkAsync(fx, dana, rec, 1);
        _signedTo = await R7.DbNowAsync(fx);
        return (x, dana, rec, await SigIdAsync(fx, x.Org, rec, 1));
    }

    private DateTimeOffset _signedFrom;
    private DateTimeOffset _signedTo;

    /// <summary>Run 9 R7 (disclosed amendment, register K741, authorized by the Orchestrator): the signing time is the database clock (DE4).</summary>
    private void AssertSignedInWindow(string? signedAt) =>
        Assert.InRange(DateTimeOffset.Parse(signedAt!, System.Globalization.CultureInfo.InvariantCulture), _signedFrom.AddMilliseconds(-5), _signedTo.AddMilliseconds(5));

    private Task<JsonObject> RowAsync(Guid org, string table, Guid id) =>
        fx.AsAppAsync(org, async c => (JsonNode.Parse(await Sql.ScalarAsync<string>(c, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE id = @i", ("i", id))) as JsonObject)!);

    private static string? Str(JsonObject row, params string[] keys) => keys.Select(k => R9Calc.S(row, k)).FirstOrDefault(v => v is not null);

    private static byte[] FromBytea(string? pgBytea) => Convert.FromHexString((pgBytea ?? string.Empty).Replace("\\x", string.Empty, StringComparison.Ordinal));

    // ============================================================================ AC1

    [Fact] // PEN-19-AC1: Dana signs slot 1 (authored) at 09:30 Chicago: record_version = the record's version, hash_alg sha256-jcs, the stored content re-hashes (RFC 8785) to record_hash, the printed name and signed_at 15:30Z are stored; renaming Dana later leaves the stored name unchanged
    public async Task PEN19_AC1_GivenSlottedRecord_WhenSigned_ThenVersionAlgorithmContentAndPrintedNameStored()
    {
        var (x, dana, rec, sig) = await SignedAsync("p19-ac1");
        var version = await VersionAsync(dana.Client, rec);
        var row = await RowAsync(x.Org, "record_signature", sig);
        Assert.Equal(version.ToString(System.Globalization.CultureInfo.InvariantCulture), R9Calc.S(row, "record_version"));
        Assert.Equal("sha256-jcs", R9Calc.S(row, "hash_alg"));
        var content = row["signed_content"];
        Assert.True(content is not null, "the signed content is stored");
        var text = content is JsonValue v && v.TryGetValue<string>(out var s) ? s : content!.ToJsonString();
        Assert.Equal(Convert.ToHexString(JcsHash(text)), Convert.ToHexString(FromBytea(R9Calc.S(row, "record_hash"))));
        Assert.Contains("worn seal", text, StringComparison.Ordinal);
        Assert.Equal(dana.Name, Str(row, "signer_name_printed", "signer_name"));
        // Run 9 R7 (disclosed amendment, register K741, authorized by the Orchestrator): the signing time is the database clock (DE4); was Day16(9, 30)
        AssertSignedInWindow(R9Calc.S(row, "signed_at"));

        await fx.SuperExecWithoutTriggersAsync("UPDATE app.app_user SET full_name = full_name || '-Cole' WHERE id = @u", ("u", dana.Id));
        Assert.Equal(dana.Name, Str(await RowAsync(x.Org, "record_signature", sig), "signer_name_printed", "signer_name"));
    }

    [Fact] // PEN-19-AC1 / K519 (work order): a step signature stores hash_alg sha256-jcs, signer_actor_kind person, a record_version, and ONE app.signature_content row whose canonical text re-hashes to record_hash
    public async Task PEN19_AC1_K519_GivenStepSignature_WhenSigned_ThenSignatureContentRowAndNewColumns()
    {
        var (x, tec, wo, step) = await StepAsync("p19-wo-ac1");
        var sig = WoQa.Id(await R4bQa.SignedAsync(await R4bQa.SignStepAsync(tec.Client, step), "sign the step"));
        var row = await RowAsync(x.Org, "signature", sig);
        Assert.Equal("sha256-jcs", R9Calc.S(row, "hash_alg"));
        Assert.Equal("person", R9Calc.S(row, "signer_actor_kind"));
        Assert.False(string.IsNullOrEmpty(R9Calc.S(row, "record_version")), "a new work-order signature stores the order's version (K519)");
        var contents = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT to_jsonb(t)::text FROM app.signature_content t WHERE signature_id = @s", ("s", sig)));
        Assert.Single(contents);
        var c = (JsonNode.Parse(contents[0]) as JsonObject)!;
        var stored = c["signed_content"] ?? c["content"];
        Assert.True(stored is not null, "app.signature_content holds the canonical text (signed_content or content)");
        var text = stored is JsonValue v && v.TryGetValue<string>(out var s) ? s : stored!.ToJsonString();
        Assert.Equal(Convert.ToHexString(JcsHash(text)), Convert.ToHexString(FromBytea(R9Calc.S(row, "record_hash"))));
        _ = wo;
    }

    private async Task<(WoQa.Ctx X, R4bQa.Person Tec, Guid Wo, Guid Step)> StepAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        await R4bQa.SignatureRulesAsync(fx, x, throttleCount: 10, noticeCount: 10);
        var tec = await R4bQa.PersonAsync(fx, x, "TEC", "tess", false, x.O.Org.SiteId);
        var (t, _) = await R4bQa.TemplateAsync(x, "R3 content " + key, [R4aQa.Step("check", "Guard refitted"), R4aQa.Step("signature", "Technician sign-off", meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, tec.Id);
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start by the assignee");
        return (x, tec, wo, await R4aQa.StepIdAsync(x.Admin, wo, "Technician sign-off"));
    }

    // ============================================================================ AC2

    [Fact] // PEN-19-AC2: root_cause changed by the owner-context harness after signing: verify answers changed_after_signing, the as-signed view still shows "worn seal" and the signed version, the live record shows "operator error"; records.signature.verified written once with the result
    public async Task PEN19_AC2_GivenSignedFieldChanged_WhenVerified_ThenChangedAfterSigningAndAsSignedKeepsContent()
    {
        var (x, dana, rec, sig) = await SignedAsync("p19-ac2");
        var version = await VersionAsync(dana.Client, rec);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = jsonb_set(fields, '{root_cause}', '\"operator error\"') WHERE id = @r", ("r", rec));

        Now = Day16(11);
        Assert.Equal("changed_after_signing", await ResultAsync(await VerifyRecAsync(x.AdminA, sig), "verify"));
        var asSigned = await R9Calc.OkAsync(await AsSignedRecAsync(x.AdminA, sig), "as-signed");
        Assert.Contains("worn seal", asSigned["signedContent"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("operator error", asSigned["signedContent"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(version, (int?)asSigned["recordVersion"]);
        Assert.Equal("operator error", R2Pack.Field(await R2Pack.GetAsync(dana.Client, rec), "root_cause"));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, RecVerified, sig));
        Assert.Contains("changed_after_signing", await R2Pack.AuditTextAsync(fx, x.Org, RecVerified, sig), StringComparison.Ordinal);
    }

    [Fact] // PEN-19-AC2 control: an untouched signature verifies as verified (the verifier can say yes)
    public async Task PEN19_AC2_Control_GivenUntouchedSignature_WhenVerified_ThenVerified()
    {
        var (x, _, _, sig) = await SignedAsync("p19-ac2c");
        Assert.Equal("verified", await ResultAsync(await VerifyRecAsync(x.AdminA, sig), "verify untouched"));
    }

    // ============================================================================ AC3

    [Fact] // PEN-19-AC3: the stored content edited by the owner-context harness: verify answers stored_content_altered, not changed_after_signing
    public async Task PEN19_AC3_GivenStoredContentAltered_WhenVerified_ThenStoredContentAltered()
    {
        var (x, _, _, sig) = await SignedAsync("p19-ac3");
        // portable edit for text or jsonb storage: replace the signed value inside the stored content (column type read from the catalog)
        await fx.SuperExecWithoutTriggersAsync($$"""
            DO $do$ DECLARE t text; BEGIN
              SELECT format_type(atttypid, atttypmod) INTO t FROM pg_attribute WHERE attrelid = 'app.record_signature'::regclass AND attname = 'signed_content';
              EXECUTE format('UPDATE app.record_signature SET signed_content = replace(signed_content::text, %L, %L)::%s WHERE id = %L', 'worn seal', 'worn gasket', t, '{{sig}}');
            END $do$;
            """);
        Assert.Equal("stored_content_altered", await ResultAsync(await VerifyRecAsync(x.AdminA, sig), "verify altered content"));
    }

    // ============================================================================ AC4 (table-driven over the reachable kinds)

    [Fact] // PEN-19-AC4 (work-order step kind): a step field that feeds the content builder changed by the harness: verify answers changed_after_signing; the as-signed view still shows the signed label text
    public async Task PEN19_AC4_GivenStepSignatureAndChangedStep_WhenVerified_ThenChangedAfterSigning()
    {
        var (x, tec, _, step) = await StepAsync("p19-wo-ac4");
        var sig = WoQa.Id(await R4bQa.SignedAsync(await R4bQa.SignStepAsync(tec.Client, step), "sign the step"));
        Assert.Equal("verified", await ResultAsync(await VerifyWoAsync(x.Admin, sig), "verify untouched step signature (control)"));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, WoVerified, sig)); // one verified audit row per verify (about the signature)
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order_step SET note = 'edited after signing (QA harness)' WHERE id = @s", ("s", step));
        Assert.Equal("changed_after_signing", await ResultAsync(await VerifyWoAsync(x.Admin, sig), "verify changed step"));
        var asSigned = await R9Calc.OkAsync(await AsSignedWoAsync(x.Admin, sig), "as-signed");
        Assert.Contains("Technician sign-off", asSigned["signedContent"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("edited after signing", asSigned["signedContent"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(2L, await R9Calc.AuditAsync(fx, x.Org, WoVerified, sig)); // the second verify writes its own row, about the signature
        Assert.Equal(2L, await R9Calc.AuditAsync(fx, x.Org, WoVerified)); // and none about anything else
    }

    [Fact] // PEN-19-AC4 / K521 (legacy): a work-order signature with no stored content (signed before Run 9: its content row removed by the harness) answers content_not_stored, never verified; the as-signed view says "As-signed content not stored (signed before Run 9)"
    public async Task PEN19_AC4_K521_GivenLegacySignatureWithoutContent_WhenVerified_ThenContentNotStored()
    {
        var (x, tec, _, step) = await StepAsync("p19-wo-legacy");
        var sig = WoQa.Id(await R4bQa.SignedAsync(await R4bQa.SignStepAsync(tec.Client, step), "sign the step"));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.signature_content WHERE signature_id = @s", ("s", sig))); // detector control
        await fx.SuperExecWithoutTriggersAsync("DELETE FROM app.signature_content WHERE signature_id = @s", ("s", sig));
        var result = await ResultAsync(await VerifyWoAsync(x.Admin, sig), "verify legacy");
        Assert.Equal("content_not_stored", result);
        var asSigned = await R9Calc.OkAsync(await AsSignedWoAsync(x.Admin, sig), "as-signed legacy");
        Assert.Contains(LegacyNotice, asSigned.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory] // PEN-19-AC4 / K521 (subjects with no signing path, A9): a signature row of inspection_record or work_order_approval (inserted by the harness, no stored content) answers content_not_stored, never verified
    [InlineData("inspection_record")]
    [InlineData("work_order_approval")]
    public async Task PEN19_AC4_K521_GivenSubjectWithoutSigningPath_WhenVerified_ThenContentNotStored(string subjectType)
    {
        var (x, tec, _, step) = await StepAsync("p19-nopath-" + subjectType[..4]);
        var sig = WoQa.Id(await R4bQa.SignedAsync(await R4bQa.SignStepAsync(tec.Client, step), "sign the step"));
        var copy = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync($"""
            INSERT INTO app.signature SELECT (jsonb_populate_record(NULL::app.signature, to_jsonb(s) || jsonb_build_object('id', @n::text, 'subject_type', '{subjectType}'))).*
            FROM app.signature s WHERE s.id = @s
            """, ("n", copy), ("s", sig));
        Assert.Equal("content_not_stored", await ResultAsync(await VerifyWoAsync(x.Admin, copy), $"verify {subjectType}"));
    }

    // ============================================================================ AC5

    [Fact] // PEN-19-AC5: an administrator of B and a user of A without the record's site get the same 404 body as a random id on verify and as-signed; no verified audit row is written; NC: A's administrator gets 200
    public async Task PEN19_AC5_GivenOtherOrgAndOutOfSite_WhenVerifyOrAsSigned_ThenSame404AndNoAudit()
    {
        var (a, _, _, sig) = await SignedAsync("p19-ac5a");
        var b = await OrgAsync(fx, "p19-ac5b");
        foreach (var (c, who) in new[] { (b.AdminA, "B administrator"), (a.OutOfSite, "A out-of-site administrator") })
        {
            var unknown = await Inv.NotFoundBodyAsync(await VerifyRecAsync(c, Guid.CreateVersion7()), $"{who}: verify unknown id");
            Assert.Contains(Problem404, unknown, StringComparison.Ordinal);
            Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await VerifyRecAsync(c, sig), $"{who}: verify A's signature"));
            Assert.Equal(await Inv.NotFoundBodyAsync(await AsSignedRecAsync(c, Guid.CreateVersion7()), $"{who}: as-signed unknown"),
                await Inv.NotFoundBodyAsync(await AsSignedRecAsync(c, sig), $"{who}: as-signed A's signature"));
        }

        Assert.Equal(0L, await R9Calc.AuditAsync(fx, b.Org, RecVerified));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, a.Org, RecVerified, sig));
    }

    [Fact] // NC1 (PEN-19-AC5): A's administrator (audit.view, all sites) verifies and reads the as-signed view: 200
    public async Task NC1_PEN19_AC5_GivenOwnAuditor_WhenVerifying_Then200()
    {
        var (a, _, _, sig) = await SignedAsync("p19-ac5nc");
        Assert.Equal(HttpStatusCode.OK, (await AsSignedRecAsync(a.AdminA, sig)).StatusCode);
        Assert.True((await VerifyRecAsync(a.AdminA, sig)).IsSuccessStatusCode);
    }

    [Fact] // PEN-19-AC5 / D38: a signer without audit.view (pack_records verbs only) is refused verify (403), and nothing is audited as verified
    public async Task PEN19_AC5_GivenSignerWithoutAuditView_WhenVerifying_Then403()
    {
        var (x, dana, _, sig) = await SignedAsync("p19-perm");
        Assert.Equal(HttpStatusCode.Forbidden, (await VerifyRecAsync(dana.Client, sig)).StatusCode);
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, x.Org, RecVerified, sig));
    }

    // ============================================================================ AC6

    [Fact] // PEN-19-AC6: records.signature.signed carries the sig_* audit columns (signer id, meaning, time, record-version hash); verify writes records.signature.verified with the result; the audit chain still verifies intact
    public async Task PEN19_AC6_GivenSignedAndVerified_WhenAuditRead_ThenSigColumnsAndChainIntact()
    {
        var (x, dana, rec, sig) = await SignedAsync("p19-ac6");
        var row = await fx.AsAppAsync(x.Org, async c => (JsonNode.Parse(await Sql.ScalarAsync<string>(c,
            "SELECT to_jsonb(e)::text FROM audit.audit_event e WHERE action = @a AND (entity_id = @s OR entity_id = @r) ORDER BY seq LIMIT 1", ("a", Signed), ("s", sig), ("r", rec))) as JsonObject)!);
        Assert.Equal(dana.Id.ToString(), R9Calc.S(row, "sig_signer_id"));
        Assert.False(string.IsNullOrEmpty(R9Calc.S(row, "sig_meaning")), "sig_meaning filled");
        Assert.False(string.IsNullOrEmpty(R9Calc.S(row, "sig_time")), "sig_time filled");
        Assert.False(string.IsNullOrEmpty(R9Calc.S(row, "sig_record_version_hash")), "sig_record_version_hash filled");

        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = jsonb_set(fields, '{root_cause}', '\"operator error\"') WHERE id = @r", ("r", rec));
        Assert.Equal("changed_after_signing", await ResultAsync(await VerifyRecAsync(x.AdminA, sig), "verify"));
        Assert.Contains("changed_after_signing", await R2Pack.AuditTextAsync(fx, x.Org, RecVerified, sig), StringComparison.Ordinal);
        var chain = await R9Calc.OkAsync(await x.AdminA.PostAsync("/api/v1/audit/verify", null), "audit chain verify");
        Assert.Equal("intact", (string?)chain["result"]);
    }

    [Fact] // PEN-19-AC6 / RS audit: with records.signature.verified refused at the database the verify call fails and leaves no verified row (same transaction); control: it then succeeds
    public async Task PEN19_AC6_GivenForcedAuditFailure_WhenVerifying_ThenCallFailsAndNoRow()
    {
        var (x, _, _, sig) = await SignedAsync("p19-ac6f");
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, RecVerified, () => VerifyRecAsync(x.AdminA, sig));
        Assert.False(res.IsSuccessStatusCode, $"verify with the audit write refused must fail: {(int)res.StatusCode}");
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, x.Org, RecVerified, sig));
        Assert.True((await VerifyRecAsync(x.AdminA, sig)).IsSuccessStatusCode, "control: verify succeeds once the audit write is allowed");
    }

    // ============================================================================ AC7 (API half)

    [Fact] // PEN-19-AC7 (API): the record's signature list carries the signature block: printed name, meaning, signed time, record version, "sha256-jcs" and a 12-hex hash prefix
    public async Task PEN19_AC7_GivenSignedRecord_WhenSignaturesListed_ThenSignatureBlockFields()
    {
        var (_, dana, rec, sig) = await SignedAsync("p19-ac7");
        var block = (await R9Calc.ListAsync(dana.Client, SignaturesPath(rec))).Single(r => R9Calc.G(r, "id") == sig);
        Assert.Equal(dana.Name, R9Calc.S(block, "signerName"));
        Assert.Equal("authored", R9Calc.S(block, "meaning"));
        Assert.Equal("sha256-jcs", R9Calc.S(block, "hashAlg"));
        Assert.Equal(await VersionAsync(dana.Client, rec), (int?)block["recordVersion"]);
        Assert.Matches("^[0-9a-f]{12}$", R9Calc.S(block, "hashPrefix") ?? string.Empty);
        // Run 9 R7 (disclosed amendment, register K741, authorized by the Orchestrator): the signing time is the database clock (DE4); was Day16(9, 30)
        AssertSignedInWindow(R9Calc.S(block, "signedAt"));
    }

    [Fact] // PEN-19-AC7 (work order API): the work order's signature list carries recordVersion and hashAlg (SignatureView additive fields)
    public async Task PEN19_AC7_GivenSignedStep_WhenOrderSignaturesListed_ThenVersionAndAlgorithm()
    {
        var (x, tec, wo, step) = await StepAsync("p19-wo-ac7");
        var sig = WoQa.Id(await R4bQa.SignedAsync(await R4bQa.SignStepAsync(tec.Client, step), "sign the step"));
        var list = await R9Calc.ListAsync(x.Admin, $"/api/v1/work-orders/{wo}/signatures");
        var view = list.Single(r => R9Calc.G(r, "id") == sig);
        Assert.Equal("sha256-jcs", R9Calc.S(view, "hashAlg"));
        Assert.True(view["recordVersion"] is not null, "recordVersion in the work order signature view");
    }
}
