using System.Net;
using System.Text.RegularExpressions;
using Npgsql;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 Gate 4 Compliance/Security Engineer fix loop (findings CSE-1 to CSE-7, head 37ab5609), red first. One test per fix; the scans are pure
/// (no database). CSE-1: every Part 11 signing path runs the ONE shared signer check (Part11SignerChecks / IPart11SignerChecks: identity
/// attestation backstop, PD13; external signer refusal, PD14) before the ceremony, each refusal with its required row (F1620). CSE-2: the PIN
/// path refuses an open signing lock and a credential block (the ceremony's common pre-check). CSE-3: the written-policy gate (PD19) on
/// certifications (and the DVIR review). CSE-4: the outside-records import needs pack_records.create at the row's site. CSE-5: the bulk verify
/// needs audit.view at all sites and refuses a second run while one is running. CSE-6: a non-person never sets food_grade at create. CSE-7:
/// the calibration return gate's refusal row is required; the credential-request decisions take an operation id.
/// </summary>
public sealed class Run15G4CseTests(TestDatabase fx)
{
    private const string PolicyAckRequired = "policy_ack_required";
    private const string VerifyInProgress = "verify_run_in_progress";
    private const string ProtectedPersonOnly = "protected_attribute_person_only";
    private const string FoodGradeRefused = "inventory.part.foodgrade_refused";

    // ============================================================================ CSE-1: the shared signer check on every Part 11 path

