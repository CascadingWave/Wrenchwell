using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations;
using Wrenchwell.Modules.Healthcare.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Healthcare;

/// <summary>
/// Run 13b R2 (HCF-28, HR14, F1509): the impairment board (open and restored) and history (closed) rows, ONE row builder for both sources, the
/// dedicated routes and the export. Elapsed and "over limit" are computed at read from the stored instants (never the stored clock status,
/// never receipt time). Filters are applied in the source (the runner has no column filters for a pack source): siteId, buildingId (location
/// subtree), systemAssetId, from and to (start date, site-local), overLimit, noResponse. Read under RLS and the site set given.
/// </summary>
public sealed class ImpairmentRows(AppDbContext db, IClock clock, HealthcareTypeScope scope)
{
    /// <summary>Review fix (FX2-E): true when a read of this request hit the bound (accumulates across the reads of one run).</summary>
    public bool Truncated { get; private set; }

    public const int MaxRecords = 5000;

    public static readonly PackRowColumn[] Columns =
    [
        new("recordId", "Record", "text"), new("number", "Record title", "text"), new("site", "Site", "text"), new("building", "Building or portion", "text"),
        new("system", "System", "text"), new("startAt", "Shut down at", "text"), new("elapsedMinutes", "Elapsed (minutes)", "number"), new("status", "Status", "text"),
        new("overLimit", "More than the limit", "bool"), new("internalLimitPassed", "Internal limit passed", "bool"), new("response", "Response recorded", "text"),
        new("noResponseRecorded", "Limit passed with no response recorded", "bool"), new("restoredAt", "Restored at", "text"), new("closedAt", "Closed at", "text"), new("signedBy", "Restoration verified by", "text"),
        new("late", "Entered late", "bool"),
    ];

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, PackRowFilter filter, bool closed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (await scope.HidesAsync(HcfR2Codes.Impairment, ct)) return []; // Gate 4 fix (CSE-1)
        var q = from r in db.Set<PackRecord>().AsNoTracking()
                join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                where t.Code == HcfR2Codes.Impairment && (closed ? r.ClosedAt != null : r.ClosedAt == null)
                select r;
        if (Guid.TryParse(filter.Text("siteid"), out var site)) q = q.Where(r => r.SiteId == site);
        if (Guid.TryParse(filter.Text("systemassetid"), out var system)) q = q.Where(r => r.AssetId == system);
        if (Guid.TryParse(filter.Text("buildingid"), out var building))
        {
            var under = db.Set<LocationClosure>().AsNoTracking().Where(c => c.AncestorId == building).Select(c => c.DescendantId);
            q = q.Where(r => r.LocationNodeId != null && under.Contains(r.LocationNodeId.Value));
        }

