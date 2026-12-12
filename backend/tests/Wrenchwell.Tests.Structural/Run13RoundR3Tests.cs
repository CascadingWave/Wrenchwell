using System.Text.Json;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13 R3 (QA, red first): structural checks of the maintenance, retention and periodic inspection round (FLT-18 to FLT-22, FLT-35 to
/// FLT-42; Functional Spec Fleet R3 sections 2, 4, 5, 7, 8, 9; build contract r3_contract.md items 1 to 13). Missing files make a test FAIL
/// with a message, never throw unhandled. QA decisions (each lives here once; the Developer honours them or raises them):
/// Y1. Events (contract 2, spec 7): the eleven new R3 events are string constants of backend/src C# and backticked rows of
///     docs/audit/event-catalog.md; the reused records.retentionstamp.anchored, records.retentionfloor.acknowledged and
///     records.retentionpolicy.pack_version_added (the spec's default_loaded) stay; the spec's records.retention.* spellings are not introduced.
/// Y2. PEN07 extended (spec 4): the event code of a signed pack record (pack_record_signed; the spec writes pack_record.signed) is a key of BOTH
///     PmEventCodes.AuditEventOf and ClockEventCodes.AuditEventOf, mapped to records.packsignature.signed; PmTargetTypes.All gains pack_flag.
/// Y3. fleet.pack.json is content 1.0.3 (effectiveFrom 2027-01-15 kept) with the R3 keys of contract items 1, 6, 7, 11 and no roadside
///     retention row (contract 5); it stays structure only (the R1 FleetScan: no 396. outside citation, no appendix A, no claim word; F1226
///     regex tripwire only, no list of component names) and ships zero component template items.
/// Y4. No regulatory number in C#: no AddDays/AddMonths/AddYears with a literal 3, 6, 12, 14 or 90 and no "396." string in
///     backend/src/Wrenchwell.Modules.* (the periods, maximums and citations are pack data).
/// Y5. No pack id branch in core: no string literal of an R3 pack code (the three record types, the two flags, the two report definitions) in
///     backend/src/Wrenchwell.Modules.* C# (comments excluded).
/// Y6. The new table rules.retention_anchor_stamp (or, if the Developer keeps one stamp table, rules.retention_stamp widened by clock_slot) is
///     registered: migration (after M216) with FORCE RLS, ww_tenant_isolation and tg_reject_delete, SchemaCatalogExtras row of its group,
///     migrations.lock.json entry, Migrations.cs group and a table-registration.md row.
/// Y7. Migrations (spec 2): pm_target target_type gains pack_flag and pack_flag_code; pm_schedule gains completion_sources; retention_policy
///     gains clock_slot and applies_to_class_code; custom_field_type_requirement gains default_value and asset_class_code; the derived_validity
///     derivation CHECK gains earliest_component_plus_months.
/// Y8. The core tracker seal refusal: the code pm_completion_by_record is a constant of Wrenchwell.Modules.Scheduling(.Contracts) and a test
///     in backend/tests/Wrenchwell.Tests.Integration names it beside a seal call.
/// Y9. Closeout: CloseoutService calls MissingAsync with the Closeout point (FG13) and no "Not available yet" literal remains in CloseoutService
///     or the wo-verify frontend files; WorkOrderTimelineSource is registered in WorkRegistration.cs.
/// Y10. Routes: GET /pack-records/{id}/print and /summary are mapped with .Requires(Areas.PackRecords, Actions.View); the print feature files
///     carry no "compliant".
/// Y11. pack_pm_coverage (cmp_pm_coverage) reads only PM, asset, class, site and location tables (no second schedule).
/// </summary>
public sealed class Run13RoundR3Tests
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

    private static IEnumerable<(string File, string Code)> CoreModules() =>
        SourceFiles.Value.Where(f => Path.GetRelativePath(Src, f.File).StartsWith("Wrenchwell.Modules.", StringComparison.Ordinal));

    private static string Rel(string f) => Path.GetRelativePath(Src, f).Replace('\\', '/');

    // ------------------------------------------------------------------------------------------- Y1 (contract 2, spec 7)

    public static readonly string[] Events =
    [
        "workorders.nature.assigned", "config.customfield.provisioned", "scheduling.pminstance.flag_target_applied", "scheduling.pmcycle.completed_by_record",
        "records.retentionpolicy.core_policy_added", "records.periodic.certified", "records.periodic.failure_orders_created", "records.periodic.followup_linked",
        "records.periodic.outside_recorded", "records.packrecord.printed", "assets.returntoservice.warned",
    ];

    public static TheoryData<string> EventData()
    {
        var data = new TheoryData<string>();
        foreach (var e in Events) data.Add(e);
        return data;
    }

    [Theory] // spec 7 / contract 2 / Y1: each new R3 event has three segments, is a string constant of backend/src C# and a backticked row of the event catalog
    [MemberData(nameof(EventData))]
    public void Events_GivenR3Event_WhenScanned_ThenConstantAndCatalogRow(string name)
    {
        Assert.Equal(3, name.Split('.').Length);
        var text = string.Join("\n", SourceFiles.Value.Select(f => f.Code));
        Assert.Matches(new Regex($@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(name)}"""), text);
        var catalog = ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")) ?? string.Empty;
        Assert.Contains($"`{name}`", catalog, StringComparison.Ordinal);
    }

    [Fact] // contract 2 / Y1: the reused events stay and the spec's records.retention.* spellings (anchor_stamped, floor_acknowledged, core_policy_added, default_loaded) are not introduced
    public void Events_GivenReusedRetentionEvents_WhenScanned_ThenKeptAndNoSpecSpelling()
    {
        var text = string.Join("\n", SourceFiles.Value.Select(f => f.Code));
        foreach (var kept in new[] { "records.retentionstamp.anchored", "records.retentionfloor.acknowledged", "records.retentionpolicy.pack_version_added" })
            Assert.Contains($"\"{kept}\"", text, StringComparison.Ordinal);
        foreach (var bad in new[] { "records.retention.anchor_stamped", "records.retention.floor_acknowledged", "records.retention.core_policy_added", "records.retention.default_loaded",
                     "scheduling.pm.completed_by_record", "scheduling.pm.flag_target_applied" })
            Assert.DoesNotContain($"\"{bad}\"", text, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Y2 (PEN07, spec 4)

    [Fact] // spec 4 / Y2: the signed pack record event code is a key of both allow-lists with the same audit action records.packsignature.signed
    public void PEN07_GivenSignedPackRecordCode_WhenBothDictionariesRead_ThenSameAction()
    {
        var code = new[] { "pack_record_signed", "pack_record.signed" }.FirstOrDefault(c => PmEventCodes.AuditEventOf.ContainsKey(c));
        Assert.True(code is not null, "PmEventCodes.AuditEventOf has the signed pack record code (pack_record_signed)");
        Assert.True(ClockEventCodes.AuditEventOf.TryGetValue(code!, out var clock), $"ClockEventCodes.AuditEventOf has {code}");
        Assert.Equal(PmEventCodes.AuditEventOf[code!], clock);
        Assert.Equal("records.packsignature.signed", clock);
        Assert.True(PmEventCodes.IsAllowed(code!), $"{code} is an allowed PM event code");
    }

    [Fact] // FLT-20 / spec 2 / Y2: PmTargetTypes.All gains pack_flag (asset, asset_class, location kept)
    public void FLT20_GivenPmTargetTypes_WhenRead_ThenPackFlagAdded()
    {
        Assert.Contains("pack_flag", PmTargetTypes.All);
        foreach (var t in new[] { "asset", "asset_class", "location" }) Assert.Contains(t, PmTargetTypes.All);
    }

    // ------------------------------------------------------------------------------------------- Y3 (contract 1, 5, 6, 7, 10, 11)

    private static JsonElement Content(JsonDocument d) => d.RootElement.GetProperty("content");

    private static JsonElement[] Items(JsonDocument d, string key) => Content(d).TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array ? [.. a.EnumerateArray()] : [];

    private static string? Str(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [Fact] // FLT-35/36/20/41/19/21/22/18/40/42 / contract 1 / Y3: fleet.pack.json is content 1.0.3 with the three record types, the two PM definitions (completion sources; the bus PM on flag fleet_bus), custom field nature, retention policies on work_order with two slots and class vehicle, the dvir and periodic report defaults, two ruleSets, two report definitions and fleet_return_with_overdue
    public void FLT35_GivenFleetPack_WhenRead_ThenR3ContentPresent()
    {
        Assert.True(File.Exists(FleetFile), $"the shipped Fleet content file exists: {FleetFile}");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(FleetFile));
        Assert.Equal("1.0.7", Str(Content(doc), "version")); // Run 13 Gate 4 (CS13-17): the regulation-basis retention_policies state their floors, so the shipped content is 1.0.7 (1.0.6 never changed in place); // Developer fix (R5, H20): raised from 1.0.5 (R5 content); // Developer fix (R4, contract item 12): raised from 1.0.4; Developer fix (R3 close): raised from 1.0.3, see FleetR3Support.ContentR3
        Assert.Equal("2026-11-21", Str(Content(doc), "effectiveFrom")); // Developer fix (F1271 effective date): the content is in force from 2026-11-21
        var types = Items(doc, "record_types").Select(t => Str(t, "code")).ToList();
        foreach (var t in new[] { "periodic_inspection_report", "bus_exit_test", "state_program_inspection" }) Assert.Contains(t, types);
        Assert.Contains("roadside_inspection", types); // Developer fix (Run 13 R4, contract 5): the roadside type ships in R4 (was absent in R3)
        Assert.DoesNotContain("intermodal_driver_report", types); // FLT-11 deferred

        var pms = Items(doc, "pm_definitions");
        Assert.Contains(pms, p => p.GetRawText().Contains("periodic_inspection_report", StringComparison.Ordinal) && p.TryGetProperty("completion_sources", out _));
        var busPm = pms.FirstOrDefault(p => p.GetRawText().Contains("bus_exit_test", StringComparison.Ordinal));
        Assert.True(busPm.ValueKind == JsonValueKind.Object, "a pm_definitions item completed by bus_exit_test");
        Assert.Contains("fleet_bus", busPm.GetRawText(), StringComparison.Ordinal);
        Assert.Equal("days", Str(busPm, "hard_max_unit"));
        Assert.Equal("block", Str(busPm, "hard_max_action"));

        Assert.Contains(Items(doc, "custom_fields"), f => Str(f, "code") == "nature");
        var policies = Items(doc, "retention_policies").Where(p => (Str(p, "record_type") ?? Str(p, "record_type_code")) == "work_order").ToList();
        Assert.True(policies.Count == 2, $"two work_order policies (slot 1 and slot 2), found {policies.Count}");
        Assert.All(policies, p => Assert.Contains("vehicle", p.GetRawText(), StringComparison.Ordinal));

        var dvir = Items(doc, "record_types").FirstOrDefault(t => Str(t, "code") == "periodic_inspection_report");
        Assert.True(dvir.TryGetProperty("retention", out var ret) && ret.ValueKind == JsonValueKind.Object, "periodic_inspection_report carries a retention default object");
        Assert.Contains("pack_record.field:inspection_date", ret.GetRawText(), StringComparison.Ordinal);

        var rules = doc.RootElement.GetRawText();
        Assert.Contains("assets.validity.periodic_inspection_report", rules, StringComparison.Ordinal);
        Assert.Contains("assets.validity.state_program_inspection", rules, StringComparison.Ordinal);
        Assert.Contains("earliest_component_plus_months", rules, StringComparison.Ordinal);
        var reports = Items(doc, "report_definitions").Select(r => Str(r, "code")).ToList();
        Assert.Contains("fleet.pm_coverage", reports);
        Assert.Contains("fleet.outside_copy_missing", reports);
        Assert.Contains(Items(doc, "notification_types"), n => Str(n, "code") == "fleet_return_with_overdue");
    }

    [Fact] // FLT-36-AC4 / FLT-38-AC4 / F1226 / Y3: the shipped Fleet file stays structure only (the R1 FleetScan: no 396. outside citation, no appendix A, no claim word) and ships zero component template items
    public void FLT36_AC4_GivenFleetPack_WhenScanned_ThenStructureOnlyAndNoComponentList()
    {
        Assert.True(File.Exists(FleetFile), $"the shipped Fleet content file exists: {FleetFile}");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(FleetFile));
        var findings = Run13RoundR1Tests.FleetScan("fleet.pack.json", doc.RootElement);
        Assert.True(findings.Count == 0, "Fleet content is structure only:\n" + string.Join("\n", findings));
        var layout = Items(doc, "record_layouts").FirstOrDefault(l => Str(l, "record_type_code") == "periodic_inspection_report");
        Assert.True(layout.ValueKind == JsonValueKind.Object, "a layout for periodic_inspection_report");
        var compact = Regex.Replace(layout.GetRawText(), @"\s+", string.Empty);
        Assert.DoesNotMatch(new Regex(@"""template_items"":\[\{"), compact);
        Assert.Contains("\"empty_allowed\":true", compact, StringComparison.Ordinal);
    }

    [Fact] // F1226 negative control: the tripwire finds a planted 396. section number and an appendix A reference outside citation in an R3-shaped item
    public void F1226_GivenPlantedStandardsText_WhenScanned_ThenFound()
    {
        using var planted = JsonDocument.Parse("""
            { "content": { "record_layouts": [ { "record_type_code": "periodic_inspection_report", "citation": "396.17(c)",
              "fields": [ { "code": "component", "label": "Brakes per 396.17 appendix A" } ] } ] } }
            """);
        var findings = Run13RoundR1Tests.FleetScan("planted.json", planted.RootElement);
        Assert.Contains(findings, f => f.Contains("396.", StringComparison.Ordinal));
        Assert.Contains(findings, f => f.Contains("appendix A", StringComparison.Ordinal));
        Assert.DoesNotContain(findings, f => f.Contains(".citation", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------- Y4 (PLT-37, no regulatory number in C#)

    [Fact] // PLT-37 / Y4: no AddDays/AddMonths/AddYears with a literal 3, 6, 12, 14 or 90 and no "396." string in backend/src/Wrenchwell.Modules.* C#
    public void PLT37_GivenCoreModules_WhenScanned_ThenNoRegulatoryLiteral()
    {
        var add = new Regex(@"\.Add(Days|Months|Years)\(\s*(3|6|12|14|90)\s*\)");
        var cite = new Regex(@"""[^""\n]*\b396\.\d+[^""\n]*""");
        var bad = CoreModules().SelectMany(f => add.Matches(f.Code).Concat(cite.Matches(f.Code)).Select(m => $"{Rel(f.File)}: {m.Value}")).ToList();
        Assert.True(bad.Count == 0, "a regulatory number in core C#: " + string.Join(", ", bad));
    }

    // ------------------------------------------------------------------------------------------- Y5 (FL1, no pack id branch)

    public static TheoryData<string> PackCodes() => new()
    {
        "periodic_inspection_report", "bus_exit_test", "state_program_inspection", "fleet_bus", "fleet_public_road", "fleet.pm_coverage", "fleet.outside_copy_missing",
        "fleet_return_with_overdue",
    };

    [Theory] // FL1 / spec 9 / Y5: no R3 pack code is a string literal of backend/src/Wrenchwell.Modules.* C# (the core never branches on pack data ids)
    [MemberData(nameof(PackCodes))]
    public void FL1_GivenCoreModules_WhenScanned_ThenNoR3PackCodeLiteral(string code)
    {
        var bad = CoreModules().Where(f => f.Code.Contains($"\"{code}\"", StringComparison.Ordinal)).Select(f => Rel(f.File)).ToList();
        Assert.True(bad.Count == 0, $"the pack code \"{code}\" is a literal in core code: " + string.Join(", ", bad));
    }

    // ------------------------------------------------------------------------------------------- Y6 (registration of the new table)

    private static (string? File, string? Group) MigrationCreating(string table)
    {
        var file = Files(SqlDir, "*.sql").FirstOrDefault(f => Regex.IsMatch(File.ReadAllText(f), $@"CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?{Regex.Escape(table)}\b", RegexOptions.IgnoreCase));
        return (file, file is null ? null : Regex.Match(Path.GetFileName(file), @"^M\d{3}").Value);
    }

    private static string R3Sql() => string.Join("\n", Files(SqlDir, "*.sql").Where(f => string.CompareOrdinal(Path.GetFileName(f), "M217") >= 0).Select(File.ReadAllText));

    [Fact] // FLT-21 / spec 2 / Y6: the slot stamp table is registered (migration after M216 with FORCE RLS, ww_tenant_isolation, tg_reject_delete; SchemaCatalogExtras, lock, Migrations.cs, table-registration row), or rules.retention_stamp is widened by clock_slot in its unique key
    public void FLT21_GivenSlotStampStorage_WhenCatalogAndLockRead_ThenRegistered()
    {
        var (file, group) = MigrationCreating("rules.retention_anchor_stamp");
        if (file is null)
        {
            Assert.Matches(new Regex(@"ALTER\s+TABLE\s+rules\.retention_stamp\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?clock_slot\b", RegexOptions.IgnoreCase), R3Sql());
            Assert.Matches(new Regex(@"UNIQUE[^;]*retention_stamp[^;]*clock_slot|retention_stamp[^;]*UNIQUE[^;]*clock_slot", RegexOptions.IgnoreCase | RegexOptions.Singleline), R3Sql());
            return;
        }

        Assert.True(string.CompareOrdinal(group, "M216") > 0, $"the migration is new (after M216): {group}");
        var sql = File.ReadAllText(file);
        foreach (var t in new[] { "FORCE ROW LEVEL SECURITY", "ww_tenant_isolation", "tg_reject_delete", "clock_slot" }) Assert.Contains(t, sql, StringComparison.OrdinalIgnoreCase);
        var extras = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs")) ?? string.Empty;
        Assert.Matches(new Regex($@"new\(\s*""rules""\s*,\s*""retention_anchor_stamp""\s*,\s*""{group}"""), extras);
        var lockPath = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(lockPath));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject(), p => p.Name.StartsWith($"Wrenchwell.Data.Migrations.Sql.{group}_", StringComparison.Ordinal));
        var migrations = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")) ?? string.Empty;
        Assert.Matches(new Regex($@"Group\s*=>\s*""{group}"""), migrations);
        var registration = ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "table-registration.md")) ?? string.Empty;
        Assert.Contains("rules.retention_anchor_stamp", registration, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Y7 (spec 2 migrations)

    public static TheoryData<string, string> Additive() => new()
    {
        { "pm_target pack_flag", @"pm_target[^;]*target_type[^;]*'pack_flag'" },
        { "pm_target pack_flag_code", @"ALTER\s+TABLE\s+app\.pm_target\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?pack_flag_code\b" },
        { "pm_schedule completion_sources", @"ALTER\s+TABLE\s+app\.pm_schedule\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?completion_sources\s+jsonb" },
        { "retention_policy clock_slot", @"ALTER\s+TABLE\s+rules\.retention_policy\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?clock_slot\b" },
        { "retention_policy applies_to_class_code", @"ALTER\s+TABLE\s+rules\.retention_policy\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?applies_to_class_code\b" },
        { "custom_field_type_requirement default_value", @"ALTER\s+TABLE\s+app\.custom_field_type_requirement\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?default_value\b" },
        { "custom_field_type_requirement asset_class_code", @"ALTER\s+TABLE\s+app\.custom_field_type_requirement\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?asset_class_code\b" },
        { "derived_validity derivation", @"derived_validity[^;]*derivation_code[^;]*'earliest_component_plus_months'" },
    };

    [Theory] // spec 2 / Y7: each additive schema change of the round is in a new migration (M217 or later)
    [MemberData(nameof(Additive))]
    public void Migrations_GivenR3Change_WhenSqlRead_ThenPresent(string what, string pattern)
    {
        Assert.True(Regex.IsMatch(R3Sql(), pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline), $"a new migration (M217 or later) carries: {what}");
    }

    // ------------------------------------------------------------------------------------------- Y8 (FL15, the seal refusal path has a test)

    [Fact] // FLT-35-AC4 / FL15 / Y8: pm_completion_by_record is a constant of the Scheduling module and an integration test names it beside a seal call
    public void FLT35_AC4_GivenSealRefusal_WhenScanned_ThenConstantAndTested()
    {
        Assert.True(SourceFiles.Value.Any(f => Rel(f.File).StartsWith("Wrenchwell.Modules.Scheduling", StringComparison.Ordinal)
            && Regex.IsMatch(f.Code, @"const\s+string\s+\w+\s*=\s*""pm_completion_by_record""")), "a Scheduling constant carries pm_completion_by_record");
        var tests = Files(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration"), "*.cs").Select(File.ReadAllText)
            .Where(t => t.Contains("PmCompletionByRecord", StringComparison.Ordinal) || t.Contains("pm_completion_by_record", StringComparison.Ordinal)).ToList();
        Assert.True(tests.Any(t => t.Contains("SealAsync", StringComparison.Ordinal)), "an integration test asserts the seal refusal pm_completion_by_record");
    }

    // ------------------------------------------------------------------------------------------- Y9 (FG13, closeout list, timeline source)

    [Fact] // FLT-19 / FG13 / Y9: CloseoutService builds closeout missing items with the Closeout point of MissingAsync
    public void FLT19_GivenCloseoutService_WhenScanned_ThenClosePointEnforced()
    {
        var work = SourceFiles.Value.Where(f => Rel(f.File).StartsWith("Wrenchwell.Modules.Work/", StringComparison.Ordinal) && Path.GetFileName(f.File).StartsWith("Closeout", StringComparison.Ordinal)).ToList();
        Assert.True(work.Count >= 1, "the closeout service files exist");
        Assert.Contains(work, f => Regex.IsMatch(f.Code, @"MissingAsync\([^;]*CustomFieldRequiredAt\.Closeout", RegexOptions.Singleline));
        Assert.Contains(work, f => f.Code.Contains("\"custom_field\"", StringComparison.Ordinal));
    }

    [Fact] // FLT-42-AC4 / Y9: no "Not available yet" literal in CloseoutService or the wo-verify frontend files
    public void FLT42_AC4_GivenCloseoutAndWoVerify_WhenScanned_ThenNoPlaceholder()
    {
        var service = ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Work", "CloseoutService.cs"));
        Assert.True(service is not null, "CloseoutService.cs exists");
        Assert.DoesNotContain("Not available yet", StripComments(service!), StringComparison.Ordinal);
        var front = Files(Path.Combine(RepoRoot, "frontend", "src", "app"), "*.*").Where(f => f.Contains("wo-verify", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(front.Count >= 1, "the wo-verify frontend files exist");
        Assert.All(front, f => Assert.DoesNotContain("Not available yet", File.ReadAllText(f), StringComparison.Ordinal));
    }

    [Fact] // FLT-19 / Y9: a WorkOrderTimelineSource (ITimelineSource) exists and is registered in WorkRegistration.cs
    public void FLT19_GivenTimelineSource_WhenScanned_ThenRegistered()
    {
        Assert.Contains(SourceFiles.Value, f => Regex.IsMatch(f.Code, @"class\s+WorkOrderTimelineSource\b[^{]*ITimelineSource"));
        var reg = ReadOrNull(Path.Combine(Src, "Wrenchwell.Hosting", "WorkRegistration.cs")) ?? string.Empty;
        Assert.Contains("WorkOrderTimelineSource", StripComments(reg), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Y10 (routes, print strings)

    [Theory] // FLT-38 / spec 5 / Y10: the print and summary routes are mapped with .Requires(Areas.PackRecords, Actions.View)
    [InlineData("print")]
    [InlineData("summary")]
    public void FLT38_GivenPrintRoutes_WhenScanned_ThenRequirePackRecordsView(string leaf)
    {
        var segs = new List<string>();
        foreach (var t in Files(Path.Combine(Src, "Wrenchwell.Api"), "*.cs").Select(f => StripComments(File.ReadAllText(f))))
        {
            var starts = Regex.Matches(t, @"\.Map(Get|Post|Put|Patch|Delete)\(").Select(m => m.Index).ToList();
            for (var i = 0; i < starts.Count; i++)
            {
                var seg = t[starts[i]..(i + 1 < starts.Count ? starts[i + 1] : t.Length)];
                if (Regex.IsMatch(seg, $@"^\.MapGet\(\s*""(/pack-records)?/\{{id(:guid)?\}}/{leaf}""")) segs.Add(seg);
            }
        }

        // Developer fix after green run 1: the Run 12 permit group maps its own "/{id:guid}/print" (PermitEndpoints), so the pack record route is the
        // one whose handler is a pack record service
        var seg1 = Assert.Single(segs, s => s.Contains("PackRecord", StringComparison.Ordinal));
        Assert.Matches(new Regex(@"\.Requires\(\s*(Areas\.PackRecords|PR)\s*,\s*Actions\.View\s*\)"), seg1);
    }

    [Fact] // FLT-38-AC4 / Y10: the pack record print feature files carry no "compliant"
    public void FLT38_AC4_GivenPrintFeature_WhenScanned_ThenNoClaimWord()
    {
        var files = Files(Path.Combine(RepoRoot, "frontend", "src", "app"), "*.ts").Concat(Files(Path.Combine(RepoRoot, "frontend", "src", "app"), "*.html"))
            .Where(f => f.Contains("pack-record-print", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(files.Count >= 1, "the lazy pack-record-print feature exists");
        Assert.All(files, f => Assert.DoesNotContain("compliant", File.ReadAllText(f), StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------------------------------- Y11 (FLT-18-AC3, no second schedule)

    [Fact] // FLT-18-AC3 / Y11: the cmp_pm_coverage query reads only PM, asset, class, site and location tables
    public void FLT18_AC3_GivenCoverageQuery_WhenScanned_ThenReadsOnlyPmAndAssetTables()
    {
        var file = SourceFiles.Value.FirstOrDefault(f => Rel(f.File).StartsWith("Wrenchwell.Modules.Reporting", StringComparison.Ordinal) && f.Code.Contains("cmp_pm_coverage", StringComparison.Ordinal));
        Assert.True(file.File is not null, "a Reporting file defines cmp_pm_coverage");
        var at = file.Code.IndexOf("cmp_pm_coverage", StringComparison.Ordinal);
        var window = file.Code[at..Math.Min(file.Code.Length, at + 6000)];
        var tables = Regex.Matches(window, @"\b(app|rules|platform)\.([a-z_]+)\b").Select(m => m.Value).Distinct().ToList();
        Assert.True(tables.Count >= 2, "the query names its tables: " + string.Join(", ", tables));
        var allowed = new Regex(@"^app\.(asset|asset_[a-z_]+|pm_[a-z_]+|site|location[a-z_]*)$");
        var bad = tables.Where(t => !allowed.IsMatch(t)).ToList();
        Assert.True(bad.Count == 0, "cmp_pm_coverage reads only PM and asset tables; also found: " + string.Join(", ", bad));
    }
}
