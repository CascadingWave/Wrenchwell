using System.Globalization;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 16 review fix round 2 (orchestrator review R5 at a8e11da8: OR25 to OR33; fix-delta review at b74ea50c: OR34 to OR39), the structural cases in
/// ONE class (shard name Run16RoundFix2). Each case reads files on disk (comment-stripped C# where stated); nothing the fix adds is referenced by
/// symbol, so the project compiles before the fix. Red first against b74ea50c unless marked pin; each case states its expected red reason.
/// S1  OR33  docs/release/known-issues.md no longer lists F1717 as open: F1717 is not under "## Open issues", and any section or line that still
///           names F1717 says it is resolved and names FX16-33 (removing the entry altogether also passes).
/// S2  OR35/OR36  the displayed inv.stock_value definition (KpiComputeRegistry) names the average fallback (a FIFO part with no open cost layer is
///           valued at its average unit cost), the unpriced case (no valuation cost: left out) and the uncovered-stock limit (on hand beyond the open
///           layers is valued at the same unit cost), so the definition matches M292.
/// S3  OR35/OR36  the RW-PT-01 description (ReportCatalog) states the same three rules.
/// S4  OR37  every release-gate exception line in scripts/ops/vuln-exceptions.txt has an expiry on or after today (the S7 FX16-51 carry test checks
///           only that the expiry parses; once 2027-03-31 passes it would stay green). Test-only: Run16RoundR5Tests.S7 is not edited (disclosed: the
///           Developer may instead add the same assertion to S7, see the report). S4b proves the check bites with fixed dates.
/// Word pins (case-insensitive, loose on purpose; the wording is the Developer's): average fallback = "average" AND /no open (cost )?layers?/;
/// unpriced = /unpriced|no valuation cost|not priced|no priced/; uncovered = /(beyond|above|more than|exceed\w*|uncovered|not covered)/ AND
/// /(same|that|this) (valuation )?unit cost/.
/// </summary>
public sealed class Run16RoundFix2Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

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

    /// <summary>The contents of every C# string literal (regular or interpolated, not raw) in <paramref name="code"/>, joined by a space (concatenation-safe).</summary>
    private static string Literals(string code) =>
        string.Join(" ", Regex.Matches(code, "\\$?\"(?<s>(?:[^\"\\\\\\n]|\\\\.)*)\"").Select(m => m.Groups["s"].Value));

    private static readonly RegexOptions I = RegexOptions.IgnoreCase;

    private static void NamesTheThreeRules(string text, string what)
    {
        Assert.True(Regex.IsMatch(text, @"\baverage\b", I) && Regex.IsMatch(text, @"no open (cost )?layers?", I),
            $"{what}: names the average fallback (a FIFO part with no open cost layer is valued at its average unit cost): {text}");
        Assert.True(Regex.IsMatch(text, @"unpriced|no valuation cost|not priced|no priced", I),
            $"{what}: names the unpriced case (no valuation cost: left out): {text}");
        Assert.True(Regex.IsMatch(text, @"beyond|above|more than|exceed\w*|uncovered|not covered", I) && Regex.IsMatch(text, @"(same|that|this) (valuation )?unit cost", I),
            $"{what}: names the uncovered-stock limit (on hand beyond the open layers is valued at the same unit cost): {text}");
    }

    // ============================================================================ S1 OR33

    // Expected red (b74ea50c): the section "## Run 15 K follow-on (F1717)" still states the defect ("reads shutdown prompts inside the open
    // transaction without a savepoint ... a failing read aborts the start") with no "resolved" and no FX16-33.
    [Fact] // S1 OR33: F1717 is not listed open in known-issues.md: not under "## Open issues"; any section naming F1717 says resolved and names FX16-33
    public void S1_OR33_GivenKnownIssues_WhenRead_ThenF1717NotOpen()
    {
        var lines = ReadOrFail(Path.Combine(RepoRoot, "docs", "release", "known-issues.md")).Replace("\r\n", "\n").Split('\n');
        static string Section(string[] lines, int start)
        {
            var end = Array.FindIndex(lines, start + 1, l => Regex.IsMatch(l, @"^##? "));
            return string.Join("\n", lines[start..(end < 0 ? lines.Length : end)]);
        }

        var open = Array.FindIndex(lines, l => Regex.IsMatch(l, @"^## Open issues", RegexOptions.IgnoreCase));
        if (open >= 0) Assert.DoesNotContain("F1717", Section(lines, open), StringComparison.Ordinal);

        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains("F1717", StringComparison.Ordinal)) continue;
            var head = Array.FindLastIndex(lines, i, l => Regex.IsMatch(l, @"^##? "));
            var section = head >= 0 ? Section(lines, head) : lines[i];
            Assert.True(Regex.IsMatch(section, @"\bresolved\b", I) && section.Contains("FX16-33", StringComparison.Ordinal),
                $"known-issues.md line {i + 1} names F1717: its section must say resolved and name FX16-33 (or the entry is removed): {section}");
        }
    }

    // ============================================================================ S2, S3 OR35 / OR36

    // Expected red (b74ea50c): the text names the average method and FIFO "open cost layers divided by their open quantity" only: no average fallback
    // for a FIFO part with no open layer, and no limit for on hand beyond the open layers ("Parts with no cost are left out and counted" is the only
    // unpriced wording, which does not match the unpriced pin).
    [Fact] // S2 OR35/OR36: the inv.stock_value definition names the average fallback, the unpriced case and the uncovered-stock limit
    public void S2_OR35_GivenStockValueKpiDefinition_WhenRead_ThenNamesFallbackUnpricedAndUncovered()
    {
        var kpi = Literals(Between(Code("Wrenchwell.Modules.Reporting/KpiComputeRegistry.cs"), "F(\"inv.stock_value\"", "F(\"inv.turns\""));
        NamesTheThreeRules(kpi, "inv.stock_value definition");
    }

    // Expected red (b74ea50c): the description says "under FIFO the open cost layers' value per open unit" only (no fallback, no unpriced, no limit).
    [Fact] // S3 OR35/OR36: the RW-PT-01 description names the average fallback, the unpriced case and the uncovered-stock limit
    public void S3_OR35_GivenStockReportDescription_WhenRead_ThenNamesFallbackUnpricedAndUncovered()
    {
        var report = Literals(Between(Code("Wrenchwell.Modules.Reporting/ReportCatalog.cs"), "E(\"RW-PT-01\"", "E(\"RW-PT-02\""));
        NamesTheThreeRules(report, "RW-PT-01 description");
    }

    // ============================================================================ S4 OR37

    /// <summary>The 4-field exception lines (package | owner | reason | expiry) whose expiry is before <paramref name="today"/> or does not parse.</summary>
    private static List<string> Expired(IEnumerable<string> lines, DateOnly today) =>
        [.. lines.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('|').Select(x => x.Trim()).ToArray())
            .Where(f => f.Length == 4)
            .Where(f => !DateOnly.TryParseExact(f[3], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) || d < today)
            .Select(f => $"{f[0]} (expiry {f[3]})")];

    // Not red at b74ea50c (the two exceptions expire 2027-03-31, after today 2026-12-05): this is the missing assertion OR37 asks for (a test-only
    // change); it turns red on 2027-04-01 if the carried FX16-51 lines are still there. It reads the real UTC date on purpose (an expiry check).
    [Fact] // S4 OR37: every exception line of scripts/ops/vuln-exceptions.txt has an expiry on or after today (an expired exception fails)
    public void S4_OR37_GivenVulnExceptions_WhenRead_ThenNoneExpired()
    {
        var lines = ReadOrFail(Path.Combine(RepoRoot, "scripts", "ops", "vuln-exceptions.txt")).Split('\n');
        var expired = Expired(lines, DateOnly.FromDateTime(DateTime.UtcNow));
        Assert.True(expired.Count == 0, "expired release-gate exceptions (renew with a reason or fix the dependency): " + string.Join(", ", expired));
    }

    // Pin (fixed dates): the expiry check bites: a line expiring 2027-03-31 is expired on 2027-04-01 and not on 2027-03-31; a bad date is expired.
    [Fact] // S4b OR37 (pin): the check with fixed dates on synthetic lines
    public void S4b_OR37_GivenFixedDates_WhenChecked_ThenExpiredLinesFound()
    {
        string[] lines =
        [
            "# comment | a | b | 2000-01-01",
            "cross-spawn | orchestrator | mobile build tooling (FX16-51 carried) | 2027-03-31",
            "ws | orchestrator | dev server (FX16-51 carried) | 2027-03-31",
        ];
        Assert.Empty(Expired(lines, new DateOnly(2027, 3, 31)));
        Assert.Equal(new[] { "cross-spawn (expiry 2027-03-31)", "ws (expiry 2027-03-31)" }, Expired(lines, new DateOnly(2027, 4, 1)));
        Assert.Equal(new[] { "x (expiry 31/03/2027)" }, Expired(["x | o | r | 31/03/2027"], new DateOnly(2026, 12, 5)));
    }
}
