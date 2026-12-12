using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Run 12 R6 (SAF-69; Addendum S21, S24; forks F531, F548; Developer rulings F916, F918; B29 design D11): the five record packet kinds of the
/// Safety pack, read by <see cref="RecordPacketService"/>. Every section is generic over the stored rows (no pack branch beyond the shipped type
/// codes named by the contracts) and is read for the REQUESTER: pack records of a type hidden from them (IRecordVisibility, PEN-32) or at a site
/// where they lack pack_records.view are absent without a count or a placeholder; hidden fields are taken out (PackFieldMask). The incidents
/// section exists only when the requester passes the incident type's visibility rule (PacketSectionRules.Sections). A record of an audit_reads
/// type that the requester did not create is included only when its records.packrecord.viewed (via packet) row of THIS packet exists (written
/// with the request, <see cref="AuditedReadsAsync"/>), so no record body leaves without its row.
/// <list type="bullet">
/// <item>procedure: entityId = the app.document id (a document with a kind); the site is that of its header pack record; documents.view there.
/// Sections revisions (approved, with approver and approved_at), inspections, certificates, training (one row per scoped qualification),
/// pinning_work_orders, lockout_records, incidents.</item>
/// <item>pack_record: any pack record (pack_records.view at its site, type not hidden): record, entries, addenda, signatures, links.</item>
/// <item>permit: entityId = the app.work_order_permit id (work_orders.view at its site): the permit with its field values, post_sign_entries,
/// signatures, linked_permits, work_orders.</item>
/// <item>certification (F918): entityId = the certifying pack record id: inspection_records (pack records linked either way), the asset,
/// signatures.</item>
/// <item>asset_safety: entityId = the asset id (assets.view at its site): procedures, exception_claims, inspections, certifications,
/// incidents.</item>
/// </list>
/// </summary>
public sealed class PacketSafetyKinds(AppDbContext db, IRecordVisibility visibility, IEnumerable<Wrenchwell.Modules.Reporting.Contracts.IAppliancePacketSections> applianceSections,
    Wrenchwell.Modules.Config.Contracts.IPackContentInForce contents, IEnumerable<Wrenchwell.Modules.Reporting.Contracts.ISiteFilePacketSections> siteFileSections,
    IEnumerable<Wrenchwell.Modules.Reporting.Contracts.IInstrumentPacketSections> instrumentSections) // Run 15 R8 (FDA-52): the instrument packet's contributors
{
    public const string Instrument = PacketSectionRules.Instrument; // Run 15 R8 (FDA-52, PD29)

    /// <summary>
    /// Run 15 R8 (FDA-52, PD24; spec 3.5): the packet's statement (the cover facts and the manifest carry it): it lists records and makes no claim
    /// about them.
    /// </summary>
    public const string InstrumentStatement = "This packet lists the records of the instrument as stored. It does not state that any record or practice meets a requirement.";

    public const string Procedure = "procedure";
    public const string PackRecord = "pack_record";
    public const string Permit = "permit";
    public const string Certification = "certification";
    public const string AssetSafety = "asset_safety";
    public const string Vehicle = PacketSectionRules.Vehicle; // Run 13 R4 (FLT-50, FL22)
    public const string Appliance = PacketSectionRules.Appliance; // Run 14 R6 (REF-66)

    private const string HeaderRole = "header";

    /// <summary>A pack record a section may carry: its row and the facts the requester's rules are decided on.</summary>
    public sealed record PackRow(string Part, Guid Id, Guid SiteId, string TypeCode, Guid CreatedBy, bool AuditReads, JsonObject Row);

    /// <summary>A packet's parts for a kind (the record, the sections in order, the ids whose audit events form the trail).</summary>
    public sealed record SafetyParts(string Noun, string Label, Guid Site, bool Costs, JsonObject Record,
        IReadOnlyList<(string Name, string Title, IReadOnlyList<JsonObject> Rows, string[] Cols)> Parts, IReadOnlyList<Guid> TrailIds);

    /// <summary>
    /// F531: the rights a Safety kind packet needs: records.export (own grant) at the record's site and reports.export. Checked at the request,
    /// again when the job assembles and again at the download.
    /// </summary>
    public static bool HoldsRights(EffectiveAccess granted, Guid site)
    {
        ArgumentNullException.ThrowIfNull(granted);
        return granted.OwnSitesFor($"{Areas.Records}.{Actions.Export}") is { } s && (s.AllSites || s.SiteIds.Contains(site)) && granted.Has(Areas.Reports, Actions.Export);
    }

    /// <summary>
    /// The record's site when <paramref name="userId"/> may see the record of <paramref name="kind"/> (null: unknown, another organization's,
    /// out of view or of a type hidden from them - the caller answers the one unknown-id 404).
    /// </summary>
    public async Task<Guid?> VisibleSiteAsync(EffectiveAccess granted, Guid userId, string kind, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(granted);
        switch (kind)
        {
            case Procedure:
                return await ProcedureSiteAsync(id, ct) is { } ps && granted.HasForSite(Areas.Documents, Actions.View, ps) ? ps : null;
            case PackRecord:
            case PacketSectionRules.DataPackage: // Run 14 R5 (RR21): the data package reads the record as the pack_record kind does
            case Certification:
                var r = await db.Set<Data.Entities.PackRecord>().AsNoTracking().Where(p => p.Id == id)
                    .Join(db.Set<RecordType>().AsNoTracking(), p => p.RecordTypeId, t => t.Id, (p, t) => new { p.SiteId, t.Code }).SingleOrDefaultAsync(ct);
                if (r is null || !granted.HasForSite(Areas.PackRecords, Actions.View, r.SiteId)) return null;
                return (await visibility.HiddenTypesForAsync(userId, ct)).Contains(r.Code) ? null : r.SiteId;
            case Permit:
                return await PermitSiteAsync(id, ct) is { } ws && granted.HasForSite(Areas.WorkOrders, Actions.View, ws) ? ws : null;
            case AssetSafety:
                return await AssetSiteAsync(id, ct) is { } site && granted.HasForSite(Areas.Assets, Actions.View, site) ? site : null;
            case Appliance:
                // Run 14 R6 (REF-66, spec 4.5): an asset whose class declares an appliance_file (live, retired or disposed), seen with assets.view at its site
                return await ApplianceFileAsync(id, ct) is not null && await AssetSiteAsync(id, ct) is { } aps && granted.HasForSite(Areas.Assets, Actions.View, aps) ? aps : null;
            case Instrument:
                // Run 15 R8 (FDA-52, spec 4.4): a measuring instrument whose class declares an instrument_file, seen with assets.view at its site
                return await InstrumentFileOfAsync(id, ct) is not null && await AssetSiteAsync(id, ct) is { } ins && granted.HasForSite(Areas.Assets, Actions.View, ins) ? ins : null;
            case PacketSectionRules.SiteFile:
                // Run 13b R4 (HCF-40): a site of the organization (RLS) inside the requester's site scope (any grant covering it); a foreign,
                // unknown or out-of-scope site is the one unknown-id 404
                return await SiteInScopeAsync(granted, id, ct);
            case Vehicle:
                // Run 13 R4 (FLT-50, FLT-51): an asset whose class declares a vehicle_file (live or disposed), seen with assets.view at its site
                return await VehicleFileAsync(id, ct) is not null && await AssetSiteAsync(id, ct) is { } vs && granted.HasForSite(Areas.Assets, Actions.View, vs) ? vs : null;
            default:
                return null;
        }
    }

    /// <summary>Run 13 R4 (FL22): the vehicle_file block of the asset's class pack data (sections and the record type codes), or null.</summary>
    public async Task<JsonObject?> VehicleFileAsync(Guid assetId, CancellationToken ct)
    {
        var config = await (from a in db.Set<Asset>().AsNoTracking()
                            join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                            where a.Id == assetId
                            select c.PackConfig).SingleOrDefaultAsync(ct);
        return config is null ? null : JsonNode.Parse(config)?["vehicle_file"] as JsonObject;
    }

    /// <summary>Run 14 R6 (spec 8.1): the appliance_file block of the asset's class pack data and the class pack item code, or null.</summary>
    public async Task<(JsonObject File, string? ClassCode)?> ApplianceFileOfAsync(Guid assetId, CancellationToken ct)
    {
        var c = await (from a in db.Set<Asset>().AsNoTracking()
                       join k in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals k.Id
                       where a.Id == assetId
                       select new { k.PackConfig, k.PackItemCode }).SingleOrDefaultAsync(ct);
        return c?.PackConfig is { } config && JsonNode.Parse(config)?[PacketSectionRules.ApplianceFileKey] is JsonObject f ? (f, c.PackItemCode) : null;
    }

    public async Task<JsonObject?> ApplianceFileAsync(Guid assetId, CancellationToken ct) => (await ApplianceFileOfAsync(assetId, ct))?.File;

    /// <summary>
    /// Run 15 R8 (FDA-52): the instrument_file block of the asset's class pack data and the class pack item code, or null; the asset must carry the
    /// measuring instrument flag (a flagged asset of another class is not an instrument packet subject).
    /// </summary>
    public async Task<(JsonObject File, string? ClassCode)?> InstrumentFileOfAsync(Guid assetId, CancellationToken ct)
    {
        var c = await (from a in db.Set<Asset>().AsNoTracking()
                       join k in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals k.Id
                       where a.Id == assetId && a.MeasuringInstrument
                       select new { k.PackConfig, k.PackItemCode }).SingleOrDefaultAsync(ct);
        return c?.PackConfig is { } config && JsonNode.Parse(config)?[PacketSectionRules.InstrumentFileKey] is JsonObject f ? (f, c.PackItemCode) : null;
    }

    /// <summary>Run 14 R6 (F1340): the permissions the appliance packet's contributors of the asset's class require at its site (area.verb).</summary>
    public async Task<IReadOnlyList<string>> AppliancePermissionsAsync(Guid assetId, CancellationToken ct)
    {
        var code = (await ApplianceFileOfAsync(assetId, ct))?.ClassCode;
        return [.. applianceSections.Where(s => code is not null && s.ClassCodes.Contains(code)).Select(s => s.RequiredPermission).OfType<string>().Distinct()];
    }

    private static string Code(JsonObject vf, string key) => (string?)vf[key] ?? string.Empty;

    private static string[] Codes(JsonObject vf, string key) => [.. (vf[key] as JsonArray ?? []).Select(x => (string?)x).OfType<string>()];

    /// <summary>
    /// SAF-65 (K-PRV3): the records of audit_reads types the packet would carry that <paramref name="userId"/> did not create; the request writes
    /// one records.packrecord.viewed (via packet) for each, in its transaction.
    /// </summary>
    public async Task<IReadOnlyList<PackRow>> AuditedReadsAsync(EffectiveAccess granted, Guid userId, string kind, Guid id, CancellationToken ct)
    {
        var rows = await VisiblePackRowsAsync(granted, userId, kind, id, ct);
        return [.. rows.Where(r => r.AuditReads && r.CreatedBy != userId)];
    }

    /// <summary>
    /// The parts of the packet for <paramref name="userId"/>: <paramref name="readsLogged"/> are the audit_reads records whose viewed row of this
    /// packet exists; any other audit_reads record they did not create is left out (the record of the packet itself fails the job instead).
    /// </summary>
    public async Task<SafetyParts> PartsAsync(EffectiveAccess granted, Guid userId, string kind, Guid id, Guid site, IReadOnlySet<Guid> readsLogged, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(granted);
        ArgumentNullException.ThrowIfNull(readsLogged);
        var costs = granted.HasForSite(Areas.WorkOrders, Actions.ViewCosts, site);
        var hidden = await visibility.HiddenTypesForAsync(userId, ct);
        var sections = PacketSectionRules.Sections(kind, !hidden.Contains(PackR6Values.Incident));
        var all = (await VisiblePackRowsAsync(granted, userId, kind, id, ct))
            .Where(r => !r.AuditReads || r.CreatedBy == userId || readsLogged.Contains(r.Id)).ToList();
        if (kind is PackRecord or Certification && all.All(r => r.Id != id))
            throw new InvalidOperationException("The packet's record could not be read for the requester.");
        var trail = new List<Guid> { id };
        trail.AddRange(all.Select(r => r.Id));
        List<JsonObject> Pack(string part) => [.. all.Where(r => r.Part == part).Select(r => RecordPacketService.Clean(r.Row, costs))];
        var parts = new List<(string Name, string Title, IReadOnlyList<JsonObject> Rows, string[] Cols)>();
        void Add(string name, string title, IReadOnlyList<JsonObject> rows, params string[] cols)
        {
            if (!sections.Contains(name)) return; // the incidents section is absent (not empty) for a requester without the incident view
            parts.Add((name, title, rows, cols));
            trail.AddRange(RowIds(rows));
        }

        string[] packCols = ["record_type", "title", "status", "site_id", "created_at", "closed_at"];
        switch (kind)
        {
            case Procedure:
            {
                var doc = Clean((await RowsAsync("SELECT (to_jsonb(t) - 'search_vector')::text AS \"Value\" FROM app.document t WHERE t.id = @p0", [id], ct)).Single(), costs);
                var revisions = await RowsAsync("""
                    SELECT jsonb_build_object('id', r.id, 'revision_no', r.revision_no, 'state', r.state, 'effective_date', r.effective_date,
                      'approver', coalesce(u.full_name, s.signer_name_printed), 'approver_user_id', coalesce(r.approved_by, s.signer_user_id),
                      'approved_at', coalesce(r.approved_at, s.signed_at), 'revision_note', r.revision_note, 'minor_edit', r.minor_edit, 'superseded_at', r.superseded_at)::text AS "Value"
                    FROM app.document_revision r
                    LEFT JOIN app.app_user u ON u.org_id = r.org_id AND u.id = r.approved_by
                    LEFT JOIN LATERAL (SELECT x.signer_name_printed, x.signer_user_id, x.signed_at FROM app.record_signature x
                                       WHERE x.org_id = r.org_id AND x.document_revision_id = r.id ORDER BY x.signed_at LIMIT 1) s ON true
                    WHERE r.document_id = @p0 AND (r.approved_at IS NOT NULL OR s.signed_at IS NOT NULL)
                    ORDER BY r.revision_no, r.id
                    """, [id], ct);
                var inspections = Pack("inspections");
                var inspectionIds = inspections.Select(r => (string?)r["id"]).OfType<string>().Select(Guid.Parse).ToArray();
                var certificates = await RowsAsync("""
                    SELECT (to_jsonb(c) || jsonb_build_object('certifier', u.full_name))::text AS "Value" FROM app.certification c
                    LEFT JOIN app.app_user u ON u.org_id = c.org_id AND u.id = c.certifier_user_id
                    WHERE c.subject_type = 'pack_record' AND c.subject_id = ANY(@p0) ORDER BY c.certified_at, c.id
                    """, [inspectionIds], ct);
                var training = await RowsAsync("""
                    SELECT jsonb_build_object('id', q.id, 'user_id', q.user_id, 'person', u.full_name, 'qualification_type', qt.name, 'role_code', q.role_code,
                      'scope_kind', q.scope_kind, 'scope_ref_id', q.scope_ref_id, 'scope_revision', q.scope_revision, 'issued_on', q.issued_on,
                      'expires_on', q.expires_on, 'ended_on', q.ended_on, 'status', q.status, 'assessor_user_id', q.assessor_user_id)::text AS "Value"
                    FROM app.qualification q
                    LEFT JOIN app.app_user u ON u.org_id = q.org_id AND u.id = q.user_id
                    LEFT JOIN app.qualification_type qt ON qt.org_id = q.org_id AND qt.id = q.qualification_type_id
                    WHERE q.scope_kind = 'document' AND q.scope_ref_id = @p0 ORDER BY u.full_name, q.issued_on, q.id
                    """, [id], ct);
                var orders = (await RowsWithSiteAsync("""
                    SELECT jsonb_build_object('id', w.id, 'work_order_id', w.id, 'number', w.number, 'title', w.title, 'status', w.status,
                      'revision_no', max(x.revision_no), 'pinned_at', min(x.pinned_at))::text AS "Value", w.site_id AS "SiteId"
                    FROM (SELECT i.work_order_id, r.revision_no, i.updated_at AS pinned_at FROM app.work_order_safety_item i
                          JOIN app.document_revision r ON r.org_id = i.org_id AND r.id = i.document_revision_id
                          WHERE i.kind = @p1 AND i.removed_at IS NULL AND r.document_id = @p0
                          UNION ALL
                          SELECT p.work_order_id, p.revision_no, p.created_at FROM app.document_pin p WHERE p.document_id = @p0) x
                    JOIN app.work_order w ON w.id = x.work_order_id
                    GROUP BY w.id, w.number, w.title, w.status, w.site_id ORDER BY w.number
                    """, [id, ChecklistValues.SafetyLoto], ct))
                    .Where(o => o.SiteId is { } s && granted.HasForSite(Areas.WorkOrders, Actions.View, s)).Select(o => o.Row).ToList();
                trail.AddRange(RowIds(revisions));
                Add("revisions", "Revisions", revisions, "revision_no", "state", "approver", "approved_at", "effective_date");
                Add("inspections", "Periodic inspections", inspections, packCols);
                Add("certificates", "Certificates", certificates, "certification_type_code", "outcome", "certifier", "certified_at");
                Add("training", "Training", training, "person", "qualification_type", "role_code", "scope_revision", "issued_on", "expires_on", "status");
                Add("pinning_work_orders", "Work orders that pinned it", orders, "number", "title", "status", "revision_no");
                Add("lockout_records", "Lockout records", Pack("lockout_records"), packCols);
                Add(PacketSectionRules.Incidents, "Incidents", Pack(PacketSectionRules.Incidents), packCols);
                var label = (string?)doc["title"] ?? id.ToString();
                return new SafetyParts("Procedure", label, site, costs, doc, parts, trail);
            }

            case PackRecord:
            case Certification:
            {
                var record = all.Single(r => r.Id == id && r.Part == "record").Row;
                Clean(record, costs);
                var signatures = await RowsAsync("""
                    SELECT (to_jsonb(s) - 'signed_content' - 'session_id')::text AS "Value" FROM app.record_signature s
                    WHERE s.pack_record_id = @p0
                       OR s.certification_id IN (SELECT c.id FROM app.certification c WHERE c.subject_type = 'pack_record' AND c.subject_id = @p0)
                    ORDER BY s.signed_at, s.id
                    """, [id], ct);
                if (kind == PackRecord)
                {
                    var hiddenFields = await visibility.HiddenFieldsForAsync(userId, (string?)record["record_type"] ?? string.Empty, ct);
                    var entries = await RowsAsync("SELECT to_jsonb(e)::text AS \"Value\" FROM app.pack_record_entry e WHERE e.pack_record_id = @p0 ORDER BY e.seq, e.id", [id], ct);
                    var addenda = await RowsAsync("SELECT to_jsonb(a)::text AS \"Value\" FROM app.pack_record_addendum a WHERE a.pack_record_id = @p0 ORDER BY a.seq, a.id", [id], ct);
                    foreach (var a in addenda) PackFieldMask.Strip(a, hiddenFields);
                    foreach (var e in entries) PackFieldMask.Strip(e, hiddenFields); // Run 12 review fix I1 (fixitems_r6b 1): an entry naming a hidden field loses it too
                    var links = await RowsAsync("SELECT to_jsonb(l)::text AS \"Value\" FROM app.pack_record_link l WHERE l.pack_record_id = @p0 ORDER BY l.created_at, l.id", [id], ct);
                    // Run 13 R5 FX13-3 D1 (CSE-25 residual): the follow-up role "incident" reads null for a requester an incident type is hidden from
                    var hiddenTypes = await visibility.HiddenTypesForAsync(userId, ct);
                    if (PackLinkRoleMask.Hides(hiddenTypes)) foreach (var l in links) PackLinkRoleMask.Row(l);
                    // Run 13 R5 FX13-4 CSE-25 (SA-63): a link to a record of a type hidden from the requester is not in the packet at all
                    var hiddenTargets = await PackLinkRoleMask.HiddenTargetsAsync(db, links.Select(PackLinkRoleMask.TargetOf).OfType<Guid>(), hiddenTypes, ct);
                    links.RemoveAll(l => PackLinkRoleMask.TargetOf(l) is { } t && hiddenTargets.Contains(t));
                    Add("entries", "Entries", Clean(entries, costs), "seq", "entry_kind", "status", "occurred_at", "recorded_at");
                    Add("addenda", "Addenda", Clean(addenda, costs), "seq", "kind", "field_code", "reason", "created_at");
                    Add("signatures", "Signatures", Clean(signatures, costs), "slot_no", "signer_name_printed", "meaning", "meaning_label", "signed_at", "level"); // Run 15 R1 (REC-07-AC2): the stored label
                    Add("links", "Links", Clean(links, costs), "link_kind", "target_id", "role", "created_at", "ended_at");
                    return new SafetyParts("Pack record", (string?)record["title"] ?? id.ToString(), site, costs, record, parts, trail);
                }

                var assetId = Guid.TryParse((string?)record["asset_id"], out var aid) ? aid : (Guid?)null;
                List<JsonObject> asset = assetId is { } a1
                    ? Clean(await RowsAsync("SELECT (to_jsonb(t) - 'search_vector')::text AS \"Value\" FROM app.asset t WHERE t.id = @p0", [a1], ct), costs)
                    : [];
                Add("inspection_records", "Inspection records", Pack("inspection_records"), packCols);
                Add("asset", "Asset", asset, "id", "tag", "name", "status");
                Add("signatures", "Signatures", Clean(signatures, costs), "slot_no", "signer_name_printed", "meaning", "meaning_label", "signed_at", "level"); // Run 15 R1 (REC-07-AC2): the stored label
                return new SafetyParts("Certification", (string?)record["title"] ?? id.ToString(), site, costs, record, parts, trail);
            }

            case Permit:
            {
                var permit = Clean((await RowsAsync("SELECT to_jsonb(t)::text AS \"Value\" FROM app.work_order_permit t WHERE t.id = @p0", [id], ct)).Single(), costs);
                var entries = await RowsAsync("""
                    SELECT (to_jsonb(e) || jsonb_build_object('entered_by_name', u.full_name))::text AS "Value" FROM app.permit_field_entry e
                    LEFT JOIN app.app_user u ON u.org_id = e.org_id AND u.id = e.entered_by
                    WHERE e.work_order_permit_id = @p0 ORDER BY e.field_key, e.entry_seq, e.id
                    """, [id], ct);
                var signatures = await RowsAsync("""
                    SELECT (to_jsonb(s) - 'signed_content' - 'session_id')::text AS "Value" FROM app.record_signature s WHERE s.work_order_permit_id = @p0 ORDER BY s.signed_at, s.id
                    """, [id], ct);
                var linked = await RowsAsync("""
                    SELECT (to_jsonb(l) || jsonb_build_object('permit_number', p.permit_number, 'permit_status', p.status))::text AS "Value" FROM app.permit_link l
                    LEFT JOIN app.work_order_permit p ON p.org_id = l.org_id AND p.id = CASE WHEN l.permit_id = @p0 THEN l.target_permit_id ELSE l.permit_id END
                    WHERE (l.permit_id = @p0 OR l.target_permit_id = @p0) AND l.target_permit_id IS NOT NULL ORDER BY l.created_at, l.id
                    """, [id], ct);
                var orders = (await RowsWithSiteAsync("""
                    SELECT jsonb_build_object('id', w.id, 'work_order_id', w.id, 'number', w.number, 'title', w.title, 'status', w.status)::text AS "Value", w.site_id AS "SiteId"
                    FROM app.work_order w
                    WHERE w.id IN (SELECT p.work_order_id FROM app.work_order_permit p WHERE p.id = @p0
                                   UNION SELECT l.target_work_order_id FROM app.permit_link l WHERE l.permit_id = @p0 AND l.target_work_order_id IS NOT NULL)
                    ORDER BY w.number
                    """, [id], ct)).Where(o => o.SiteId is { } s && granted.HasForSite(Areas.WorkOrders, Actions.View, s)).Select(o => o.Row).ToList();
                Add("post_sign_entries", "Entries after signing", Clean(entries, costs), "field_key", "entry_seq", "value", "occurred_at", "entered_by_name");
                Add("signatures", "Signatures", Clean(signatures, costs), "slot_no", "signer_name_printed", "meaning", "meaning_label", "signed_at", "level"); // Run 15 R1 (REC-07-AC2): the stored label
                Add("linked_permits", "Linked permits", Clean(linked, costs), "link_kind", "permit_number", "permit_status", "created_at", "ended_at");
                Add("work_orders", "Work orders", orders, "number", "title", "status");
                return new SafetyParts("Permit", (string?)permit["permit_number"] ?? id.ToString(), site, costs, permit, parts, trail);
            }

            case Vehicle:
                return await VehiclePartsAsync(granted, id, site, costs, all, parts, trail, Add, ct);
            case Appliance:
                return await AppliancePartsAsync(granted, userId, id, site, costs, all, parts, trail, ct);
            case Instrument:
                return await InstrumentPartsAsync(userId, id, site, costs, parts, trail, ct);
            default:
            {
                var asset = Clean((await RowsAsync("SELECT (to_jsonb(t) - 'search_vector')::text AS \"Value\" FROM app.asset t WHERE t.id = @p0", [id], ct)).Single(), costs);
                var procedures = await RowsAsync("""
                    SELECT jsonb_build_object('id', d.id, 'document_id', d.id, 'title', d.title, 'document_kind_code', d.document_kind_code, 'status', d.status,
                      'current_revision_no', d.current_revision_no)::text AS "Value"
                    FROM app.document d
                    WHERE d.document_kind_code IS NOT NULL AND d.status <> 'archived'
                      AND (d.asset_id = @p0 OR EXISTS (SELECT 1 FROM app.document_link l WHERE l.org_id = d.org_id AND l.document_id = d.id AND l.target_kind = 'asset'
                                                       AND l.target_id = @p0 AND l.ended_at IS NULL))
                    ORDER BY d.title, d.id
                    """, [id], ct);
                // Run 12 review fix I2 (fixitems_r6b 2, RS roles): a procedure is listed only with documents.view at its own site (the site of its
                // header pack record; a document without one takes the asset's site), so its title, kind and revision never reach anyone else
                var shown = new List<JsonObject>();
                foreach (var d in procedures)
                {
                    if (!Guid.TryParse((string?)d["id"], out var docId)) continue;
                    if (granted.HasForSite(Areas.Documents, Actions.View, await ProcedureSiteAsync(docId, ct) ?? site)) shown.Add(d);
                }

                procedures = shown;
                var recordIds = all.Select(r => r.Id).ToArray();
                var certifications = await RowsAsync("""
                    SELECT (to_jsonb(c) || jsonb_build_object('certifier', u.full_name))::text AS "Value" FROM app.certification c
                    LEFT JOIN app.app_user u ON u.org_id = c.org_id AND u.id = c.certifier_user_id
                    WHERE (c.subject_type = 'asset' AND c.subject_id = @p0) OR (c.subject_type = 'pack_record' AND c.subject_id = ANY(@p1))
                    ORDER BY c.certified_at, c.id
                    """, [id, recordIds], ct);
                Add("procedures", "Procedures", procedures, "title", "document_kind_code", "status", "current_revision_no");
                Add("exception_claims", "Exception claims", Pack("exception_claims"), packCols);
                Add("inspections", "Inspections", Pack("inspections"), packCols);
                Add("certifications", "Certifications", Clean(certifications, costs), "certification_type_code", "outcome", "certifier", "certified_at");
                Add(PacketSectionRules.Incidents, "Incidents", Pack(PacketSectionRules.Incidents), packCols);
                var label = (string?)asset["tag"] is { Length: > 0 } tag ? tag : (string?)asset["short_code"] ?? id.ToString();
                return new SafetyParts("Asset safety", label, site, costs, asset, parts, trail);
            }
        }
    }

    /// <summary>
    /// Run 13 R4 (FLT-50, FLT-51; FL22): the sections of a vehicle file packet: the vehicle (disposal date and method kept), its periodic
    /// reports, the evidence of their inspectors, its DVIRs, its holds, its work orders (work_orders.view at their site), its out-of-service
    /// orders, roadside reports and bus tests, and the files in retention (per record type: the count, the earliest review date and the count on
    /// legal hold). Pack records the requester cannot see and fields hidden from them are absent (the shared VisiblePackRowsAsync).
    /// </summary>
    private async Task<SafetyParts> VehiclePartsAsync(EffectiveAccess granted, Guid id, Guid site, bool costs, List<PackRow> all,
        List<(string Name, string Title, IReadOnlyList<JsonObject> Rows, string[] Cols)> parts, List<Guid> trail,
        Action<string, string, IReadOnlyList<JsonObject>, string[]> add, CancellationToken ct)
    {
        var asset = Clean((await RowsAsync("SELECT (to_jsonb(t) - 'search_vector')::text AS \"Value\" FROM app.asset t WHERE t.id = @p0", [id], ct)).Single(), costs);
        List<JsonObject> Pack(string part) => [.. all.Where(r => r.Part == part).Select(r => RecordPacketService.Clean(r.Row, costs))];
        string[] packCols = ["record_type", "title", "status", "occurred_at", "created_at", "closed_at"];
        var holds = await RowsAsync("SELECT to_jsonb(h)::text AS \"Value\" FROM app.hold h WHERE h.target_kind = 'asset' AND h.target_id = @p0 ORDER BY h.created_at, h.id", [id], ct);
        var orders = (await RowsWithSiteAsync("""
            SELECT jsonb_build_object('id', w.id, 'number', w.number, 'title', w.title, 'status', w.status, 'created_at', w.created_at)::text AS "Value", w.site_id AS "SiteId"
            FROM app.work_order w WHERE w.id IN (SELECT a.work_order_id FROM app.work_order_asset a WHERE a.asset_id = @p0 AND a.removed_at IS NULL) ORDER BY w.number
            """, [id], ct)).Where(o => o.SiteId is { } s && granted.HasForSite(Areas.WorkOrders, Actions.View, s)).Select(o => o.Row).ToList();
        var recordIds = all.Select(r => r.Id).Concat(RowIds(orders)).Distinct().ToArray();
        var files = await RowsAsync("""
            SELECT jsonb_build_object('record_type', t.code, 'record_type_name', t.name, 'count', count(*), 'earliest_review_date', min(s.retain_until) FILTER (WHERE s.status <> 'held'),
              'on_hold', count(*) FILTER (WHERE s.status = 'held'))::text AS "Value"
            FROM rules.retention_stamp s JOIN rules.record_type t ON t.id = s.record_type_id WHERE s.record_id = ANY(@p0) GROUP BY t.code, t.name ORDER BY t.code
            """, [recordIds], ct);
        add("vehicle", "Vehicle", [asset], ["tag", "name", "status", "serial_number", "disposal_date", "disposal_method"]);
        add("periodic_inspections", "Periodic inspections", Pack("periodic_inspections"), packCols);
        add("inspector_evidence", "Inspector evidence", Pack("inspector_evidence"), packCols);
        add("dvirs", "Driver vehicle inspection reports", Pack("dvirs"), packCols);
        add("holds", "Holds", Clean(holds, costs), ["reason_code", "state", "started_at", "restored_at"]);
        add("work_orders", "Work orders", orders, ["number", "title", "status"]);
        add("out_of_service_orders", "Out-of-service orders", Pack("out_of_service_orders"), packCols);
        add("roadside_inspections", "Roadside inspections", Pack("roadside_inspections"), packCols);
        add("bus_tests", "Bus emergency exit tests", Pack("bus_tests"), packCols);
        add("files_in_retention", "Files in retention", files, ["record_type_name", "count", "earliest_review_date", "on_hold"]);
        var label = (string?)asset["tag"] is { Length: > 0 } tag ? tag : id.ToString();
        return new SafetyParts("Vehicle file", label, site, costs, asset, parts, trail);
    }

    /// <summary>
    /// Run 14 R6 (REF-66; spec 4.5, 8.1): the sections of an appliance packet in the spec order (PacketSectionRules.ApplianceSections; those the
    /// class's appliance_file lists), then the audit trail: the appliance with the cover facts the class names and the line "a list of facts, not
    /// a certification"; its revisions (attribute history, old values kept); the pack records of each section (types from appliance_file, read for
    /// the requester, hidden fields absent); the stamps those records carry (never the live qualification); retention (the anchor and end of the
    /// appliance and its records); holds and flags; and the sections the pack module contributes (IAppliancePacketSections, read for the
    /// requester; a section a contributor leaves out is absent). Generic: no pack, record type or attribute code is named here.
    /// </summary>
    private async Task<SafetyParts> AppliancePartsAsync(EffectiveAccess granted, Guid userId, Guid id, Guid site, bool costs, List<PackRow> all,
        List<(string Name, string Title, IReadOnlyList<JsonObject> Rows, string[] Cols)> parts, List<Guid> trail, CancellationToken ct)
    {
        var (file, classCode) = await ApplianceFileOfAsync(id, ct) ?? throw new InvalidOperationException("The asset's class declares no appliance_file.");
        var listed = (file["sections"] as JsonArray ?? []).Select(x => (string?)x).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var asset = Clean((await RowsAsync("SELECT (to_jsonb(t) - 'search_vector')::text AS \"Value\" FROM app.asset t WHERE t.id = @p0", [id], ct)).Single(), costs);
        var history = await RowsAsync("""
            SELECT to_jsonb(h)::text AS "Value" FROM app.attribute_value_history h WHERE h.subject_kind = 'asset' AND h.subject_id = @p0 ORDER BY h.attribute_code, h.effective_from, h.created_at, h.id
            """, [id], ct);
        var cover = new JsonObject
        {
            ["tag"] = (string?)asset["tag"], ["name"] = (string?)asset["name"], ["status"] = (string?)asset["status"],
            ["statement"] = "This appliance file is a list of facts, not a certification.",
        };
        var coverFacts = (file["cover_facts"] as JsonArray ?? []).Select(x => (string?)x).OfType<string>().ToList();
        foreach (var fact in coverFacts) cover[fact] = CurrentValue(history, fact);
        var packCols = new[] { "record_type", "title", "status", "occurred_at", "created_at", "closed_at" };
        List<JsonObject> Pack(string part) => [.. all.Where(r => r.Part == part).Select(r => RecordPacketService.Clean(r.Row, costs))];

        // the stamps of the pack records (as stored: the day's number, issuer and status, never the live qualification)
        var stamps = new List<JsonObject>();
        foreach (var r in all)
        {
            var fields = r.Row["fields"] as JsonObject;
            foreach (var key in new[] { "performer_cert", "supervisor_cert" })
            {
                if (fields?[key] is not JsonValue v || !v.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text)) continue;
                JsonObject? stamp;
                try
                {
                    stamp = JsonNode.Parse(text) as JsonObject;
                }
                catch (System.Text.Json.JsonException)
                {
                    stamp = null;
                }

                if (stamp is null) continue;
                stamps.Add(new JsonObject
                {
                    ["record_kind"] = "pack_record", ["record_id"] = r.Id.ToString(), ["record_type"] = r.TypeCode, ["field"] = key, ["as_of"] = stamp["as_of"]?.DeepClone(),
                    ["basis"] = stamp["basis"]?.DeepClone(), ["role"] = stamp["role"]?.DeepClone(), ["performer"] = (stamp["performer"] ?? stamp)?.DeepClone(),
                    ["supervisor"] = stamp["supervisor"]?.DeepClone(), ["flags"] = stamp["flags"]?.DeepClone(),
                });
            }
        }

        var recordIds = all.Select(r => r.Id).Append(id).Distinct().ToArray();
        var retention = await RowsAsync("""
            SELECT jsonb_build_object('record_type', t.code, 'record_id', s.record_id, 'retain_until', s.retain_until, 'status', s.status, 'policy_version', s.policy_version,
              'anchors', (SELECT coalesce(jsonb_agg(jsonb_build_object('clock_slot', a.clock_slot, 'anchor_event', a.anchor_event, 'anchor_date', a.anchor_date) ORDER BY a.clock_slot), '[]'::jsonb)
                          FROM rules.retention_anchor_stamp a WHERE a.org_id = s.org_id AND a.record_id = s.record_id))::text AS "Value"
            FROM rules.retention_stamp s JOIN rules.record_type t ON t.id = s.record_type_id WHERE s.record_id = ANY(@p0)
            UNION ALL
            SELECT jsonb_build_object('record_type', t.code, 'record_id', a.record_id, 'retain_until', NULL, 'status', 'no end date', 'clock_slot', a.clock_slot,
              'anchor_event', a.anchor_event, 'anchor_date', a.anchor_date)::text
            FROM rules.retention_anchor_stamp a JOIN rules.record_type t ON t.id = a.record_type_id
            WHERE a.record_id = ANY(@p0) AND NOT EXISTS (SELECT 1 FROM rules.retention_stamp s WHERE s.org_id = a.org_id AND s.record_id = a.record_id)
            """, [recordIds], ct);
        var holds = await RowsAsync("""
            SELECT jsonb_build_object('kind', 'hold', 'reason_code', h.reason_code, 'state', h.state, 'started_at', h.started_at, 'restored_at', h.restored_at)::text AS "Value"
            FROM app.hold h WHERE h.target_kind = 'asset' AND h.target_id = @p0
            UNION ALL
            SELECT jsonb_build_object('kind', 'legal_hold', 'record_id', l.scope_record_id, 'placed_at', l.created_at, 'released_at', l.released_at)::text
            FROM rules.legal_hold l WHERE l.scope_record_id = ANY(@p1)
            UNION ALL
            SELECT jsonb_build_object('kind', 'flag', 'flag', d.code, 'label', d.name, 'set_at', f.created_at, 'cleared_at', f.cleared_at)::text
            FROM app.asset_pack_flag f JOIN platform.pack_flag_definition d ON d.id = f.pack_flag_definition_id WHERE f.asset_id = @p0
            """, [id, recordIds], ct);

        // the pack module's own sections (its tables), read for the requester
        var contributed = new List<Wrenchwell.Modules.Reporting.Contracts.PacketSectionRows>();
        foreach (var c in applianceSections.Where(s => classCode is not null && s.ClassCodes.Contains(classCode)))
            contributed.AddRange(await c.GatherAsync(new Wrenchwell.Modules.Reporting.Contracts.AppliancePacketRequest(id, userId, site, DateTimeOffset.UtcNow), ct));

        var core = new Dictionary<string, (string Title, List<JsonObject> Rows, string[] Cols)>(StringComparer.Ordinal)
        {
            ["appliance"] = ("Appliance", [cover], ["tag", "name", "status", .. coverFacts, "statement"]),
            ["revisions"] = ("Revisions", Clean(history, costs), ["attribute_code", "value", "effective_from", "edit_kind", "reason", "created_at"]),
            ["certification_stamps"] = ("Certification stamps", stamps, ["record_kind", "record_type", "as_of", "basis", "role", "flags"]),
            ["retention"] = ("Retention", retention, ["record_type", "record_id", "retain_until", "status"]),
            ["holds_and_flags"] = ("Holds and flags", Clean(holds, costs), ["kind", "reason_code", "flag", "state", "set_at", "cleared_at"]),
        };
        foreach (var section in PacketSectionRules.ApplianceSections.Where(listed.Contains))
        {
            var (title, rows, cols) = core.TryGetValue(section, out var c) ? c : (Title(section), Pack(section), packCols);
            var fromModule = contributed.Where(x => x.Section == section).ToList();
            if (!core.ContainsKey(section) && !all.Any(r => r.Part == section) && fromModule.Count == 0 && !(file["record_types"]?[section] is JsonArray)) continue; // nobody serves it: absent
            var merged = new List<JsonObject>(rows);
            foreach (var m in fromModule)
            {
                merged.AddRange(m.Rows.Select(r => RecordPacketService.Clean((JsonObject)r.DeepClone(), costs)));
                trail.AddRange(m.TrailIds);
                if (!core.ContainsKey(section) && m.Columns.Count > 0) cols = [.. m.Columns];
                if (!core.ContainsKey(section) && !all.Any(r => r.Part == section)) title = m.Title;
            }

            parts.Add((section, $"{title} ({section})", merged, cols));
            trail.AddRange(RowIds(merged));
        }

        var label = (string?)asset["tag"] is { Length: > 0 } tag ? tag : (string?)asset["short_code"] ?? id.ToString();
        return new SafetyParts("Appliance file", label, site, costs, asset, parts, trail);
    }

    /// <summary>
    /// Run 15 R8 (FDA-52, PD29, PD24; spec 3.5, 4.4): the sections of an instrument packet in the spec order (PacketSectionRules.InstrumentSections),
    /// then the audit trail. The core writes the instrument (identity, flag, class, the attributes the class's instrument_file names as cover facts,
    /// the facility name and address, the site's time zone, the as-of instant and the statement that the packet lists records and makes no claim)
    /// and the retention (the stamp and anchors of the instrument's calibration records); every other section is the pack module's
    /// (IInstrumentPacketSections, read for the requester). Every section is listed, an empty one as empty. Generic: no pack or record type is named.
    /// </summary>
    private async Task<SafetyParts> InstrumentPartsAsync(Guid userId, Guid id, Guid site, bool costs,
        List<(string Name, string Title, IReadOnlyList<JsonObject> Rows, string[] Cols)> parts, List<Guid> trail, CancellationToken ct)
    {
        var (file, classCode) = await InstrumentFileOfAsync(id, ct) ?? throw new InvalidOperationException("The asset's class declares no instrument_file.");
        var asset = Clean((await RowsAsync("SELECT (to_jsonb(t) - 'search_vector')::text AS \"Value\" FROM app.asset t WHERE t.id = @p0", [id], ct)).Single(), costs);
        var history = await RowsAsync("""
            SELECT to_jsonb(h)::text AS "Value" FROM app.attribute_value_history h WHERE h.subject_kind = 'asset' AND h.subject_id = @p0 ORDER BY h.attribute_code, h.effective_from, h.created_at, h.id
            """, [id], ct);
        var facility = await RowsAsync("""
            SELECT jsonb_build_object('facility_name', coalesce(n.name, s.id::text), 'facility_address',
                     concat_ws(', ', nullif(s.address_line1, ''), nullif(s.address_line2, ''), nullif(s.city, ''), nullif(s.region, ''), nullif(s.postal_code, '')),
                     'time_zone', s.time_zone, 'class', (SELECT c.name FROM app.asset_class c JOIN app.asset a ON a.org_id = c.org_id AND a.asset_class_id = c.id WHERE a.id = @p1))::text AS "Value"
            FROM app.site s LEFT JOIN app.location_node n ON n.org_id = s.org_id AND n.id = s.id WHERE s.id = @p0
            """, [site, id], ct);
        var cover = new JsonObject
        {
            ["tag"] = (string?)asset["tag"], ["name"] = (string?)asset["name"], ["status"] = (string?)asset["status"], ["measuring_instrument"] = true,
            ["as_of"] = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture), ["statement"] = InstrumentStatement,
        };
        if (facility.FirstOrDefault() is { } f)
            foreach (var key in new[] { "facility_name", "facility_address", "time_zone", "class" }) cover[key] = f[key]?.DeepClone();
        var coverFacts = (file["cover_facts"] as JsonArray ?? []).Select(x => (string?)x).OfType<string>().ToList();
        foreach (var fact in coverFacts) cover[fact] = CurrentValue(history, fact);

        var contributed = new List<Wrenchwell.Modules.Reporting.Contracts.PacketSectionRows>();
        foreach (var c in instrumentSections.Where(s => classCode is not null && s.ClassCodes.Contains(classCode)))
            contributed.AddRange(await c.GatherAsync(new Wrenchwell.Modules.Reporting.Contracts.InstrumentPacketRequest(id, userId, site, DateTimeOffset.UtcNow), ct));
        var recordIds = contributed.Where(x => x.Section == "calibrations").SelectMany(x => x.TrailIds).Append(id).Distinct().ToArray();
        var retention = await RowsAsync("""
            SELECT jsonb_build_object('record_type', t.code, 'record_id', s.record_id, 'retain_until', s.retain_until, 'status', s.status, 'policy_version', s.policy_version,
              'anchors', (SELECT coalesce(jsonb_agg(jsonb_build_object('clock_slot', a.clock_slot, 'anchor_event', a.anchor_event, 'anchor_date', a.anchor_date) ORDER BY a.clock_slot), '[]'::jsonb)
                          FROM rules.retention_anchor_stamp a WHERE a.org_id = s.org_id AND a.record_id = s.record_id))::text AS "Value"
            FROM rules.retention_stamp s JOIN rules.record_type t ON t.id = s.record_type_id WHERE s.record_id = ANY(@p0)
            UNION ALL
            SELECT jsonb_build_object('record_type', t.code, 'record_id', a.record_id, 'retain_until', NULL, 'status', 'no end date', 'clock_slot', a.clock_slot,
              'anchor_event', a.anchor_event, 'anchor_date', a.anchor_date)::text
            FROM rules.retention_anchor_stamp a JOIN rules.record_type t ON t.id = a.record_type_id
            WHERE a.record_id = ANY(@p0) AND NOT EXISTS (SELECT 1 FROM rules.retention_stamp s WHERE s.org_id = a.org_id AND s.record_id = a.record_id)
            """, [recordIds], ct);
        var core = new Dictionary<string, (string Title, List<JsonObject> Rows, string[] Cols)>(StringComparer.Ordinal)
        {
            ["instrument"] = ("Instrument", [cover], ["tag", "name", "status", "class", "facility_name", "facility_address", "time_zone", .. coverFacts, "as_of", "statement"]),
            ["retention"] = ("Retention", retention, ["record_type", "record_id", "retain_until", "status"]),
        };
        foreach (var section in PacketSectionRules.InstrumentSections)
        {
            var (title, rows, cols) = core.TryGetValue(section, out var c) ? c : (Title(section), new List<JsonObject>(), Array.Empty<string>());
            var merged = new List<JsonObject>(rows);
            foreach (var m in contributed.Where(x => x.Section == section))
            {
                merged.AddRange(m.Rows.Select(r => RecordPacketService.Clean((JsonObject)r.DeepClone(), costs)));
                trail.AddRange(m.TrailIds);
                if (!core.ContainsKey(section))
                {
                    if (m.Columns.Count > 0) cols = [.. m.Columns];
                    title = m.Title;
                }
            }

            parts.Add((section, $"{title} ({section})", merged, cols));
            trail.AddRange(RowIds(merged));
        }

        var label = (string?)asset["tag"] is { Length: > 0 } tag ? tag : id.ToString();
        return new SafetyParts("Instrument file", label, site, costs, cover, parts, trail);
    }

    private static string Title(string code) => char.ToUpperInvariant(code[0]) + code[1..].Replace('_', ' ');

    /// <summary>The value an attribute holds now (the latest changed row followed through its corrections), as text.</summary>
    private static string? CurrentValue(List<JsonObject> history, string code)
    {
        var rows = history.Where(h => (string?)h["attribute_code"] == code).ToList();
        var head = rows.Where(h => (string?)h["edit_kind"] == "changed").OrderBy(h => (string?)h["effective_from"], StringComparer.Ordinal).LastOrDefault();
        for (var guard = 0; head is not null && guard < rows.Count; guard++)
        {
            var next = rows.FirstOrDefault(r => (string?)r["supersedes_id"] == (string?)head["id"]);
            if (next is null) break;
            head = next;
        }

        return head?["value"] switch
        {
            JsonValue v when v.TryGetValue<string>(out var s) => s.Trim('"'),
            JsonNode n => n.ToJsonString().Trim('"'),
            _ => null,
        };
    }

    // ------------------------------------------------------------------------------------------------ the site file (Run 13b R4, HCF-40)

    /// <summary>The page size of the site file's keyset reads (spec 2.6: never one unbounded read).</summary>
    public const int SiteFilePage = 500;

    private static readonly string[] CoreSiteSections = ["retention", "holds_and_flags"];

    /// <summary>
    /// Run 13b R4 (HCF-40, spec 2.6): the rights of a site file packet: records.export (own grant) at the site; reports.export is not needed.
    /// Checked at the request, when the job assembles and at the download.
    /// </summary>
    public static bool HoldsSiteFileRights(EffectiveAccess granted, Guid site)
    {
        ArgumentNullException.ThrowIfNull(granted);
        return granted.OwnSitesFor($"{Areas.Records}.{Actions.Export}") is { } s && (s.AllSites || s.SiteIds.Contains(site));
    }

    /// <summary>The site when it exists in the organization (RLS) and a grant of the requester covers it; null otherwise.</summary>
    private async Task<Guid?> SiteInScopeAsync(EffectiveAccess granted, Guid siteId, CancellationToken ct)
    {
        if (!granted.Grants.Values.Any(g => g.AllSites || g.SiteIds.Contains(siteId))) return null;
        return await db.Database.SqlQuery<Guid>($"SELECT s.id AS \"Value\" FROM app.site s WHERE s.id = {siteId}").Select(g => (Guid?)g).FirstOrDefaultAsync(ct);
    }

    /// <summary>The site file block of the content in force (section code to record type codes, merged over the packs that declare one) and their notices.</summary>
    public sealed record SiteFileContent(IReadOnlyDictionary<string, string[]> Sections, IReadOnlyList<string> NoticeLines);

    /// <summary>
    /// The site_file blocks of the packs on (IPackContentInForce, so Reporting reads no switch), merged per section in the code order; and
    /// one header line per applicability notice those packs carry (its code, version and body as the content states them; generic).
    /// Gate 4 fix (CSE-11): only the packs ON AT <paramref name="siteId"/> contribute, each with its content IN FORCE there on <paramref name="now"/>
    /// (IPackContentInForce.ContentsAtSiteAsync, Config-owned, so Reporting reads no switch: RPT-06-AC6).
    /// </summary>
    public async Task<SiteFileContent> SiteFileContentAsync(Guid siteId, DateTimeOffset now, CancellationToken ct)
    {
        var sections = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var notices = new List<string>();
        foreach (var c in await contents.ContentsAtSiteAsync(siteId, now, ct)) // Gate 4 fix (CSE-11): only the packs on AT the site, in force there
        {
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(c.Content);
            }
            catch (System.Text.Json.JsonException)
            {
                continue;
            }

            if (node?[PacketSectionRules.SiteFileKey] is not JsonObject block) continue;
            foreach (var (section, codes) in block)
            {
                if (!PacketSectionRules.SiteFileSections.Contains(section, StringComparer.Ordinal)) continue;
                if (!sections.TryGetValue(section, out var list)) sections[section] = list = [];
                foreach (var code in (codes as JsonArray ?? []).Select(x => (string?)x).OfType<string>())
                {
                    if (!list.Contains(code, StringComparer.Ordinal)) list.Add(code);
                }
            }

            foreach (var n in (node["notices"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if ((string?)n["code"] is not { Length: > 0 } code) continue;
                var version = n["version"]?.ToJsonString().Trim('"');
                var body = (string?)n["body"];
                notices.Add($"Applicability notice {code}, version {version ?? "not stated"}" + (string.IsNullOrWhiteSpace(body) ? "." : $": {body}"));
            }
        }

        return new SiteFileContent(PacketSectionRules.SiteFileSections.Where(sections.ContainsKey).ToDictionary(k => k, k => sections[k].ToArray(), StringComparer.Ordinal), notices);
    }

    /// <summary>
    /// The sections of the site file for <paramref name="userId"/> in the code order (audit_trail excluded): a section whose types are all
    /// hidden from the requester, or that names no type and is not one the core builds (retention, holds_and_flags), is absent.
    /// </summary>
    public async Task<IReadOnlyList<string>> SiteFileSectionsAsync(Guid userId, SiteFileContent content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        var hidden = await visibility.HiddenTypesForAsync(userId, ct);
        return [.. content.Sections.Where(s => CoreSiteSections.Contains(s.Key) || s.Value.Any(c => !hidden.Contains(c))).Select(s => s.Key)];
    }

    /// <summary>The site's name (its root location) and time zone, or null when it does not exist.</summary>
    public async Task<(string Name, string TimeZone)?> SiteAsync(Guid siteId, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<SiteRow>($"""
            SELECT coalesce(n.name, s.id::text) AS "Name", s.time_zone AS "TimeZone" FROM app.site s
            LEFT JOIN app.location_node n ON n.org_id = s.org_id AND n.id = s.id
            WHERE s.id = {siteId}
            """).FirstOrDefaultAsync(ct);
        return row is null ? null : (row.Name, row.TimeZone);
    }

    private sealed class SiteRow
    {
        public string Name { get; set; } = "";
        public string TimeZone { get; set; } = "UTC";
    }

    /// <summary>
    /// The pack records of the site file by section for <paramref name="userId"/>: records of the section's types whose site is
    /// <paramref name="siteId"/> or whose location is in its tree, created or occurring (site-local date) in the range, read by keyset
    /// (created_at, id) <see cref="SiteFilePage"/> at a time; hidden types, sites without pack_records.view and hidden fields are left out.
    /// </summary>
    public async Task<List<PackRow>> SiteFileRowsAsync(EffectiveAccess granted, Guid userId, Guid siteId, DateOnly? from, DateOnly? to, IReadOnlyList<string> sections,
        SiteFileContent content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(granted);
        ArgumentNullException.ThrowIfNull(sections);
        ArgumentNullException.ThrowIfNull(content);
        var hidden = await visibility.HiddenTypesForAsync(userId, ct);
        var zone = (await SiteAsync(siteId, ct))?.TimeZone ?? "UTC";
        var lo = from ?? new DateOnly(1, 1, 1);
        var hi = to ?? new DateOnly(9999, 12, 31);
        const string Where = """
             WHERE t.code = ANY(@p1)
               AND (p.site_id = @p0 OR p.location_node_id IN (SELECT c.descendant_id FROM app.location_closure c WHERE c.org_id = p.org_id AND c.ancestor_id = @p0))
               AND (((p.created_at AT TIME ZONE @p2)::date BETWEEN @p3 AND @p4)
                    OR (p.occurred_at IS NOT NULL AND (p.occurred_at AT TIME ZONE @p2)::date BETWEEN @p3 AND @p4))
            """;
        var rows = new List<PackRow>();
        var fieldsByType = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (var section in sections)
        {
            if (!content.Sections.TryGetValue(section, out var codes)) continue;
            var visible = codes.Where(c => !hidden.Contains(c)).ToArray();
            if (visible.Length == 0) continue;
            DateTimeOffset? afterAt = null;
            var afterId = Guid.Empty;
            while (true)
            {
                var page = afterAt is { } at
                    ? await db.Database.SqlQueryRaw<PackSql>(PackSelect + Where + " AND (p.created_at, p.id) > (@p5, @p6) ORDER BY p.created_at, p.id LIMIT @p7",
                        siteId, visible, zone, lo, hi, at, afterId, SiteFilePage).ToListAsync(ct)
                    : await db.Database.SqlQueryRaw<PackSql>(PackSelect + Where + " ORDER BY p.created_at, p.id LIMIT @p5",
                        siteId, visible, zone, lo, hi, SiteFilePage).ToListAsync(ct);
                foreach (var r in page)
                {
                    if (!granted.HasForSite(Areas.PackRecords, Actions.View, r.SiteId)) continue;
                    var row = JsonNode.Parse(r.Value) as JsonObject ?? [];
                    if (!fieldsByType.TryGetValue(r.TypeCode, out var hiddenFields)) fieldsByType[r.TypeCode] = hiddenFields = await visibility.HiddenFieldsForAsync(userId, r.TypeCode, ct);
                    PackFieldMask.Strip(row, hiddenFields);
                    foreach (var f in hiddenFields) row.Remove(f);
                    rows.Add(new PackRow(section, r.Id, r.SiteId, r.TypeCode, r.CreatedBy, r.AuditReads, row));
                }

                if (page.Count < SiteFilePage) break;
                afterAt = page[^1].CreatedAt;
                afterId = page[^1].Id;
            }
        }

        return rows;
    }

    /// <summary>The field kind of a document reference (PackManifestValidation.FieldKinds).</summary>
    private const string DocumentRefKind = "document_ref";

    /// <summary>
    /// The files the site file's records genuinely link: the current revision's file of each document named by a (visible) field whose layout
    /// kind is document_ref (the record's own layout version, else the type's fields_schema). Gate 4 fix (CSE-9): a text field never pulls a
    /// document, whatever it holds; a document is listed only when it is neither archived nor (a register document) retired, and its OWN site
    /// is one where the requester holds documents.view (an asset document: the asset's site; a register document: its register row's site;
    /// an organization-wide document, asset class or organization-wide register row: only with documents.view on all sites as an own grant).
    /// documents.view at the packet's site stays required. The byte total is what the size cap counts, at the request and again in the build.
    /// </summary>
    public async Task<(List<JsonObject> Files, long Bytes)> SiteFileAttachmentsAsync(EffectiveAccess granted, Guid siteId, IEnumerable<PackRow> rows, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(granted);
        ArgumentNullException.ThrowIfNull(rows);
        if (!granted.HasForSite(Areas.Documents, Actions.View, siteId)) return ([], 0);
        var ids = new HashSet<Guid>();
        var refFields = new Dictionary<(Guid TypeId, int? Layout), IReadOnlySet<string>>();
        foreach (var r in rows)
        {
            if (r.Row["fields"] is not JsonObject fields || fields.Count == 0) continue;
            if (!Guid.TryParse((string?)r.Row["record_type_id"], out var typeId)) continue;
            int? layout = r.Row["layout_version"] is JsonValue lv && lv.TryGetValue<int>(out var n) ? n : null;
            if (!refFields.TryGetValue((typeId, layout), out var refs)) refFields[(typeId, layout)] = refs = await DocumentRefFieldsAsync(typeId, layout, ct);
            foreach (var (code, v) in fields)
            {
                if (refs.Contains(code) && v is JsonValue jv && jv.TryGetValue<string>(out var text) && Guid.TryParse(text, out var g)) ids.Add(g);
            }
        }

        if (ids.Count == 0) return ([], 0);
        var allSites = granted.OwnSitesFor($"{Areas.Documents}.{Actions.View}") is { AllSites: true };
        var files = new List<JsonObject>();
        foreach (var chunk in ids.Chunk(SiteFilePage))
        {
            foreach (var (row, docSite) in await RowsWithSiteAsync("""
                SELECT (jsonb_build_object('document_id', d.id, 'document_title', d.title, 'revision_no', r.revision_no, 'file_id', f.id, 'name', f.original_name,
                  'content_type', f.content_type, 'size_bytes', f.size_bytes, 'sha256', f.sha256, 'uploaded_at', r.created_at, 'status', f.status, 'scan_status', f.scan_status)
                  || jsonb_build_object('__org_wide', d.asset_id IS NULL AND cd.site_id IS NULL))::text AS "Value",
                  CASE WHEN d.asset_id IS NOT NULL THEN (SELECT n.id FROM app.asset a JOIN app.location_closure c ON c.org_id = a.org_id AND c.descendant_id = a.location_id
                                                         JOIN app.location_node n ON n.org_id = c.org_id AND n.id = c.ancestor_id AND n.is_root
                                                         WHERE a.org_id = d.org_id AND a.id = d.asset_id LIMIT 1)
                       ELSE cd.site_id END AS "SiteId"
                FROM app.document d
                LEFT JOIN app.controlled_document cd ON cd.org_id = d.org_id AND cd.document_id = d.id
                JOIN LATERAL (SELECT x.revision_no, x.created_at, x.org_id, x.file_object_id FROM app.document_revision x
                              WHERE x.org_id = d.org_id AND x.document_id = d.id AND x.file_object_id IS NOT NULL
                              ORDER BY (x.revision_no = d.current_revision_no) DESC NULLS LAST, x.revision_no DESC LIMIT 1) r ON true
                JOIN app.file_object f ON f.org_id = r.org_id AND f.id = r.file_object_id
                WHERE d.id = ANY(@p0) AND d.status <> 'archived' AND d.archived_at IS NULL AND (cd.id IS NULL OR cd.retired_at IS NULL)
                ORDER BY d.title, d.id
                """, [chunk], ct))
            {
                // an asset or register document whose site cannot be resolved (SiteId null, not organization-wide) is never shown
                var shown = docSite is { } ds ? granted.HasForSite(Areas.Documents, Actions.View, ds) : allSites && row["__org_wide"] is JsonValue ow && ow.TryGetValue<bool>(out var w) && w;
                row.Remove("__org_wide");
                if (shown) files.Add(row);
            }
        }

        var bytes = files.Sum(f => (long?)f["size_bytes"] ?? 0L);
        return (files, bytes);
    }

    /// <summary>The field codes of kind document_ref of a record type at the record's layout version (else the type's fields_schema).</summary>
    private async Task<IReadOnlySet<string>> DocumentRefFieldsAsync(Guid recordTypeId, int? layoutVersion, CancellationToken ct)
    {
        var t = await db.Set<RecordType>().AsNoTracking().Where(x => x.Id == recordTypeId).Select(x => new { x.Layouts, x.FieldsSchema }).SingleOrDefaultAsync(ct);
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (t is null) return result;
        JsonArray? fields = null;
        if (layoutVersion is { } v && t.Layouts is { } l && JsonNode.Parse(l) is JsonArray layouts
            && layouts.OfType<JsonObject>().FirstOrDefault(x => (int?)x["layout_version"] == v) is { } layout)
            fields = layout["fields"] as JsonArray ?? [];
        else if (t.FieldsSchema is { } fs)
            fields = JsonNode.Parse(fs) as JsonArray;
        foreach (var f in (fields ?? []).OfType<JsonObject>())
        {
            if ((string?)f["kind"] == DocumentRefKind && (string?)f["code"] is { Length: > 0 } code) result.Add(code);
        }

        return result;
    }

    /// <summary>The permissions the site file's contributors of the named record types require at the site (area.verb).</summary>
    public IReadOnlyList<string> SiteFilePermissions(SiteFileContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var codes = content.Sections.Values.SelectMany(v => v).ToHashSet(StringComparer.Ordinal);
        return [.. siteFileSections.Where(s => s.RecordTypeCodes.Any(codes.Contains)).Select(s => s.RequiredPermission).OfType<string>().Distinct()];
    }

    /// <summary>
    /// The site file's sections for the requester in the code order: the pack records of each section (keyset read), the contributors' rows,
    /// and the two core sections (retention: the stamps and anchors of the records; holds_and_flags: their legal holds). The record row of the
    /// packet is the site with the range and the header lines. <paramref name="readsLogged"/> as for <see cref="PartsAsync"/>.
    /// Review nit (R4-2): <paramref name="sectionDone"/>, when given, is told the number of sections built after each one (the caller writes
    /// the job's progress in its own unit), so a status read sees the count move while the build runs.
    /// </summary>
    public async Task<(SafetyParts Parts, List<JsonObject> Files, IReadOnlyList<string> NoticeLines)> SiteFilePartsAsync(EffectiveAccess granted, Guid userId, Guid siteId,
        DateOnly? from, DateOnly? to, DateTimeOffset asOf, IReadOnlySet<Guid> readsLogged, CancellationToken ct, Func<int, Task>? sectionDone = null)
    {
        ArgumentNullException.ThrowIfNull(granted);
        ArgumentNullException.ThrowIfNull(readsLogged);
        var costs = granted.HasForSite(Areas.WorkOrders, Actions.ViewCosts, siteId);
        var content = await SiteFileContentAsync(siteId, asOf, ct);
        var sections = await SiteFileSectionsAsync(userId, content, ct);
        var all = (await SiteFileRowsAsync(granted, userId, siteId, from, to, sections, content, ct))
            .Where(r => !r.AuditReads || r.CreatedBy == userId || readsLogged.Contains(r.Id)).ToList();
        var (files, _) = await SiteFileAttachmentsAsync(granted, siteId, all, ct);
        var name = (await SiteAsync(siteId, ct))?.Name ?? siteId.ToString();
        var recordIds = all.Select(r => r.Id).Distinct().ToArray();
        var trail = new List<Guid>(recordIds);
        var packCols = new[] { "record_type", "title", "status", "occurred_at", "created_at", "closed_at" };
        var named = content.Sections.Values.SelectMany(v => v).ToHashSet(StringComparer.Ordinal);
        var contributed = new List<Wrenchwell.Modules.Reporting.Contracts.PacketSectionRows>();
        foreach (var c in siteFileSections.Where(s => s.RecordTypeCodes.Any(named.Contains)))
            contributed.AddRange(await c.GatherAsync(new Wrenchwell.Modules.Reporting.Contracts.SiteFilePacketRequest(siteId, from, to, userId, asOf), ct));

        var parts = new List<(string Name, string Title, IReadOnlyList<JsonObject> Rows, string[] Cols)>();
        foreach (var section in sections)
        {
            var cols = packCols;
            List<JsonObject> rows;
            if (section == CoreSiteSections[0])
            {
                rows = recordIds.Length == 0 ? [] : await RowsAsync("""
                    SELECT jsonb_build_object('record_type', t.code, 'record_id', s.record_id, 'retain_until', s.retain_until, 'status', s.status, 'policy_version', s.policy_version,
                      'anchors', (SELECT coalesce(jsonb_agg(jsonb_build_object('clock_slot', a.clock_slot, 'anchor_event', a.anchor_event, 'anchor_date', a.anchor_date) ORDER BY a.clock_slot), '[]'::jsonb)
                                  FROM rules.retention_anchor_stamp a WHERE a.org_id = s.org_id AND a.record_id = s.record_id))::text AS "Value"
                    FROM rules.retention_stamp s JOIN rules.record_type t ON t.id = s.record_type_id WHERE s.record_id = ANY(@p0)
                    ORDER BY t.code, s.record_id
                    """, [recordIds], ct);
                cols = ["record_type", "record_id", "retain_until", "status"];
            }
            else if (section == CoreSiteSections[1])
            {
                rows = recordIds.Length == 0 ? [] : await RowsAsync("""
                    SELECT jsonb_build_object('id', l.id, 'kind', 'legal_hold', 'record_id', l.scope_record_id, 'placed_at', l.created_at, 'released_at', l.released_at)::text AS "Value"
                    FROM rules.legal_hold l WHERE l.scope_record_id = ANY(@p0) ORDER BY l.created_at, l.id
                    """, [recordIds], ct);
                cols = ["kind", "record_id", "placed_at", "released_at"];
            }
            else
            {
                rows = [.. all.Where(r => r.Part == section).Select(r => RecordPacketService.Clean((JsonObject)r.Row.DeepClone(), costs))];
            }

            foreach (var m in contributed.Where(x => x.Section == section))
            {
                if (rows.Count == 0 && m.Columns.Count > 0) cols = [.. m.Columns];
                rows.AddRange(m.Rows.Select(r => RecordPacketService.Clean((JsonObject)r.DeepClone(), costs)));
                trail.AddRange(m.TrailIds);
            }

            parts.Add((section, $"{Title(section)} ({section})", rows, cols));
            trail.AddRange(RowIds(rows));
            if (sectionDone is not null) await sectionDone(parts.Count);
        }

        var record = new JsonObject
        {
            ["site_id"] = siteId.ToString(), ["site"] = name, ["from"] = from?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ["to"] = to?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), ["records_listed"] = recordIds.Length,
            ["notices"] = new JsonArray([.. content.NoticeLines.Select(l => (JsonNode)JsonValue.Create(l)!)]),
        };
        return (new SafetyParts("Site file", name, siteId, costs, record, parts, trail.Distinct().ToList()), files, content.NoticeLines);
    }

    // ------------------------------------------------------------------------------------------------ pack records of a packet

    private const string PackSelect = """
        SELECT (to_jsonb(p) || jsonb_build_object('record_type', t.code))::text AS "Value", p.id AS "Id", p.site_id AS "SiteId", t.code AS "TypeCode",
          p.created_by AS "CreatedBy", t.audit_reads AS "AuditReads", p.created_at AS "CreatedAt"
        FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id
        """;

    /// <summary>The pack records a packet of <paramref name="kind"/> may carry, by section, kept to those <paramref name="userId"/> may see (masked).</summary>
    private async Task<List<PackRow>> VisiblePackRowsAsync(EffectiveAccess granted, Guid userId, string kind, Guid id, CancellationToken ct)
    {
        var hidden = await visibility.HiddenTypesForAsync(userId, ct);
        var rows = new List<PackRow>();
        async Task AddAsync(string part, string where, params object[] args)
        {
            var sql = PackSelect + " WHERE " + where + " ORDER BY p.created_at, p.id";
            foreach (var r in await db.Database.SqlQueryRaw<PackSql>(sql, args).ToListAsync(ct))
            {
                if (hidden.Contains(r.TypeCode) || !granted.HasForSite(Areas.PackRecords, Actions.View, r.SiteId)) continue;
                var row = JsonNode.Parse(r.Value) as JsonObject ?? [];
                var hiddenFields = await visibility.HiddenFieldsForAsync(userId, r.TypeCode, ct);
                PackFieldMask.Strip(row, hiddenFields);
                // Run 13 R4 (FLT-50-AC5): a hidden field the record also keeps in a column of its own (the occurrence's late_reason) is absent too
                foreach (var f in hiddenFields) row.Remove(f);
                rows.Add(new PackRow(part, r.Id, r.SiteId, r.TypeCode, r.CreatedBy, r.AuditReads, row));
            }
        }

        // a pack record linked to the procedure (kind document) or to one of its revisions (kind document_revision), or naming it in a procedure field
        const string LinkedToProcedure = """
            EXISTS (SELECT 1 FROM app.pack_record_link l WHERE l.org_id = p.org_id AND l.pack_record_id = p.id AND l.ended_at IS NULL
                    AND ((l.link_kind = @p2 AND l.target_id = @p0)
                         OR (l.link_kind = @p3 AND l.target_id IN (SELECT r.id FROM app.document_revision r WHERE r.document_id = @p0))))
            """;
        const string OfAsset = """
            (p.asset_id = @p0 OR EXISTS (SELECT 1 FROM app.pack_record_link l WHERE l.org_id = p.org_id AND l.pack_record_id = p.id AND l.ended_at IS NULL
                                         AND l.link_kind = @p2 AND l.target_id = @p0))
            """;
        switch (kind)
        {
            case Procedure:
                const string Doc = Run12SafetyValues.LinkDocument;
                const string Rev = Run12SafetyValues.LinkDocumentRevision;
                await AddAsync("inspections", "t.code = @p1 AND (" + LinkedToProcedure + " OR p.fields ->> @p4 = @p0::text)",
                    id, InspectionRegisterCodes.InspectionType, Doc, Rev, InspectionRegisterCodes.FieldProcedure);
                await AddAsync("lockout_records", "t.code = @p1 AND " + LinkedToProcedure, id, LockoutValues.RecordType, Doc, Rev);
                await AddAsync(PacketSectionRules.Incidents, "t.code = @p1 AND " + LinkedToProcedure, id, PackR6Values.Incident, Doc, Rev);
                break;
            case PackRecord:
            case PacketSectionRules.DataPackage:
                await AddAsync("record", "p.id = @p0", id);
                break;
            case Certification:
                await AddAsync("record", "p.id = @p0", id);
                await AddAsync("inspection_records", """
                    p.id <> @p0 AND p.id IN (SELECT l.target_id FROM app.pack_record_link l WHERE l.pack_record_id = @p0 AND l.link_kind = ANY(@p1) AND l.ended_at IS NULL
                                            UNION SELECT l.pack_record_id FROM app.pack_record_link l WHERE l.target_id = @p0 AND l.link_kind = ANY(@p1) AND l.ended_at IS NULL)
                    """, id, new[] { Run12SafetyValues.LinkPackRecord, Run12SafetyValues.LinkInspection });
                break;
            case Vehicle:
            {
                // Run 13 R4 (FLT-50): the vehicle's records by section (the class's vehicle_file names each type); the evidence of the people who
                // inspected it (an evidence record naming an inspector of its periodic reports)
                if (await VehicleFileAsync(id, ct) is not { } vf) break;
                // Run 13 R5 FLT-58 (contract 4): a record corrected to this vehicle by addendum is listed here too (its effective vehicle); a record
                // filed against this vehicle and corrected away stays listed (its asset_id never changes) and says "corrected to <tag>"
                var correctedTo = (await PackRecordVehicles.CorrectedToAsync(db, id, ct)).ToArray();
                const string OfVehicle = "t.code = @p1 AND (p.asset_id = @p0 OR p.id = ANY(@p2))";
                var first = rows.Count;
                await AddAsync("periodic_inspections", OfVehicle, id, Code(vf, "periodic_record_type"), correctedTo);
                await AddAsync("dvirs", OfVehicle, id, Code(vf, "dvir_record_type"), correctedTo);
                await AddAsync("out_of_service_orders", OfVehicle, id, Code(vf, "order_record_type"), correctedTo);
                await AddAsync("roadside_inspections", OfVehicle, id, Code(vf, "roadside_record_type"), correctedTo);
                await AddAsync("bus_tests", OfVehicle, id, Code(vf, "bus_record_type"), correctedTo);
                await MarkCorrectedAwayAsync(rows.Skip(first).ToList(), id, ct);
                await AddAsync("inspector_evidence", """
                    t.code = ANY(@p1) AND p.fields ->> 'employee' IN (SELECT r.fields ->> 'inspector_user' FROM app.pack_record r JOIN rules.record_type rt ON rt.id = r.record_type_id
                                                                  WHERE rt.code = @p2 AND r.asset_id = @p0 AND r.fields ->> 'inspector_user' IS NOT NULL)
                    """, id, Codes(vf, "evidence_record_types"), Code(vf, "periodic_record_type"));
                break;
            }
            case Appliance:
            {
                // Run 14 R6 (REF-66, spec 8.1): the appliance's pack records by section (the class's appliance_file record_types names each type)
                if ((await ApplianceFileAsync(id, ct))?["record_types"] is not JsonObject types) break;
                foreach (var (section, codes) in types)
                {
                    var list = (codes as JsonArray ?? []).Select(x => (string?)x).OfType<string>().ToArray();
                    if (list.Length > 0) await AddAsync(section, "t.code = ANY(@p1) AND " + OfAsset, id, list, Run12SafetyValues.LinkAsset);
                }

                break;
            }

            case AssetSafety:
                await AddAsync("exception_claims", "t.code = @p1 AND " + OfAsset, id, ProcedureSafetyCodes.ExceptionRecordType, Run12SafetyValues.LinkAsset);
                await AddAsync("inspections", "t.code = @p1 AND " + OfAsset, id, InspectionRegisterCodes.InspectionType, Run12SafetyValues.LinkAsset);
                await AddAsync(PacketSectionRules.Incidents, "t.code = @p1 AND " + OfAsset, id, PackR6Values.Incident, Run12SafetyValues.LinkAsset);
                break;
        }

        return rows; // a type hidden from the requester (the incident type for a requester without the view) never reaches a section
    }

    /// <summary>Run 13 R5 FLT-58: a row of this vehicle whose effective vehicle is another one carries "corrected to &lt;tag&gt;" (corrected_to).</summary>
    private async Task MarkCorrectedAwayAsync(List<PackRow> vehicleRows, Guid vehicle, CancellationToken ct)
    {
        var own = vehicleRows.Where(r => Guid.TryParse((string?)r.Row["asset_id"], out var a) && a == vehicle).ToList();
        if (own.Count == 0) return;
        var effective = await PackRecordVehicles.EffectiveAsync(db, [.. own.Select(r => (r.Id, (Guid?)vehicle))], ct);
        var moved = own.Where(r => effective.GetValueOrDefault(r.Id) is { } e && e != vehicle).ToList();
        if (moved.Count == 0) return;
        var targets = moved.Select(r => effective[r.Id]!.Value).Distinct().ToList();
        var tags = await db.Set<Asset>().AsNoTracking().Where(a => targets.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Tag, ct);
        foreach (var r in moved) r.Row["corrected_to"] = $"corrected to {tags.GetValueOrDefault(effective[r.Id]!.Value) ?? effective[r.Id]!.Value.ToString()}";
    }

    private sealed class PackSql
    {
        public string Value { get; set; } = "";
        public Guid Id { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid SiteId { get; set; }
        public string TypeCode { get; set; } = "";
        public Guid CreatedBy { get; set; }
        public bool AuditReads { get; set; }
    }

    // ------------------------------------------------------------------------------------------------ sites

    /// <summary>A procedure's site: the site of its header pack record (the header of the newest revision first); null when it is not a procedure.</summary>
    public async Task<Guid?> ProcedureSiteAsync(Guid documentId, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT p.site_id AS "Value" FROM app.document d
            JOIN app.document_revision r ON r.org_id = d.org_id AND r.document_id = d.id
            JOIN app.pack_record_link l ON l.org_id = r.org_id AND l.link_kind = {Run12SafetyValues.LinkDocumentRevision} AND l.target_id = r.id AND l.ended_at IS NULL
            JOIN app.pack_record p ON p.org_id = l.org_id AND p.id = l.pack_record_id
            WHERE d.id = {documentId} AND d.document_kind_code IS NOT NULL
            ORDER BY (l.role = {HeaderRole}) DESC NULLS LAST, r.revision_no DESC, l.created_at, l.id LIMIT 1
            """).Select(g => (Guid?)g).FirstOrDefaultAsync(ct);

    /// <summary>A permit's site (its own, else its work order's).</summary>
    public async Task<Guid?> PermitSiteAsync(Guid permitId, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT coalesce(p.site_id, w.site_id) AS "Value" FROM app.work_order_permit p LEFT JOIN app.work_order w ON w.org_id = p.org_id AND w.id = p.work_order_id
            WHERE p.id = {permitId} AND coalesce(p.site_id, w.site_id) IS NOT NULL
            """).Select(g => (Guid?)g).FirstOrDefaultAsync(ct);

    // orchestrator nit (G4): the one site rule of a location (R5Reads.SiteOfLocationAsync), never an unordered root ancestor
    private async Task<Guid?> AssetSiteAsync(Guid assetId, CancellationToken ct) =>
        await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => (Guid?)a.LocationId).SingleOrDefaultAsync(ct) is { } location
            ? await R5Reads.SiteOfLocationAsync(db, location, ct)
            : null;

    // ------------------------------------------------------------------------------------------------ the packet audit trail

    /// <summary>
    /// Run 12 review fix I1 (fixitems_r6b 1, SECURITY, RS incident privacy): the fields hidden from the REQUESTER taken out of the old and new
    /// values of the packet trail (the events of pack records, of their addenda and of field visibility rules by PackFieldMask.HiddenByEntityAsync,
    /// and those of their repeating entries), as the audit viewer and the single-record export mask them. The rows are untracked copies read for
    /// this packet; the stored events are unchanged.
    /// </summary>
    public async Task MaskTrailAsync(Guid userId, IReadOnlyList<AuditEvent> rows, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0) return;
        var byCode = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        async Task<IReadOnlySet<string>> HiddenOf(string code)
        {
            if (!byCode.TryGetValue(code, out var h)) byCode[code] = h = await visibility.HiddenFieldsForAsync(userId, code, ct);
            return h;
        }

        var hidden = await PackFieldMask.HiddenByEntityAsync(db, rows.Select(r => (r.EntityType, r.EntityId)), HiddenOf, ct);
        var entryIds = rows.Where(r => r.EntityType == Run12SafetyValues.EntryEntityType).Select(r => r.EntityId).Distinct().ToList();
        foreach (var chunk in entryIds.Chunk(PackFieldMask.IdChunk))
        {
            foreach (var e in await (from x in db.Set<PackRecordEntry>().AsNoTracking()
                                     join p in db.Set<Data.Entities.PackRecord>().AsNoTracking() on x.PackRecordId equals p.Id
                                     join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                                     where chunk.Contains(x.Id)
                                     select new { x.Id, t.Code }).ToListAsync(ct))
            {
                if (await HiddenOf(e.Code) is { Count: > 0 } h) hidden[e.Id] = h;
            }
        }

        foreach (var r in rows)
        {
            if (!hidden.TryGetValue(r.EntityId, out var h)) continue;
            r.OldValue = PackFieldMask.Mask(r.OldValue, h);
            r.NewValue = PackFieldMask.Mask(r.NewValue, h);
        }

        // Run 13 R5 FX13-3 D1: the link events read the follow-up role "incident" as null for a requester an incident type is hidden from
        var hiddenTypes = await visibility.HiddenTypesForAsync(userId, ct);
        if (PackLinkRoleMask.Hides(hiddenTypes)) foreach (var r in rows) PackLinkRoleMask.Event(r);
        // Run 13 R5 FX13-4 CSE-25: a link event naming a record of a type hidden from the requester does not name it (target_id null)
        var hiddenTargets = await PackLinkRoleMask.HiddenTargetsAsync(db, rows.Select(PackLinkRoleMask.TargetOf).OfType<Guid>(), hiddenTypes, ct);
        foreach (var r in rows.Where(r => PackLinkRoleMask.TargetOf(r) is { } t && hiddenTargets.Contains(t)))
            (r.OldValue, r.NewValue) = (WithoutTarget(r.OldValue), WithoutTarget(r.NewValue));
    }

    private static string? WithoutTarget(string? json)
    {
        if (json is null || JsonNode.Parse(json) is not JsonObject o || !o.ContainsKey("target_id")) return json;
        o["target_id"] = null;
        return o.ToJsonString();
    }

    // ------------------------------------------------------------------------------------------------ list labels

    /// <summary>The record types hidden from <paramref name="userId"/> (the packet trail filter).</summary>
    public Task<IReadOnlySet<string>> HiddenTypesForAsync(Guid userId, CancellationToken ct) => visibility.HiddenTypesForAsync(userId, ct);

    /// <summary>
    /// GET /reports/packets labels of the Safety kinds (one query per kind over the page's ids): the procedure's title, the pack record's title,
    /// the permit number, the asset tag (else its short code). A record the caller can no longer see is not labelled, never an error.
    /// </summary>
    public async Task<Dictionary<Guid, string>> LabelsAsync(EffectiveAccess granted, Guid userId, IReadOnlyDictionary<string, Guid[]> idsByKind, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(granted);
        ArgumentNullException.ThrowIfNull(idsByKind);
        var labels = new Dictionary<Guid, string>();
        var hidden = await visibility.HiddenTypesForAsync(userId, ct);
        foreach (var (kind, ids) in idsByKind)
        {
            if (ids.Length == 0) continue;
            var (sql, area) = kind switch
            {
                Procedure => ($"""
                    SELECT d.id AS "Id", d.title AS "Label", NULL::text AS "TypeCode",
                      (SELECT p.site_id FROM app.document_revision r
                       JOIN app.pack_record_link l ON l.org_id = r.org_id AND l.link_kind = '{Run12SafetyValues.LinkDocumentRevision}' AND l.target_id = r.id AND l.ended_at IS NULL
                       JOIN app.pack_record p ON p.org_id = l.org_id AND p.id = l.pack_record_id
                       WHERE r.org_id = d.org_id AND r.document_id = d.id
                       ORDER BY (l.role = '{HeaderRole}') DESC NULLS LAST, r.revision_no DESC, l.created_at, l.id LIMIT 1) AS "SiteId"
                    FROM app.document d WHERE d.id = ANY(@p0) AND d.document_kind_code IS NOT NULL
                    """, Areas.Documents),
                PackRecord or Certification => ("""
                    SELECT p.id AS "Id", p.title AS "Label", t.code AS "TypeCode", p.site_id AS "SiteId"
                    FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE p.id = ANY(@p0)
                    """, Areas.PackRecords),
                Permit => ("""
                    SELECT p.id AS "Id", p.permit_number AS "Label", NULL::text AS "TypeCode", coalesce(p.site_id, w.site_id) AS "SiteId"
                    FROM app.work_order_permit p LEFT JOIN app.work_order w ON w.org_id = p.org_id AND w.id = p.work_order_id WHERE p.id = ANY(@p0)
                    """, Areas.WorkOrders),
                PacketSectionRules.SiteFile => ("""
                    SELECT s.id AS "Id", coalesce(n.name, s.id::text) AS "Label", NULL::text AS "TypeCode", s.id AS "SiteId"
                    FROM app.site s LEFT JOIN app.location_node n ON n.org_id = s.org_id AND n.id = s.id WHERE s.id = ANY(@p0)
                    """, Areas.Records),
                AssetSafety => ("""
                    SELECT a.id AS "Id", coalesce(nullif(a.tag, ''), a.short_code) AS "Label", NULL::text AS "TypeCode",
                      (SELECT r.id FROM app.location_closure c JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
                       WHERE c.org_id = a.org_id AND c.descendant_id = a.location_id LIMIT 1) AS "SiteId"
                    FROM app.asset a WHERE a.id = ANY(@p0)
                    """, Areas.Assets),
                _ => (string.Empty, string.Empty),
            };
            if (sql.Length == 0) continue;
            foreach (var r in await db.Database.SqlQueryRaw<LabelSql>(sql, [ids]).ToListAsync(ct))
            {
                if (r.Label is not { } label || r.SiteId is not { } site || !granted.HasForSite(area, Actions.View, site)) continue;
                if (r.TypeCode is { } code && hidden.Contains(code)) continue;
                labels[r.Id] = label;
            }
        }

        return labels;
    }

    private sealed class LabelSql
    {
        public Guid Id { get; set; }
        public string? Label { get; set; }
        public string? TypeCode { get; set; }
        public Guid? SiteId { get; set; }
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private static IEnumerable<Guid> RowIds(IEnumerable<JsonObject> rows) =>
        rows.Select(r => Guid.TryParse((string?)r["id"], out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty);

    private static List<JsonObject> Clean(List<JsonObject> rows, bool costs) => [.. rows.Select(r => RecordPacketService.Clean(r, costs))];

    private static JsonObject Clean(JsonObject row, bool costs) => RecordPacketService.Clean(row, costs);

    private async Task<List<JsonObject>> RowsAsync(string sql, object[] args, CancellationToken ct) =>
        [.. (await db.Database.SqlQueryRaw<string>(sql, args).ToListAsync(ct)).Select(t => JsonNode.Parse(t) as JsonObject ?? [])];

    private sealed class RowSite
    {
        public string Value { get; set; } = "";
        public Guid? SiteId { get; set; }
    }

    private async Task<List<(JsonObject Row, Guid? SiteId)>> RowsWithSiteAsync(string sql, object[] args, CancellationToken ct) =>
        [.. (await db.Database.SqlQueryRaw<RowSite>(sql, args).ToListAsync(ct)).Select(t => (JsonNode.Parse(t.Value) as JsonObject ?? [], t.SiteId))];
}
