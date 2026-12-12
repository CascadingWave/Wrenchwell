using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using FleetMaintenanceEvents = Wrenchwell.Modules.Retention.Contracts.FleetMaintenanceEvents;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13 R3 (FLT-36 AC2, FLT-37 AC1, FLT-39 AC1, AC7, FLT-40 AC1; FL15, FL16, FL18; contract 6, 9): the final signature of a record whose layout
/// carries the signing data, in the signature's transaction (an audit failure rolls the signature, the lock and the orders back together):
/// signed_event writes the record's own records.packsignature.signed beside the slot's records.signature.signed; signing_events names the event
/// of the slot (certified: records.periodic.certified; outside_recorded: records.periodic.outside_recorded); a component_set with a
/// failure_work_order opens one corrective work order per report (a step per failed component, through the one creation routine) linked to the
/// record, with records.periodic.failure_orders_created. Generic: the layout carries the codes; no record type is named here.
/// </summary>
public sealed class PackComponentSigning(AppDbContext db, IAuditWriter audit, IDefectWorkOrders orders) : IPackRecordLifecycle
{
    public Task ClosedAsync(Guid packRecordId, CancellationToken ct = default) => Task.CompletedTask;

    public Task FieldAmendedAsync(Guid packRecordId, string fieldCode, CancellationToken ct = default) => Task.CompletedTask;

    public async Task SlotSignedAsync(Guid packRecordId, int slotNo, Guid signatureId, bool afterLock, CancellationToken ct = default)
    {
        if (afterLock) return;
        var row = await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == packRecordId, ct);
        if (row.LockedBySignatureId != signatureId) return; // only the final signature (the one that locked the record)
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        if (PackLayout.Of(type, row.LayoutVersion) is not { } layout) return;
        var signature = await db.Set<RecordSignature>().AsNoTracking().SingleAsync(s => s.Id == signatureId, ct);
        if (layout.Json["signed_event"] is JsonValue se && se.TryGetValue<bool>(out var signedEvent) && signedEvent)
        {
            await audit.WriteAsync(new AuditEntry(PackRecordEvents.SignatureSigned, PackRecordEntityTypes.Signature, signature.Id, null,
                new
                {
                    pack_record_id = row.Id, record_type = type.Code, record_version = signature.RecordVersion, signer_user_id = signature.SignerUserId, meaning = signature.Meaning,
                    level = signature.Level, auth_method = signature.AuthMethod, slot_no = slotNo,
                }, null, SiteId: row.SiteId), ct);
        }

        var cfg = PackComponentSets.ConfigOf(type, row.LayoutVersion);
        var made = cfg is not null && layout.Json["failure_work_order"] is JsonObject spec ? await FailureOrderAsync(row, type, cfg, spec, ct) : null;
        var kind = layout.Json["signing_events"] is JsonObject events && events[slotNo.ToString(CultureInfo.InvariantCulture)] is JsonValue ev && ev.TryGetValue<string>(out var k) ? k : null;
        var action = kind switch
        {
            "certified" => FleetMaintenanceEvents.PeriodicCertified,
            "outside_recorded" => FleetMaintenanceEvents.OutsideRecorded,
            _ => null,
        };
        if (action is not null)
        {
            await audit.WriteAsync(new AuditEntry(action, PackRecordEntityTypes.Record, row.Id, null,
                new
                {
                    pack_record_id = row.Id, record_type = type.Code, slot_no = slotNo, signature_id = signature.Id, signer_user_id = signature.SignerUserId, meaning = signature.Meaning,
                    record_hash = Convert.ToHexStringLower(signature.RecordHash), failure_work_order_id = made,
                }, null, SiteId: row.SiteId), ct);
        }
    }

    /// <summary>The record's own failed components (latest result per key) become one corrective order with a step each, linked to the record.</summary>
    private async Task<Guid?> FailureOrderAsync(PackRecord row, RecordType type, PackComponentSetConfig cfg, JsonObject spec, CancellationToken ct)
    {
        if (row.AssetId is not { } assetId) return null;
        // the record's own entries (a follow-up's failed components are its own order), latest result per key
        var entries = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id && e.EntryKind == cfg.EntryKind).OrderBy(e => e.Seq).ToListAsync(ct);
        var failed = entries.Select(e => PackRecordFields.Read(e.Fields))
            .Where(f => f.GetValueOrDefault(cfg.KeyField) is { Length: > 0 })
            .GroupBy(f => f[cfg.KeyField]!, StringComparer.Ordinal).Select(g => g.Last())
            .Where(f => !string.Equals(f.GetValueOrDefault(cfg.ResultField), cfg.Pass, StringComparison.Ordinal))
            .Select(f => f.GetValueOrDefault(cfg.LabelField) ?? f[cfg.KeyField]!).ToList();
        if (failed.Count == 0) return null;
        var tag = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => a.Tag).SingleAsync(ct);
        var stepCode = (string?)spec["step_code"] ?? string.Empty;
        var order = await orders.CreateFromDefectsAsync(new DefectWorkOrderRequest(Ids.New(), $"{type.Name} {tag}: {failed.Count} failed", string.Join("; ", failed), assetId,
            (string?)spec["type_code"] ?? "corrective", (string?)spec["priority_code"], (string?)spec["checklist_template"],
            // one step of the template's repair step per order line (a step is copied once per source step): one failed component is its own label,
            // several are named together in that step (fork)
            [new DefectOrderStep(stepCode, string.Join("; ", failed))]), ct);
        await PackRecordLinkService.InsertAsync(db, audit, row, type.Code, Run12SafetyValues.LinkWorkOrder, order.Id, null, null, ct);
        await audit.WriteAsync(new AuditEntry(FleetMaintenanceEvents.FailureOrdersCreated, PackRecordEntityTypes.Record, row.Id, null,
            new { pack_record_id = row.Id, record_type = type.Code, work_order_ids = new[] { order.Id }, work_order_number = order.Number, failed_components = failed, mode = (string?)spec["mode"] },
            null, SiteId: row.SiteId), ct);
        return order.Id;
    }
}
