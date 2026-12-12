using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 9 R7 (PEN-52, T7; K6 A15): the pending signatures under a pack: an open pack record (not closed) of a record type of the pack whose
/// live slot rules (R3) name a required slot that has no signature yet ON THE CURRENT record_version (Run 9 R6-FIX, G5: a signature on an
/// older version leaves the slot pending, conservative). Reads only; the switch path never writes a signature row.
/// </summary>
public sealed class PendingSignatureBlocker(AppDbContext db) : IPackSwitchBlocker
{
    private sealed class Row
    {
        public Guid Id { get; set; }
        public Guid SiteId { get; set; }
        public string Title { get; set; } = "";
        public string TypeCode { get; set; } = "";
        public DateTimeOffset Since { get; set; }
    }

    public async Task<IReadOnlyList<PackSwitchBlockItem>> FindAsync(string packCode, Guid? siteId, CancellationToken ct = default)
    {
        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT r.id AS "Id", r.site_id AS "SiteId", r.title AS "Title", t.code AS "TypeCode", r.created_at AS "Since"
            FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id
            WHERE t.pack_code = {packCode} AND r.closed_at IS NULL
              AND EXISTS (SELECT 1 FROM app.signature_slot_rule s
                          WHERE s.org_id = r.org_id AND s.record_type_id = t.id AND s.effective_to IS NULL AND s.required
                            AND NOT EXISTS (SELECT 1 FROM app.record_signature g WHERE g.org_id = r.org_id AND g.pack_record_id = r.id AND g.slot_no = s.slot_no
                                              AND g.record_version = r.record_version))
            """).ToListAsync(ct);
        return [.. rows.Where(r => siteId is null || r.SiteId == siteId)
            .Select(r => new PackSwitchBlockItem(PackBlockKinds.PendingSignature, r.TypeCode, r.Id, r.Title, r.SiteId, r.Since))];
    }
}

/// <summary>
/// Run 13b R3 (HR16, HCF-51, F1519): the open regulated records under a pack: an open pack record (not closed) of a record type the pack's
/// content marks blocks_switch_off true (content data, read from every content version of the pack, so a marking is never lost by a
/// re-version). Reads only; the switch-off is refused while one is open, and the records stay readable after a switch-off.
/// </summary>
public sealed class OpenRegulatedRecordPackBlocker(AppDbContext db) : IPackSwitchBlocker
{
    private sealed class Row
    {
        public Guid Id { get; set; }
        public Guid SiteId { get; set; }
        public string Title { get; set; } = "";
        public string TypeCode { get; set; } = "";
        public DateTimeOffset Since { get; set; }
    }

    public async Task<IReadOnlyList<PackSwitchBlockItem>> FindAsync(string packCode, Guid? siteId, CancellationToken ct = default)
    {
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == packCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (packId is null) return [];
        var contents = await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.PackId == packId && v.Content != null).Select(v => v.Content!).ToListAsync(ct);
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var text in contents)
        {
            if (!text.Contains("blocks_switch_off", StringComparison.Ordinal)) continue;
            System.Text.Json.Nodes.JsonNode? node;
            try
            {
                node = System.Text.Json.Nodes.JsonNode.Parse(text);
            }
            catch (System.Text.Json.JsonException)
            {
                continue;
            }

            foreach (var t in (node?["record_types"] as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>())
                if (t["blocks_switch_off"] is System.Text.Json.Nodes.JsonValue b && b.TryGetValue<bool>(out var on) && on && (string?)t["code"] is { } code) codes.Add(code);
        }

        if (codes.Count == 0) return [];
        var list = codes.ToArray();
        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT r.id AS "Id", r.site_id AS "SiteId", r.title AS "Title", t.code AS "TypeCode", r.created_at AS "Since"
            FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id
            WHERE t.pack_code = {packCode} AND r.closed_at IS NULL AND t.code = ANY({list})
            """).ToListAsync(ct);
        return [.. rows.Where(r => siteId is null || r.SiteId == siteId)
            .Select(r => new PackSwitchBlockItem(PackBlockKinds.OpenRegulatedRecord, r.TypeCode, r.Id, r.Title, r.SiteId, r.Since))];
    }
}

