using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Modules.Assets.Contracts;

/// <summary>
/// Run 13 R1 (FL2, FL3, FL5; spec R1 2.2): the rules a pack ships on an asset class (app.asset_class.pack_config, jsonb). Read by the asset
/// save, the protected-field guard, disposal and the class meter provisioner. Never branches on a pack id: every behaviour is this data.
/// </summary>
public sealed record ClassPackConfig(
    IReadOnlyList<ClassRequiredField> RequiredFields,
    IReadOnlyList<string> ProtectedFields,
    IReadOnlyList<string> IdentificationFields,
    IReadOnlyList<string> OwnershipFields,
    string? EditIdentificationVerb,
    string? DisposeVerb,
    string? DisposalReasonList,
    IReadOnlyList<string> DisposalGuards,
    IReadOnlyList<ClassMeter> Meters,
    IReadOnlyList<string> ReturnBlockingRecordTypes,
    string? RecordNoun = null,
    string? CreateVerb = null,
    string? EditProtectedVerb = null,
    IReadOnlyList<string>? PositiveAttributes = null,
    IReadOnlyList<ClassStatusConfirmation>? StatusConfirmations = null,
    int? MothballIntervalDays = null,
    string? MothballVerb = null,
    string? RetireVerb = null,
    IReadOnlyList<string>? RetireGuards = null)
{
    /// <summary>Run 14 R5 (RR22, spec 3.8): the class action verb of a retire (null: none beyond assets.edit) and the guards a retire runs.</summary>
    public IReadOnlyList<string> RetireGuardCodes => RetireGuards ?? [];

    /// <summary>Run 14 R5 (F1419): the class verb of a decision recorded for <paramref name="forAction"/> (retire or dispose).</summary>
    public string? VerbFor(string forAction) => forAction == "retire" ? RetireVerb : DisposeVerb;

    public static readonly ClassPackConfig Empty = new([], [], [], [], null, null, null, [], [], []);

    public bool Protects(string field) => ProtectedFields.Contains(field, StringComparer.Ordinal);

    /// <summary>Run 14 R1 (F1303, RR3): a decimal written to one of these attribute codes must be greater than zero.</summary>
    public bool MustBePositive(string attributeCode) => PositiveAttributes?.Contains(attributeCode, StringComparer.Ordinal) == true;

    public static ClassPackConfig? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null; // review fix (FX1-2): malformed stored config reads as none
        }

        if (node is not JsonObject o) return null;
        static IReadOnlyList<string> Strs(JsonNode? n) => n is JsonArray a ? [.. a.Select(x => (string?)x).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!)] : [];
        var required = (o["required_fields"] as JsonArray ?? []).OfType<JsonObject>().Select(r => new ClassRequiredField(
            (string)r["field"]!, (string?)r["label"] ?? (string)r["field"]!, (int?)r["min"], (int?)r["max_offset_years"], (string?)r["message"],
            r["when"] is JsonObject w ? new ClassFieldCondition((string)w["field"]!, (string?)w["op"] ?? "equals", w["value"]?.ToJsonString()) : null,
            (string?)r["error_key"])).ToList();
        var meters = (o["meters"] as JsonArray ?? []).OfType<JsonObject>().Select(m => new ClassMeter(
            (string)m["code"]!, (string)m["name"]!, (string?)m["unit"], (decimal?)m["plausible_min"], (decimal?)m["plausible_max"], (bool?)m["auto_create"] ?? false)).ToList();
        var verbs = o["action_verbs"] as JsonObject;
        return new ClassPackConfig(required, Strs(o["protected_fields"]), Strs(o["identification_fields"]), Strs(o["ownership_fields"]),
            (string?)verbs?["edit_identification"], (string?)verbs?["dispose"], (string?)o["disposal_reason_list"], Strs(o["disposal_guards"]), meters,
            Strs(o["return_blocking_record_types"]), (string?)o["record_noun"], (string?)verbs?["create"], (string?)verbs?["edit_protected"],
            Strs(o["positive_attributes"]),
            // Run 14 R3 (spec 2.4, RR27): the confirmations a status change of the class needs, the mothball review interval and verb (content)
            [.. (o["status_confirmations"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(x => !string.IsNullOrWhiteSpace((string?)x["status"]) && !string.IsNullOrWhiteSpace((string?)x["code"]))
                .Select(x => new ClassStatusConfirmation((string)x["status"]!, (string)x["code"]!, (string?)x["label"] ?? (string)x["code"]!))],
            o["mothball_interval_days"] is JsonValue mi && mi.TryGetValue<int>(out var interval) ? interval : null,
            (string?)verbs?["mothball"],
            (string?)verbs?["retire"], Strs(o["retire_guards"])); // Run 14 R5 (RR22)
    }
}

