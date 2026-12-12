using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Catalog.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Cost of ownership per asset (AST-23, fn-ast-cost-of-ownership): computed on demand, never stored. Every line carries
/// the definition it was computed by, and the screen shows that text, so the figure and its stated definition are one
/// piece of code (a KPI computed differently from its displayed definition is a Tier 1 finding). Sources that do not
/// exist yet (work-order labor, parts and other costs, S2/S4) are marked "provided with work orders", never shown as 0.
/// </summary>
public static class CostOfOwnershipCalculator
{
    public const string Currency = "USD";

    public const string PurchaseDefinition = "The purchase cost recorded on the asset (Commercial section). Included in the total when recorded.";

    public const string DowntimeDefinition =
        "For each completed out-of-service interval in the status history: its hours (to two decimals) multiplied by the downtime cost rate per hour in force " +
        "on the day the interval started (the asset's own rate, otherwise its class rate), rounded to the cent; the intervals are then added. An interval " +
        "still open, or with no rate in force on its start day, is listed but not counted.";

    public const string WorkOrderDefinition =
        "Labor, parts and other costs on the asset's work orders. Work orders arrive in a later release; until then this line is not shown as zero and is not in the total.";

    public const string ReplacementDefinition = "The replacement asset value recorded on the asset. Shown for reference; it is not a cost and is not in the total.";

    public const string TotalDefinition =
        "Cost of ownership so far: the sum of the lines marked as included (purchase cost when recorded, plus downtime cost). Work-order labor, parts and other " +
        "costs are not included until work orders provide them.";

    /// <summary>Downtime cost per interval and in total, exactly as <see cref="DowntimeDefinition"/> states.</summary>
    public static (List<DowntimeCostInterval> Intervals, decimal Total) Downtime(IEnumerable<(DowntimeInterval Interval, decimal? Rate, string? Source)> intervals)
    {
        var rows = new List<DowntimeCostInterval>();
        var total = 0m;
        foreach (var (i, rate, source) in intervals)
        {
            if (i.End is null || i.Hours is null)
            {
                rows.Add(new DowntimeCostInterval(i.Start, i.End, i.Hours, rate, source, null, "Still out of service: counted when the interval ends."));
                continue;
            }

            if (rate is null)
            {
                rows.Add(new DowntimeCostInterval(i.Start, i.End, i.Hours, null, null, null, "No downtime cost rate was in force on the day it started."));
                continue;
            }

            var cost = decimal.Round(i.Hours.Value * rate.Value, 2, MidpointRounding.AwayFromZero);
            total += cost;
            rows.Add(new DowntimeCostInterval(i.Start, i.End, i.Hours, rate, source, cost, null));
        }

        return (rows, total);
    }

    /// <summary>The Cost tab lines; the total is the sum of the lines marked InTotal that have an amount.</summary>
    public static (List<CostLine> Lines, decimal KnownTotal) Lines(decimal? purchaseCost, decimal? replacementValue, decimal downtimeCost)
    {
        var lines = new List<CostLine>
        {
            new("purchase_cost", "Purchase cost", purchaseCost, purchaseCost is null ? CostLineStates.NotRecorded : CostLineStates.Value, PurchaseDefinition, true),
            new("downtime_cost", "Downtime cost", downtimeCost, CostLineStates.Value, DowntimeDefinition, true),
            new("work_order_labor", "Work-order labor", null, CostLineStates.ProvidedWithWorkOrders, WorkOrderDefinition, false),
            new("work_order_parts", "Work-order parts", null, CostLineStates.ProvidedWithWorkOrders, WorkOrderDefinition, false),
            new("work_order_other", "Other work-order costs", null, CostLineStates.ProvidedWithWorkOrders, WorkOrderDefinition, false),
            new("replacement_value", "Replacement asset value", replacementValue, replacementValue is null ? CostLineStates.NotRecorded : CostLineStates.Reference, ReplacementDefinition, false),
        };
        return (lines, lines.Where(l => l.InTotal && l.Amount is not null).Sum(l => l.Amount!.Value));
    }
}

/// <summary>
/// The cost endpoint (AST-23 S1-S5): site scope applies (a viewer without the asset's site gets "not found").
/// Run 13 R5 FX13-2 (carried F1138 / F1139, ruling RS-22): after the site check (unknown or out-of-site stays the unknown-id 404), a caller with
/// neither work_orders.view_costs nor work_orders.view at the asset's site is refused 403: the same rule that omits the money fields from the
/// asset detail (CostFields.Omit, AssetEndpoints), so the Operator and Driver never read the cost of ownership through this route.
/// </summary>
public sealed class CostOfOwnershipService(AppDbContext db, AssetRecordGuard guard, AssetAccess access, IDowntimeRates classRates, IClock clock)
{
    public async Task<CostOfOwnershipView> ComputeAsync(Guid assetId, CancellationToken ct = default)
    {
        var (asset, loc) = await guard.ViewAsync(assetId, Areas.Assets, ct);
        if (!await access.HasForSiteAsync(Areas.WorkOrders, Actions.ViewCosts, loc.SiteId, ct) && !await access.HasForSiteAsync(Areas.WorkOrders, Actions.View, loc.SiteId, ct))
            throw new ForbiddenException("You do not have permission to see costs at this site.", $"{Areas.WorkOrders}.{Actions.ViewCosts}", loc.SiteId);
        var events = await db.Set<AssetStatusEvent>().Where(e => e.AssetId == assetId).ToListAsync(ct);
        var intervals = AssetService.DeriveDowntime(events.Select(e => (e.FromStatus, e.ToStatus, e.EffectiveAt, e.CreatedAt, (string?)null)));
        var assetRates = await db.Set<DowntimeCostRate>().Where(r => r.AppliesTo == "asset" && r.AssetId == assetId).ToListAsync(ct);
        var priced = new List<(DowntimeInterval, decimal?, string?)>();
        foreach (var i in intervals)
        {
            var day = await BusinessDate.DateOfAsync(db, i.Start, ct);
            var own = assetRates.Where(r => r.EffectiveFrom <= day && (r.EffectiveTo == null || r.EffectiveTo > day)).OrderByDescending(r => r.EffectiveFrom).FirstOrDefault();
            if (own is not null)
            {
                priced.Add((i, own.RatePerHour, "asset"));
                continue;
            }

            var cls = await classRates.ClassRateAsync(asset.AssetClassId, day, ct);
            priced.Add((i, cls?.RatePerHour, cls is null ? null : "class"));
        }

        var (rows, downtime) = CostOfOwnershipCalculator.Downtime(priced);
        var (lines, total) = CostOfOwnershipCalculator.Lines(asset.PurchaseCost, asset.ReplacementValue, downtime);
        return new CostOfOwnershipView(assetId, CostOfOwnershipCalculator.Currency, lines, total, CostOfOwnershipCalculator.TotalDefinition, rows, loc.SiteTimeZone, clock.UtcNow);
    }
}
