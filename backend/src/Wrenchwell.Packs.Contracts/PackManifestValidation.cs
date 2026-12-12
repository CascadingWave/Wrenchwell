using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Packs.Contracts;

/// <summary>
/// Run 12 R1b (spec R1 sections 2.1 to 2.3; SAF-14 AC3, AC6; SAF-15 AC1 to AC3; S1, S33; F523, F546, F552): the one manifest reader's checks.
/// Every problem of the file is collected (never the first only) with its JSON path; nothing is written here. Paths of content items are
/// relative to <c>content</c> (<c>record_layouts[0].fields[2].kind</c>); the file metadata and the pack header carry their own prefix
/// (<c>content.version</c>, <c>pack.code</c>). File shape (F554): <c>{pack {code, name, version, umbrella?}, content {version, citation,
/// effectiveFrom, effectiveTo?, releasedOn, summary, ...manifest keys}}</c>; item fields are snake_case.
/// </summary>
internal static partial class PackManifestValidation
{
    public const int MaxText = 400;

    // Run 12 R6 (S33, SAF-11): list, a code of an active value of the organization's config list named by the field's "list" code
    // Run 14 R6 (spec 1.1 item 6, F1350): stamp, the certification stamp a performer-bearing record carries (prefilled, immutable)
    public static readonly string[] FieldKinds = ["text", "decimal", "integer", "date", "bool", "choice", "datetime", "user_ref", "document_ref", "asset_ref", "list", "stamp"];

    private static readonly string[] PeriodUnits = ["day", "month", "year"];
    private static readonly string[] Bases = ["regulation", "contract", "company_policy"];
    private static readonly string[] AnchorKinds = ["own_event", "later_of", "linked_record_event"];
    private static readonly string[] TextStatuses = ["placeholder", "supplied"];
    private static readonly string[] AppliesTo = ["asset", "location", "any"];
    private static readonly string[] CheckAt = ["assignment", "start", "checkout", "signing"];
    private static readonly string[] Modes = ["warn", "block"];
    private static readonly string[] RequiredAt = ["create", "certify", "close"]; // Run 13 R3 (FLT-41): "close" is checked at a closing status
    private static readonly string[] ValueKinds = ["number", "text", "bool", "date", "json"];

    /// <summary>The R1 keys whose items ship structure: each item carries a citation and may only move its effective date later.</summary>
    private static readonly string[] CitedKeys = ["notices", "flag_definitions", "record_layouts", "document_kinds", "qualification_requirements", "notification_types", "role_templates",
        "signing_statements", "signature_level_suggestions",
        "part_checks"]; // Run 15 R5 (FDA-10, spec Pack D R5 3.7): a part check item states its source citation (or "none stated")

    /// <summary>
    /// Run 15 R1 (REC-03, spec Pack D R1 3.3): the core record kinds a signature level suggestion may name besides the file's own record types.
    /// Kept equal to Wrenchwell.Modules.Work.Contracts.CoreSignedKinds (this assembly does not reference it; the Run 15 R1 tests pin both).
    /// </summary>
    public static readonly string[] CoreSignedRecordTypes = ["work_order", "work_order_step", "inspection_record"];

    private static readonly string[] SignatureLevels = ["simple", "part11"];

    /// <summary>Run 15 R1 (REC-09): the longest supplied signing statement.</summary>
    public const int SigningStatementBodyMax = 2000;