/// <summary>
/// Run 14 R3 (spec 2.4): a status change of an asset of the class to <paramref name="Status"/> must carry <paramref name="Code"/> in its confirmations
/// (else 422 status_confirmation_required); the label is what the person confirms.
/// </summary>
public sealed record ClassStatusConfirmation(string Status, string Code, string Label);

/// <summary>A field the class requires at save: manufacturer, model, serial_number or attribute:&lt;code&gt;; optional range and condition.</summary>
public sealed record ClassRequiredField(string Field, string Label, int? Min, int? MaxOffsetYears, string? Message, ClassFieldCondition? When, string? ErrorKey = null);

/// <summary>Run 13 R1 (FLT-12, 13): an attribute value sent with an asset save or a batch (effective from the save date unless given).</summary>
public sealed record AssetAttributeInput(string? Code, string? Value, DateOnly? EffectiveFrom = null);

/// <summary>Run 13 R1 (FLT-13): POST /assets/{id}/attributes/batch: several attributes from one date, all or none.</summary>
public sealed record AttributeBatch(DateOnly? EffectiveFrom, string? EditKind, string? Reason, IReadOnlyList<AssetAttributeInput>? Items);

/// <summary>The condition under which a required field applies: the resulting value of another field equals (or not, or is in) a JSON value.</summary>
public sealed record ClassFieldCondition(string Field, string Op, string? ValueJson);

/// <summary>A meter every asset of the class has (auto_create) or can add (on demand).</summary>
public sealed record ClassMeter(string Code, string Name, string? Unit, decimal? PlausibleMin, decimal? PlausibleMax, bool AutoCreate);

/// <summary>Run 13b R3 (HCF-30, F1517): one value check finding of an asset (derived on read; the offer is for a person to take).</summary>
public sealed record ValueCheckFinding(string Code, string Label, string Attribute, string Value, IReadOnlyList<string> FlagCodes, string Offer);

/// <summary>Run 13 R1: validation of a pack's class pack_config at load (unknown keys refused with file and path).</summary>
public static partial class ClassPackConfigRules
{
    public static readonly string[] Keys =
    [
        "required_fields", "protected_fields", "identification_fields", "ownership_fields", "action_verbs", "disposal_reason_list", "disposal_guards", "meters",
        "return_blocking_record_types", // reserved for R4 (F1223)
        "record_noun", // the words a refusal uses for an asset of the class ("fleet vehicle")
        "return_with_overdue", // Run 13 R3 (FL19, FLT-42): the flags that block a return with overdue regulated items, the notice and the reason length
        "vehicle_file", // Run 13 R4 (FL22, FLT-50): the sections and source record types of the class's vehicle file packet (read by the packet, never by Assets)
        "asset_record_types", // Run 13 R3 close (F1281, R3-Q2): the pack record types a person starts from an asset of the class (the asset page links)
        "positive_attributes", // Run 14 R1 (F1303, RR3): attribute codes whose decimal value must be greater than zero (a blank value is unknown, never zero)
        "status_confirmations", // Run 14 R3 (spec 2.4): [{status, code, label}] a status change to the status must confirm (422 status_confirmation_required)
        "mothball_interval_days", // Run 14 R3 (spec 2.4): the review interval of a move to mothballed when the request gives none (M099 requires one)
        "retire_guards", // Run 14 R5 (RR22, spec 3.8): the guards a retire of an asset of the class runs (open_regulated_clock, open_regulated_pm_cycle)
        "appliance_file", // Run 14 R6 (REF-66, spec 8.1): the sections, section record types and cover facts of the appliance packet (read by the packet, never by Assets)
        "expected_flags", // Run 13b R1 (HR3, HCF-11): the pack flags an asset of the class is asked for (a missing one is a data-quality item, never a refusal)
        "shutdown_prompt", // Run 13b R2 (HR13, HCF-26): {record_type, on: [work_order_start, out_of_service]}: a non-blocking prompt to open that record
        "value_checks", // Run 13b R3 (HR18, HCF-30, F1517): [{code, attribute, rule_set, when_flags_any, finding_label, offer}]: findings derived on read, never stored
        "instrument_file", // Run 15 R8 (FDA-52, PD29): {sections, cover_facts} of the instrument packet of an asset of the class (read by the packet, never by Assets)
    ];

