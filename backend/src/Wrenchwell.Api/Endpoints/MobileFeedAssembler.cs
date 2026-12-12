using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Meters;
using Wrenchwell.Modules.Meters.Contracts;
using Wrenchwell.Modules.Mobile;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 8 R5a (K8-67 (1), (2); K8-68; K8-70): the parts of the sync feed only the API composition can assemble, because they read
/// other modules' services AS THE CALLER (the bearer's own permissions and site scope apply inside each service):
/// - the work order detail, from the order view (allowedTransitions, rowVersion, priority, asset, location, safety panel and
///   permits, the site's time zone), the order files and time entries (Run 8 R5b, batched for the page), the steps view, the closeout view, the part lines and the meters of the order's assets. Per-order services have no
///   batched form; the meters are read once per DISTINCT asset of the page and the stock figures in ONE query for the page.
/// - the lookup rows auth_me, signature_settings and wo_lookups (flat rows, string ids, a stamp that only moves when a source
///   changed, so an idle device's pass after the 2-minute overlap is empty).
/// A component the caller may not read (403/404 from its own service) is left out rather than failing the feed; nothing is
/// invented for a regulated record. K8-82 a1/a7 (Developer ruling): permission-empty is NOT a failure - such a component is an
/// empty list; but an order whose view or any component fails UNEXPECTEDLY (any other exception) is omitted from the page whole,
/// never sent with partial detail that would overwrite the device's good copy.
/// </summary>
public sealed class MobileFeedAssembler(
    WorkOrderService orders,
    WorkOrderStepService steps,
    CloseoutService closeout,
    PartLineService partLines,
    MeterService meters,
    WorkOrderFileService files,
    TimeEntryService time,
    WorkOrderLookupService lookups,
    MobileSyncService sync,
    IAccessEvaluator access,
    ActorContext actor,
    IClock clock,
    ILogger<MobileFeedAssembler> log,
    FailureCodeService failureCodes,
    AssetService assets,
    TimelineService timeline,
    PermitBoardService permitBoard) : IMobileFeedExtras
{
    private const int AssetHistoryCount = 10; // Run 8 W5b: the newest timeline events carried for the Asset screen's short history

    public async Task<IReadOnlyDictionary<Guid, WorkOrderSyncDetail>> WorkOrderDetailsAsync(IReadOnlyList<Guid> workOrderIds, CancellationToken ct)
    {
        var asOf = clock.UtcNow; // the time the stock figures of this page are read (R8-29 "as of")
        var views = new Dictionary<Guid, (WorkOrderView View, WorkOrderStepsView? Steps, CloseoutView? Closeout, IReadOnlyList<PartLineView> Lines)>();
        foreach (var id in workOrderIds)
        {
            try
            {
                // K8-82 a1: an order the caller can no longer view is omitted (no detail-less row); the manifest drops it
                if (await ReadAsync(() => orders.GetAsync(id, ct)) is not { } view) continue;
                var s = await ReadAsync(() => steps.StepsAsync(id, ct));
                var c = await ReadAsync(() => closeout.ViewAsync(id, ct));
                var l = await ReadAsync(() => partLines.ListAsync(id, ct));
                views[id] = (view, s, c, l?.Items ?? []);
            }
            catch (Exception ex) when (Unexpected(ex))
            {
                // K8-82 a7: never partial detail - the order is left out of this page and the device keeps its copy
                log.LogWarning("Sync detail of work order {WorkOrderId} left out of the page ({ErrorType})", id, ex.GetType().Name);
            }
        }

        // meters: once per distinct asset of the page; an asset whose meters fail unexpectedly drops the orders that carry it (a7)
        var meterByAsset = new Dictionary<Guid, IReadOnlyList<MeterSummary>>();
        var failedAssets = new HashSet<Guid>();
        foreach (var assetId in views.Values.SelectMany(v => v.View.Assets.Select(a => a.AssetId)).Distinct())
        {
            try
            {
                var m = await ReadAsync(() => meters.ForAssetAsync(assetId, ct));
                meterByAsset[assetId] = m?.Meters.Where(x => x.Status == MeterStatuses.Active).ToList() ?? []; // permission-empty: []
            }
            catch (Exception ex) when (Unexpected(ex))
            {
                failedAssets.Add(assetId);
                log.LogWarning("Sync meters of asset {AssetId} could not be read; its work orders are left out of the page ({ErrorType})", assetId, ex.GetType().Name);
            }
        }

        foreach (var id in views.Where(v => v.Value.View.Assets.Any(a => failedAssets.Contains(a.AssetId))).Select(v => v.Key).ToList()) views.Remove(id);

        // Run 8 R5b (D1): the order files and time entries of the page, each from its own service's view (GET /work-orders/{id}/attachments
        // and GET /work-orders/{id}/time of the same caller), in a fixed number of queries for the whole page
        var seen = views.Keys.ToList();
        var documents = await files.ListForOrdersAsync(seen, ct);
        var entries = await time.EntriesForOrdersAsync(seen, ct);

        // stock: ONE read for every catalogue line of the page (the storeroom of the line, or of the bin named on it)
        var allLines = views.Values.SelectMany(v => v.Lines).ToList();
        var namedBins = await sync.BinsAsync([.. allLines.Where(l => l.BinId is not null).Select(l => l.BinId!.Value).Distinct()], ct);
        Guid? RoomOf(PartLineView l) => l.StoreroomId ?? (l.BinId is { } b && namedBins.TryGetValue(b, out var nb) ? nb.StoreroomId : null);
        var figures = await sync.BinFiguresAsync(
            [.. allLines.Select(RoomOf).OfType<Guid>().Distinct()], [.. allLines.Where(l => l.PartId is not null).Select(l => l.PartId!.Value).Distinct()], ct);

        SyncPartLine Line(PartLineView l)
        {
            var room = RoomOf(l);
            var here = l.PartId is { } part && room is { } r ? figures.Where(f => f.StoreroomId == r && f.PartId == part).ToList() : [];
            // binId: the line's own bin, else the bin of the line's storeroom holding the part (the most on hand, then the code)
            var chosen = l.BinId is { } own ? here.FirstOrDefault(f => f.BinId == own)
                : here.OrderByDescending(f => f.OnHand).ThenBy(f => f.BinCode, StringComparer.Ordinal).FirstOrDefault();
            var binId = l.BinId ?? chosen?.BinId;
            var binCode = chosen?.BinCode ?? (l.BinId is { } b && namedBins.TryGetValue(b, out var nb) ? nb.Code : null);
            decimal? onHand = l.PartId is not null && room is not null ? here.Sum(f => f.OnHand) : null;
            // K8-114 (4): no catalogue part linked -> the line's own item reference is its code
            return new SyncPartLine(l.Id, l.Description, l.PartId is null ? l.ItemRef : l.PartNumber, binId, binCode, onHand, asOf);
        }

        // Run 8 W5b (K8-102 (4)): the offered failure codes, read once per DISTINCT asset class of the page (the first asset line's class,
        // as GET /work-orders/failure-codes?assetClassId= offers them), only for orders whose closeout requires them
        var needCodes = views.Where(v => v.Value.Closeout is { RequiredFailureKinds.Count: > 0 }).Select(v => v.Value.View).ToList();
        var classOf = await sync.AssetClassesAsync([.. needCodes.Where(w => w.Assets.Count > 0).Select(w => w.Assets[0].AssetId).Distinct()], ct);
        Guid? ClassOf(WorkOrderView w) => w.Assets.Count > 0 && classOf.TryGetValue(w.Assets[0].AssetId, out var cls) ? cls : null;
        var offered = new Dictionary<Guid, IReadOnlyList<FailureCodeView>>();
        IReadOnlyList<FailureCodeView>? unclassed = null;
        foreach (var cls in needCodes.Select(ClassOf).Distinct())
        {
            var codes = await failureCodes.OfferedAsync(cls, ct);
            if (cls is { } c) offered[c] = codes;
            else unclassed = codes;
        }

        IReadOnlyList<SyncFailureKind> FailureKinds(WorkOrderView w, CloseoutView? c)
        {
            if (c is not { RequiredFailureKinds.Count: > 0 }) return [];
            var codes = ClassOf(w) is { } cls ? offered.GetValueOrDefault(cls) ?? [] : unclassed ?? [];
            return [.. c.RequiredFailureKinds.Select(kind => new SyncFailureKind(kind, FailureRules.Label(kind),
                [.. codes.Where(x => x.Kind == kind).Select(x => new SyncFailureCode(x.Id, x.Code, x.Label))]))];
        }

        var result = new Dictionary<Guid, WorkOrderSyncDetail>();
        var syncedAt = clock.UtcNow; // Run 12 R1d (SAF-22-AC3): the instant the procedure revisions of this page were read
        // Run 12 R2c (SAF-52, F534, S28): the open permits of each order's safety closure (own, linked, asset and location permits) with the
        // template version's offline data and the instant read; the device gate judges an offline start on them
        var closure = await permitBoard.ClosureAsync([.. views.Keys], ct);
        SyncPermit Permit(PermitClosureItem i, DateTimeOffset validTo) => new(i.PermitNumber, validTo)
        {
            Id = i.PermitId, Status = i.Status, TemplateCode = i.TemplateCode, HardStop = i.HardStop, OfflineAllowed = i.OfflineAllowed,
            OfflineStalenessMinutes = i.OfflineStalenessMinutes, SyncedAt = syncedAt, SubjectKind = i.SubjectKind,
        };
        foreach (var (id, v) in views)
        {
            var w = v.View;
            var panel = w.Safety;
            var current = panel?.Permits.Where(p => p.Current).OrderByDescending(p => p.ExpiresAt).FirstOrDefault();
            var permits = closure.GetValueOrDefault(id) ?? [];
            var currentItem = current is null ? null : permits.FirstOrDefault(p => p.PermitId == current.Id);
            result[id] = new WorkOrderSyncDetail(
                Steps: [.. (v.Steps?.Groups ?? []).SelectMany(g => g.Steps)
                    // K8-68 #1: the checklist vocabulary (ChecklistStepTypes) has no safety step type, so no step is a safety step;
                    // the order-level acknowledgement is carried by Safety below (K8-70)
                    .Select(s => new SyncStep(s.Id, s.Label, s.Required, Safety: false, s.StepType, s.RowVersion, s.Result))],
                Meters: [.. w.Assets.Select(a => a.AssetId).Distinct().SelectMany(a => meterByAsset.GetValueOrDefault(a) ?? [])
                    .Select(m => new SyncMeter(m.Id, m.AssetId, m.Name, m.UnitLabel, m.PlausibleMin, m.PlausibleMax, m.Current?.Value, m.Kind == "cumulative", m.UnitCode))],
                PartLines: [.. v.Lines.Select(Line)],
                AllowedTransitions: w.AllowedTransitions,
                RowVersion: w.RowVersion,
                PermitRequired: panel?.Items.Any(i => i.Kind == "permit") ?? false,
                // Rebase onto Run 9 (K532, M099): ExpiresAt is nullable for a pending permit; a current permit always carries both times
                // (M099 validity CHECK), so a current permit without one cannot occur and is not sent
                Permit: current?.ExpiresAt is { } validTo ? currentItem is not null ? Permit(currentItem, validTo) : new SyncPermit(current.PermitNumber, validTo) { SyncedAt = syncedAt } : null,
                CloseoutRules: v.Closeout is { } c
                    ? new SyncCloseoutRules(c.FailureRequired, c.VerificationMode == "self_certify", c.Level != "routine", c.RequiredFailureKinds)
                    : null,
                Priority: w.PriorityLabel,
                Asset: w.Assets.Count > 0 ? w.Assets[0].Name : null,
                Location: w.LocationName,
                Safety: new SyncSafety(panel?.Acknowledged ?? false,
                    [.. (panel?.Items ?? []).Select(i => i.DocumentId is null
                        ? new SyncSafetyItem(i.Id, i.Kind, i.Text, i.Required)
                        : new SyncSafetyItem(i.Id, i.Kind, i.Text, i.Required, i.RevisionNo, i.EffectiveDate, i.NewerRevisionExists, syncedAt, i.DocumentId))]),
                Documents: [.. (documents.GetValueOrDefault(id) ?? []).Select(d => new SyncDocument(d.Id, d.FileName))],
                TimeEntries: [.. (entries.GetValueOrDefault(id) ?? []).Select(e => new SyncTimeEntry(e.Entry.Id, e.Entry.OccurredAt, e.Entry.RecordedAt,
                    e.EnteredByName, e.Entry.Hours, e.Entry.LateEntry, e.Entry.LateReason))],
                SiteTimeZone: w.SiteTimeZone,
                PriorStatus: w.PriorStatus)
            {
                FailureCodes = FailureKinds(w, v.Closeout),
                AssetLines = [.. w.Assets.Select(a => new SyncAssetLine(a.LineId, a.AssetId, a.ShortCode, a.Name, a.Tag))],
                AssetId = w.Assets.Count > 0 ? w.Assets[0].AssetId : null,
                AssetCode = w.Assets.Count > 0 ? w.Assets[0].ShortCode : null,
                // a pending permit has no end yet; the device gate needs one, so only permits with an end are carried
                Permits = [.. permits.Where(p => p.ExpiresAt is not null).Select(p => Permit(p, p.ExpiresAt!.Value))],
            };
        }

        return result;
    }

    /// <summary>
    /// Run 8 W5b (K8-102, scr-mob-asset): the Asset screen's detail of a page of assets from GET /assets/{id} and the asset timeline of
    /// the SAME caller (assets.view at the asset's site applies inside the service). Per-asset services have no batched form. An asset the
    /// caller may not read, or whose read fails unexpectedly, carries no detail (the device shows "Not available offline"); the row stays.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, AssetSyncDetail>> AssetDetailsAsync(IReadOnlyList<Guid> assetIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, AssetSyncDetail>();
        foreach (var id in assetIds.Distinct())
        {
            try
            {
                if (await ReadAsync(() => assets.DetailAsync(id, ct)) is not { } a) continue;
                var asOf = clock.UtcNow;
                var page = await ReadAsync(() => timeline.ForAssetAsync(id, new TimelineRequest(null, null, null, null, null, 1, AssetHistoryCount), ct));
                result[id] = new AssetSyncDetail(a.Name, a.LocationPath, a.ClassName, a.Status, a.SiteTimeZone, a.SafetyCritical, a.Manufacturer, a.Model,
                    a.SerialNumber, asOf, [.. (page?.Items ?? []).Select(i => new SyncAssetHistoryItem(i.OccurredAt, i.EventType, i.Summary, i.ActorName))]);
            }
            catch (Exception ex) when (Unexpected(ex))
            {
                log.LogWarning("Sync detail of asset {AssetId} left out ({ErrorType})", id, ex.GetType().Name);
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<SyncFlatRow>> LookupsAsync(Guid deviceId, CancellationToken ct)
    {
        var rows = new List<SyncFlatRow>();

        // auth_me: exactly the caller's permission keys (the source of GET /auth/me)
        var my = await access.ForUserAsync(actor.ActorId, null, ct);
        var perm = await sync.PermissionStampAsync(ct);
        rows.Add(new AuthMeLookupRow("auth_me", perm.Version, perm.UpdatedAt, [.. my.PermissionKeys]));

        // signature_settings: part11 from rule data, workstation from the CALLING device's administrator-set mode
        var (part11, workstation, sigStamp) = await sync.SignatureSettingsAsync(deviceId, ct);
        rows.Add(new SignatureSettingsLookupRow("signature_settings", sigStamp.Version, sigStamp.UpdatedAt, part11, workstation));

        // wo_lookups: GET /work-orders/lookups of the same caller (types, priorities, the locations of the caller's sites)
        var wo = await TryAsync(() => lookups.LookupsAsync(null, [], ct));
        if (wo is not null)
        {
            var stamp = await sync.LookupStampAsync([.. wo.Types.Select(t => t.ValueId).Concat(wo.Priorities.Select(p => p.ValueId))], ct);
            rows.Add(new WoLookupsRow("wo_lookups", stamp.Version, stamp.UpdatedAt, wo.Types, wo.Priorities, wo.Locations));
        }

        return rows;
    }

    /// <summary>
    /// K8-82 a7: a component read where 403/404 from its own service means "the caller may not read it" (permission-empty: null,
    /// shown as an empty list). Any other exception propagates to the per-order guard, which omits the order.
    /// </summary>
    private static async Task<T?> ReadAsync<T>(Func<Task<T>> read) where T : class
    {
        try
        {
            return await read();
        }
        catch (DomainException ex) when (ex.Status is 403 or 404)
        {
            return null;
        }
    }

    /// <summary>An unexpected failure of one order's detail (not cancellation; a permission answer never reaches here).</summary>
    private static bool Unexpected(Exception ex) => ex is not OperationCanceledException;

    private static async Task<T?> TryAsync<T>(Func<Task<T>> read) where T : class
    {
        try
        {
            return await read();
        }
        catch (DomainException)
        {
            return null; // the caller may not read this part (its own service's 403/404): left out, never invented
        }
    }
}

/// <summary>lookup "auth_me": the caller's permission keys.</summary>
public sealed record AuthMeLookupRow(string Id, int RowVersion, DateTimeOffset UpdatedAt, IReadOnlyList<string> Permissions)
    : SyncFlatRow(Id, RowVersion, UpdatedAt);

/// <summary>lookup "signature_settings": part11 (rule workorders.signature) and workstation (the calling device's mode).</summary>
public sealed record SignatureSettingsLookupRow(string Id, int RowVersion, DateTimeOffset UpdatedAt, bool Part11, bool Workstation)
    : SyncFlatRow(Id, RowVersion, UpdatedAt);

/// <summary>lookup "wo_lookups": the offline work order form's lists, the caller's own (GET /work-orders/lookups shapes).</summary>
public sealed record WoLookupsRow(string Id, int RowVersion, DateTimeOffset UpdatedAt, IReadOnlyList<LookupType> Types,
    IReadOnlyList<LookupPriority> Priorities, IReadOnlyList<LookupLocation> Locations) : SyncFlatRow(Id, RowVersion, UpdatedAt);
