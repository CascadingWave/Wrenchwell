using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 round R4, REL-R7-5 (qa15): the release notes docs/release/ReleaseNotes_1.0_core.md account for every Closed or
/// Resolved requirement entry (appendix), name a run or release for every deferred row, keep internal ids and table names
/// out of the body, keep sentences short, state Known limits equal to the seeded rule data, and are linked from the release
/// runbook and the README. Text checks only; each check is one pure function with a negative control.
/// </summary>
public sealed class Run7RoundR4ReleaseNotesTests(ITestOutputHelper output)
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string NotesPath => Path.Combine(RepoRoot, "docs", "release", "ReleaseNotes_1.0_core.md");

    private static string EntriesDir => Path.Combine(RepoRoot, "docs", "requirements", "entries");

    private static string SeedPath => Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Data", "Seed", "system-seed.json");

    private static string[] NotesLines() => File.ReadAllLines(NotesPath);

    // Run 13b R4 (QA-R4, disclosed amendment): the real entry ids FX13b-n carry a lower-case letter, so the id pattern accepts lower-case letters
    // after the first character; the QA-R4-FIXTURE controls are unchanged
    private static readonly Regex EntryId = new(@"^[A-Z][A-Za-z0-9]*(-[A-Za-z0-9]+)+$", RegexOptions.CultureInvariant);

    /// <summary>Lines from the "## heading" line (exclusive) to the next "## " line, or to <paramref name="stopAt"/> when given.</summary>
    private static List<string> Section(string[] lines, string headingPrefix, string? stopAt = null)
    {
        var start = Array.FindIndex(lines, l => l.StartsWith("## " + headingPrefix, StringComparison.Ordinal));
        if (start < 0) return [];
        var list = new List<string>();
        for (var i = start + 1; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("## ", StringComparison.Ordinal)) break;
            if (stopAt is not null && lines[i].StartsWith(stopAt, StringComparison.Ordinal)) break;
            list.Add(lines[i]);
        }

        return list;
    }

    private static string[] Cells(string line) => [.. line.Trim().Trim('|').Split('|').Select(c => c.Trim())];

    private static bool IsDataRow(string line) => line.TrimStart().StartsWith('|') && !Regex.IsMatch(line, @"^\s*\|[\s|:-]+\|\s*$");

    // ============================================================================ AC1 (entries accounted for)

    public static List<(string Id, string Status)> Entries()
    {
        var list = new List<(string, string)>();
        foreach (var f in Directory.GetFiles(EntriesDir, "*.md").Order(StringComparer.Ordinal))
        {
            var head = File.ReadLines(f).Take(40).ToList();
            var id = head.Select(l => Regex.Match(l, @"^id:\s*""?([^""\s]+)""?\s*$")).FirstOrDefault(m => m.Success)?.Groups[1].Value;
            var status = head.Select(l => Regex.Match(l, @"^status:\s*""?([A-Za-z]+)")).FirstOrDefault(m => m.Success)?.Groups[1].Value;
            if (id is not null && status is not null) list.Add((id, status));
        }

        return list;
    }

    /// <summary>The (id, outcome) rows of the appendix table, stopping at "### Entries not counted above".</summary>
    public static Dictionary<string, string> AppendixRows(string[] lines)
    {
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var l in Section(lines, "Appendix", "### Entries not counted").Where(IsDataRow))
        {
            var c = Cells(l);
            if (c.Length >= 3 && EntryId.IsMatch(c[0])) rows[c[0]] = c[2];
        }

        return rows;
    }

    /// <summary>Entries with status Closed or Resolved whose id is missing from the appendix.</summary>
    public static List<string> MissingFromAppendix(IEnumerable<(string Id, string Status)> entries, IReadOnlyDictionary<string, string> appendix) =>
        [.. entries.Where(e => e.Status is "Closed" or "Resolved" && !appendix.ContainsKey(e.Id)).Select(e => $"{e.Id} ({e.Status}) is not in the appendix table")];

    [Fact] // REL-R7-5-AC1: every Closed or Resolved entry appears in the appendix (control: a fixture entry absent from the notes is reported)
    public void REL_R7_5_AC1_GivenClosedOrResolvedEntries_WhenNotesRead_ThenEachInAppendix()
    {
        var entries = Entries();
        var appendix = AppendixRows(NotesLines());
        Assert.Contains(MissingFromAppendix([("QA-R4-FIXTURE-1", "Closed")], appendix), p => p.StartsWith("QA-R4-FIXTURE-1 ", StringComparison.Ordinal));
        Assert.Empty(MissingFromAppendix([("QA-R4-FIXTURE-2", "Open")], appendix));

        var missing = MissingFromAppendix(entries, appendix);
        output.WriteLine($"REL-R7-5-AC1 entries={entries.Count} closed_or_resolved={entries.Count(e => e.Status is "Closed" or "Resolved")} appendix_rows={appendix.Count} missing={missing.Count}");
        foreach (var m in missing) output.WriteLine("REL-R7-5-AC1 " + m);
        Assert.True(entries.Count > 250, $"found {entries.Count} entries; expected the requirement folder");
        Assert.True(missing.Count == 0, string.Join("\n", missing));
    }

    // ============================================================================ AC2 (deferred rows name a run)

    private static readonly Regex NamedRun = new(@"\bRun \d+\b|\b[Rr]elease \d+(\.\d+)?\b", RegexOptions.CultureInvariant);

    /// <summary>Deferred rows without a reason, without a named run or release in the last column, or saying "later".</summary>
    public static List<string> DeferredProblems(IEnumerable<string> deferredSection)
    {
        var problems = new List<string>();
        foreach (var l in deferredSection.Where(IsDataRow))
        {
            var c = Cells(l);
            if (c.Length < 3 || c[0] == "What") continue; // header rows
            var what = c[0].Length > 70 ? c[0][..70] + "..." : c[0];
            if (string.IsNullOrWhiteSpace(c[1])) problems.Add($"no reason: {what}");
            if (!NamedRun.IsMatch(c[^1])) problems.Add($"no named run or release: {what} -> '{c[^1]}'");
            if (Regex.IsMatch(l, @"\blater\b", RegexOptions.IgnoreCase)) problems.Add($"says 'later': {what}");
        }

        return problems;
    }

    public static readonly string[] Run6PartialIds =
        ["PLT-30", "PLT-31", "PLT-32", "PLT-54", "RPT-03", "RPT-04", "RPT-14", "RPT-15", "RPT-17", "RPT-18", "RPT-21", "RPT-23", "RPT-24"];

    [Fact] // REL-R7-5-AC2: every deferred row has a reason and a named run or release, none says "later" (control: fixture rows are reported)
    public void REL_R7_5_AC2_GivenDeferredSection_WhenRead_ThenEveryRowNamesARunAndAReason()
    {
        var control = DeferredProblems(["| What | Why | Who takes it |", "|---|---|---|", "| Fixture item | | We will do it later |", "| Fine item | A reason | Run 9 |"]);
        Assert.Equal(3, control.Count);
        Assert.Contains(control, p => p.StartsWith("no reason: Fixture item", StringComparison.Ordinal));
        Assert.Contains(control, p => p.StartsWith("no named run or release: Fixture item", StringComparison.Ordinal));
        Assert.Contains(control, p => p.StartsWith("says 'later': Fixture item", StringComparison.Ordinal));

        var section = Section(NotesLines(), "Part 2. Deferred");
        Assert.NotEmpty(section);
        var rows = section.Where(IsDataRow).Count(l => Cells(l) is { Length: >= 3 } c && c[0] != "What");
        var problems = DeferredProblems(section);
        output.WriteLine($"REL-R7-5-AC2 deferred rows={rows} problems={problems.Count}");
        foreach (var p in problems) output.WriteLine("REL-R7-5-AC2 " + p);
        Assert.True(problems.Count == 0, $"{problems.Count} deferred row problem(s):\n" + string.Join("\n", problems));
    }

    [Fact] // REL-R7-5-AC2: each Run 6 Gate 5 PARTIAL item appears in the notes with its Run 7 outcome
    public void REL_R7_5_AC2_GivenRun6PartialItems_WhenNotesRead_ThenEachAppearsWithOutcome()
    {
        var appendix = AppendixRows(NotesLines());
        var missing = Run6PartialIds.Where(id => !appendix.TryGetValue(id, out var outcome) || string.IsNullOrWhiteSpace(outcome)).ToList();
        foreach (var id in Run6PartialIds) output.WriteLine($"REL-R7-5-AC2 {id}: {(appendix.TryGetValue(id, out var o) ? o : "absent")}");
        Assert.True(missing.Count == 0, "absent from the appendix (or no outcome): " + string.Join(", ", missing));
    }

    // ============================================================================ AC4 (plain language and Known limits)

    private static List<string> Body(string[] lines)
    {
        var end = Array.FindIndex(lines, l => l.StartsWith("## Appendix", StringComparison.Ordinal));
        return [.. lines.Take(end < 0 ? lines.Length : end)];
    }

    /// <summary>Internal requirement ids in the body (public identifiers such as CVE numbers are not internal ids).</summary>
    public static List<string> InternalIds(IEnumerable<string> body) =>
        // Run 13b R4 (QA-R4, disclosed amendment): the second alternative catches ids of the FX13b-n shape (letters, digits, a lower-case letter,
        // a dash), which the first pattern missed
        [.. body.SelectMany((l, i) => Regex.Matches(l, @"\b(?!CVE-)(?:[A-Z]{2,4}-R?\d[A-Za-z0-9-]*|[A-Z]{2,4}\d+[a-z]+-\d[A-Za-z0-9-]*)").Select(m => $"line {i + 1}: {m.Value}"))];

    private static HashSet<string> SchemaTables()
    {
        var sql = string.Join("\n", Directory.GetFiles(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Data", "Migrations", "Sql"), "*.sql").Select(File.ReadAllText));
        return [.. Regex.Matches(sql, @"CREATE TABLE (?:IF NOT EXISTS )?([a-z_]+\.[a-z_0-9]+)", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value.ToLowerInvariant())];
    }

    public static List<string> TableNames(IEnumerable<string> body, ISet<string> tables) =>
        [.. body.SelectMany((l, i) => Regex.Matches(l, @"\b[a-z_]+\.[a-z_0-9]+\b").Where(m => tables.Contains(m.Value)).Select(m => $"line {i + 1}: {m.Value}"))];

    /// <summary>(sentences, words) of the body prose and table cells; headings, separators and code fences are left out.</summary>
    public static (int Sentences, int Words) SentenceStats(IEnumerable<string> body)
    {
        var segments = new List<string>();
        foreach (var raw in body)
        {
            var l = raw.Trim();
            if (l.Length == 0 || l.StartsWith('#') || l.StartsWith("```", StringComparison.Ordinal) || l == "---") continue;
            if (l.StartsWith('|'))
            {
                if (!IsDataRow(l)) continue;
                segments.AddRange(Cells(l));
            }
            else
            {
                segments.Add(Regex.Replace(l, @"^(-|\d+\.)\s+", string.Empty));
            }
        }

        var sentences = 0;
        var words = 0;
        foreach (var s in segments.Select(s => s.Replace("**", string.Empty, StringComparison.Ordinal).Replace("`", string.Empty, StringComparison.Ordinal)))
        {
            foreach (var sentence in Regex.Split(s, @"(?<=[.!?])\s+"))
            {
                var w = sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                if (w == 0) continue;
                sentences++;
                words += w;
            }
        }

        return (sentences, words);
    }

    [Fact] // REL-R7-5-AC4: no internal ids and no table names above the appendix; average sentence under 30 words (controls: fixtures are caught)
    public void REL_R7_5_AC4_GivenNotesBody_WhenRead_ThenPlainLanguage()
    {
        var tables = SchemaTables();
        Assert.Single(InternalIds(["Built under CO-R7-15 and fixed CVE-2026-118747."]));
        Assert.Equal(2, InternalIds(["HCF-07 and FX13b-1 are internal ids."]).Count); // Run 13b R4 control: both id shapes are caught
        Assert.Single(TableNames(["The rows sit in app.work_order, set in reporting.export."], tables));
        var (cs, cw) = SentenceStats(["One two three. Four five six seven.", "| a b | c |"]);
        Assert.Equal((4, 10), (cs, cw));

        var body = Body(NotesLines());
        var ids = InternalIds(body);
        var tableNames = TableNames(body, tables);
        var (sentences, words) = SentenceStats(body);
        var average = sentences == 0 ? 0 : (double)words / sentences;
        output.WriteLine($"REL-R7-5-AC4 body lines={body.Count} sentences={sentences} words={words} average={average.ToString("0.0", CultureInfo.InvariantCulture)} internal_ids={ids.Count} table_names={tableNames.Count}");
        foreach (var x in ids.Concat(tableNames)) output.WriteLine("REL-R7-5-AC4 " + x);

        Assert.True(ids.Count == 0, "internal ids in the body: " + string.Join("; ", ids));
        Assert.True(tableNames.Count == 0, "table names in the body: " + string.Join("; ", tableNames));
        Assert.True(average < 30, $"average sentence length {average:0.0} words (must be under 30)");
    }

    /// <summary>The seeded number of (rule set, key), from the given version or the highest version of the set.</summary>
    public static decimal? SeedNumber(JsonElement root, string ruleSet, int? version, string key)
    {
        var sets = root.GetProperty("rule_sets").EnumerateArray().Where(s => s.GetProperty("name").GetString() == ruleSet).ToList();
        if (sets.Count == 0) return null;
        var set = version is { } v ? sets.FirstOrDefault(s => s.GetProperty("version").GetInt32() == v) : sets.OrderBy(s => s.GetProperty("version").GetInt32()).Last();
        if (set.ValueKind != JsonValueKind.Object) return null;
        var value = set.GetProperty("values").EnumerateArray().FirstOrDefault(x => x.GetProperty("key").GetString() == key);
        return value.ValueKind == JsonValueKind.Object && value.TryGetProperty("number", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetDecimal() : null;
    }

    private static List<decimal> Numbers(string text) =>
        [.. Regex.Matches(text, @"\d{1,3}(?: \d{3})+(?!\d)|\d+(?:\.\d+)?").Select(m => decimal.Parse(m.Value.Replace(" ", string.Empty, StringComparison.Ordinal), CultureInfo.InvariantCulture))];

    /// <summary>Known limits rows whose stated number differs from the seed, or whose rule set or key is not in the seed.</summary>
    public static List<string> KnownLimitProblems(IEnumerable<string> section, JsonElement seedRoot, out int compared, out int skipped)
    {
        var problems = new List<string>();
        compared = 0;
        skipped = 0;
        foreach (var l in section.Where(IsDataRow))
        {
            var c = Cells(l);
            if (c.Length < 3 || c[0] == "Limit") continue;
            var where = Regex.Match(c[2], @"^(?<set>[a-z_.]+)(?:\s*\(version (?<ver>\d+)\))?,\s*(?<keys>.+)$");
            if (!where.Success)
            {
                problems.Add($"'{c[0]}': where-set '{c[2]}' is not 'rule set, key'");
                continue;
            }

            var set = where.Groups["set"].Value;
            int? ver = where.Groups["ver"].Success ? int.Parse(where.Groups["ver"].Value, CultureInfo.InvariantCulture) : null;
            var keys = where.Groups["keys"].Value.Split(" and ", StringSplitOptions.TrimEntries);
            var stated = Numbers(c[1]);
            if (stated.Count == 0)
            {
                skipped++; // a non-numeric value (a list of file types): stated as text, not compared
                continue;
            }

            for (var k = 0; k < keys.Length; k++)
            {
                var seeded = SeedNumber(seedRoot, set, ver, keys[k]);
                if (seeded is null)
                {
                    problems.Add($"'{c[0]}': {set}{(ver is null ? string.Empty : $" v{ver}")} {keys[k]} has no number in the seed");
                    continue;
                }

                compared++;
                var ok = k == 0 ? stated[0] == seeded : Numbers(c[0] + " " + c[1]).Contains(seeded.Value);
                if (!ok) problems.Add($"'{c[0]}': the notes state {(k == 0 ? stated[0] : string.Join("/", Numbers(c[0] + " " + c[1])))} but the seed has {set} {keys[k]} = {seeded}");
            }
        }

        return problems;
    }

    [Fact] // REL-R7-5-AC4: the numbers in Known limits equal the seeded rule data (control: a fixture row with a wrong number is reported)
    public void REL_R7_5_AC4_GivenKnownLimits_WhenComparedWithSeed_ThenEqual()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(SeedPath));
        var root = doc.RootElement;
        var control = KnownLimitProblems(["| Limit | Value | Where |", "|---|---|---|", "| Report rows | 123 | reporting.query, max_rows |", "| Report rows | 2000 | reporting.query, max_rows |"], root, out _, out _);
        Assert.Single(control);
        Assert.Contains("seed has reporting.query max_rows = 2000", control[0], StringComparison.Ordinal);

        var section = Section(NotesLines(), "Known limits");
        Assert.NotEmpty(section);
        var problems = KnownLimitProblems(section, root, out var compared, out var skipped);
        output.WriteLine($"REL-R7-5-AC4 known limits compared={compared} non-numeric skipped={skipped} problems={problems.Count}");
        foreach (var p in problems) output.WriteLine("REL-R7-5-AC4 " + p);
        Assert.True(compared >= 20, $"compared {compared} known-limit numbers; expected the Known limits table");
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    // ============================================================================ AC5 (docs wiring)

    [Fact] // REL-R7-5-AC5: the release runbook and the README link to the notes; the notes name the narrated walkthrough as an owed check
    public void REL_R7_5_AC5_GivenRunbookAndReadme_WhenRead_ThenBothLinkTheNotesAndWalkthroughIsOwed()
    {
        var link = new Regex(@"\]\([^)]*ReleaseNotes_1\.0_core\.md\)", RegexOptions.CultureInvariant);
        Assert.False(link.IsMatch("see ReleaseNotes_1.0_core.md"), "control: a bare file name is not a link");
        var runbook = File.ReadAllText(Path.Combine(RepoRoot, "docs", "runbooks", "release.md"));
        var readme = File.ReadAllText(Path.Combine(RepoRoot, "README.md"));
        Assert.True(link.IsMatch(runbook), "docs/runbooks/release.md links to docs/release/ReleaseNotes_1.0_core.md");
        Assert.True(link.IsMatch(readme), "README.md links to docs/release/ReleaseNotes_1.0_core.md");

        var owed = Section(NotesLines(), "Part 3. Owed human checks").Where(IsDataRow).ToList();
        Assert.Contains(owed, l => Regex.IsMatch(l, @"narrated", RegexOptions.IgnoreCase) && Regex.IsMatch(l, @"walkthrough", RegexOptions.IgnoreCase) && Cells(l) is { Length: >= 2 } c && c[^1].Length > 0);
    }
}
