using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13 R3 (FL6, FL36; FLT-21, FLT-22; contract 4, 5; seam P6): the two-clock retention pass. A record type with slot policies (a policy of clock
/// slot 2, a policy with a class filter, or one anchored on a field date pack_record.field:&lt;code&gt;) is evaluated here, over its own table (a
/// pack record type, or the core work_order, inspection_record and inspection_instance), never by the close-time stamper. For each record and each
/// slot whose policy applies (the class filter reads the pack class code of the record's assets): the anchor date (site-local) is stamped once in
/// rules.retention_anchor_stamp with records.retentionstamp.anchored in the same unit of work (a later anchor date moves the stamp later, never
/// earlier); the effective end (the longest of the slot end dates) becomes rules.retention_stamp.retain_until only when EVERY applicable slot is
/// anchored (a vehicle in service: "no end date", never eligible) and only ever grows. Idempotent: a rerun writes no second stamp and no second row.
/// The acknowledgment of a shorter organization setting (rules.retention_acknowledgment) is per record type, not per slot (it replaces the floor
/// policy it names in slot 1). Generic: no pack, record type or class code is named here.
/// </summary>
public sealed class RetentionSlotPass(AppDbContext db, IAuditWriter audit, IClock clock, IActorContext actor) : IRetentionSlots
{
    private const string PackRecordTable = "app.pack_record";
    private const string WorkOrderTable = "app.work_order";
    private const string InspectionRecordTable = "app.inspection_record";
    private const string InspectionInstanceTable = "app.inspection_instance";

    /// <summary>Run 14 R6 (REF-64, spec 3.1 and 3.2): the asset itself as a target (class-filtered policies only: the target's class is its own class).</summary>
    private const string AssetTable = "app.asset";

    /// <summary>Run 15 R8 (FDA-49, FDA-50): the core calibration record (its instrument is the linked asset; class-filtered policies read its class).</summary>
    private const string CalibrationRecordTable = "app.calibration_record";
    private const string PackRecordEntity = "pack_record";

    /// <summary>A policy the slot pass evaluates (and the close-time stamper leaves alone).</summary>
    public static bool IsSlotPolicy(RetentionPolicy p) =>
        p.ClockSlot != Run13FleetR3Values.SlotRecord || p.AppliesToClassCode is not null || RetentionAnchors.FieldCode(p.AnchorEvent) is not null
        || RetentionAnchors.AttributeCode(p.AnchorEvent) is not null // Run 14 R6 (REF-64): an attribute-date anchor is evaluated here too
        // Run 15 R8 (FDA-49-AC1, spec 3.2): an own anchor on the record's creation (the prepared date) of a type whose trigger is another event
        // (closed): the date exists from the start, so the pass stamps the record while it is still open (never the close-time stamper's later date)
        || (p.AnchorKind == RetentionAnchorKinds.OwnEvent && p.AnchorEvent == RetentionAnchors.Created && p.TriggerEvent != RetentionAnchors.Created);

    private sealed record Target(Guid Id, Guid SiteId, IReadOnlyList<Guid> Assets, IReadOnlyDictionary<string, string> Fields, DateTimeOffset CreatedAt, DateTimeOffset? ClosedAt);

    private sealed record SlotOutcome(int Slot, RetentionPolicy Policy, string AnchorEvent, DateOnly? AnchorDate, DateOnly? EndDate);

    // ------------------------------------------------------------------------------------------------ the pass

    /// <summary>Runs the pass for the organization in the caller's unit of work; the number of stamps written or moved.</summary>
    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var policies = await InForceAsync(today, ct);
        var typeIds = policies.Where(IsSlotPolicy).Select(p => p.RecordTypeId).Distinct().ToList();
        var written = 0;
        foreach (var typeId in typeIds)
        {
            var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == typeId, ct);
            var mine = policies.Where(p => p.RecordTypeId == typeId).ToList();
            foreach (var target in await TargetsAsync(type, mine, ct))
                written += await EvaluateAsync(org, type, mine, target, ct);
        }

        return written;
    }

    /// <summary>The approved policies in force on the date (an acknowledged shorter override replaces the floor policy it names, PEN-15).</summary>
    private async Task<List<RetentionPolicy>> InForceAsync(DateOnly on, CancellationToken ct)
    {
        var candidates = await db.Set<RetentionPolicy>().AsNoTracking().Where(p => p.EffectiveFrom <= on && (p.EffectiveTo == null || p.EffectiveTo > on)).ToListAsync(ct);
        var acks = await db.Set<RetentionAcknowledgment>().AsNoTracking().Where(a => a.Status == RetentionAcknowledgmentStates.Applied && a.EffectiveFrom <= on)
            .Select(a => new { a.FloorPolicyId, a.PolicyId }).ToListAsync(ct);
        var replaced = acks.Where(a => candidates.Any(c => c.Id == a.PolicyId)).Select(a => a.FloorPolicyId).ToHashSet();
        return [.. candidates.Where(c => !replaced.Contains(c.Id))];
    }

    /// <summary>
    /// The latest version per scope and owner of each slot and class filter (the M217 version key). Run 15 R8 (FDA-50, spec 3.2; O1): a linked
    /// anchor (linked_record_event) is versioned per anchor event, so the use-ended alternatives of one slot (asset.retired, asset.disposed, an
    /// asset attribute date) each keep their latest version side by side (see <see cref="OutcomesAsync"/> for how they combine).
    /// </summary>
    private static IEnumerable<RetentionPolicy> Latest(IEnumerable<RetentionPolicy> policies) =>
        policies.GroupBy(p => (p.Scope, p.OrgId, p.ClockSlot, p.AppliesToClassCode, AlternativeKey(p))).Select(g => g.OrderByDescending(p => p.Version).First());

    /// <summary>Run 15 R8 (FDA-50): the anchor event of a linked anchor (its alternatives are told apart by the event), else null.</summary>
    internal static string? AlternativeKey(RetentionPolicy p) => p.AnchorKind == RetentionAnchorKinds.LinkedRecordEvent ? p.AnchorEvent : null;

    /// <summary>
    /// Run 13 fix round 2 (B2, seam X1 of FleetFix2Tests): the number of records the last target read of this instance produced (a
    /// test-visible counter of the unit of work; nothing reads it in production).
    /// </summary>
    public int TargetRowsRead { get; private set; }

    /// <summary>The records of the type the pass evaluates; <paramref name="only"/> narrows the read to that one record (the record and banner reads, B2).</summary>
    private async Task<List<Target>> TargetsAsync(RecordType type, IReadOnlyList<RetentionPolicy> policies, CancellationToken ct, Guid? only = null)
    {
        var found = await TargetsCoreAsync(type, policies, only, ct);
        TargetRowsRead = found.Count;
        return found;
    }

    private async Task<List<Target>> TargetsCoreAsync(RecordType type, IReadOnlyList<RetentionPolicy> policies, Guid? only, CancellationToken ct)
    {
        var classCodes = policies.Select(p => p.AppliesToClassCode).OfType<string>().Distinct().ToList();
        var onlyClassed = policies.All(p => p.AppliesToClassCode is not null);
        switch (type.TableName)
        {
            case PackRecordTable:
            {
                var rows = await db.Set<PackRecord>().AsNoTracking().Where(r => r.RecordTypeId == type.Id && (only == null || r.Id == only))
                    .Select(r => new { r.Id, r.SiteId, r.AssetId, r.Fields, r.CreatedAt, r.ClosedAt }).ToListAsync(ct);
                // Run 13 Gate 4 (CS13-18; retention figure): a field-date anchor reads the effective record: its field_change addenda applied in order
                // (a corrected inspection date moves the anchor), as RetentionAnchors does for the qualification end
                var ids = rows.Select(r => r.Id).ToList();
                var changes = (await db.Set<PackRecordAddendum>().AsNoTracking()
                        .Where(a => ids.Contains(a.PackRecordId) && a.Kind == PackAddendumKinds.FieldChange && a.FieldCode != null)
                        .Select(a => new { a.PackRecordId, a.Seq, a.FieldCode, a.NewValue }).ToListAsync(ct))
                    .GroupBy(a => a.PackRecordId).ToDictionary(g => g.Key, g => g.OrderBy(a => a.Seq).ToList());
                Dictionary<string, string> Effective(Guid id, string json)
                {
                    var fields = Fields(json);
                    foreach (var a in changes.GetValueOrDefault(id) ?? [])
                    {
                        if (a.NewValue is null || System.Text.Json.JsonSerializer.Deserialize<string?>(a.NewValue) is not { } v) fields.Remove(a.FieldCode!);
                        else fields[a.FieldCode!] = v;
                    }

                    return fields;
                }

                return [.. rows.Select(r => new Target(r.Id, r.SiteId, r.AssetId is { } a ? [a] : [], Effective(r.Id, r.Fields), r.CreatedAt, r.ClosedAt))];
            }

            case WorkOrderTable:
            {
                var lines = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => only == null || l.WorkOrderId == only).Select(l => new { l.WorkOrderId, l.AssetId }).ToListAsync(ct);
                var byOrder = lines.GroupBy(l => l.WorkOrderId).ToDictionary(g => g.Key, g => g.Select(l => l.AssetId).Distinct().ToList());
                var q = db.Set<WorkOrder>().AsNoTracking().Where(w => only == null || w.Id == only);
                var rows = await q.Select(w => new { w.Id, w.SiteId, w.CreatedAt, w.FirstClosedAt }).ToListAsync(ct);
                var result = rows.Select(r => new Target(r.Id, r.SiteId, byOrder.GetValueOrDefault(r.Id) ?? [], new Dictionary<string, string>(), r.CreatedAt, r.FirstClosedAt)).ToList();
                return onlyClassed ? await WithClassAsync(result, classCodes, ct) : result;
            }

            case InspectionInstanceTable:
            {
                var rows = await db.Set<InspectionInstance>().AsNoTracking().Where(x => only == null || x.Id == only).Select(x => new { x.Id, x.SiteId, x.AssetId, x.CreatedAt, x.SealedAt }).ToListAsync(ct);
                var result = rows.Select(r => new Target(r.Id, r.SiteId, r.AssetId is { } a ? [a] : [], new Dictionary<string, string>(), r.CreatedAt, r.SealedAt)).ToList();
                return onlyClassed ? await WithClassAsync(result, classCodes, ct) : result;
            }

            case InspectionRecordTable:
            {
                var rows = await (from x in db.Set<InspectionRecord>().AsNoTracking()
                                  join w in db.Set<WorkOrder>().AsNoTracking() on x.WorkOrderId equals w.Id
                                  where only == null || x.Id == only
                                  select new { x.Id, w.SiteId, x.AssetId, x.CreatedAt }).ToListAsync(ct);
                var result = rows.Select(r => new Target(r.Id, r.SiteId, r.AssetId is { } a ? [a] : [], new Dictionary<string, string>(), r.CreatedAt, (DateTimeOffset?)r.CreatedAt))
                    .ToList();
                return onlyClassed ? await WithClassAsync(result, classCodes, ct) : result;
            }

            case CalibrationRecordTable:
            {
                // Run 15 R8 (FDA-49, FDA-50; spec 3.2, 3.2.1): the calibration records (core type) with their instrument as the linked asset, the
                // site above the instrument's location, created at the record's created_at and closed at its approval
                var rows = await db.Database.SqlQuery<CalibrationTargetRow>($"""
                    SELECT r.id AS "Id", s.id AS "SiteId", r.asset_id AS "AssetId", r.created_at AS "CreatedAt", r.approved_at AS "ClosedAt"
                    FROM app.calibration_record r
                    JOIN app.asset a ON a.org_id = r.org_id AND a.id = r.asset_id
                    JOIN app.location_closure lc ON lc.org_id = a.org_id AND lc.descendant_id = a.location_id
                    JOIN app.site s ON s.org_id = lc.org_id AND s.id = lc.ancestor_id
                    WHERE {only}::uuid IS NULL OR r.id = {only}::uuid
                    """).ToListAsync(ct);
                var result = rows.Select(r => new Target(r.Id, r.SiteId, [r.AssetId], new Dictionary<string, string>(), r.CreatedAt, r.ClosedAt)).ToList();
                return onlyClassed ? await WithClassAsync(result, classCodes, ct) : result;
            }

            case AssetTable when onlyClassed && classCodes.Count > 0:
            {
                // Run 14 R6 (REF-64; spec 11 risk 5): only the assets of the policies' classes are read (one query, indexed by class), each at its site
                var codes = classCodes.ToArray();
                var rows = await db.Database.SqlQuery<AssetTargetRow>($"""
                    SELECT a.id AS "Id", r.id AS "SiteId", a.created_at AS "CreatedAt"
                    FROM app.asset a JOIN app.asset_class c ON c.org_id = a.org_id AND c.id = a.asset_class_id
                    JOIN app.location_closure lc ON lc.org_id = a.org_id AND lc.descendant_id = a.location_id
                    JOIN app.location_node r ON r.org_id = lc.org_id AND r.id = lc.ancestor_id AND r.is_root
                    WHERE c.pack_item_code = ANY({codes})
                    """).ToListAsync(ct);
                return [.. rows.Where(r => only == null || r.Id == only).Select(r => new Target(r.Id, r.SiteId, [r.Id], new Dictionary<string, string>(), r.CreatedAt, null))];
            }

            default:
                return []; // a table the pass does not read keeps its records (fail keep)
        }
    }

    private sealed class CalibrationTargetRow
    {
        public Guid Id { get; set; }

        public Guid SiteId { get; set; }

        public Guid AssetId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public DateTimeOffset? ClosedAt { get; set; }
    }

    private sealed class AssetTargetRow
    {
        public Guid Id { get; set; }

        public Guid SiteId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
    }

    /// <summary>Only the records with an asset of one of the class codes (a core table holds every order of the organization).</summary>
    private async Task<List<Target>> WithClassAsync(List<Target> targets, IReadOnlyList<string> classCodes, CancellationToken ct)
    {
        var assets = targets.SelectMany(t => t.Assets).Distinct().ToList();
        if (assets.Count == 0) return [];
        var classed = (await ClassCodesAsync(assets, ct)).Where(p => classCodes.Contains(p.Value)).Select(p => p.Key).ToHashSet();
        return [.. targets.Where(t => t.Assets.Any(classed.Contains))];
    }

    private async Task<Dictionary<Guid, string>> ClassCodesAsync(IReadOnlyCollection<Guid> assets, CancellationToken ct)
    {
        var rows = await (from a in db.Set<Asset>().AsNoTracking()
                          join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                          where assets.Contains(a.Id) && c.PackItemCode != null
                          select new { a.Id, Code = c.PackItemCode! }).ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => r.Code);
    }

    private static Dictionary<string, string> Fields(string json)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return result;
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString())) result[p.Name] = p.Value.GetString()!;
        }

        return result;
    }

    /// <summary>One record: its slot outcomes, the new or moved slot stamps (each audited) and the effective end once every applicable slot is anchored.</summary>
    private async Task<int> EvaluateAsync(Guid org, RecordType type, IReadOnlyList<RetentionPolicy> policies, Target target, CancellationToken ct)
    {
        var outcomes = await OutcomesAsync(type, policies, target, ct);
        if (outcomes.Count == 0) return 0;
        var stamps = await db.Set<RetentionAnchorStamp>().Where(s => s.RecordTypeId == type.Id && s.RecordId == target.Id).ToListAsync(ct);
        var entity = type.TableName == PackRecordTable ? PackRecordEntity : type.Code;
        var me = actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;
        var written = 0;
        var auditedSlots = new List<SlotOutcome>();
        foreach (var o in outcomes.Where(o => o.AnchorDate is not null))
        {
            var existing = stamps.SingleOrDefault(s => s.ClockSlot == o.Slot);
            if (existing is null)
            {
                // Run 13 fix round 2 (nit, R3 review): no 23505 race to handle here: the pass runs under the organization's pass advisory lock
                // (RetentionService.RunEligibilityAsync), so uq_retention_anchor_stamp_slot is a backstop only
                var stamp = new RetentionAnchorStamp
                {
                    OrgId = org, Id = Ids.New(), RecordTypeId = type.Id, RecordId = target.Id, ClockSlot = (short)o.Slot, AnchorEvent = o.AnchorEvent, AnchorDate = o.AnchorDate!.Value,
                    StampedAt = clock.UtcNow, CreatedBy = me, UpdatedBy = me,
                };
                db.Add(stamp);
                await db.SaveChangesAsync(ct);
                stamps.Add(stamp);
            }
            else if (o.AnchorDate > existing.AnchorDate && existing.AnchorEvent == o.AnchorEvent)
            {
                existing.AnchorDate = o.AnchorDate.Value; // a corrected anchor later than the stamped one (WW002 refuses earlier)
                existing.UpdatedBy = me;
                await db.SaveChangesAsync(ct);
            }
            else
            {
                continue;
            }

            auditedSlots.Add(o);
            written++;
        }

        // the effective end: only when every applicable slot is anchored (FLT-21-AC1: an order of a vehicle in service has no end date)
        DateOnly? until = null;
        SlotOutcome? longest = null;
        if (outcomes.All(o => o.EndDate is not null))
        {
            longest = outcomes.OrderByDescending(o => o.EndDate).First();
            until = longest.EndDate;
        }

        DateOnly? before = null;
        var raised = false;
        if (until is { } end && longest is not null)
        {
            var current = await db.Set<RetentionStamp>().SingleOrDefaultAsync(s => s.RecordTypeId == type.Id && s.RecordId == target.Id, ct);
            var triggerAt = new DateTimeOffset(longest.AnchorDate!.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            if (current is null)
            {
                db.Add(new RetentionStamp
                {
                    OrgId = org, Id = Ids.New(), RecordTypeId = type.Id, RecordId = target.Id, TriggerOccurredAt = triggerAt, PolicyId = longest.Policy.Id,
                    PolicyVersion = longest.Policy.Version, RetainUntil = end, StampedAt = clock.UtcNow, CreatedBy = me, UpdatedBy = me,
                });
                await db.SaveChangesAsync(ct);
                raised = true;
            }
            else if (end > current.RetainUntil)
            {
                before = current.RetainUntil;
                current.RetainUntil = end; // only grows (tg_retention_stamp_monotonic)
                current.PolicyId = longest.Policy.Id;
                current.PolicyVersion = longest.Policy.Version;
                current.UpdatedBy = me;
                await db.SaveChangesAsync(ct);
                raised = true;
            }
        }

        foreach (var o in auditedSlots)
        {
            await audit.WriteAsync(new AuditEntry(RetentionEvents.StampAnchored, entity, target.Id, null,
                new
                {
                    record_type = type.Code, record_id = target.Id, clock_slot = o.Slot, anchor_event = o.AnchorEvent, anchor_date = o.AnchorDate, end_date = o.EndDate,
                    policy_id = o.Policy.Id, policy_version = o.Policy.Version, retain_until = until,
                }, null, SiteId: target.SiteId), ct);
        }

        if (raised && auditedSlots.Count == 0)
        {
            // an end raised by a newer policy version with no new anchor: its own row (the change is never silent)
            await audit.WriteAsync(new AuditEntry(RetentionEvents.StampAnchored, entity, target.Id, before is null ? null : new { retain_until = before },
                new { record_type = type.Code, record_id = target.Id, retain_until = until, policy_id = longest!.Policy.Id, policy_version = longest.Policy.Version }, null,
                SiteId: target.SiteId), ct);
        }

        return written;
    }

    /// <summary>
    /// Run 15 R6 (F1694; Tier 1 candidate: a displayed retention end must match its definition): the latest version of each policy that applies to
    /// the record's class (a class-filtered policy applies only to a record with an asset of that class). The ONE class filter of the stamping
    /// pass (<see cref="OutcomesAsync"/>), of <see cref="AppliesAsync"/> and of the read (<see cref="SlotsAsync"/>): a policy of another class
    /// (an HVAC refrigerant_appliance policy) never decides a vehicle work order's slot end. A record the pass does not read has no class.
    /// </summary>
    private async Task<List<RetentionPolicy>> ApplicableAsync(IEnumerable<RetentionPolicy> policies, Target? target, CancellationToken ct)
    {
        var codes = target is null || target.Assets.Count == 0
            ? new HashSet<string>()
            : (await ClassCodesAsync(target.Assets, ct)).Values.ToHashSet(StringComparer.Ordinal);
        var latest = await WithoutDroppedAlternativesAsync([.. Latest(policies)], ct);
        return latest.Where(p => p.AppliesToClassCode is null || codes.Contains(p.AppliesToClassCode)).ToList();
    }

    /// <summary>
    /// Run 16 R4 (FX16-18, C11, conservative: never shorten from a stale rule): a pack-sourced use-ended alternative (linked_record_event) decides a
    /// slot only while the LATEST content of its pack still declares it (retention_policies item of the same record type, clock slot, class and
    /// anchor event). The loader writes no new row for an unchanged item, so the content itself is read, never the highest content version present
    /// among the policy rows. A dropped alternative's row is never edited or deleted (stamps keep their policy and version); organization-written
    /// alternatives (no content version) are kept as today.
    /// </summary>
    private async Task<List<RetentionPolicy>> WithoutDroppedAlternativesAsync(List<RetentionPolicy> policies, CancellationToken ct)
    {
        var linked = policies.Where(p => p.AnchorKind == RetentionAnchorKinds.LinkedRecordEvent && p.PackContentVersionId is not null).ToList();
        if (linked.Count == 0) return policies;
        var versionIds = linked.Select(p => p.PackContentVersionId!.Value).Distinct().ToList();
        var packOf = await db.Set<PackContentVersion>().AsNoTracking().Where(v => versionIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.PackId, ct);
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        // OR20 (conservative): null = the pack's latest content could not be resolved (no version effective yet, unreadable content, no
        // retention_policies array): then NONE of its alternatives is dropped (never shorten on missing evidence); malformed items are skipped
        var declared = new Dictionary<Guid, HashSet<string>?>();
        foreach (var pack in packOf.Values.Distinct())
        {
            var latestId = await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.PackId == pack && v.EffectiveFrom <= today)
                .OrderByDescending(v => v.EffectiveFrom).ThenByDescending(v => v.CreatedAt).Select(v => (Guid?)v.Id).FirstOrDefaultAsync(ct);
            HashSet<string>? keys = null;
            if (latestId is { } lid && await db.Database.SqlQuery<string>($"SELECT content::text AS \"Value\" FROM platform.pack_content_version WHERE id = {lid}")
                    .FirstOrDefaultAsync(ct) is { } text
                && (ParseOrNull(text) as System.Text.Json.Nodes.JsonObject)?["retention_policies"] is System.Text.Json.Nodes.JsonArray items) // OR43: a non-object root is unresolved
            {
                keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var node in items)
                {
                    // OR42 (conservative): a non-object entry or a non-text anchor_kind is malformed content: keys null, every alternative is kept
                    if (node is not System.Text.Json.Nodes.JsonObject i || !TextOrAbsent(i, "anchor_kind"))
                    {
                        keys = null;
                        break;
                    }

                    if (Wrenchwell.Data.JsonText.StringOrNull(i, "anchor_kind") != RetentionAnchorKinds.LinkedRecordEvent) continue;
                    // OR34 (conservative): a present but malformed item (a non-number clock_slot, a non-text record_type, class or event) makes the
                    // pack's latest content unreadable for this rule: keys null, so EVERY alternative of the pack is kept (never shorten)
                    var slot = i["clock_slot"] is null ? 1 : i["clock_slot"] is System.Text.Json.Nodes.JsonValue sv && sv.TryGetValue<int>(out var n) ? n : (int?)null;
                    if (slot is null || !TextOrAbsent(i, "record_type") || !TextOrAbsent(i, "applies_to_class_code") || !TextOrAbsent(i, "anchor_event"))
                    {
                        keys = null;
                        break;
                    }

                    keys.Add(AlternativeIdentity(Wrenchwell.Data.JsonText.StringOrNull(i, "record_type"), slot.Value, Wrenchwell.Data.JsonText.StringOrNull(i, "applies_to_class_code"),
                        Wrenchwell.Data.JsonText.StringOrNull(i, "anchor_event")));
                }
            }

            declared[pack] = keys;
        }

        var typeIds = linked.Select(p => p.RecordTypeId).Distinct().ToList();
        var typeCodes = await db.Set<RecordType>().AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Code, ct);
        return [.. policies.Where(p => !linked.Contains(p)
            || !packOf.TryGetValue(p.PackContentVersionId!.Value, out var pk) // SR-1: an unresolved content version keeps the policy (never shorten)
            || (declared[pk] is not { } dk || dk.Contains(
                AlternativeIdentity(typeCodes.GetValueOrDefault(p.RecordTypeId), p.ClockSlot, p.AppliesToClassCode, p.AnchorEvent))))];
    }

    /// <summary>OR34: the member is absent, null or a text (anything else is malformed).</summary>
    private static bool TextOrAbsent(System.Text.Json.Nodes.JsonObject item, string key) =>
        item[key] is null || Wrenchwell.Data.JsonText.StringOrNull(item, key) is not null;

    private static System.Text.Json.Nodes.JsonNode? ParseOrNull(string text)
    {
        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(text);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string AlternativeIdentity(string? recordType, int slot, string? classCode, string? anchorEvent) => $"{recordType}|{slot}|{classCode}|{anchorEvent}";

    /// <summary>The applicable slots of a record (class filter), each with the longest policy's anchor and end; a slot with a missing anchor has no dates.</summary>
    private async Task<List<SlotOutcome>> OutcomesAsync(RecordType type, IReadOnlyList<RetentionPolicy> policies, Target target, CancellationToken ct)
    {
        var applicable = await ApplicableAsync(policies, target, ct);
        if (!applicable.Any(IsSlotPolicy)) return []; // only the slot policies bring a record into this pass
        var zone = await ZoneAsync(target.SiteId, ct);
        var result = new List<SlotOutcome>();
        foreach (var slot in applicable.GroupBy(p => (int)p.ClockSlot).OrderBy(g => g.Key))
        {
            SlotOutcome? best = null;
            var missing = false;
            // Run 15 R8 (FDA-50; spec 3.2; O1, recorded): the linked anchors of one slot and one class filter are ALTERNATIVES of one event ("use
            // ended": retired, disposed or the asset's use-discontinued date): the slot is anchored by the EARLIEST alternative that has happened
            // and is missing only while none has. Every other policy of the slot keeps the built rule (each must be anchored; the longest end wins).
            var units = slot.Where(p => AlternativeKey(p) is null).Select(p => (IReadOnlyList<RetentionPolicy>)[p])
                .Concat(slot.Where(p => AlternativeKey(p) is not null).GroupBy(p => p.AppliesToClassCode).Select(g => (IReadOnlyList<RetentionPolicy>)[.. g]));
            foreach (var unit in units)
            {
                SlotOutcome? pick = null;
                foreach (var p in unit)
                {
                    var ev = p.AnchorEvent ?? type.TriggerEvent;
                    if (await AnchorAsync(type, p, ev, target, zone, ct) is not { } anchor) continue;
                    if (pick?.AnchorDate is { } earlier && earlier <= anchor) continue;
                    pick = new SlotOutcome(slot.Key, p, ev, anchor, RetentionStamper.RetainUntil(anchor, p.PeriodValue, p.PeriodUnit));
                }

                if (pick is null)
                {
                    missing = true;
                    best ??= new SlotOutcome(slot.Key, unit[0], unit[0].AnchorEvent ?? type.TriggerEvent, null, null);
                    continue;
                }

                if (best?.EndDate is null || pick.EndDate > best.EndDate) best = pick;
            }

            if (best is null) continue;
            result.Add(missing && best.EndDate is not null ? best with { EndDate = null } : best);
        }

        return result;
    }

    /// <summary>The site-local anchor date of a policy for a record (null: not happened yet, or a source this pass cannot evaluate: fail keep).</summary>
    private async Task<DateOnly?> AnchorAsync(RecordType type, RetentionPolicy p, string ev, Target target, string zone, CancellationToken ct)
    {
        if (p.AnchorKind == RetentionAnchorKinds.LinkedRecordEvent)
        {
            if (p.AnchorLinkRelation is null || !RetentionAnchors.PairsWithRelation(ev) || target.Assets.Count == 0) return null;
            DateOnly? latest = null;
            foreach (var asset in target.Assets)
            {
                DateOnly? d;
                if (RetentionAnchors.AttributeCode(ev) is { } linkedAttribute) d = await RetentionAnchors.AttributeDateAsync(db, asset, linkedAttribute, ct); // Run 14 R6
                else
                {
                    var a = await db.Set<Asset>().AsNoTracking().Where(x => x.Id == asset).Select(x => new { x.RetiredAt, x.DisposalDate }).SingleOrDefaultAsync(ct);
                    d = ev == RetentionAnchors.AssetDisposed ? a?.DisposalDate : a?.RetiredAt is { } r ? SiteDateMath.ToSiteLocalDate(r, zone) : null;
                }

                if (d is null) return null; // complete only when every linked asset has the event
                if (latest is null || d > latest) latest = d;
            }

            return latest;
        }

        if (p.AnchorKind != RetentionAnchorKinds.OwnEvent) return null;
        // Run 14 R6 (REF-64): an own attribute-date anchor: the asset target's attribute (a record's linked asset when the record names one)
        if (RetentionAnchors.AttributeCode(ev) is { } attribute)
        {
            if (target.Assets.Count == 0) return null;
            DateOnly? latest = null;
            foreach (var asset in target.Assets)
            {
                if (await RetentionAnchors.AttributeDateAsync(db, asset, attribute, ct) is not { } d) return null;
                if (latest is null || d > latest) latest = d;
            }

            return latest;
        }

        if (RetentionAnchors.FieldCode(ev) is { } field)
        {
            if (!target.Fields.TryGetValue(field, out var raw)) return null;
            if (DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return day;
            return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? SiteDateMath.ToSiteLocalDate(at, zone) : null;
        }

        return ev switch
        {
            RetentionAnchors.Closed or RetentionAnchors.PackRecordClosed => target.ClosedAt is { } closed ? SiteDateMath.ToSiteLocalDate(closed, zone) : null,
            RetentionAnchors.Created => SiteDateMath.ToSiteLocalDate(target.CreatedAt, zone),
            RetentionAnchors.PackRecordSigned when type.TableName == PackRecordTable =>
                await db.Set<RecordSignature>().AsNoTracking().Where(s => s.PackRecordId == target.Id).MaxAsync(s => (DateTimeOffset?)s.SignedAt, ct) is { } signed
                    ? SiteDateMath.ToSiteLocalDate(signed, zone) : null,
            _ => null,
        };
    }

    private readonly Dictionary<Guid, string> zones = [];

    private async Task<string> ZoneAsync(Guid siteId, CancellationToken ct)
    {
        if (zones.TryGetValue(siteId, out var z)) return z;
        z = await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleAsync(ct);
        zones[siteId] = z;
        return z;
    }

    /// <summary>
    /// Run 14 R6 (K3, CS13-23; spec 3.3): whether a slot policy in force on <paramref name="on"/> applies to the record (its class filter read from
    /// the record's assets). The close-time stamper then stamps nothing: the pass writes the end only once EVERY applicable slot is anchored
    /// ("no end date" meanwhile, never eligible). A table the pass does not read answers false (the close-time stamper keeps its rule).
    /// </summary>
    public async Task<bool> AppliesAsync(RecordType type, Guid recordId, DateOnly on, CancellationToken ct = default)
    {
        var policies = (await InForceAsync(on, ct)).Where(p => p.RecordTypeId == type.Id).ToList();
        if (!policies.Any(IsSlotPolicy)) return false;
        var target = (await TargetsCoreAsync(type, policies, recordId, ct)).FirstOrDefault(t => t.Id == recordId);
        if (target is null) return false; // a record the pass does not read (its table, or a classed target of another class)

        return (await ApplicableAsync(policies, target, ct)).Any(IsSlotPolicy);
    }

    // ------------------------------------------------------------------------------------------------ read (IRetentionSlots)

    /// <summary>The slot stamps of a record with each slot's end date (the policy of the slot in force today), and whether slot policies apply to it.</summary>
    public async Task<RetentionSlotsResult> SlotsAsync(string recordTypeCode, Guid recordId, CancellationToken ct = default)
    {
        var type = await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(t => t.Code == recordTypeCode, ct);
        if (type is null) return new RetentionSlotsResult(false, []);
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var policies = (await InForceAsync(today, ct)).Where(p => p.RecordTypeId == type.Id).ToList();
        if (!policies.Any(IsSlotPolicy)) return new RetentionSlotsResult(false, []);
        // Run 13 fix round 2 (B2): the one record is read by its id (it used to load every record of the type to pick one)
        var target = (await TargetsAsync(type, policies, ct, only: recordId)).FirstOrDefault(t => t.Id == recordId);
        var outcomes = target is null ? [] : await OutcomesAsync(type, policies, target, ct);
        var stamps = await db.Set<RetentionAnchorStamp>().AsNoTracking().Where(s => s.RecordTypeId == type.Id && s.RecordId == recordId).OrderBy(s => s.ClockSlot).ToListAsync(ct);
        // Run 15 R6 (F1694): a stamped slot's end is chosen among the policies of the record's class only (the stamping pass's filter)
        var applicable = await ApplicableAsync(policies, target, ct);
        var views = stamps.Select(s =>
        {
            var p = applicable.Where(x => x.ClockSlot == s.ClockSlot).OrderByDescending(x => RetentionStamper.RetainUntil(s.AnchorDate, x.PeriodValue, x.PeriodUnit)).FirstOrDefault();
            return new RetentionSlotView(s.ClockSlot, s.AnchorEvent, s.AnchorDate, p is null ? null : RetentionStamper.RetainUntil(s.AnchorDate, p.PeriodValue, p.PeriodUnit));
        }).ToList();
        // Run 14 R5 (REF-58-AC3; Developer item 4): a slot whose anchor has happened but is not stamped yet (the anchor stamp is the sweep's) shows
        // its live anchor and end, so the record's read names them at once. F1417 (RS, retention): a field-date anchor corrected to an EARLIER date
        // never moves the anchor earlier, so the later of the original field date and the effective one is shown
        if (outcomes.Count > 0)
        {
            var original = await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == recordId).Select(r => r.Fields).SingleOrDefaultAsync(ct);
            var originalFields = original is null ? new Dictionary<string, string?>() : PackRecordFields.Read(original);
            foreach (var o in outcomes.Where(o => o.AnchorDate is not null && views.All(v => v.ClockSlot != o.Slot)))
            {
                var anchor = o.AnchorDate!.Value;
                if (RetentionAnchors.FieldCode(o.AnchorEvent) is { } field && SignPreconditions.DateOf(originalFields.GetValueOrDefault(field)) is { } first && first > anchor)
                    anchor = first;
                views.Add(new RetentionSlotView(o.Slot, o.AnchorEvent, anchor, o.EndDate is null ? null : RetentionStamper.RetainUntil(anchor, o.Policy.PeriodValue, o.Policy.PeriodUnit)));
            }

            views = [.. views.OrderBy(v => v.ClockSlot)];
        }

        // Run 15 Gate 4 (D22, FDA-49-AC1): the end the stamping pass would record, by the pass's own rule (EvaluateAsync: only when every applicable
        // slot has an end date, the latest end wins), so a read before the daily pass shows the same figure; nothing is written here
        var longest = outcomes.Count > 0 && outcomes.All(o => o.EndDate is not null) ? outcomes.OrderByDescending(o => o.EndDate).First() : null;
        return new RetentionSlotsResult(outcomes.Count > 0, views) { ComputedRetainUntil = longest?.EndDate, ComputedPolicyId = longest?.Policy.Id };
    }
}