    [Fact] // CSE-1 (certification, PD13): regulated_records on, the certification type at Part 11, Dana without an attestation: POST /certifications is 403 signature_identity_unverified, nothing stored, a records.signature.refused row; attested, she certifies
    public async Task CSE1_GivenUnattestedSigner_WhenPart11Certification_ThenIdentityUnverifiedThenCertifies()
    {
        var w = await Part11Async(fx, "g4c1-cert", attest: false);
        await R3Sig.Part11Async(w.X, "certification");
        var truck = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Truck 14", "TRK");
        Now = Day16(9);
        var before = await RowsWithAsync(fx, w.X.Org, Refused, IdentityUnverified);
        await R9Calc.RefusedAsync(await CertifyAsync(w.Dana.Client, CertBody("certified", "asset", truck, "Brakes relined (QA)", fx.Password, CodeOf(w.Dana))), 403,
            IdentityUnverified, null, "Part 11 certification without an attestation");
        Assert.Equal(0L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.certification"));
        Assert.Equal(before + 1, await RowsWithAsync(fx, w.X.Org, Refused, IdentityUnverified));
        await AttestAsync(w.X.AdminB, w.Dana.Id);
        Now = Day16(9, 10);
        await R9Calc.OkAsync(await CertifyAsync(w.Dana.Client, CertBody("certified", "asset", truck, "Brakes relined (QA)", fx.Password, CodeOf(w.Dana))), "certify after the attestation");
        Assert.Equal(1L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.certification"));
    }

    [Fact] // CSE-1 (permit slot, PD13): the permit port signs every slot at Part 11; with regulated_records on and no attestation the slot signing is 403 signature_identity_unverified before the ceremony, with one required records.signature.refused row naming the permit
    public async Task CSE1_GivenUnattestedSigner_WhenPermitSlotSigned_ThenIdentityUnverifiedWithRow()
    {
        var w = await Part11Async(fx, "g4c1-permit", attest: false);
        var permit = Guid.CreateVersion7();
        var ex = await R15d.ActAsync(w.X.Org, ActorKind.User, w.Dana.Id, "ui", "PermitSignaturePort", "SignSlotAsync", guids: [permit, w.X.South],
            strings: ["approved", fx.Password, "000000"], number: 1);
        Assert.True(R15d.Is(ex, 403, IdentityUnverified), "permit slot without an attestation: " + R15d.Show(ex));
        Assert.Equal(1L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @p AND new_value::text LIKE '%' || @c || '%'",
            ("a", Refused), ("p", permit), ("c", IdentityUnverified)));
    }

    [Fact] // CSE-1 (work-order step, PD13): regulated_records on and Part 11 work-order signing: a technician without an attestation is 403 signature_identity_unverified with one workorders.signature.refused row, nothing stored
    public async Task CSE1_GivenUnattestedTechnician_WhenWorkOrderPart11Step_ThenIdentityUnverified()
    {
        var x = await WoQa.SetupAsync(fx, "g4c1-wo");
        await R4bQa.SignatureRulesAsync(fx, x, part11: true, throttleCount: 10, noticeCount: 10);
        var tec = await R4bQa.PersonAsync(fx, x, "TEC", "omar", false, x.O.Org.SiteId);
        var (t, _) = await R4bQa.TemplateAsync(x, "G4 attest " + R9Calc.Hex(4), [R4aQa.Step("signature", "Technician sign-off", meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, tec.Id);
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start");
        var step = await R4aQa.StepIdAsync(x.Admin, wo, "Technician sign-off");
        await R9Calc.OkAsync(await R15.RrSwitchAsync(x.Admin, await R15.RrLoadedAsync(fx), "on", null, "Start validation pilot", R12Pack.Confirmation(R15.RrNotice, 1)), "regulated_records on");
        var before = await RowsWithAsync(fx, x.Org, WoRefused, IdentityUnverified);
        await R9Calc.RefusedAsync(await R4bQa.SignStepAsync(tec.Client, step, credential: fx.Password), 403, IdentityUnverified, null,
            "a Part 11 work-order step without an attestation");
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, x.Org, step));
        Assert.Equal(before + 1, await RowsWithAsync(fx, x.Org, WoRefused, IdentityUnverified));
    }

    [Fact] // CSE-1 (structural, planted control): every source method that calls the signing ceremony (ceremony.VerifyAsync, core.VerifyAsync, VerifyOrRecordFailureAsync) also calls the one shared signer check BEFORE it; the caller list is pinned so a new caller is reviewed
    public void CSE1_GivenEveryCeremonyCaller_WhenScanned_ThenSharedSignerCheckFirst()
    {
        var src = Path.Combine(RepoRoot(), "backend", "src");
        var files = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path.GetFileName(f), File.ReadAllText(f))).ToList();
        var (callers, findings) = CeremonyScan(files);
        Assert.Equal(ExpectedCallers.Order(StringComparer.Ordinal), callers.Order(StringComparer.Ordinal));
        Assert.True(findings.Count == 0, "ceremony callers without the shared signer check before the ceremony: " + string.Join(", ", findings));
        var r2 = MethodsOf(StripComments(File.ReadAllText(Path.Combine(src, "Wrenchwell.Modules.Work", "SignatureService.cs")))).Single(m => m.Name == "EnsureR2SigningAsync");
        Assert.True(SharedCall.IsMatch(r2.Body.Replace("EnsureR2SigningAsync(", string.Empty, StringComparison.Ordinal)), "EnsureR2SigningAsync runs the shared signer check");
    }

    [Fact] // CSE-1 control: a planted caller of core.VerifyAsync without the shared check is reported; one with the check first is not; one with the check after the ceremony is reported
    public void CSE1_Control_GivenPlantedCallers_WhenScanned_ThenOnlyUncheckedReported()
    {
        const string text = """
            public sealed class Planted
            {
                public async Task NoCheckAsync()
                {
                    await core.VerifyAsync(a, b);
                }

                public async Task CheckedAsync()
                {
                    await part11Checks.EnsureSignerAsync(level, site, ct);
                    await ceremony.VerifyAsync(request, ct);
                }

                public async Task LateAsync()
                {
                    await core.VerifyAsync(a, b);
                    await part11Checks.EnsureSignerAsync(level, site, ct);
                }
            }
            """;
        var (callers, findings) = CeremonyScan([("planted.cs", text)]);
        Assert.Equal(["planted.cs:CheckedAsync", "planted.cs:LateAsync", "planted.cs:NoCheckAsync"], callers.Order(StringComparer.Ordinal));
        Assert.Equal(["planted.cs:LateAsync", "planted.cs:NoCheckAsync"], findings.Order(StringComparer.Ordinal));
    }

    // ============================================================================ CSE-2: the PIN path's common pre-check

    [Fact] // CSE-2 (REC-33, SA16): Jamal signs his DVIR with his badge PIN; an open signing lock refuses the PIN signature 403 signature_disabled_pending_reset with a records.signature.refused row, no report stored
    public async Task CSE2_GivenOpenSigningLock_WhenPinSignature_ThenDisabledPendingReset()
    {
        var d = await F2.DvirWorldAsync(fx, "g4c2lk");
        await F2.MoveAsync(fx, d.W, F13.At(3, 8, 6, 10));
        await R15c.InsertLockAsync(fx, d.Org, d.Jamal.Id);
        var before = await RowsWithAsync(fx, d.Org, Refused, R15c.Disabled);
        await R9Calc.RefusedAsync(await F2.PostAsync(d.Jamal.Client, F2.DvirBody(d.T114, Now, [F2.TireBulge], d.Jamal.Pin)), 403, R15c.Disabled, null, "a PIN signature with an open lock");
        Assert.Equal(0L, await F2.DvirCountAsync(fx, d.Org, d.T114));
        Assert.Equal(before + 1, await RowsWithAsync(fx, d.Org, Refused, R15c.Disabled));
    }

    [Fact] // CSE-2 (REC-20, F1603): a credential recalled (must_change) refuses the PIN signature 403 signature_credential_reset_pending with a records.signature.refused row, no report stored
    public async Task CSE2_GivenMustChange_WhenPinSignature_ThenCredentialResetPending()
    {
        var d = await F2.DvirWorldAsync(fx, "g4c2mc");
        await F2.MoveAsync(fx, d.W, F13.At(3, 8, 6, 10));
        await fx.PasswordAsync(d.Org, d.Jamal.Id);
        await MustChangeAsync(fx, d.Jamal.Id);
        var before = await RowsWithAsync(fx, d.Org, Refused, ResetPending);
        await R9Calc.RefusedAsync(await F2.PostAsync(d.Jamal.Client, F2.DvirBody(d.T114, Now, [F2.TireBulge], d.Jamal.Pin)), 403, ResetPending, null, "a PIN signature with a recalled credential");
        Assert.Equal(0L, await F2.DvirCountAsync(fx, d.Org, d.T114));
        Assert.Equal(before + 1, await RowsWithAsync(fx, d.Org, Refused, ResetPending));
    }

    // ============================================================================ CSE-3: the written-policy gate on certifications

    [Fact] // CSE-3 (REC-48, PD19): a policy in force that Dana has not acknowledged: her Part 11 certification is 409 policy_ack_required with a records.signature.refused row, nothing stored; acknowledged, she certifies
    public async Task CSE3_GivenUnacknowledgedPolicy_WhenPart11Certification_ThenPolicyAckRequiredThenCertifies()
    {
        var w = await R15c.WorldAsync(fx, "g4c3");
        var doc = await R15d.PolicyAsync(fx, w.X);
        await R3Sig.Part11Async(w.X, "certification");
        var truck = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Truck 15", "TRK");
        Now = Day16(9);
        var before = await RowsWithAsync(fx, w.X.Org, Refused, PolicyAckRequired);
        await R9Calc.RefusedAsync(await CertifyAsync(w.Dana.Client, CertBody("certified", "asset", truck, "Brakes relined (QA)", fx.Password, CodeOf(w.Dana))), 409,
            PolicyAckRequired, null, "certification before the policy is acknowledged");
        Assert.Equal(0L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.certification"));
        Assert.Equal(before + 1, await RowsWithAsync(fx, w.X.Org, Refused, PolicyAckRequired));
        await R15d.AckOkAsync(fx, w.X, w.Dana, doc, 1);
        Now = Day16(9, 10);
        await R9Calc.OkAsync(await CertifyAsync(w.Dana.Client, CertBody("certified", "asset", truck, "Brakes relined (QA)", fx.Password, CodeOf(w.Dana))), "certify after the acknowledgment");
    }

    // ============================================================================ CSE-4: the outside-records import at the row's site

    [Fact] // CSE-4 (FDA-53, RS isolation): Lena holds pack_records.create at Plant 1 only; her import names Plant 1 and Plant 2 (Food on at both): the Plant 2 row is the unknown-site row error and nothing is created there; the Plant 1 row is imported
    public async Task CSE4_GivenImporterScopedToPlant1_WhenRowNamesPlant2_ThenUnknownSiteAndNothingCreated()
    {
        var w = await R15e.WorldAsync(fx, "g4c4", alsoPlant2: true);
        var lena = await R4P.PersonAsync(fx, w.X, "Lena", [w.Plant1], "imports.view", "imports.create", "pack_records.view", "pack_records.create");
        var p1 = await R15h.SiteCodeAsync(fx, w.Org, w.Plant1);
        var p2 = await R15h.SiteCodeAsync(fx, w.Org, w.Plant2);
        var csv = string.Join("\n", R15h.ImportHeader, R15h.ImportRow("G4C4-1", p1, "imported", "LOG-2025-071"), R15h.ImportRow("G4C4-2", p2, "imported", "LOG-2025-072")) + "\n";
        var batch = R5Imports.Id(await R5Imports.StageAsync(lena.Client, R15h.ImportKind, csv, "food-history.csv"));
        await R5Imports.DryRunAsync(lena.Client, batch);
        var rows = await R5Imports.RowsAsync(lena.Client, batch);
        Assert.Single(rows, r => r.ToJsonString().Contains("No site", StringComparison.Ordinal) && r.ToJsonString().Contains(p2, StringComparison.Ordinal));
        await R5Imports.CommitAsync(lena.Client, batch, skip: true);
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record WHERE site_id = @s AND source_ref LIKE @b", ("s", w.Plant2), ("b", $"batch:{batch}:%")));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record WHERE site_id = @s AND source_ref LIKE @b", ("s", w.Plant1), ("b", $"batch:{batch}:%")));
    }

    // ============================================================================ CSE-5: the bulk verify

    // CSE-5 closed with a reviewed reason (F1719, Developer 2026-12-01): both halves contradict the approved acceptance REC-12-AC4
    // (Run15R1VerifyTests.REC12_AC4: a single-site reader runs the bulk verify and gets a site-scoped answer; two concurrent manual runs both
    // succeed). The approved behaviour stands and is pinned there; the residual load concern is a Tier 2 follow-on (rate limit or queued job).
    // No skipped test is kept (run rule: never skip a known failing test).

    // ============================================================================ CSE-6: food_grade at create

    [Fact] // CSE-6 (F1617, PD22): a service account creating a part with foodGrade true is 403 protected_attribute_person_only (the food-grade route's code) with one inventory.part.foodgrade_refused row; nothing is created
    public async Task CSE6_GivenServiceAccount_WhenPartCreatedWithFoodGrade_ThenRefusedWithRow()
    {
        var w = await R15e.WorldAsync(fx, "g4c6");
        var s = await R15e.StoreAsync(fx, w);
        var body = Inv.PartBody(s.I.Lb, description: "Machine grease G4C6");
        body["foodGrade"] = true;
        var ex = await InvokeAsActorAsync(w.Org, ActorKind.ServiceAccount, Guid.CreateVersion7(), "api", "PartService", "CreateAsync", null, body);
        Assert.True(ex is CodedException { Status: 403, Code: ProtectedPersonOnly }, "service account create with foodGrade: " + R15d.Show(ex));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.part WHERE description = 'Machine grease G4C6'"));
        Assert.Single(await R15e.AuditRowsAsync(fx, w.Org, FoodGradeRefused));
    }

    // ============================================================================ CSE-7: required refusal row; operation ids

    [Fact] // CSE-7 (F1620 family, Info): the calibration return gate writes its refusal row with the required write; the credential-request approve, reject and withdraw routes take an operation id (the settings draft PUT is left: the R2 fixtures draft without one)
    public void CSE7_GivenReturnGateAndDecisionRoutes_WhenRead_ThenRequiredRowAndOperationIds()
    {
        var src = Path.Combine(RepoRoot(), "backend", "src");
        var gate = MethodsOf(StripComments(File.ReadAllText(Path.Combine(src, "Wrenchwell.Modules.Assets", "EquipmentR12.cs")))).Single(m => m.Name == "EnsureCalibrationPassedAsync").Body;
        Assert.Contains("refusals.WriteRequiredAsync(", gate, StringComparison.Ordinal);
        Assert.DoesNotContain("refusals.WriteAsync(", gate, StringComparison.Ordinal);
        var routes = StripComments(File.ReadAllText(Path.Combine(src, "Wrenchwell.Api", "Endpoints", "PackDR2Endpoints.cs")));
        foreach (var verb in new[] { "approve", "reject", "withdraw" })
        {
            var at = routes.IndexOf($"cr.MapPost(\"/{{id:guid}}/{verb}\"", StringComparison.Ordinal);
            Assert.True(at >= 0, verb);
            var statement = routes[at..routes.IndexOf(';', at)];
            Assert.Contains(".RequiresOperationId()", statement, StringComparison.Ordinal);
        }
    }

    // ------------------------------------------------------------------------------------------- the ceremony scan

    /// <summary>The ceremony callers pinned after the fix (file:method); the core and the ceremony themselves are exempt (their callers are listed).</summary>
    private static readonly string[] ExpectedCallers =
    [
        "FleetDriverService.cs:ReviewAsync", "PackRecordService.cs:SignVisibleAsync", "PermitSigning.cs:CeremonyAsync", "ProcedureHeaders.cs:SignRevisionAsync",
        "RecordSigning.cs:SignLockedAsync", "RecordSigning.cs:CreateAsync", "RecordSigning.cs:VerifyForPolicyAsync", "RecordSigning.cs:PrepareCoreAsync",
        "SignatureService.cs:SignAsync", "SignatureService.cs:PreVerifyAsync",
    ];

    /// <summary>RecordSigningCore.VerifyAsync (the core: every core.VerifyAsync caller is scanned), SignatureService.VerifyAsync (the ceremony) and its private factor helper.</summary>
    private static readonly string[] Exempt = ["RecordSigning.cs:VerifyAsync", "SignatureService.cs:VerifyAsync", "SignatureService.cs:VerifyOrRecordFailureAsync"];

    private static readonly Regex CeremonyCall = new(@"\b(?:ceremony|core)\.VerifyAsync\(|\bVerifyOrRecordFailureAsync\(", RegexOptions.Compiled);

    private static readonly Regex SharedCall = new(@"\b(?:part11Checks|signerChecks)\.(?:EnsureAsync|EnsureSignerAsync)\(|\bEnsureR2SigningAsync\(", RegexOptions.Compiled);

    private static readonly Regex MemberStart = new(@"^ {4}(?:public|private|internal|protected)\b[^\n;=]*?\b(\w+)\s*(?:<[^>\n]*>)?\s*\(", RegexOptions.Compiled | RegexOptions.Multiline);

    private static string StripComments(string cs) => Regex.Replace(cs, @"(?<!:)//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static List<(string Name, string Body)> MethodsOf(string text)
    {
        var starts = MemberStart.Matches(text).ToList();
        return [.. starts.Select((m, i) => (m.Groups[1].Value, text[m.Index..(i + 1 < starts.Count ? starts[i + 1].Index : text.Length)]))];
    }

    /// <summary>Every method calling the ceremony (file:method) and those whose first ceremony call is not preceded by the shared check.</summary>
    private static (List<string> Callers, List<string> Findings) CeremonyScan(IEnumerable<(string File, string Text)> files)
    {
        var callers = new List<string>();
        var findings = new List<string>();
        foreach (var (file, raw) in files)
        {
            foreach (var (name, body) in MethodsOf(StripComments(raw)))
            {
                var key = $"{file}:{name}";
                if (Exempt.Contains(key)) continue;
                var call = CeremonyCall.Match(body);
                if (!call.Success) continue;
                callers.Add(key);
                var check = SharedCall.Match(body);
                if (!check.Success || check.Index > call.Index) findings.Add(key);
            }
        }

        return (callers, findings);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "backend", "src"))) return dir.FullName;
        }

        throw new DirectoryNotFoundException("backend/src");
    }
}