    /// <summary>Run 13b R3 (HCF-30): the offers a value check finding may carry (data; the person decides).</summary>
    public static readonly string[] ValueCheckOffers = ["create_work_order", "none"];

    /// <summary>
    /// Run 13b R3 (HR18, HCF-30, F1517): the findings of a class's value_checks for one asset: a check fires when the asset's attribute value is
    /// in the named rule set's values (case-insensitive) and at least one flag of when_flags_any is live. Derived on read, never stored; a
    /// malformed, blank or missing config, rule set or value gives none and never throws. Pure (no database, no clock).
    /// </summary>
    public static IReadOnlyList<ValueCheckFinding> EvaluateValueChecks(string? packConfigJson, IReadOnlyDictionary<string, string?> attributes,
        IReadOnlyCollection<string> liveFlagCodes, IReadOnlyDictionary<string, IReadOnlyCollection<string>> ruleSets)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(liveFlagCodes);
        ArgumentNullException.ThrowIfNull(ruleSets);
        if (string.IsNullOrWhiteSpace(packConfigJson)) return [];
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(packConfigJson);
        }
        catch (JsonException)
        {
            return [];
        }

        if (node is not JsonObject o || o["value_checks"] is not JsonArray checks) return [];
        var findings = new List<ValueCheckFinding>();
        foreach (var c in checks.OfType<JsonObject>())
        {
            if (Text(c["code"]) is not { } code || Text(c["attribute"]) is not { } attribute || Text(c["rule_set"]) is not { } setName) continue;
            if (!attributes.TryGetValue(attribute, out var raw) || string.IsNullOrWhiteSpace(raw)) continue;
            if (!ruleSets.TryGetValue(setName, out var values) || values.Count == 0) continue;
            var value = raw.Trim();
            if (!values.Any(v => string.Equals(v?.Trim(), value, StringComparison.OrdinalIgnoreCase))) continue;
            var when = (c["when_flags_any"] as JsonArray ?? []).Select(Text).OfType<string>().ToList();
            var matched = when.Where(f => liveFlagCodes.Contains(f, StringComparer.Ordinal)).OrderBy(f => f, StringComparer.Ordinal).ToList();
            if (matched.Count == 0) continue;
            findings.Add(new ValueCheckFinding(code, Text(c["finding_label"]) ?? code, attribute, value, matched, Text(c["offer"]) ?? "none"));
        }

        return findings;

        static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
    }

    /// <summary>Run 13b R2 (HR13): the events a shutdown prompt may name.</summary>
    public static readonly string[] ShutdownPromptEvents = ["work_order_start", "out_of_service"];

    /// <summary>Run 14 R6 (spec 8.1): the keys of the appliance_file block (unknown keys refused at load).</summary>
    public static readonly string[] ApplianceFileKeys = ["sections", "record_types", "cover_facts"];

    /// <summary>Run 14 R1 (F1303): the closed list of class action verb keys (create and edit_protected added; Fleet uses neither).</summary>
    public static readonly string[] ActionVerbKeys = ["edit_identification", "dispose", "create", "edit_protected", "mothball", "retire"]; // Run 14 R5 (RR22): retire // Run 14 R3 (RR27, F1342): mothball

    public static readonly string[] BuiltInFields = ["manufacturer", "model", "serial_number"];

    /// <summary>The protected fields a class may name besides attribute:&lt;code&gt; and flag:&lt;code&gt;.</summary>
    public static readonly string[] ProtectableFields = ["class", "safety_critical", "disposal"];

    public static readonly string[] Guards = ["open_hold", "open_out_of_service", "open_regulated_clock", "open_official_order", "open_regulated_pm_cycle"]; // Run 14 R5: PM cycle

    private static readonly string[] Ops = ["equals", "not_equals", "in"];

    [GeneratedRegex("^[a-z][a-z0-9_]{0,59}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,59}\\.[a-z][a-z0-9_]{0,59}$", RegexOptions.CultureInvariant)]
    private static partial Regex VerbPattern();

    [GeneratedRegex("^[a-z][a-z0-9_.]{0,59}$", RegexOptions.CultureInvariant)]
    private static partial Regex FlagCodePattern();

    /// <summary>Run 13b R1 (HR3, HCF-11): the expected flag codes of a class pack_config (empty when absent or malformed).</summary>
    public static IReadOnlyList<string> ExpectedFlags(string? packConfig)
    {
        if (string.IsNullOrWhiteSpace(packConfig)) return [];
        try
        {
            using var doc = JsonDocument.Parse(packConfig);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("expected_flags", out var ef) && ef.ValueKind == JsonValueKind.Array
                ? [.. ef.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)]
                : [];
        }
        catch (JsonException)
        {
            return []; // review fix (FX1-2): malformed stored config reads as none
        }
    }

    /// <summary>Every problem of one class's pack_config as (path suffix, message).</summary>
    public static IEnumerable<(string Path, string Message)> Validate(JsonElement c)
    {
        if (c.ValueKind != JsonValueKind.Object)
        {
            yield return ("", "must be an object");
            yield break;
        }

        foreach (var p in c.EnumerateObject())
            if (!Keys.Contains(p.Name)) yield return ("." + p.Name, $"key {p.Name} is not a class pack_config key");

        // Run 14 R6 (spec 8.1): appliance_file {sections: [code], record_types: {section: [record type code]}, cover_facts: [attribute code]}
        if (c.TryGetProperty("appliance_file", out var af))
        {
            if (af.ValueKind != JsonValueKind.Object) yield return (".appliance_file", "must be an object");
            else
            {
                foreach (var p in af.EnumerateObject())
                    if (!ApplianceFileKeys.Contains(p.Name)) yield return (".appliance_file." + p.Name, $"key {p.Name} is not an appliance_file key");
                foreach (var list in new[] { "sections", "cover_facts" })
                {
                    if (!af.TryGetProperty(list, out var l)) continue;
                    if (l.ValueKind != JsonValueKind.Array || l.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || !CodePattern().IsMatch(x.GetString()!)))
                        yield return (".appliance_file." + list, "must be a list of lower-case codes");
                }

                if (af.TryGetProperty("record_types", out var rt))
                {
                    if (rt.ValueKind != JsonValueKind.Object) yield return (".appliance_file.record_types", "must be an object of section to record type codes");
                    else
                    {
                        foreach (var s in rt.EnumerateObject())
                        {
                            if (s.Value.ValueKind != JsonValueKind.Array || s.Value.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || !CodePattern().IsMatch(x.GetString()!)))
                                yield return (".appliance_file.record_types." + s.Name, "must be a list of record type codes");
                        }
                    }
                }
            }
        }

        if (c.TryGetProperty("required_fields", out var rf))
        {
            if (rf.ValueKind != JsonValueKind.Array) yield return (".required_fields", "must be a list");
            else
            {
                var i = 0;
                foreach (var r in rf.EnumerateArray())
                {
                    var at = $".required_fields[{i++}]";
                    var field = Str(r, "field");
                    if (field is null || !IsField(field)) yield return (at + ".field", "must be manufacturer, model, serial_number or attribute:<code>");
                    if (Str(r, "label") is not { Length: >= 1 and <= 100 }) yield return (at + ".label", "is required (1 to 100 characters)");
                    if (r.TryGetProperty("message", out var msg) && (msg.ValueKind != JsonValueKind.String || msg.GetString()!.Length > 200)) yield return (at + ".message", "is text of at most 200 characters");
                    foreach (var n in new[] { "min", "max_offset_years" })
                        if (r.TryGetProperty(n, out var nv) && !(nv.ValueKind == JsonValueKind.Number && nv.TryGetInt32(out _))) yield return ($"{at}.{n}", "must be a whole number");
                    if (r.TryGetProperty("when", out var w))
                    {
                        if (w.ValueKind != JsonValueKind.Object || Str(w, "field") is not { } wf || !IsField(wf)) yield return (at + ".when.field", "must name a field");
                        else if (Str(w, "op") is { } op && !Ops.Contains(op)) yield return (at + ".when.op", "must be equals, not_equals or in");
                        else if (!w.TryGetProperty("value", out _)) yield return (at + ".when.value", "is required");
                    }
                }
            }
        }

        foreach (var key in new[] { "protected_fields", "identification_fields", "ownership_fields" })
        {
            if (!c.TryGetProperty(key, out var pf)) continue;
            if (pf.ValueKind != JsonValueKind.Array) { yield return ("." + key, "must be a list"); continue; }
            var i = 0;
            foreach (var f in pf.EnumerateArray())
            {
                var s = f.ValueKind == JsonValueKind.String ? f.GetString() : null;
                // Run 13b R1 (HCF-17): a pack flag is coded like its definition (a lower-case dotted code, PackManifestValidation flag items)
                var ok = s is not null && (IsField(s) || (key == "protected_fields" && (ProtectableFields.Contains(s)
                    || (s.StartsWith("flag:", StringComparison.Ordinal) && FlagCodePattern().IsMatch(s["flag:".Length..])))));
                if (!ok) yield return ($".{key}[{i}]", "names an unknown field");
                i++;
            }
        }

        if (c.TryGetProperty("action_verbs", out var av))
        {
            if (av.ValueKind != JsonValueKind.Object) yield return (".action_verbs", "must be an object");
            else
                foreach (var p in av.EnumerateObject())
                {
                    if (!ActionVerbKeys.Contains(p.Name)) yield return (".action_verbs." + p.Name, "must be one of: " + string.Join(", ", ActionVerbKeys));
                    else if (p.Value.ValueKind != JsonValueKind.String || !VerbPattern().IsMatch(p.Value.GetString()!)) yield return (".action_verbs." + p.Name, "must name a permission as area.verb");
                }
        }

        if (c.TryGetProperty("disposal_reason_list", out var drl) && (drl.ValueKind != JsonValueKind.String || !CodePattern().IsMatch(drl.GetString()!)))
            yield return (".disposal_reason_list", "must name a config list by its code");

        if (c.TryGetProperty("disposal_guards", out var dg))
        {
            if (dg.ValueKind != JsonValueKind.Array) yield return (".disposal_guards", "must be a list");
            else
            {
                var i = 0;
                foreach (var g in dg.EnumerateArray())
                {
                    if (g.ValueKind != JsonValueKind.String || !Guards.Contains(g.GetString())) yield return ($".disposal_guards[{i}]", "is not a disposal guard");
                    i++;
                }
            }
        }

        if (c.TryGetProperty("retire_guards", out var rg))
        {
            if (rg.ValueKind != JsonValueKind.Array) yield return (".retire_guards", "must be a list");
            else
            {
                var i = 0;
                foreach (var g in rg.EnumerateArray())
                {
                    if (g.ValueKind != JsonValueKind.String || !Guards.Contains(g.GetString())) yield return ($".retire_guards[{i}]", "is not a guard");
                    i++;
                }
            }
        }

        if (c.TryGetProperty("meters", out var ms))
        {
            if (ms.ValueKind != JsonValueKind.Array) yield return (".meters", "must be a list");
            else
            {
                var codes = new HashSet<string>(StringComparer.Ordinal);
                var i = 0;
                foreach (var m in ms.EnumerateArray())
                {
                    var at = $".meters[{i++}]";
                    if (Str(m, "code") is not { } code || !CodePattern().IsMatch(code)) yield return (at + ".code", "must be a lower-case code");
                    else if (!codes.Add(code)) yield return (at + ".code", $"{code} is used twice");
                    if (Str(m, "name") is not { Length: >= 1 and <= 100 }) yield return (at + ".name", "is required (1 to 100 characters)");
                    if (m.TryGetProperty("unit", out var u) && u.ValueKind != JsonValueKind.String) yield return (at + ".unit", "must be text");
                    decimal? min = null, max = null;
                    if (m.TryGetProperty("plausible_min", out var mn)) { if (mn.ValueKind == JsonValueKind.Number) min = mn.GetDecimal(); else yield return (at + ".plausible_min", "must be a number"); }
                    if (m.TryGetProperty("plausible_max", out var mx)) { if (mx.ValueKind == JsonValueKind.Number) max = mx.GetDecimal(); else yield return (at + ".plausible_max", "must be a number"); }
                    if (min is { } a && max is { } b && b <= a) yield return (at + ".plausible_max", "must be above plausible_min");
                    if (m.TryGetProperty("auto_create", out var ac) && ac.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) yield return (at + ".auto_create", "is true or false");
                }
            }
        }

        if (c.TryGetProperty("return_blocking_record_types", out var rb) && (rb.ValueKind != JsonValueKind.Array || rb.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String)))
            yield return (".return_blocking_record_types", "must be a list of record type codes");

        // Run 13b R3 (HR18, HCF-30): value_checks [{code, attribute, rule_set, when_flags_any (non-empty), finding_label, offer}]
        if (c.TryGetProperty("value_checks", out var vc))
        {
            if (vc.ValueKind != JsonValueKind.Array) yield return (".value_checks", "must be a list of value checks");
            else
            {
                var i = 0;
                foreach (var v in vc.EnumerateArray())
                {
                    var at = $".value_checks[{i++}]";
                    if (v.ValueKind != JsonValueKind.Object) { yield return (at, "must be an object"); continue; }
                    if (!(v.TryGetProperty("code", out var vcode) && vcode.ValueKind == JsonValueKind.String && CodePattern().IsMatch(vcode.GetString()!)))
                        yield return (at + ".code", "must be a lower-case code");
                    if (!(v.TryGetProperty("attribute", out var va) && va.ValueKind == JsonValueKind.String && CodePattern().IsMatch(va.GetString()!)))
                        yield return (at + ".attribute", "must name an attribute code");
                    if (!(v.TryGetProperty("rule_set", out var vr) && vr.ValueKind == JsonValueKind.String && vr.GetString()!.Trim().Length is >= 1 and <= 120))
                        yield return (at + ".rule_set", "must name a rule set");
                    if (!(v.TryGetProperty("when_flags_any", out var vw) && vw.ValueKind == JsonValueKind.Array && vw.GetArrayLength() > 0
                          && vw.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String && FlagCodePattern().IsMatch(x.GetString()!))))
                        yield return (at + ".when_flags_any", "must list one or more flag codes");
                    if (!(v.TryGetProperty("finding_label", out var vl) && vl.ValueKind == JsonValueKind.String && vl.GetString()!.Trim().Length is >= 1 and <= 200))
                        yield return (at + ".finding_label", "is required (1 to 200 characters)");
                    if (v.TryGetProperty("offer", out var vo) && !(vo.ValueKind == JsonValueKind.String && ValueCheckOffers.Contains(vo.GetString())))
                        yield return (at + ".offer", "must be one of: " + string.Join(", ", ValueCheckOffers));
                }
            }
        }

        // Run 13b R2 (HR13, HCF-26): shutdown_prompt {record_type: a record type code, on: a non-empty list of the prompt events}
        if (c.TryGetProperty("shutdown_prompt", out var sp))
        {
            if (sp.ValueKind != JsonValueKind.Object || Str(sp, "record_type") is not { } spType || !CodePattern().IsMatch(spType))
                yield return (".shutdown_prompt.record_type", "must name a record type code");
            if (sp.ValueKind != JsonValueKind.Object || !sp.TryGetProperty("on", out var on) || on.ValueKind != JsonValueKind.Array || on.GetArrayLength() == 0
                || on.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || !ShutdownPromptEvents.Contains(x.GetString())))
                yield return (".shutdown_prompt.on", "must list one or more of: " + string.Join(", ", ShutdownPromptEvents));
            if (sp.ValueKind == JsonValueKind.Object && sp.TryGetProperty("code", out var spc) && (spc.ValueKind != JsonValueKind.String || !CodePattern().IsMatch(spc.GetString()!)))
                yield return (".shutdown_prompt.code", "must be a lower-case code");
        }

        // Run 13b R1 (HR3, HCF-11): a list of pack flag codes (lower-case dotted codes, as flag definitions are coded)
        if (c.TryGetProperty("expected_flags", out var ef))
        {
            if (ef.ValueKind != JsonValueKind.Array) yield return (".expected_flags", "must be a list of flag codes");
            else
            {
                var i = 0;
                foreach (var f in ef.EnumerateArray())
                {
                    if (f.ValueKind != JsonValueKind.String || !FlagCodePattern().IsMatch(f.GetString()!)) yield return ($".expected_flags[{i}]", "must be a flag code");
                    i++;
                }
            }
        }

        // Run 13 R3 close (F1281): a list of record type codes (lower-case codes); the asset page offers only the ones on for the person
        if (c.TryGetProperty("asset_record_types", out var art))
        {
            if (art.ValueKind != JsonValueKind.Array) yield return (".asset_record_types", "must be a list of record type codes");
            else
            {
                var i = 0;
                foreach (var t in art.EnumerateArray())
                {
                    if (t.ValueKind != JsonValueKind.String || !CodePattern().IsMatch(t.GetString()!)) yield return ($".asset_record_types[{i}]", "must be a record type code");
                    i++;
                }
            }
        }

        // Run 14 R1 (F1303): a list of attribute codes whose decimal value must be greater than zero
        if (c.TryGetProperty("positive_attributes", out var pa))
        {
            if (pa.ValueKind != JsonValueKind.Array) yield return (".positive_attributes", "must be a list of attribute codes");
            else
            {
                var i = 0;
                foreach (var t in pa.EnumerateArray())
                {
                    if (t.ValueKind != JsonValueKind.String || !CodePattern().IsMatch(t.GetString()!)) yield return ($".positive_attributes[{i}]", "must be an attribute code");
                    i++;
                }
            }
        }

        // Run 14 R3 (spec 2.4): status confirmations [{status, code, label}] and the mothball review interval
        if (c.TryGetProperty("status_confirmations", out var sc))
        {
            if (sc.ValueKind != JsonValueKind.Array) yield return (".status_confirmations", "must be a list of {status, code, label}");
            else
            {
                var i = 0;
                foreach (var x in sc.EnumerateArray())
                {
                    var at = $".status_confirmations[{i++}]";
                    if (x.ValueKind != JsonValueKind.Object) yield return (at, "must be an object {status, code, label}");
                    else
                    {
                        foreach (var p in x.EnumerateObject())
                            if (p.Name is not ("status" or "code" or "label")) yield return ($"{at}.{p.Name}", $"key {p.Name} is not a status confirmation key");
                        if (Str(x, "status") is not { } st || !StatusNames.Contains(st)) yield return (at + ".status", "must be one of " + string.Join(", ", StatusNames));
                        if (Str(x, "code") is not { } code || !CodePattern().IsMatch(code)) yield return (at + ".code", "must be a lower-case code");
                        if (Str(x, "label") is not { Length: >= 1 and <= 200 }) yield return (at + ".label", "is required (1 to 200 characters)");
                    }
                }
            }
        }

        if (c.TryGetProperty("mothball_interval_days", out var mid) && !(mid.ValueKind == JsonValueKind.Number && mid.TryGetInt32(out var days) && days > 0))
            yield return (".mothball_interval_days", "must be a whole number of days greater than 0");
    }

    /// <summary>Run 14 R3: the statuses a confirmation may guard (the operating statuses of AssetStatuses; this project does not reference Assets).</summary>
    private static readonly string[] StatusNames = ["in_service", "out_of_service", "standby", "mothballed"];

    public static bool IsField(string f) => BuiltInFields.Contains(f) || IsPrefixed(f, "attribute:");

    private static bool IsPrefixed(string s, string prefix) => s.StartsWith(prefix, StringComparison.Ordinal) && CodePattern().IsMatch(s[prefix.Length..]);

    private static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>The upper bound of a year field (max_offset_years after the site-local year of the save).</summary>
    public static int MaxYear(int siteLocalYear, int offset) => siteLocalYear + offset;

    public static string Invariant(decimal d) => d.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Run 13 R1 (spec R1 section 7): the audit events of pack class rules, vehicle identification, protected fields and disposal.</summary>
