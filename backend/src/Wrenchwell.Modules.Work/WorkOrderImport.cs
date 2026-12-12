using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;
using T = Wrenchwell.Modules.Work.Contracts.WorkOrderTransitions;

namespace Wrenchwell.Modules.Work;

/// <summary>One historical order, validated and resolved by the import template (Run 3 R7a F130).</summary>
internal sealed record ImportedOrder(
    string LegacyNumber, string Title, string? Description, Guid SiteId, Guid LocationId, ConfigListValue Type, WorkOrderTypeSetting Setting, ConfigListValue Priority,
    string FinalStatus, IReadOnlyList<Asset> Assets, DateOnly? RequestedAt, DateOnly? CompletedAt, DateOnly? ClosedAt, decimal? TotalCost, Guid BatchId, string BatchNumber);

/// <summary>
/// The historical import of Closed (or Cancelled) work orders (Run 3 R7a: WOM-44; Functional Spec Work Orders v1 section 7.11; F130,
/// F132) through the import framework (PLT-31), template kind work_orders v1. Permission imports.create plus work_orders.import (spec
/// 7.11; the entry's work_orders.administer is overruled - finding), and work_orders.import at the site of every row. An asset not
/// found in the importer's sites is a row error (no catch-all asset is created). The duplicate key is legacy_number: a number already
/// imported is warned about at staging and the row is refused (skipped with skip bad rows). Text is stored as written; files handed
/// back are formula-neutral (the framework's error file). A committed batch is never undone: records are never deleted; a correction
/// is an addendum. The file header "assets" is read as asset_short_codes (alias; finding).
/// </summary>
public sealed class WorkOrderImportTemplate(AppDbContext db, WorkOrderService orders, IAuditWriter audit, ILogger<WorkOrderImportTemplate> log)
    : IImportTemplate, IImportColumnAliases, IImportStagingCheck, IImportBatchObserver
{
    public const string Kind = "work_orders";
    private const string RecordType = "work_order";
    private const int TitleMin = 3;
    private const int TitleMax = 200;
    private const int DescriptionMax = 4000;
    private const int LegacyMax = 100;
    private const decimal CostMax = 999_999_999_999.99m; // numeric(14,2)
    private const string DateFormat = "yyyy-MM-dd";

    public string TargetKind => Kind;

    public int Version => 1;

    public int ImportOrder => 70;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("legacy_number", true, "The order's number in the old system; a number already imported is skipped (duplicate key).", "OLD-10234"),
        new("title", true, "What was done (3 to 200 characters).", "Replaced pump seal"),
        new("description", false, "More detail (up to 4000 characters).", null),
        new("asset_short_codes", false, "Short codes of the assets worked on, separated by ;. Every asset must exist in your sites.", "CWP-01;CWP-02"),
        new("location", true, "The location's name; left empty, the first asset's location is used.", "Pump room"),
        new("type", true, "Work order type code (or label), for example corrective.", "corrective"),
        new("priority", true, "Work order priority code (or label), for example routine.", "routine"),
        new("final_status", true, "closed or cancelled.", "closed"),
        new("requested_at", false, "When the work was requested (yyyy-mm-dd).", "2025-03-01"),
        new("completed_at", false, "When the work was completed (yyyy-mm-dd).", "2025-03-02"),
        new("closed_at", false, "When the order was closed (yyyy-mm-dd).", "2025-03-03"),
        new("total_cost", false, "The order's total cost in USD, stored as one other-cost line \"Imported total\".", "125.50"),
    ];

    public IReadOnlyDictionary<string, string> ColumnAliases { get; } = new Dictionary<string, string>(StringComparer.Ordinal) { ["assets"] = "asset_short_codes" };

    public (string Area, string Action) Permission => (Areas.WorkOrders, Actions.Import);

    private static string? Value(IReadOnlyDictionary<string, string?> values, string column) =>
        values.TryGetValue(column, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        var legacy = Value(values, "legacy_number");
        var errors = new List<ImportMessage>();
        var title = Value(values, "title");
        var description = Value(values, "description");
        if (legacy is null) errors.Add(new("legacy_number", "The legacy number is required."));
        else if (legacy.Length > LegacyMax) errors.Add(new("legacy_number", $"Keep the legacy number to {LegacyMax} characters."));
        if (title is null) errors.Add(new("title", "The title is required."));
        else if (title.Length is < TitleMin or > TitleMax) errors.Add(new("title", $"Use {TitleMin} to {TitleMax} characters for the title."));
        if (description is { Length: > DescriptionMax }) errors.Add(new("description", $"Keep the description to {DescriptionMax} characters."));
        var status = Value(values, "final_status")?.ToLowerInvariant();
        if (status is not (S.Closed or S.Cancelled)) errors.Add(new("final_status", "The final status is closed or cancelled."));
        var requested = Date(values, "requested_at", errors);
        var completed = Date(values, "completed_at", errors);
        var closed = Date(values, "closed_at", errors);
        if (completed is { } c && closed is { } cl && c > cl) errors.Add(new("completed_at", "The completed date is after the closed date."));
        if (requested is { } r && (completed ?? closed) is { } done && r > done) errors.Add(new("requested_at", "The requested date is after the work was done."));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var (col, d) in new[] { ("requested_at", requested), ("completed_at", completed), ("closed_at", closed) })
        {
            if (d > today) errors.Add(new(col, "A historical date cannot be in the future."));
        }

        decimal? total = null;
        if (Value(values, "total_cost") is { } costText)
        {
            if (!decimal.TryParse(costText, NumberStyles.Number, CultureInfo.InvariantCulture, out var cost) || cost < 0 || cost > CostMax || decimal.Round(cost, 2) != cost)
            {
                errors.Add(new("total_cost", $"'{costText}' is not an amount in USD (0 or more, at most two decimals)."));
            }
            else total = cost;
        }

        var typeText = Value(values, "type");
        var priorityText = Value(values, "priority");
        if (typeText is null) errors.Add(new("type", "The work order type is required."));
        if (priorityText is null) errors.Add(new("priority", "The priority is required."));
        if (errors.Count > 0) return ImportRowOutcome.Fail(legacy, [.. errors]);

        var type = await ListValueAsync(WorkOrderLists.Type, typeText!, ct);
        var setting = type is null ? null : await db.Set<WorkOrderTypeSetting>().AsNoTracking().SingleOrDefaultAsync(s => s.TypeValueId == type.Id, ct);
        if (type is null) errors.Add(new("type", $"No work order type '{typeText}'."));
        else if (setting is null) errors.Add(new("type", $"The type '{typeText}' has no closeout level yet. An administrator sets it under work order types."));
        var priority = await ListValueAsync(WorkOrderLists.Priority, priorityText!, ct);
        if (priority is null) errors.Add(new("priority", $"No work order priority '{priorityText}'."));
        if (await db.Set<WorkOrder>().AnyAsync(w => w.LegacyNumber == legacy, ct))
        {
            errors.Add(new("legacy_number", $"Legacy number {legacy} is already imported; the row is skipped (records are never imported twice)."));
        }

        // assets by short code, each in a site where the importer may import work orders (no existence hint across sites)
        var assets = new List<Asset>();
        foreach (var code in (Value(values, "asset_short_codes") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var upper = code.ToUpperInvariant();
            var asset = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.ShortCode.ToUpper() == upper, ct);
            var site = asset is null ? (Guid?)null : await orders.SiteOfLocationAsync(asset.LocationId, ct);
            if (asset is null || site is null || !await orders.Access.HasForSiteAsync(Areas.WorkOrders, Actions.Import, site.Value, ct))
            {
                errors.Add(new("asset_short_codes", $"No asset with short code {code} in your sites."));
                continue;
            }

            assets.Add(asset);
        }

        if (errors.Count > 0) return ImportRowOutcome.Fail(legacy, [.. errors]);

        // the location: the named one in the importer's sites, else the first asset's
        Guid locationId;
        if (Value(values, "location") is { } locationName)
        {
            var normalized = locationName.ToLowerInvariant();
            var candidates = await db.Set<LocationNode>().AsNoTracking().Where(n => n.NameNormalized == normalized || n.Name.ToLower() == normalized).Select(n => n.Id).ToListAsync(ct);
            var allowed = new List<Guid>();
            foreach (var id in candidates)
            {
                if (await orders.SiteOfLocationAsync(id, ct) is { } s && await orders.Access.HasForSiteAsync(Areas.WorkOrders, Actions.Import, s, ct)) allowed.Add(id);
            }

            if (allowed.Count == 0) return ImportRowOutcome.Fail(legacy, new ImportMessage("location", $"No location named {locationName} in your sites."));
            if (allowed.Count > 1) return ImportRowOutcome.Fail(legacy, new ImportMessage("location", $"More than one location is named {locationName}; leave it empty to use the asset's location."));
            locationId = allowed[0];
        }
        else if (assets.Count > 0)
        {
            locationId = assets[0].LocationId;
        }
        else
        {
            return ImportRowOutcome.Fail(legacy, new ImportMessage("location", "Give the location, or at least one asset whose location is used."));
        }

        var siteId = (await orders.SiteOfLocationAsync(locationId, ct))!.Value;
        foreach (var a in assets)
        {
            if (await orders.SiteOfLocationAsync(a.LocationId, ct) != siteId)
            {
                return ImportRowOutcome.Fail(legacy, new ImportMessage("asset_short_codes", $"Asset {a.ShortCode} is not at the order's site."));
            }
        }

        var id2 = await orders.InsertImportedAsync(new ImportedOrder(legacy!, title!, description, siteId, locationId, type!, setting!, priority!, status!, assets,
            requested, completed, closed, total, context.BatchId, context.BatchNumber), ct);
        return new ImportRowOutcome(ImportOutcomes.Created, RecordType, id2, legacy, []);
    }

    /// <summary>WOM-44 AC4: legacy numbers of the file that are already imported, warned about at staging (the rows are skipped).</summary>
    public async Task<IReadOnlyList<string>> StagingWarningsAsync(IReadOnlyList<IReadOnlyDictionary<string, string?>> rows, CancellationToken ct = default)
    {
        var keys = rows.Select(r => Value(r, "legacy_number")).Where(k => k is not null).Select(k => k!).Distinct(StringComparer.Ordinal).ToList();
        if (keys.Count == 0) return [];
        var existing = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.LegacyNumber != null && keys.Contains(w.LegacyNumber)).Select(w => w.LegacyNumber!).ToListAsync(ct);
        var inFile = keys.Count < rows.Count(r => Value(r, "legacy_number") is not null);
        var warnings = new List<string>();
        if (existing.Count > 0)
        {
            var shown = string.Join(", ", existing.Order(StringComparer.Ordinal).Take(10));
            warnings.Add($"{existing.Count} legacy number(s) are already imported and will be skipped: {shown}{(existing.Count > 10 ? ", ..." : string.Empty)}.");
        }

        if (inFile) warnings.Add("Some legacy numbers appear more than once in this file; only the first is imported.");
        return warnings;
    }

    /// <summary>WOM-44 AC1: one workorders.import.completed per committed batch, with the counts and the file name (never the rows).</summary>
    public async Task CommittedAsync(ImportBatchCommitted batch, CancellationToken ct = default)
    {
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ImportCompleted, "import_batch", batch.BatchId, null, new
        {
            batch_number = batch.BatchNumber, file_name = batch.FileName, created = batch.Created, errors = batch.Errors, unchanged = batch.Unchanged,
            skip_bad_rows = batch.SkipBadRows,
        }, "Historical work orders imported"), ct);
        log.LogInformation("Historical work order import {BatchId} committed: {Created} created, {Errors} not imported", batch.BatchId, batch.Created, batch.Errors);
    }

    public Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default) =>
        Task.FromResult<string?>("Imported work orders are kept as history and are never deleted; correct one with an addendum.");

    public Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default) =>
        throw new ConflictException("Imported work orders are kept as history and are never deleted; correct one with an addendum.");

    private async Task<ConfigListValue?> ListValueAsync(string list, string text, CancellationToken ct)
    {
        var name = list.Trim().ToLowerInvariant();
        var t = text.Trim().ToLowerInvariant();
        var hits = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                          join l in db.Set<ConfigList>() on v.ListId equals l.Id
                          where l.OwningArea == WorkOrderLists.Area && l.NameNormalized == name && (v.Code.ToLower() == t || v.Label.ToLower() == t)
                          select v).ToListAsync(ct);
        return hits.FirstOrDefault(v => string.Equals(v.Code, text.Trim(), StringComparison.OrdinalIgnoreCase)) ?? (hits.Count == 1 ? hits[0] : null);
    }

    private static DateOnly? Date(IReadOnlyDictionary<string, string?> values, string column, List<ImportMessage> errors)
    {
        if (Value(values, column) is not { } text) return null;
        if (DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        errors.Add(new(column, $"'{text}' is not a date (use yyyy-mm-dd)."));
        return null;
    }
}

