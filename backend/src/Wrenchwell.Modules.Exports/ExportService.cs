using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Exports.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Exports;

/// <summary>
/// Exports with audit trail (PLT-24) and the complete organization export (PLT-41). Every export is a zip with a
/// manifest (who, when, scope, schema version, counts, SHA-256 of every file, the chain verification result at export
/// time, retention status and holds); the request itself is an audit event. All reads run under the requester's tenant
/// scope, so another organization's rows can never be included (RLS).
/// </summary>
public sealed class ExportService(AppDbContext db, ActorContext actor, IAuditWriter audit, IAuditChain chain, IFileService files, IRetentionStamper stamper, IClock clock,
    Wrenchwell.Modules.Operations.Contracts.ITenantLimits limits, Wrenchwell.Modules.Access.Contracts.IAccessEvaluator access,
    Wrenchwell.Modules.Config.Contracts.IPrintBranding branding, Wrenchwell.Modules.Access.Contracts.IRecordVisibility visibility, ISignatureCopy signatureCopy)
{
    /// <summary>The complete organization export's schema version (TenantImport refuses another; unchanged by Run 15 R3).</summary>
    public const string SchemaVersion = "1.0";
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Record types a single-record export can address, with their table (allow-list).</summary>
    public static readonly IReadOnlyDictionary<string, string> RecordTables = new Dictionary<string, string>
    {
        ["app_user"] = "app.app_user", ["role"] = "app.role", ["site"] = "app.site", ["legal_hold"] = "rules.legal_hold", ["purge_policy"] = "rules.purge_policy",
        ["location_node"] = "app.location_node", ["asset"] = "app.asset",
        ["pack_record"] = "app.pack_record", // Run 9 R2 (PEN-13-AC10): a pack record of any registered pack type (catalog-driven: no type-specific code)
    };

    // columns that hold secrets or verifiers are never exported (A7)
    // response_body: app.idempotency_key kept answers of client operations; before R6f (D84) that could include a shown-once secret
    private static readonly string[] SecretColumns = ["password_verifier", "previous_verifiers", "token_hash", "access_token_hash", "secret_enc", "code_verifier", "mail_secret_enc", "pin_verifier", "key_hash", "response_body"];

    /// <summary>
    /// Whether a column holds secret material that an export must never carry (PLT-41, PLT-21): the explicit list plus any
    /// encrypted (*_enc) or verifier (*_verifier, *_verifiers) column, so a secret column added later is redacted by
    /// default (R6 finding: app.identity_provider.client_secret_enc was exported). Integrity hashes (file_hash, the audit
    /// chain hashes, sha256) are deliberately not matched: the export quotes them. Run 17 R4 (S17-14): any token hash (*_token_hash: the
    /// public intake submission and contact tokens, M033) and any Data Protection ciphertext (*_protected: the webhook secret, M072) too.
    /// </summary>
    public static bool IsSecretColumn(string column) =>
        SecretColumns.Contains(column, StringComparer.Ordinal)
        || column.EndsWith("_token_hash", StringComparison.Ordinal)
        || column.EndsWith("_protected", StringComparison.Ordinal)
        || column.EndsWith("_enc", StringComparison.Ordinal)
        || column.EndsWith("_verifier", StringComparison.Ordinal)
        || column.EndsWith("_verifiers", StringComparison.Ordinal);

    public static void RedactSecrets(JsonObject row)
    {
        foreach (var key in row.Select(p => p.Key).Where(IsSecretColumn).ToList()) row[key] = "[redacted]";
    }

    /// <summary>Record types bound to a site (exported by a holder of records.export on that site); every other type is organization-level.</summary>
    private static readonly string[] SiteBoundTypes = ["site", "location_node", "asset", PackRecordEntity];

    /// <summary>Run 9 R2 (PEN-13-AC10): the single-record export entity of a pack record (its catalog followers travel in related.json).</summary>
    private const string PackRecordEntity = "pack_record";

    public async Task<Guid> RequestAsync(ExportRequest req, CancellationToken ct = default)
    {
        // R6h SR1 (D88): whole-organization exports (complete export, audit packet) and the single-record export of an
        // organization-level record (user, role, legal hold, purge policy) need records.export on all sites; a grant
        // limited to named sites is refused (403) before anything is read, queued or written
        var organizationWide = req.Kind is ExportKinds.TenantFull or ExportKinds.AuditPacket
                               || (req.Kind == ExportKinds.SingleRecord && req.EntityType is { } et && RecordTables.ContainsKey(et) && !SiteBoundTypes.Contains(et));
        if (organizationWide && !await ExportsOnAllSitesAsync(ct))
        {
            throw new ForbiddenException("This export needs the records export permission on all sites; yours is limited to named sites.");
        }

        var formats = (req.Formats ?? []).Distinct().ToList();
        if (formats.Count == 0 || formats.Any(f => f is not ("readable" or "electronic"))) throw new ValidationException("formats", "Choose readable, electronic or both.");
        // per-tenant limits (PLT-49): request rate, storage quota, and concurrent jobs for the queued complete export
        await limits.EnsureWithinAsync(Wrenchwell.Modules.Operations.Contracts.LimitKinds.RequestsPerPeriod, 1, ct);
        await limits.EnsureWithinAsync(Wrenchwell.Modules.Operations.Contracts.LimitKinds.FileStorageBytes, 1, ct);
        if (req.Kind == ExportKinds.TenantFull) await limits.EnsureWithinAsync(Wrenchwell.Modules.Operations.Contracts.LimitKinds.ConcurrentJobs, 1, ct);
        return req.Kind switch
        {
            ExportKinds.SingleRecord => await SingleRecordAsync(req, formats, ct),
            ExportKinds.AuditPacket => await AuditPacketAsync(req, formats, ct),
            ExportKinds.TenantFull => await QueueTenantFullAsync(req, formats, ct),
            _ => throw new ValidationException("kind", "Choose the kind of export."),
        };
    }

    private async Task<Guid> SingleRecordAsync(ExportRequest req, List<string> formats, CancellationToken ct)
    {
        if (req.EntityType is null || !RecordTables.TryGetValue(req.EntityType, out var table)) throw new ValidationException("entityType", "Choose a record to export.");
        if (req.EntityId is not { } id) throw new ValidationException("entityId", "Choose a record to export.");
        var record = await RowJsonAsync(table, id, ct) ?? throw new NotFoundException("Record");
        await RequireSiteScopeAsync(req.EntityType, id, ct);
        // Run 12 Gate 4 (CSE-12, Developer ruling F1057): a pack record is exported only by someone who may read it: pack_records.view at the
        // record's site as well as records.export there (the detail rule); anyone else gets the unknown-record 404 (nothing produced, no row)
        if (req.EntityType == PackRecordEntity && !await PackRecordReadableAsync(id, nonRequester: false, ct)) throw new NotFoundException("Record");
        // Run 9 R4-FIX3 V1 (PEN-32, D14): a pack record of a type hidden from the exporter answers the unknown-id 404 (nothing produced, no
        // manifest); the fields hidden from the exporter are taken out of every file (below)
        var hiddenFields = req.EntityType == PackRecordEntity ? await PackHiddenFieldsAsync(id, ct) : new HashSet<string>();
        // Run 12 R6 (SAF-65 AC2, K-PRV3): the single-record export of a record of an audit_reads type by anyone but its creator is a full view:
        // one records.packrecord.viewed (via export) in the export's unit of work (a failure fails the export, nothing produced)
        if (req.EntityType == PackRecordEntity) await PackViewedAsync(id, ct);
        // PLT-24 AC1 (R6d): an asset's attached documents travel with it: their revisions' files (hashed in the manifest)
        // and their own audit events (upload, new revision, archive) in the record's trail
        var attached = req.EntityType == "asset"
            ? await db.Set<Document>().AsNoTracking().Where(d => d.AssetId == id).Select(d => d.Id).ToListAsync(ct)
            : [];
        // Run 9 R2 (PEN-13-AC10): the rows that follow the record in the retention catalog (a pack record's addenda and signatures) travel with it
        var related = req.EntityType == PackRecordEntity ? await FollowerRowsAsync(table, id, ct) : [];
        attached = [.. attached, .. related.SelectMany(r => r.Value).Select(r => Guid.TryParse((string?)r["id"], out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty)];
        var trail = await db.Set<AuditEvent>().AsNoTracking().Where(e => e.EntityId == id || attached.Contains(e.EntityId)).OrderBy(e => e.Seq).ToListAsync(ct);
        var masked = hiddenFields.Count > 0 ? MaskPackRecord(record, related, trail, hiddenFields) : 0;
        masked += await NeutralizeIncidentRolesAsync(related.SelectMany(r => r.Value), trail, ct); // Run 13 R5 FX13-3 D1
        masked += await DropHiddenLinkTargetsAsync(related, trail, ct); // Run 13 Gate 4 (CS13-8): as the packet (PacketSafetyKinds, FX13-4 CSE-25)
        var retention = await RetentionOfAsync([id, .. attached], ct);
        var scope = new { entity_type = req.EntityType, entity_id = id };
        var brand = await branding.PrintHeaderAsync(ct); // PLT-38: licensee name and logo on the printable record (R5)
        var entries = new Dictionary<string, byte[]>
        {
            ["record.json"] = Encoding.UTF8.GetBytes(record.ToJsonString(Indented)),
            ["audit-trail.json"] = Json(trail.Select(TrailRow).ToList()),
        };
        if (related.Count > 0) entries["related.json"] = Encoding.UTF8.GetBytes(new JsonObject(related.Select(r => KeyValuePair.Create(r.Key, (JsonNode?)new JsonArray([.. r.Value]))))
            .ToJsonString(Indented));
        var withheld = new List<WithheldFile>();
        if (req.EntityType == "asset")
        {
            entries["documents.json"] = Json(await AssetDocumentsAsync(id, ct)); // R5c: AST-16 S3, documents stay exportable
            var revisionFiles = await db.Set<DocumentRevision>().AsNoTracking().Where(r => attached.Contains(r.DocumentId))
                .Join(db.Set<FileObject>().AsNoTracking(), r => r.FileObjectId, f => f.Id, (r, f) => new { f.Id, f.OriginalName, f.Status, f.ScanStatus }).ToListAsync(ct);
            foreach (var f in revisionFiles.Where(f => f.Status == "stored").DistinctBy(f => f.Id))
            {
                // Gate 4 CR-4 (F159): a held file (CSE-1) is never shipped, and the export says so
                if (Withheld(f.Id, f.OriginalName, f.ScanStatus) is { } held)
                {
                    withheld.Add(held);
                    continue;
                }

                if (await files.ReadAsync(f.Id, ct) is { } read) entries[$"files/{f.Id}_{Safe(f.OriginalName)}"] = read.Content;
            }
        }

        // Run 15 R3 (REC-36, PD16; fork F1624): a pack record's signatures with R1's one verify result, in verify.json, signatures.csv and the
        // readable file (a Signatures table and the As signed content, the fields hidden from the exporter taken out of a copy, as AsSignedAsync)
        IReadOnlyList<SignatureCopyRow> signed = req.EntityType == PackRecordEntity ? await signatureCopy.ForRecordsAsync([id], ct) : [];
        if (req.EntityType == PackRecordEntity)
        {
            entries[SignatureCopyFiles.VerifyJson] = SignatureCopyFiles.Json(signed);
            entries[SignatureCopyFiles.SignaturesCsv] = SignatureCopyFiles.Csv(signed);
        }

        var asSigned = signed.Select(s => (s, AsSignedText(s.SignedContent, hiddenFields))).ToList();
        var reasons = new List<string>();
        if (withheld.Count > 0) reasons.Add(CopyCompleteness.FilesWithheld);
        if (masked > 0) reasons.Add(CopyCompleteness.TrailRowsMasked);
        var completeness = CopyCompleteness.Block(1, 0, signed.Count, reasons);
        return await ProduceAsync(ExportKinds.SingleRecord, scope, $"{req.EntityType} {id}", formats, req.DeliveredTo, entries,
            retention, trail.Count + 1, readable => Readable($"{req.EntityType} {id}", record, trail, retention, readable, brand, withheld, req.EntityType == PackRecordEntity ? asSigned : null),
            ct, withheld, masked, completeness);
    }

    /// <summary>Run 15 R3 (REC-36): the as-signed content shown in the readable file: the stored text with the exporter's hidden fields taken out of a copy (never changed in store).</summary>
    private static string? AsSignedText(string? stored, IReadOnlySet<string> hidden)
    {
        if (stored is null) return null;
        JsonNode? copy;
        try
        {
            copy = JsonNode.Parse(stored);
        }
        catch (JsonException)
        {
            return stored;
        }

        if (copy is null) return stored;
        if (hidden.Count > 0) PackFieldMask.Strip(copy, hidden);
        return copy.ToJsonString(Indented);
    }

    /// <summary>
    /// Run 12 R6 (SAF-65 AC2): records.packrecord.viewed (via export, the record's site) for a non-owner export of an audit_reads type. Run 12
    /// review fix I6 (fixitems_r6b 6): the read rule of PackRecordPrivacy.ViewedAsync (the Exports module does not reference Retention): a
    /// system job is not a reader, and a write failure fails the export (500 audit_write_failed, nothing produced).
    /// </summary>
    private async Task PackViewedAsync(Guid id, CancellationToken ct)
    {
        if (actor.ActorKind == ActorKind.SystemJob) return;
        var r = await (from p in db.Set<PackRecord>().AsNoTracking()
                       join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                       where p.Id == id
                       select new { p.CreatedBy, p.SiteId, t.Code, t.AuditReads }).SingleOrDefaultAsync(ct);
        if (r is null || !r.AuditReads || r.CreatedBy == actor.ActorId) return;
        try
        {
            await audit.WriteAsync(new AuditEntry(PackR6Events.PackRecordViewed, PackRecordEntityTypes.Record, id, null, new { via = ViaExport, record_type = r.Code }, null,
                SiteId: r.SiteId), ct);
        }
        catch (Exception ex) when (ex is not DomainException and not OperationCanceledException)
        {
            throw new CodedException(500, AuditWriteFailed, "This export could not be recorded, so the record is not exported. Try again.");
        }
    }

    /// <summary>The via of an export's records.packrecord.viewed (PackRecordPrivacy.ViaExport).</summary>
    private const string ViaExport = "export";

    /// <summary>The code of a read whose viewed row could not be written (PackRecordPrivacy.AuditWriteFailed).</summary>
    private const string AuditWriteFailed = "audit_write_failed";

    /// <summary>
    /// Run 9 R4-FIX3 V1: the fields of the pack record's type hidden from the exporter; a record whose type is hidden from them (or whose type is
    /// not found) answers the same 404 as an unknown id.
    /// </summary>
    private async Task<IReadOnlySet<string>> PackHiddenFieldsAsync(Guid id, CancellationToken ct)
    {
        var typeCode = await (from p in db.Set<PackRecord>().AsNoTracking()
                              join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                              where p.Id == id
                              select t.Code).SingleOrDefaultAsync(ct);
        if (typeCode is null || (await visibility.HiddenTypesAsync(ct)).Contains(typeCode)) throw new NotFoundException("Record");
        return await visibility.HiddenFieldsAsync(typeCode, ct);
    }

    /// <summary>
    /// Run 9 R4-FIX3 V1: the hidden fields out of the export of one pack record: the record's fields, the follower rows (an addendum changing a
    /// hidden field is left out; a signature's signed_content loses the hidden keys) and the old and new values of the trail. The trail rows are
    /// untracked copies read for this export (never saved); stored rows, signed content and hashes are unchanged.
    /// </summary>
    /// <returns>The number of trail rows whose old or new value was masked (R5-FIX K664: the manifest says they no longer match the stored row hash).</returns>
    private static int MaskPackRecord(JsonObject record, Dictionary<string, List<JsonObject>> related, List<AuditEvent> trail, IReadOnlySet<string> hidden)
    {
        PackFieldMask.Strip(record, hidden);
        foreach (var key in related.Keys.ToList())
        {
            var rows = related[key].Where(r => !(r["field_code"] is JsonValue v && v.TryGetValue<string>(out var code) && hidden.Contains(code))).ToList();
            foreach (var r in rows) PackFieldMask.Strip(r, hidden);
            if (rows.Count > 0) related[key] = rows;
            else related.Remove(key);
        }

        return trail.Count(e => MaskTrailRow(e, hidden));
    }

    /// <summary>Masks the hidden fields out of one trail row (an untracked copy); true when its old or new value changed.</summary>
    private static bool MaskTrailRow(AuditEvent e, IReadOnlySet<string> hidden)
    {
        var (oldValue, newValue) = (e.OldValue, e.NewValue);
        e.OldValue = PackFieldMask.Mask(e.OldValue, hidden);
        e.NewValue = PackFieldMask.Mask(e.NewValue, hidden);
        return !string.Equals(oldValue, e.OldValue, StringComparison.Ordinal) || !string.Equals(newValue, e.NewValue, StringComparison.Ordinal);
    }

    /// <summary>R5-FIX K664: the manifest line of an export whose audit trail carries masked rows.</summary>
    internal const string MaskedTrailNote =
        "Fields hidden from the requester were masked in {0} audit-trail row(s); a masked row no longer matches the row hash stored in the audit chain. The file hashes above are of the files as exported.";

    /// <summary>The asset's documents with every revision (file name, type, size, SHA-256, uploaded at), for the single-record export.</summary>
    private async Task<List<object>> AssetDocumentsAsync(Guid assetId, CancellationToken ct)
    {
        var docs = await db.Set<Document>().AsNoTracking().Where(d => d.AssetId == assetId).OrderBy(d => d.Title).ToListAsync(ct);
        var ids = docs.Select(d => d.Id).ToList();
        var revs = await (from r in db.Set<DocumentRevision>().AsNoTracking()
                          join f in db.Set<FileObject>().AsNoTracking() on r.FileObjectId equals f.Id
                          where ids.Contains(r.DocumentId)
                          orderby r.RevisionNo
                          select new { r.DocumentId, r.RevisionNo, r.RevisionNote, r.EffectiveDate, r.SupersededAt, r.CreatedAt, r.CreatedBy, FileId = f.Id, f.OriginalName, f.ContentType, f.SizeBytes, f.Sha256 })
            .ToListAsync(ct);
        return docs.Select(d => (object)new
        {
            document_id = d.Id, d.Title, category_value_id = d.CategoryValueId, d.Description, d.Status, current_revision_no = d.CurrentRevisionNo, archived_at = d.ArchivedAt,
            revisions = revs.Where(r => r.DocumentId == d.Id).Select(r => new
            {
                revision_no = r.RevisionNo, revision_note = r.RevisionNote, effective_date = r.EffectiveDate, superseded_at = r.SupersededAt, uploaded_at = r.CreatedAt,
                uploaded_by = r.CreatedBy, file_id = r.FileId, file_name = r.OriginalName, content_type = r.ContentType, size_bytes = r.SizeBytes, sha256 = r.Sha256,
            }).ToList(),
        }).ToList();
    }

    /// <summary>
    /// Site-bound records (a site, a location, an asset) are exported only by someone holding records.export on that
    /// record's site; anyone else gets the same not-found answer as a missing record (R4 finding, D53).
    /// </summary>
    private async Task RequireSiteScopeAsync(string entityType, Guid id, CancellationToken ct)
    {
        if (!SiteBoundTypes.Contains(entityType)) return; // organization-level: checked for all sites in RequestAsync (R6h SR1)
        if (!await SiteScopeAllowsAsync(entityType, id, ct)) throw new NotFoundException("Record");
    }

    /// <summary>Whether the actor holds records.export on the site of a site-bound record (false when the record or its site is not found).</summary>
    private async Task<bool> SiteScopeAllowsAsync(string entityType, Guid id, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return true;
        Guid? site = entityType switch
        {
            "site" => id,
            "location_node" => await SiteOfLocationAsync(id, ct),
            "asset" => await db.Database.SqlQuery<Guid>($"SELECT location_id AS \"Value\" FROM app.asset WHERE id = {id}").FirstOrDefaultAsync(ct) is var loc && loc != Guid.Empty
                ? await SiteOfLocationAsync(loc, ct) : null,
            "pack_record" => await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == id).Select(r => (Guid?)r.SiteId).SingleOrDefaultAsync(ct),
            _ => null,
        };
        var granted = await access.ForUserAsync(actor.ActorId, null, ct);
        return site is { } s && granted.HasForSite(Wrenchwell.Modules.Access.Contracts.Areas.Records, Wrenchwell.Modules.Access.Contracts.Actions.Export, s);
    }

    /// <summary>records.export held on all sites as an own grant (the import-batch rule, R6f finding 6); system actors always.</summary>
    private async Task<bool> ExportsOnAllSitesAsync(CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return true;
        var granted = await access.ForUserAsync(actor.ActorId, null, ct);
        return granted.OwnGrants.TryGetValue($"{Wrenchwell.Modules.Access.Contracts.Areas.Records}.{Wrenchwell.Modules.Access.Contracts.Actions.Export}", out var sites) && sites.AllSites;
    }

    /// <summary>
    /// R6h SR1 (D88): who sees an export (list, detail, download, hash check). A holder of records.export on all sites sees
    /// every export. Anyone else never sees a complete export or an audit packet (organization-wide content), and sees a
    /// single-record export when they requested it or when its record is site-bound and on one of their export sites.
    /// A hidden export answers 404, identical to a missing one.
    /// </summary>
    /// <remarks>
    /// Run 12 Gate 4 (CSE-2, Developer ruling F1057; fork F1077): an export of a pack record is re-checked for every reader other than its
    /// requester, all-sites exporters included: the record's detail rule (type not hidden, pack_records.view at the record's site) and no field
    /// of the type hidden from the reader (the file was masked for the requester only); otherwise the unknown-export 404. An audit packet is
    /// served to its requester only (its trail was filtered and masked for the requester's own visibility).
    /// </remarks>
    private async Task<bool> VisibleAsync(ExportManifest m, bool allSites, CancellationToken ct)
    {
        var mine = m.RequestedBy == actor.ActorId || !ActorKinds.IsEvaluated(actor.ActorKind);
        if (m.ExportKind == ExportKinds.AuditPacket) return mine;
        var scope = JsonNode.Parse(m.Scope);
        var type = scope?["entity_type"]?.GetValue<string>();
        var hasId = Guid.TryParse(scope?["entity_id"]?.GetValue<string>(), out var id);
        if (m.ExportKind == ExportKinds.SingleRecord && type == PackRecordEntity && !mine)
        {
            if (!hasId || !(allSites || await SiteScopeAllowsAsync(type, id, ct))) return false;
            return await PackRecordReadableAsync(id, nonRequester: true, ct);
        }

        if (allSites) return true;
        if (m.ExportKind != ExportKinds.SingleRecord) return false;
        if (mine) return true;
        return type is not null && SiteBoundTypes.Contains(type) && hasId && await SiteScopeAllowsAsync(type, id, ct);
    }

    /// <summary>
    /// Run 12 Gate 4 (CSE-2, CSE-12, F1057): the caller may read the pack record: it exists in the organization (RLS), its type is not hidden
    /// from the caller, the caller holds pack_records.view at its site; for a reader of someone else's export also no field of the type is
    /// hidden from the caller. A system actor reads everything.
    /// </summary>
    private async Task<bool> PackRecordReadableAsync(Guid id, bool nonRequester, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return true;
        var r = await (from p in db.Set<PackRecord>().AsNoTracking()
                       join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                       where p.Id == id
                       select new { p.SiteId, t.Code }).SingleOrDefaultAsync(ct);
        if (r is null || (await visibility.HiddenTypesAsync(ct)).Contains(r.Code)) return false;
        var granted = await access.ForUserAsync(actor.ActorId, null, ct);
        if (!granted.HasForSite(Wrenchwell.Modules.Access.Contracts.Areas.PackRecords, Wrenchwell.Modules.Access.Contracts.Actions.View, r.SiteId)) return false;
        if (!nonRequester) return true;
        if ((await visibility.HiddenFieldsAsync(r.Code, ct)).Count > 0) return false;
        // Run 13 Gate 4 (CS13-8): another reader of the file must also pass the incident rule for its links: a record linked to a record of a type
        // hidden from them (or by the incident role, when an incident type is hidden) may carry that link in the requester's file
        var hidden = await visibility.HiddenTypesAsync(ct);
        if (hidden.Count == 0) return true;
        var links = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == id).Select(l => new { l.TargetId, l.Role }).ToListAsync(ct);
        if (PackLinkRoleMask.Hides(hidden) && links.Any(l => l.Role == PackLinkRoleMask.IncidentRole)) return false;
        return (await PackLinkRoleMask.HiddenTargetsAsync(db, links.Select(l => l.TargetId), hidden, ct)).Count == 0;
    }

    /// <summary>
    /// Run 12 Gate 4 (CSE-11, F1057): a request-level row of the packet (a refused or not-found request: entity type request) names the request
    /// path; a pack record id in that path whose record the requester may not read (a hidden type, or a rule-governed type at a site outside the
    /// requester's pack_records.view sites) is replaced by {id} in the packet copy (the stored row is unchanged), so the packet never names a
    /// record the requester cannot see. Returns the number of rows changed (the manifest's masked-row note).
    /// </summary>
    private async Task<int> MaskUnreadableRecordPathsAsync(List<AuditEvent> trail, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return 0;
        var rows = trail.Where(e => e.EntityType == "request" && e.NewValue is not null && e.NewValue.Contains(PackRecordPath, StringComparison.Ordinal)).ToList();
        if (rows.Count == 0) return 0;
        var ids = rows.SelectMany(e => RecordPathIds.Matches(e.NewValue!).Select(m => Guid.TryParse(m.Groups[1].Value, out var g) ? g : Guid.Empty)).Where(g => g != Guid.Empty)
            .Distinct().ToList();
        if (ids.Count == 0) return 0;
        var records = await (from p in db.Set<PackRecord>().AsNoTracking()
                             join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                             where ids.Contains(p.Id)
                             select new { p.Id, p.SiteId, t.Code }).ToListAsync(ct);
        var hidden = await visibility.HiddenTypesAsync(ct);
        var governed = await db.Set<VisibilityRule>().AsNoTracking().Where(r => r.SubjectKind == "record_type" && r.Effect == "visible_only" && r.RetiredAt == null)
            .Select(r => r.SubjectCode).Distinct().ToListAsync(ct);
        var grants = (await access.ForUserAsync(actor.ActorId, null, ct)).SitesFor("pack_records.view");
        var unreadable = records.Where(r => hidden.Contains(r.Code)
                                            || (governed.Contains(r.Code) && grants is not { AllSites: true } && !(grants?.SiteIds.Contains(r.SiteId) ?? false)))
            .Select(r => r.Id.ToString()).ToList();
        var changed = 0;
        foreach (var e in rows)
        {
            var text = e.NewValue!;
            foreach (var id in unreadable) text = text.Replace(id, "{id}", StringComparison.OrdinalIgnoreCase);
            if (text == e.NewValue) continue;
            e.NewValue = text;
            changed++;
        }

        return changed;
    }

    private const string PackRecordPath = "/pack-records/";

    private static readonly System.Text.RegularExpressions.Regex RecordPathIds =
        new(@"/pack-records/([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Run 12 Gate 4 (CSE-11, F1057): the audit viewer's F949 filter for the audit packet: the events of a record of a type a visible_only rule
    /// governs, at a site outside the requester's pack_records.view sites, are left out. A system actor and an all-sites viewer keep every event.
    /// </summary>
    private async Task<IQueryable<AuditEvent>> WithoutGovernedOutsideViewAsync(IQueryable<AuditEvent> query, IReadOnlyCollection<string> hidden, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return query;
        var governed = await db.Set<VisibilityRule>().AsNoTracking()
            .Where(r => r.SubjectKind == "record_type" && r.Effect == "visible_only" && r.RetiredAt == null).Select(r => r.SubjectCode).Distinct().ToListAsync(ct);
        governed = [.. governed.Where(c => !hidden.Contains(c))];
        if (governed.Count == 0) return query;
        var grants = (await access.ForUserAsync(actor.ActorId, null, ct)).SitesFor("pack_records.view");
        return grants is { AllSites: true } ? query : query.WithoutGovernedPackRecordsOutside(db, governed, grants?.SiteIds ?? new HashSet<Guid>());
    }

    private async Task<ExportManifest> LoadVisibleAsync(Guid id, CancellationToken ct)
    {
        var m = await db.Set<ExportManifest>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (m is null || !await VisibleAsync(m, await ExportsOnAllSitesAsync(ct), ct)) throw new NotFoundException("Export");
        return m;
    }

    private async Task<Guid?> SiteOfLocationAsync(Guid locationId, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT r.id AS "Value" FROM app.location_closure c JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
            WHERE c.descendant_id = {locationId}
            """).Select(g => (Guid?)g).FirstOrDefaultAsync(ct);

    private async Task<Guid> AuditPacketAsync(ExportRequest req, List<string> formats, CancellationToken ct)
    {
        if (req.From is not { } from || req.To is not { } to || to < from) throw new ValidationException("from", "Give a date range for the audit packet.");
        // business dates of the organization's time zone, not UTC (Standards Guide Part 3)
        var start = await StartOfAsync(from, ct);
        var end = await StartOfAsync(to.AddDays(1), ct);
        // R4-FIX2 R4-3 (PEN-32-AC4): the events of pack records hidden from the requester, and of their addenda and signatures, are not in the packet
        var hidden = (await visibility.HiddenTypesAsync(ct)).ToList();
        var baseQuery = db.Set<AuditEvent>().AsNoTracking().Where(e => e.OccurredAt >= start && e.OccurredAt < end);
        var afterHiddenQuery = baseQuery.WithoutHiddenPackRecords(db, hidden);
        // Run 12 Gate 4 (CSE-11, F1057; the audit viewer's F949 rule): a record of a rule-governed type at a site outside the requester's
        // pack_records.view sites is left out of the packet too (passing a type's rule never opens another site's record)
        var trailQuery = await WithoutGovernedOutsideViewAsync(afterHiddenQuery, hidden, ct);
        var trail = await trailQuery.OrderBy(e => e.Seq).ToListAsync(ct);
        // Run 9 R4-FIX3 (sweep a): the fields hidden from the requester are taken out of the pack record and addendum events (untracked copies)
        var hiddenFields = await PackFieldMask.HiddenByEntityAsync(db, trail.Select(e => (e.EntityType, e.EntityId)), code => visibility.HiddenFieldsAsync(code, ct), ct);
        var masked = trail.Where(e => hiddenFields.ContainsKey(e.EntityId)).Count(e => MaskTrailRow(e, hiddenFields[e.EntityId]));
        masked += await MaskUnreadableRecordPathsAsync(trail, ct); // Run 12 Gate 4 (CSE-11, F1057)
        // Run 13 R5 FX13-3 D2 (Developer ruling F1290): F1060 covers the audit packet: the detail_only free text of an audit_reads type reads as it
        // does in the audit viewer ("recorded, view on the record"), for every requester
        var detail = await PackFieldMask.DetailOnlyByEntityAsync(db, trail.Select(e => (e.EntityType, e.EntityId)), ct);
        foreach (var e in trail.Where(e => detail.ContainsKey(e.EntityId)))
        {
            var (o, n) = (PackFieldMask.Redact(e.OldValue, detail[e.EntityId]), PackFieldMask.Redact(e.NewValue, detail[e.EntityId]));
            if (o == e.OldValue && n == e.NewValue) continue;
            (e.OldValue, e.NewValue) = (o, n);
            masked++;
        }

        masked += await NeutralizeIncidentRolesAsync([], trail, ct); // Run 13 R5 FX13-3 D1
        masked += await DropHiddenLinkTargetsAsync([], trail, ct); // Run 13 Gate 4 (CS13-8): a link event to a hidden record leaves no row
        // Run 13 Gate 4 (CS13-24): a request converted to an incident of a type hidden from the requester does not name that record (the audit
        // viewer's rule, PackLinkRoleMask.HiddenConvertedIncidentsAsync)
        var hiddenIncidents = await PackLinkRoleMask.HiddenConvertedIncidentsAsync(db, trail.Select(e => (e.Action, e.NewValue)), await visibility.HiddenTypesAsync(ct), ct);
        foreach (var e in trail.Where(e => e.Action == PackLinkRoleMask.ConvertedToIncident))
        {
            var without = PackLinkRoleMask.WithoutRecordId(e.NewValue, hiddenIncidents);
            if (ReferenceEquals(without, e.NewValue)) continue;
            e.NewValue = without;
            masked++;
        }

        var scope = new { from, to };
        var brand = await branding.PrintHeaderAsync(ct);
        // Run 15 R3 (REC-37): the packet's completeness: the records (entities) whose rows it carries, the ones left out by the requester's
        // visibility (counted, never named) and the masked rows
        // Run 16 R4 (FX16-12, C5): three distinct-entity counts in SQL, none materialised: base (the range), after the hidden-type filter and
        // after the governed-site filter (the trail query); excluded = base - shown (rows dropped after the SQL trail count too, SA-R16-18); the
        // reason labels come from the SQL steps: record_type_hidden (base > afterHidden), record_unreadable (afterHidden > final)
        var shown = trail.Select(e => e.EntityId).ToHashSet();
        var baseCount = await baseQuery.Select(e => e.EntityId).Distinct().CountAsync(ct);
        var afterHiddenCount = await afterHiddenQuery.Select(e => e.EntityId).Distinct().CountAsync(ct);
        var finalCount = await trailQuery.Select(e => e.EntityId).Distinct().CountAsync(ct);
        var left = Math.Max(0, baseCount - shown.Count);
        var reasons = new List<string>();
        if (baseCount > afterHiddenCount) reasons.Add(CopyCompleteness.RecordTypeHidden);
        if (afterHiddenCount > finalCount) reasons.Add(CopyCompleteness.RecordUnreadable);
        if (masked > 0) reasons.Add(CopyCompleteness.TrailRowsMasked);
        var completeness = CopyCompleteness.Block(shown.Count, left, trail.Where(e => e.EntityType == "record_signature").Select(e => e.EntityId).Distinct().Count(), reasons);
        return await ProduceAsync(ExportKinds.AuditPacket, scope, $"{from:yyyy-MM-dd} to {to:yyyy-MM-dd}", formats, req.DeliveredTo,
            new Dictionary<string, byte[]> { ["audit-trail.json"] = Json(trail.Select(TrailRow).ToList()) }, new JsonArray(), trail.Count,
            readable => Readable($"Audit packet {from:yyyy-MM-dd} to {to:yyyy-MM-dd}", null, trail, new JsonArray(), readable, brand), ct, maskedTrailRows: masked,
            completeness: completeness);
    }

    private async Task<Guid> QueueTenantFullAsync(ExportRequest req, List<string> formats, CancellationToken ct)
    {
        var m = new ExportManifest
        {
            OrgId = db.ScopeOrgId!.Value, Id = Ids.New(), ExportKind = ExportKinds.TenantFull, Scope = JsonSerializer.Serialize(new { whole_organization = true }),
            RequestedBy = actor.ActorId, RequestedAt = clock.UtcNow, SchemaVersion = SchemaVersion, Formats = formats.ToArray(), DeliveredTo = Blank(req.DeliveredTo),
        };
        db.Add(m);
        db.Add(new BackgroundJobRecord { OrgId = m.OrgId, Id = Ids.New(), JobKind = "tenant_full_export", Status = "queued", QueuedAt = clock.UtcNow, RelatedType = "export_manifest", RelatedId = m.Id });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("export.requested", "export_manifest", m.Id, null, new { kind = m.ExportKind, scope = "whole organization", formats }), ct);
        await stamper.StampAsync(RecordTypes.ExportManifest, m.Id, m.RequestedAt, ct);
        return m.Id;
    }

    /// <summary>Runs a queued complete export (Worker, inside the organization's scope): every tenant table and file.</summary>
    public async Task RunTenantFullAsync(Guid manifestId, CancellationToken ct = default)
    {
        var m = await db.Set<ExportManifest>().SingleAsync(x => x.Id == manifestId, ct);
        var entries = new Dictionary<string, byte[]>();
        long rows = 0;
        var exported = new List<string>();
        foreach (var table in await OrganizationTablesAsync(ct))
        {
            // operator-only ledgers (for example tenant lifecycle events) are not readable by the application role
            if (!await db.Database.SqlQuery<bool>($"SELECT has_table_privilege(current_user, {table}, 'SELECT') AS \"Value\"").SingleAsync(ct)) continue;
            var lines = await TableJsonLinesAsync(table, ct);
            rows += lines.Count;
            entries[$"data/{table}.jsonl"] = Encoding.UTF8.GetBytes(string.Join('\n', lines) + (lines.Count > 0 ? "\n" : string.Empty));
            exported.Add(table);
        }

        var fileRows = await db.Set<FileObject>().AsNoTracking().Where(f => f.Status == "stored" && f.Id != m.OutputFileId).ToListAsync(ct);
        var withheld = new List<WithheldFile>();
        foreach (var f in fileRows)
        {
            // Gate 4 CR-4 (F159): a held file (CSE-1) is never shipped, and the export says so
            if (Withheld(f.Id, f.OriginalName, f.ScanStatus) is { } held)
            {
                withheld.Add(held);
                continue;
            }

            var read = await files.ReadAsync(f.Id, ct);
            if (read is { } r) entries[$"files/{f.Id}_{Safe(f.OriginalName)}"] = r.Content;
        }

        entries["schema.json"] = Json(await ExportSchemaAsync(exported, ct));
        var stamps = await db.Set<RetentionStamp>().AsNoTracking().CountAsync(ct);
        var holds = await db.Set<LegalHold>().AsNoTracking().CountAsync(h => h.ReleasedAt == null, ct);
        await FinishAsync(m, entries, rows, new JsonObject { ["stamps"] = stamps, ["active_holds"] = holds }, readable: null, ct, withheld);
        await audit.WriteAsync(new AuditEntry("export.completed", "export_manifest", m.Id, null,
            new { kind = m.ExportKind, rows, files = m.FileCount, files_withheld = withheld.Count }), ct);
    }

    private async Task<Guid> ProduceAsync(string kind, object scope, string scopeText, List<string> formats, string? deliveredTo, Dictionary<string, byte[]> entries,
        JsonNode retention, long rows, Func<bool, byte[]> readable, CancellationToken ct, IReadOnlyList<WithheldFile>? withheld = null, int maskedTrailRows = 0,
        JsonObject? completeness = null)
    {
        var m = new ExportManifest
        {
            OrgId = db.ScopeOrgId!.Value, Id = Ids.New(), ExportKind = kind, Scope = JsonSerializer.Serialize(scope), RequestedBy = actor.ActorId, RequestedAt = clock.UtcNow,
            SchemaVersion = completeness is null ? SchemaVersion : CopyCompleteness.SchemaVersion, Formats = formats.ToArray(), DeliveredTo = Blank(deliveredTo),
        };
        db.Add(m);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("export.requested", "export_manifest", m.Id, null, new { kind, scope = scopeText, formats, files_withheld = withheld?.Count ?? 0 }), ct);
        if (!formats.Contains("electronic")) entries.Clear();
        await FinishAsync(m, entries, rows, retention, formats.Contains("readable") ? readable : null, ct, withheld, maskedTrailRows, completeness);
        await stamper.StampAsync(RecordTypes.ExportManifest, m.Id, m.RequestedAt, ct);
        return m.Id;
    }

    private async Task FinishAsync(ExportManifest m, Dictionary<string, byte[]> entries, long rows, JsonNode retention, Func<bool, byte[]>? readable, CancellationToken ct,
        IReadOnlyList<WithheldFile>? withheld = null, int maskedTrailRows = 0, JsonObject? completeness = null)
    {
        var check = await chain.VerifyAsync(ct);
        if (readable is not null) entries["readable.html"] = readable(true);
        entries["retention.json"] = Encoding.UTF8.GetBytes(retention.ToJsonString(Indented));
        // Gate 4 CR-4 (F159): the files left out because they wait for, or failed, the safety check (bytes never shipped)
        // review round 1 (F165): only in an electronic export (ids and stored names); a readable-only export lists them in readable.html.
        // Review round 2 (F168): an export that makes no readable.html (the whole-organization export) lists them here whatever the formats
        if (withheld is { Count: > 0 } && (m.Formats.Contains("electronic") || readable is null))
        {
            entries[WithheldEntry] = Json(withheld.Select(f => (object)new { file_id = f.FileId, name = f.Name, scan_status = f.ScanStatus, reason = f.Reason }).ToList());
        }

        var hashes = entries.OrderBy(e => e.Key, StringComparer.Ordinal).ToDictionary(e => e.Key, e => Convert.ToHexStringLower(SHA256.HashData(e.Value)));
        var requester = await db.Set<AppUser>().Where(u => u.Id == m.RequestedBy).Select(u => u.FullName).SingleOrDefaultAsync(ct) ?? "Unknown";
        var manifest = new
        {
            manifest_id = m.Id, organization_id = m.OrgId, kind = m.ExportKind, scope = JsonNode.Parse(m.Scope), requested_by = requester, requested_at = m.RequestedAt,
            completed_at = clock.UtcNow, schema_version = completeness is null ? SchemaVersion : CopyCompleteness.SchemaVersion, row_count = rows, files = hashes,
            audit_chain = new { result = check.Result, verification_id = check.VerificationId == Guid.Empty ? (Guid?)null : check.VerificationId, break_seq = check.BreakSeq, detail = check.Detail }, // L-DD1: no row (null) before the first closed day
            formats = m.Formats,
            files_withheld = withheld?.Count ?? 0, // Gate 4 CR-4 (F159)
            // R5-FIX K664: how many audit-trail rows were masked for the requester, and the sentence that they no longer match the stored row hash
            audit_trail_masked_rows = maskedTrailRows,
            audit_trail_note = maskedTrailRows > 0 ? string.Format(CultureInfo.InvariantCulture, MaskedTrailNote, maskedTrailRows) : null,
        };
        // Run 15 R3 (REC-37, PD16, RC9): the single-record export and the audit packet carry the completeness block (counts, partial, reason codes) at schema 1.1
        var node = JsonSerializer.SerializeToNode(manifest, Indented)!.AsObject();
        foreach (var (k, v) in completeness ?? []) node[k] = v?.DeepClone();
        entries["manifest.json"] = Json(node);

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in entries.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                await using var s = entry.Open();
                await s.WriteAsync(bytes, ct);
            }
        }

        var stored = await files.StoreAsync($"wrenchwell-export-{m.Id:N}.zip", "application/zip", ms.ToArray(), "export_manifest", m.Id, ct);
        m.CompletedAt = clock.UtcNow;
        m.RowCount = rows;
        m.FileCount = hashes.Count;
        m.FileHashes = JsonSerializer.Serialize(hashes);
        m.ChainVerificationId = check.VerificationId == Guid.Empty ? null : check.VerificationId;
        m.RetentionStatus = retention.ToJsonString();
        m.OutputFileId = stored.Id;
        await db.SaveChangesAsync(ct);
    }

    private const int ListMax = 200;

    /// <summary>Run 12 Gate 4 self-close review round 2 (CR2-2): the list reads at most this many pages of ListMax manifests per request.</summary>
    private const int ListMaxPages = 5;

    /// <remarks>Run 13 R5 FX13-4 F1112 (SA-65): the answer says when the list is cut at ListMax rows (truncated, truncatedAt) so a screen can say so.</remarks>
    public async Task<ExportList> ListAsync(string? kind, CancellationToken ct = default)
    {
        // R6h SR1 (D88): without records.export on all sites only single-record exports can be visible (see VisibleAsync)
        var allSites = await ExportsOnAllSitesAsync(ct);
        var q = allSites ? db.Set<ExportManifest>().AsNoTracking() : await SiteLimitedCandidatesAsync(ct);
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(m => m.ExportKind == kind);
        // Run 12 Gate 4 self-close review (CR1-6, Tier 2): an audit packet is the requester's only (VisibleAsync), for all-sites exporters too
        if (allSites && ActorKinds.IsEvaluated(actor.ActorKind)) q = q.Where(m => m.ExportKind != ExportKinds.AuditPacket || m.RequestedBy == actor.ActorId);
        // CR1-6: the visibility filter runs before the list limit (page by page), so rows the caller cannot see never push visible ones off the list.
        // CR2-2: the site/requester predicate is in the SQL (SiteLimitedCandidatesAsync), so VisibleAsync re-checks rows that are almost all
        // visible, and the pages scanned are capped (ListMaxPages) so no request walks the whole table.
        var ordered = q.OrderByDescending(m => m.RequestedAt).ThenByDescending(m => m.Id);
        var views = new List<ExportView>();
        var truncated = false;
        var pages = 0;
        for (; pages < ListMaxPages && !truncated; pages++)
        {
            var page = await ordered.Skip(pages * ListMax).Take(ListMax).ToListAsync(ct);
            foreach (var m in page)
            {
                if (!await VisibleAsync(m, allSites, ct)) continue;
                if (views.Count == ListMax)
                {
                    truncated = true; // one more visible row than the list shows
                    break;
                }

                views.Add(await ViewAsync(m, ct));
            }

            if (page.Count < ListMax) break;
        }

        // the scan stopped at its page cap with rows left: the list is cut too
        if (!truncated && pages == ListMaxPages) truncated = await ordered.Skip(pages * ListMax).AnyAsync(ct);
        return new ExportList(views, truncated, truncated ? ListMax : null);
    }

    /// <summary>
    /// Run 12 Gate 4 self-close review round 2 (CR2-2): for a caller without records.export on all sites, the manifests VisibleAsync can let
    /// through, filtered in SQL: the caller's own audit packets, the caller's own single-record exports, and single-record exports of a
    /// site-bound record (a site, a location, an asset, a pack record) whose site is one of the caller's records.export sites (own or delegated;
    /// a delegated all-sites grant keeps every site-bound record, as HasForSite does). A superset of the visible rows: VisibleAsync still
    /// decides each row (the pack-record readability rule stays there). RLS keeps the organization.
    /// </summary>
    private async Task<IQueryable<ExportManifest>> SiteLimitedCandidatesAsync(CancellationToken ct)
    {
        var me = actor.ActorId;
        var granted = await access.ForUserAsync(me, null, ct);
        var key = $"{Wrenchwell.Modules.Access.Contracts.Areas.Records}.{Wrenchwell.Modules.Access.Contracts.Actions.Export}";
        var sets = granted.Delegated.Where(d => string.Equals(d.Key, key, StringComparison.Ordinal)).Select(d => d.Sites).ToList();
        if (granted.OwnGrants.TryGetValue(key, out var own)) sets.Add(own);
        var anySite = sets.Any(x => x.AllSites);
        var sites = sets.SelectMany(x => x.SiteIds).Distinct().ToArray();
        string[] siteBound = [.. SiteBoundTypes];
        return db.Set<ExportManifest>().FromSqlInterpolated($$"""
            SELECT m.* FROM audit.export_manifest m
            WHERE (m.export_kind = {{ExportKinds.AuditPacket}} AND m.requested_by = {{me}})
               OR (m.export_kind = {{ExportKinds.SingleRecord}} AND (m.requested_by = {{me}}
                   OR (m.scope->>'entity_type' = ANY({{siteBound}}) AND ({{anySite}} OR (
                       CASE WHEN m.scope->>'entity_id' ~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
                            THEN CASE m.scope->>'entity_type'
                                WHEN 'site' THEN (m.scope->>'entity_id')::uuid
                                WHEN 'location_node' THEN (SELECT r.id FROM app.location_closure c JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
                                                           WHERE c.descendant_id = (m.scope->>'entity_id')::uuid LIMIT 1)
                                WHEN 'asset' THEN (SELECT r.id FROM app.asset a JOIN app.location_closure c ON c.org_id = a.org_id AND c.descendant_id = a.location_id
                                                   JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
                                                   WHERE a.id = (m.scope->>'entity_id')::uuid LIMIT 1)
                                WHEN 'pack_record' THEN (SELECT p.site_id FROM app.pack_record p WHERE p.id = (m.scope->>'entity_id')::uuid)
                            END
                       END) = ANY({{sites}})))))
            """).AsNoTracking();
    }

    public async Task<ExportView> GetAsync(Guid id, CancellationToken ct = default) => await ViewAsync(await LoadVisibleAsync(id, ct), ct);

    public async Task<(string Name, byte[] Content)> DownloadAsync(Guid id, CancellationToken ct = default)
    {
        var m = await LoadVisibleAsync(id, ct);
        if (m.OutputFileId is not { } fileId) throw new ConflictException("This export has not completed yet.");
        var f = await files.ReadAsync(fileId, ct) ?? throw new NotFoundException("Export file");
        await audit.WriteAsync(new AuditEntry("export.downloaded", "export_manifest", m.Id), ct);
        // Run 12 Gate 4 (CSE-2, F1057): a download of a pack record export by anyone but its requester is a full view of the record: one
        // records.packrecord.viewed (via export) in the download's unit (the record's creator and system jobs skipped; a failure fails the download)
        if (m.ExportKind == ExportKinds.SingleRecord && m.RequestedBy != actor.ActorId && JsonNode.Parse(m.Scope) is { } scope
            && scope["entity_type"]?.GetValue<string>() == PackRecordEntity && Guid.TryParse(scope["entity_id"]?.GetValue<string>(), out var record))
            await PackViewedAsync(record, ct);
        return (f.File.OriginalName, f.Content);
    }

    /// <summary>
    /// Run 9 R7 (PEN-49): the stored ZIP of an export for a protected download: the visibility of <see cref="DownloadAsync"/> (a hidden or
    /// another organization's export answers 404 like an unknown one), 409 export_not_ready before it completed; no download row (the
    /// protected download writes export.protection.applied).
    /// </summary>
    public async Task<(string Name, byte[] Content)> StoredZipAsync(Guid id, CancellationToken ct = default)
    {
        var m = await LoadVisibleAsync(id, ct);
        if (m.OutputFileId is not { } fileId) throw new CodedException(409, Wrenchwell.Modules.Exports.Contracts.ExportProtectionCodes.NotReady, "This export has not completed yet.");
        var f = await files.ReadAsync(fileId, ct) ?? throw new NotFoundException("Export file");
        return (f.File.OriginalName, f.Content);
    }

    /// <summary>Recomputes every file hash inside the zip and the stored zip hash, against the manifest (PLT-24 AC5).</summary>
    public async Task<HashCheck> VerifyHashesAsync(Guid id, CancellationToken ct = default)
    {
        var m = await LoadVisibleAsync(id, ct);
        if (m.OutputFileId is not { } fileId || m.FileHashes is null) throw new ConflictException("This export has not completed yet.");
        var mismatches = new List<string>();
        var read = await files.ReadAsync(fileId, ct);
        if (read is null) return new HashCheck(false, ["The export file is missing from the file store."], 0);
        if (Convert.ToHexStringLower(SHA256.HashData(read.Value.Content)) != read.Value.File.Sha256) mismatches.Add("The export file changed after it was produced.");
        var expected = JsonSerializer.Deserialize<Dictionary<string, string>>(m.FileHashes)!;
        var seen = 0;
        try
        {
            using var zip = new ZipArchive(new MemoryStream(read.Value.Content), ZipArchiveMode.Read);
            foreach (var (name, hash) in expected)
            {
                var entry = zip.GetEntry(name);
                if (entry is null) { mismatches.Add($"{name}: missing"); continue; }
                await using var s = entry.Open();
                using var buf = new MemoryStream();
                await s.CopyToAsync(buf, ct);
                seen++;
                if (Convert.ToHexStringLower(SHA256.HashData(buf.ToArray())) != hash) mismatches.Add($"{name}: hash differs");
            }
        }
        catch (InvalidDataException)
        {
            mismatches.Add("The export file is not a readable zip.");
        }

        await audit.WriteAsync(new AuditEntry("export.hashes_verified", "export_manifest", m.Id, null, new { passed = mismatches.Count == 0, mismatches = mismatches.Count }), ct);
        return new HashCheck(mismatches.Count == 0, mismatches, seen);
    }

    private async Task<ExportView> ViewAsync(ExportManifest m, CancellationToken ct)
    {
        var name = await db.Set<AppUser>().Where(u => u.Id == m.RequestedBy).Select(u => u.FullName).SingleOrDefaultAsync(ct) ?? "Unknown";
        var chainResult = m.ChainVerificationId is { } v
            ? await db.Set<AuditChainVerification>().Where(x => x.Id == v).Select(x => x.Result).SingleOrDefaultAsync(ct) ?? "not verified at export"
            : m.CompletedAt is null ? "pending" : "not verified at export";
        // PLT-41 AC5 (R6d): a complete export runs as a background job; its job id links the export to the job monitor
        var jobRow = m.ExportKind == ExportKinds.TenantFull
            ? await db.Set<BackgroundJobRecord>().Where(j => j.RelatedId == m.Id).OrderByDescending(j => j.QueuedAt).Select(j => new { j.Id, j.Status }).FirstOrDefaultAsync(ct)
            : null;
        var job = jobRow?.Status ?? "succeeded";
        var scope = JsonNode.Parse(m.Scope)!;
        var scopeText = m.ExportKind switch
        {
            ExportKinds.TenantFull => "Whole organization",
            ExportKinds.AuditPacket => $"{scope["from"]} to {scope["to"]}",
            _ => $"{scope["entity_type"]} {scope["entity_id"]}",
        };
        return new ExportView(m.Id, $"EXP-{m.Id.ToString("N")[^6..].ToUpperInvariant()}", m.ExportKind, scopeText, name, m.RequestedAt, m.CompletedAt, m.SchemaVersion,
            m.RowCount, m.FileCount, m.Formats, chainResult, m.RetentionStatus is null ? null : "Included", m.DeliveredTo, m.OutputFileId, job, jobRow?.Id);
    }

    /// <summary>
    /// Run 9 R2 (PEN-13-AC10): the rows of the record types that follow the exported record's type in rules.record_type (follows_column = the
    /// record's id), read from tables of the schema catalog allow-list only; secret columns redacted. Keyed by table.
    /// </summary>
    private async Task<Dictionary<string, List<JsonObject>>> FollowerRowsAsync(string table, Guid id, CancellationToken ct)
    {
        var followers = await (from child in db.Set<RecordType>().AsNoTracking()
                               join parent in db.Set<RecordType>().AsNoTracking() on child.FollowsRecordTypeId equals parent.Id
                               where parent.TableName == table && child.FollowsColumn != null
                               select new { child.TableName, child.FollowsColumn }).Distinct().ToListAsync(ct);
        var result = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
        foreach (var f in followers)
        {
            var known = SchemaCatalogExtras.All().SingleOrDefault(t => t.FullName == f.TableName && t.OrgIdNotNull)?.FullName;
            if (known is null || !f.FollowsColumn!.All(c => char.IsAsciiLetterLower(c) || c == '_')) continue;
            // table and column come from the schema catalog allow-list and the record type registry, never from input
            var sql = "SELECT row_to_json(t)::text AS \"Value\" FROM " + known + " t WHERE t." + f.FollowsColumn + " = @p0";
            var rows = await db.Database.SqlQueryRaw<string>(sql, id).ToListAsync(ct);
            var list = rows.Select(r => JsonNode.Parse(r)!.AsObject()).ToList();
            foreach (var o in list) RedactSecrets(o);
            if (list.Count > 0) result[known] = list;
        }

        return result;
    }

    private async Task<JsonObject?> RowJsonAsync(string table, Guid id, CancellationToken ct)
    {
        // table names come from the RecordTables allow-list; the id is a parameter
        var sql = "SELECT row_to_json(t)::text AS \"Value\" FROM " + table + " t WHERE t.id = @p0";
        var text = await db.Database.SqlQueryRaw<string>(sql, id).SingleOrDefaultAsync(ct);
        if (text is null) return null;
        var obj = JsonNode.Parse(text)!.AsObject();
        RedactSecrets(obj);
        foreach (var k in obj.Where(p => p.Key == "search_vector").Select(p => p.Key).ToList()) obj.Remove(k);
        return obj;
    }

    /// <summary>
    /// Every table that holds organization data: base or partitioned tables (not partitions) with an org_id column in the
    /// product schemas, read from the database so a table added by a later migration is never left out of the complete
    /// export (R6 finding D85: app.team_role_assignment from M024 was missing because the generated catalog predates it).
    /// The named exclusions (<see cref="ExportExclusions.PersonalTables"/>, UX1) are left out: no data file, no schema entry.
    /// </summary>
    private async Task<List<string>> OrganizationTablesAsync(CancellationToken ct) =>
        (await db.Database.SqlQuery<string>($"""
            SELECT n.nspname || '.' || c.relname AS "Value"
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname IN ('platform', 'app', 'audit', 'rules') AND c.relkind IN ('r', 'p') AND NOT c.relispartition
              AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'org_id' AND NOT a.attisdropped)
            ORDER BY 1
            """).ToListAsync(ct)).Where(t => !ExportExclusions.Excludes(t)).ToList();

    /// <summary>
    /// The export's own schema description (PLT-40 AC3): per table its columns with PostgreSQL type and nullability as
    /// the database holds them (the same names and types as docs/data-dictionary), plus the migration group and flags
    /// where the catalog knows the table (the generated catalog plus the hand-written <see cref="SchemaCatalogExtras"/>).
    /// </summary>
    private async Task<List<object>> ExportSchemaAsync(IReadOnlyList<string> tables, CancellationToken ct)
    {
        // R6g item 10 (D87): one information_schema query for all exported tables, grouped in memory (was one query per table)
        var names = tables.ToArray();
        var rows = await db.Database.SqlQuery<string>($"""
            SELECT table_schema || '.' || table_name || '|' || column_name || '|' || data_type || '|' || is_nullable AS "Value"
            FROM information_schema.columns
            WHERE (table_schema || '.' || table_name) = ANY({names})
            ORDER BY table_schema, table_name, ordinal_position
            """).ToListAsync(ct);
        var columns = rows.Select(r => r.Split('|')).ToLookup(c => c[0], c => new { name = c[1], type = c[2], nullable = c[3] == "YES" });
        var catalog = SchemaCatalogExtras.All().ToLookup(t => t.FullName);
        return tables.Select(table =>
        {
            var fact = catalog[table].SingleOrDefault();
            var excludedColumns = ExportExclusions.ExcludedColumns(table); // Run 8 D36: schema.json matches the data files
            return (object)new
            {
                table,
                migration_group = fact?.Group,
                flags = fact?.Flags ?? [],
                columns = columns[table].Where(c => !excludedColumns.Contains(c.name, StringComparer.Ordinal)).ToList(),
            };
        }).ToList();
    }

    private static readonly System.Text.RegularExpressions.Regex TableName = new(@"^[a-z_]+\.[a-z_][a-z0-9_]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private async Task<List<string>> TableJsonLinesAsync(string table, CancellationToken ct)
    {
        // the name comes from the catalog query above; it is still checked before it is used in SQL
        if (!TableName.IsMatch(table)) throw new InvalidOperationException("unknown table");
        var sql = "SELECT row_to_json(t)::text AS \"Value\" FROM " + table + " t";
        var rows = await db.Database.SqlQueryRaw<string>(sql).ToListAsync(ct);
        var excludedColumns = ExportExclusions.ExcludedColumns(table); // Run 8 D36: a secret column never leaves, not even redacted
        return rows.Select(r =>
        {
            var o = JsonNode.Parse(r)!.AsObject();
            RedactSecrets(o);
            o.Remove("search_vector");
            foreach (var column in excludedColumns) o.Remove(column);
            return o.ToJsonString();
        }).ToList();
    }

    private async Task<JsonArray> RetentionOfAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var stamps = await (from s in db.Set<RetentionStamp>() join t in db.Set<RecordType>() on s.RecordTypeId equals t.Id
                            where ids.Contains(s.RecordId) select new { record_type = t.Code, s.RecordId, s.RetainUntil, s.Status, s.PolicyVersion }).ToListAsync(ct);
        var holds = await db.Set<LegalHold>().Where(h => h.ReleasedAt == null && h.ScopeRecordId != null && ids.Contains(h.ScopeRecordId.Value))
            .Select(h => new { h.Id, h.ScopeRecordId, h.Reason, h.PlacedAt }).ToListAsync(ct);
        var arr = new JsonArray();
        foreach (var id in ids)
        {
            var s = stamps.FirstOrDefault(x => x.RecordId == id);
            arr.Add(new JsonObject
            {
                ["record_id"] = id.ToString(),
                ["retention"] = s is null ? "not stamped (no policy applies; kept)" : $"{s.Status}, retain until {s.RetainUntil:yyyy-MM-dd} (policy version {s.PolicyVersion})",
                ["holds"] = new JsonArray(holds.Where(h => h.ScopeRecordId == id).Select(h => (JsonNode)new JsonObject { ["hold_id"] = h.Id.ToString(), ["reason"] = h.Reason }).ToArray()),
            });
        }

        return arr;
    }

    private async Task<DateTimeOffset> StartOfAsync(DateOnly day, CancellationToken ct)
    {
        // the date travels as text and is read as a local timestamp in the organization's zone (no DateTime Kind games)
        var dt = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return await db.Database.SqlQuery<DateTimeOffset>(
            $"SELECT ({dt}::date::timestamp AT TIME ZONE o.default_time_zone) AS \"Value\" FROM platform.organization o WHERE o.id = {db.ScopeOrgId!.Value}").SingleAsync(ct);
    }

    /// <summary>
    /// Run 13 R5 FX13-3 D1 (Developer ruling; CSE-25 residual): for a requester an incident type is hidden from, the follow-up link role
    /// "incident" leaves no file: link rows and link events read the role as null (PackLinkRoleMask, the GET /links rule). The count changed.
    /// </summary>
    private async Task<int> NeutralizeIncidentRolesAsync(IEnumerable<JsonObject> rows, IReadOnlyList<AuditEvent> trail, CancellationToken ct)
    {
        if (!PackLinkRoleMask.Hides(await visibility.HiddenTypesAsync(ct))) return 0;
        return rows.Count(PackLinkRoleMask.Row) + trail.Count(PackLinkRoleMask.Event);
    }

    /// <summary>
    /// Run 13 Gate 4 (CS13-8): a link (row or link event) to a pack record of a type hidden from the exporter leaves the file entirely, as the
    /// record packet does (PackLinkRoleMask.HiddenTargetsAsync): not its target id, not its role. Returns the number of rows taken out.
    /// </summary>
    private async Task<int> DropHiddenLinkTargetsAsync(Dictionary<string, List<JsonObject>> related, List<AuditEvent> trail, CancellationToken ct)
    {
        var hidden = await visibility.HiddenTypesAsync(ct);
        if (hidden.Count == 0) return 0;
        var targets = related.Values.SelectMany(r => r).Select(PackLinkRoleMask.TargetOf).OfType<Guid>().Concat(trail.Select(PackLinkRoleMask.TargetOf).OfType<Guid>());
        var drop = await PackLinkRoleMask.HiddenTargetsAsync(db, targets, hidden, ct);
        if (drop.Count == 0) return 0;
        var n = 0;
        foreach (var rows in related.Values) n += rows.RemoveAll(r => PackLinkRoleMask.TargetOf(r) is { } t && drop.Contains(t));
        n += trail.RemoveAll(e => PackLinkRoleMask.TargetOf(e) is { } t && drop.Contains(t));
        return n;
    }

    private static object TrailRow(AuditEvent e) => new
    {
        seq = e.Seq, occurred_at = e.OccurredAt, actor = e.ActorName, actor_kind = e.ActorKind, role_at_time = e.ActorRoleSnapshot, action = e.Action,
        entity_type = e.EntityType, entity_id = e.EntityId, field = e.FieldName, old_value = e.OldValue is null ? null : JsonNode.Parse(e.OldValue),
        new_value = e.NewValue is null ? null : JsonNode.Parse(e.NewValue), reason = e.Reason, request_id = e.RequestId, row_hash = Convert.ToHexStringLower(e.RowHash),
    };

    /// <summary>Printable, black-and-white legible view (readable format).</summary>
    private static byte[] Readable(string title, JsonObject? record, List<AuditEvent> trail, JsonNode retention, bool _,
        Wrenchwell.Modules.Config.Contracts.PrintHeader? brand = null, IReadOnlyList<WithheldFile>? withheld = null,
        IReadOnlyList<(SignatureCopyRow Row, string? AsSigned)>? signatures = null)
    {
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>").Append(WebUtility.HtmlEncode(title))
          .Append("</title><style>body{font-family:system-ui,sans-serif;color:#000}table{border-collapse:collapse;width:100%}td,th{border:1px solid #000;padding:4px;text-align:left;font-size:12px}")
          .Append(".brand{display:flex;align-items:center;gap:8px;margin-bottom:8px}.brand img{height:32px;width:auto;max-width:160px}</style></head><body>");
        if (brand is not null)
        {
            // PLT-38 AC1/AC2: the licensee name always, the logo only when stored (inlined; nothing is loaded from elsewhere)
            sb.Append("<div class=\"brand\">");
            if (brand.LogoBase64 is { } logo && brand.LogoContentType is { } type)
            {
                sb.Append("<img alt=\"\" src=\"data:").Append(WebUtility.HtmlEncode(type)).Append(";base64,").Append(logo).Append("\">");
            }

            sb.Append("<span>").Append(WebUtility.HtmlEncode(brand.LicenseeDisplayName)).Append("</span></div>");
        }

        sb.Append("<h1>").Append(WebUtility.HtmlEncode(title)).Append("</h1>");
        if (record is not null)
        {
            sb.Append("<h2>Record</h2><table>");
            foreach (var (k, v) in record) sb.Append("<tr><th>").Append(WebUtility.HtmlEncode(k)).Append("</th><td>").Append(WebUtility.HtmlEncode(v?.ToJsonString() ?? "")).Append("</td></tr>");
            sb.Append("</table>");
        }

        sb.Append("<h2>Audit trail</h2><table><tr><th>Seq</th><th>Occurred at (UTC)</th><th>Actor</th><th>Action</th><th>Old</th><th>New</th><th>Reason</th></tr>");
        foreach (var e in trail)
        {
            sb.Append("<tr><td>").Append(e.Seq).Append("</td><td>").Append(e.OccurredAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss")).Append("</td><td>")
              .Append(WebUtility.HtmlEncode(e.ActorName)).Append("</td><td>").Append(WebUtility.HtmlEncode(e.Action)).Append("</td><td>")
              .Append(WebUtility.HtmlEncode(e.OldValue ?? "")).Append("</td><td>").Append(WebUtility.HtmlEncode(e.NewValue ?? "")).Append("</td><td>")
              .Append(WebUtility.HtmlEncode(e.Reason ?? "")).Append("</td></tr>");
        }

        sb.Append("</table>");
        if (withheld is { Count: > 0 })
        {
            // review round 1 (F165): the files left out of the export, by name and reason (no ids in the readable record)
            sb.Append("<h2>Files withheld</h2><p>These files are not included because they have not passed the safety check.</p><table><tr><th>File</th><th>Reason</th></tr>");
            foreach (var f in withheld)
            {
                sb.Append("<tr><td>").Append(WebUtility.HtmlEncode(f.Name)).Append("</td><td>").Append(WebUtility.HtmlEncode(f.Reason)).Append("</td></tr>");
            }

            sb.Append("</table>");
        }

        if (signatures is not null)
        {
            // Run 15 R3 (REC-36): the Signatures table (snapshot name, meaning, UTC time, level, hash_alg, version, verify result) and the As signed content
            SignatureCopyFiles.AppendHtml(sb, [.. signatures.Select(x => x.Row)]);
            sb.Append("<h2>As signed</h2>");
            foreach (var (row, content) in signatures)
            {
                sb.Append("<h3>").Append(WebUtility.HtmlEncode(row.SignerNamePrinted)).Append(", ").Append(WebUtility.HtmlEncode(row.Meaning)).Append(", ")
                  .Append(WebUtility.HtmlEncode(SignatureCopyFiles.Utc(row.SignedAt))).Append("</h3>");
                sb.Append(content is null ? "<p>" + WebUtility.HtmlEncode(VerifyResults.LegacyNotice) + "</p>" : "<pre>" + WebUtility.HtmlEncode(content) + "</pre>");
            }
        }

        sb.Append("<h2>Retention and holds</h2><pre>").Append(WebUtility.HtmlEncode(retention.ToJsonString(Indented))).Append("</pre></body></html>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static byte[] Json(object o) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o, Indented));

    /// <summary>Gate 4 CR-4 (F159): the export entry that lists the files left out (held, CSE-1).</summary>
    internal const string WithheldEntry = "files-withheld.json";

    /// <summary>A file left out of an export because its bytes are held (CSE-1): id, name, scan status and the reason in words.</summary>
    internal sealed record WithheldFile(Guid FileId, string Name, string ScanStatus, string Reason);

    /// <summary>The withheld entry of a held file (pending_scan or infected), or null when the file may be shipped.</summary>
    private static WithheldFile? Withheld(Guid id, string name, string scanStatus) =>
        FileScan.HeldReason(scanStatus) is { } reason ? new WithheldFile(id, name, scanStatus, reason) : null;

    private static string Safe(string name) => new(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray());

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
