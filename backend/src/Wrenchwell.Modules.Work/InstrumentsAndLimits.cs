using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 9 R6 readings by instrument (PEN-45-AC1, AC6; SAF-45a to c; contract R6Support T6). GET /instruments/{assetId}/readings lists the readings
/// that named the instrument in a site-local date range (at most 366 days): work order step readings, and the insert-only inspection readings
/// copied from them at completion (listed once, as the inspection reading). An addendum that corrected a closed order's instrument keeps both
/// facts: the original instrument's row is marked amended and the corrected instrument lists the reading with the addendum's reason. Only
/// readings of orders the caller may view are listed; an instrument the caller cannot see (another site or organization, an external account)
/// is the unknown-asset 404.
/// </summary>
public sealed class InstrumentReadingService(AppDbContext db, WorkAccess access, IActorContext actor, IClock clock)
{
    public const int MaxRangeDays = 366;
    private const int PageSize = 200;
    private const int DefaultDays = 30;

    public async Task<InstrumentReadingList> ReadingsAsync(Guid assetId, DateOnly? from, DateOnly? to, int? page, CancellationToken ct = default)
    {
        var asset = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => new { a.Id, a.LocationId }).SingleOrDefaultAsync(ct)
                    ?? throw new NotFoundException("Asset");
        var site = await R5Reads.SiteOfLocationAsync(db, asset.LocationId, ct) ?? throw new NotFoundException("Asset");
        if (!access.IsSystem)
        {
            if (await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct)) throw new NotFoundException("Asset");
            if (!await access.HasForSiteAsync(Areas.Assets, Actions.View, site, ct)) throw new NotFoundException("Asset");
        }

        var end = to ?? await R5Reads.LocalDateAsync(db, site, clock.UtcNow, ct);
        var start = from ?? end.AddDays(-DefaultDays);
        if (start > end) throw new CodedException(422, WorkR6Codes.RangeInvalid, "The start date is after the end date.");
        if (end.DayNumber - start.DayNumber > MaxRangeDays) throw new CodedException(422, WorkR6Codes.RangeTooLong, $"Choose a range of at most {MaxRangeDays} days.");
        var p = Math.Max(1, page ?? 1);
        var key = assetId.ToString("D");
        // Run 9 R6-FIX (R6-7, F7): the caller's site filter and the page are applied in SQL (a hidden row never takes a page slot)
        var sites = await access.SitesAsync(Areas.WorkOrders, Actions.View, ct);
        var allSites = sites is null;
        var siteIds = sites?.ToArray() ?? [];
        var skip = (long)(p - 1) * PageSize;
        var take = PageSize + 1;
        var rows = await db.Database.SqlQuery<ReadingRow>($"""
            SELECT x.* FROM (
              SELECT s.id AS "ReadingId", 'work_order_step' AS "Source", w.id AS "WorkOrderId", w.number AS "WorkOrderNumber", w.site_id AS "SiteId", s.label AS "StepName",
                     s.value_text AS "Value", s.unit AS "Unit", coalesce(s.occurred_at, s.recorded_at) AS "OccurredAt",
                     to_char(coalesce(s.occurred_at, s.recorded_at) AT TIME ZONE st.time_zone, 'YYYY-MM-DD HH24:MI') AS "OccurredAtLocal",
                     (coalesce(s.occurred_at, s.recorded_at) AT TIME ZONE st.time_zone)::date AS "LocalDay",
                     CASE WHEN s.value_number IS NULL THEN NULL ELSE NOT s.out_of_tolerance END AS "InTolerance", u.full_name AS "PerformerName",
                     s.instrument_reason AS "InstrumentReason",
                     EXISTS (SELECT 1 FROM app.work_order_addendum a WHERE a.target_kind = 'step' AND a.target_id = s.id AND a.field_name = 'instrument_asset_id') AS "Amended"
              FROM app.work_order_step s JOIN app.work_order w ON w.id = s.work_order_id JOIN app.site st ON st.id = w.site_id LEFT JOIN app.app_user u ON u.id = s.completed_by
              WHERE s.instrument_asset_id = {assetId} AND s.occurred_at IS NOT NULL AND NOT EXISTS (SELECT 1 FROM app.inspection_reading r WHERE r.step_id = s.id)
              UNION ALL
              SELECT r.id, 'inspection_reading', w.id, w.number, w.site_id, r.label, r.value_text, r.unit, coalesce(s.occurred_at, r.created_at),
                     to_char(coalesce(s.occurred_at, r.created_at) AT TIME ZONE st.time_zone, 'YYYY-MM-DD HH24:MI'),
                     (coalesce(s.occurred_at, r.created_at) AT TIME ZONE st.time_zone)::date, r.in_tolerance, u.full_name, r.instrument_reason,
                     EXISTS (SELECT 1 FROM app.work_order_addendum a WHERE a.target_kind = 'step' AND a.target_id = s.id AND a.field_name = 'instrument_asset_id')
              FROM app.inspection_reading r JOIN app.work_order_step s ON s.id = r.step_id JOIN app.work_order w ON w.id = s.work_order_id JOIN app.site st ON st.id = w.site_id
                   LEFT JOIN app.app_user u ON u.id = s.completed_by
              WHERE r.instrument_asset_id = {assetId}
              UNION ALL
              SELECT s.id, 'work_order_step', w.id, w.number, w.site_id, s.label, s.value_text, s.unit, coalesce(s.occurred_at, s.recorded_at),
                     to_char(coalesce(s.occurred_at, s.recorded_at) AT TIME ZONE st.time_zone, 'YYYY-MM-DD HH24:MI'),
                     (coalesce(s.occurred_at, s.recorded_at) AT TIME ZONE st.time_zone)::date,
                     CASE WHEN s.value_number IS NULL THEN NULL ELSE NOT s.out_of_tolerance END, u.full_name, a.reason, false
              FROM app.work_order_addendum a JOIN app.work_order_step s ON s.id = a.target_id JOIN app.work_order w ON w.id = s.work_order_id JOIN app.site st ON st.id = w.site_id
                   LEFT JOIN app.app_user u ON u.id = s.completed_by
              WHERE a.target_kind = 'step' AND a.field_name = 'instrument_asset_id' AND a.new_value = {key} AND s.occurred_at IS NOT NULL
                AND s.instrument_asset_id IS DISTINCT FROM {assetId}
                AND a.seq = (SELECT max(a2.seq) FROM app.work_order_addendum a2 WHERE a2.work_order_id = a.work_order_id AND a2.target_id = a.target_id AND a2.field_name = a.field_name)
            ) x
            WHERE x."LocalDay" BETWEEN {start} AND {end} AND ({allSites} OR x."SiteId" = ANY({siteIds}))
            ORDER BY x."OccurredAt" DESC, x."ReadingId"
            OFFSET {skip} LIMIT {take}
            """).ToListAsync(ct);
        var items = rows;
        var hasMore = items.Count > PageSize;
        if (hasMore) items.RemoveAt(PageSize);
        return new InstrumentReadingList(assetId, [.. items.Select(r => new InstrumentReadingView(r.ReadingId, r.Source, r.WorkOrderId, r.WorkOrderNumber, r.StepName, r.Value, r.Unit,
            r.OccurredAtLocal, r.InTolerance, r.PerformerName, r.InstrumentReason, r.Amended))], p, hasMore);
    }

    /// <summary>One reading row of the union (EF Core unmapped query type; column aliases are the property names).</summary>
    public sealed class ReadingRow
    {
        public Guid ReadingId { get; set; }
        public string Source { get; set; } = default!;
        public Guid WorkOrderId { get; set; }
        public string WorkOrderNumber { get; set; } = default!;
        public Guid SiteId { get; set; }
        public string StepName { get; set; } = default!;
        public string? Value { get; set; }
        public string? Unit { get; set; }
        public DateTimeOffset OccurredAt { get; set; }
        public string OccurredAtLocal { get; set; } = default!;
        public DateOnly LocalDay { get; set; }
        public bool? InTolerance { get; set; }
        public string? PerformerName { get; set; }
        public string? InstrumentReason { get; set; }
        public bool Amended { get; set; }
    }
}

