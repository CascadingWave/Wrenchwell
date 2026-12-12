using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 16 review fix round (orchestrator reviews R1 to R4: OR1 to OR24), the structural cases in ONE class (shard name Run16RoundFixOR). Each case
/// reads files on disk (comment-stripped C# where stated); nothing the fix adds is referenced by symbol, so the project compiles before the fix.
/// Red first against a8e11da8; each case states its expected red reason.
/// S1  OR1   the displayed definition of inv.stock_value (KpiComputeRegistry) and the RW-PT-01 description (ReportCatalog) name the VALUATION unit
///           cost and FIFO (calculation integrity: the text shown must match the computation, which reads app.part_valuation).
/// S2  OR5   the invoice record maps unique violations by EXACT constraint name (M289 uq_vendor_invoice_number and
///           uq_vendor_invoice_idempotency_key, both pinned to the migration), and the idempotency one is answered operation_id_reused.
/// S3  OR14  the StatusOf comment no longer says the inclusive rule (the ended rule is exclusive since Run 16 R3 FX16-2).
/// S4  OR15  run14-e2e.ps1 and run15-e2e.ps1 set ErrorActionPreference Stop, so "Write-Error ...; exit N" throws and ends the run with 1: no
///           Write-Error may precede an exit code (same defect class on every such line, not only the scrub line the review named).
/// S5  OR17  one expandIds: exactly one definition under scripts/ and tools/, imported by tools/validation-package/build.mjs and
///           scripts/ops/lib/validation-package-check.mjs (the review's "shared module"; an agreement test is the alternative the review allows).
/// S6  OR22  the two signing catch filters (PackRecordService.SignAsync and ProcedureHeaders approval) exclude the SAME codes from the
///           records.signature.refused audit (inline lists or one shared predicate, resolved and compared).
/// No structural case: OR6 (N+1, no behaviour), OR18 (AnyAsync, no behaviour), OR23 (finally reset, no behaviour without fault injection).
/// </summary>
public sealed class Run16RoundFixORTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] Excluded = ["bin", "obj", "node_modules"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", m => new string('\n', m.Value.Count(ch => ch == '\n')), RegexOptions.Singleline);

    private static string ReadOrFail(string path)
    {
        Assert.True(File.Exists(path), $"{Path.GetFileName(path)} exists ({path})");
        return File.ReadAllText(path);
    }

    private static string Code(string relative) => StripComments(ReadOrFail(Path.Combine(Src, relative.Replace('/', Path.DirectorySeparatorChar))));

    private static string Between(string code, string startMarker, string endMarker)
    {
        var start = code.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{startMarker}' is found");
        var end = code.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(end > start, $"'{endMarker}' is found after '{startMarker}'");
        return code[start..end];
    }

    // ============================================================================ S1 OR1

    // Expected red (a8e11da8): the KPI text says "on-hand quantity x average unit cost" and RW-PT-01 says "the average unit cost and value
    // columns": neither names the valuation unit cost nor FIFO.
    [Fact] // S1 OR1: the inv.stock_value definition names the valuation unit cost and FIFO and no longer says "x average unit cost"
    public void S1_OR1_GivenStockValueKpiDefinition_WhenRead_ThenNamesValuationCost()
    {
        var kpi = Between(Code("Wrenchwell.Modules.Reporting/KpiComputeRegistry.cs"), "F(\"inv.stock_value\"", "F(\"inv.turns\"");
        Assert.Matches(new Regex("valuation unit cost", RegexOptions.IgnoreCase), kpi);
        Assert.Matches(new Regex(@"\bFIFO\b", RegexOptions.IgnoreCase), kpi);
        Assert.DoesNotMatch(new Regex(@"quantity x average unit cost", RegexOptions.IgnoreCase), kpi);
    }

    [Fact] // S1 OR1: the RW-PT-01 description (the report's displayed definition) names the valuation unit cost and FIFO
    public void S1_OR1_GivenStockReportDescription_WhenRead_ThenNamesValuationCost()
    {
        var report = Between(Code("Wrenchwell.Modules.Reporting/ReportCatalog.cs"), "E(\"RW-PT-01\"", "E(\"RW-PT-02\"");
        var description = Regex.Match(report, "E\\(\"RW-PT-01\",\\s*\"[^\"]*\",\\s*\"[^\"]*\",\\s*\"(?<d>(?:[^\"\\\\]|\\\\.)*)\"");
        Assert.True(description.Success, "the RW-PT-01 description string is found");
        Assert.Matches(new Regex("valuation", RegexOptions.IgnoreCase), description.Groups["d"].Value);
        Assert.Matches(new Regex(@"\bFIFO\b", RegexOptions.IgnoreCase), description.Groups["d"].Value);
    }

    // ============================================================================ S2 OR5

    // Expected red (a8e11da8): the filter is pg.ConstraintName?.Contains("number", ...) and no catch maps uq_vendor_invoice_idempotency_key (a
    // racing same-key record on another order is a 500).
    [Fact] // S2 OR5: no Contains match on a constraint name; both M289 names are matched exactly; the idempotency name answers OperationIdReused
    public void S2_OR5_GivenInvoiceRecordCatch_WhenRead_ThenExactConstraintNames()
    {
        var migration = ReadOrFail(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql", "M289_VendorInvoice.sql"));
        Assert.Contains("uq_vendor_invoice_number", migration, StringComparison.Ordinal);
        Assert.Contains("uq_vendor_invoice_idempotency_key", migration, StringComparison.Ordinal);

        var code = Code("Wrenchwell.Modules.Purchasing/PurchaseOrderInvoices.cs");
        Assert.DoesNotMatch(new Regex(@"ConstraintName\s*\??\s*\.\s*Contains\s*\("), code);

        // a name may be written as the literal or through a const holding it
        static string NamePattern(string code, string literal)
        {
            var names = Regex.Matches(code, $@"const\s+string\s+(?<n>\w+)\s*=\s*""{literal}""").Select(m => Regex.Escape(m.Groups["n"].Value)).Append(Regex.Escape($"\"{literal}\""));
            return "(" + string.Join("|", names) + ")";
        }

        var catches = Regex.Matches(code, @"catch\s*\(DbUpdateException[^\n]*\n\s*\{(?<body>[^}]*)\}").Select(m => (Head: m.Value[..m.Value.IndexOf('\n')], Body: m.Groups["body"].Value)).ToList();
        Assert.Contains(catches, c => Regex.IsMatch(c.Head, NamePattern(code, "uq_vendor_invoice_number")) && c.Body.Contains("NumberTaken", StringComparison.Ordinal));
        Assert.Contains(catches, c => Regex.IsMatch(c.Head, NamePattern(code, "uq_vendor_invoice_idempotency_key")) && c.Body.Contains("OperationIdReused", StringComparison.Ordinal));
    }

    // ============================================================================ S3 OR14 (comment pin)

    // Expected red (a8e11da8): the line reads "// Run 13 R4 (FL6): the shared inclusive rule".
    [Fact] // S3 OR14 (comment only): the StatusOf line that calls QualificationEndedRule.IsEndedOn does not call the rule inclusive
    public void S3_OR14_GivenStatusOf_WhenRead_ThenCommentSaysExclusive()
    {
        var raw = ReadOrFail(Path.Combine(Src, "Wrenchwell.Modules.Identity", "QualificationsR4.cs"));
        var line = raw.Split('\n').Single(l => l.Contains("QualificationEndedRule.IsEndedOn(q.EndedOn, today)", StringComparison.Ordinal));
        Assert.DoesNotMatch(new Regex(@"\binclusive\b", RegexOptions.IgnoreCase), line);
    }

    // ============================================================================ S4 OR15

    public static TheoryData<string> E2eRunners() => new() { "run14-e2e.ps1", "run15-e2e.ps1" };

    // Expected red (a8e11da8): run14-e2e.ps1 has 10 and run15-e2e.ps1 8 lines "Write-Error ...; exit N" under ErrorActionPreference Stop (the
    // review named the scrub line: exit 4 unreachable; every other such exit 2/3/4/5 is unreachable the same way).
    [Theory] // S4 OR15: under ErrorActionPreference Stop no Write-Error (without -ErrorAction Continue) precedes an exit code on its line
    [MemberData(nameof(E2eRunners))]
    public void S4_OR15_GivenE2eRunner_WhenRead_ThenNoWriteErrorBeforeExit(string file)
    {
        var text = ReadOrFail(Path.Combine(RepoRoot, "scripts", "dev", file));
        Assert.Matches(new Regex(@"^\s*\$ErrorActionPreference\s*=\s*'Stop'", RegexOptions.Multiline), text); // premise
        var bad = text.Split('\n').Select((l, i) => (Line: l, No: i + 1))
            .Where(x => !x.Line.TrimStart().StartsWith('#'))
            .Where(x => Regex.IsMatch(x.Line, @"\bWrite-Error\b(?![^;]*-ErrorAction\s+(Continue|SilentlyContinue))[^;]*;\s*exit\s+\d", RegexOptions.IgnoreCase))
            .Select(x => $"{file}:{x.No}").ToList();
        Assert.True(bad.Count == 0, $"Write-Error throws under ErrorActionPreference Stop, so the exit code after it is unreachable (the run ends 1): {string.Join(", ", bad)}");
    }

    // ============================================================================ S5 OR17

    private static IEnumerable<string> Scripts() =>
        new[] { "scripts", "tools" }.Select(d => Path.Combine(RepoRoot, d)).Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "*.*js", SearchOption.AllDirectories))
            .Where(f => f.EndsWith(".mjs", StringComparison.Ordinal) || f.EndsWith(".js", StringComparison.Ordinal))
            .Where(f => !Path.GetRelativePath(RepoRoot, f).Split(Path.DirectorySeparatorChar).Any(Excluded.Contains))
            .Where(f => !Path.GetFileName(f).Contains(".test.", StringComparison.Ordinal));

    // Expected red (a8e11da8): tools/validation-package/build.mjs:61 and scripts/ops/lib/validation-package-check.mjs:21 each define expandIds.
    [Fact] // S5 OR17: exactly one expandIds definition under scripts/ and tools/; the builder and the release gate check each import it from that file (or are it)
    public void S5_OR17_GivenBuilderAndGate_WhenRead_ThenOneSharedExpandIds()
    {
        var definers = Scripts().Where(f => Regex.IsMatch(File.ReadAllText(f), @"(^|\n)\s*(export\s+)?(async\s+)?function\s+expandIds\s*\(|(^|\n)\s*(export\s+)?const\s+expandIds\s*=")).ToList();
        Assert.True(definers.Count == 1, $"one expandIds definition, found {definers.Count}: {string.Join(", ", definers.Select(f => Path.GetRelativePath(RepoRoot, f)))}");
        var shared = Path.GetFullPath(definers[0]);
        foreach (var consumer in new[] { Path.Combine("tools", "validation-package", "build.mjs"), Path.Combine("scripts", "ops", "lib", "validation-package-check.mjs") })
        {
            var path = Path.GetFullPath(Path.Combine(RepoRoot, consumer));
            if (path == shared) continue;
            var text = ReadOrFail(path);
            var imports = Regex.Matches(text, @"import\s*\{[^}]*\bexpandIds\b[^}]*\}\s*from\s*['""](?<p>[^'""]+)['""]").Select(m => m.Groups["p"].Value).ToList();
            var resolved = imports.Where(p => p.StartsWith('.')).Select(p => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, p.Replace('/', Path.DirectorySeparatorChar)))).ToList();
            Assert.True(resolved.IndexOf(shared) >= 0, $"{consumer} imports expandIds from {Path.GetRelativePath(RepoRoot, shared)} (imports found: {string.Join(", ", imports)})");
        }
    }

    // ============================================================================ S6 OR22

    /// <summary>The codes a signing catch filter EXCLUDES from the refusal audit: an inline "ex.Code is not (...)" list, or the list of the
    /// predicate method it calls (searched in the Retention module by name).</summary>
    private static HashSet<string> ExcludedCodes(string filter, string what)
    {
        var inline = Regex.Match(filter, @"\bis\s+not\s*\((?<l>[^)]*)\)");
        if (inline.Success) return Parse(inline.Groups["l"].Value);
        var call = Regex.Match(filter, @"(?<m>\w+)\s*\(\s*ex\.Code\s*\)");
        Assert.True(call.Success, $"{what}: the filter is an inline 'is not (...)' list or a predicate called with ex.Code: {filter}");
        var method = call.Groups["m"].Value;
        foreach (var f in Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Modules.Retention"), "*.cs", SearchOption.AllDirectories))
        {
            var body = Regex.Match(StripComments(File.ReadAllText(f)), $@"\b{method}\s*\(\s*string\??\s+(?<p>\w+)\s*\)\s*=>\s*\k<p>\s+is\s+not\s*\((?<l>[^)]*)\)");
            if (body.Success) return Parse(body.Groups["l"].Value);
        }

        Assert.Fail($"{what}: the predicate {method} is found with an 'is not (...)' list");
        return [];

        static HashSet<string> Parse(string list) =>
            [.. list.Split(" or ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split('.').Last().Trim())];
    }

    /// <summary>The first CodedException catch filter of <paramref name="relative"/> from <paramref name="startMarker"/> on (the R4 S7 locator).</summary>
    private static string SigningCatchFilter(string relative, string startMarker)
    {
        var code = Code(relative);
        var start = code.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{relative}: '{startMarker}' is found");
        var m = Regex.Match(code[start..], @"catch \(CodedException ex\) when \((?<f>[^\n]*?)\)\s*(\n|\{)");
        Assert.True(m.Success, $"{relative}: a CodedException catch filter follows '{startMarker}'");
        return m.Groups["f"].Value;
    }

    // Expected red (a8e11da8): ProcedureHeaders excludes {null, CredentialInvalid, Throttled, AlreadyApproved, RecordLocked}; PackRecordService
    // SignAsync excludes {null, CredentialInvalid, Throttled, RecordLocked}: AlreadyApproved differs.
    [Fact] // S6 OR22: the pack record signing and the procedure approval signing exclude the same codes from records.signature.refused, and both keep record_locked out
    public void S6_OR22_GivenBothSigningCatchFilters_WhenResolved_ThenSameExcludedCodes()
    {
        var sign = ExcludedCodes(SigningCatchFilter("Wrenchwell.Modules.Retention/PackRecordService.cs", "public async Task<PackSignatureView> SignAsync("), "PackRecordService.SignAsync");
        var proc = ExcludedCodes(SigningCatchFilter("Wrenchwell.Modules.Retention/ProcedureHeaders.cs", "class ProcedureHeaders"), "ProcedureHeaders approval");
        Assert.True(sign.SetEquals(proc), $"one exclusion list: SignAsync [{string.Join(", ", sign.Order())}] vs procedure [{string.Join(", ", proc.Order())}]");
        Assert.Contains("RecordLocked", sign);
    }
}