/// <summary>
/// Run 9 R7 (PEN-48, T3): the "record" item kind of a packet cover: the newest pack record of the source record type whose asset is the
/// packet's asset (an asset packet) or one of the order's assets (a work order packet); found_on and valid_through are the named date fields of
/// that record. Reads only.
/// </summary>
/// <remarks>
/// Run 13b R4 (HCF-40, spec 2.6): a site subject (record type "site", the site file packet's cover): the pack records of the source type whose
/// site is the packet's site or whose location is in the site's tree, with the requester's visibility rules unchanged and pack_records.view at
/// the site (a record the requester cannot see is not found). A source_ref due_through_field is the next due date of the newest record (the
/// cover reads overdue when it is before the as-of date).
/// </remarks>
/// <remarks>
/// Run 9 Gate 4 V3: the finder reads with the requester's visibility (the packet is assembled by a system job): a source record type hidden from
/// the requester finds nothing (the item reads missing, no source record named), and a date field hidden from the requester is not read.
/// </remarks>
public sealed class PackRecordItemFinder(AppDbContext db, Wrenchwell.Modules.Access.Contracts.IRecordVisibility visibility, Wrenchwell.Modules.Access.Contracts.IAccessEvaluator evaluator)
    : IPacketItemFinder
{
    public string ItemKind => "record";

    private sealed class Row
    {
        public Guid Id { get; set; }
        public string Fields { get; set; } = "{}";
        public DateTimeOffset CreatedAt { get; set; }
    }

    public async Task<PacketItemFinding?> FindAsync(PacketItemQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (JsonNode.Parse(query.SourceRef) is not JsonObject src || (string?)src["record_type"] is not { } sourceType) return null;
        var foundField = (string?)src["found_on_field"];
        var validField = (string?)src["valid_through_field"];
        var dueField = (string?)src["due_through_field"]; // Run 13b R4 (HCF-40): the fourth status overdue
        // Run 9 Gate 4 review R1-3: fail closed: the requester is required; an empty one finds nothing (never an unfiltered read)
        var requester = query.RequesterId;
        if (requester == Guid.Empty) return null;
        if ((await visibility.HiddenTypesForAsync(requester, ct)).Contains(sourceType)) return null;
        var hiddenFields = await visibility.HiddenFieldsForAsync(requester, sourceType, ct);
        if (foundField is not null && hiddenFields.Contains(foundField)) foundField = null;
        if (validField is not null && hiddenFields.Contains(validField)) validField = null;
        if (dueField is not null && hiddenFields.Contains(dueField)) dueField = null;
        List<Row> rows = query.RecordType switch
        {
            "asset" => await db.Database.SqlQuery<Row>($"""
                SELECT r.id AS "Id", r.fields::text AS "Fields", r.created_at AS "CreatedAt" FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id
                WHERE t.code = {sourceType} AND r.asset_id = {query.RecordId}
                """).ToListAsync(ct),
            "work_order" => await db.Database.SqlQuery<Row>($"""
                SELECT r.id AS "Id", r.fields::text AS "Fields", r.created_at AS "CreatedAt" FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id
                WHERE t.code = {sourceType} AND r.asset_id IN (SELECT wa.asset_id FROM app.work_order_asset wa WHERE wa.work_order_id = {query.RecordId} AND wa.removed_at IS NULL)
                """).ToListAsync(ct),
            "site" => await SiteRowsAsync(sourceType, query.RecordId, requester, ct),
            _ => [],
        };
        var best = rows.Select(r => (Row: r, Found: Date(r.Fields, foundField), Valid: Date(r.Fields, validField)))
            .OrderByDescending(x => x.Found ?? DateOnly.MinValue).ThenByDescending(x => x.Row.CreatedAt).ThenByDescending(x => x.Row.Id).FirstOrDefault();
        return best.Row is null ? null : new PacketItemFinding($"pack_record:{best.Row.Id}", best.Found, best.Valid, Date(best.Row.Fields, dueField));
    }

    /// <summary>Run 13b R4 (HCF-40): the source type's pack records at the site (its own site, or a location in its tree) the requester may see there.</summary>
    private async Task<List<Row>> SiteRowsAsync(string sourceType, Guid siteId, Guid requester, CancellationToken ct)
    {
        var granted = await evaluator.ForUserAsync(requester, null, ct);
        if (!granted.HasForSite(Wrenchwell.Modules.Access.Contracts.Areas.PackRecords, Wrenchwell.Modules.Access.Contracts.Actions.View, siteId)) return [];
        return await db.Database.SqlQuery<Row>($"""
            SELECT r.id AS "Id", r.fields::text AS "Fields", r.created_at AS "CreatedAt" FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id
            WHERE t.code = {sourceType}
              AND (r.site_id = {siteId} OR r.location_node_id IN (SELECT c.descendant_id FROM app.location_closure c WHERE c.org_id = r.org_id AND c.ancestor_id = {siteId}))
            """).ToListAsync(ct);
    }

    private static DateOnly? Date(string fields, string? field)
    {
        if (field is null || JsonNode.Parse(fields) is not JsonObject o || o[field] is not JsonValue v || !v.TryGetValue<string>(out var s)) return null;
        return DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }
}

