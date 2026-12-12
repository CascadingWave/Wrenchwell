using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13b R2 (QA, red first): structural checks of Pack B2 Healthcare facilities round R2 impairments and clocks (HCF-19 to HCF-26, HCF-28,
/// HCF-29; Functional Spec Healthcare R2 sections 3, 7, 10, 11; Addendum HR5 to HR15, HR29, RC4 to RC6; the round's build contract). Missing
/// files make a test FAIL with a message, never throw unhandled. QA decisions (each lives here once; the Developer honours them or raises them):
/// Q1. Migrations M257_ClockTemplateStrictAndSettingKeys, M258_SignatureRepairerSet, M259_TimedEntryArea (ids 20261202000257.. to ..259), each a
///     Migrations.cs [Migration] class and a migrations.lock.json line; additive or relaxing only.
/// Q2. Content 1.0.1: hcf_impairment regulated, hcf_impairment_prompt_dismissal not regulated; clock healthcare.impairment_limit hours, value 10,
///     breach_strict true, escalation_hours [0], the three setting keys; review task template hcf.impairment_clock; the seven settings; slot 1
///     of hcf_impairment excludes exactly ["repairer"], no override; the board and history report definitions with their sources.
/// Q3. One owner of the 10 (HR6): no pack setting default, rule set or calculation parameter set of the healthcare file carries 10 (or 36000).
/// Q4. ImpairmentElapsedMath (Modules.Calculations) holds no float, double or decimal-to-float conversion and no model client (Run 14 RR7).
/// Q5. The permission area healthcare (RC4) with view, create, edit, sign, verify_remote, approve, export, administer; the separation set
///     repairer in SigningContracts; HourClockSweep reads the breach_strict flag.
/// </summary>
public sealed class Run13bRoundR2Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string File_ => HealthcarePackStructureOnlyTests.HealthcareFile;

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static JsonObject Root()
    {
        Assert.True(File.Exists(File_), $"the shipped healthcare content file exists: {File_}");
        return (JsonNode.Parse(File.ReadAllText(File_)) as JsonObject)!;
    }

    private static JsonObject[] Items(JsonObject root, string key) => root["content"]?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static JsonObject Item(JsonObject root, string key, string code, string codeKey = "code")
    {
        var hit = Items(root, key).FirstOrDefault(i => (string?)i[codeKey] == code);
        Assert.True(hit is not null, $"the healthcare file carries {key} item {code}: {string.Join(", ", Items(root, key).Select(i => (string?)i[codeKey]))}");
        return hit!;
    }

    private static readonly (string Number, string Name)[] R2Migrations =
        [("257", "M257_ClockTemplateStrictAndSettingKeys"), ("258", "M258_SignatureRepairerSet"), ("259", "M259_TimedEntryArea")];

    private static string Sql(string name) => ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql", name + ".sql")) ?? string.Empty;

    private static string Strip(string sql) => Regex.Replace(sql, @"--[^\n]*", string.Empty);

    // ------------------------------------------------------------------------------------------- Q1 migrations

    [Fact] // Q1 / HR30: M257..M259 exist, each a [Migration("20261202000<n>_<name>")] class in Migrations.cs and a migrations.lock.json line
    public void Migrations_GivenR2Files_WhenLockAndMigrationsRead_ThenRegistered()
    {
        var migrations = ReadOrNull(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")) ?? string.Empty;
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        var locked = doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name).ToList();
        foreach (var (n, name) in R2Migrations)
        {
            Assert.False(string.IsNullOrWhiteSpace(Sql(name)), $"Q1: {name}.sql exists");
            Assert.Contains($"[Migration(\"20261202000{n}_{name}\")]", migrations, StringComparison.Ordinal);
            Assert.Matches(new Regex($@"class\s+{name}\s*:\s*SqlGroupMigration\s*\{{\s*protected\s+override\s+string\s+Group\s*=>\s*""M{n}"""), migrations);
            Assert.Contains($"Wrenchwell.Data.Migrations.Sql.{name}.sql", locked);
        }
    }

    [Fact] // Q1 / HR30: additive or relaxing only: no DROP TABLE or COLUMN, no TRUNCATE, no DELETE grant or DELETE FROM, no data UPDATE
    public void Sql_GivenR2Files_WhenScanned_ThenAdditiveOnly()
    {
        var sql = Strip(string.Concat(R2Migrations.Select(m => Sql(m.Name))));
        Assert.False(string.IsNullOrWhiteSpace(sql), "Q1: the R2 SQL exists");
        foreach (var bad in new[] { @"\bDROP\s+TABLE\b", @"\bDROP\s+COLUMN\b", @"\bTRUNCATE\b", @"GRANT[^;]*\bDELETE\b", @"\bDELETE\s+FROM\b", @"\bUPDATE\s+app\." })
            Assert.DoesNotMatch(new Regex(bad, RegexOptions.IgnoreCase), sql);
    }

    [Fact] // HCF-20 / HCF-21 / M257: breach_strict boolean NOT NULL DEFAULT false; the three setting-key columns; warn leads stay > 0, escalation hours relaxed to >= 0
    public void M257_GivenSql_WhenRead_ThenStrictFlagSettingKeysAndRelaxedEscalation()
    {
        var sql = Strip(Sql("M257_ClockTemplateStrictAndSettingKeys"));
        Assert.Matches(new Regex(@"clock_template_version\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?breach_strict\s+boolean[^;]*(DEFAULT\s+false[^;]*NOT\s+NULL|NOT\s+NULL[^;]*DEFAULT\s+false)", RegexOptions.IgnoreCase), sql);
        foreach (var col in new[] { "warn_lead_setting", "recipient_setting", "escalation_recipient_setting" })
            Assert.Matches(new Regex($@"ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?{col}\s+text", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"0\s*<\s*ALL\s*\(\s*warn_lead_hours\s*\)", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"0\s*<=\s*ALL\s*\(\s*escalation_hours\s*\)", RegexOptions.IgnoreCase), sql);
        Assert.DoesNotMatch(new Regex(@"0\s*<\s*ALL\s*\(\s*escalation_hours\s*\)", RegexOptions.IgnoreCase), sql);
    }

    [Fact] // HCF-24 / M258: the excluded_sets CHECK of signature_slot_rule admits repairer (and keeps record_creator)
    public void M258_GivenSql_WhenRead_ThenRepairerAdmitted()
    {
        var sql = Strip(Sql("M258_SignatureRepairerSet"));
        Assert.Matches(new Regex(@"signature_slot_rule", RegexOptions.IgnoreCase), sql);
        Assert.Contains("'repairer'", sql, StringComparison.Ordinal);
        Assert.Contains("'record_creator'", sql, StringComparison.Ordinal);
    }

    [Fact] // HCF-23 / M259: app.record_timed_entry.area text NULL, at most 120 characters
    public void M259_GivenSql_WhenRead_ThenAreaColumn()
    {
        var sql = Strip(Sql("M259_TimedEntryArea"));
        Assert.Matches(new Regex(@"record_timed_entry\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?area\s+text", RegexOptions.IgnoreCase), sql);
        Assert.Matches(new Regex(@"char_length\s*\(\s*area\s*\)\s*(<=\s*120|BETWEEN\s+\d+\s+AND\s+120)", RegexOptions.IgnoreCase), sql);
    }

    // ------------------------------------------------------------------------------------------- Q2 content

    [Fact] // Q2 / RC2: pack and content version 1.0.1
    public void Content_GivenShippedFile_ThenVersion101()
    {
        var root = Root();
        // QA alignment (R3, disclosed, the R1 >= 1.0.0 precedent; RC2, F1502): the file is cumulative, one version per round; R2 pins "from 1.0.1", pack = content
        Assert.True(Version.Parse((string?)root["pack"]?["version"] ?? "0.0") >= new Version(1, 0, 1), "pack version from 1.0.1");
        Assert.Equal((string?)root["pack"]?["version"], (string?)root["content"]?["version"]);
    }

    [Fact] // HCF-19 / HR5: hcf_impairment is regulated (statuses open, restored, closed), hcf_impairment_prompt_dismissal is not regulated
    public void Content_GivenRecordTypes_ThenImpairmentRegulatedDismissalNot()
    {
        var root = Root();
        var imp = Item(root, "record_types", "hcf_impairment");
        Assert.True((bool?)imp["regulated"] == true, "hcf_impairment is regulated");
        var statuses = string.Join(",", (imp["status_list"] as JsonArray ?? []).OfType<JsonObject>().Select(s => (string?)s["code"]));
        Assert.Equal("open,restored,closed", statuses);
        Assert.True((bool?)Item(root, "record_types", "hcf_impairment_prompt_dismissal")["regulated"] != true, "the dismissal record is not regulated");
        Assert.NotNull(Item(root, "record_layouts", "hcf_impairment", "record_type_code"));
    }

    [Fact] // HCF-20 / HCF-21 / HR6 / HR9: the impairment clock: hours, value 10, strict, regulated, escalation [0], the three setting keys; the review task template hcf.impairment_clock
    public void Content_GivenImpairmentClock_ThenStrictTenHoursWithSettingKeys()
    {
        var root = Root();
        var clock = Item(root, "clock_templates", "healthcare.impairment_limit");
        Assert.Equal("hours", (string?)clock["unit"]);
        Assert.Equal(10, (int?)clock["value"]);
        Assert.True((bool?)clock["breach_strict"] == true, "breach_strict");
        Assert.True((bool?)clock["regulated"] == true, "regulated");
        Assert.Equal("[0]", clock["escalation_hours"]?.ToJsonString());
        Assert.Equal("healthcare.warn_lead_hours", (string?)clock["warn_lead_setting"]);
        Assert.Equal("healthcare.warn_roles", (string?)clock["recipient_setting"]);
        Assert.Equal("healthcare.escalation_roles", (string?)clock["escalation_recipient_setting"]);
        Assert.Contains("482.41", (string?)clock["citation"] ?? string.Empty, StringComparison.Ordinal);
        Assert.NotNull(Item(root, "review_task_templates", "hcf.impairment_clock"));
        Assert.All(Items(root, "clock_templates").Where(c => (string?)c["code"] != "healthcare.impairment_limit"), c => Assert.True((bool?)c["breach_strict"] != true, "only the impairment clock is strict"));
    }

    [Fact] // HCF-20-AC4 regression pin: no other shipped pack file sets breach_strict (Fleet and Refrigerant clocks keep now >= due)
    public void Content_GivenOtherPacks_ThenNoStrictClock()
    {
        var folder = Path.Combine(Src, "Wrenchwell.Packs.Content");
        foreach (var f in Directory.GetFiles(folder, "*.pack.json", SearchOption.AllDirectories).Where(f => !f.EndsWith("healthcare.pack.json", StringComparison.OrdinalIgnoreCase)))
            Assert.DoesNotContain("breach_strict", File.ReadAllText(f), StringComparison.Ordinal);
    }

    [Fact] // HCF-20..23, 26 / spec 3.1: the seven settings; leads, roles, internal limit and the fire watch interval have no default; late margin 60; the internal limit and the leads are protected
    public void Content_GivenSettings_ThenNoInventedDefaults()
    {
        var root = Root();
        JsonObject S(string key) => Item(root, "pack_settings", key, "key");
        foreach (var key in new[] { "healthcare.warn_lead_hours", "healthcare.warn_roles", "healthcare.escalation_roles", "healthcare.internal_limit_hours", "healthcare.fire_watch_interval_minutes",
                     "healthcare.prompt_dismiss_notify_roles" })
        {
            var d = S(key)["default"];
            // Developer alignment (F1539, disclosed): a pack setting must carry a default of its type (the loader refuses none); lists and numbers
            // with no default are text settings whose default is the empty text (nothing named, no invented value)
            Assert.True(d is null || d.ToJsonString() is "null" or "[]" or "\"\"", $"{key} ships no default value: {d?.ToJsonString()}");
        }

        Assert.Equal(60, (int?)S("healthcare.late_margin_minutes")["default"]);
        Assert.True((bool?)S("healthcare.internal_limit_hours")["protected"] == true, "the internal limit is protected (second administrator)");
        Assert.True((bool?)S("healthcare.warn_lead_hours")["protected"] == true, "the lead hours are protected");
    }

    [Fact] // HCF-24 / HR12 / RC6: slot 1 of hcf_impairment (restoration verified): required, excluded_sets exactly ["repairer"] (the creator is not excluded), no override, not after lock
    public void Content_GivenSlotRule_ThenRepairerExcludedOnly()
    {
        var rule = Items(Root(), "signature_slot_rules").SingleOrDefault(r => (string?)r["record_type"] == "hcf_impairment" && (int?)r["slot_no"] == 1);
        Assert.True(rule is not null, "slot 1 of hcf_impairment exists");
        Assert.EndsWith("restoration_verified", (string?)rule!["meaning"] ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("[\"repairer\"]", rule["excluded_sets"]?.ToJsonString());
        Assert.True((bool?)rule["required"] == true);
        Assert.True((bool?)rule["allow_override"] != true, "no override");
        Assert.True((bool?)rule["allow_after_lock"] != true, "not after lock");
    }

    [Fact] // HCF-28 / spec 3.1: report definitions with sources pack_hcf_impairment_board, pack_hcf_impairment_history, pack_hcf_prompt_dismissals
    public void Content_GivenReports_ThenBoardHistoryAndDismissalSources()
    {
        var sources = Items(Root(), "report_definitions").Select(r => (string?)r["source"]).ToList();
        foreach (var s in new[] { "pack_hcf_impairment_board", "pack_hcf_impairment_history", "pack_hcf_prompt_dismissals" }) Assert.Contains(s, sources);
    }

    [Fact] // HCF-21 / HCF-26: the internal-limit and prompt-dismissed notification types exist, none with SMS (D8)
    public void Content_GivenNotificationTypes_ThenNoSms()
    {
        var root = Root();
        foreach (var code in new[] { "hcf_impairment_internal_limit", "hcf_prompt_dismissed" }) Assert.NotNull(Item(root, "notification_types", code));
        Assert.DoesNotContain("sms", string.Concat(Items(root, "notification_types").Select(n => n.ToJsonString())), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // spec 3.2: the layout carries every derived field (written only by the hook; immutable), the response entry offers exactly evacuated and fire_watch_established
    public void Content_GivenLayout_ThenDerivedFieldsImmutableAndTwoChoices()
    {
        var layout = Item(Root(), "record_layouts", "hcf_impairment", "record_type_code");
        var fields = (layout["fields"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(f => (string)f["code"]!, f => f);
        foreach (var d in new[] { "restored_at", "elapsed_seconds", "over_limit", "internal_limit_passed", "response_value", "limit_passed_no_response", "calc_run_id", "delivery_state" })
        {
            Assert.True(fields.ContainsKey(d), $"the layout carries the derived field {d}");
            Assert.True((bool?)fields[d]["immutable"] == true || (bool?)fields[d]["derived"] == true || (bool?)fields[d]["read_only"] == true, $"{d} is not writable by a request");
            Assert.True((bool?)fields[d]["required"] != true, $"{d} is never asked for");
        }

        var response = (layout["entry_kinds"] as JsonArray ?? []).OfType<JsonObject>().SingleOrDefault(k => (string?)k["code"] == "response");
        Assert.True(response is not null, "the response entry kind exists");
        var choice = (response!["fields"] as JsonArray ?? []).OfType<JsonObject>().Single(f => (string?)f["code"] == "choice");
        Assert.Equal("[\"evacuated\",\"fire_watch_established\"]", choice["choices"]?.ToJsonString());
        Assert.Null(choice["default"]);
        Assert.Contains((layout["entry_kinds"] as JsonArray ?? []).OfType<JsonObject>(), k => (string?)k["code"] == "restoration");
    }

    // ------------------------------------------------------------------------------------------- Q3 one owner of the 10

    [Fact] // HCF-20-AC4 / HR6 / spec 3.5 D4: the 10 lives only in the clock template item: no setting default, rule set or calculation parameter set carries 10 or 36000
    public void Content_GivenOtherItems_ThenNoCopyOfTheLimit()
    {
        var root = Root();
        foreach (var s in Items(root, "pack_settings"))
            Assert.True(s["default"]?.ToJsonString() is not ("10" or "\"10\"" or "36000" or "600"), $"setting {(string?)s["key"]} carries no copy of the limit: {s["default"]?.ToJsonString()}");
        foreach (var key in new[] { "ruleSets", "calculation_parameter_sets" })
        {
            var text = string.Concat(Items(root, key).Select(i => i.ToJsonString()));
            Assert.DoesNotMatch(new Regex(@"[:\[,]\s*""?(10|36000)""?\s*[,\]}]"), text);
        }

        var others = Items(root, "clock_templates").Where(c => (string?)c["code"] != "healthcare.impairment_limit");
        Assert.All(others, c => Assert.True((string?)c["unit"] != "hours" || (int?)c["value"] != 10, "no second 10-hour clock"));
    }

    [Fact] // HR29: no patient data key in the healthcare content
    public void Content_GivenR2Items_ThenNoPatientKeys()
    {
        var text = File.ReadAllText(File_);
        foreach (var bad in new[] { "\"patient", "\"mrn\"", "\"diagnosis", "\"date_of_birth\"", "\"dob\"" })
            Assert.DoesNotContain(bad, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // HCF-22 / HR10 / HR27: no string of the R2 items says a response is adequate or uses a claim word
    public void Content_GivenR2Items_ThenNoAdequacyOrClaim()
    {
        var root = Root();
        var text = string.Concat(new[] { "record_types", "record_layouts", "clock_templates", "pack_settings", "notification_types", "report_definitions", "signature_slot_rules" }
            .SelectMany(k => Items(root, k)).Where(i => i.ToJsonString().Contains("impairment", StringComparison.OrdinalIgnoreCase) || i.ToJsonString().Contains("healthcare.", StringComparison.Ordinal))
            .Select(i => i.ToJsonString()));
        Assert.False(string.IsNullOrEmpty(text), "the R2 items exist");
        foreach (var w in HealthcarePackStructureOnlyTests.Claims.Append("adequate")) Assert.DoesNotContain(w, text, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------------------------------- Q4 arithmetic is code

    [Fact] // HCF-25-AC4 / Q4: the ImpairmentElapsedMath file exists in Modules.Calculations and holds no float, double, Math.Round of a double or model client
    public void ElapsedMath_GivenFile_ThenIntegerOnlyNoModel()
    {
        // the type is in the Wrenchwell.Modules.Calculations namespace; its file may sit in Modules.Calculations or Modules.Calculations.Contracts
        var files = new[] { "Wrenchwell.Modules.Calculations", "Wrenchwell.Modules.Calculations.Contracts" }.Select(p => Path.Combine(Src, p)).Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "*.cs", SearchOption.AllDirectories)).Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("class ImpairmentElapsedMath", StringComparison.Ordinal)).ToList();
        Assert.True(files.Count == 1, "Q4: exactly one file declares ImpairmentElapsedMath (Modules.Calculations or its contracts)");
        var code = Regex.Replace(File.ReadAllText(files[0]), @"//[^\n]*|/\*[\s\S]*?\*/", string.Empty);
        Assert.Contains("namespace Wrenchwell.Modules.Calculations;", code, StringComparison.Ordinal);
        foreach (var bad in new[] { @"\bfloat\b", @"\bdouble\b", @"\bSingle\b", @"\bDouble\b", @"TotalSeconds", @"TotalMinutes", @"TotalHours", @"Anthropic", @"OpenAI", @"IChatClient", @"HttpClient" })
            Assert.DoesNotMatch(new Regex(bad), code);
    }

    [Fact] // HCF-25 / HR8: the impairment_elapsed calculation is registered as code (a class names impairment_elapsed) beside the helper
    public void ElapsedCalculation_GivenModule_ThenRegistered()
    {
        var folder = Path.Combine(Src, "Wrenchwell.Modules.Calculations");
        var text = Directory.Exists(folder) ? string.Concat(Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText)) : string.Empty;
        Assert.Contains("\"impairment_elapsed\"", text, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- Q5 permissions, separation set, sweep

    [Fact] // RC4 / spec 7: the healthcare permission area with its eight verbs
    public void Access_GivenContracts_ThenHealthcareAreaWithVerbs()
    {
        var text = ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Access.Contracts", "AccessContracts.cs")) ?? string.Empty;
        Assert.Contains("Healthcare = \"healthcare\"", text, StringComparison.Ordinal);
        var line = text.Split('\n').FirstOrDefault(l => l.Contains("[Areas.Healthcare]", StringComparison.Ordinal)) ?? string.Empty;
        foreach (var verb in new[] { "View", "Create", "Edit", "Sign", "VerifyRemote", "Approve", "Export", "Administer" })
            Assert.Contains("Actions." + verb, line, StringComparison.Ordinal);
    }

    [Fact] // HCF-24 / RC6: the separation set repairer is part of the closed list of the signing contracts
    public void Signing_GivenContracts_ThenRepairerSet()
    {
        var text = ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Retention.Contracts", "SigningContracts.cs")) ?? string.Empty;
        Assert.Contains("\"repairer\"", text, StringComparison.Ordinal);
    }

    [Fact] // HCF-20 / HR6: the hour sweep compares strictly (now > due) for a breach_strict version and keeps now >= due otherwise
    public void Sweep_GivenSource_ThenStrictComparisonBehindTheFlag()
    {
        var text = ReadOrNull(Path.Combine(Src, "Wrenchwell.Modules.Work", "HourClockSweep.cs")) ?? string.Empty;
        Assert.Matches(new Regex(@"BreachStrict\s*\?\s*now\s*>\s*due\s*:\s*now\s*>=\s*due"), text);
    }
}