        // review fix (FX2-E): the caller's site set is part of the query, before the bound; the bound is reported (Truncated)
        var siteList = sites?.ToList();
        if (siteList is not null) q = q.Where(r => siteList.Contains(r.SiteId));
        var rows = await q.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Take(MaxRecords + 1).ToListAsync(ct);
        Truncated |= rows.Count > MaxRecords;
        if (rows.Count > MaxRecords) rows = rows[..MaxRecords];
        var ids = rows.Select(r => r.Id).ToList();
        var responses = await db.Set<PackRecordEntry>().AsNoTracking()
            .Where(e => ids.Contains(e.PackRecordId) && e.EntryKind == HcfR2Codes.EntryResponse && e.Status == "recorded").ToListAsync(ct);
        var names = await db.Set<LocationNode>().AsNoTracking().Where(n => rows.Select(r => r.SiteId).Contains(n.Id) || rows.Select(r => r.LocationNodeId).Contains(n.Id))
            .ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var assets = await db.Set<Asset>().AsNoTracking().Where(a => rows.Select(r => r.AssetId).Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Tag + " " + a.Name, ct);
        var signers = await db.Set<RecordSignature>().AsNoTracking().Where(sig => sig.PackRecordId != null && ids.Contains(sig.PackRecordId.Value))
            .Select(sig => new { RecordId = sig.PackRecordId!.Value, sig.SignerNamePrinted, Meaning = sig.MeaningLabel ?? sig.Meaning }).ToListAsync(ct); // Run 15 R1 (REC-07): name with meaning
        var zones = await db.Set<Site>().AsNoTracking().Where(s => rows.Select(r => r.SiteId).Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.TimeZone, ct);
        var now = clock.UtcNow;
        var result = new List<JsonObject>();
        var overOnly = Bool(filter.Text("overlimit"));
        var noResponseOnly = Bool(filter.Text("noresponse"));
        foreach (var r in rows)
        {
            var f = await PackRecordVehicles.EffectiveFieldsAsync(db, r.Id, r.Fields, ct);
            var start = ImpairmentService.Instant(f.GetValueOrDefault("start_at")) ?? r.CreatedAt;
            var startLocal = Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(start, zones.GetValueOrDefault(r.SiteId) ?? "UTC");
            if (filter.From is { } from && startLocal < from) continue;
            if (filter.To is { } to && startLocal > to) continue;
            var restored = ImpairmentService.Instant(f.GetValueOrDefault("restored_at"));
            var limit = ImpairmentService.Int(f.GetValueOrDefault("limit_hours_applied")) ?? 0;
            if (limit <= 0) continue;
            // final-head review nit: one record with a restoration before its start never fails the board; it reads 0 elapsed and OVER the limit
            // (fail closed: flagged for a person to look at), never silently within it
            var e = restored is { } rAt && rAt < start
                ? new ImpairmentElapsedMath.Elapsed(0, 0, true)
                : ImpairmentService.WithStoredOverLimit(ImpairmentElapsedMath.Compute(start, restored, now, limit), f);
            var internalHours = ImpairmentService.Int(f.GetValueOrDefault("internal_limit_hours"));
            var response = responses.Where(x => x.PackRecordId == r.Id).OrderBy(x => x.Seq).LastOrDefault();
            var responseValue = response is null ? (restored is not null && !e.OverLimit ? HcfR2Codes.DerivedNotRequired : null)
                : ImpairmentService.Json(response.Fields).GetValueOrDefault("choice");
            var noResponse = e.OverLimit && response is null;
            if (overOnly is { } o && e.OverLimit != o) continue;
            if (noResponseOnly is { } nr && noResponse != nr) continue;
            result.Add(new JsonObject
            {
                ["recordId"] = r.Id.ToString("D"), ["number"] = r.Title, ["site"] = names.GetValueOrDefault(r.SiteId),
                ["building"] = r.LocationNodeId is { } loc ? names.GetValueOrDefault(loc) : null,
                ["system"] = r.AssetId is { } a ? assets.GetValueOrDefault(a) : f.GetValueOrDefault("system_label"), ["startAt"] = ImpairmentService.Iso(start),
                ["elapsedMinutes"] = e.ElapsedMinutes, ["status"] = r.Status, ["overLimit"] = e.OverLimit,
                ["internalLimitPassed"] = internalHours is { } ih && e.ElapsedSeconds > (long)ih * 3600, ["response"] = responseValue, ["noResponseRecorded"] = noResponse,
                ["restoredAt"] = restored is { } rs ? ImpairmentService.Iso(rs) : null, ["closedAt"] = r.ClosedAt is { } c ? ImpairmentService.Iso(c) : null, ["late"] = r.LateEntry,
                ["signedBy"] = signers.FirstOrDefault(x => x.RecordId == r.Id)?.SignerNamePrinted,
                ["signedMeaning"] = signers.FirstOrDefault(x => x.RecordId == r.Id)?.Meaning, // Run 15 R1 (REC-07-AC3): additive, the meaning beside the name
            });
        }

        return result;
    }

    private static bool? Bool(string? v) => v is null ? null : bool.TryParse(v, out var b) ? b : null;
}

/// <summary>Run 13b R2 (HCF-28): report source pack_hcf_impairment_board (open and restored impairments).</summary>
public sealed class ImpairmentBoardRows(ImpairmentRows rows) : IPackRowSource, IPackRowSourceFiltered, IPackRowSourceExport, IPackRowSourceTruncation
{
    public bool Truncated => rows.Truncated;

    public (string Area, string Action) ExportPermission => (Areas.Healthcare, Actions.Export);

    public string Source => "pack_hcf_impairment_board";

    public IReadOnlyList<PackRowColumn> Columns => ImpairmentRows.Columns;

    public (string Area, string Action) Permission => (Areas.Healthcare, Actions.View);

    public Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default) =>
        rows.RowsAsync(sites, new PackRowFilter(null, null, null, new Dictionary<string, string>()), false, ct);

    public Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, PackRowFilter filter, CancellationToken ct = default) => rows.RowsAsync(sites, filter, false, ct);
}

