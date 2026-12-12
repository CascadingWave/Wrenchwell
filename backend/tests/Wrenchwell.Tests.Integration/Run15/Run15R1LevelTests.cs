using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R1 pack gate, settings, per-type level for core kinds and switch-off blockers (QA, red first): REC-01, REC-03, REC-04. The shipped
/// regulated_records content (spec 3.3) is loaded through the production loader (R15.RrLoadedAsync); dates are the R9Clk 2027 calendar
/// (2027-01-18, R3Sig.Day16). The per-type level read of work-order signing (REC-03-AC3/AC4) runs in the Run 3 work-order world on the real clock,
/// so its level rows are harness rows effective 2020-01-01 (a fixed date always in the past; no date derived from today). Not tested here
/// (reason): REC-03-AC1's closeout signings on 2027-02-20 and 03-02 (the closeout chain on the real clock; the policy read below proves the level
/// is read per subject, Gate 4 regression covers the closeout), REC-04-AC2's closeout-awaiting-verification blocker item (same world; the pack
/// record half is tested), REC-01-AC4's site override (Run 12 switch tests cover site scope).
/// </summary>
public sealed class Run15R1LevelTests(TestDatabase fx)
{
    private static readonly string[] Statements = ["not_compliance_claim", "applicability_is_yours", "scope_note", "switch_off_new_only"];
    private static readonly string[] TurnsOn = ["signature_manifestation", "signature_content_version", "per_type_signature_level", "signing_statement", "signature_verify_all", "view_as_signed"];

    // ============================================================================ REC-01 (settings and the switch)

    [Fact] // REC-01-AC1: with the notice confirmed at version 1 and the reason "Start validation pilot", the settings read shows the four statements, the six turns_on behaviours, content version 1.0.0 with its date and citation, and the switch reason; pack_switch.changed carries Mara, the reason and the notice version
    public async Task REC01_AC1_GivenPackOn_WhenSettingsRead_ThenNoticeBehavioursAndVersion()
    {
        var x = await OrgAsync(fx, "r15-01a1");
        Now = Day16(8);
        var packId = await RrOnAsync(fx, x);
        var res = await x.AdminA.GetAsync(Settings);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET /regulated-records/settings: {(int)res.StatusCode} {text}");
        // Run 15 R2 (disclosed amendment, F1641): the content version bumps per round (RC2); the expected version is read from the shipped content file, not a literal "1.0.0"
        var shipped = (string)JsonNode.Parse(File.ReadAllText(Path.Combine(ShippedRrFolder, RrPack + ".pack.json")))!["content"]!["version"]!;
        foreach (var code in Statements.Concat(TurnsOn).Append(RrNotice).Append(shipped).Append("21 CFR").Append("Start validation pilot"))
            Assert.True(text.Contains(code, StringComparison.Ordinal), $"settings names {code}: {text}");
        var audit = await R12Pack.AuditRowsAsync(fx, x.Org, R12Pack.SwitchChanged, packId);
        var row = Assert.Single(audit);
        Assert.Contains(x.AdminAId.ToString(), row, StringComparison.Ordinal);
        Assert.Contains("Start validation pilot", row, StringComparison.Ordinal);
        Assert.Contains(RrNotice, row, StringComparison.Ordinal);
    }

    [Fact] // REC-01-AC2 (negative control): with the pack off the settings read answers 404 with the unknown-resource body; existing signing and verify are unchanged
    public async Task REC01_AC2_GivenPackOff_WhenSettingsRead_Then404AndSigningUnchanged()
    {
        var x = await OrgAsync(fx, "r15-01a2");
        await RrLoadedAsync(fx);
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await SlottedAsync(dana.Client, x, "RR-1");
        // F1627 (Developer): the settings read needs configuration.view (spec 4.1); the 404 is asserted for a caller who holds it (a signer without it gets 403 first)
        await NotFoundAsync(await x.AdminA.GetAsync(Settings), "settings with the pack off");
        Now = Day16(9);
        await SignOkAsync(fx, dana, rec, 1, what: "slot signing with regulated_records off");
        Assert.Equal("verified", await ResultAsync(await VerifyRecAsync(x.AdminA, await SigIdAsync(fx, x.Org, rec, 1)), "verify with regulated_records off"));
    }

