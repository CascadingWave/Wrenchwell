using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 14 R7 (QA H30, red first): structural checks of Pack C round R7 (REF-67 to REF-73) and the final-round obligations (FX14-5, FX14-8,
/// FX14-11, FX14-12, FX14-13). Missing files make a test FAIL with a message, never throw. QA decisions (each lives here once):
/// X1. Migrations: the R7 files are every Sql/M&lt;nnn&gt;_*.sql with nnn &gt;= 251 (the entries' M280 to M283 are PROPOSED numbers; the
///     Addendum RC16 takes the next free number, precedent M255 built as M240); additive only.
/// X2. Content is pack and content version 1.0.6.
/// X3. Report definitions are the dotted codes of REF-67 (V1 of RefrigerantR7Support) plus ref.data_quality.
/// X4. The release section is docs/release/Wrenchwell_Run14_Release_Pack_C_v1.md (FX14-13 components).
/// </summary>
public sealed class Run14RoundR7Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static string Frontend => Path.Combine(RepoRoot, "frontend");

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static JsonObject Hvac() => (JsonNode.Parse(File.ReadAllText(Run14RoundR1Tests.HvacFile)) as JsonObject)!;

    private static JsonObject[] Items(JsonObject root, string key) => root["content"]?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static List<string> R7SqlFiles() => !Directory.Exists(SqlDir) ? [] :
        [.. Directory.GetFiles(SqlDir, "M*.sql").Where(f => Regex.Match(Path.GetFileName(f), @"^M(\d{3})_").Groups[1].Value is { Length: 3 } n && int.Parse(n, System.Globalization.CultureInfo.InvariantCulture) >= 251)];

    private static string R7Sql() => string.Join("\n", R7SqlFiles().Select(File.ReadAllText));

    private static string Code(params string[] dirs) =>
        string.Join("\n", dirs.Where(d => Directory.Exists(Path.Combine(Src, d))).SelectMany(d => Run14RoundR1Tests.Files(Path.Combine(Src, d), "*.cs"))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).Select(File.ReadAllText));

    private static string AllCode() => string.Join("\n", Run14RoundR1Tests.Files(Src, "*.cs").Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).Select(File.ReadAllText));

    private static readonly string[] Reports =
    [
        // H32 (disclosed alignment, Developer brief): the shipped underscore convention (ref_ald_advisory); the entry's dotted codes are written with an underscore
        "ref_appliance_rates", "ref_open_clocks", "ref_overdue_items", "ref_inspections_due_30_60_90", "ref_unknown_full_charge", "ref_additions_by_period", "ref_annual_loss",
        "ref_exceedance_to_followup_time", "ref_data_quality",
    ];

    private static readonly Regex Tripwire = new(@"\b8[24]\.\d{3}");

    private static readonly Regex DigitPercent = new(@"\d\s*%|\d+(\.\d+)?\s*percent", RegexOptions.IgnoreCase);

    // ------------------------------------------------------------------------------------------- X1 / X2

    [Fact] // X2: pack and content version 1.0.6
    public void Content_GivenShippedFile_WhenRead_ThenVersion106()
    {
        var root = Hvac();
        Assert.Equal("1.0.6", (string?)root["pack"]?["version"]);
        Assert.Equal("1.0.6", (string?)root["content"]?["version"]);
    }

    [Fact] // X1 / RS: the R7 SQL is additive only (no DROP TABLE or COLUMN, no TRUNCATE, no DELETE grant)
    public void Sql_GivenR7Files_WhenScanned_ThenAdditiveOnly()
    {
        var sql = Run14RoundR1Tests.StripComments(R7Sql());
        Assert.False(string.IsNullOrWhiteSpace(sql), "X1: the R7 SQL (M251 and later) exists (REF-69 M280, FX14-5 M281 as numbered on disk)");
        foreach (var bad in new[] { @"\bDROP\s+TABLE\b", @"\bDROP\s+COLUMN\b", @"\bTRUNCATE\s+(TABLE\s+)?app\.", @"GRANT[^;]*\bDELETE\b" })
            Assert.DoesNotMatch(new Regex(bad, RegexOptions.IgnoreCase), sql);
    }

    // ------------------------------------------------------------------------------------------- REF-67

    /// <summary>The findings of the no-rank, no-claim, no-number scan over a definition (REF-67-AC4); empty when clean.</summary>
    public static List<string> DefinitionFindings(JsonObject d)
    {
        var f = new List<string>();
        var code = (string?)d["code"] ?? "?";
        foreach (var key in new[] { "rank", "score", "ranking", "order_by", "rank_column" })
            if (d.ContainsKey(key)) f.Add($"{code}: key {key}");
        foreach (var col in (d["columns"] as JsonArray ?? []).Select(c => (c as JsonObject)?["key"]?.ToString() ?? c?.ToString() ?? string.Empty))
            if (Regex.IsMatch(col, @"(?i)\b(rank|score|ranking)\b|_rank\b|_score\b")) f.Add($"{code}: column {col}");
        foreach (var key in new[] { "formula_text", "rules_text", "name" })
        {
            var t = (string?)d[key] ?? string.Empty;
            if (Tripwire.IsMatch(t)) f.Add($"{code}: {key} cites a section");
            if (key != "name" && DigitPercent.IsMatch(t)) f.Add($"{code}: {key} carries a number with percent");
            if (Regex.IsMatch(t, @"(?i)world[- ]class|\bbest\b|\bcompliant\b|\bcertified\b")) f.Add($"{code}: {key} claims");
        }

        return f;
    }

    [Fact] // REF-67-AC1 (content half) / design: the eight definitions and ref.data_quality ship with formula_text and rules_text of 1 to 1000 characters; numbers and section cites only in citation
    public void Reports_GivenShippedFile_WhenRead_ThenFormulaAndRules()
    {
        var defs = Items(Hvac(), "report_definitions").ToDictionary(d => (string?)d["code"] ?? string.Empty);
        foreach (var code in Reports)
        {
            Assert.True(defs.TryGetValue(code, out var d), $"REF-67: the definition {code} ships");
            foreach (var key in new[] { "formula_text", "rules_text" })
            {
                var t = (string?)d![key];
                Assert.True(t is { Length: > 0 and <= 1000 }, $"REF-67: {code}.{key} is 1 to 1000 characters: {t}");
            }

            Assert.Empty(DefinitionFindings(d!));
        }
    }

    [Fact] // REF-67-AC4 (structural, negative): no refrigerant definition or tile ranks, scores or orders sites by a quality measure; a planted definition with a rank column makes the scan fail
    public void Reports_GivenEveryDefinitionAndTile_WhenScanned_ThenNoRanking()
    {
        var root = Hvac();
        Assert.Empty(Items(root, "report_definitions").Concat(Items(root, "dashboard_tiles")).SelectMany(DefinitionFindings));
        var planted = new JsonObject { ["code"] = "ref.site_league", ["columns"] = new JsonArray(new JsonObject { ["key"] = "site_rank" }), ["formula_text"] = "Best site first" };
        Assert.NotEmpty(DefinitionFindings(planted)); // the scan is not vacuous
    }

    [Fact] // REF-67-AC4 / REF-71-AC7: the refrigerant strings file carries no "world-class", "best", "compliant" or "certified" (as claims)
    public void Strings_GivenRefrigerantStrings_WhenScanned_ThenNoClaims()
    {
        var text = ReadOrNull(Path.Combine(Frontend, "src", "app", "core", "strings", "refrigerant.ts"));
        Assert.True(text is not null, "REF-71: core/strings/refrigerant.ts exists");
        var strings = Regex.Matches(text!, "'([^'\\\\]|\\\\.)*'|\"([^\"\\\\]|\\\\.)*\"|`[^`]*`").Select(m => m.Value);
        Assert.DoesNotContain(strings, s => Regex.IsMatch(s, @"(?i)world[- ]class|\bbest\b|\bcompliant\b|\bcertified\b"));
    }

    // ------------------------------------------------------------------------------------------- REF-68

    [Fact] // REF-68: the source pack_data_quality is registered (served), the tile refrigerant.data_quality_open counts it, and no data_quality_item kind is added (the CHECK stays closed, RR25)
    public void DataQuality_GivenCodeAndContent_WhenRead_ThenDerivedSourceAndTile()
    {
        var code = Code("Wrenchwell.Modules.Refrigerant", "Wrenchwell.Hosting", "Wrenchwell.Modules.Reporting");
        Assert.Matches(new Regex("\"pack_data_quality\""), Run14RoundR1Tests.StripComments(code));
        var tile = Items(Hvac(), "dashboard_tiles").FirstOrDefault(t => (string?)t["code"] == "refrigerant.data_quality_open");
        Assert.True(tile is not null, "REF-68: the tile refrigerant.data_quality_open ships");
        Assert.DoesNotMatch(new Regex(@"data_quality_item[\s\S]{0,200}CHECK", RegexOptions.IgnoreCase), R7Sql());
    }

    // ------------------------------------------------------------------------------------------- REF-69

    [Fact] // REF-69 / spec 2.1: app.imported_history_row: composite PK, FORCE RLS, no DELETE grant, delete rejected; registered in table-registration.md and the data dictionary
    public void ImportedHistory_GivenR7Sql_WhenRead_ThenStagingTable()
    {
        var sql = R7Sql();
        Assert.Matches(new Regex(@"CREATE\s+TABLE\s+app\.imported_history_row", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"imported_history_row\s+FORCE\s+ROW\s+LEVEL\s+SECURITY", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"PRIMARY\s+KEY\s*\(\s*org_id\s*,\s*id\s*\)", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"tg_reject_delete[\s\S]*imported_history_row|imported_history_row[\s\S]*tg_reject_delete", RegexOptions.IgnoreCase), sql);
        var reg = ReadOrNull(Path.Combine(RepoRoot, "docs", "architecture", "table-registration.md")) ?? string.Join("\n", Directory.GetFiles(Path.Combine(RepoRoot, "docs"), "table-registration.md", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.Contains("imported_history_row", reg, StringComparison.Ordinal);
    }

    public static readonly string[] R7Events =
        ["refrigerant.import.committed", "refrigerant.import.accepted", "refrigerant.import.rejected", "qualification.requirement.repaired"];

    [Fact] // REF-69 / FX14-5 / FX14-13 part 8: the new events are string constants under backend/src and backticked rows of docs/audit/event-catalog.md
    public void Events_GivenCodeAndCatalog_WhenRead_ThenDeclared()
    {
        var code = AllCode();
        var catalog = ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")) ?? string.Empty;
        foreach (var e in R7Events)
        {
            Assert.Contains($"\"{e}\"", code, StringComparison.Ordinal);
            Assert.Contains($"`{e}`", catalog, StringComparison.Ordinal);
        }
    }

    [Fact] // REF-69 V2: the import template refrigerant_history is an IImportTemplate implementation (and an installed target kind)
    public void ImportTemplate_GivenCode_WhenRead_ThenRegistered()
    {
        var code = Run14RoundR1Tests.StripComments(AllCode());
        Assert.Matches(new Regex(@"class\s+\w+\s*(\([^)]*\))?\s*:\s*[^{]*IImportTemplate[\s\S]{0,4000}""refrigerant_history"""), code);
        Assert.Contains("refrigerant_history", R7Sql(), StringComparison.Ordinal); // the platform.import_template target_kind CHECK widening and the seed row
    }

    // ------------------------------------------------------------------------------------------- REF-70

    private static readonly string[] RegulatedTypes =
    [
        "refrigerant_exceedance", "leak_inspection", "refrigerant_extension_request", "schedule_extension_request", "retrofit_retirement_plan", "plan_relief_request", "epa_submission",
        "appliance_retirement_disposal", "ald_alert",
    ];

    [Fact] // REF-70-AC2: every regulated refrigerant record layout (and ald_alert) carries ai_draft false
    public void Layouts_GivenRegulatedTypes_WhenRead_ThenAiDraftFalse()
    {
        var layouts = Items(Hvac(), "record_layouts");
        foreach (var type in RegulatedTypes)
        {
            var mine = layouts.Where(l => (string?)l["record_type_code"] == type).ToList();
            Assert.True(mine.Count > 0, $"REF-70: a layout of {type} ships");
            Assert.All(mine, l => Assert.True(l["ai_draft"] is JsonValue v && v.TryGetValue<bool>(out var b) && !b, $"REF-70-AC2: {type} v{l["layout_version"]} carries ai_draft false"));
        }
    }

    [Fact] // REF-70-AC2: features/refrigerant renders no AI draft or suggest control (the server's suggestedBand and setting drafts are not AI controls)
    public void Frontend_GivenRefrigerantFeature_WhenScanned_ThenNoAiDraftControl()
    {
        var dir = Path.Combine(Frontend, "src", "app", "features", "refrigerant");
        Assert.True(Directory.Exists(dir), "features/refrigerant exists");
        var hits = Directory.GetFiles(dir, "*.ts", SearchOption.AllDirectories).Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"(?i)(ai[-_ ]?draft(?!\s*:\s*false)|draft with ai|ai[-_ ]?suggest|suggest(ion)?s? (a |the )?(text|wording|draft)|closeout assistant)").Select(m => $"{Path.GetFileName(f)}: {m.Value}"))
            .ToList();
        Assert.Empty(hits);
    }

    [Fact] // REF-70-AC2 / design 5: no AI tool or feature is registered against a refrigerant record type or route (no AI registry type names refrigerant)
    public void AiRegistry_GivenCode_WhenScanned_ThenNothingForRefrigerant()
    {
        var code = Run14RoundR1Tests.StripComments(AllCode());
        Assert.DoesNotMatch(new Regex(@"(?i)(IAiTool|AiToolRegistration|AiFeature)\b[\s\S]{0,300}refrigerant"), code);
    }

    [Fact] // REF-70 design 4: the rule action allow-list (rule data settable_fields) names no refrigerant, clock or appliance attribute field, and NeverSettable lists the clock due fields
    public void Rules_GivenAllowList_WhenRead_ThenNoRegulatedField()
    {
        var seed = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")) ?? string.Empty;
        // as built (system-seed.json:616): {"key": "settable_fields", "json": ["priority"], ...}
        var settable = Regex.Matches(seed, "\"settable_fields\"\\s*,\\s*\"json\"\\s*:\\s*\\[([^\\]]*)\\]").Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(settable);
        Assert.All(settable, s => Assert.DoesNotMatch(new Regex(@"(?i)ref_|refrigerant|clock|due_date|full_charge|repair"), s));
        var model = Code("Wrenchwell.Modules.Automation");
        Assert.Matches(new Regex(@"NeverSettable[\s\S]{0,800}""repair_due_date"""), model);
    }

    // ------------------------------------------------------------------------------------------- FXR7-1 (red-capable pin of the recompute race)

    /// <summary>The text of a method of <paramref name="code"/> from its signature to the first closing brace at class-member indent.</summary>
    private static string MethodBody(string code, string signature)
    {
        var i = code.IndexOf(signature, StringComparison.Ordinal);
        if (i < 0) return string.Empty;
        var end = Regex.Match(code[i..], @"\r?\n    \}\r?\n");
        return end.Success ? code.Substring(i, end.Index + end.Length) : code[i..];
    }

    [Fact] // FXR7-1 (calculation integrity; the timing loop of RefrigerantReviewFixR7bTests cannot show the window): RecomputeAsync takes the SAME series advisory lock as QueueRecomputeAsync (pg_advisory_xact_lock on the calc.recompute:<org>:<series> key) BEFORE it reads the later runs (CurrentSeriesAsync), so a late run of the series cannot commit between that read and the request's Done
    public void FXR7_1_GivenRecomputeAsync_WhenScanned_ThenSeriesLockBeforeLaterRead()
    {
        var file = ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Calculations", "CalculationServices.cs")) ?? string.Empty;
        var code = Run14RoundR1Tests.StripComments(file);
        var queue = MethodBody(code, "private async Task QueueRecomputeAsync(");
        Assert.Matches(new Regex(@"pg_advisory_xact_lock\(hashtextextended\(\{""calc\.recompute:"""), queue); // the key form the queue path locks (premise)
        var body = MethodBody(code, "public async Task<bool> RecomputeAsync(");
        Assert.False(string.IsNullOrEmpty(body), "FXR7-1: RecomputeAsync exists in CalculationServices.cs");
        var later = body.IndexOf("CurrentSeriesAsync(", StringComparison.Ordinal);
        Assert.True(later >= 0, "FXR7-1: RecomputeAsync reads the later runs through CurrentSeriesAsync");
        var lockCall = Regex.Match(body, @"pg_advisory_xact_lock\(hashtextextended\(\{""calc\.recompute:""[^}]*\}");
        Assert.True(lockCall.Success && lockCall.Index < later,
            $"FXR7-1: RecomputeAsync takes the calc.recompute series advisory lock before the later-runs read (lock at {(lockCall.Success ? lockCall.Index : -1)}, read at {later})");
    }

    [Fact] // FXR7C-C1 (lock order, review of 8fb699c4): RecomputeAsync takes the calc.recompute series advisory lock BEFORE it saves the Attempts increment (the row_version save), so two workers serialize on the series first and the attempt count never moves for a request another worker holds
    public void FXR7C_C1_GivenRecomputeAsync_WhenScanned_ThenSeriesLockBeforeAttemptsSave()
    {
        var code = Run14RoundR1Tests.StripComments(ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Calculations", "CalculationServices.cs")) ?? string.Empty);
        var body = MethodBody(code, "public async Task<bool> RecomputeAsync(");
        Assert.False(string.IsNullOrEmpty(body), "FXR7C-C1: RecomputeAsync exists");
        var attempts = body.IndexOf("Attempts++", StringComparison.Ordinal);
        var save = attempts < 0 ? -1 : body.IndexOf("SaveChangesAsync(", attempts, StringComparison.Ordinal);
        var lockCall = Regex.Match(body, @"pg_advisory_xact_lock\(hashtextextended\(\{""calc\.recompute:""[^}]*\}");
        Assert.True(attempts >= 0 && save > attempts, "FXR7C-C1: RecomputeAsync increments Attempts and saves it (premise)");
        Assert.True(lockCall.Success && lockCall.Index < save,
            $"FXR7C-C1: the calc.recompute series lock comes before the Attempts save (lock at {(lockCall.Success ? lockCall.Index : -1)}, Attempts++ at {attempts}, save at {save})");
    }

    [Fact] // FXR7C-B1 (bounded read, review of 8fb699c4; structural because a 5000-appliance set-up is too heavy for one integration run): ApplianceReads.ListAllAsync bounds its candidate read (a Take of at most 5000) and tells its caller when the bound was hit (a truncated flag in its answer)
    public void FXR7C_B1_GivenListAllAsync_WhenScanned_ThenBoundedWithTruncatedFlag()
    {
        var code = Run14RoundR1Tests.StripComments(ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Refrigerant", "ApplianceReads.cs")) ?? string.Empty);
        var sig = Regex.Match(code, @"public async Task<[^>]*(<[^>]*>)?[^>]*>\s+ListAllAsync\(");
        Assert.True(sig.Success, "FXR7C-B1: ListAllAsync exists");
        var body = MethodBody(code, sig.Value);
        var take = Regex.Matches(body, @"\.Take\(\s*(?<n>\d+)\s*\)|\.Take\(\s*(?<c>[A-Z]\w*)\s*(\+\s*1)?\s*\)").ToList();
        int? Bound(Match m) => m.Groups["n"].Success ? int.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture)
            : Regex.Match(code, $@"const int {Regex.Escape(m.Groups["c"].Value)}\s*=\s*(\d+)") is { Success: true } k ? int.Parse(k.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
        Assert.True(take.Any(m => Bound(m) is > 0 and <= 5001), $"FXR7C-B1: ListAllAsync reads at most 5000 candidates (a Take bound): {string.Join(", ", take.Select(m => m.Value))}");
        // H30 alignment (disclosed): the answer type carries the flag (as built: ApplianceRowsPage(Rows, Truncated), set from the bound), so the
        // pin reads the method's return type and finds a Truncated member on it (anywhere under backend/src), not the token in the method body
        var returnType = Regex.Match(sig.Value, @"Task<(?<t>[A-Za-z_]\w*)").Groups["t"].Value;
        var all = Run14RoundR1Tests.StripComments(AllCode());
        Assert.True(Regex.IsMatch(sig.Value + body, @"(?i)truncated")
                    || Regex.IsMatch(all, $@"record\s+{Regex.Escape(returnType)}\s*\([^)]*\bbool\s+Truncated\b")
                    || Regex.IsMatch(all, $@"(class|record)\s+{Regex.Escape(returnType)}\b[\s\S]{{0,600}}\bbool\s+Truncated\b"),
            $"FXR7C-B1: ListAllAsync's answer ({returnType}) carries a Truncated flag");
    }

    [Fact] // FXR7C-H2 (review of 8fb699c4): with the rule key recompute_max_attempts missing, the worker caps at 5 attempts (a code default), never retrying a request for ever
    public void FXR7C_H2_GivenMissingMaxAttemptsKey_WhenScanned_ThenDefaultFive()
    {
        var code = Run14RoundR1Tests.StripComments(ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Calculations", "CalculationServices.cs")) ?? string.Empty);
        var cap = Regex.Match(code, @"var\s+cap\s*=\s*\(await\s+rules\.TryGetAsync\(EngineRules,\s*MaxAttemptsKey[^;]*;");
        Assert.True(cap.Success, "FXR7C-H2: the cap is read from the rule key (premise)");
        var fallback = Regex.Match(cap.Value, @"\?\?\s*(?<v>\d+(\.\d+)?m?|[A-Z]\w*)\s*;");
        var value = !fallback.Success ? null : char.IsDigit(fallback.Groups["v"].Value[0]) ? fallback.Groups["v"].Value.TrimEnd('m')
            : Regex.Match(code, $@"const (int|decimal) {Regex.Escape(fallback.Groups["v"].Value)}\s*=\s*(?<n>\d+)") is { Success: true } k ? k.Groups["n"].Value : null;
        Assert.True(value == "5", $"FXR7C-H2: a missing recompute_max_attempts falls back to 5: {cap.Value}");
    }

    // ------------------------------------------------------------------------------------------- REF-71

    [Fact] // REF-71-AC7 / design: /refrigerant/add/:code is a child of the refrigerant routes with needs('refrigerant.create') and its OWN lazy chunk; the 'add' redirect no longer swallows it (prefix match)
    public void QuickAddRoute_GivenRoutesFile_WhenRead_ThenLazyGuardedAndReachable()
    {
        var text = ReadOrNull(Path.Combine(Frontend, "src", "app", "features", "refrigerant", "refrigerant.routes.ts")) ?? string.Empty;
        var m = Regex.Match(text, @"\{\s*path:\s*'add/:code'[^}]*\}", RegexOptions.Singleline);
        Assert.True(m.Success, "REF-71: the route add/:code exists");
        Assert.Contains("needs('refrigerant.create')", m.Value, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"import\('\./quick-add[^']*'\)"), m.Value);
        // a prefix-match redirect { path: 'add', redirectTo: 'post' } (R2) consumes add/RTU4 first; it must carry pathMatch 'full' (or be removed)
        Assert.DoesNotMatch(new Regex(@"\{\s*path:\s*'add'\s*,\s*redirectTo"), text);
    }

    [Fact] // REF-71-AC7: the initial bundle budget stays 600 kB (angular.json maximumWarning; the measured size is the ng build output, checked at Gate 4)
    public void Budget_GivenAngularJson_WhenRead_ThenInitial600kB()
    {
        var text = ReadOrNull(Path.Combine(Frontend, "angular.json")) ?? string.Empty;
        Assert.Matches(new Regex(@"""type""\s*:\s*""initial""\s*,\s*""maximumWarning""\s*:\s*""600kB"""), text);
    }

    // ------------------------------------------------------------------------------------------- REF-73

    [Fact] // REF-73 (RR27, entry design): the refrigerant area carries correct, decide_start, approve_migration (additive to accept_history, release_schedule, import) in AccessContracts and the seed
    public void Verbs_GivenAccessContractsAndSeed_WhenRead_ThenAdditiveVerbs()
    {
        var access = Code("Wrenchwell.Modules.Access.Contracts");
        var seed = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")) ?? string.Empty;
        foreach (var verb in new[] { "correct", "decide_start", "approve_migration", "accept_history", "release_schedule" })
        {
            Assert.Contains($"\"{verb}\"", access, StringComparison.Ordinal);
            Assert.Contains($"\"{verb}\"", seed, StringComparison.Ordinal);
        }
    }

    [Fact] // REF-73 design: the role templates ship with per_site and site_pack_required true. H31 disclosed alignment (ruling F1465: keep the template names already on disk): the entry's five names (refrigerant_technician_poster, refrigerant_compliance_manager, refrigerant_authorized_official, refrigerant_importer_approver, refrigerant_config_admin) are read as the four on disk
    public void RoleTemplates_GivenShippedFile_WhenRead_ThenFiveEntryTemplates()
    {
        var templates = Items(Hvac(), "role_templates").ToDictionary(t => (string?)t["code"] ?? string.Empty);
        foreach (var code in new[] { "refrigerant_technician", "refrigerant_coordinator", "authorized_company_official", "refrigerant_history_approver" })
        {
            Assert.True(templates.TryGetValue(code, out var t), $"REF-73: the role template {code} ships");
            Assert.True((bool?)t!["per_site"] == true && (bool?)t["site_pack_required"] == true, $"{code}: per_site and site_pack_required");
        }
    }

    // ------------------------------------------------------------------------------------------- FX14-5

    [Fact] // FX14-5 design: an additive migration adds pack_provisioned boolean not null default false to the qualification requirement table with a backfill from the Provisioned audit rows
    public void PackProvisioned_GivenR7Sql_WhenRead_ThenColumnAndBackfill()
    {
        var sql = R7Sql();
        Assert.Matches(new Regex(@"qualification_requirement\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?pack_provisioned\s+boolean\s+NOT\s+NULL\s+DEFAULT\s+false", RegexOptions.IgnoreCase), sql);
        Assert.Contains("identity.qualificationrequirement.provisioned", sql, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- FX14-8, FX14-11, FX14-12, FX14-13

    private static string? Release() => ReadOrNull(Path.Combine(RepoRoot, "docs", "release", "Wrenchwell_Run14_Release_Pack_C_v1.md"));

    [Fact] // FX14-13-AC1: the release section exists with its eight parts, Q1 to Q20 each with an owner and a default, and the owed checks marked owed
    public void Release_GivenSection_WhenRead_ThenEightPartsAndQuestions()
    {
        var text = Release();
        Assert.True(text is not null, "FX14-13: docs/release/Wrenchwell_Run14_Release_Pack_C_v1.md exists");
        foreach (var part in new[] { "Scope", "Premises", "Rulings", "Content release gates", "Owed human checks", "Open questions", "Operations", "API and event catalog" })
            Assert.Matches(new Regex(@"(?im)^#+\s.*" + Regex.Escape(part)), text!);
        for (var q = 1; q <= 20; q++) Assert.Matches(new Regex($@"\bQ{q}\b"), text!);
        Assert.Contains("owed", text!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FX14-13-AC2/AC3 and FX14-11-AC3: no section cite of Parts 82 or 84 outside row ids and question numbers, no sentence claiming compliance or verification, no owed item marked done, verified or reviewed by
    public void Release_GivenSection_WhenScanned_ThenStructureOnly()
    {
        var text = Release() ?? string.Empty;
        Assert.False(string.IsNullOrEmpty(text), "FX14-13: the release section exists");
        var stripped = Regex.Replace(text, @"\b(REF|FX14|Q|RR|R7-Q)-?\d+\b", string.Empty);
        Assert.DoesNotMatch(Tripwire, stripped);
        Assert.DoesNotMatch(new Regex(@"(?i)\b(is|are)\s+(compliant|certified|verified)\b|verified by|approved by|reviewed by"), text);
        foreach (var line in text.Split('\n').Where(l => Regex.IsMatch(l, @"(?i)counsel|practitioner|real-device|packet tim")))
            Assert.DoesNotMatch(new Regex(@"(?i)\b(done|verified|reviewed by)\b"), line);
    }

    [Fact] // FX14-11-AC1: the release section carries "Carried from Run 13" with the four owed items, each with an owner and "owed"
    public void Release_GivenCarriedList_WhenRead_ThenFourOwedItems()
    {
        var text = Release() ?? string.Empty;
        var i = text.IndexOf("Carried from Run 13", StringComparison.OrdinalIgnoreCase);
        Assert.True(i >= 0, "FX14-11: the section Carried from Run 13 exists");
        var block = text[i..Math.Min(text.Length, i + 3000)];
        foreach (var item in new[] { "counsel", "real-device", "packet", "auth" }) Assert.Contains(item, block, StringComparison.OrdinalIgnoreCase);
        Assert.True(Regex.Matches(block, @"(?i)\bowed\b").Count >= 4, "each carried item is owed");
    }

    [Fact] // FX14-12: the walkthrough spec exists with the ten steps, the two named negatives (403 planner sign, 404 Bravo read), the replay and the summary line "unexpected failures: 0"; it calls no external host
    public void Walkthrough_GivenSpec_WhenRead_ThenContract()
    {
        var text = ReadOrNull(Path.Combine(Frontend, "e2e", "run14-walkthrough.spec.ts"));
        Assert.True(text is not null, "FX14-12: frontend/e2e/run14-walkthrough.spec.ts exists");
        Assert.Contains("unexpected failures", text!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("403", text!, StringComparison.Ordinal);
        Assert.Contains("404", text!, StringComparison.Ordinal);
        Assert.Contains("X-Client-Operation-Id", text!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(new Regex(@"https?://(?!127\.0\.0\.1|localhost)[a-z0-9.-]+", RegexOptions.IgnoreCase), text!);
        Assert.Contains("demo only, not for compliance use", text!, StringComparison.Ordinal);
    }

    [Fact] // FX14-8-AC2: the Run 14 E2E script runs seed-dev first and fails fast naming an unset operator variable
    public void E2eScript_GivenScripts_WhenRead_ThenSeedAndOperatorEnv()
    {
        var scripts = Path.Combine(RepoRoot, "scripts");
        var files = Directory.Exists(scripts) ? Directory.GetFiles(scripts, "*run14*e2e*", SearchOption.AllDirectories).Concat(Directory.GetFiles(scripts, "*e2e*run14*", SearchOption.AllDirectories)).ToList() : [];
        Assert.True(files.Count > 0, "FX14-8: a Run 14 E2E script exists under scripts/");
        var text = string.Join("\n", files.Select(File.ReadAllText));
        Assert.Contains("seed-dev", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("WW_E2E_OPERATOR_EMAIL", text, StringComparison.Ordinal);
    }
}
