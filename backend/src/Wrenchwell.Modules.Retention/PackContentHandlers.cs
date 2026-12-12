using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Data.Setup;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R1b (S1, S23; spec R1 section 2.3.4; F523, F542): the record_types handler. New types register through the shared registration call
/// (SystemSeeder, with their pack_default policy version 1). For a type already registered, a retention that differs from its latest
/// pack_default version lands as version n+1 (records.retentionpolicy.pack_version_added) when the floor is kept or raised; a lower or removed
/// floor refuses the whole file retention_floor_lowered. Stamped records are never changed (the monotonic stamp trigger stays the guard).
/// </summary>
public sealed class RecordTypesPackHandler : IPackContentHandler
{
    public string Key => "record_types";

    public int Order => 40;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => [];

    public async Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var conn = (NpgsqlConnection)context.Connection;
        // Run 12 Gate 4 (CSE-28): a pack declares and versions its own record types only; another pack's type is refused (no layout, no policy version)
        var k = 0;
        foreach (var t in value.EnumerateArray())
        {
            await EnsureOwnTypeAsync(conn, context, t.GetProperty("code").GetString()!, $"record_types[{k++}].code", ct);
        }

        // Run 13 R3 (FLT-22-AC5, contract 5): a retention anchor that is registered but not available yet (qualification.ended until FLT-47) refuses
        // the whole file anchor_source_unavailable before anything is written
        k = 0;
        foreach (var t in value.EnumerateArray())
        {
            var at = $"record_types[{k++}].retention";
            if (t.TryGetProperty("retention", out var rr) && rr.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in (string[])["anchor_event", "anchor_event_b"])
                {
                    if (Str(rr, name) is { } ev && RetentionAnchors.IsUnavailableSource(ev))
                    {
                        var message = $"The anchor event {ev} is not available yet.";
                        throw new PackContentRefusedException(PackRecordCodes.AnchorSourceUnavailable, message, [new PackProblem(context.FileName, $"{at}.{name}", message)]);
                    }
                }
            }
        }

        // Run 13 R3 (FLT-22-AC1): the types with no slot 1 pack default yet; one that gets its version 1 from the registration call below is a
        // pack default loaded (records.retentionpolicy.pack_version_added, as a later version is)
        var withoutDefault = new List<string>();
        foreach (var t in value.EnumerateArray())
        {
            var code = t.GetProperty("code").GetString()!;
            if (await LatestAsync(conn, code, ct) is null) withoutDefault.Add(code);
        }

        await SystemSeeder.RegisterPackRecordTypesAsync(conn, value, context.Actor, context.PackCode, context.ContentVersionId, ct);
        foreach (var code in withoutDefault)
        {
            if (await LatestAsync(conn, code, ct) is { Version: 1 })
                await PackJobs.WriteAsync(conn, RecordTypePackEvents.PolicyVersionAdded, $"record_type:{code} policy_version:1 pack:{context.PackCode} version:{context.Version}", context.Actor, ct);
        }

        var i = 0;
        foreach (var t in value.EnumerateArray())
        {
            var path = $"record_types[{i++}].retention";
            var code = t.GetProperty("code").GetString()!;
            // Run 12 R3 (S23): a kept type (keep true, no period) proposes no policy, like "none stated"
            var proposed = t.TryGetProperty("retention", out var r) && r.ValueKind == JsonValueKind.Object
                           && !(r.TryGetProperty("keep", out var keep) && keep.ValueKind == JsonValueKind.True) ? r : (JsonElement?)null;
            // Run 15 R8 (FDA-49; spec 3.2): a kept type (keep true) proposes nothing here; its slot policies, when the pack ships any, are the
            // retention_policies key's (versioned and floor-checked there). Nothing is written, so a stored policy stays in force (never lowered)
            if (proposed is null && r.ValueKind == JsonValueKind.Object && r.TryGetProperty("keep", out var kept) && kept.ValueKind == JsonValueKind.True) continue;
            var latest = await LatestAsync(conn, code, ct);
            if (latest is null)
            {
                // a type without a pack policy (retention "none stated") that now declares one gets version 1 from the registration call
                continue;
            }

            if (proposed is { } p && Same(latest, p)) continue;
            var currentFloor = latest.FloorValue is { } fv && latest.FloorUnit is { } fu ? new RetentionFloor(fv, fu) : null;
            RetentionFloor? proposedFloor = proposed is { } q && Int(q, "floor_value") is { } pv && Str(q, "floor_unit") is { } pu ? new RetentionFloor(pv, pu) : null;
            var verdict = RetentionFloorRule.Check(currentFloor, proposedFloor);
            if (!verdict.Allowed)
            {
                throw new PackContentRefusedException(RetentionFloorRule.Lowered, verdict.Message!,
                    [new PackProblem(context.FileName, path + (proposed is null ? string.Empty : ".floor_value"), verdict.Message!)]);
            }

            if (proposed is not { } next) continue; // no floor before and "none stated" now: nothing to version (default keep)
            // Run 12 Gate 4 (CSE-16, Developer ruling F1071): a period below its own floor is refused at load (the manifest validator says it too)
            if (PeriodBelowFloor(next))
            {
                const string message = "The retention period is shorter than the floor stated with it; a pack period never goes below its floor.";
                throw new PackContentRefusedException(PeriodBelowFloorCode, message, [new PackProblem(context.FileName, path + ".period_value", message)]);
            }

            var from = Date(next, "effective_from") is { } d && d > context.EffectiveFrom ? d : context.EffectiveFrom;
            var version = latest.Version + 1;
            // Run 13 R3 (M217): a record type's own retention is its slot 1 for every record (clock_slot 1, no class filter)
            await ExecAsync(conn, """
                INSERT INTO rules.retention_policy (org_id, id, record_type_id, period_value, period_unit, trigger_event, basis, source_citation, version, effective_from, scope,
                  pack_content_version_id, anchor_kind, anchor_event, anchor_event_b, anchor_link_relation, anchor_link_relation_b, source_floor_value, source_floor_unit,
                  clock_slot, applies_to_class_code, created_by, updated_by)
                SELECT NULL, uuidv7(), t.id, @period::integer, @unit::text, t.trigger_event, @basis::text, @cite::text, @version, @from::date, 'pack_default', @cv::uuid,
                  @kind::text, @event::text, @event_b::text, @rel::text, @rel_b::text, @floor::integer, @floor_unit::text, 1, NULL, @a, @a
                FROM rules.record_type t WHERE t.code = @code
                """, ct, ("period", Int(next, "period_value")), ("unit", Str(next, "period_unit")), ("basis", Str(next, "basis")), ("cite", Str(next, "citation")),
                ("version", version), ("from", from), ("cv", context.ContentVersionId), ("kind", Str(next, "anchor_kind") ?? "own_event"), ("event", Str(next, "anchor_event")),
                ("event_b", Str(next, "anchor_event_b")), ("rel", Str(next, "anchor_link_relation")), ("rel_b", Str(next, "anchor_link_relation_b")),
                ("floor", Int(next, "floor_value")), ("floor_unit", Str(next, "floor_unit")), ("code", code), ("a", context.Actor));
            await PackJobs.WriteAsync(conn, RecordTypePackEvents.PolicyVersionAdded, $"record_type:{code} policy_version:{version} pack:{context.PackCode} version:{context.Version}",
                context.Actor, ct);
        }
    }

    private sealed record Policy(int Version, int PeriodValue, string PeriodUnit, string Basis, string? Citation, int? FloorValue, string? FloorUnit, string AnchorKind,
        string? AnchorEvent);

    /// <summary>Run 12 Gate 4 (CSE-16, F1071): the refusal code of a pack retention period below its own floor.</summary>
    public const string PeriodBelowFloorCode = "retention_period_below_floor";

    /// <summary>Run 12 Gate 4 (CSE-16): the stated period ends before the stated floor (compared from one fixed day; day, month or year units).</summary>
    internal static bool PeriodBelowFloor(JsonElement r) // Run 13 Gate 4 (CS13-17): shared with the retention_policies key
    {
        static DateOnly? End(int? value, string? unit) => value is not { } v ? null : unit switch
        {
            "day" => Origin.AddDays(v),
            "month" => Origin.AddMonths(v),
            "year" => Origin.AddYears(v),
            _ => null,
        };
        return End(Int(r, "period_value"), Str(r, "period_unit")) is { } period && End(Int(r, "floor_value"), Str(r, "floor_unit")) is { } floor && period < floor;
    }

    private static readonly DateOnly Origin = new(2000, 1, 31);

    private static async Task<Policy?> LatestAsync(NpgsqlConnection conn, string code, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT p.version, p.period_value, p.period_unit, p.basis, p.source_citation, p.source_floor_value, p.source_floor_unit, p.anchor_kind, p.anchor_event
            FROM rules.retention_policy p JOIN rules.record_type t ON t.id = p.record_type_id
            WHERE t.code = @c AND p.org_id IS NULL AND p.scope = 'pack_default' AND p.clock_slot = 1 AND p.applies_to_class_code IS NULL ORDER BY p.version DESC LIMIT 1
            """, conn);
        cmd.Parameters.AddWithValue("c", code);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new Policy(r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetInt32(5),
            r.IsDBNull(6) ? null : r.GetString(6), r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8));
    }

    private static bool Same(Policy p, JsonElement r) =>
        Int(r, "period_value") == p.PeriodValue && Str(r, "period_unit") == p.PeriodUnit && Str(r, "basis") == p.Basis && Str(r, "citation") == p.Citation
        && Int(r, "floor_value") == p.FloorValue && Str(r, "floor_unit") == p.FloorUnit && (Str(r, "anchor_kind") ?? "own_event") == p.AnchorKind
        && Str(r, "anchor_event") == p.AnchorEvent;

    /// <summary>Run 12 Gate 4 (CSE-28): the refusal code of content naming a record type registered by another pack.</summary>
    public const string OtherPackTypeCode = "record_type_other_pack";

    /// <summary>
    /// Run 12 Gate 4 (CSE-28): a record type already registered by another pack (rules.record_type.pack_code) is not this pack's to change; the
    /// whole file is refused record_type_other_pack. An unregistered code, or one registered without a pack, is left to the registration rules.
    /// </summary>
    internal static async Task EnsureOwnTypeAsync(NpgsqlConnection conn, PackApplyContext context, string code, string path, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT pack_code FROM rules.record_type WHERE code = @c", conn);
        cmd.Parameters.AddWithValue("c", code);
        if (await cmd.ExecuteScalarAsync(ct) is string owner && owner != context.PackCode)
        {
            throw new PackContentRefusedException(OtherPackTypeCode, $"Record type {code} belongs to pack {owner}; a pack changes only its own record types.",
                [new PackProblem(context.FileName, path, $"names record type {code} of pack {owner}; a pack changes only its own record types")]);
        }
    }

    internal static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    internal static DateOnly? Date(JsonElement e, string name) =>
        Str(e, name) is { } s && DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    internal static async Task ExecAsync(NpgsqlConnection conn, string sql, CancellationToken ct, params (string Name, object? Value)[] p)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>
/// Run 12 R1b (S1, S5d; spec R1 sections 2.2, 2.3.4, 2.3.5; SAF-14 AC1): the record_layouts handler. A layout version is appended to
/// rules.record_type.layouts (append-only, the M114 trigger is the guard) with its effective date (the item's, else the file's) and the content
/// version; records.recordtype.layout_added once per new layout version. The same layout version again with the same fields is a no-op; with
/// other fields it is refused layout_changed_in_place; a field code never changes its kind (layout_kind_changed). current_layout_version moves
/// to the highest layout in force today. A lock_on_signing layout adds the closing status locked to the layout and the type (F501).
/// </summary>
public sealed class RecordLayoutsPackHandler(IClock clock) : IPackContentHandler
{
    public string Key => "record_layouts";

    public int Order => 50;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => [];

    public async Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var conn = (NpgsqlConnection)context.Connection;
        var i = -1;
        foreach (var layout in value.EnumerateArray())
        {
            i++;
            var path = $"record_layouts[{i}]";
            var code = layout.GetProperty("record_type_code").GetString()!;
            var layoutVersion = layout.GetProperty("layout_version").GetInt32();
            await RecordTypesPackHandler.EnsureOwnTypeAsync(conn, context, code, path + ".record_type_code", ct); // Run 12 Gate 4 (CSE-28)
            Guid id;
            string? stored;
            int? current;
            await using (var cmd = new NpgsqlCommand("SELECT id, layouts::text, current_layout_version FROM rules.record_type WHERE code = @c FOR UPDATE", conn))
            {
                cmd.Parameters.AddWithValue("c", code);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                    throw new PackContentRefusedException(RecordTypePackCodes.LayoutTypeUnknown, $"Layout {layoutVersion} names record type {code}, which is not registered.",
                        [new PackProblem(context.FileName, path + ".record_type_code", $"names record type {code}, which is not registered")]);
                id = r.GetGuid(0);
                stored = r.IsDBNull(1) ? null : r.GetString(1);
                current = r.IsDBNull(2) ? null : r.GetInt32(2);
            }

            var layouts = (stored is null ? null : JsonNode.Parse(stored) as JsonArray) ?? [];
            var fields = Fields(layout);
            var same = layouts.OfType<JsonObject>().FirstOrDefault(l => (int?)l["layout_version"] == layoutVersion);
            if (same is not null)
            {
                if (Fields(JsonDocument.Parse(same.ToJsonString()).RootElement).SequenceEqual(fields)) continue;
                throw new PackContentRefusedException(RecordTypePackCodes.LayoutChangedInPlace,
                    $"Layout {layoutVersion} of {code} is already loaded with other fields; a change needs a new layout_version.",
                    [new PackProblem(context.FileName, path + ".layout_version", $"layout {layoutVersion} of {code} is already loaded with other fields; give the change a new layout_version")]);
            }

            var known = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var l in layouts.OfType<JsonObject>())
            {
                foreach (var (fc, kind) in Fields(JsonDocument.Parse(l.ToJsonString()).RootElement)) known.TryAdd(fc, kind);
            }

            for (var j = 0; j < fields.Count; j++)
            {
                if (known.TryGetValue(fields[j].Code, out var was) && was != fields[j].Kind)
                    throw new PackContentRefusedException(RecordTypePackCodes.LayoutKindChanged, $"Field {fields[j].Code} of {code} was {was}; a layout never changes a field's kind.",
                        [new PackProblem(context.FileName, $"{path}.fields[{j}].kind", $"field {fields[j].Code} was {was} in an earlier layout; a layout never changes the kind of a field")]);
            }

            var locks = layout.TryGetProperty("lock_on_signing", out var los) && los.ValueKind == JsonValueKind.True;
            // Run 13 R2 (FLT-23): a layout naming its own locked_status (a closing status of its own) is locked in that status; no "locked" is added
            var ownLockedStatus = layout.TryGetProperty("locked_status", out var lst) && lst.ValueKind == JsonValueKind.String;
            // Run 12 Gate 4 (CSE-27; S5f, F501): a later layout of a type whose earlier layout locks on signing keeps the lock (records under the
            // new layout would otherwise never be locked by their final signature); refused layout_lock_removed, nothing stored
            if (!locks && layouts.OfType<JsonObject>().Any(l => l["lock_on_signing"] is JsonValue lv && lv.TryGetValue<bool>(out var b) && b))
            {
                throw new PackContentRefusedException(LayoutLockRemovedCode, $"Layout {layoutVersion} of {code} drops lock_on_signing; a later layout keeps the lock of the earlier ones.",
                    [new PackProblem(context.FileName, path + ".lock_on_signing", $"layout {layoutVersion} of {code} drops lock_on_signing, which an earlier layout sets")]);
            }

            var element = (JsonNode.Parse(layout.GetRawText()) as JsonObject)!;
            var effective = RecordTypesPackHandler.Date(layout, "effective_from") is { } d && d > context.EffectiveFrom ? d : context.EffectiveFrom;
            element["effective_from"] = effective.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            element["content_version"] = context.Version;
            element["pack_content_version_id"] = context.ContentVersionId.ToString();
            if (locks && !ownLockedStatus)
            {
                var statuses = element["statuses"] as JsonArray ?? [];
                if (!statuses.OfType<JsonObject>().Any(s => (string?)s["code"] == Data.Entities.Run12SafetyValues.LockedStatus))
                    statuses.Add(new JsonObject { ["code"] = Data.Entities.Run12SafetyValues.LockedStatus, ["label"] = "Locked", ["closing"] = true, ["requires_verb"] = null });
                element["statuses"] = statuses;
            }

            layouts.Add(element);
            var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
            var inForce = LayoutVersionResolver.InForce(layouts.OfType<JsonObject>().Select(l => new PackDatedVersion((int)l["layout_version"]!,
                DateOnly.ParseExact((string)l["effective_from"]!, "yyyy-MM-dd", CultureInfo.InvariantCulture))), today);
            await RecordTypesPackHandler.ExecAsync(conn, """
                UPDATE rules.record_type SET layouts = @l::jsonb, current_layout_version = @cur, updated_by = @a, row_version = row_version + 1 WHERE id = @id
                """, ct, ("l", layouts.ToJsonString()), ("cur", inForce ?? current), ("a", context.Actor), ("id", id));
            if (locks && !ownLockedStatus)
            {
                // the closing status locked (F501) joins the type's status list once, so a signed record can move to it
                await RecordTypesPackHandler.ExecAsync(conn, """
                    UPDATE rules.record_type SET status_list = coalesce(status_list, '[]'::jsonb) || jsonb_build_array(jsonb_build_object('code', @s::text, 'label', 'Locked', 'closing', true)),
                      updated_by = @a, row_version = row_version + 1
                    WHERE id = @id AND NOT coalesce(status_list @> jsonb_build_array(jsonb_build_object('code', @s::text)), false)
                    """, ct, ("s", Data.Entities.Run12SafetyValues.LockedStatus), ("a", context.Actor), ("id", id));
            }

            await PackJobs.WriteAsync(conn, RecordTypePackEvents.LayoutAdded, $"record_type:{code} layout:{layoutVersion} pack:{context.PackCode} version:{context.Version}",
                context.Actor, ct);
        }
    }

    /// <summary>Run 12 Gate 4 (CSE-27): the refusal code of a later layout dropping lock_on_signing.</summary>
    public const string LayoutLockRemovedCode = "layout_lock_removed";

    private static List<(string Code, string Kind)> Fields(JsonElement layout) =>
        layout.TryGetProperty("fields", out var fs) && fs.ValueKind == JsonValueKind.Array
            ? [.. fs.EnumerateArray().Select(f => (RecordTypesPackHandler.Str(f, "code") ?? string.Empty, RecordTypesPackHandler.Str(f, "kind") ?? string.Empty))]
            : [];
}

/// <summary>A platform job record written in the loader's transaction (F555: the catalog has no organization, so no tenant audit row).</summary>
internal static class PackJobs
{
    public static Task WriteAsync(NpgsqlConnection conn, string kind, string reference, Guid actor, CancellationToken ct) =>
        RecordTypesPackHandler.ExecAsync(conn, """
            INSERT INTO platform.platform_job_record (id, job_kind, status, queued_at, started_at, finished_at, attempts, related_ref, created_by, updated_by)
            VALUES (uuidv7(), @kind, 'succeeded', now(), now(), now(), 1, @ref, @a, @a)
            """, ct, ("kind", kind), ("ref", reference.Length <= 200 ? reference : reference[..200]), ("a", actor));
}
