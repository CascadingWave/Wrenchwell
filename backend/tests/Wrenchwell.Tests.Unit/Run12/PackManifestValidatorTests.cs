using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R1b (QA, red first): the pack manifest validator, pushed down to the unit layer (spec R1 sections 2.1 to 2.3 and 9; SAF-14 AC3, AC6;
/// SAF-15 AC1 to AC3; S1, S33; forks F523, F546, F552). The fixtures are under Run12/Data (copied to the output). QA seams (the Developer honours
/// them or raises them; the contract skeleton is Wrenchwell.Packs.Contracts/PackLoaderContracts.cs):
/// M1. File shape (F523, "the extended folder shape, camelCase as on disk"): {pack {code, name, version, umbrella?}, content {version, citation,
///     effectiveFrom, effectiveTo?, releasedOn, summary, ...manifest keys}}. The content metadata (version, citation, effectiveFrom, effectiveTo,
///     releasedOn, summary) are not manifest keys; every other content key must be a key of the schema. Item fields are snake_case (spec 2.1).
/// M2. Paths are relative to content (record_layouts[0].fields[2].kind) or carry the "content." prefix; both are accepted here. The message is
///     the text after the path (spec: "record_layouts[0].fields[4].label is longer than 400 characters (a pack ships structure, not text)").
/// M3. Every problem of a file is reported in one result; nothing is decided by the first problem.
/// M4. The schema is passed in: the build's declared keys are <see cref="PackManifestKeys.Declared"/> plus the handlers' keys plus the
///     IPackManifestKeyDeclaration registrations (integration); a test key that no handler knows stays valid after R2 (F546).
/// </summary>
public sealed class PackManifestValidatorTests
{
    public static readonly string[] ExistingKeys =
    [
        "ruleSets", "record_types", "packet_required_items", "attribute_definitions", "transaction_types", "signature_meanings", "identity_verification_methods",
        "certification_types", "signature_slot_rules", "status_clearance_rules", "identity",
    ];

    public static readonly string[] R1HandledKeys = ["notices", "flag_definitions", "record_layouts", "document_kinds", "qualification_requirements", "notification_types", "role_templates"];

    public static readonly string[] LaterRoundKeys =
    [
        "permit_templates", "clock_templates", "review_task_templates", "checklist_templates", "asset_classes", "pm_definitions", "visibility_rules", "dashboard_tiles",
        "report_definitions", "config_lists",
    ];

    /// <summary>The F546 fixture key: the schema knows it, no handler does (stays true after every later round).</summary>
    public const string FixtureKey = "qa_fixture_unhandled";

    private static PackManifestSchema Schema(bool withFixtureKey = false, params string[] alsoHandled)
    {
        var keys = new HashSet<string>([.. ExistingKeys, .. R1HandledKeys, .. LaterRoundKeys], StringComparer.Ordinal);
        if (withFixtureKey) keys.Add(FixtureKey);
        var handled = new HashSet<string>([.. ExistingKeys, .. R1HandledKeys, .. alsoHandled], StringComparer.Ordinal);
        return new PackManifestSchema(keys, handled);
    }

    private static string DataFile(string name) => Path.Combine(AppContext.BaseDirectory, "Run12", "Data", name);

    private static byte[] Bytes(string name) => File.ReadAllBytes(DataFile(name));

    private static JsonObject Valid() => (JsonNode.Parse(File.ReadAllText(DataFile("valid_structure.pack.json"))) as JsonObject)!;

    private static JsonObject Content(JsonObject file) => (file["content"] as JsonObject)!;

    private static JsonObject Layout(JsonObject file) => (Content(file)["record_layouts"]![0] as JsonObject)!;

    private static PackManifestResult Run(JsonObject file, PackSource source = PackSource.Folder, PackManifestSchema? schema = null) =>
        PackManifestValidator.Validate("qa.pack.json", Encoding.UTF8.GetBytes(file.ToJsonString()), schema ?? Schema(), source);

    private static PackManifestResult Run(string fixture, PackSource source = PackSource.Folder) => PackManifestValidator.Validate(fixture, Bytes(fixture), Schema(), source);

    private static bool AtPath(PackProblem p, string path) =>
        p.Path == path || p.Path == "content." + path || p.Path == "content/" + path;

    private static string Show(PackManifestResult r) => string.Join(" | ", r.Problems.Select(p => $"{p.Path}: {p.Message}"));

    /// <summary>One problem at <paramref name="path"/> whose message contains <paramref name="text"/> (M2).</summary>
    private static void HasProblem(PackManifestResult r, string path, string text)
    {
        Assert.False(r.Valid, $"expected a problem at {path}; the file validated");
        Assert.True(r.Problems.Any(p => AtPath(p, path) && (p.Message.Contains(text, StringComparison.Ordinal) || $"{p.Path} {p.Message}".Contains(text, StringComparison.Ordinal))),
            $"expected \"{text}\" at {path}; got: {Show(r)}");
    }

    private static void HasProblemAt(PackManifestResult r, string path)
    {
        Assert.False(r.Valid, $"expected a problem at {path}; the file validated");
        Assert.True(r.Problems.Any(p => AtPath(p, path) || p.Path.StartsWith(path, StringComparison.Ordinal) || p.Path.StartsWith("content." + path, StringComparison.Ordinal)),
            $"expected a problem at {path}; got: {Show(r)}");
    }

    // ------------------------------------------------------------------------------------------- the valid fixture

    [Fact] // spec 2.1-2.3: a file of structure only (every R1 key, the starter marker with the exact label, CFR text only in citation) validates; identity, keys and the SHA-256 of the exact bytes are reported
    public void Valid_GivenStructureOnlyFile_WhenValidated_ThenNoProblemKeysAndHash()
    {
        var bytes = Bytes("valid_structure.pack.json");
        var r = PackManifestValidator.Validate("valid_structure.pack.json", bytes, Schema(), PackSource.Folder);
        Assert.True(r.Valid, Show(r));
        Assert.Equal("qa_valid_family", r.PackCode);
        Assert.Equal("1", r.Version);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), r.Sha256);
        foreach (var k in new[] { "notices", "flag_definitions", "record_types", "record_layouts", "document_kinds", "qualification_requirements", "notification_types", "role_templates" })
            Assert.Contains(k, r.Keys);
        foreach (var meta in new[] { "version", "citation", "effectiveFrom", "releasedOn", "summary" })
            Assert.DoesNotContain(meta, r.Keys);
    }

    [Fact] // S1/S33 (B_name 1.4): the build declares the 11 existing keys and the 17 new keys (handled or not), so a later round's key is "no handler", never "not a manifest key"
    public void Declared_GivenTheBuild_ThenAllExistingAndNewManifestKeysDeclared()
    {
        var declared = PackManifestKeys.Declared;
        foreach (var k in ExistingKeys.Concat(R1HandledKeys).Concat(LaterRoundKeys)) Assert.Contains(k, declared);
        Assert.DoesNotContain("procedures", declared);
        Assert.DoesNotContain("procedure_text", declared);
    }

    // ------------------------------------------------------------------------------------------- SAF-14

    [Fact] // SAF-14-AC3: record_layouts[0].fields[2].kind "money" and record_types[1].retention.basis missing are both named in one result
    public void SAF14_AC3_GivenMoneyKindAndMissingBasis_WhenValidated_ThenBothProblemsNamed()
    {
        var r = Run("bad_kind_and_basis.pack.json");
        HasProblem(r, "record_layouts[0].fields[2].kind", "money is not a field kind");
        HasProblem(r, "record_types[1].retention.basis", "is required");
    }

    [Fact] // SAF-14-AC6: an unknown key procedure_text is refused "key procedure_text is not a manifest key" (never ignored)
    public void SAF14_AC6_GivenUnknownKey_WhenValidated_ThenNotAManifestKey()
    {
        var file = Valid();
        Content(file)["procedure_text"] = new JsonArray(new JsonObject { ["code"] = "LOTO-1", ["text"] = "Shut down the press" });
        HasProblem(Run(file), "procedure_text", "key procedure_text is not a manifest key");
    }

    [Fact] // SAF-14-AC6 with F546: a key the schema knows but no handler of this build knows is refused "key qa_fixture_unhandled has no handler in this build"
    public void SAF14_AC6_GivenFixtureKeyWithoutHandler_WhenValidated_ThenNoHandlerInThisBuild()
    {
        var file = Valid();
        Content(file)[FixtureKey] = new JsonArray();
        HasProblem(Run(file, schema: Schema(withFixtureKey: true)), FixtureKey, $"key {FixtureKey} has no handler in this build");
    }

    [Fact] // SAF-14-AC6 (schema-driven, not time-driven): a later round's key without a handler in the given schema is "no handler", with a handler it validates
    public void SAF14_AC6_GivenLaterRoundKey_WhenHandlerAbsentOrPresent_ThenRefusedOrAccepted()
    {
        var file = Valid();
        Content(file)["permit_templates"] = new JsonArray();
        HasProblem(Run(file), "permit_templates", "key permit_templates has no handler in this build");
        var handled = Run(file, schema: Schema(false, "permit_templates"));
        Assert.DoesNotContain(handled.Problems, p => p.Message.Contains("permit_templates", StringComparison.Ordinal) && p.Message.Contains("handler", StringComparison.Ordinal));
    }

    [Fact] // M3: an unknown key and a bad item in one file are both reported
    public void SAF14_AC3_GivenUnknownKeyAndBadKind_WhenValidated_ThenAllProblemsTogether()
    {
        var file = Valid();
        Content(file)["procedure_text"] = new JsonArray();
        ((Layout(file)["fields"] as JsonArray)![0] as JsonObject)!["kind"] = "money";
        var r = Run(file);
        HasProblem(r, "procedure_text", "is not a manifest key");
        HasProblem(r, "record_layouts[0].fields[0].kind", "money is not a field kind");
    }

    [Fact] // spec 2.2: the four new field kinds datetime, user_ref, document_ref, asset_ref validate; an unknown kind does not
    public void Layout_GivenNewFieldKinds_WhenValidated_ThenAccepted()
    {
        var file = Valid();
        var fields = (Layout(file)["fields"] as JsonArray)!;
        fields.Add(new JsonObject { ["code"] = "started_at", ["label"] = "Started at", ["kind"] = "datetime" });
        fields.Add(new JsonObject { ["code"] = "procedure", ["label"] = "Procedure", ["kind"] = "document_ref" });
        fields.Add(new JsonObject { ["code"] = "machine", ["label"] = "Machine", ["kind"] = "asset_ref" });
        var r = Run(file);
        Assert.True(r.Valid, Show(r));
    }

    [Fact] // spec 2.2 validation: field codes unique within a layout
    public void Layout_GivenDuplicateFieldCode_WhenValidated_ThenRefusedAtThatField()
    {
        var file = Valid();
        ((Layout(file)["fields"] as JsonArray)![1] as JsonObject)!["code"] = "summary";
        HasProblemAt(Run(file), "record_layouts[0].fields[1].code");
    }

    [Fact] // spec 2.2 validation: a choice field needs a non-empty choice list
    public void Layout_GivenEmptyChoices_WhenValidated_ThenRefused()
    {
        var file = Valid();
        ((Layout(file)["fields"] as JsonArray)![3] as JsonObject)!["choices"] = new JsonArray();
        HasProblemAt(Run(file), "record_layouts[0].fields[3].choices");
    }

    [Fact] // spec 2.2 validation: slot_signers name user_ref fields only
    public void Layout_GivenSlotSignerNotUserRef_WhenValidated_ThenRefused()
    {
        var file = Valid();
        Layout(file)["slot_signers"] = new JsonObject { ["1"] = "summary" };
        HasProblemAt(Run(file), "record_layouts[0].slot_signers");
    }

    [Fact] // spec 2.2: lock_on_signing is only valid when the record type is regulated
    public void Layout_GivenLockOnSigningOnNonRegulatedType_WhenValidated_ThenRefused()
    {
        var file = Valid();
        (Content(file)["record_types"]![0] as JsonObject)!["regulated"] = false;
        HasProblemAt(Run(file), "record_layouts[0].lock_on_signing");
    }

    [Fact] // spec 2.2 validation: the status graph of an entry kind names only its own statuses
    public void Layout_GivenEntryTransitionToUnknownStatus_WhenValidated_ThenRefused()
    {
        var file = Valid();
        var statuses = ((Layout(file)["entry_kinds"]![0] as JsonObject)!["statuses"] as JsonArray)!;
        (statuses[0] as JsonObject)!["transitions"] = new JsonArray("removed");
        HasProblemAt(Run(file), "record_layouts[0].entry_kinds[0].statuses[0].transitions");
    }

    [Fact] // spec 2.2: a layout names a record type of the file (or an existing one); an unknown code is refused
    public void Layout_GivenUnknownRecordType_WhenValidated_ThenRefused()
    {
        var file = Valid();
        Layout(file)["record_type_code"] = "qa_no_such_type";
        HasProblemAt(Run(file), "record_layouts[0].record_type_code");
    }

    [Fact] // spec 2.1: every item that ships structure carries a citation (file and paragraph, or "none stated")
    public void Items_GivenLayoutWithoutCitation_WhenValidated_ThenCitationRequired()
    {
        var file = Valid();
        Layout(file).Remove("citation");
        HasProblem(Run(file), "record_layouts[0].citation", "is required");
    }

    [Fact] // spec 2.1: items may override effective_from only later than the file's
    public void Items_GivenItemEffectiveBeforeFile_WhenValidated_ThenRefused()
    {
        var file = Valid();
        (Content(file)["notices"]![0] as JsonObject)!["effective_from"] = "2026-12-31";
        HasProblemAt(Run(file), "notices[0].effective_from");
    }

    [Fact] // spec 2.1 notices: code, family_pack_code, version, effective_from, citation, text_status are required; statements carry counsel_to_confirm
    public void Notices_GivenMissingCitationBadStatusAndUnmarkedStatement_WhenValidated_ThenEachNamed()
    {
        var file = Valid();
        var notice = (Content(file)["notices"]![0] as JsonObject)!;
        notice.Remove("citation");
        notice["text_status"] = "final";
        ((notice["statements"] as JsonArray)![0] as JsonObject)!.Remove("counsel_to_confirm");
        var r = Run(file);
        HasProblem(r, "notices[0].citation", "is required");
        HasProblemAt(r, "notices[0].text_status");
        HasProblem(r, "notices[0].statements[0].counsel_to_confirm", "is required");
    }

    [Fact] // F505 / S9: a Safety qualification requirement is warn; block only for check_at signing on a regulated slot
    public void Qualification_GivenBlockAtAssignment_WhenValidated_ThenRefused()
    {
        var file = Valid();
        (Content(file)["qualification_requirements"]![0] as JsonObject)!["mode"] = "block";
        HasProblemAt(Run(file), "qualification_requirements[0].mode");
    }

    [Fact] // existing loader rules kept: invalid JSON names the file
    public void File_GivenInvalidJson_WhenValidated_ThenOneFileProblem()
    {
        var r = PackManifestValidator.Validate("broken.pack.json", Encoding.UTF8.GetBytes("{ \"pack\": { \"code\": "), Schema(), PackSource.Folder);
        Assert.False(r.Valid);
        Assert.Contains(r.Problems, p => p.Path == "file");
    }

    [Fact] // existing loader rules kept: pack.code lower case, content.version required
    public void File_GivenBadPackCodeAndNoVersion_WhenValidated_ThenBothNamed()
    {
        var file = Valid();
        (file["pack"] as JsonObject)!["code"] = "QA Bad";
        Content(file).Remove("version");
        var r = Run(file);
        Assert.Contains(r.Problems, p => p.Path == "pack.code");
        Assert.Contains(r.Problems, p => p.Path == "content.version");
    }

    // ------------------------------------------------------------------------------------------- SAF-15 tripwires and starter marker

    [Fact] // SAF-15-AC2: a 612-character label is refused "record_layouts[0].fields[4].label is longer than 400 characters (a pack ships structure, not text)"
    public void SAF15_AC2_GivenLabelOf612Characters_WhenValidated_ThenRefusedWithPathMessage()
    {
        var r = Run("long_label.pack.json");
        HasProblem(r, "record_layouts[0].fields[4].label", "is longer than 400 characters (a pack ships structure, not text)");
        var p = r.Problems.First(x => AtPath(x, "record_layouts[0].fields[4].label"));
        Assert.Contains("record_layouts[0].fields[4].label is longer than 400 characters (a pack ships structure, not text)", $"{p.Path.Replace("content.", string.Empty, StringComparison.Ordinal)} {p.Message}", StringComparison.Ordinal);
    }

    [Fact] // SAF-15-AC2: a key procedures is refused "key procedures is not a manifest key"
    public void SAF15_AC2_GivenProceduresKey_WhenValidated_ThenNotAManifestKey() =>
        HasProblem(Run("procedures_key.pack.json"), "procedures", "key procedures is not a manifest key");

    [Fact] // SAF-15 design (boundary): exactly 400 characters passes, 401 is refused; notice statements are capped at 400 too
    public void SAF15_Tripwire_GivenBoundaryLengths_WhenValidated_Then400Passes401Refused()
    {
        var ok = Valid();
        (Layout(ok)["fields"]![0] as JsonObject)!["label"] = new string('a', 400);
        Assert.True(Run(ok).Valid, Show(Run(ok)));

        var label = Valid();
        (Layout(label)["fields"]![0] as JsonObject)!["label"] = new string('a', 401);
        HasProblem(Run(label), "record_layouts[0].fields[0].label", "is longer than 400 characters");

        var statement = Valid();
        (((Content(statement)["notices"]![0] as JsonObject)!["statements"] as JsonArray)![0] as JsonObject)!["text"] = new string('b', 401);
        HasProblem(Run(statement), "notices[0].statements[0].text", "is longer than 400 characters");
    }

    [Fact] // SAF-15 design: a CFR section pattern outside a field named citation is refused on a shipped (folder) file; inside citation it is allowed (the valid fixture)
    public void SAF15_Tripwire_GivenCfrPatternOutsideCitation_WhenValidated_ThenRefused()
    {
        var cfr = Valid();
        (Layout(cfr)["fields"]![0] as JsonObject)!["label"] = "Summary per 29 CFR part 1910";
        HasProblemAt(Run(cfr), "record_layouts[0].fields[0].label");

        var section = Valid();
        (Content(section)["notification_types"]![0] as JsonObject)!["label"] = "Due under 1910.147";
        HasProblemAt(Run(section), "notification_types[0].label");

        Assert.True(Run(Valid()).Valid, "the CFR text inside notices[0].citation is allowed: " + Show(Run(Valid())));
    }

    [Fact] // SAF-15-AC3: starter true with starter_label "starter" is refused "starter_label must read: starter, review by your safety person"; the exact label validates (valid fixture)
    public void SAF15_AC3_GivenStarterLabelNotExact_WhenValidated_ThenRefusedWithExactText()
    {
        var file = Valid();
        Layout(file)["starter_label"] = "starter";
        HasProblem(Run(file), "record_layouts[0].starter_label", "starter_label must read: starter, review by your safety person");

        var missing = Valid();
        Layout(missing).Remove("starter_label");
        HasProblem(Run(missing), "record_layouts[0].starter_label", "starter_label must read: starter, review by your safety person");

        Assert.Equal("starter, review by your safety person", PackManifestValidator.StarterLabel);
        Assert.True(Run(Valid()).Valid, Show(Run(Valid())));
    }

    [Fact] // M1: the existing ruleSets key keeps its shape and validates beside the new keys
    public void Existing_GivenRuleSetsBesideNewKeys_WhenValidated_ThenAccepted()
    {
        var file = Valid();
        Content(file)["ruleSets"] = JsonNode.Parse("""
            [ { "name": "qa.intervals", "version": 1, "citation": "none stated", "effectiveFrom": "2027-01-01",
                "values": [ { "key": "inspection.max_interval", "kind": "number", "value": 12, "unit": "months", "citation": "none stated" } ] } ]
            """);
        var r = Run(file);
        Assert.True(r.Valid, Show(r));
        Assert.Contains("ruleSets", r.Keys);
    }
}
