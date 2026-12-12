using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using Wrenchwell.Tests.Integration.Run12;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R1+R2 review fixes (orchestrator relay r12fix, items 1 to 7), red first. Item 1: the record-level sign route (POST /pack-records/{id}/sign)
/// and the procedure header approval run the REC-30 device check and the REC-25-AC4 identity attestation backstop at Part 11, as the slot path
/// does. Item 2: the work-order Part 11 signing runs the device check (pack on). Item 3: joining a team that carries pack_records.sign needs an
/// attestation while the pack is on. Item 4 (spec-accuracy evidence, green from the start): both stored-content columns are jsonb with an
/// object CHECK, so a non-JSON stored row cannot exist. Item 5: an entry signature whose entry row is missing is checked stored-only (never a
/// false mismatch). Item 6: the settings read's signers without an attestation use the one holders query (a retired role holds nothing).
/// Item 7: one audit source allow-list.
/// </summary>
public sealed class Run15ReviewFixR12Tests(TestDatabase fx)
{
    private const string Outside = "198.51.100.7";
    private const string Inside = "203.0.113.20";

    // ============================================================================ item 1: record-level sign route

    [Fact] // item 1 / REC-30-AC1 on POST /pack-records/{id}/sign: an approved ranges setting refuses Dana outside the range (403 signature_device_not_allowed, a refusal row, no failed attempt, nothing stored); inside she signs
    public async Task Item1_REC30_AC1_GivenRangesSetting_WhenRecordLevelSignOutsideThenInside_ThenRefusedThenSigned()
    {
        var x = await OrgAsync(fx, "r12f-30a1");
        Now = Day16(7);
        var dana = await IpSignerAsync(fx, x, "Dana", Outside);
        await R15.RrOnAsync(fx, x);
        await AttestAsync(x.AdminB, dana.Id);
        await R3Sig.Part11Async(x, R2Pack.CorrectiveAction);
        Now = Day16(8);
        await SettingAsync(x, RangesKey, x.South, new[] { "203.0.113.0/24" });
        await SettingAsync(x, DeviceCheckKey, x.South, "ranges");
        var ca = R9Calc.Id(await R2Pack.CorrectiveActionAsync(dana.Client, x, "CA-R12-30"));
        Now = Day16(9);
        var attempts = await AttemptsAsync(fx, x.Org, dana.Id);
        var refusedBefore = await RowsWithAsync(fx, x.Org, Refused, DeviceNotAllowed);
        await R9Calc.RefusedAsync(await R2Pack.SignAsync(dana.Client, ca, "approved", fx.Password, CodeOf(dana)), 403, DeviceNotAllowed, null, "record-level sign outside the ranges");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, ca));
        Assert.Equal(refusedBefore + 1, await RowsWithAsync(fx, x.Org, Refused, DeviceNotAllowed));
        Assert.Equal(attempts, await AttemptsAsync(fx, x.Org, dana.Id));
        dana.Client.Headers[R6.RemoteIpHeader] = Inside;
        Now = Day16(9, 5);
        await R9Calc.OkAsync(await R2Pack.SignAsync(dana.Client, ca, "approved", fx.Password, CodeOf(dana)), "record-level sign inside the ranges");
        Assert.Equal(1L, await SigCountAsync(fx, x.Org, ca));
    }

    [Fact] // item 1 / REC-25-AC4 on POST /pack-records/{id}/sign: a signer granted before the switch-on (no attestation) is refused 403 signature_identity_unverified at Part 11, nothing stored; after an attestation she signs
    public async Task Item1_REC25_AC4_GivenUnattestedSigner_WhenRecordLevelPart11Sign_ThenRefusedThenSigns()
    {
        var w = await Part11Async(fx, "r12f-25a4", attest: false);
        await R3Sig.Part11Async(w.X, R2Pack.CorrectiveAction);
        var ca = R9Calc.Id(await R2Pack.CorrectiveActionAsync(w.Dana.Client, w.X, "CA-R12-25"));
        Now = Day16(9);
        await R9Calc.RefusedAsync(await R2Pack.SignAsync(w.Dana.Client, ca, "approved", fx.Password, CodeOf(w.Dana)), 403, IdentityUnverified, null, "record-level sign, no attestation");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, ca));
        Assert.True(await RowsWithAsync(fx, w.X.Org, Refused, IdentityUnverified) >= 1, "the refusal is audited (F1620)");
        await AttestAsync(w.X.AdminB, w.Dana.Id);
        Now = Day16(9, 10);
        await R9Calc.OkAsync(await R2Pack.SignAsync(w.Dana.Client, ca, "approved", fx.Password, CodeOf(w.Dana)), "record-level sign after the attestation");
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, ca));
    }

    [Fact] // item 1 (procedure header approval, no HTTP fixture for a Part 11 procedure approval in budget): the revision signing and the record-level signing call the shared Part 11 signer checks before the ceremony
    public void Item1_GivenDirectCeremonyCallers_WhenRead_ThenSharedPart11ChecksBeforeCeremony()
    {
        foreach (var (file, method) in new[] { ("ProcedureHeaders.cs", "public async Task<Guid> SignRevisionAsync("), ("PackRecordService.cs", "private async Task<PackSignatureView> SignVisibleAsync(") })
        {
            var body = MethodBody(RepoFile("backend", "src", "Wrenchwell.Modules.Retention", file), method);
            var checks = body.IndexOf("part11Checks.EnsureAsync(", StringComparison.Ordinal);
            var ceremonyAt = body.IndexOf("ceremony.VerifyAsync(", StringComparison.Ordinal);
            Assert.True(checks >= 0, $"{file} {method} calls the shared Part 11 signer checks");
            Assert.True(ceremonyAt > checks, $"{file} {method} runs the checks before the ceremony");
        }
    }

    // ============================================================================ item 2: work-order Part 11 device check

    [Fact] // item 2 / REC-30 on the work order path: regulated_records on and an approved registered_devices mode: a browser session signing a Part 11 step is 403 signature_device_not_allowed with a workorders.signature.refused row, nothing stored
    public async Task Item2_GivenRegisteredDevicesModeAndPackOn_WhenWorkOrderPart11Step_ThenDeviceNotAllowed()
    {
        var x = await WoQa.SetupAsync(fx, "r12f-wo30");
        await R4bQa.SignatureRulesAsync(fx, x, part11: true, throttleCount: 10, noticeCount: 10);
        var tec = await R4bQa.PersonAsync(fx, x, "TEC", "omar", false, x.O.Org.SiteId);
        var (t, _) = await R4bQa.TemplateAsync(x, "R12 device " + R9Calc.Hex(4), [R4aQa.Step("signature", "Technician sign-off", meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, tec.Id);
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start");
        var step = await R4aQa.StepIdAsync(x.Admin, wo, "Technician sign-off");
        await R9Calc.OkAsync(await R15.RrSwitchAsync(x.Admin, await R15.RrLoadedAsync(fx), "on", null, "Start validation pilot", R12Pack.Confirmation(R15.RrNotice, 1)), "regulated_records on");
        await fx.SuperExecAsync("""
            INSERT INTO app.pack_site_setting (org_id, id, site_id, pack_code, setting_key, value, reason, effective_from, status, drafted_by, drafted_at, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, uuidv7(), NULL, 'regulated_records', 'regulated_records.signing_device_check', '"registered_devices"'::jsonb, 'Registered devices only (QA)', DATE '2020-01-01', 'approved', @a, now(), @b, now(), @a, @a)
            """, ("o", x.Org), ("a", x.O.Org.AdminId), ("b", x.O.Admin2Id));
        var before = await RowsWithAsync(fx, x.Org, WoRefused, DeviceNotAllowed);
        await R9Calc.RefusedAsync(await R4bQa.SignStepAsync(tec.Client, step, credential: fx.Password), 403, DeviceNotAllowed, null, "a browser session on the work order path");
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, x.Org, step));
        Assert.Equal(before + 1, await RowsWithAsync(fx, x.Org, WoRefused, DeviceNotAllowed));
    }

    // ============================================================================ item 3: team membership grants signing

    [Fact] // item 3 / REC-25 on POST /teams/{id}/members: the pack on, a team carrying pack_records.sign: adding unattested Marcus is 422 identity_attestation_required with one identity.roleassignment.refused row, no membership; attested, he joins
    public async Task Item3_GivenSigningTeam_WhenUnattestedMemberAdded_Then422ThenJoinsAfterAttestation()
    {
        var x = await OrgAsync(fx, "r12f-25team");
        Now = Day16(7);
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "E-record approver", "pack_records.view", "pack_records.sign");
        await R15.RrOnAsync(fx, x);
        Now = Day16(8);
        var marcus = await PlainUserAsync(fx, x, "Marcus");
        var team = R9Calc.Id(await R9Calc.OkAsync(await x.AdminA.PostAsync("/api/v1/teams", new { name = "Quality signers " + R9Calc.Hex(4), description = "QA team", siteId = (Guid?)x.South, rowVersion = (int?)null }), "team"));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"/api/v1/teams/{team}/roles", new { roleId = role, allSites = false, siteIds = new[] { x.South }, reason = "Team signers (QA)" }), "team role (no members yet)");
        var before = await RowsAsync(fx, x.Org, AssignmentRefused);
        await R9Calc.RefusedAsync(await x.AdminA.PostAsync($"/api/v1/teams/{team}/members", new { userId = marcus }), 422, AttestationRequired, null, "unattested member of a signing team");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.team_member WHERE team_id = @t AND user_id = @u", ("t", team), ("u", marcus)));
        Assert.Equal(before + 1, await RowsAsync(fx, x.Org, AssignmentRefused));
        await AttestAsync(x.AdminB, marcus);
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"/api/v1/teams/{team}/members", new { userId = marcus }), "attested member");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.team_member WHERE team_id = @t AND user_id = @u AND left_on IS NULL", ("t", team), ("u", marcus)));
    }

    // ============================================================================ item 4: spec-accuracy evidence (green from the start)

    [Fact] // item 4 (spec-accuracy evidence): app.record_signature.signed_content and app.signature_content.signed_content are jsonb (object CHECK); even the owner with triggers off cannot store non-JSON text (22P02), so JsonDocument.Parse of a stored row cannot throw
    public async Task Item4_GivenJsonbColumns_WhenNonJsonWritten_ThenDatabaseRefuses()
    {
        foreach (var table in new[] { "record_signature", "signature_content" })
        {
            await using var owner = await fx.OpenAsync(DbRole.Owner);
            var type = await Sql.ScalarAsync<string>(owner,
                "SELECT format_type(atttypid, atttypmod) FROM pg_attribute WHERE attrelid = ('app.' || @t)::regclass AND attname = 'signed_content'", ("t", table));
            Assert.Equal("jsonb", type);
            var ex = await Record.ExceptionAsync(() => fx.SuperExecWithoutTriggersAsync($"UPDATE app.{table} SET signed_content = 'not json at all' WHERE false"));
            Assert.True(ex is PostgresException { SqlState: "22P02" }, $"{table}: non-JSON text is refused by the column type: {(ex as PostgresException)?.SqlState} {ex?.Message}");
        }
    }

    // ============================================================================ item 5: entry signature whose entry row is missing

    [Fact] // item 5: an entry signature (pack_record_id subject key) whose entry row is gone is checked stored-only: single verify superseded_stored_only, the bulk run counts no mismatch; today the record rebuild answers signature_subject_mismatch
    public async Task Item5_GivenEntrySignatureWithoutEntryRow_WhenVerified_ThenStoredOnlyNoMismatch()
    {
        var x = await OrgAsync(fx, "r12f-entry");
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var ca = R9Calc.Id(await R2Pack.CorrectiveActionAsync(dana.Client, x, "CA-R12-5"));
        Now = Day16(9);
        await R9Calc.OkAsync(await R2Pack.SignAsync(dana.Client, ca, "approved", fx.Password), "record-level sign");
        var sig = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.record_signature WHERE pack_record_id = @r", ("r", ca)));
        // owner-context harness (triggers and foreign keys off): the row becomes an entry signature whose entry row does not exist
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.record_signature SET entry_id = @e WHERE id = @s", ("e", Guid.CreateVersion7()), ("s", sig));
        await R15.SetStoredAsync(fx, sig, $$"""{"entry_kind":"driver_review","pack_record_id":"{{ca}}","status":"acknowledged"}""");
        Assert.Equal("superseded_stored_only", await ResultAsync(await VerifyRecAsync(x.AdminA, sig), "single verify"));
        var run = await R9Calc.OkAsync(await R15.VerifyAllAsync(x.AdminA), "verify all");
        Assert.Equal(0, R15.Num(run, "mismatchCount", "mismatches_count") ?? -1);
    }

    // ============================================================================ item 6: signers without an attestation

    [Fact] // item 6: Marcus holds pack_records.sign only through a team (granted before the switch-on, no attestation): listed; the team retired: he holds nothing and is not listed (the one holders query: live team, active role)
    public async Task Item6_GivenRetiredSigningTeam_WhenSettingsRead_ThenNotListed()
    {
        var x = await OrgAsync(fx, "r12f-holders");
        Now = Day16(7);
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "E-record approver", "pack_records.view", "pack_records.sign");
        var marcus = await PlainUserAsync(fx, x, "Marcus");
        var team = R9Calc.Id(await R9Calc.OkAsync(await x.AdminA.PostAsync("/api/v1/teams", new { name = "Quality signers " + R9Calc.Hex(4), description = "QA team", siteId = (Guid?)x.South, rowVersion = (int?)null }), "team"));
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"/api/v1/teams/{team}/members", new { userId = marcus }), "member (pack off)");
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"/api/v1/teams/{team}/roles", new { roleId = role, allSites = false, siteIds = new[] { x.South }, reason = "Team signers (QA)" }), "team role (pack off)");
        await R15.RrOnAsync(fx, x);
        Now = Day16(8);
        var listed = (await R9Calc.OkAsync(await x.AdminA.GetAsync(R15.Settings), "settings read")).ToJsonString();
        Assert.Contains(marcus.ToString(), listed, StringComparison.Ordinal);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.team SET status = 'retired' WHERE id = @t", ("t", team));
        var after = (await R9Calc.OkAsync(await x.AdminA.GetAsync(R15.Settings), "settings read after the team is retired")).ToJsonString();
        Assert.DoesNotContain(marcus.ToString(), after, StringComparison.Ordinal);
    }

    // ============================================================================ item 7: one audit source allow-list

    [Fact] // item 7: the audit source allow-list literal lives in one file of backend/src (the shared constant), never copied
    public void Item7_GivenAuditSourceAllowList_WhenSourceScanned_ThenOneDefinition()
    {
        var root = RepoRoot();
        var hits = Directory.EnumerateFiles(Path.Combine(root, "backend", "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("\"ui\", \"api\", \"import_batch\", \"migration\", \"job\", \"public\"", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)).ToList();
        Assert.True(hits.Count == 1, "one definition of the audit source allow-list: " + string.Join(", ", hits));
    }

    // ------------------------------------------------------------------------------------------- helpers

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "backend", "src"))) return dir.FullName;
        }

        throw new DirectoryNotFoundException("backend/src");
    }

    /// <summary>The text of the method whose signature contains <paramref name="signature"/> (to its closing brace at the same depth).</summary>
    private static string MethodBody(string text, string signature)
    {
        var at = text.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, "method " + signature);
        var open = text.IndexOf('{', at);
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[at..(i + 1)];
        }

        return text[at..];
    }
}
