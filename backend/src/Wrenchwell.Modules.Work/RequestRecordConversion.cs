using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.RequestStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>POST /requests/{id}/convert-to-record: the intake target code (request_intake_targets) and the defects (the request's own when none).</summary>
public sealed record ConvertToRecordBody(string? TargetCode, IReadOnlyList<RequestDefect>? Defects);

public sealed record RequestRecordRef(Guid RequestId, Guid RecordId);

/// <summary>
/// Run 13 R2 (FL11, FLT-34; contract 9): a request becomes a pack record of its asset's intake target (IRequestRecordIntake, Retention.Contracts
/// only). A person with requests.triage at the request's site converts any open request (POST /requests/{id}/convert-to-record); a staff request
/// flagged defectReport is converted at submit when the target's setting says so. The request row is locked first (two conversions at once:
/// the second 409 request_already_converted); in ONE transaction the record (with its holds and work order), the request converted_to_record
/// with converted_pack_record_id, one history row and requests.request.converted_to_record. A failure rolls everything back.
/// </summary>
public sealed class RequestRecordConversion(AppDbContext db, IAuditWriter audit, RequestGate gate, IRequestRecordIntake intake, IClock clock)
{
    private const string TriagePermission = "requests.triage";

    /// <summary>Run 13 R5 FX13-3 R3 (ruling F1289, RS roles): converting a request into a regulated record also needs pack_records.create at the request's site.</summary>
    private const string RecordCreatePermission = "pack_records.create";

    public async Task<RequestRecordRef> ConvertAsync(Guid id, ConvertToRecordBody? body, CancellationToken ct = default)
    {
        if (!gate.IsPerson) throw new CodedException(403, RegulatedActorGuard.Code, RegulatedActorGuard.Message);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.work_request WHERE id = {id} FOR UPDATE", ct);
        var r = await gate.VisibleAsync(id, track: true, ct);
        if (!await gate.HasAllAsync([TriagePermission, RecordCreatePermission], r.SiteId, ct))
            throw new ForbiddenException("Converting a request to a record needs request triage and record creation at this site.");
        if (r.Status is S.Converted or S.ConvertedToIncident or S.ConvertedToRecord)
            throw new CodedException(409, RequestCodes.RequestAlreadyConverted, "This request has already been converted.");
        if (!RequestStateTable.TryGet(r.Status, RequestTransitions.Convert, out _))
            throw new CodedException(409, RequestCodes.RequestNotOpen, $"A request that is {RequestStatusLabels.Staff(r.Status)} cannot be converted.");
        if (r.AssetId is not { } asset) throw new ValidationException("assetId", "Only a request about an asset becomes a record of it.");
        var target = await intake.TargetAsync(r.SiteId, asset, body?.TargetCode?.Trim(), ct)
                     ?? throw new ValidationException("targetCode", "This asset has no record a request can be converted to.");
        var defects = body?.Defects is { Count: > 0 } given ? given : [new RequestDefect(null, null, r.Description)];
        var record = await intake.CreateAsync(new RequestRecordIntakeRequest(r.Id, r.ReferenceCode, r.SiteId, asset, r.SubmittedAt, r.Description, defects, target.Code, r.RequesterUserId), ct);
        await MarkAsync(r, record, ct);
        return new RequestRecordRef(r.Id, record);
    }

    /// <summary>FLT-34 AC1: a staff request flagged as a defect report on an asset with an intake target is converted at submit when the target's setting is on.</summary>
    internal async Task<Guid?> AutoAsync(WorkRequest r, string? groupCode, CancellationToken ct)
    {
        if (r.AssetId is not { } asset || !gate.IsPerson) return null;
        // Run 13 fix round 1 (3a, F1279): only a staff entry converts at submit: the caller holds requests.triage at the request's site (an entry
        // for a caller, enteredFor, included); any other request (an Operator's badge or password session with requests.create) stays new
        // Run 13 R5 (F1289): and pack_records.create at the site, as the manual conversion
        if (!await gate.HasAllAsync([TriagePermission, RecordCreatePermission], r.SiteId, ct)) return null;
        var target = await intake.TargetAsync(r.SiteId, asset, null, ct);
        if (target is not { AutoConvert: true }) return null;
        var record = await intake.CreateAsync(new RequestRecordIntakeRequest(r.Id, r.ReferenceCode, r.SiteId, asset, r.SubmittedAt, r.Description,
            [new RequestDefect(groupCode, null, r.Description)], target.Code, r.RequesterUserId), ct);
        await MarkAsync(r, record, ct);
        return record;
    }

    private async Task MarkAsync(WorkRequest r, Guid record, CancellationToken ct)
    {
        var from = r.Status;
        r.Status = S.ConvertedToRecord;
        r.ConvertedPackRecordId = record;
        db.Add(RequestRules.History(r.Id, from, r.Status, RequestTransitions.Convert, "user", gate.Me, null, clock.UtcNow));
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.ConvertedToRecord, RequestEntityTypes.Request, r.Id, new { status = from },
            new { request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, status_from = from, status_to = r.Status, actor_kind = "user", pack_record_id = record },
            SiteId: r.SiteId), ct);
    }
}
