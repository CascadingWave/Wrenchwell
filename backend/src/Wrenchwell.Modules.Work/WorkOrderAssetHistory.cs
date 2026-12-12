using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Asset history on the execute screen (Run 3 R5a: WOM-16 AC4; spec 7.5, 9.1; contract F73): the most recent orders whose line
/// of this asset failed (any status, the caller's sites only), newest first by completion (creation when never completed),
/// then "Load more" by an opaque cursor. One bounded query (index ix_work_order_asset_failed), so an asset with hundreds of
/// orders opens fast; the full asset timeline stays on the asset screen.
/// </summary>
public sealed partial class WorkOrderService
{
    private const int HistoryDefault = 5;
    private const int HistoryMax = 50;
    private static readonly Guid CursorStartId = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");

    public async Task<AssetHistoryPage> AssetHistoryAsync(Guid id, Guid? assetId, int? limit, string? before, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct);
        if (assetId is not { } asset) throw new ValidationException("assetId", "Choose the asset.");
        if (!await db.Set<WorkOrderAsset>().AnyAsync(l => l.WorkOrderId == w.Id && l.AssetId == asset, ct)) throw new NotFoundException("Asset");
        var size = Math.Clamp(limit ?? HistoryDefault, 1, HistoryMax);
        var (cursorAt, cursorId) = ParseCursor(before);
        var sites = await access.SitesAsync(Areas.WorkOrders, Actions.View, ct);
        var allSites = sites is null;
        var siteIds = sites?.ToArray() ?? [];
        var take = size + 1;
        var rows = await db.Database.SqlQuery<HistoryRow>($"""
            SELECT o.id AS "WorkOrderId", o.number AS "Number", o.title AS "Title", o.status AS "Status", l.outcome AS "Outcome",
                   l.failure_occurred_at AS "FailureOccurredAt", l.failure_time_unknown AS "FailureTimeUnknown", l.notes AS "Notes",
                   o.last_completed_at AS "CompletedAt", o.created_at AS "CreatedAt", coalesce(o.last_completed_at, o.created_at) AS "SortAt"
            FROM app.work_order_asset l
            JOIN app.work_order o ON o.org_id = l.org_id AND o.id = l.work_order_id
            WHERE l.asset_id = {asset} AND l.outcome = 'failed' AND l.removed_at IS NULL AND o.id <> {w.Id}
              AND ({allSites} OR o.site_id = ANY({siteIds}))
              AND (coalesce(o.last_completed_at, o.created_at), o.id) < ({cursorAt}, {cursorId})
            ORDER BY coalesce(o.last_completed_at, o.created_at) DESC, o.id DESC
            LIMIT {take}
            """).ToListAsync(ct);
        var page = rows.Take(size).ToList();
        var next = rows.Count > size ? Cursor(page[^1]) : null;
        return new AssetHistoryPage(asset, [.. page.Select(r => new AssetHistoryItem(r.WorkOrderId, r.Number, r.Title, r.Status, r.Outcome, r.FailureOccurredAt,
            r.FailureTimeUnknown, r.Notes, r.CompletedAt, r.CreatedAt))], next, $"/assets/{asset}");
    }

    private static string Cursor(HistoryRow r) => r.SortAt.UtcTicks.ToString(CultureInfo.InvariantCulture) + "_" + r.WorkOrderId.ToString("N");

    private static (DateTimeOffset At, Guid Id) ParseCursor(string? before)
    {
        if (string.IsNullOrWhiteSpace(before)) return (DateTimeOffset.MaxValue, CursorStartId);
        var parts = before.Trim().Split('_');
        if (parts.Length == 2 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            && ticks > 0 && ticks <= DateTimeOffset.MaxValue.UtcTicks && Guid.TryParseExact(parts[1], "N", out var cursorId))
        {
            return (new DateTimeOffset(ticks, TimeSpan.Zero), cursorId);
        }

        throw new ValidationException("before", "The page cursor could not be read. Open the history again.");
    }

    internal sealed class HistoryRow
    {
        public Guid WorkOrderId { get; set; }
        public string Number { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Outcome { get; set; } = string.Empty;
        public DateTimeOffset? FailureOccurredAt { get; set; }
        public bool FailureTimeUnknown { get; set; }
        public string? Notes { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset SortAt { get; set; }
    }
}
