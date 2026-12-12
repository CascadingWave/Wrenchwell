using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

/// <remarks>Run 15 R6 (FDA-26, FDA-27; spec Pack D R6 4.8): at a profile site a point names its tolerance mode, the tolerance as entered (text, the
/// customer's value: absolute in the point's unit or a percentage) and, for percent of span, the span; the plus and minus fields are the legacy point.</remarks>
public sealed record CalibrationPointBody(decimal? NominalValue, string? Unit, decimal? AsFoundValue, decimal? AsLeftValue, decimal? TolerancePlus, decimal? ToleranceMinus,
    string? ToleranceMode = null, string? ToleranceValue = null, decimal? Span = null);

/// <summary>Run 15 R6 (FDA-26; spec Pack D R6 3.3, 4.8): the calibration record extension of a profile site (every field optional in the body; the profile says what approval needs).</summary>
public sealed record CalibrationExtensionBody(string? RecordKind, DateTimeOffset? OccurredAt, string? LateReason, Guid? ProcedureDocumentRevisionId, string? ProcedureText,
    Guid? StandardAssetId, DateOnly? StandardCertExpiry, string? EnvironmentText, bool? AdjustmentMade, string? CorrectionReason, Guid? SourceWorkOrderId);

public sealed record CalibrationBody(Guid AssetId, DateOnly? PerformedOn, Guid? PerformedByUserId, string? Provider, string? StandardUsed, string? StandardCertificateRef,
    Guid? CertificateFileId, DateOnly? NextDue, string? Note, Guid? CorrectsRecordId, IReadOnlyList<CalibrationPointBody>? Points, int? RowVersion = null,
    CalibrationExtensionBody? Extension = null,
    DateOnly? CertificateDate = null, DateOnly? CertificateExpiry = null); // Run 15 R7 (FDA-32; M281): the vendor certificate's date and expiry (yyyy-MM-dd)

public sealed record MeasuringInstrumentBody(bool? MeasuringInstrument);

public sealed record MeasuringInstrumentView(Guid Id, bool MeasuringInstrument, string? CalibrationStatus);

public sealed record CalibrationPointView(Guid Id, int PointNo, decimal NominalValue, string Unit, decimal AsFoundValue, decimal? AsLeftValue, decimal TolerancePlus,
    decimal ToleranceMinus, bool FoundInTolerance, bool? LeftInTolerance)
{
    // Run 15 R6 (FDA-27; spec Pack D R6 4.8): the tolerance mode, the value entered, the span, the exact limits and the runs that judged the point,
    // with each run's formula text (read from the stored run); null on a legacy plus and minus point
    public string? ToleranceMode { get; init; }

    public decimal? ToleranceInput { get; init; }

    public decimal? Span { get; init; }

    public decimal? FoundLimit { get; init; }

    public decimal? LeftLimit { get; init; }

    public Guid? FoundRunId { get; init; }

    public Guid? LeftRunId { get; init; }

    public string? FoundFormulaText { get; init; }

    public string? LeftFormulaText { get; init; }
}

/// <summary>Run 15 R6 (FDA-26; spec Pack D R6 4.8): the calibration record extension as shown (recorded at = the record's createdAt, the server clock).</summary>
public sealed record CalibrationExtensionView(string RecordKind, DateTimeOffset? OccurredAt, bool LateEntry, string? LateReason, Guid? ProcedureDocumentRevisionId,
    string? ProcedureText, Guid? StandardAssetId, string? StandardAssetTag, DateOnly? StandardCertExpiry, string? EnvironmentText, bool? AdjustmentMade, string? CorrectionReason,
    Guid? SourceWorkOrderId, Guid? PmCycleId, string? ProfileCode, string? ProfileVersion)
{
    /// <summary>Run 16 R5 (FX16-44): the document of the stored method revision, when the reader may see it now (else null; the id stays shown).</summary>
    public Guid? ProcedureDocumentId { get; init; }

    public string? ProcedureDocumentTitle { get; init; }

    public int? ProcedureDocumentRevisionNo { get; init; }
}

public sealed record ImpactedWorkOrder(Guid Id, string Number, string Title, DateTimeOffset? ClosedAt);

public sealed record CalibrationView(Guid Id, string Number, string State, Guid AssetId, string AssetName, string AssetTag, Guid SiteId, DateOnly PerformedOn,
    Guid? PerformedByUserId, string? PerformedByName, string? Provider, string StandardUsed, string? StandardCertificateRef, Guid? CertificateFileId, string Result,
    DateOnly? NextDue, DateTimeOffset? ApprovedAt, Guid? ApprovedBy, string? ApprovedByName, Guid? CorrectsRecordId, Guid? FollowUpWorkOrderId,
    string? FollowUpWorkOrderNumber, string? Note, DateTimeOffset CreatedAt, Guid CreatedBy, string? CreatedByName, string InstrumentStatus,
    IReadOnlyList<CalibrationPointView> Points, IReadOnlyList<ImpactedWorkOrder>? ImpactedWorkOrders, string? ImpactNote, IReadOnlyList<string> AllowedActions, int RowVersion)
{
    /// <summary>Run 15 R6 (FDA-26): the extension (kind, occurred at, late entry, method, reference standard, environment, adjustment, correction, job, PM cycle, profile).</summary>
    public CalibrationExtensionView? Extension { get; init; }

    /// <summary>Run 15 R6 (FDA-26; RC5): the records that correct this one (a correction is a new superseding record; both stay visible).</summary>
    public IReadOnlyList<Guid> CorrectedByRecordIds { get; init; } = [];

    /// <summary>Run 15 R6 (FDA-25): the PM cycle this approved record completed (null when none).</summary>
    public Guid? PmCycleId { get; init; }

    /// <summary>Run 15 R6 (FDA-28): on the approve answer, whether an as-found reading was outside its tolerance (null on other answers or off-profile).</summary>
    public bool? OutOfTolerance { get; init; }

    /// <summary>Run 15 R6 (FDA-28): on the approve answer, the out-of-service status event the approval wrote (null when none, or already out of service).</summary>
    public Guid? StatusEventId { get; init; }

    /// <summary>Run 15 R7 (FDA-32; M281): the vendor certificate's date and expiry (null when not entered).</summary>
    public DateOnly? CertificateDate { get; init; }

    public DateOnly? CertificateExpiry { get; init; }
}

/// <summary>A row of the calibration list: a record (RowKind "record"), or an instrument never calibrated (RowKind "instrument", Id = the asset id).</summary>
public sealed record CalibrationListRow(Guid Id, string RowKind, string? Number, string? State, Guid AssetId, string AssetName, string AssetTag, Guid SiteId, string SiteName,
    string? ClassName, DateOnly? PerformedOn, string? Result, DateOnly? NextDue, string Status, Guid? FollowUpWorkOrderId, string? RecordKind = null); // Run 15 R6 (FDA-26)