public static class AssetPackClassEvents
{
    public const string PackProvisioned = "assets.assetclass.pack_provisioned";
    public const string PackConfigUpdated = "assets.assetclass.pack_config_updated";
    public const string IdentificationChanged = "assets.vehicle.identification_changed";
    public const string OwnershipChanged = "assets.vehicle.ownership_changed";
    public const string ProtectedFieldChanged = "assets.protectedfield.changed";
    public const string ProtectedFieldRefused = "assets.protectedfield.refused";
    public const string DisposalBlocked = "assets.disposal.blocked";
    public const string DisposalDecisionRecorded = "assets.disposal.decision_recorded";
    public const string MeterClassProvisioned = "assets.meter.class_provisioned";
    public const string KeptExisting = "assets.packclass.kept_existing"; // Run 13b R1 (F1525, HCF-11-AC4): a tenant class of the same name was kept as is at switch-on
}

/// <summary>Run 13 R1: the refusal codes of the class rules.</summary>
public static class AssetPackClassCodes
{
    public const string ClassRequiresFullRecord = "class_requires_full_record";
    public const string DisposalBlocked = "disposal_blocked";
    public const string DecisionNotAllowed = "decision_not_allowed";
    public const string ProtectedReasonRequired = "protected_field_reason_required";
}

