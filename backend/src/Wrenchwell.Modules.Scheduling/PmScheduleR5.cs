using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 4 R5 additions to the PM schedule service (Inspections spec 6.3, 4.1; forks K79, K82, K89): route stops (pm_target rows of type stop with
/// sequence, stop checklist and an asset or a location; at least two, at most route_stop_max of rule set scheduling.inspections, all at one
/// site, each with a published checklist), the certificate_required flag and the regulatory attributes (regulatory, authority, requirement
/// text). All four are protected attributes (on an active regulated PM a change is a proposal); a null value in an input keeps the stored one,
/// so an edit made from an older form never clears them.
/// </summary>
public sealed partial class PmScheduleService
{
    private const int AuthorityMax = 500;
    private const int RequirementTextMax = 4000;
    private const int RouteStopMin = 2;

    /// <summary>A validated stop: its input and the site of its asset or location.</summary>
    private sealed record CheckedStop(PmRouteStopInput Stop, int Sequence, Guid SiteId);

    /// <summary>The R5 values of a validated definition (null-keeps-stored resolved against <paramref name="existing"/>).</summary>
    private sealed record R5Values(IReadOnlyList<CheckedStop> Stops, bool CertificateRequired, bool Regulatory, string? Authority, string? RequirementText);

    private async Task<R5Values> ValidateR5Async(PmScheduleInput i, PmSchedule? existing, string kind, bool regulated, Dictionary<string, string[]> e, CancellationToken ct)
    {
        var certificate = i.CertificateRequired ?? existing?.CertificateRequired ?? false;
        var regulatory = i.Regulatory ?? existing?.Regulatory ?? false;
        var authority = i.Authority is null ? existing?.Authority : Clean(i.Authority);
        var requirement = i.RequirementText is null ? existing?.RequirementText : Clean(i.RequirementText);
        if (regulatory && !regulated) e["regulatory"] = ["A regulatory requirement is a regulated PM: set it regulated with its hard maximum and citation."];
        if (authority is { Length: > AuthorityMax }) e["authority"] = [$"Keep the authority to {AuthorityMax} characters."];
        if (requirement is { Length: > RequirementTextMax }) e["requirementText"] = [$"Keep the requirement text to {RequirementTextMax} characters."];

        IReadOnlyList<PmRouteStopInput> stops = i.Stops ?? (existing is null ? [] : await CurrentStopsAsync(existing.Id, ct));
        var result = new List<CheckedStop>();
        if (kind != PmKinds.Route)
        {
            if (i.Stops is { Count: > 0 }) e["stops"] = ["Only a route has stops."];
            return new R5Values(result, certificate, regulatory, authority, requirement);
        }

        var max = await rules.IntAsync(InspectionRuleKeys.RuleSet, InspectionRuleKeys.RouteStopMax, ct);
        if (stops.Count < RouteStopMin) e["stops"] = [$"A route has at least {RouteStopMin} stops."];
        else if (stops.Count > max) e["stops"] = [$"A route has at most {max} stops (rule data)."];
        else
        {
            var seen = new HashSet<Guid>();
            Guid? site = null;
            var ordered = stops.Select((s, k) => (Stop: s, Index: k, Sequence: s.Sequence ?? k + 1)).OrderBy(x => x.Sequence).ThenBy(x => x.Index).ToList();
            for (var n = 0; n < ordered.Count; n++)
            {
                var (s, k, _) = ordered[n];
                var key = $"stops[{k}]";
                if ((s.AssetId is null) == (s.LocationId is null))
                {
                    e[$"{key}.assetId"] = ["A stop is one asset or one location."];
                    continue;
                }

                Guid? stopSite;
                if (s.AssetId is { } aid)
                {
                    var asset = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == aid, ct);
                    if (asset is null || asset.Status is "retired" or "disposed")
                    {
                        e[$"{key}.assetId"] = ["Choose a live asset of this organization."];
                        continue;
                    }

                    stopSite = await SiteOfLocationAsync(asset.LocationId, ct);
                }
                else
                {
                    var lid = s.LocationId!.Value;
                    if (!await db.Set<LocationNode>().AnyAsync(x => x.Id == lid, ct))
                    {
                        e[$"{key}.locationId"] = ["Choose a location of this organization."];
                        continue;
                    }

                    stopSite = await SiteOfLocationAsync(lid, ct);
                }

                if (!seen.Add(s.AssetId ?? s.LocationId!.Value)) e[$"{key}.assetId"] = ["This stop is already on the route."];
                if (s.ChecklistTemplateId is not { } template || !await PublishedChecklistAsync(template, ct))
                {
                    e[$"{key}.checklistTemplateId"] = ["Choose an active, published checklist for this stop."];
                }

                if (stopSite is not { } st) continue;
                site ??= st;
                if (st != site) e[$"{key}.assetId"] = ["Every stop of a route is at the same site."];
                result.Add(new CheckedStop(s, n + 1, st));
            }
        }

        if (!e.ContainsKey("stops") && e.Keys.FirstOrDefault(k => k.StartsWith("stops[", StringComparison.Ordinal)) is { } first) e["stops"] = e[first];
        return new R5Values(result, certificate, regulatory, authority, requirement);
    }

    private Task<bool> PublishedChecklistAsync(Guid templateId, CancellationToken ct) =>
        (from t in db.Set<ChecklistTemplate>()
         join v in db.Set<ChecklistTemplateVersion>() on t.Id equals v.TemplateId
         where t.Id == templateId && t.Status == ChecklistValues.Active && v.State == ChecklistValues.Published
         select t.Id).AnyAsync(ct);

    private async Task<List<PmRouteStopInput>> CurrentStopsAsync(Guid pmId, CancellationToken ct) =>
        await db.Set<PmTarget>().AsNoTracking().Where(t => t.PmScheduleId == pmId && t.RemovedAt == null && t.TargetType == PmStopValues.TargetType)
            .OrderBy(t => t.Sequence).Select(t => new PmRouteStopInput(t.AssetId, t.StopLocationId, t.StopChecklistTemplateId, t.Sequence)).ToListAsync(ct);

    /// <summary>Stops: the live stops become the input stops (matched by asset or location; sequence and checklist edited in place; a removed stop is marked removed, never deleted).</summary>
    private async Task WriteStopsAsync(PmSchedule p, IReadOnlyList<CheckedStop> stops, CancellationToken ct)
    {
        var live = await db.Set<PmTarget>().Where(t => t.PmScheduleId == p.Id && t.RemovedAt == null && t.TargetType == PmStopValues.TargetType).ToListAsync(ct);
        var wanted = stops.ToDictionary(s => s.Stop.AssetId ?? s.Stop.LocationId!.Value);
        foreach (var t in live.Where(t => !wanted.ContainsKey(t.AssetId ?? t.StopLocationId!.Value)))
        {
            t.RemovedAt = clock.UtcNow;
            t.RemovedBy = Me;
        }

        foreach (var t in live.Where(t => wanted.ContainsKey(t.AssetId ?? t.StopLocationId!.Value)))
        {
            var s = wanted[t.AssetId ?? t.StopLocationId!.Value];
            t.Sequence = s.Sequence;
            t.StopChecklistTemplateId = s.Stop.ChecklistTemplateId;
        }

        var have = live.Select(t => t.AssetId ?? t.StopLocationId!.Value).ToHashSet();
        foreach (var s in stops.Where(s => !have.Contains(s.Stop.AssetId ?? s.Stop.LocationId!.Value)))
        {
            db.Add(new PmTarget
            {
                Id = Ids.New(), PmScheduleId = p.Id, TargetType = PmStopValues.TargetType, AssetId = s.Stop.AssetId, StopLocationId = s.Stop.LocationId, SiteId = s.SiteId,
                Sequence = s.Sequence, StopChecklistTemplateId = s.Stop.ChecklistTemplateId,
            });
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task<List<PmRouteStopView>> StopViewsAsync(Guid pmId, CancellationToken ct)
    {
        var stops = await db.Set<PmTarget>().AsNoTracking().Where(t => t.PmScheduleId == pmId && t.RemovedAt == null && t.TargetType == PmStopValues.TargetType)
            .OrderBy(t => t.Sequence).ToListAsync(ct);
        var assetIds = stops.Where(t => t.AssetId != null).Select(t => t.AssetId!.Value).ToList();
        var assets = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var locationIds = stops.Where(t => t.StopLocationId != null).Select(t => t.StopLocationId!.Value).ToList();
        var locations = await db.Set<LocationNode>().AsNoTracking().Where(n => locationIds.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var templateIds = stops.Where(t => t.StopChecklistTemplateId != null).Select(t => t.StopChecklistTemplateId!.Value).ToList();
        var templates = await db.Set<ChecklistTemplate>().AsNoTracking().Where(c => templateIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        return [.. stops.Select(t => new PmRouteStopView(t.Id, t.Sequence, t.AssetId, t.AssetId is { } a && assets.TryGetValue(a, out var asset) ? $"{asset.Tag} {asset.Name}" : null,
            t.StopLocationId, t.StopLocationId is { } l ? locations.GetValueOrDefault(l) : null, t.StopChecklistTemplateId,
            t.StopChecklistTemplateId is { } c ? templates.GetValueOrDefault(c) : null, t.AssetId is { } aa && assets.TryGetValue(aa, out var x) && x.Status is "retired" or "disposed"))];
    }
}

/// <summary>pm_target values of route stops (M051).</summary>
internal static class PmStopValues
{
    public const string TargetType = "stop";
}
