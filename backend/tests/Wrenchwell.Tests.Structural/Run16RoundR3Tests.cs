using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 16 R3 (carried rulings and fixes FX16-1 to FX16-10; spec R3 sections 4 and 11), the structural cases of the round in ONE class (F1817,
/// the run.ps1 shard check: Run16RoundR3). Each case reads source text or reflects over the built assemblies; types the round adds are found BY
/// NAME so the project compiles before the round exists. Red first unless marked "pin" (green on arrival):
/// S1 FX16-2 ended date: no inline comparison of a qualification's EndedOn outside QualificationEndedRule.cs and IdentityR6Contracts.cs (a
///    comparison against a floor taken from QualificationEndedRule.CurrentEndedFloor in the same file is the rule itself); couplings are excluded
///    and keep their inclusive end by their own comparison (no QualificationEndedRule near an AssetCoupling query; SignPreconditions compares
///    c.EndedOn &gt;= on).
/// S2 FX16-7 secret records: every record (class or struct) with a secret-like string member (name ending Secret, Password, Passphrase, Token,
///    ApiKey, PrivateKey, RecoveryCode, SecondFactorCode, or named Pin) declares its own ToString or PrintMembers, or is on the reasoned
///    allow-list below. MailServer is the first hit (see the report for the list predicted from source).
/// S3 FX16-10 one signer definition: SigningHolders.IsSignerAsync(AppDbContext, Guid, DateTimeOffset, CancellationToken) : Task&lt;bool&gt; exists,
///    is IsHolderAsync OR SigningHoldersQuery.SignersAsync, the reset rule (Run15R2Identity create) uses it; the credential check
///    (Run15R3Identity) and the access review (Run15R3AccessReview) read SigningHoldersQuery.SignersAsync (pin); the attestation guard keeps RC2.
/// S4 FX16-1 the requester reject: a CredentialRequestCodes constant "credential_requester_cannot_reject", checked in RejectAsync after the
///    not-pending check and before the target check; the event catalog row of identity.credentialreset.refused lists the code.
/// S5 FX16-4 E2E order: run14-e2e.ps1 default order demo, desktop, phone and -Fresh stops the stack before db-reset (pin); support-run12.ts
///    requireDemoChain with the one message, called in a beforeAll of run12-r2..r6 (the per-test "(run the demo project first)" texts replaced).
/// S6 FX16-3 support-run9.ts requireRun9Fixtures, called in a beforeAll of run9-g4 and run9-r2..r7.
/// S7 FX16-6 traces off unless WW_E2E_TRACE=1 (playwright.config.ts); run14-e2e.ps1 and run15-e2e.ps1 set PLAYWRIGHT_NO_COPY_PROMPT and call
///    scripts/dev/scrub-e2e-results.mjs in a finally block.
/// </summary>
public sealed class Run16RoundR3Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string E2e => Path.Combine(RepoRoot, "frontend", "e2e");

    private static readonly string[] Excluded = ["bin", "obj", "node_modules"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", m => new string('\n', m.Value.Count(ch => ch == '\n')), RegexOptions.Singleline);

    private static string ReadOrFail(string path)
    {
        Assert.True(File.Exists(path), $"{Path.GetFileName(path)} exists ({path})");
        return File.ReadAllText(path);
    }

    private static string Rel(string path) => Path.GetRelativePath(Src, path).Replace('\\', '/');

    private static readonly Lazy<List<(string File, string Code)>> SourceFiles = new(() =>
        [.. Directory.GetFiles(Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(Src, f).Split(Path.DirectorySeparatorChar).Any(Excluded.Contains))
            .Select(f => (f, StripComments(File.ReadAllText(f))))]);

    private static string SourceOf(string relative)
    {
        var hit = SourceFiles.Value.FirstOrDefault(f => Rel(f.File) == relative);
        Assert.True(hit.File is not null, $"{relative} exists");
        return hit.Code;
    }

    // ============================================================================ S1 FX16-2 the ended date

    private static readonly string[] RuleFiles = ["Wrenchwell.SharedKernel/QualificationEndedRule.cs", "Wrenchwell.Modules.Identity.Contracts/IdentityR6Contracts.cs"];

    private static readonly Regex EndedCompare = new(@"\b\w+\.EndedOn\s*(>=|<=|==|!=|>|<)\s*(?!null\b)([\w\.]+)", RegexOptions.Compiled);

    private static readonly Regex EndedCompareReversed = new(@"([\w\.]+)\s*(>=|<=|>|<)\s*\w+\.EndedOn\b", RegexOptions.Compiled);

    private static readonly Regex CouplingContext = new(@"StartedOn|Coupling|AssetLoId|AssetHiId", RegexOptions.Compiled);

    /// <summary>Inline qualification ended-date comparisons of one file: "line: text". A coupling line (or Couplings.cs) is out of scope.</summary>
    public static List<string> InlineEndedComparisons(string fileName, string code)
    {
        var hits = new List<string>();
        if (Path.GetFileName(fileName) == "Couplings.cs") return hits;
        var floors = Regex.Matches(code, @"\bvar\s+(\w+)\s*=\s*(?:[\w\.]*\.)?QualificationEndedRule\.CurrentEndedFloor\(").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var lines = code.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (!line.Contains("EndedOn", StringComparison.Ordinal) || CouplingContext.IsMatch(line)) continue;
            foreach (Match m in EndedCompare.Matches(line))
            {
                var operand = m.Groups[2].Value;
                if (floors.Contains(operand) || operand.Contains("QualificationEndedRule", StringComparison.Ordinal)) continue;
                hits.Add($"{i + 1}: {m.Value.Trim()}");
            }

            foreach (Match m in EndedCompareReversed.Matches(line))
            {
                if (m.Groups[1].Value is "null") continue;
                hits.Add($"{i + 1}: {m.Value.Trim()}");
            }
        }

        return hits;
    }

    [Fact] // FX16-2 S1 (red first): no inline comparison of a qualification's EndedOn outside the two rule files (today: Custody.cs:419, QualificationRequirements.cs:516, QualificationsR4.cs:304, InspectionEligibility.cs:128,190, InspectionRecordRules.cs:139, ProcedureTraining.cs:44)
    public void FX16_2_GivenSource_WhenScanned_ThenNoInlineQualificationEndedComparison()
    {
        var bad = SourceFiles.Value.Where(f => !RuleFiles.Contains(Rel(f.File)))
            .SelectMany(f => InlineEndedComparisons(f.File, f.Code).Select(h => $"{Rel(f.File)}:{h}")).ToList();
        Assert.True(bad.Count == 0, "inline qualification ended-date comparisons (use QualificationEndedRule.IsCurrentOn / IsEndedOn / CurrentEndedFloor): " + string.Join("; ", bad));
    }

    [Fact] // FX16-2 S1 (negative control, pin): the scan finds planted inline comparisons, allows the rule's floor, null tests and coupling lines
    public void FX16_2_GivenPlantedComparisons_WhenScanned_ThenFoundOrAllowed()
    {
        Assert.Single(InlineEndedComparisons("X.cs", "var ok = held.Where(q => (q.EndedOn == null || q.EndedOn >= today));"));
        Assert.Single(InlineEndedComparisons("X.cs", "var users = holders.Where(h => h.EndedOn is null || h.EndedOn > local);"));
        Assert.Single(InlineEndedComparisons("X.cs", "if (day <= q.EndedOn) return;"));
        Assert.Empty(InlineEndedComparisons("X.cs", "var endedFloor = QualificationEndedRule.CurrentEndedFloor(today);\nvar ok = (q.EndedOn == null || q.EndedOn >= endedFloor);"));
        Assert.Empty(InlineEndedComparisons("X.cs", ".AnyAsync(c => c.AssetLoId == lo && c.StartedOn <= on && (c.EndedOn == null || c.EndedOn >= on), ct);"));
        Assert.Empty(InlineEndedComparisons("Couplings.cs", "var changeover = views.Any(v => v.EndedOn == on);"));
        Assert.Empty(InlineEndedComparisons("X.cs", "old.EndedOn = issued;"));
    }

    [Fact] // FX16-2 S1 (couplings keep the inclusive end, red first): no QualificationEndedRule call within 6 lines of an AssetCoupling query (today SignPreconditions.cs:223 takes the coupling floor from the qualification rule, F1442), and the coupling query of SignPreconditions compares c.EndedOn >= on itself
    public void FX16_2_GivenCouplingQueries_WhenScanned_ThenOwnInclusiveComparison()
    {
        var bad = new List<string>();
        foreach (var (file, code) in SourceFiles.Value.Where(f => !RuleFiles.Contains(Rel(f.File))))
        {
            var lines = code.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("QualificationEndedRule.", StringComparison.Ordinal)) continue;
                var from = Math.Max(0, i - 6);
                var to = Math.Min(lines.Length - 1, i + 6);
                if (Enumerable.Range(from, to - from + 1).Any(j => lines[j].Contains("AssetCoupling", StringComparison.Ordinal))) bad.Add($"{Rel(file)}:{i + 1}");
            }
        }

        Assert.True(bad.Count == 0, "a coupling end must not follow the qualification ended rule (couplings stay inclusive): " + string.Join(", ", bad));
        var sign = SourceOf("Wrenchwell.Modules.Retention/SignPreconditions.cs");
        Assert.Matches(new Regex(@"AssetCoupling>\(\).{0,300}?c\.EndedOn\s*==\s*null\s*\|\|\s*c\.EndedOn\s*>=\s*on\b", RegexOptions.Singleline), sign);
    }

    // ============================================================================ S2 FX16-7 secret records

    private static readonly Regex SecretName = new(@"^(Pin|\w*(Secret|Password|Passphrase|Token|ApiKey|PrivateKey|RecoveryCode|SecondFactorCode))$", RegexOptions.Compiled);

    /// <summary>Records allowed to print a secret-like member, each with its reason (FX16-7-AC3). Empty at the red run: the Developer adds a row only with a reason.</summary>
    private static readonly Dictionary<string, string> SecretAllowList = new(StringComparer.Ordinal);

    private static bool IsRecord(Type t) =>
        t.GetMethod("<Clone>$", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is not null
        || (t.IsValueType && t.GetMethod("PrintMembers", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly) is not null);

    private static bool UserDeclared(MethodInfo? m) => m is not null && !m.IsDefined(typeof(CompilerGeneratedAttribute), false);

    /// <summary>The secret-like string members of a record that prints them (no own ToString or PrintMembers); empty when none or redacted.</summary>
    public static List<string> LeakingMembers(Type t)
    {
        if (!IsRecord(t)) return [];
        const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        if (UserDeclared(t.GetMethod("ToString", Own, Type.EmptyTypes))) return [];
        if (t.GetMethods(Own).Any(m => m.Name == "PrintMembers" && UserDeclared(m))) return [];
        return [.. t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(p => p.PropertyType == typeof(string) && SecretName.IsMatch(p.Name)).Select(p => p.Name)];
    }

    private sealed record PlantedLeak(string Host, string? Secret);

    private sealed record PlantedRedacted(string Host, string? Password)
    {
        public override string ToString() => $"PlantedRedacted {{ Host = {Host} }}";
    }

    private readonly record struct PlantedStructLeak(string Token);

    private sealed record PlantedPlain(string Host, string Code);

    private static IEnumerable<Type> ProductTypes()
    {
        var dir = AppContext.BaseDirectory;
        foreach (var file in Directory.GetFiles(dir, "Wrenchwell.*.dll").Where(f => !Path.GetFileName(f).StartsWith("Wrenchwell.Tests", StringComparison.Ordinal)))
        {
            Assembly asm;
            try
            {
                asm = Assembly.Load(AssemblyName.GetAssemblyName(file));
            }
            catch (BadImageFormatException)
            {
                continue;
            }

            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = [.. e.Types.OfType<Type>()];
            }

            foreach (var t in types) yield return t;
        }
    }

    [Fact] // FX16-7-AC3 S2 (red first: MailServer and the others listed in the report print their secret today): every record with a secret-like string member redacts its printing or is on the reasoned allow-list
    public void FX16_7_AC3_GivenAssemblies_WhenRecordsScanned_ThenNoSecretPrinted()
    {
        var types = ProductTypes().ToList();
        Assert.Contains(types, t => t.FullName == "Wrenchwell.Modules.Notifications.MailServer"); // the scan reaches the Notifications assembly
        var leaks = types.Select(t => (Type: t, Members: LeakingMembers(t))).Where(x => x.Members.Count > 0 && !SecretAllowList.ContainsKey(x.Type.FullName ?? x.Type.Name))
            .Select(x => $"{x.Type.FullName} ({string.Join(", ", x.Members)})").OrderBy(s => s, StringComparer.Ordinal).ToList();
        Assert.True(leaks.Count == 0, "records printing a secret-like member (override ToString/PrintMembers, or allow-list with a reason): " + string.Join("; ", leaks));
        Assert.All(SecretAllowList, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"allow-list entry {kv.Key} carries a reason"));
    }

    [Fact] // FX16-7-AC3 S2 (negative control, pin): the predicate flags a planted record and record struct printing a secret, passes a redacting record and a record with no secret-like member
    public void FX16_7_AC3_GivenPlantedRecords_WhenScanned_ThenLeakFound()
    {
        Assert.Equal(["Secret"], LeakingMembers(typeof(PlantedLeak)));
        Assert.Equal(["Token"], LeakingMembers(typeof(PlantedStructLeak)));
        Assert.Empty(LeakingMembers(typeof(PlantedRedacted)));
        Assert.Empty(LeakingMembers(typeof(PlantedPlain)));
        Assert.Empty(LeakingMembers(typeof(string)));
    }

    [Fact] // FX16-7-AC1 S2 (red first): MailServer itself declares a ToString or PrintMembers (MailTransport.cs:10)
    public void FX16_7_AC1_GivenMailServer_WhenReflected_ThenOwnPrinting()
    {
        var t = ProductTypes().FirstOrDefault(x => x.FullName == "Wrenchwell.Modules.Notifications.MailServer");
        Assert.True(t is not null, "MailServer exists");
        Assert.Empty(LeakingMembers(t!));
    }

    // ============================================================================ S3 FX16-10 one signer definition

    private static Type? TypeNamed(string fullName) => ProductTypes().FirstOrDefault(t => t.FullName == fullName);

    [Fact] // FX16-10-AC3 S3 (red first): SigningHolders.IsSignerAsync(AppDbContext, Guid, DateTimeOffset, CancellationToken) : Task<bool> exists
    public void FX16_10_AC3_GivenSigningHolders_WhenReflected_ThenIsSignerAsync()
    {
        var t = TypeNamed("Wrenchwell.Modules.Identity.SigningHolders");
        Assert.True(t is not null, "SigningHolders exists");
        var m = t!.GetMethod("IsSignerAsync", BindingFlags.Public | BindingFlags.Static);
        Assert.True(m is not null, "SigningHolders.IsSignerAsync exists (FX16-10 design)");
        Assert.Equal(typeof(Task<bool>), m!.ReturnType);
        Assert.Equal(["AppDbContext", "Guid", "DateTimeOffset", "CancellationToken"], m.GetParameters().Select(p => p.ParameterType.Name).ToArray());
    }

    [Fact] // FX16-10-AC3 S3 (red first for the reset rule; pin for the two readers): IsSignerAsync = IsHolderAsync OR SigningHoldersQuery.SignersAsync; the reset rule's signer line calls IsSignerAsync (not IsHolderAsync); the credential check and the access review read SigningHoldersQuery.SignersAsync; the attestation guard (RC2) calls neither
    public void FX16_10_AC3_GivenConsumers_WhenScanned_ThenOneSignerHelper()
    {
        var identity = SourceOf("Wrenchwell.Modules.Identity/Run15R2Identity.cs");
        var body = Regex.Match(identity, @"Task<bool>\s+IsSignerAsync\s*\([^)]*\)\s*(?:\{|=>)(?<b>.{0,900}?)(?:\n    \}|;\s*\n)", RegexOptions.Singleline);
        Assert.True(body.Success, "SigningHolders.IsSignerAsync is declared in Run15R2Identity.cs");
        Assert.Contains("IsHolderAsync(", body.Groups["b"].Value, StringComparison.Ordinal);
        Assert.Contains("SigningHoldersQuery.SignersAsync(", body.Groups["b"].Value, StringComparison.Ordinal);

        var signerLine = identity.Split('\n').Where(l => Regex.IsMatch(l, @"\bvar\s+signer\s*=")).ToList();
        Assert.True(signerLine.Count == 1, "the reset rule has one signer line: " + string.Join(" | ", signerLine));
        Assert.Contains("IsSignerAsync(", signerLine[0], StringComparison.Ordinal);
        Assert.DoesNotContain("IsHolderAsync(", signerLine[0], StringComparison.Ordinal);

        Assert.Contains("SigningHoldersQuery.SignersAsync(", SourceOf("Wrenchwell.Modules.Identity/Run15R3Identity.cs"), StringComparison.Ordinal);
        Assert.Contains("SigningHoldersQuery.SignersAsync(", SourceOf("Wrenchwell.Modules.Retention/Run15R3AccessReview.cs"), StringComparison.Ordinal);

        var guard = Regex.Match(identity, @"class SigningAttestationGuard.*?(?=\n(?:public|internal) (?:sealed |static )?class )", RegexOptions.Singleline).Value;
        Assert.False(string.IsNullOrEmpty(guard), "SigningAttestationGuard is in Run15R2Identity.cs");
        Assert.DoesNotContain("IsSignerAsync", guard, StringComparison.Ordinal);
        Assert.DoesNotContain("SignersAsync", guard, StringComparison.Ordinal);
    }

    // ============================================================================ S4 FX16-1 the requester reject

    public const string RequesterRejects = "credential_requester_cannot_reject";

    [Fact] // FX16-1 S4 (red first): a CredentialRequestCodes constant carries credential_requester_cannot_reject
    public void FX16_1_GivenCodes_WhenReflected_ThenRequesterRejectsCode()
    {
        var t = TypeNamed("Wrenchwell.Modules.Identity.Contracts.CredentialRequestCodes");
        Assert.True(t is not null, "CredentialRequestCodes exists");
        var values = t!.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string?)f.GetRawConstantValue()).ToList();
        Assert.Contains(RequesterRejects, values);
    }

    [Fact] // FX16-1 S4 (red first): in RejectAsync the requester check (RequestedBy == actor) comes after the not-pending check and before the target check and before any change (Status = rejected)
    public void FX16_1_GivenRejectAsync_WhenScanned_ThenRequesterCheckInOrder()
    {
        var identity = SourceOf("Wrenchwell.Modules.Identity/Run15R2Identity.cs");
        var reject = Regex.Match(identity, @"Task<CredentialRequestView>\s+RejectAsync\(.*?(?=public async Task<CredentialRequestView>\s+WithdrawAsync)", RegexOptions.Singleline).Value;
        Assert.False(string.IsNullOrEmpty(reject), "RejectAsync is in Run15R2Identity.cs");
        var notPending = reject.IndexOf("throw NotPending()", StringComparison.Ordinal);
        var requester = Regex.Match(reject, @"RequestedBy\s*==\s*actor\.ActorId");
        var target = Regex.Match(reject, @"TargetUserId\s*==\s*actor\.ActorId");
        var change = reject.IndexOf("StatusRejected", StringComparison.Ordinal);
        Assert.True(notPending >= 0 && requester.Success && target.Success && change >= 0, "RejectAsync carries the not-pending, requester and target checks and the change");
        Assert.True(notPending < requester.Index && requester.Index < target.Index && target.Index < change, "order: not-pending, requester, target, change");
    }

    [Fact] // FX16-1 S4 (red first): the event catalog row of identity.credentialreset.refused lists credential_requester_cannot_reject (spec 6)
    public void FX16_1_GivenEventCatalog_WhenRead_ThenRefusedRowListsCode()
    {
        var row = ReadOrFail(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")).Split('\n').SingleOrDefault(l => l.StartsWith("| `identity.credentialreset.refused`", StringComparison.Ordinal));
        Assert.True(row is not null, "the catalog has one identity.credentialreset.refused row");
        Assert.Contains(RequesterRejects, row, StringComparison.Ordinal);
    }

    // ============================================================================ S5 FX16-4 the E2E order

    private static readonly string[] Run12DemoChainSpecs = ["run12-r2.spec.ts", "run12-r3.spec.ts", "run12-r4.spec.ts", "run12-r5.spec.ts", "run12-r6.spec.ts"];

    [Fact] // FX16-4-AC3 S5 (pin, green on arrival: FX15-19/22): run14-e2e.ps1 runs demo, desktop, phone by default, and -Fresh stops the stack before db-reset
    public void FX16_4_AC3_GivenRunner_WhenRead_ThenOrderAndFreshPinned()
    {
        var runner = ReadOrFail(Path.Combine(RepoRoot, "scripts", "dev", "run14-e2e.ps1"));
        Assert.Contains("@('demo', 'desktop', 'phone')", runner, StringComparison.Ordinal);
        var fresh = runner.IndexOf("if ($Fresh)", StringComparison.Ordinal);
        var stop = runner.IndexOf("'stack.ps1') -Action stop", StringComparison.Ordinal);
        var reset = runner.IndexOf("'db-reset.ps1')", StringComparison.Ordinal);
        Assert.True(fresh >= 0 && stop > fresh && reset > stop, "-Fresh: stack stop before db-reset");
    }

    // Run 17 R1 (F1915, disclosed existing-test amendment; superseded by FX17-4 / F1914): the Run 12 chain-data checks no longer depend on
    // the demo project having run first: they run right after their own file's chain in the demo project. The test now pins that design:
    // support-run12.ts exports afterChain (one message) and PHONE; the five Run 12 files import afterChain, call no requireDemoChain, keep
    // no phone-project test that reads chain data, and still carry no per-test "(run the demo project first)" text (unchanged check).
    [Fact] // FX16-4-AC2 S5, amended by F1915
    public void FX16_4_AC2_GivenRun12Specs_WhenRead_ThenChainChecksRunAfterTheirOwnChain()
    {
        var support = ReadOrFail(Path.Combine(E2e, "support-run12.ts"));
        Assert.Matches(new Regex(@"export\s+(?:async\s+)?function\s+afterChain\s*\("), support);
        Assert.Matches(new Regex(@"export\s+const\s+PHONE\b"), support);
        foreach (var name in Run12DemoChainSpecs)
        {
            var spec = ReadOrFail(Path.Combine(E2e, name));
            Assert.Matches(new Regex(@"import\s*\{[^}]*\bafterChain\b[^}]*\}\s*from\s*'\./support-run12'"), spec);
            Assert.DoesNotContain("requireDemoChain(", spec, StringComparison.Ordinal);
            Assert.DoesNotMatch(new Regex(@"test\('@phone Run 12"), spec);
            Assert.DoesNotContain("(run the demo project first)", spec, StringComparison.Ordinal);
        }
    }

    // ============================================================================ S6 FX16-3 the Run 9 fixtures precondition

    private static readonly string[] Run9FixtureSpecs = ["run9-g4.spec.ts", "run9-r2.spec.ts", "run9-r3.spec.ts", "run9-r4.spec.ts", "run9-r5.spec.ts", "run9-r6.spec.ts", "run9-r7.spec.ts"];

    [Fact] // FX16-3-AC4 S6 (red first: helper absent): support-run9.ts exports requireRun9Fixtures with the one "run seed-dev on a fresh database" message; the seven Run 9 files call it in a beforeAll
    public void FX16_3_AC4_GivenRun9Specs_WhenRead_ThenRequireRun9FixturesInBeforeAll()
    {
        var support = ReadOrFail(Path.Combine(E2e, "support-run9.ts"));
        Assert.Matches(new Regex(@"export\s+(?:async\s+)?function\s+requireRun9Fixtures\s*\("), support);
        Assert.Contains("run seed-dev on a fresh database", support, StringComparison.Ordinal);
        foreach (var name in Run9FixtureSpecs)
        {
            var spec = ReadOrFail(Path.Combine(E2e, name));
            Assert.Matches(new Regex(@"test\.beforeAll\((?:(?!test\.beforeAll\().){0,600}?requireRun9Fixtures\(", RegexOptions.Singleline), spec);
        }
    }

    // ============================================================================ S7 FX16-6 failure artifacts

    [Fact] // FX16-6-AC3 S7 (red first: trace 'retain-on-failure' unconditionally today): playwright.config.ts keeps traces off unless WW_E2E_TRACE=1
    public void FX16_6_AC3_GivenPlaywrightConfig_WhenRead_ThenTraceOffByDefault()
    {
        var config = Regex.Replace(ReadOrFail(Path.Combine(RepoRoot, "frontend", "playwright.config.ts")), @"//[^\n]*", string.Empty);
        Assert.Contains("WW_E2E_TRACE", config, StringComparison.Ordinal);
        Assert.Contains("'off'", config, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"trace\s*:\s*'retain-on-failure'"), config);
    }

    [Theory] // FX16-6 S7 (red first: no scrubber today): both runners set PLAYWRIGHT_NO_COPY_PROMPT and call scripts/dev/scrub-e2e-results.mjs inside a finally block, failing the run on a non-zero scrub
    [InlineData("run14-e2e.ps1")]
    [InlineData("run15-e2e.ps1")]
    public void FX16_6_GivenRunner_WhenRead_ThenScrubberInFinally(string runner)
    {
        var text = ReadOrFail(Path.Combine(RepoRoot, "scripts", "dev", runner));
        Assert.Contains("PLAYWRIGHT_NO_COPY_PROMPT", text, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"finally\s*\{(?:(?!\bfinally\b).)*?scrub-e2e-results\.mjs", RegexOptions.Singleline), text);
    }
}