/// <summary>
/// Calibration records of measuring instruments (INV-30; Functional Spec Inventory v1 section 12; Addendum D20; r4_design.md K227-K229,
/// K241). Record and edit a draft: inventory.create at the instrument's site (the asset must carry measuring_instrument, 422
/// not_an_instrument); approve and seal: inventory.edit at the site by a person who is neither the performer nor the recorder (409
/// approver_is_performer). The result is computed here from the points (pass: every as-found in tolerance; adjusted: some found out and
/// every one of those left in tolerance; fail otherwise) and the database checks it again at approval. An approved record is sealed by the
/// database; a correction is a new record. On approval of a record found out of tolerance ONE corrective work order is raised through the
/// inspection order port (system actor, source calibration, priority from rule inventory.calibration followup_priority) and stored on the
/// record in the same transaction (a separate save from the points). The impact list (orders closed on the instrument since the last good
/// calibration) is computed at read time and filtered by work_orders.view. The words compliant and certified are never used.
/// </summary>
public sealed partial class CalibrationService(AppDbContext db, InventoryAccess access, IAuditWriter audit, INumberingService numbering, InventoryR4Support support,
    IInspectionOrderPort orders, InstrumentCalibrationStatus statuses, IClock clock, Wrenchwell.Modules.Calculations.Contracts.ICalculationRunner runner,
    Wrenchwell.Modules.Assets.Contracts.IOutOfServiceService outOfService, Wrenchwell.Modules.Notifications.Contracts.IAudienceNotifier audience,
    Wrenchwell.Modules.Scheduling.Contracts.IPmCalibrationCompletion pmCompletion,
    IActorContext actor, IRefusalAudit refusals, // Run 15 R6 (FDA-28-AC5; Developer F1620): the person-only approval and its required refusal row
    IEnumerable<ICalibrationWriteGuard> writeGuards, IEnumerable<ICalibrationExportIdentity> exportIdentities, // Run 15 R8 (FDA-56, FDA-48): the pack seams
    Wrenchwell.Modules.Assets.Contracts.IDocumentRevisionVisibility revisions) // Run 16 R5 (FX16-44): the method revision, visible AND approved
{
    /// <summary>
    /// Run 15 R8 (FDA-56, RC2, RC6; spec Pack D R8 4.8): the person-only guards of the pack that owns the instrument's records at its site.
    /// Run 16 R4 (FX16-17, C10, RS-R16-17): called after the visibility lookup (404) and the verb check (403) and before anything is changed
    /// (one required refusal row per refused attempt, written by the guard), so a caller who may not see or act at the site learns nothing more.
    /// A site where no guard applies keeps today's behaviour.
    /// </summary>
    private async Task PersonGuardAsync(string action, Guid siteId, Guid targetId, bool attribute, CancellationToken ct)
    {
        foreach (var guard in writeGuards) await guard.EnsurePersonAsync(action, siteId, targetId, attribute, ct);
    }

    /// <summary>Run 15 R8 (FDA-56): the site of an asset visible under RLS (the guard's site), or null (the write then answers its own 404).</summary>
    private async Task<Guid?> GuardSiteAsync(Guid? assetId, CancellationToken ct)
    {
        if (assetId is not { } id || await db.Set<Asset>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) is not { } asset) return null;
        return (await support.SitesOfLocationsAsync([asset.LocationId], ct)).TryGetValue(asset.LocationId, out var s) ? s : null;
    }

    private const int UnprocessableStatus = 422;

    private const string Entity = "Calibration record";
    private const int PointScale = 6;
    public const string ImpactLimitation =
        "Work orders since the last good calibration of this instrument, up to the date of this calibration: orders whose readings named the instrument, " +
        "and closed orders that list it as an asset."; // Run 9 R6 (PEN-45-AC3): readings now name their instrument

    // ------------------------------------------------------------------ asset flag

    public async Task<MeasuringInstrumentView> SetInstrumentAsync(Guid assetId, MeasuringInstrumentBody body, CancellationToken ct)
    {
        var asset = await db.Set<Asset>().FirstOrDefaultAsync(a => a.Id == assetId, ct) ?? throw new NotFoundException("Asset");
        var site = await SiteOfAsync(asset, ct);
        if (!await access.HasForSiteAsync(Areas.Assets, Actions.View, site, ct)) throw new NotFoundException("Asset");
        if (!await access.HasForSiteAsync(Areas.Assets, Actions.Edit, site, ct)) throw new ForbiddenException("Changing this asset needs the asset edit permission at its site.");
        // Run 16 R4 (FX16-17, C10, RS): the person-only guard runs AFTER visibility (404) and the verb (403), before anything is written (was first)
        await PersonGuardAsync(CalibrationWriteActions.SetInstrument, site, assetId, attribute: true, ct); // Run 15 R8 (FDA-56): person only where the pack guards it
        if (body.MeasuringInstrument is not { } on) throw new ValidationException("measuringInstrument", "Say whether the asset is a measuring instrument.");
        if (asset.MeasuringInstrument != on)
        {
            asset.MeasuringInstrument = on;
            asset.UpdatedAt = clock.UtcNow;
            asset.UpdatedBy = access.ActorId;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("asset.updated", "asset", asset.Id, new { measuringInstrument = !on }, new { measuringInstrument = on }, SiteId: site,
                FieldName: "measuring_instrument"), ct);
        }

        var status = (await StatusAsync([asset.Id], ct)).GetValueOrDefault(asset.Id);
        return new MeasuringInstrumentView(asset.Id, asset.MeasuringInstrument, status);
    }

    // ------------------------------------------------------------------ reads

    public async Task<CalibrationView> GetAsync(Guid id, CancellationToken ct)
    {
        var (r, asset, site) = await VisibleAsync(id, track: false, ct);
        return await ViewAsync(r, asset, site, ct);
    }

    public async Task<IReadOnlyList<CalibrationListRow>> ListAsync(Guid? siteId, string? status, Guid? assetId, Guid? classId, CancellationToken ct,
        string action = Actions.View) =>
        (await PageAsync(siteId, status, assetId, classId, ct, action)).Rows;

    /// <summary>
    /// The calibration list with its cut (CO-R6-5): <see cref="CalibrationListPage.Total"/> rows exist in scope; the screen list
    /// (<see cref="Actions.View"/>) keeps at most <see cref="ScreenCap"/> of them, chosen and ordered by <see cref="CalibrationListOrder"/>
    /// (instrument rank, the instrument's current next due, headline rows before history rows); <see cref="CalibrationListPage.Truncated"/> says
    /// so. The export keeps every row in the grouped order and is refused over the rule cap BEFORE any record row is materialised
    /// (<paramref name="exportCap"/>, K253).
    /// </summary>
    public async Task<CalibrationListPage> PageAsync(Guid? siteId, string? status, Guid? assetId, Guid? classId, CancellationToken ct, string action = Actions.View,
        Func<int, Task>? exportCap = null)
    {
        if (!string.IsNullOrWhiteSpace(status) && !CalibrationStatuses.All.Contains(status))
            throw new ValidationException("status", "Choose current, due_soon, overdue or never.");
        // G4 CSE-R5-40: an export reads the caller's USABLE export sites (inventory.view intersected with inventory.export), never the raw grant
        var sites = action == Actions.View ? await access.SitesAsync(Areas.Inventory, action, ct) : await ImportLookups.UsableSitesAsync(access, action, ct);
        var q = db.Set<Asset>().AsNoTracking().Where(a => a.MeasuringInstrument && a.Status != "disposed");
        if (assetId is { } aid) q = q.Where(a => a.Id == aid);
        if (classId is { } cid) q = q.Where(a => a.AssetClassId == cid);
        var instruments = await q.ToListAsync(ct);
        var siteOf = await support.SitesOfLocationsAsync(instruments.Select(a => a.LocationId).Distinct().ToList(), ct);
        instruments = instruments.Where(a => siteOf.TryGetValue(a.LocationId, out var s) && (sites is null || sites.Contains(s)) && (siteId is null || s == siteId)).ToList();
        var statuses = await StatusAsync(instruments.Select(a => a.Id).ToList(), ct);
        if (!string.IsNullOrWhiteSpace(status)) instruments = instruments.Where(a => statuses.GetValueOrDefault(a.Id, CalibrationStatuses.Never) == status).ToList();
        var ids = instruments.Select(a => a.Id).ToList();

        // the count first (scope and filter applied): one row per record, plus one instrument row for an instrument without records
        var perInstrument = (await db.Set<CalibrationRecord>().AsNoTracking().Where(r => ids.Contains(r.AssetId)).GroupBy(r => r.AssetId)
            .Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Count);
        var total = instruments.Sum(a => Math.Max(1, perInstrument.GetValueOrDefault(a.Id)));
        if (exportCap is not null) await exportCap(total);

        var facts = await support.SitesAsync(instruments.Select(a => siteOf[a.LocationId]).Distinct().ToList(), ct);
        var classIds = instruments.Select(a => a.AssetClassId).Distinct().ToList();
        var classes = await db.Set<AssetClass>().AsNoTracking().Where(c => classIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var records = (await db.Set<CalibrationRecord>().AsNoTracking().Where(r => ids.Contains(r.AssetId)).ToListAsync(ct)).ToLookup(r => r.AssetId);
        var groups = new List<CalibrationListOrder.Instrument>();
        foreach (var a in instruments)
        {
            var st = statuses.GetValueOrDefault(a.Id, CalibrationStatuses.Never);
            var site = siteOf[a.LocationId];
            var siteName = facts.GetValueOrDefault(site)?.Name ?? string.Empty;
            var mine = records[a.Id].ToList();
            // the instrument's CURRENT next due: the latest approved record, the record the status reads (latest performed, then approved)
            var current = mine.Where(r => r.State == Run5R4Values.CalibrationApproved).OrderByDescending(r => r.PerformedOn).ThenByDescending(r => r.ApprovedAt).FirstOrDefault();
            List<CalibrationListRow> rows = mine.Count == 0
                ? [new CalibrationListRow(a.Id, "instrument", null, null, a.Id, a.Name, a.Tag, site, siteName, classes.GetValueOrDefault(a.AssetClassId), null, null, null, st, null)]
                : mine.OrderByDescending(r => r.PerformedOn).ThenByDescending(r => r.Number, StringComparer.Ordinal)
                    .Select(r => new CalibrationListRow(r.Id, "record", r.Number, r.State, a.Id, a.Name, a.Tag, site, siteName, classes.GetValueOrDefault(a.AssetClassId),
                        r.PerformedOn, r.Result, r.NextDue, st, r.FollowUpWorkOrderId, r.RecordKind)).ToList();
            groups.Add(new CalibrationListOrder.Instrument(a.Tag, st, current?.NextDue, rows));
        }

        // CO-R6-5: the screen list keeps the most urgent ScreenCap rows; the export keeps every row (capped by rule above)
        var ordered = CalibrationListOrder.Select(groups, action == Actions.View ? ScreenCap : int.MaxValue);
        return new CalibrationListPage(ordered, total, ordered.Count < total);
    }

    /// <summary>The screen list's row cap (CO-R6-5; the export is capped by rule inventory.export max_rows, K253).</summary>
    public const int ScreenCap = 2000;

    /// <summary>The calibration list as CSV (inventory.export at the sites; one inventory.export.created with the filter and the row count, never rows).</summary>
    /// <remarks>
    /// Run 6 R3a (CO-R6-6, ExportPlan): a site filter outside the caller's export sites is 404 before anything is counted (K314); the count
    /// and the cap come before any record row is read; the event is committed before streaming. The grouped order is computed in memory
    /// (CO-R6-5), so the ordered rows are bounded by the cap until that ordering moves into SQL (logged in the R3a report).
    /// </remarks>
    public async Task<CsvStream> ExportCsvAsync(Guid? siteId, string? status, Guid? assetId, Guid? classId, CancellationToken ct)
    {
        await ExportPlan.EnsureSiteInViewAsync(db, siteId, await ImportLookups.UsableSitesAsync(access, Actions.Export, ct), ct);
        // G4 CSE-R5-20 (K253) and CO-R6-5: refused above the cap, counted before the rows are materialised, never silently truncated
        var page = await PageAsync(siteId, status, assetId, classId, ct, Actions.Export, n => InventoryExportCap.EnsureAsync(new RuleLookup(db, clock), n, ct));
        var rows = page.Rows;
        await audit.WriteAsync(new AuditEntry(InventoryEvents.ExportCreated, "export", Ids.New(), null,
            new { report = "calibration_list", filter = new { siteId, status, assetId, classId }, rowCount = rows.Count }), ct);
        string[] header = ["Record", "State", "Instrument tag", "Instrument", "Site", "Class", "Performed on", "Result", "Next due", "Calibration status", "Follow-up work order"];
        var lines = rows.Select(r => (IReadOnlyList<object?>)[r.Number, r.State, r.AssetTag, r.AssetName, r.SiteName, r.ClassName, r.PerformedOn, r.Result,
            r.NextDue, r.Status.Replace('_', ' '), r.FollowUpWorkOrderId]).ToList();
        // Run 15 R8 (FDA-48, spec 3.3): where a pack that asks for it is on at the filtered site, the facility columns are appended at the END
        // (the eleven columns above never move); every other export is unchanged
        if (siteId is { } only && await IdentityAppliesAsync(only, ct))
        {
            header = [.. header, .. CalibrationIdentityColumns];
            lines = await WithIdentityAsync(rows, lines, only, ct);
        }

        return await ExportPlan.StreamAsync(db, "calibration.csv", header, CsvStream.FromList(lines), ct, rules: new RuleLookup(db, clock));
    }

    /// <summary>Run 15 R8 (FDA-48): the appended identity columns of the calibration CSV, in order.</summary>
    public static readonly string[] CalibrationIdentityColumns = ["facility_name", "facility_address", "occurred_at_site", "recorded_at_site", "performer"];

    private async Task<bool> IdentityAppliesAsync(Guid siteId, CancellationToken ct)
    {
        foreach (var identity in exportIdentities)
            if (await identity.AppliesAsync(siteId, ct)) return true;
        return false;
    }

    /// <summary>
    /// Run 15 R8 (FDA-48): each line with the facility (site name and address), the occurred-at and recorded-at (the record's stored created_at)
    /// as site-local text with the zone named, and the performer (the performing person's name, else the outside provider). Instrument rows
    /// without a record carry the facility only.
    /// </summary>
    private async Task<List<IReadOnlyList<object?>>> WithIdentityAsync(IReadOnlyList<CalibrationListRow> rows, List<IReadOnlyList<object?>> lines, Guid siteId, CancellationToken ct)
    {
        var site = await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId)
            .Select(s => new { s.TimeZone, s.AddressLine1, s.AddressLine2, s.City, s.Region, s.PostalCode }).SingleAsync(ct);
        var name = await db.Set<LocationNode>().AsNoTracking().Where(n => n.Id == siteId).Select(n => n.Name).SingleOrDefaultAsync(ct);
        var address = string.Join(", ", new[] { site.AddressLine1, site.AddressLine2, site.City, site.Region, site.PostalCode }.Where(p => !string.IsNullOrWhiteSpace(p)));
        var ids = rows.Where(r => r.RowKind == "record").Select(r => r.Id).ToList();
        var records = await db.Set<CalibrationRecord>().AsNoTracking().Where(r => ids.Contains(r.Id))
            .Select(r => new { r.Id, r.OccurredAt, r.CreatedAt, r.PerformedByUserId, r.Provider }).ToDictionaryAsync(r => r.Id, ct);
        var people = records.Values.Where(r => r.PerformedByUserId != null).Select(r => r.PerformedByUserId!.Value).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var result = new List<IReadOnlyList<object?>>(lines.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var r = records.GetValueOrDefault(rows[i].Id);
            var performer = r?.PerformedByUserId is { } p ? names.GetValueOrDefault(p) : r?.Provider;
            result.Add([.. lines[i], name, address, r is null ? null : SiteDateMath.ToSiteLocalText(r.OccurredAt ?? r.CreatedAt, site.TimeZone),
                r is null ? null : SiteDateMath.ToSiteLocalText(r.CreatedAt, site.TimeZone), performer]);
        }

        return result;
    }

    // ------------------------------------------------------------------ CL1 record, CL2 edit

    public async Task<CalibrationView> RecordAsync(CalibrationBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var (asset, site) = await InstrumentAsync(body.AssetId, ct);
        await access.EnsureAsync(Actions.Create, site.Id, "Asset", "Recording a calibration needs the inventory create permission at the instrument's site.", ct);
        // Run 15 R8 (FDA-56): person only where the pack guards the instrument's site. Run 16 R4 (FX16-17, C10, RS): after the 404 and the verb,
        // before anything is written (was before the lookup)
        if (await GuardSiteAsync(body.AssetId, ct) is { } guardSite) await PersonGuardAsync(CalibrationWriteActions.Record, guardSite, body.AssetId, attribute: false, ct);
        var now = clock.UtcNow; // F1685: the recorded-at (late entry is judged against the server clock at save)
        var input = await ValidateAsync(body, asset, site, null, ct, now);
        var certificate = CertificateDates(body); // Run 15 R7 (FDA-32)
        var r = new CalibrationRecord
        {
            OrgId = org, Id = Ids.New(), Number = await numbering.NextAsync(InventoryNumbering.CalibrationRecord, null, ct), AssetId = asset.Id, State = Run5R4Values.CalibrationDraft,
            CreatedAt = now, CreatedBy = access.ActorId, UpdatedAt = now, UpdatedBy = access.ActorId,
        };
        Apply(r, input);
        (r.CertificateDate, r.CertificateExpiry) = certificate; // Run 15 R7 (FDA-32): written while a draft, sealed at approval
        ApplyExtension(r, input.Extension, insert: true); // Run 15 R6 (FDA-26)
        db.Add(r);
        db.AddRange(NewPoints(r, input.Points, now));
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.CalibrationRecorded, InventoryEntityTypes.CalibrationRecord, r.Id, null,
            new { number = r.Number, assetId = asset.Id, asset = asset.Tag, performedOn = r.PerformedOn, performedByUserId = r.PerformedByUserId, result = r.Result,
                  nextDue = r.NextDue, points = input.Points.Count, correctsRecordId = r.CorrectsRecordId, edit = false, extension = ExtensionAudit(r, input) }, null, site.Id), ct);
        return await ViewAsync(r, asset, site.Id, ct);
    }

    public async Task<CalibrationView> EditAsync(Guid id, CalibrationBody body, CancellationToken ct)
    {
        var (r, asset, siteId) = await LockedAsync(id, ct);
        // Gate 4 CSE-R5-03 (K257): only the recorder edits a draft; nobody else may rewrite another person's measurements
        await access.EnsureAsync(Actions.Create, siteId, Entity, "Changing a calibration draft needs the inventory create permission at the instrument's site.", ct);
        // Run 15 R8 (FDA-56): person only where the pack guards the record's instrument site. Run 16 R4 (FX16-17, C10, RS): after the 404 (lock
        // lookup) and the verb, before anything is written (was first)
        if (await GuardSiteAsync(asset.Id, ct) is { } guardSite) await PersonGuardAsync(CalibrationWriteActions.Edit, guardSite, id, attribute: false, ct);
        if (r.State != Run5R4Values.CalibrationDraft)
            throw new CodedException(409, InventoryR4Errors.CalibrationSealed, $"Calibration {r.Number} is approved and sealed; record a correction instead.");
        if (access.IsSystem || r.CreatedBy != access.ActorId)
            throw new CodedException(409, InventoryR4Errors.CalibrationNotRecorder, "Only the person who recorded this calibration can change the draft.");
        if (body.RowVersion is { } rv && rv != r.RowVersion) throw new ConcurrencyException(await ViewAsync(r, asset, siteId, ct));
        if (body.AssetId != r.AssetId) throw new ValidationException("assetId", "The instrument of a saved record cannot change; record a new one.");
        var site = (await support.SitesAsync([siteId], ct))[siteId];
        if (!asset.MeasuringInstrument) throw new CodedException(UnprocessableStatus, InventoryR4Errors.NotAnInstrument, $"Asset {asset.Tag} is not marked as a measuring instrument.");
        var input = await ValidateAsync(body, asset, site, r.Id, ct, r.CreatedAt, r);
        var certificate = CertificateDates(body); // Run 15 R7 (FDA-32)
        var before = new { performedOn = r.PerformedOn, performedByUserId = r.PerformedByUserId, result = r.Result, nextDue = r.NextDue };
        var now = clock.UtcNow;
        foreach (var p in await db.Set<CalibrationPoint>().Where(p => p.RecordId == r.Id && p.RemovedAt == null).ToListAsync(ct))
        {
            p.RemovedAt = now;
            p.RemovedBy = access.ActorId;
            p.UpdatedAt = now;
            p.UpdatedBy = access.ActorId;
        }

        await db.SaveChangesAsync(ct); // removals first: point numbers are unique among live points
        db.AddRange(NewPoints(r, input.Points, now));
        Apply(r, input);
        (r.CertificateDate, r.CertificateExpiry) = certificate; // Run 15 R7 (FDA-32)
        ApplyExtension(r, input.Extension, insert: false); // Run 15 R6 (FDA-26): recomputed on each draft save (late against the recorded-at)
        r.UpdatedAt = now;
        r.UpdatedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        // Gate 4 CSE-R5-03 (K257): every draft edit is audited (inventory.calibration.recorded with edit = true)
        await audit.WriteAsync(new AuditEntry(InventoryEvents.CalibrationRecorded, InventoryEntityTypes.CalibrationRecord, r.Id, before,
            new { number = r.Number, assetId = asset.Id, asset = asset.Tag, performedOn = r.PerformedOn, performedByUserId = r.PerformedByUserId, result = r.Result,
                  nextDue = r.NextDue, points = input.Points.Count, correctsRecordId = r.CorrectsRecordId, edit = true, extension = ExtensionAudit(r, input) }, null, siteId), ct);
        return await ViewAsync(r, asset, siteId, ct);
    }

    // ------------------------------------------------------------------ CL3 approve and seal

    public async Task<CalibrationView> ApproveAsync(Guid id, CancellationToken ct)
    {
        await RegulatedActorApproveAsync(id, ct); // Run 15 R6 (FDA-28-AC5): a person only, before anything is looked up or changed
        var (r, asset, siteId) = await LockedAsync(id, ct);
        await access.EnsureAsync(Actions.Edit, siteId, Entity, "Approving a calibration needs the inventory edit permission at the instrument's site.", ct);
        if (r.State != Run5R4Values.CalibrationDraft)
            throw new CodedException(409, InventoryR4Errors.CalibrationInvalidTransition, $"Calibration {r.Number} is already approved and sealed.");
        if (!access.IsSystem && await TookPartAsync(r, access.ActorId, ct))
            throw new CodedException(409, InventoryR4Errors.ApproverIsPerformer, "A person who performed, recorded or edited this calibration cannot approve it.");
        var points = await db.Set<CalibrationPoint>().AsNoTracking().Where(p => p.RecordId == r.Id && p.RemovedAt == null).OrderBy(p => p.PointNo).ToListAsync(ct);
        if (points.Count == 0) throw new CodedException(UnprocessableStatus, InventoryR4Errors.PointRequired, "Add at least one measurement point.");
        var result = Result(points.Select(p => (p.FoundInTolerance, p.LeftInTolerance)).ToList());
        if (result != Run5R4Values.ResultFail && r.NextDue is null) throw new CodedException(UnprocessableStatus, InventoryR4Errors.NextDueRequired, "Enter the next due date.");
        if (r.CertificateFileId is null && await support.BoolAsync(InventoryR4Rules.CalibrationSet, InventoryR4Rules.CertificateRequired, ct))
            throw new CodedException(UnprocessableStatus, InventoryR4Errors.CertificateRequired, "Attach the calibration certificate before approving.");
        var now = clock.UtcNow;
        // Run 15 R6 (FDA-26, FDA-28; spec Pack D R6 4.8, 4.10): at a profile site the fields the profile lists for the kind are required (pack off: as before)
        var profile = r.ProfileCode is null ? null : await CalibrationProfileReads.ForSiteAsync(db, siteId, ct, now);
        // Run 15 R7 (FDA-32; spec 4.2): at a profile site a VENDOR record (provider set) is approved only with its certificate file and both
        // certificate dates (the in-house approver is the second person); the expiry is never before the date
        if (profile is not null && r.Provider is not null)
        {
            if (r.CertificateFileId is null)
                throw new CodedException(UnprocessableStatus, InventoryR4Errors.CertificateRequired, "Attach the vendor's calibration certificate before approving.");
            if (r.CertificateDate is null || r.CertificateExpiry is null)
                throw new CodedException(UnprocessableStatus, CalibrationR7Codes.CertificateDatesRequired, "Enter the certificate date and its expiry from the vendor's certificate before approving.");
            if (r.CertificateExpiry < r.CertificateDate)
                throw new CodedException(UnprocessableStatus, CalibrationR7Codes.CertificateDatesInvalid, "The certificate expiry is before the certificate date.");
        }

        if (profile is not null) await EnsureApprovableAsync(r, profile, points, siteId, now, ct);
        r.Result = result;
        r.State = Run5R4Values.CalibrationApproved;
        r.ApprovedAt = now;
        r.ApprovedBy = access.ActorId;
        r.UpdatedAt = now;
        r.UpdatedBy = access.ActorId;
        await db.SaveChangesAsync(ct); // the approval (the database checks the result against the live points and seals the record)

        Guid? followUp = null;
        if (result != Run5R4Values.ResultPass)
        {
            var outPoints = points.Where(p => !p.FoundInTolerance).Select(p =>
                $"point {p.PointNo}: nominal {Fmt(p.NominalValue)} {p.Unit}, as found {Fmt(p.AsFoundValue)}" + (p.AsLeftValue is { } l ? $", as left {Fmt(l)}" : string.Empty));
            var order = await orders.CreateCorrectiveAsync(new InspectionOrderRequest(Ids.New(), $"Calibration {r.Number}: {asset.Name} found out of tolerance",
                $"Calibration {r.Number} of {asset.Tag} on {r.PerformedOn:yyyy-MM-dd} ({result}): {string.Join("; ", outPoints)}. Review the work done with this instrument since its last good calibration.",
                asset.LocationId, asset.Status is "retired" or "disposed" ? [] : [asset.Id], await FollowUpPriorityAsync(ct), WorkOrderSources.Calibration, null), ct);
            r.FollowUpWorkOrderId = order.Id; // set once from null in the approving transaction (the seal trigger allows exactly this)
            await db.SaveChangesAsync(ct);
            followUp = order.Id;
        }

        // Run 15 R6 (FDA-28; spec Pack D R6 4.10; PD26): an as-found outside its tolerance (fail or adjusted, RC7) sets the instrument out of service and
        // tells the profile's audience in THIS transaction (a failure rolls the approval back); person only through the out-of-service step
        var oot = profile is { SetOutOfService: true } && points.Any(p => !p.FoundInTolerance);
        Guid? statusEvent = null;
        if (oot) statusEvent = await OutOfToleranceAsync(r, asset, siteId, profile!, points, result, now, ct);
        // Run 15 R6 (FDA-25; RC2): a pass or adjusted approval completes the instrument's calibration PM of the record's kind (inside this transaction)
        if (result != Run5R4Values.ResultFail && await pmCompletion.CompleteAsync(asset.Id, r.RecordKind, r.PerformedOn, access.ActorId, r.Id, r.SourceWorkOrderId, ct) is { } cycle)
        {
            r.PmCycleId = cycle; // set once from null in the approving transaction (the seal trigger allows exactly this; unique per organization)
            await db.SaveChangesAsync(ct);
        }

        await audit.WriteAsync(new AuditEntry(InventoryEvents.CalibrationApproved, InventoryEntityTypes.CalibrationRecord, r.Id, new { state = Run5R4Values.CalibrationDraft },
            new
            {
                state = r.State, number = r.Number, assetId = asset.Id, result, nextDue = r.NextDue, followUpWorkOrderId = followUp, recordKind = r.RecordKind,
                outOfTolerance = profile is null ? (bool?)null : oot, statusEventId = statusEvent, pmCycleId = r.PmCycleId,
                runIds = points.SelectMany(p => new[] { p.FoundRunId, p.LeftRunId }).Where(x => x is not null).ToList(),
            }, null, siteId), ct);
        return await ViewAsync(r, asset, siteId, ct) with { OutOfTolerance = profile is null ? null : oot, StatusEventId = statusEvent };
    }

    /// <summary>
    /// Run 15 R6 (FDA-28-AC5; spec Pack D R6 4.10 "person only through the out-of-service step"; S27; F1620): approving and sealing a calibration
    /// record (which may set the instrument out of service) is done by a person acting directly. Any other caller (an API key, a rule, an import,
    /// a sync replay, an AI hook, a job) is refused 403 regulated_action_person_only after exactly one records.regulatedaction.refused row
    /// (subject calibration_record, the actor kind and source) written in its own unit; the row is required, so an unwritable row is a 500 and
    /// never a clean refusal. Nothing is read or changed for the refused attempt.
    /// </summary>
    private async Task RegulatedActorApproveAsync(Guid id, CancellationToken ct)
    {
        if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        await refusals.WriteRequiredOrFailAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, InventoryEntityTypes.CalibrationRecord, id, null,
            new
            {
                actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action = "approve", subject_kind = RegulatedSubjects.CalibrationRecord,
                record_id = id, reason = "human_only", code = RegulatedActorGuard.Code,
            }), ct);
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
    }

    /// <summary>
    /// Gate 4 CSE-R5-03 (K257): the approver took part when they recorded the record, last changed it, are its performer, wrote or removed
    /// any of its points, or were named as performer (or acted) in any recorded or edited version of it (the audit rows of the record).
    /// </summary>
    private async Task<bool> TookPartAsync(CalibrationRecord r, Guid who, CancellationToken ct)
    {
        if (r.CreatedBy == who || r.UpdatedBy == who || r.PerformedByUserId == who) return true;
        if (await db.Set<CalibrationPoint>().AsNoTracking().AnyAsync(p => p.RecordId == r.Id && (p.CreatedBy == who || p.UpdatedBy == who || p.RemovedBy == who), ct)) return true;
        var versions = await db.Set<AuditEvent>().AsNoTracking().Where(e => e.EntityId == r.Id && e.Action == InventoryEvents.CalibrationRecorded)
            .Select(e => new { e.ActorId, e.NewValue, e.OldValue }).ToListAsync(ct);
        var mark = who.ToString();
        return versions.Any(v => v.ActorId == who || (v.NewValue?.Contains(mark, StringComparison.OrdinalIgnoreCase) ?? false)
                                 || (v.OldValue?.Contains(mark, StringComparison.OrdinalIgnoreCase) ?? false));
    }

    // ------------------------------------------------------------------ status

    public Task<IReadOnlyDictionary<Guid, string>> StatusAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken ct = default) => statuses.StatusAsync(assetIds, ct);

    /// <summary>Spec 12: never (no approved record), overdue (past next due, or the last approval failed with no next due), due soon (within warn_days), current.</summary>
    [RuleGoverned]
    internal static string Status(bool calibrated, DateOnly? nextDue, DateOnly today, int warnDays, bool failed = false)
    {
        if (!calibrated) return CalibrationStatuses.Never;
        if (failed) return CalibrationStatuses.Overdue; // review fix C1: a failed latest calibration is never current or due soon, whatever its next due
        if (nextDue is not { } due || due < today) return CalibrationStatuses.Overdue;
        return due.DayNumber - today.DayNumber <= warnDays ? CalibrationStatuses.DueSoon : CalibrationStatuses.Current;
    }

    /// <summary>Spec 12.2: pass when every as-found is in tolerance; adjusted when some are out and every one of those was left in tolerance; fail otherwise.</summary>
    [RuleGoverned]
    internal static string Result(IReadOnlyList<(bool Found, bool? Left)> points)
    {
        if (points.All(p => p.Found)) return Run5R4Values.ResultPass;
        return points.Where(p => !p.Found).All(p => p.Left == true) ? Run5R4Values.ResultAdjusted : Run5R4Values.ResultFail;
    }

    private static bool InTolerance(decimal value, decimal nominal, decimal plus, decimal minus) => value >= nominal - minus && value <= nominal + plus;

    // ------------------------------------------------------------------ helpers

    private sealed record ValidPoint(decimal Nominal, string Unit, decimal Found, decimal? Left, decimal Plus, decimal Minus)
    {
        /// <summary>Run 15 R6 (FDA-27): the judged mode point (null on a legacy point): the flags and limits are the stored runs'.</summary>
        public JudgedPoint? Judged { get; init; }
    }

    private sealed record ValidInput(DateOnly PerformedOn, Guid? PerformedBy, string? Provider, string StandardUsed, string? CertificateRef, Guid? CertificateFileId,
        DateOnly? NextDue, string? Note, Guid? Corrects, IReadOnlyList<ValidPoint> Points, string Result)
    {
        /// <summary>Run 15 R6 (FDA-26): the extension of a profile site (null: the record is saved as before).</summary>
        public ValidExtension? Extension { get; init; }
    }

    private async Task<ValidInput> ValidateAsync(CalibrationBody body, Asset asset, InventoryR4Support.SiteFacts site, Guid? self, CancellationToken ct, DateTimeOffset recordedAt,
        CalibrationRecord? existing = null)
    {
        // Run 15 R6 (FDA-26, FDA-27; spec Pack D R6 4.8): at a profile site (a new record there, or a draft first saved under a profile) the profile rules apply
        var profile = existing is not null && existing.ProfileCode is null ? null : await CalibrationProfileReads.ForSiteAsync(db, site.Id, ct, clock.UtcNow);
        if (existing?.ProfileCode is not null && profile is null)
            throw new CodedException(409, InventoryR4Errors.CalibrationSealed, "The calibration profile this draft was saved under is no longer in force at the site; record a new calibration.");
        if (profile is not null) return await ValidateProfileAsync(body, asset, site, self, profile, recordedAt, existing, ct);
        var points = body.Points ?? [];
        if (points.Count == 0) throw new CodedException(UnprocessableStatus, InventoryR4Errors.PointRequired, "Add at least one measurement point.");
        var valid = new List<ValidPoint>();
        var errors = new Dictionary<string, string[]>();
        for (var i = 0; i < points.Count; i++)
        {
            var p = points[i];
            if (p.TolerancePlus is null || p.ToleranceMinus is null)
                throw new CodedException(UnprocessableStatus, InventoryR4Errors.ToleranceRequired, $"Enter the plus and minus tolerance of point {i + 1}.");
            if (p.TolerancePlus < 0 || p.ToleranceMinus < 0) errors[$"points[{i}].tolerancePlus"] = ["A tolerance cannot be negative."];
            if (p.NominalValue is null) errors[$"points[{i}].nominalValue"] = ["Enter the nominal value."];
            if (p.AsFoundValue is null) errors[$"points[{i}].asFoundValue"] = ["Enter the as-found value."];
            var unit = p.Unit?.Trim();
            if (unit is null || unit.Length is < 1 or > 20) errors[$"points[{i}].unit"] = ["Enter the unit (1 to 20 characters)."];
            foreach (var v in new[] { p.NominalValue, p.AsFoundValue, p.AsLeftValue, p.TolerancePlus, p.ToleranceMinus })
                if (v is { } x && !StockMath.FitsScale(x, PointScale))
                    throw new CodedException(UnprocessableStatus, InventoryErrors.ScaleExceeded, $"Measured values take at most {PointScale} decimals (point {i + 1}).");
            if (errors.Count == 0)
                valid.Add(new ValidPoint(p.NominalValue!.Value, unit!, p.AsFoundValue!.Value, p.AsLeftValue, p.TolerancePlus.Value, p.ToleranceMinus.Value));
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        var result = Result(valid.Select(p => (InTolerance(p.Found, p.Nominal, p.Plus, p.Minus), p.Left is { } l ? InTolerance(l, p.Nominal, p.Plus, p.Minus) : (bool?)null)).ToList());
        var performedOn = body.PerformedOn ?? throw new ValidationException("performedOn", "Enter the date of the calibration.");
        if (performedOn > support.TodayAt(site)) throw new CodedException(UnprocessableStatus, InventoryR4Errors.PerformedOnInFuture, "The calibration date cannot be in the future.");
        if (result != Run5R4Values.ResultFail && body.NextDue is null) throw new CodedException(UnprocessableStatus, InventoryR4Errors.NextDueRequired, "Enter the next due date.");
        // review fix C1: a failed calibration sets no next due (the instrument is out of tolerance and needs recalibration, so it reads overdue)
        if (result == Run5R4Values.ResultFail && body.NextDue is not null)
        {
            const string why = "A failed calibration has no next due date; leave it empty (the instrument shows as overdue until it passes).";
            // the server's decision is shown at the field: the form cannot know the result before the server computes it from the points
            throw new CodedException(UnprocessableStatus, InventoryR4Errors.NextDueNotAllowedOnFail, why,
                new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["nextDue"] = [why] } });
        }
        if (body.NextDue is { } nd && nd <= performedOn) throw new ValidationException("nextDue", "The next due date is after the calibration date.");
        var provider = string.IsNullOrWhiteSpace(body.Provider) ? null : body.Provider.Trim();
        if (provider is { Length: > 200 }) throw new ValidationException("provider", "The provider is at most 200 characters.");
        if (body.PerformedByUserId is null && provider is null) throw new ValidationException("performedByUserId", "Name the person who performed it or the provider.");
        if (body.PerformedByUserId is { } u && !await db.Set<AppUser>().AnyAsync(x => x.Id == u, ct)) throw new ValidationException("performedByUserId", "Choose a person of this organization.");
        var standard = body.StandardUsed?.Trim();
        if (standard is null || standard.Length is < 1 or > 300) throw new ValidationException("standardUsed", "Enter the reference standard used (1 to 300 characters).");
        var certRef = string.IsNullOrWhiteSpace(body.StandardCertificateRef) ? null : body.StandardCertificateRef.Trim();
        if (certRef is { Length: > 120 }) throw new ValidationException("standardCertificateRef", "The certificate reference is at most 120 characters.");
        var note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim();
        if (note is { Length: > 1000 }) throw new ValidationException("note", "The note is at most 1000 characters.");
        // Gate 4 CSE-R5-35: the certificate is a file uploaded for a calibration record (not yet attached, or attached to this record) or attached
        // to this instrument, and not the certificate of another record
        if (body.CertificateFileId is { } file)
        {
            var f = await db.Set<FileObject>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == file, ct);
            var fits = f is not null
                       && ((f.AttachedToType == Run5R4Values.CalibrationRecordKind && (f.AttachedToId == null || f.AttachedToId == self))
                           || (f.AttachedToType == "asset" && f.AttachedToId == asset.Id));
            if (!fits || await db.Set<CalibrationRecord>().AnyAsync(x => x.CertificateFileId == file && x.Id != self, ct))
                throw new ValidationException("certificateFileId", "Upload the certificate for this calibration (a file of another record or subject cannot be used).");
        }
        if (body.CorrectsRecordId is { } c)
        {
            var corrected = await db.Set<CalibrationRecord>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == c, ct);
            if (corrected is null || corrected.AssetId != asset.Id || c == self) throw new ValidationException("correctsRecordId", "Choose a record of this instrument.");
        }

        return new ValidInput(performedOn, body.PerformedByUserId, provider, standard, certRef, body.CertificateFileId, body.NextDue, note, body.CorrectsRecordId, valid, result);
    }

    /// <summary>Run 15 R7 (FDA-32; M281 ck_calibration_record_certificate_dates): the vendor certificate dates as sent; an expiry before the date is 422.</summary>
    private static (DateOnly? Date, DateOnly? Expiry) CertificateDates(CalibrationBody body)
    {
        if (body.CertificateDate is { } d && body.CertificateExpiry is { } e && e < d)
        {
            const string why = "The certificate expiry is before the certificate date.";
            throw new CodedException(UnprocessableStatus, CalibrationR7Codes.CertificateDatesInvalid, why,
                new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["certificateExpiry"] = [why] } });
        }

        return (body.CertificateDate, body.CertificateExpiry);
    }

    private static void Apply(CalibrationRecord r, ValidInput x)
    {
        r.PerformedOn = x.PerformedOn;
        r.PerformedByUserId = x.PerformedBy;
        r.Provider = x.Provider;
        r.StandardUsed = x.StandardUsed;
        r.StandardCertificateRef = x.CertificateRef;
        r.CertificateFileId = x.CertificateFileId;
        r.NextDue = x.NextDue;
        r.Note = x.Note;
        r.CorrectsRecordId ??= x.Corrects;
        r.Result = x.Result;
    }

    private List<CalibrationPoint> NewPoints(CalibrationRecord r, IReadOnlyList<ValidPoint> points, DateTimeOffset now) =>
        points.Select((p, i) => p.Judged is { } j
            // Run 15 R6 (FDA-27; spec Pack D R6 3.4): a mode point stores the runs' exact limits, run ids and verdicts (a client flag is never read);
            // tolerance plus and minus hold the found limit rounded half away to 6 decimals (the display copy for old readers)
            ? new CalibrationPoint
            {
                OrgId = r.OrgId, Id = Ids.New(), RecordId = r.Id, PointNo = i + 1, NominalValue = p.Nominal, Unit = p.Unit, AsFoundValue = p.Found, AsLeftValue = p.Left,
                TolerancePlus = p.Plus, ToleranceMinus = p.Minus, FoundInTolerance = j.FoundIn, LeftInTolerance = j.LeftIn, ToleranceMode = j.Mode, ToleranceInput = j.Input,
                SpanValue = j.Span, FoundLimit = j.FoundLimit, LeftLimit = j.LeftLimit, FoundRunId = j.FoundRunId, LeftRunId = j.LeftRunId,
                CreatedAt = now, CreatedBy = access.ActorId, UpdatedAt = now, UpdatedBy = access.ActorId,
            }
            : new CalibrationPoint
            {
                OrgId = r.OrgId, Id = Ids.New(), RecordId = r.Id, PointNo = i + 1, NominalValue = p.Nominal, Unit = p.Unit, AsFoundValue = p.Found, AsLeftValue = p.Left,
                TolerancePlus = p.Plus, ToleranceMinus = p.Minus, FoundInTolerance = InTolerance(p.Found, p.Nominal, p.Plus, p.Minus),
                LeftInTolerance = p.Left is { } l ? InTolerance(l, p.Nominal, p.Plus, p.Minus) : null,
                CreatedAt = now, CreatedBy = access.ActorId, UpdatedAt = now, UpdatedBy = access.ActorId,
            }).ToList();

    /// <summary>The priority named by rule inventory.calibration followup_priority (a code or label of the work order priority list); else the first priority.</summary>
    private async Task<Guid> FollowUpPriorityAsync(CancellationToken ct)
    {
        var wanted = (await support.TextAsync(InventoryR4Rules.CalibrationSet, InventoryR4Rules.FollowUpPriority, ct))?.Trim().ToLowerInvariant();
        var list = WorkOrderLists.Priority.ToLowerInvariant();
        var values = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                            join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                            where l.NameNormalized == list && v.Active
                            orderby v.SortOrder
                            select new { v.Id, v.Code, v.Label }).ToListAsync(ct);
        if (values.Count == 0) throw new InvalidOperationException("The work order priority list has no active value.");
        // the seeded rule says "high" while the baseline list is emergency, urgent, routine, low: without an exact match the highest priority
        // that is not the emergency one is used (an out-of-tolerance instrument is urgent work, not an emergency; flagged to the Orchestrator)
        return (values.FirstOrDefault(v => wanted is not null && (v.Code.ToLowerInvariant() == wanted || v.Label.ToLowerInvariant() == wanted))
                ?? values.FirstOrDefault(v => v.Code.ToLowerInvariant() != "emergency") ?? values[0]).Id;
    }

    private async Task<Guid> SiteOfAsync(Asset asset, CancellationToken ct) =>
        (await support.SitesOfLocationsAsync([asset.LocationId], ct)).TryGetValue(asset.LocationId, out var s) ? s : throw new NotFoundException("Asset");

    /// <summary>The instrument asset of a new record: 404 outside the caller's inventory sites; 422 not_an_instrument without the flag.</summary>
    private async Task<(Asset Asset, InventoryR4Support.SiteFacts Site)> InstrumentAsync(Guid assetId, CancellationToken ct)
    {
        var asset = await db.Set<Asset>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == assetId, ct) ?? throw new NotFoundException("Asset");
        var siteId = await SiteOfAsync(asset, ct);
        await access.EnsureVisibleAsync(siteId, "Asset", ct);
        if (!asset.MeasuringInstrument) throw new CodedException(UnprocessableStatus, InventoryR4Errors.NotAnInstrument, $"Asset {asset.Tag} is not marked as a measuring instrument.");
        return (asset, (await support.SitesAsync([siteId], ct))[siteId]);
    }

    private async Task<(CalibrationRecord Record, Asset Asset, Guid SiteId)> VisibleAsync(Guid id, bool track, CancellationToken ct)
    {
        var q = track ? db.Set<CalibrationRecord>() : db.Set<CalibrationRecord>().AsNoTracking();
        var r = await q.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        var asset = await db.Set<Asset>().AsNoTracking().FirstAsync(a => a.Id == r.AssetId, ct);
        var site = (await support.SitesOfLocationsAsync([asset.LocationId], ct)).TryGetValue(asset.LocationId, out var s) ? s : throw new NotFoundException(Entity);
        await access.EnsureVisibleAsync(site, Entity, ct);
        return (r, asset, site);
    }

    /// <summary>The record FOR UPDATE (one approval or edit at a time), visible (404).</summary>
    private async Task<(CalibrationRecord Record, Asset Asset, Guid SiteId)> LockedAsync(Guid id, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var r = await db.Set<CalibrationRecord>().FromSqlInterpolated($"SELECT * FROM app.calibration_record WHERE org_id = {org} AND id = {id} FOR UPDATE").FirstOrDefaultAsync(ct)
                ?? throw new NotFoundException(Entity);
        var asset = await db.Set<Asset>().AsNoTracking().FirstAsync(a => a.Id == r.AssetId, ct);
        var site = (await support.SitesOfLocationsAsync([asset.LocationId], ct)).TryGetValue(asset.LocationId, out var s) ? s : throw new NotFoundException(Entity);
        await access.EnsureVisibleAsync(site, Entity, ct);
        return (r, asset, site);
    }

    /// <summary>K229: orders closed on the instrument since the last good (pass or adjusted) approved calibration before this one, up to this calibration's date.</summary>
    private async Task<IReadOnlyList<ImpactedWorkOrder>> ImpactAsync(CalibrationRecord r, CancellationToken ct)
    {
        var since = await db.Set<CalibrationRecord>().AsNoTracking()
            .Where(x => x.AssetId == r.AssetId && x.Id != r.Id && x.State == Run5R4Values.CalibrationApproved && x.Result != Run5R4Values.ResultFail && x.PerformedOn < r.PerformedOn)
            .OrderByDescending(x => x.PerformedOn).Select(x => (DateOnly?)x.PerformedOn).FirstOrDefaultAsync(ct);
        var until = new DateTimeOffset(r.PerformedOn.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var sites = await access.SitesAsync(Areas.WorkOrders, Actions.View, ct);
        var q = from w in db.Set<WorkOrder>().AsNoTracking()
                where w.Status == WorkOrderStatuses.Closed && w.LastClosedAt != null && w.LastClosedAt < until
                      && db.Set<WorkOrderAsset>().Any(a => a.WorkOrderId == w.Id && a.AssetId == r.AssetId)
                select w;
        if (since is { } d)
        {
            var from = new DateTimeOffset(d.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            q = q.Where(w => w.LastClosedAt >= from);
        }

        if (sites is not null) q = q.Where(w => sites.Contains(w.SiteId));
        var listed = await q.OrderByDescending(w => w.LastClosedAt).Take(500).Select(w => new ImpactedWorkOrder(w.Id, w.Number, w.Title, w.LastClosedAt)).ToListAsync(ct);

        // Run 9 R6 (PEN-45-AC3): every order whose reading named this instrument in the window (the reading's occurred instant, any order status)
        var lower = since is { } s0 ? new DateTimeOffset(s0.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : DateTimeOffset.MinValue;
        var byReading = from st in db.Set<WorkOrderStep>().AsNoTracking()
                        join w in db.Set<WorkOrder>().AsNoTracking() on st.WorkOrderId equals w.Id
                        where st.InstrumentAssetId == r.AssetId && st.OccurredAt != null && st.OccurredAt >= lower && st.OccurredAt < until
                        select w;
        if (sites is not null) byReading = byReading.Where(w => sites.Contains(w.SiteId));
        var read = await byReading.Distinct().Take(500).Select(w => new ImpactedWorkOrder(w.Id, w.Number, w.Title, w.LastClosedAt)).ToListAsync(ct);
        return [.. listed.Concat(read.Where(x => listed.All(l => l.Id != x.Id))).OrderByDescending(x => x.ClosedAt ?? DateTimeOffset.MaxValue).Take(500)];
    }

    private async Task<CalibrationView> ViewAsync(CalibrationRecord r, Asset asset, Guid siteId, CancellationToken ct)
    {
        var points = await PointViewsAsync(r.Id, ct); // Run 15 R6 (FDA-27): with the mode, limits, runs and the runs' formula text
        var people = new[] { r.PerformedByUserId, r.ApprovedBy, (Guid?)r.CreatedBy }.Where(x => x is not null).Select(x => x!.Value).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        string? NameOf(Guid? id) => id is { } g ? names.GetValueOrDefault(g) : null;
        var followUpNumber = r.FollowUpWorkOrderId is { } fw && await access.HasForSiteAsync(Areas.WorkOrders, Actions.View, siteId, ct)
            ? await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == fw).Select(w => w.Number).FirstOrDefaultAsync(ct)
            : null;
        var outOfTolerance = points.Any(p => !p.FoundInTolerance);
        var impact = outOfTolerance ? await ImpactAsync(r, ct) : null;
        var allowed = new List<string>();
        if (r.State == Run5R4Values.CalibrationDraft)
        {
            if (r.CreatedBy == access.ActorId && !access.IsSystem) allowed.Add("edit"); // K257: the recorder only
            if (await access.HasForSiteAsync(Areas.Inventory, Actions.Edit, siteId, ct) && !await TookPartAsync(r, access.ActorId, ct)) allowed.Add("approve");
        }

        var status = (await StatusAsync([asset.Id], ct)).GetValueOrDefault(asset.Id, CalibrationStatuses.Never);
        return new CalibrationView(r.Id, r.Number, r.State, asset.Id, asset.Name, asset.Tag, siteId, r.PerformedOn, r.PerformedByUserId, NameOf(r.PerformedByUserId), r.Provider,
            r.StandardUsed, r.StandardCertificateRef, r.CertificateFileId, r.Result, r.NextDue, r.ApprovedAt, r.ApprovedBy, NameOf(r.ApprovedBy), r.CorrectsRecordId,
            r.FollowUpWorkOrderId, followUpNumber, r.Note, r.CreatedAt, r.CreatedBy, NameOf(r.CreatedBy), status, points, impact, impact is null ? null : ImpactLimitation, allowed,
            r.RowVersion)
        {
            Extension = await ExtensionViewAsync(r, ct), CorrectedByRecordIds = await CorrectedByAsync(r.Id, ct), PmCycleId = r.PmCycleId, // Run 15 R6 (FDA-25, FDA-26)
            CertificateDate = r.CertificateDate, CertificateExpiry = r.CertificateExpiry, // Run 15 R7 (FDA-32)
        };
    }

    private static string Fmt(decimal d) => d.ToString("0.######", CultureInfo.InvariantCulture);
}

/// <summary>The calibration list and its cut: <see cref="Total"/> rows exist in scope; <see cref="Truncated"/> when fewer are returned.</summary>
public sealed record CalibrationListPage(IReadOnlyList<CalibrationListRow> Rows, int Total, bool Truncated);

/// <summary>
/// The calibration list order (CO-R6-5, Addendum D24, RS11; pure, testable without the database). Instrument order: rank 0 for overdue or
/// never calibrated (urgent), 1 due soon, 2 current; inside a rank the instrument's CURRENT next due (null first: never calibrated, or a failed
/// latest record), then the asset tag. The headline row of an instrument is its first row (the latest record, or its instrument row); the
/// others are its history, by their own performed date descending. Under the cap the list is grouped (instrument order, headline then its
/// history). Over the cap the kept rows are every headline row first (instrument order), then history rows (instrument order) to fill the cap,
/// so the history of one instrument never crowds out another instrument (AC1, AC2).
/// </summary>
public static class CalibrationListOrder
{
    /// <summary>One instrument: <paramref name="Rows"/> headline first, then its history by own date descending.</summary>
    public sealed record Instrument(string Tag, string Status, DateOnly? NextDue, IReadOnlyList<CalibrationListRow> Rows);

    public static int Rank(string status) => status switch
    {
        CalibrationStatuses.Overdue or CalibrationStatuses.Never => 0,
        CalibrationStatuses.DueSoon => 1,
        _ => 2,
    };

    public static IReadOnlyList<CalibrationListRow> Select(IEnumerable<Instrument> instruments, int cap)
    {
        var ordered = instruments.OrderBy(i => Rank(i.Status)).ThenBy(i => i.NextDue is not null).ThenBy(i => i.NextDue).ThenBy(i => i.Tag, StringComparer.Ordinal).ToList();
        var budget = cap;
        var kept = new int[ordered.Count];
        for (var i = 0; i < ordered.Count && budget > 0; i++)
        {
            if (ordered[i].Rows.Count == 0) continue;
            kept[i] = 1;
            budget--;
        }

        for (var i = 0; i < ordered.Count && budget > 0; i++)
        {
            var more = Math.Min(budget, ordered[i].Rows.Count - kept[i]);
            if (more <= 0) continue;
            kept[i] += more;
            budget -= more;
        }

        var result = new List<CalibrationListRow>();
        if (ordered.Sum(i => i.Rows.Count) <= cap)
        {
            // nothing cut: grouped (instrument order, headline then its history)
            foreach (var i in ordered) result.AddRange(i.Rows);
            return result;
        }

        // cut (AC2): the kept headline rows first in instrument order, then the kept history rows in instrument order
        for (var i = 0; i < ordered.Count; i++) result.AddRange(ordered[i].Rows.Take(Math.Min(1, kept[i])));
        for (var i = 0; i < ordered.Count; i++) result.AddRange(ordered[i].Rows.Skip(1).Take(kept[i] - 1));
        return result;
    }
}

/// <summary>
/// The calibration status of instruments (IInstrumentCalibration, read by the asset detail): from the latest approved record of each
/// instrument and rule inventory.calibration warn_days, by the instrument site's calendar day. Read-only; depends on no other module.
/// </summary>
public sealed class InstrumentCalibrationStatus(AppDbContext db, InventoryR4Support support, IClock clock) : IInstrumentCalibration
{
    public async Task<IReadOnlyDictionary<Guid, string>> StatusAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken ct = default)
    {
        if (assetIds.Count == 0) return new Dictionary<Guid, string>();
        var instruments = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id) && a.MeasuringInstrument).Select(a => new { a.Id, a.LocationId }).ToListAsync(ct);
        if (instruments.Count == 0) return new Dictionary<Guid, string>();
        var ids = instruments.Select(i => i.Id).ToList();
        // Run 15 R6 (FDA-25; RC6): the next due is read from the latest approved record of kind calibration (an accuracy check never replaces a
        // calibration's due date); the instrument shows failed when the latest approved record of EITHER kind failed
        var approved = (await db.Set<CalibrationRecord>().AsNoTracking().Where(r => ids.Contains(r.AssetId) && r.State == Run5R4Values.CalibrationApproved)
                .Select(r => new { r.AssetId, r.PerformedOn, r.ApprovedAt, r.NextDue, r.Result, r.RecordKind }).ToListAsync(ct))
            .GroupBy(r => r.AssetId).ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.PerformedOn).ThenByDescending(r => r.ApprovedAt).ToList());
        var latest = approved.ToDictionary(kv => kv.Key, kv =>
        {
            var cal = kv.Value.FirstOrDefault(r => r.RecordKind == Run15R6Values.KindCalibration) ?? kv.Value[0];
            var failed = kv.Value.GroupBy(r => r.RecordKind).Any(g => g.First().Result == Run5R4Values.ResultFail);
            return new { cal.NextDue, Result = failed ? Run5R4Values.ResultFail : cal.Result };
        });
        var siteOf = await support.SitesOfLocationsAsync(instruments.Select(i => i.LocationId).Distinct().ToList(), ct);
        var facts = await support.SitesAsync(siteOf.Values.Distinct().ToList(), ct);
        var warn = (int)await support.NumberAsync(InventoryR4Rules.CalibrationSet, InventoryR4Rules.WarnDays, ct);
        var result = new Dictionary<Guid, string>();
        foreach (var i in instruments)
        {
            var today = siteOf.TryGetValue(i.LocationId, out var s) && facts.TryGetValue(s, out var f) ? support.TodayAt(f) : DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
            result[i.Id] = latest.TryGetValue(i.Id, out var r) ? CalibrationService.Status(true, r.NextDue, today, warn, r.Result == Run5R4Values.ResultFail) : CalibrationService.Status(false, null, today, warn);
        }

        return result;
    }

    /// <summary>
    /// Run 15 R6 (FDA-28; spec Pack D R6 4.10): the return gate's facts: the instrument flag, the profile's return rule at its site, the latest
    /// approved record of either kind, the latest passing (pass or adjusted) approval and the open out-of-service episode with its machine reason.
    /// </summary>
    public async Task<ReturnCalibrationFacts> ReturnFactsAsync(Guid assetId, CancellationToken ct = default)
    {
        var asset = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => new { a.Id, a.MeasuringInstrument, a.LocationId, a.Status }).SingleOrDefaultAsync(ct);
        if (asset is not { MeasuringInstrument: true }) return new ReturnCalibrationFacts(assetId, false, false, null, null, null, null);
        var siteId = await R5Reads.SiteOfLocationAsync(db, asset.LocationId, ct);
        var profile = siteId is { } s ? await CalibrationProfileReads.ForSiteAsync(db, s, ct, clock.UtcNow) : null;
        if (profile is not { ReturnRequiresPass: true }) return new ReturnCalibrationFacts(assetId, true, false, null, null, null, null);
        var records = await db.Set<CalibrationRecord>().AsNoTracking().Where(r => r.AssetId == assetId && r.State == Run5R4Values.CalibrationApproved)
            .Select(r => new { r.Id, r.Number, r.RecordKind, r.Result, r.PerformedOn, r.ApprovedAt, r.Provider, r.CertificateFileId }).ToListAsync(ct);
        var last = records.OrderByDescending(r => r.PerformedOn).ThenByDescending(r => r.ApprovedAt).FirstOrDefault();
        var passing = records.Where(r => r.Result != Run5R4Values.ResultFail).Max(r => r.ApprovedAt);
        DateTimeOffset? start = null;
        string? reasonKey = null;
        if (asset.Status is "out_of_service" or "retired")
        {
            var events = await db.Set<AssetStatusEvent>().AsNoTracking().Where(e => e.AssetId == assetId)
                .OrderByDescending(e => e.EffectiveAt).ThenByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
                .Select(e => new { e.ToStatus, e.FromStatus, e.EffectiveAt, e.ReasonKey }).ToListAsync(ct);
            // Run 16 R4 (FX16-21): a retire that came out of an open episode keeps that episode for the reactivate path (the same rules see it):
            // skip the retire event when it left out_of_service, then take the run of out-of-service events before it
            if (asset.Status == "retired")
                events = events.Count > 0 && events[0].ToStatus == "retired" && events[0].FromStatus == "out_of_service" ? events.Skip(1).ToList() : [];
            var opening = events.TakeWhile(e => e.ToStatus == "out_of_service").LastOrDefault();
            start = opening?.EffectiveAt;
            reasonKey = opening?.ReasonKey;
        }

        return new ReturnCalibrationFacts(assetId, true, true,
            last is null ? null : new ApprovedCalibrationFact(last.Id, last.Number, last.RecordKind, last.Result, last.PerformedOn, last.ApprovedAt, last.Provider, last.CertificateFileId, null),
            passing, start, reasonKey);
    }
}
