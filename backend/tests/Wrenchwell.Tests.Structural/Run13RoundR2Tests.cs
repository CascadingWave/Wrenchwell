using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13 R2 (QA, red first): structural checks of the DVIR round (FLT-23 to FLT-31, FLT-33, FLT-34, FLT-56-AC4; Functional Spec Fleet R2 sections
/// 2, 5, 7, 8, 9; build contract r2_contract.md items 1 to 11). Missing files make a test FAIL with a message, never throw unhandled. QA decisions
/// (each lives here once; the Developer honours them or raises them):
/// V1. Events (contract 2, F1221): the twelve R2 events are string constants of backend/src C# and backticked rows of docs/audit/event-catalog.md.
/// V2. Driver routes (contract 7, FL8): the /fleet/dvir routes are mapped with paths starting "/dvir" on the /fleet group (or "/fleet/dvir" on the
///     api group); the five driver routes (POST /dvir, GET /dvir/start/{assetId}, GET /dvir/mine, GET /dvir/{id}, POST /dvir/{id}/reviews) carry
///     .Requires(Areas.Checklists, Actions.Execute); the shop list GET /dvir carries pack_records view and the certifications route pack_records sign.
/// V3. The baseline Operator and Driver grants stay the five pinned area verbs (no fleet.*, no pack_records.*), and no Fleet role template is
///     ever instantiated for the Operator and Driver by code.
/// V4. The internal create path (create a pack record without pack_records.create) is a method named CreateInternalAsync (Records/Retention
///     module); outside its declaring files its only caller is FleetDriverService.cs.
/// V5. app.pack_site_setting is written only by PackSiteSettingService.cs (SQL text or EF writes; the Data project's entity, model and migrations
///     excluded); the Imports, Automation and Worker projects never name PackSiteSetting.
/// V6. app.pack_site_setting is registered: a system-seed record type (purge false) on the table or a docs/audit/table-registration.md row, a
///     SchemaCatalogExtras row naming its migration group, the migrations.lock.json entry and the Migrations.cs Group of that migration.
/// V7. fleet.pack.json is content 1.0.2 (effectiveFrom unchanged) with the DVIR keys of contract 1 and stays structure only (Run13RoundR1Tests
///     scanners); frontend/src/app/core/strings/fleet.ts carries no "compliant" and no standards text.
/// V8. Migrations: the request status CHECK gains converted_to_record (converted_to_incident kept); app.pack_record gains occurred_at, late_entry,
///     late_reason and the index (org_id, created_by, occurred_at); app.certification gains linked_work_order_id.
/// </summary>
public sealed class Run13RoundR2Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string FleetFile => Path.Combine(Src, "Wrenchwell.Packs.Content", "fleet", "fleet.pack.json");

    private static string FleetStrings => Path.Combine(RepoRoot, "frontend", "src", "app", "core", "strings", "fleet.ts");

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static readonly string[] Excluded = ["bin", "obj", "node_modules"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> Files(string root, string pattern) =>
        !Directory.Exists(root) ? [] :
        Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static readonly Lazy<List<(string File, string Code)>> SourceFiles = new(() =>
        [.. Directory.GetDirectories(Src).Where(d => Path.GetFileName(d) != "Wrenchwell.Packs.Content").SelectMany(d => Files(d, "*.cs")).Select(f => (f, StripComments(File.ReadAllText(f))))]);

    private static string Rel(string f) => Path.GetRelativePath(Src, f).Replace('\\', '/');

    // ------------------------------------------------------------------------------------------- V1 (contract 2)

    public static readonly string[] Events =
    [
        "records.dvir.reported", "records.dvir.late_entered", "records.dvir.late_after_use_flagged", "records.dvir.certification_refused", "records.dvir.driver_reviewed",
        "records.dvir.reported_by_recorded", "records.dvirdefect.work_order_created", "records.dvirdefect.certified", "config.packsetting.drafted", "config.packsetting.approved",
        "config.packsetting.rejected", "requests.request.converted_to_record",
    ];

    public static TheoryData<string> EventData()
    {
        var data = new TheoryData<string>();
        foreach (var e in Events) data.Add(e);
        return data;
    }

    [Theory] // spec 7 / contract 2 / V1: each R2 event has three segments, is a string constant of backend/src C# and a backticked row of the event catalog
    [MemberData(nameof(EventData))]
    public void Events_GivenR2Event_WhenScanned_ThenConstantAndCatalogRow(string name)
    {
        Assert.Equal(3, name.Split('.').Length);
        var text = string.Join("\n", SourceFiles.Value.Select(f => f.Code));
        Assert.Matches(new Regex($@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(name)}"""), text);
        var catalog = ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")) ?? string.Empty;
        Assert.Contains($"`{name}`", catalog, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- V2 (contract 7, FL8)

    /// <summary>(verb, path, mapping segment) of every route whose path starts with /dvir (on /fleet) or /fleet/dvir.</summary>
    private static List<(string Verb, string Path, string Segment)> DvirMaps()
    {
        var list = new List<(string, string, string)>();
        foreach (var t in Files(Path.Combine(Src, "Wrenchwell.Api"), "*.cs").Select(f => StripComments(File.ReadAllText(f))))
        {
            var starts = Regex.Matches(t, @"\.Map(Get|Post|Put|Patch|Delete)\(").Select(m => m.Index).ToList();
            for (var i = 0; i < starts.Count; i++)
            {
                var seg = t[starts[i]..(i + 1 < starts.Count ? starts[i + 1] : t.Length)];
                var m = Regex.Match(seg, @"^\.Map(?<verb>Get|Post|Put|Patch|Delete)\(\s*""(?<path>(/fleet)?/dvir(/[^""]*)?)""");
                if (m.Success) list.Add((m.Groups["verb"].Value, Regex.Replace(m.Groups["path"].Value, "^/fleet", string.Empty), seg));
            }
        }

        return list;
    }

    private static bool IsDriverRoute(string verb, string path) =>
        (verb == "Post" && path == "/dvir")
        || (verb == "Get" && path.StartsWith("/dvir/start/", StringComparison.Ordinal))
        || (verb == "Get" && path == "/dvir/mine")
        || (verb == "Get" && Regex.IsMatch(path, @"^/dvir/\{[^/]+\}$"))
        || (verb == "Post" && Regex.IsMatch(path, @"^/dvir/\{[^/]+\}/reviews$"));

    private static readonly Regex ChecklistsExecute = new(@"\.Requires\(\s*(Areas\.Checklists|""checklists"")\s*,\s*(Actions\.Execute|""execute"")\s*\)");

    [Fact] // FLT-24 design / contract 7 / V2: the five driver routes exist and each is .Requires(Areas.Checklists, Actions.Execute) (the Operator and Driver role is not widened)
    public void FLT24_GivenDvirRoutes_WhenScanned_ThenDriverRoutesRequireChecklistsExecute()
    {
        var maps = DvirMaps();
        var driver = maps.Where(m => IsDriverRoute(m.Verb, m.Path)).ToList();
        Assert.True(driver.Count == 5, $"the five driver routes are mapped (POST /dvir, GET /dvir/start/{{assetId}}, GET /dvir/mine, GET /dvir/{{id}}, POST /dvir/{{id}}/reviews); found: {string.Join(", ", maps.Select(m => m.Verb + " " + m.Path))}");
        Assert.All(driver, m => Assert.True(ChecklistsExecute.IsMatch(m.Segment), $"{m.Verb} {m.Path} requires checklists.execute"));
        Assert.All(driver, m => Assert.DoesNotMatch(new Regex(@"Areas\.PackRecords"), m.Segment));
    }

    [Fact] // FLT-28 / contract 4 / V2: the shop list GET /dvir requires pack_records view and the certifications route requires pack_records sign; neither is a checklists.execute route
    public void FLT28_GivenShopRoutes_WhenScanned_ThenPackRecordsVerbs()
    {
        var maps = DvirMaps();
        var list = maps.Where(m => m.Verb == "Get" && m.Path == "/dvir").ToList();
        var certs = maps.Where(m => m.Verb == "Post" && Regex.IsMatch(m.Path, @"^/dvir/\{[^/]+\}/certifications$")).ToList();
        Assert.True(list.Count == 1 && certs.Count == 1, $"the shop list and the certifications route are mapped once each; found: {string.Join(", ", maps.Select(m => m.Verb + " " + m.Path))}");
        Assert.Matches(new Regex(@"\.Requires\(\s*Areas\.PackRecords\s*,\s*Actions\.View\s*\)"), list[0].Segment);
        Assert.Matches(new Regex(@"\.Requires\(\s*Areas\.PackRecords\s*,\s*Actions\.Sign\s*\)"), certs[0].Segment);
        Assert.DoesNotMatch(ChecklistsExecute, certs[0].Segment);
    }

    public static TheoryData<string> NewRoutes() => new() { "/settings/{key", "/convert-to-record", "/dvir" };

    [Theory] // spec 5 / EndpointMetadataTests / V2: each new route of the round is mapped with .Requires, never without
    [MemberData(nameof(NewRoutes))]
    public void Routes_GivenNewRoute_WhenEndpointsScanned_ThenMappedWithRequires(string fragment)
    {
        var endpoints = Files(Path.Combine(Src, "Wrenchwell.Api"), "*.cs").Select(f => StripComments(File.ReadAllText(f))).ToList();
        var maps = endpoints.SelectMany(t =>
        {
            var starts = Regex.Matches(t, @"\.Map(Get|Post|Put|Patch|Delete)\(").Select(m => m.Index).ToList();
            return starts.Select((s, i) => t[s..(i + 1 < starts.Count ? starts[i + 1] : t.Length)])
                .Where(seg => Regex.IsMatch(seg, @"^\.Map\w+\(\s*""[^""]*" + Regex.Escape(fragment)));
        }).ToList();
        Assert.True(maps.Count >= 1, $"a route containing {fragment} is mapped in Wrenchwell.Api");
        Assert.All(maps, seg => Assert.Contains(".Requires(", seg, StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------- V3 (FL8, FLT-24-AC3)

    [Fact] // FLT-24-AC3 / FL8 / V3: the baseline Operator and Driver grants are still exactly the five pinned area verbs; no fleet.* and no pack_records.* is added to it anywhere
    public void FLT24_AC3_GivenTenantProvisioning_WhenRead_ThenOperatorDriverNotWidened()
    {
        var path = Path.Combine(Src, "Wrenchwell.Modules.Tenancy", "TenantProvisioning.cs");
        var src = ReadOrNull(path);
        Assert.True(src is not null, $"{path} exists");
        var code = StripComments(src!);
        var m = Regex.Match(code, @"\[BaselineRoles\.OperatorDriver\]\s*=\s*\(\s*""[^""]*""\s*,\s*\[(?<grants>.*?\))\]\s*\)", RegexOptions.Singleline);
        Assert.True(m.Success, "the Operator and Driver definition is found in TenantProvisioning.cs");
        Assert.Equal("(A.Assets,[View]),(A.Meters,[View,Create]),(A.Requests,[View,Create]),(A.Comments,[View]),(A.Checklists,[Execute])", Regex.Replace(m.Groups["grants"].Value, @"\s+", string.Empty));
        foreach (var (file, text) in SourceFiles.Value)
            foreach (var line in text.Split('\n').Where(l => l.Contains("OperatorDriver", StringComparison.Ordinal)))
            {
                Assert.False(line.Contains("PackRecords", StringComparison.Ordinal) || line.Contains("A.Fleet", StringComparison.Ordinal) || line.Contains("Areas.Fleet", StringComparison.Ordinal),
                    $"{Rel(file)} widens the Operator and Driver role: {line.Trim()}");
            }
    }

    // ------------------------------------------------------------------------------------------- V4 (contract 7)

    [Fact] // FLT-24 design / contract 7 / V4: the internal create path CreateInternalAsync exists and FleetDriverService.cs is its only caller outside its declaring files
    public void FLT24_GivenInternalCreatePath_WhenCallersScanned_ThenOnlyFleetDriverService()
    {
        var declaring = SourceFiles.Value.Where(f => Regex.IsMatch(f.Code, @"\bTask(<[^>]+>)?\s+CreateInternalAsync\s*\(")).Select(f => f.File).ToHashSet();
        Assert.True(declaring.Count >= 1, "the internal create path CreateInternalAsync is declared in backend/src");
        Assert.True(SourceFiles.Value.Any(f => Path.GetFileName(f.File) == "FleetDriverService.cs"), "FleetDriverService.cs exists");
        var callers = SourceFiles.Value.Where(f => !declaring.Contains(f.File) && Regex.IsMatch(f.Code, @"\.CreateInternalAsync\s*\(")).Select(f => f.File).ToList();
        // Run 14 R4 (disclosed amendment, F1443, RS): KeyedPackRecords (the keyed creation port of the refrigerant exceedance record) is the second
        // sanctioned caller; its callers decide the person's refrigerant verb at the site first. Every other caller is still refused.
        string[] allowed = ["FleetDriverService.cs", "KeyedPackRecords.cs"];
        Assert.True(callers.Count >= 1 && callers.All(f => allowed.Contains(Path.GetFileName(f))),
            "only FleetDriverService and KeyedPackRecords call the internal create path; callers: " + string.Join(", ", callers.Select(Rel)));
    }

    // ------------------------------------------------------------------------------------------- V5 (spec 8, RS identity)

    [Fact] // FLT-25-AC4 / spec 8 / V5: no writer of app.pack_site_setting outside PackSiteSettingService.cs (SQL INSERT/UPDATE text or EF writes; Wrenchwell.Data excluded)
    public void FLT25_AC4_GivenSource_WhenScanned_ThenOnlyTheServiceWritesPackSiteSetting()
    {
        Assert.True(SourceFiles.Value.Any(f => Path.GetFileName(f.File) == "PackSiteSettingService.cs"), "PackSiteSettingService.cs exists");
        var writes = new Regex(@"(INSERT\s+INTO|UPDATE)\s+app\.pack_site_setting\b|Set<PackSiteSetting>\(\)\s*\.\s*(Add|AddRange|Update|Remove)|\.PackSiteSettings\s*\.\s*(Add|AddRange|Update|Remove)|new\s+PackSiteSetting\s*[({]",
            RegexOptions.IgnoreCase);
        var bad = SourceFiles.Value
            .Where(f => !Rel(f.File).StartsWith("Wrenchwell.Data/", StringComparison.Ordinal) && Path.GetFileName(f.File) != "PackSiteSettingService.cs" && writes.IsMatch(f.Code))
            .Select(f => Rel(f.File)).ToList();
        Assert.True(bad.Count == 0, "app.pack_site_setting is written outside its service: " + string.Join(", ", bad));
    }

    public static TheoryData<string> NonPersonProjects() => new() { "Wrenchwell.Worker", "Wrenchwell.Modules.Imports", "Wrenchwell.Modules.Automation" };

    [Theory] // FLT-25-AC4 / spec 8 (person-only guard) / V5: the Worker, Imports and Automation projects never name the settings service, the hold placement by check, the driver service or the request intake
    [MemberData(nameof(NonPersonProjects))]
    public void FLT25_GivenNonPersonProjects_WhenScanned_ThenNoPersonOnlyR2Service(string project)
    {
        var dir = Path.Combine(Src, project);
        Assert.True(Directory.Exists(dir), $"{dir} exists");
        var tokens = new[] { "PackSiteSetting", "PlaceByCheckAsync", "FleetDriverService", "IRequestRecordIntake", "DvirCertificationPolicy", "CreateInternalAsync" };
        var bad = Files(dir, "*.cs").SelectMany(f => tokens.Where(t => StripComments(File.ReadAllText(f)).Contains(t, StringComparison.Ordinal)).Select(t => $"{Rel(f)}: {t}")).ToList();
        Assert.True(bad.Count == 0, "a non-person project reaches a person-only R2 service: " + string.Join(", ", bad));
    }

    // ------------------------------------------------------------------------------------------- V6 (spec 2, FL33)

    /// <summary>The migration SQL file that creates app.pack_site_setting and its group (Mnnn), or nulls.</summary>
    private static (string? File, string? Group) SettingMigration()
    {
        var file = Files(SqlDir, "*.sql").FirstOrDefault(f => Regex.IsMatch(File.ReadAllText(f), @"CREATE\s+TABLE\s+app\.pack_site_setting\b", RegexOptions.IgnoreCase));
        return (file, file is null ? null : Regex.Match(Path.GetFileName(file), @"^M\d{3}").Value);
    }

    [Fact] // FLT-25 / spec 2 / V6: app.pack_site_setting is created by one new migration registered in migrations.lock.json and Migrations.cs, and named in SchemaCatalogExtras with that group
    public void FLT25_GivenSettingTable_WhenCatalogAndLockRead_ThenRegistered()
    {
        var (file, group) = SettingMigration();
        Assert.True(file is not null && !string.IsNullOrEmpty(group), $"a migration in {SqlDir} creates app.pack_site_setting");
        Assert.True(string.CompareOrdinal(group, "M212") > 0, $"the migration is new (after M212): {group}");
        var extras = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs")) ?? string.Empty;
        Assert.Matches(new Regex($@"new\(\s*""app""\s*,\s*""pack_site_setting""\s*,\s*""{group}"""), extras);
        var lockPath = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(lockPath));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject(), p => p.Name.StartsWith($"Wrenchwell.Data.Migrations.Sql.{group}_", StringComparison.Ordinal));
        var migrations = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")) ?? string.Empty;
        Assert.Matches(new Regex($@"Group\s*=>\s*""{group}"""), migrations);
        var sql = File.ReadAllText(file!);
        foreach (var t in new[] { "FORCE ROW LEVEL SECURITY", "ww_tenant_isolation", "tg_reject_delete", "tg_bump_row_version" })
            Assert.Contains(t, sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FLT-25 / spec 7 (retention keep) / V6: app.pack_site_setting has one system-seed record type (purge false) or a table-registration row
    public void FLT25_GivenSettingTable_WhenSeedRead_ThenRetentionRegistered()
    {
        var seedPath = Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json");
        Assert.True(File.Exists(seedPath), $"{seedPath} exists");
        using var seed = JsonDocument.Parse(File.ReadAllText(seedPath));
        var hits = seed.RootElement.GetProperty("record_types").EnumerateArray().Where(t => t.TryGetProperty("table", out var tb) && tb.GetString() == "app.pack_site_setting").ToList();
        var registration = (ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "table-registration.md")) ?? string.Empty).Contains("| `app.pack_site_setting` |", StringComparison.Ordinal);
        Assert.True(hits.Count == 1 || registration, $"one record type or a table-registration row for app.pack_site_setting (found {hits.Count} record types)");
        if (hits.Count == 1) Assert.True(hits[0].TryGetProperty("purge", out var purge) && purge.ValueKind == JsonValueKind.False, "purge false (keep)");
    }

    // ------------------------------------------------------------------------------------------- V7 (contract 1; spec 6)

    private static JsonElement Content(JsonDocument d) => d.RootElement.GetProperty("content");

    private static JsonElement[] Items(JsonDocument d, string key) => Content(d).TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array ? [.. a.EnumerateArray()] : [];

    private static string? Str(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [Fact] // FLT-23 / contract 1 / V7: fleet.pack.json is content 1.0.2 (effectiveFrom 2027-01-15 kept) with record type dvir, its layout v1 (occurrence 60 and 2, refuse_when_hold), the three entry kinds, dvir_repair with the certifier template, the seven pack settings, the three notification types, the intake target and allow_pin slots
    public void FLT23_GivenFleetPack_WhenRead_ThenDvirContentPresent()
    {
        Assert.True(File.Exists(FleetFile), $"the shipped Fleet content file exists: {FleetFile}");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(FleetFile));
        // Developer fix after green run 1: the shipped Fleet content is raised to 1.0.3 in R3 (the R3 keys, same effectiveFrom; disclosed content version pin)
        Assert.Equal("1.0.7", Str(Content(doc), "version")); // Run 13 Gate 4 (CS13-17): the regulation-basis retention_policies state their floors, so the shipped content is 1.0.7 (1.0.6 never changed in place); // Developer fix (R5, H20): raised from 1.0.5 (R5 content); // Developer fix (R4, contract item 12): raised from 1.0.4; Developer fix (R3 close): raised from 1.0.3, see FleetR3Support.ContentR3
        Assert.Equal("2026-11-21", Str(Content(doc), "effectiveFrom")); // Developer fix (F1271 effective date): the content is in force from 2026-11-21
        Assert.Contains(Items(doc, "record_types"), t => Str(t, "code") == "dvir");
        var layout = Items(doc, "record_layouts").FirstOrDefault(l => Str(l, "record_type_code") == "dvir");
        Assert.True(layout.ValueKind == JsonValueKind.Object, "a layout for dvir");
        Assert.True(layout.TryGetProperty("occurrence", out var occ), "the dvir layout has an occurrence block");
        Assert.Equal("occurred_at", Str(occ, "field"));
        Assert.Equal(60, occ.GetProperty("late_margin_minutes").GetInt32());
        Assert.Equal(2, occ.GetProperty("future_tolerance_minutes").GetInt32());
        Assert.Equal("late_reason", Str(occ, "reason_field"));
        Assert.True(layout.TryGetProperty("refuse_when_hold", out var rwh) && rwh.ValueKind == JsonValueKind.True, "refuse_when_hold true");
        var fieldCodes = layout.GetProperty("fields").EnumerateArray().Select(f => Str(f, "code")).ToList();
        foreach (var f in new[] { "vehicle", "driver", "occurred_at", "late_reason", "meter_reading", "coupled_units", "check_kind", "source", "reported_by", "used_before_report" })
            Assert.Contains(f, fieldCodes);
        var text = doc.RootElement.GetRawText();
        foreach (var kind in new[] { "group_result", "defect", "driver_review" }) Assert.Contains($"\"{kind}\"", text, StringComparison.Ordinal);
        var cert = Items(doc, "certification_types").FirstOrDefault(c => Str(c, "code") == "dvir_repair");
        Assert.True(cert.ValueKind == JsonValueKind.Object && cert.TryGetProperty("certifier_role_templates", out var crt) && crt.EnumerateArray().Any(x => x.GetString() == "fleet_dvir_certifier"),
            "dvir_repair lists certifier_role_templates [fleet_dvir_certifier] (contract 4)");
        var settings = Items(doc, "pack_settings").Select(s => Str(s, "key") ?? Str(s, "code")).ToList();
        Assert.Equal(["fleet.dvir.hold_contact_text", "fleet.dvir.late_margin_minutes", "fleet.dvir.no_defect_check", "fleet.dvir.request_auto_convert", "fleet.dvir.second_certifier_review_first",
            "fleet.dvir.small_fleet_exception", "fleet.dvir.work_order_mode"], settings.Order().ToList());
        var notices = Items(doc, "notification_types").Select(n => Str(n, "code")).ToList();
        foreach (var n in new[] { "fleet_dvir_defect", "fleet_dvir_late_after_use", "fleet_dvir_small_fleet_exception" }) Assert.Contains(n, notices);
        Assert.Contains(Items(doc, "request_intake_targets"), t => Str(t, "record_type") == "dvir");
        var slots = Items(doc, "signature_slot_rules").Where(s => Str(s, "record_type") == "dvir").ToList();
        foreach (var meaning in new[] { "driver_report", "driver_review" })
            Assert.Contains(slots, s => Str(s, "meaning") == meaning && s.TryGetProperty("allow_pin", out var ap) && ap.ValueKind == JsonValueKind.True);
    }

    [Fact] // spec 6 / contract 1 / V7: the shipped Fleet file (with the DVIR content) stays structure only and fleet.ts carries no "compliant" and no standards text (the R1 scanners)
    public void FLT23_GivenFleetFiles_WhenScanned_ThenNoStandardsTextNoClaim()
    {
        Assert.True(File.Exists(FleetFile), $"the shipped Fleet content file exists: {FleetFile}");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(FleetFile));
        var findings = Run13RoundR1Tests.FleetScan("fleet.pack.json", doc.RootElement);
        Assert.True(findings.Count == 0, "Fleet content is structure only:\n" + string.Join("\n", findings));
        var ts = ReadOrNull(FleetStrings);
        Assert.True(ts is not null, $"the Fleet strings file exists: {FleetStrings}");
        Assert.True(Run13RoundR1Tests.StringsScan("fleet.ts", ts!).Count == 0, string.Join("\n", Run13RoundR1Tests.StringsScan("fleet.ts", ts!)));
        Assert.Contains("Review first", ts!, StringComparison.Ordinal);
        Assert.DoesNotContain("out-of-service criteria", ts!, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------------------------------- V8 (spec 2)

    private static string AllSql() => string.Join("\n", Files(SqlDir, "*.sql").Where(f => string.CompareOrdinal(Path.GetFileName(f), "M213") >= 0).Select(File.ReadAllText));

    [Fact] // FLT-34 / spec 2 / V8: a new migration widens the request status CHECK with converted_to_record (converted_to_incident kept)
    public void FLT34_GivenMigrations_WhenRead_ThenRequestStatusWidened()
    {
        var sql = AllSql();
        var m = Regex.Match(sql, @"work_request_status_check\s+CHECK\s*\((?<body>[^;]*)", RegexOptions.IgnoreCase);
        Assert.True(m.Success, "a new migration (M213 or later) re-adds work_request_status_check");
        Assert.Contains("converted_to_record", m.Groups["body"].Value, StringComparison.Ordinal);
        Assert.Contains("converted_to_incident", m.Groups["body"].Value, StringComparison.Ordinal);
    }

    [Fact] // FLT-26 / FLT-33-AC6 / FLT-28 / spec 2 / V8: app.pack_record gains occurred_at, late_entry and late_reason and the index (org_id, created_by, occurred_at); app.certification gains linked_work_order_id
    public void FLT33_AC6_GivenMigrations_WhenRead_ThenColumnsAndDayIndex()
    {
        var sql = AllSql();
        foreach (var col in new[] { "occurred_at", "late_entry", "late_reason" })
            Assert.Matches(new Regex($@"ALTER\s+TABLE\s+app\.pack_record\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{col}\b", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"CREATE\s+INDEX\s+\w+\s+ON\s+app\.pack_record\s*\(\s*org_id\s*,\s*created_by\s*,\s*occurred_at\s*\)", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"ALTER\s+TABLE\s+app\.certification\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?linked_work_order_id\b", RegexOptions.IgnoreCase), sql);
    }
}