/// <summary>
/// Run 13 R1 (FL5, FLT-17, RS-15): a check a module registers against disposing an asset (additive; the children, transfer and custody checks
/// stay in the dispose itself). The class pack_config disposal_guards names which guards apply to the class; a guard with a recorded decision
/// (clock, out of service) no longer blocks; a hold never takes a decision (lifted only by its certification).
/// </summary>
public interface IDisposalGuard
{
    /// <summary>The pack_config guard code this guard answers to (open_hold, open_out_of_service, open_regulated_clock, open_official_order).</summary>
    string Code { get; }

    Task<IReadOnlyList<DisposalBlocker>> BlockersAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>Inside the dispose transaction, after the asset is disposed: ends what the recorded decisions closed (a clock ends with the reason).</summary>
    Task OnDisposedAsync(Guid assetId, IReadOnlyList<DisposalDecisionView> decisions, CancellationToken ct = default);

    /// <summary>
    /// Run 14 R5 (RR22, spec 3.8 and 4): inside the retire transaction, after the asset is retired, with the decisions recorded FOR THE RETIRE
    /// (F1416): ends what a closed_with_reason or ended_by_owner_change decision closed; a kept_open decision leaves its item running.
    /// </summary>
    Task OnRetiredAsync(Guid assetId, IReadOnlyList<DisposalDecisionView> decisions, CancellationToken ct = default) =>
        OnDisposedAsync(assetId, [.. decisions.Where(d => d.Decision != "kept_open")], ct);
}

