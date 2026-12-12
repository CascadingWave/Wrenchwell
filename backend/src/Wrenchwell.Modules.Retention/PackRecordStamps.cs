using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 14 R6 (REF-60, REF-63; Functional Spec Refrigerant R6 sections 1.1 item 6, 2.6): the certification stamp of a pack record. A layout field
/// of kind stamp with prefill_from performer.qualification:all (the whole stamp), :supervisor (the stamp's supervisor object) or :&lt;type key&gt;
/// (one type's entry) is filled at create from THE one stamper (<see cref="ICertificationStamper"/>, the code path of the pack-own tables too).
/// The performer is the record's performer field (else the creating person), the supervisor its supervisor field; the as-at instant is the
/// layout's occurrence field, else the first non-empty of its stamp_as_of_field codes (a date field: that site-local day), else the request clock.
/// A stamp field is never sent by a client and never corrected directly (422 stamp_derived): a performer or supervisor correction restamps as of
/// the same day, stored as an addendum beside the original. Generic: field codes and keys are the spec's layout contract, no pack code.
/// </summary>
internal static class PackRecordStamps
{
    public const string PerformerField = "performer";
    public const string SupervisorField = "supervisor";
    public const string StampKind = "stamp";
    public const string Prefix = "performer.qualification:";
    public const string AllSuffix = "all";
    public const string SupervisorSuffix = "supervisor";

    /// <summary>The layout key naming the field(s) whose value is the record's as-at (a string or an array tried in order).</summary>
    public const string AsOfFieldKey = "stamp_as_of_field";

    /// <summary>The stamp fields of a layout (code and prefill suffix).</summary>
    public static IReadOnlyList<(string Code, string Suffix)> Fields(PackLayout? layout) =>
        layout is null ? [] : [.. layout.PrefillFields.Where(p => p.Source.StartsWith(Prefix, StringComparison.Ordinal)).Select(p => (p.Code, p.Source[Prefix.Length..]))];

    /// <summary>The fields of kind stamp (never sent by a client, never corrected directly).</summary>
    public static IReadOnlySet<string> StampKindFields(PackLayout? layout) =>
        layout?.Json["fields"] is JsonArray fa
            ? fa.OfType<JsonObject>().Where(f => (string?)f["kind"] == StampKind && f["code"] is JsonValue).Select(f => (string)f["code"]!).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    public static CodedException Derived(string field) =>
        new(422, PackRecordR6Codes.StampDerived, $"{field} is the certification stamp: it is derived from the performer and never entered or corrected directly.",
            new Dictionary<string, object?> { ["field"] = field });

    /// <summary>Refuses a create or edit body carrying a stamp field (422 stamp_derived).</summary>
    public static void RefuseSent(PackLayout? layout, IEnumerable<string>? sent)
    {
        var stamps = StampKindFields(layout);
        if (sent?.FirstOrDefault(stamps.Contains) is { } hit) throw Derived(hit);
    }

    /// <summary>The instant (or the site-local day) the record describes, for the stamp.</summary>
    public static (DateTimeOffset At, DateOnly? Day) AsOf(PackLayout layout, IReadOnlyDictionary<string, string?> fields, DateTimeOffset fallback)
    {
        if (layout.Occurrence is { } occ && fields.GetValueOrDefault(occ.Field) is { Length: > 0 } raw
            && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
            return (at.ToUniversalTime(), null);
        var codes = layout.Json[AsOfFieldKey] switch
        {
            JsonArray a => a.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList(),
            JsonValue v when v.TryGetValue<string>(out var one) => [one],
            _ => [],
        };
        foreach (var code in codes)
        {
            if (fields.GetValueOrDefault(code) is not { Length: > 0 } value) continue;
            if (value.Length == 10 && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return (fallback, day);
            if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt)) return (dt.ToUniversalTime(), null);
        }

        return (fallback, null);
    }

    /// <summary>The stamp of the record's performer and supervisor (the creator when no performer is named); null when the layout has no stamp field.</summary>
    public static async Task<CertificationStamp?> StampAsync(ICertificationStamper stamper, PackLayout? layout, string recordTypeCode, Guid siteId, Guid? assetId,
        IReadOnlyDictionary<string, string?> fields, Guid creator, DateTimeOffset now, CancellationToken ct)
    {
        if (layout is null || Fields(layout).Count == 0) return null;
        var performer = Guid.TryParse(fields.GetValueOrDefault(PerformerField), out var p) ? p : creator;
        Guid? supervisor = Guid.TryParse(fields.GetValueOrDefault(SupervisorField), out var s) ? s : null;
        var (at, day) = AsOf(layout, fields, now);
        return await stamper.StampAsync(new CertificationStampRequest(performer, supervisor, at, siteId, "pack_record", recordTypeCode, assetId, day), ct);
    }

    /// <summary>Writes the stamp into the layout's stamp fields (the whole stamp, the supervisor object, or one type's entry).</summary>
    public static void Write(PackLayout layout, CertificationStamp stamp, Dictionary<string, string?> fields)
    {
        foreach (var (code, suffix) in Fields(layout)) fields[code] = ValueOf(stamp, suffix);
    }

    public static string? ValueOf(CertificationStamp stamp, string suffix)
    {
        if (suffix == AllSuffix) return stamp.Json;
        if (suffix == SupervisorSuffix) return stamp.SupervisorJson;
        // one type's entry: the type whose name, normalized to a key, is the suffix (or ends with it)
        if (JsonNode.Parse(stamp.Json)?["performer"]?["certs"] is not JsonArray certs) return null;
        var hit = certs.OfType<JsonObject>().FirstOrDefault(c => Key((string?)c["type"]) is { } k && (k == suffix || k.EndsWith("_" + suffix, StringComparison.Ordinal)));
        return hit?.ToJsonString();
    }

    private static string? Key(string? name) =>
        name is null ? null : System.Text.RegularExpressions.Regex.Replace(name.Trim().ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');

    public static List<PackStampWarningView> Warnings(CertificationStamp? stamp) =>
        stamp is null ? [] : [.. stamp.Warnings.Select(w => new PackStampWarningView(w.Code, w.Message, w.UserId))];

    /// <summary>The audit payload part of a stamp: the flags and the basis.</summary>
    public static object? Audit(CertificationStamp? stamp) =>
        stamp is null ? null : new { flags = stamp.Flags, basis = stamp.Basis, as_of = stamp.AsOfDate, role = stamp.Role, performer_user_id = stamp.PerformerUserId, supervisor_user_id = stamp.SupervisorUserId };

    internal static string Serialized(string? value) => JsonSerializer.Serialize(value);
}