/// <summary>
/// Run 9 R6 limit sets (PEN-44, AM-24; contract R6Support T5; checklists.administer on every route). A limit set gives the minimum and maximum
/// of a limit key from an asset class or a pack (pack content as data); a number step naming the key copies the limits at work order creation
/// (the step's own limits win). A stored set never changes: an update retires the old row and inserts a new one in one transaction (the
/// "A change applies to work orders created after the change." note), and a set retires with a reason. The unit must match the unit of every
/// published template step naming the key (422 limit_unit_mismatch). Audited checklists.limitset.created, .updated (old and new limits), .retired.
/// </summary>
public sealed class LimitSetService(AppDbContext db, IAuditWriter audit, WorkAccess access, IActorContext actor, IClock clock)
{
    private const string Entity = "Limit set";
    private const int CitationMax = 500;
    private const int ReasonMax = 1000;

    public async Task<LimitSetList> ListAsync(Guid? assetClassId, string? limitKey, CancellationToken ct = default)
    {
        await EnsurePersonOrSystemAsync(ct);
        var q = db.Set<ChecklistLimitSet>().AsNoTracking().Where(l => l.RetiredAt == null);
        if (assetClassId is { } c) q = q.Where(l => l.AssetClassId == c);
        if (Clean(limitKey) is { } k) q = q.Where(l => l.LimitKey == k);
        var rows = await q.OrderBy(l => l.LimitKey).ThenBy(l => l.SourceKind).ThenBy(l => l.Id).Take(500).ToListAsync(ct);
        return new LimitSetList(await ViewsAsync(rows, ct), WorkR6Codes.LimitChangeNote);
    }

