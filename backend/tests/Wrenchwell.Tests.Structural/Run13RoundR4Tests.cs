using System.Text.Json;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13 R4 (QA, red first): structural checks of the qualification, official out-of-service, roadside, vehicle file and board round
/// (FLT-44 to FLT-52; Functional Spec Fleet R4 sections 2, 4, 7, 8, 9; build contract r4_contract.md items 1 to 11). Missing files make a test
/// FAIL with a message, never throw unhandled. QA decisions (each lives here once; the Developer honours them or raises them):
/// Z1. Events (spec 7, contract 5, F1221): the nine new R4 events are string constants of backend/src C# and backticked rows of
///     docs/audit/event-catalog.md; the brake event is workorders.workorder.brake_inspector_set (the spec's work.workorder.* is not introduced).
/// Z2. No pack id branch in core (FL1): no string literal of an R4 pack code (the four record types, the two qualification types, the field
///     responsible_brake_inspector, the roadside field inspected_at, the two notification types, the board and files-in-retention definition
///     codes) in backend/src/Wrenchwell.Modules.* or Wrenchwell.Worker C# (comments excluded). out_of_service_order is the core disposal blocker
///     kind (F1224, M212) and is allowed in Wrenchwell.Modules.Assets only; official_order is the core out-of-service source (spec 2) and is
///     allowed.
/// Z3. Packet kind (FL22): PacketSectionRules.Kinds lists vehicle, which is a Safety-rights kind (records.export at the site plus
///     reports.export) with at least eleven sections ending in audit_trail.
/// Z4. Board and files sources (contract 8): PackReportSources.Served lists pack_fleet_board and pack_files_in_retention (IsRegistered true).
/// Z5. No claim word: no "compliant" or "compliance status" in the Fleet pack content, in the board dataset source and in the frontend fleet
///     board and files-in-retention features.
/// Z6. New tables: R4 adds none (spec 2); any table a migration from M219 on creates must be registered (SchemaCatalogExtras, lock,
///     table-registration row).
/// Z7. Migrations (spec 2): from M219 on, qualification_type gains basis_schema jsonb and ends_on_deactivation boolean NOT NULL DEFAULT false,
///     the pack_record_link link kind CHECK gains qualification and the asset_status_event source CHECK gains official_order; each new
///     migration has its lock line and its [Migration] group in Migrations.cs.
/// Z8. One meaning of "ended" (FL6, FLT-47-AC3): no exclusive "EndedOn &gt; today" comparison in core C#, and EquipmentR12.cs and
///     QualificationsR4.cs call one shared helper (an identifier containing "Ended", other than EndedOn, present in both files).
/// Z9. Content (contract 1 to 4, 8): fleet.pack.json content 1.0.4 (effectiveFrom 2027-01-15 kept) with the four record types, the roadside
///     layout occurrence.field inspected_at and no occurred_at_field key (F1215), the roadside retention row on pack_record.field:inspected_at
///     with a 12-month floor (F1223), the two qualification types with basis_schema, requires_evidence true and ends_on_deactivation true,
///     the notification types fleet_qualification_signing_override and fleet_roadside_clock_due (F1220), the vehicle class key
///     return_blocking_record_types naming out_of_service_order, the board and files report definitions on their pack_* sources, and the
///     info note, basis labels and clock counting marked unverified; the R1 FleetScan tripwire still finds nothing.
/// </summary>
public sealed class Run13RoundR4Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string FleetFile => Path.Combine(Src, "Wrenchwell.Packs.Content", "fleet", "fleet.pack.json");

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

    private static IEnumerable<(string File, string Code)> CoreAndWorker() =>
        SourceFiles.Value.Where(f => Rel(f.File).StartsWith("Wrenchwell.Modules.", StringComparison.Ordinal) || Rel(f.File).StartsWith("Wrenchwell.Worker/", StringComparison.Ordinal));

    // ------------------------------------------------------------------------------------------- Z1 (spec 7, contract 5)

    public static readonly string[] Events =
    [
        "identity.qualification.ended_by_deactivation", "identity.qualification.override_notice_sent", "workorders.workorder.brake_inspector_set",
        "assets.outofservice.set_by_order", "assets.outofservice.return_refused_order", "records.oosorder.repair_completed", "records.oosorder.sticker_recorded",
        "records.roadside.clock_started_late", "reporting.packet.tamper_result_included",
    ];

    public static TheoryData<string> EventData()
    {
        var data = new TheoryData<string>();
        foreach (var e in Events) data.Add(e);
        return data;
    }

    [Theory] // spec 7 / F1221 / Z1: each new R4 event has three segments, is a string constant of backend/src C# and a backticked row of the event catalog
    [MemberData(nameof(EventData))]
    public void Events_GivenR4Event_WhenScanned_ThenConstantAndCatalogRow(string name)
    {
        Assert.Equal(3, name.Split('.').Length);
        var text = string.Join("\n", SourceFiles.Value.Select(f => f.Code));
        Assert.Matches(new Regex($@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(name)}"""), text);
        var catalog = ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")) ?? string.Empty;
        Assert.Contains($"`{name}`", catalog, StringComparison.Ordinal);
    }

    [Fact] // F1221 / Z1: the spec's work.workorder.brake_inspector_set spelling is not introduced; the reused events stay
    public void Events_GivenSpecSpellings_WhenScanned_ThenNotIntroducedAndReusedKept()
    {
        var text = string.Join("\n", SourceFiles.Value.Select(f => f.Code));
        Assert.DoesNotContain("\"work.workorder.brake_inspector_set\"", text, StringComparison.Ordinal);
        foreach (var kept in new[] { "records.retentionstamp.anchored", "records.retentionfloor.acknowledged", "reporting.packet.created", "reporting.packet.cover_built" })
            Assert.Contains($"\"{kept}\"", text, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Z2 (FL1)

    public static TheoryData<string> PackCodes() => new()
    {
        "periodic_inspector_evidence", "brake_inspector_evidence", "roadside_inspection", "periodic_vehicle_inspector", "brake_inspector", "responsible_brake_inspector",
        "inspected_at", "fleet_qualification_signing_override", "fleet_roadside_clock_due", "fleet_board", "fleet_files_in_retention", "fleet.board",
        "fleet.files_in_retention",
    };

    [Theory] // FL1 / spec 4 / Z2: no R4 pack code is a string literal of backend/src/Wrenchwell.Modules.* or the Worker (the core never branches on pack data ids)
    [MemberData(nameof(PackCodes))]
    public void FL1_GivenCoreModules_WhenScanned_ThenNoR4PackCodeLiteral(string code)
    {
        var bad = CoreAndWorker().Where(f => f.Code.Contains($"\"{code}\"", StringComparison.Ordinal)).Select(f => Rel(f.File)).ToList();
        Assert.True(bad.Count == 0, $"the pack code \"{code}\" is a literal in core code: " + string.Join(", ", bad));
    }

    [Fact] // F1224 / Z2: out_of_service_order appears in core C# only as the Assets disposal blocker kind (never in Retention, Reporting, Work, Identity or the Worker)
    public void FL1_GivenOrderRecordType_WhenScanned_ThenOnlyTheAssetsBlockerKind()
    {
        var bad = CoreAndWorker().Where(f => f.Code.Contains("\"out_of_service_order\"", StringComparison.Ordinal) && !Rel(f.File).StartsWith("Wrenchwell.Modules.Assets", StringComparison.Ordinal))
            .Select(f => Rel(f.File)).ToList();
        Assert.True(bad.Count == 0, "out_of_service_order outside the Assets blocker kinds: " + string.Join(", ", bad));
    }

    // ------------------------------------------------------------------------------------------- Z3, Z4 (registries)

    [Fact] // FL22 / FLT-50 / Z3: the packet kind vehicle is registered, carries the Safety-kind rights and at least eleven sections ending in audit_trail
    public void FLT50_GivenPacketKinds_WhenRead_ThenVehicleRegistered()
    {
        Assert.Contains("vehicle", PacketSectionRules.Kinds);
        Assert.True(PacketSectionRules.Supported("vehicle"), "vehicle is a supported packet kind");
        Assert.True(PacketSectionRules.IsSafetyKind("vehicle"), "vehicle takes the Safety-kind rights (records.export at the site plus reports.export)");
        var sections = PacketSectionRules.Sections("vehicle", canViewIncidents: false);
        Assert.True(sections.Count >= 11, $"eleven sections: {string.Join(", ", sections)}");
        Assert.Equal(PacketSectionRules.AuditTrail, sections[^1]);
        Assert.Contains("vehicle", PacketSectionRules.UnsupportedText(), StringComparison.Ordinal);
    }

    [Fact] // FLT-52 / FLT-51 / contract 8 / Z4: the board and files-in-retention sources are served pack sources
    public void FLT52_GivenReportSources_WhenRead_ThenBoardAndFilesRegistered()
    {
        Assert.Contains("pack_fleet_board", PackReportSources.Served);
        Assert.Contains("pack_files_in_retention", PackReportSources.Served);
        Assert.True(PackReportSources.IsRegistered("pack_fleet_board"));
        Assert.True(PackReportSources.IsRegistered("pack_files_in_retention"));
        Assert.DoesNotContain("fleet_board", PackReportSources.Served); // contract 8: sources are pack_*, definitions fleet_*
    }

    [Fact] // FLT-50 / spec 4 / Z3: the cover sheet gains the item kinds latest_passing, count and flag (finders registered by ItemKind)
    public void FLT50_GivenCoverItemKinds_WhenScanned_ThenLatestPassingCountFlag()
    {
        var text = string.Join("\n", SourceFiles.Value.Where(f => Rel(f.File).StartsWith("Wrenchwell.Modules.", StringComparison.Ordinal)).Select(f => f.Code));
        foreach (var kind in new[] { "latest_passing", "count", "flag" })
            Assert.Matches(new Regex($@"ItemKind\s*(=>|=|\{{\s*get\s*;?\s*\}}\s*=)\s*""{kind}"""), text);
    }

    // ------------------------------------------------------------------------------------------- Z5 (no claim word)

    [Fact] // FLT-52-AC4 / spec 1 / Z5: no "compliant" or "compliance status" in the Fleet pack content, the board source and the frontend fleet board and files features
    public void FLT52_AC4_GivenFleetBoardSurfaces_WhenScanned_ThenNoClaimWord()
    {
        Assert.True(File.Exists(FleetFile), $"the shipped Fleet content file exists: {FleetFile}");
        var pack = File.ReadAllText(FleetFile);
        foreach (var w in new[] { "compliant", "compliance status" }) Assert.DoesNotContain(w, pack, StringComparison.OrdinalIgnoreCase);
        var board = SourceFiles.Value.Where(f => Rel(f.File).StartsWith("Wrenchwell.Modules.Reporting", StringComparison.Ordinal)
                                                 && (f.Code.Contains("pack_fleet_board", StringComparison.Ordinal) || f.Code.Contains("pack_files_in_retention", StringComparison.Ordinal))).ToList();
        Assert.True(board.Count >= 1, "a Reporting file serves pack_fleet_board");
        Assert.All(board, f => Assert.DoesNotContain("compliant", f.Code, StringComparison.OrdinalIgnoreCase));
        var front = Files(Path.Combine(RepoRoot, "frontend", "src", "app"), "*.*")
            .Where(f => f.Contains("fleet-board", StringComparison.OrdinalIgnoreCase) || f.Contains("files-in-retention", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(front.Count >= 1, "the lazy fleet board and files-in-retention features exist");
        Assert.All(front, f => Assert.DoesNotContain("compliant", File.ReadAllText(f), StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------------------------------- Z6, Z7 (migrations)

    private static IEnumerable<string> R4SqlFiles() => Files(SqlDir, "*.sql").Where(f => string.CompareOrdinal(Path.GetFileName(f), "M219") >= 0);

    private static string R4Sql() => string.Join("\n", R4SqlFiles().Select(File.ReadAllText));

    [Fact] // spec 2 / Z6: R4 adds no table; any table a migration from M219 creates is registered (SchemaCatalogExtras, table-registration row)
    public void Spec2_GivenR4Migrations_WhenScanned_ThenNoUnregisteredTable()
    {
        var created = Regex.Matches(Regex.Replace(R4Sql(), @"--[^\n]*", string.Empty), @"CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?(\w+)\.(\w+)", RegexOptions.IgnoreCase)
            .Select(m => (Schema: m.Groups[2].Value, Table: m.Groups[3].Value)).ToList();
        var extras = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs")) ?? string.Empty;
        var registration = ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "table-registration.md")) ?? string.Empty;
        foreach (var (schema, table) in created)
        {
            Assert.Matches(new Regex($@"new\(\s*""{schema}""\s*,\s*""{table}"""), extras);
            Assert.Contains($"{schema}.{table}", registration, StringComparison.Ordinal);
        }
    }

    public static TheoryData<string, string> Additive() => new()
    {
        { "qualification_type basis_schema", @"ALTER\s+TABLE\s+app\.qualification_type\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?basis_schema\s+jsonb" },
        { "qualification_type ends_on_deactivation", @"ALTER\s+TABLE\s+app\.qualification_type\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?ends_on_deactivation\s+boolean[^;]*NOT\s+NULL[^;]*DEFAULT\s+false|ALTER\s+TABLE\s+app\.qualification_type\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?ends_on_deactivation\s+boolean[^;]*DEFAULT\s+false[^;]*NOT\s+NULL" },
        { "pack_record_link qualification", @"pack_record_link[^;]*link_kind[^;]*'qualification'" },
        { "asset_status_event official_order", @"asset_status_event[^;]*source[^;]*'official_order'" },
    };

    [Theory] // spec 2 / Z7: each additive schema change of the round is in a new migration (M219 or later)
    [MemberData(nameof(Additive))]
    public void Migrations_GivenR4Change_WhenSqlRead_ThenPresent(string what, string pattern)
    {
        Assert.True(Regex.IsMatch(R4Sql(), pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline), $"a new migration (M219 or later) carries: {what}");
    }

    [Fact] // spec 2 / Z7: each R4 migration has its lock line and its group in Migrations.cs
    public void Migrations_GivenR4Files_WhenLockAndClassesRead_ThenRegistered()
    {
        var files = R4SqlFiles().ToList();
        Assert.True(files.Count >= 1, "R4 ships at least one migration from M219");
        var lockPath = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(lockPath));
        var migrations = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")) ?? string.Empty;
        foreach (var f in files)
        {
            var group = Regex.Match(Path.GetFileName(f), @"^M\d{3}").Value;
            Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject(), p => p.Name.StartsWith($"Wrenchwell.Data.Migrations.Sql.{group}_", StringComparison.Ordinal));
            Assert.Matches(new Regex($@"Group\s*=>\s*""{group}"""), migrations);
        }
    }

    // ------------------------------------------------------------------------------------------- Z8 (FLT-47-AC3)

    [Fact] // FLT-47-AC3 / FL6 / Z8: no exclusive EndedOn > today in core C#, and EquipmentR12 and QualificationsR4 call one shared "ended" helper
    public void FLT47_AC3_GivenEndedComparisons_WhenScanned_ThenOneInclusiveHelper()
    {
        var exclusive = new Regex(@"EndedOn\s*>\s*(today|day|on|date)\b");
        var bad = SourceFiles.Value.Where(f => Rel(f.File).StartsWith("Wrenchwell.Modules.", StringComparison.Ordinal) && exclusive.IsMatch(f.Code)).Select(f => Rel(f.File)).ToList();
        Assert.True(bad.Count == 0, "an exclusive ended comparison: " + string.Join(", ", bad));
        var equipment = SourceFiles.Value.FirstOrDefault(f => Rel(f.File) == "Wrenchwell.Modules.Assets/EquipmentR12.cs");
        var quals = SourceFiles.Value.FirstOrDefault(f => Rel(f.File) == "Wrenchwell.Modules.Identity/QualificationsR4.cs");
        Assert.True(equipment.File is not null && quals.File is not null, "EquipmentR12.cs and QualificationsR4.cs exist");
        static HashSet<string> Helpers(string code) =>
            [.. Regex.Matches(code, @"\b([A-Z]\w*Ended\w*|\w*Ended[A-Z]\w*)\s*[\.(]").Select(m => m.Groups[1].Value).Where(n => n != "EndedOn")];
        var shared = Helpers(equipment.Code);
        shared.IntersectWith(Helpers(quals.Code));
        Assert.True(shared.Count >= 1, "EquipmentR12 and QualificationsR4 share an 'ended' helper; EquipmentR12 uses: " + string.Join(", ", Helpers(equipment.Code)));
    }

    [Fact] // FLT-47-AC3 negative control: the exclusive comparison the round removes is found by the pattern
    public void FLT47_AC3_GivenPlantedExclusiveComparison_WhenScanned_ThenFound()
    {
        Assert.Matches(new Regex(@"EndedOn\s*>\s*(today|day|on|date)\b"), "(q.EndedOn == null || q.EndedOn > today)");
        Assert.DoesNotMatch(new Regex(@"EndedOn\s*>\s*(today|day|on|date)\b"), "(q.EndedOn == null || q.EndedOn >= today)");
    }

    // ------------------------------------------------------------------------------------------- Z9 (content)

    private static JsonElement Content(JsonDocument d) => d.RootElement.GetProperty("content");

    private static JsonElement[] Items(JsonDocument d, string key) => Content(d).TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array ? [.. a.EnumerateArray()] : [];

    private static string? Str(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static JsonDocument Fleet()
    {
        Assert.True(File.Exists(FleetFile), $"the shipped Fleet content file exists: {FleetFile}");
        return JsonDocument.Parse(File.ReadAllBytes(FleetFile));
    }

    [Fact] // FLT-44..52 / contract 1 to 4 / Z9: fleet.pack.json is content 1.0.4 (effectiveFrom kept) with the four record types and their layouts
    public void FLT44_GivenFleetPack_WhenRead_ThenR4RecordTypesAndLayouts()
    {
        using var doc = Fleet();
        Assert.Equal("1.0.7", Str(Content(doc), "version")); // Run 13 Gate 4 (CS13-17): the regulation-basis retention_policies state their floors, so the shipped content is 1.0.7 (1.0.6 never changed in place); // Developer fix (R5, H20): raised from 1.0.5 (R5 content); // Developer fix (contract item 12, R4 copy-in): raised from 1.0.4, which the R3 close shipped
        Assert.Equal("2026-11-21", Str(Content(doc), "effectiveFrom")); // Developer fix (contract item 10, ruling F1271): the content is in force from 2026-11-21 (was 2027-01-15)
        var types = Items(doc, "record_types").Select(t => Str(t, "code")).ToList();
        var layouts = Items(doc, "record_layouts").Select(l => Str(l, "record_type_code")).ToList();
        foreach (var t in new[] { "periodic_inspector_evidence", "brake_inspector_evidence", "out_of_service_order", "roadside_inspection" })
        {
            Assert.Contains(t, types);
            Assert.Contains(t, layouts);
        }

        Assert.DoesNotContain("vehicle_file_record", types); // F1213
        Assert.DoesNotContain("official_oos_order", types); // FL1 naming
    }

    [Fact] // FLT-49 / F1215 / F1223 / Z9: the roadside layout uses occurrence.field inspected_at (no occurred_at_field key) and its retention row anchors on pack_record.field:inspected_at with a 12-month floor
    public void FLT49_GivenRoadsideContent_WhenRead_ThenOccurrenceFieldAndRetention()
    {
        using var doc = Fleet();
        var layout = Items(doc, "record_layouts").FirstOrDefault(l => Str(l, "record_type_code") == "roadside_inspection");
        Assert.True(layout.ValueKind == JsonValueKind.Object, "a roadside layout");
        Assert.True(layout.TryGetProperty("occurrence", out var occ) && Str(occ, "field") == "inspected_at", "occurrence.field is inspected_at (F1215)");
        Assert.DoesNotContain("occurred_at_field", doc.RootElement.GetRawText(), StringComparison.Ordinal);
        var raw = doc.RootElement.GetRawText();
        Assert.Contains("pack_record.field:inspected_at", raw, StringComparison.Ordinal);
        var clocks = Items(doc, "clock_templates");
        Assert.Contains(clocks, c => Str(c, "unit") == "hours");
        Assert.Contains(clocks, c => c.GetRawText().Contains("unverified", StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // FLT-44 / FLT-45 / FLT-47 / Z9: the two qualification types carry basis_schema, requires_evidence true and ends_on_deactivation true; their basis labels carry the unverified marker
    public void FLT44_GivenQualificationTypes_WhenRead_ThenBasisSchemaAndFlags()
    {
        using var doc = Fleet();
        foreach (var code in new[] { "periodic_vehicle_inspector", "brake_inspector" })
        {
            var item = Items(doc, "qualification_requirements").FirstOrDefault(i => i.TryGetProperty("qualification_type", out var t) && Str(t, "code") == code);
            Assert.True(item.ValueKind == JsonValueKind.Object, $"a qualification_requirements item of type {code}");
            var type = item.GetProperty("qualification_type");
            Assert.True(type.TryGetProperty("basis_schema", out var schema) && schema.ValueKind == JsonValueKind.Object, $"{code}: basis_schema");
            Assert.True(type.TryGetProperty("requires_evidence", out var ev) && ev.ValueKind == JsonValueKind.True, $"{code}: requires_evidence true");
            Assert.True(type.TryGetProperty("ends_on_deactivation", out var end) && end.ValueKind == JsonValueKind.True, $"{code}: ends_on_deactivation true");
            Assert.Contains("unverified", type.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("cdl_air_brake_tests_passed", doc.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    [Fact] // F1220 / FLT-48 / FLT-52 / Z9: notification types fleet_qualification_signing_override and fleet_roadside_clock_due; the class key return_blocking_record_types names out_of_service_order; the order layout's info note is unverified; the board and files definitions use their pack_* sources
    public void FLT48_GivenFleetPack_WhenRead_ThenNoticesReturnGateAndReports()
    {
        using var doc = Fleet();
        var notices = Items(doc, "notification_types").Select(n => Str(n, "code")).ToList();
        Assert.Contains("fleet_qualification_signing_override", notices);
        Assert.Contains("fleet_roadside_clock_due", notices);
        Assert.DoesNotContain("qualification_signing_override", notices);
        Assert.DoesNotContain("roadside_clock_due", notices);
        var vehicle = Items(doc, "asset_classes").FirstOrDefault(c => Str(c, "code") == "vehicle");
        Assert.True(vehicle.ValueKind == JsonValueKind.Object, "the vehicle class item");
        Assert.Contains("return_blocking_record_types", vehicle.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("out_of_service_order", vehicle.GetRawText(), StringComparison.Ordinal);
        var order = Items(doc, "record_layouts").FirstOrDefault(l => Str(l, "record_type_code") == "out_of_service_order");
        Assert.True(order.ValueKind == JsonValueKind.Object, "the order layout");
        Assert.True(order.TryGetProperty("info_note", out var note), "the order layout carries info_note");
        Assert.Contains("unverified", note.GetRawText() + order.GetRawText(), StringComparison.OrdinalIgnoreCase);
        var reports = Items(doc, "report_definitions");
        Assert.Contains(reports, r => (Str(r, "code") ?? string.Empty).Contains("board", StringComparison.Ordinal) && r.GetRawText().Contains("pack_fleet_board", StringComparison.Ordinal)
                                      && r.TryGetProperty("board_columns", out _));
        Assert.Contains(reports, r => r.GetRawText().Contains("pack_files_in_retention", StringComparison.Ordinal));
        Assert.NotEmpty(Items(doc, "dashboard_tiles"));
    }

    [Fact] // FL26 / F1226 / Z9: the R4 content stays structure only (the R1 FleetScan: no 396. outside citation, no appendix A, no claim word)
    public void FL26_GivenFleetPack_WhenScanned_ThenStructureOnly()
    {
        using var doc = Fleet();
        var findings = Run13RoundR1Tests.FleetScan("fleet.pack.json", doc.RootElement);
        Assert.True(findings.Count == 0, "Fleet content is structure only:\n" + string.Join("\n", findings));
    }
}
