namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13 R5 FLT-58 / FL31 (R4 contract item 9): the effective vehicle of a pack record. The record's asset_id column never changes once the
/// record is signed and locked; a vehicle mistake is corrected by a dated field_change addendum on the layout field "vehicle" (reason kept). Every
/// vehicle read (GET /pack-records/{id}/effective, the derived validity, the vehicle packet and the fleet board) resolves the vehicle through here.
/// </summary>
public static class PackRecordVehicle
{
    /// <summary>The layout field that names a record's vehicle (an asset_ref field).</summary>
    public const string Field = Wrenchwell.Data.PackRecordVehicles.Field;

    /// <summary>One vehicle addendum of a record: its kind, field code, new value (the vehicle id as text) and when it was added.</summary>
    public sealed record Addendum(string Kind, string? FieldCode, string? NewValue, DateTimeOffset CreatedAt);

    /// <summary>
    /// The target of the latest field_change addendum on "vehicle" whose value is a uuid, else the record's asset_id column. Notes, other fields
    /// and a value that is not a uuid are ignored.
    /// </summary>
    public static Guid? EffectiveAssetId(Guid? assetId, IEnumerable<Addendum> addenda) =>
        Wrenchwell.Data.PackRecordVehicles.Pick(assetId, addenda.Select(a => (a.Kind, a.FieldCode, a.NewValue, a.CreatedAt)));
}

/// <summary>
/// Run 13 R5 FLT-60 (ruling FL24): the server's own staleness verdict of an offline-captured DVIR. The device sends the instant its hold cache was
/// last refreshed (holdCheckAsOf); any client-side flag is ignored. The record is "offline unverified" when the cache was older than the site's
/// staleness limit at capture (the limit is inclusive) or when a hold of the vehicle started after the cache refresh and up to the receipt.
/// </summary>
public static class PackOfflineHoldRule
{
    /// <summary>True when stale or a hold started in (holdCheckAsOf, receivedAt]; false when holdCheckAsOf is null (a web entry needs none).</summary>
    public static bool Unverified(DateTimeOffset capturedAt, DateTimeOffset? holdCheckAsOf, int stalenessMinutes, DateTimeOffset receivedAt, IEnumerable<DateTimeOffset> holdStarts)
    {
        if (holdCheckAsOf is not { } asOf) return false;
        // Run 13 Gate 4 (CS13-26): a hold check after the capture (or after the receipt) proves nothing about the hold status at the capture; the
        // route refuses it with 422 first (F1294), and the rule itself never reads it as verified
        if (asOf > capturedAt || asOf > receivedAt) return true;
        if (capturedAt - asOf > TimeSpan.FromMinutes(stalenessMinutes)) return true;
        return holdStarts.Any(h => h > asOf && h <= receivedAt);
    }
}

/// <summary>Run 13 R5 FLT-58-AC4 (SA-56, contract 5): the additive layout key no_addendum (boolean) refuses an addendum on the field.</summary>
internal static class PackRecordAddendumRules
{
    /// <summary>The layout field key that refuses a correction by addendum.</summary>
    public const string NoAddendumKey = "no_addendum";

    /// <summary>The refusal code (422) of an addendum on a no_addendum field.</summary>
    public const string FieldLocked = "addendum_field_locked";

    public static IReadOnlySet<string> NoAddendumFields(PackLayout? layout) =>
        layout?.Json["fields"] is System.Text.Json.Nodes.JsonArray fa
            ? fa.OfType<System.Text.Json.Nodes.JsonObject>()
                .Where(f => f["code"] is System.Text.Json.Nodes.JsonValue && f[NoAddendumKey] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var b) && b)
                .Select(f => (string)f["code"]!).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
}
