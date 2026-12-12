using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run15;

/// <summary>
/// Run 15 R2 REC-27 (spec 3.4, SA11/O1: the layout key slot_templates gets a validator in PackManifestValidation, read through PackManifestValidator.Validate), QA red first. A layout's
/// slot_templates maps slot numbers (keys) to lists of role template codes; a slot number must exist in the type's signature_slot_rules and a
/// code must be a role template of the same file. Only the problems whose path names slot_templates are read, so an unrelated problem of the
/// fixture never decides a case. Today the key is not validated (the refusal cases are red; the valid case is green).
/// </summary>
public sealed class SlotTemplatesValidationTests
{
    private static PackManifestSchema Schema() =>
        new(new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal), new HashSet<string>(PackManifestKeys.Declared, StringComparer.Ordinal));

    private static JsonObject Manifest(JsonNode? slotTemplates) => new()
    {
        ["pack"] = new JsonObject { ["code"] = "qa_r15_unit", ["name"] = "QA R15 unit fixture", ["version"] = "1.0.0" },
        ["content"] = new JsonObject
        {
            ["version"] = "1", ["citation"] = "starter structure", ["effectiveFrom"] = "2027-01-01", ["releasedOn"] = "2027-01-01", ["summary"] = "QA unit fixture: slot templates",
            ["signature_meanings"] = new JsonArray { new JsonObject { ["code"] = "reviewed", ["label"] = "Reviewed" }, new JsonObject { ["code"] = "decided", ["label"] = "Decided" } },
            ["record_types"] = new JsonArray
            {
                new JsonObject
                {
                    ["code"] = "qa_r15_unit_rec", ["name"] = "QA record", ["module"] = "records", ["table"] = "app.pack_record", ["event"] = "closed", ["purge"] = false,
                    ["regulated"] = false, ["pack_code"] = "qa_r15_unit", ["signature_level"] = "simple", ["retention"] = "none stated",
                    ["status_list"] = new JsonArray { new JsonObject { ["code"] = "open", ["label"] = "Open", ["closing"] = false }, new JsonObject { ["code"] = "closed", ["label"] = "Closed", ["closing"] = true } },
                },
            },
            ["record_layouts"] = new JsonArray
            {
                new JsonObject
                {
                    ["record_type_code"] = "qa_r15_unit_rec", ["layout_version"] = 1, ["citation"] = "none stated",
                    ["fields"] = new JsonArray { new JsonObject { ["code"] = "note", ["label"] = "Note", ["kind"] = "text", ["required"] = true, ["max_length"] = 200 } },
                    ["statuses"] = new JsonArray { new JsonObject { ["code"] = "open", ["label"] = "Open", ["closing"] = false }, new JsonObject { ["code"] = "closed", ["label"] = "Closed", ["closing"] = true } },
                    ["slot_templates"] = slotTemplates,
                },
            },
            ["role_templates"] = new JsonArray
            {
                new JsonObject { ["code"] = "qa_r15_reviewer", ["label"] = "E-record reviewer", ["family"] = "safety", ["per_site"] = true, ["citation"] = "none stated",
                    ["grants"] = new JsonArray { new JsonObject { ["area"] = "pack_records", ["verb"] = "sign" } } },
                new JsonObject { ["code"] = "qa_r15_approver", ["label"] = "E-record approver", ["family"] = "safety", ["per_site"] = true, ["citation"] = "none stated",
                    ["grants"] = new JsonArray { new JsonObject { ["area"] = "pack_records", ["verb"] = "sign" } } },
            },
            ["signature_slot_rules"] = new JsonArray
            {
                new JsonObject { ["record_type"] = "qa_r15_unit_rec", ["slot_no"] = 1, ["label"] = "Review", ["meaning"] = "reviewed", ["signer_role"] = "verifier", ["required"] = true, ["signer_mode"] = "single", ["excluded_sets"] = new JsonArray() },
                new JsonObject { ["record_type"] = "qa_r15_unit_rec", ["slot_no"] = 2, ["label"] = "Approval", ["meaning"] = "decided", ["signer_role"] = "approver", ["required"] = true, ["signer_mode"] = "single", ["excluded_sets"] = new JsonArray { "earlier_signer" } },
            },
        },
    };

    private static List<PackProblem> SlotTemplateProblems(JsonNode? slotTemplates)
    {
        var bytes = Encoding.UTF8.GetBytes(Manifest(slotTemplates).ToJsonString());
        var result = PackManifestValidator.Validate("qa_r15_unit.pack.json", bytes, Schema(), PackSource.Folder);
        return [.. result.Problems.Where(p => p.Path.Contains("slot_templates", StringComparison.Ordinal))];
    }

    private static JsonObject Map(params (string Slot, string[] Codes)[] items)
    {
        var o = new JsonObject();
        foreach (var (slot, codes) in items) o[slot] = new JsonArray(codes.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray());
        return o;
    }

    [Fact] // REC-27 / spec 3.4 (control): slots 1 and 2 of the type mapped to templates of the same file: no slot_templates problem
    public void REC27_SlotTemplates_GivenKnownSlotsAndTemplates_WhenValidated_ThenNoProblem()
    {
        var problems = SlotTemplateProblems(Map(("1", ["qa_r15_reviewer"]), ("2", ["qa_r15_approver"])));
        Assert.True(problems.Count == 0, string.Join(" | ", problems));
    }

    [Fact] // REC-27 / spec 3.4 (red first): a slot number the type's slot rules do not have (9) is a problem on slot_templates
    public void REC27_SlotTemplates_GivenUnknownSlot_WhenValidated_ThenProblem()
    {
        Assert.NotEmpty(SlotTemplateProblems(Map(("1", ["qa_r15_reviewer"]), ("9", ["qa_r15_approver"]))));
    }

    [Fact] // REC-27 / spec 3.4 (red first): a template code that is not a role template of the file is a problem on slot_templates
    public void REC27_SlotTemplates_GivenUnknownTemplate_WhenValidated_ThenProblem()
    {
        Assert.NotEmpty(SlotTemplateProblems(Map(("2", ["qa_r15_nobody"]))));
    }

    [Fact] // REC-27 / spec 3.4 (red first, boundary): a malformed value (a list instead of a slot map, a non-numeric slot key, an empty code list) is a problem on slot_templates
    public void REC27_SlotTemplates_GivenMalformedValue_WhenValidated_ThenProblem()
    {
        Assert.NotEmpty(SlotTemplateProblems(new JsonArray { "qa_r15_reviewer" }));
        Assert.NotEmpty(SlotTemplateProblems(Map(("first", ["qa_r15_reviewer"]))));
        Assert.NotEmpty(SlotTemplateProblems(Map(("1", []))));
    }
}