/// <summary>Run 13b R2 (HCF-28): report source pack_hcf_impairment_history (closed impairments).</summary>
public sealed class ImpairmentHistoryRows(ImpairmentRows rows) : IPackRowSource, IPackRowSourceFiltered, IPackRowSourceExport, IPackRowSourceTruncation
{
    public bool Truncated => rows.Truncated;

    public (string Area, string Action) ExportPermission => (Areas.Healthcare, Actions.Export);

    public string Source => "pack_hcf_impairment_history";

    public IReadOnlyList<PackRowColumn> Columns => ImpairmentRows.Columns;

    public (string Area, string Action) Permission => (Areas.Healthcare, Actions.View);

    public Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default) =>
        rows.RowsAsync(sites, new PackRowFilter(null, null, null, new Dictionary<string, string>()), true, ct);

    public Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, PackRowFilter filter, CancellationToken ct = default) => rows.RowsAsync(sites, filter, true, ct);
}

/// <summary>Run 13b R2 (HCF-26-AC3): report source pack_hcf_prompt_dismissals (each dismissed prompt with its reason; facts only).</summary>
public sealed class PromptDismissalRows(AppDbContext db, HealthcareTypeScope scope) : IPackRowSource, IPackRowSourceTruncation
{
    public bool Truncated { get; private set; }

