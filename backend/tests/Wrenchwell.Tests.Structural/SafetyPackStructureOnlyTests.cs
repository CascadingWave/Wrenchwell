using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 R1b (QA, red first): the shipped Safety pack content is structure only (SAF-15 AC1; SAF-12 design of the notice; Addendum S1, S4,
/// S30; forks F513, F552). Scans backend/src/Wrenchwell.Packs.Content/safety/ (the shipped folder, written by the builder) and every *.pack.json
/// under backend/src: only manifest keys, no free text over 400 characters, no CFR section pattern outside a field named citation, no citation
/// body over 200 characters, no compliance claim ("compliant", "complies", "certified compliant"), starter items carry the exact label, no key
/// that could carry procedure or standards text. The scanner has planted controls proving it can fail. Fixture packs of the test projects are
/// not shipped content and are not scanned here.
/// </summary>
public sealed partial class SafetyPackStructureOnlyTests
{
    public const string StarterLabel = "starter, review by your safety person";

    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string SafetyFolder => Path.Combine(Src, "Wrenchwell.Packs.Content", "safety");

    // Run 13 R1 (disclosed amendment, F1232; FL14, FL26): the content status, gate record, strict citations and the pack's own starter label are
    // file metadata now (PackManifestKeys.Metadata); every other check of the scan is unchanged
    private static readonly string[] Meta =
        ["version", "citation", "effectiveFrom", "effectiveTo", "releasedOn", "summary", "contentStatus", "unverifiedReason", "gateRecord", "strictCitations", "starterLabel",
         // Run 14 R3 (disclosed amendment, F1382 / F1414): the stated vector-set hash is file metadata (PackManifestKeys.Metadata)
         "vectorSetSha256"];

    private static readonly string[] ExistingKeys =
    [
        "ruleSets", "record_types", "packet_required_items", "attribute_definitions", "transaction_types", "signature_meanings", "identity_verification_methods",
        "certification_types", "signature_slot_rules", "status_clearance_rules", "identity",
    ];

    private static readonly string[] R1Keys = ["notices", "flag_definitions", "record_layouts", "document_kinds", "qualification_requirements", "notification_types", "role_templates"];

    // Run 12 R2b (disclosed amendment, F671; register entry REG-R12-12): the R2 handlers land (permit_templates, and dashboard_tiles and
    // report_definitions, F508), so the shipped Safety files may use these keys too; every other check of the scan is unchanged
    private static readonly string[] R2Keys = ["permit_templates", "dashboard_tiles", "report_definitions"];

    // Run 12 R3 (disclosed amendment, F739: the R3 handlers land): the clock_templates and review_task_templates handlers exist now, so the
    // shipped Safety files may use these keys too; every other check of the scan is unchanged
    private static readonly string[] R3Keys = ["clock_templates", "review_task_templates"];

    // Run 12 R4 (disclosed amendment, QA17 owed: the R4 handlers land): the asset_classes, checklist_templates and pm_definitions handlers exist
    // now, so the shipped Safety files may use these keys too; every other check of the scan is unchanged
    private static readonly string[] R4Keys = ["asset_classes", "checklist_templates", "pm_definitions"];

    // Run 12 R6 (disclosed amendment, B29a, R6 part B: the R6 handlers land): the visibility_rules and config_lists handlers exist now, so the
    // shipped Safety files may use these keys too; every other check of the scan is unchanged
    private static readonly string[] R6Keys = ["visibility_rules", "config_lists"];

    private static readonly string[] LaterKeys =
    [
        "permit_templates", "clock_templates", "review_task_templates", "checklist_templates", "asset_classes", "pm_definitions", "visibility_rules", "dashboard_tiles",
        "report_definitions", "config_lists",
        // Developer fix after green run 1 (Run 13 R2, F1217, FL11): the two manifest keys R2 declares (pack_settings, request_intake_targets), shipped in fleet.pack.json
        "pack_settings", "request_intake_targets",
        // Developer fix after green run 1 (Run 13 R3, FL16, FL22): the two manifest keys R3 declares (custom_fields, retention_policies), shipped in fleet.pack.json
        "custom_fields", "retention_policies",
        // Run 14 R2 (disclosed amendment, F1374; RR7, RR10/F1328): the two manifest keys R2 declares, shipped in hvac_refrigerant.pack.json
        "calculation_parameter_sets", "calculation_test_vectors",
        // Run 14 R4 (disclosed amendment, F1414): the two manifest keys R4 declares (pack work order types and templates), shipped in hvac_refrigerant.pack.json
        "work_order_types", "work_order_templates",
        // Run 14 R6 (H29, disclosed amendment; REF-62, RR23): the manifest key R6 declares (the exclusive flag groups), shipped in hvac_refrigerant.pack.json
        "flag_exclusive_groups",
        // Run 14 R7 (H32, disclosed amendment; REF-69, spec R7 7): the manifest key R7 declares (the import template help), shipped in hvac_refrigerant.pack.json
        "import_templates",
    ];

    private static readonly string[] Forbidden = ["compliant", "complies", "certified compliant"];

    [GeneratedRegex(@"\b\d{2}\s*CFR\b|\b1910\.\d+", RegexOptions.CultureInvariant)]
    private static partial Regex CfrPattern();

    /// <summary>The structure-only findings of one pack file (empty = clean). <paramref name="allowedKeys"/> are the content keys a file may use.</summary>
    public static List<string> Scan(string file, JsonElement root, IReadOnlyCollection<string> allowedKeys)
    {
        var findings = new List<string>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Object)
        {
            findings.Add($"{file}: content is not an object");
            return findings;
        }

        foreach (var p in content.EnumerateObject())
        {
            if (!Meta.Contains(p.Name) && !allowedKeys.Contains(p.Name)) findings.Add($"{file}: key {p.Name} is not a manifest key this build ships");
        }

        // Run 13 R1 (disclosed amendment, F1232; FL14): a file that states its own starterLabel is held to it (the validator's rule); a file
        // without one keeps the Safety label
        var label = content.TryGetProperty("starterLabel", out var own) && own.ValueKind == JsonValueKind.String ? own.GetString()! : StarterLabel;

        void Walk(JsonElement e, string path, string? property)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    if (e.TryGetProperty("starter", out var st) && st.ValueKind == JsonValueKind.True
                        && !(e.TryGetProperty("starter_label", out var sl) && sl.ValueKind == JsonValueKind.String && sl.GetString() == label))
                        findings.Add($"{file}: {path}.starter_label must read: {label}");
                    foreach (var p in e.EnumerateObject()) Walk(p.Value, path.Length == 0 ? p.Name : $"{path}.{p.Name}", p.Name);
                    break;
                case JsonValueKind.Array:
                    var i = 0;
                    foreach (var item in e.EnumerateArray()) Walk(item, $"{path}[{i++}]", property);
                    break;
                case JsonValueKind.String:
                    var s = e.GetString()!;
                    if (s.Length > 400) findings.Add($"{file}: {path} is longer than 400 characters (a pack ships structure, not text)");
                    if (property == "citation" && s.Length > 200) findings.Add($"{file}: {path} is a citation body, not a reference (over 200 characters)");
                    if (property != "citation" && CfrPattern().IsMatch(s)) findings.Add($"{file}: {path} carries a CFR section pattern outside a citation");
                    foreach (var w in Forbidden)
                    {
                        if (s.Contains(w, StringComparison.OrdinalIgnoreCase)) findings.Add($"{file}: {path} carries the claim word \"{w}\"");
                    }

                    break;
            }
        }

        Walk(root, string.Empty, null);
        return findings;
    }

    private static string[] ShippedFiles()
    {
        Assert.True(Directory.Exists(SafetyFolder), $"the shipped Safety content folder exists: {SafetyFolder} (F552)");
        var files = Directory.GetFiles(SafetyFolder, "*.pack.json", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        return files;
    }

    private static IEnumerable<string> AllSourcePackFiles() =>
        Directory.EnumerateFiles(Src, "*.pack.json", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(Src, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    private static JsonElement Root(string file) => JsonDocument.Parse(File.ReadAllBytes(file)).RootElement;

    private static JsonElement EnergyControl()
    {
        var file = ShippedFiles().FirstOrDefault(f => Root(f).GetProperty("pack").GetProperty("code").GetString() == "safety_energy_control");
        Assert.True(file is not null, "the safety_energy_control family file is shipped (SAF-15 design)");
        return Root(file!);
    }

    private static JsonElement[] Items(JsonElement root, string key) =>
        root.GetProperty("content").TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array ? [.. a.EnumerateArray()] : [];

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // ------------------------------------------------------------------------------------------- SAF-15-AC1

    [Fact] // SAF-15-AC1 / F552: every shipped file is clean: manifest keys handled in R1 only, no string over 400, no CFR pattern outside citation, no claim word, exact starter label
    public void SAF15_AC1_GivenShippedSafetyFolder_WhenScanned_ThenStructureOnly()
    {
        var findings = ShippedFiles().SelectMany(f => Scan(Path.GetFileName(f), Root(f), [.. ExistingKeys, .. R1Keys, .. R2Keys, .. R3Keys, .. R4Keys, .. R6Keys])).ToList();
        Assert.True(findings.Count == 0, "shipped Safety content is structure only:\n" + string.Join("\n", findings));
    }

    [Fact] // SAF-15 design: every *.pack.json under backend/src (shipped content of any pack) passes the same scan with the full key list
    public void SAF15_AC1_GivenEverySourcePackFile_WhenScanned_ThenNoProcedureOrStandardsText()
    {
        var files = AllSourcePackFiles().ToList();
        Assert.NotEmpty(files);
        // Run 13b Gate 4 (disclosed amendment): the full list is the build's own declared manifest key set (Packs.Contracts PackManifestKeys.Declared:
        // it adds request_categories, R3, and site_file, R4, shipped in healthcare.pack.json) together with the list kept here, so a key the
        // build declares is never reported as "not a manifest key"; the scan itself is unchanged
        var findings = files.SelectMany(f => Scan(Path.GetRelativePath(Src, f), Root(f),
            [.. ExistingKeys, .. R1Keys, .. LaterKeys, .. Wrenchwell.Packs.Contracts.PackManifestKeys.Declared])).ToList();
        Assert.True(findings.Count == 0, string.Join("\n", findings));
    }

    [Fact] // SAF-15-AC1: the energy control family ships record layouts for energy_control_procedure and energy_exception (both regulated record types), the document kind, flag definitions, role templates, notification types and qualification requirements; an empty procedure library (no procedure, document or revision key)
    public void SAF15_AC1_GivenEnergyControlFile_WhenRead_ThenLayoutsAndNoProcedures()
    {
        var root = EnergyControl();
        Assert.Equal("safety", Str(root.GetProperty("pack"), "umbrella"));
        var types = Items(root, "record_types");
        foreach (var t in new[] { "energy_control_procedure", "energy_exception" })
        {
            var type = types.FirstOrDefault(x => Str(x, "code") == t);
            Assert.True(type.ValueKind == JsonValueKind.Object, $"record type {t} is shipped");
            Assert.True(type.TryGetProperty("regulated", out var r) && r.ValueKind == JsonValueKind.True, $"{t} is regulated");
            Assert.Contains(Items(root, "record_layouts"), l => Str(l, "record_type_code") == t);
        }

        Assert.Contains(Items(root, "document_kinds"), k => Str(k, "code") == "energy_control_procedure");
        foreach (var key in new[] { "flag_definitions", "role_templates", "notification_types", "qualification_requirements" }) Assert.NotEmpty(Items(root, key));
        Assert.All(Items(root, "flag_definitions"), f => Assert.StartsWith("safety.", Str(f, "code") ?? string.Empty, StringComparison.Ordinal)); // F513
        // S9 / F505: warn in R1; Run 12 R3 (disclosed amendment, F505 as ruled): block only at signing (the inspector requirement at slot 2)
        Assert.All(Items(root, "qualification_requirements"), q => Assert.True(Str(q, "mode") != "block"
            || (q.TryGetProperty("check_at", out var at) && at.ValueKind == JsonValueKind.Array && at.EnumerateArray().All(c => c.GetString() == "signing")),
            $"block only at signing (F505): {Str(q, "code")}"));
        foreach (var k in new[] { "procedures", "documents", "revisions", "procedure_text", "attachments" })
            Assert.False(root.GetProperty("content").TryGetProperty(k, out _), $"no key {k}: zero procedure documents ship");
    }

    [Fact] // SAF-15 design: the exception condition labels c1..c8 ship as "Condition n (wording supplied by the licensee or counsel)" (the eight conditions are rule text)
    public void SAF15_AC1_GivenEnergyException_WhenRead_ThenEightConditionPlaceholders()
    {
        var layout = Items(EnergyControl(), "record_layouts").First(l => Str(l, "record_type_code") == "energy_exception");
        var fields = layout.GetProperty("fields").EnumerateArray().ToArray();
        for (var n = 1; n <= 8; n++)
        {
            var f = fields.FirstOrDefault(x => Str(x, "code") == $"c{n}");
            Assert.True(f.ValueKind == JsonValueKind.Object, $"condition field c{n} is shipped");
            Assert.Equal($"Condition {n} (wording supplied by the licensee or counsel)", Str(f, "label"));
        }
    }

    [Fact] // SAF-12 design / S4: one notice, placeholder body "Notice text supplied by the licensee or counsel.", the five exclusions plus normal_production_outside and records_not_certify as statements, each counsel_to_confirm, citation present
    public void SAF12_Design_GivenEnergyControlNotice_WhenRead_ThenPlaceholderAndCounselMarkedStatements()
    {
        var notice = Assert.Single(Items(EnergyControl(), "notices"));
        Assert.Equal("energy_control_applicability", Str(notice, "code"));
        Assert.Equal("safety_energy_control", Str(notice, "family_pack_code"));
        Assert.Equal("placeholder", Str(notice, "text_status"));
        Assert.Equal("notice text supplied by the licensee or counsel", (Str(notice, "body") ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant());
        Assert.False(string.IsNullOrWhiteSpace(Str(notice, "citation")), "the notice carries its citation");
        var statements = notice.GetProperty("statements").EnumerateArray().ToArray();
        foreach (var code in new[] { "excl_construction_agriculture", "excl_maritime", "excl_electric_utility", "excl_subpart_s_electrical", "excl_oil_gas_drilling",
                     "normal_production_outside", "records_not_certify" })
        {
            var s = statements.FirstOrDefault(x => Str(x, "code") == code);
            Assert.True(s.ValueKind == JsonValueKind.Object, $"statement {code} is shipped");
            Assert.True(s.TryGetProperty("counsel_to_confirm", out var c) && c.ValueKind == JsonValueKind.True, $"{code} is marked counsel_to_confirm");
        }
    }

    // ------------------------------------------------------------------------------------------- planted controls

    [Fact] // the scanner can fail: each violation is found in a planted file
    public void Scanner_GivenPlantedViolations_WhenScanned_ThenEachFound()
    {
        var planted = JsonDocument.Parse($$"""
            { "pack": { "code": "qa_planted", "name": "Planted" },
              "content": { "version": "1", "citation": "none stated", "effectiveFrom": "2027-01-01", "releasedOn": "2027-01-01", "summary": "planted",
                "procedures": [ { "code": "LOTO-1" } ],
                "record_layouts": [ { "record_type_code": "x", "layout_version": 1, "citation": "{{new string('c', 201)}}", "starter": true, "starter_label": "starter",
                  "fields": [ { "code": "a", "label": "{{new string('a', 401)}}", "kind": "text" }, { "code": "b", "label": "Per 29 CFR part 1910", "kind": "text" },
                              { "code": "c", "label": "This setup is compliant", "kind": "text" } ] } ] } }
            """).RootElement;
        var findings = Scan("planted.pack.json", planted, [.. ExistingKeys, .. R1Keys]);
        foreach (var expected in new[] { "key procedures is not a manifest key", "is longer than 400 characters", "CFR section pattern", "claim word \"compliant\"",
                     "starter_label must read", "citation body" })
            Assert.Contains(findings, f => f.Contains(expected, StringComparison.Ordinal));
        Assert.Contains(findings, f => f.Contains("record_layouts[0].fields[0].label is longer than 400 characters (a pack ships structure, not text)", StringComparison.Ordinal)
            || f.Contains("content.record_layouts[0].fields[0].label is longer than 400 characters", StringComparison.Ordinal));
    }

    [Fact] // the scanner passes a clean planted file (CFR text inside citation is allowed)
    public void Scanner_GivenCleanPlantedFile_WhenScanned_ThenNoFinding()
    {
        var clean = JsonDocument.Parse("""
            { "pack": { "code": "qa_clean", "name": "Clean" },
              "content": { "version": "1", "citation": "29 CFR 1910.147; counsel to confirm", "effectiveFrom": "2027-01-01", "releasedOn": "2027-01-01", "summary": "clean",
                "record_layouts": [ { "record_type_code": "x", "layout_version": 1, "citation": "none stated", "starter": true, "starter_label": "starter, review by your safety person",
                  "fields": [ { "code": "a", "label": "Summary", "kind": "text" } ] } ] } }
            """).RootElement;
        Assert.Empty(Scan("clean.pack.json", clean, [.. ExistingKeys, .. R1Keys]));
    }
}
