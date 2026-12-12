using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13 R1 (QA, red first): structural checks of the Fleet vehicle record and foundations (FLT-08, 09, 10, 12 to 17, 56, 57; Functional Spec
/// Fleet R1 sections 2, 5, 7, 8, 9; build contract r1_contract.md items 1, 11, 18, 19, 20). Missing files make a test FAIL with a message, never
/// throw unhandled. QA decisions (each lives here once; the Developer honours them or raises them):
/// W1. FleetPackStructureOnly: backend/src/Wrenchwell.Packs.Content/fleet/fleet.pack.json and frontend/src/app/core/strings/fleet.ts carry no
///     "396." section number, no "appendix A" and no claim word ("compliant", "compliance", "certified compliant") outside a property named
///     citation; free text stays within 400 characters; the Fleet starter objects carry the Fleet label; the Safety files still pass the Run 12
///     scan (negative control: SafetyPackStructureOnlyTests.Scan).
/// W2. The baseline Operator and Driver grants are pinned: exactly assets.view, meters.view and create, requests.view and create,
///     comments.view, checklists.execute (TenantProvisioning.cs) and no fleet.* or pack_records.* anywhere a baseline upgrade adds verbs to it.
/// W3. Events: the ten R1 events are string constants of backend/src C# (contract 19: the module Events classes) and backticked rows of
///     docs/audit/event-catalog.md.
/// W4. asset_disposal_decision: a system-seed record type (or a docs/audit/table-registration.md row), a SchemaCatalogExtras row of group M212,
///     a migrations.lock.json entry and a Migrations.cs class for M212.
/// W5. No caller of the dispose, protected-field or pack-switch services in the Worker, Imports or Automation projects.
/// W6. No "fleet" pack-id string literal in backend/src/Wrenchwell.Modules.* C# (comments excluded; Wrenchwell.Packs.Content excluded); the
///     permission area constant Areas.Fleet = "fleet" (an area name, not a pack id) is the single allowed declaration.
/// W7. The new routes carry .Requires; fleet.routes.ts hosts the notice with data.noticeCode 'fleet_applicability' (FLT-08-AC3).
/// </summary>
public sealed partial class Run13RoundR1Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string FleetFile => Path.Combine(Src, "Wrenchwell.Packs.Content", "fleet", "fleet.pack.json");

    private static string FleetStrings => Path.Combine(RepoRoot, "frontend", "src", "app", "core", "strings", "fleet.ts");

    private static string FleetRoutes => Path.Combine(RepoRoot, "frontend", "src", "app", "features", "fleet", "fleet.routes.ts");

    private const string FleetStarterLabel = "starter, review by your fleet manager";

    private static readonly string[] Excluded = ["bin", "obj", "node_modules"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> Files(string root, string pattern) =>
        !Directory.Exists(root) ? [] :
        Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    [GeneratedRegex(@"\b396\.\d+", RegexOptions.CultureInvariant)]
    private static partial Regex SectionPattern();

    [GeneratedRegex(@"\bappendix\s+A\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AppendixPattern();

    private static readonly string[] ClaimWords = ["compliant", "compliance", "certified compliant"];

    /// <summary>W1: the findings of a Fleet-shaped JSON tree (empty = clean).</summary>
    public static List<string> FleetScan(string file, JsonElement root)
    {
        var findings = new List<string>();

        void Walk(JsonElement e, string path, string? property)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    if (e.TryGetProperty("starter", out var st) && st.ValueKind == JsonValueKind.True
                        && !(e.TryGetProperty("starter_label", out var sl) && sl.ValueKind == JsonValueKind.String && sl.GetString() == FleetStarterLabel))
                        findings.Add($"{file}: {path}.starter_label must read: {FleetStarterLabel}");
                    foreach (var p in e.EnumerateObject()) Walk(p.Value, path.Length == 0 ? p.Name : $"{path}.{p.Name}", p.Name);
                    break;
                case JsonValueKind.Array:
                    var i = 0;
                    foreach (var item in e.EnumerateArray()) Walk(item, $"{path}[{i++}]", property);
                    break;
                case JsonValueKind.String:
                    var s = e.GetString()!;
                    if (s.Length > 400) findings.Add($"{file}: {path} is longer than 400 characters");
                    if (property == "citation") break;
                    if (SectionPattern().IsMatch(s)) findings.Add($"{file}: {path} carries a 396. section number outside citation");
                    if (AppendixPattern().IsMatch(s)) findings.Add($"{file}: {path} carries an appendix A reference outside citation");
                    foreach (var w in ClaimWords)
                        if (s.Contains(w, StringComparison.OrdinalIgnoreCase)) findings.Add($"{file}: {path} carries the claim word \"{w}\"");
                    break;
            }
        }

        Walk(root, string.Empty, null);
        return findings;
    }

    /// <summary>W1: the findings of a TypeScript strings file (comments removed; string literals scanned).</summary>
    public static List<string> StringsScan(string file, string ts)
    {
        var findings = new List<string>();
        var code = StripComments(ts);
        foreach (Match m in Regex.Matches(code, @"'(?:[^'\\]|\\.)*'|""(?:[^""\\]|\\.)*""|`(?:[^`\\]|\\.)*`"))
        {
            var s = m.Value;
            if (SectionPattern().IsMatch(s)) findings.Add($"{file}: {s} carries a 396. section number");
            if (AppendixPattern().IsMatch(s)) findings.Add($"{file}: {s} carries an appendix A reference");
            foreach (var w in ClaimWords)
                if (s.Contains(w, StringComparison.OrdinalIgnoreCase)) findings.Add($"{file}: {s} carries the claim word \"{w}\"");
        }

        return findings;
    }

    // ------------------------------------------------------------------------------------------- W1 (FLT-10-AC3, FLT-08-AC3, FLT-09)

    [Fact] // FLT-10-AC3 / W1: the shipped Fleet file carries no 396. number, no appendix A and no claim word outside citation; Fleet starters carry the Fleet label
    public void FLT10_AC3_GivenFleetPackFile_WhenScanned_ThenStructureOnly()
    {
        Assert.True(File.Exists(FleetFile), $"contract 1: the shipped Fleet content file exists: {FleetFile}");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(FleetFile));
        var findings = FleetScan("fleet.pack.json", doc.RootElement);
        Assert.True(findings.Count == 0, "Fleet content is structure only:\n" + string.Join("\n", findings));
        Assert.Equal("fleet", doc.RootElement.GetProperty("pack").GetProperty("code").GetString());
        Assert.Equal(FleetStarterLabel, doc.RootElement.GetProperty("content").GetProperty("starterLabel").GetString());
    }

    [Fact] // FLT-10-AC3 / FLT-08 design / W1: the Fleet UI strings carry no 396. number, no appendix A and no claim word
    public void FLT10_AC3_GivenFleetStrings_WhenScanned_ThenNoStandardsTextNoClaim()
    {
        var ts = ReadOrNull(FleetStrings);
        Assert.True(ts is not null, $"the Fleet strings file exists: {FleetStrings}");
        var findings = StringsScan("fleet.ts", ts!);
        Assert.True(findings.Count == 0, string.Join("\n", findings));
    }

    [Fact] // FLT-10-AC3 negative control: every shipped Safety file still passes the Run 12 structure-only scan, and the Fleet scanner finds planted violations
    public void FLT10_AC3_GivenSafetyFilesAndPlanted_WhenScanned_ThenSafetyCleanAndPlantedFound()
    {
        string[] keys =
        [
            "ruleSets", "record_types", "packet_required_items", "attribute_definitions", "transaction_types", "signature_meanings", "identity_verification_methods",
            "certification_types", "signature_slot_rules", "status_clearance_rules", "identity", "notices", "flag_definitions", "record_layouts", "document_kinds",
            "qualification_requirements", "notification_types", "role_templates", "permit_templates", "clock_templates", "review_task_templates", "checklist_templates",
            "asset_classes", "pm_definitions", "visibility_rules", "dashboard_tiles", "report_definitions", "config_lists",
        ];
        var safety = Files(Path.Combine(Src, "Wrenchwell.Packs.Content", "safety"), "*.pack.json").ToList();
        Assert.NotEmpty(safety);
        var findings = safety.SelectMany(f =>
        {
            using var d = JsonDocument.Parse(File.ReadAllBytes(f));
            return SafetyPackStructureOnlyTests.Scan(Path.GetFileName(f), d.RootElement.Clone(), keys).Concat(FleetScanWithoutLabel(f, d.RootElement.Clone()));
        }).ToList();
        Assert.True(findings.Count == 0, "Safety files still pass:\n" + string.Join("\n", findings));

        using var planted = JsonDocument.Parse("""
            { "pack": { "code": "qa_planted_fleet" }, "content": { "citation": "396.11(a); appendix A of part 396",
              "notices": [ { "citation": "396.3(b)", "statements": [ { "text": "see 396.11(a)(1)(iii) for the list" }, { "text": "Appendix A: brake lining table" },
                { "text": "This fleet is compliant" } ] } ],
              "checklist_templates": [ { "code": "x", "starter": true, "starter_label": "starter, review by your safety person" } ] } }
            """);
        var hits = FleetScan("planted.pack.json", planted.RootElement);
        foreach (var expected in new[] { "396. section number", "appendix A reference", "claim word \"compliant\"", "starter_label must read" })
            Assert.Contains(hits, h => h.Contains(expected, StringComparison.Ordinal));
        Assert.DoesNotContain(hits, h => h.Contains("content.citation", StringComparison.Ordinal) || h.Contains("notices[0].citation", StringComparison.Ordinal));
        Assert.NotEmpty(StringsScan("planted.ts", "export const a = 'see 396.11 for details'; // 396.3 in a comment is fine\nexport const b = `fully compliant`;"));
        Assert.Empty(StringsScan("clean.ts", "// compliant in a comment\nexport const a = 'Valid through';"));
    }

    /// <summary>The Fleet scan without the Fleet starter-label rule (a Safety file keeps its own label).</summary>
    private static IEnumerable<string> FleetScanWithoutLabel(string file, JsonElement root) =>
        FleetScan(Path.GetFileName(file), root).Where(f => !f.Contains("starter_label must read", StringComparison.Ordinal) && !f.Contains("\"compliance\"", StringComparison.Ordinal));

    [Fact] // FLT-08-AC3 / W7: the lazy Fleet routes host the shared notice component on path notice with data.noticeCode 'fleet_applicability'
    public void FLT08_AC3_GivenFleetRoutes_WhenRead_ThenNoticeRouteCarriesNoticeCode()
    {
        var routes = ReadOrNull(FleetRoutes);
        Assert.True(routes is not null, $"the lazy Fleet routes exist: {FleetRoutes}");
        var code = StripComments(routes!);
        Assert.Matches(new Regex(@"path\s*:\s*'notice'"), code);
        Assert.Matches(new Regex(@"noticeCode\s*:\s*'fleet_applicability'"), code);
    }

    // ------------------------------------------------------------------------------------------- W2 (FLT-57-AC2)

    [Fact] // FLT-57-AC2 / W2: the baseline Operator and Driver grants are exactly the five pinned area verbs; no fleet.* and no pack_records.*
    public void FLT57_AC2_GivenTenantProvisioning_WhenRead_ThenOperatorDriverGrantsPinned()
    {
        var path = Path.Combine(Src, "Wrenchwell.Modules.Tenancy", "TenantProvisioning.cs");
        var src = ReadOrNull(path);
        Assert.True(src is not null, $"{path} exists");
        var code = StripComments(src!);
        // the grant list ends at the first "])" whose "]" follows a ")" (the inner verb lists end in "])" followed by a comma)
        var m = Regex.Match(code, @"\[BaselineRoles\.OperatorDriver\]\s*=\s*\(\s*""[^""]*""\s*,\s*\[(?<grants>.*?\))\]\s*\)", RegexOptions.Singleline);
        Assert.True(m.Success, "the Operator and Driver definition is found in TenantProvisioning.cs");
        var grants = Regex.Replace(m.Groups["grants"].Value, @"\s+", string.Empty);
        Assert.Equal("(A.Assets,[View]),(A.Meters,[View,Create]),(A.Requests,[View,Create]),(A.Comments,[View]),(A.Checklists,[Execute])", grants);
        foreach (var line in code.Split('\n').Where(l => l.Contains("OperatorDriver", StringComparison.Ordinal)))
        {
            Assert.DoesNotContain("A.Fleet", line, StringComparison.Ordinal);
            Assert.DoesNotContain("A.PackRecords", line, StringComparison.Ordinal);
        }
    }

    // ------------------------------------------------------------------------------------------- W3 (spec 7, contract 19)

    public static readonly string[] Events =
    [
        "assets.assetclass.pack_provisioned", "assets.assetclass.pack_config_updated", "assets.vehicle.identification_changed", "assets.vehicle.ownership_changed",
        "assets.protectedfield.changed", "assets.protectedfield.refused", "assets.disposal.blocked", "assets.disposal.decision_recorded", "assets.meter.class_provisioned",
        "meters.reading.recorded_from_record",
    ];

    public static TheoryData<string> EventData()
    {
        var data = new TheoryData<string>();
        foreach (var e in Events) data.Add(e);
        return data;
    }

    private static readonly Lazy<string> SourceText = new(() =>
        string.Join("\n", Directory.GetDirectories(Src).Where(d => Path.GetFileName(d) != "Wrenchwell.Packs.Content").SelectMany(d => Files(d, "*.cs")).Select(f => StripComments(File.ReadAllText(f)))));

    [Theory] // spec 7 / W3: each R1 event has three segments, is a string constant of backend/src C# and a backticked row of the event catalog
    [MemberData(nameof(EventData))]
    public void Events_GivenR1Event_WhenScanned_ThenConstantAndCatalogRow(string name)
    {
        Assert.Equal(3, name.Split('.').Length);
        Assert.Matches(new Regex($@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(name)}"""), SourceText.Value);
        var catalog = ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")) ?? string.Empty;
        Assert.Contains($"`{name}`", catalog, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- W4 (FLT-17, spec 2.3, 2.5)

    [Fact] // FLT-17 / spec 2.5 / W4: asset_disposal_decision is registered for retention: one system-seed record type (purge false) on app.asset_disposal_decision, or a table-registration row
    public void FLT17_GivenDecisionTable_WhenSeedRead_ThenRetentionRegistered()
    {
        var seedPath = Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json");
        Assert.True(File.Exists(seedPath), $"{seedPath} exists");
        using var seed = JsonDocument.Parse(File.ReadAllText(seedPath));
        var hits = seed.RootElement.GetProperty("record_types").EnumerateArray()
            .Where(t => t.TryGetProperty("table", out var tb) && tb.GetString() == "app.asset_disposal_decision").ToList();
        var registration = (ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "table-registration.md")) ?? string.Empty).Contains("| `app.asset_disposal_decision` |", StringComparison.Ordinal);
        Assert.True(hits.Count == 1 || registration, $"one record type or a table-registration row for app.asset_disposal_decision (found {hits.Count} record types)");
        if (hits.Count == 1) Assert.True(hits[0].TryGetProperty("purge", out var purge) && purge.ValueKind == JsonValueKind.False, "purge false (nothing is deleted by disposal)");
    }

    [Fact] // FLT-17 / spec 2.3 / W4: SchemaCatalogExtras lists app.asset_disposal_decision in group M212; migrations.lock.json and Migrations.cs carry M212
    public void FLT17_GivenDecisionTable_WhenCatalogAndLockRead_ThenM212Registered()
    {
        var extras = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs")) ?? string.Empty;
        Assert.Matches(new Regex(@"new\(\s*""app""\s*,\s*""asset_disposal_decision""\s*,\s*""M212"""), extras);
        var lockPath = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(lockPath));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject(), p => p.Name.StartsWith("Wrenchwell.Data.Migrations.Sql.M212_", StringComparison.Ordinal));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject(), p => p.Name.StartsWith("Wrenchwell.Data.Migrations.Sql.M211_", StringComparison.Ordinal));
        var migrations = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")) ?? string.Empty;
        Assert.Matches(new Regex(@"Group\s*=>\s*""M212"""), migrations);
    }

    // ------------------------------------------------------------------------------------------- W5 (spec 9, RS identity)

    public static TheoryData<string> Callers() => new() { "Wrenchwell.Worker", "Wrenchwell.Modules.Imports", "Wrenchwell.Modules.Automation" };

    [Theory] // spec 9 / FLT-56 / W5: no caller of the dispose, protected-field or pack-switch services in the Worker, Imports or Automation projects
    [MemberData(nameof(Callers))]
    public void FLT56_GivenNonPersonProjects_WhenScanned_ThenNoDisposeProtectedFieldOrSwitchCaller(string project)
    {
        var dir = Path.Combine(Src, project);
        Assert.True(Directory.Exists(dir), $"{dir} exists");
        var bad = new List<string>();
        foreach (var f in Files(dir, "*.cs"))
        {
            var code = StripComments(File.ReadAllText(f));
            foreach (var token in new[] { "DisposeAsync(", "ProtectedFieldGuard", "PackSwitchService", "IDisposalGuard", "DisposeAsset(" })
            {
                // DisposeAsync( on a scope or connection is the language's async disposal, not the asset service: only an asset service call counts
                if (token == "DisposeAsync(" && !Regex.IsMatch(code, @"(AssetService|assets|IAssetService)\w*\s*\.\s*DisposeAsync\(")) continue;
                if (code.Contains(token, StringComparison.Ordinal)) bad.Add($"{Path.GetRelativePath(Src, f)}: {token}");
            }
        }

        Assert.True(bad.Count == 0, "non-person projects call a person-only service: " + string.Join(", ", bad));
    }

    // ------------------------------------------------------------------------------------------- W6 (FL1, spec 9)

    [Fact] // FL1 / spec 9 / W6: no "fleet" pack-id string literal in backend/src/Wrenchwell.Modules.* C# (the one allowed declaration is the area constant Areas.Fleet)
    public void FL1_GivenCoreModules_WhenScanned_ThenNoFleetPackIdLiteral()
    {
        var bad = new List<string>();
        foreach (var dir in Directory.GetDirectories(Src, "Wrenchwell.Modules.*"))
        {
            foreach (var f in Files(dir, "*.cs"))
            {
                var lines = StripComments(File.ReadAllText(f)).Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    if (!lines[i].Contains("\"fleet\"", StringComparison.Ordinal)) continue;
                    if (Regex.IsMatch(lines[i], @"const\s+string\s+Fleet\s*=\s*""fleet""") && Path.GetFileName(f) == "AccessContracts.cs") continue;
                    bad.Add($"{Path.GetRelativePath(Src, f)}:{i + 1}");
                }
            }
        }

        Assert.True(bad.Count == 0, "a pack-id literal \"fleet\" in core code: " + string.Join(", ", bad));
    }

    // ------------------------------------------------------------------------------------------- W7 (spec 5)

    public static TheoryData<string> NewRoutes() => new() { "/attributes/batch", "/disposal-decisions" };

    [Theory] // spec 5 / W7: each new route of the round is mapped with .Requires (an area and a verb), never without
    [MemberData(nameof(NewRoutes))]
    public void Routes_GivenNewRoute_WhenEndpointsScanned_ThenMappedWithRequires(string fragment)
    {
        var endpoints = Files(Path.Combine(Src, "Wrenchwell.Api"), "*.cs").Select(f => StripComments(File.ReadAllText(f))).ToList();
        // each mapping runs from its .MapXxx( to the next .MapXxx( (a block lambda carries semicolons of its own)
        var maps = endpoints.SelectMany(t =>
        {
            var starts = Regex.Matches(t, @"\.Map(Get|Post|Put|Patch|Delete)\(").Select(m => m.Index).ToList();
            return starts.Select((s, i) => t[s..(i + 1 < starts.Count ? starts[i + 1] : t.Length)])
                .Where(seg => Regex.IsMatch(seg, @"^\.Map\w+\(\s*""[^""]*" + Regex.Escape(fragment)));
        }).ToList();
        Assert.True(maps.Count >= 1, $"a route containing {fragment} is mapped in Wrenchwell.Api");
        Assert.All(maps, seg => Assert.Contains(".Requires(", seg, StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------- FLT-15-AC5 (verification)

    [Fact] // FLT-15-AC5 (verification, existing PmGenerator rule): a meter PM keeps its calendar maximum (the hard-maximum walk is kept) and the Run 4 test that proves it in the database still exists
    public void FLT15_AC5_GivenPmGenerator_WhenScanned_ThenCalendarMaximumBesideMeterTriggerKept()
    {
        var gen = ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Scheduling", "PmGenerator.cs")) ?? string.Empty;
        Assert.Contains("rule.Rule.HardMax is null", gen, StringComparison.Ordinal);
        var test = ReadOrNull(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", "Run4", "PmMeterTests.cs")) ?? string.Empty;
        Assert.Contains("PMS04_AC3_GivenRegulatedMeterPmNotReached_WhenHardMaximumArrives_ThenOrderGenerated", test, StringComparison.Ordinal);
    }
}
