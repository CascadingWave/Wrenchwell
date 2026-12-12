using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using IS = Wrenchwell.Modules.Scheduling.Contracts.InspectionStates;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// The regulatory inspection tracker and the pre-use checks (Run 4 R5; WOM-50, PMS-22 AC5/AC6, PMS-23; Functional Spec Inspections v1 sections
/// 4, 5.1, 6.2, 7.1-7.4, 8, 9, 13, 14; forks K79-K81, K83, K86, K88, K89). Area scheduling, site-scoped: an instance is visible to a holder of
/// scheduling.view at its site (404 otherwise, and for another organization); recording a result and filing an addendum need scheduling.edit,
/// a correction scheduling.approve by a person who did not record the result (403 ins_separation_of_duties), the schedule dialog
/// scheduling.move, an existing certificate scheduling.create, the export scheduling.export. The pre-use check view and submission need
/// checklists.execute at the asset's site (K81, least privilege: the Operator gets nothing else new). The state table of spec 5.1 is the
/// service's (409 ins_invalid_transition) and the database's (tg_a_inspection_instance_state, tg_inspection_sealed_freeze). Every
/// transition writes its scheduling.inspection.* audit event in the request's transaction; addenda are recorded under .performed with
/// "action" (no invented name). Nobody can cancel an instance (no route). Overdue, Expiring and Expired are derived, never states.
/// R5c: a pass leaves the instance Passed and a DIFFERENT person holding scheduling.approve seals it (K97, SealAsync); every pre-use
/// submission also creates its inspection instance, Sealed or Failed, in the submission's transaction (K98).
/// </summary>
public sealed class InspectionService(
    AppDbContext db, IAuditWriter audit, IActorContext actor, IAccessEvaluator access, RuleLookup rules, IClock clock, INumberingService numbering,
    IInspectionOrderPort orders, INotifier notifier, ILogger<InspectionService> log, ValidityDeriver validity,
    Wrenchwell.Modules.Assets.Contracts.IOutOfServiceService outOfService,
    IEnumerable<IWorkOrderFailureObserver> failureObservers) : IInspectionService // Run 15 R7 (FDA-35, spec 4.5 (c)): an inspection failed, savepointed
{
    private const string OutOfServiceOnFail = "out_of_service"; // ChecklistOnFail.OutOfService (Work.Contracts, M124)
    private const string Entity = "Inspection";
    private const string WorkOrderFileType = "work_order"; // WorkOrderFiles.AttachedToType (the I4 route POST /work-orders/{id}/attachments)

    /// <summary>
    /// Run 17 R4 (S17-12): the file of a result or an addendum must be attached to the inspection's own work order (the I4 route); an entered
    /// existing certificate has no work order, so only a file attached to nothing passes there. A held file (scan pending or infected) never
    /// passes. Null when the file is acceptable; else the field message.
    /// </summary>
    private async Task<string?> FileProblemAsync(Guid file, Guid? workOrderId, CancellationToken ct)
    {
        var f = await db.Set<FileObject>().AsNoTracking().Where(o => o.Id == file)
            .Select(o => new { o.AttachedToType, o.AttachedToId, o.ScanStatus, o.CreatedBy }).SingleOrDefaultAsync(ct);
        if (f is null) return "Upload the certificate first.";
        // Run 17 Gate 4 (G4-3): without a work order only the caller's OWN unattached upload passes (as the DVIR photo rule S17-16), so an
        // entered certificate never points at a file another person uploaded
        var attachedHere = workOrderId is { } wo ? f.AttachedToType == WorkOrderFileType && f.AttachedToId == wo : f.AttachedToType is null && f.CreatedBy == actor.ActorId;
        if (!attachedHere) return workOrderId is null ? "Use a file uploaded for this certificate." : "Use a file attached to this inspection's work order.";
        return Wrenchwell.Modules.Files.Contracts.FileScan.IsHeld(f.ScanStatus) ? "This file is waiting for its safety check or failed it: upload another." : null;
    }
    private const string CheckEntity = "Pre-use check";
    private const string ExportEntity = "inspection_export";
    private const string DefectNotice = "inspection_defect";
    private const int NameMax = 200;
    private const int TextMax = 2000;
    private const int ReasonMax = 1000;
    private const int NumberMax = 100;
    private const int DeviceMax = 100;
    private const int LateReasonMax = 500; // ck_inspection_preuse_check_late_reason (M209)
    private static readonly TimeSpan OccurredFutureTolerance = TimeSpan.FromMinutes(2); // the clock-skew tolerance of every occurredAt (WorkOrderService)
    private const string ManualTrigger = "manual"; // pm_cycle.trigger_kind of a retest cycle (K79, M051)
    private const int AuthorityMax = 500;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The windows of the scr-ins-tracker-list count tiles (contract InspectionTiles Due30/60/90 and Expiring30/60/90): screen windows, not rule data.</summary>
    private static readonly int[] TileWindows = [30, 60, 90];

    private static readonly string[] CorrectableKeys =
    [
        "performedLocalDate", "performedByKind", "inspectorName", "inspectorCompany", "inspectorQualificationRef", "certificateNumber", "certificateExpiryLocalDate", "note",
    ];

    private Guid Me => actor.ActorId == Guid.Empty ? SystemActor.Id : actor.ActorId;

    // ================================================================================================ lists (7.1)

    public async Task<InspectionList> ListAsync(string? tab, string? state, string? authority, string? tier, Guid? assetId, int? dueWithin, int? expiringWithin,
        CancellationToken ct = default)
    {
        var (scoped, ctx) = await ScopedAsync(tab, ct);
        var tiles = Tiles(scoped, ctx);
        var rows = Filter(scoped, ctx, state, authority, tier, assetId, dueWithin, expiringWithin);
        // Run 14 R5 (REF-50-AC1): each row names the PM instance of its cycle (pmInstanceId), so a panel finds the tracker row of an instance
        var cycleIds = rows.Where(x => x.PmCycleId is not null).Select(x => x.PmCycleId!.Value).Distinct().ToList();
        var instanceOf = cycleIds.Count == 0 ? new Dictionary<Guid, Guid>() : await db.Set<PmCycle>().AsNoTracking().Where(c => cycleIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.InstanceId, ct);
        return new InspectionList([.. rows.Select(x => Item(x, ctx) with { PmInstanceId = x.PmCycleId is { } cid ? instanceOf.GetValueOrDefault(cid) : null })], tiles);
    }

    /// <summary>The export (7.1, K79): the list's rows through the server writer (CsvText neutralises formula-looking cells), audited with the filter and the row count.</summary>
    public async Task<PmCsvFile> ExportAsync(string? tab, string? state, string? authority, string? tier, Guid? assetId, int? dueWithin, int? expiringWithin, CancellationToken ct = default)
    {
        var (scoped, ctx) = await ScopedAsync(tab, ct, exporting: true); // F10 (S3): only rows at the caller's scheduling.export sites
        var rows = Filter(scoped, ctx, state, authority, tier, assetId, dueWithin, expiringWithin).Select(x => Item(x, ctx)).ToList();
        string[] columns =
        [
            "number", "requirement", "authority", "asset", "location", "tier", "state", "due", "latest_allowed", "performed", "result", "certificate_expiry",
            "valid_through_derived", "overdue", "expiring", "expired", "source", "site_time_zone",
        ];
        // Run 6 R3a (CO-R6-6, K313): the cap (rule exports max_rows) before the first byte; the list's derived states are computed in memory,
        // so the count is the filtered list's; the event is committed before streaming and the cells are written row by row
        await ExportPlan.EnsureCapAsync(rules, ExportPlan.ExportsRuleSet, rows.Count, ct);
        var data = rows.Select(r => (IReadOnlyList<object?>)
        [
            r.Number, r.RequirementName, r.Authority, r.AssetLabel, r.LocationName, r.Tier, r.State, Day(r.DueLocalDate), Day(r.HardMaxLocalDate), Day(r.PerformedLocalDate),
            r.Result, Day(r.CertificateExpiryLocalDate), Day(r.ValidThroughLocalDate), Yes(r.Overdue), Yes(r.Expiring), Yes(r.Expired), r.Source, r.SiteTzId,
        ]);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.ExportCreated, ExportEntity, Ids.New(), null,
            new
            {
                filter = new { tab = tab ?? "tracker", state, authority, tier, asset_id = assetId, due_within = dueWithin, expiring_within = expiringWithin },
                row_count = rows.Count, format = "csv", columns = columns.Length, subject = "inspections",
            }), ct);
        log.LogInformation("Inspection export of {Rows} rows", rows.Count);
        return new PmCsvFile(await ExportPlan.StreamAsync(db, $"inspections-{clock.UtcNow:yyyyMMdd-HHmmss}.csv", columns, CsvStream.FromList(data), ct, rules: rules), rows.Count);
    }

    private sealed record ListContext(Dictionary<Guid, PmSchedule> Pms, Dictionary<Guid, string> Assets, Dictionary<Guid, string> Locations, int Grace, int ExpiringDays);

    /// <remarks>Review fix round 1 F10 (S3, RS): <paramref name="exporting"/> narrows the view sites to the caller's scheduling.export sites (intersection).</remarks>
    private async Task<(List<InspectionInstance> Rows, ListContext Ctx)> ScopedAsync(string? tab, CancellationToken ct, bool exporting = false)
    {
        var sites = await SitesAsync(Areas.Scheduling, Actions.View, ct);
        if (exporting && await SitesAsync(Areas.Scheduling, Actions.Export, ct) is { } export) sites = sites is null ? export : sites.Intersect(export);
        var q = db.Set<InspectionInstance>().AsNoTracking();
        if (sites is { AllSites: false })
        {
            var siteIds = sites.SiteIds.ToList();
            q = q.Where(x => siteIds.Contains(x.SiteId));
        }
        var t = (tab ?? "tracker").Trim().ToLowerInvariant();
        q = t == InspectionTiers.Preuse ? q.Where(x => x.Tier == InspectionTiers.Preuse) : q.Where(x => x.Tier == InspectionTiers.Periodic);
        var rows = await q.OrderBy(x => x.Number).ToListAsync(ct);
        return (rows, await ContextAsync(rows, ct));
    }

    private async Task<ListContext> ContextAsync(IReadOnlyList<InspectionInstance> rows, CancellationToken ct)
    {
        var pmIds = rows.Where(x => x.PmScheduleId != null).Select(x => x.PmScheduleId!.Value).Distinct().ToList();
        var pms = await db.Set<PmSchedule>().AsNoTracking().Where(p => pmIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var assetIds = rows.Where(x => x.AssetId != null).Select(x => x.AssetId!.Value).Distinct().ToList();
        var assets = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => $"{a.Tag} {a.Name}", ct);
        var locationIds = rows.Where(x => x.LocationId != null).Select(x => x.LocationId!.Value).Distinct().ToList();
        var locations = await db.Set<LocationNode>().AsNoTracking().Where(n => locationIds.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var engine = await PmEngineRules.LoadAsync(rules, db, clock, log, ct);
        var r = await InspectionRules.LoadAsync(rules, ct);
        return new ListContext(pms, assets, locations, engine.GraceRegulated, r.ExpiryWarnDays.DefaultIfEmpty().Max());
    }

    private DateOnly Today(InspectionInstance x) => SiteDateMath.Today(clock, x.SiteTzId);

    private bool Overdue(InspectionInstance x, int grace)
    {
        if (!InspectionValues.Open.Contains(x.State)) return false;
        var today = Today(x);
        return (x.DueLocalDate is { } due && today > due.AddDays(grace)) || (x.HardMaxLocalDate is { } max && today > max);
    }

    private bool Expired(InspectionInstance x) =>
        x.ExpiredAt is not null || (InspectionValues.Certified.Contains(x.State) && x.CertificateExpiryLocalDate is { } e && e < Today(x));

    private bool Expiring(InspectionInstance x, int days) =>
        InspectionValues.Certified.Contains(x.State) && !Expired(x) && x.CertificateExpiryLocalDate is { } e && e <= Today(x).AddDays(days);

    private InspectionTiles Tiles(IReadOnlyList<InspectionInstance> rows, ListContext ctx)
    {
        int Due(int days) => rows.Count(x => InspectionValues.Open.Contains(x.State) && x.DueLocalDate is { } d && d <= Today(x).AddDays(days));
        int Exp(int days) => rows.Count(x => InspectionValues.Certified.Contains(x.State) && x.CertificateExpiryLocalDate is { } e && e >= Today(x) && e <= Today(x).AddDays(days));
        const string formula = "Due in N days = open items (Due, Scheduled, Performed) whose due date is on or before the site-local today plus N days (overdue items included). " +
                               "Expiring in N days = passed or sealed certificates whose expiry date is between the site-local today and today plus N days.";
        return new InspectionTiles(Due(TileWindows[0]), Due(TileWindows[1]), Due(TileWindows[2]), Exp(TileWindows[0]), Exp(TileWindows[1]), Exp(TileWindows[2]), formula);
    }

    private List<InspectionInstance> Filter(IEnumerable<InspectionInstance> rows, ListContext ctx, string? state, string? authority, string? tier, Guid? assetId, int? dueWithin,
        int? expiringWithin)
    {
        var q = rows;
        if (!string.IsNullOrWhiteSpace(state)) q = q.Where(x => x.State == state.Trim());
        if (!string.IsNullOrWhiteSpace(authority)) q = q.Where(x => x.Authority is { } a && a.Contains(authority.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(tier)) q = q.Where(x => x.Tier == tier.Trim());
        if (assetId is { } asset) q = q.Where(x => x.AssetId == asset);
        if (dueWithin is { } dw) q = q.Where(x => InspectionValues.Open.Contains(x.State) && x.DueLocalDate is { } d && d <= Today(x).AddDays(dw));
        if (expiringWithin is { } ew) q = q.Where(x => InspectionValues.Certified.Contains(x.State) && x.CertificateExpiryLocalDate is { } e && e <= Today(x).AddDays(ew));
        // 7.3: past the hard maximum stays at the top; then by due date
        return [.. q.OrderByDescending(x => Overdue(x, ctx.Grace) && x.HardMaxLocalDate is { } m && Today(x) > m).ThenBy(x => x.DueLocalDate ?? x.CertificateExpiryLocalDate)
            .ThenBy(x => x.Number, StringComparer.Ordinal)];
    }

    private InspectionListItem Item(InspectionInstance x, ListContext ctx)
    {
        var pm = x.PmScheduleId is { } pid ? ctx.Pms.GetValueOrDefault(pid) : null;
        return new InspectionListItem(x.Id, x.Number, x.Tier, x.State, x.PmScheduleId, pm?.Number, x.RequirementName, x.Authority, x.AssetId,
            x.AssetId is { } a ? ctx.Assets.GetValueOrDefault(a) : null, x.LocationId, x.LocationId is { } l ? ctx.Locations.GetValueOrDefault(l) : null, x.SiteId, x.SiteTzId,
            x.DueLocalDate, x.HardMaxLocalDate, x.PerformedLocalDate, x.Result, x.CertificateExpiryLocalDate, x.ValidThroughLocalDate, Overdue(x, ctx.Grace),
            Expiring(x, ctx.ExpiringDays), Expired(x), x.Source);
    }

    // ================================================================================================ detail

    public async Task<InspectionView> GetAsync(Guid id, CancellationToken ct = default) => await ViewAsync(await VisibleAsync(id, ct), ct);

    private async Task<InspectionView> ViewAsync(InspectionInstance x, CancellationToken ct)
    {
        var ctx = await ContextAsync([x], ct);
        var pm = x.PmScheduleId is { } pid ? ctx.Pms.GetValueOrDefault(pid) : null;
        var orderIds = new[] { x.WorkOrderId, x.FollowUpWorkOrderId }.Where(o => o is not null).Select(o => o!.Value).ToList();
        var numbers = await db.Set<WorkOrder>().AsNoTracking().Where(w => orderIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Number, ct);
        var addenda = await db.Set<InspectionAddendum>().AsNoTracking().Where(a => a.InstanceId == x.Id).OrderBy(a => a.RecordedAt).ThenBy(a => a.Id).ToListAsync(ct);
        var fileIds = addenda.Where(a => a.FileId != null).Select(a => a.FileId!.Value).Concat(x.CertificateFileId is { } cf ? [cf] : []).Distinct().ToList();
        var files = await db.Set<FileObject>().AsNoTracking().Where(f => fileIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.OriginalName, ct);
        var userIds = addenda.Select(a => a.ActorId).Concat(x.ResultRecordedBy is { } rb ? [rb] : []).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var retest = await db.Set<InspectionInstance>().AsNoTracking().Where(r => r.RetestOfInstanceId == x.Id).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
        var sent = await db.Set<ReminderLog>().AsNoTracking().CountAsync(r => r.ItemType == InspectionValues.EntityType && r.ItemId == x.Id && r.State == "sent", ct);
        return new InspectionView(x.Id, x.Number, x.Tier, x.State, x.Source, x.PmScheduleId, pm?.Number, x.RequirementName, x.RequirementVersion, x.Authority, x.RequirementText,
            x.Citation, pm?.CertificateRequired ?? false, x.AssetId, x.AssetId is { } a ? ctx.Assets.GetValueOrDefault(a) : null, x.LocationId,
            x.LocationId is { } l ? ctx.Locations.GetValueOrDefault(l) : null, x.SiteId, x.SiteTzId, x.PmCycleId, x.WorkOrderId,
            x.WorkOrderId is { } wo ? numbers.GetValueOrDefault(wo) : null, x.DueLocalDate, x.HardMaxLocalDate, x.ScheduledStart, x.ScheduledEnd, x.PerformedLocalDate, x.PerformedAt,
            x.PerformedByKind, x.InspectorUserId, x.InspectorName, x.InspectorCompany, x.InspectorQualificationRef, x.Result, x.CertificateNumber, x.CertificateFileId,
            x.CertificateFileId is { } cfid ? files.GetValueOrDefault(cfid) : null, x.CertificateExpiryLocalDate, x.ValidThroughLocalDate, x.NextDueLocalDate,
            x.CertificateExpiryLocalDate is { } exp && x.NextDueLocalDate is { } next && exp < next, x.SealedAt, x.SealedBy, x.FindingLevel, x.FailFinding, x.FollowUpWorkOrderId,
            x.FollowUpWorkOrderId is { } fu ? numbers.GetValueOrDefault(fu) : null, retest, x.OutOfServiceRequested, Overdue(x, ctx.Grace), Expired(x), x.ExpiredAt, sent,
            [.. addenda.Select(ad => new InspectionAddendumView(ad.Id, ad.Kind, ad.EffectiveLocalDate, ad.Reason, ad.FileId, ad.FileId is { } f ? files.GetValueOrDefault(f) : null,
                ad.ActorId, names.GetValueOrDefault(ad.ActorId), ad.RecordedAt, Obj(ad.Before), Obj(ad.After)))],
            await AllowedAsync(x, ct), x.RowVersion, x.ResultRecordedBy, x.ResultRecordedBy is { } rec ? names.GetValueOrDefault(rec) : null);
    }

    /// <summary>K88: the actions the CALLER may take now (the server decision the screen shows).</summary>
    private async Task<IReadOnlyList<string>> AllowedAsync(InspectionInstance x, CancellationToken ct)
    {
        var result = new List<string>();
        var edit = await HasAsync(Areas.Scheduling, Actions.Edit, x.SiteId, ct);
        if (edit && InspectionValues.Open.Contains(x.State)) result.Add(InspectionActions.RecordResult);
        if (edit) result.Add(InspectionActions.Addendum);
        if (x.Result is not null && x.ResultRecordedBy != Me && await HasAsync(Areas.Scheduling, Actions.Approve, x.SiteId, ct)) result.Add(InspectionActions.Correction);
        if (x.State is IS.Due or IS.Scheduled && await HasAsync(Areas.Scheduling, Actions.Move, x.SiteId, ct)) result.Add(InspectionActions.Schedule);
        // K97: the seal of a Passed instance by a different person holding scheduling.approve at its site
        if (x.State == IS.Passed && x.ResultRecordedBy != Me && await HasAsync(Areas.Scheduling, Actions.Approve, x.SiteId, ct)) result.Add(InspectionActions.Seal);
        return result;
    }

    // ================================================================================================ IS4 + IS5/IS6 or IS7 (one submit)

    public async Task<InspectionView> RecordResultAsync(Guid id, RecordInspectionResult request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var x = await VisibleAsync(id, ct, track: true);
        if (!await HasAsync(Areas.Scheduling, Actions.Edit, x.SiteId, ct)) throw new ForbiddenException("You cannot record inspection results at this site.");
        var result = Clean(request.Result);
        if (x.State is IS.Sealed or IS.Failed or IS.Passed)
        {
            // E15 / E16: the same result again answers the recorded instance; anything else is refused (Sealed and Failed are final)
            if (result is not null && result == x.Result) return await ViewAsync(x, ct);
            throw Invalid(x);
        }

        if (request.RowVersion is { } rv && rv != x.RowVersion) throw new ConcurrencyException(await ViewAsync(x, ct));
        var pm = x.PmScheduleId is { } pid ? await db.Set<PmSchedule>().AsNoTracking().SingleAsync(p => p.Id == pid, ct) : null;
        var today = Today(x);
        var e = new Dictionary<string, string[]>();
        if (result is not (InspectionValues.ResultPass or InspectionValues.ResultFail)) e["result"] = ["Choose Pass or Fail."];
        if (request.PerformedLocalDate is not { } performed) e["performedLocalDate"] = ["Enter the date it was performed."];
        else if (performed > today) e["performedLocalDate"] = ["The performed date cannot be in the future."];
        var kind = Clean(request.PerformedByKind) ?? InspectionValues.PerformedInternal;
        if (kind is not (InspectionValues.PerformedInternal or InspectionValues.PerformedContractor)) e["performedByKind"] = ["Choose an internal inspector or a contractor."];
        var name = Clean(request.InspectorName);
        var company = Clean(request.InspectorCompany);
        var qualification = Clean(request.InspectorQualificationRef);
        if (request.InspectorUserId is null && name is null) e["inspectorName"] = ["Name the inspector (a person of this organization or a contractor)."];
        if (request.InspectorUserId is { } uid && !await db.Set<AppUser>().AnyAsync(u => u.Id == uid && u.Status == "active" && u.Id != SystemActor.Id, ct))
        {
            e["inspectorUserId"] = ["Choose an active person of this organization."];
        }

        if (kind == InspectionValues.PerformedContractor && company is null) e["inspectorCompany"] = ["A contractor inspector names the company."];
        Bound(e, "inspectorName", name, NameMax);
        Bound(e, "inspectorCompany", company, NameMax);
        Bound(e, "inspectorQualificationRef", qualification, NameMax);
        var certificate = Clean(request.CertificateNumber);
        Bound(e, "certificateNumber", certificate, NumberMax);
        var note = Clean(request.Note);
        Bound(e, "note", note, TextMax);
        var level = Clean(request.FindingLevel);
        var finding = Clean(request.FindingNote);
        if (result == InspectionValues.ResultFail)
        {
            if (level is not (InspectionValues.FindingMinor or InspectionValues.FindingMajor)) e["findingLevel"] = ["Choose the finding level: minor or major."];
            if (finding is null) e["findingNote"] = ["Describe the finding."];
            Bound(e, "findingNote", finding, TextMax);
        }

        if (result == InspectionValues.ResultPass && pm?.CertificateRequired == true)
        {
            // IS5: the requirement says a certificate is issued
            if (certificate is null) e["certificateNumber"] = ["This requirement issues a certificate: enter its number."];
            if (request.CertificateExpiryLocalDate is null) e["certificateExpiryLocalDate"] = ["This requirement issues a certificate: enter its expiry date."];
        }

        if (request.CertificateFileId is { } file && await FileProblemAsync(file, x.WorkOrderId, ct) is { } fileProblem) e["certificateFileId"] = [fileProblem]; // Run 17 R4 (S17-12)
        // IS4: the linked order is Completed, or the planner records the result with a reason
        var reason = Clean(request.Reason);
        Bound(e, "reason", reason, ReasonMax);
        if (x.WorkOrderId is { } orderId && reason is null
            && !await db.Set<WorkOrder>().AnyAsync(w => w.Id == orderId && (w.Status == "completed" || w.Status == "closed"), ct))
        {
            e["reason"] = ["The work order is not completed yet: say why the result is recorded now."];
        }

        if (e.Count > 0) throw new ValidationException(e);

        var now = clock.UtcNow;
        var day = request.PerformedLocalDate!.Value;
        var performedAt = day == today ? now : SiteDateMath.ResolveLocalTime(day, TimeOnly.FromTimeSpan(TimeSpan.FromHours(12)), x.SiteTzId);
        // the side effects save first (the follow-up order of a fail); the instance is then written in ONE update to its new state. K97: a pass
        // leaves the instance Passed; the PM completion, valid through and next due are the seal's (a different person, SealAsync)
        Guid? followUp = null;
        if (result == InspectionValues.ResultFail) followUp = await FollowUpAsync(x, pm, level, finding, ct); // IS7: ONE follow-up order (the instance is final afterwards)
        x.PerformedLocalDate = day;
        x.PerformedAt = performedAt;
        x.PerformedByKind = kind;
        x.InspectorUserId = request.InspectorUserId;
        x.InspectorName = name;
        x.InspectorCompany = company;
        x.InspectorQualificationRef = qualification;
        x.Result = result;
        x.ResultRecordedBy = Me;
        x.ResultRecordedAt = now;
        x.ResultReason = reason;
        x.Note = note;
        x.OutOfServiceRequested = request.OutOfServiceRequested ?? false;
        x.ClientTime = null;
        var from = x.State;
        Guid? retest = null;
        if (result == InspectionValues.ResultPass)
        {
            x.CertificateNumber = certificate;
            x.CertificateExpiryLocalDate = request.CertificateExpiryLocalDate;
            x.CertificateFileId = request.CertificateFileId;
            x.State = IS.Passed; // K97: sealed by a different person holding scheduling.approve (SealAsync)
        }
        else
        {
            x.FindingLevel = level;
            x.FailFinding = finding;
            x.FollowUpWorkOrderId = followUp;
            x.State = IS.Failed;
        }

        await db.SaveChangesAsync(ct);
        if (result == InspectionValues.ResultFail && pm is not null) retest = (await RetestAsync(x, pm, ct)).Id;

        var performedPayload = new
        {
            number = x.Number, action = "result", from, performed_local_date = x.PerformedLocalDate, performed_by_kind = x.PerformedByKind, inspector_user_id = x.InspectorUserId,
            inspector_company = x.InspectorCompany, qualification_ref = x.InspectorQualificationRef, reason_given = reason is not null, asset_id = x.AssetId,
        };
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.InspectionPerformed, InspectionValues.EntityType, x.Id, new { state = from }, performedPayload, reason, SiteId: x.SiteId), ct);
        if (result == InspectionValues.ResultPass)
        {
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.InspectionPassed, InspectionValues.EntityType, x.Id, new { state = IS.Performed },
                new
                {
                    number = x.Number, result = x.Result, certificate_number = x.CertificateNumber, certificate_expiry = x.CertificateExpiryLocalDate,
                    certificate_file_id = x.CertificateFileId, asset_id = x.AssetId, state = x.State, recorded_by = x.ResultRecordedBy,
                }, null, SiteId: x.SiteId), ct);
        }
        else
        {
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.InspectionFailed, InspectionValues.EntityType, x.Id, new { state = IS.Performed },
                new
                {
                    number = x.Number, result = x.Result, finding_level = x.FindingLevel, fail_finding = x.FailFinding, follow_up_work_order_id = followUp,
                    retest_instance_id = retest, out_of_service_requested = x.OutOfServiceRequested, asset_id = x.AssetId, pm_schedule_id = x.PmScheduleId,
                }, null, SiteId: x.SiteId), ct);
            if (x.AssetId is { } failedAsset) await InspectionFailedObserversAsync(failedAsset, x.SiteId, x.Id, x.Number, ct);
        }

        log.LogInformation("Inspection {InspectionId} recorded {Result}", x.Id, result);
        return await ViewAsync(x, ct);
    }

    // ================================================================================================ IS6 seal (K97, two-person)

    /// <summary>
    /// K97 (WOM-50 AC2): a DIFFERENT person holding scheduling.approve at the instance's site seals a Passed instance (the recorder answers 403
    /// ins_separation_of_duties; anything not Passed 409 ins_invalid_transition). The seal does what IS6 did at the pass before K97: the PM
    /// instance advances through the existing completion rule (as of the performed instant), valid through (derived) = the earlier of the
    /// certificate expiry and the performed date plus the hard maximum, next due = the PM instance's advanced next due, the content freezes
    /// (tg_inspection_sealed_freeze), and the reminders follow from the state (a Sealed instance is reminded for its certificate expiry only).
    /// Audited scheduling.inspection.sealed in the request's transaction.
    /// </summary>
    public async Task<InspectionView> SealAsync(Guid id, SealInspection request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var x = await VisibleAsync(id, ct, track: true);
        if (!await HasAsync(Areas.Scheduling, Actions.Approve, x.SiteId, ct)) throw new ForbiddenException("Sealing an inspection needs scheduling.approve at this site.");
        // Run 13 R3 (FL15, FLT-35 AC4, FLT-37 AC4): a PM completed by a signed record (completion_sources) is advanced by that signature, never by the seal
        if (x.PmScheduleId is { } sourced && await db.Set<PmSchedule>().AsNoTracking().AnyAsync(p => p.Id == sourced && p.CompletionSources != null, ct))
            throw new CodedException(409, SchedulingR3Codes.PmCompletionByRecord, "This inspection is completed by its signed record, not by a seal.");
        if (x.State != IS.Passed) throw Invalid(x);
        if (x.ResultRecordedBy == Me) throw new CodedException(403, InspectionCodes.SeparationOfDuties, "A different person must seal this record: you recorded the result.");
        if (request.RowVersion is { } rv && rv != x.RowVersion) throw new ConcurrencyException(await ViewAsync(x, ct));
        var pm = x.PmScheduleId is { } pid ? await db.Set<PmSchedule>().AsNoTracking().SingleAsync(p => p.Id == pid, ct) : null;
        var now = clock.UtcNow;
        var nextDue = await AdvancePmAsync(x, pm, x.PerformedAt ?? now, ct); // K79: through the existing PM completion rule
        DateOnly? byMax = x.PerformedLocalDate is { } day && pm?.HardMaxValue is { } hv && pm.HardMaxUnit is { } hu ? PmCalendar.AddInterval(day, hv, hu) : null;
        x.ValidThroughLocalDate = (x.CertificateExpiryLocalDate, byMax) switch
        {
            ({ } c, { } m) => c < m ? c : m,
            ({ } c, null) => c,
            (null, { } m) => m,
            _ => null,
        };
        x.NextDueLocalDate = nextDue;
        x.State = IS.Sealed;
        x.SealedAt = now;
        x.SealedBy = Me;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.InspectionSealed, InspectionValues.EntityType, x.Id, new { state = IS.Passed },
            new
            {
                number = x.Number, state = x.State, sealed_by = x.SealedBy, recorded_by = x.ResultRecordedBy, valid_through = x.ValidThroughLocalDate, next_due = x.NextDueLocalDate,
                source = x.Source, expires_before_next_due = x.CertificateExpiryLocalDate is { } ce && x.NextDueLocalDate is { } nd && ce < nd,
            }, null, SiteId: x.SiteId), ct);
        await validity.FromInspectionAsync(x, ct); // Run 9 R6 (PEN-42-AC6): the derived row shows the same date on the asset
        log.LogInformation("Inspection {InspectionId} sealed", x.Id);
        return await ViewAsync(x, ct);
    }

    /// <summary>
    /// K79 "least invasive path": the PM instance advances through the existing PM completion rule (PmCompletion) when the result passes. The
    /// cycle of the instance is completed here when it is still open (the order was not completed first; the planner gave a reason) and its
    /// order stays as it is; when the order was completed first the cycle is already completed. A retest pass completes the failed instance's
    /// cycle (the requirement is met now) and records its own retest cycle completed without advancing again. Returns the PM's next due.
    /// </summary>
    private async Task<DateOnly?> AdvancePmAsync(InspectionInstance x, PmSchedule? pm, DateTimeOffset at, CancellationToken ct)
    {
        if (pm is null || x.PmCycleId is not { } cycleId || x.PmInstanceId is not { } instanceId) return null;
        var versions = await PmKpi.EnsureAsync(db, rules, Me, ct);
        var engine = await PmEngineRules.LoadAsync(rules, db, clock, log, ct);
        var cycle = await db.Set<PmCycle>().SingleAsync(c => c.Id == cycleId, ct);
        var root = cycle;
        if (x.RetestOfInstanceId is not null)
        {
            var first = x;
            for (var guard = 0; first.RetestOfInstanceId is { } of && guard < byte.MaxValue; guard++)
            {
                first = await db.Set<InspectionInstance>().AsNoTracking().SingleAsync(r => r.Id == of, ct);
            }

            root = first.PmCycleId is { } rc ? await db.Set<PmCycle>().SingleAsync(c => c.Id == rc, ct) : cycle;
            if (cycle.Outcome == PmCycleOutcomes.Open && root.Id != cycle.Id)
            {
                var local = SiteDateMath.ToSiteLocalDate(at, cycle.SiteTzId);
                var k = PmKpi.At(versions, local);
                cycle.Outcome = PmCycleOutcomes.Completed;
                cycle.CompletedAt = at;
                cycle.CompletedLocalDate = local;
                cycle.FindingLevel = PmFindings.Nothing;
                cycle.GraceDaysApplied = cycle.Regulated ? k.GraceDaysRegulated : k.GraceDaysNonregulated;
                cycle.KpiDefinitionVersion = k.Version;
                await db.SaveChangesAsync(ct);
            }
        }

        if (root.Outcome == PmCycleOutcomes.Open)
        {
            var number = root.WorkOrderId is { } wo ? await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == wo).Select(w => w.Number).SingleOrDefaultAsync(ct) : null;
            await PmCompletion.CompleteCycleAsync(db, audit, clock, versions, engine, root, at, PmFindings.Nothing, null, root.WorkOrderId, number, null,
                new { inspection_id = x.Id, inspection_number = x.Number, cause = "inspection_passed" }, ct);
        }

        return await db.Set<PmInstance>().AsNoTracking().Where(i => i.Id == instanceId).Select(i => i.NextDueLocalDate).SingleAsync(ct);
    }

    /// <summary>IS7: one follow-up corrective order on the asset (source follow_up, parent = the inspection's generated order), through the one creation routine.</summary>
    private async Task<Guid> FollowUpAsync(InspectionInstance x, PmSchedule? pm, string? level, string? finding, CancellationToken ct)
    {
        var (location, assets) = await PlaceAsync(x.AssetId, x.LocationId, ct);
        var priority = pm?.PriorityId ?? await DefaultPriorityAsync(ct);
        var order = await orders.CreateCorrectiveAsync(new InspectionOrderRequest(Ids.New(), $"Follow-up: inspection {x.Number} failed ({x.RequirementName})",
            $"Inspection {x.Number} failed ({level}): {finding}", location, assets, priority, WorkOrderSources.FollowUp, x.WorkOrderId,
            WorkOrderFailureSources.Inspection, x.Id), ct); // Run 15 F1701: made from the failed inspection (one failure event, one notice)
        return order.Id;
    }

    /// <summary>IS7: the retest instance, Due at once on its own cycle ("retest:&lt;id&gt;", source retest, trigger manual, no order).</summary>
    private async Task<InspectionInstance> RetestAsync(InspectionInstance x, PmSchedule pm, CancellationToken ct)
    {
        var existing = await db.Set<InspectionInstance>().SingleOrDefaultAsync(r => r.RetestOfInstanceId == x.Id, ct);
        if (existing is not null) return existing;
        var i = await db.Set<PmInstance>().AsNoTracking().SingleAsync(p => p.Id == x.PmInstanceId, ct);
        var today = Today(x);
        var key = InspectionValues.RetestKeyPrefix + x.Id;
        var cycleId = Ids.New();
        var now = clock.UtcNow;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO app.pm_cycle (org_id, id, instance_id, pm_schedule_id, cycle_key, trigger_kind, fired_by, due_local_date, hard_max_local_date, generated_at,
                                      generated_local_date, outcome, regulated, planned_flag, break_in_flag, site_tz_id, source, created_by, updated_by)
            VALUES ({x.OrgId}, {cycleId}, {i.Id}, {pm.Id}, {key}, {ManualTrigger}, {Array.Empty<Guid>()}, {today}, {x.HardMaxLocalDate}, {now}, {today},
                    {PmCycleOutcomes.Open}, {pm.Regulated}, true, false, {i.SiteTzId}, {InspectionValues.CycleSourceRetest}, {Me}, {Me})
            ON CONFLICT ON CONSTRAINT uq_pm_cycle_instance_key DO NOTHING
            """, ct);
        var cycle = await db.Set<PmCycle>().AsNoTracking().SingleAsync(c => c.InstanceId == i.Id && c.CycleKey == key, ct);
        return await InspectionShared.CreateInstanceAsync(db, audit, numbering, rules, pm, i, cycle.Id, today, x.HardMaxLocalDate, null, x.Id, ct);
    }

    // ================================================================================================ addenda (4.2)

    public async Task<InspectionView> AddAddendumAsync(Guid id, InspectionAddendumInput request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var x = await VisibleAsync(id, ct);
        if (!await HasAsync(Areas.Scheduling, Actions.Edit, x.SiteId, ct)) throw new ForbiddenException("You cannot add addenda to inspections at this site.");
        var kind = Clean(request.Kind);
        var e = new Dictionary<string, string[]>();
        if (kind is not (InspectionAddendumKinds.CertificateAttached or InspectionAddendumKinds.Correction or InspectionAddendumKinds.Note))
        {
            e["kind"] = ["Choose certificate attached, correction or note."];
        }

        var reason = Clean(request.Reason);
        if (reason is null) e["reason"] = ["Say why the addendum is filed."];
        Bound(e, "reason", reason, ReasonMax);
        if (request.EffectiveLocalDate is null) e["effectiveLocalDate"] = ["Enter the date the addendum takes effect."];
        if (kind == InspectionAddendumKinds.CertificateAttached && request.FileId is null) e["fileId"] = ["Upload the certificate to attach."];
        if (request.FileId is { } file && await FileProblemAsync(file, x.WorkOrderId, ct) is { } fileProblem) e["fileId"] = [fileProblem]; // Run 17 R4 (S17-12)
        JsonObject? before = null;
        if (kind == InspectionAddendumKinds.Correction)
        {
            if (request.After is not { Count: > 0 } after) e["after"] = ["Give the corrected values."];
            else if (after.Select(kv => kv.Key).FirstOrDefault(k => !CorrectableKeys.Contains(k)) is { } unknown) e["after"] = [$"{unknown} cannot be corrected by an addendum."];
            else before = Current(x, after);
        }

        if (e.Count > 0) throw new ValidationException(e);
        if (kind == InspectionAddendumKinds.Correction)
        {
            if (x.Result is null) throw Invalid(x);
            if (!await HasAsync(Areas.Scheduling, Actions.Approve, x.SiteId, ct)) throw new ForbiddenException("A correction needs scheduling.approve at this site.");
            if (x.ResultRecordedBy == Me) throw new CodedException(403, InspectionCodes.SeparationOfDuties, "A different person must correct this record: you recorded the result.");
        }

        var a = new InspectionAddendum
        {
            Id = Ids.New(), InstanceId = x.Id, Kind = kind!, EffectiveLocalDate = request.EffectiveLocalDate!.Value, Before = before?.ToJsonString(),
            After = kind == InspectionAddendumKinds.Correction ? request.After!.ToJsonString() : null, Reason = reason!, FileId = request.FileId, ActorId = Me,
            RecordedAt = clock.UtcNow,
        };
        db.Add(a);
        await db.SaveChangesAsync(ct);
        // spec 8 / C3: no registry name of its own; recorded under .performed with the action (the sealed record is unchanged)
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.InspectionPerformed, InspectionValues.EntityType, x.Id, before is null ? null : JsonNode.Parse(before.ToJsonString()),
            new
            {
                number = x.Number, action = kind, addendum_id = a.Id, effective_local_date = a.EffectiveLocalDate, file_id = a.FileId, state = x.State,
                after = a.After is null ? null : JsonNode.Parse(a.After),
            }, reason, SiteId: x.SiteId), ct);
        return await ViewAsync(x, ct);
    }

    private static JsonObject Current(InspectionInstance x, JsonObject after)
    {
        var o = new JsonObject();
        foreach (var (key, _) in after)
        {
            o[key] = key switch
            {
                "performedLocalDate" => x.PerformedLocalDate is { } d ? Day(d) : null,
                "performedByKind" => x.PerformedByKind,
                "inspectorName" => x.InspectorName,
                "inspectorCompany" => x.InspectorCompany,
                "inspectorQualificationRef" => x.InspectorQualificationRef,
                "certificateNumber" => x.CertificateNumber,
                "certificateExpiryLocalDate" => x.CertificateExpiryLocalDate is { } c ? Day(c) : null,
                _ => x.Note,
            };
        }

        return o;
    }

    // ================================================================================================ IS2 / IS3 schedule dialog

    public async Task<InspectionView> ScheduleAsync(Guid id, ScheduleInspection request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var x = await VisibleAsync(id, ct, track: true);
        if (!await HasAsync(Areas.Scheduling, Actions.Move, x.SiteId, ct)) throw new ForbiddenException("You cannot schedule inspections at this site.");
        if (x.State is not (IS.Due or IS.Scheduled)) throw Invalid(x);
        var reason = Clean(request.Reason);
        var e = new Dictionary<string, string[]>();
        Bound(e, "reason", reason, ReasonMax);
        if (request.ScheduledStart is null && x.State == IS.Due) e["scheduledStart"] = ["Choose when the inspection starts."];
        if (request.ScheduledStart is { } s && request.ScheduledEnd is { } en && en < s) e["scheduledEnd"] = ["The end cannot be before the start."];
        if (request.ScheduledStart is null && request.ScheduledEnd is not null) e["scheduledStart"] = ["An end needs a start."];
        // PLN-02: a move past the latest allowed date needs a reason. Gate 4 G4-C9 (CSE-C note): the work order's block/warn rule applies -
        // a block-mode PM (hard_max_action) refuses it even with a reason (422 schedule_hard_max_blocked); the scheduled END counts as well
        if (request.ScheduledStart is { } start && x.HardMaxLocalDate is { } max
            && (SiteDateMath.ToSiteLocalDate(start, x.SiteTzId) > max
                || (request.ScheduledEnd is { } end && end > start && SiteDateMath.ToSiteLocalDate(end.AddTicks(-1), x.SiteTzId) > max)))
        {
            var mode = x.PmScheduleId is { } pmId
                ? await db.Set<PmSchedule>().AsNoTracking().Where(p => p.Id == pmId).Select(p => p.HardMaxAction).SingleOrDefaultAsync(ct)
                : null;
            if (mode == PmHardMaxActions.Block)
            {
                log.LogInformation("Schedule of inspection {InspectionId} refused: past the hard maximum (block)", x.Id);
                throw new CodedException(422, PlanningCodes.HardMaxBlocked,
                    $"Refused: the latest allowed date is {Day(max)} ({x.SiteTzId}) and this PM does not allow scheduling past it.",
                    new Dictionary<string, object?> { ["hardMax"] = new Dictionary<string, object?> { ["localDate"] = Day(max), ["mode"] = mode, ["siteTzId"] = x.SiteTzId } });
            }

            if (reason is null) e["reason"] = ["This is after the latest allowed date: say why."];
        }

        if (e.Count > 0) throw new ValidationException(e);
        var from = x.State;
        var unscheduled = request.ScheduledStart is null;
        x.ScheduledStart = request.ScheduledStart?.ToUniversalTime();
        x.ScheduledEnd = request.ScheduledEnd?.ToUniversalTime();
        x.ScheduleReason = reason;
        x.State = unscheduled ? IS.Due : IS.Scheduled;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.InspectionScheduled, InspectionValues.EntityType, x.Id, new { state = from },
            new { number = x.Number, state = x.State, scheduled_start = x.ScheduledStart, scheduled_end = x.ScheduledEnd, unscheduled }, reason, SiteId: x.SiteId), ct);
        return await ViewAsync(x, ct);
    }

    // ================================================================================================ existing certificate (4.3)

    public async Task<InspectionView> AddExistingAsync(ExistingCertificateInput request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var e = new Dictionary<string, string[]>();
        if ((request.AssetId is null) == (request.LocationId is null)) e["assetId"] = ["Choose the asset, or the location for a building-level item."];
        var name = Clean(request.RequirementName);
        if (name is null) e["requirementName"] = ["Name the requirement."];
        Bound(e, "requirementName", name, NameMax);
        var authority = Clean(request.Authority);
        Bound(e, "authority", authority, AuthorityMax);
        var inspector = Clean(request.InspectorName);
        var company = Clean(request.InspectorCompany);
        Bound(e, "inspectorName", inspector, NameMax);
        Bound(e, "inspectorCompany", company, NameMax);
        var certificate = Clean(request.CertificateNumber);
        Bound(e, "certificateNumber", certificate, NumberMax);
        var note = Clean(request.Note);
        Bound(e, "note", note, TextMax);
        if (request.CertificateExpiryLocalDate is null) e["certificateExpiryLocalDate"] = ["Enter the certificate expiry date."];
        if (request.CertificateFileId is { } file && await FileProblemAsync(file, null, ct) is { } fileProblem) e["certificateFileId"] = [fileProblem]; // Run 17 R4 (S17-12)
        if (request.PerformedLocalDate is null) e["performedLocalDate"] = ["Enter the date it was performed."];
        if (e.Count > 0 && (request.AssetId is null) == (request.LocationId is null)) throw new ValidationException(e);

        Guid site;
        Guid? locationId = request.LocationId;
        if (request.AssetId is { } assetId)
        {
            var asset = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == assetId, ct) ?? throw new NotFoundException("Asset");
            site = await PmShared.SiteOfLocationAsync(db, asset.LocationId, ct) ?? throw new NotFoundException("Asset");
            locationId = null;
        }
        else
        {
            if (!await db.Set<LocationNode>().AnyAsync(n => n.Id == request.LocationId, ct)) throw new NotFoundException("Location");
            site = await PmShared.SiteOfLocationAsync(db, request.LocationId!.Value, ct) ?? throw new NotFoundException("Location");
        }

        if (!await HasAsync(Areas.Scheduling, Actions.View, site, ct)) throw new NotFoundException(request.AssetId is null ? "Location" : "Asset");
        if (!await HasAsync(Areas.Scheduling, Actions.Create, site, ct)) throw new ForbiddenException("You cannot add certificates at this site.");
        var zone = await PmShared.ZoneAsync(db, site, ct);
        if (request.PerformedLocalDate is { } p && p > SiteDateMath.Today(clock, zone)) e["performedLocalDate"] = ["The performed date cannot be in the future."];
        if (e.Count > 0) throw new ValidationException(e);

        var r = await InspectionRules.LoadAsync(rules, ct);
        var now = clock.UtcNow;
        var day = request.PerformedLocalDate!.Value;
        var x = new InspectionInstance
        {
            Id = Ids.New(), Number = await numbering.NextAsync(InspectionValues.NumberSequence, null, ct), Tier = InspectionTiers.Periodic, Source = InspectionSources.Entered,
            State = IS.Passed, AssetId = request.AssetId, LocationId = locationId, SiteId = site, RequirementName = name, Authority = authority, // G4-A4: sealed by another person (K97)
            PerformedLocalDate = day, PerformedAt = SiteDateMath.ResolveLocalTime(day, TimeOnly.FromTimeSpan(TimeSpan.FromHours(12)), zone),
            PerformedByKind = company is null ? null : InspectionValues.PerformedContractor, InspectorName = inspector, InspectorCompany = company,
            Result = InspectionValues.ResultPass, ResultRecordedBy = Me, ResultRecordedAt = now, Note = note, CertificateNumber = certificate,
            CertificateFileId = request.CertificateFileId, CertificateExpiryLocalDate = request.CertificateExpiryLocalDate,
            ReminderDays = [.. r.ReminderDays], SiteTzId = zone, // valid through is derived at the seal (SealAsync: the certificate expiry, no PM link)
        };
        db.Add(x);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.InspectionPassed, InspectionValues.EntityType, x.Id, null,
            new
            {
                number = x.Number, source = InspectionSources.Entered, state = x.State, asset_id = x.AssetId, location_id = x.LocationId, performed_local_date = x.PerformedLocalDate,
                certificate_number = x.CertificateNumber, certificate_expiry = x.CertificateExpiryLocalDate, certificate_file_id = x.CertificateFileId, authority = x.Authority,
            }, null, SiteId: x.SiteId), ct);
        return await ViewAsync(x, ct);
    }

    // ================================================================================================ pre-use checks (K81, K88, K89)

    /// <summary>
    /// The WEB pre-use list: within the caller's scheduling.view sites only, exactly the route's declared rule (K8-61 (4):
    /// R4a had widened this list too; the union belongs to the device list alone).
    /// </summary>
    public async Task<IReadOnlyList<PreuseCheckDue>> PreuseAsync(CancellationToken ct = default) =>
        await PreuseWithinAsync(await SitesAsync(Areas.Scheduling, Actions.View, ct), ct);

    /// <summary>
    /// Run 8 (K8-58, K8-61 (4), PLT-53-R8-AC1): the DEVICE list (GET /mobile/preuse) answers within the UNION of the caller's
    /// scheduling.view and checklists.execute sites - the same union the single-check visibility rule uses - so an
    /// Operator/Driver (checklists.execute, no scheduling.view) sees the checks of their own sites. No role gains a grant.
    /// </summary>
    public async Task<IReadOnlyList<PreuseCheckDue>> DevicePreuseAsync(CancellationToken ct = default)
    {
        var viewSites = await SitesAsync(Areas.Scheduling, Actions.View, ct);
        var executeSites = await SitesAsync(Areas.Checklists, Actions.Execute, ct);
        return await PreuseWithinAsync(viewSites is null || executeSites is null ? null : viewSites.Union(executeSites), ct);
    }

    private async Task<IReadOnlyList<PreuseCheckDue>> PreuseWithinAsync(SiteSet? sites, CancellationToken ct)
    {
        var r = await InspectionRules.LoadAsync(rules, ct);
        var pms = await db.Set<PmSchedule>().AsNoTracking().Where(p => p.Kind == PmKinds.InspectionPreuse && p.State != PmStates.Draft).ToDictionaryAsync(p => p.Id, ct);
        var ids = pms.Keys.ToList();
        var earliest = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime).AddDays(-(r.MissedVisibleDays + 1));
        var cycles = await db.Set<PmCycle>().AsNoTracking().Where(c => ids.Contains(c.PmScheduleId) && c.DueLocalDate >= earliest && c.WorkOrderId == null).ToListAsync(ct);
        var instanceIds = cycles.Select(c => c.InstanceId).Distinct().ToList();
        var instances = await db.Set<PmInstance>().AsNoTracking().Where(i => instanceIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var cycleIds = cycles.Select(c => c.Id).ToList();
        var submissions = await db.Set<InspectionPreuseCheck>().AsNoTracking().Where(s => cycleIds.Contains(s.PmCycleId)).ToDictionaryAsync(s => s.PmCycleId, ct);
        var defectIds = submissions.Values.Where(s => s.DefectWorkOrderId != null).Select(s => s.DefectWorkOrderId!.Value).ToList();
        var numbers = await db.Set<WorkOrder>().AsNoTracking().Where(w => defectIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Number, ct);
        var assetIds = instances.Values.Select(i => i.AssetId).Distinct().ToList();
        var assets = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => $"{a.Tag} {a.Name}", ct);
        var result = new List<PreuseCheckDue>();
        foreach (var c in cycles)
        {
            if (!instances.TryGetValue(c.InstanceId, out var i) || !InScope(sites, i.SiteId)) continue;
            var today = SiteDateMath.Today(clock, c.SiteTzId);
            if (c.DueLocalDate > today || c.DueLocalDate < today.AddDays(-r.MissedVisibleDays)) continue;
            var s = submissions.GetValueOrDefault(c.Id);
            var status = s is not null ? (s.AllPass ? "done" : "defect")
                : c.Outcome == PmCycleOutcomes.Missed || c.DueLocalDate < today ? "not_done" : "due";
            var p = pms[c.PmScheduleId];
            result.Add(new PreuseCheckDue(c.Id, p.Id, p.Number, p.Name, i.AssetId, assets.GetValueOrDefault(i.AssetId), i.SiteId, c.SiteTzId, c.DueLocalDate, status, s?.Id,
                s?.DefectWorkOrderId, s?.DefectWorkOrderId is { } d ? numbers.GetValueOrDefault(d) : null));
        }

        return [.. result.OrderByDescending(x => x.DayLocalDate).ThenBy(x => x.PmNumber, StringComparer.Ordinal)];
    }

    public async Task<PreuseCheckView> PreuseCheckAsync(Guid cycleId, CancellationToken ct = default)
    {
        var (cycle, pm, i) = await PreuseCycleAsync(cycleId, ct);
        return await PreuseViewAsync(cycle, pm, i, ct);
    }

    public async Task<PreuseCheckView> SubmitPreuseAsync(Guid cycleId, SubmitPreuseCheck request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (cycle, pm, i) = await PreuseCycleAsync(cycleId, ct);
        var steps = await StepsAsync(pm, ct);
        var (lines, errors) = Lines(request.Results, steps);
        if (request.DeviceId is { } device && device.Length > DeviceMax) errors["deviceId"] = [$"Keep the device id to {DeviceMax} characters."];
        // Run 8 W5b (K8-102); W6-F (K8-109 B4, K8-110): never earlier than the start of the cycle's own local day (site time zone)
        var timing = await PreuseTimingAsync(request.OccurredAt, Clean(request.LateReason), SiteDateMath.StartOfLocalDay(cycle.DueLocalDate, cycle.SiteTzId), errors, ct);
        var existing = await db.Set<InspectionPreuseCheck>().AsNoTracking().SingleOrDefaultAsync(s => s.PmCycleId == cycle.Id, ct);
        if (existing is not null)
        {
            // K89: an identical repeat (double tap) answers the same submission; a different result for a submitted cycle is refused
            if (errors.Count == 0 && Same(existing.Results, lines)) return await PreuseViewAsync(cycle, pm, i, ct);
            // Run 12 R4 (SAF-57-AC2): the entry's wording for a second, different check of the same use day (same code)
            throw new CodedException(409, InspectionCodes.InvalidTransition, "A check was already submitted for this use day. A change is an addendum.");
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        var today = SiteDateMath.Today(clock, cycle.SiteTzId);
        if (cycle.Outcome != PmCycleOutcomes.Open || cycle.DueLocalDate != today)
        {
            throw new CodedException(409, InspectionCodes.InvalidTransition, "This check was for another day; a missed day is never filled in later.");
        }

        var allPass = lines.All(l => l.Result != InspectionValues.PreuseFail);
        // Run 12 R4 (SAF-58-AC1, AC5; F528): the asset row is locked for the rest of the unit (a return and a check never interleave); a pass on an
        // out-of-service asset is refused with the banner reason and writes nothing (no audit row, PEN-13-AC7 convention)
        var assetStatus = await outOfService.LockStatusAsync(i.AssetId, ct);
        if (allPass && assetStatus == Wrenchwell.Modules.Assets.Contracts.AssetStatuses.OutOfService)
        {
            var episode = await outOfService.OpenEpisodeAsync(i.AssetId, ct);
            throw new CodedException(409, Wrenchwell.Modules.Assets.Contracts.EquipmentR12Codes.AssetOutOfService,
                $"OUT OF SERVICE: {episode?.Reason ?? "reason not recorded"}. This asset cannot be checked as passed until it is returned to service.",
                new Dictionary<string, object?> { ["outOfServiceReason"] = episode?.Reason, ["outOfServiceSince"] = episode?.Since });
        }

        var now = clock.UtcNow;
        var submission = new InspectionPreuseCheck
        {
            Id = Ids.New(), PmScheduleId = pm.Id, PmCycleId = cycle.Id, AssetId = i.AssetId, SiteId = i.SiteId, SiteTzId = cycle.SiteTzId, SubmittedBy = Me, SubmittedAt = now,
            Results = JsonSerializer.Serialize(lines, Json), AllPass = allPass, ClientTime = request.ClientTime?.ToUniversalTime(), DeviceId = Clean(request.DeviceId),
            OccurredAt = timing.Occurred, LateEntry = timing.Late, LateReason = timing.Reason,
        };
        db.Add(submission);
        var versions = await PmKpi.EnsureAsync(db, rules, Me, ct);
        var k = PmKpi.At(versions, today);
        var tracked = await db.Set<PmCycle>().SingleAsync(c => c.Id == cycle.Id, ct);
        tracked.Outcome = PmCycleOutcomes.Completed;
        tracked.CompletedAt = now;
        tracked.CompletedLocalDate = today;
        tracked.FindingLevel = allPass ? PmFindings.Nothing : null;
        tracked.GraceDaysApplied = tracked.Regulated ? k.GraceDaysRegulated : k.GraceDaysNonregulated;
        tracked.KpiDefinitionVersion = k.Version;
        tracked.LateDays = 0;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            // two taps at once: the first submission won the cycle (uq_inspection_preuse_check_cycle)
            throw new CodedException(409, InspectionCodes.InvalidTransition, "This check was already submitted.");
        }

        await audit.WriteAsync(new AuditEntry(SchedulingEvents.InspectionPerformed, InspectionValues.EntityType, submission.Id, null,
            new
            {
                action = "preuse_submitted", pm_schedule_id = pm.Id, pm_number = pm.Number, pm_cycle_id = cycle.Id, asset_id = i.AssetId, day = today, all_pass = allPass,
                lines = lines.Count, failed = lines.Count(l => l.Result == InspectionValues.PreuseFail), device_id = submission.DeviceId, client_time = submission.ClientTime,
                site_tz_id = submission.SiteTzId, occurred_at = submission.OccurredAt, late_entry = submission.LateEntry,
            }, submission.LateReason, SiteId: i.SiteId), ct);
        if (!allPass)
        {
            var order = await DefectOrderAsync(submission, pm, lines, ct);
            var row = await db.Set<InspectionPreuseCheck>().SingleAsync(s => s.Id == submission.Id, ct);
            row.DefectWorkOrderId = order.Id;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.InspectionFailed, InspectionValues.EntityType, submission.Id, null,
                new
                {
                    action = "preuse_defect", pm_schedule_id = pm.Id, pm_cycle_id = cycle.Id, asset_id = i.AssetId, defect_work_order_id = order.Id, defect_work_order_number = order.Number,
                    failed_steps = lines.Where(l => l.Result == InspectionValues.PreuseFail).Select(l => l.Label).ToArray(),
                }, null, SiteId: i.SiteId), ct);
            await NotifyDefectAsync(row, pm, order, ct);
            await PreuseInstanceAsync(submission, pm, i, cycle, lines, steps, order.Id, ct);
            // Run 12 R4 (F528, SAF-57-AC1, AC5): a failed item whose template step says out_of_service sets the asset out of service through the
            // internal path in this transaction (the defect order is the episode's order; already out of service: no second episode)
            var failedIds = lines.Where(l => l.Result == InspectionValues.PreuseFail && l.StepId is not null).Select(l => l.StepId!.Value).ToList();
            var stopping = await db.Set<ChecklistTemplateStep>().AsNoTracking().Where(s => failedIds.Contains(s.Id) && s.OnFail == OutOfServiceOnFail)
                .OrderBy(s => s.Sequence).Select(s => s.Label).FirstOrDefaultAsync(ct);
            if (stopping is not null)
            {
                await outOfService.SetByCheckAsync(new Wrenchwell.Modules.Assets.Contracts.OutOfServiceByCheck(i.AssetId, Wrenchwell.Modules.Assets.Contracts.OutOfServiceSources.PreUse,
                    order.Id, Wrenchwell.Modules.Assets.Contracts.OutOfServiceReasons.PreUse(stopping), stopping), ct);
            }
        }
        else
        {
            await PreuseInstanceAsync(submission, pm, i, cycle, lines, steps, null, ct);
        }

        return await PreuseViewAsync(cycle, pm, i, ct);
    }

    /// <summary>
    /// K98 (PMS-23 AC4): the inspection instance of a pre-use submission, in the submission's transaction (tier preuse, source
    /// preuse_submission; the PM, its instance and the day's cycle; the asset). It is the operator's own record: recorded, inspected and (when
    /// every step passed) sealed by the submitter; a failing submission is Failed with the defect order as its follow-up order (finding level
    /// major when a failed step is a safety step, else minor; the finding names the failed steps). Inserted in its final state (M052);
    /// corrections are addenda on it (AddAddendumAsync: separation of duties). Audited scheduling.inspection.sealed or .failed on the instance.
    /// </summary>
    private async Task PreuseInstanceAsync(InspectionPreuseCheck s, PmSchedule pm, PmInstance i, PmCycle cycle, IReadOnlyList<Line> lines,
        IReadOnlyList<PreuseCheckStep> steps, Guid? defectOrderId, CancellationToken ct)
    {
        var failed = lines.Where(l => l.Result == InspectionValues.PreuseFail).ToList();
        var allPass = failed.Count == 0;
        var safety = steps.Where(st => st.Safety).Select(st => st.StepId).ToHashSet();
        var finding = allPass ? null : "Failed: " + string.Join("; ", failed.Select(l => l.Note is null ? l.Label : $"{l.Label} ({l.Note})"));
        if (finding is { Length: > TextMax }) finding = "Failed: " + string.Join("; ", failed.Select(l => l.Label)); // the full notes stay on the submission
        if (finding is { Length: > TextMax }) finding = finding[..(TextMax - 3)] + "...";
        var name = pm.Name.Length > NameMax ? pm.Name[..NameMax] : pm.Name;
        var x = new InspectionInstance
        {
            Id = Ids.New(), Number = await numbering.NextAsync(InspectionValues.NumberSequence, null, ct), Tier = InspectionTiers.Preuse,
            Source = InspectionSources.PreuseSubmission, State = allPass ? IS.Sealed : IS.Failed, PmScheduleId = pm.Id, PmInstanceId = i.Id, PmCycleId = cycle.Id,
            AssetId = i.AssetId, SiteId = i.SiteId, SiteTzId = s.SiteTzId, RequirementVersion = pm.Version, RequirementName = name, Authority = pm.Authority,
            RequirementText = pm.RequirementText, Citation = pm.SourceCitation, DueLocalDate = cycle.DueLocalDate,
            PerformedLocalDate = SiteDateMath.ToSiteLocalDate(s.SubmittedAt, s.SiteTzId), PerformedAt = s.SubmittedAt, PerformedByKind = InspectionValues.PerformedInternal,
            InspectorUserId = s.SubmittedBy, Result = allPass ? InspectionValues.ResultPass : InspectionValues.ResultFail, ResultRecordedBy = s.SubmittedBy,
            ResultRecordedAt = s.SubmittedAt, ClientTime = s.ClientTime,
            SealedAt = allPass ? s.SubmittedAt : null, SealedBy = allPass ? s.SubmittedBy : null,
            FindingLevel = allPass ? null : failed.Any(l => l.StepId is { } sid && safety.Contains(sid)) ? InspectionValues.FindingMajor : InspectionValues.FindingMinor,
            FailFinding = finding, FollowUpWorkOrderId = allPass ? null : defectOrderId,
        };
        db.Add(x);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(allPass ? SchedulingEvents.InspectionSealed : SchedulingEvents.InspectionFailed, InspectionValues.EntityType, x.Id, null,
            new
            {
                number = x.Number, source = x.Source, tier = x.Tier, state = x.State, submission_id = s.Id, pm_schedule_id = pm.Id, pm_cycle_id = cycle.Id, asset_id = x.AssetId,
                recorded_by = x.ResultRecordedBy, sealed_by = x.SealedBy, finding_level = x.FindingLevel, follow_up_work_order_id = x.FollowUpWorkOrderId,
                site_tz_id = x.SiteTzId,
            }, null, SiteId: x.SiteId), ct);
    }

    private sealed record Line(Guid? StepId, string? Label, string Result, string? Note);

    /// <summary>
    /// Run 15 R7 (FDA-35; spec 4.5 (c); RC8): a failed inspection is a failure on its asset: each registered observer is called inside a savepoint
    /// of this transaction; one that throws is rolled back to its savepoint and logged, and the inspection result is never blocked (D4).
    /// Run 15 G4 (OR37-1): the change tracker is snapshotted before each call and put back after a failure, so only the observer's work is
    /// undone (the inspection's own unsaved entries are kept, never detached).
    /// </summary>
    private async Task InspectionFailedObserversAsync(Guid assetId, Guid siteId, Guid inspectionId, string label, CancellationToken ct)
    {
        foreach (var o in failureObservers)
        {
            await TrackerSnapshot.InObserverSavepointAsync(db,
                () => o.FailureAsync(new WorkOrderFailureEvent(assetId, siteId, WorkOrderFailureSources.Inspection, inspectionId, label), ct),
                ex => log.LogWarning(ex, "A failure observer of inspection {InspectionId} failed; rolled back to its savepoint, the result was saved", inspectionId), ct);
        }
    }

    private static (List<Line> Lines, Dictionary<string, string[]> Errors) Lines(IReadOnlyList<PreuseResultLine>? results, IReadOnlyList<PreuseCheckStep> steps)
    {
        var e = new Dictionary<string, string[]>();
        var lines = new List<Line>();
        if (results is not { Count: > 0 })
        {
            e["results"] = ["Answer every item of the check."];
            return (lines, e);
        }

        for (var k = 0; k < results.Count; k++)
        {
            var r = results[k];
            var result = r.Result?.Trim();
            if (result is not (InspectionValues.PreusePass or InspectionValues.PreuseFail or InspectionValues.PreuseNa)) e[$"results[{k}].result"] = ["Choose pass, fail or not applicable."];
            var note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim();
            if (note is { Length: > TextMax }) e[$"results[{k}].note"] = [$"Keep the note to {TextMax} characters."];
            var step = r.StepId is { } sid ? steps.FirstOrDefault(s => s.StepId == sid) : null;
            if (steps.Count > 0 && step is null) e[$"results[{k}].stepId"] = ["This item is not on the check."];
            lines.Add(new Line(step?.StepId ?? r.StepId, step?.Label ?? r.Label?.Trim(), result ?? string.Empty, note));
        }

        if (steps.Count > 0 && (steps.Any(s => lines.Count(l => l.StepId == s.StepId) != 1) || lines.Count != steps.Count)) e["results"] = ["Answer every item of the check once."];
        else if (!e.ContainsKey("results") && e.Keys.FirstOrDefault(k => k.StartsWith("results[", StringComparison.Ordinal)) is { } first) e["results"] = e[first];
        return (lines, e);
    }

    private static bool Same(string stored, IReadOnlyList<Line> lines)
    {
        var old = JsonSerializer.Deserialize<List<Line>>(stored, Json) ?? [];
        return old.Count == lines.Count && old.Zip(lines).All(p => p.First.StepId == p.Second.StepId && p.First.Result == p.Second.Result && p.First.Note == p.Second.Note);
    }

    /// <summary>K81 / spec 7.4: exactly ONE corrective order for the submission (source failed_step; priority from the PM), linked to it and to the asset.</summary>
    private async Task<GeneratedWorkOrder> DefectOrderAsync(InspectionPreuseCheck s, PmSchedule pm, IReadOnlyList<Line> lines, CancellationToken ct)
    {
        var (location, assets) = await PlaceAsync(s.AssetId, null, ct);
        var failed = lines.Where(l => l.Result == InspectionValues.PreuseFail).Select(l => l.Note is null ? l.Label : $"{l.Label} ({l.Note})");
        return await orders.CreateCorrectiveAsync(new InspectionOrderRequest(Ids.New(), $"Pre-use check defect: {pm.Name}",
            $"Pre-use check {pm.Number} on {s.SubmittedAt:yyyy-MM-dd} found a defect: {string.Join("; ", failed)}", location, assets, pm.PriorityId, WorkOrderSources.FailedStep,
            null), ct);
    }

    /// <summary>K81: the site's approvers (active, with scheduling.approve and view at the site) get one inspection_defect notice (in-app and email); dedupe per submission.</summary>
    private async Task NotifyDefectAsync(InspectionPreuseCheck s, PmSchedule pm, GeneratedWorkOrder order, CancellationToken ct)
    {
        var users = await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active" && u.Id != SystemActor.Id && u.Id != s.SubmittedBy).Select(u => u.Id).ToListAsync(ct);
        var to = new List<Guid>();
        foreach (var u in users)
        {
            var a = await access.ForUserAsync(u, null, ct);
            if (a.HasForSite(Areas.Scheduling, Actions.Approve, s.SiteId) && a.HasForSite(Areas.Scheduling, Actions.View, s.SiteId)) to.Add(u);
        }

        if (to.Count == 0) return;
        var data = new Dictionary<string, string>
        {
            ["subject"] = "Pre-use check found a defect", ["body"] = $"{pm.Number} {pm.Name}: a pre-use check failed. Work order {order.Number} was raised.",
            ["link"] = $"/work-orders/{order.Id}", ["number"] = order.Number,
        };
        await notifier.NotifyAsync(new NotifyRequest(DefectNotice, to, data, InspectionValues.EntityType, s.Id, $"{DefectNotice}:{s.Id:N}"), ct);
    }

    private async Task<(PmCycle Cycle, PmSchedule Pm, PmInstance Instance)> PreuseCycleAsync(Guid cycleId, CancellationToken ct)
    {
        var cycle = await db.Set<PmCycle>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == cycleId, ct) ?? throw new NotFoundException(CheckEntity);
        var pm = await db.Set<PmSchedule>().AsNoTracking().SingleAsync(p => p.Id == cycle.PmScheduleId, ct);
        if (pm.Kind != PmKinds.InspectionPreuse || cycle.WorkOrderId is not null) throw new NotFoundException(CheckEntity);
        var i = await db.Set<PmInstance>().AsNoTracking().SingleAsync(x => x.Id == cycle.InstanceId, ct);
        // K81: visible at the asset's site to a holder of checklists.execute or view, or scheduling.view (404 otherwise); submitting needs checklists.execute there
        var visible = InScope(await SitesAsync(Areas.Checklists, Actions.Execute, ct), i.SiteId) || InScope(await SitesAsync(Areas.Checklists, Actions.View, ct), i.SiteId)
                      || InScope(await SitesAsync(Areas.Scheduling, Actions.View, ct), i.SiteId);
        if (!visible) throw new NotFoundException(CheckEntity);
        if (!await HasAsync(Areas.Checklists, Actions.Execute, i.SiteId, ct)) throw new ForbiddenException("Submitting a pre-use check needs checklists.execute at this site.");
        return (cycle, pm, i);
    }

    private async Task<IReadOnlyList<PreuseCheckStep>> StepsAsync(PmSchedule pm, CancellationToken ct)
    {
        if (pm.ChecklistTemplateId is not { } template) return [];
        var versions = db.Set<ChecklistTemplateVersion>().AsNoTracking().Where(v => v.TemplateId == template && v.State == ChecklistValues.Published);
        var version = pm.ChecklistTemplateVersion is { } no
            ? await versions.Where(v => v.VersionNo == no).Select(v => (Guid?)v.Id).FirstOrDefaultAsync(ct)
            : null;
        version ??= await db.Set<ChecklistTemplate>().AsNoTracking().Where(t => t.Id == template).Select(t => t.CurrentVersionId).SingleOrDefaultAsync(ct);
        if (version is not { } vid) return [];
        return await db.Set<ChecklistTemplateStep>().AsNoTracking().Where(s => s.VersionId == vid && s.RemovedAt == null).OrderBy(s => s.Sequence)
            .Select(s => new PreuseCheckStep(s.Id, s.Sequence, s.Label, s.BeforeStart)).ToListAsync(ct);
    }

    private async Task<PreuseCheckView> PreuseViewAsync(PmCycle cycle, PmSchedule pm, PmInstance i, CancellationToken ct)
    {
        var steps = await StepsAsync(pm, ct);
        var asset = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == i.AssetId).Select(a => a.Tag + " " + a.Name).SingleOrDefaultAsync(ct);
        var s = await db.Set<InspectionPreuseCheck>().AsNoTracking().SingleOrDefaultAsync(x => x.PmCycleId == cycle.Id, ct);
        var who = s is null ? null : await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == s.SubmittedBy).Select(u => u.FullName).SingleOrDefaultAsync(ct);
        var number = s?.DefectWorkOrderId is { } d ? await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == d).Select(w => w.Number).SingleOrDefaultAsync(ct) : null;
        var results = s is null ? null : (JsonSerializer.Deserialize<List<Line>>(s.Results, Json) ?? []).Select(l => new PreuseResultLine(l.StepId, l.Label, l.Result, l.Note)).ToList();
        // K98: the submission's inspection instance (one per cycle, ux_inspection_instance_cycle)
        var inspectionId = s is null ? null : await db.Set<InspectionInstance>().AsNoTracking()
            .Where(x => x.PmCycleId == cycle.Id && x.Source == InspectionSources.PreuseSubmission).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        return new PreuseCheckView(cycle.Id, pm.Number, pm.Name, i.AssetId, asset, i.SiteId, cycle.SiteTzId, cycle.DueLocalDate, steps, s?.Id, s?.SubmittedBy, who, s?.SubmittedAt,
            s?.AllPass, results, s?.DefectWorkOrderId, number, inspectionId, s?.LateEntry ?? false, s?.LateReason, s?.OccurredAt);
    }

    /// <summary>
    /// Run 8 W5b (K8-102): the device's occurredAt of a pre-use check against the server clock, the same rule as every work record's
    /// occurredAt: beyond the clock-skew tolerance in the future is refused; earlier than now by more than the late-entry margin (rule
    /// data: set workorders.timestamps, key workorders.late_margin_minutes) is a late entry and needs a reason. No time means on time.
    /// Run 8 W6-F (K8-109 B4, ruling K8-110): a time before the start of the cycle's own local day (site time zone) is refused even with a
    /// reason - a pre-use check is never recorded as performed before the day it was due (no back-dated inspection record).
    /// </summary>
    [RuleGoverned]
    private async Task<(DateTimeOffset? Occurred, bool Late, string? Reason)> PreuseTimingAsync(DateTimeOffset? occurredAt, string? reason,
        DateTimeOffset dayStart, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        if (reason is { Length: > LateReasonMax }) errors["lateReason"] = [$"Keep the reason to {LateReasonMax} characters."];
        if (occurredAt is not { } at) return (null, false, null);
        var now = clock.UtcNow;
        if (at > now + OccurredFutureTolerance)
        {
            errors["occurredAt"] = ["The time cannot be in the future."];
            return (null, false, null);
        }

        if (at < dayStart)
        {
            errors["occurredAt"] = ["The time cannot be before the day this check is due."];
            return (null, false, null);
        }

        var margin = await rules.IntAsync(RuleSets.WorkOrderTimestamps, RuleSets.WorkOrderLateMarginMinutes, ct);
        var late = at < now.AddMinutes(-margin);
        if (late && reason is null) errors["lateReason"] = [$"This time is more than {margin} minutes ago. Say why it is entered late."];
        return (at.ToUniversalTime(), late, late ? reason : null);
    }

    // ================================================================================================ helpers

    /// <summary>The order location and asset lines for an asset (its location; no line when it is retired) or a location.</summary>
    private async Task<(Guid Location, IReadOnlyList<Guid> Assets)> PlaceAsync(Guid? assetId, Guid? locationId, CancellationToken ct)
    {
        if (assetId is { } a)
        {
            var asset = await db.Set<Asset>().AsNoTracking().SingleAsync(x => x.Id == a, ct);
            return (asset.LocationId, asset.Status is "retired" or "disposed" ? [] : [asset.Id]);
        }

        return (locationId!.Value, []);
    }

    private async Task<Guid> DefaultPriorityAsync(CancellationToken ct)
    {
        var list = WorkOrderLists.Priority.ToLowerInvariant();
        return await (from v in db.Set<ConfigListValue>().AsNoTracking()
                      join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                      where l.NameNormalized == list && v.Active
                      orderby v.SortOrder
                      select v.Id).FirstAsync(ct);
    }

    private async Task<InspectionInstance> VisibleAsync(Guid id, CancellationToken ct, bool track = false)
    {
        var q = track ? db.Set<InspectionInstance>() : db.Set<InspectionInstance>().AsNoTracking();
        var x = await q.SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (!InScope(await SitesAsync(Areas.Scheduling, Actions.View, ct), x.SiteId)) throw new NotFoundException(Entity);
        return x;
    }

    private async Task<SiteSet?> SitesAsync(string area, string action, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return null;
        var a = await access.ForUserAsync(actor.ActorId, null, ct);
        return a.Grants.TryGetValue($"{area}.{action}", out var s) ? s : new SiteSet(false, new HashSet<Guid>());
    }

    private static bool InScope(SiteSet? sites, Guid site) => sites is null || sites.AllSites || sites.SiteIds.Contains(site);

    private async Task<bool> HasAsync(string area, string action, Guid site, CancellationToken ct) => InScope(await SitesAsync(area, action, ct), site);

    private static CodedException Invalid(InspectionInstance x) =>
        new(409, InspectionCodes.InvalidTransition, $"Inspection {x.Number} is {x.State}: this is not a permitted step.", new Dictionary<string, object?> { ["state"] = x.State });

    private static void Bound(Dictionary<string, string[]> e, string field, string? value, int max)
    {
        if (value is { } v && v.Length > max && !e.ContainsKey(field)) e[field] = [$"Keep it to {max} characters."];
    }

    private static JsonObject? Obj(string? json) => string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject;

    private static string? Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Yes(bool b) => b ? "yes" : "no";

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
