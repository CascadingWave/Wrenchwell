using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Other costs of an order (Run 3 R5a, contract F70; spec 4.2): a cost that is neither labor nor parts, with a category from the
/// config list "Other cost category", an amount in USD and its occurred and recorded times (late entry needs a reason). Entry
/// needs work_orders.execute or work_orders.edit at the order's site; the list is cost data and needs work_orders.view_costs.
/// The cost display (roll-up) arrives with WOM-18 in R6. A Closed order answers 409 use_addendum.
/// </summary>
public sealed class OtherCostService(AppDbContext db, IAuditWriter audit, WorkOrderService orders, IClock clock, ILogger<OtherCostService> log)
{
    private const int DescriptionMax = 200;
    private const decimal AmountMax = 999_999_999_999.99m; // numeric(14,2)

    public async Task<IReadOnlyList<OtherCostView>> ListAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        await orders.Access.EnsureAsync(Areas.WorkOrders, Actions.ViewCosts, w.SiteId, "You cannot see costs of work orders at this site.", ct);
        var rows = await db.Set<WorkOrderOtherCost>().AsNoTracking().Where(c => c.WorkOrderId == w.Id).OrderBy(c => c.OccurredAt).ThenBy(c => c.Id).ToListAsync(ct);
        return await ViewsAsync(rows, ct);
    }

    public async Task<(OtherCostView View, bool Replayed)> AddAsync(Guid workOrderId, AddOtherCostRequest req, CancellationToken ct = default)
    {
        ClientIds.EnsureV7(req.Id);
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        await orders.EnsureExecuteOrEditAsync(w, "You cannot enter costs on work orders at this site.", ct);
        WorkOrderService.EnsureTakesExecutionData(w);
        var errors = new Dictionary<string, string[]>();
        var description = WorkOrderService.Clean(req.Description);
        if (description is null) errors["description"] = ["Describe the cost."];
        else if (description.Length > DescriptionMax) errors["description"] = [$"Keep the description to {DescriptionMax} characters."];
        if (req.AmountUsd is not { } amount || amount < 0 || amount > AmountMax) errors["amountUsd"] = ["Enter the amount in USD, zero or more."];
        if (req.CategoryId is null) errors["categoryId"] = ["Choose the category."];
        if (errors.Count > 0) throw new ValidationException(errors);
        var category = await orders.ListValueAsync(req.CategoryId!.Value, WorkOrderLists.OtherCostCategory, ct);
        if (category is not { Active: true }) throw new ValidationException("categoryId", "Choose a category from the list.");
        var (at, late, lateReason) = await orders.EntryTimingAsync(req.OccurredAt?.ToUniversalTime(), req.LateReason, "occurredAt", ct);

        // Run 8 MR8-10: the same id with the same payload replays the original; anything else is 422 (spec 2.5)
        if (req.Id is { } clientId && await db.Set<WorkOrderOtherCost>().SingleOrDefaultAsync(c => c.Id == clientId, ct) is { } prior)
        {
            var same = prior.WorkOrderId == w.Id && prior.Description == description && prior.CategoryId == category.Id
                       && prior.AmountUsd == req.AmountUsd && (req.OccurredAt is null || ClientIds.SameInstant(prior.OccurredAt, at));
            if (same) return ((await ViewsAsync([prior], ct))[0], true);
            throw ClientIds.Conflict("cost");
        }

        var row = new WorkOrderOtherCost
        {
            Id = req.Id ?? Ids.New(), WorkOrderId = w.Id, Description = description!, CategoryId = category.Id, AmountUsd = req.AmountUsd!.Value, OccurredAt = at,
            RecordedAt = clock.UtcNow, LateEntry = late, LateReason = lateReason, EnteredBy = orders.Me,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } && req.Id is not null)
        {
            throw ClientIds.Conflict("cost");
        }
        await audit.WriteAsync(new AuditEntry(ExecutionEvents.OtherCostAdded, ExecutionEntityTypes.OtherCost, row.Id, null,
            new
            {
                work_order_id = w.Id, number = w.Number, description = row.Description, category_id = row.CategoryId, category_code = category.Code, amount_usd = row.AmountUsd,
                occurred_at = row.OccurredAt, late_entry = row.LateEntry,
            }, row.LateReason, SiteId: w.SiteId), ct);
        log.LogInformation("Other cost {CostId} added to work order {WorkOrderId}", row.Id, w.Id);
        return ((await ViewsAsync([row], ct))[0], false);
    }

    private async Task<List<OtherCostView>> ViewsAsync(IReadOnlyList<WorkOrderOtherCost> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var categoryIds = rows.Select(r => r.CategoryId).Distinct().ToList();
        var labels = await db.Set<ConfigListValue>().AsNoTracking().Where(v => categoryIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        var names = await orders.NamesAsync(rows.Select(r => r.EnteredBy), ct);
        return [.. rows.Select(r => new OtherCostView(r.Id, r.WorkOrderId, r.Description, r.CategoryId, labels.GetValueOrDefault(r.CategoryId, string.Empty), r.AmountUsd,
            r.OccurredAt, r.RecordedAt, r.LateEntry, r.LateReason, r.EnteredBy, names.GetValueOrDefault(r.EnteredBy), r.RowVersion))];
    }
}
