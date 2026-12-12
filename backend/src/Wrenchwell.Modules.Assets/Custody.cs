using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>Rule keys of the custody rule set (spec section 5; values are rule data, nothing hard-coded).</summary>
public static class CustodyRules
{
    public const string Set = RuleSets.Custody;
    public const string DefaultDueHours = "custody.default_due_hours";
    public const string MaxDueDays = "custody.max_due_days";
    public const string EscalationHours = "custody.overdue_escalation_hours";
    public const string ReminderEnabled = "custody.overdue_reminder_enabled";

    /// <summary>
    /// The value list of conditions (config list mechanism, fork F17), as matched against config_list.name_normalized. One
    /// source with <see cref="CustodyRecord.ConditionListName"/> (CO-R7-18 row 2), so the two names cannot drift.
    /// </summary>
    public static readonly string ConditionList = CustodyRecord.ConditionListName.ToLowerInvariant();
    public const string Damaged = "damaged";
    public const string Good = "good";

    // the limits of spec section 5 (rule storage has no limits column, so they are applied where the values are read)
    public static async Task<int> DefaultDueHoursAsync(RuleLookup rules, CancellationToken ct) => Math.Clamp(await rules.IntAsync(Set, DefaultDueHours, ct), 1, 2160);

    public static async Task<int> MaxDueDaysAsync(RuleLookup rules, CancellationToken ct) => Math.Clamp(await rules.IntAsync(Set, MaxDueDays, ct), 1, 365);

    public static async Task<int> EscalationHoursAsync(RuleLookup rules, CancellationToken ct) => Math.Clamp(await rules.IntAsync(Set, EscalationHours, ct), 1, 720);
}

/// <summary>
/// fn-ast-custody-guard (spec 4.6, D12): an asset with an open custody record cannot be retired, disposed, transferred
/// or moved to a non-portable class until it is checked in (409 asset_checked_out). Local: called from those paths only,
/// after their own checks and before any change; the shared edit checks are unchanged.
/// </summary>
public static class CustodyGuard
{
    public static async Task EnsureNotCheckedOutAsync(AppDbContext db, AssetAccess access, IEnumerable<Guid> assetIds, CancellationToken ct)
    {
        var ids = assetIds.Distinct().ToList();
        if (ids.Count == 0) return;
        var open = await (from r in db.Set<CustodyRecord>()
                          join u in db.Set<AppUser>() on r.HolderUserId equals u.Id
                          where ids.Contains(r.AssetId) && r.Status == CustodyStatuses.Out
                          select new { u.FullName, r.SiteId }).FirstOrDefaultAsync(ct);
        if (open is null) return;
        // CSE-R2-02 (spec 4.7): the holder is named only to people with custody.view at the record's site
        throw await access.HasForSiteAsync(Areas.Custody, Actions.View, open.SiteId, ct)
            ? new CodedException(409, CustodyCodes.AssetCheckedOut, $"This asset is checked out to {open.FullName} until it is checked in.")
            : new CodedException(409, CustodyCodes.AssetCheckedOut, "This asset is checked out and must be checked in first.");
    }

    /// <summary>Moving an out asset to a class that is not portable (spec 4.6).</summary>
    public static async Task EnsureClassChangeAllowedAsync(AppDbContext db, AssetAccess access, Guid assetId, Guid fromClassId, Guid toClassId, CancellationToken ct)
    {
        if (fromClassId == toClassId) return;
        if (await db.Set<AssetClass>().Where(c => c.Id == toClassId).Select(c => c.IsPortable).SingleOrDefaultAsync(ct)) return;
        await EnsureNotCheckedOutAsync(db, access, [assetId], ct);
    }

    /// <summary>Clearing the portable flag of a class that has open records (spec 4.6).</summary>
    public static async Task EnsurePortableCanBeClearedAsync(AppDbContext db, Guid classId, CancellationToken ct)
    {
        var open = await (from r in db.Set<CustodyRecord>()
                          join a in db.Set<Asset>() on r.AssetId equals a.Id
                          where a.AssetClassId == classId && r.Status == CustodyStatuses.Out
                          select r.Id).AnyAsync(ct);
        if (open) throw new CodedException(409, CustodyCodes.ClassHasOpenCustody, "Assets of this class are checked out. Check them in before the class stops being portable.");
    }
}

