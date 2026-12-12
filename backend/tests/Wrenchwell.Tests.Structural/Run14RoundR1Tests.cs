using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 14 R1 (QA, red first): structural checks of Pack C round R1 (REF-01 to REF-10; Functional Spec Refrigerant R1 sections 2, 5, 7, 8, 9.2;
/// Addendum RR1 to RR30, RC1 to RC17; forks F1300 to F1355). Missing files make a test FAIL with a message, never throw unhandled. QA decisions
/// (each lives here once; the Developer honours them or raises them):
/// Y1. Migrations M223 to M226 have a Migrations.cs class (Group "M22x") and a migrations.lock.json line; frozen migrations are covered by
///     MigrationLockTests. app.refrigerant_transaction has a SchemaCatalogExtras row of group M226, a system-seed record type (purge false,
///     regulated, F1310) and a data dictionary entry.
/// Y2. The shipped hvac_refrigerant.pack.json validates clean through PackManifestValidator (folder source, the declared keys) and carries both
///     protected marks (attribute protected:true AND class pack_config.protected_fields "attribute:&lt;code&gt;") for every protected attribute.
/// Y3. NoSourceNumbersInCode: the numeric tokens of the F5 sources (15, 20, 30, 50, 53, 120, 125, 180, 270, 365) appear in no C# of the
///     Refrigerant projects, the adopt service or the record-attribute rules outside comments and strings (planted control).
/// Y4. W6 analog: no "hvac_refrigerant" string literal and no "refrigerant" literal in backend/src/Wrenchwell.Modules.* C# (comments excluded),
///     the area constant Areas.Refrigerant being the one allowed declaration.
/// Y5. Baseline grants (RR27): the Technician holds exactly (A.Refrigerant, [View, Create]); no other non-Administrator, non-Auditor baseline
///     role names A.Refrigerant; refrigerant.sign and refrigerant.accept_history are template-only.
/// Y6. Routes: every mapping in an Api file of the refrigerant routes (and each "/content/adopt" mapping) carries .Requires, and each POST of
///     them RequiresOperationId.
/// Y7. Events (spec 7, Developer F1357): each R1 event is a string constant of backend/src C# and a backticked row of docs/audit/event-catalog.md.
/// Y8. No caller of the adopt, post or decision services in the Worker, Imports or Automation projects.
/// Y9. Exact numbers: no double/float in Wrenchwell.Modules.Refrigerant* or Data/HandWritten/Run14*.cs; the lb unit has scale 4.
/// </summary>
public sealed partial class Run14RoundR1Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    public static string HvacFile => Path.Combine(Src, "Wrenchwell.Packs.Content", "hvac_refrigerant", "hvac_refrigerant.pack.json");

    private static readonly string[] Excluded = ["bin", "obj", "node_modules"];

    public static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    /// <summary>Comments and string literals (regular, verbatim, interpolated text and raw) removed.</summary>
    public static string StripCommentsAndStrings(string cs) =>
        Regex.Replace(StripComments(cs), "\"\"\".*?\"\"\"|@\"(?:[^\"]|\"\")*\"|\\$?\"(?:[^\"\\\\\\n]|\\\\.)*\"|'(?:[^'\\\\\\n]|\\\\.)'", "\"\"", RegexOptions.Singleline);

    public static IEnumerable<string> Files(string root, string pattern) =>
        !Directory.Exists(root) ? [] :
        Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static JsonObject Hvac()
    {
        Assert.True(File.Exists(HvacFile), $"RC1: the shipped HVAC and refrigerant content file exists: {HvacFile}");
        return (JsonNode.Parse(File.ReadAllText(HvacFile)) as JsonObject)!;
    }

    private static JsonObject[] Items(JsonObject root, string key) => root["content"]?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    // ------------------------------------------------------------------------------------------- Y1 (spec 2.2, 13)

    public static TheoryData<string> R1Migrations() => new() { "M223", "M224", "M225", "M226" };

    [Theory] // spec 13 / Y1: M223 to M226 are Migrations.cs classes (Group) and migrations.lock.json lines
    [MemberData(nameof(R1Migrations))]
    public void Migrations_GivenR1Group_WhenLockAndMigrationsRead_ThenRegistered(string group)
    {
        var migrations = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")) ?? string.Empty;
        Assert.Matches(new Regex($@"Group\s*=>\s*""{group}"""), migrations);
        Assert.Matches(new Regex($@"\[Migration\(""2026\d{{4}}000{group[1..]}_{group}_\w+""\)\]"), migrations);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject(), p => p.Name.StartsWith($"Wrenchwell.Data.Migrations.Sql.{group}_", StringComparison.Ordinal));
    }

    [Fact] // spec 2.2 / Y1: app.refrigerant_transaction is a SchemaCatalogExtras row of group M226 (org_id, FORCE RLS), a system-seed record type (purge false, regulated) and in the data dictionary
    public void REF09_GivenTransactionTable_WhenCatalogSeedAndDictionaryRead_ThenRegistered()
    {
        var extras = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs")) ?? string.Empty;
        Assert.Matches(new Regex(@"new\(\s*""app""\s*,\s*""refrigerant_transaction""\s*,\s*""M226""\s*,\s*true\s*,\s*true"), extras);
        using var seed = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var hit = seed.RootElement.GetProperty("record_types").EnumerateArray()
            .Where(t => t.TryGetProperty("table", out var tb) && tb.GetString() == "app.refrigerant_transaction").ToList();
        Assert.True(hit.Count == 1, $"one system-seed record type on app.refrigerant_transaction (F1310), found {hit.Count}");
        Assert.Equal("refrigerant_transaction", hit[0].GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.False, hit[0].GetProperty("purge").ValueKind);
        Assert.Equal(JsonValueKind.True, hit[0].GetProperty("regulated").ValueKind);
        var dictionary = ReadOrNull(Path.Combine(RepoRoot, "docs", "data-dictionary", "app.md")) ?? string.Empty;
        Assert.Contains("refrigerant_transaction", dictionary, StringComparison.Ordinal);
        foreach (var column in new[] { "performer_user_id", "performer_cert", "supervisor_user_id", "stamp_flags", "quantity_lb", "service_date", "recorded_at" })
            Assert.Contains(column, dictionary, StringComparison.Ordinal);
    }

    [Fact] // spec 8.7: the new table falls under the complete tenant export (ExportExclusions unchanged)
    public void RS7_GivenExportExclusions_WhenRead_ThenTransactionTableExported() =>
        Assert.False(Wrenchwell.Modules.Exports.ExportExclusions.Excludes("app.refrigerant_transaction"), "app.refrigerant_transaction is part of the tenant export");

    // ------------------------------------------------------------------------------------------- Y2 (spec 5, REF-08-AC4)

    [Fact] // REF-02 / Y2: the shipped file validates clean through PackManifestValidator; pack and content version 1.0.0 (F1304), unverified with a reason, strictCitations, the pack's starter label
    public void REF02_GivenShippedFile_WhenValidated_ThenCleanAndUnverified()
    {
        var root = Hvac();
        var schema = new PackManifestSchema(new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal), new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal));
        var result = PackManifestValidator.Validate("hvac_refrigerant.pack.json", Encoding.UTF8.GetBytes(root.ToJsonString()), schema, PackSource.Folder);
        Assert.True(result.Problems.Count == 0, "the shipped file validates clean: " + string.Join(" | ", result.Problems.Select(p => $"{p.Path}: {p.Message}")));
        Assert.Equal("hvac_refrigerant", (string?)root["pack"]?["code"]);
        // Run 14 R2 (disclosed edit, F1374; RC1): the file is cumulative, one version per round from 1.0.0; the pack and content versions stay equal
        Assert.True(Version.Parse((string?)root["pack"]?["version"] ?? "0.0") >= new Version(1, 0, 0), "pack version from 1.0.0");
        Assert.Equal((string?)root["pack"]?["version"], (string?)root["content"]?["version"]);
        Assert.Equal("unverified", (string?)root["content"]?["contentStatus"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)root["content"]?["unverifiedReason"]), "the unverified reason is stated");
        Assert.True((bool?)root["content"]?["strictCitations"] == true, "strictCitations");
        Assert.False(string.IsNullOrWhiteSpace((string?)root["content"]?["starterLabel"]), "the pack's starter label");
    }

    /// <summary>Y2: the attribute codes missing one of the two protected marks (empty = both marks for every protected attribute).</summary>
    public static List<string> MarkFindings(JsonObject root)
    {
        var findings = new List<string>();
        var cls = Items(root, "asset_classes").FirstOrDefault(c => (string?)c["code"] == "refrigerant_appliance");
        if (cls is null) return ["no asset class refrigerant_appliance"];
        // Run 14 R5 (H25, disclosed amendment): the ALD attributes are protected by the refrigerant_ald class (spec R5 2.3): every class of the file counts
        var fields = Items(root, "asset_classes").SelectMany(c => (c["pack_config"]?["protected_fields"] as JsonArray) ?? []).Select(n => (string?)n).OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        foreach (var a in Items(root, "attribute_definitions"))
        {
            var code = (string?)a["code"] ?? string.Empty;
            var marked = (bool?)a["protected"] == true;
            var listed = fields.Contains("attribute:" + code);
            if (marked != listed) findings.Add($"{code}: protected {marked} but protected_fields lists it {listed}");
        }

        return findings;
    }

    private static readonly string[] Protected =
        ["ref_rule_set", "ref_category", "ref_refrigerant_type", "ref_substance_class", "ref_gwp", "ref_gwp_source", "ref_excluded_subsector", "ref_full_charge", "ref_charge_method",
         "ref_charge_range_low", "ref_charge_range_high"];

    [Fact] // REF-08-AC4 / RR2 / Y2: every protected attribute carries both marks; the eleven R1 attributes are protected; a planted copy missing protected_fields for ref_full_charge is found
    public void REF08_AC4_GivenShippedAndPlanted_WhenMarksRead_ThenBothMarksRequired()
    {
        var root = Hvac();
        Assert.Empty(MarkFindings(root));
        var defs = Items(root, "attribute_definitions").ToDictionary(a => (string?)a["code"] ?? string.Empty);
        foreach (var code in Protected)
        {
            Assert.True(defs.TryGetValue(code, out var d), $"attribute {code} is shipped");
            Assert.True((bool?)d!["protected"] == true, $"{code} is protected:true");
            Assert.True((bool?)d["effective_dated"] == true, $"{code} is effective-dated (spec 2.4)");
        }

        var planted = (JsonNode.Parse(root.ToJsonString()) as JsonObject)!;
        var pf = (Items(planted, "asset_classes").First(c => (string?)c["code"] == "refrigerant_appliance")["pack_config"]!["protected_fields"] as JsonArray)!;
        pf.Remove(pf.First(n => (string?)n == "attribute:ref_full_charge"));
        Assert.Contains(MarkFindings(planted), f => f.StartsWith("ref_full_charge:", StringComparison.Ordinal));
    }

    [Fact] // REF-04 / spec 2.6: the class has NO required fields, the action verbs create, edit_identification and edit_protected, the positive attributes and portable false
    public void REF04_GivenShippedClass_WhenRead_ThenQuickCreatableWithClassVerbs()
    {
        var cls = Items(Hvac(), "asset_classes").FirstOrDefault(c => (string?)c["code"] == "refrigerant_appliance");
        Assert.True(cls is not null, "class refrigerant_appliance is shipped");
        var cfg = cls!["pack_config"]!;
        Assert.True(cfg["required_fields"] is null || (cfg["required_fields"] as JsonArray)!.Count == 0, "no required fields (quick create works, RR1)");
        Assert.Equal("refrigerant.create", (string?)cfg["action_verbs"]?["create"]);
        Assert.Equal("refrigerant.edit", (string?)cfg["action_verbs"]?["edit_identification"]);
        Assert.Equal("refrigerant.administer", (string?)cfg["action_verbs"]?["edit_protected"]);
        var positive = (cfg["positive_attributes"] as JsonArray)?.Select(n => (string?)n).ToList() ?? [];
        foreach (var p in new[] { "ref_full_charge", "ref_charge_range_low", "ref_charge_range_high" }) Assert.Contains(p, positive);
        Assert.True((bool?)cls["portable"] != true, "portable false");
    }

    [Fact] // REF-01-AC2 / spec 5.2: the notice refrigerant_applicability v1 carries five statements (counsel to confirm), not_read statements and a turns_on list of {code, label}
    public void REF01_AC2_GivenShippedNotice_WhenRead_ThenStatementsTurnsOnAndNotRead()
    {
        var notice = Items(Hvac(), "notices").FirstOrDefault(n => (string?)n["code"] == "refrigerant_applicability");
        Assert.True(notice is not null, "notice refrigerant_applicability is shipped");
        Assert.Equal(1, (int?)notice!["version"]);
        var statements = (notice["statements"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        var main = statements.Where(s => ((string?)s["group"] ?? "statement") == "statement").ToList();
        Assert.Equal(5, main.Count);
        Assert.All(main, s => Assert.True((bool?)s["counsel_to_confirm"] == true, "counsel to confirm: " + s.ToJsonString()));
        Assert.Contains(statements, s => (string?)s["group"] == "not_read");
        var turnsOn = (notice["turns_on"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        Assert.True(turnsOn.Count >= 8, $"the turns_on list names the R1 behaviours ({turnsOn.Count})");
        Assert.All(turnsOn, t => Assert.False(string.IsNullOrWhiteSpace((string?)t["code"]) || string.IsNullOrWhiteSpace((string?)t["label"]), "turns_on {code, label}: " + t.ToJsonString()));
    }

    [Fact] // REF-01-AC2 / spec 6: the lazy refrigerant routes host the shared notice component with data.noticeCode 'refrigerant_applicability'
    public void REF01_GivenRefrigerantRoutes_WhenRead_ThenNoticeRouteCarriesNoticeCode()
    {
        var routes = ReadOrNull(Path.Combine(RepoRoot, "frontend", "src", "app", "features", "refrigerant", "refrigerant.routes.ts"));
        Assert.True(routes is not null, "the lazy refrigerant routes exist");
        var code = StripComments(routes!);
        Assert.Matches(new Regex(@"path\s*:\s*'notice'"), code);
        Assert.Matches(new Regex(@"noticeCode\s*:\s*'refrigerant_applicability'"), code);
    }

    // ------------------------------------------------------------------------------------------- Y3 NoSourceNumbersInCode (REF-02-AC4)

    private static readonly string[] SourceNumbers = ["15", "20", "30", "50", "53", "120", "125", "180", "270", "365"];

    /// <summary>Y3: "file:line token" of every source number outside comments and strings (empty = clean).</summary>
    public static List<string> SourceNumberHits(IEnumerable<(string Path, string Text)> files)
    {
        var hits = new List<string>();
        foreach (var (path, text) in files)
        {
            var lines = StripCommentsAndStrings(text).Split('\n');
            for (var i = 0; i < lines.Length; i++)
                foreach (Match m in Regex.Matches(lines[i], @"(?<![\w.])(\d+)(?![\w.])"))
                    if (SourceNumbers.Contains(m.Groups[1].Value)) hits.Add($"{path}:{i + 1} {m.Groups[1].Value}");
        }

        return hits;
    }

    private static List<(string Path, string Text)> SourceNumberScope()
    {
        var files = Directory.GetDirectories(Src, "Wrenchwell.Modules.Refrigerant*").SelectMany(d => Files(d, "*.cs"))
            .Concat(Files(Path.Combine(Src, "Wrenchwell.Modules.Config"), "*Adopt*.cs"))
            .Concat(Files(Path.Combine(Src, "Wrenchwell.Modules.Retention"), "*AttributeApply*.cs"))
            .Distinct().Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))).ToList();
        return files;
    }

    [Fact] // REF-02-AC4 / Y3: no source number in the C# of the Refrigerant projects, the adopt service and the record-attribute rules
    public void REF02_AC4_GivenRefrigerantCode_WhenScanned_ThenNoSourceNumbers()
    {
        var files = SourceNumberScope();
        Assert.Contains(files, f => f.Path.StartsWith("Wrenchwell.Modules.Refrigerant" + Path.DirectorySeparatorChar, StringComparison.Ordinal)); // detector control
        Assert.Contains(files, f => f.Path.Contains("Adopt", StringComparison.Ordinal));
        var hits = SourceNumberHits(files);
        Assert.True(hits.Count == 0, "source numbers in code: " + string.Join(", ", hits));
    }

    [Fact] // REF-02-AC4 / Y3 control: a planted file with 15 and 53 is found; the same numbers in a comment, a string, an identifier or a decimal are not
    public void REF02_AC4_Control_GivenPlantedNumbers_WhenScanned_ThenFound()
    {
        (string, string)[] planted =
        [
            ("Planted.cs", "public static class P { public static bool Covered(decimal lb, decimal gwp) => lb >= 15 && gwp > 53; }"),
            ("Clean.cs", "// 15 lb and 53 in a comment\npublic static class C { public const string T = \"30 days\"; public static int X15 = 1; public static decimal Y = 0.0625m; }"),
        ];
        var hits = SourceNumberHits(planted);
        Assert.Equal(["Planted.cs:1 15", "Planted.cs:1 53"], hits);
    }

    // ------------------------------------------------------------------------------------------- Y4 (W6 analog)

    [Fact] // RS roles / Y4: no "hvac_refrigerant" and no "refrigerant" string literal in backend/src/Wrenchwell.Modules.* C# except the area constant Areas.Refrigerant
    public void RR1_GivenCoreModules_WhenScanned_ThenNoPackIdLiteral()
    {
        var bad = new List<string>();
        foreach (var dir in Directory.GetDirectories(Src, "Wrenchwell.Modules.*"))
        {
            foreach (var f in Files(dir, "*.cs"))
            {
                var lines = StripComments(File.ReadAllText(f)).Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    var l = lines[i];
                    if (l.Contains("\"hvac_refrigerant\"", StringComparison.Ordinal)) bad.Add($"{Path.GetRelativePath(Src, f)}:{i + 1} hvac_refrigerant");
                    if (!l.Contains("\"refrigerant\"", StringComparison.Ordinal)) continue;
                    if (Regex.IsMatch(l, @"const\s+string\s+Refrigerant\s*=\s*""refrigerant""") && Path.GetFileName(f) == "AccessContracts.cs") continue;
                    bad.Add($"{Path.GetRelativePath(Src, f)}:{i + 1} refrigerant");
                }
            }
        }

        Assert.True(bad.Count == 0, "a pack-id literal in core code: " + string.Join(", ", bad));
        Assert.Matches(new Regex(@"const\s+string\s+Refrigerant\s*=\s*""refrigerant"""),
            ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Access.Contracts", "AccessContracts.cs")) ?? string.Empty);
    }

    // ------------------------------------------------------------------------------------------- Y5 (RR27, spec 2.5)

    [Fact] // RR27 / Y5: the Technician baseline holds exactly refrigerant view and create; Operator and Driver, Storeroom and Requester hold no refrigerant grant; sign and accept_history are template-only
    public void RR27_GivenTenantProvisioning_WhenRead_ThenBaselineGrantsPinned()
    {
        var src = StripComments(ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Tenancy", "TenantProvisioning.cs")) ?? string.Empty);
        var starts = Regex.Matches(src, @"\[BaselineRoles\.(\w+)\]\s*=\s*\(").Select(m => (Role: m.Groups[1].Value, At: m.Index)).ToList();
        Assert.True(starts.Count >= 5, $"the baseline role definitions are found ({starts.Count})");
        string Block(string role)
        {
            var i = starts.FindIndex(s => s.Role == role);
            Assert.True(i >= 0, $"baseline role {role} is defined");
            var end = i + 1 < starts.Count ? starts[i + 1].At : src.IndexOf("AllAreas()", starts[i].At, StringComparison.Ordinal);
            return src[starts[i].At..(end > starts[i].At ? end : src.Length)];
        }

        var tech = Regex.Matches(Block("Technician"), @"\(A\.Refrigerant\s*,\s*\[([^\]]*)\]\)").Select(m => Regex.Replace(m.Groups[1].Value, @"\s+", string.Empty)).ToList();
        Assert.Equal(["View,Create"], tech);
        foreach (var role in new[] { "OperatorDriver", "Storeroom", "Requester" }) Assert.DoesNotContain("A.Refrigerant", Block(role), StringComparison.Ordinal);
        foreach (var role in starts.Select(s => s.Role).Where(r => r is "Planner" or "Supervisor")) Assert.DoesNotContain("A.Refrigerant", Block(role), StringComparison.Ordinal);

        var access = StripComments(ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Access.Contracts", "AccessContracts.cs")) ?? string.Empty);
        var templateOnly = Regex.Match(access, @"class\s+TemplateOnlyPermissions.*?\};", RegexOptions.Singleline).Value;
        Assert.Contains("{Areas.Refrigerant}.{Actions.Sign}", templateOnly, StringComparison.Ordinal);
        Assert.Contains("{Areas.Refrigerant}.{Actions.AcceptHistory}", templateOnly, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Y6 (spec 4.2)

    private static List<string> Segments(string text)
    {
        var starts = Regex.Matches(text, @"\.Map(Get|Post|Put|Patch|Delete)\(").Select(m => m.Index).ToList();
        return [.. starts.Select((s, i) => text[s..(i + 1 < starts.Count ? starts[i + 1] : text.Length)])];
    }

    [Fact] // spec 4.2 / Y6: every refrigerant mapping and every /content/adopt mapping carries .Requires; each POST of them RequiresOperationId
    public void Routes_GivenRefrigerantAndAdoptRoutes_WhenScanned_ThenRequiresAndOperationId()
    {
        var api = Files(Path.Combine(Src, "Wrenchwell.Api"), "*.cs").Select(f => StripComments(File.ReadAllText(f))).ToList();
        var refrigerant = api.Where(t => t.Contains("\"/refrigerant", StringComparison.Ordinal)).SelectMany(Segments).ToList();
        var adopt = api.SelectMany(Segments).Where(s => Regex.IsMatch(s, @"^\.Map\w+\(\s*""[^""]*/content/adopt")).ToList();
        foreach (var path in new[] { "/transactions", "/appliances", "/provisional-clocks", "/content-summary" })
            Assert.True(refrigerant.Any(s => s.Contains('"' + path, StringComparison.Ordinal) || s.Contains("/refrigerant" + path, StringComparison.Ordinal)), $"a refrigerant route {path} is mapped");
        Assert.True(adopt.Count >= 2, $"the adopt preview and adopt routes are mapped ({adopt.Count})");
        foreach (var seg in refrigerant.Concat(adopt))
        {
            Assert.Contains(".Requires(", seg, StringComparison.Ordinal);
            if (seg.StartsWith(".MapPost(", StringComparison.Ordinal)) Assert.Contains("RequiresOperationId(", seg, StringComparison.Ordinal);
        }
    }

    // ------------------------------------------------------------------------------------------- Y7 (spec 7)

    public static readonly string[] Events =
    [
        "config.pack_content.adopted", "config.pack_content.adopt_refused", "workorders.clock.provisional_started", "workorders.clock.provisional_decided",
        "refrigerant.transaction.posted", "refrigerant.transaction.late_entry", "refrigerant.appliance.inline_created",
        "records.packrecord.attributes_applied", // Developer F1357 (spec 7 #8 named refrigerant.retrofit.applied)
        "inventory.unit.scale_raised", "records.attribute.choices_added",
    ];

    public static TheoryData<string> EventData() => new(Events);

    private static readonly Lazy<string> SourceText = new(() =>
        string.Join("\n", Directory.GetDirectories(Src).Where(d => Path.GetFileName(d) != "Wrenchwell.Packs.Content").SelectMany(d => Files(d, "*.cs")).Select(f => StripComments(File.ReadAllText(f)))));

    [Theory] // spec 7 / Y7: each R1 event has three segments, is a string constant of backend/src C# and a backticked row of the event catalog
    [MemberData(nameof(EventData))]
    public void Events_GivenR1Event_WhenScanned_ThenConstantAndCatalogRow(string name)
    {
        Assert.Equal(3, name.Split('.').Length);
        Assert.Matches(new Regex($@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(name)}"""), SourceText.Value);
        Assert.Contains($"`{name}`", ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")) ?? string.Empty, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Y8 (RS identity)

    public static TheoryData<string> Callers() => new() { "Wrenchwell.Worker", "Wrenchwell.Modules.Imports", "Wrenchwell.Modules.Automation" };

    [Theory] // RS identity / Y8: no caller of the adopt, post or decision services in the Worker, Imports or Automation projects
    [MemberData(nameof(Callers))]
    public void RS4_GivenNonPersonProjects_WhenScanned_ThenNoAdoptPostOrDecisionCaller(string project)
    {
        var dir = Path.Combine(Src, project);
        Assert.True(Directory.Exists(dir), $"{dir} exists");
        var bad = new List<string>();
        foreach (var f in Files(dir, "*.cs"))
        {
            var code = StripComments(File.ReadAllText(f));
            foreach (var token in new[] { "PackContentAdoptService", "RefrigerantTransactionService", "RefrigerantProvisionalService", "ProvisionalDecisionRequest", "PostRefrigerantTransaction" })
                if (code.Contains(token, StringComparison.Ordinal)) bad.Add($"{Path.GetRelativePath(Src, f)}: {token}");
        }

        Assert.True(bad.Count == 0, "non-person projects call a person-only service: " + string.Join(", ", bad));
    }

    // ------------------------------------------------------------------------------------------- Y9 (RR5, RR7, F1312)

    [Fact] // RR5 / RR7 / Y9: no double or float in Wrenchwell.Modules.Refrigerant* or Data/HandWritten/Run14*.cs (both read: detector control)
    public void RR7_GivenRefrigerantSources_WhenScanned_ThenNoFloatingPoint()
    {
        var files = Directory.GetDirectories(Src, "Wrenchwell.Modules.Refrigerant*").SelectMany(d => Files(d, "*.cs"))
            .Concat(Files(Path.Combine(Src, "Wrenchwell.Data", "HandWritten"), "Run14*.cs")).Select(f => (Path: Path.GetRelativePath(Src, f), Text: File.ReadAllText(f))).ToList();
        Assert.Contains(files, f => f.Path.StartsWith("Wrenchwell.Modules.Refrigerant", StringComparison.Ordinal));
        Assert.Contains(files, f => f.Path.Contains("Run14", StringComparison.Ordinal));
        var hits = Run9RoundR1CalcTests.FloatHits(files);
        Assert.True(hits.Count == 0, "binary floating point in: " + string.Join(", ", hits));
    }

    [Fact] // spec 2.7 / Y9: the baseline unit lb has scale 4 (one ounce, 0.0625 lb, is exact); oz stays 3
    public void F5_GivenInventoryBaseline_WhenRead_ThenLbScaleFour()
    {
        var code = StripComments(ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Inventory", "InventoryBaseline.cs")) ?? string.Empty);
        Assert.Matches(new Regex(@"\(\s*""lb""\s*,\s*""[^""]*""\s*,\s*""[^""]*""\s*,\s*4\s*\)"), code);
        Assert.Matches(new Regex(@"\(\s*""oz""\s*,\s*""[^""]*""\s*,\s*""[^""]*""\s*,\s*3\s*\)"), code);
    }

    [Fact] // F1311 / spec 8.4: the Run 6 isolation-coverage scan reads the Run14 folder (the disclosed amendment) and a Run14 *Isolation* class with NC1_ and NC2_ names refrigerant_transaction
    public void F1311_GivenRun6Scan_WhenRead_ThenRun14FolderCovered()
    {
        var scan = ReadOrNull(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "Run6RoundR1ReportingTests.cs")) ?? string.Empty;
        Assert.Matches(new Regex(@"new\[\]\s*\{[^}]*""Run13""\s*,\s*""Run14""[^}]*\}"), scan);
        var dir = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", "Run14");
        var classes = Files(dir, "*.cs").Select(File.ReadAllText).Where(t => Regex.IsMatch(t, @"\bclass\s+\w*Isolation\w*\b") && t.Contains("NC1_", StringComparison.Ordinal)
            && t.Contains("NC2_", StringComparison.Ordinal)).ToList();
        Assert.Contains(classes, c => c.Contains("\"refrigerant_transaction\"", StringComparison.Ordinal));
    }
}
