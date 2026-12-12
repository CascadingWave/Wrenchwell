using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Food.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Modules.Food;

/// <summary>
/// Run 15 R7 (FDA-35; spec Pack D R7 4.5; RC8, R7-6): a failure (a failure order, a newly failed step, a failed inspection) on an asset carrying
/// the live preventive-control flag, at a site where the Food pack is on, sends food_control_equipment_failure to the food safety audience with
/// the fixed text, once per source (the dedupe key), and audits food.control.failure_noticed once on the source. Core calls this inside a
/// savepoint: a failure here never blocks the work. The text never says a control failed or that food is affected.
/// </summary>
public sealed class FoodFailureObserver(AppDbContext db, IPackSwitches switches, IAudienceNotifier audience, IAuditWriter audit) : IWorkOrderFailureObserver
{
    public async Task FailureAsync(WorkOrderFailureEvent e, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!await switches.IsActiveAsync(FoodPack.Code, e.SiteId, ct)) return;
        if ((await FoodPack.LiveFlagsAsync(db, e.AssetId, [FoodPack.ControlFlag], ct)).Count == 0) return;
        // F1701: one failure event gives one notice per asset: the key names the asset and the failure event (the failed step a follow-up order
        // was made from, the failed inspection, the parent order, else the source itself); told before under that key = nothing more, no audit
        var dedupe = $"food_control_failure:{e.EventKind}:{e.EventId:N}:{e.AssetId:N}";
        var prefix = dedupe + ":"; // the notifier stores <key>:<recipient>
        var told = await (from n in db.Set<Notification>().AsNoTracking()
                          join t in db.Set<NotificationType>().AsNoTracking() on n.NotificationTypeId equals t.Id
                          where t.Code == FoodPack.FailureNotice && n.DedupeKey != null && n.DedupeKey.StartsWith(prefix)
                          select n.Id).AnyAsync(ct);
        if (told) return;
        var asset = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == e.AssetId).Select(a => new { a.Tag, a.Name }).SingleOrDefaultAsync(ct);
        var data = new Dictionary<string, string>
        {
            // the generic template renders {{subject}} and {{body}}: the fixed text is the body (R7-6)
            ["subject"] = "Failure on equipment that supports a control", ["body"] = FoodPack.FailureText,
            ["text"] = FoodPack.FailureText, ["asset"] = asset is null ? string.Empty : $"{asset.Tag} {asset.Name}".Trim(), ["source"] = e.Label,
            ["link"] = e.SourceKind == WorkOrderFailureSources.WorkOrder ? $"/work-orders/{e.SourceId}" : $"/assets/{e.AssetId}",
        };
        var sent = await audience.SendAsync(FoodPack.FailureNotice, e.SiteId, data, e.SourceKind, e.SourceId, dedupe, null, ct);
        if (sent.Count == 0) return; // nobody to tell
        // audited once on the failure event (the step, inspection or order that failed), naming the source that told it
        await audit.WriteAsync(new AuditEntry(FoodEvents.ControlFailureNoticed, e.EventKind, e.EventId, null,
            new
            {
                asset_id = e.AssetId, source_kind = e.SourceKind, source_id = e.SourceId, event_kind = e.EventKind, event_id = e.EventId, notice_type = FoodPack.FailureNotice,
                audience_count = sent.Count, fallback = sent.Fallback,
            }, null, SiteId: e.SiteId), ct);
    }
}

/// <summary>
/// Run 15 R7 (FDA-33; spec 4.3): a reading that names an overdue or never calibrated instrument, or one out of service, at a site where the Food pack
/// is on, tells the food safety audience once per step and instrument (food_instrument_overdue_used; records.packnotice.sent). The reason the
/// person typed is never put in the notice; the notice links the step. A notice failure is logged and never blocks the reading (core savepoint).
/// </summary>
public sealed class FoodInstrumentObserver(IPackSwitches switches, IAudienceNotifier audience, ILogger<FoodInstrumentObserver> log) : IStepInstrumentObserver
{
    private static readonly string[] Notified = ["overdue", "never"];

    public async Task InstrumentNamedAsync(StepInstrumentNamed e, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!(Notified.Contains(e.CalibrationStatus) || e.OutOfService)) return;
        if (!await switches.IsActiveAsync(FoodPack.Code, e.SiteId, ct)) return;
        var data = new Dictionary<string, string>
        {
            ["subject"] = "Reading taken with an instrument that needs attention",
            ["body"] = $"{e.InstrumentTag} ({(e.OutOfService ? "out of service" : e.CalibrationStatus.Replace('_', ' '))}) was named on a reading of {e.WorkOrderNumber}: {e.StepLabel}.",
            ["instrument"] = e.InstrumentTag, ["step"] = e.StepLabel, ["work_order"] = e.WorkOrderNumber, ["status"] = e.OutOfService ? "out of service" : e.CalibrationStatus,
            ["link"] = $"/work-orders/{e.WorkOrderId}",
        };
        var sent = await audience.NotifyAudienceAsync(FoodPack.InstrumentNotice, e.SiteId, data, WorkOrderFailureSources.Step, e.StepId,
            $"food_instr_used:{e.StepId:N}:{e.InstrumentAssetId:N}", null, ct);
        log.LogInformation("Instrument {InstrumentId} named on step {StepId}: {Count} told", e.InstrumentAssetId, e.StepId, sent);
    }
}
