using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 15 round R8 docs tests (Functional Spec Pack D R8 section 16; Addendum PD18, PD24, PD30, PD32; Developer forks F1613, F1615, F1665).
/// The pack documents docs/packs/regulated_records.md and docs/packs/food.md and the release record docs/release/Run15_ReleaseNotes.md:
/// D1. Wording (PD24): no banned word (the counsel-owned data file Food/banned-words.json united with the regulated records list
///     <see cref="Run15RoundR4Tests.Banned"/>), whole words, case-insensitive, no negation exception, over docs/packs/*.md and the release record.
/// D2. Structure: both pack documents carry exactly the same eight "## " headings, in order.
/// D3. Open questions: the F2 list in food.md has 15 entries (F2-Q1 to F2-Q15) and the F3 list in regulated_records.md has 17 (F3-Q1 to F3-Q17).
/// D4. No section number (11.x or 117.x) outside a citation line (a line starting "Citation:" or "Citations:").
/// D5. The owed human checks HC1 to HC12 are listed in both pack documents and in the release record.
/// Every check is one pure function with a planted control proving it can fail.
/// </summary>
public sealed class Run15DocsTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string PacksDir => Path.Combine(RepoRoot, "docs", "packs");

    private static string FoodDoc => Path.Combine(PacksDir, "food.md");

    private static string RegulatedDoc => Path.Combine(PacksDir, "regulated_records.md");

    private static string ReleaseNotes => Path.Combine(RepoRoot, "docs", "release", "Run15_ReleaseNotes.md");

    private static string BannedWordsFile => Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "Food", "banned-words.json");

    public static readonly string[] Headings =
    [
        "1. What the pack does and does not do",
        "2. Switching on and off",
        "3. Roles and permissions",
        "4. Record types, signing and addenda",
        "5. Settings",
        "6. Retention, export and packets",
        "7. Reports",
        "8. Known limits, deferred items and open questions",
    ];

    // ------------------------------------------------------------------------------------------- D1 wording

    /// <summary>The union of the counsel-owned Food list (data file) and the regulated records list (R4), distinct ignoring case.</summary>
    private static string[] BannedWords()
    {
        Assert.True(File.Exists(BannedWordsFile), $"PD24: the banned-words data file exists: {BannedWordsFile}");
        var o = (JsonNode.Parse(File.ReadAllText(BannedWordsFile)) as JsonObject)!;
        var food = o["words"]!.AsArray().Select(w => (string)w!).ToArray();
        return [.. food.Concat(Run15RoundR4Tests.Banned).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static IEnumerable<string> ScannedDocs()
    {
        Assert.True(Directory.Exists(PacksDir), $"docs/packs exists: {PacksDir}");
        foreach (var f in Directory.GetFiles(PacksDir, "*.md").OrderBy(f => f, StringComparer.Ordinal)) yield return f;
        yield return ReleaseNotes;
    }

    /// <summary>D1: the banned-word findings of one document (every line, citation lines included; no negation exception).</summary>
    public static List<string> WordingFindings(string where, string text, string[] words) =>
        [.. text.Split('\n').SelectMany((line, i) => Run15RoundR5Tests.BannedHits($"{where}:{i + 1}", line, words))];

    [Fact] // PD24 / F1615 / F1665: no banned word in docs/packs/*.md or the Run 15 release record
    public void D1_GivenPackDocsAndReleaseRecord_WhenWordingScanned_ThenNoBannedWord()
    {
        var words = BannedWords();
        var docs = ScannedDocs().ToList();
        Assert.Contains(FoodDoc, docs);
        Assert.Contains(RegulatedDoc, docs);
        var hits = new List<string>();
        foreach (var f in docs)
        {
            Assert.True(File.Exists(f), $"document exists: {f}");
            hits.AddRange(WordingFindings(Path.GetFileName(f), File.ReadAllText(f), words));
        }

        Assert.True(hits.Count == 0, "PD24: banned words found in the docs:\n" + string.Join("\n", hits));
    }

    [Fact] // D1 planted control: every word of both lists is found in any case, also inside a negation; a near word is not
    public void D1_PlantedControl_FindsEveryBannedWordAndNoNegationException()
    {
        var words = BannedWords();
        Assert.Contains(words, w => w.Equals("certified", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(words, w => w.Equals("meets Part 11", StringComparison.OrdinalIgnoreCase));
        foreach (var w in words)
        {
            Assert.NotEmpty(WordingFindings("planted", $"The plant is {w.ToUpperInvariant()} today.", words));
            Assert.NotEmpty(WordingFindings("planted", $"This product is not {w}.", words));
        }

        Assert.Empty(WordingFindings("planted", "The product records, calculates and reminds; the certification letter is the customer's.", words));
    }

    // ------------------------------------------------------------------------------------------- D2 structure

    /// <summary>D2: the findings of one document's "## " headings against the eight expected headings (exact text, exact order, nothing else).</summary>
    public static List<string> HeadingFindings(string where, string text)
    {
        var found = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("## ", StringComparison.Ordinal)).Select(l => l[3..].Trim()).ToList();
        var findings = new List<string>();
        if (!found.SequenceEqual(Headings, StringComparer.Ordinal))
            findings.Add($"{where}: headings [{string.Join(" | ", found)}] differ from the eight expected [{string.Join(" | ", Headings)}]");
        return findings;
    }

    [Fact] // spec 16: both pack documents carry the same eight headings
    public void D2_GivenPackDocs_ThenTheSameEightHeadingsInOrder()
    {
        var findings = new List<string>();
        foreach (var f in new[] { RegulatedDoc, FoodDoc })
        {
            Assert.True(File.Exists(f), $"pack document exists: {f}");
            findings.AddRange(HeadingFindings(Path.GetFileName(f), File.ReadAllText(f)));
        }

        Assert.True(findings.Count == 0, string.Join("\n", findings));
    }

    [Fact] // D2 planted control: a missing, a renamed, a reordered or an extra heading is found
    public void D2_PlantedControl_FindsMissingRenamedReorderedOrExtraHeading()
    {
        static string Doc(IEnumerable<string> hs) => "# Title\n\n" + string.Join("\n\ntext\n\n", hs.Select(h => "## " + h)) + "\n";
        Assert.Empty(HeadingFindings("planted", Doc(Headings)));
        Assert.NotEmpty(HeadingFindings("planted", Doc(Headings.Take(7))));
        Assert.NotEmpty(HeadingFindings("planted", Doc(Headings.Select(h => h == "5. Settings" ? "5. Configuration" : h))));
        Assert.NotEmpty(HeadingFindings("planted", Doc(Enumerable.Reverse(Headings))));
        Assert.NotEmpty(HeadingFindings("planted", Doc(Headings.Append("9. Extra"))));
    }

    // ------------------------------------------------------------------------------------------- D3 open questions

    /// <summary>D3: the question numbers of the table rows "| F2-Qn |" (or F3) of one document, in document order.</summary>
    public static List<int> QuestionNumbers(string text, string family) =>
        [.. Regex.Matches(text, $@"^\|\s*{Regex.Escape(family)}-Q(\d+)\s*\|", RegexOptions.Multiline).Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))];

    /// <summary>D3: the findings of one question list against Q1..Q<paramref name="count"/>, each exactly once, in order.</summary>
    public static List<string> QuestionFindings(string where, string text, string family, int count)
    {
        var numbers = QuestionNumbers(text, family);
        return numbers.SequenceEqual(Enumerable.Range(1, count))
            ? []
            : [$"{where}: {family} questions [{string.Join(",", numbers)}] are not Q1 to Q{count} once each in order ({numbers.Count} entries)"];
    }

    [Fact] // spec 16 / PD32: F2 Q1-Q15 in food.md and F3 Q1-Q17 in regulated_records.md (recorded, never asked)
    public void D3_GivenPackDocs_ThenF2Has15AndF3Has17Questions()
    {
        var food = File.ReadAllText(FoodDoc);
        var rr = File.ReadAllText(RegulatedDoc);
        var findings = QuestionFindings("food.md", food, "F2", 15).Concat(QuestionFindings("regulated_records.md", rr, "F3", 17)).ToList();
        Assert.True(findings.Count == 0, string.Join("\n", findings));
        Assert.Equal(15, QuestionNumbers(food, "F2").Count);
        Assert.Equal(17, QuestionNumbers(rr, "F3").Count);
    }

    [Fact] // D3 planted control: a short list, a duplicate and a gap are found
    public void D3_PlantedControl_FindsShortDuplicateOrGap()
    {
        static string List(IEnumerable<int> ns) => "| Id | Q |\n|---|---|\n" + string.Concat(ns.Select(n => $"| F2-Q{n} | question {n} |\n"));
        Assert.Empty(QuestionFindings("planted", List(Enumerable.Range(1, 15)), "F2", 15));
        Assert.NotEmpty(QuestionFindings("planted", List(Enumerable.Range(1, 14)), "F2", 15));
        Assert.NotEmpty(QuestionFindings("planted", List(Enumerable.Range(1, 15).Append(15)), "F2", 15));
        Assert.NotEmpty(QuestionFindings("planted", List(Enumerable.Range(1, 16).Where(n => n != 8)), "F2", 15));
        Assert.Empty(QuestionNumbers(List(Enumerable.Range(1, 15)), "F3"));
    }

    // ------------------------------------------------------------------------------------------- D4 section numbers

    private static readonly Regex SectionNumber = new(@"(?<![\w.$])(?:117|11)\.\d+", RegexOptions.CultureInvariant);

    private static readonly Regex CitationLine = new(@"^\s*(?:[-*]\s+)?Citations?:", RegexOptions.CultureInvariant);

    /// <summary>D4: the lines of one document that carry a section number and are not a citation line.</summary>
    public static List<string> SectionFindings(string where, string text) =>
        [.. text.Split('\n').Select((line, i) => (line, i)).Where(x => SectionNumber.IsMatch(x.line) && !CitationLine.IsMatch(x.line))
            .Select(x => $"{where}:{x.i + 1}: {x.line.Trim()}")];

    [Fact] // spec 16: no section number appears outside a citation line in the pack documents or the release record
    public void D4_GivenPackDocsAndReleaseRecord_ThenNoSectionNumberOutsideCitation()
    {
        var findings = new List<string>();
        foreach (var f in ScannedDocs()) findings.AddRange(SectionFindings(Path.GetFileName(f), File.ReadAllText(f)));
        Assert.True(findings.Count == 0, "section numbers outside a citation line:\n" + string.Join("\n", findings));
    }

    [Fact] // D4 planted control: a section number in prose or a table is found; a citation line, a version and a date are not
    public void D4_PlantedControl_FindsSectionOutsideCitationOnly()
    {
        Assert.NotEmpty(SectionFindings("planted", "Records are kept as 117.315 says."));
        Assert.NotEmpty(SectionFindings("planted", "| policy_ack_block | true | 11.10(j) |"));
        Assert.NotEmpty(SectionFindings("planted", "See 21 CFR 11.50 for the statement."));
        Assert.Empty(SectionFindings("planted", "Citation: 21 CFR 117.315(a)(1) as retrieved 2026-10-30"));
        Assert.Empty(SectionFindings("planted", "- Citations: 21 CFR 11.10(j); 21 CFR 11.100"));
        Assert.Empty(SectionFindings("planted", "Content 1.0.5, release 0.2.0, written 2026-11-30, rows F2-Q11 and HC11."));
    }

    // ------------------------------------------------------------------------------------------- D5 owed human checks

    /// <summary>D5: the owed human check ids HC1..HC12 missing from the table rows "| HCn |" of one document.</summary>
    public static List<string> HumanCheckFindings(string where, string text)
    {
        var present = Regex.Matches(text, @"^\|\s*HC(\d+)\s*\|", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        return [.. Enumerable.Range(1, 12).Where(n => !present.Contains(n.ToString(System.Globalization.CultureInfo.InvariantCulture))).Select(n => $"{where}: HC{n} missing")];
    }

    [Fact] // spec 16: HC1 to HC12 are listed in both pack documents and in the release record
    public void D5_GivenPackDocsAndReleaseRecord_ThenOwedHumanChecksListed()
    {
        var findings = new[] { RegulatedDoc, FoodDoc, ReleaseNotes }.SelectMany(f => HumanCheckFindings(Path.GetFileName(f), File.ReadAllText(f))).ToList();
        Assert.True(findings.Count == 0, string.Join("\n", findings));
    }

    [Fact] // D5 planted control: a list without HC7 is found
    public void D5_PlantedControl_FindsMissingCheck()
    {
        var all = string.Concat(Enumerable.Range(1, 12).Select(n => $"| HC{n} | check | owner | default |\n"));
        Assert.Empty(HumanCheckFindings("planted", all));
        Assert.Equal(["planted: HC7 missing"], HumanCheckFindings("planted", all.Replace("| HC7 |", "| HCx |", StringComparison.Ordinal)));
    }
}
