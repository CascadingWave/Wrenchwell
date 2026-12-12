using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

/// <summary>
/// PATCH /parts/{id}/attachments/{attId}/sds-details: the revision label (1 to 40) and the date received (yyyy-MM-dd) of a sheet. Run 12 review
/// fix J3 (fixitems_r6a 3, ruling F1039): <see cref="ReceivedOn"/> absent keeps the stored date, an explicit null or empty string clears it.
/// </summary>
public sealed record SdsDetailsBody(string? RevisionLabel, System.Text.Json.JsonElement ReceivedOn);

public sealed record SdsDetailsView(Guid Id, string? RevisionLabel, DateOnly? ReceivedOn);

/// <summary>PUT /parts/{id}/sds-use-areas: the location nodes where the chemical is used (the whole set).</summary>
public sealed record SdsUseAreasBody(IReadOnlyList<Guid>? LocationNodeIds);

public sealed record SdsUseAreasView(Guid PartId, IReadOnlyList<Guid> LocationNodeIds);

/// <summary>One hazardous catalogue line of a work order and its CURRENT sheet (never a superseded one); the no-sheet text when none.</summary>
public sealed record SdsPanelItem(Guid PartLineId, Guid PartId, string Description, Guid? SheetId, string? RevisionLabel, DateOnly? ReceivedOn, string? NoSheetText);

public sealed record SdsPanelView(Guid WorkOrderId, IReadOnlyList<SdsPanelItem> Items);

public sealed record SdsAreaItem(Guid PartId, string Description, Guid? SheetId, string? RevisionLabel, DateOnly? ReceivedOn);

public sealed record SdsAreaView(Guid LocationNodeId, IReadOnlyList<SdsAreaItem> Items, string? EmptyText);

/// <summary>
/// Run 12 R6 (SAF-64; Functional Spec Safety R6 sections 2, 5, 7; Addendum S20, S22; rulings F548, F919): safety data sheet access. The
/// sheet's revision label and date received; the use areas of a chemical; the work order safety panel's SDS section (the order's hazardous
/// catalogue lines with their current sheet, "No safety data sheet on file for this chemical" when there is none - never an error, never a
/// block on the work); the sheet read from the panel and from the part (every read audited inventory.sds.opened in the read's transaction
/// BEFORE the bytes are served: no row, no bytes); the area list and its print (inventory.sds.list_printed). Site scope: a work order outside
/// the caller's work_orders.view sites, a part or attachment of another organization, an area outside the caller's inventory view answer the
/// unknown-id 404; a foreign or unknown area named in a write answers the same 422 fields_invalid. The two-tap and device behaviour are owed
/// human checks (F548).
/// </summary>
public sealed class SdsService(AppDbContext db, InventoryAccess access, IAuditWriter audit)
{
    public const string NoSheetText = "No safety data sheet on file for this chemical";
    public const string EmptyAreaText = "No chemicals recorded for this area";
    public const string FieldsInvalid = "fields_invalid";
    public const string SurfacePanel = "safety_panel";
    public const string SurfacePart = "parts_panel";
    public const string SurfaceArea = "area_list";
    private const int LabelMax = 40;
    private const int AreasMax = 200;
    private const string AttachmentEntity = "part_attachment";
    private const string PartEntity = "part";
    private const string NodeEntity = "location_node";
    private static readonly string[] Surfaces = [SurfacePanel, SurfacePart, SurfaceArea];

    // ------------------------------------------------------------------ writes (inventory.edit)