    public string Source => "pack_hcf_prompt_dismissals";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("recordId", "Record", "text"), new("asset", "Asset", "text"), new("workOrderId", "Work order", "text"), new("statusEventId", "Out-of-service event", "text"),
        new("reason", "Reason", "text"), new("dismissedBy", "Dismissed by", "text"), new("dismissedAt", "Dismissed at", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.Healthcare, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        if (await scope.HidesAsync(HcfR2Codes.PromptDismissal, ct)) return []; // Gate 4 fix (CSE-1)
        // review fix (FX2-E): the caller's site set before the bound; the bound is reported (Truncated)
        var siteList = sites?.ToList();
        var rows = await (from r in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                          where t.Code == HcfR2Codes.PromptDismissal && (siteList == null || siteList.Contains(r.SiteId))
                          orderby r.CreatedAt descending
                          select r).Take(ImpairmentRows.MaxRecords + 1).ToListAsync(ct);
        Truncated = rows.Count > ImpairmentRows.MaxRecords;
        if (Truncated) rows = rows[..ImpairmentRows.MaxRecords];
        var assets = await db.Set<Asset>().AsNoTracking().Where(a => rows.Select(r => r.AssetId).Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Tag + " " + a.Name, ct);
        var people = await db.Set<AppUser>().AsNoTracking().Where(u => rows.Select(r => r.CreatedBy).Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return [.. rows.Select(r =>
        {
            var f = ImpairmentService.Json(r.Fields);
            return new JsonObject
            {
                ["recordId"] = r.Id.ToString("D"), ["asset"] = r.AssetId is { } a ? assets.GetValueOrDefault(a) : null, ["workOrderId"] = f.GetValueOrDefault("work_order_id"),
                ["statusEventId"] = f.GetValueOrDefault("status_event_id"), ["reason"] = f.GetValueOrDefault("reason"), ["dismissedBy"] = people.GetValueOrDefault(r.CreatedBy),
                ["dismissedAt"] = ImpairmentService.Iso(r.CreatedAt),
            };
        })];
    }
}

/// <summary>
/// Run 13b R2 (HCF-26, HR13): the prompt at the source of a shutdown, accepted (an impairment opened ONCE per source: source_ref
/// prompt:&lt;work order or status event&gt;) or dismissed with a reason (a non-regulated dismissal record, reported; the roles the licensee
/// named are told). A person's act: a rule cannot dismiss (403, audited). Never blocks the start or the status change (D4).
/// </summary>
public sealed class ImpairmentPrompts(AppDbContext db, HealthcareAccess access, ImpairmentService impairments, IKeyedPackRecords keyed, IAuditWriter audit,
    Wrenchwell.Modules.Notifications.Contracts.INotifier notifier, IClock clock, IAccessEvaluator evaluator)
{
    public async Task<ImpairmentView> AcceptAsync(AcceptImpairmentPrompt req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync("prompt.accept", req.AssetId ?? Guid.Empty, ct);
        var (asset, site, location, source) = await SourceAsync(req.AssetId, req.WorkOrderId, req.StatusEventId, ct);
        var key = "prompt:" + PromptKey(source);
        // HCF-26-AC2 (review fix FX2): a double tap answers the same record and is audited once (the created flag of the keyed open, never read-then-act)
        var (view, created) = await impairments.OpenWithFlagAsync(new OpenImpairment(site, req.LocationNodeId ?? location, asset, null, req.StartAt, req.Reason, null, null, null),
            source, key, ct);
        if (created) await audit.WriteAsync(new AuditEntry(HcfR2Events.PromptAccepted, "pack_record", view.Id, null, new { source, asset_id = asset }, null, SiteId: site), ct);
        return view;
    }

    public async Task<Guid> DismissAsync(DismissImpairmentPrompt req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync("prompt.dismiss", req.AssetId ?? Guid.Empty, ct);
        var (asset, site, _, source) = await SourceAsync(req.AssetId, req.WorkOrderId, req.StatusEventId, ct);
        var reason = req.Reason?.Trim();
        if (reason is null || reason.Length < 10 || reason.Length > 500) throw new ValidationException("reason", "Say why no impairment is opened, in 10 to 500 characters.");
        var made = await keyed.GetOrCreateAsync(new KeyedPackRecordRequest(HcfR2Codes.PromptDismissal, site, asset, "Impairment prompt dismissed", new Dictionary<string, string?>
        {
            ["work_order_id"] = req.WorkOrderId?.ToString("D"), ["status_event_id"] = req.StatusEventId?.ToString("D"), ["reason"] = reason,
        }, "dismissal:" + source), ct);
        if (made.Created)
        {
            await audit.WriteAsync(new AuditEntry(HcfR2Events.PromptDismissed, "pack_record", made.Id, null, new { source, asset_id = asset }, reason, SiteId: site), ct);
            // HCF-26-AC3: the roles the licensee named are told (nobody when the setting is unset); one notice per dismissal record
            var to = await NamedRoleRecipients.HoldersAsync(db, access.PackCode, site, "healthcare.prompt_dismiss_notify_roles", clock.UtcNow, ct, evaluator);
            if (to.Count > 0)
                await notifier.NotifyAsync(new Wrenchwell.Modules.Notifications.Contracts.NotifyRequest(DismissedNotice, to,
                    new Dictionary<string, string> { ["source"] = source }, "pack_record", made.Id, $"hcf_prompt_dismissed:{made.Id:D}"), ct);
        }
        return made.Id;
    }

    public const string DismissedNotice = "hcf_prompt_dismissed";

    /// <summary>Spec 4.4: the source key of an accepted prompt is prompt:&lt;work order id&gt; (or prompt:&lt;status event id&gt;).</summary>
    private static string PromptKey(string source) => source.StartsWith("work_order:", StringComparison.Ordinal) ? source["work_order:".Length..] : source[(source.LastIndexOf(':') + 1)..];

    /// <summary>The asset (visible, at a site where the pack is on, the caller holding healthcare.create there) and the source key; a foreign id is the unknown 404.</summary>
    private async Task<(Guid Asset, Guid Site, Guid Location, string Source)> SourceAsync(Guid? assetId, Guid? workOrderId, Guid? statusEventId, CancellationToken ct)
    {
        if (assetId is not { } id) throw new ValidationException("assetId", "Name the asset of the prompt.");
        var asset = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Asset");
        var site = await (from c in db.Set<LocationClosure>().AsNoTracking() join s in db.Set<Site>().AsNoTracking() on c.AncestorId equals s.Id
                          where c.DescendantId == asset.LocationId select (Guid?)s.Id).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Asset");
        try
        {
            await access.EnsureVisibleAsync(site, ct);
        }
        catch (NotFoundException)
        {
            throw new NotFoundException("Asset");
        }

        await access.EnsureVerbAsync(Actions.Create, site, ct);
        string source;
        if (workOrderId is { } wo)
        {
            if (!await db.Set<WorkOrder>().AsNoTracking().AnyAsync(w => w.Id == wo && w.SiteId == site, ct)) throw new NotFoundException("WorkOrder");
            source = "work_order:" + wo.ToString("D");
        }
        else if (statusEventId is { } se) source = "out_of_service:" + id.ToString("D") + ":" + se.ToString("D");
        else throw new ValidationException("workOrderId", "Name the work order or the out-of-service event of the prompt.");
        return (id, site, asset.LocationId, source);
    }
}

/// <summary>Formatting used by the board (minutes as whole numbers).</summary>
internal static class BoardText
{
    public static string Minutes(long m) => m.ToString(CultureInfo.InvariantCulture);
}