    public async Task<LimitSetView> GetAsync(Guid id, CancellationToken ct = default)
    {
        await EnsurePersonOrSystemAsync(ct);
        var row = await db.Set<ChecklistLimitSet>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw NotFound();
        return (await ViewsAsync([row], ct))[0];
    }

    public async Task<LimitSetView> CreateAsync(SaveLimitSet req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsurePersonOrSystemAsync(ct);
        var kind = Clean(req.SourceKind);
        if (kind is not (R6Values.LimitSourceClass or R6Values.LimitSourcePack)) throw new ValidationException("sourceKind", "Choose asset_class or pack.");
        var key = Clean(req.LimitKey);
        if (key is null || !System.Text.RegularExpressions.Regex.IsMatch(key, "^[a-z][a-z0-9_]{0,79}$"))
            throw new ValidationException("limitKey", "Use lower-case letters, digits and underscores (start with a letter).");
        Guid? cls = null;
        string? pack = null;
        if (kind == R6Values.LimitSourceClass)
        {
            cls = req.AssetClassId ?? throw new ValidationException("assetClassId", "Choose the asset class.");
            if (!await db.Set<AssetClass>().AsNoTracking().AnyAsync(c => c.Id == cls, ct)) throw new ValidationException("assetClassId", "Choose an asset class of this organization.");
        }
        else
        {
            pack = Clean(req.PackCode) ?? throw new ValidationException("packCode", "Choose the pack.");
            if (!await db.Set<Pack>().AsNoTracking().AnyAsync(p => p.Code == pack, ct)) throw new ValidationException("packCode", "Choose a registered pack.");
        }

        var effective = req.EffectiveFrom ?? throw new ValidationException("effectiveFrom", "Enter the date the limits apply from.");
        await CheckLimitsAsync(key, req.MinValue, req.MaxValue, req.UnitValueId, ct);
        var citation = Clean(req.Citation);
        if (citation is { Length: > CitationMax }) throw new ValidationException("citation", $"Keep the citation to {CitationMax} characters.");
        if (await db.Set<ChecklistLimitSet>().AsNoTracking().AnyAsync(l => l.RetiredAt == null && l.SourceKind == kind && l.LimitKey == key && l.AssetClassId == cls && l.PackCode == pack, ct))
            throw new ConflictException("A live limit set already exists for this source and key. Update it instead.");
        var row = new ChecklistLimitSet
        {
            Id = Ids.New(), SourceKind = kind!, AssetClassId = cls, PackCode = pack, LimitKey = key, MinValue = req.MinValue, MaxValue = req.MaxValue, UnitValueId = req.UnitValueId,
            EffectiveFrom = effective, Citation = citation,
        };
        db.Add(row);
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkR6Events.LimitSetCreated, WorkR6EntityTypes.LimitSet, row.Id, null, Payload(row)), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    /// <summary>PUT /checklists/limit-sets/{id} (PEN-44-AC3, AC7): the old row is retired and the NEW row answered (both in one transaction).</summary>
    public async Task<LimitSetView> UpdateAsync(Guid id, UpdateLimitSet req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsurePersonOrSystemAsync(ct);
        var old = await db.Set<ChecklistLimitSet>().SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw NotFound();
        if (old.RetiredAt is not null) throw new ConflictException("This limit set is retired. Create a new one.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != old.RowVersion) throw new ConcurrencyException((await ViewsAsync([old], ct))[0]);
        var effective = req.EffectiveFrom ?? throw new ValidationException("effectiveFrom", "Enter the date the new limits apply from.");
        var now = clock.UtcNow;
        // Run 9 R6-FIX (R6-1, F1): the old set retires now, so a replacement effective after today (at the site furthest behind) would leave orders
        // created before that date with no limits: refused, and the old set stays live and unchanged
        var today = await db.Database.SqlQuery<DateOnly?>($"SELECT min(({now.ToUniversalTime()} AT TIME ZONE s.time_zone)::date) AS \"Value\" FROM app.site s").SingleAsync(ct)
                    ?? DateOnly.FromDateTime(now.UtcDateTime);
        if (effective > today) throw new CodedException(422, WorkR6Codes.LimitEffectiveFuture, WorkR6Codes.LimitEffectiveFutureText);
        await CheckLimitsAsync(old.LimitKey, req.MinValue, req.MaxValue, req.UnitValueId, ct);
        var citation = Clean(req.Citation);
        if (citation is { Length: > CitationMax }) throw new ValidationException("citation", $"Keep the citation to {CitationMax} characters.");
        old.RetiredAt = now;
        old.RetiredBy = Me;
        old.RetireReason = "Replaced by an update";
        await SaveAsync(ct);
        var row = new ChecklistLimitSet
        {
            Id = Ids.New(), SourceKind = old.SourceKind, AssetClassId = old.AssetClassId, PackCode = old.PackCode, LimitKey = old.LimitKey, MinValue = req.MinValue,
            MaxValue = req.MaxValue, UnitValueId = req.UnitValueId, EffectiveFrom = effective, Citation = citation, ReplacesId = old.Id,
        };
        db.Add(row);
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkR6Events.LimitSetUpdated, WorkR6EntityTypes.LimitSet, row.Id, Payload(old),
            new { replaces_id = old.Id, source_kind = row.SourceKind, asset_class_id = row.AssetClassId, pack_code = row.PackCode, limit_key = row.LimitKey, min_value = row.MinValue,
                max_value = row.MaxValue, unit_value_id = row.UnitValueId, effective_from = row.EffectiveFrom, citation = row.Citation }), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    public async Task<LimitSetView> RetireAsync(Guid id, RetireLimitSet req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsurePersonOrSystemAsync(ct);
        var row = await db.Set<ChecklistLimitSet>().SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw NotFound();
        if (row.RetiredAt is not null) throw new ConflictException("This limit set is already retired.");
        var reason = Clean(req.Reason) ?? throw new ValidationException("reason", "Give a reason.");
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        row.RetiredAt = clock.UtcNow;
        row.RetiredBy = Me;
        row.RetireReason = reason;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkR6Events.LimitSetRetired, WorkR6EntityTypes.LimitSet, row.Id, new { retired_at = (DateTimeOffset?)null },
            new { limit_key = row.LimitKey, retired_at = row.RetiredAt, reason }, reason), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>PEN-44-AC4: a minimum, a maximum or both (min never above max); the unit matches every published template step naming the key.</summary>
    private async Task CheckLimitsAsync(string key, decimal? min, decimal? max, Guid? unit, CancellationToken ct)
    {
        if ((min is null && max is null) || (min is { } lo && max is { } hi && lo > hi)) throw new CodedException(422, WorkR6Codes.LimitRangeInvalid, WorkR6Codes.LimitRangeText);
        if (unit is { } u && !await db.Set<ConfigListValue>().AsNoTracking().AnyAsync(v => v.Id == u, ct)) throw new ValidationException("unitValueId", "Choose a unit from the Meter unit list.");
        var stepUnits = await (from s in db.Set<ChecklistTemplateStep>().AsNoTracking()
                               join v in db.Set<ChecklistTemplateVersion>().AsNoTracking() on s.VersionId equals v.Id
                               where s.LimitKey == key && s.RemovedAt == null && v.State == ChecklistVersionStates.Published
                               select s.UnitId).Distinct().ToListAsync(ct);
        if (unit is { } given && stepUnits.Any(x => x is { } su && su != given)) throw new CodedException(422, WorkR6Codes.LimitUnitMismatch, WorkR6Codes.LimitUnitText);
    }

    private static object Payload(ChecklistLimitSet r) => new
    {
        source_kind = r.SourceKind, asset_class_id = r.AssetClassId, pack_code = r.PackCode, limit_key = r.LimitKey, min_value = r.MinValue, max_value = r.MaxValue,
        unit_value_id = r.UnitValueId, effective_from = r.EffectiveFrom, citation = r.Citation,
    };

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: R6Values.LimitLiveUnique })
        {
            throw new ConflictException("Another change of this limit set was saved at the same moment. Reload and try again.");
        }
    }

    private async Task<List<LimitSetView>> ViewsAsync(IReadOnlyList<ChecklistLimitSet> rows, CancellationToken ct)
    {
        var classIds = rows.Where(r => r.AssetClassId != null).Select(r => r.AssetClassId!.Value).Distinct().ToList();
        var classes = await db.Set<AssetClass>().AsNoTracking().Where(c => classIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var unitIds = rows.Where(r => r.UnitValueId != null).Select(r => r.UnitValueId!.Value).Distinct().ToList();
        var units = await db.Set<ConfigListValue>().AsNoTracking().Where(v => unitIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        return [.. rows.Select(r => new LimitSetView(r.Id, r.SourceKind, r.AssetClassId, r.AssetClassId is { } c ? classes.GetValueOrDefault(c) : null, r.PackCode, r.LimitKey,
            r.MinValue, r.MaxValue, r.UnitValueId, r.UnitValueId is { } u ? units.GetValueOrDefault(u) : null, r.EffectiveFrom, r.RetiredAt, r.Citation, r.ReplacesId, r.RowVersion))];
    }

    /// <summary>R4/R5 S1 scoping: an external account (sign-only or external read) never reads or writes limit sets (the unknown-id 404).</summary>
    private async Task EnsurePersonOrSystemAsync(CancellationToken ct)
    {
        if (!access.IsSystem && await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct)) throw NotFound();
    }

    private static CodedException NotFound() => new(404, WorkR6Codes.LimitSetNotFound, "The record was not found.");

    private Guid Me => actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