    [GeneratedRegex("^[a-z][a-z0-9_]{0,59}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    [GeneratedRegex("^[a-z][a-z0-9_.]{0,59}$", RegexOptions.CultureInvariant)]
    private static partial Regex DottedCodePattern();

    // the CFR section pattern of the structural scan (SafetyPackStructureOnlyTests): allowed only inside a property named citation
    [GeneratedRegex(@"\b\d{2}\s*CFR\b|\b1910\.\d+", RegexOptions.CultureInvariant)]
    private static partial Regex CfrPattern();

    // Run 13 R1 (FL14, F1226): the Fleet standards-text tripwire (a 396.x section number, an "appendix A" reference) outside a citation; applies to
    // every file (no pack branch); the Safety files carry neither
    [GeneratedRegex(@"\b396\.\d+|\bappendix\s+A\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex StandardsTextPattern();

    // Run 14 R1 (RR4, F3): the Parts 82 and 84 standards-text tripwire (a section number such as 84.106) outside a citation; applies to every
    // file (no pack branch). Numeric parameters are JSON numbers, never decimal text, so a value never trips it.
    [GeneratedRegex(@"\b8[24]\.\d{3}", RegexOptions.CultureInvariant)]
    private static partial Regex Part82And84Pattern();

    // Run 13b R1 (HR1, HCF-08, F1503 / RS-17): the Healthcare standards-text tripwires outside a citation, applied to every file (no pack branch):
    // a 42 CFR 482 section number (482.41 and any other) and any NFPA number (an NFPA standard is named only inside a citation; the edition a
    // licensee follows is its own record, never pack text)
    [GeneratedRegex(@"\b482\.\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Part482Pattern();

    [GeneratedRegex(@"\bNFPA\s*\d+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NfpaPattern();

    // Run 15 R5 (FDA-04-AC3, spec Pack D R5 3.2; F1613, PD24): the Part 117 standards-text tripwire outside a citation, applied to every file (no
    // pack branch), metadata included: a 117.x section number; a price ($117.50), a dotted version (1.117.2) or a longer number (2117.5) is not one
    [GeneratedRegex(@"(?<![\d.$])117\.\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Part117Pattern();

    /// <summary>Run 13 R1 (FL4, FLT-16): the closed list of snapshot sources a layout field may prefill from (attribute:&lt;code&gt; besides).</summary>
    /// Run 14 R6 (spec 2.6): the pattern entry performer.qualification: (all, supervisor, or a type key) fills a stamp field from the one stamper.
    public static readonly string[] PrefillSources = ["asset.tag", "asset.serial_number", "asset.manufacturer", "asset.model", PerformerQualificationPrefix];

    /// <summary>Run 14 R6 (spec 2.6): the prefill pattern of the certification stamp.</summary>
    public const string PerformerQualificationPrefix = "performer.qualification:";

    private static readonly string[] ContentStatuses = ["unverified", "verified"];

    public static PackManifestResult Run(string fileName, byte[] fileBytes, PackManifestSchema schema, PackSource source)
    {
        ArgumentNullException.ThrowIfNull(fileBytes);
        ArgumentNullException.ThrowIfNull(schema);
        var sha = Convert.ToHexStringLower(SHA256.HashData(fileBytes));
        var v = new Collector(fileName);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(fileBytes);
        }
        catch (JsonException e)
        {
            v.Add("file", "is not valid JSON: " + e.Message);
            return new PackManifestResult(null, null, sha, [], v.Problems);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                v.Add("file", "is not a JSON object");
                return new PackManifestResult(null, null, sha, [], v.Problems);
            }

            string? packCode = null;
            if (!root.TryGetProperty("pack", out var pack) || pack.ValueKind != JsonValueKind.Object) v.Add("pack", "is required");
            else
            {
                packCode = v.Str(pack, "code", "pack");
                if (packCode is not null && !CodePattern().IsMatch(packCode))
                {
                    v.Add("pack.code", "must be lower case letters, digits and underscores");
                    packCode = null;
                }

                v.Str(pack, "name", "pack", 200);
                v.Str(pack, "version", "pack", 40);
                if (Opt(pack, "umbrella") is { } umbrella && (!CodePattern().IsMatch(umbrella) || umbrella.Length > 40 || umbrella == packCode))
                    v.Add("pack.umbrella", "must name another pack by its lower-case code");
            }

            var keys = new List<string>();
            string? version = null;
            if (!root.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Object)
            {
                v.Add("content", "is required");
                return new PackManifestResult(packCode, null, sha, keys, v.Problems);
            }

            version = v.Str(content, "version", "content", 40);
            v.Str(content, "citation", "content", 500);
            var fileFrom = v.Date(content, "effectiveFrom", "content", required: true);
            var fileTo = v.Date(content, "effectiveTo", "content", required: false);
            if (fileFrom is { } f && fileTo is { } t && t <= f) v.Add("content.effectiveTo", "must be after effectiveFrom");
            v.Date(content, "releasedOn", "content", required: true);
            v.Str(content, "summary", "content", 2000);
            // Run 13 R1 (FL26, FLT-09 AC4): the content status; "verified" only with the gate record that closed the release gates
            var status = v.OneOf(content, "contentStatus", "content", ContentStatuses, required: false);
            if (status == "verified" && Opt(content, "gateRecord") is not { Length: > 0 }) v.Add("content.gateRecord", "is required when contentStatus is verified (the record that closed the release gates)");
            if (content.TryGetProperty("gateRecord", out _)) v.Str(content, "gateRecord", "content", 500);
            if (content.TryGetProperty("unverifiedReason", out _)) v.Str(content, "unverifiedReason", "content", 500);
            var strict = v.BoolOpt(content, "strictCitations", "content") == true;
            // Run 13 R1 (FL14, FLT-10 AC4): the starter label is pack data; a file without one keeps the Safety label (SAF-15)
            var starterLabel = PackManifestValidator.StarterLabel;
            if (content.TryGetProperty("starterLabel", out _) && v.Str(content, "starterLabel", "content", 200) is { } label) starterLabel = label;

            foreach (var p in content.EnumerateObject())
            {
                if (PackManifestKeys.Metadata.Contains(p.Name)) continue;
                keys.Add(p.Name);
                if (!schema.Keys.Contains(p.Name)) v.Add(p.Name, $"key {p.Name} is not a manifest key");
                else if (!schema.HandledKeys.Contains(p.Name)) v.Add(p.Name, $"key {p.Name} has no handler in this build");
            }

            var recordTypes = Items(v, content, "record_types");
            var typeRegulated = new Dictionary<string, bool>(StringComparer.Ordinal);
            for (var i = 0; i < recordTypes.Count; i++)
            {
                var code = RecordTypeItem(v, recordTypes[i], $"record_types[{i}]");
                if (code is not null) typeRegulated[code] = Bool(recordTypes[i], "regulated") == true;
            }

            var layouts = Items(v, content, "record_layouts");
            for (var i = 0; i < layouts.Count; i++) LayoutItem(v, layouts[i], $"record_layouts[{i}]", typeRegulated);

            var notices = Items(v, content, "notices");
            for (var i = 0; i < notices.Count; i++) NoticeItem(v, notices[i], $"notices[{i}]", packCode);

            var flags = Items(v, content, "flag_definitions");
            for (var i = 0; i < flags.Count; i++) FlagItem(v, flags[i], $"flag_definitions[{i}]");
            // Run 14 R6 (REF-62, RR23): the exclusive groups (code and label); a flag naming a group names one declared here
            var groups = Items(v, content, "flag_exclusive_groups");
            for (var i = 0; i < groups.Count; i++)
            {
                v.Code(groups[i], "code", $"flag_exclusive_groups[{i}]");
                v.Str(groups[i], "label", $"flag_exclusive_groups[{i}]", 120);
            }

            var declaredGroups = groups.Select(g => Opt(g, "code")).OfType<string>().ToHashSet(StringComparer.Ordinal);
            for (var i = 0; i < flags.Count; i++)
            {
                if (Opt(flags[i], "exclusive_group") is { } eg && !declaredGroups.Contains(eg))
                    v.Add($"flag_definitions[{i}].exclusive_group", $"{eg} is not a flag_exclusive_groups code of this file");
            }

            // Run 13b R1 (HR3, HCF-11): a class's expected_flags name flag_definitions of this file (the shape is the asset_classes handler's)
            var flagCodes = flags.Select(f => Opt(f, "code")).OfType<string>().ToHashSet(StringComparer.Ordinal);
            if (content.TryGetProperty("asset_classes", out var classItems) && classItems.ValueKind == JsonValueKind.Array)
            {
                var ci = 0;
                foreach (var c in classItems.EnumerateArray())
                {
                    if (c.ValueKind == JsonValueKind.Object && c.TryGetProperty("pack_config", out var pc) && pc.ValueKind == JsonValueKind.Object
                        && pc.TryGetProperty("expected_flags", out var ef) && ef.ValueKind == JsonValueKind.Array)
                    {
                        var fi = 0;
                        foreach (var expected in ef.EnumerateArray())
                        {
                            if (expected.ValueKind == JsonValueKind.String && !flagCodes.Contains(expected.GetString()!))
                                v.Add($"asset_classes[{ci}].pack_config.expected_flags[{fi}]", $"{expected.GetString()} is not a flag_definitions code of this file");
                            fi++;
                        }
                    }

                    ci++;
                }
            }

            var kinds = Items(v, content, "document_kinds");
            for (var i = 0; i < kinds.Count; i++) DocumentKindItem(v, kinds[i], $"document_kinds[{i}]");

            var requirements = Items(v, content, "qualification_requirements");
            for (var i = 0; i < requirements.Count; i++) RequirementItem(v, requirements[i], $"qualification_requirements[{i}]");

            var types = Items(v, content, "notification_types");
            var templates = Items(v, content, "role_templates");
            // Run 13 R5 (FLT-59-AC4): an audience role written as a code must be a role template of this file (a role name, with spaces or
            // capitals, stays a baseline or organization role name as before)
            var templateCodes = templates.Select(t => Opt(t, "code")).OfType<string>().ToHashSet(StringComparer.Ordinal);
            for (var i = 0; i < types.Count; i++) NotificationTypeItem(v, types[i], $"notification_types[{i}]", templateCodes);

            for (var i = 0; i < templates.Count; i++) RoleTemplateItem(v, templates[i], $"role_templates[{i}]");

            var ruleSets = Items(v, content, "ruleSets");
            for (var i = 0; i < ruleSets.Count; i++) RuleSetItem(v, ruleSets[i], $"ruleSets[{i}]");

            // Run 13 R2 (FL8, FL10, FL11, FL33): the pack settings, the request intake targets and the PIN flag of a slot rule
            var settings = Items(v, content, "pack_settings");
            for (var i = 0; i < settings.Count; i++) PackSettingItem(v, settings[i], $"pack_settings[{i}]");
            var intake = Items(v, content, "request_intake_targets");
            for (var i = 0; i < intake.Count; i++) IntakeTargetItem(v, intake[i], $"request_intake_targets[{i}]", typeRegulated);
            var slotRules = Items(v, content, "signature_slot_rules");
            for (var i = 0; i < slotRules.Count; i++) v.BoolOpt(slotRules[i], "allow_pin", $"signature_slot_rules[{i}]");
            // Run 15 R2 (REC-27, RC4, SA11/O1): a layout's slot_templates maps slot numbers of the type's signature_slot_rules (in this file) to role
            // template codes of this file; a malformed value, an unknown slot, an empty or unknown code list is a problem
            for (var i = 0; i < layouts.Count; i++) SlotTemplatesItem(v, layouts[i], $"record_layouts[{i}]", slotRules, templateCodes);

            // Run 15 R5 (FDA-07, FDA-10, FDA-11; spec Pack D R5 3.3, 3.7): the checklist keys attach_flags, notify_roles and notify_on_skip and the
            // part_checks items name structure of THIS file (flags, role templates, notification types); every problem at its path
            var typeCodes = types.Select(t => Opt(t, "code")).OfType<string>().ToHashSet(StringComparer.Ordinal);
            ChecklistRefs(v, Items(v, content, "checklist_templates"), flagCodes, templateCodes, typeCodes, typeRegulated.Keys.ToHashSet(StringComparer.Ordinal));
            var partChecks = Items(v, content, "part_checks");
            for (var i = 0; i < partChecks.Count; i++) PartCheckItem(v, partChecks[i], $"part_checks[{i}]", flagCodes, typeCodes);
            // Run 15 R6 (FDA-24 to FDA-28, spec Pack D R6 3.2): the calibration profile names structure of THIS file (setting, parameter set, notice type)
            CalibrationProfileItem(v, content);

            // Run 15 R1 (REC-02, REC-09; spec Pack D R1 3.3): the signing statements and the signature level suggestions (every problem listed at once)
            var statements = Items(v, content, "signing_statements");
            for (var i = 0; i < statements.Count; i++) SigningStatementItem(v, statements[i], $"signing_statements[{i}]");
            var suggestions = Items(v, content, "signature_level_suggestions");
            for (var i = 0; i < suggestions.Count; i++) LevelSuggestionItem(v, suggestions[i], $"signature_level_suggestions[{i}]", typeRegulated.Keys);

            // Run 14 R2 (RR7, RR10, F1328): the calculation parameter sets and the calculation test vectors (shapes; names by the handler)
            CalculationParameterSetItems(v, Items(v, content, "calculation_parameter_sets"));
            CalculationTestVectorItems(v, Items(v, content, "calculation_test_vectors"));
            // Run 14 R3 (REF-26, F1328): a shipped vector set states its canonical hash, fixed at load (the self-test compares the stored set to it)
            if (content.TryGetProperty(PackVectorSets.Key, out var vectorSet) && vectorSet.ValueKind == JsonValueKind.Array)
            {
                var computed = PackVectorSets.Hash(vectorSet);
                if (v.Str(content, PackVectorSets.HashKey, "content", 64) is { } stated && stated != computed)
                    v.Add("content." + PackVectorSets.HashKey, $"is not the SHA-256 of the canonical calculation_test_vectors ({computed})");
            }

            // Run 13 R1 (FL26, FLT-09 AC1): a file with strictCitations states a citation (or "none stated") on every item of every list key
            if (strict)
            {
                foreach (var p in content.EnumerateObject())
                {
                    // Run 13 R2 (FL11): an intake target names structure of the same file only (a record type and a class), no source to cite
                    if (PackManifestKeys.Metadata.Contains(p.Name) || CitedKeys.Contains(p.Name) || p.Name == "request_intake_targets" || p.Value.ValueKind != JsonValueKind.Array) continue;
                    var k = 0;
                    foreach (var item in p.Value.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Object) v.Str(item, "citation", $"{p.Name}[{k}]", 500);
                        k++;
                    }
                }
            }

            foreach (var key in CitedKeys)
            {
                var items = content.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().ToList() : [];
                for (var i = 0; i < items.Count; i++)
                {
                    if (items[i].ValueKind != JsonValueKind.Object) continue;
                    var path = $"{key}[{i}]";
                    v.Str(items[i], "citation", path, 500);
                    if (v.Date(items[i], "effective_from", path, required: key == "notices") is { } from && fileFrom is { } ff && from < ff)
                        v.Add(path + ".effective_from", $"must not be before the file's effectiveFrom ({ff:yyyy-MM-dd}); an item may only take effect later");
                }
            }

            // tripwires (spec 2.3.8: a shipped file carries structure, not text) and the exact starter label on every object
            if (root.TryGetProperty("pack", out var header)) Walk(v, header, "pack", null, source, starterLabel);
            foreach (var p in content.EnumerateObject())
            {
                var path = PackManifestKeys.Metadata.Contains(p.Name) ? "content." + p.Name : p.Name;
                Walk(v, p.Value, path, p.Name, source, starterLabel);
            }

            return new PackManifestResult(packCode, version, sha, keys, v.Problems);
        }
    }

    // ------------------------------------------------------------------------------------------- items

    private static string? RecordTypeItem(Collector v, JsonElement t, string path)
    {
        var code = v.Str(t, "code", path, 60);
        if (code is not null && !CodePattern().IsMatch(code)) v.Add(path + ".code", "must be a lower-case code of at most 60 characters");
        v.Str(t, "name", path, 200);
        v.Str(t, "module", path, 60);
        v.Str(t, "table", path, 120);
        v.Str(t, "event", path, 60);
        v.BoolOpt(t, "audit_reads", path); // Run 12 R6 (M130, SAF-65 AC3)
        if (t.TryGetProperty("status_list", out var sl))
        {
            if (sl.ValueKind != JsonValueKind.Array || sl.GetArrayLength() == 0) v.Add(path + ".status_list", "must be a non-empty list of statuses");
            else
            {
                var i = 0;
                foreach (var s in sl.EnumerateArray()) v.Code(s, "code", $"{path}.status_list[{i++}]");
            }
        }

        if (!t.TryGetProperty("retention", out var r)) return code;
        var rp = path + ".retention";
        if (r.ValueKind == JsonValueKind.String)
        {
            if (r.GetString() != "none stated") v.Add(rp, "must be an object or \"none stated\"");
            return code;
        }

        if (r.ValueKind != JsonValueKind.Object)
        {
            v.Add(rp, "must be an object or \"none stated\"");
            return code;
        }

        // Run 12 R3 (S23, spec R3 section 2): keep with no period (never due for disposal), its anchor event named and no floor stated; no policy row
        if (r.TryGetProperty("keep", out var keep) && keep.ValueKind == JsonValueKind.True)
        {
            if (r.TryGetProperty("period_value", out _) || r.TryGetProperty("floor_value", out _)) v.Add(rp + ".keep", "a kept record type states no period and no floor");
            v.Str(r, "anchor_event", rp, 200);
            v.Str(r, "citation", rp, 500);
            return code;
        }

        if (!r.TryGetProperty("period_value", out var pv)) v.Add(rp + ".period_value", "is required");
        else if (pv.ValueKind != JsonValueKind.Number || !pv.TryGetInt32(out var n) || n < 1) v.Add(rp + ".period_value", "must be a positive whole number");
        v.OneOf(r, "period_unit", rp, PeriodUnits, required: true);
        v.OneOf(r, "basis", rp, Bases, required: true);
        v.Str(r, "citation", rp, 500);
        v.OneOf(r, "anchor_kind", rp, AnchorKinds, required: false);
        v.Date(r, "effective_from", rp, required: false);
        var hasValue = r.TryGetProperty("floor_value", out var fv);
        var hasUnit = r.TryGetProperty("floor_unit", out _);
        if (hasValue != hasUnit) v.Add(rp + (hasValue ? ".floor_unit" : ".floor_value"), "is required with the other floor field");
        if (hasValue && (fv.ValueKind != JsonValueKind.Number || !fv.TryGetInt32(out var floor) || floor < 1)) v.Add(rp + ".floor_value", "must be a positive whole number");
        if (hasUnit) v.OneOf(r, "floor_unit", rp, PeriodUnits, required: true);
        // Run 12 Gate 4 (CSE-16, Developer ruling F1071): a retention period below its own floor is refused (the stamper uses the period, so a
        // version could otherwise stamp records shorter than the floor it displays)
        if (PeriodBelowFloor(r)) v.Add(rp + ".period_value", "must not be shorter than the floor stated with it (floor_value, floor_unit)");
        return code;
    }

    /// <summary>Run 12 Gate 4 (CSE-16, F1071): the stated period ends before the stated floor (both well formed; compared from one fixed day).</summary>
    public static bool PeriodBelowFloor(JsonElement r)
    {
        if (r.ValueKind != JsonValueKind.Object) return false;
        if (!r.TryGetProperty("period_value", out var pv) || !pv.TryGetInt32(out var period) || period < 1) return false;
        if (!r.TryGetProperty("floor_value", out var fv) || !fv.TryGetInt32(out var floor) || floor < 1) return false;
        if (!r.TryGetProperty("period_unit", out var pu) || pu.ValueKind != JsonValueKind.String) return false;
        if (!r.TryGetProperty("floor_unit", out var fu) || fu.ValueKind != JsonValueKind.String) return false;
        return End(period, pu.GetString()!) is { } p && End(floor, fu.GetString()!) is { } f && p < f;
    }

    private static readonly DateOnly PeriodOrigin = new(2000, 1, 31);

    private static DateOnly? End(int value, string unit) => unit switch
    {
        "day" => PeriodOrigin.AddDays(value),
        "month" => PeriodOrigin.AddMonths(value),
        "year" => PeriodOrigin.AddYears(value),
        _ => null,
    };

    private static void LayoutItem(Collector v, JsonElement l, string path, IReadOnlyDictionary<string, bool> typeRegulated)
    {
        var type = v.Str(l, "record_type_code", path, 60);
        if (type is not null && !typeRegulated.ContainsKey(type))
            v.Add(path + ".record_type_code", $"names record type {type}, which is not a record type of this file");
        if (!l.TryGetProperty("layout_version", out var lv)) v.Add(path + ".layout_version", "is required");
        else if (lv.ValueKind != JsonValueKind.Number || !lv.TryGetInt32(out var n) || n < 1) v.Add(path + ".layout_version", "must be a whole number from 1");

        var fields = Fields(v, l, path, required: true);
        if (l.TryGetProperty("entry_kinds", out var eks))
        {
            if (eks.ValueKind != JsonValueKind.Array) v.Add(path + ".entry_kinds", "must be a list");
            else
            {
                var codes = new HashSet<string>(StringComparer.Ordinal);
                var k = 0;
                foreach (var ek in eks.EnumerateArray())
                {
                    var ep = $"{path}.entry_kinds[{k++}]";
                    if (v.Code(ek, "code", ep) is { } ec && !codes.Add(ec)) v.Add(ep + ".code", $"{ec} is used twice in this layout");
                    v.Str(ek, "label", ep, MaxText);
                    var entryFields = Fields(v, ek, ep, required: true);
                    var statuses = Statuses(v, ek, ep, withTransitions: true);
                    if (Opt(ek, "unique_field") is { } uf && !entryFields.ContainsKey(uf)) v.Add(ep + ".unique_field", $"names {uf}, which is not a field of this entry kind");
                    v.BoolOpt(ek, "post_lock", ep);
                    if (statuses.Count == 0) v.Add(ep + ".statuses", "is required");
                }
            }
        }

        if (l.TryGetProperty("statuses", out _)) Statuses(v, l, path, withTransitions: false);
        if (v.BoolOpt(l, "lock_on_signing", path) == true && type is not null && typeRegulated.TryGetValue(type, out var regulated) && !regulated)
            v.Add(path + ".lock_on_signing", "is only valid when the record type is regulated");
        // Run 14 R7 (REF-70-AC2; AIF-08, DI4, PLT-58): ai_draft is a boolean; absent means false (no AI draft); true is refused on a regulated
        // record type (AI never drafts regulated content), so a closeout assistant that reads RecordLayoutAi.DraftAllowed fails closed
        if (v.BoolOpt(l, RecordLayoutAi.Key, path) == true && type is not null && (!typeRegulated.TryGetValue(type, out var aiRegulated) || aiRegulated))
            v.Add(path + "." + RecordLayoutAi.Key, "is false on a regulated record type: AI never drafts regulated content");
        // Run 14 R6 (Orchestrator R5 delta finding 5; FXR5-1, F1446): a release window check that names no open exceedance rule is refused at load,
        // besides the fail-closed refusal at sign time (a legal hard stop never decides as if no chain were open)
        if (l.TryGetProperty("sign_preconditions", out var spc) && spc.ValueKind == JsonValueKind.Array)
        {
            var k = 0;
            foreach (var item in spc.EnumerateArray())
            {
                var ip = $"{path}.sign_preconditions[{k++}]";
                if (item.ValueKind == JsonValueKind.Object && Opt(item, "kind") == "calc_clear_window"
                    && (!item.TryGetProperty("open_chain", out var oc) || oc.ValueKind != JsonValueKind.Object || Opt(oc, "record_type") is not { Length: > 0 }))
                    v.Add(ip + ".open_chain", "a calc_clear_window check names its open_chain rule (record_type of the open record), else the release could be signed over an open chain");
            }
        }

        if (l.TryGetProperty("slot_signers", out var ss))
        {
            if (ss.ValueKind != JsonValueKind.Object) v.Add(path + ".slot_signers", "must map slot numbers to field codes");
            else
            {
                foreach (var s in ss.EnumerateObject())
                {
                    var sp = $"{path}.slot_signers.{s.Name}";
                    if (!int.TryParse(s.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var slot) || slot < 1) v.Add(sp, "must be keyed by a slot number from 1");
                    var field = s.Value.ValueKind == JsonValueKind.String ? s.Value.GetString() : null;
                    if (field is null || !fields.TryGetValue(field, out var kind) || kind != "user_ref") v.Add(sp, "must name a user_ref field of this layout");
                }
            }
        }

        // Run 12 R2c (SAF-49, S18): the link kinds a record needs open before its final signature, and the meanings its signature may carry
        if (l.TryGetProperty("signing_requires_links", out var srl))
        {
            if (srl.ValueKind != JsonValueKind.Array) v.Add(path + ".signing_requires_links", "must be a list");
            else
            {
                var k = 0;
                foreach (var item in srl.EnumerateArray())
                {
                    var ip = $"{path}.signing_requires_links[{k++}]";
                    v.Code(item, "link_kind", ip);
                    v.Code(item, "code", ip);
                    v.Str(item, "message", ip, MaxText);
                }
            }
        }

        // Run 12 R3b (SAF-26, spec R3 3.3): the user_ref fields whose named person must hold a pack_records verb at the record's site
        if (l.TryGetProperty("user_ref_requires_verb", out var urv))
        {
            if (urv.ValueKind != JsonValueKind.Array) v.Add(path + ".user_ref_requires_verb", "must be a list");
            else
            {
                var k = 0;
                foreach (var item in urv.EnumerateArray())
                {
                    var ip = $"{path}.user_ref_requires_verb[{k++}]";
                    if (v.Code(item, "field", ip) is { } f && (!fields.TryGetValue(f, out var fk) || fk != "user_ref")) v.Add(ip + ".field", "must name a user_ref field of this layout");
                    v.Code(item, "verb", ip);
                    v.Code(item, "code", ip);
                    v.Str(item, "message", ip, MaxText);
                }
            }
        }

        if (l.TryGetProperty("signature_meanings", out var sm) && (sm.ValueKind != JsonValueKind.Array || sm.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String)))
            v.Add(path + ".signature_meanings", "must be a list of meaning codes");
        v.BoolOpt(l, "starter", path);
        // Run 13 R2 (FL9, F1215, FLT-26): the occurrence block (the record's occurred-at field, the late margin, the future tolerance and the reason field)
        if (l.TryGetProperty("occurrence", out var occ)) OccurrenceItem(v, occ, path + ".occurrence", fields);
        v.BoolOpt(l, "refuse_when_hold", path); // Run 13 R2 (FL12, FLT-30): a record of the layout is refused on a held asset (the layout's own rule)
        // Run 13 R2 (FLT-23): the closing status the final signature locks the record in (default locked)
        if (Opt(l, "locked_status") is { } lockedStatus && l.TryGetProperty("statuses", out var lss) && lss.ValueKind == JsonValueKind.Array
            && !lss.EnumerateArray().Any(s => s.ValueKind == JsonValueKind.Object && Opt(s, "code") == lockedStatus && Bool(s, "closing") == true))
            v.Add(path + ".locked_status", $"names {lockedStatus}, which is not a closing status of this layout");
    }

    /// <summary>Run 13 R2 (F1215): occurrence {field (a datetime field), late_margin_minutes and future_tolerance_minutes (whole minutes, 0 or more), reason_field (a text field)}.</summary>
    private static void OccurrenceItem(Collector v, JsonElement occ, string path, IReadOnlyDictionary<string, string> fields)
    {
        if (occ.ValueKind != JsonValueKind.Object)
        {
            v.Add(path, "must be an object {field, late_margin_minutes, future_tolerance_minutes, reason_field}");
            return;
        }

        if (v.Code(occ, "field", path) is { } f && (!fields.TryGetValue(f, out var fk) || fk != "datetime")) v.Add(path + ".field", "must name a datetime field of this layout");
        foreach (var name in (string[])["late_margin_minutes", "future_tolerance_minutes"])
        {
            if (!occ.TryGetProperty(name, out var m)) continue;
            if (m.ValueKind != JsonValueKind.Number || !m.TryGetInt32(out var minutes) || minutes < 0 || m.GetRawText().Contains('.', StringComparison.Ordinal))
                v.Add($"{path}.{name}", "must be a whole number of minutes, 0 or more");
        }

        if (occ.TryGetProperty("reason_field", out _) && v.Code(occ, "reason_field", path) is { } r && (!fields.TryGetValue(r, out var rk) || rk != "text"))
            v.Add(path + ".reason_field", "must name a text field of this layout");
    }

    private static readonly string[] SettingTypes = ["bool", "int", "choice", "text", "list"]; // Run 13b R2 (F1539): list, a JSON list of codes or whole numbers

    /// <summary>Run 13 R2 (FL10, FL33): a pack setting {key (dotted code), label, type bool|int|choice|text, default of that type, choices for a choice}.</summary>
    private static void PackSettingItem(Collector v, JsonElement s, string path)
    {
        if (v.Str(s, "key", path, 120) is { } key && !DottedCodePattern().IsMatch(key)) v.Add(path + ".key", "must be a lower-case dotted code");
        v.Str(s, "label", path, 200);
        v.BoolOpt(s, "protected", path);
        var type = v.OneOf(s, "type", path, SettingTypes, required: true);
        if (!s.TryGetProperty("default", out var d))
        {
            v.Add(path + ".default", "is required");
            return;
        }

        // Run 13b R2 (F1539, HR1): a null default is "no value shipped" (the licensee sets it or nothing happens); never an invented number
        if (d.ValueKind == JsonValueKind.Null) return;
        var ok = type switch
        {
            "list" => d.ValueKind == JsonValueKind.Array,
            "bool" => d.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "int" => d.ValueKind == JsonValueKind.Number && d.TryGetInt32(out _) && !d.GetRawText().Contains('.', StringComparison.Ordinal),
            "text" => d.ValueKind == JsonValueKind.String,
            "choice" => d.ValueKind == JsonValueKind.String && (!s.TryGetProperty("choices", out var ch)
                        || (ch.ValueKind == JsonValueKind.Array && ch.EnumerateArray().Any(c => c.ValueKind == JsonValueKind.String && c.GetString() == d.GetString()))),
            _ => true,
        };
        if (!ok) v.Add(path + ".default", $"must be a value of type {type}");
    }

    /// <summary>Run 15 R2 (REC-27, spec Pack D R2 3.4): record_layouts[].slot_templates {"slot_no": ["template_code", ...]}.</summary>
    private static void SlotTemplatesItem(Collector v, JsonElement layout, string path, List<JsonElement> slotRules, IReadOnlySet<string> templateCodes)
    {
        if (layout.ValueKind != JsonValueKind.Object || !layout.TryGetProperty("slot_templates", out var map) || map.ValueKind == JsonValueKind.Null) return;
        var at = path + ".slot_templates";
        if (map.ValueKind != JsonValueKind.Object)
        {
            v.Add(at, "must be an object of slot numbers to lists of role template codes");
            return;
        }

        var type = Opt(layout, "record_type_code");
        var slots = slotRules.Where(r => r.ValueKind == JsonValueKind.Object && Opt(r, "record_type") == type && r.TryGetProperty("slot_no", out var n) && n.ValueKind == JsonValueKind.Number)
            .Select(r => r.GetProperty("slot_no").GetInt32()).ToHashSet();
        foreach (var p in map.EnumerateObject())
        {
            var key = $"{at}.{p.Name}";
            if (!int.TryParse(p.Name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var slot))
            {
                v.Add(key, "must be a slot number");
                continue;
            }

            if (!slots.Contains(slot)) v.Add(key, $"slot {slot} is not a signature_slot_rules slot of {type} in this file");
            if (p.Value.ValueKind != JsonValueKind.Array || p.Value.GetArrayLength() == 0)
            {
                v.Add(key, "must be a non-empty list of role template codes");
                continue;
            }

            var k = 0;
            foreach (var c in p.Value.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.String || !templateCodes.Contains(c.GetString()!)) v.Add($"{key}[{k}]", "is not a role_templates code of this file");
                k++;
            }
        }
    }

    // ------------------------------------------------------------------------------------------- Run 14 R2 calculation content

    [GeneratedRegex(@"^[a-z][a-z0-9_]*(\.[a-z0-9_]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex CalcCodePattern();

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\.[a-z][a-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex VerbPattern();

    private static readonly string[] VectorStatuses = ["draft", "reviewed"];

    /// <summary>
    /// Run 14 R2 (RR7, spec R2 2.7; F1327, F1329): items {code, calculation, calculation_version, parameters{name: text}, extends?, base_only?,
    /// citation, effective_from, effective_to?, approver_verb?}. A code is unique in the file; extends names another item of the file (no cycle);
    /// a materialized (non base-only) item names one calculation and version and its effective dates; every parameter value is text (D3). The
    /// calculation names are checked by the Calculations handler of the key and the descriptor conformance at materialization (this assembly
    /// cannot reference the Calculations module).
    /// </summary>
    private static void CalculationParameterSetItems(Collector v, List<JsonElement> items)
    {
        var codes = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            if (Opt(items[i], "code") is { } c && !codes.TryAdd(c, i)) v.Add($"calculation_parameter_sets[{i}].code", $"{c} is used twice in this file");
        }

        for (var i = 0; i < items.Count; i++)
        {
            var s = items[i];
            var path = $"calculation_parameter_sets[{i}]";
            var code = v.Str(s, "code", path, 120);
            if (code is not null && !CalcCodePattern().IsMatch(code)) v.Add(path + ".code", "must be a lower-case dotted code (letters, digits, underscores, dots)");
            v.Str(s, "citation", path, 500);
            var baseOnly = v.BoolOpt(s, "base_only", path) == true;
            if (!baseOnly || s.TryGetProperty("calculation", out _)) v.Code(s, "calculation", path);
            if (!baseOnly || s.TryGetProperty("calculation_version", out _))
            {
                if (!s.TryGetProperty("calculation_version", out var cv) || cv.ValueKind != JsonValueKind.Number || !cv.TryGetInt32(out var n) || n < 1)
                    v.Add(path + ".calculation_version", "must be a whole number from 1");
            }

            var from = v.Date(s, "effective_from", path, required: !baseOnly);
            if (v.Date(s, "effective_to", path, required: false) is { } to && from is { } f && to <= f) v.Add(path + ".effective_to", "must be after effective_from");
            StringMap(v, s, "parameters", path, required: false);
            if (s.TryGetProperty("approver_verb", out var av) && !(av.ValueKind == JsonValueKind.String && VerbPattern().IsMatch(av.GetString()!)))
                v.Add(path + ".approver_verb", "must be an area.verb code");
            if (!s.TryGetProperty("extends", out var ext)) continue;
            var parent = ext.ValueKind == JsonValueKind.String ? ext.GetString() : null;
            if (parent is null || !codes.ContainsKey(parent) || parent == code)
            {
                v.Add(path + ".extends", "must name another item of this file");
                continue;
            }

            // no cycle: the chain of parents ends
            var seen = new HashSet<string>(StringComparer.Ordinal) { code ?? string.Empty };
            for (var p = parent; p is not null && codes.TryGetValue(p, out var at); p = Opt(items[at], "extends"))
            {
                if (seen.Add(p)) continue;
                v.Add(path + ".extends", "makes a cycle of extends");
                break;
            }
        }
    }

    /// <summary>
    /// Run 14 R2 (RR10, F1328): items {code, calculation, version, status draft|reviewed, citation, inputs{}, parameters{}, priors[{occurredAt,
    /// inputs{}, results{}}], expected{}}; every value is text; an expected value of null means the key is absent; expected names at least one key.
    /// </summary>
    private static void CalculationTestVectorItems(Collector v, List<JsonElement> items)
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            var t = items[i];
            var path = $"calculation_test_vectors[{i}]";
            if (v.Str(t, "code", path, 120) is { } code)
            {
                if (!CalcCodePattern().IsMatch(code)) v.Add(path + ".code", "must be a lower-case dotted code (letters, digits, underscores, dots)");
                else if (!codes.Add(code)) v.Add(path + ".code", $"{code} is used twice in this file");
            }

            v.Code(t, "calculation", path);
            if (!t.TryGetProperty("version", out var ver) || ver.ValueKind != JsonValueKind.Number || !ver.TryGetInt32(out var n) || n < 1) v.Add(path + ".version", "must be a whole number from 1");
            v.OneOf(t, "status", path, VectorStatuses, required: true);
            v.Str(t, "citation", path, 500);
            StringMap(v, t, "inputs", path, required: true);
            StringMap(v, t, "parameters", path, required: true);
            if (t.TryGetProperty("priors", out var priors))
            {
                if (priors.ValueKind != JsonValueKind.Array) v.Add(path + ".priors", "must be a list");
                else
                {
                    var k = 0;
                    foreach (var p in priors.EnumerateArray())
                    {
                        var pp = $"{path}.priors[{k++}]";
                        if (p.ValueKind != JsonValueKind.Object)
                        {
                            v.Add(pp, "must be an object");
                            continue;
                        }

                        if (v.Str(p, "occurredAt", pp, 40) is { } at && !DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                            v.Add(pp + ".occurredAt", "must be a date and time with its offset");
                        StringMap(v, p, "inputs", pp, required: true);
                        StringMap(v, p, "results", pp, required: false);
                    }
                }
            }

            if (!t.TryGetProperty("expected", out var e) || e.ValueKind != JsonValueKind.Object || !e.EnumerateObject().Any())
            {
                v.Add(path + ".expected", "must name at least one expected result");
                continue;
            }

            foreach (var x in e.EnumerateObject())
            {
                if (x.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) v.Add($"{path}.expected.{x.Name}", "must be text, or null for an absent key");
            }
        }
    }

    /// <summary>An object whose every value is text (D3: decimals travel as strings).</summary>
    private static void StringMap(Collector v, JsonElement owner, string name, string path, bool required)
    {
        if (!owner.TryGetProperty(name, out var m))
        {
            if (required) v.Add($"{path}.{name}", "is required");
            return;
        }

        if (m.ValueKind != JsonValueKind.Object)
        {
            v.Add($"{path}.{name}", "must be an object of text values");
            return;
        }

        foreach (var p in m.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.String) v.Add($"{path}.{name}.{p.Name}", "must be text (decimals travel as strings)");
        }
    }

    /// <summary>Run 13 R2 (FL11): a request intake target {code, record_type (a record type of this file when it declares any)}.</summary>
    private static void IntakeTargetItem(Collector v, JsonElement t, string path, IReadOnlyDictionary<string, bool> typeRegulated)
    {
        v.Code(t, "code", path);
        if (v.Code(t, "record_type", path) is { } rt && typeRegulated.Count > 0 && !typeRegulated.ContainsKey(rt))
            v.Add(path + ".record_type", $"names record type {rt}, which is not a record type of this file");
    }

    /// <summary>The fields of a layout or an entry kind: code to kind (problems for duplicates, kinds, choices, scales, required_at).</summary>
    private static Dictionary<string, string> Fields(Collector v, JsonElement owner, string path, bool required)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!owner.TryGetProperty("fields", out var fs))
        {
            if (required) v.Add(path + ".fields", "is required");
            return result;
        }

        if (fs.ValueKind != JsonValueKind.Array)
        {
            v.Add(path + ".fields", "must be a list");
            return result;
        }

        var i = 0;
        foreach (var f in fs.EnumerateArray())
        {
            var fp = $"{path}.fields[{i++}]";
            if (f.ValueKind != JsonValueKind.Object)
            {
                v.Add(fp, "must be an object");
                continue;
            }

            var code = v.Code(f, "code", fp);
            v.Str(f, "label", fp, int.MaxValue);
            var kind = Opt(f, "kind");
            if (kind is null) v.Add(fp + ".kind", "is required");
            else if (!FieldKinds.Contains(kind)) v.Add(fp + ".kind", $"{kind} is not a field kind");
            if (code is not null && !result.TryAdd(code, kind ?? string.Empty)) v.Add(fp + ".code", $"{code} is used twice in this layout");
            if (kind == "choice" && !(f.TryGetProperty("choices", out var ch) && ch.ValueKind == JsonValueKind.Array && ch.GetArrayLength() > 0
                                      && ch.EnumerateArray().All(c => c.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(c.GetString()))))
                v.Add(fp + ".choices", "a choice field needs a non-empty list of choices");
            // Run 12 R6 (S33): a list field names the config list it takes its codes from (a lower-case list code)
            if (kind == "list") v.Code(f, "list", fp);
            v.BoolOpt(f, "detail_only", fp); // Run 12 R6 (SAF-65): a free text kept out of lists, notifications and general exports
            if (kind == "decimal" && !(f.TryGetProperty("scale", out var sc) && sc.ValueKind == JsonValueKind.Number && sc.TryGetInt32(out var scale) && scale >= 0))
                v.Add(fp + ".scale", "is required for a decimal field (D3)");
            if (f.TryGetProperty("max_length", out var ml) && (ml.ValueKind != JsonValueKind.Number || !ml.TryGetInt32(out var max) || max < 1))
                v.Add(fp + ".max_length", "must be a positive whole number");
            v.OneOf(f, "required_at", fp, RequiredAt, required: false);
            v.BoolOpt(f, "required", fp);
            // Run 13 R1 (FL4, FLT-16 AC3): a snapshot field copies from a closed list of sources
            if (Opt(f, "prefill_from") is { } pre && !(PrefillSources.Contains(pre) || (pre.StartsWith("attribute:", StringComparison.Ordinal) && CodePattern().IsMatch(pre["attribute:".Length..]))
                                                         || (pre.StartsWith(PerformerQualificationPrefix, StringComparison.Ordinal) && CodePattern().IsMatch(pre[PerformerQualificationPrefix.Length..]))))
                v.Add(fp + ".prefill_from", $"source {pre} is not allowed");
            // Run 13 R1 (FL2, FLT-15 AC4): a reading field names the class meter it writes to
            if (f.TryGetProperty("meter_code", out _)) v.Code(f, "meter_code", fp);
            v.BoolOpt(f, "immutable", fp); // Run 13 (FL31): a field never changed after create (corrected by addendum only)
            v.BoolOpt(f, "no_addendum", fp); // Run 13 R5 (FLT-58-AC4, SA-56): a field never corrected by addendum either (refused addendum_field_locked)
        }

        return result;
    }

    /// <summary>The statuses of a layout or an entry kind; transitions (entry kinds) may only name statuses of the same list.</summary>
    private static List<string> Statuses(Collector v, JsonElement owner, string path, bool withTransitions)
    {
        var codes = new List<string>();
        if (!owner.TryGetProperty("statuses", out var ss)) return codes;
        if (ss.ValueKind != JsonValueKind.Array)
        {
            v.Add(path + ".statuses", "must be a list");
            return codes;
        }

        var list = ss.EnumerateArray().ToList();
        foreach (var s in list) if (s.ValueKind == JsonValueKind.Object && Opt(s, "code") is { } c) codes.Add(c);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < list.Count; i++)
        {
            var sp = $"{path}.statuses[{i}]";
            if (v.Code(list[i], "code", sp) is { } c && !seen.Add(c)) v.Add(sp + ".code", $"{c} is used twice");
            v.BoolOpt(list[i], "closing", sp);
            if (list[i].TryGetProperty("requires_verb", out var rv) && rv.ValueKind != JsonValueKind.Null && !(rv.ValueKind == JsonValueKind.String && rv.GetString() == "approve"))
                v.Add(sp + ".requires_verb", "must be approve or null");
            if (!withTransitions || !list[i].TryGetProperty("transitions", out var tr)) continue;
            if (tr.ValueKind != JsonValueKind.Array)
            {
                v.Add(sp + ".transitions", "must be a list of status codes");
                continue;
            }

            foreach (var to in tr.EnumerateArray())
            {
                var code = to.ValueKind == JsonValueKind.String ? to.GetString() : null;
                if (code is null || !codes.Contains(code)) v.Add(sp + ".transitions", $"names status {code}, which is not a status of this entry kind");
            }
        }

        return codes;
    }

    private static void NoticeItem(Collector v, JsonElement n, string path, string? packCode)
    {
        // Run 15 R1 (REC-01, spec Pack D R1 3.3): a notice code may be dotted (regulated_records.scope)
        if (v.Str(n, "code", path, 60) is { } noticeCode && !DottedCodePattern().IsMatch(noticeCode))
            v.Add(path + ".code", "must be a lower-case code (letters, digits, underscores, dots)");
        var family = v.Str(n, "family_pack_code", path, 60);
        if (family is not null && packCode is not null && family != packCode) v.Add(path + ".family_pack_code", $"must name this file's pack ({packCode})");
        if (!n.TryGetProperty("version", out var ver)) v.Add(path + ".version", "is required");
        else if (ver.ValueKind != JsonValueKind.Number || !ver.TryGetInt32(out var nv) || nv < 1) v.Add(path + ".version", "must be a whole number from 1");
        v.OneOf(n, "text_status", path, TextStatuses, required: true);
        if (n.TryGetProperty("body", out var body) && body.ValueKind != JsonValueKind.String) v.Add(path + ".body", "must be text");
        if (!n.TryGetProperty("statements", out var st)) return;
        if (st.ValueKind != JsonValueKind.Array)
        {
            v.Add(path + ".statements", "must be a list");
            return;
        }

        var i = 0;
        foreach (var s in st.EnumerateArray())
        {
            var sp = $"{path}.statements[{i++}]";
            v.Code(s, "code", sp);
            v.Str(s, "text", sp, int.MaxValue);
            if (!s.TryGetProperty("counsel_to_confirm", out var c)) v.Add(sp + ".counsel_to_confirm", "is required");
            else if (c.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) v.Add(sp + ".counsel_to_confirm", "must be true or false");
            // Run 14 R1 (F1306): optional statement group from a closed list
            if (s.TryGetProperty("group", out var g) && !(g.ValueKind == JsonValueKind.String && NoticeStatementGroups.Contains(g.GetString()!)))
                v.Add(sp + ".group", "must be one of: " + string.Join(", ", NoticeStatementGroups));
        }

        // Run 14 R1 (F1306): optional item-level list of the behaviours the switch turns on (shown, not confirmed one by one)
        if (n.TryGetProperty("turns_on", out var to))
        {
            if (to.ValueKind != JsonValueKind.Array) v.Add(path + ".turns_on", "must be a list");
            else
            {
                var j = 0;
                foreach (var t in to.EnumerateArray())
                {
                    var tp = $"{path}.turns_on[{j++}]";
                    v.Code(t, "code", tp);
                    v.Str(t, "label", tp, 200);
                }
            }
        }
    }

    /// <summary>Run 14 R1 (F1306): the closed list of notice statement groups. Run 15 R1 (REC-04): switch_off, the statements shown before a switch-off.</summary>
    internal static readonly string[] NoticeStatementGroups = ["statement", "not_read", "switch_off"];

    /// <summary>Run 15 R1 (REC-09): {code, version int &gt;= 1, effective_from, citation, text_status placeholder|supplied, body (required when supplied)}.</summary>
    private static void SigningStatementItem(Collector v, JsonElement n, string path)
    {
        v.Code(n, "code", path);
        if (!n.TryGetProperty("version", out var ver)) v.Add(path + ".version", "is required");
        else if (ver.ValueKind != JsonValueKind.Number || !ver.TryGetInt32(out var nv) || nv < 1) v.Add(path + ".version", "must be a whole number from 1");
        v.Date(n, "effective_from", path, required: true);
        var status = v.OneOf(n, "text_status", path, TextStatuses, required: true);
        if (n.TryGetProperty("body", out var body))
        {
            if (body.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(body.GetString())) v.Add(path + ".body", "must be text");
            else if (body.GetString()!.Length > SigningStatementBodyMax) v.Add(path + ".body", $"must be at most {SigningStatementBodyMax} characters");
        }
        else if (status == "supplied") v.Add(path + ".body", "is required when text_status is supplied");
    }

    /// <summary>Run 15 R1 (REC-03): {record_type (a core signed kind or a record type of this file), level simple|part11, citation}; advice only.</summary>
    private static void LevelSuggestionItem(Collector v, JsonElement n, string path, IEnumerable<string> ownTypes)
    {
        var type = v.Str(n, "record_type", path, 60);
        if (type is not null && !CoreSignedRecordTypes.Contains(type, StringComparer.Ordinal) && !ownTypes.Contains(type, StringComparer.Ordinal))
            v.Add(path + ".record_type", $"{type} is not a core signed record kind ({string.Join(", ", CoreSignedRecordTypes)}) or a record type of this file");
        v.OneOf(n, "level", path, SignatureLevels, required: true);
    }

    private static void FlagItem(Collector v, JsonElement f, string path)
    {
        var code = v.Str(f, "code", path, 60);
        if (code is not null && !DottedCodePattern().IsMatch(code)) v.Add(path + ".code", "must be a lower-case code (letters, digits, underscores, dots)");
        v.Str(f, "label", path, 120);
        v.OneOf(f, "applies_to", path, AppliesTo, required: true);
        v.BoolOpt(f, "protected", path);
        if (Opt(f, "family") is { } family && (!CodePattern().IsMatch(family) || family.Length > 40)) v.Add(path + ".family", "must be a lower-case pack code");
        // Run 14 R6 (REF-62, RR23): at most one flag of an exclusive group per asset (the existing "family" key keeps its pack meaning)
        if (Opt(f, "exclusive_group") is { } group && (!CodePattern().IsMatch(group) || group.Length > 60)) v.Add(path + ".exclusive_group", "must be a lower-case code");
    }

    private static void DocumentKindItem(Collector v, JsonElement k, string path)
    {
        v.Code(k, "code", path);
        v.Str(k, "label", path, 120);
        foreach (var b in new[] { "controlled", "approval_required", "regulated" }) v.BoolReq(k, b, path);
        v.Str(k, "signature_meaning", path, 60);
        if (k.TryGetProperty("retraining", out var r))
        {
            if (r.ValueKind != JsonValueKind.Object) v.Add(path + ".retraining", "must be an object");
            else
            {
                v.Str(r, "task_title", path + ".retraining", 200);
                if (!r.TryGetProperty("due_days", out var d) || d.ValueKind != JsonValueKind.Number || !d.TryGetInt32(out var days) || days < 1)
                    v.Add(path + ".retraining.due_days", "must be a positive whole number");
            }
        }
    }

    private static void RequirementItem(Collector v, JsonElement q, string path)
    {
        v.Code(q, "code", path);
        if (!q.TryGetProperty("qualification_type", out var qt) || qt.ValueKind != JsonValueKind.Object) v.Add(path + ".qualification_type", "is required");
        else
        {
            v.Code(qt, "code", path + ".qualification_type");
            v.Str(qt, "name", path + ".qualification_type", 120);
        }

        v.Code(q, "subject_kind", path);
        // Run 14 R6 (spec 8, M250): an any-of group code; the person-only flag and the stamp role of the type
        if (Opt(q, "any_of_group") is { } group && !System.Text.RegularExpressions.Regex.IsMatch(group, "^[a-z][a-z0-9_.]{0,99}$")) v.Add(path + ".any_of_group", "must be a lower-case code (letters, digits, underscores, dots)");
        if (q.TryGetProperty("qualification_type", out var qt6) && qt6.ValueKind == JsonValueKind.Object)
        {
            v.BoolOpt(qt6, "person_only", path + ".qualification_type");
            if (Opt(qt6, "stamp_role") is { } role && role != "apprentice") v.Add(path + ".qualification_type.stamp_role", "is apprentice or absent");
        }

        var mode = v.OneOf(q, "mode", path, Modes, required: false) ?? "warn";
        var checkAt = new List<string>();
        if (q.TryGetProperty("check_at", out var ca))
        {
            if (ca.ValueKind != JsonValueKind.Array || ca.GetArrayLength() is < 1 or > 4) v.Add(path + ".check_at", "must list one to four of assignment, start, checkout, signing");
            else
            {
                foreach (var c in ca.EnumerateArray())
                {
                    var s = c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                    if (s is null || !CheckAt.Contains(s)) v.Add(path + ".check_at", $"{s} is not assignment, start, checkout or signing");
                    else checkAt.Add(s);
                }
            }
        }
        else checkAt.Add("assignment");

        // F505 / S9 / D6: a Safety requirement warns; block only at the signing of a regulated slot (S12 inspector independence)
        if (mode == "block" && (checkAt.Count == 0 || checkAt.Any(c => c != "signing")))
            v.Add(path + ".mode", "block is allowed only for check_at signing on a regulated slot; every other requirement warns (F505)");
    }

    private static void NotificationTypeItem(Collector v, JsonElement t, string path, IReadOnlySet<string> templateCodes)
    {
        var code = v.Code(t, "code", path);
        v.Str(t, "label", path, 120);
        if (v.Str(t, "audience_role", path, 60) is { } audience)
        {
            foreach (var name in audience.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (CodePattern().IsMatch(name) && !templateCodes.Contains(name))
                    v.Add(path + ".audience_role", $"{code}: audience role {name} is not a role template of this file");
            }
        }

        v.Code(t, "template_key", path);
    }

    private static void RoleTemplateItem(Collector v, JsonElement t, string path)
    {
        v.Code(t, "code", path);
        v.Str(t, "label", path, 120);
        v.Str(t, "family", path, 40);
        v.BoolReq(t, "per_site", path);
        v.BoolOpt(t, "site_pack_required", path); // Run 13 R1 (F1248): instantiable only at a site where the pack is on
        // Run 15 R5 (F1610, spec Pack D R5 3.1): a template that only names who is noticed (audience_only true) grants nothing: an empty list
        if (v.BoolOpt(t, "audience_only", path) == true && t.TryGetProperty("grants", out var none) && none.ValueKind == JsonValueKind.Array && none.GetArrayLength() == 0) return;
        if (!t.TryGetProperty("grants", out var g) || g.ValueKind != JsonValueKind.Array || g.GetArrayLength() == 0)
        {
            v.Add(path + ".grants", "must list at least one {area, verb}");
            return;
        }

        var i = 0;
        foreach (var grant in g.EnumerateArray())
        {
            var gp = $"{path}.grants[{i++}]";
            v.Code(grant, "area", gp);
            v.Code(grant, "verb", gp);
        }
    }

    private static void RuleSetItem(Collector v, JsonElement s, string path)
    {
        v.Str(s, "name", path, 200);
        if (!s.TryGetProperty("version", out var ver) || ver.ValueKind != JsonValueKind.Number || !ver.TryGetInt32(out _)) v.Add(path + ".version", "is required");
        v.Str(s, "citation", path, 500);
        v.Date(s, "effectiveFrom", path, required: true);
        v.Date(s, "effectiveTo", path, required: false);
        if (!s.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array)
        {
            v.Add(path + ".values", "is required");
            return;
        }

        var i = 0;
        foreach (var value in values.EnumerateArray())
        {
            var vp = $"{path}.values[{i++}]";
            v.Str(value, "key", vp, 200);
            v.OneOf(value, "kind", vp, ValueKinds, required: true);
            if (!value.TryGetProperty("value", out _)) v.Add(vp + ".value", "is required");
            v.Str(value, "citation", vp, 500);
        }
    }

    // ------------------------------------------------------------------------------------------- Run 15 R5 (checklist keys, part checks)

    /// <summary>The part attributes a part check may test (Run 9 R6 RS-19: the one attribute of the part master).</summary>
    public static readonly string[] PartCheckAttributes = ["food_grade"];

    private static readonly string[] PartCheckTargets = ["asset", "storeroom"];
    private static readonly string[] PartCheckEvents = ["issue", "receipt"];

    /// <summary>
    /// Run 15 R5 (spec Pack D R5 3.3; F1625): attach_flags names flag_definitions of this file; a step's notify_roles names role templates of this
    /// file; a step's notify_on_skip is true, false or the notification type (of this file) the skip notice is sent as.
    /// </summary>
    /// <summary>Run 15 R7 (FDA-41, spec Pack D R7 3.6): the most record types a step offers on a failure.</summary>
    public const int OnFailRecordTypesMax = 3;

    private static void ChecklistRefs(Collector v, List<JsonElement> templates, IReadOnlySet<string> flags, IReadOnlySet<string> roles, IReadOnlySet<string> types,
        IReadOnlySet<string> recordTypes)
    {
        for (var i = 0; i < templates.Count; i++)
        {
            var at = $"checklist_templates[{i}]";
            if (templates[i].TryGetProperty("attach_flags", out var af))
            {
                if (af.ValueKind != JsonValueKind.Array) v.Add(at + ".attach_flags", "must be a list of flag codes of this file");
                else
                {
                    var k = 0;
                    foreach (var f in af.EnumerateArray())
                    {
                        if (f.ValueKind != JsonValueKind.String || !flags.Contains(f.GetString()!))
                            v.Add($"{at}.attach_flags[{k}]", $"{(f.ValueKind == JsonValueKind.String ? f.GetString() : "the value")} is not a flag_definitions code of this file");
                        k++;
                    }
                }
            }

            if (!templates[i].TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array) continue;
            var s = 0;
            foreach (var step in steps.EnumerateArray())
            {
                var sp = $"{at}.steps[{s++}]";
                if (step.ValueKind != JsonValueKind.Object) continue;
                if (step.TryGetProperty("notify_roles", out var nr))
                {
                    if (nr.ValueKind != JsonValueKind.Array) v.Add(sp + ".notify_roles", "must be a list of role template codes of this file");
                    else
                    {
                        var k = 0;
                        foreach (var r in nr.EnumerateArray())
                        {
                            if (r.ValueKind != JsonValueKind.String || !roles.Contains(r.GetString()!))
                                v.Add($"{sp}.notify_roles[{k}]", $"{(r.ValueKind == JsonValueKind.String ? r.GetString() : "the value")} is not a role template of this file");
                            k++;
                        }
                    }
                }

                // Run 15 R7 (FDA-41, spec 3.6): on_fail_record_types lists 1 to 3 record types of this file a failed or skipped step offers (confirm only)
                if (step.TryGetProperty("on_fail_record_types", out var ofr)
                    && (ofr.ValueKind != JsonValueKind.Array || ofr.GetArrayLength() is < 1 or > OnFailRecordTypesMax
                        || ofr.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || !recordTypes.Contains(x.GetString()!))))
                    v.Add(sp + ".on_fail_record_types", $"lists 1 to {OnFailRecordTypesMax} record_types codes of this file");
                if (step.TryGetProperty("notify_on_skip", out var ns) && ns.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                    && !(ns.ValueKind == JsonValueKind.String && types.Contains(ns.GetString()!)))
                    v.Add(sp + ".notify_on_skip", "is true, false or a notification_types code of this file (the skip notice type)");
            }

            // Run 15 R6 (FDA-13, spec Pack D R6 3.7): release_gate marks a clean-and-release prompt list (a validated boolean, read by IReleasePendingReader)
            if (templates[i].TryGetProperty("release_gate", out var rg) && rg.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                v.Add(at + ".release_gate", "is true or false");
        }
    }

    /// <summary>Run 15 R6 (spec Pack D R6 3.2): the closed list of the field names a calibration profile may require.</summary>
    public static readonly string[] CalibrationRequiredFields = ["occurred_at", "procedure", "reference_standard", "adjustment_choice", "as_left", "environment"];

    /// <summary>Run 15 R6 (spec Pack D R6 3.2): the calibration record kinds and tolerance modes a calibration profile may name.</summary>
    public static readonly string[] CalibrationKinds = ["calibration", "accuracy_check"];

    public static readonly string[] CalibrationToleranceModes = ["absolute", "percent_of_reading", "percent_of_span"];

    /// <summary>
    /// Run 15 R6 (FDA-24 to FDA-28, spec Pack D R6 3.2): the calibration_profile object {code, label, citation, kinds, required_fields {kind: [names of
    /// the closed list]}, environment_required_setting? (a pack_settings key of this file), tolerance_modes, tolerance_parameter_set (a
    /// calculation_parameter_sets code of this file), out_of_tolerance {set_out_of_service, notice_type (a notification_types code of this file)},
    /// return_requires_pass}. No number, tolerance or interval is part of it.
    /// </summary>
    private static void CalibrationProfileItem(Collector v, JsonElement content)
    {
        if (!content.TryGetProperty("calibration_profile", out var p)) return;
        const string path = "calibration_profile";
        if (p.ValueKind != JsonValueKind.Object)
        {
            v.Add(path, "must be an object");
            return;
        }

        if (v.Str(p, "code", path, 120) is { } code && !DottedCodePattern().IsMatch(code)) v.Add(path + ".code", "must be a lower-case dotted code");
        v.Str(p, "label", path, 200);
        v.Str(p, "citation", path, 500);
        List<string> Codes(JsonElement owner, string name, string at, string[] allowed)
        {
            var list = new List<string>();
            if (!owner.TryGetProperty(name, out var a) || a.ValueKind != JsonValueKind.Array)
            {
                v.Add($"{at}.{name}", "must be a list");
                return list;
            }

            var k = 0;
            foreach (var x in a.EnumerateArray())
            {
                if (x.ValueKind != JsonValueKind.String || !allowed.Contains(x.GetString()!)) v.Add($"{at}.{name}[{k}]", "must be one of: " + string.Join(", ", allowed));
                else list.Add(x.GetString()!);
                k++;
            }

            return list;
        }

        var kinds = Codes(p, "kinds", path, CalibrationKinds);
        if (kinds.Count == 0) v.Add(path + ".kinds", "must name at least one record kind");
        Codes(p, "tolerance_modes", path, CalibrationToleranceModes);
        if (p.TryGetProperty("required_fields", out var rf))
        {
            if (rf.ValueKind != JsonValueKind.Object) v.Add(path + ".required_fields", "must map record kinds to field names");
            else
            {
                foreach (var kv in rf.EnumerateObject())
                {
                    if (!kinds.Contains(kv.Name)) v.Add($"{path}.required_fields.{kv.Name}", "is not a kind of this profile");
                    Codes(rf, kv.Name, path + ".required_fields", CalibrationRequiredFields);
                }
            }
        }

        string[] Keys(string key, string idKey) => content.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
            ? [.. a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => Opt(x, idKey)).OfType<string>()]
            : [];
        if (Opt(p, "environment_required_setting") is { } setting && !Keys("pack_settings", "key").Contains(setting))
            v.Add(path + ".environment_required_setting", $"{setting} is not a pack_settings key of this file");
        if (v.Str(p, "tolerance_parameter_set", path, 120) is { } set && !Keys("calculation_parameter_sets", "code").Contains(set))
            v.Add(path + ".tolerance_parameter_set", $"{set} is not a calculation_parameter_sets code of this file");
        if (!p.TryGetProperty("out_of_tolerance", out var oot) || oot.ValueKind != JsonValueKind.Object) v.Add(path + ".out_of_tolerance", "is required");
        else
        {
            v.BoolReq(oot, "set_out_of_service", path + ".out_of_tolerance");
            if (v.Str(oot, "notice_type", path + ".out_of_tolerance", 60) is { } notice && !Keys("notification_types", "code").Contains(notice))
                v.Add(path + ".out_of_tolerance.notice_type", $"{notice} is not a notification_types code of this file");
        }

        v.BoolReq(p, "return_requires_pass", path);
    }

    /// <summary>
    /// Run 15 R5 (FDA-10, spec Pack D R5 3.7): {code (dotted, 1 to 120), part_attribute, required_value, target_flag (a flag of this file),
    /// applies_to asset|storeroom, on_events [issue|receipt], message (1 to 500), notice_type? (a notification type of this file), citation}.
    /// </summary>
    private static void PartCheckItem(Collector v, JsonElement c, string path, IReadOnlySet<string> flags, IReadOnlySet<string> types)
    {
        if (v.Str(c, "code", path, 120) is { } code && !Regex.IsMatch(code, "^[a-z][a-z0-9_.]{0,119}$", RegexOptions.CultureInvariant))
            v.Add(path + ".code", "must be a lower-case code (letters, digits, underscores, dots)");
        if (v.Str(c, "part_attribute", path, 60) is { } attribute && !PartCheckAttributes.Contains(attribute))
            v.Add(path + ".part_attribute", "must be one of: " + string.Join(", ", PartCheckAttributes));
        v.BoolReq(c, "required_value", path);
        if (v.Str(c, "target_flag", path, 60) is { } flag && !flags.Contains(flag)) v.Add(path + ".target_flag", $"{flag} is not a flag_definitions code of this file");
        v.OneOf(c, "applies_to", path, PartCheckTargets, required: true);
        if (!c.TryGetProperty("on_events", out var ev) || ev.ValueKind != JsonValueKind.Array || ev.GetArrayLength() == 0
            || ev.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String || !PartCheckEvents.Contains(e.GetString())))
            v.Add(path + ".on_events", "must list issue, receipt or both");
        v.Str(c, "message", path, 500);
        if (Opt(c, "notice_type") is { } notice && !types.Contains(notice)) v.Add(path + ".notice_type", $"{notice} is not a notification_types code of this file");
    }

