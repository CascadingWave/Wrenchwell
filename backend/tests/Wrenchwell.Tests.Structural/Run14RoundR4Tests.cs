using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 14 R4 (QA H17, red first): structural checks of Pack C round R4 (REF-36 to REF-47; Functional Spec Refrigerant R4 sections 2, 4, 5, 7,
/// 8, 9, 10, 11; Addendum RR11, RR12, RR15 to RR17, RC1, RC4, RC7, RC12, RC16). Missing files make a test FAIL with a message, never throw.
/// QA decisions (each lives here once; the Developer honours them or raises them):
/// Z1. Migrations: the R4 files are every Sql/M&lt;nnn&gt;_*.sql with nnn &gt;= 235 (H16 writes them in parallel from M236; M235 may be a review fix;
///     the spec's proposed M250 to M257 are superseded by RC16), each a Migrations.cs class and a migrations.lock.json line, additive or
///     relaxing only (no DROP COLUMN, no DELETE grant), together carrying the spec 2.4 columns.
/// Z2. Content is pack and content version 1.0.3 (RC1: R4 is 1.0.3; the spec's 1.0.4 is superseded) and carries the spec 2.1 items.
/// Z3. New events (spec 7) are three-segment constants of Wrenchwell.Modules.Refrigerant.Contracts (refrigerant.*) or
///     Wrenchwell.Modules.Work.Contracts (clocks.*) and backticked rows of docs/audit/event-catalog.md.
/// Z4. The R4 C# files are the files of the Refrigerant, Work and Scheduling projects whose names start with Exceedance, ExtensionRequest,
///     OverdueClock, OriginalPeriod, ClockVariant, ClockCorrection, RecordedClockExtension, WorkOrderTypesPack, WorkOrderTemplatesPack, PackWorkOrders
///     or PackEntryHook (spec 4 names).
/// </summary>
public sealed class Run14RoundR4Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static JsonObject Hvac() => (JsonNode.Parse(File.ReadAllText(Run14RoundR1Tests.HvacFile)) as JsonObject)!;

    private static JsonObject[] Items(JsonObject root, string key) => root["content"]?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static JsonObject? Item(JsonObject root, string key, string code) => Items(root, key).FirstOrDefault(i => (string?)i["code"] == code || (string?)i["record_type_code"] == code);

    private static List<string> R4SqlFiles() => !Directory.Exists(SqlDir) ? [] :
        [.. Directory.GetFiles(SqlDir, "M*.sql").Where(f => Regex.Match(Path.GetFileName(f), @"^M(\d{3})_").Groups[1].Value is { Length: 3 } n && int.Parse(n, System.Globalization.CultureInfo.InvariantCulture) >= 235)];

    private static string R4Sql() => string.Join("\n", R4SqlFiles().Select(File.ReadAllText));

    private static readonly string[] R4Prefixes =
    [
        "Exceedance", "ExtensionRequest", "OverdueClock", "OriginalPeriod", "ClockVariant", "ClockCorrection", "RecordedClockExtension", "WorkOrderTypesPack", "WorkOrderTemplatesPack",
        "PackWorkOrders", "PackEntryHook",
    ];

    private static List<(string Path, string Text)> R4Code() =>
        [.. new[] { "Wrenchwell.Modules.Refrigerant", "Wrenchwell.Modules.Work", "Wrenchwell.Modules.Scheduling" }
            .SelectMany(p => Run14RoundR1Tests.Files(Path.Combine(Src, p), "*.cs"))
            .Where(f => R4Prefixes.Any(x => Path.GetFileName(f).StartsWith(x, StringComparison.Ordinal)))
            .Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f)))];

    // ------------------------------------------------------------------------------------------- Z1 migrations

    [Fact] // spec 2.4 / RC16 / Z1: at least one R4 migration exists after M234; each is a Migrations.cs class (Group) and a migrations.lock.json line
    public void Migrations_GivenR4Files_WhenLockAndMigrationsRead_ThenRegistered()
    {
        var files = R4SqlFiles();
        Assert.True(files.Count > 0, "Z1: the R4 SQL migrations (M235 and later) exist");
        var migrations = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")) ?? string.Empty;
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        var locked = doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name).ToList();
        foreach (var f in files)
        {
            var group = Path.GetFileName(f)[..4];
            Assert.Matches(new Regex($@"Group\s*=>\s*""{group}"""), migrations);
            Assert.Contains(locked, n => n.StartsWith($"Wrenchwell.Data.Migrations.Sql.{group}_", StringComparison.Ordinal));
        }
    }

    [Fact] // spec 2.4 (M250..M256 of the spec) / Z1: the R4 SQL adds pack_record.source_ref with the partial unique index per organization and record type, the clock columns, variant_cap_days, the recorded extension status and its columns, the correction kind and cause with its unique index, and pack_item_code on work order types and templates
    public void Columns_GivenR4Sql_WhenRead_ThenSpecColumns()
    {
        var sql = R4Sql();
        Assert.False(string.IsNullOrWhiteSpace(sql), "Z1: the R4 SQL exists");
        foreach (var (table, col) in new[]
                 {
                     ("pack_record", "source_ref"), ("work_order_clock", "variant"), ("work_order_clock", "late_discovered"), ("work_order_clock", "closed_reason_kind"),
                     // QA H18 (spec-accuracy, disclosed): work_order_clock.second_input_local_date exists since M046, so R4 reads it and does not add it (spec 2.4 lists it under M251)
                     ("work_order_clock", "start_record_review_since"), ("clock_template_version", "variant_cap_days"),
                     ("work_order_clock_extension", "source_pack_record_id"), ("work_order_clock_extension", "submitted_on"), ("work_order_clock_extension", "request_clock_id"),
                     ("work_order_clock_correction", "kind"), ("work_order_clock_correction", "cause"), ("work_order_type_setting", "pack_item_code"), ("work_order_template", "pack_item_code"),
                 })
            Assert.Matches(new Regex($@"ALTER\s+TABLE\s+app\.{table}\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{col}\b", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"UNIQUE\s+INDEX\s+\w*source_ref\w*\s+ON\s+app\.pack_record\s*\(\s*org_id\s*,\s*record_type_id\s*,\s*source_ref\s*\)\s*WHERE\s+source_ref\s+IS\s+NOT\s+NULL", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"\(\s*org_id\s*,\s*clock_id\s*,\s*cause\s*\)\s*WHERE\s+cause\s+IS\s+NOT\s+NULL", RegexOptions.IgnoreCase), sql);
        foreach (var v in new[] { "'recorded'", "'industrial_process_shutdown'", "'not_applicable_start_corrected'", "'start_record'", "'second_input'", "'variant'" })
            Assert.Contains(v, sql, StringComparison.Ordinal);
    }

    [Fact] // spec 2.4 / RS: R4 SQL is additive or relaxing: no DROP COLUMN or DROP TABLE, no DELETE grant to ww_app, source_ref and late_discovered are write-once (named in a guard)
    public void Additive_GivenR4Sql_WhenRead_ThenNoDropNoDeleteWriteOnce()
    {
        var sql = R4Sql();
        Assert.False(string.IsNullOrWhiteSpace(sql), "Z1: the R4 SQL exists");
        Assert.DoesNotMatch(new Regex(@"DROP\s+(COLUMN|TABLE)\b", RegexOptions.IgnoreCase), sql);
        Assert.DoesNotMatch(new Regex(@"GRANT[^;]*\bDELETE\b[^;]*TO\s+ww_app", RegexOptions.IgnoreCase), sql);
        // F1398 (QA H18): a correction of a regulated start or due is always a person's act: corrected_by stays NOT NULL (no relaxation, no actor kind column)
        var code = string.Join("\n", R4SqlFiles().SelectMany(File.ReadAllLines).Where(l => !l.TrimStart().StartsWith("--", StringComparison.Ordinal)));
        Assert.DoesNotMatch(new Regex(@"ALTER\s+COLUMN\s+corrected_by|corrected_by[^;]*DROP\s+NOT\s+NULL|work_order_clock_correction\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?actor_kind", RegexOptions.IgnoreCase), code);
        Assert.Matches(new Regex(@"source_ref[^;]*(immutable|write.?once|frozen)|(immutable|write.?once|frozen)[^;]*source_ref", RegexOptions.IgnoreCase | RegexOptions.Singleline), sql);
        Assert.Matches(new Regex(@"late_discovered[^;]*(immutable|write.?once|frozen|guard)|(immutable|write.?once|frozen|guard)[^;]*late_discovered", RegexOptions.IgnoreCase | RegexOptions.Singleline), sql);
    }

    // ------------------------------------------------------------------------------------------- Z2 content

    [Fact] // RC1 / Z2: the shipped file is pack and content version 1.0.3
    public void Content_GivenShippedFile_WhenRead_ThenOnePointZeroPointThree()
    {
        var root = Hvac();
        Assert.Equal("1.0.6", (string?)root["pack"]?["version"]); // Run 14 R7 (H32, disclosed): 1.0.6 from R7 (RC1) // Run 14 R6 (H29, disclosed): 1.0.5 from R6 (RC1) // Run 14 R5 (H25, disclosed): the cumulative file is 1.0.4 from R5 (RC1)
        Assert.Equal("1.0.6", (string?)root["content"]?["version"]);
    }

    [Fact] // spec 2.1, 2.2, 2.3 / REF-41: the two record types are regulated, person-only, addenda only; the exceedance layout v1 carries the entry kinds of spec 2.2 and clock_governance {decision_verb refrigerant.approve, edit_verb refrigerant.edit, asset_field appliance, notify_type_prefix ref_}
    public void Content_GivenRecordTypes_WhenRead_ThenRegulatedLayoutsAndGovernance()
    {
        var root = Hvac();
        foreach (var code in new[] { "refrigerant_exceedance", "refrigerant_extension_request" })
        {
            var t = Item(root, "record_types", code);
            Assert.True(t is not null, $"spec 2.1: record type {code} is shipped");
            Assert.Contains("\"regulated\":true", t!.ToJsonString(), StringComparison.Ordinal);
        }

        var layout = Items(root, "record_layouts").FirstOrDefault(l => (string?)l["record_type_code"] == "refrigerant_exceedance");
        Assert.True(layout is not null, "spec 2.2: the exceedance layout v1 is shipped");
        var text = layout!.ToJsonString();
        foreach (var kind in new[] { "leak", "initial_test", "followup_test", "addition_warning", "decision", "outcome" }) Assert.Contains($"\"{kind}\"", text, StringComparison.Ordinal);
        foreach (var s in new[] { "held", "failed", "identified", "repaired", "not_repaired", "acknowledged" }) Assert.Contains($"\"{s}\"", text, StringComparison.Ordinal);
        var gov = layout["clock_governance"] ?? layout["layout"]?["clock_governance"];
        Assert.True(gov is not null, "spec 2.7: the layout carries clock_governance");
        Assert.Equal(["refrigerant.approve", "refrigerant.edit", "appliance", "ref_"],
            [(string?)gov!["decision_verb"], (string?)gov["edit_verb"], (string?)gov["asset_field"], (string?)gov["notify_type_prefix"]]);
    }

    [Fact] // spec 2.1 / RR15: work_order_types ref_inspection (regulated_inspection) and ref_repair (breakdown); four work_order_templates with type codes, checklist codes, and ref_leak_repair naming ref_failed_component; three checklist templates kind inspection empty_allowed
    public void Content_GivenWorkOrderKeys_WhenRead_ThenTypesTemplatesChecklists()
    {
        var root = Hvac();
        Assert.Equal("regulated_inspection", (string?)Item(root, "work_order_types", "ref_inspection")?["closeout_level"]);
        Assert.Equal("breakdown", (string?)Item(root, "work_order_types", "ref_repair")?["closeout_level"]);
        foreach (var (code, type) in new[] { ("ref_leak_inspection", "ref_inspection"), ("ref_initial_test", "ref_inspection"), ("ref_followup_test", "ref_inspection"), ("ref_leak_repair", "ref_repair") })
        {
            var t = Item(root, "work_order_templates", code);
            Assert.True(t is not null, $"spec 2.1: work order template {code}");
            Assert.Equal(type, (string?)t!["type_code"]);
        }

        Assert.Contains("ref_failed_component", Item(root, "work_order_templates", "ref_leak_repair")?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        foreach (var code in new[] { "ref_leak_inspection_starter", "ref_initial_test_starter", "ref_followup_test_starter" })
            Assert.Contains("empty_allowed", Item(root, "checklist_templates", code)?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // spec 2.1: the confirm review template (subject calc_run), the seven config lists, the seven notification types with audience_role, the three pack settings (overdue repeat default 24, 1 to 720), five tiles and the three report sources
    public void Content_GivenR4Items_WhenRead_ThenListsNoticesSettingsTilesSources()
    {
        var root = Hvac();
        var confirm = Item(root, "review_task_templates", "ref.exceedance_confirm");
        Assert.True(confirm is not null && confirm.ToJsonString().Contains("calc_run", StringComparison.Ordinal), "spec 2.1: ref.exceedance_confirm with subject kind calc_run");
        foreach (var l in new[] { "refrigerant_test_methods", "refrigerant_leak_components", "refrigerant_not_repaired_reasons", "refrigerant_not_normal_reasons", "refrigerant_extension_conditions",
                     "refrigerant_exceedance_decisions", "refrigerant_outcome_states" })
            Assert.True(Item(root, "config_lists", l) is not null, $"config list {l}");
        foreach (var n in new[] { "ref_exceedance_created", "ref_confirm_exceedance", "ref_clock_start_corrected", "ref_clock_under_review", "ref_clock_overdue", "ref_outcome_failed", "ref_addition_before_test" })
            Assert.Contains("audience_role", Item(root, "notification_types", n)?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        var settings = Items(root, "pack_settings").Select(s => s.ToJsonString()).ToList();
        Assert.Contains(settings, s => s.Contains("refrigerant.overdue_repeat_hours", StringComparison.Ordinal) && s.Contains("720", StringComparison.Ordinal));
        Assert.Contains(settings, s => s.Contains("refrigerant.confirm_task_days", StringComparison.Ordinal));
        Assert.Contains(settings, s => s.Contains("refrigerant.notify_roles", StringComparison.Ordinal));
        foreach (var tile in new[] { "refrigerant.open_exceedances", "refrigerant.overdue_clocks", "refrigerant.late_discovered", "refrigerant.added_before_test", "refrigerant.original_period_exceptions" })
            Assert.True(Item(root, "dashboard_tiles", tile) is not null, $"tile {tile}");
        var defs = string.Join("\n", Items(root, "report_definitions").Select(d => d.ToJsonString()));
        foreach (var s in new[] { "pack_clock_board", "pack_refrigerant_exceedances", "pack_original_period_exceptions" }) Assert.Contains(s, defs, StringComparison.Ordinal);
    }

    [Fact] // spec 2.1 / REF-40 / REF-46: ref84.repair and ref84.extension_cap_components carry variants [{code industrial_process_shutdown, value, cap_days?}] (cap_days on the cap item); the content optional list names the informational windows ref84.extension_request and ref84.extension_cap_components; ruleSets carry the outcome and clock_templates per rule set with citation and effective_from
    public void Content_GivenVariantsOptionalRuleSets_WhenRead_ThenShipped()
    {
        var root = Hvac();
        foreach (var code in new[] { "ref84.repair", "ref84.extension_cap_components" })
        {
            var variants = Item(root, "clock_templates", code)?["variants"] as JsonArray;
            Assert.True(variants is { Count: > 0 }, $"spec 2.1: {code} ships variants");
            Assert.Contains(variants!, v => (string?)v?["code"] == "industrial_process_shutdown");
        }

        Assert.Contains("cap_days", (Item(root, "clock_templates", "ref84.extension_cap_components")?["variants"] as JsonArray)!.ToJsonString(), StringComparison.Ordinal);
        var all = root["content"]!.ToJsonString();
        Assert.Matches(new Regex("\"optional\"\\s*:\\s*\\[[^\\]]*ref84\\.extension_request[^\\]]*\\]"), all);
        Assert.Matches(new Regex("\"optional\"\\s*:\\s*\\[[^\\]]*ref84\\.extension_cap_components[^\\]]*\\]"), all);
        var rules = root["content"]?["ruleSets"]?.ToJsonString() ?? string.Empty;
        foreach (var token in new[] { "presumed_months", "followup_pass", "repair_date", "clock_templates" }) Assert.Contains(token, rules, StringComparison.Ordinal);
    }

    [Fact] // spec 2.1 / RR4 tripwire: no 84.x or 82.x standards text outside citation in the R4 items (record types, layouts, lists, templates, notices)
    public void Content_GivenR4Items_WhenScanned_ThenNoStandardsTextOutsideCitation()
    {
        var root = Hvac();
        var bad = new List<string>();
        foreach (var key in new[] { "work_order_types", "work_order_templates", "checklist_templates", "notification_types", "record_types", "record_layouts", "dashboard_tiles" })
            foreach (var item in Items(root, key))
            {
                var copy = (JsonNode.Parse(item.ToJsonString()) as JsonObject)!;
                Strip(copy);
                if (Regex.IsMatch(copy.ToJsonString(), @"\b8[24]\.\d{3}")) bad.Add($"{key}: {(string?)item["code"] ?? (string?)item["record_type_code"]}");
            }

        Assert.True(bad.Count == 0, "standards text outside citation: " + string.Join(", ", bad));
        Assert.NotEmpty(Items(root, "work_order_templates")); // detector control: the R4 items exist

        static void Strip(JsonNode? n)
        {
            if (n is JsonObject o)
            {
                foreach (var k in o.Select(p => p.Key).ToList())
                    if (k == "citation") o.Remove(k);
                    else Strip(o[k]);
            }
            else if (n is JsonArray a) foreach (var x in a) Strip(x);
        }
    }

    // ------------------------------------------------------------------------------------------- Z3 events

    public static TheoryData<string> R4Events() => new(
        "refrigerant.exceedance.created", "refrigerant.exceedance.confirm_task_opened", "refrigerant.exceedance.confirm_dismissed", "refrigerant.exceedance.start_record_changed",
        "refrigerant.exceedance.decision_recorded", "refrigerant.exceedance.addition_flagged", "refrigerant.exceedance.followup_passed", "refrigerant.exceedance.followup_failed",
        "refrigerant.exceedance.outcome_failed", "refrigerant.exceedance.action_refused", "refrigerant.extension.request_created", "refrigerant.extension.delivery_recorded",
        "refrigerant.extension.estimate_changed", "refrigerant.extension.submission_recorded", "clocks.extension.recorded", "clocks.clock.start_corrected", "clocks.clock.start_under_review",
        "clocks.clock.start_review_cleared", "clocks.clock.not_applicable", "clocks.clock.variant_changed", "refrigerant.exceedance.plan_trigger_recorded");

    [Theory] // spec 7 / Z3: each of the 21 new events has three segments, a string constant in its owner's Contracts project and a backticked catalog row
    [MemberData(nameof(R4Events))]
    public void Events_GivenR4Event_WhenScanned_ThenConstantAndCatalogRow(string name)
    {
        Assert.Equal(3, name.Split('.').Length);
        var project = name.StartsWith("clocks.", StringComparison.Ordinal) ? "Wrenchwell.Modules.Work.Contracts" : "Wrenchwell.Modules.Refrigerant.Contracts";
        var contracts = string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, project), "*.cs").Select(f => Run14RoundR1Tests.StripComments(File.ReadAllText(f))));
        Assert.Matches(new Regex($@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(name)}"""), contracts);
        Assert.Contains($"`{name}`", ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")) ?? string.Empty, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- routes (spec 5)

    private static List<string> Segments(string text)
    {
        var starts = Regex.Matches(text, @"\.Map(Get|Post|Put|Patch|Delete)\(").Select(m => m.Index).ToList();
        return [.. starts.Select((s, i) => text[s..(i + 1 < starts.Count ? starts[i + 1] : text.Length)])];
    }

    public static TheoryData<string, string> R4Routes() => new()
    {
        { "Post", "/exceedances" }, { "Get", "/exceedances" }, { "Get", "/exceedances/{id}" }, { "Post", "/exceedances/{id}/decisions" }, { "Post", "/exceedances/{id}/work-orders" },
        { "Get", "/confirm-tasks" }, { "Post", "/confirm-tasks/{taskId}/dismiss" }, { "Post", "/instances/{clockId}/corrections" }, { "Post", "/instances/{clockId}/variant" },
        { "Post", "/exceedances/{id}/extension-requests" }, { "Get", "/extension-requests/{id}" }, { "Post", "/extension-requests/{id}/delivery" },
        { "Post", "/extension-requests/{id}/estimate-changes" }, { "Post", "/extension-requests/{id}/submissions" },
    };

    [Theory] // spec 5: each R4 route is mapped with .Requires; each POST RequiresOperationId (path words under any group prefix; route parameter names free)
    [MemberData(nameof(R4Routes))]
    public void Routes_GivenR4Route_WhenScanned_ThenMappedWithRequires(string verb, string path)
    {
        var api = Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Api"), "*.cs").Select(f => Run14RoundR1Tests.StripComments(File.ReadAllText(f))).SelectMany(Segments).ToList();
        var body = string.Concat(path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(w => w.StartsWith('{') ? @"/\{\w+(:\w+)?\}" : "/" + Regex.Escape(w)));
        var seg = api.FirstOrDefault(s => Regex.IsMatch(s, "^\\.Map" + verb + @"\(\s*""[^""]*" + body + @""""));
        Assert.True(seg is not null, $"spec 5: {verb.ToUpperInvariant()} ...{path} is mapped");
        Assert.Contains(".Requires(", seg!, StringComparison.Ordinal);
        if (verb == "Post") Assert.Contains("RequiresOperationId(", seg, StringComparison.Ordinal);
    }

    [Fact] // spec 5: openapi.v1.json names the new routes; docs/api/CHANGELOG.md has an additive entry naming exceedances
    public void Routes_GivenOpenApiAndChangelog_WhenRead_ThenR4Listed()
    {
        var open = ReadOrNull(Path.Combine(RepoRoot, "docs", "api", "openapi.v1.json")) ?? string.Empty;
        foreach (var p in new[] { "/api/v1/refrigerant/exceedances", "/api/v1/refrigerant/confirm-tasks", "/api/v1/refrigerant/extension-requests/{", "/corrections", "/variant" })
            Assert.Contains(p, open, StringComparison.Ordinal);
        var log = ReadOrNull(Path.Combine(RepoRoot, "docs", "api", "CHANGELOG.md")) ?? string.Empty;
        Assert.Matches(new Regex(@"(?is)exceedances.*additive|additive.*exceedances"), log);
    }

    // ------------------------------------------------------------------------------------------- pack-neutral core (spec 1, 2.7)

    [Fact] // spec 1 / 2.7: no R4 pack literal in the core modules (Work, Scheduling, Calculations, Retention, Assets, Config, Reporting): verbs, notification types, template codes and record types come from clock_governance, content or manifest data
    public void Core_GivenCoreModules_WhenScanned_ThenNoR4PackLiteral()
    {
        var bad = new List<string>();
        foreach (var project in new[] { "Wrenchwell.Modules.Work", "Wrenchwell.Modules.Work.Contracts", "Wrenchwell.Modules.Scheduling", "Wrenchwell.Modules.Scheduling.Contracts",
                     "Wrenchwell.Modules.Calculations", "Wrenchwell.Modules.Retention", "Wrenchwell.Modules.Assets", "Wrenchwell.Modules.Config", "Wrenchwell.Modules.Reporting" })
            foreach (var f in Run14RoundR1Tests.Files(Path.Combine(Src, project), "*.cs"))
            {
                var code = Run14RoundR1Tests.StripComments(File.ReadAllText(f));
                foreach (Match m in Regex.Matches(code, @"""(refrigerant\.(approve|edit|create)|refrigerant_exceedance|refrigerant_extension_request|ref_(repair|inspection|leak_repair|leak_inspection|initial_test|followup_test|clock_overdue|exceedance_created)|ref\.exceedance_confirm|industrial_process_shutdown)"""))
                    bad.Add($"{Path.GetRelativePath(Src, f)}: {m.Value}");
            }

        Assert.True(bad.Count == 0, "R4 pack literals in core: " + string.Join(", ", bad));
    }

    // ------------------------------------------------------------------------------------------- Z4 the R4 code

    [Fact] // spec 9 / RR4: none of the source numbers 15 20 30 50 53 120 125 180 270 365 outside comments and strings in the R4 C# files (lengths, caps and months are content)
    public void Code_GivenR4Files_WhenScanned_ThenNoSourceNumbers()
    {
        var files = R4Code();
        Assert.True(files.Count > 0, "Z4: the R4 C# files exist (Exceedance*, ExtensionRequest*, OverdueClock*, OriginalPeriod*, ClockVariant*, ...)");
        var hits = Run14RoundR1Tests.SourceNumberHits(files);
        Assert.True(hits.Count == 0, "source numbers in R4 code: " + string.Join(", ", hits));
    }

    [Fact] // RR7 / spec 11: no double, float, Double or Single in the R4 arithmetic (outcome dates, caps, overdue slots)
    public void Code_GivenR4Files_WhenScanned_ThenNoFloatingPoint()
    {
        var files = R4Code();
        Assert.True(files.Count > 0, "Z4: the R4 C# files exist");
        var bad = files.Where(f => Regex.IsMatch(Run14RoundR1Tests.StripCommentsAndStrings(f.Text), @"\b(double|float|Double|Single)\b")).Select(f => f.Path).ToList();
        Assert.True(bad.Count == 0, "floating point in R4 code: " + string.Join(", ", bad));
    }

    [Fact] // spec 8 / RR16: the wording never says approved, granted, compliant, certified or EPA accepted in the refrigerant strings, the R4 pack items and the R4 C# messages
    public void Wording_GivenStringsPackAndCode_WhenScanned_ThenNoClaims()
    {
        var bad = new Regex(@"(?i)\b(approved|granted|compliant|certified)\b|EPA accepted|accepted by EPA");
        var strings = ReadOrNull(Path.Combine(RepoRoot, "frontend", "src", "app", "core", "strings", "refrigerant.ts")) ?? string.Empty;
        Assert.False(string.IsNullOrEmpty(strings), "the refrigerant strings file exists");
        var hits = new List<string>();
        foreach (var line in strings.Split('\n'))
            if (bad.IsMatch(line) && !line.TrimStart().StartsWith("//", StringComparison.Ordinal)
                && Regex.IsMatch(line, @"(?i)exceed|extension|EPA|leak|repair|verification|shutdown|submission|outcome")) hits.Add("refrigerant.ts: " + line.Trim()); // the R4 wording (R2's parameter-set approval wording is a person's act and out of scope)
        var root = Hvac();
        foreach (var key in new[] { "record_layouts", "notification_types", "work_order_templates", "dashboard_tiles", "report_definitions" })
            foreach (var item in Items(root, key).Where(i => (((string?)i["code"]) ?? ((string?)i["record_type_code"]) ?? string.Empty).Contains("refrigerant_exceedance", StringComparison.Ordinal)
                         || (((string?)i["code"]) ?? ((string?)i["record_type_code"]) ?? string.Empty).StartsWith("ref", StringComparison.Ordinal)))
            {
                var t = item.ToJsonString().Replace("\"approved\",\"rejected\"", string.Empty, StringComparison.Ordinal).Replace("\"approved\"", string.Empty, StringComparison.Ordinal);
                // Run 14 R5 (H25, disclosed amendment): the data package footer "not a filing, not certified" (REF-56-AC2) is a negation, not a claim
                if (bad.IsMatch(t.Replace("not certified", string.Empty, StringComparison.Ordinal))) hits.Add($"{key}: {(string?)item["code"] ?? (string?)item["record_type_code"]}");
            }

        foreach (var (path, text) in R4Code())
            foreach (Match m in Regex.Matches(Run14RoundR1Tests.StripComments(text), "\"[^\"\\n]{8,}\""))
                if (bad.IsMatch(m.Value)) hits.Add($"{path}: {m.Value}");
        Assert.True(hits.Count == 0, "claim words: " + string.Join(" | ", hits));
        Assert.Contains("no EPA notice recorded", strings, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- jobs, handlers and person-only callers

    [Fact] // spec 4.2, 4.7, 4.9: ExceedanceRestatementJob, ExceedanceCandidateJob and OverdueClockNotifier are per-organization jobs named in OrganizationJobs; the work order type and template pack handlers are registered in Hosting and ordered before qualification_requirements
    public void Jobs_GivenHosting_WhenScanned_ThenRegistered()
    {
        var hosting = string.Join("\n", Run14RoundR1Tests.Files(Path.Combine(Src, "Wrenchwell.Hosting"), "*.cs").Select(File.ReadAllText));
        var orgJobs = ReadOrNull(Path.Combine(Src, "Wrenchwell.Hosting", "OrganizationJobs.cs")) ?? string.Empty;
        foreach (var job in new[] { "ExceedanceRestatement", "ExceedanceCandidate", "OverdueClock" }) Assert.Contains(job, orgJobs, StringComparison.Ordinal);
        foreach (var h in new[] { "WorkOrderTypesPackHandler", "WorkOrderTemplatesPackHandler" }) Assert.Contains(h, hosting, StringComparison.Ordinal);
        var all = string.Join("\n", Run14RoundR1Tests.Files(Src, "*.cs").Select(File.ReadAllText));
        Assert.Contains("work_order_templates", all, StringComparison.Ordinal);
        Assert.Contains("work_order_types", all, StringComparison.Ordinal);
    }

    [Fact] // RS identity / spec 10: the Imports and Automation projects call none of the R4 person-only services (create, confirm, dismiss, decisions, variant, correction, submissions)
    public void PersonOnly_GivenNonPersonProjects_WhenScanned_ThenNoR4Caller()
    {
        var bad = new List<string>();
        foreach (var project in new[] { "Wrenchwell.Modules.Imports", "Wrenchwell.Modules.Automation" })
            foreach (var f in Run14RoundR1Tests.Files(Path.Combine(Src, project), "*.cs"))
            {
                var code = Run14RoundR1Tests.StripComments(File.ReadAllText(f));
                foreach (var token in new[] { "ExceedanceService", "ClockVariantService", "ExtensionRequestService", "CorrectSubjectClockAsync", "ApplyRecordedExtensionAsync", "IPackWorkOrders" })
                    if (code.Contains(token, StringComparison.Ordinal)) bad.Add($"{Path.GetRelativePath(Src, f)}: {token}");
            }

        Assert.True(bad.Count == 0, "non-person projects call a person-only R4 service: " + string.Join(", ", bad));
    }

    [Fact] // spec 10: a Run14 *Isolation* class with NC1_ and NC2_ covers the R4 endpoint groups (exceedances, extension requests, source_ref)
    public void Isolation_GivenRun14Folder_WhenRead_ThenR4GroupsCovered()
    {
        var dir = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", "Run14");
        var classes = Run14RoundR1Tests.Files(dir, "*R4*Isolation*.cs").Select(File.ReadAllText).Where(t => t.Contains("NC1_", StringComparison.Ordinal) && t.Contains("NC2_", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(classes);
        foreach (var token in new[] { "Exceedances", "Requests", "SourceRef", "ConfirmTasks" }) Assert.Contains(classes, c => c.Contains("NC1_" + token, StringComparison.Ordinal) || c.Contains("NC2_" + token, StringComparison.Ordinal));
    }
}