    [Fact] // REC-01-AC3 (SA34/F1628: 422 since Run 12, pinned by Run12 R1NoticeSwitchTests): switch-on without a confirmation is 422 notice_confirmation_required, with a stale version notice_version_stale; two identical switch-ons at once leave one open switch row and one pack_switch.changed row
    public async Task REC01_AC3_GivenNotice_WhenSwitchOnUnconfirmedStaleThenTwice_ThenRefusedAndOneRow()
    {
        var x = await OrgAsync(fx, "r15-01a3");
        var packId = await RrLoadedAsync(fx);
        Now = Day16(8);
        await R9Calc.RefusedAsync(await RrSwitchAsync(x.AdminA, packId, "on"), 422, R12Pack.ConfirmationRequired, null, "no confirmation");
        await R9Calc.RefusedAsync(await RrSwitchAsync(x.AdminA, packId, "on", null, "Start validation pilot", R12Pack.Confirmation(RrNotice, 2)), 422, R12Pack.VersionStale, null, "stale notice version");
        Assert.Empty(await R12Pack.OpenRowsAsync(fx, x.Org, packId, null));
        var both = await Task.WhenAll(
            RrSwitchAsync(x.AdminA, packId, "on", null, "Start validation pilot", R12Pack.Confirmation(RrNotice, 1)),
            RrSwitchAsync(x.AdminA, packId, "on", null, "Start validation pilot", R12Pack.Confirmation(RrNotice, 1)));
        Assert.True(both.Count(Is2xx) >= 1, "one switch-on succeeds");
        Assert.Single(await R12Pack.OpenRowsAsync(fx, x.Org, packId, null));
        Assert.Single(await R12Pack.AuditRowsAsync(fx, x.Org, R12Pack.SwitchChanged, packId));
    }

    [Fact] // REC-01-AC4: Nadia (Bravo, pack off) reads the settings: 404, and her confirmation naming the pack changes nothing in Alpha; control: Mara (Alpha, on) reads 200
    public async Task REC01_AC4_GivenOtherOrganization_WhenSettingsRead_ThenOwnStateOnly()
    {
        var a = await OrgAsync(fx, "r15-01a4");
        Now = Day16(8);
        var packId = await RrOnAsync(fx, a);
        var b = await OrgAsync(fx, "r15-01a4b");
        await NotFoundAsync(await b.AdminA.GetAsync(Settings), "Nadia reads settings (Bravo off)");
        var alphaRows = await R12Pack.OpenRowsAsync(fx, a.Org, packId, null);
        _ = await R12Pack.ConfirmAsync(b.AdminA, packId, RrNotice, 1, null);
        Assert.Equal(alphaRows, await R12Pack.OpenRowsAsync(fx, a.Org, packId, null));
        Assert.Equal(HttpStatusCode.OK, (await a.AdminA.GetAsync(Settings)).StatusCode);
    }

    // ============================================================================ REC-03 (per-type level for core kinds)

    [Fact] // REC-03-AC1: with regulated_records on, Mara saves part11 for work_order effective 2027-03-01 with the reason "Pilot line": stored, audited records.signaturelevel.set naming Mara and the reason; today the core kind is the unknown-type 404
    public async Task REC03_AC1_GivenPackOn_WhenLevelSavedForWorkOrder_ThenStoredAndAudited()
    {
        var x = await OrgAsync(fx, "r15-03a1");
        Now = Day16(8);
        await RrOnAsync(fx, x);
        var saved = await R9Calc.OkAsync(await R2Pack.SaveLevelAsync(x.AdminA, "work_order", "part11", "2027-03-01", "Pilot line"), "save work_order part11");
        var id = R9Calc.Id(saved);
        var row = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT level, to_char(effective_from, 'YYYY-MM-DD'), proposed_by::text FROM app.record_type_signature_level WHERE id = @i", ("i", id)));
        Assert.Equal([$"part11|2027-03-01|{x.AdminAId}"], row);
        var audit = await R2Pack.AuditTextAsync(fx, x.Org, R2Pack.LevelSet);
        Assert.Contains("Pilot line", audit, StringComparison.Ordinal);
        Assert.Contains(x.AdminAId.ToString(), audit, StringComparison.Ordinal);
    }

