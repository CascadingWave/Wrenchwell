using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 9 R2 (PEN-16 remaining work 1 to 4): the core registry of retention anchor sources and link relations. Sources: closed and created (the
/// record's own columns), pack_record.closed, pack_record.signed (latest signature), asset.retired (retired_at) and asset.disposed (the asset's
/// disposal_date, A7), permit.cancelled (Run 12 R2, F527: work_order_permit.cancelled_at). asset.use_discontinued (R5) is registered but unavailable; qualification.ended is available from Run 13 R4 (FLT-47, FL6): a policy naming them is refused
/// at save. Relations: pack_record.asset (the record's asset) and work_order.asset (every asset of the order: complete only when each has the
/// event; the latest date). Dates are the organization's business dates (the stamper's convention). A missing date answers null: the record
/// waits unstamped (no stamp is never purgeable).
/// </summary>
public sealed class RetentionAnchors(AppDbContext db) : IRetentionAnchorResolver
{
    public const string Closed = "closed";
    public const string Created = "created";
    public const string PackRecordClosed = "pack_record.closed";
    public const string PackRecordSigned = "pack_record.signed";
    public const string AssetRetired = "asset.retired";
    public const string AssetDisposed = "asset.disposed";
    public const string QualificationEnded = "qualification.ended";
    public const string AssetUseDiscontinued = "asset.use_discontinued";

    /// <summary>Run 12 R2 (F527, S34): a permit's cancelled event (work_order_permit.cancelled_at), the anchor of the permit retention periods.</summary>
    public const string PermitCancelled = "permit.cancelled";
    public const string PackRecordAsset = "pack_record.asset";
    public const string WorkOrderAsset = "work_order.asset";

    /// <summary>Run 13 R3 (FLT-21, FL6): the assets of an inspection record and of an inspection instance (their asset_id), for a slot 2 on a core type.</summary>
    public const string InspectionRecordAsset = "inspection_record.asset";
    public const string InspectionInstanceAsset = "inspection_instance.asset";

    /// <summary>Run 15 R8 (FDA-50, spec 3.2.1): the instrument of a calibration record (its asset_id), for a slot 2 on the core calibration_record type.</summary>
    public const string CalibrationRecordAsset = "calibration_record.asset";

    /// <summary>
    /// Run 13 R3 (FLT-22, contract 5, F1223): the field-date anchor pack_record.field:&lt;code&gt;: the site-local date of a date or datetime field of the
    /// record's layout (built once here; an empty field is a missing anchor: "no end date").
    /// </summary>
    public const string FieldPrefix = "pack_record.field:";

    /// <summary>
    /// Run 14 R6 (REF-64, spec 3.1; G5 F5-REF-64-1): the attribute-date anchor asset.attribute:&lt;code&gt;: the date held by the asset's effective-dated
    /// attribute (the latest changed row, followed through its corrections). Never Asset.RetiredAt (a reactivation clears it). No date, no anchor.
    /// With a relation (pack_record.asset, work_order.asset) it resolves for every linked asset (complete only when each has the date).
    /// </summary>
    public const string AttributePrefix = "asset.attribute:";

    // Run 13 R4 (FLT-47, FL6): qualification.ended is available: the ended_on of the qualification an evidence record links to (link kind
    // qualification), else the record's own effective ended date (the layout's anchor_fields names the field: an outside inspector)
    private static readonly string[] Available = [Closed, Created, PackRecordClosed, PackRecordSigned, AssetRetired, AssetDisposed, PermitCancelled, QualificationEnded];
    private static readonly string[] Unavailable = [AssetUseDiscontinued];

    /// <summary>Run 13 R4 (FLT-47): the layout key naming, per anchor source, the record field that carries the anchor date when no linked row does.</summary>
    public const string AnchorFieldsKey = "anchor_fields";
    private static readonly string[] Relations = [PackRecordAsset, WorkOrderAsset, InspectionRecordAsset, InspectionInstanceAsset, CalibrationRecordAsset]; // Run 15 R8: calibration

    public bool IsKnownSource(string source) => Available.Contains(source) || Unavailable.Contains(source) || FieldCode(source) is not null || AttributeCode(source) is not null;

    public bool IsAvailableSource(string source) => Available.Contains(source) || FieldCode(source) is not null || AttributeCode(source) is not null;

    /// <summary>Run 14 R6: the attribute code of an attribute-date anchor (lower-case code), else null.</summary>
    public static string? AttributeCode(string? source) =>
        source is not null && source.StartsWith(AttributePrefix, StringComparison.Ordinal) && source.Length > AttributePrefix.Length
        && System.Text.RegularExpressions.Regex.IsMatch(source[AttributePrefix.Length..], "^[a-z][a-z0-9_]{0,59}$")
            ? source[AttributePrefix.Length..]
            : null;

    /// <summary>Run 13 R3: the layout field code of a field-date anchor (lower-case code), else null.</summary>
    public static string? FieldCode(string? source) =>
        source is not null && source.StartsWith(FieldPrefix, StringComparison.Ordinal) && source.Length > FieldPrefix.Length
        && System.Text.RegularExpressions.Regex.IsMatch(source[FieldPrefix.Length..], "^[a-z][a-z0-9_]{0,59}$")
            ? source[FieldPrefix.Length..]
            : null;

    /// <summary>Run 13 R3: a registered but not yet available source (refused at load, 422 anchor_source_unavailable).</summary>
    public static bool IsUnavailableSource(string? source) => source is not null && Unavailable.Contains(source);

    public bool IsKnownRelation(string relation) => Relations.Contains(relation);

    /// <summary>R-FIX2 R2-3 (RS): a relation names the linked asset(s), so it pairs only with an asset event (asset.retired, asset.disposed).</summary>
    public static bool PairsWithRelation(string source) => source is AssetRetired or AssetDisposed || AttributeCode(source) is not null; // Run 14 R6: an asset attribute date too

    /// <summary>Run 13 R3 (FLT-21): the relations a pack's retention_policies item may name (the static registry, read by the loader).</summary>
    public static bool IsRegisteredRelation(string? relation) => relation is not null && Relations.Contains(relation);

    /// <summary>Run 13 R3: an anchor the slot pass evaluates (registered and available), read by the loader without a database.</summary>
    public static bool IsAvailable(string? source) => source is not null && (Available.Contains(source) || FieldCode(source) is not null || AttributeCode(source) is not null);

    public async Task<DateTimeOffset?> ResolveAsync(string source, string? relation, Guid recordId, CancellationToken ct = default) =>
        await DateAsync(source, relation, recordId, ct) is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;

    /// <summary>The business date of the anchor event of the record (through the relation when given), or null while it has not happened.</summary>
    public async Task<DateOnly?> DateAsync(string source, string? relation, Guid recordId, CancellationToken ct = default)
    {
        if (!IsAvailableSource(source)) return null;
        if (relation is null) return await OwnAsync(source, recordId, ct);
        if (!PairsWithRelation(source)) return null; // R-FIX2 R2-3: never the asset's date for a non-asset event
        var assets = relation switch
        {
            PackRecordAsset => await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == recordId && r.AssetId != null).Select(r => r.AssetId!.Value).ToListAsync(ct),
            WorkOrderAsset => await db.Set<WorkOrderAsset>().AsNoTracking().Where(a => a.WorkOrderId == recordId).Select(a => a.AssetId).Distinct().ToListAsync(ct),
            CalibrationRecordAsset => await db.Set<CalibrationRecord>().AsNoTracking().Where(r => r.Id == recordId).Select(r => r.AssetId).ToListAsync(ct), // Run 15 R8
            _ => [],
        };
        if (assets.Count == 0) return null;
        DateOnly? latest = null;
        foreach (var asset in assets)
        {
            if (await AssetEventAsync(source, asset, ct) is not { } d) return null; // complete only when every linked record has the event
            if (latest is null || d > latest) latest = d;
        }

        return latest;
    }

    private async Task<DateOnly?> OwnAsync(string source, Guid recordId, CancellationToken ct)
    {
        switch (source)
        {
            case Closed:
            case PackRecordClosed:
                return await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == recordId).Select(r => r.ClosedAt).SingleOrDefaultAsync(ct) is { } closed
                    ? await BusinessDate.DateOfAsync(db, closed, ct) : null;
            case Created:
                return await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == recordId).Select(r => (DateTimeOffset?)r.CreatedAt).SingleOrDefaultAsync(ct) is { } created
                    ? await BusinessDate.DateOfAsync(db, created, ct) : null;
            case PackRecordSigned:
                return await db.Set<RecordSignature>().AsNoTracking().Where(s => s.PackRecordId == recordId).MaxAsync(s => (DateTimeOffset?)s.SignedAt, ct) is { } signed
                    ? await BusinessDate.DateOfAsync(db, signed, ct) : null;
            case AssetRetired:
            case AssetDisposed:
                return await AssetEventAsync(source, recordId, ct);
            case var s when AttributeCode(s) is { } attribute:
                return await AttributeDateAsync(db, recordId, attribute, ct); // Run 14 R6: the record is the asset
            case QualificationEnded:
                return await QualificationEndedAsync(recordId, ct);
            case PermitCancelled:
                return await db.Set<WorkOrderPermit>().AsNoTracking().Where(p => p.Id == recordId).Select(p => p.CancelledAt).SingleOrDefaultAsync(ct) is { } cancelled
                    ? await BusinessDate.DateOfAsync(db, cancelled, ct) : null;
            default:
                return null;
        }
    }

    /// <summary>
    /// Run 13 R4 (FLT-47-AC1, spec 11 note): the ended date of the qualification the record links to (open link of kind qualification; the
    /// latest ended date when several are linked, null while any linked one has none), else the record's effective field the layout names
    /// for this anchor (addenda applied, so an outside inspector's ended date added by addendum anchors the record). Null: the record waits.
    /// </summary>
    private async Task<DateOnly?> QualificationEndedAsync(Guid recordId, CancellationToken ct)
    {
        var linked = await (from l in db.Set<PackRecordLink>().AsNoTracking()
                            join q in db.Set<Qualification>().AsNoTracking() on l.TargetId equals q.Id
                            where l.PackRecordId == recordId && l.LinkKind == Run13FleetR4Values.LinkQualification && l.EndedAt == null
                            select q.EndedOn).ToListAsync(ct);
        if (linked.Count > 0) return linked.Any(d => d is null) ? null : linked.Max();
        var row = await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == recordId).Select(r => new { r.Fields, r.RecordTypeId, r.LayoutVersion }).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        if (PackLayout.Of(type, row.LayoutVersion)?.Json[AnchorFieldsKey]?[QualificationEnded] is not System.Text.Json.Nodes.JsonValue fv || !fv.TryGetValue<string>(out var field))
            return null;
        var values = PackRecordFields.Read(row.Fields);
        foreach (var a in await db.Set<PackRecordAddendum>().AsNoTracking().Where(x => x.PackRecordId == recordId && x.FieldCode == field).OrderBy(x => x.Seq).ToListAsync(ct))
            values[field] = a.NewValue is null ? null : System.Text.Json.Nodes.JsonNode.Parse(a.NewValue) is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        return values.GetValueOrDefault(field) is { Length: >= 10 } raw
               && DateOnly.TryParseExact(raw[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
            ? d : null;
    }

    private async Task<DateOnly?> AssetEventAsync(string source, Guid assetId, CancellationToken ct)
    {
        if (AttributeCode(source) is { } attribute) return await AttributeDateAsync(db, assetId, attribute, ct);
        var a = await db.Set<Asset>().AsNoTracking().Where(x => x.Id == assetId).Select(x => new { x.Status, x.RetiredAt, x.DisposalDate }).SingleOrDefaultAsync(ct);
        if (a is null) return null;
        if (source == AssetDisposed) return a.DisposalDate;
        return a.RetiredAt is { } retired ? await BusinessDate.DateOfAsync(db, retired, ct) : null;
    }

    /// <summary>The length of an ISO calendar date (yyyy-MM-dd): an attribute value read as a date takes its first ten characters.</summary>
    private const int IsoDateLength = 10;

    /// <summary>Run 14 R6 (spec 3.1): the date an asset's attribute holds now (the latest changed row followed through its corrections), or null.</summary>
    public static async Task<DateOnly?> AttributeDateAsync(AppDbContext db, Guid assetId, string attributeCode, CancellationToken ct)
    {
        var rows = await db.Set<AttributeValueHistory>().AsNoTracking()
            .Where(r => r.SubjectKind == PackRecordSnapshots.AttributeSubjectAsset && r.SubjectId == assetId && r.AttributeCode == attributeCode).ToListAsync(ct);
        return PackRecordSnapshots.AttributeAt(rows, DateOnly.MaxValue) is { Length: >= IsoDateLength } raw
               && DateOnly.TryParseExact(raw[..IsoDateLength], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
            ? d : null;
    }
}
