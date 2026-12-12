using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15c;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R3 REC-44 (install and upgrade self-check: signature_integrity, permission_smoke, pack_content_integrity, credential_policy appended to
/// the stored checks, read-only) and REC-46 (documentation controls: restricted register document types readable only by the protected roles,
/// one assets.documentrevision.downloaded row before the bytes), QA red first. Contracts E1 and E11 of R15c and R7 (POST /about/install-check,
/// configuration.administer, one manual run per minute). Not tested here (reason): the upgrade-trigger run of two Workers (Run 9 R7ReleaseTests
/// PEN50_AC5 covers one result per release and trigger; the four checks ride the same run), pack_content_integrity against an altered stored
/// version (owner change of platform.pack_content_version would touch every organization in the shared test database).
/// </summary>
public sealed class Run15R3SelfCheckDocumentTests(TestDatabase fx)
{
    private static readonly string[] DocVerbs = ["documents.view", "documents.create", "documents.edit", "assets.view", "locations.view"];

    /// <summary>The R7 set-up (R7ReleaseTests.InstalledAsync): a release record for the organization, so the manual self-check is allowed (409 release_not_recorded otherwise).</summary>
    private async Task ReleasedAsync(R9Calc.Ctx x)
    {
        var at = Now;
        await R7.ClockJobAsync(fx, x.Org, 0);
        await R7.WriteReleaseAsync("1.0.0", "2027-01-04", 1, R7.RealMigrationIds(3), "QA R15 R3");
        await R7.ReleaseJobAsync(x.Org);
        Now = at;
    }

    private async Task<JsonObject> RunCheckAsync(ApiClient admin)
    {
        Now = Now.AddMinutes(2); // one manual run per minute
        return await R9Calc.OkAsync(await admin.PostAsync(R7.InstallCheckRun, new { }), "manual self-check");
    }

    private Task<string> GrantAsync(Guid org, string role) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT rp.id::text || '|' || p.area || '.' || p.action FROM app.role_permission rp JOIN app.role r ON r.id = rp.role_id JOIN platform.permission p ON p.id = rp.permission_id
            WHERE r.baseline AND r.name = @n AND rp.effective_to IS NULL ORDER BY p.area, p.action LIMIT 1
            """, ("n", role)));

    // ============================================================================ REC-44

    [Fact] // REC-44-AC1 (red first): a Technician baseline grant removed, then Technician given users.administer: each manual run stores outcome fail with permission_smoke fail naming the permission; restored, permission_smoke passes
    public async Task REC44_AC1_GivenBrokenBaselineGrant_WhenSelfCheckRuns_ThenPermissionSmokeFailsNamingIt()
    {
        var w = await WorldAsync(fx, "r15-44a1");
        await ReleasedAsync(w.X);
        var control = await RunCheckAsync(w.X.AdminA);
        Assert.Equal("pass", R7.S(R7.Check(control, "permission_smoke"), "outcome"));

        var grant = (await GrantAsync(w.X.Org, BaselineRoles.Technician)).Split('|');
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.role_permission SET effective_to = now() WHERE id = @i", ("i", Guid.Parse(grant[0])));
        try
        {
            var missing = await RunCheckAsync(w.X.AdminA);
            Assert.Equal("fail", R7.S(missing, "outcome"));
            Assert.Equal("fail", R7.S(R7.Check(missing, "permission_smoke"), "outcome"));
            Assert.Contains(grant[1], R7.Check(missing, "permission_smoke")!.ToJsonString(), StringComparison.Ordinal);
        }
        finally
        {
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.role_permission SET effective_to = NULL WHERE id = @i", ("i", Guid.Parse(grant[0])));
        }

        var tech = await fx.RoleIdAsync(w.X.Org, BaselineRoles.Technician);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.role_permission (org_id, id, role_id, permission_id, effective_from, granted_by, created_by, updated_by)
            SELECT @o, uuidv7(), @r, p.id, '2020-01-01T00:00:00Z', @a, @a, @a FROM platform.permission p WHERE p.area = 'users' AND p.action = 'administer'
            """, ("o", w.X.Org), ("r", tech), ("a", w.X.AdminAId));
        var extra = await RunCheckAsync(w.X.AdminA);
        Assert.Equal("fail", R7.S(R7.Check(extra, "permission_smoke"), "outcome"));
        Assert.Contains("users.administer", R7.Check(extra, "permission_smoke")!.ToJsonString(), StringComparison.Ordinal);
        Assert.True(await R7.RowsAsync(fx, w.X.Org, "install_check_result", "outcome = 'fail' AND trigger = 'manual'") >= 2);
    }

    [Fact] // REC-44-AC2 (red first): one signed_content altered by the owner: signature_integrity fails naming the first mismatch, the stored signature rows are unchanged by the run (savepoint); an unaltered organization passes
    public async Task REC44_AC2_GivenAlteredSignature_WhenSelfCheckRuns_ThenSignatureIntegrityFailsReadOnly()
    {
        var w = await WorldAsync(fx, "r15-44a2");
        await ReleasedAsync(w.X);
        var rec = await HoldAsync(w.Dana.Client, w.X, "Cooler 2 sanitation check");
        await SignOkAsync(fx, w.Dana, rec, 1, F.Both);
        var clean = await RunCheckAsync(w.X.AdminA);
        Assert.Equal("pass", R7.S(R7.Check(clean, "signature_integrity"), "outcome"));

        var sig = await SigIdAsync(fx, w.X.Org, rec, 1);
        var stored = R15.StoredText(await R15.RowAsync(fx, w.X.Org, "record_signature", sig));
        await R15.SetStoredAsync(fx, sig, stored.Replace("Brake lamp out", "Brake lamp fixed", StringComparison.Ordinal), JcsHash(stored));
        var before = (await R15.RowAsync(fx, w.X.Org, "record_signature", sig)).ToJsonString();
        var bad = await RunCheckAsync(w.X.AdminA);
        var check = R7.Check(bad, "signature_integrity");
        Assert.Equal("fail", R7.S(check, "outcome"));
        Assert.True(check!.ToJsonString().Contains(rec.ToString(), StringComparison.OrdinalIgnoreCase) || check.ToJsonString().Contains(sig.ToString(), StringComparison.OrdinalIgnoreCase), "names the first mismatch: " + check.ToJsonString());
        Assert.Equal(before, (await R15.RowAsync(fx, w.X.Org, "record_signature", sig)).ToJsonString());
        Assert.Equal("fail", R7.S(bad, "outcome"));
    }

    [Fact] // REC-44-AC3 (isolation and rate): an altered signature in Bravo only: Alpha's signature_integrity passes (it reads only Alpha's rows); a manual run within a minute of the previous one is refused 429; credential_policy passes with the periodic mode off
    public async Task REC44_AC3_GivenAlteredInBravoOnly_WhenAlphaChecks_ThenPassesAndRateLimited()
    {
        var a = await WorldAsync(fx, "r15-44a3a");
        await ReleasedAsync(a.X);
        var b = await WorldAsync(fx, "r15-44a3b");
        var recB = await HoldAsync(b.Dana.Client, b.X, "Bravo cooler check");
        await SignOkAsync(fx, b.Dana, recB, 1, F.Both);
        var sig = await SigIdAsync(fx, b.X.Org, recB, 1);
        var stored = R15.StoredText(await R15.RowAsync(fx, b.X.Org, "record_signature", sig));
        await R15.SetStoredAsync(fx, sig, stored.Replace("Brake lamp out", "Brake lamp fixed", StringComparison.Ordinal), JcsHash(stored));
        var result = await RunCheckAsync(a.X.AdminA);
        Assert.Equal("pass", R7.S(R7.Check(result, "signature_integrity"), "outcome"));
        Assert.Equal("pass", R7.S(R7.Check(result, "credential_policy"), "outcome"));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await a.X.AdminA.PostAsync(R7.InstallCheckRun, new { })).StatusCode);
    }

    [Fact] // REC-44 / REC-31 (spec 4.10): the periodic credential review mode approved with no access review interval: credential_policy warns (never fail), the roll-up is at least warn
    public async Task REC44_CredentialPolicy_GivenPeriodicWithoutReviewInterval_WhenChecked_ThenWarn()
    {
        var w = await WorldAsync(fx, "r15-44cp");
        await ReleasedAsync(w.X);
        await PolicyAsync(w.X, KeyPeriodic, true);
        var result = await RunCheckAsync(w.X.AdminA);
        Assert.Equal("warn", R7.S(R7.Check(result, "credential_policy"), "outcome"));
        Assert.NotEqual("pass", R7.S(result, "outcome"));
    }

    // ============================================================================ REC-46

    private async Task<(W W, R2Pack.Person Rosa, Guid Package, Guid Guide)> DocsAsync(string key, bool rrOn = true)
    {
        var w = await WorldAsync(fx, key, rrOn);
        var rosa = await R4P.PersonAsync(fx, w.X, "Rosalie", [w.X.South], DocVerbs);
        var package = await R5.ListValueAsync(fx, w.X, "Controlled document type", "validation_package", "Validation package");
        var guide = await R5.ListValueAsync(fx, w.X, "Controlled document type", "user_guide", "User guide");
        var p = await R9Calc.OkAsync(await R5.RegisterAsync(w.X.AdminA, R5.RegisterForm("Validation package 0.2.0", package, null, w.X.AdminAId, 12, "2028-01-31")), "register the package");
        var g = await R9Calc.OkAsync(await R5.RegisterAsync(w.X.AdminA, R5.RegisterForm("User guide 0.2.0", guide, null, w.X.AdminAId, 12, "2028-01-31")), "register the guide");
        return (w, rosa, R9Calc.G(p, "documentId")!.Value, R9Calc.G(g, "documentId")!.Value);
    }

    [Fact] // REC-46-AC1 (red first): Rosalie (technician, documents.view) gets the unknown-id 404 for the validation package and it is absent from her register list; Priya (administrator) opens it; the user guide is readable by Rosalie
    public async Task REC46_AC1_GivenRestrictedType_WhenUnpermittedUserOpens_Then404AndAbsent()
    {
        var (w, rosa, package, guide) = await DocsAsync("r15-46a1");
        var random = await R15.NotFoundAsync(await rosa.Client.GetAsync($"{R5.Documents}/{Guid.CreateVersion7()}"), "random");
        Assert.Equal(random, await R15.NotFoundAsync(await rosa.Client.GetAsync($"{R5.Documents}/{package}"), "Rosalie opens the package"));
        Assert.DoesNotContain(package.ToString(), await (await rosa.Client.GetAsync(R5.Controlled)).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, (await w.X.AdminA.GetAsync($"{R5.Documents}/{package}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await rosa.Client.GetAsync($"{R5.Documents}/{guide}")).StatusCode);
    }

    [Fact] // REC-46-AC2 (red first): revisions 1 and 2 of the package; Hana (Read-only/Auditor) downloads both: revision 1 is labelled superseded, each download wrote one assets.documentrevision.downloaded row naming document, revision and type; with that row unwritable a third download serves no bytes
    public async Task REC46_AC2_GivenTwoRevisions_WhenAuditorDownloads_ThenEachLoggedBeforeBytes()
    {
        var (w, _, package, _) = await DocsAsync("r15-46a2");
        Now = Now.AddDays(1);
        await R5.ReviseOkAsync(fx, w.X, w.X.AdminA, package, "package rev 2 " + Hex(6));
        var hana = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Auditor, "Hana");
        Assert.Equal("superseded", R9Calc.S(R5.Rev(await R5.DocAsync(hana.Client, package), 1), "state"));
        foreach (var n in new[] { 1, 2 })
            Assert.Equal(HttpStatusCode.OK, (await hana.Client.GetAsync($"{R5.Documents}/{package}/revisions/{n}/file")).StatusCode);
        Assert.Equal(2L, await R9Calc.AuditAsync(fx, w.X.Org, Downloaded));
        var text = await R7.AuditTextAsync(fx, w.X.Org, Downloaded);
        Assert.Contains("validation_package", text, StringComparison.Ordinal);
        Assert.Contains(package.ToString(), text, StringComparison.OrdinalIgnoreCase);

        var failed = await R9Calc.WithAuditRefusedAsync(fx, w.X.Org, Downloaded, () => hana.Client.GetAsync($"{R5.Documents}/{package}/revisions/2/file"));
        Assert.False(failed.IsSuccessStatusCode, $"no audit row, no bytes: {(int)failed.StatusCode}");
        Assert.DoesNotContain("%PDF", await failed.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact] // REC-46-AC3 (isolation, protected setting, pack off): Nadia (Bravo) asking for Alpha's package id gets 404 and no row; a drafter approving her own change to restricted_document_roles is refused 409 approver_must_differ; with the pack off the package is readable by Rosalie and a download writes no downloaded row
    public async Task REC46_AC3_GivenForeignCallerSelfApprovalAndPackOff_WhenActing_Then404RefusedAndNoRestriction()
    {
        var (w, _, package, _) = await DocsAsync("r15-46a3");
        var bravo = await WorldAsync(fx, "r15-46a3b");
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.X.AdminA.GetAsync($"{R5.Documents}/{package}")).StatusCode);
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, bravo.X.Org, Downloaded));
        var draft = R9Calc.Id(await R9Calc.OkAsync(await R15b.DraftSettingAsync(w.X.AdminA, "regulated_records.restricted_document_roles", null, new[] { "Administrator" }, "2027-01-18", "Auditors no longer read system documents (QA)"), "draft"));
        await R9Calc.RefusedAsync(await R15b.ApproveSettingAsync(w.X.AdminA, draft), 409, "approver_must_differ", null, "self-approval");

        var (off, rosaOff, packageOff, _) = await DocsAsync("r15-46a3o", rrOn: false);
        Assert.Equal(HttpStatusCode.OK, (await rosaOff.Client.GetAsync($"{R5.Documents}/{packageOff}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await rosaOff.Client.GetAsync($"{R5.Documents}/{packageOff}/revisions/1/file")).StatusCode);
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, off.X.Org, Downloaded));
    }
}
