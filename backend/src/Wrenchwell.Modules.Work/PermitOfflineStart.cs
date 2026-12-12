using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 12 R2c (SAF-52, Addendum S17 (m), S28; forks F510, F534; D25): the server half of a start the device judged on its cached permit list. A
/// start carrying permitCachedAt writes, in the start's own transaction, workorders.permit.started_on_cache for every permit of the order's
/// safety closure that was open at the cache time (own, linked, asset and location permits; pending, current or expired, or cancelled after
/// the cache). A permit cancelled or expired after the cache time (or ended by the start's occurred time), or a cache older than the version's
/// offline_staleness_minutes at the start, is flagged: workorders.permit.offline_start_flagged and permit_offline_start_invalid to the site
/// supervisors; otherwise the site supervisors get permit_offline_start. The start itself stands (applied at its occurred time; nothing is
/// discarded). An audit failure rolls the start back with everything else.
/// </summary>
internal static class PermitOfflineStart
{
    private const int ReasonMax = 500;
    private const int Unprocessable = 422;

    /// <summary>
    /// Run 12 RF (r2 item 5): the device's permitCachedAt is never after the database clock now (strict: a later value would forge the cache age
    /// and defeat cache_older_than_limit, cancelled_after_cache and expired_after_cache). Run 12 RF C (r2b item 1, F757): permitCachedAt is the
    /// server's syncedAt while occurredAt is the device clock, so a device behind the server may report a start slightly before the cache time;
    /// it is refused only when cachedAt is more than <paramref name="tolerance"/> (the occurredAt clock-skew tolerance of TimingAsync) after
    /// occurredAt; exactly the tolerance is accepted. Checked before anything is written: 422 permit_cached_at_invalid.
    /// </summary>
    public static async Task EnsureCachedAtValidAsync(AppDbContext db, DateTimeOffset cachedAt, DateTimeOffset occurredAt, TimeSpan tolerance, CancellationToken ct)
    {
        if (cachedAt > occurredAt + tolerance)
            throw new CodedException(Unprocessable, PermitR12Codes.CachedAtInvalid, "The permit list time is after the start time; the device clock or the queued start is wrong.");
        if (cachedAt > await DbClock.NowAsync(db, ct))
            throw new CodedException(Unprocessable, PermitR12Codes.CachedAtInvalid, "The permit list time is in the future; the device clock is wrong.");
    }

    public static async Task ApplyAsync(AppDbContext db, IAuditWriter audit, WorkOrderNotices notices, WorkOrder w, DateTimeOffset cachedAt,
        DateTimeOffset occurredAt, string? offlineReason, CancellationToken ct)
    {
        var reason = string.IsNullOrWhiteSpace(offlineReason) ? null : offlineReason.Trim();
        if (reason is { Length: > ReasonMax }) throw new ValidationException("offlineReason", $"Keep the reason to {ReasonMax} characters.");
        var members = (await PermitClosure.ReadAsync(db, [w.Id], ct))
            .Where(m => m.Permit.Status != SignatureValues.PermitCancelled || m.Permit.CancelledAt > cachedAt).ToList();
        if (members.Count == 0) return;
        var versionIds = members.Where(m => m.Permit.PermitTemplateVersionId != null).Select(m => m.Permit.PermitTemplateVersionId!.Value).Distinct().ToList();
        var versions = await db.Set<PermitTemplateVersion>().AsNoTracking().Where(v => versionIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct);
        var templateIds = members.Select(m => m.Permit.PermitTemplateId).Distinct().ToList();
        var templates = await db.Set<PermitTemplate>().AsNoTracking().Where(t => templateIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var supervisors = await notices.SupervisorsAsync(w.SiteId, ct);
        var ageMinutes = (occurredAt - cachedAt).TotalMinutes;
        foreach (var m in members.OrderBy(m => m.Permit.CreatedAt).ThenBy(m => m.Permit.Id))
        {
            var p = m.Permit;
            var v = p.PermitTemplateVersionId is { } vid ? versions.GetValueOrDefault(vid) : null;
            var t = templates.GetValueOrDefault(p.PermitTemplateId);
            var site = p.SiteId ?? w.SiteId;
            var reasons = new List<string>();
            if (p.Status == SignatureValues.PermitCancelled && p.CancelledAt > cachedAt) reasons.Add("cancelled_after_cache");
            if (p.Status == SignatureValues.PermitExpired && (p.ExpiredAt ?? p.ExpiresAt) > cachedAt) reasons.Add("expired_after_cache");
            else if (p.Status == SignatureValues.PermitCurrent && p.ExpiresAt is { } end && end <= occurredAt) reasons.Add("ended_before_start");
            if (v?.OfflineStalenessMinutes is { } limit && ageMinutes > limit) reasons.Add("cache_older_than_limit");
            var flagged = reasons.Count > 0;
            var common = new
            {
                permit_id = p.Id, permit_number = p.PermitNumber, work_order_id = w.Id, number = w.Number, subject_kind = m.SubjectKind, status = p.Status, permit_cached_at = cachedAt,
                occurred_at = occurredAt, cache_age_minutes = Math.Round(ageMinutes, 1), device_clock_behind = ageMinutes < 0, hard_stop = v?.HardStop ?? t?.LegallyRequired ?? true,
                offline_start_allowed = v?.OfflineStartAllowed ?? false, offline_staleness_minutes = v?.OfflineStalenessMinutes, offline_reason = reason,
            };
            await audit.WriteAsync(new AuditEntry(PermitR12Events.StartedOnCache, SignatureEntityTypes.Permit, p.Id, null, common, reason, SiteId: site), ct);
            if (flagged)
            {
                await audit.WriteAsync(new AuditEntry(PermitR12Events.OfflineStartFlagged, SignatureEntityTypes.Permit, p.Id, null,
                    new { common.permit_id, common.permit_number, common.work_order_id, common.number, common.status, common.permit_cached_at, common.occurred_at, reasons },
                    "Started offline on a permit status that was no longer valid", SiteId: site), ct);
            }

            if (supervisors.Count == 0) continue;
            var type = flagged ? PermitR12NoticeTypes.OfflineStartInvalid : PermitR12NoticeTypes.OfflineStart;
            var data = new Dictionary<string, string>
            {
                ["permit"] = t?.Name ?? string.Empty, ["number"] = p.PermitNumber ?? string.Empty, ["work_order"] = w.Number,
                ["started"] = occurredAt.ToString("yyyy-MM-dd'T'HH:mm'Z'", CultureInfo.InvariantCulture), ["link"] = $"/permits/{p.Id:D}",
            };
            await notices.PermitNoticeAsync(type, supervisors, data, p.Id, $"{type}:{w.Id:N}:{p.Id:N}", ct);
        }
    }
}
