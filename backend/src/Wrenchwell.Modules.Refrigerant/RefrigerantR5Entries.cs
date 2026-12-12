using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using RV = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantValues;
using V4 = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantR4Values;
using V5 = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantR5Values;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R5 (spec 2.4, 3.2, 3.4, 3.8; REF-49, REF-51, REF-53, REF-58): the entry hook of the R5 records and of the exceedance's plan trigger
/// (R4's IPackEntryHook, registered once more for the new kinds; the R4 hook keeps its own kinds). Before an entry is saved: a method and a part
/// category come from the content lists (422 category_not_in_list), a covering ALD names an asset of the organization (the unknown 404 else), a
/// removal names a recovery or disposal removal of the appliance that is not reversed (prefilled quantity and date), a plan trigger is not dated
/// in the future. After: the first plan trigger starts R3's ref84.plan on the exceedance once (start key plan:&lt;exceedance id&gt;, the same key the
/// failed-outcome hand-off uses); a completion entry satisfies the plan's completion clock (reason plan_completed).
/// </summary>
public sealed class RefrigerantR5EntryHook(AppDbContext db, IAuditWriter audit, ExceedanceContent content, RefrigerantR5Support s, IReviewClockStarter starter,
    ISubjectClocks subjectClocks) : IPackEntryHook
{
    private static readonly string[] Types = [V5.InspectionType, V5.PlanType, V5.RetirementType, V4.ExceedanceType];
    private const string Scale4 = "F4";

    public bool Handles(string recordTypeCode) => Types.Contains(recordTypeCode);

    public async Task<IReadOnlyDictionary<string, string?>?> PrepareAddAsync(PackEntryHookContext c, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(c);
        var root = await content.ContentAsync(c.SiteId, ct);
        switch (c.RecordTypeCode, c.EntryKind)
        {
            case (V5.InspectionType, V5.KindMethod):
                if (!RefrigerantR5Support.InList(root, V5.MethodsList, c.Fields.GetValueOrDefault("value"))) throw NotInList("value", "method");
                return null;
            case (V5.InspectionType, V5.KindPartNotInspected):
            {
                if (!RefrigerantR5Support.InList(root, V5.PartsList, c.Fields.GetValueOrDefault("category"))) throw NotInList("category", "category");
                if (RefrigerantR5Support.Id(c.Fields.GetValueOrDefault("ald_asset")) is { } ald && !await db.Set<Asset>().AsNoTracking().AnyAsync(a => a.Id == ald, ct))
                    throw new NotFoundException("Asset");
                return null;
            }
            case (V5.RetirementType, V5.KindRemoval):
                return await RemovalAsync(c, ct);
            case (V4.ExceedanceType, V5.KindPlanTrigger):
            {
                if (!RefrigerantR5Support.InList(root, V5.TriggerKindsList, c.Fields.GetValueOrDefault("trigger_kind"))) throw NotInList("trigger_kind", "trigger kind");
                var on = RefrigerantR5Support.Date(c.Fields.GetValueOrDefault("trigger_date")) ?? throw new ValidationException("trigger_date", "Give the date the plan is needed from.");
                if (on > SiteDateMath.ToSiteLocalDate(c.Now, c.SiteTimeZone))
                    throw new CodedException(422, RefrigerantCodes.OccurrenceFuture, "The trigger is dated later than today (future). Give the date it happened.",
                        new Dictionary<string, object?> { ["field"] = "trigger_date" });
                return null;
            }
            default:
                return null;
        }
    }

    public async Task<PackEntryHookResult?> AddedAsync(PackEntryHookContext c, Guid entryId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(c);
        switch (c.RecordTypeCode, c.EntryKind)
        {
            case (V4.ExceedanceType, V5.KindPlanTrigger):
                if (RefrigerantR5Support.Date(c.Fields.GetValueOrDefault("trigger_date")) is { } on)
                {
                    var clock = await PlanClocks.StartAsync(db, starter, s, c.RecordId, c.SiteId, on, ct);
                    await audit.WriteAsync(new AuditEntry(RefrigerantR4Events.PlanTriggerRecorded, PackRecordEntityTypes.Record, c.RecordId, null,
                        new { exceedance_id = c.RecordId, entry_id = entryId, trigger_kind = c.Fields.GetValueOrDefault("trigger_kind"), trigger_date = RefrigerantR5Support.Ds(on), clock_id = clock },
                        null, SiteId: c.SiteId), ct);
                }

                return null;
            case (V5.PlanType, V5.KindCompletion):
                foreach (var k in (await s.ClocksOfAsync(c.RecordId, ct)).Where(k => k.Code.EndsWith(".plan_completion", StringComparison.Ordinal) && RefrigerantR5Support.Open(k)))
                    await subjectClocks.SatisfyAsync(k.Id, "plan_completed", $"Plan completed on {c.Fields.GetValueOrDefault("completed_on")} (entry {entryId:D})", ct);
                return null;
            default:
                return null;
        }
    }

    public Task PrepareStatusAsync(PackEntryStatusContext context, CancellationToken ct = default) => Task.CompletedTask;

    public Task StatusChangedAsync(PackEntryStatusContext context, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>REF-58-AC4 (D4): a removal names an R2 recovery or disposal removal of the record's appliance, not reversed; quantity and date prefilled.</summary>
    private async Task<IReadOnlyDictionary<string, string?>?> RemovalAsync(PackEntryHookContext c, CancellationToken ct)
    {
        var id = RefrigerantR5Support.Id(c.Fields.GetValueOrDefault("transaction_id")) ?? throw new ValidationException("transaction_id", "Choose the recovery or disposal removal.");
        var tx = await db.Set<RefrigerantTransaction>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException(RefrigerantTransactionService.EntityName);
        if (tx.ApplianceAssetId != c.AssetId)
            throw new CodedException(422, RefrigerantR5Codes.TransactionNotForAppliance, "Choose a transaction of this appliance.", new Dictionary<string, object?> { ["field"] = "transaction_id" });
        if (tx.Direction is not (RV.DirectionRecover or RV.DirectionDisposalRemoval) || tx.ReversesId is not null)
            throw new CodedException(422, RefrigerantR5Codes.TransactionWrongType, "Choose a recovery or a disposal removal.", new Dictionary<string, object?> { ["field"] = "transaction_id" });
        if (await db.Set<RefrigerantTransaction>().AsNoTracking().AnyAsync(t => t.ReversesId == id, ct))
            throw new CodedException(422, RefrigerantR5Codes.TransactionReversed, "This transaction was reversed.", new Dictionary<string, object?> { ["field"] = "transaction_id" });
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["quantity_lb"] = tx.QuantityLb.ToString(Scale4, CultureInfo.InvariantCulture),
            ["occurred_on"] = RefrigerantR5Support.Ds(tx.ServiceDate ?? SiteDateMath.ToSiteLocalDate(tx.OccurredAt, tx.SiteTimeZone)),
        };
    }

    private static CodedException NotInList(string field, string what) =>
        new(422, RefrigerantR5Codes.CategoryNotInList, $"Choose the {what} from the list (category not in the list).", new Dictionary<string, object?> { ["field"] = field });
}