/// <summary>Run 14 R5 (spec 7): the generic asset events of the round.</summary>
public static class AssetRetireEvents
{
    /// <summary>A retire refused by open blockers (its own transaction).</summary>
    public const string RetireBlocked = "assets.retire.blocked";

    public static readonly string[] All = [RetireBlocked];
}

/// <summary>Run 14 R5 (spec 5, D1): one retire blocker as the routes answer it (kind clock | pm_cycle, the asset it belongs to, decided by a retire decision).</summary>
public sealed record RetireBlockerView(string Kind, Guid Id, string Label, bool Decided, bool AcceptsDecision, Guid AssetId, Guid? DecisionId);

/// <summary>Run 14 R5 (spec 5): the refusal codes of the retire guards and their decisions.</summary>
public static class AssetRetireCodes
{
    public const string RetireBlocked = "retire_blocked";
    public const string DecisionExists = "decision_exists";
}

/// <summary>One open item that blocks disposal: kind hold | clock | out_of_service | out_of_service_order.</summary>
public sealed record DisposalBlocker(string Kind, Guid Id, string Label, bool AcceptsDecision);

/// <remarks>Run 14 R5 (spec 5): <paramref name="ForAction"/> retire or dispose (default dispose, the as-built Run 13 path).</remarks>
public sealed record RecordDisposalDecision(string? BlockerKind, Guid? BlockerId, string? Decision, string? Reason, string? ForAction = null);

