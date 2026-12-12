using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13 R2 (FL11, FLT-34): the generic request-to-pack-record intake. The target of a request on an asset is the request_intake_targets item
/// of a pack switched on at the request's site (or for the organization) whose applies_to_class is the asset's class (pack item code); the
/// automatic conversion follows the site setting the target names (auto_convert_setting). The record itself is made by the handler of the
/// target's record type (<see cref="IPackRecordIntakeHandler"/>). Data driven: no pack or record type is named here.
/// </summary>
public sealed class RequestRecordIntake(AppDbContext db, IClock clock, IEnumerable<IPackRecordIntakeHandler> handlers) : IRequestRecordIntake
{
    public async Task<RequestIntakeTarget?> TargetAsync(Guid siteId, Guid assetId, string? targetCode, CancellationToken ct = default)
    {
        var classCode = await (from a in db.Set<Asset>().AsNoTracking()
                               join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                               where a.Id == assetId
                               select c.PackItemCode).SingleOrDefaultAsync(ct);
        if (classCode is null) return null;
        var packs = await (from s in db.Set<PackSwitch>().AsNoTracking()
                           join p in db.Set<Pack>().AsNoTracking() on s.PackId equals p.Id
                           where s.State == "on" && s.EffectiveTo == null && (s.SiteId == siteId || s.SiteId == null)
                           select p.Code).Distinct().ToListAsync(ct);
        foreach (var pack in packs.Order(StringComparer.Ordinal))
        {
            var content = await PackSettingReads.ContentAsync(db, pack, siteId, ct);
            foreach (var t in (content?["request_intake_targets"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if ((string?)t["applies_to_class"] != classCode || (string?)t["code"] is not { } code || (string?)t["record_type"] is not { } rt) continue;
                if (targetCode is not null && code != targetCode) continue;
                var auto = (string?)t["auto_convert_setting"] is { } key && (await PackSettingReads.NowAsync(db, pack, siteId, key, clock.UtcNow, ct, content)).Bool;
                return new RequestIntakeTarget(code, rt, pack, auto);
            }
        }

        return null;
    }

    public async Task<Guid> CreateAsync(RequestRecordIntakeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = await TargetAsync(request.SiteId, request.AssetId, request.TargetCode, ct) ?? throw new NotFoundException("Intake target");
        var content = await PackSettingReads.ContentAsync(db, target.PackCode, request.SiteId, ct);
        var status = (content?["request_intake_targets"] as JsonArray ?? []).OfType<JsonObject>().Where(t => (string?)t["code"] == target.Code).Select(t => (string?)t["status"])
            .FirstOrDefault() ?? throw new InvalidOperationException($"The intake target {target.Code} names no status.");
        var handler = handlers.FirstOrDefault(h => h.RecordTypeCode == target.RecordType) ?? throw new NotFoundException("Intake target");
        return await handler.CreateFromRequestAsync(request, status, ct);
    }
}