/// <summary>Run 14 R5 (spec 3.4, RR12): the plan clock of an exceedance, started once by the key plan:&lt;exceedance id&gt; (trigger entry or failed outcome).</summary>
public static class PlanClocks
{
    public static string Key(Guid exceedance) => $"plan:{exceedance:D}";

    public static async Task<Guid?> StartAsync(AppDbContext db, IReviewClockStarter starter, RefrigerantR5Support s, Guid exceedance, Guid siteId, DateOnly on, CancellationToken ct)
    {
        if ((await s.ClocksOfAsync(exceedance, ct)).FirstOrDefault(k => k.Code == V5.ClockPlan) is { } existing) return existing.Id;
        var zone = await s.ZoneAsync(siteId, ct);
        var at = new DateTimeOffset(on.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        _ = db;
        return await starter.StartAsync(new ReviewClockStart(V5.ClockPlan, ExceedanceService.RecordEntity, exceedance, siteId, at, on, zone, Key(exceedance)), ct);
    }

    /// <summary>True when the stored layout version of the record declares the entry kind (the R4 exceedance gains plan_trigger in version 2).</summary>
    public static async Task<bool> LayoutHasKindAsync(AppDbContext db, Guid recordId, string kind, CancellationToken ct)
    {
        var hit = await (from r in db.Set<PackRecord>().AsNoTracking()
                         join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                         where r.Id == recordId
                         select new { r.LayoutVersion, t.Layouts }).SingleOrDefaultAsync(ct);
        if (hit?.Layouts is null || JsonNode.Parse(hit.Layouts) is not JsonArray layouts) return false;
        var layout = layouts.OfType<JsonObject>().FirstOrDefault(l => (int?)l["layout_version"] == hit.LayoutVersion);
        return (layout?["entry_kinds"] as JsonArray ?? []).OfType<JsonObject>().Any(k => (string?)k["code"] == kind);
    }
}