/// <summary>
/// Custody of portable assets and tools (AST-30, INV-29; spec sections 4 to 6 and 9). One record per check-out; the
/// database allows one open record per asset (ux_custody_open_asset); a returned record is frozen by trigger. Every
/// transition writes one audit event in the same unit of work. Scope: the record's site snapshot and custody grants at it.
/// </summary>
public sealed class CustodyService(
    AppDbContext db,
    IAuditWriter audit,
    AssetAccess access,
    IAccessEvaluator evaluator,
    IAssetStructureReader structure,
    AssetService assets,
    RuleLookup rules,
    INotifier notifier,
    IClock clock,
    IRefusalAudit ownUnitAudit)
{
    public const string RecordType = CustodyRecord.RecordType;

    /// <summary>The reason text of the status event a damaged check-in writes; history reads it back (outOfServiceSet).</summary>
    internal const string DamagedReason = "Damaged at custody check-in";

    // ------------------------------------------------------------------------------------------------ reads

    public async Task<CustodyPage> ListAsync(CustodyQuery q, CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Areas.Custody, Actions.View, ct);
        var rows = db.Set<CustodyRecord>().AsNoTracking();
        if (sites is not null) rows = rows.Where(r => sites.Contains(r.SiteId));
        var now = clock.UtcNow;
        switch ((q.Status ?? CustodyStatuses.Out).Trim().ToLowerInvariant())
        {
            case "overdue": rows = rows.Where(r => r.Status == CustodyStatuses.Out && (r.OverdueFlaggedAt != null || r.DueBackAt < now)); break;
            case "returned": rows = rows.Where(r => r.Status == CustodyStatuses.Returned); break;
            case "all": break;
            default: rows = rows.Where(r => r.Status == CustodyStatuses.Out); break;
        }

        if (q.Mine == true) rows = rows.Where(r => r.HolderUserId == access.ActorId);
        if (q.HolderId is { } h) rows = rows.Where(r => r.HolderUserId == h);
        if (q.AssetId is { } a) rows = rows.Where(r => r.AssetId == a);
        if (q.SiteId is { } s) rows = rows.Where(r => r.SiteId == s);
        if (q.ClassId is { } c) rows = rows.Where(r => db.Set<Asset>().Any(x => x.Id == r.AssetId && x.AssetClassId == c));
        if (q.ToolsOnly == true) rows = rows.Where(r => db.Set<Asset>().Any(x => x.Id == r.AssetId && db.Set<AssetClass>().Any(k => k.Id == x.AssetClassId && k.IsPortable)));
        if (q.DueBefore is { } d) rows = rows.Where(r => r.DueBackAt < d);

        var total = await rows.CountAsync(ct);
        var size = Math.Clamp(q.PageSize ?? 25, 1, 200);
        var page = Math.Max(q.Page ?? 1, 1);
        // CO-R7-18 row 3: a whitelisted sort key orders the list (id tiebreak, so paging is stable); an absent or unknown key keeps
        // the default order (never an error: the list read stays answerable for an old bookmark); an invalid dir is still a 422
        var sorts = ListSorts();
        var sortKey = q.Sort?.Trim();
        var sorted = !string.IsNullOrEmpty(sortKey) && sorts.Keys.Contains(sortKey) ? sorts.Apply(rows, new SortRequest(sortKey, q.Dir)) : null;
        var ordered = sorted ?? ((q.Status ?? "out").Equals("returned", StringComparison.OrdinalIgnoreCase)
            ? rows.OrderByDescending(r => r.CheckedInAt).ThenBy(r => r.Id)
            : rows.OrderByDescending(r => r.OverdueFlaggedAt != null || r.DueBackAt < now).ThenBy(r => r.DueBackAt).ThenBy(r => r.Id)); // overdue first
        var list = await ordered.Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new CustodyPage(await ViewsAsync(list, ct), total, page, size);
    }

    /// <summary>The custody list's sort keys (the item's JSON field names); holder and asset order by the names the list shows.</summary>
    private SortMap<CustodyRecord> ListSorts() => SortMap<CustodyRecord>.By(r => r.Id)
        .Key("holder", r => db.Set<AppUser>().Where(u => u.Id == r.HolderUserId).Select(u => u.FullName).FirstOrDefault())
        .Key("asset", r => db.Set<Asset>().Where(a => a.Id == r.AssetId).Select(a => a.Name).FirstOrDefault())
        .Key("dueBackAt", r => r.DueBackAt)
        .Key("checkedOutAt", r => r.CheckedOutAt);

    public async Task<CustodyRecordView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var r = await VisibleRecordAsync(id, ct);
        return (await ViewsAsync([r], ct))[0];
    }

    public async Task<IReadOnlyList<CustodyCondition>> ConditionsAsync(CancellationToken ct = default) =>
        await (from v in db.Set<ConfigListValue>()
               join l in db.Set<ConfigList>() on v.ListId equals l.Id
               where l.NameNormalized == CustodyRules.ConditionList && v.Active
               orderby v.SortOrder, v.Label
               select new CustodyCondition(v.Id, v.Code ?? v.Label, v.Label)).ToListAsync(ct);

    /// <summary>The scan landing: by short code or tag (a label carries the short code) or by asset id.</summary>
    public async Task<CustodyLookup> LookupAsync(string? code, Guid? assetId, CancellationToken ct = default)
    {
        Asset? asset = null;
        if (assetId is { } id) asset = await db.Set<Asset>().SingleOrDefaultAsync(a => a.Id == id, ct);
        else if (!string.IsNullOrWhiteSpace(code))
        {
            var c = code.Trim().ToUpperInvariant();
            var norm = AssetService.NormalizeTag(code.Trim());
            asset = await db.Set<Asset>().Where(a => a.ShortCode.ToUpper() == c || a.TagNormalized == norm) // label scans are case-insensitive
                .OrderBy(a => a.Status == AssetStatuses.Retired || a.Status == AssetStatuses.Disposed).FirstOrDefaultAsync(ct);
        }

        if (asset is null) throw new NotFoundException("Asset");
        var loc = await structure.LocationAsync(asset.LocationId, ct) ?? throw new NotFoundException("Asset");
        if (!await access.HasForSiteAsync(Areas.Custody, Actions.View, loc.SiteId, ct) && !await access.HasForSiteAsync(Areas.Custody, Actions.Create, loc.SiteId, ct))
        {
            throw new NotFoundException("Asset");
        }

        var cls = await db.Set<AssetClass>().AsNoTracking().SingleAsync(k => k.Id == asset.AssetClassId, ct);
        var open = await db.Set<CustodyRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.AssetId == asset.Id && r.Status == CustodyStatuses.Out, ct);
        string? reason = !cls.IsPortable ? CustodyCodes.NotPortable
            : !AssetStatuses.IsLive(asset.Status) || asset.Status == AssetStatuses.OutOfService ? CustodyCodes.AssetUnavailable
            : open is not null ? CustodyCodes.AlreadyOut : null;
        var (defaultDue, maxDue) = await DueDefaultsAsync(clock.UtcNow, ct);
        return new CustodyLookup(Summary(asset, cls, loc), cls.IsPortable, reason is null, reason, open is null ? null : (await ViewsAsync([open], ct))[0],
            defaultDue, maxDue, await access.HasForSiteAsync(Areas.Custody, Actions.Edit, loc.SiteId, ct));
    }

    public async Task<AssetCustodyView> ForAssetAsync(Guid assetId, CancellationToken ct = default)
    {
        var (asset, loc) = await assets.LoadAsync(assetId, ct);
        await access.EnsureAsync(Areas.Custody, Actions.View, loc.SiteId, "You cannot view custody at this site.", ct);
        var portable = await db.Set<AssetClass>().Where(k => k.Id == asset.AssetClassId).Select(k => k.IsPortable).SingleAsync(ct);
        var all = await db.Set<CustodyRecord>().AsNoTracking().Where(r => r.AssetId == assetId).OrderByDescending(r => r.CheckedOutAt).ToListAsync(ct);
        var views = await ViewsAsync(all, ct);
        return new AssetCustodyView(portable, views.FirstOrDefault(v => v.Status == CustodyStatuses.Out), views); // history: every record, newest first (the open one too)
    }

    /// <summary>The Out marker of the asset detail (spec 4.7: holder name only with custody.view at the site).</summary>
    public async Task<AssetCustodyMarker?> MarkerAsync(Guid assetId, Guid siteId, CancellationToken ct = default)
    {
        var r = await db.Set<CustodyRecord>().AsNoTracking().SingleOrDefaultAsync(x => x.AssetId == assetId && x.Status == CustodyStatuses.Out, ct);
        if (r is null) return null;
        string? holder = null;
        if (await access.HasForSiteAsync(Areas.Custody, Actions.View, siteId, ct))
        {
            holder = await db.Set<AppUser>().Where(u => u.Id == r.HolderUserId).Select(u => u.FullName).SingleOrDefaultAsync(ct);
        }

        return new AssetCustodyMarker(true, IsOverdue(r), r.CheckedOutAt, r.DueBackAt, holder, r.Id);
    }

    // ------------------------------------------------------------------------------------------------ T1 check-out

    public async Task<CustodyRecordView> CheckOutAsync(CheckOutRequest req, CancellationToken ct = default)
    {
        if (req.AssetId is null) throw new ValidationException("assetId", "Choose the asset.");
        var asset = await db.Set<Asset>().SingleOrDefaultAsync(a => a.Id == req.AssetId, ct) ?? throw new NotFoundException("Asset");
        var loc = await structure.LocationAsync(asset.LocationId, ct) ?? throw new NotFoundException("Asset");
        if (!await access.HasForSiteAsync(Areas.Assets, Actions.View, loc.SiteId, ct) && !await access.HasForSiteAsync(Areas.Custody, Actions.View, loc.SiteId, ct))
        {
            throw new NotFoundException("Asset");
        }

        if (!await access.HasForSiteAsync(Areas.Custody, Actions.Create, loc.SiteId, ct))
        {
            throw new CodedException(403, CustodyCodes.Forbidden, "You cannot check out items at this site.");
        }

        var me = access.ActorId;
        var holderId = req.HolderUserId ?? me;
        if (holderId != me && !await access.HasForSiteAsync(Areas.Custody, Actions.Edit, loc.SiteId, ct))
        {
            throw new CodedException(403, CustodyCodes.Forbidden, "You can check out items for yourself only.");
        }

        var cls = await db.Set<AssetClass>().SingleAsync(k => k.Id == asset.AssetClassId, ct);
        if (!cls.IsPortable) throw new CodedException(422, CustodyCodes.NotPortable, $"Assets of the class {cls.Name} cannot be checked out: the class is not portable.");
        if (!AssetStatuses.IsLive(asset.Status)) throw new CodedException(409, CustodyCodes.AssetUnavailable, "This asset is retired or disposed and cannot be checked out.");
        if (asset.Status == AssetStatuses.OutOfService) throw new CodedException(409, CustodyCodes.AssetUnavailable, "This asset is out of service and cannot be checked out.");
        await EnsureNotOutAsync(asset.Id, loc.SiteId, ct);

        var holder = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == holderId, ct);
        if (holder is null || holder.Status != "active" || holder.Id == SystemActor.Id
            || await evaluator.ForUserAsync(holder.Id, null, ct) is not { } holderAccess
            || !holderAccess.HasForSite(Areas.Assets, Actions.View, loc.SiteId)
            || !holderAccess.HasForSite(Areas.Custody, Actions.View, loc.SiteId)) // CR-04: the holder can see and return the item
        {
            throw new CodedException(422, CustodyCodes.HolderInvalid, "Choose an active person with access to this asset's site and to custody there.");
        }

        var now = clock.UtcNow;
        var (defaultDue, maxDue) = await DueDefaultsAsync(now, ct);
        var due = req.DueBackAt ?? defaultDue;
        if (due <= now) throw new CodedException(422, CustodyCodes.DueInPast, "Due back must be later than now.");
        if (due > maxDue) throw new CodedException(422, CustodyCodes.DueTooFar, $"Due back must be within {await CustodyRules.MaxDueDaysAsync(rules, ct)} days from now.");
        var condition = await ConditionAsync(req.ConditionOut ?? CustodyRules.Good, ct);
        var note = Note(req.ConditionOutNote, "conditionOutNote");
        await QualificationWarningAsync(asset, holder, loc.SiteId, req.AcknowledgmentReason, ct); // Run 12 R4 (SAF-36-AC3)

        var r = new CustodyRecord
        {
            OrgId = asset.OrgId, Id = Ids.New(), AssetId = asset.Id, HolderUserId = holder.Id, CheckedOutBy = me, SiteId = loc.SiteId, LocationOutId = asset.LocationId,
            CheckedOutAt = now, DueBackAt = due, ConditionOut = condition, ConditionOutNote = note, Status = CustodyStatuses.Out,
        };
        db.Add(r);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            // a concurrent check-out won the database index (ux_custody_open_asset)
            throw new CodedException(409, CustodyCodes.AlreadyOut, "This asset was just checked out by someone else.");
        }

        await audit.WriteAsync(new AuditEntry("assets.custody.checked_out", RecordType, r.Id, null,
            new { record_id = r.Id, asset_id = asset.Id, asset_short_code = asset.ShortCode, holder_id = holder.Id, checked_out_by = me, site_id = loc.SiteId, due_back_at = due, condition_out = condition, note },
            note, SiteId: loc.SiteId), ct);
        if (holder.Id != me)
        {
            await notifier.NotifyAsync(new NotifyRequest("custody_checked_out_for_you", [holder.Id],
                new Dictionary<string, string> { ["asset"] = asset.ShortCode, ["asset_name"] = asset.Name, ["due"] = Local(due, loc.SiteTimeZone), ["by"] = await NameAsync(me, ct), ["link"] = $"/assets/custody/{r.Id}/check-in" },
                RecordType, r.Id, $"custody_checked_out_for_you:{r.Id}"), ct);
        }

        return (await ViewsAsync([r], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ T4 check-in

    public async Task<CustodyRecordView> CheckInAsync(Guid id, CheckInRequest req, CancellationToken ct = default)
    {
        var r = await VisibleRecordAsync(id, ct, track: true);
        var me = access.ActorId;
        var party = r.HolderUserId == me || r.CheckedOutBy == me;
        var canEdit = await access.HasForSiteAsync(Areas.Custody, Actions.Edit, r.SiteId, ct);
        var canAdmin = await access.HasForSiteAsync(Areas.Custody, Actions.Administer, r.SiteId, ct);
        if (!party && !canEdit && !canAdmin) throw new CodedException(403, CustodyCodes.Forbidden, "Only the holder, the person who checked it out or a custody manager can check this in.");
        if (r.Status != CustodyStatuses.Out)
        {
            var by = r.CheckedInBy is { } b ? await NameAsync(b, ct) : "someone";
            throw new CodedException(409, CustodyCodes.NotOpen, $"This item was already checked in by {by} on {r.CheckedInAt:yyyy-MM-dd HH:mm} UTC.");
        }

        if (req.RowVersion != r.RowVersion) throw new ConcurrencyException();
        if (string.IsNullOrWhiteSpace(req.ConditionIn)) throw new CodedException(422, CustodyCodes.ConditionInvalid, "Choose the condition now.");
        var condition = await ConditionAsync(req.ConditionIn, ct);
        var note = Note(req.ConditionInNote, "conditionInNote");
        var reason = Clean(req.ReturnReason);
        if (reason is { Length: > 500 }) throw new ValidationException("returnReason", "Keep the reason to 500 characters.");
        if (!party && !canEdit && reason is null) throw new CodedException(422, CustodyCodes.ReasonRequired, "Give a reason: you are checking in an item on behalf of someone else.");
        var setOos = req.SetOutOfService == true;
        if (setOos && condition != CustodyRules.Damaged) throw new ValidationException("setOutOfService", "Only a damaged item can be taken out of service here.");
        if (setOos && !await access.HasForSiteAsync(Areas.Assets, Actions.Edit, r.SiteId, ct))
        {
            throw new CodedException(403, CustodyCodes.Forbidden, "Taking the asset out of service needs permission to edit assets at this site.");
        }

        var now = clock.UtcNow;
        r.Status = CustodyStatuses.Returned;
        r.CheckedInAt = now;
        r.CheckedInBy = me;
        r.ConditionIn = condition;
        r.ConditionInNote = note;
        r.ReturnReason = reason;
        await db.SaveChangesAsync(ct);
        var asset = await db.Set<Asset>().SingleAsync(a => a.Id == r.AssetId, ct);
        var oosSet = false;
        if (setOos && asset.Status != AssetStatuses.OutOfService && AssetStatuses.IsLive(asset.Status))
        {
            // the existing status change with its own event and audit, in the same unit of work (spec 4.4 T4)
            await assets.ChangeStatusAsync(asset.Id, new ChangeStatus(AssetStatuses.OutOfService, null, DamagedReason + (note is null ? string.Empty : $": {note}"), null, null, asset.RowVersion), ct);
            oosSet = true;
        }

        await audit.WriteAsync(new AuditEntry("assets.custody.checked_in", RecordType, r.Id, new { status = CustodyStatuses.Out },
            new
            {
                record_id = r.Id, asset_id = r.AssetId, asset_short_code = asset.ShortCode, holder_id = r.HolderUserId, site_id = r.SiteId, status = CustodyStatuses.Returned,
                condition_in = condition, duration = (now - r.CheckedOutAt).ToString(@"d\.hh\:mm"), duration_minutes = (int)(now - r.CheckedOutAt).TotalMinutes,
                out_of_service_set = oosSet, return_reason = reason, note,
            }, reason ?? note, SiteId: r.SiteId), ct);
        var view = (await ViewsAsync([r], ct))[0];
        return view with { OutOfServiceSet = oosSet };
    }

    // ------------------------------------------------------------------------------------------------ T2 change due

    public async Task<CustodyRecordView> ChangeDueAsync(Guid id, ChangeDueRequest req, CancellationToken ct = default)
    {
        var r = await VisibleRecordAsync(id, ct, track: true);
        var me = access.ActorId;
        var party = r.HolderUserId == me || r.CheckedOutBy == me;
        if (!party && !await access.HasForSiteAsync(Areas.Custody, Actions.Edit, r.SiteId, ct))
        {
            throw new CodedException(403, CustodyCodes.Forbidden, "Only the holder, the person who checked it out or a custody manager can change the due date.");
        }

        if (r.Status != CustodyStatuses.Out) throw new CodedException(409, CustodyCodes.NotOpen, "This item is already checked in.");
        if (req.RowVersion != r.RowVersion) throw new ConcurrencyException();
        var now = clock.UtcNow;
        if (req.DueBackAt is not { } due || due <= now) throw new CodedException(422, CustodyCodes.DueInPast, "Due back must be later than now.");
        var maxDays = await CustodyRules.MaxDueDaysAsync(rules, ct);
        if (due > r.CheckedOutAt.AddDays(maxDays)) throw new CodedException(422, CustodyCodes.DueTooFar, $"Due back must be within {maxDays} days of the check-out.");
        var reason = Clean(req.Reason);
        if (reason is { Length: > 500 }) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        if (!party && reason is null) throw new CodedException(422, CustodyCodes.ReasonRequired, "Give a reason: you are changing someone else's due date.");

        var old = r.DueBackAt;
        r.DueBackAt = due;
        if (r.OverdueFlaggedAt is not null && due > now)
        {
            r.OverdueFlaggedAt = null; // the new date is in the future: no longer overdue (T2)
            r.EscalatedAt = null;
            r.LastOverdueNoticeOn = null;
        }

        await db.SaveChangesAsync(ct);
        var asset = await db.Set<Asset>().AsNoTracking().SingleAsync(a => a.Id == r.AssetId, ct);
        await audit.WriteAsync(new AuditEntry("assets.custody.due_changed", RecordType, r.Id, new { due_back_at = old },
            new { record_id = r.Id, asset_id = r.AssetId, asset_short_code = asset.ShortCode, holder_id = r.HolderUserId, site_id = r.SiteId, old_due_back_at = old, new_due_back_at = due, reason },
            reason, SiteId: r.SiteId, FieldName: "due_back_at"), ct);
        if (r.HolderUserId != me)
        {
            var tz = await SiteZoneAsync(r.SiteId, ct);
            await notifier.NotifyAsync(new NotifyRequest("custody_due_changed", [r.HolderUserId],
                new Dictionary<string, string> { ["asset"] = asset.ShortCode, ["asset_name"] = asset.Name, ["old_due"] = Local(old, tz), ["new_due"] = Local(due, tz), ["by"] = await NameAsync(me, ct), ["link"] = $"/assets/custody/{r.Id}/check-in" },
                RecordType, r.Id, $"custody_due_changed:{r.Id}:{r.RowVersion}"), ct);
        }

        return (await ViewsAsync([r], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private const string CheckOutPoint = "checkout";
    private const string QualificationWarningCode = "qualification_warning"; // WorkOrderCodes.QualificationWarning (the Run 3 warning pattern, F540)
    private const int ReasonMax = 1000;

    /// <summary>
    /// Run 12 R4 (SAF-36-AC3; F505, F540, F775): the holder lacks a current qualification that a requirement row of the asset's class names at
    /// check-out: without a reason 409 qualification_warning (body warnings) with identity.qualificationwarning.shown in its own unit; with a
    /// reason the check-out goes on and the shown row carries the acknowledgment and the reason (one row with the reason). Never a block.
    /// </summary>
    private async Task QualificationWarningAsync(Asset asset, AppUser holder, Guid siteId, string? reason, CancellationToken ct)
    {
        var rows = await db.Set<QualificationRequirement>().AsNoTracking()
            .Where(r => r.RetiredAt == null && r.SubjectKind == "asset_class" && r.SubjectId == asset.AssetClassId).ToListAsync(ct);
        rows = [.. rows.Where(r => r.CheckAt.Contains(CheckOutPoint))];
        if (rows.Count == 0) return;
        var today = await Wrenchwell.Data.R5Reads.LocalDateAsync(db, siteId, clock.UtcNow, ct);
        var endedFloor = Wrenchwell.SharedKernel.QualificationEndedRule.CurrentEndedFloor(today); // Run 16 R3 (FX16-2): not held on the ended date
        var typeIds = rows.Select(r => r.QualificationTypeId).Distinct().ToList();
        var held = await db.Set<Qualification>().AsNoTracking().Where(q => q.UserId == holder.Id && typeIds.Contains(q.QualificationTypeId)).ToListAsync(ct);
        var names = await db.Set<QualificationType>().AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var warnings = new List<object>();
        foreach (var type in typeIds)
        {
            var mine = held.Where(q => q.QualificationTypeId == type && Wrenchwell.Modules.Identity.Contracts.QualificationHolding.NotWithdrawn.Contains(q.Status) /* Run 14 R6 (R6-1): suspended is not held */ && (q.EndedOn == null || q.EndedOn >= endedFloor)) /* Run 16 R3 (FX16-2): the shared QualificationEndedRule (exclusive) */.OrderByDescending(q => q.ExpiresOn).ToList();
            var current = mine.FirstOrDefault(q => (q.IssuedOn == null || q.IssuedOn <= today) && (q.ExpiresOn == null || q.ExpiresOn >= today));
            if (current is not null) continue;
            var expired = mine.FirstOrDefault();
            var name = names.GetValueOrDefault(type) ?? "Qualification";
            warnings.Add(new
            {
                userId = holder.Id, qualificationId = expired?.Id, typeName = name, status = expired is null ? "missing" : "expired", expiresOn = expired?.ExpiresOn,
                message = expired is null ? $"{holder.FullName} holds no {name} record." : $"{holder.FullName}'s {name} expired on {expired.ExpiresOn:yyyy-MM-dd}.",
            });
        }

        if (warnings.Count == 0) return;
        var text = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (text is { Length: > ReasonMax }) throw new ValidationException("acknowledgmentReason", $"Keep the reason to {ReasonMax} characters.");
        var entry = new AuditEntry(Wrenchwell.Modules.Identity.Contracts.ProcedureTrainingEvents.WarningShown, AssetService.RecordType, asset.Id, null,
            new { asset_id = asset.Id, user_id = holder.Id, check_at = CheckOutPoint, warnings, acknowledged = text is not null, override_reason = text }, text, SiteId: siteId);
        if (text is null)
        {
            await ownUnitAudit.WriteAsync(entry, ct);
            throw new CodedException(409, QualificationWarningCode,
                "Qualification warning: the holder's qualification for this asset is not current. Acknowledge it and give a reason to check out anyway.",
                new Dictionary<string, object?> { ["warnings"] = warnings });
        }

        await audit.WriteAsync(entry, ct);
    }

    private async Task EnsureNotOutAsync(Guid assetId, Guid siteId, CancellationToken ct)
    {
        var open = await db.Set<CustodyRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.AssetId == assetId && r.Status == CustodyStatuses.Out, ct);
        if (open is null) return;
        var tz = await SiteZoneAsync(siteId, ct);
        var detail = await access.HasForSiteAsync(Areas.Custody, Actions.View, siteId, ct)
            ? $"This asset is already checked out to {await NameAsync(open.HolderUserId, ct)} since {Local(open.CheckedOutAt, tz)}."
            : "This asset is already checked out.";
        throw new CodedException(409, CustodyCodes.AlreadyOut, detail);
    }

    private async Task<CustodyRecord> VisibleRecordAsync(Guid id, CancellationToken ct, bool track = false)
    {
        var q = track ? db.Set<CustodyRecord>() : db.Set<CustodyRecord>().AsNoTracking();
        var r = await q.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Custody record");
        if (!await access.HasForSiteAsync(Areas.Custody, Actions.View, r.SiteId, ct)) throw new NotFoundException("Custody record");
        return r;
    }

    private async Task<(DateTimeOffset Default, DateTimeOffset Max)> DueDefaultsAsync(DateTimeOffset now, CancellationToken ct)
    {
        var hours = await CustodyRules.DefaultDueHoursAsync(rules, ct);
        var days = await CustodyRules.MaxDueDaysAsync(rules, ct);
        var d = now.AddHours(hours);
        var quarter = TimeSpan.FromMinutes(15).Ticks;
        var rounded = new DateTimeOffset((d.UtcTicks + quarter - 1) / quarter * quarter, TimeSpan.Zero); // up to the next quarter hour (spec 6.1)
        return (rounded, now.AddDays(days));
    }

    private async Task<string> ConditionAsync(string code, CancellationToken ct)
    {
        var c = code.Trim().ToLowerInvariant();
        var ok = await (from v in db.Set<ConfigListValue>()
                        join l in db.Set<ConfigList>() on v.ListId equals l.Id
                        where l.NameNormalized == CustodyRules.ConditionList && v.Active && v.Code == c
                        select v.Id).AnyAsync(ct);
        if (!ok) throw new CodedException(422, CustodyCodes.ConditionInvalid, "Choose a condition from the list.");
        return c;
    }

    private static string? Note(string? note, string field)
    {
        var n = Clean(note);
        if (n is { Length: > 500 }) throw new ValidationException(field, "Keep the note to 500 characters.");
        return n;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private bool IsOverdue(CustodyRecord r) => r.Status == CustodyStatuses.Out && (r.OverdueFlaggedAt is not null || r.DueBackAt < clock.UtcNow);

    private async Task<string> NameAsync(Guid userId, CancellationToken ct) =>
        await db.Set<AppUser>().Where(u => u.Id == userId).Select(u => u.FullName).SingleOrDefaultAsync(ct) ?? "someone";

    private async Task<string> SiteZoneAsync(Guid siteId, CancellationToken ct) =>
        await db.Set<Site>().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleOrDefaultAsync(ct) ?? "UTC";

    /// <summary>An instant in the site's zone with the zone named (spec common behaviour 5).</summary>
    public static string Local(DateTimeOffset at, string timeZone)
    {
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
            return $"{TimeZoneInfo.ConvertTime(at, tz):yyyy-MM-dd HH:mm} ({timeZone})";
        }
        catch (TimeZoneNotFoundException)
        {
            return $"{at.UtcDateTime:yyyy-MM-dd HH:mm} (UTC)";
        }
    }

    private static CustodyAssetSummary Summary(Asset a, AssetClass cls, LocationFacts loc) =>
        new(a.Id, a.ShortCode, a.Tag, a.Name, cls.Name, loc.SiteId, loc.SiteName, loc.SiteTimeZone, loc.Path, a.Status);

    private async Task<IReadOnlyList<CustodyRecordView>> ViewsAsync(IReadOnlyList<CustodyRecord> records, CancellationToken ct)
    {
        if (records.Count == 0) return [];
        var assetIds = records.Select(r => r.AssetId).Distinct().ToList();
        var siteIds = records.Select(r => r.SiteId).Distinct().ToList();
        var userIds = records.SelectMany(r => new[] { r.HolderUserId, r.CheckedOutBy, r.CheckedInBy ?? Guid.Empty }).Distinct().ToList();
        var assetRows = await (from a in db.Set<Asset>().AsNoTracking()
                               join k in db.Set<AssetClass>() on a.AssetClassId equals k.Id
                               where assetIds.Contains(a.Id)
                               select new { a.Id, a.ShortCode, a.Tag, a.Name, ClassName = k.Name }).ToDictionaryAsync(x => x.Id, ct);
        var siteRows = await (from s in db.Set<Site>().AsNoTracking() join n in db.Set<LocationNode>() on s.Id equals n.Id where siteIds.Contains(s.Id) select new { s.Id, n.Name, s.TimeZone }).ToDictionaryAsync(x => x.Id, ct);
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(x => x.Id, x => x.FullName, ct);
        var me = access.ActorId;
        var now = clock.UtcNow;
        // outOfServiceSet of a returned damaged record: the asset's status event written by that check-in (same unit of work,
        // same person, the custody reason text), so no extra column is needed
        var damaged = records.Where(r => r.Status == CustodyStatuses.Returned && r.ConditionIn == CustodyRules.Damaged && r.CheckedInAt is not null).ToList();
        var oos = new HashSet<Guid>();
        if (damaged.Count > 0)
        {
            var damagedAssets = damaged.Select(r => r.AssetId).Distinct().ToList();
            var events = await db.Set<AssetStatusEvent>().AsNoTracking()
                .Where(e => damagedAssets.Contains(e.AssetId) && e.ToStatus == AssetStatuses.OutOfService && e.ReasonText != null && e.ReasonText.StartsWith(DamagedReason))
                .Select(e => new { e.AssetId, e.CreatedBy, e.CreatedAt }).ToListAsync(ct);
            foreach (var r in damaged)
            {
                if (events.Any(e => e.AssetId == r.AssetId && e.CreatedBy == r.CheckedInBy && (e.CreatedAt - r.CheckedInAt!.Value).Duration() < TimeSpan.FromMinutes(2))) oos.Add(r.Id);
            }
        }

        var views = new List<CustodyRecordView>(records.Count);
        var perSite = new Dictionary<Guid, (bool View, bool Edit)>();
        foreach (var r in records)
        {
            if (!perSite.TryGetValue(r.SiteId, out var rights))
            {
                rights = (await access.HasForSiteAsync(Areas.Custody, Actions.View, r.SiteId, ct), await access.HasForSiteAsync(Areas.Custody, Actions.Edit, r.SiteId, ct)
                    || await access.HasForSiteAsync(Areas.Custody, Actions.Administer, r.SiteId, ct));
                perSite[r.SiteId] = rights;
            }

            var a = assetRows[r.AssetId];
            var s = siteRows.TryGetValue(r.SiteId, out var site) ? site : null;
            var open = r.Status == CustodyStatuses.Out;
            var overdue = open && (r.OverdueFlaggedAt is not null || r.DueBackAt < now);
            var party = r.HolderUserId == me || r.CheckedOutBy == me;
            views.Add(new CustodyRecordView(r.Id, r.AssetId, a.ShortCode, a.Tag, a.Name, a.ClassName, r.SiteId, s?.Name ?? string.Empty, s?.TimeZone ?? "UTC",
                r.HolderUserId, rights.View ? names.GetValueOrDefault(r.HolderUserId) : null, r.CheckedOutBy, rights.View ? names.GetValueOrDefault(r.CheckedOutBy) : null,
                r.CheckedOutAt, r.DueBackAt, r.ConditionOut, r.ConditionOutNote, r.Status, overdue, r.OverdueFlaggedAt,
                overdue ? Math.Max(0, (int)Math.Floor((now - r.DueBackAt).TotalDays)) : null,
                r.CheckedInAt, r.CheckedInBy, r.CheckedInBy is { } ib && rights.View ? names.GetValueOrDefault(ib) : null, r.ConditionIn, r.ConditionInNote, r.ReturnReason,
                r.Status == CustodyStatuses.Returned ? oos.Contains(r.Id) : null,
                r.HolderUserId == me, open && (party || rights.Edit), open && (party || rights.Edit), r.RowVersion));
        }

        return views;
    }
}