    [Fact] // REC-03-AC2: with work_order at part11, a lowering is stored proposed and the level stays part11 until a different administrator approves; Mara's self-approval is refused; a back-dated save is 422; a second row for the same date is 409
    public async Task REC03_AC2_GivenPart11InForce_WhenLoweredSelfApprovedBackdatedDuplicated_ThenRules()
    {
        var x = await OrgAsync(fx, "r15-03a2");
        Now = Day16(8);
        await RrOnAsync(fx, x);
        await R9Calc.OkAsync(await R2Pack.SaveLevelAsync(x.AdminA, "work_order", "part11", "2027-01-18"), "part11 from today");
        var lower = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.SaveLevelAsync(x.AdminA, "work_order", "simple", "2027-01-19", "Pilot ended"), "lowering proposed"));
        Assert.Equal("false", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT (approved_at IS NOT NULL)::text FROM app.record_type_signature_level WHERE id = @i", ("i", lower))));
        var self = await R2Pack.ApproveLevelAsync(x.AdminA, "work_order", lower);
        Assert.True((int)self.StatusCode is >= 400 and < 500, $"self-approval refused: {(int)self.StatusCode}");
        await R9Calc.RefusedAsync(await R2Pack.SaveLevelAsync(x.AdminA, "work_order", "part11", "2027-01-17"), 422, null, null, "back-dated");
        await R9Calc.RefusedAsync(await R2Pack.SaveLevelAsync(x.AdminA, "work_order", "part11", "2027-01-19"), 409, null, null, "duplicate date");
        await R9Calc.OkAsync(await R2Pack.ApproveLevelAsync(x.AdminB, "work_order", lower), "Owen approves");
    }

    [Fact] // REC-03-AC3 (gate, negative control): Nadia's organization has regulated_records off: her save for work_order answers the unknown-type 404 and nothing is written
    public async Task REC03_AC3_GivenPackOff_WhenLevelSavedForCoreKind_Then404AndNothingWritten()
    {
        var b = await OrgAsync(fx, "r15-03a3");
        await RrLoadedAsync(fx);
        Now = Day16(8);
        await NotFoundAsync(await R2Pack.SaveLevelAsync(b.AdminA, "work_order", "part11", "2027-03-01"), "Nadia saves with the pack off");
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.record_type_signature_level l JOIN rules.record_type t ON t.id = l.record_type_id WHERE t.code = 'work_order'"));
    }

    [Fact] // REC-03-AC5: Nadia lists Alpha's work_order levels and sees Bravo's (none); Mara's same save twice with one operation id returns the first row and writes no second
    public async Task REC03_AC5_GivenReplayAndOtherOrganization_WhenLevelsSavedAndListed_ThenOneRowAndScoped()
    {
        var x = await OrgAsync(fx, "r15-03a5");
        Now = Day16(8);
        await RrOnAsync(fx, x);
        var op = Guid.NewGuid().ToString();
        var body = new Dictionary<string, object?> { ["level"] = "part11", ["effectiveFrom"] = "2027-03-01", ["reason"] = "Pilot line" };
        var first = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, R2Pack.LevelsPath("work_order"), body, op), "save"));
        var again = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, R2Pack.LevelsPath("work_order"), body, op), "replay"));
        Assert.Equal(first, again);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_type_signature_level l JOIN rules.record_type t ON t.id = l.record_type_id WHERE t.code = 'work_order'"));
        var b = await OrgAsync(fx, "r15-03a5b");
        var list = await b.AdminA.GetAsync(R2Pack.LevelsPath("work_order"));
        Assert.DoesNotContain(first.ToString(), await list.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    private async Task<(WoQa.Ctx X, Guid Step)> StepWorldAsync(string key, bool orgPart11)
    {
        var x = await WoQa.SetupAsync(fx, key);
        await R4bQa.SignatureRulesAsync(fx, x, part11: orgPart11, throttleCount: 10, noticeCount: 10);
        var tec = await R4bQa.PersonAsync(fx, x, "TEC", "dana", false, x.O.Org.SiteId);
        var (t, _) = await R4bQa.TemplateAsync(x, "R15 level " + Hex(4), [R4aQa.Step("check", "Guard refitted"), R4aQa.Step("signature", "Technician sign-off", meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, tec.Id);
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start");
        return (x, await R4aQa.StepIdAsync(x.Admin, wo, "Technician sign-off"));
    }

    /// <summary>Owner-context harness: an approved per-type level row for <paramref name="code"/> effective 2020-01-01 (data set-up; the save route is REC-03-AC1/AC2).</summary>
    private async Task LevelRowAsync(WoQa.Ctx x, string code, string level)
    {
        var type = await fx.RecordTypeIdAsync(x.Org, code);
        await fx.SuperExecAsync("""
            INSERT INTO app.record_type_signature_level (org_id, id, record_type_id, level, effective_from, reason, proposed_by, proposed_at, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, uuidv7(), @t, @l, DATE '2020-01-01', 'QA per-type level', @a, now(), @b, now(), @a, @a)
            """, ("o", x.Org), ("t", type), ("l", level), ("a", x.O.Org.AdminId), ("b", x.O.Admin2Id));
    }

    [Fact] // REC-03-AC3 / PD5 (red first): an approved work_order_step row at part11 decides the step's level over the organization rule (off): the step policy answers part11; today the organization rule alone decides (simple)
    public async Task REC03_GivenStepLevelRowPart11_WhenStepPolicyRead_ThenPart11()
    {
        var (x, step) = await StepWorldAsync("r15-03p1", orgPart11: false);
        Assert.Equal("simple", R9Calc.S(await R4bQa.PolicyAsync(x.Admin, step), "level")); // control: no row = the organization rule
        await LevelRowAsync(x, "work_order_step", "part11");
        Assert.Equal("part11", R9Calc.S(await R4bQa.PolicyAsync(x.Admin, step), "level"));
    }

    [Fact] // REC-03-AC4: with the organization rule on (every subject part11), an approved work_order_step row at simple makes the step simple, while a subject with no row stays part11
    public async Task REC03_AC4_GivenOrgRuleOnAndStepRowSimple_WhenPoliciesRead_ThenRowWinsEitherDirection()
    {
        var (x, step) = await StepWorldAsync("r15-03a4", orgPart11: true);
        Assert.Equal("part11", R9Calc.S(await R4bQa.PolicyAsync(x.Admin, step), "level")); // control
        await LevelRowAsync(x, "work_order_step", "simple");
        Assert.Equal("simple", R9Calc.S(await R4bQa.PolicyAsync(x.Admin, step), "level"));
        Assert.Equal("part11", R9Calc.S(await R4bQa.PolicyAsync(x.Admin), "level"));
    }

    // ============================================================================ REC-04 (switch-off blockers)

    private async Task<(R9Calc.Ctx X, Guid Rr, R2Pack.Person Dana, R2Pack.Person Lena, R2Pack.Person Owen, Guid Blocking, Guid Simple)> BlockingAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(8);
        var rr = await RrOnAsync(fx, x);
        await Part11Async(x, Slotted);
        var dana = await SignerAsync(fx, x, "Dana");
        var lena = await SignerAsync(fx, x, "Lena");
        var owen = await SignerAsync(fx, x, "Owen");
        var blocking = await SlottedAsync(dana.Client, x, "RR-P11");
        var simple = await RecordAsync(dana.Client, x, Meeting, "SM-1", new() { ["topic"] = "Ladder safety" });
        return (x, rr, dana, lena, owen, blocking, simple);
    }

    [Fact] // REC-04-AC2 / REC-04-AC3: a part11 record with required slots unsigned blocks the regulated_records switch-off and is listed; a simple-level record is not; the answer names the offStatements; nothing is switched; Ravi (Plant 2 only) sees counts and no item
    public async Task REC04_AC2_GivenPart11RecordAwaitingSignature_WhenSwitchOffAsked_ThenListedAndRefused()
    {
        var b = await BlockingAsync("r15-04a2");
        var res = await b.X.AdminA.GetAsync($"{R2Pack.V1}/packs/{b.Rr}/switch-blockers");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"switch-blockers: {(int)res.StatusCode} {text}");
        var view = (JsonNode.Parse(text) as JsonObject)!;
        Assert.Contains(Arr(view, "items"), i => R9Calc.G(i, "recordId") == b.Blocking);
        Assert.DoesNotContain(Arr(view, "items"), i => R9Calc.G(i, "recordId") == b.Simple);
        var off = view["offStatements"] as JsonArray;
        Assert.True(off is { Count: >= 1 }, "offStatements: " + text);
        Assert.Contains("switch_off_new_only", off!.ToJsonString(), StringComparison.Ordinal);

        Now = Day16(9);
        await R9Calc.RefusedAsync(await RrSwitchAsync(b.X.AdminA, b.Rr, "off", null, "Pilot over"), 409, "pack_switch_blocked", null, "switch-off with a pending part11 signature");
        Assert.Contains("|on|", (await R12Pack.OpenRowsAsync(fx, b.X.Org, b.Rr, null)).Single() + "|", StringComparison.Ordinal);

        var ravi = (JsonNode.Parse(await (await b.X.OutOfSite.GetAsync($"{R2Pack.V1}/packs/{b.Rr}/switch-blockers")).Content.ReadAsStringAsync()) as JsonObject)!;
        Assert.Empty(Arr(ravi, "items"));
        Assert.True((int?)ravi["hiddenCount"] >= 1 || (ravi["counts"]?.ToJsonString() ?? string.Empty).Any(char.IsDigit), "Ravi sees counts: " + ravi.ToJsonString());
    }

    [Fact] // REC-04-AC4: Nadia (Bravo) asks for the regulated_records blockers: none of Alpha's records; two switch-offs of one pack at once: one pack_switch row and one audit row move
    public async Task REC04_AC4_GivenOtherOrganizationAndConcurrentSwitches_WhenBlockersReadAndSwitched_ThenScopedAndOneChange()
    {
        var a = await BlockingAsync("r15-04a4");
        var b = await OrgAsync(fx, "r15-04a4b");
        var nadia = await b.AdminA.GetAsync($"{R2Pack.V1}/packs/{a.Rr}/switch-blockers");
        Assert.DoesNotContain(a.Blocking.ToString(), await nadia.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        var c = await OrgAsync(fx, "r15-04a4c");
        Now = Day16(8);
        var rr = await RrOnAsync(fx, c);
        var auditBefore = (await R12Pack.AuditRowsAsync(fx, c.Org, R12Pack.SwitchChanged, rr)).Count;
        Now = Day16(9);
        var both = await Task.WhenAll(RrSwitchAsync(c.AdminA, rr, "off", null, "Pilot over"), RrSwitchAsync(c.AdminB, rr, "off", null, "Pilot over"));
        Assert.True(both.Count(Is2xx) >= 1, "a switch-off succeeds");
        Assert.Single(await R12Pack.OpenRowsAsync(fx, c.Org, rr, null));
        Assert.Equal(auditBefore + 1, (await R12Pack.AuditRowsAsync(fx, c.Org, R12Pack.SwitchChanged, rr)).Count);
    }

    [Fact] // REC-04-AC5: Dana, Lena and Owen sign the three required slots (part11: password and code): the blocker no longer lists the record, the switch-off succeeds with the reason audited, the signatures verify afterwards
    public async Task REC04_AC5_GivenBlockingRecordSigned_WhenSwitchOffRetried_ThenSucceedsAndSignaturesVerify()
    {
        var b = await BlockingAsync("r15-04a5");
        // Run 15 R2 (disclosed amendment, F1642): with regulated_records on, a Part 11 signer needs an identity attestation (PD13 backstop, 403
        // signature_identity_unverified otherwise); the three signers are attested by administrator B (Run 15 R2 convention C8)
        foreach (var p in new[] { b.Dana, b.Lena, b.Owen }) await R15b.AttestAsync(b.X.AdminB, p.Id);
        Now = Day16(9);
        await SignOkAsync(fx, b.Dana, b.Blocking, 1, F.Both);
        await SignOkAsync(fx, b.Lena, b.Blocking, 2, F.Both);
        await SignOkAsync(fx, b.Owen, b.Blocking, 3, F.Both);
        var view = await R9Calc.OkAsync(await b.X.AdminA.GetAsync($"{R2Pack.V1}/packs/{b.Rr}/switch-blockers"), "blockers after signing");
        Assert.DoesNotContain(Arr(view, "items"), i => R9Calc.G(i, "recordId") == b.Blocking);
        Now = Day16(10);
        await R9Calc.OkAsync(await RrSwitchAsync(b.X.AdminA, b.Rr, "off", null, "Pilot over"), "switch-off");
        Assert.Contains("Pilot over", string.Join(" ", await R12Pack.AuditRowsAsync(fx, b.X.Org, R12Pack.SwitchChanged, b.Rr)), StringComparison.Ordinal);
        Assert.Equal("verified", await ResultAsync(await VerifyRecAsync(b.X.AdminA, await SigIdAsync(fx, b.X.Org, b.Blocking, 3)), "verify after the switch-off"));
    }
}
