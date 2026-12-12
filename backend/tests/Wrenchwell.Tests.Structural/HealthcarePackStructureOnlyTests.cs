using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13b R1 (QA, red first; Functional Spec Healthcare R1 section 5 item 1; HCF-08-AC1, AC2, AC4; HCF-13-AC2; HCF-14-AC2; HR1, HR2, HR27,
/// HR29), cloned in shape from HvacPackStructureOnlyTests: the shipped healthcare content is structure only. Outside a property named
/// citation no string carries a 482.x section number (\b482\.\d+) or ANY NFPA number (NFPA\s*\d+, case-insensitive; ruling RS-17, stricter
/// than HCF-08-AC3, disclosed: the bare edition naming is refused too) or a claim word ("compliant", "complies", "compliance status",
/// "passed survey"; no negation exception, HR27); no string is longer than 400 characters; every starter object carries the pack's starter
/// label; NO frequency is shipped (no pm_definitions key, no property naming an interval, a hard maximum, a trigger or a frequency); no
/// patient-data key (patient, mrn, medical_record, dob, birth, ssn, diagnos, insurance) is a property name or a code value (HR29). The
/// scanner has planted controls proving it can fail.
/// </summary>
public sealed partial class HealthcarePackStructureOnlyTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    public static string HealthcareFile => Path.Combine(Src, "Wrenchwell.Packs.Content", "healthcare", "healthcare.pack.json");

    [GeneratedRegex(@"\b482\.\d+", RegexOptions.CultureInvariant)]
    public static partial Regex Section482();

    [GeneratedRegex(@"NFPA\s*\d+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    public static partial Regex Nfpa();

    [GeneratedRegex(@"patient|mrn|medical_record|(^|[_.])dob([_.]|$)|birth|(^|[_.])ssn([_.]|$)|diagnos|insurance", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    public static partial Regex PatientKey();

    [GeneratedRegex(@"interval|hard_max|^triggers?$|frequenc", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex FrequencyKey();

    public static readonly string[] Claims = ["compliant", "complies", "compliance status", "passed survey"];

    /// <summary>The structure-only findings of a healthcare-shaped JSON tree (empty = clean).</summary>
    public static List<string> Scan(string file, JsonElement root)
    {
        var findings = new List<string>();
        var label = root.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("starterLabel", out var l) && l.ValueKind == JsonValueKind.String
            ? l.GetString()! : null;
        if (label is null) findings.Add($"{file}: content.starterLabel is missing");
        if (c.ValueKind == JsonValueKind.Object && c.TryGetProperty("pm_definitions", out _)) findings.Add($"{file}: content.pm_definitions is shipped (HR2: no PM and no interval)");

        void Walk(JsonElement e, string path, string? property)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    if (e.TryGetProperty("starter", out var st) && st.ValueKind == JsonValueKind.True
                        && !(e.TryGetProperty("starter_label", out var sl) && sl.ValueKind == JsonValueKind.String && sl.GetString() == label))
                        findings.Add($"{file}: {path}.starter_label must read: {label}");
                    foreach (var p in e.EnumerateObject())
                    {
                        var at = path.Length == 0 ? p.Name : $"{path}.{p.Name}";
                        // a clock template's own shape (value, unit, hard_max_months) is a deadline clock, not a test frequency (the waiver review clock, HCF-10)
                        if (FrequencyKey().IsMatch(p.Name) && !at.StartsWith("content.clock_templates", StringComparison.Ordinal))
                            findings.Add($"{file}: {at} names a frequency (no frequency is shipped)");
                        if (PatientKey().IsMatch(p.Name)) findings.Add($"{file}: {at} is a patient-data key");
                        if (p.Name == "code" && p.Value.ValueKind == JsonValueKind.String && PatientKey().IsMatch(p.Value.GetString()!))
                            findings.Add($"{file}: {at} is a patient-data code");
                        Walk(p.Value, at, p.Name);
                    }

                    break;
                case JsonValueKind.Array:
                    var i = 0;
                    foreach (var item in e.EnumerateArray()) Walk(item, $"{path}[{i++}]", property);
                    break;
                case JsonValueKind.String:
                    var s = e.GetString()!;
                    if (s.Length > 400) findings.Add($"{file}: {path} is longer than 400 characters");
                    if (property == "citation") break;
                    if (Section482().IsMatch(s)) findings.Add($"{file}: {path} carries a 482 section reference outside citation");
                    if (Nfpa().IsMatch(s)) findings.Add($"{file}: {path} carries an NFPA number outside citation");
                    foreach (var w in Claims)
                        if (s.Contains(w, StringComparison.OrdinalIgnoreCase)) findings.Add($"{file}: {path} carries the claim \"{w}\"");
                    break;
            }
        }

        Walk(root, string.Empty, null);
        return findings;
    }

    [Fact] // HCF-08-AC1 / HCF-13-AC2 / HCF-14-AC2 / HCF-08-AC4: the shipped healthcare file is structure only: no 482.x or NFPA number outside citation, no claim word, no long text, starter labels, no frequency, no patient-data key
    public void HCF08_AC1_GivenHealthcareFile_WhenScanned_ThenStructureOnly()
    {
        Assert.True(File.Exists(HealthcareFile), $"HCF-07: the shipped healthcare content file exists: {HealthcareFile}");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(HealthcareFile));
        var findings = Scan("healthcare.pack.json", doc.RootElement);
        Assert.True(findings.Count == 0, "healthcare content is structure only:\n" + string.Join("\n", findings));
    }

    [Fact] // HCF-08-AC2 / HCF-08-AC4 controls: each planted violation is found (NFPA clause, 482.41(b)(8) in a label, the edition naming under RS-17, a 401-character string, a wrong starter label, a pm_definitions item with interval_value, a patient_name field, a claim); the same texts inside citation are not
    public void HCF08_AC2_Control_GivenPlanted_WhenScanned_ThenEachFound()
    {
        using var planted = JsonDocument.Parse($$"""
            { "pack": { "code": "qa_planted_hcf" },
              "content": { "citation": "42 CFR 482.41(b)(8); NFPA 101 section 19.7.3", "starterLabel": "starter, review by your life-safety officer",
                "notices": [ { "citation": "NFPA 99 and NFPA 101, 2012 editions", "statements": [ { "text": "NFPA 101 section 19.7.3 applies here" },
                  { "text": "NFPA 99 and NFPA 101, 2012 editions, as named in the retrieved copy; confirm current" }, { "text": "Your hospital is compliant" },
                  { "text": "{{new string('x', 401)}}" } ] } ],
                "asset_classes": [ { "code": "qa_sprinkler", "name": "see 482.41(b)(8) for the limit", "citation": "482.41(b)(8)" } ],
                "record_layouts": [ { "record_type_code": "qa_note", "fields": [ { "code": "patient_name", "label": "Name", "kind": "text" } ] } ],
                "checklist_templates": [ { "code": "qa_t", "starter": true, "starter_label": "starter, review by your safety person", "steps": [] } ],
                "pm_definitions": [ { "code": "qa_pm", "interval_value": 1 } ] } }
            """);
        var hits = Scan("planted.pack.json", planted.RootElement);
        Assert.Contains(hits, h => h.Contains("statements[0].text carries an NFPA number", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("statements[1].text carries an NFPA number", StringComparison.Ordinal)); // RS-17 (disclosed deviation from HCF-08-AC3)
        Assert.Contains(hits, h => h.Contains("asset_classes[0].name carries a 482 section reference", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("claim \"compliant\"", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("longer than 400", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("starter_label must read", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("content.pm_definitions is shipped", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("interval_value names a frequency", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("patient-data code", StringComparison.Ordinal));
        Assert.DoesNotContain(hits, h => h.Contains(".citation carries", StringComparison.Ordinal) || h.Contains(": citation carries", StringComparison.Ordinal));
    }

    public static TheoryData<string> OtherPacks() => new() { "safety", "fleet", "hvac_refrigerant" };

    [Theory] // HCF-08-AC5 (regression control): no string outside citation of the Safety, Fleet and HVAC files matches either new pattern
    [MemberData(nameof(OtherPacks))]
    public void HCF08_AC5_GivenOtherPackFiles_WhenNewPatternsApplied_ThenNoneMatches(string folder)
    {
        var dir = Path.Combine(Src, "Wrenchwell.Packs.Content", folder);
        var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.pack.json") : Array.Empty<string>();
        Assert.NotEmpty(files);
        var bad = new List<string>();
        foreach (var f in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(f));
            void Walk(JsonElement e, string path, string? property)
            {
                if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) Walk(p.Value, $"{path}.{p.Name}", p.Name);
                else if (e.ValueKind == JsonValueKind.Array) { var i = 0; foreach (var x in e.EnumerateArray()) Walk(x, $"{path}[{i++}]", property); }
                else if (e.ValueKind == JsonValueKind.String && property != "citation" && (Section482().IsMatch(e.GetString()!) || Nfpa().IsMatch(e.GetString()!)))
                    bad.Add($"{Path.GetFileName(f)}{path}: {e.GetString()}");
            }

            Walk(doc.RootElement, string.Empty, null);
        }

        Assert.True(bad.Count == 0, "the new tripwires match an existing pack file:\n" + string.Join("\n", bad));
    }
}
