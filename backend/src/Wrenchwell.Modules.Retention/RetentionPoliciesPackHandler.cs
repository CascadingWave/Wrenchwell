using System.Text.Json;
using Npgsql;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13 R3 (FL6, FL36; FLT-21, FLT-22; contract 4): the retention_policies handler. A pack adds pack_default policy slots to a registered record
/// type: a core type with no pack (work_order, inspection_record, inspection_instance) or one of its own types. Items {record_type, clock_slot 1 or
/// 2, applies_to_class_code?, period_value, period_unit, basis, citation, anchor_kind, anchor_event, anchor_link_relation?, floor_value?,
/// floor_unit?, effective_from?}. Each (type, slot, class filter) numbers its own versions (uq_retention_policy_slot_version, M217); the same item
/// again is a no-op; a changed one is version n+1 unless it lowers the stated floor (retention_floor_lowered). Every anchor is checked first: a
/// source not available yet refuses the whole file anchor_source_unavailable, a linked anchor without a registered relation anchor_relation_required.
/// The loader's job record: records.retentionpolicy.core_policy_added for a core type, records.retentionpolicy.pack_version_added for a pack type.
/// </summary>
public sealed class RetentionPoliciesPackHandler : IPackContentHandler
{
    public string Key => "retention_policies";

    public int Order => 45;

