using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R5 (SAF-43; Functional Spec Safety R5 2.3, 3.5, 5; Addendum S16, S27; F509): the procedure exchange with outside personnel. A
/// regulated pack_record of type procedure_exchange created through <see cref="PackRecordService.CreateAsync"/> (records.packrecord.created of
/// the type) on a work order the caller creates pack records for (else the work order's unknown-id 404), linked to it; its fields are the
/// layout's (exchange_kind a layout choice; lengths and minimum lengths are layout data, 422 fields_invalid). Slots are signed through the
/// existing signing routes (slot 1 by a holder of pack_records.sign, slot 2 by a PEN-25 sign-only account); the close to acknowledged runs
/// the layout's close_requires (slots_signed [1, 2]). The person-only guard runs first (S27). The work order is never changed.
/// </summary>
public sealed class ProcedureExchangeService(AppDbContext db, IAuditWriter audit, PackRecordAccess access, PackRecordService records, RegulatedActorGate gate, PackTypeCatalog catalog)
{
    private const string KindField = "exchange_kind";

    public async Task<ProcedureExchangeView> CreateAsync(CreateProcedureExchange req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await gate.RegulatedActorTypeAsync(LockoutValues.ExchangeType, null, ct); // S27 / F502: a person only, before anything is looked up
        access.EnsurePerson();
        if (req.WorkOrderId is not { } woId || woId == Guid.Empty) throw new ValidationException("workOrderId", "Choose the work order.");
        var wo = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == woId).Select(w => new { w.Id, w.SiteId, w.Number }).SingleOrDefaultAsync(ct);
        if (wo is null || !await access.HasAsync(Actions.Create, wo.SiteId, ct)) throw new NotFoundException(LockoutRecordService.WorkOrderEntity);
        var type = await catalog.ByCodeAsync(LockoutValues.ExchangeType, wo.SiteId, ct);
        var layout = PackRecordFields.Layout(type, PackRecordFields.LayoutVersions(type).Select(v => v.Version).DefaultIfEmpty(0).Max());

        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (k, v) in req.Fields ?? new Dictionary<string, string?>()) values[k] = v?.Trim();
        values[KindField] = req.ExchangeKind?.Trim();
        if (layout?["fields"] is JsonArray fields)
        {
            // the layout's minimum lengths (min_length, data): a value shorter than the field allows is refused like any invalid field
            foreach (var f in fields.OfType<JsonObject>())
            {
                if ((string?)f["code"] is { } code && f["min_length"] is JsonValue m && m.TryGetValue<int>(out var min) && values.GetValueOrDefault(code) is { } value && value.Length < min)
                    throw new CodedException(422, PackRecordCodes.FieldsInvalid, $"{code} needs at least {min} characters.");
            }
        }

        var body = values.Where(v => v.Value is not null).ToDictionary(v => v.Key, v => JsonSerializer.SerializeToElement(v.Value), StringComparer.Ordinal);
        var asset = await db.Set<WorkOrderAsset>().AsNoTracking().Where(a => a.WorkOrderId == wo.Id && a.RemovedAt == null).OrderBy(a => a.Sequence).Select(a => (Guid?)a.AssetId)
            .FirstOrDefaultAsync(ct);
        var title = $"Procedure exchange {wo.Number}";
        var made = await records.CreateAsync(new CreatePackRecord(type.Code, wo.SiteId, asset, null, title, body), ct);
        var link = new PackRecordLink { Id = Ids.New(), PackRecordId = made.Id, LinkKind = Run12SafetyValues.LinkWorkOrder, TargetId = wo.Id };
        db.Add(link);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.LinkAdded, PackRecordR12EntityTypes.Link, link.Id, null,
            new { pack_record_id = made.Id, record_type = type.Code, link_kind = link.LinkKind, target_id = wo.Id }, null, SiteId: wo.SiteId), ct);
        return await GetAsync(made.Id, ct);
    }

    /// <summary>GET /procedure-exchanges/{id}: by the detail rule (the unknown-id 404 otherwise), with its signatures by slot.</summary>
    public async Task<ProcedureExchangeView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var view = await records.GetAsync(id, ct);
        if (view.RecordTypeCode != LockoutValues.ExchangeType) throw new NotFoundException(PackRecordService.Entity);
        var signatures = await db.Set<RecordSignature>().AsNoTracking().Where(s => s.PackRecordId == id).OrderBy(s => s.SlotNo).ThenBy(s => s.SignedAt).ToListAsync(ct);
        var typeId = await db.Set<PackRecord>().AsNoTracking().Where(p => p.Id == id).Select(p => p.RecordTypeId).SingleAsync(ct);
        var labels = (await db.Set<SignatureSlotRule>().AsNoTracking().Where(r => r.RecordTypeId == typeId && r.EffectiveTo == null).Select(r => new { r.SlotNo, r.SlotLabel }).ToListAsync(ct))
            .GroupBy(r => r.SlotNo).ToDictionary(g => g.Key, g => g.First().SlotLabel);
        var wo = await (from l in db.Set<PackRecordLink>().AsNoTracking()
                        join w in db.Set<WorkOrder>().AsNoTracking() on l.TargetId equals w.Id
                        where l.PackRecordId == id && l.LinkKind == Run12SafetyValues.LinkWorkOrder && l.EndedAt == null
                        select new { w.Id, w.Number }).FirstOrDefaultAsync(ct);
        return new ProcedureExchangeView(view.Id, view.Status, view.SiteId, wo?.Id, wo?.Number, view.Fields,
            [.. signatures.Select(s => new ProcedureExchangeSignatureView(s.SlotNo ?? 0, s.SlotNo is { } n ? labels.GetValueOrDefault(n) : null, s.SignerUserId, s.SignerNamePrinted,
                s.SignedAt, s.Meaning))],
            view.CreatedAt, view.ClosedAt, view.SealedRegulated, view.RowVersion);
    }
}