    public async Task<SdsDetailsView> UpdateDetailsAsync(Guid partId, Guid attachmentId, SdsDetailsBody body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(body);
        var part = await PartAsync(partId, ct);
        var row = await db.Set<PartAttachment>().SingleOrDefaultAsync(a => a.Id == attachmentId && a.PartId == part.Id && a.RemovedAt == null && a.Kind == CatalogueService.KindSds, ct)
                  ?? throw new NotFoundException("Part");
        // Run 12 review fix J3 (fixitems_r6a 3): the label length is measured after the trim
        var label = body.RevisionLabel?.Trim();
        if (label is null || label.Length > LabelMax || label.Length == 0)
            throw Invalid("revisionLabel", $"Give the revision label of the sheet (1 to {LabelMax} characters).");
        // Run 12 review fix J3 (F1039): an absent receivedOn keeps the stored date; null or an empty string clears it
        var received = row.ReceivedOn;
        switch (body.ReceivedOn.ValueKind)
        {
            case System.Text.Json.JsonValueKind.Undefined:
                break;
            case System.Text.Json.JsonValueKind.Null:
                received = null;
                break;
            case System.Text.Json.JsonValueKind.String when string.IsNullOrWhiteSpace(body.ReceivedOn.GetString()):
                received = null;
                break;
            case System.Text.Json.JsonValueKind.String
                when DateOnly.TryParseExact(body.ReceivedOn.GetString()!.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d):
                received = d;
                break;
            default:
                throw Invalid("receivedOn", "Give the date received as yyyy-MM-dd.");
        }

        if (row.RevisionLabel == label && row.ReceivedOn == received) return new SdsDetailsView(row.Id, row.RevisionLabel, row.ReceivedOn); // unchanged: nothing written
        var before = new { revision_label = row.RevisionLabel, received_on = row.ReceivedOn };
        row.RevisionLabel = label;
        row.ReceivedOn = received;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.SdsUpdated, AttachmentEntity, row.Id, before,
            new { part_id = part.Id, attachment_id = row.Id, revision_label = label, received_on = received }), ct);
        return new SdsDetailsView(row.Id, row.RevisionLabel, row.ReceivedOn);
    }

    public async Task<SdsUseAreasView> SetUseAreasAsync(Guid partId, SdsUseAreasBody body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(body);
        var part = await PartAsync(partId, ct);
        var ids = (body.LocationNodeIds ?? []).Distinct().ToList();
        if (ids.Count > AreasMax) throw Invalid("locationNodeIds", $"Name at most {AreasMax} areas.");
        var before = part.SdsUseAreaIds ?? [];
        // an unknown id and another organization's id answer alike (row-level security makes the foreign node invisible). Run 12 review fix J4
        // (fixitems_r6a 4): a node that is not active answers the same 422 unless the part already names it (a held area stays valid)
        var found = await db.Set<LocationNode>().AsNoTracking().Where(n => ids.Contains(n.Id) && (n.Status == ActiveNode || before.Contains(n.Id))).Select(n => n.Id)
            .ToListAsync(ct);
        if (found.Count != ids.Count) throw Invalid("locationNodeIds", "Choose areas (location nodes) of this organization.");
        // Run 12 review fix J4: the sites of all named areas in one query (the route needs inventory.edit on all sites, F1033; the per-site check stays)
        var sites = await SitesOfNodesAsync(ids, ct);
        foreach (var id in ids)
        {
            if (!sites.TryGetValue(id, out var site) || !await access.HasForSiteAsync(Areas.Inventory, Actions.Edit, site, ct))
                throw new ForbiddenException("You cannot record chemical use areas at this site.");
        }

        if (before.Length == ids.Count && before.All(ids.Contains)) return new SdsUseAreasView(part.Id, before); // the same set: nothing written
        part.SdsUseAreaIds = [.. ids];
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.SdsUpdated, PartEntity, part.Id, new { sds_use_area_ids = before },
            new { part_id = part.Id, sds_use_area_ids = part.SdsUseAreaIds }), ct);
        return new SdsUseAreasView(part.Id, part.SdsUseAreaIds);
    }

    // ------------------------------------------------------------------ the safety panel (work_orders.view at the order's site)

    public async Task<SdsPanelView> PanelAsync(Guid workOrderId, CancellationToken ct)
    {
        var wo = await WorkOrderAsync(workOrderId, ct);
        var lines = await (from l in db.Set<WorkOrderPartLine>().AsNoTracking()
                           join p in db.Set<Part>().AsNoTracking() on l.PartId equals (Guid?)p.Id
                           where l.WorkOrderId == wo.Id && p.Hazardous
                           orderby l.CreatedAt, l.Id
                           select new { LineId = l.Id, PartId = p.Id, p.Description }).ToListAsync(ct);
        var partIds = lines.Select(l => l.PartId).Distinct().ToList();
        var sheets = await CurrentSheetsAsync(partIds, ct);
        return new SdsPanelView(wo.Id, [.. lines.Select(l => sheets.TryGetValue(l.PartId, out var s)
            ? new SdsPanelItem(l.LineId, l.PartId, l.Description, s.Id, s.RevisionLabel, s.ReceivedOn, null)
            : new SdsPanelItem(l.LineId, l.PartId, l.Description, null, null, null, NoSheetText))]);
    }

    /// <summary>The file of a sheet of a part on the order (the current one), after its read is audited (surface safety_panel); 404 otherwise.</summary>
    public async Task<Guid> PanelSheetAsync(Guid workOrderId, Guid attachmentId, CancellationToken ct)
    {
        var wo = await WorkOrderAsync(workOrderId, ct);
        var sheet = await (from a in db.Set<PartAttachment>().AsNoTracking()
                           join l in db.Set<WorkOrderPartLine>().AsNoTracking() on (Guid?)a.PartId equals l.PartId
                           where a.Id == attachmentId && l.WorkOrderId == wo.Id && a.Kind == CatalogueService.KindSds && a.RemovedAt == null && a.SupersededAt == null
                           select a).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Work order");
        return sheet.FileObjectId;
    }

    /// <summary>inventory.sds.opened for a sheet read (actor the reader, entity the attachment, the site and the order when read from a panel).</summary>
    public async Task OpenedAsync(Guid attachmentId, string surface, Guid? workOrderId, CancellationToken ct)
    {
        var a = await db.Set<PartAttachment>().AsNoTracking().SingleAsync(x => x.Id == attachmentId, ct);
        if (a.Kind != CatalogueService.KindSds) return; // only a safety data sheet read is an access row
        Guid? site = workOrderId is { } w ? await db.Set<WorkOrder>().AsNoTracking().Where(x => x.Id == w).Select(x => (Guid?)x.SiteId).SingleOrDefaultAsync(ct) : null;
        var s = Surfaces.Contains(surface) ? surface : SurfacePart;
        try
        {
            await audit.WriteAsync(new AuditEntry(InventoryEvents.SdsOpened, AttachmentEntity, a.Id, null,
                new { part_id = a.PartId, attachment_id = a.Id, revision_label = a.RevisionLabel, work_order_id = workOrderId, surface = s, site_id = site }, null, SiteId: site), ct);
        }
        catch (Exception ex) when (ex is not DomainException and not OperationCanceledException)
        {
            // SAF-64 AC5 (RS audit): the access row could not be written, so the sheet is not served: a server failure (500), never a conflict
            throw new CodedException(500, AuditWriteFailed, "The access to this sheet could not be recorded, so it is not shown. Try again.");
        }
    }

    public const string AuditWriteFailed = "audit_write_failed";

    // ------------------------------------------------------------------ the area list (inventory.view at the area's site)

    public async Task<SdsAreaView> AreaAsync(Guid nodeId, CancellationToken ct)
    {
        await NodeAsync(nodeId, ct);
        var parts = await db.Set<Part>().AsNoTracking().Where(p => p.SdsUseAreaIds.Contains(nodeId)).OrderBy(p => p.Description).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.Description }).ToListAsync(ct);
        var sheets = await CurrentSheetsAsync([.. parts.Select(p => p.Id)], ct);
        var items = parts.Select(p => sheets.TryGetValue(p.Id, out var s)
            ? new SdsAreaItem(p.Id, p.Description, s.Id, s.RevisionLabel, s.ReceivedOn)
            : new SdsAreaItem(p.Id, p.Description, null, null, null)).ToList();
        return new SdsAreaView(nodeId, items, items.Count == 0 ? EmptyAreaText : null);
    }

    /// <summary>The printed area list (POST, never a GET with a side effect): the same list and one inventory.sds.list_printed.</summary>
    public async Task<SdsAreaView> PrintAsync(Guid nodeId, CancellationToken ct)
    {
        var view = await AreaAsync(nodeId, ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.SdsListPrinted, NodeEntity, nodeId, null,
            new { location_node_id = nodeId, parts = view.Items.Count, part_ids = view.Items.Select(i => i.PartId).ToList() }, null, SiteId: await SiteOfNodeAsync(nodeId, ct)), ct);
        return view;
    }

    // ------------------------------------------------------------------ helpers

    private async Task<Dictionary<Guid, PartAttachment>> CurrentSheetsAsync(IReadOnlyList<Guid> partIds, CancellationToken ct) =>
        partIds.Count == 0 ? []
            : (await db.Set<PartAttachment>().AsNoTracking()
                .Where(a => partIds.Contains(a.PartId) && a.Kind == CatalogueService.KindSds && a.SupersededAt == null && a.RemovedAt == null).ToListAsync(ct))
            .GroupBy(a => a.PartId).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.CreatedAt).First());

    private async Task<Part> PartAsync(Guid partId, CancellationToken ct) =>
        await db.Set<Part>().SingleOrDefaultAsync(p => p.Id == partId, ct) ?? throw new NotFoundException("Part");

    private async Task<WorkOrder> WorkOrderAsync(Guid id, CancellationToken ct)
    {
        var wo = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(w => w.Id == id, ct) ?? throw new NotFoundException("Work order");
        if (!await access.HasForSiteAsync(Areas.WorkOrders, Actions.View, wo.SiteId, ct)) throw new NotFoundException("Work order");
        return wo;
    }

    private async Task NodeAsync(Guid nodeId, CancellationToken ct)
    {
        if (!await db.Set<LocationNode>().AsNoTracking().AnyAsync(n => n.Id == nodeId, ct) || await SiteOfNodeAsync(nodeId, ct) is not { } site
            || !await access.HasForSiteAsync(Areas.Inventory, Actions.View, site, ct))
            throw new NotFoundException("Location");
    }

    /// <summary>Run 12 review fix J4: the site of each of <paramref name="nodeIds"/> (one query; a node without a site is absent).</summary>
    private async Task<Dictionary<Guid, Guid>> SitesOfNodesAsync(IReadOnlyList<Guid> nodeIds, CancellationToken ct)
    {
        if (nodeIds.Count == 0) return [];
        var ids = nodeIds.ToArray();
        var rows = await db.Database.SqlQuery<NodeSite>($"""
            SELECT DISTINCT ON (c.descendant_id) c.descendant_id AS "NodeId", r.id AS "SiteId" FROM app.location_closure c
            JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
            WHERE c.descendant_id = ANY({ids})
            ORDER BY c.descendant_id, r.id
            """).ToListAsync(ct);
        return rows.ToDictionary(r => r.NodeId, r => r.SiteId);
    }

    private sealed class NodeSite
    {
        public Guid NodeId { get; set; }
        public Guid SiteId { get; set; }
    }

    /// <summary>The status of a location node that may be named as a use area (LocationNode.Status).</summary>
    private const string ActiveNode = "active";

    private async Task<Guid?> SiteOfNodeAsync(Guid nodeId, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT r.id AS "Value" FROM app.location_closure c JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
            WHERE c.descendant_id = {nodeId}
            """).Select(g => (Guid?)g).FirstOrDefaultAsync(ct);

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("The part was changed by someone else. Reload and try again.");
        }
    }

    private static CodedException Invalid(string field, string message) =>
        new(422, FieldsInvalid, message, new Dictionary<string, object?> { ["field"] = field });
}