    // ------------------------------------------------------------------------------------------- tripwires

    private static void Walk(Collector v, JsonElement e, string path, string? property, PackSource source, string starterLabel)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                if (e.TryGetProperty("starter", out var st) && st.ValueKind == JsonValueKind.True
                    && !(e.TryGetProperty("starter_label", out var sl) && sl.ValueKind == JsonValueKind.String && sl.GetString() == starterLabel))
                    v.Add(path + ".starter_label", starterLabel == PackManifestValidator.StarterLabel
                        ? "starter_label must read: " + starterLabel // the Safety wording kept (SAF-15-AC3)
                        : $"starter label must read \"{starterLabel}\""); // Run 13 R1 (FLT-10 AC4): a file with its own label
                foreach (var p in e.EnumerateObject()) Walk(v, p.Value, $"{path}.{p.Name}", p.Name, source, starterLabel);
                break;
            case JsonValueKind.Array:
                var i = 0;
                foreach (var item in e.EnumerateArray()) Walk(v, item, $"{path}[{i++}]", property, source, starterLabel);
                break;
            case JsonValueKind.String when source == PackSource.Folder:
                var s = e.GetString()!;
                if (s.Length > MaxText) v.Add(path, $"is longer than {MaxText} characters (a pack ships structure, not text)");
                if (property != "citation" && CfrPattern().IsMatch(s)) v.Add(path, "carries a CFR section pattern outside a citation (a pack ships structure, not standards text)");
                if (property != "citation" && StandardsTextPattern().IsMatch(s)) v.Add(path, "carries a standards section or appendix reference outside a citation (a pack ships structure, not standards text)");
                if (property != "citation" && Part82And84Pattern().IsMatch(s)) v.Add(path, "carries a Part 82 or 84 section reference outside a citation (a pack ships structure, not standards text)");
                if (property != "citation" && Part482Pattern().IsMatch(s)) v.Add(path, "carries a Part 482 section reference outside a citation (a pack ships structure, not standards text)");
                if (property != "citation" && NfpaPattern().IsMatch(s)) v.Add(path, "carries an NFPA standard number outside a citation (a pack ships structure, not standards text)");
                if (property != "citation" && Part117Pattern().IsMatch(s)) v.Add(path, "carries a Part 117 section reference outside a citation (a pack ships structure, not standards text)");
                break;
        }
    }

    // ------------------------------------------------------------------------------------------- helpers

    private static List<JsonElement> Items(Collector v, JsonElement content, string key)
    {
        if (!content.TryGetProperty(key, out var a)) return [];
        if (a.ValueKind != JsonValueKind.Array)
        {
            v.Add(key, "must be a list");
            return [];
        }

        var items = a.EnumerateArray().ToList();
        for (var i = 0; i < items.Count; i++) if (items[i].ValueKind != JsonValueKind.Object) v.Add($"{key}[{i}]", "must be an object");
        return [.. items.Where(x => x.ValueKind == JsonValueKind.Object)];
    }

    private static string? Opt(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static bool? Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) ? p.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;

    private sealed class Collector(string file)
    {
        public List<PackProblem> Problems { get; } = [];

        public void Add(string path, string message) => Problems.Add(new PackProblem(file, path, message));

        public string? Str(JsonElement e, string name, string path, int max = MaxText)
        {
            var full = path.Length == 0 ? name : $"{path}.{name}";
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var p) || p.ValueKind == JsonValueKind.Null
                || (p.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(p.GetString())))
            {
                // Run 15 R5 (FDA-02-AC1): a missing citation says what is asked for (the source citation, or "none stated")
                Add(full, name == "citation" ? "is required: state the source citation, or \"none stated\"" : "is required");
                return null;
            }

            if (p.ValueKind != JsonValueKind.String)
            {
                Add(full, "must be text");
                return null;
            }

            var s = p.GetString()!;
            if (s.Length > max) Add(full, $"is longer than {max} characters");
            return s;
        }

        public string? Code(JsonElement e, string name, string path)
        {
            var s = Str(e, name, path, 60);
            if (s is not null && !CodePattern().IsMatch(s))
            {
                Add($"{path}.{name}", "must be a lower-case code (letters, digits, underscores)");
                return null;
            }

            return s;
        }

        public DateOnly? Date(JsonElement e, string name, string path, bool required)
        {
            var full = $"{path}.{name}";
            if (!e.TryGetProperty(name, out var p) || p.ValueKind == JsonValueKind.Null)
            {
                if (required) Add(full, "is required");
                return null;
            }

            if (p.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(p.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
            Add(full, "must be a date (yyyy-MM-dd)");
            return null;
        }

        public string? OneOf(JsonElement e, string name, string path, string[] allowed, bool required)
        {
            var full = $"{path}.{name}";
            if (!e.TryGetProperty(name, out var p) || p.ValueKind == JsonValueKind.Null)
            {
                if (required) Add(full, "is required");
                return null;
            }

            var s = p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            if (s is not null && allowed.Contains(s)) return s;
            Add(full, $"must be {string.Join(", ", allowed[..^1])} or {allowed[^1]}");
            return null;
        }

        public bool? BoolOpt(JsonElement e, string name, string path)
        {
            if (!e.TryGetProperty(name, out var p) || p.ValueKind == JsonValueKind.Null) return null;
            if (p.ValueKind is JsonValueKind.True or JsonValueKind.False) return p.GetBoolean();
            Add($"{path}.{name}", "must be true or false");
            return null;
        }

        public void BoolReq(JsonElement e, string name, string path)
        {
            if (!e.TryGetProperty(name, out _)) Add($"{path}.{name}", "is required");
            else BoolOpt(e, name, path);
        }
    }
}

