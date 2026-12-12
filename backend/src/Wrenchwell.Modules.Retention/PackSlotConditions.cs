using System.Globalization;
using System.Text.Json.Nodes;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13 R3 (FLT-36, FLT-37, FLT-40; spec 5): the opt-in signing data of a layout. slots_when {"slot": {field_key, in[]}} makes a slot apply
/// only while a field of the record holds one of the values (an outside report is recorded in slot 2, an own report certified in slot 1);
/// slot_signer_check {after_certify, status} checks the certify items before the named signer and answers a person who is not the signer with
/// the status given; signer_name_fields {"slot": field} names the field the final signature writes the signer's printed name into. A layout
/// without these keys signs exactly as before (Run 9 and Run 12 behaviour unchanged).
/// </summary>
internal static class PackSlotConditions
{
    internal sealed record Check(bool AfterCertify, int Status);

    private const int DefaultStatus = 403;

    public static List<SignatureSlotRule> Applicable(PackLayout layout, List<SignatureSlotRule> rules, IReadOnlyDictionary<string, string?> values)
    {
        if (layout.Json["slots_when"] is not JsonObject when) return rules;
        return [.. rules.Where(r => when[r.SlotNo.ToString(CultureInfo.InvariantCulture)] is not JsonObject c || Holds(c, values))];
    }

    private static bool Holds(JsonObject c, IReadOnlyDictionary<string, string?> values)
    {
        if ((string?)c["field_key"] is not { } key) return true;
        var value = values.GetValueOrDefault(key);
        return c["in"] is JsonArray a && a.OfType<JsonValue>().Any(v => v.TryGetValue<string>(out var s) && s == value);
    }

    public static Check SignerCheck(PackLayout? layout) =>
        layout?.Json["slot_signer_check"] is JsonObject o
            ? new Check(o["after_certify"] is JsonValue a && a.TryGetValue<bool>(out var b) && b, o["status"] is JsonValue s && s.TryGetValue<int>(out var n) ? n : DefaultStatus)
            : new Check(false, DefaultStatus);

    public static string? SignerNameField(PackLayout layout, int slotNo) =>
        layout.Json["signer_name_fields"] is JsonObject o && o[slotNo.ToString(CultureInfo.InvariantCulture)] is JsonValue v && v.TryGetValue<string>(out var f) ? f : null;
}
