using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run15;

/// <summary>
/// Run 15 R5 (FDA-04-AC3, FDA-10; spec 3.2, 3.7; F1613), QA red first: the loader tripwire for a Part 117 section outside a property named
/// citation, pattern (?&lt;![\d.$])117\.\d+ beside the CFR, 396.x, Part 82/84, Part 482 and NFPA patterns (applied to every file, no pack branch), read
/// through PackManifestValidator.Validate on a minimal folder manifest; and the part_checks manifest key (declared, cited under strictCitations).
/// Only the problems on the planted path are read, so an unrelated problem of the fixture never decides a case. Today no 117 pattern exists (the
/// refusal cases are red; the controls are green).
/// </summary>
public sealed class Run15R5RulesTests
{
    private static PackManifestSchema Schema() =>
        new(new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal), new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal));

    private static JsonObject Manifest(string label, string? citation = "21 CFR 117.40(a); counsel to confirm", string summary = "QA unit fixture: food tripwire") => new()
    {
        ["pack"] = new JsonObject { ["code"] = "qa_r15_food", ["name"] = "QA R15 food unit fixture", ["version"] = "1.0.0" },
        ["content"] = new JsonObject
        {
            ["version"] = "1.0.0", ["citation"] = "21 CFR 117 as retrieved; counsel to confirm", ["effectiveFrom"] = "2027-01-01", ["releasedOn"] = "2027-01-01", ["summary"] = summary,
            ["flag_definitions"] = new JsonArray
            {
                new JsonObject
                {
                    ["code"] = "qa_r15_food.food_contact_surface", ["label"] = label, ["applies_to"] = "asset", ["protected"] = true, ["family"] = "qa_r15_food",
                    ["exclusive_group"] = "qa_food_contact_class", ["citation"] = citation,
                },
            },
        },
    };

    private static List<PackProblem> Problems(JsonObject manifest)
    {
        var bytes = Encoding.UTF8.GetBytes(manifest.ToJsonString());
        return [.. PackManifestValidator.Validate("qa_r15_food.pack.json", bytes, Schema(), PackSource.Folder).Problems];
    }

    private static List<PackProblem> At(List<PackProblem> all, string pathEnd) => [.. all.Where(p => p.Path.EndsWith(pathEnd, StringComparison.Ordinal))];

    public static TheoryData<string> Sections() => new()
    {
        "see 117.40(f)",
        "Prompt per 117.35 sanitation",
        "Part 117.3 definitions apply",
        "(117.80(c)(2)) keep clean",
    };

    [Theory] // FDA-04-AC3 / F1613 (red first): a label naming a Part 117 section outside citation is a problem at the label's path, naming Part 117 and the citation rule
    [MemberData(nameof(Sections))]
    public void FDA04_AC3_GivenPart117SectionInLabel_WhenValidated_ThenProblemAtThePath(string label)
    {
        var hits = At(Problems(Manifest(label)), "flag_definitions[0].label");
        Assert.True(hits.Any(p => p.Message.Contains("117", StringComparison.Ordinal) && p.Message.Contains("citation", StringComparison.OrdinalIgnoreCase)),
            $"\"{label}\": a Part 117 problem at flag_definitions[0].label: {string.Join(" | ", hits.Select(p => p.Message))}");
    }

    [Fact] // FDA-04-AC3 / spec 3.1 (red first): the pattern walks the content meta too: a Part 117 section in the content summary is a problem at its path
    public void FDA04_AC3_GivenPart117SectionInSummary_WhenValidated_ThenProblem()
    {
        var hits = At(Problems(Manifest("Food-contact surface", summary: "Sections not read: 117.10 and 117.20")), "summary");
        Assert.Contains(hits, p => p.Message.Contains("117", StringComparison.Ordinal));
    }

    [Fact] // FDA-04-AC3 (control): the same section inside a property named citation is no problem
    public void FDA04_AC3_GivenPart117InCitation_WhenValidated_ThenNoProblem()
    {
        var hits = At(Problems(Manifest("Food-contact surface", "21 CFR 117.40(f); counsel to confirm")), "flag_definitions[0].citation");
        Assert.True(hits.Count == 0, string.Join(" | ", hits));
    }

    public static TheoryData<string> NotSections() => new() { "Spare kit $117.50", "Firmware 1.117.2", "Line 2117.5 metres", "Batch A-0117" };

    [Theory] // FDA-04-AC3 (control): a price, a dotted version, a longer number and a code without a dot are not a section (no lookbehind match)
    [MemberData(nameof(NotSections))]
    public void FDA04_AC3_GivenPriceVersionOrNumber_WhenValidated_ThenNoProblem(string label)
    {
        var hits = At(Problems(Manifest(label)), "flag_definitions[0].label");
        Assert.True(hits.Count == 0, $"\"{label}\": {string.Join(" | ", hits)}");
    }

    [Fact] // FDA-04 (control, SA31): the existing tripwires are kept beside the new one (a Part 482 section is still refused outside citation)
    public void FDA04_GivenPart482InLabel_WhenValidated_ThenStillRefused()
    {
        var hits = At(Problems(Manifest("see 482.41(b)(8)")), "flag_definitions[0].label");
        Assert.Contains(hits, p => p.Message.Contains("482", StringComparison.Ordinal));
    }

    [Fact] // FDA-10 / spec 3.7 (red first): part_checks is a declared manifest key (a file carrying it is never "not a manifest key")
    public void FDA10_GivenManifestKeys_ThenPartChecksDeclared()
    {
        Assert.Contains("part_checks", PackManifestKeys.Declared);
    }

    [Fact] // FDA-10 / FDA-02 / spec 3.1 (red first): under strictCitations a part_checks item without a citation is a problem at its path (part_checks is a cited key)
    public void FDA10_GivenStrictCitations_WhenPartCheckHasNoCitation_ThenProblem()
    {
        var m = Manifest("Food-contact surface");
        var content = (m["content"] as JsonObject)!;
        content["strictCitations"] = true;
        content["contentStatus"] = "unverified";
        content["unverifiedReason"] = "QA unit fixture";
        content["part_checks"] = new JsonArray
        {
            new JsonObject
            {
                ["code"] = "qa_r15_food.non_food_grade_on_contact", ["part_attribute"] = "food_grade", ["required_value"] = true, ["target_flag"] = "qa_r15_food.food_contact_surface",
                ["applies_to"] = "asset", ["on_events"] = new JsonArray("issue"), ["message"] = "This part is not recorded as food grade.",
            },
        };
        var hits = Problems(m).Where(p => p.Path.Contains("part_checks[0]", StringComparison.Ordinal)).ToList();
        Assert.Contains(hits, p => p.Message.Contains("citation", StringComparison.OrdinalIgnoreCase));
    }
}
