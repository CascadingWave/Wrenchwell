using Wrenchwell.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Modules.Assets;

/// <summary>The asset detail read (scr-ast-asset-detail): everything the R4 sections show, in one call.</summary>
public sealed partial class AssetService
{
    public async Task<AssetDetail> DetailAsync(Guid id, CancellationToken ct = default)
    {
        var (a, loc) = await LoadAsync(id, ct);
        var cls = await structure.ClassAsync(a.AssetClassId, ct);
        var crit = a.CriticalityLevelId is { } c ? await structure.CriticalityAsync(c, ct) : null;

        var parent = a.ParentAssetId is { } p ? await db.Set<Asset>().SingleOrDefaultAsync(x => x.Id == p, ct) : null;
        var children = await db.Set<Asset>().Where(x => x.ParentAssetId == id).OrderBy(x => x.TagNormalized).ToListAsync(ct);
        var tags = await db.Set<AssetTagHistory>().Where(h => h.AssetId == id).OrderByDescending(h => h.ValidFrom).ToListAsync(ct);
        var events = await db.Set<AssetStatusEvent>().Where(e => e.AssetId == id).OrderByDescending(e => e.EffectiveAt).ThenByDescending(e => e.CreatedAt).ToListAsync(ct);
        var reasons = await ReasonLabelsAsync(events, ct);
        var transfers = await db.Set<AssetTransfer>().Where(t => t.AssetId == id).OrderByDescending(t => t.RequestedAt).ToListAsync(ct);
        var dqItems = await db.Set<DataQualityItem>().Where(d => d.SubjectType == RecordType && d.SubjectId == id).OrderByDescending(d => d.DetectedAt).ToListAsync(ct);

        var locationIds = new List<Guid> { a.LocationId };
        if (parent is not null) locationIds.Add(parent.LocationId);
        locationIds.AddRange(children.Select(x => x.LocationId));
        locationIds.AddRange(events.Select(e => e.LocationIdAtTime));
        locationIds.AddRange(transfers.SelectMany(t => new[] { t.FromLocationId, t.ToLocationId }));
        var paths = await structure.PathsAsync(locationIds, ct);
        string PathOf(Guid l) => paths.TryGetValue(l, out var x) ? x.Path : "Unknown location";

        var userIds = new List<Guid> { a.CreatedBy, a.UpdatedBy };
        if (a.RetiredBy is { } rb) userIds.Add(rb);
        userIds.AddRange(tags.Select(t => t.CreatedBy));
        userIds.AddRange(events.Select(e => e.CreatedBy));
        var names = await NamesAsync(userIds, ct);
        string NameOf(Guid u) => names.GetValueOrDefault(u, "Unknown");

        // pack flags: only flags whose pack is on for the asset's site are shown; others are hidden and retained (AST-12 S3)
        var flagRows = await (from f in db.Set<AssetPackFlag>()
                              join d in db.Set<PackFlagDefinition>() on f.PackFlagDefinitionId equals d.Id
                              join pk in db.Set<Pack>() on d.PackId equals pk.Id
                              where f.AssetId == id && f.ClearedAt == null
                              select new { d.Code, d.Name, d.Meaning, f.Note, f.CreatedAt, f.CreatedBy, PackCode = pk.Code }).ToListAsync(ct);
        var available = await AvailablePackFlagsAsync(loc.SiteId, ct);
        var activePacks = available.Select(x => x.PackCode).ToHashSet();
        var flagNames = await NamesAsync(flagRows.Select(f => f.CreatedBy), ct);
        var flags = flagRows.Where(f => activePacks.Contains(f.PackCode))
            .Select(f => new PackFlagRow(f.Code, f.Name, f.Meaning, f.Note, f.CreatedAt, flagNames.GetValueOrDefault(f.CreatedBy, "Unknown"))).ToList();

        var outOfService = DeriveDowntime(events.Select(e => (e.FromStatus, e.ToStatus, e.EffectiveAt, e.CreatedAt, reasons.GetValueOrDefault(e.Id))));
        var open = outOfService.LastOrDefault(d => d.End is null);
        // Run 9 R5 (PEN-37, D17): the holds of the asset (shown, never a status) and the marked ones as read-side downtime
        var allHolds = await R5Reads.HoldsAsync(db, R5Values.SubjectAsset, [id], ct, includeCleared: true);
        var downtime = MergeDowntime(outOfService, allHolds.Where(h => h.CountsAsDowntime).Select(h => (h.StartedAt, h.RestoredAt ?? h.ClearedAt, (string?)h.ReasonLabel)));
        var retirementReason = a.Status is AssetStatuses.Retired or AssetStatuses.Disposed
            ? events.FirstOrDefault(e => e.ToStatus is AssetStatuses.Retired or AssetStatuses.Disposed) is { } re ? reasons.GetValueOrDefault(re.Id) : null
            : null;

        var restriction = await restrictions.ForAssetAsync(a, ct);
        var permissions = await PermissionsAsync(a, loc, restriction, ct);
        var rate = await RateAsync(a, ct);

        var detail = new AssetDetail(
            a.Id, a.ShortCode, a.Tag, a.Name, a.Description, a.AssetClassId, cls?.Name ?? "Unknown class", cls?.NamingConvention, a.LocationId, loc.Path, loc.SiteId,
            loc.SiteName, loc.SiteTimeZone,
            parent is null ? null : Ref(parent, PathOf(parent.LocationId)),
            children.Select(x => Ref(x, PathOf(x.LocationId))).ToList(),
            a.Manufacturer, a.Model, a.SerialNumber, a.CriticalityLevelId, crit?.Label, crit?.Consequence, a.SafetyCritical, a.Status,
            a.Status == AssetStatuses.OutOfService ? open?.Reason : null, a.Status == AssetStatuses.OutOfService ? open?.Start : null,
            a.RetiredAt, a.RetiredBy is { } r ? NameOf(r) : null, retirementReason, a.DisposalDate, a.DisposalMethod, a.DisposalValue,
            a.InstallDate, a.PurchaseDate, a.PurchaseCost, a.ReplacementValue, a.SupplierName, a.IsCatchAll, a.NeedsCompletion,
            a.CreatedAt, NameOf(a.CreatedBy), a.UpdatedAt, NameOf(a.UpdatedBy), a.RowVersion,
            tags.Select(t => new TagHistoryRow(t.Tag, t.ValidFrom, t.ValidTo, t.ChangeReason, NameOf(t.CreatedBy))).ToList(),
            events.Select(e => new StatusEventRow(e.Id, e.FromStatus, e.ToStatus, reasons.GetValueOrDefault(e.Id), e.EffectiveAt, e.CreatedAt, e.BackdateReason,
                NameOf(e.CreatedBy), PathOf(e.LocationIdAtTime))).ToList(),
            downtime, downtime.Sum(d => d.Hours ?? 0m), flags, available, rate, restriction,
            transfers.Select(t => new AssetTransferRow(t.Id, TransferService.Reference(t.Id), PathOf(t.FromLocationId), PathOf(t.ToLocationId), t.Status, t.RequestedAt, t.EffectiveAt)).ToList(),
            dqItems.Select(d => new DataQualityRow(d.Id, d.Kind, d.DetectedAt, d.Status, d.StatusReason)).ToList(),
            permissions);
        // Run 2 AST-30: the portable flag and the Out marker (holder name only with custody.view at the site, spec 4.7)
        var portable = await db.Set<AssetClass>().Where(k => k.Id == a.AssetClassId).Select(k => k.IsPortable).SingleOrDefaultAsync(ct);
        var openCustody = await db.Set<CustodyRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.AssetId == id && r.Status == CustodyStatuses.Out, ct);
        AssetCustodyMarker? marker = null;
        if (openCustody is not null)
        {
            var holder = await access.HasForSiteAsync(Areas.Custody, Actions.View, loc.SiteId, ct)
                ? await db.Set<AppUser>().Where(u => u.Id == openCustody.HolderUserId).Select(u => u.FullName).SingleOrDefaultAsync(ct)
                : null;
            marker = new AssetCustodyMarker(true, openCustody.OverdueFlaggedAt is not null || openCustody.DueBackAt < clock.UtcNow, openCustody.CheckedOutAt, openCustody.DueBackAt, holder, openCustody.Id);
        }