    private static readonly string[] Units = ["day", "month", "year"];
    private static readonly string[] Bases = ["regulation", "contract", "company_policy"];

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            yield return new PackProblem(fileName, path, "must be a list of retention policies");
            yield break;
        }

        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                yield return new PackProblem(fileName, at, "must be an object");
                continue;
            }

            if (RecordTypesPackHandler.Str(item, "record_type") is not { Length: > 0 }) yield return new PackProblem(fileName, at + ".record_type", "is required");
            if (RecordTypesPackHandler.Int(item, "clock_slot") is not (1 or 2)) yield return new PackProblem(fileName, at + ".clock_slot", "must be 1 or 2");
            if (RecordTypesPackHandler.Int(item, "period_value") is not > 0) yield return new PackProblem(fileName, at + ".period_value", "must be a positive whole number");
            if (RecordTypesPackHandler.Str(item, "period_unit") is not { } u || !Units.Contains(u)) yield return new PackProblem(fileName, at + ".period_unit", "must be day, month or year");
            if (RecordTypesPackHandler.Str(item, "basis") is not { } b || !Bases.Contains(b))
                yield return new PackProblem(fileName, at + ".basis", "must be regulation, contract or company_policy");
            if (RecordTypesPackHandler.Str(item, "citation") is not { Length: > 0 }) yield return new PackProblem(fileName, at + ".citation", "is required");
            if (RecordTypesPackHandler.Str(item, "applies_to_class_code") is { Length: > Data.Entities.Run13FleetR3Values.ClassCodeMax })
                yield return new PackProblem(fileName, at + ".applies_to_class_code", "is at most 120 characters");
            // Run 13 Gate 4 (CS13-17; Tier 1 candidate: retention of a regulated record): the floor rules of the record_types key (CSE-16): a floor is a
            // positive value with its unit, a regulation-basis policy states its floor, and the period never goes below the floor stated with it
            var floorValue = RecordTypesPackHandler.Int(item, "floor_value");
            var floorUnit = RecordTypesPackHandler.Str(item, "floor_unit");
            if ((floorValue is null) != (floorUnit is null)) yield return new PackProblem(fileName, at + ".floor_value", "floor_value and floor_unit are stated together");
            if (floorValue is <= 0) yield return new PackProblem(fileName, at + ".floor_value", "must be a positive whole number");
            if (floorUnit is not null && !Units.Contains(floorUnit)) yield return new PackProblem(fileName, at + ".floor_unit", "must be day, month or year");
            if (RecordTypesPackHandler.Str(item, "basis") == "regulation" && floorValue is null)
                yield return new PackProblem(fileName, at + ".floor_value", "a regulation-basis policy states its floor");
            if (RecordTypesPackHandler.PeriodBelowFloor(item))
                yield return new PackProblem(fileName, at + ".period_value", "the retention period is shorter than the floor stated with it");
        }
    }

    public async Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var conn = (NpgsqlConnection)context.Connection;
        var items = value.EnumerateArray().ToList();
        // every anchor first (the whole file is refused before anything is written)
        // Run 13 fix round 2 (nit, R3 review; known limitation, not changed here): the apply-time check reads anchor_event (and the relation of a
        // linked anchor) only; anchor_kind is not checked against the known kinds here (the database CHECK on rules.retention_policy refuses an
        // unknown one) and an item's anchor_event_b is neither checked nor stored by this handler (a later_of anchor from pack data is not supported yet)
        for (var i = 0; i < items.Count; i++)
        {
            var at = $"retention_policies[{i}]";
            var kind = RecordTypesPackHandler.Str(items[i], "anchor_kind") ?? "own_event";
            var ev = RecordTypesPackHandler.Str(items[i], "anchor_event");
            if (ev is not null && !RetentionAnchors.IsAvailable(ev))
            {
                var message = $"The anchor event {ev} is not available yet.";
                throw new PackContentRefusedException(PackRecordCodes.AnchorSourceUnavailable, message, [new PackProblem(context.FileName, at + ".anchor_event", message)]);
            }

            var relation = RecordTypesPackHandler.Str(items[i], "anchor_link_relation");
            if (kind == "linked_record_event" && (relation is null || !RetentionAnchors.IsRegisteredRelation(relation) || ev is null || !RetentionAnchors.PairsWithRelation(ev)))
            {
                const string message = "A linked anchor names its registered relation to the linked asset (for example work_order.asset) and an asset event.";
                throw new PackContentRefusedException(PackRecordCodes.AnchorRelationRequired, message, [new PackProblem(context.FileName, at + ".anchor_link_relation", message)]);
            }
        }

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var at = $"retention_policies[{i}]";
            var code = RecordTypesPackHandler.Str(item, "record_type")!;
            await RecordTypesPackHandler.EnsureOwnTypeAsync(conn, context, code, at + ".record_type", ct);
            string? owner;
            await using (var cmd = new NpgsqlCommand("SELECT coalesce(pack_code, '') FROM rules.record_type WHERE code = @c", conn))
            {
                cmd.Parameters.AddWithValue("c", code);
                if (await cmd.ExecuteScalarAsync(ct) is not string found)
                {
                    var message = $"Retention policy names record type {code}, which is not registered.";
                    throw new PackContentRefusedException(RecordTypePackCodes.LayoutTypeUnknown, message, [new PackProblem(context.FileName, at + ".record_type", message)]);
                }

                owner = found.Length == 0 ? null : found;
            }

            var slot = (short)RecordTypesPackHandler.Int(item, "clock_slot")!.Value;
            var cls = RecordTypesPackHandler.Str(item, "applies_to_class_code");
            var period = RecordTypesPackHandler.Int(item, "period_value")!.Value;
            var unit = RecordTypesPackHandler.Str(item, "period_unit")!;
            var kind = RecordTypesPackHandler.Str(item, "anchor_kind") ?? "own_event";
            var ev = RecordTypesPackHandler.Str(item, "anchor_event");
            // Run 15 R8 (FDA-50; spec 3.2, O1): a linked anchor is compared with the latest version of the SAME alternative (its anchor event), so the
            // use-ended alternatives of one slot (retired, disposed, an attribute date) each keep their own versions; the version number stays unique
            // per slot and class (uq_retention_policy_slot_version)
            var alternative = kind == Data.Entities.RetentionAnchorKinds.LinkedRecordEvent ? ev : null;
            var latest = await LatestAsync(conn, code, slot, cls, ct, alternative);
            var relation = RecordTypesPackHandler.Str(item, "anchor_link_relation");
            var floorValue = RecordTypesPackHandler.Int(item, "floor_value");
            var floorUnit = RecordTypesPackHandler.Str(item, "floor_unit");
            var cite = RecordTypesPackHandler.Str(item, "citation");
            var basis = RecordTypesPackHandler.Str(item, "basis")!;
            // Run 13 Gate 4 (CS13-17): a period below its own floor is refused at load, as the record_types key refuses it (CSE-16, F1071)
            if (RecordTypesPackHandler.PeriodBelowFloor(item))
            {
                const string message = "The retention period is shorter than the floor stated with it; a pack period never goes below its floor.";
                throw new PackContentRefusedException(RecordTypesPackHandler.PeriodBelowFloorCode, message, [new PackProblem(context.FileName, at + ".period_value", message)]);
            }
            if (latest is not null && latest.Period == period && latest.Unit == unit && latest.Kind == kind && latest.Event == ev && latest.Relation == relation
                && latest.FloorValue == floorValue && latest.FloorUnit == floorUnit && latest.Citation == cite && latest.Basis == basis)
                continue;
            if (latest is not null)
            {
                var verdict = RetentionFloorRule.Check(latest.FloorValue is { } fv && latest.FloorUnit is { } fu ? new RetentionFloor(fv, fu) : null,
                    floorValue is { } pv && floorUnit is { } pu ? new RetentionFloor(pv, pu) : null);
                if (!verdict.Allowed)
                    throw new PackContentRefusedException(RetentionFloorRule.Lowered, verdict.Message!, [new PackProblem(context.FileName, at + ".floor_value", verdict.Message!)]);
            }

            var version = (await MaxVersionAsync(conn, code, slot, cls, ct) ?? 0) + 1;
            var from = RecordTypesPackHandler.Date(item, "effective_from") is { } d && d > context.EffectiveFrom ? d : context.EffectiveFrom;
            await RecordTypesPackHandler.ExecAsync(conn, """
                INSERT INTO rules.retention_policy (org_id, id, record_type_id, period_value, period_unit, trigger_event, basis, source_citation, version, effective_from, scope,
                  pack_content_version_id, anchor_kind, anchor_event, anchor_link_relation, source_floor_value, source_floor_unit, clock_slot, applies_to_class_code, created_by, updated_by)
                SELECT NULL, uuidv7(), t.id, @period, @unit, t.trigger_event, @basis, @cite, @version, @from::date, 'pack_default', @cv::uuid, @kind, @event, @rel, @floor::integer,
                  @floor_unit::text, @slot, @cls::text, @a, @a
                FROM rules.record_type t WHERE t.code = @code
                """, ct, ("period", period), ("unit", unit), ("basis", basis), ("cite", cite), ("version", version), ("from", from), ("cv", context.ContentVersionId),
                ("kind", kind), ("event", ev), ("rel", relation), ("floor", floorValue), ("floor_unit", floorUnit), ("slot", slot), ("cls", cls), ("code", code), ("a", context.Actor));
            var job = owner is null ? FleetMaintenanceEvents.CorePolicyAdded : RecordTypePackEvents.PolicyVersionAdded;
            await PackJobs.WriteAsync(conn, job, $"record_type:{code} slot:{slot} class:{cls ?? "-"} policy_version:{version} pack:{context.PackCode} version:{context.Version}",
                context.Actor, ct);
        }
    }

    private sealed record Latest(int Version, int Period, string Unit, string Kind, string? Event, string? Relation, int? FloorValue, string? FloorUnit, string? Citation, string Basis);

    /// <summary>Run 15 R8: the highest pack_default version of (type, slot, class filter) over every alternative (the next version number), or null.</summary>
    private static async Task<int?> MaxVersionAsync(NpgsqlConnection conn, string code, short slot, string? cls, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT max(p.version) FROM rules.retention_policy p JOIN rules.record_type t ON t.id = p.record_type_id
            WHERE t.code = @c AND p.org_id IS NULL AND p.scope = 'pack_default' AND p.clock_slot = @s AND p.applies_to_class_code IS NOT DISTINCT FROM @cls::text
            """, conn);
        cmd.Parameters.AddWithValue("c", code);
        cmd.Parameters.AddWithValue("s", slot);
        cmd.Parameters.AddWithValue("cls", (object?)cls ?? DBNull.Value);
        return await cmd.ExecuteScalarAsync(ct) is int n ? n : null;
    }

    /// <summary>
    /// The latest pack_default version of (type, slot, class filter); Run 15 R8: for a linked anchor only that alternative's versions
    /// (<paramref name="alternative"/> = its anchor event), for any other item only the non-linked versions (the built comparison).
    /// </summary>
    private static async Task<Latest?> LatestAsync(NpgsqlConnection conn, string code, short slot, string? cls, CancellationToken ct, string? alternative = null)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT p.version, p.period_value, p.period_unit, p.anchor_kind, p.anchor_event, p.anchor_link_relation, p.source_floor_value, p.source_floor_unit, p.source_citation, p.basis
            FROM rules.retention_policy p JOIN rules.record_type t ON t.id = p.record_type_id
            WHERE t.code = @c AND p.org_id IS NULL AND p.scope = 'pack_default' AND p.clock_slot = @s AND p.applies_to_class_code IS NOT DISTINCT FROM @cls::text
              AND CASE WHEN @alt::text IS NULL THEN p.anchor_kind <> 'linked_record_event' ELSE p.anchor_kind = 'linked_record_event' AND p.anchor_event = @alt::text END
            ORDER BY p.version DESC LIMIT 1
            """, conn);
        cmd.Parameters.AddWithValue("c", code);
        cmd.Parameters.AddWithValue("s", slot);
        cmd.Parameters.AddWithValue("cls", (object?)cls ?? DBNull.Value);
        cmd.Parameters.AddWithValue("alt", (object?)alternative ?? DBNull.Value);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new Latest(r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5),
            r.IsDBNull(6) ? null : r.GetInt32(6), r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8), r.GetString(9));
    }
}
