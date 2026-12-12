using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 15 round R3 (Pack D credentials, copies, retention and validation: REC-31 to REC-41, REC-43 to REC-46; Functional Spec Pack D R3 sections
/// 3, 4.6, 4.9, 4.10, 6, 11; Developer forks F1601, F1605, F1607, F1608, F1623, F1624) structural checks, QA red first. Every scanner has a
/// planted control proving it can fail. QA seams (each lives here once; the Developer honours them or raises them at Gate 4):
/// T1. Audit retention (REC-39, PD17): the Run 9 S5 audit-delete scan (Run9RoundR2Tests.AuditDeleteFindings) re-run over the tree, and no source
///     stamps audit rows with a retention date (no retention_stamp / retain_until write naming audit_event).
/// T2. hash_alg writers (REC-38-AC3, spec 4.6): C# assignments "HashAlg =" (outside the Wrenchwell.Data entity defaults) appear only in the
///     signing services listed in <see cref="HashAlgWriters"/>; a new writer elsewhere fails.
/// T3. BreakGlass (REC-33-AC3): Hosting/BreakGlass.cs never names the signing lock; the guard SigningLockGuard and the code
///     signature_disabled_pending_reset exist in the source.
/// T4. Release record (REC-45, F1608): Directory.Build.props Version and release-record.json version are 0.2.0, build run15; every change item
///     has id, summary and risk (risk up to 300 characters beginning low, medium or high); the list is non-empty and names REC ids.
/// T5. Restore and Tools (REC-38, F1623): restore.sh AND restore.ps1 run audit-verify --signatures as step 8b; Wrenchwell.Tools accepts
///     --signatures and prints the first mismatch's record, signer and time; docs/runbooks/restore.md names the signature step.
/// T6. Validation package (REC-43): tools/validation-package/build.mjs (node built-ins only) run on a fixture (release 0.2.0, two REC entries,
///     one TRX) writes validation-package-0.2.0/ with requirements_trace.csv (traced and "no evidence" rows, the build version), test_evidence.csv,
///     known_issues.md, release_notes.md, install.md, demonstration.md, validation_statement.md and a verifying SHA256SUMS, no organization name and
///     none of "compliant", "certified", "audit ready"; the release gate (sh and ps1) and its harness test know --package-dir and the message.
/// T7. Copies (REC-36, REC-37): inspection_set is in PacketSectionRules.Kinds and SafetyKinds; docs/api/export-schema-v1.md documents the
///     verify.json and signatures.csv columns and the manifest counts; docs/runbooks/inspection-copy-verify.md gives the sha256sum recipe; the row
///     source pack_signatures is served (REC-40).
/// T8. Seed (spec 3.2, 3.3, 3.1): notification types signature.disabled (emergency, in_app and email only), credential.recalled,
///     credential.check_due, credential.check_lapsed, access_review.due with templates; account_locked, signature.failures and
///     security.unauthorized_use stay non-emergency (RC1); rule key signature.failure_disable_count 0 in workorders.signature; record types
///     signing_lock and credential_check with purge false; the event catalog names every new event.
/// T9. Content (spec 3.4; the content version is read from the file, never pinned): regulated_records.pack.json carries the access_review
///     record type, its slot rule (meaning review, required, earlier_signer only, no override) and visibility rule, the five controlled
///     document type values, the two protected document settings, the validation_statement notice, the signatures report definition and
///     identity.password_aging_default_days (SA18 nested key); no claim words and no regulation text outside citation.
/// T10. Web client (REC-41): frontend/src/app/core/api.ts sends X-Client-Time and X-Client-Clock-Offset-Ms (signing routes only; the list and
///     the offset are pinned by the frontend unit test the frontend builder adds).
/// </summary>
public sealed class Run15RoundR3Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static string Repo(params string[] parts) => Path.Combine([RepoRoot, .. parts]);

    private static string ReadRepo(params string[] parts)
    {
        var p = Repo(parts);
        Assert.True(File.Exists(p), $"{string.Join('/', parts)} exists");
        return File.ReadAllText(p);
    }

    private static IEnumerable<string> SourceFiles(params string[] patterns) =>
        patterns.SelectMany(p => Directory.EnumerateFiles(Src, p, SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static JsonObject Seed() => (JsonNode.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json"))) as JsonObject)!;

    private static JsonObject Content() =>
        (JsonNode.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Packs.Content", "regulated_records", "regulated_records.pack.json")))!["content"] as JsonObject)!;

    private static JsonObject[] Objs(JsonNode? n) => n is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    // ============================================================================ T1 (REC-39-AC2)

    /// <summary>T1: files that write a retention stamp or a retain-until date for audit rows.</summary>
    public static List<string> AuditStampFindings(IEnumerable<(string Name, string Text)> files)
    {
        var bad = new Regex(@"(?is)(retention_stamp|retain_until)[^;]{0,200}audit_event|audit_event[^;]{0,200}(retention_stamp|retain_until)");
        return [.. files.Where(f => bad.IsMatch(f.Text)).Select(f => f.Name)];
    }

    [Fact] // REC-39-AC2 (pin): the Run 9 audit-delete scan passes on the real tree and no source stamps audit rows with a retention date; audit_event is seeded purge false
    public void REC39_AC2_GivenSourceTree_WhenScanned_ThenNoAuditDeleteAndNoAuditStamp()
    {
        var files = SourceFiles("*.cs", "*.sql").Select(f => (Path.GetRelativePath(Src, f), StripComments(File.ReadAllText(f)))).ToList();
        Assert.True(files.Count > 500, $"control: the source tree is read ({files.Count} files)");
        var deletes = Run9RoundR2Tests.AuditDeleteFindings(files);
        Assert.True(deletes.Count == 0, "audit delete outside rules.audit_covered_until callers: " + string.Join(", ", deletes));
        var stamps = AuditStampFindings(files);
        Assert.True(stamps.Count == 0, "audit rows stamped with a retention date: " + string.Join(", ", stamps));
        var audit = Objs(Seed()["record_types"]).SingleOrDefault(r => (string?)r["code"] == "audit_event");
        Assert.True(audit is not null && (bool?)audit["purge"] == false, "audit_event is seeded purge false");
    }

    [Fact] // REC-39-AC2 control: a planted partition drop and a planted audit retention stamp are reported; a plain record stamp is not
    public void REC39_AC2_Control_GivenPlantedFiles_WhenScanned_ThenReported()
    {
        Assert.Equal(["a.sql"], Run9RoundR2Tests.AuditDeleteFindings([("a.sql", "ALTER TABLE audit.audit_event DETACH PARTITION audit.audit_event_2020_01;"), ("b.sql", "SELECT 1;")]));
        Assert.Equal(["c.sql"], AuditStampFindings([
            ("c.sql", "INSERT INTO rules.retention_stamp (record_type, record_id) SELECT 'audit_event', id FROM audit.audit_event;"),
            ("d.sql", "UPDATE rules.retention_stamp SET retain_until = now() WHERE record_id = $1;"),
        ]));
    }

    // ============================================================================ T2 (REC-38-AC3)

    /// <summary>The signing services that may set hash_alg (spec 4.6: the signing services and the ceremony helpers they call; the current tree).</summary>
    public static readonly string[] HashAlgWriters =
        ["RecordSigning.cs", "SignatureService.cs", "SignatureContentStore.cs", "SignatureContracts.cs", "PermitSigning.cs", "ProcedureHeaders.cs", "PackRecordService.cs", "FleetDriverService.cs"];

    public static List<string> HashAlgFindings(IEnumerable<(string Name, string Text)> files, IReadOnlyCollection<string> allowed) =>
        [.. files.Where(f => Regex.IsMatch(f.Text, @"\bHashAlg\s*=(?!=)") && !allowed.Contains(Path.GetFileName(f.Name)) && !f.Name.Replace('\\', '/').StartsWith("Wrenchwell.Data/", StringComparison.Ordinal))
            .Select(f => f.Name)];

    [Fact] // REC-38-AC3 (pin): hash_alg is set only by the signing services; no other source assigns it
    public void REC38_AC3_GivenSourceTree_WhenScanningHashAlgWriters_ThenOnlySigningServices()
    {
        var files = SourceFiles("*.cs").Select(f => (Path.GetRelativePath(Src, f), StripComments(File.ReadAllText(f)))).ToList();
        var f = HashAlgFindings(files, HashAlgWriters);
        Assert.True(f.Count == 0, "hash_alg written outside the signing services: " + string.Join(", ", f));
        Assert.True(files.Any(x => x.Item1.EndsWith("RecordSigning.cs", StringComparison.Ordinal) && Regex.IsMatch(x.Item2, @"\bHashAlg\s*=")), "control: RecordSigning.cs writes hash_alg");
    }

    [Fact] // REC-38-AC3 control: a planted writer outside the list is reported; an equality test and a Data entity default are not
    public void REC38_AC3_Control_GivenPlantedWriter_WhenScanned_ThenReported() =>
        Assert.Equal(["Wrenchwell.Modules.Reporting/Rogue.cs"], HashAlgFindings([
            ("Wrenchwell.Modules.Reporting/Rogue.cs", "var s = new RecordSignature { HashAlg = \"future-alg\" };"),
            ("Wrenchwell.Modules.Reporting/Reader.cs", "if (s.HashAlg == \"sha256-jcs\") return;"),
            ("Wrenchwell.Data/HandWritten/X.cs", "public string HashAlg { get; set; } = Run9RecordValues.HashAlg;"),
        ], HashAlgWriters));

    // ============================================================================ T3 (REC-33)

    [Fact] // REC-33-AC3 (red first): BreakGlass.cs never names the signing lock; the lock guard and its refusal code exist in the source
    public void REC33_AC3_GivenBreakGlass_WhenScanned_ThenNoSigningLockAndGuardExists()
    {
        var bg = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Hosting", "BreakGlass.cs")));
        Assert.DoesNotMatch(new Regex("(?i)signing_?lock"), bg);
        var all = string.Join("\n", SourceFiles("*.cs").Select(f => StripComments(File.ReadAllText(f))));
        Assert.Contains("SigningLockGuard", all, StringComparison.Ordinal);
        Assert.Contains("\"signature_disabled_pending_reset\"", all, StringComparison.Ordinal);
    }

    // ============================================================================ T4 (REC-45)

    /// <summary>T4: the change items of a release record lacking id, summary or a risk note (low|medium|high, at most 300 characters).</summary>
    public static List<string> RiskFindings(JsonArray items) =>
        [.. items.OfType<JsonObject>().Where(i => string.IsNullOrWhiteSpace((string?)i["id"]) || string.IsNullOrWhiteSpace((string?)i["summary"])
                || (string?)i["risk"] is not { Length: <= 300 } r || !Regex.IsMatch(r, "^(low|medium|high)\\b"))
            .Select(i => (string?)i["id"] ?? "(no id)")];

    [Fact] // REC-45-AC2 (red first, F1608): the build and the release record are 0.2.0 (build run15), every change item carries a risk note, the list is non-empty and names REC ids
    public void REC45_AC2_GivenReleaseRecord_WhenPinned_ThenVersionAndRiskOnEveryItem()
    {
        var props = File.ReadAllText(Path.Combine(RepoPaths.Backend, "Directory.Build.props"));
        Assert.Matches(new Regex(@"<Version>0\.2\.0</Version>"), props);
        var record = (JsonNode.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Api", "release-record.json"))) as JsonObject)!;
        Assert.Equal("0.2.0", (string?)record["version"]);
        Assert.Equal("run15", (string?)record["build"]);
        var items = (record["change_list"] as JsonArray)!;
        Assert.NotEmpty(items);
        var f = RiskFindings(items);
        Assert.True(f.Count == 0, "change items without id, summary or risk: " + string.Join(", ", f));
        Assert.Contains(items.OfType<JsonObject>(), i => ((string?)i["id"] ?? string.Empty).StartsWith("REC-", StringComparison.Ordinal));
    }

    [Fact] // REC-45-AC2 control: a planted item lacking risk (and one with a risk not starting low/medium/high) is reported by id; a good item is not
    public void REC45_AC2_Control_GivenPlantedItems_WhenChecked_ThenReportedById()
    {
        var items = new JsonArray(
            new JsonObject { ["id"] = "REC-99", ["summary"] = "Planted item" },
            new JsonObject { ["id"] = "REC-98", ["summary"] = "Planted item", ["risk"] = "unknown impact" },
            new JsonObject { ["id"] = "REC-97", ["summary"] = "Good item", ["risk"] = "low: display only" });
        Assert.Equal(["REC-99", "REC-98"], RiskFindings(items));
    }

    // ============================================================================ T5 (REC-38, F1623)

    [Fact] // REC-38-AC1/AC2 (red first, F1623): restore.sh and restore.ps1 both run audit-verify --signatures as step 8b and fail the restore on a mismatch; the runbook names the step
    public void REC38_AC1_GivenRestoreScripts_WhenRead_ThenBothRunSignatureVerify()
    {
        foreach (var script in new[] { "restore.sh", "restore.ps1" })
        {
            var text = ReadRepo("scripts", "ops", script);
            Assert.Matches(new Regex(@"audit-verify[^\n]*--signatures"), text);
            Assert.Matches(new Regex(@"(?i)step 8b"), text);
        }

        Assert.Matches(new Regex(@"(?i)8b[^\n]*signature|signature[^\n]*8b"), ReadRepo("docs", "runbooks", "restore.md"));
    }

    [Fact] // REC-38-AC2 (red first): Wrenchwell.Tools accepts --signatures on audit-verify and prints the first mismatch's record, signer and signing time
    public void REC38_AC2_GivenTools_WhenRead_ThenSignaturesOptionAndFirstMismatchPrinted()
    {
        var program = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Tools", "Program.cs"));
        Assert.Matches(new Regex(@"audit-verify[^\n]*--signatures"), program);
        var ops = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Tools", "OpsCommands.cs")));
        Assert.Contains("--signatures", ops, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"FirstMismatch[\s\S]{0,400}(RecordId|record_id)[\s\S]{0,400}(SignerUserId|signer_user_id)[\s\S]{0,400}(SignedAt|signed_at)"), ops);
    }

    // ============================================================================ T6 (REC-43)

    private static string? Node()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
        {
            foreach (var name in new[] { "node.exe", "node" })
            {
                var p = Path.Combine(dir.Trim('"'), name);
                if (File.Exists(p)) return p;
            }
        }

        return null;
    }

    private static (int Exit, string Out) RunNode(string script, params string[] args)
    {
        var node = Node();
        Assert.True(node is not null, "node is on PATH (the stack's Node v24; the tool uses node built-ins only)");
        var psi = new ProcessStartInfo(node!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = RepoRoot };
        psi.ArgumentList.Add(script);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(120_000), "the tool finishes within two minutes");
        return (p.ExitCode, stdout.Result + "\n" + stderr.Result);
    }

    private const string Trx = """
        <?xml version="1.0" encoding="utf-8"?>
        <TestRun id="5d1c2b3a-0000-4000-8000-000000000001" name="qa-ci 2027-01-18" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <Times creation="2027-01-18T10:00:00.0000000+00:00" queuing="2027-01-18T10:00:00.0000000+00:00" start="2027-01-18T10:00:00.0000000+00:00" finish="2027-01-18T10:05:00.0000000+00:00" />
          <Results>
            <UnitTestResult executionId="11111111-0000-4000-8000-000000000001" testId="22222222-0000-4000-8000-000000000001" testName="Wrenchwell.Tests.Integration.Run15.Run15R3CredentialTests.REC31_AC1_GivenPasswordAgedDuringSession_WhenSigning_ThenResetPendingRefusedAndSignInExpired" computerName="qa-runner" duration="00:00:01" startTime="2027-01-18T10:01:00.0000000+00:00" endTime="2027-01-18T10:01:01.0000000+00:00" outcome="Passed" />
          </Results>
        </TestRun>
        """;

    private static string Entry(string id) => $"""
        ---
        id: {id}
        title: "QA fixture requirement {id}"
        priority: Must
        status: Open
        ---
        # {id} - QA fixture

        ## Acceptance

        ### {id}-AC1: fixture scenario
        - **Given** organization Alpha (Northfield Dairy, synthetic) with user Rosalie Vance
        - **When** something happens
        - **Then** something is recorded
        """;

    private static string Fixture(out string outDir)
    {
        var root = Path.Combine(Path.GetTempPath(), "ww-r15-r3-vp-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(root, "entries"));
        Directory.CreateDirectory(Path.Combine(root, "trx"));
        File.WriteAllText(Path.Combine(root, "entries", "REC-31.md"), Entry("REC-31"));
        File.WriteAllText(Path.Combine(root, "entries", "REC-32.md"), Entry("REC-32"));
        File.WriteAllText(Path.Combine(root, "trx", "integration.trx"), Trx);
        File.WriteAllText(Path.Combine(root, "known-issues.md"), "# Known issues\n\nNone recorded for the fixture.\n");
        File.WriteAllText(Path.Combine(root, "release-record.json"), """
            { "version": "0.2.0", "released_on": "2027-01-18", "build": "run15",
              "change_list": [ { "id": "REC-31", "summary": "Credential recall", "risk": "medium: sign-in and signing paths" },
                               { "id": "REC-32", "summary": "Loss management", "risk": "medium: credential requests" } ],
              "migration_list": [] }
            """);
        outDir = Path.Combine(root, "out");
        return root;
    }

    [Fact] // REC-43-AC1/AC2/AC4 (red first): the tool on a fixture writes the package folder: a traced row (test, result, run id, build 0.2.0) and an explicit "no evidence" row (exit 0), the named files, a SHA256SUMS that verifies, no organization or person name, no claim word
    public void REC43_AC1_GivenFixtureRelease_WhenToolRuns_ThenPackageTracesAndVerifies()
    {
        var script = Repo("tools", "validation-package", "build.mjs");
        Assert.True(File.Exists(script), "tools/validation-package/build.mjs exists");
        var root = Fixture(out var outDir);
        try
        {
            var (exit, output) = RunNode(script, "--release-record", Path.Combine(root, "release-record.json"), "--entries", Path.Combine(root, "entries"),
                "--trx", Path.Combine(root, "trx"), "--known-issues", Path.Combine(root, "known-issues.md"), "--out", outDir);
            Assert.True(exit == 0, "the tool exits 0 (a missing test is a warning): " + output);
            var pkg = Path.Combine(outDir, "validation-package-0.2.0");
            foreach (var f in new[] { "requirements_trace.csv", "test_evidence.csv", "known_issues.md", "release_notes.md", "install.md", "demonstration.md", "validation_statement.md", "SHA256SUMS" })
                Assert.True(File.Exists(Path.Combine(pkg, f)), $"{f} is in the package");
            var trace = File.ReadAllLines(Path.Combine(pkg, "requirements_trace.csv"));
            Assert.Contains(trace, l => l.Contains("REC-31-AC1", StringComparison.Ordinal) && l.Contains("REC31_AC1_", StringComparison.Ordinal) && l.Contains("0.2.0", StringComparison.Ordinal)
                && l.Contains("traced", StringComparison.Ordinal) && l.Contains("assed", StringComparison.Ordinal));
            Assert.Contains(trace, l => l.Contains("REC-32-AC1", StringComparison.Ordinal) && l.Contains("no evidence", StringComparison.Ordinal));
            foreach (var line in File.ReadAllLines(Path.Combine(pkg, "SHA256SUMS")).Where(l => l.Trim().Length > 0))
            {
                var m = Regex.Match(line, @"^([0-9a-f]{64})\s+\*?(.+)$");
                Assert.True(m.Success, "a sha256sum line: " + line);
                Assert.Equal(m.Groups[1].Value, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(pkg, m.Groups[2].Value.Trim())))));
            }

            var all = string.Join("\n", Directory.EnumerateFiles(pkg, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
            foreach (var name in new[] { "Northfield Dairy", "Rosalie Vance", "Alpha" }) Assert.DoesNotContain(name, all, StringComparison.Ordinal);
            foreach (var word in new[] { "compliant", "certified", "audit ready" }) Assert.DoesNotContain(word, all, StringComparison.OrdinalIgnoreCase);
            var statement = File.ReadAllText(Path.Combine(pkg, "validation_statement.md"));
            Assert.Contains("customer's responsibility", statement, StringComparison.Ordinal);
            Assert.Contains("is not a validation", statement, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact] // REC-43 (spec 4.10, no new library): the tool imports node built-ins only
    public void REC43_Tool_GivenSource_WhenScanned_ThenNodeBuiltinsOnly()
    {
        var text = ReadRepo("tools", "validation-package", "build.mjs");
        var imports = Regex.Matches(text, @"(?:from\s+|import\s*\(\s*|require\s*\(\s*)['""]([^'""]+)['""]").Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(imports);
        Assert.All(imports, i => Assert.True(i.StartsWith("node:", StringComparison.Ordinal) || i.StartsWith("./", StringComparison.Ordinal) || i.StartsWith("../", StringComparison.Ordinal), $"import {i} is a node built-in or local"));
    }

    [Fact] // REC-43-AC3 (red first): release-gate.sh and release-gate.ps1 take --package-dir and fail closed with the named message; the harness test exercises it
    public void REC43_AC3_GivenReleaseGate_WhenRead_ThenPackageStepInBothAndHarness()
    {
        foreach (var script in new[] { "release-gate.sh", "release-gate.ps1" })
        {
            var text = ReadRepo("scripts", "ops", script);
            Assert.Contains("package-dir", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Validation package missing or not for this release", text, StringComparison.Ordinal);
            Assert.Contains("SHA256SUMS", text, StringComparison.Ordinal);
        }

        Assert.Contains("package-dir", ReadRepo("scripts", "ops", "tests", "release-gate.test.sh"), StringComparison.Ordinal);
        Assert.True(File.Exists(Repo("docs", "release", "known-issues.md")), "docs/release/known-issues.md exists (SA17)");
    }

    // ============================================================================ T7 (REC-36, REC-37, REC-40)

    [Fact] // REC-36 (red first, spec 4.5): inspection_set is a packet kind (Kinds and SafetyKinds stay equal lists of names)
    public void REC36_Kinds_GivenPacketRules_WhenRead_ThenInspectionSetListed()
    {
        var rules = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Retention.Contracts", "PackR6Rules.cs"));
        foreach (var list in new[] { "Kinds", "SafetyKinds" })
        {
            var m = Regex.Match(rules, $@"\b{list}\s*=\s*\[(?<k>[^\]]*)\]");
            Assert.True(m.Success, $"{list} is declared");
            Assert.True(Regex.IsMatch(m.Groups["k"].Value, @"""inspection_set""|InspectionSet"), $"{list} names inspection_set");
        }
    }

    [Fact] // REC-36 / REC-37 (red first): the export schema document names every verify.json and signatures.csv column and the manifest counts; the offline recipe runbook exists with sha256sum
    public void REC36_Schema_GivenDocs_WhenRead_ThenColumnsAndRecipeDocumented()
    {
        var doc = ReadRepo("docs", "api", "export-schema-v1.md");
        foreach (var key in new[] { "verify.json", "signatures.csv", "record.json", "related.json", "signature_id", "signer_user_id", "signer_name_printed", "meaning", "signed_at", "level",
                     "hash_alg", "record_version", "stored_hash_ok", "live_result", "records_included", "records_excluded", "signatures_included", "partial", "excluded_reasons" })
            Assert.Contains(key, doc, StringComparison.Ordinal);
        Assert.Contains("sha256sum", ReadRepo("docs", "runbooks", "inspection-copy-verify.md"), StringComparison.Ordinal);
    }

    [Fact] // REC-40 (red first, spec 4.7): the row source pack_signatures is served
    public void REC40_Source_GivenReportingHandlers_WhenRead_ThenPackSignaturesServed()
    {
        var text = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Reporting", "PackReportingHandlers.cs")));
        Assert.Contains("\"pack_signatures\"", text, StringComparison.Ordinal);
        var served = Regex.Match(text, @"Served\s*=\s*\[(?<s>[^\]]*)\]", RegexOptions.Singleline);
        Assert.True(served.Success && served.Groups["s"].Value.Contains("PackSignatures", StringComparison.Ordinal), "Served lists the pack_signatures constant");
    }

    // ============================================================================ T8 (seed and catalog)

    [Fact] // REC-33 / spec 3.3 (red first, RC1): signature.disabled is emergency with in_app and email only; the four other new types exist with templates; the three existing security types stay non-emergency
    public void REC33_Seed_GivenNotificationTypes_WhenRead_ThenEmergencyOnlyForSignatureDisabled()
    {
        var seed = Seed();
        var types = Objs(seed["notification_types"]).ToDictionary(t => (string)t["code"]!, t => t);
        var templates = Objs(seed["notification_templates"]).Select(t => (string?)t["type"]).ToHashSet();
        Assert.True(types.TryGetValue("signature.disabled", out var disabled), "signature.disabled is seeded");
        Assert.True((bool?)disabled!["emergency"] == true, "signature.disabled is emergency");
        Assert.Equal(["email", "in_app"], (disabled["channels"] as JsonArray)!.Select(c => (string)c!).Order().ToArray());
        foreach (var code in new[] { "signature.disabled", "credential.recalled", "credential.check_due", "credential.check_lapsed", "access_review.due" })
        {
            Assert.True(types.ContainsKey(code), $"{code} is seeded");
            Assert.Contains(code, templates);
        }

        foreach (var code in new[] { "account_locked", "signature.failures", "security.unauthorized_use" })
            Assert.True(types.TryGetValue(code, out var t) && (bool?)t["emergency"] == false, $"{code} stays non-emergency (RC1)");
    }

    [Fact] // REC-33 / spec 3.2 and 3.1 (red first): signature.failure_disable_count ships 0 (off) in workorders.signature; signing_lock and credential_check are record types with purge false
    public void REC33_Seed_GivenRulesAndRecordTypes_WhenRead_ThenDisableCountOffAndTablesNotPurgeable()
    {
        var seed = Seed();
        var set = Objs(seed["rule_sets"]).Single(s => (string?)s["name"] == "workorders.signature");
        var value = Objs(set["values"]).SingleOrDefault(v => (string?)v["key"] == "signature.failure_disable_count");
        Assert.True(value is not null && (decimal?)value["number"] == 0m, "signature.failure_disable_count ships 0");
        foreach (var code in new[] { "signing_lock", "credential_check" })
        {
            var rt = Objs(seed["record_types"]).SingleOrDefault(r => (string?)r["code"] == code);
            Assert.True(rt is not null && (bool?)rt["purge"] == false, $"{code} is a record type with purge false");
        }
    }

    [Fact] // spec 6 (red first): the event catalog names every R3 event
    public void REC_R3_Catalog_GivenEventCatalog_WhenRead_ThenEveryNewEventNamed()
    {
        var catalog = ReadRepo("docs", "audit", "event-catalog.md");
        foreach (var e in new[] { "identity.credential.recalled", "identity.credential.deauthorized", "identity.signinglock.set", "identity.signinglock.cleared",
                     "identity.credentialcheck.requested", "identity.credentialcheck.passed", "identity.credentialcheck.failed", "identity.credentialcheck.lapsed",
                     "identity.credentialcheck.not_testable", "identity.credentialcheck.attempt_failed", "records.accessreview.started", "records.inspectioncopy.built",
                     "records.inspectioncopy.refused", "reporting.packet.hashes_verified", "assets.documentrevision.downloaded" })
            Assert.Contains(e, catalog, StringComparison.Ordinal);
    }

    // ============================================================================ T9 (content)

    /// <summary>T9: strings of the content outside a "citation" key that carry a claim word or regulation text.</summary>
    public static List<string> WordingFindings(JsonNode? node, string path = "$")
    {
        var found = new List<string>();
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                {
                    if (k == "citation") continue;
                    found.AddRange(WordingFindings(v, path + "." + k));
                }

                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++) found.AddRange(WordingFindings(a[i], $"{path}[{i}]"));
                break;
            case JsonValue v when v.TryGetValue<string>(out var s):
                if (Regex.IsMatch(s, @"(?i)\bcompliant\b|\bcertified\b|\baudit ready\b|\b21\s*CFR\b|§|\b11\.(10|30|50|70|100|200|300)\b")) found.Add(path);
                break;
        }

        return found;
    }

    [Fact] // REC-35 / REC-46 / REC-43 / REC-40 / REC-31 (red first, spec 3.4): the shipped content carries the R3 keys (version read from the file, never pinned)
    public void REC_R3_Content_GivenRegulatedRecordsPack_WhenRead_ThenR3KeysPresent()
    {
        var c = Content();
        Assert.Matches(new Regex(@"^\d+\.\d+\.\d+$"), (string?)c["version"] ?? string.Empty);
        Assert.Contains(Objs(c["record_types"]), r => (string?)r["code"] == "access_review" && (bool?)r["regulated"] == true);
        var slot = Objs(c["signature_slot_rules"]).SingleOrDefault(s => (string?)s["record_type"] == "access_review" && (int?)s["slot_no"] == 1);
        Assert.True(slot is not null && (string?)slot["meaning"] == "review" && (bool?)slot["required"] == true && (bool?)slot["allow_override"] == false
            && (slot["excluded_sets"] as JsonArray)!.Select(x => (string)x!).SequenceEqual(["earlier_signer"]), "access_review slot 1: review, required, earlier_signer only, no override");
        Assert.Contains(Objs(c["visibility_rules"]), v => v.ToJsonString().Contains("access_review", StringComparison.Ordinal) && v.ToJsonString().Contains("Read-only/Auditor", StringComparison.Ordinal));
        var values = Objs(c["config_lists"]).Where(l => (string?)l["extends_list_name"] == "Controlled document type").SelectMany(l => Objs(l["values"])).Select(v => (string?)v["code"]).ToHashSet();
        foreach (var code in new[] { "user_guide", "admin_guide", "security_pack", "data_dictionary", "validation_package" }) Assert.Contains(code, values);
        foreach (var key in new[] { "regulated_records.restricted_document_types", "regulated_records.restricted_document_roles" })
            Assert.Contains(Objs(c["pack_settings"]), s => (string?)s["key"] == key && (bool?)s["protected"] == true);
        var statement = Objs(c["notices"]).SingleOrDefault(n => n.ToJsonString().Contains("validation_statement", StringComparison.Ordinal));
        Assert.True(statement is not null && statement.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Contains("customer's responsibility", StringComparison.Ordinal) /* F1659 (Developer, disclosed): the default writer escapes the apostrophe as ' */
            && statement.ToJsonString().Contains("is not a validation", StringComparison.Ordinal), "the validation_statement notice");
        Assert.Contains(Objs(c["report_definitions"]), r => r.ToJsonString().Contains("signatures_by_signer", StringComparison.Ordinal) && r.ToJsonString().Contains("pack_signatures", StringComparison.Ordinal));
        Assert.Equal(90, (int?)c["identity"]?["password_aging_default_days"]);
    }

    [Fact] // spec 3.4 / PD24 (red first): no claim word and no regulation text outside citation in the R3 content items (the validation_statement notice, the access_review type, layout and slot rule, the report definition; R1's own scan covers the rest, and R1's scope notice negates the words on purpose); control: planted strings are reported, a citation is not
    public void REC_R3_Wording_GivenContent_WhenScanned_ThenNoClaimOrRegulationText()
    {
        var c = Content();
        var r3 = new JsonArray([.. new[] { "notices", "record_types", "record_layouts", "signature_slot_rules", "report_definitions" }
            .SelectMany(k => Objs(c[k])).Where(o => o.ToJsonString().Contains("validation_statement", StringComparison.Ordinal) || o.ToJsonString().Contains("access_review", StringComparison.Ordinal)
                || o.ToJsonString().Contains("signatures_by_signer", StringComparison.Ordinal)).Select(o => o.DeepClone())]);
        Assert.True(r3.Count >= 4, $"the R3 items are in the content ({r3.Count})");
        var f = WordingFindings(r3);
        Assert.True(f.Count == 0, "claim words or regulation text outside citation: " + string.Join(", ", f));
        var planted = JsonNode.Parse("""{ "a": "This system is compliant", "b": { "citation": "21 CFR 11.300" }, "c": ["See 21 CFR 11.10"], "d": "Plain text" }""");
        Assert.Equal(["$.a", "$.c[0]"], WordingFindings(planted));
    }

    // ============================================================================ T10 (REC-41)

    [Fact] // REC-41 (red first, spec 4.8): the web client sends X-Client-Time and X-Client-Clock-Offset-Ms (signing routes only)
    public void REC41_Web_GivenApiService_WhenRead_ThenClientTimeHeadersSent()
    {
        // F1660 (Developer, disclosed): the headers are sent by the client-clock interceptor (core/client-clock.ts, registered in app.config.ts), not api.ts
        var api = ReadRepo("frontend", "src", "app", "core", "client-clock.ts") + ReadRepo("frontend", "src", "app", "app.config.ts");
        Assert.Contains("X-Client-Time", api, StringComparison.Ordinal);
        Assert.Contains("X-Client-Clock-Offset-Ms", api, StringComparison.Ordinal);
    }
}
