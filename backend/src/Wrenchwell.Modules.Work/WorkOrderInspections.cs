using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Inspection records (Run 3 R4a: WOM-48; Functional Spec Checklists v1 section 9, 9.1 IN1-IN2; contract F58). Made at WO12
/// complete in the order's transaction, one per asset line (or one for an order without lines) and checklist run whose
/// template produces an inspection record. The record is a regulated record: content never changes (tg_inspection_record_frozen,
/// WW001); a second completion after a return supersedes it (IN2: the old record is marked first, naming the new id, then the
/// new one is inserted linking back). Retention record type inspection_record (regulated). The record says "recorded", never
/// "compliant" (spec 2.4).
/// </summary>
public sealed partial class WorkOrderService
{
    private async Task RecordInspectionsAsync(WorkOrder w, Timing timing, DateTimeOffset now, CancellationToken ct)
    {
        var steps = await LiveStepsAsync(w.Id, ct); // R5a F72: the steps of a removed asset line are not inspected
        if (steps.Count == 0) return;
        var templateIds = steps.Select(s => s.SourceTemplateId).Distinct().ToList();
        var templates = await db.Set<ChecklistTemplate>().AsNoTracking().Where(t => templateIds.Contains(t.Id) && t.ProducesInspectionRecord).ToDictionaryAsync(t => t.Id, ct);
        if (templates.Count == 0) return;

        var lines = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                           join a in db.Set<Asset>().AsNoTracking() on l.AssetId equals a.Id
                           where l.WorkOrderId == w.Id && l.RemovedAt == null
                           orderby l.Sequence
                           select new { l.Id, l.AssetId, a.Tag, a.ShortCode }).ToListAsync(ct);
        var inspectorId = actor.ActorKind == ActorKind.User ? actor.ActorId : w.CreatedBy;
        var inspectorName = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == inspectorId).Select(u => u.FullName).SingleOrDefaultAsync(ct) ?? SystemActor.Name;

        foreach (var run in steps.Where(s => templates.ContainsKey(s.SourceTemplateId)).GroupBy(s => (s.SourceTemplateId, s.SourceVersionId)))
        {
            var template = templates[run.Key.SourceTemplateId];
            List<(Guid? Line, Guid? Asset, string? Identifier)> targets = lines.Count > 0
                ? [.. lines.Select(l => ((Guid?)l.Id, (Guid?)l.AssetId, Identifier(l.Tag, l.ShortCode)))]
                : [(null, null, null)];
            foreach (var target in targets)
            {
                var scope = run.Where(s => s.WorkOrderAssetId is null || s.WorkOrderAssetId == target.Line).ToList();
                if (scope.Count == 0) continue;
                var result = scope.Any(s => s.Result == StepResults.Failed) ? InspectionResults.Fail
                    : scope.Any(s => s.OutOfTolerance) ? InspectionResults.Flagged : InspectionResults.Pass;
                var record = new InspectionRecord
                {
                    Id = Ids.New(), WorkOrderId = w.Id, WorkOrderAssetId = target.Line, AssetId = target.Asset, ChecklistTemplateId = template.Id,
                    ChecklistVersionId = run.Key.SourceVersionId, OccurredAt = timing.Occurred, RecordedAt = now, LateEntry = timing.Late, LateReason = timing.LateReason,
                    InspectorUserId = inspectorId, InspectorName = inspectorName, EquipmentIdentifier = target.Identifier, Description = template.Name, Result = result,
                    State = InspectionResults.Recorded,
                };

                // IN2: the recorded record of the same run is superseded first (the key to the new id is checked at commit)
                var previous = await db.Set<InspectionRecord>().SingleOrDefaultAsync(r => r.WorkOrderId == w.Id && r.WorkOrderAssetId == target.Line
                    && r.ChecklistVersionId == run.Key.SourceVersionId && r.State == InspectionResults.Recorded, ct);
                if (previous is not null)
                {
                    previous.State = InspectionResults.Superseded;
                    previous.SupersededBy = record.Id;
                    previous.SupersededAt = now;
                    await db.SaveChangesAsync(ct);
                    record.SupersedesId = previous.Id;
                }

                db.Add(record);
                foreach (var s in scope)
                {
                    db.Add(new InspectionReading
                    {
                        Id = Ids.New(), RecordId = record.Id, StepId = s.Id, Sequence = s.Sequence, StepType = s.StepType, Result = s.Result, Label = s.Label,
                        ValueText = s.ValueText ?? s.ChoiceValue, ValueNumber = s.ValueNumber, Unit = s.ValueNumber is null ? null : s.Unit, ToleranceMin = s.MinValue,
                        ToleranceMax = s.MaxValue, InTolerance = s.ValueNumber is null ? null : !s.OutOfTolerance, Note = s.Note,
                        InstrumentAssetId = s.InstrumentAssetId, InstrumentReason = s.InstrumentReason, // Run 9 R6 (PEN-45-AC1): insert-only copy
                    });
                }

                await db.SaveChangesAsync(ct);
                if (previous is not null)
                {
                    await audit.WriteAsync(new AuditEntry(ChecklistEvents.InspectionSuperseded, ChecklistEntityTypes.InspectionRecord, previous.Id, new { state = InspectionResults.Recorded },
                        new { state = InspectionResults.Superseded, superseded_by = record.Id, work_order_id = w.Id }, SiteId: w.SiteId), ct);
                }

                await audit.WriteAsync(new AuditEntry(ChecklistEvents.InspectionRecorded, ChecklistEntityTypes.InspectionRecord, record.Id, null,
                    new
                    {
                        work_order_id = w.Id, number = w.Number, asset_id = record.AssetId, checklist_version_id = record.ChecklistVersionId, occurred_at = record.OccurredAt,
                        recorded_at = record.RecordedAt, late_entry = record.LateEntry, inspector_user_id = record.InspectorUserId, equipment_identifier = record.EquipmentIdentifier,
                        result = record.Result, readings = scope.Count, supersedes_id = record.SupersedesId,
                    }, record.LateReason, SiteId: w.SiteId), ct);
            }
        }
    }

    private static string? Identifier(string? tag, string? shortCode) => !string.IsNullOrWhiteSpace(tag) ? tag : string.IsNullOrWhiteSpace(shortCode) ? null : shortCode;

    // ------------------------------------------------------------------------------------------------ reads (scr-chk-inspection-record)

    public async Task<IReadOnlyList<InspectionRecordListItem>> InspectionRecordsAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await VisibleAsync(workOrderId, ct);
        var rows = await db.Set<InspectionRecord>().AsNoTracking().Where(r => r.WorkOrderId == w.Id).OrderByDescending(r => r.RecordedAt).ThenBy(r => r.EquipmentIdentifier).ToListAsync(ct);
        return [.. rows.Select(r => new InspectionRecordListItem(r.Id, r.WorkOrderId, r.WorkOrderAssetId, r.AssetId, r.EquipmentIdentifier, r.ChecklistTemplateId, r.Description,
            r.OccurredAt, r.RecordedAt, r.InspectorName, r.Result, r.State, r.SupersededBy))];
    }

    public async Task<InspectionRecordView> InspectionRecordAsync(Guid workOrderId, Guid recordId, CancellationToken ct = default)
    {
        var w = await VisibleAsync(workOrderId, ct);
        var r = await db.Set<InspectionRecord>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == recordId && x.WorkOrderId == w.Id, ct) ?? throw new NotFoundException("Inspection record");
        var readings = await db.Set<InspectionReading>().AsNoTracking().Where(x => x.RecordId == r.Id).OrderBy(x => x.Sequence).ToListAsync(ct);
        var assetName = r.AssetId is { } a ? await db.Set<Asset>().AsNoTracking().Where(x => x.Id == a).Select(x => x.Name).SingleOrDefaultAsync(ct) : null;
        var versionNo = await db.Set<ChecklistTemplateVersion>().AsNoTracking().Where(v => v.Id == r.ChecklistVersionId).Select(v => v.VersionNo).SingleOrDefaultAsync(ct);
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == w.SiteId).Select(s => s.TimeZone).SingleOrDefaultAsync(ct) ?? "UTC";
        return new InspectionRecordView(r.Id, w.Id, w.Number, r.WorkOrderAssetId, r.AssetId, assetName, r.ChecklistTemplateId, r.ChecklistVersionId, versionNo, r.OccurredAt,
            r.RecordedAt, r.LateEntry, r.LateReason, zone, r.InspectorUserId, r.InspectorName, r.InspectorSignatureId, r.EquipmentIdentifier, r.Description, r.Result, r.State,
            r.SupersedesId, r.SupersededBy, r.SupersededAt,
            [.. readings.Select(x => new InspectionReadingView(x.Id, x.StepId, x.Sequence, x.StepType, x.Result, x.Label, x.ValueText, x.ValueNumber, x.Unit, x.ToleranceMin,
                x.ToleranceMax, x.InTolerance, x.Note))]);
    }
}