/// <summary>
/// The IANA zone of a site without ICU (invariant globalization): the runtime first, then the IANA to Windows map of the CLDR windowsZones
/// table (the same map as Tenancy.Contracts SiteDateMath, which this BCL-only assembly cannot reference). An unknown zone throws.
/// </summary>
internal static class PackZones
{
    public static TimeZoneInfo Resolve(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new TimeZoneNotFoundException("The time zone is missing.");
        var z = id.Trim();
        if (Find(z) is { } direct) return direct;
        if (WindowsIds.TryGetValue(z, out var windows) && Find(windows) is { } mapped) return mapped;
        throw new TimeZoneNotFoundException($"The time zone '{z}' is not known.");
    }

    private static TimeZoneInfo? Find(string id)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return null;
        }
    }

    private static readonly Dictionary<string, string> WindowsIds = new(StringComparer.Ordinal)
    {
        ["America/New_York"] = "Eastern Standard Time", ["America/Detroit"] = "Eastern Standard Time", ["America/Toronto"] = "Eastern Standard Time",
        ["America/Indiana/Indianapolis"] = "US Eastern Standard Time", ["America/Chicago"] = "Central Standard Time", ["America/Winnipeg"] = "Central Standard Time",
        ["America/Denver"] = "Mountain Standard Time", ["America/Edmonton"] = "Mountain Standard Time", ["America/Phoenix"] = "US Mountain Standard Time",
        ["America/Los_Angeles"] = "Pacific Standard Time", ["America/Vancouver"] = "Pacific Standard Time", ["America/Anchorage"] = "Alaskan Standard Time",
        ["Pacific/Honolulu"] = "Hawaiian Standard Time", ["America/Halifax"] = "Atlantic Standard Time", ["America/St_Johns"] = "Newfoundland Standard Time",
        ["America/Regina"] = "Canada Central Standard Time", ["America/Mexico_City"] = "Central Standard Time (Mexico)", ["America/Puerto_Rico"] = "SA Western Standard Time",
        ["America/Sao_Paulo"] = "E. South America Standard Time", ["Europe/London"] = "GMT Standard Time", ["Europe/Dublin"] = "GMT Standard Time",
        ["Europe/Paris"] = "Romance Standard Time", ["Europe/Berlin"] = "W. Europe Standard Time", ["Europe/Amsterdam"] = "W. Europe Standard Time",
        ["Europe/Madrid"] = "Romance Standard Time", ["Europe/Rome"] = "W. Europe Standard Time", ["Europe/Warsaw"] = "Central European Standard Time",
        ["Europe/Athens"] = "GTB Standard Time", ["Europe/Helsinki"] = "FLE Standard Time", ["Asia/Kolkata"] = "India Standard Time",
        ["Asia/Shanghai"] = "China Standard Time", ["Asia/Tokyo"] = "Tokyo Standard Time", ["Asia/Singapore"] = "Singapore Standard Time",
        ["Asia/Dubai"] = "Arabian Standard Time", ["Australia/Sydney"] = "AUS Eastern Standard Time", ["Australia/Perth"] = "W. Australia Standard Time",
        ["Australia/Adelaide"] = "Cen. Australia Standard Time", ["Asia/Kathmandu"] = "Nepal Standard Time",
        ["Pacific/Auckland"] = "New Zealand Standard Time", ["Pacific/Chatham"] = "Chatham Islands Standard Time", ["Pacific/Kiritimati"] = "Line Islands Standard Time",
        ["Africa/Johannesburg"] = "South Africa Standard Time", ["UTC"] = "UTC", ["Etc/UTC"] = "UTC",
    };
}
