using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 9 round R6 (coupling, checklists, instruments, hooks: PEN-41 to PEN-47, AM-18, AM-19, AM-20, AM-24; RS-19; D18, D19, D28 to D30)
/// structural checks, red first (QA). Every scanner has a planted control proving it can fail; the R3 matchers are reused
/// (Run9RoundR3Tests.EventFindings, TableFindings; Run9RoundR5Tests.AmFindings). QA decisions (each lives here once; the binding API contract is the
/// doc comment of backend/tests/Wrenchwell.Tests.Integration/Run9/R6Support.cs T1 to T10):
/// W1. Events: the 21 R6 names are string constants of some Contracts class, each backticked in docs/audit/event-catalog.md.
/// W2. Migrations (K658 ruling): R6 schema lives in M100 to M109 only (M001 to M099 frozen; R7 is M110 to M119), each registered in Migrations.cs
///     and the lock file; additive or relaxing only (no DROP TABLE, DROP COLUMN or RENAME); no extension (the pair guard is a constraint trigger,
///     K5 A3). Checks read the concatenated M100 to M109 text.
/// W3. Tables asset_coupling, derived_validity, checklist_limit_set, part_flag_check, part_check_warning, timed_entry_plan, record_timed_entry follow
///     the conventions (composite PK, UUIDv7, FORCE RLS, ww_tenant_isolation, REVOKE ALL FROM PUBLIC, no DELETE grant, tg_bump_row_version and
///     tg_reject_delete), each with a record type (purge false) in system-seed.json and a SchemaCatalogExtras row; a Run 9 Isolation class names each
///     with NC1_ and NC2_.
/// W4. Column changes and CHECK widenings restate the full lists: checklist_template_attachment.target_kind (work_order_type, asset_class, asset,
///     pack_flag), reminder_log.item_type (the twelve values of M099 plus derived_validity and timed_entry), the work_order_step immutable list
///     re-created with the earlier columns plus limit_key and on_out_of_range (K5 A9); the C# mirror ReminderItemTypes names the two new types.
/// W5. Seeds, jobs and scans: notification types derived_validity_due and timed_entry_missed; DerivedValidityJobs and TimedEntryReminderJobs in
///     Hosting and the per-organization cycle; ValidityDeriver has no float or double and names its three derivation codes; the AI and Automation
///     modules never reach the coupling, limit set, part check, timed entry or validity writers (D30); IPartAttributeCheck lives in
///     Inventory.Contracts (the sanctioned seam); no handover-log or vendor-work object is added (AM-20-AC2).
/// W6. AM doc scans read the repo module rows, the entries and docs/requirements/run9-amendment-log.md, with planted-old-text controls; the pack
///     source checks (AM-18-AC2, AM-19-AC2) read the KB Business_Requirements folder (WW_KB_ROOT, default the product working folder).
/// </summary>
public sealed class Run9RoundR6Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static string StripSql(string sql) => Regex.Replace(sql.Replace("\r\n", "\n", StringComparison.Ordinal), @"--[^\n]*", string.Empty);

    private static readonly string[] Excluded = ["bin", "obj"];

    private static IEnumerable<string> SourceFiles(string root, params string[] patterns) =>
        patterns.SelectMany(p => Directory.EnumerateFiles(root, p, SearchOption.AllDirectories))
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    private static string Catalog => File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));

    private static string Doc(params string[] parts) => File.ReadAllText(Path.Combine([RepoRoot, .. parts])).Replace("\r\n", "\n", StringComparison.Ordinal);

    // ============================================================================ W1: events

    public static TheoryData<string> R6Events() =>
    [
        "assets.coupling.started", "assets.coupling.ended", "assets.coupling.corrected", "assets.validity.derived", "assets.validity.superseded", "assets.validity.reminded",
        "workorders.checklist.attached_by_flag", "checklists.limitset.created", "checklists.limitset.updated", "checklists.limitset.retired", "workorders.step.range_actioned",
        "workorders.reading.instrument_named", "inventory.partcheck.created", "inventory.partcheck.updated", "inventory.partcheck.retired", "inventory.partcheck.warned",
        "records.timedentryplan.started", "records.timedentry.recorded", "records.timedentry.addended", "records.timedentry.missed", "records.timedentryplan.ended",
    ];

    private static readonly Lazy<HashSet<string>> ContractConsts = new(() =>
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.GetFiles(AppContext.BaseDirectory, "Wrenchwell.*.Contracts.dll"))
        {
            Assembly asm;
            try
            {
                asm = Assembly.Load(new AssemblyName(Path.GetFileNameWithoutExtension(f)));
            }
            catch (FileNotFoundException)
            {
                continue;
            }

            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = [.. e.Types.OfType<Type>()];
            }

            foreach (var t in types)
            {
                foreach (var fld in t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(x => x.IsLiteral && x.FieldType == typeof(string)))
                    set.Add((string)fld.GetRawConstantValue()!);
            }
        }

        return set;
    });

    [Theory] // spec 7 / RS audit: each R6 event is a constant of a Contracts class and backticked in the event catalog (red until R6)
    [MemberData(nameof(R6Events))]
    public void R6_Events_GivenNewEvent_WhenScanned_ThenConstantAndCatalogued(string name)
    {
        var f = Run9RoundR3Tests.EventFindings(name, ContractConsts.Value, Catalog);
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // W1 control: a planted unknown name is reported; the existing checklists.template.updated (reused by PEN-43) is catalogued (green guard)
    public void R6_Events_Control_GivenPlantedAndExisting_WhenScanned_ThenReportedOrClean()
    {
        Assert.NotEmpty(Run9RoundR3Tests.EventFindings("assets.qa.no_such_event", ContractConsts.Value, Catalog));
        Assert.Contains("inventory.part.updated", ContractConsts.Value);
    }

    // ============================================================================ W2: M100 to M109

    private static string[] R6Files() =>
        [.. Directory.GetFiles(SqlDir, "M1*.sql").Where(f => Regex.IsMatch(Path.GetFileName(f), @"^M10\d_")).OrderBy(f => f, StringComparer.Ordinal)];

    private static string R6Sql()
    {
        var files = R6Files();
        Assert.True(files.Length > 0, "Migrations/Sql/M100_*.sql to M109_*.sql exist (K658: R6 uses M100 to M109)");
        return string.Join("\n", files.Select(f => StripSql(File.ReadAllText(f))));
    }

    [Fact] // W2 / K658: every R6 migration (M100 to M109) is registered in Migrations.cs and the lock file; no DROP TABLE, DROP COLUMN or RENAME; no CREATE EXTENSION
    public void R6_GivenMigrations_WhenRead_ThenRegisteredLockedAdditive()
    {
        var files = R6Files();
        Assert.NotEmpty(files);
        var registry = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs"));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        var locked = doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var f in files)
        {
            var name = Path.GetFileNameWithoutExtension(f);
            var no = name[1..4];
            Assert.Matches($@"\[Migration\(""\d{{8}}000{no}_{Regex.Escape(name)}""\)\]", registry);
            Assert.Contains("Wrenchwell.Data.Migrations.Sql." + Path.GetFileName(f), locked);
        }

        var sql = R6Sql();
        Assert.DoesNotMatch(@"(?i)\bDROP\s+(TABLE|COLUMN)\b|\bRENAME\s+(COLUMN|TO)\b", sql);
        Assert.DoesNotMatch(@"(?i)btree_gist|CREATE\s+EXTENSION", sql);
    }

    [Fact] // W2 control (green guard of the freeze): the R6 range regex picks M100..M109 and never M099 or M110
    public void R6_Control_GivenFileNames_WhenMatched_ThenRangeOnly()
    {
        Assert.Matches(@"^M10\d_", "M105_Couplings.sql");
        Assert.DoesNotMatch(@"^M10\d_", "M099_PermitsDocumentsHolds.sql");
        Assert.DoesNotMatch(@"^M10\d_", "M110_PlatformExport.sql");
    }

    // ============================================================================ W3: tables

    public static TheoryData<string> NewTables() =>
        ["asset_coupling", "derived_validity", "checklist_limit_set", "part_flag_check", "part_check_warning", "timed_entry_plan", "record_timed_entry"];

    [Theory] // W3 conventions (red until R6)
    [MemberData(nameof(NewTables))]
    public void R6_GivenNewTable_WhenRead_ThenConventions(string table)
    {
        var sql = R6Sql();
        var f = Run9RoundR3Tests.TableFindings(sql, table);
        foreach (var trg in new[] { "tg_bump_row_version", "tg_reject_delete" })
        {
            if (!Regex.IsMatch(sql, $@"(?is)CREATE\s+TRIGGER\s+{trg}\s+BEFORE\s+(UPDATE|DELETE)\s+ON\s+app\.{table}\b")) f.Add(trg);
        }

        Assert.True(f.Count == 0, $"app.{table}: " + string.Join("; ", f));
    }

    [Theory] // W3 / RS retention (O3): a record type (purge false) for each new table and a SchemaCatalogExtras row (red until R6)
    [MemberData(nameof(NewTables))]
    public void R6_GivenNewTable_WhenRegistrationRead_ThenRecordTypeAndCatalogRow(string table)
    {
        using var seed = Seed();
        var hit = seed.RootElement.GetProperty("record_types").EnumerateArray().Where(t => t.TryGetProperty("table", out var tb) && tb.GetString() == "app." + table).ToList();
        Assert.True(hit.Count == 1, $"system-seed.json has one record type for app.{table} (found {hit.Count})");
        Assert.False(hit[0].GetProperty("purge").GetBoolean(), $"{table}: purge false");
        Assert.Matches($@"new\(""app"",\s*""{table}""", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "SchemaCatalogExtras.cs")));
    }

    [Fact] // O1 / D28: a Run 9 integration class with "Isolation" in its name names each R6 table and carries NC1_ and NC2_ (green once the class exists)
    public void R6_GivenIsolationClasses_WhenScanned_ThenEveryTableCovered()
    {
        var dir = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", "Run9");
        var classes = Directory.GetFiles(dir, "*.cs").Select(File.ReadAllText)
            .Where(t => Regex.IsMatch(t, @"\bclass\s+\w*Isolation\w*\b") && t.Contains("NC1_", StringComparison.Ordinal) && t.Contains("NC2_", StringComparison.Ordinal)).ToList();
        foreach (var table in new[] { "asset_coupling", "derived_validity", "checklist_limit_set", "part_flag_check", "part_check_warning", "timed_entry_plan", "record_timed_entry" })
            Assert.True(classes.Any(t => t.Contains($"\"{table}\"", StringComparison.Ordinal)), $"an Isolation class names {table} with NC1_ and NC2_");
    }

    // ============================================================================ W4: columns, CHECK widenings, triggers

    public static readonly string[] ReminderTypesBefore =
        ["pm_instance", "pm_cycle", "clock", "inspection", "vendor_insurance_certificate", "stock_lot", "calibration_record", "clock_hours_warning", "clock_escalation", "qualification",
         "work_order_permit", "controlled_document"];

    public static readonly string[] StepImmutableBefore =
        ["work_order_id", "work_order_asset_id", "sequence", "source_template_id", "source_version_id", "source_step_id", "step_type", "label", "help_text", "required", "before_start",
         "block_mode", "unit_id", "min_value", "max_value", "meter_id", "max_length", "min_count", "allow_before_after", "meaning_id", "signer_role_id", "choices", "on_fail",
         "notify_role_ids", "notify_user_ids", "follow_up_type_id", "offer_out_of_service", "created_at", "created_by"];

    private static bool AddsColumn(string sql, string table, string column, string type = "") =>
        Regex.IsMatch(sql, $@"(?is)ALTER\s+TABLE\s+app\.{table}\s+[^;]*ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{column}\b\s*{type}");

    public static List<string> ColumnFindings(string sql)
    {
        var f = new List<string>();
        foreach (var (table, column, type) in new[]
                 {
                     ("checklist_template_attachment", "pack_flag_definition_id", "uuid"), ("checklist_template_step", "limit_key", "text"), ("checklist_template_step", "on_out_of_range", "text"),
                     ("work_order_step", "limit_key", "text"), ("work_order_step", "on_out_of_range", "text"), ("work_order_step", "instrument_asset_id", "uuid"),
                     ("work_order_step", "instrument_reason", "text"), ("inspection_reading", "instrument_asset_id", "uuid"), ("inspection_reading", "instrument_reason", "text"),
                     ("part", "food_grade", "boolean"),
                 })
        {
            if (!AddsColumn(sql, table, column, type)) f.Add($"app.{table}.{column} {type}");
        }

        var attach = Regex.Match(sql, @"(?is)checklist_template_attachment[^;]*CHECK\s*\([^;]*target_kind[^;]*");
        foreach (var v in new[] { "work_order_type", "asset_class", "asset", "pack_flag" })
        {
            if (!attach.Success || !attach.Value.Contains($"'{v}'", StringComparison.Ordinal)) f.Add($"target_kind '{v}' (full list restated)");
        }

        if (!sql.Contains("ck_checklist_template_attachment_target", StringComparison.Ordinal)) f.Add("ck_checklist_template_attachment_target extended");
        var reminder = Regex.Match(sql, @"(?is)reminder_log[^;]*CHECK\s*\([^;]*item_type[^;]*");
        foreach (var v in ReminderTypesBefore.Concat(["derived_validity", "timed_entry"]))
        {
            if (!reminder.Success || !reminder.Value.Contains($"'{v}'", StringComparison.Ordinal)) f.Add($"reminder_log item type {v} (full list restated)");
        }

        var immutable = Regex.Match(sql, @"(?is)CREATE\s+TRIGGER\s+tg_immutable_keys\s+BEFORE\s+UPDATE\s+ON\s+app\.work_order_step\b[^;]*");
        foreach (var c in StepImmutableBefore.Concat(["limit_key", "on_out_of_range"]))
        {
            if (!immutable.Success || !immutable.Value.Contains($"'{c}'", StringComparison.Ordinal)) f.Add($"work_order_step immutable list '{c}' (K5 A9)");
        }

        if (immutable.Success && (immutable.Value.Contains("'instrument_asset_id'", StringComparison.Ordinal) || immutable.Value.Contains("'instrument_reason'", StringComparison.Ordinal)))
            f.Add("the instrument columns are result-side, not snapshot (PEN-45 design)");
        foreach (var name in new[]
                 {
                     "ctrg_asset_coupling_no_overlap", "ck_asset_coupling_order", "ck_asset_coupling_range", "ux_derived_validity_current", "tg_derived_validity_frozen",
                     "ck_checklist_limit_set_source", "ck_checklist_limit_set_range", "tg_record_timed_entry_guard", "ck_record_timed_entry_addendum",
                 })
        {
            if (!sql.Contains(name, StringComparison.Ordinal)) f.Add(name);
        }

        if (!Regex.IsMatch(sql, @"(?is)CREATE\s+(OR\s+REPLACE\s+)?FUNCTION\s+app\.record_is_closed\b")) f.Add("function app.record_is_closed");
        if (!Regex.IsMatch(sql, @"(?is)part_flag_check[^;]*CHECK\s*\([^;]*part_attribute[^;]*'food_grade'")) f.Add("part_flag_check.part_attribute IN ('food_grade')");
        if (!Regex.IsMatch(sql, @"(?is)on_out_of_range[^;]*CHECK\s*\([^;]*'none'[^;]*'notify'[^;]*'follow_up'[^;]*'follow_up_and_notify'")) f.Add("on_out_of_range CHECK list");
        return f;
    }

    [Fact] // W4 / PEN-41 to PEN-47 designs: the R6 migrations carry the columns, the restated CHECK lists, the re-created immutable list and the named guards (red until R6)
    public void R6_GivenMigrations_WhenRead_ThenColumnsChecksAndGuards()
    {
        var f = ColumnFindings(R6Sql());
        Assert.True(f.Count == 0, "missing: " + string.Join("; ", f));
    }

    [Fact] // W4 control: an empty text reports the findings; a planted list that drops an earlier reminder type reports it; a full list passes
    public void R6_Control_GivenPlantedSql_WhenMatched_ThenFindings()
    {
        Assert.Contains("app.part.food_grade boolean", ColumnFindings(string.Empty));
        Assert.DoesNotContain("app.part.food_grade boolean", ColumnFindings("ALTER TABLE app.part ADD COLUMN food_grade boolean;"));
        var dropped = "ALTER TABLE app.reminder_log ADD CONSTRAINT reminder_log_item_type_check CHECK (item_type IN ('derived_validity','timed_entry'));";
        Assert.Contains("reminder_log item type qualification (full list restated)", ColumnFindings(dropped));
        var full = $"ALTER TABLE app.reminder_log ADD CONSTRAINT reminder_log_item_type_check CHECK (item_type IN ({string.Join(",", ReminderTypesBefore.Concat(["derived_validity", "timed_entry"]).Select(v => $"'{v}'"))}));";
        Assert.DoesNotContain(ColumnFindings(full), x => x.StartsWith("reminder_log", StringComparison.Ordinal));
    }

    [Fact] // W4 / M099 baseline (green guard): the twelve earlier reminder types are exactly the list M099 restated (so the R6 restatement can be checked)
    public void R6_GivenM099_WhenRead_ThenReminderBaselineMatches()
    {
        var m099 = StripSql(File.ReadAllText(Directory.GetFiles(SqlDir, "M099_*.sql").Single()));
        var list = Regex.Match(m099, @"(?is)reminder_log_item_type_check\s+CHECK\s*\(\s*item_type\s+IN\s*\(([^)]*)\)").Groups[1].Value;
        Assert.Equal(ReminderTypesBefore.OrderBy(x => x), Regex.Matches(list, @"'(\w+)'").Select(m => m.Groups[1].Value).OrderBy(x => x));
    }

    [Fact] // W4 / PEN-42, PEN-47: the C# mirror ReminderItemTypes names derived_validity and timed_entry
    public void R6_GivenReminderItemTypes_WhenRead_ThenNewTypesMirrored()
    {
        var text = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "HandWritten", "Run4PmGeneration.cs"));
        var line = text.Split('\n').FirstOrDefault(l => l.Contains("ReminderItemTypes", StringComparison.Ordinal) && l.Contains('[')) ?? string.Empty;
        Assert.Contains("\"derived_validity\"", line, StringComparison.Ordinal);
        Assert.Contains("\"timed_entry\"", line, StringComparison.Ordinal);
    }

    // ============================================================================ W5: seeds, jobs, scans

    [Fact] // W5: the notification types of the two reminder jobs are seeded (red until R6)
    public void R6_GivenSeed_WhenRead_ThenNotificationTypes()
    {
        using var seed = Seed();
        foreach (var t in new[] { "derived_validity_due", "timed_entry_missed" })
            Assert.Contains(seed.RootElement.GetProperty("notification_types").EnumerateArray(), n => n.GetProperty("code").GetString() == t);
    }

    [Fact] // T3 / T8: the two new Worker jobs exist in Hosting and are called by the per-organization cycle
    public void R6_GivenHosting_WhenRead_ThenJobsRegistered()
    {
        var hosting = Path.Combine(Src, "Wrenchwell.Hosting");
        var all = string.Join("\n", SourceFiles(hosting, "*.cs").Select(File.ReadAllText));
        var cycle = File.ReadAllText(Path.Combine(hosting, "OrganizationJobs.cs"));
        foreach (var job in new[] { "DerivedValidityJobs", "TimedEntryReminderJobs" })
        {
            Assert.Matches($@"class\s+{job}\b", all);
            Assert.Contains(job, cycle, StringComparison.Ordinal);
        }
    }

    public static List<string> DeriverFindings(string text)
    {
        var f = new List<string>();
        var code = StripComments(text);
        if (Regex.IsMatch(code, @"\b(float|double|Single|Double)\b")) f.Add("float or double in ValidityDeriver (deterministic exact dates, D30)");
        foreach (var c in new[] { "inspection_hard_max", "end_of_month_plus_months", "performed_plus_days" })
        {
            if (!code.Contains($"\"{c}\"", StringComparison.Ordinal)) f.Add($"derivation code {c}");
        }

        return f;
    }

    [Fact] // W5 / PEN-42 design: ValidityDeriver exists (Scheduling module), names its fixed derivation codes and uses no float or double (red until R6)
    public void PEN42_GivenValidityDeriver_WhenScanned_ThenCodesAndNoFloat()
    {
        var files = SourceFiles(Src, "*.cs").Where(f => Regex.IsMatch(File.ReadAllText(f), @"\bclass\s+ValidityDeriver\b")).ToList();
        Assert.True(files.Count == 1, $"one ValidityDeriver class (found {files.Count})");
        var f = DeriverFindings(File.ReadAllText(files[0]));
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // W5 control
    public void PEN42_Control_GivenPlantedDeriver_WhenScanned_ThenNamed()
    {
        Assert.Contains("float or double in ValidityDeriver (deterministic exact dates, D30)", DeriverFindings("class ValidityDeriver { double x; }"));
        Assert.Empty(DeriverFindings("class ValidityDeriver { string[] c = [\"inspection_hard_max\", \"end_of_month_plus_months\", \"performed_plus_days\"]; }"));
    }

    public static List<string> AiWriterFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.Where(f => Regex.IsMatch(StripComments(f.Text), @"AssetCouplingService|ValidityDeriver|LimitSet\w*Service|PartCheck\w*Service|TimedEntryService|asset_coupling|derived_validity|checklist_limit_set|part_flag_check|record_timed_entry"))
            .Select(f => f.File)];

    [Fact] // W5 / D30: the AI and Automation modules never reference the coupling, validity, limit set, part check or timed entry writers
    public void R6_GivenAiAndAutomation_WhenScanned_ThenNoWritePath()
    {
        var dirs = Directory.GetDirectories(Src, "Wrenchwell.Modules.*").Where(d => Regex.IsMatch(Path.GetFileName(d), @"\.(Automation|Ai|AI)(\.|$)")).ToList();
        Assert.NotEmpty(dirs);
        var bad = AiWriterFindings(dirs.SelectMany(d => SourceFiles(d, "*.cs")).Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))));
        Assert.True(bad.Count == 0, "AI or automation reaching an R6 writer: " + string.Join(", ", bad));
    }

    [Fact] // W5 control
    public void R6_Control_GivenPlantedAiFile_WhenScanned_ThenNamed()
    {
        Assert.Equal(["a.cs"], AiWriterFindings([("a.cs", "await svc.StartAsync(); // AssetCouplingService\nclass X { AssetCouplingService s; }")]));
        Assert.Empty(AiWriterFindings([("a.cs", "class X { }")]));
    }

    [Fact] // W5 / PEN-46 design: the hook interface IPartAttributeCheck is declared in Inventory.Contracts with EvaluateAsync (red until R6)
    public void PEN46_GivenContracts_WhenReflected_ThenHookSeamExists()
    {
        var t = Assembly.Load(new AssemblyName("Wrenchwell.Modules.Inventory.Contracts")).GetTypes().FirstOrDefault(x => x.IsInterface && x.Name == "IPartAttributeCheck");
        Assert.True(t is not null, "IPartAttributeCheck in Wrenchwell.Modules.Inventory.Contracts");
        Assert.NotNull(t!.GetMethod("EvaluateAsync"));
    }

    [Fact] // W5 / PEN-45-AC3: the old impact limitation text is gone from the calibration service once readings name the instrument (red until R6)
    public void PEN45_AC3_GivenCalibrationService_WhenRead_ThenOldLimitationGone()
    {
        var text = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Inventory", "CalibrationService.cs"));
        Assert.DoesNotContain("not listed on the order is not shown", text, StringComparison.Ordinal);
    }

    // ============================================================================ routes

    private static readonly Lazy<bool> TestDb = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name") ?? throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env first.");
        if (!run.EndsWith("_test", StringComparison.Ordinal)) Environment.SetEnvironmentVariable("WW_Db__Name", run.Trim() + "_test");
        return true;
    });

    private static async Task<List<RouteEndpoint>> EndpointsAsync()
    {
        _ = TestDb.Value;
        await using var factory = new WebApplicationFactory<Program>();
        return [.. factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()];
    }

    private static string Norm(string route) => Regex.Replace(route.TrimEnd('/'), @"\{[^}]+\}", "{}");

    public static TheoryData<string, string, string, string> NewRoutes() => new()
    {
        { "POST", "/api/v1/assets/{}/couplings", "assets", "edit" },
        { "GET", "/api/v1/assets/{}/couplings", "assets", "view" },
        { "PUT", "/api/v1/assets/{}/couplings/{}/end", "assets", "edit" },
        { "PUT", "/api/v1/assets/{}/couplings/{}", "assets", "edit" },
        { "GET", "/api/v1/assets/{}/validity", "assets", "view" },
        { "GET", "/api/v1/checklists/limit-sets", "checklists", "administer" },
        { "GET", "/api/v1/checklists/limit-sets/{}", "checklists", "administer" },
        { "POST", "/api/v1/checklists/limit-sets", "checklists", "administer" },
        { "PUT", "/api/v1/checklists/limit-sets/{}", "checklists", "administer" },
        { "POST", "/api/v1/checklists/limit-sets/{}/retire", "checklists", "administer" },
        { "GET", "/api/v1/instruments/{}/readings", "assets", "view" },
        { "GET", "/api/v1/inventory/part-checks", "inventory", "administer" },
        { "GET", "/api/v1/inventory/part-checks/{}", "inventory", "administer" },
        { "POST", "/api/v1/inventory/part-checks", "inventory", "administer" },
        { "PUT", "/api/v1/inventory/part-checks/{}", "inventory", "administer" },
        { "POST", "/api/v1/inventory/part-checks/{}/retire", "inventory", "administer" },
    };

    [Theory] // routes (R6Support T2, T3, T5, T6, T7): each exists once and names its area and verb (red until R6)
    [MemberData(nameof(NewRoutes))]
    public async Task R6_GivenNewRoute_WhenEnumerated_ThenRequiresAreaAndVerb(string method, string route, string area, string verb)
    {
        var hit = (await EndpointsAsync()).Where(e => Norm(e.RoutePattern.RawText ?? string.Empty) == Norm(route) && (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Contains(method)).ToList();
        Assert.True(hit.Count == 1, $"{method} {route}: exactly one endpoint, found {hit.Count}");
        var p = hit[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(p is not null, $"{method} {route}: carries .Requires(area, verb)");
        Assert.Equal((area, verb), (p!.Area, p.Action));
    }

    [Fact] // T8: the timed entry routes exist once each and are not public (the parent's edit right is checked in the service, per parent kind)
    public async Task R6_GivenTimedEntryRoutes_WhenEnumerated_ThenExistAndNotPublic()
    {
        var all = await EndpointsAsync();
        foreach (var (method, route) in new[]
                 {
                     ("POST", "/api/v1/records/{}/{}/timed-plans"), ("GET", "/api/v1/records/{}/{}/timed-entries"), ("POST", "/api/v1/records/{}/{}/timed-plans/{}/entries"),
                     ("POST", "/api/v1/records/{}/{}/timed-plans/{}/entries/addendum"), ("POST", "/api/v1/records/{}/{}/timed-plans/{}/end"),
                 })
        {
            var hit = all.Where(e => Norm(e.RoutePattern.RawText ?? string.Empty) == route && (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Contains(method)).ToList();
            Assert.True(hit.Count == 1, $"{method} {route}: exactly one endpoint, found {hit.Count}");
            Assert.NotNull(hit[0].Metadata.GetMetadata<RequirePermissionAttribute>());
        }
    }

    [Fact] // AM-20-AC2: no handover-log or outside-vendor-work route or table was added by Run 9 (the wording change has no product effect); the external account route stays (PEN-33)
    public async Task AM20_AC2_GivenRoutesAndSchema_WhenScanned_ThenNoHandoverOrVendorWork()
    {
        var routes = (await EndpointsAsync()).Select(e => e.RoutePattern.RawText ?? string.Empty).ToList();
        // Run 12 (disclosed amendment, F853): S16 rules that the per-job lockout record carries its own handover ENTRY (a pack record entry, not WOM-53 core shift handover), so exactly the lockout-record handover route is allowed; every other handover/vendor/link route stays refused.
        Assert.DoesNotContain(routes.Where(r => !Regex.IsMatch(r, @"^/api/v1/lockout-records/{id:guid}/handover$")), r => Regex.IsMatch(r, @"(?i)handover|vendor-work|outside-work|shared-link|public-link"));
        Assert.Contains(routes, r => r.Contains("external-accounts", StringComparison.Ordinal));
        var run9 = string.Join("\n", Directory.GetFiles(SqlDir, "M*.sql").Where(f => int.TryParse(Path.GetFileName(f)[1..4], out var n) && n >= 84).Select(File.ReadAllText));
        Assert.DoesNotMatch(@"(?i)CREATE\s+TABLE\s+app\.\w*(handover|vendor_work)\w*", run9);
    }

    // ============================================================================ W6: AM docs

    private static string RowOf(string file, string id) =>
        Doc("docs", "requirements", "modules", file).Split('\n').FirstOrDefault(l => l.StartsWith($"| {id} |", StringComparison.Ordinal)) ?? string.Empty;

    private static string PhaseRow(string id) =>
        Doc("docs", "requirements", "cmms-phase-assignment.md").Split('\n').FirstOrDefault(l => l.StartsWith($"| {id} |", StringComparison.Ordinal)) ?? string.Empty;

    private static string Log => Doc("docs", "requirements", "run9-amendment-log.md");

    private static string? LogRow(string id) => Log.Split('\n').FirstOrDefault(l => l.StartsWith($"| {id} |", StringComparison.Ordinal));

    public static List<string> RowFindings(string row, string[] must, string[] mustNot, string original)
    {
        var f = new List<string>();
        foreach (var m in must)
        {
            if (!row.Contains(m, StringComparison.Ordinal)) f.Add($"lacks \"{m}\"");
        }

        foreach (var m in mustNot)
        {
            if (row.Contains(m, StringComparison.Ordinal)) f.Add($"still says \"{m}\"");
        }

        if (!row.Contains(original, StringComparison.Ordinal)) f.Add("lost its original text");
        return f;
    }

    private static void LogRowDated(string id, List<string> f)
    {
        var row = LogRow(id);
        if (row is null) f.Add($"no {id} row in the amendment log");
        else if (!Regex.IsMatch(row, @"\d{4}-\d{2}-\d{2}")) f.Add($"the {id} log row has no date");
    }

    [Fact] // AM-18-AC1: INV-05 says "Should when the Food pack is on" (row and phase list); INV-30 cites "FDA-24 to FDA-33" and no longer "FDA-07"; INV-30.md keeps its quotation, gains the dated block, stays Closed; one dated AM-18 log row (red until written)
    public void AM18_AC1_GivenDocs_WhenRead_ThenWordingApplied()
    {
        const string d = "cmms-business-requirements-D-parts-inventory-purchasing.md";
        var f = RowFindings(RowOf(d, "INV-05"), ["Should when the Food pack is on", "AM-18"], [], "**Food-grade flag** for lubricants and food-contact materials");
        f.AddRange(RowFindings(PhaseRow("INV-05"), ["Should when the Food pack is on"], [], "Food-grade flag for lubricants and food-contact materials").Select(x => "phase list: " + x));
        f.AddRange(RowFindings(RowOf(d, "INV-30"), ["FDA-24 to FDA-33"], ["FDA-07"], "**Measuring instruments** carry a calibration due date").Select(x => "INV-30: " + x));
        var entry = Doc("docs", "requirements", "entries", "INV-30.md");
        if (!entry.Contains("Amendment AM-18 (Run 9)", StringComparison.Ordinal)) f.Add("INV-30.md lacks the dated amendment block");
        if (!entry.Contains("FDA-07, a pack hook, Module F not drafted", StringComparison.Ordinal)) f.Add("INV-30.md lost the verbatim quotation");
        if (!Regex.IsMatch(entry, @"(?m)^status:\s*Closed\s*$")) f.Add("INV-30.md no longer Closed");
        LogRowDated("AM-18", f);
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // AM-19-AC1: AST-13 cites "REF-04, REF-05" and not REF-01; INV-31 cites "REF-09, REF-15" and not REF-02; one dated AM-19 log row (red until written)
    public void AM19_AC1_GivenDocs_WhenRead_ThenCitationsFixed()
    {
        var f = RowFindings(RowOf("cmms-business-requirements-C-assets-and-locations.md", "AST-13"), ["REF-04, REF-05"], ["REF-01"], "**Refrigerant appliance record** (pack)");
        f.AddRange(RowFindings(RowOf("cmms-business-requirements-D-parts-inventory-purchasing.md", "INV-31"), ["REF-09, REF-15"], ["REF-02"], "**Refrigerant cylinders** are stock").Select(x => "INV-31: " + x));
        LogRowDated("AM-19", f);
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // AM-20-AC1: WOM-53 and WOM-35 read "Could in the core; Should when the Safety pack is on"; the phase column still says Later; one dated AM-20 log row (red until written)
    public void AM20_AC1_GivenDocs_WhenRead_ThenConditionalPriority()
    {
        const string a = "cmms-business-requirements.md";
        const string phrase = "Could in the core; **Should when the Safety pack is on**";
        var f = RowFindings(RowOf(a, "WOM-53"), [phrase, "SAF-42"], [], "**Shift handover log**");
        f.AddRange(RowFindings(RowOf(a, "WOM-35"), [phrase, "SAF-43"], [], "Work assigned to an outside vendor or contractor").Select(x => "WOM-35: " + x));
        foreach (var id in new[] { "WOM-35", "WOM-53" })
        {
            var p = PhaseRow(id);
            if (!p.Contains("Should when the Safety pack is on", StringComparison.Ordinal)) f.Add($"{id} phase row lacks the note");
            if (!p.Contains("| Later |", StringComparison.Ordinal)) f.Add($"{id} phase is no longer Later");
        }

        LogRowDated("AM-20", f);
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // AM-24-AC1: WOM-13 carries "attached automatically", "pack flag (PEN-43)", "completed or skipped with a reason before Completed", "(PEN-45)"; WOM-14 "stored limits" and "(PEN-44)"; both entries carry a dated AM-24 block, keep their source lines and stay Closed; one dated AM-24 log row (red until written)
    public void AM24_AC1_GivenDocs_WhenRead_ThenAmendedSentences()
    {
        const string a = "cmms-business-requirements.md";
        var log = Log;
        var f = Run9RoundR5Tests.AmFindings(RowOf(a, "WOM-13"), Doc("docs", "requirements", "entries", "WOM-13.md"), log, "AM-24",
            ["attached automatically", "pack flag (PEN-43)", "completed or skipped with a reason before Completed", "(PEN-45)"], ["Amendment AM-24 (Run 9)", "PEN-43", "PEN-44", "PEN-45"],
            "Reusable templates and checklists with step types (pass/fail, number, text, photo, signature, pick-list), attachable to a work order, an asset, or an asset class");
        f.AddRange(Run9RoundR5Tests.AmFindings(RowOf(a, "WOM-14"), Doc("docs", "requirements", "entries", "WOM-14.md"), log, "AM-24",
            ["stored limits", "(PEN-44)"], ["Amendment AM-24 (Run 9)", "PEN-44"], "A failed step").Select(x => "WOM-14: " + x));
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // W6 controls: the CURRENT (old) texts fail the scans: INV-05 "Could (Food pack)", AST-13 citing REF-01, WOM-53 plain "Could"
    public void R6_AmControls_GivenOldTexts_WhenScanned_ThenFindings()
    {
        Assert.Contains("lacks \"Should when the Food pack is on\"",
            RowFindings("| INV-05 | **Food-grade flag** for lubricants and food-contact materials | Could (Food pack) |", ["Should when the Food pack is on"], [], "**Food-grade flag**"));
        Assert.Contains("still says \"REF-01\"", RowFindings("| AST-13 | **Refrigerant appliance record** (pack) | Should | SME:CL; REF-01 |", ["REF-04, REF-05"], ["REF-01"], "**Refrigerant appliance record**"));
        Assert.Contains("lost its original text", RowFindings("| WOM-53 | Could in the core; **Should when the Safety pack is on** |", [], [], "**Shift handover log**"));
        Assert.Empty(RowFindings("| X | a b c |", ["b"], ["z"], "a"));
    }

    private static string KbFile(string name) =>
        KbPath(name);

    private static string KbPath(string name)
    {
        var root = Environment.GetEnvironmentVariable("WW_KB_ROOT");
        var path = string.IsNullOrEmpty(root) ? string.Empty : Path.Combine(root, "Business_Requirements", name);
        if (!File.Exists(path)) Assert.Skip("The private requirements source is not available; set WW_KB_ROOT to run this check.");
        return path;
    }

    private static string PackRow(string file, string id) =>
        File.ReadAllLines(KbFile(file)).FirstOrDefault(l => l.StartsWith($"| {id} |", StringComparison.Ordinal)) ?? string.Empty;

    [Fact] // AM-18-AC2 (green guard of the source): FDA-24 is the instrument register, FDA-33 "Instrument used is recorded", FDA-07 the hygiene-design review
    public void AM18_AC2_GivenF2PackFile_WhenRead_ThenCitedRangeIsInstruments()
    {
        const string f2 = "cmms-business-requirements-F2-food-pack.md";
        Assert.Contains("**Instrument register", PackRow(f2, "FDA-24"), StringComparison.Ordinal);
        Assert.Contains("**Instrument used is recorded.**", PackRow(f2, "FDA-33"), StringComparison.Ordinal);
        Assert.Contains("**Hygiene-design review**", PackRow(f2, "FDA-07"), StringComparison.Ordinal);
    }

    [Fact] // AM-19-AC2 (green guard of the source): REF-04, REF-05, REF-09 and REF-15 begin with the stated meanings; REF-01 and REF-02 are the pack switch and pack content rows
    public void AM19_AC2_GivenF5PackFile_WhenRead_ThenCitedIdsMeanWhatTheEntrySays()
    {
        const string f5 = "cmms-business-requirements-F5-hvac-refrigerant-pack.md";
        foreach (var (id, start) in new[]
                 {
                     ("REF-04", "Appliance record = one independent refrigerant circuit"), ("REF-05", "Full charge is effective-dated"), ("REF-09", "Refrigerant transaction record per appliance"),
                     ("REF-15", "Cylinder register and reconciliation"), ("REF-01", "Pack switch and scope notice"), ("REF-02", "Pack content is data"),
                 })
            Assert.StartsWith($"| {id} | **{start}", PackRow(f5, id), StringComparison.Ordinal);
    }
}
