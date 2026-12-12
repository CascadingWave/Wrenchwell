using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13 R5 (FLT-59-AC7; contract 6): the due notice of a pack PM. A PM whose completion_sources name a record type of a pack, and whose pack
/// item (pm_definitions, matched by that record type) names a due_notice type, tells that type's audience once per due date when the instance's
/// effective due date is within the PM's lead time (lead_time_days, PM data). The notice says when the current valid-through date ends; it never
/// states a compliance status. One organization per call, as the system job (ReminderJobs, its own unit). Generic: no pack or type is named here.
/// </summary>
public sealed class PackPmDueNotices(AppDbContext db, IClock clock, IAudienceNotifier notices, Wrenchwell.Modules.Config.Contracts.IPackSwitches switches)
{
    private const string DueNoticeKey = "due_notice";
    private const string SubjectType = "pm_instance";

    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        _ = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var schedules = await db.Set<PmSchedule>().AsNoTracking().Where(p => p.State == "active" && p.CompletionSources != null)
            .Select(p => new { p.Id, p.Name, p.LeadTimeDays, p.CompletionSources }).ToListAsync(ct);
        var sent = 0;
        foreach (var p in schedules)
        {
            var types = (JsonNode.Parse(p.CompletionSources!) as JsonArray ?? []).OfType<JsonObject>().Select(s => (string?)s["record_type"]).OfType<string>().ToList();
            if (types.Count == 0) continue;
            var pack = await db.Set<RecordType>().AsNoTracking().Where(t => types.Contains(t.Code) && t.PackCode != null).Select(t => t.PackCode).FirstOrDefaultAsync(ct);
            if (pack is null) continue;
            var instances = await db.Set<PmInstance>().AsNoTracking().Where(i => i.PmScheduleId == p.Id && i.EffectiveDueLocalDate != null && i.State != "retired")
                .Select(i => new { i.Id, i.SiteId, i.SiteTzId, i.AssetId, Due = i.EffectiveDueLocalDate!.Value }).ToListAsync(ct);
            if (instances.Count == 0) continue;
            // Run 13 Gate 4 (CS13-27): the pack's effective switch at the instance's site decides (the site's override, else the organization's
            // state), never the content fallback to the organization's pin; a site where the pack is off gets no notice. Run 13 Gate 4 code review
            // round 2 (CR2-2): decided by PackSwitchService.Effective itself, through IPackSwitches.IsActiveAsync (the no-row case included: no
            // switch row is off), never a second reading of the switch rows here; one lookup per site
            var onAt = new Dictionary<Guid, bool>();
            async Task<bool> PackOnAsync(Guid site) => onAt.TryGetValue(site, out var on) ? on : onAt[site] = await switches.IsActiveAsync(pack, site, ct);
            // Run 13 Gate 4 (relay nit 7): the lookups that do not depend on the instance are read once: the item in the content of each site, the tags
            var items = new Dictionary<Guid, string?>();
            var assetIds = instances.Select(i => i.AssetId).Distinct().ToList();
            var tags = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Tag, ct);
            foreach (var i in instances)
            {
                var today = SiteDateMath.ToSiteLocalDate(clock.UtcNow, i.SiteTzId);
                if (today > i.Due || i.Due.AddDays(-p.LeadTimeDays) > today) continue;
                if (!await PackOnAsync(i.SiteId)) continue;
                if (!items.TryGetValue(i.SiteId, out var dueNotice))
                {
                    var content = await PackSettingReads.ContentAsync(db, pack, i.SiteId, ct);
                    var item = (content?["pm_definitions"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(d =>
                        (d["completion_sources"] as JsonArray ?? []).OfType<JsonObject>().Any(s => types.Contains((string?)s["record_type"] ?? string.Empty)));
                    items[i.SiteId] = dueNotice = (string?)item?[DueNoticeKey];
                }

                if (dueNotice is not { Length: > 0 } notice) continue;
                var key = $"pm-due-notice:{i.Id:N}:{i.Due:yyyyMMdd}";
                if (await db.Set<Notification>().AsNoTracking().AnyAsync(n => n.DedupeKey != null && n.DedupeKey.StartsWith(key), ct)) continue; // told once per due date
                var tag = tags.GetValueOrDefault(i.AssetId) ?? string.Empty;
                var day = i.Due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var count = await notices.NotifyAudienceAsync(notice, i.SiteId, new Dictionary<string, string>
                {
                    ["subject"] = $"Due {day}: {p.Name} ({tag})",
                    ["body"] = $"{tag}: {p.Name} is due on {day} ({i.SiteTzId}); the current valid through date ends then.",
                }, SubjectType, i.Id, key, null, ct);
                if (count > 0) sent++;
            }
        }

        return sent;
    }
}