public sealed record DisposalDecisionView(Guid Id, Guid AssetId, string BlockerKind, Guid BlockerId, string Decision, string Reason, Guid DecidedBy, DateTimeOffset? DecidedAt,
    string ForAction = "dispose");

/// <summary>Run 13 R1 (FL2, FLT-15): the class meters of an asset (auto_create ones, or one on-demand meter by code), idempotent by meter code.</summary>
public interface IClassMeterProvisioner
{
    Task<int> EnsureAsync(Guid assetId, ClassPackConfig cfg, string? onDemandCode, CancellationToken ct = default);
}

/// <summary>Run 13 R1 (FLT-15 AC4): a reading written from a pack record field naming a class meter (source_ref = the record id).</summary>
public interface IRecordMeterReadings
{
    Task RecordAsync(Guid assetId, string meterCode, decimal value, DateTimeOffset observedAt, Guid recordId, CancellationToken ct = default);
}

/// <summary>
/// Run 14 R5 (G10, REF-50-AC3): the PM instances of a newly created asset under the active class-target PMs whose pack definition names an
/// activation_date_source (each activates on the asset's attribute date), made in the create's transaction instead of at the next sweep.
/// </summary>
public interface IClassPmInstances
{
    Task<int> EnsureForAssetAsync(Guid assetId, CancellationToken ct = default);
}
