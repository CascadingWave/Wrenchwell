using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Api.Infrastructure;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13 R5 (QA, red first): structural checks of the guardrails and carried fixes round (FLT-54, 55, 58, 59, 62, FX13-2, FX13-3 owed pin 3,
/// FX13-4; Functional Spec Fleet R5 sections 2, 4, 6, 7, 9; build contract r5_contract.md). Missing files make a test FAIL with a message,
/// never throw unhandled. Every scan with a rule carries a fixture control that proves the rule bites. Guards that hold today are labelled.
/// </summary>
public sealed class Run13RoundR5Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string FleetFile => Path.Combine(Src, "Wrenchwell.Packs.Content", "fleet", "fleet.pack.json");

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static string StringsDir => Path.Combine(RepoRoot, "frontend", "src", "app", "core", "strings");

    private static readonly string[] Excluded = ["bin", "obj", "node_modules"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> Files(string root, string pattern) =>
        !Directory.Exists(root) ? [] :
        Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    private static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static JsonObject Fleet()
    {
        var text = ReadOrNull(FleetFile);
        Assert.True(text is not null, "the shipped Fleet content file exists: " + FleetFile);
        return (JsonNode.Parse(text!) as JsonObject)!;
    }

    private static JsonObject[] Items(JsonObject root, string key) => root["content"]?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    /// <summary>Developer fix (R5 copy-in, H20): the layout of <paramref name="type"/> with the highest layout_version, or null.</summary>
    private static JsonObject? Latest(JsonObject root, string type) =>
        Items(root, "record_layouts").Where(l => (string?)l["record_type_code"] == type).OrderByDescending(l => (int?)l["layout_version"] ?? 0).FirstOrDefault();

    // ------------------------------------------------------------------------------------------- FLT-54-AC4 (guard)

    /// <summary>The FLT-54 Fleet regulated types as built (F1213: no dvir_certification / vehicle_file_record pack type).</summary>
    public static readonly string[] Flt54Types =
        ["dvir", "periodic_inspection_report", "bus_exit_test", "periodic_inspector_evidence", "brake_inspector_evidence", "out_of_service_order", "roadside_inspection"];

    /// <summary>Problems of the regulated-type rule: each named type exists, carries regulated true and has a layout.</summary>
    public static List<string> RegulatedProblems(JsonObject root, IEnumerable<string> types)
    {
        var problems = new List<string>();
        foreach (var t in types)
        {
            var rt = Items(root, "record_types").FirstOrDefault(r => (string?)r["code"] == t);
            if (rt is null) { problems.Add(t + ": no record type"); continue; }
            if ((bool?)rt["regulated"] != true) problems.Add(t + ": regulated is not true");
            if (!Items(root, "record_layouts").Any(l => (string?)l["record_type_code"] == t)) problems.Add(t + ": no layout");
        }

        return problems;
    }

    [Fact] // FLT-54-AC4 (guard): every Fleet regulated type of FLT-54 carries regulated true and a layout (0 types skipped)
    public void FLT54_AC4_GivenShippedFleet_WhenScanned_ThenEveryRegulatedTypeHasFlagAndLayout()
    {
        var problems = RegulatedProblems(Fleet(), Flt54Types);
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    [Fact] // FLT-54-AC4 negative control: a test copy with dvir set to regulated false fails naming dvir
    public void FLT54_AC4_Control_GivenTypeNotRegulated_WhenScanned_ThenNamed()
    {
        var root = Fleet();
        foreach (var r in Items(root, "record_types").Where(r => (string?)r["code"] == "dvir")) r["regulated"] = false;
        Assert.Contains(RegulatedProblems(root, Flt54Types), p => p.StartsWith("dvir:", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------- FLT-58 layouts (red on bus_exit_test)

    /// <summary>The Fleet regulated types recorded against a vehicle (the evidence types are person records, SA-55).</summary>
    public static readonly string[] VehicleTypes = ["dvir", "periodic_inspection_report", "bus_exit_test", "out_of_service_order", "roadside_inspection"];

    [Fact] // FLT-58 design (red: bus_exit_test has no vehicle field): each Fleet regulated vehicle layout sets lock_on_signing true, has a closing status and a field "vehicle" of kind asset_ref
    public void FLT58_GivenFleetVehicleLayouts_WhenScanned_ThenLockClosingAndVehicleField()
    {
        var root = Fleet();
        var problems = new List<string>();
        foreach (var t in VehicleTypes)
        {
            // Developer fix (R5 copy-in, H20, disclosed): a loaded layout never changes in place, so R5 ships layout_version 2 of the type; the scan
            // reads the type's latest layout (the one in force), not the first one in the file
            var l = Latest(root, t);
            if (l is null) { problems.Add(t + ": no layout"); continue; }
            if ((bool?)l["lock_on_signing"] != true) problems.Add(t + ": lock_on_signing");
            if (!(l["statuses"] is JsonArray s && s.OfType<JsonObject>().Any(x => (bool?)x["closing"] == true))) problems.Add(t + ": no closing status");
            if (!(l["fields"] is JsonArray f && f.OfType<JsonObject>().Any(x => (string?)x["code"] == "vehicle" && (string?)x["kind"] == "asset_ref"))) problems.Add(t + ": no vehicle asset_ref field");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    [Fact] // FLT-58-AC4 (red: no no_addendum flag; SA-56): the DVIR layout field check_kind carries "no_addendum": true (a defect report cannot become a no-defect report by addendum), and no_addendum is a boolean wherever it appears
    public void FLT58_AC4_GivenDvirLayout_WhenScanned_ThenCheckKindNoAddendum()
    {
        var root = Fleet();
        var dvir = Latest(root, "dvir")!; // Developer fix (R5 copy-in, H20, disclosed): the latest DVIR layout (layout_version 2 carries no_addendum)
        var field = (dvir["fields"] as JsonArray)!.OfType<JsonObject>().First(f => (string?)f["code"] == "check_kind");
        Assert.True((bool?)field["no_addendum"] == true, "dvir.check_kind carries no_addendum true: " + field.ToJsonString());
        foreach (var l in Items(root, "record_layouts"))
            foreach (var f in (l["fields"] as JsonArray ?? []).OfType<JsonObject>().Where(f => f.ContainsKey("no_addendum")))
                Assert.True(f["no_addendum"] is JsonValue v && v.TryGetValue<bool>(out _), $"{l["record_type_code"]}.{f["code"]}: no_addendum is a boolean");
    }

    [Fact] // FLT-58 (red): the source carries the additive no_addendum layout key in the manifest validation and the addendum refusal code addendum_field_locked
    public void FLT58_GivenSource_WhenScanned_ThenNoAddendumKeyAndCode()
    {
        var text = string.Join("\n", Files(Src, "*.cs").Select(f => StripComments(File.ReadAllText(f))));
        Assert.Contains("\"no_addendum\"", text, StringComparison.Ordinal);
        Assert.Contains("\"addendum_field_locked\"", text, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- FLT-55-AC4 (guard)

    [Fact] // FLT-55-AC4 (guard, FL23): the automation trigger registry names no pack_record subject and no Fleet trigger (unknown subjects stay regulated)
    public void FLT55_AC4_GivenTriggerRegistry_WhenScanned_ThenNoPackRecordSubject()
    {
        var path = Path.Combine(Src, "Wrenchwell.Modules.Automation.Contracts", "AutomationTriggerEvents.cs");
        var text = ReadOrNull(path);
        Assert.True(text is not null, "AutomationTriggerEvents.cs exists");
        var code = StripComments(text!);
        Assert.DoesNotContain("\"pack_record", code, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex("\"fleet[._]"), code);
    }

    [Fact] // FLT-55 rules help text (red): core/strings carries "Rules may notify and create work orders; they never sign, certify, lift a hold or move a date."
    public void FLT55_GivenStrings_WhenScanned_ThenRulesHelpText() =>
        Assert.Contains("Rules may notify and create work orders; they never sign, certify, lift a hold or move a date.", StringsText(), StringComparison.Ordinal);

    private static string StringsText() => string.Join("\n", Files(StringsDir, "*.ts").Select(File.ReadAllText));

    // ------------------------------------------------------------------------------------------- FLT-59 (red)

    public static readonly string[] SixNotices =
        ["fleet_dvir_defect", "fleet_certification_pending", "fleet_dvir_late_after_use", "fleet_inspection_due", "fleet_bus_test_due", "fleet_offline_unverified"];

    [Fact] // FLT-59 / RS-19 (red: four types absent; defect audience shop_lead only): the six Fleet notice types exist with an audience role and a template key; fleet_dvir_defect names shop_lead and fleet_manager; no notice type carries an escalation wait (the pack ships none)
    public void FLT59_GivenFleetNotices_WhenScanned_ThenSixTypesWithAudience()
    {
        var notices = Items(Fleet(), "notification_types");
        var problems = new List<string>();
        foreach (var c in SixNotices)
        {
            var n = notices.FirstOrDefault(x => (string?)x["code"] == c);
            if (n is null) { problems.Add(c + ": missing"); continue; }
            if (string.IsNullOrWhiteSpace((string?)n["audience_role"])) problems.Add(c + ": no audience_role");
            if (string.IsNullOrWhiteSpace((string?)n["template_key"])) problems.Add(c + ": no template_key");
        }

        var defect = (string?)notices.FirstOrDefault(x => (string?)x["code"] == "fleet_dvir_defect")?["audience_role"] ?? string.Empty;
        if (!defect.Contains("fleet_manager", StringComparison.Ordinal)) problems.Add("fleet_dvir_defect: audience lacks fleet_manager");
        foreach (var n in notices.Where(n => n.Any(kv => kv.Key.Contains("wait", StringComparison.OrdinalIgnoreCase) || kv.Key.Contains("escalat", StringComparison.OrdinalIgnoreCase))))
            problems.Add((string?)n["code"] + ": ships an escalation setting");
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    // ------------------------------------------------------------------------------------------- events and migration (red)

    public static readonly string[] R5Events = ["records.packnotice.sent", "records.packnotice.acknowledged", "records.packrecord.offline_flagged", "workorders.legalflag.changed"];

    public static TheoryData<string> EventData()
    {
        var data = new TheoryData<string>();
        foreach (var e in R5Events) data.Add(e);
        return data;
    }

    [Theory] // spec 7 (red): each new R5 event has three segments, is a string constant of backend/src C# and a backticked row of docs/audit/event-catalog.md
    [MemberData(nameof(EventData))]
    public void Events_GivenR5Event_WhenScanned_ThenConstantAndCatalogRow(string name)
    {
        Assert.Equal(3, name.Split('.').Length);
        var text = string.Join("\n", Files(Src, "*.cs").Select(f => StripComments(File.ReadAllText(f))));
        Assert.Matches(new Regex($@"const\s+string\s+\w+\s*=\s*""{Regex.Escape(name)}"""), text);
        var catalog = ReadOrNull(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")) ?? string.Empty;
        Assert.Contains("`" + name + "`", catalog, StringComparison.Ordinal);
    }

    [Fact] // spec 2 (red): one additive migration adds app.pack_record offline_unverified boolean NOT NULL DEFAULT false and client_hold_as_of timestamptz, with no DROP
    public void Migration_GivenSql_WhenScanned_ThenOfflineColumnsAdded()
    {
        // File enumeration order is not defined (it differs between Windows and Linux), so look at every file that mentions the column and
        // pick the one that adds it; a later migration may mention it in a comment only.
        var mentions = Files(SqlDir, "*.sql").Select(f => (f, t: File.ReadAllText(f))).Where(x => x.t.Contains("offline_unverified", StringComparison.Ordinal)).ToList();
        Assert.True(mentions.Count > 0, "a migration adds offline_unverified");
        var addCol = new Regex(@"offline_unverified\s+boolean\s+(NOT NULL\s+DEFAULT\s+false|DEFAULT\s+false\s+NOT NULL)", RegexOptions.IgnoreCase);
        var hit = mentions.FirstOrDefault(x => addCol.IsMatch(x.t));
        Assert.True(hit.f is not null, "a migration adds offline_unverified boolean NOT NULL DEFAULT false");
        Assert.Matches(new Regex(@"client_hold_as_of\s+timestamptz", RegexOptions.IgnoreCase), hit.t);
        Assert.DoesNotMatch(new Regex(@"\bDROP\s+(TABLE|COLUMN)\b", RegexOptions.IgnoreCase), hit.t);
    }

    // ------------------------------------------------------------------------------------------- FLT-62-AC2 (guard)

    /// <summary>Problems of the no-program rule: pm_definitions only the federal periodic and bus test items; no state or local program text in pm_definitions or checklist templates.</summary>
    public static List<string> ProgramProblems(JsonObject root)
    {
        var problems = new List<string>();
        var allowed = new[] { "fleet.periodic_inspection", "fleet.bus_exit_test" };
        var rx = new Regex(@"\b(state|local|municipal|county|DMV)\b", RegexOptions.IgnoreCase);
        foreach (var p in Items(root, "pm_definitions"))
        {
            var code = (string?)p["code"] ?? "?";
            if (!allowed.Contains(code)) problems.Add("pm_definitions " + code + ": not a shipped federal item");
            if (rx.IsMatch(((string?)p["name"] ?? string.Empty) + " " + ((string?)p["authority"] ?? string.Empty))) problems.Add("pm_definitions " + code + ": names a state or local program");
        }

        foreach (var t in Items(root, "checklist_templates"))
            if (rx.IsMatch(((string?)t["name"] ?? string.Empty) + " " + ((string?)t["code"] ?? string.Empty))) problems.Add("checklist_templates " + (string?)t["code"] + ": names a state or local program");
        return problems;
    }

    [Fact] // FLT-62-AC2 (guard): the Fleet pack ships no state or local program (pm_definitions are the two federal starter items; no program text)
    public void FLT62_AC2_GivenShippedFleet_WhenScanned_ThenNoStateOrLocalProgram()
    {
        var problems = ProgramProblems(Fleet());
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    [Fact] // FLT-62-AC2 negative control: adding a pm_definitions item "State DMV program X annual" fails naming it
    public void FLT62_AC2_Control_GivenAddedProgram_WhenScanned_ThenNamed()
    {
        var root = Fleet();
        (root["content"]!["pm_definitions"] as JsonArray)!.Add(new JsonObject { ["code"] = "qa.state_program_x", ["name"] = "State DMV program X annual", ["authority"] = "State DMV" });
        Assert.Contains(ProgramProblems(root), p => p.Contains("qa.state_program_x", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------- FX13-2-AC5 money routes (red)

    /// <summary>Route statements of the endpoint source whose handler names a cost word and that neither omit cost nor require a cost-seeing verb (RS-22).</summary>
    public static List<string> MoneyRouteProblems(IEnumerable<(string File, string Code)> endpoints, Func<string, string?> serviceSource)
    {
        var problems = new List<string>();
        var stmt = new Regex(@"\.Map(Get|Post|Put|Delete|Methods)\(\s*""(?<route>[^""]*)""(?<body>.*?);", RegexOptions.Singleline);
        foreach (var (file, code) in endpoints)
        {
            foreach (Match m in stmt.Matches(code))
            {
                var body = m.Groups["body"].Value;
                if (!Regex.IsMatch(body, @"\w*Cost\w*")) continue;
                if (body.Contains("CostFields", StringComparison.Ordinal) || body.Contains("ViewCosts", StringComparison.Ordinal) || body.Contains("Areas.WorkOrders", StringComparison.Ordinal)) continue;
                var services = Regex.Matches(body, @"\b(\w+Service)\b").Select(s => s.Groups[1].Value).Distinct();
                if (services.Any(s => serviceSource(s) is { } src && src.Contains("ViewCosts", StringComparison.Ordinal) && src.Contains("Areas.WorkOrders", StringComparison.Ordinal))) continue;
                // Disclosed amendment (Run 16 CSE16-1/OR50, F1882): a service that gates costs through InventoryAccess.CanSeeCostsEverywhereAsync (work_orders.view_costs
                // on every site, defined once in InventoryAccess) is guarded; the helper's own source must still name the verb
                if (services.Any(s => serviceSource(s) is { } src && src.Contains("CanSeeCostsEverywhereAsync(", StringComparison.Ordinal))
                    && serviceSource("InventoryAccess") is { } acc && Regex.IsMatch(acc, @"CanSeeCostsEverywhereAsync\([^)]*\)\s*=>[^;]*Areas\.WorkOrders,\s*Actions\.ViewCosts")) continue;
                problems.Add($"{Path.GetFileName(file)}: {m.Groups["route"].Value}");
            }
        }

        return problems;
    }

    private static string? ServiceSource(string service)
    {
        // Developer fix (R5 copy-in, H20, disclosed): a route injecting the service's interface (IPlanningService) is resolved to its class
        // (PlanningService), and a partial class is read across all its files (the cost check of /scheduling/print.csv is in PlanningPrint.cs)
        var name = Regex.IsMatch(service, "^I[A-Z]") ? service[1..] : service;
        var hits = Files(Src, "*.cs").Where(f => Regex.IsMatch(File.ReadAllText(f), $@"\bclass\s+({Regex.Escape(service)}|{Regex.Escape(name)})\b")).ToList();
        return hits.Count == 0 ? null : string.Join("\n", hits.Select(h => StripComments(File.ReadAllText(h))));
    }

    [Fact] // FX13-2-AC5 (red: GET /assets/{id}/cost requires assets.view only): every route that returns cost either passes through CostFields.Omit or requires work_orders.view_costs / work_orders.view (at the route or in its service)
    public void FX132_AC5_GivenEndpoints_WhenScanned_ThenEveryMoneyRouteGuarded()
    {
        var endpoints = Files(Path.Combine(Src, "Wrenchwell.Api", "Endpoints"), "*.cs").Select(f => (f, StripComments(File.ReadAllText(f))));
        var problems = MoneyRouteProblems(endpoints, ServiceSource);
        Assert.True(problems.Count == 0, "money routes without a cost guard: " + string.Join("; ", problems));
    }

    [Fact] // FX13-2-AC5 negative control: a fixture route with .Requires(Areas.Assets, Actions.View) returning purchaseCost through a PurchaseCostService fails the scan naming the route; IsMoneyKey still treats purchaseCost as money
    public void FX132_AC5_Control_GivenFixtureRoute_WhenScanned_ThenNamed()
    {
        const string fixture = """
            assets.MapGet("/{id:guid}/qa-purchase", async (Guid id, PurchaseCostService svc, CancellationToken ct) => Results.Ok(await svc.PurchaseCostAsync(id, ct)))
                .Requires(Areas.Assets, Actions.View);
            """;
        Assert.Contains(MoneyRouteProblems([("Fixture.cs", fixture)], _ => null), p => p.Contains("/{id:guid}/qa-purchase", StringComparison.Ordinal));
        Assert.True(CostFields.IsMoneyKey("purchaseCost"));
    }

    // ------------------------------------------------------------------------------------------- FX13-3 owed pin 3 (red)

    [Fact] // FX13-3 owed pin (3) (red: a character filter today): ExportService.FollowerRowsAsync takes the follower column from an allow-list of the record type registry, not a character filter, so "a;b" or any unregistered column can never reach the SQL text
    public void FX133_FollowerColumn_GivenExportService_WhenScanned_ThenAllowListNotCharacterFilter()
    {
        var path = Files(Src, "ExportService.cs").FirstOrDefault();
        Assert.True(path is not null, "ExportService.cs exists");
        var code = StripComments(File.ReadAllText(path!));
        var start = code.IndexOf("FollowerRowsAsync", StringComparison.Ordinal);
        Assert.True(start >= 0, "FollowerRowsAsync exists");
        var body = code[start..Math.Min(code.Length, start + 2500)];
        Assert.DoesNotContain("char.IsAsciiLetterLower", body, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- FX13-4 strings (red)

    [Fact] // FX13-4-AC9 / F1112 (red): core/strings carries the one-site acknowledge-floor hint and the export cut message
    public void FX134_GivenStrings_WhenScanned_ThenHintAndCutMessage()
    {
        var s = StringsText();
        Assert.Contains("You can acknowledge a lower period only when you hold this right at every site.", s, StringComparison.Ordinal);
        Assert.Contains("narrow the filter", s, StringComparison.Ordinal);
    }

    [Fact] // FX13-4 CSE-21 (red, RS-20): the source carries the refusal code legal_flag_second_person_required with its sentence
    public void FX134_CSE21_GivenSource_WhenScanned_ThenSecondPersonCode()
    {
        var text = string.Join("\n", Files(Src, "*.cs").Select(f => StripComments(File.ReadAllText(f))));
        Assert.Contains("\"legal_flag_second_person_required\"", text, StringComparison.Ordinal);
        Assert.Contains("A second person with approval rights must change this flag.", text, StringComparison.Ordinal);
    }

    [Fact] // FX13-4 F1066 (RS-21 pin, red until the comment lands; guard on the list): RegulatedActorGuard still refuses the sync source and carries a comment on why nothing sets it
    public void FX134_F1066_GivenGuard_WhenRead_ThenSyncRefusedAndCommented()
    {
        var path = Files(Src, "RegulatedActorGuard.cs").FirstOrDefault();
        Assert.True(path is not null, "RegulatedActorGuard.cs exists");
        var raw = File.ReadAllText(path!);
        Assert.Contains("\"sync\"", StripComments(raw), StringComparison.Ordinal);
        Assert.Matches(new Regex(@"//[^\n]*(F1066|RS-21)", RegexOptions.IgnoreCase), raw);
    }
}