public sealed partial class WorkOrderService
{
    /// <summary>The site (root of the location tree) of a location, or null when the location is not found.</summary>
    internal async Task<Guid?> SiteOfLocationAsync(Guid locationId, CancellationToken ct) =>
        (await SitesOfLocationsAsync([locationId], ct)).TryGetValue(locationId, out var site) ? site : null;

    /// <summary>
    /// The historical import's write (F130, F132; the DBE's write order in M043, inside the import's row savepoint): (1) the order with
    /// every column final (Closed or Cancelled, imported, source import, KPI-excluded, the sealed_regulated snapshot, legacy number,
    /// times, cost columns, number and QR code minted) in its own SaveChanges; (2) the asset lines and one other-cost line "Imported
    /// total"; (3) the status event (from none, transition import, actor kind import); (4) the audit. Never an UPDATE of the order after
    /// (1) and never a closeout round or a signature: an imported order is unsigned and labelled "Imported".
    /// </summary>
    internal async Task<Guid> InsertImportedAsync(ImportedOrder o, CancellationToken ct)
    {
        var now = clock.UtcNow;
        static DateTimeOffset At(DateOnly d) => new(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var closed = o.FinalStatus == S.Closed;
        var completedAt = o.CompletedAt is { } c ? At(c) : (DateTimeOffset?)null;
        var closedAt = o.ClosedAt is { } cl ? At(cl) : closed ? completedAt ?? now : (DateTimeOffset?)null;
        var me = actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;
        var number = await numbering.NextAsync(WorkOrderLists.NumberingAppliesTo, null, ct);
        var typeFlag = o.Type.Code == CloseoutLevels.SafetyCritical || o.Setting.CloseoutLevel == CloseoutLevels.SafetyCritical;

        // (1) the order, every column final
        var w = new WorkOrder
        {
            Id = Ids.New(), Number = number, Title = o.Title, Description = o.Description, SiteId = o.SiteId, LocationId = o.LocationId, TypeId = o.Type.Id,
            CloseoutLevel = o.Setting.CloseoutLevel, PriorityId = o.Priority.Id, Status = o.FinalStatus, SafetyFlag = o.Assets.Any(a => a.SafetyCritical) || typeFlag,
            PlannedWork = o.Setting.PlannedDefault, Source = WorkOrderSources.Import, Imported = true, KpiExcluded = true, LegacyNumber = o.LegacyNumber,
            QrCode = NewQrCode(), FirstCompletedAt = completedAt, LastCompletedAt = completedAt, FirstClosedAt = closed ? closedAt : null, LastClosedAt = closed ? closedAt : null,
            OtherCost = o.TotalCost, TotalCost = o.TotalCost, CostFrozenAt = o.TotalCost is not null ? closedAt ?? now : null,
            SealedRegulated = closed ? o.Setting.CloseoutLevel == CloseoutLevels.RegulatedInspection || o.Setting.Regulated : null,
        };
        db.Add(w);
        await db.SaveChangesAsync(ct);

        // (2) the asset lines and the one "Imported total" line (allowed only inside the inserting transaction: M043 exception e)
        var seq = 0;
        foreach (var a in o.Assets)
        {
            db.Add(new WorkOrderAsset { Id = Ids.New(), WorkOrderId = w.Id, AssetId = a.Id, Sequence = ++seq, EquipmentIdentifier = a.Tag, AssetSafetySnapshot = a.SafetyCritical });
        }

        if (o.TotalCost is { } total)
        {
            var category = await ImportedCostCategoryAsync(ct);
            db.Add(new WorkOrderOtherCost
            {
                Id = Ids.New(), WorkOrderId = w.Id, Description = "Imported total", CategoryId = category, AmountUsd = total, OccurredAt = closedAt ?? now, RecordedAt = now,
                EnteredBy = me,
            });
        }

        await db.SaveChangesAsync(ct);

        // (3) the status event: from none, by the import
        var occurred = closedAt ?? completedAt ?? (o.RequestedAt is { } r ? At(r) : now);
        db.Add(new WorkOrderStatusEvent
        {
            Id = Ids.New(), WorkOrderId = w.Id, FromStatus = null, ToStatus = w.Status, Transition = T.Import, OccurredAt = occurred, RecordedAt = now,
            ActorUserId = actor.ActorKind == ActorKind.User ? actor.ActorId : null, ActorKind = "import", Source = actor.Source,
        });
        await db.SaveChangesAsync(ct);

        // (4) the audit
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.Imported, WorkEntityTypes.WorkOrder, w.Id, null, new
        {
            number = w.Number, legacy_number = w.LegacyNumber, status = w.Status, imported = true, kpi_excluded = true, source = w.Source, type_code = o.Type.Code,
            priority_code = o.Priority.Code, site_id = w.SiteId, location_id = w.LocationId, asset_ids = o.Assets.Select(a => a.Id).ToArray(),
            requested_at = o.RequestedAt, completed_at = completedAt, closed_at = w.FirstClosedAt, total_cost = o.TotalCost, sealed_regulated = w.SealedRegulated,
            batch_id = o.BatchId, batch_number = o.BatchNumber, signed = false,
        }, "Historical import: imported, unsigned", SiteId: w.SiteId), ct);
        return w.Id;
    }

    /// <summary>The "Other cost category" value the imported total is filed under: "other" when it exists, else the first active value.</summary>
    private async Task<Guid> ImportedCostCategoryAsync(CancellationToken ct)
    {
        var name = WorkOrderLists.OtherCostCategory.ToLowerInvariant();
        var values = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                            join l in db.Set<ConfigList>() on v.ListId equals l.Id
                            where l.OwningArea == WorkOrderLists.Area && l.NameNormalized == name
                            orderby v.SortOrder
                            select new { v.Id, v.Code, v.Active }).ToListAsync(ct);
        return values.FirstOrDefault(v => v.Code == WorkOrderLists.OtherCode)?.Id ?? values.FirstOrDefault(v => v.Active)?.Id
            ?? throw new ConflictException("The Other cost category list has no value to file the imported total under.");
    }
}
