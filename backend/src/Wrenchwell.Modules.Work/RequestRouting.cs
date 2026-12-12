using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Routing of one request at submit (WRQ-10; fork F34): T1 when the request leaves Awaiting confirmation (or at once when
/// safety-flagged), T2 and T3 at submit. Reads the site's active rules, the location path and the site queue, lets the pure
/// <see cref="RoutingResolver"/> decide, records routed_team_id and routing_reason and audits requests.request.routed (team
/// and reason) in the caller's transaction. A rule whose team is retired falls to the default queue and the organization's
/// administrators are told (notification requests.routing_team_retired). Later rule changes never re-route a request.
/// </summary>
public sealed class RequestRouter(AppDbContext db, IAuditWriter audit, INotifier notifier, RequestNotices notices, ILogger<RequestRouter> log)
{
    /// <summary>Notification type of the retired-team fallback (seeded in system-seed.json).</summary>
    public const string RetiredTeamNotice = "requests.routing_team_retired";

    /// <summary>Routes a tracked, already saved request and saves the result.</summary>
    public async Task<RoutingResult> RouteAsync(WorkRequest r, CancellationToken ct = default)
    {
        var path = await db.Set<LocationClosure>().AsNoTracking().Where(c => c.DescendantId == r.LocationId).OrderBy(c => c.Depth).Select(c => c.AncestorId).ToListAsync(ct);
        var rules = await db.Set<RequestRoutingRule>().AsNoTracking().Where(x => x.SiteId == r.SiteId && x.Active)
            .Select(x => new RoutingRuleCandidate(x.Id, x.CategoryId, x.LocationId, x.TeamId, x.Active)).ToListAsync(ct);
        var queue = await db.Set<RequestSiteQueue>().AsNoTracking().Where(q => q.SiteId == r.SiteId).Select(q => (Guid?)q.TeamId).SingleOrDefaultAsync(ct);
        var teamIds = rules.Select(x => x.TeamId).Concat(queue is { } q ? new[] { q } : Array.Empty<Guid>()).Distinct().ToList();
        var active = (await db.Set<Team>().AsNoTracking().Where(t => teamIds.Contains(t.Id) && t.Status == "active").Select(t => t.Id).ToListAsync(ct)).ToHashSet();
        var result = RoutingResolver.Resolve(r.CategoryId, path, rules, queue, active);

        r.RoutedTeamId = result.TeamId;
        r.RoutingReason = result.Reason;
        await db.SaveChangesAsync(ct);
        var retiredTeam = result.TeamRetired ? (result.RuleId is { } rid ? rules.Single(x => x.Id == rid).TeamId : queue) : null;
        await audit.WriteAsync(new AuditEntry(RequestEvents.Routed, RequestEntityTypes.Request, r.Id, null, new
        {
            request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, category_id = r.CategoryId, location_id = r.LocationId, team_id = result.TeamId,
            rule_id = result.RuleId, reason = result.Reason, team_retired = result.TeamRetired, retired_team_id = retiredTeam,
        }, SiteId: r.SiteId), ct);

        if (result.TeamRetired && retiredTeam is { } gone)
        {
            var names = await db.Set<Team>().AsNoTracking().Where(t => t.Id == gone).Select(t => t.Name).SingleOrDefaultAsync(ct) ?? string.Empty;
            var site = await db.Set<LocationNode>().AsNoTracking().Where(n => n.Id == r.SiteId).Select(n => n.Name).SingleOrDefaultAsync(ct) ?? string.Empty;
            var data = new Dictionary<string, string>
            {
                ["team"] = names, ["site"] = site, ["reference"] = RequestReferenceCodes.Display(r.ReferenceCode), ["link"] = "/admin/requests/routing",
            };
            var day = DateTimeOffset.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            await notifier.NotifyAdministratorsAsync(RetiredTeamNotice, data, RequestEntityTypes.Request, r.Id, $"{RetiredTeamNotice}:{result.RuleId ?? gone:N}:{day}", ct);
            log.LogWarning("Request {RequestId} fell back from retired team {TeamId} ({Reason})", r.Id, gone, result.Reason);
        }

        // R3b carry-in (spec 10): a New request is announced for triage (routed team or site reviewers); a Held one to the fallback reviewers
        if (r.Status == RequestStatuses.New) await notices.NewForTriageAsync(r, ct);
        else if (r.Status == RequestStatuses.Held) await notices.HeldAsync(r, ct);
        log.LogInformation("Request {RequestId} routed to team {TeamId} ({Reason})", r.Id, result.TeamId, result.Reason);
        return result;
    }
}

/// <summary>
/// Routing rules and site default queues (WRQ-10 AC1-AC5; fork F34; spec 14): requests.administer. A rule names a category
/// and/or a location subtree of one site and a team; the team must be active and belong to that site or to no site, the
/// location must be inside the site (otherwise 422 routing_scope_mismatch, the scope stated). One active rule per (site,
/// category, location) (409 duplicate_routing_rule). Changes are audited with before and after and never re-route requests
/// already routed. Rules are retired, never deleted; the site of a rule never changes.
/// </summary>
public sealed class RequestRoutingService(AppDbContext db, IAuditWriter audit, IClock clock)
{
    private const string RuleEntity = "Routing rule";

    private readonly RequestLocations locations = new(db);

    // ------------------------------------------------------------------------------------------------ rules

    public async Task<IReadOnlyList<RoutingRuleView>> ListRulesAsync(Guid? siteId, CancellationToken ct = default)
    {
        var q = db.Set<RequestRoutingRule>().AsNoTracking();
        if (siteId is { } s) q = q.Where(r => r.SiteId == s);
        var rules = await q.OrderByDescending(r => r.Active).ThenBy(r => r.SiteId).ThenBy(r => r.CreatedAt).ToListAsync(ct);
        return await ViewsAsync(rules, ct);
    }

    public async Task<RoutingRuleView> GetRuleAsync(Guid id, CancellationToken ct = default) =>
        (await ViewsAsync([await FindRuleAsync(id, false, ct)], ct))[0];

    private async Task<RequestRoutingRule> FindRuleAsync(Guid id, bool track, CancellationToken ct)
    {
        var q = track ? db.Set<RequestRoutingRule>() : db.Set<RequestRoutingRule>().AsNoTracking();
        return await q.SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(RuleEntity);
    }

    private async Task<IReadOnlyList<RoutingRuleView>> ViewsAsync(IReadOnlyList<RequestRoutingRule> rules, CancellationToken ct)
    {
        var info = await locations.InfoAsync(rules.Select(r => r.SiteId).Concat(rules.Where(r => r.LocationId != null).Select(r => r.LocationId!.Value)), ct);
        var categoryIds = rules.Where(r => r.CategoryId != null).Select(r => r.CategoryId!.Value).Distinct().ToList();
        var categories = await db.Set<RequestCategory>().AsNoTracking().Where(c => categoryIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var teamIds = rules.Select(r => r.TeamId).Distinct().ToList();
        var teams = await db.Set<Team>().AsNoTracking().Where(t => teamIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        return [.. rules.Select(r => new RoutingRuleView(r.Id, r.SiteId, info.GetValueOrDefault(r.SiteId)?.SiteName ?? string.Empty, r.CategoryId,
            r.CategoryId is { } c ? categories.GetValueOrDefault(c) : null, r.LocationId, r.LocationId is { } l ? info.GetValueOrDefault(l)?.Label : null,
            r.TeamId, teams.GetValueOrDefault(r.TeamId)?.Name ?? string.Empty, teams.GetValueOrDefault(r.TeamId)?.Status == "active", r.Active, r.RetiredAt, r.UpdatedAt, r.RowVersion))];
    }

    public async Task<RoutingRuleView> CreateRuleAsync(SaveRoutingRule req, CancellationToken ct = default)
    {
        var (site, category, location, team) = await CheckRuleAsync(req, ct);
        await EnsureNoActiveTwinAsync(site, category, location, null, ct);
        var r = new RequestRoutingRule { Id = Ids.New(), SiteId = site, CategoryId = category, LocationId = location, TeamId = team, Active = true };
        db.Add(r);
        await SaveRuleAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.RoutingRuleCreated, RequestEntityTypes.RoutingRule, r.Id, null, Snapshot(r), SiteId: r.SiteId), ct);
        return await GetRuleAsync(r.Id, ct);
    }

    public async Task<RoutingRuleView> UpdateRuleAsync(Guid id, SaveRoutingRule req, CancellationToken ct = default)
    {
        var r = await FindRuleAsync(id, true, ct);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != r.RowVersion) throw new ConcurrencyException(await GetRuleAsync(r.Id, ct));
        if (!r.Active) throw new CodedException(409, RequestCodes.RuleRetired, "This rule is retired. Add a new rule instead.");
        if (req.SiteId is { } s && s != r.SiteId) throw new ValidationException("siteId", "The site of a rule cannot change. Retire it and add a rule at the other site.");
        var (_, category, location, team) = await CheckRuleAsync(req with { SiteId = r.SiteId }, ct);
        if (category == r.CategoryId && location == r.LocationId && team == r.TeamId) return await GetRuleAsync(r.Id, ct);
        await EnsureNoActiveTwinAsync(r.SiteId, category, location, r.Id, ct);
        var before = Snapshot(r);
        r.CategoryId = category;
        r.LocationId = location;
        r.TeamId = team;
        await SaveRuleAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.RoutingRuleUpdated, RequestEntityTypes.RoutingRule, r.Id, before, Snapshot(r), SiteId: r.SiteId), ct);
        return await GetRuleAsync(r.Id, ct);
    }

    public async Task<RoutingRuleView> RetireRuleAsync(Guid id, RoutingActionBody req, CancellationToken ct = default)
    {
        var r = await FindRuleAsync(id, true, ct);
        if (req.RowVersion is { } rv && rv != r.RowVersion) throw new ConcurrencyException(await GetRuleAsync(r.Id, ct));
        if (!r.Active) return await GetRuleAsync(r.Id, ct);
        var note = RequestRules.Clean(req.Note);
        if (note is { Length: > 500 }) throw new ValidationException("note", "Keep the note to 500 characters.");
        var before = Snapshot(r);
        r.Active = false;
        r.RetiredAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.RoutingRuleRetired, RequestEntityTypes.RoutingRule, r.Id, before, Snapshot(r), note, SiteId: r.SiteId), ct);
        return await GetRuleAsync(r.Id, ct);
    }

    private static object Snapshot(RequestRoutingRule r) =>
        new { site_id = r.SiteId, category_id = r.CategoryId, location_id = r.LocationId, team_id = r.TeamId, active = r.Active, retired_at = r.RetiredAt };

    /// <summary>The checks of a rule (F34): site, a category and/or a location, an active team; team and location within the rule's site.</summary>
    private async Task<(Guid Site, Guid? Category, Guid? Location, Guid Team)> CheckRuleAsync(SaveRoutingRule req, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (req.SiteId is null) errors["siteId"] = ["Choose the site."];
        if (req.TeamId is null) errors["teamId"] = ["Choose the team that receives the requests."];
        if (req.CategoryId is null && req.LocationId is null) errors["categoryId"] = ["Choose a category, a location or both. The site's default queue takes everything else."];
        if (errors.Count > 0) throw new ValidationException(errors);
        var site = await SiteAsync(req.SiteId!.Value, ct);
        if (req.CategoryId is { } cat)
        {
            var category = await db.Set<RequestCategory>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == cat, ct) ?? throw new ValidationException("categoryId", "Choose a category from the list.");
            if (!category.Active) throw new ValidationException("categoryId", "This category is retired. Choose an active category.");
        }

        if (req.LocationId is { } loc)
        {
            var info = await locations.OneAsync(loc, ct) ?? throw new ValidationException("locationId", "Choose a location from the list.");
            if (info.SiteId != site.Id)
            {
                throw ScopeMismatch("locationId", $"The location {info.Label} is outside the scope of site {site.Name}. Choose a location of this site.");
            }
        }

        await TeamForSiteAsync(req.TeamId!.Value, site, "teamId", ct);
        return (site.Id, req.CategoryId, req.LocationId, req.TeamId!.Value);
    }

    private async Task EnsureNoActiveTwinAsync(Guid site, Guid? category, Guid? location, Guid? self, CancellationToken ct)
    {
        if (await db.Set<RequestRoutingRule>().AnyAsync(r => r.Active && r.Id != self && r.SiteId == site && r.CategoryId == category && r.LocationId == location, ct))
        {
            throw new CodedException(409, RequestCodes.DuplicateRoutingRule, "An active rule for this site, category and location already exists. Change that rule instead.");
        }
    }

    private async Task SaveRuleAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new CodedException(409, RequestCodes.DuplicateRoutingRule, "An active rule for this site, category and location already exists.");
        }
    }

    // ------------------------------------------------------------------------------------------------ site default queues

    public async Task<IReadOnlyList<SiteQueueView>> ListQueuesAsync(CancellationToken ct = default)
    {
        var sites = await (from s in db.Set<Site>().AsNoTracking()
                           join n in db.Set<LocationNode>().AsNoTracking() on s.Id equals n.Id
                           orderby n.Name
                           select new { s.Id, n.Name }).ToListAsync(ct);
        var result = new List<SiteQueueView>();
        foreach (var s in sites) result.Add(await QueueViewAsync(new SiteRef(s.Id, s.Name), ct));
        return result;
    }

    public async Task<SiteQueueView> GetQueueAsync(Guid siteId, CancellationToken ct = default) => await QueueViewAsync(await SiteAsync(siteId, ct), ct);

    private async Task<SiteQueueView> QueueViewAsync(SiteRef site, CancellationToken ct)
    {
        var q = await db.Set<RequestSiteQueue>().AsNoTracking().SingleOrDefaultAsync(x => x.SiteId == site.Id, ct);
        var team = q is null ? null : await db.Set<Team>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == q.TeamId, ct);
        return new SiteQueueView(site.Id, site.Name, q?.TeamId, team?.Name, team is null ? null : team.Status == "active", q?.RowVersion);
    }

    /// <summary>Sets the site's default queue (audited requests.sitequeue.updated with before and after); requests already routed keep their team.</summary>
    public async Task<SiteQueueView> SetQueueAsync(Guid siteId, SaveSiteQueue req, CancellationToken ct = default)
    {
        var site = await SiteAsync(siteId, ct);
        if (req.TeamId is not { } teamId) throw new ValidationException("teamId", "Choose the team of the default queue.");
        await TeamForSiteAsync(teamId, site, "teamId", ct);
        var q = await db.Set<RequestSiteQueue>().SingleOrDefaultAsync(x => x.SiteId == site.Id, ct);
        Guid? before = q?.TeamId;
        if (q is not null && q.TeamId == teamId) return await QueueViewAsync(site, ct);
        if (q is null)
        {
            q = new RequestSiteQueue { Id = Ids.New(), SiteId = site.Id, TeamId = teamId };
            db.Add(q);
        }
        else
        {
            q.TeamId = teamId;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.SiteQueueUpdated, RequestEntityTypes.SiteQueue, q.Id, new { site_id = site.Id, team_id = before },
            new { site_id = site.Id, team_id = teamId }, SiteId: site.Id), ct);
        return await QueueViewAsync(site, ct);
    }

    // ------------------------------------------------------------------------------------------------ shared checks

    private sealed record SiteRef(Guid Id, string Name);

    /// <summary>A site of the organization (row-level security hides another organization's: 404 like an unknown id).</summary>
    private async Task<SiteRef> SiteAsync(Guid siteId, CancellationToken ct)
    {
        var site = await (from s in db.Set<Site>().AsNoTracking()
                          join n in db.Set<LocationNode>().AsNoTracking() on s.Id equals n.Id
                          where s.Id == siteId
                          select new SiteRef(s.Id, n.Name)).SingleOrDefaultAsync(ct);
        return site ?? throw new NotFoundException("Site");
    }

    /// <summary>The team must exist, be active and belong to the site or to no site (WRQ-10-AC3: the scope mismatch is stated).</summary>
    private async Task TeamForSiteAsync(Guid teamId, SiteRef site, string field, CancellationToken ct)
    {
        var team = await db.Set<Team>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == teamId, ct) ?? throw new ValidationException(field, "Choose a team from the list.");
        if (team.Status != "active") throw new ValidationException(field, $"{team.Name} is retired. Choose an active team.");
        if (team.SiteId is { } own && own != site.Id)
        {
            throw ScopeMismatch(field, $"{team.Name} belongs to another site, so its scope does not cover {site.Name}. Choose a team of this site or an organization-wide team.");
        }
    }

    private static CodedException ScopeMismatch(string field, string message) =>
        new(422, RequestCodes.RoutingScope, message, new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { [field] = [message] } });
}
