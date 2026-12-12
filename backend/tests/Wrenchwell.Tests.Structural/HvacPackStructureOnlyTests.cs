using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 14 R1 (QA, red first; Functional Spec Refrigerant R1 section 5.3, REF-02-AC3, RR4, RS content): the shipped HVAC and refrigerant content
/// is structure only, modelled on Run13RoundR1Tests W1: no Parts 82 or 84 section reference (\b8[24]\.\d{3}) outside a property named citation,
/// none of the claim phrases ("compliant", "certified", "approved by", "EPA approved", "files with EPA") outside a negation, no string over 400
/// characters, starter items carry the pack's starter label (content.starterLabel), and the refrigerant UI strings carry neither a section
/// number nor a claim word. The scanner has planted controls proving it can fail. Note: SafetyPackStructureOnlyTests scans every *.pack.json
/// too and forbids "compliant" and "complies" in ANY string (no negation exception), so a negated "compliant" still fails there.
/// </summary>
public sealed partial class HvacPackStructureOnlyTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Strings => Path.Combine(RepoRoot, "frontend", "src", "app", "core", "strings", "refrigerant.ts");

    [GeneratedRegex(@"\b8[24]\.\d{3}", RegexOptions.CultureInvariant)]
    private static partial Regex SectionPattern();

    private static readonly string[] Claims = ["compliant", "certified", "approved by", "EPA approved", "files with EPA"];

    /// <summary>A claim phrase preceded in the same string by a negation ("not", "never", "no", "does not", "doesn't").</summary>
    private static bool Negated(string s, int at) => Regex.IsMatch(s[..at], @"\b(not|never|no|doesn't|does not|cannot)\b[^.;]*$", RegexOptions.IgnoreCase);

    /// <summary>The structure-only findings of an hvac-shaped JSON tree (empty = clean).</summary>
    public static List<string> Scan(string file, JsonElement root)
    {
        var findings = new List<string>();
        var label = root.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("starterLabel", out var l) && l.ValueKind == JsonValueKind.String
            ? l.GetString()! : null;
        if (label is null) findings.Add($"{file}: content.starterLabel is missing");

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
                    if (s.Length > 400) findings.Add($"{file}: {path} is longer than 400 characters");
                    if (property == "citation") break;
                    if (SectionPattern().IsMatch(s)) findings.Add($"{file}: {path} carries a Part 82 or 84 section reference outside citation");
                    foreach (var w in Claims)
                    {
                        var at = s.IndexOf(w, StringComparison.OrdinalIgnoreCase);
                        if (at >= 0 && !Negated(s, at)) findings.Add($"{file}: {path} carries the claim \"{w}\"");
                    }

                    break;
            }
        }

        Walk(root, string.Empty, null);
        return findings;
    }

    [Fact] // REF-02-AC3 / RS content: the shipped hvac file carries no section reference outside citation, no un-negated claim, no long text; starters carry the pack label
    public void REF02_AC3_GivenHvacFile_WhenScanned_ThenStructureOnly()
    {
        Assert.True(File.Exists(Run14RoundR1Tests.HvacFile), $"RC1: the shipped file exists: {Run14RoundR1Tests.HvacFile}");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Run14RoundR1Tests.HvacFile));
        var findings = Scan("hvac_refrigerant.pack.json", doc.RootElement);
        Assert.True(findings.Count == 0, "HVAC content is structure only:\n" + string.Join("\n", findings));
    }

    [Fact] // RS content: the refrigerant UI strings carry no section number and no claim word (comments excluded)
    public void REF02_GivenRefrigerantStrings_WhenScanned_ThenNoSectionNoClaim()
    {
        Assert.True(File.Exists(Strings), $"the refrigerant strings file exists: {Strings}");
        var code = Run14RoundR1Tests.StripComments(File.ReadAllText(Strings));
        var bad = new List<string>();
        foreach (Match m in Regex.Matches(code, @"'(?:[^'\\]|\\.)*'|""(?:[^""\\]|\\.)*""|`(?:[^`\\]|\\.)*`"))
        {
            if (SectionPattern().IsMatch(m.Value)) bad.Add(m.Value);
            foreach (var w in Claims.Append("applies"))
            {
                var at = m.Value.IndexOf(w, StringComparison.OrdinalIgnoreCase);
                if (at >= 0 && !Negated(m.Value, at)) bad.Add(m.Value);
            }
        }

        Assert.True(bad.Count == 0, "claims or section numbers in the strings: " + string.Join(" | ", bad.Distinct()));
    }

    [Fact] // REF-02-AC3 control: planted violations are found (84.106 in a statement, "82.157" as a text value, an un-negated claim, a long string, a wrong starter label); citation text, a negated claim and a JSON number are not
    public void REF02_AC3_Control_GivenPlanted_WhenScanned_ThenEachFound()
    {
        using var planted = JsonDocument.Parse($$"""
            { "pack": { "code": "qa_planted_hvac" },
              "content": { "citation": "40 CFR 84.106(c); 82.157", "starterLabel": "starter, review by your refrigerant compliance person",
                "notices": [ { "citation": "84.106", "statements": [ { "text": "Repair within 30 days under 84.106(d)" }, { "text": "Your records are EPA approved" },
                  { "text": "Wrenchwell never files with EPA" }, { "text": "{{new string('x', 401)}}" } ] } ],
                "ruleSets": [ { "name": "qa", "values": [ { "key": "w", "kind": "text", "value": "82.157" }, { "key": "n", "kind": "number", "value": 84.106 } ] } ],
                "config_lists": [ { "code": "x", "starter": true, "starter_label": "starter, review by your safety person" } ] } }
            """);
        var hits = Scan("planted.pack.json", planted.RootElement);
        Assert.Contains(hits, h => h.Contains("statements[0].text carries a Part 82 or 84", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("values[0].value carries a Part 82 or 84", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("claim \"EPA approved\"", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("longer than 400", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("starter_label must read", StringComparison.Ordinal));
        Assert.DoesNotContain(hits, h => h.Contains(".citation carries", StringComparison.Ordinal) || h.Contains(": citation carries", StringComparison.Ordinal));
        Assert.DoesNotContain(hits, h => h.Contains("files with EPA", StringComparison.Ordinal));
        Assert.DoesNotContain(hits, h => h.Contains("values[1]", StringComparison.Ordinal));
    }
}