/// <summary>
/// Run 9 R7 (PEN-48-AC2, AC5; D1): when a pack is switched on, the packet_required_items of its latest content manifest become the
/// organization's app.packet_required_item rows (one reporting.packet_item.registered per new row; a row of the pack no longer listed is
/// retired by effective_to with reporting.packet_item.retired). Idempotent (an open row is kept). An item kind outside the CHECK list refuses
/// the switch-on (422 packet_item_kind_unknown) and nothing is stored (the switch's unit of work rolls back).
/// </summary>
/// <remarks>It depends on nothing that reads the pack switches (the switch service calls it: a dependency on it would be a cycle).</remarks>
public sealed class PacketItemMaterializer(AppDbContext db, IAuditWriter audit) : IPackSwitchObserver
{
    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await PackContentPins.SwitchedOn(db, packId, siteId) // Run 12 Gate 4 (CSE-17): the version pinned at the switch-on
            .Select(v => new { v.Id, v.Content }).FirstOrDefaultAsync(ct);
        if (content?.Content is null || JsonNode.Parse(content.Content) is not JsonObject manifest || manifest["packet_required_items"] is not JsonArray list) return;
        var wanted = list.OfType<JsonObject>().ToList();
        foreach (var w in wanted)
        {
            if (!R7Values.ItemKinds.Contains((string?)w["item_kind"]))
                throw new CodedException(422, ReportingR7Codes.ItemKindUnknown, $"The pack lists a packet item of an unknown kind ({(string?)w["item_kind"]}).");
            // Run 9 R6-FIX (R7-3, G4): both keys are non-empty strings, else a coded 422 before anything is written (never a cast failure or a blank row)
            foreach (var key in new[] { "record_type", "item_code" })
            {
                if (w[key] is not JsonValue v || !v.TryGetValue<string>(out var s) || string.IsNullOrWhiteSpace(s))
                    throw new CodedException(422, ReportingR7Codes.ItemInvalid, $"The pack lists a packet item without a {key}.");
            }
        }

        var from = await BusinessDate.DateOfAsync(db, at, ct);
        var open = await db.Set<PacketRequiredItem>().Where(i => i.PackId == packId && i.EffectiveTo == null).ToListAsync(ct);
        var added = new List<PacketRequiredItem>();
        foreach (var w in wanted)
        {
            var recordType = (string)w["record_type"]!;
            var code = (string)w["item_code"]!;
            if (open.Any(o => o.RecordType == recordType && o.ItemCode == code) || added.Any(o => o.RecordType == recordType && o.ItemCode == code)) continue;
            var row = new PacketRequiredItem
            {
                Id = Ids.New(), PackId = packId, RecordType = recordType, ItemCode = code, Label = (string?)w["label"] ?? code, ItemKind = (string)w["item_kind"]!,
                SourceRef = (w["source_ref"] as JsonObject)?.ToJsonString() ?? "{}", NeedsValidThrough = (bool?)w["needs_valid_through"] ?? false,
                SortOrder = (int?)w["sort_order"] ?? 0, ContentVersionId = content.Id, EffectiveFrom = from,
            };
            db.Add(row);
            added.Add(row);
        }

        var retired = open.Where(o => !wanted.Any(w => (string?)w["record_type"] == o.RecordType && (string?)w["item_code"] == o.ItemCode)).ToList();
        foreach (var r in retired) r.EffectiveTo = from < r.EffectiveFrom ? r.EffectiveFrom : from;
        await db.SaveChangesAsync(ct);
        foreach (var r in added)
        {
            await audit.WriteAsync(new AuditEntry(ReportingR7Events.ItemRegistered, "packet_required_item", r.Id, null,
                new { pack = packCode, record_type = r.RecordType, item_code = r.ItemCode, label = r.Label, item_kind = r.ItemKind, needs_valid_through = r.NeedsValidThrough, effective_from = r.EffectiveFrom }), ct);
        }

        foreach (var r in retired)
        {
            await audit.WriteAsync(new AuditEntry(ReportingR7Events.ItemRetired, "packet_required_item", r.Id, new { effective_to = (DateOnly?)null },
                new { pack = packCode, record_type = r.RecordType, item_code = r.ItemCode, effective_to = r.EffectiveTo }), ct);
        }
    }
}

