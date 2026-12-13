using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 16 R5 (Tier 2 follow-ons FX16-31 to FX16-52; spec FunctionalSpec_Wrenchwell_Run16_R5_Tier2FollowOns_v1 section 9), the structural cases of
/// the round in ONE class (run.ps1 shard check: Run16RoundR5). Each case reads files on disk (content, scripts, docs, the mobile lockfile); no
/// member of the round is referenced by symbol, so the project compiles before the round exists. Red first unless marked "pin".
/// S1  FX16-32 regulated_records content 1.0.5 (SA-R16-28: one file per pack, bumped in place; 1.0.4 stays untouched in installed databases):
///     the 8 report definitions carry definition_version "1" and a formula_text (1 to 1000 characters) naming what it counts, no verdict word
///     and no regulation text; nothing else in the content changed (array item counts, top-level keys, definition keys).
/// S2  FX16-34 db-reset.ps1: the first Invoke-Tool is bootstrap --create-database, recreate-database follows; refusals kept (pin).
/// S3  FX16-42/43 catalog: identity.qualification.warning_at_grant names team grants, team joins and invitations.
/// S4  FX16-48 (F1813: the release record rows stay untouched, 57 rows incl. grouped FDA rows; the gate expands grouped ids): the expanded
///     change list is the 52 REC ids and the 45 built FDA ids, each with an entry file (pin); Run15_ReleaseNotes.md no longer says "to be added"
///     and states 97 (red).
/// S5  FX16-49 the RS range sentence of Run15_ReleaseNotes.md ends at the highest register row marked RS (SA-R16-31: F1735), from the register.
/// S6  FX16-50 the narrated demo header no longer names run13-r1 to run13-r4 (support-demo.ts and the foundation-demo.spec.ts header).
/// S7  FX16-51 the mobile lockfile carries cross-spawn &gt;= 7.1.0, ws 7.x &gt;= 7.5.14 and 8.x &gt;= 8.23.0, node-forge &gt;= 1.4.4, terser
///     &gt;= 5.51.3; package.json is byte for byte unchanged (SHA-256 pin) with no overrides (pin).
/// S8  FX16-52 known-issues.md has the mobile dependency section with the families, the fixed majors, the reason and the revisit trigger.
/// Abort path (FX16-51-AC4, RS-R5-7): if the lockfile change is aborted, S7's lockfile case is the one expected red; the Developer records it
/// carried (known-defect marker citing FX16-51) and S8 then lists all 24 advisories with the exception line.
/// </summary>
public sealed class Run16RoundR5Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string ReadOrFail(string path)
    {
        Assert.True(File.Exists(path), $"{Path.GetFileName(path)} exists ({path})");
        return File.ReadAllText(path);
    }

    private static JsonObject RrRoot() =>
        (JsonNode.Parse(ReadOrFail(Path.Combine(Src, "Wrenchwell.Packs.Content", "regulated_records", "regulated_records.pack.json"))) as JsonObject)!;

    private static JsonObject RrContent() => (RrRoot()["content"] as JsonObject)!;

    private static JsonObject[] Objs(JsonNode? n) => n is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static string? Str(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    // ============================================================================ S1 FX16-32

    /// <summary>The 8 report codes and a word (lower case) the formula text must contain so it names what its row source counts.</summary>
    public static readonly (string Code, string Source, string[] Names)[] Reports =
    [
        ("regulated_records.signatures_by_signer", "pack_signatures", ["signature"]),
        ("regulated_records.awaiting_signature", "pack_awaiting_signature", ["signature"]),
        ("regulated_records.signers", "pack_signers", ["signer"]),
        ("regulated_records.failed_signings", "pack_failed_signings", ["signing"]),
        ("regulated_records.credential_events", "pack_credential_events", ["credential"]),
        ("regulated_records.access_reviews", "pack_access_reviews", ["access review"]),
        ("regulated_records.verification_runs", "pack_verification_runs", ["verification run"]),
        ("regulated_records.inspection_copies", "pack_inspection_copies", ["cop", "export"]),
    ];

    /// <summary>Verdict words and regulation text a formula text never carries (product rule: counts and facts, never a compliance claim).</summary>
    private static readonly Regex Verdict = new(
        @"\b(compliant|compliance|non-?compliant|violation|violates|certified|certifies|meets|audit[- ]ready|passes|passed|pass)\b|\bCFR\b|§|\bPart\s+11\b|\b11\.\d+",
        RegexOptions.IgnoreCase);

    [Fact] // FX16-32-AC1 / AC3 / RS-R5-9 (red first: 1.0.4 today): the shipped content is 1.0.5, effective after 1.0.4's 2026-11-29 (the build date, spec 11.6), released on or before its effective date
    public void S1_FX16_32_GivenContent_WhenRead_ThenVersion105AfterThe104Date()
    {
        var c = RrContent();
        Assert.Equal("1.0.5", Str(c, "version"));
        var from = DateOnly.Parse(Str(c, "effectiveFrom")!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(from > new DateOnly(2026, 11, 29), $"1.0.5 is effective after 1.0.4's 2026-11-29: {from:yyyy-MM-dd}");
        Assert.True(from <= new DateOnly(2027, 1, 1), $"1.0.5 is in force for the 2027 test worlds (R15c 2027-01-18): {from:yyyy-MM-dd}");
        var released = DateOnly.Parse(Str(c, "releasedOn")!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(released <= from, "released on or before the effective date");
    }

    [Fact] // FX16-32-AC1 (red first): each of the 8 definitions carries definition_version "1" (text) and a formula_text of 1 to 1000 characters; codes and sources unchanged
    public void S1_FX16_32_GivenReportDefinitions_WhenRead_ThenVersionAndFormula()
    {
        var defs = Objs(RrContent()["report_definitions"]);
        Assert.Equal(8, defs.Length);
        foreach (var (code, source, _) in Reports)
        {
            var d = defs.SingleOrDefault(x => Str(x, "code") == code);
            Assert.True(d is not null, code + " is defined");
            Assert.Equal(source, Str(d, "source"));
            Assert.True(d!["definition_version"] is JsonValue v && v.TryGetValue<string>(out var s) && s == "1", $"{code} definition_version is the text \"1\": {d["definition_version"]?.ToJsonString()}");
            var f = Str(d, "formula_text");
            Assert.False(string.IsNullOrWhiteSpace(f), code + " formula_text");
            Assert.InRange(f!.Length, 1, 1000);
            Assert.Equal(f, f.Trim());
        }
    }

    [Fact] // FX16-32-AC2 (red first): no formula text carries a verdict word or regulation text, and each names what its row source counts
    public void S1_FX16_32_GivenFormulaTexts_WhenScanned_ThenNoVerdictAndNamesTheSource()
    {
        var defs = Objs(RrContent()["report_definitions"]);
        foreach (var (code, _, names) in Reports)
        {
            var f = Str(defs.SingleOrDefault(x => Str(x, "code") == code), "formula_text") ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(f), code + " formula_text");
            var hit = Verdict.Match(f);
            Assert.False(hit.Success, $"{code}: verdict or regulation text '{hit.Value}' in: {f}");
            Assert.True(names.Any(n => f.Contains(n, StringComparison.OrdinalIgnoreCase)), $"{code}: the formula names what it counts ({string.Join(" or ", names)}): {f}");
        }

        // control: the scan finds planted text
        Assert.Matches(Verdict, "Counts signatures; the site is compliant");
        Assert.Matches(Verdict, "Signatures under 21 CFR 11.50");
        Assert.DoesNotMatch(Verdict, "Every refused or failed signing attempt in the window, by person and code (passwords never shown).");
    }

    [Fact] // FX16-32 / RS-R5-9 (red first for the keys; pin for the rest): 1.0.5 changes only the report definitions' two keys and the version dates: the top-level keys, the item count of every list and the keys of each definition are as in 1.0.4
    public void S1_FX16_32_GivenContent_WhenInventoried_ThenNothingElseChanged()
    {
        var c = RrContent();
        var expectedCounts = new Dictionary<string, int>
        {
            ["notices"] = 3, ["signing_statements"] = 1, ["signature_level_suggestions"] = 3, ["signature_meanings"] = 5, ["identity_verification_methods"] = 2,
            ["config_lists"] = 1, ["pack_settings"] = 14, ["qualification_requirements"] = 1, ["role_templates"] = 2, ["record_types"] = 1, ["record_layouts"] = 1,
            ["signature_slot_rules"] = 1, ["visibility_rules"] = 1, ["report_definitions"] = 8, ["dashboard_tiles"] = 3,
        };
        foreach (var (key, count) in expectedCounts)
            Assert.True(c[key] is JsonArray a && a.Count == count, $"{key} keeps {count} items in 1.0.5: {(c[key] as JsonArray)?.Count}");
        Assert.Equal(expectedCounts.Count, c.Count(p => p.Value is JsonArray));
        Assert.Equal("21 CFR Part 11", Str(c, "citation"));
        Assert.Equal("unverified", Str(c, "contentStatus"));
        var allowed = new[] { "citation", "code", "definition_version", "family", "formula_text", "name", "source" };
        foreach (var d in Objs(c["report_definitions"]))
        {
            var keys = d.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();
            Assert.True(keys.SequenceEqual(allowed), $"{Str(d, "code")} keys: {string.Join(", ", keys)} (expected {string.Join(", ", allowed)}; rules_text is not added)");
        }

        Assert.Equal("regulated_records", Str(RrRoot()["pack"], "code"));
    }

    [Fact] // FX16-32-AC3 / SA-R16-28 (pin): one pack file per pack (the new version bumps the same file; no side file for 1.0.4 or 1.0.5)
    public void S1_FX16_32_GivenFolder_WhenListed_ThenOnePackFile()
    {
        var files = Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Packs.Content", "regulated_records"), "*.json");
        Assert.Equal("regulated_records.pack.json", Path.GetFileName(Assert.Single(files)));
    }

    // ============================================================================ S2 FX16-34

    private static string[] InvokeToolLines(string script) =>
        [.. script.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("Invoke-Tool @(", StringComparison.Ordinal))];

    [Fact] // FX16-34-AC1 (red first: plain bootstrap today): the first Invoke-Tool of db-reset.ps1 is bootstrap with --create-database, recreate-database follows it, then bootstrap, migrate and seed-dev in that order
    public void S2_FX16_34_GivenDbReset_WhenParsed_ThenFirstToolCreatesTheDatabase()
    {
        var calls = InvokeToolLines(ReadOrFail(Path.Combine(RepoRoot, "scripts", "dev", "db-reset.ps1")));
        Assert.True(calls.Length >= 5, "the reset calls the tool at least five times: " + string.Join(" | ", calls));
        Assert.Matches(new Regex(@"^Invoke-Tool @\(\s*'bootstrap'\s*,\s*'--create-database'\s*\)$"), calls[0]);
        Assert.StartsWith("Invoke-Tool @('recreate-database'", calls[1], StringComparison.Ordinal);
        Assert.Equal("Invoke-Tool @('bootstrap')", calls[2]);
        Assert.Equal("Invoke-Tool @('migrate')", calls[3]);
        Assert.StartsWith("Invoke-Tool @('seed-dev'", calls[4], StringComparison.Ordinal);
    }

    [Fact] // FX16-34-AC2 (pin): the name-mismatch throw and the port guard come before any tool call; Invoke-Tool forwards every array element (splat); the Tools program reads --create-database for bootstrap and recreate-database refuses names not starting wrenchwell_
    public void S2_FX16_34_GivenDbReset_WhenRead_ThenRefusalsKept()
    {
        var script = ReadOrFail(Path.Combine(RepoRoot, "scripts", "dev", "db-reset.ps1"));
        var mismatch = script.IndexOf("if ($Database -ne $ConfirmName) { throw", StringComparison.Ordinal);
        var port = script.IndexOf("throw \"Port $port is in use", StringComparison.Ordinal);
        var firstCall = script.IndexOf("\nInvoke-Tool @(", StringComparison.Ordinal);
        Assert.True(mismatch >= 0 && port > mismatch && firstCall > port, "mismatch throw, then the port guard, then the first tool call");
        Assert.Contains("-- @toolArgs", script, StringComparison.Ordinal);
        var tools = ReadOrFail(Path.Combine(Src, "Wrenchwell.Tools", "Program.cs"));
        Assert.Contains("BootstrapAsync(db, args.Contains(\"--create-database\"))", tools, StringComparison.Ordinal);
        Assert.Contains("StartsWith(\"wrenchwell_\", StringComparison.Ordinal)) throw", tools, StringComparison.Ordinal);
    }

    // ============================================================================ S3 FX16-42/43 catalog

    [Fact] // FX16-42/43 / spec section 6 (red first): the catalog row of identity.qualification.warning_at_grant names team role grants, team joins and invitations beside the direct grant
    public void S3_FX16_42_43_GivenCatalog_WhenRead_ThenWarningAtGrantNamesTeamsAndInvitations()
    {
        var row = ReadOrFail(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")).Split('\n')
            .SingleOrDefault(l => l.StartsWith("| `identity.qualification.warning_at_grant`", StringComparison.Ordinal));
        Assert.True(row is not null, "the catalog row exists");
        Assert.Contains("team", row!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("invit", row, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("advisory", row, StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ S4 FX16-48

    /// <summary>The release gate's id expansion (scripts/ops/lib/validation-package-check.mjs expandIds): "FDA-01..11", "FDA-13..18, 21" to single ids.</summary>
    public static IReadOnlyList<string> ExpandIds(string raw)
    {
        var s = raw.Trim();
        var m = Regex.Match(s, @"^([A-Z]{2,6})-(.+)$");
        if (!m.Success) return s.Length > 0 ? [s] : [];
        var output = new List<string>();
        foreach (var part in m.Groups[2].Value.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0))
        {
            var r = Regex.Match(part, @"^(\d{1,4})(?:\s*\.\.\s*(?:[A-Z]{2,6}-)?(\d{1,4}))?$");
            if (!r.Success) return [s];
            var width = r.Groups[1].Value.Length;
            var a = int.Parse(r.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var b = r.Groups[2].Success ? int.Parse(r.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : a;
            if (b < a || b - a > 500) return [s];
            for (var n = a; n <= b; n++) output.Add($"{m.Groups[1].Value}-{n.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(width, '0')}");
        }

        return output;
    }

    /// <summary>The 45 built Food rows of FX16-48 (entry text: FDA-01 to 11, 13 to 18, 21, 24 to 28, 31 to 36, 39 to 42, 46 to 57).</summary>
    public static readonly string[] BuiltFda = Enumerable.Range(1, 11).Concat(Enumerable.Range(13, 6)).Append(21).Concat(Enumerable.Range(24, 5))
        .Concat(Enumerable.Range(31, 6)).Concat(Enumerable.Range(39, 4)).Concat(Enumerable.Range(46, 12))
        .Select(n => "FDA-" + n.ToString("00", System.Globalization.CultureInfo.InvariantCulture)).ToArray();

    private static JsonObject ReleaseRecord() => (JsonNode.Parse(ReadOrFail(Path.Combine(Src, "Wrenchwell.Api", "release-record.json"))) as JsonObject)!;

    [Fact] // FX16-48-AC1 / F1813 (pin): release-record.json 0.2.0 keeps its 57 rows (52 REC, 4 grouped FDA rows, 1 fix row) untouched; expanded, the ids are unique and are exactly the 52 REC ids plus the 45 built FDA ids (97) beside the fix ids; every row has a summary and a risk
    public void S4_FX16_48_GivenReleaseRecord_WhenExpanded_Then97RowIds()
    {
        var record = ReleaseRecord();
        Assert.Equal("0.2.0", Str(record, "version"));
        var rows = Objs(record["change_list"]);
        Assert.Equal(57, rows.Length);
        Assert.All(rows, r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(Str(r, "summary")), Str(r, "id") + " summary");
            Assert.False(string.IsNullOrWhiteSpace(Str(r, "risk")), Str(r, "id") + " risk");
        });
        var ids = rows.SelectMany(r => ExpandIds(Str(r, "id") ?? string.Empty)).Where(i => i.StartsWith("REC-", StringComparison.Ordinal) || i.StartsWith("FDA-", StringComparison.Ordinal)).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(52, ids.Count(i => i.StartsWith("REC-", StringComparison.Ordinal)));
        var fda = ids.Where(i => i.StartsWith("FDA-", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(BuiltFda.Order(StringComparer.Ordinal).ToArray(), fda);
        Assert.Equal(97, ids.Count);
        Assert.Equal("REC-01", Str(rows[0], "id"));
        Assert.Equal("REC-57", Str(rows[51], "id"));
    }

    [Fact] // FX16-48-AC1 (pin): every expanded REC and FDA id of the change list has its entry file in docs/requirements/entries
    public void S4_FX16_48_GivenExpandedIds_WhenEntriesListed_ThenEachHasAnEntry()
    {
        var entries = Path.Combine(RepoRoot, "docs", "requirements", "entries");
        var missing = Objs(ReleaseRecord()["change_list"]).SelectMany(r => ExpandIds(Str(r, "id") ?? string.Empty))
            .Where(i => i.StartsWith("REC-", StringComparison.Ordinal) || i.StartsWith("FDA-", StringComparison.Ordinal))
            .Where(i => !File.Exists(Path.Combine(entries, i + ".md"))).ToList();
        Assert.True(missing.Count == 0, "ids without an entry file: " + string.Join(", ", missing));
    }

    [Fact] // FX16-48-AC2 (red first): Run15_ReleaseNotes.md no longer says the Food rows are "to be added" and states 97 rows in the machine-readable list
    public void S4_FX16_48_GivenReleaseNotes_WhenRead_ThenFoodRowsRecorded()
    {
        var notes = ReadOrFail(Path.Combine(RepoRoot, "docs", "release", "Run15_ReleaseNotes.md"));
        Assert.DoesNotContain("to be added", notes, StringComparison.OrdinalIgnoreCase);
        var line = notes.Split('\n').FirstOrDefault(l => l.Contains("machine-readable", StringComparison.OrdinalIgnoreCase) && l.Contains("release-record.json", StringComparison.Ordinal));
        Assert.True(line is not null, "the machine-readable change-list line of section 1 names release-record.json");
        Assert.Contains("97", line!, StringComparison.Ordinal);
        Assert.Contains("45", line, StringComparison.Ordinal);
    }

    // ============================================================================ S5 FX16-49

    /// <summary>The register rows (| F#### | ... |) whose last column is RS.</summary>
    private static int[] RsRows()
    {
        var register = ReadOrFail(Path.Combine(RepoRoot, "docs", "requirements", "run15-decision-register.md"));
        return [.. register.Split('\n').Select(l => l.Trim()).Where(l => Regex.IsMatch(l, @"^\|\s*F\d{4}\s*\|"))
            .Where(l => l.TrimEnd('|').Split('|').Last().Trim() == "RS")
            .Select(l => int.Parse(Regex.Match(l, @"F(\d{4})").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))];
    }

    [Fact] // FX16-49-AC1 (red first: "F1602 to F1704" today): the RS range sentence of section 5 runs from the lowest to the highest register row marked RS (SA-R16-31: F1735)
    public void S5_FX16_49_GivenRegister_WhenNotesRead_ThenRangeMatches()
    {
        var rs = RsRows();
        Assert.NotEmpty(rs);
        Assert.Equal(1602, rs.Min());
        Assert.Equal(1735, rs.Max()); // SA-R16-31: the highest RS row today
        var notes = ReadOrFail(Path.Combine(RepoRoot, "docs", "release", "Run15_ReleaseNotes.md"));
        var m = Regex.Matches(notes, @"F(\d{4}) to F(\d{4}) marked RS");
        Assert.True(m.Count == 1, "one RS range sentence: " + m.Count);
        Assert.Equal(rs.Min().ToString(System.Globalization.CultureInfo.InvariantCulture), m[0].Groups[1].Value);
        Assert.Equal(rs.Max().ToString(System.Globalization.CultureInfo.InvariantCulture), m[0].Groups[2].Value);
        Assert.DoesNotContain("F1602 to F1704", notes, StringComparison.Ordinal);
    }

    // ============================================================================ S6 FX16-50

    [Fact] // FX16-50-AC1 (red first): the narration.md header written by support-demo.ts and the comments at support-demo.ts:5 and foundation-demo.spec.ts:11 no longer name run13-r1 to run13-r4; the header still starts "Synthetic data only. Foundation steps first"
    public void S6_FX16_50_GivenDemoSupport_WhenRead_ThenHeaderNamesNoOldRounds()
    {
        var e2e = Path.Combine(RepoRoot, "frontend", "e2e");
        var support = ReadOrFail(Path.Combine(e2e, "support-demo.ts"));
        Assert.DoesNotContain("run13-r1 to run13-r4", support, StringComparison.Ordinal);
        var header = support.Split('\n').SingleOrDefault(l => l.Contains("writeFileSync(md,", StringComparison.Ordinal));
        Assert.True(header is not null, "the header write is found");
        Assert.Contains("Synthetic data only. Foundation steps first", header!, StringComparison.Ordinal);
        Assert.DoesNotContain("run13-r", header, StringComparison.Ordinal);
        var spec = ReadOrFail(Path.Combine(e2e, "foundation-demo.spec.ts")).Split('\n');
        var head = string.Join("\n", spec.TakeWhile(l => !l.StartsWith("const stamp", StringComparison.Ordinal)));
        Assert.DoesNotContain("run13-r1 to run13-r4", head, StringComparison.Ordinal);
    }

    // ============================================================================ S7 FX16-51

    private static JsonObject MobileLock() => (JsonNode.Parse(ReadOrFail(Path.Combine(RepoRoot, "mobile", "package-lock.json"))) as JsonObject)!;

    /// <summary>Every locked copy of <paramref name="name"/> (path, version).</summary>
    private static List<(string Path, Version Version)> Locked(JsonObject lockFile, string name) =>
        [.. (lockFile["packages"] as JsonObject)!.Where(p => p.Key == "node_modules/" + name || p.Key.EndsWith("/node_modules/" + name, StringComparison.Ordinal))
            .Select(p => (p.Key, Version.Parse(Str(p.Value, "version")!)))];

    [Fact] // FX16-51-AC3 / AC4 (converted, F1870): either every locked copy of cross-spawn, ws, node-forge and terser is at or above its fixed version
    // within its existing major (the lockfile update landed), or the carry is documented exactly: the FX16-51 entry is Open with its Carried
    // section, known-issues names each below-fix package with its locked version and says FX16-51 is carried, and the release gate has an
    // exception line with an expiry date for cross-spawn and ws (the critical and the high). The version check itself is kept.
    public void S7_FX16_51_GivenMobileLock_WhenRead_ThenPatchedOrCarryDocumented()
    {
        var lockFile = MobileLock();
        Assert.Equal(3, (int?)lockFile["lockfileVersion"]);
        var checks = new (string Name, Func<Version, bool> Ok, string Want, bool NeedsException)[]
        {
            ("cross-spawn", v => v.Major == 7 && v >= new Version(7, 1, 0), "7.x >= 7.1.0", true),
            ("ws", v => (v.Major == 7 && v >= new Version(7, 5, 14)) || (v.Major == 8 && v >= new Version(8, 23, 0)), "7.x >= 7.5.14 or 8.x >= 8.23.0", true),
            ("node-forge", v => v.Major == 1 && v >= new Version(1, 4, 4), "1.x >= 1.4.4", false),
            ("terser", v => v.Major == 5 && v >= new Version(5, 51, 3), "5.x >= 5.51.3", false),
        };
        var below = new List<(string Name, string Version, bool NeedsException)>();
        foreach (var (name, ok, _, needsException) in checks)
        {
            var copies = Locked(lockFile, name);
            Assert.True(copies.Count > 0, name + " is locked");
            below.AddRange(copies.Where(c => !ok(c.Version)).Select(c => (name, c.Version.ToString(), needsException)));
        }

        // no major moved: the nested ws 7 copies stay on 7 and the root ws stays on 8
        Assert.Contains(Locked(lockFile, "ws"), c => c.Version.Major == 7);
        Assert.Contains(Locked(lockFile, "ws"), c => c.Path == "node_modules/ws" && c.Version.Major == 8);
        if (below.Count == 0) return; // the update landed

        // carried: every below-fix copy is documented, and the high and critical have a dated release-gate exception
        var entry = ReadOrFail(Path.Combine(RepoRoot, "docs", "requirements", "entries", "FX16-51.md"));
        Assert.Contains("\nstatus: Open", entry.Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.Contains("## Carried", entry, StringComparison.Ordinal);
        var lines = ReadOrFail(Path.Combine(RepoRoot, "docs", "release", "known-issues.md")).Split('\n');
        var start = Array.FindIndex(lines, l => Regex.IsMatch(l, @"^##+ .*mobile.*dependenc", RegexOptions.IgnoreCase));
        Assert.True(start >= 0, "the known-issues mobile dependency section");
        var end = Array.FindIndex(lines, start + 1, l => Regex.IsMatch(l, @"^##? "));
        var section = string.Join("\n", lines[start..(end < 0 ? lines.Length : end)]);
        Assert.Contains("FX16-51 is carried", section, StringComparison.Ordinal);
        foreach (var (name, version, _) in below)
        {
            Assert.Contains(name, section, StringComparison.Ordinal);
            Assert.True(section.Contains(version, StringComparison.Ordinal), $"known-issues names the locked {name} {version}");
        }

        var exceptions = ReadOrFail(Path.Combine(RepoRoot, "scripts", "ops", "vuln-exceptions.txt")).Split('\n').Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('|').Select(x => x.Trim()).ToArray()).ToList();
        foreach (var name in below.Where(b => b.NeedsException).Select(b => b.Name).Distinct())
        {
            var line = exceptions.SingleOrDefault(e => e.Length == 4 && e[0] == name);
            Assert.True(line is not null, $"a release-gate exception line for {name} (package | owner | reason | expiry)");
            Assert.True(line![1].Length > 0 && line[2].Contains("FX16-51", StringComparison.Ordinal), $"{name}: owner and a reason naming FX16-51");
            Assert.True(DateOnly.TryParseExact(line[3], "yyyy-MM-dd", out _), $"{name}: an expiry date yyyy-mm-dd");
        }
    }

    [Fact] // FX16-51-AC1 / RS-R5-7 (pin): mobile/package.json is pinned byte for byte (SHA-256, LF endings; re-pinned 2026-12-13 when PR 2 added the css-what, glob and minimatch overrides), carries exactly those three overrides, expo 58.0.24 and jest 30.5.2; the lockfile root names the same dependency sets
    public void S7_FX16_51_GivenMobilePackage_WhenRead_ThenUnchanged()
    {
        var path = Path.Combine(RepoRoot, "mobile", "package.json");
        var bytes = File.ReadAllBytes(path);
        var lf = bytes.Where((b, i) => !(b == (byte)'\r' && i + 1 < bytes.Length && bytes[i + 1] == (byte)'\n')).ToArray(); // a CRLF checkout reads as LF
        Assert.Equal("328284889fa7e85b18f802e0f6d5fd39a43f75fd08ba39b2f469c3eeef8cdedb", Convert.ToHexStringLower(SHA256.HashData(lf)));
        var pkg = (JsonNode.Parse(File.ReadAllText(path)) as JsonObject)!;
        var overrides = pkg["overrides"] as JsonObject; // 2026-12-13: the npm overrides below were added on purpose (PR 2) to clear the css-what, glob and minimatch Dependabot alerts; any other override still fails this pin by its hash
        Assert.NotNull(overrides);
        Assert.Equal(new[] { "css-what", "glob", "minimatch" }, overrides!.Select(o => o.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("58.0.24", Str(pkg["dependencies"], "expo"));
        Assert.Equal("30.5.2", Str(pkg["devDependencies"], "jest"));
        var root = (MobileLock()["packages"] as JsonObject)![""] as JsonObject;
        Assert.Equal(pkg["dependencies"]?.ToJsonString(), root?["dependencies"]?.ToJsonString());
        Assert.Equal(pkg["devDependencies"]?.ToJsonString(), root?["devDependencies"]?.ToJsonString());
        Assert.Null(root?["overrides"]);
    }

    // ============================================================================ S8 FX16-52

    [Fact] // FX16-52-AC1 (red first): known-issues.md has a mobile dependency section naming minimatch and glob, the fixed majors (minimatch 11, glob 14), the pinned dependents (test-exclude, @expo/fingerprint), why the audit's fix is not applied (downgrade, overrides), the revisit trigger and that the moderates are below the release gate (High and Critical)
    public void S8_FX16_52_GivenKnownIssues_WhenRead_ThenMobileSection()
    {
        var lines = ReadOrFail(Path.Combine(RepoRoot, "docs", "release", "known-issues.md")).Split('\n');
        var start = Array.FindIndex(lines, l => Regex.IsMatch(l, @"^##+ .*mobile.*dependenc", RegexOptions.IgnoreCase));
        Assert.True(start >= 0, "a '## ... Mobile ... dependenc...' section heading");
        var end = Array.FindIndex(lines, start + 1, l => Regex.IsMatch(l, @"^##? "));
        var section = string.Join("\n", lines[start..(end < 0 ? lines.Length : end)]);
        foreach (var word in new[] { "minimatch", "glob", "minimatch 11", "glob 14", "test-exclude", "@expo/fingerprint", "jest", "expo", "downgrade", "overrides", "revisit", "moderate", "FX16-52" })
            Assert.Contains(word, section, StringComparison.OrdinalIgnoreCase);
        Assert.Matches(new Regex(@"High and Critical|High or Critical|high and critical", RegexOptions.IgnoreCase), section);
    }

    [Fact] // FX16-52-AC2 (pin): the validation package build copies known-issues.md as known_issues.md (existing copy step, no change)
    public void S8_FX16_52_GivenValidationPackageBuild_WhenRead_ThenKnownIssuesCopied()
    {
        var build = ReadOrFail(Path.Combine(RepoRoot, "tools", "validation-package", "build.mjs"));
        Assert.Contains("--known-issues", build, StringComparison.Ordinal);
        Assert.Contains("known_issues.md", build, StringComparison.Ordinal);
    }
}