        // Run 5 R4 (K227): the measuring instrument flag and, for an instrument, its calibration status (from the inventory module's seam)
        var calibrationStatus = a.MeasuringInstrument ? (await calibration.StatusAsync([a.Id], ct)).GetValueOrDefault(a.Id) : null;
        // Run 9 R5 (PEN-38-AC1, AC3): the review date of a mothballed asset and the idle-since of a standby or mothballed one
        var now = clock.UtcNow;
        var (idleSince, idleDays, reviewOn) = await IdleOfAsync(a, loc.SiteId, events, now, ct);
        var openHolds = allHolds.Where(h => h.State != R5Values.HoldCleared).ToList();
        var needsCertification = await ClearanceRequiredAsync(openHolds.Select(h => h.Id).ToList(), loc.SiteId, now, ct);
        return detail with
        {
            IsPortable = portable, Custody = marker, MeasuringInstrument = a.MeasuringInstrument, CalibrationStatus = calibrationStatus,
            Holds = [.. openHolds.Select(h => new AssetHoldView(h.Id, h.State, h.ReasonLabel, h.ReasonNote, h.StartedAt, h.CountsAsDowntime, needsCertification.Contains(h.Id)))],
            AsOf = now, IdleSince = idleSince, IdleDays = idleDays, MothballReviewOn = reviewOn,
            // Run 14 R3 (spec 2.4, 8 screen 6): the class's status confirmations and mothball interval default (content) for the status dialog
            StatusConfirmations = ClassPackRules.Config(cls)?.StatusConfirmations ?? [], MothballIntervalDays = ClassPackRules.Config(cls)?.MothballIntervalDays,
            ValueCheckFindings = await ValueCheckFindingsAsync(a.Id, ct), // Run 13b R3 (HCF-30)
        };
    }

    /// <summary>
    /// Run 13b R3 (HR18, HCF-30, F1517): the class value_checks of the asset evaluated now: the attribute values in force at the site today,
    /// the live pack flags, and each named rule set's "values" list in force (the licensee's approved version wins). Derived on read, never
    /// stored, no work order (the finding offers one to a person).
    /// </summary>
    public async Task<IReadOnlyList<ValueCheckFinding>> ValueCheckFindingsAsync(Guid assetId, CancellationToken ct = default)
    {
        var row = await (from x in db.Set<Asset>().AsNoTracking()
                         join c in db.Set<AssetClass>().AsNoTracking() on x.AssetClassId equals c.Id
                         join lc in db.Set<LocationClosure>().AsNoTracking() on x.LocationId equals lc.DescendantId
                         join s in db.Set<Site>().AsNoTracking() on lc.AncestorId equals s.Id
                         where x.Id == assetId
                         select new { c.PackConfig, SiteId = s.Id }).FirstOrDefaultAsync(ct);
        if (row?.PackConfig is not { } config || !config.Contains("value_checks", StringComparison.Ordinal)) return [];
        System.Text.Json.Nodes.JsonArray? checks;
        try
        {
            checks = System.Text.Json.Nodes.JsonNode.Parse(config)?["value_checks"] as System.Text.Json.Nodes.JsonArray;
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }

        if (checks is null || checks.Count == 0) return [];
        var codes = checks.OfType<System.Text.Json.Nodes.JsonObject>().Select(c => (string?)c["attribute"]).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var setNames = checks.OfType<System.Text.Json.Nodes.JsonObject>().Select(c => (string?)c["rule_set"]).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var today = await R5Reads.LocalDateAsync(db, row.SiteId, clock.UtcNow, ct);
        var history = await db.Set<AttributeValueHistory>().AsNoTracking()
            .Where(h => h.SubjectKind == AttributeValueService.SubjectAsset && h.SubjectId == assetId && codes.Contains(h.AttributeCode)).ToListAsync(ct);
        var attributes = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var g in history.GroupBy(h => h.AttributeCode))
            if (AttributeValueService.Head([.. g], today) is { } head) attributes[g.Key] = AttributeText(head.Value);
        var flags = await (from f in db.Set<AssetPackFlag>().AsNoTracking()
                           join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                           where f.AssetId == assetId && f.ClearedAt == null
                           select d.Code).ToListAsync(ct);
        var sets = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        foreach (var name in setNames)
        {
            if (await ruleData.TryGetAsync(name, "values", today, ct) is not { Json: { } json }) continue;
            try
            {
                if (System.Text.Json.Nodes.JsonNode.Parse(json) is System.Text.Json.Nodes.JsonArray values)
                    sets[name] = [.. values.Select(v => v is System.Text.Json.Nodes.JsonValue jv && jv.TryGetValue<string>(out var t) ? t : null).OfType<string>()];
            }
            catch (System.Text.Json.JsonException)
            {
                // a malformed rule value names nothing (never a default set in code)
            }
        }

        return ClassPackConfigRules.EvaluateValueChecks(config, attributes, flags, sets);
    }

    private static string? AttributeText(string json)
    {
        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(json) is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : json;
        }
        catch (System.Text.Json.JsonException)
        {
            return json;
        }
    }

    /// <summary>
    /// Run 9 K684 (U1): the holds among <paramref name="holdIds"/> whose reason has a status clearance rule in force at the site today (record type
    /// hold, status cleared, template code = the reason code, the HoldService rule): such a hold is cleared with a certification of the hold.
    /// </summary>
    private async Task<HashSet<Guid>> ClearanceRequiredAsync(IReadOnlyCollection<Guid> holdIds, Guid siteId, DateTimeOffset now, CancellationToken ct)
    {
        if (holdIds.Count == 0) return [];
        var today = await R5Reads.LocalDateAsync(db, siteId, now, ct);
        var ids = await (from h in db.Set<Hold>().AsNoTracking()
                         where holdIds.Contains(h.Id)
                         where (from r in db.Set<StatusClearanceRule>().AsNoTracking()
                                join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                                where t.Code == AssetR5EntityTypes.Hold && r.StatusCode == HoldService.ClearedStatus && r.TemplateCode == h.ReasonCode
                                      && r.EffectiveFrom <= today && (r.EffectiveTo == null || r.EffectiveTo > today)
                                select r.Id).Any()
                         select h.Id).ToListAsync(ct);
        return [.. ids];
    }

    /// <summary>
    /// PEN-38: the site-local day the asset's current idle status (standby or mothballed) began (its latest move into it), the whole days since
    /// (site-local today), and for a mothballed asset its review date (that day plus the stored interval). Not idle: nulls.
    /// </summary>
    internal async Task<(DateOnly? Since, int? Days, DateOnly? ReviewOn)> IdleOfAsync(Asset a, Guid siteId, IReadOnlyList<AssetStatusEvent> events, DateTimeOffset now, CancellationToken ct)
    {
        if (IdleEntry(a, events) is not { } into) return (null, null, null);
        var moved = await R5Reads.LocalDateAsync(db, siteId, into.EffectiveAt, ct);
        // Run 12 R4c (D-3, S38): the idle date the person recorded on the move (the date the return-to-service gate counts from); a move
        // without one (before M124) keeps the site-local date of the move. The mothball review date stays the move date plus the interval.
        var since = into.IdleSince ?? moved;
        var today = await R5Reads.LocalDateAsync(db, siteId, now, ct);
        DateOnly? review = a.Status == AssetStatuses.Mothballed && into.MothballIntervalDays is { } d ? moved.AddDays(d) : null;
        return (since, today.DayNumber - since.DayNumber, review);
    }

    /// <summary>The asset's latest move into its current idle status (standby or mothballed), or null when it is not idle.</summary>
    private static AssetStatusEvent? IdleEntry(Asset a, IReadOnlyList<AssetStatusEvent> events) =>
        !AssetStatuses.Idle.Contains(a.Status) ? null
            : events.Where(e => e.ToStatus == a.Status && e.FromStatus != a.Status).OrderByDescending(e => e.EffectiveAt).ThenByDescending(e => e.CreatedAt).FirstOrDefault();

    /// <summary>GET /assets/idle?siteId=&amp;status= (PEN-38-AC3): the standby and mothballed assets of the caller's sites with their idle-since and days.</summary>
    public async Task<IdleAssetsView> IdleAsync(Guid? siteId, string? status, CancellationToken ct = default)
    {
        var wanted = Clean(status);
        if (wanted is not null && !AssetStatuses.Idle.Contains(wanted)) throw new ValidationException("status", "Choose standby or mothballed.");
        var statuses = wanted is null ? AssetStatuses.Idle : [wanted];
        var sites = await access.SitesAsync(Areas.Assets, Actions.View, ct);
        if (sites is { Count: 0 }) return new IdleAssetsView([]);
        // R5-FIX R5-9: the caller's sites (and the asked site) filter BEFORE the 2000-row cap; the site is the root of the asset's location closure
        var q = from x in db.Set<Asset>().AsNoTracking()
                join c in db.Set<LocationClosure>().AsNoTracking() on x.LocationId equals c.DescendantId
                join r in db.Set<LocationNode>().AsNoTracking() on c.AncestorId equals r.Id
                where r.IsRoot && statuses.Contains(x.Status)
                select new { Asset = x, Site = r.Id };
        if (sites is not null)
        {
            var scope = sites.ToList();
            q = q.Where(x => scope.Contains(x.Site));
        }

        if (siteId is { } want) q = q.Where(x => x.Site == want);
        var found = await q.OrderBy(x => x.Asset.TagNormalized).ThenBy(x => x.Asset.Id).Take(2000).ToListAsync(ct);
        // batched: one read of the status events and one of the site-local dates (the move into the idle status, and today per site)
        var ids = found.Select(x => x.Asset.Id).ToList();
        var events = ids.Count == 0 ? [] : await db.Set<AssetStatusEvent>().AsNoTracking().Where(e => ids.Contains(e.AssetId)).ToListAsync(ct);
        var byAsset = events.ToLookup(e => e.AssetId);
        var entries = found.Select(x => (x.Asset, x.Site, Into: IdleEntry(x.Asset, [.. byAsset[x.Asset.Id]]))).ToList();
        var pairs = entries.Where(x => x.Into is not null).Select(x => (x.Site, x.Into!.EffectiveAt)).ToList();
        var sinceDates = await R5Reads.LocalDatesOfAsync(db, pairs, ct);
        var todays = await R5Reads.LocalDatesAsync(db, [.. found.Select(x => x.Site)], clock.UtcNow, ct);
        var rows = new List<IdleAssetRow>();
        var n = 0;
        foreach (var (x, site, entry) in entries)
        {
            DateOnly? since = null;
            int? days = null;
            DateOnly? review = null;
            if (entry is not null)
            {
                if (sinceDates.TryGetValue(n, out var d) && todays.TryGetValue(site, out var today))
                {
                    since = entry.IdleSince ?? d; // Run 12 R4c (D-3): the recorded idle date, as on the detail and the gate
                    days = today.DayNumber - since.Value.DayNumber;
                    review = x.Status == AssetStatuses.Mothballed && entry.MothballIntervalDays is { } m ? d.AddDays(m) : null;
                }

                n++;
            }

            rows.Add(new IdleAssetRow(x.Id, x.ShortCode, x.Tag, x.Name, x.Status, site, since, days, review));
        }

        return new IdleAssetsView(rows);
    }

    internal static AssetRef Ref(Asset a, string path) => new(a.Id, a.ShortCode, a.Tag, a.Name, a.Status, a.LocationId, path);

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Set<AppUser>().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    internal async Task<IReadOnlyList<PackFlagOption>> AvailablePackFlagsAsync(Guid? siteId, CancellationToken ct)
    {
        var defs = await (from d in db.Set<PackFlagDefinition>()
                          join p in db.Set<Pack>() on d.PackId equals p.Id
                          where d.Active
                          orderby d.Name
                          select new { d.Code, d.Name, d.Meaning, PackCode = p.Code }).ToListAsync(ct);
        var result = new List<PackFlagOption>();
        foreach (var packCode in defs.Select(d => d.PackCode).Distinct())
        {
            if (!await packs.IsActiveAsync(packCode, siteId, ct)) continue;
            result.AddRange(defs.Where(d => d.PackCode == packCode).Select(d => new PackFlagOption(d.Code, d.Name, d.Meaning, d.PackCode)));
        }

        return result.OrderBy(x => x.Name).ToList();
    }

    /// <summary>AST-29: the asset's own rate in force today wins; otherwise the class rate; labelled as the customer's figure on screen.</summary>
    private async Task<DowntimeRateView> RateAsync(Asset a, CancellationToken ct)
    {
        var today = await BusinessDate.TodayAsync(db, ct);
        var rows = await db.Set<DowntimeCostRate>().Where(r => r.AppliesTo == "asset" && r.AssetId == a.Id).OrderByDescending(r => r.EffectiveFrom).ToListAsync(ct);
        var mine = rows.FirstOrDefault(r => r.EffectiveFrom <= today && (r.EffectiveTo == null || r.EffectiveTo > today));
        var classRate = await structure.ClassRateAsync(a.AssetClassId, today, ct);
        var names = await NamesAsync(rows.Select(r => r.UpdatedBy), ct);
        var effective = mine?.RatePerHour ?? classRate;
        var source = mine is not null ? "asset" : classRate is not null ? "class" : null;
        return new DowntimeRateView(mine?.RatePerHour, mine?.EffectiveFrom, classRate, effective, source,
            rows.Select(r => new DowntimeRateHistoryRow(r.RatePerHour, r.EffectiveFrom, r.EffectiveTo, r.Note, names.GetValueOrDefault(r.UpdatedBy, "Unknown"))).ToList());
    }

    private async Task<AssetPermissions> PermissionsAsync(Asset a, LocationFacts loc, RestrictionInfo restriction, CancellationToken ct)
    {
        var edit = await access.HasForSiteAsync(Areas.Assets, Actions.Edit, loc.SiteId, ct);
        var transfer = await access.HasForSiteAsync(Areas.Transfers, Actions.Create, loc.SiteId, ct);
        string? why = null;
        if (!edit) why = "Your role can view this asset but not change it.";
        else if (restriction.Restricted && !restriction.UserHoldsRole) why = RestrictionEvaluator.Message(restriction);
        else if (a.Status == AssetStatuses.Disposed) why = "A disposed asset is terminal and read only.";
        else if (a.Status == AssetStatuses.Retired) why = "Retired: reactivate with a reason to edit.";
        var canChange = edit && (!restriction.Restricted || restriction.UserHoldsRole);
        var live = AssetStatuses.IsLive(a.Status);
        return new AssetPermissions(
            CanEdit: canChange && live,
            CanChangeStatus: canChange && live,
            CanRetire: canChange && live,
            CanDispose: canChange && a.Status != AssetStatuses.Disposed,
            CanRequestTransfer: transfer && live,
            CanSetRate: canChange && live,
            CanSetFlags: canChange && live,
            CanReactivate: canChange && a.Status == AssetStatuses.Retired,
            ReadOnlyReason: why);
    }
}