/// <summary>
/// Run 9 R7 (PEN-48, T3): the open required items of a record type whose listing pack is in force at the site (the site override wins over the
/// organization switch, <see cref="IPackSwitches"/>); none when no list applies.
/// </summary>
public sealed class RequiredItemSource(AppDbContext db, IPackSwitches packs) : IRequiredItemSource
{
    public async Task<IReadOnlyList<RequiredItemRow>> InForceAsync(string recordType, Guid siteId, CancellationToken ct = default)
    {
        var rows = await (from i in db.Set<PacketRequiredItem>().AsNoTracking()
                          join p in db.Set<Pack>().AsNoTracking() on i.PackId equals p.Id
                          where i.RecordType == recordType && i.EffectiveTo == null
                          orderby i.SortOrder, i.ItemCode
                          select new { i, p.Code }).ToListAsync(ct);
        if (rows.Count == 0) return [];
        var active = await packs.ActiveAsync([.. rows.Select(r => r.Code).Distinct(StringComparer.Ordinal)], siteId, ct);
        return [.. rows.Where(r => active.Contains(r.Code))
            .Select(r => new RequiredItemRow(r.i.ItemCode, r.i.Label, r.i.ItemKind, r.i.SourceRef, r.i.NeedsValidThrough, r.i.SortOrder, r.Code))];
    }
}

/// <summary>
/// Run 15 R1 (REC-04, RC14; spec Pack D R1 1 item 9): what the regulated records pack's switch-off would leave half-signed at the Part 11 style
/// level: an open pack record (any pack) whose record type is at part11 on the organization's business date (the latest approved per-type row in
/// force, else the type default) with a required slot unsigned at the current record version, and a work-order closeout awaiting verification
/// while the work_order kind is at part11 by an approved per-type row. Only for the regulated_records pack; reads only.
/// </summary>
public sealed class RegulatedLevelPendingBlocker(AppDbContext db, IClock clock) : IPackSwitchBlocker
{
    private sealed class Row
    {
        public Guid Id { get; set; }
        public Guid SiteId { get; set; }
        public string Title { get; set; } = "";
        public string TypeCode { get; set; } = "";
        public DateTimeOffset Since { get; set; }
    }

    public async Task<IReadOnlyList<PackSwitchBlockItem>> FindAsync(string packCode, Guid? siteId, CancellationToken ct = default)
    {
        if (packCode != RegulatedRecordsPack.Code) return [];
        var day = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT r.id AS "Id", r.site_id AS "SiteId", r.title AS "Title", t.code AS "TypeCode", r.created_at AS "Since"
            FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id
            WHERE r.closed_at IS NULL
              AND coalesce((SELECT l.level FROM app.record_type_signature_level l
                            WHERE l.org_id = r.org_id AND l.record_type_id = t.id AND l.approved_at IS NOT NULL AND l.effective_from <= {day}
                            ORDER BY l.effective_from DESC LIMIT 1), t.signature_level) = 'part11'
              AND EXISTS (SELECT 1 FROM app.signature_slot_rule s
                          WHERE s.org_id = r.org_id AND s.record_type_id = t.id AND s.effective_to IS NULL AND s.required
                            AND NOT EXISTS (SELECT 1 FROM app.record_signature g WHERE g.org_id = r.org_id AND g.pack_record_id = r.id AND g.slot_no = s.slot_no
                                              AND g.record_version = r.record_version))
            UNION ALL
            SELECT w.id, w.site_id, w.number, 'work_order', c.created_at
            FROM app.work_order_closeout c JOIN app.work_order w ON w.id = c.work_order_id AND w.org_id = c.org_id
            WHERE c.state = 'awaiting_verification'
              AND (SELECT l.level FROM app.record_type_signature_level l JOIN rules.record_type t ON t.id = l.record_type_id
                   WHERE l.org_id = c.org_id AND t.code = 'work_order' AND l.approved_at IS NOT NULL AND l.effective_from <= {day}
                   ORDER BY l.effective_from DESC LIMIT 1) = 'part11'
            """).ToListAsync(ct);
        return [.. rows.Where(r => siteId is null || r.SiteId == siteId).GroupBy(r => r.Id).Select(g => g.First())
            .Select(r => new PackSwitchBlockItem(PackBlockKinds.PendingSignature, r.TypeCode, r.Id, r.Title, r.SiteId, r.Since))];
    }
}
