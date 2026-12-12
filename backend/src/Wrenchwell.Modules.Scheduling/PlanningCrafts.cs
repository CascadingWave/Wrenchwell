using Wrenchwell.Modules.Identity.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 4 R6b crafts (PLN-15; Functional Spec Planning v1 section 7.6, ruling R-P4; forks K119, K126, K127, K128 (2)): a craft is one of the
/// person's existing qualifications (app.qualification; no craft table); the primary craft is the qualification marked is_primary (M054, at
/// most one per person: the old flag is cleared before the new one is set). A retired qualification type is not offered in pickers but the
/// person's old record still shows it (retired = true). Setting the primary needs scheduling.availability and is audited
/// scheduling.availability.edited (no new name). Another organization's person answers 404.
/// </summary>
public sealed partial class PlanningService
{
    private const string NoPrimaryCraft = "No primary craft";
    private const string ActiveType = "active";
    private const string PersonEntity = "Person";

    public async Task<PersonCrafts> PersonCraftsAsync(Guid userId, CancellationToken ct = default)
    {
        var name = await PersonNameAsync(userId, ct);
        return new PersonCrafts(userId, name, (await CraftsOfAsync([userId], ct)).GetValueOrDefault(userId) ?? []);
    }

    public async Task<PersonCrafts> SetPrimaryCraftAsync(Guid userId, SetPrimaryCraft request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = await PersonNameAsync(userId, ct);
        var rows = await db.Set<Qualification>().Where(q => q.UserId == userId).ToListAsync(ct);
        Qualification? chosen = null;
        if (request.PrimaryQualificationId is { } qid)
        {
            chosen = rows.FirstOrDefault(q => q.Id == qid) ?? throw new ValidationException("primaryQualificationId", "Choose one of this person's qualifications.");
            // Run 14 R6 (R6-1): only a held qualification (not revoked, not suspended: the shared QualificationHolding rule) can be the primary craft
            if (!QualificationHolding.NotWithdrawn.Contains(chosen.Status)) throw new ValidationException("primaryQualificationId", "A revoked or suspended qualification cannot be the primary craft.");
        }

        var old = rows.FirstOrDefault(q => q.IsPrimary);
        if (old?.Id == chosen?.Id) return await PersonCraftsAsync(userId, ct); // nothing changes: no write, no audit
        if (old is not null)
        {
            old.IsPrimary = false; // ux_qualification_primary is not deferrable: clear the old flag first
            await db.SaveChangesAsync(ct);
        }

        if (chosen is not null)
        {
            chosen.IsPrimary = true;
            await db.SaveChangesAsync(ct);
        }

        await audit.WriteAsync(new AuditEntry(SchedulingEvents.AvailabilityEdited, PlanningEntityTypes.Availability, chosen?.Id ?? old!.Id,
            new { user_id = userId, primary_qualification_id = old?.Id }, new { user_id = userId, primary_qualification_id = chosen?.Id, field = "primary_craft" }, null), ct);
        log.LogInformation("Primary craft of user {UserId} set to qualification {QualificationId}", userId, chosen?.Id);
        return new PersonCrafts(userId, name, (await CraftsOfAsync([userId], ct)).GetValueOrDefault(userId) ?? []);
    }

    public async Task<CraftsView> CraftsAsync(Guid? siteId, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var site = siteId ?? await FirstVisibleSiteAsync(ct);
        await VisibleSiteAsync(site, ct);
        var zone = await PmShared.ZoneAsync(db, site, ct);
        var first = from ?? SiteDateMath.Today(clock, zone);
        var last = to ?? first.AddDays(7 * 4 - 1); // the screen's four-week line (spec 9), not rule data
        if (last < first) throw new ValidationException("to", "The end date cannot be before the start date.");
        if (last.DayNumber - first.DayNumber > 366) throw new ValidationException("to", "Choose at most a year.");

        // people: those who work at the site (work_orders.execute there), like the board's people rows
        var users = await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active" && u.Id != SystemActor.Id).Select(u => new { u.Id, u.FullName }).ToListAsync(ct);
        var people = new List<(Guid Id, string Name)>();
        foreach (var u in users)
        {
            if ((await access.ForUserAsync(u.Id, null, ct)).HasForSite(Areas.WorkOrders, Actions.Execute, site)) people.Add((u.Id, u.FullName));
        }

        people = [.. people.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id)];
        var crafts = await CraftsOfAsync([.. people.Select(p => p.Id)], ct);
        var primary = await PrimaryCraftsAsync([.. people.Select(p => p.Id)], ct);
        var model = await CapacityModel.LoadAsync(db, site, [.. people.Select(p => p.Id)], first.AddDays(-1), last.AddDays(1), ct);
        var fromInstant = SiteDateMath.StartOfLocalDay(first, zone);
        var toInstant = SiteDateMath.StartOfLocalDay(last.AddDays(1), zone);
        var ids = people.Select(p => p.Id).ToList();
        var load = await (from wo in db.Set<WorkOrder>().AsNoTracking()
                          join a in db.Set<WorkOrderAssignment>().AsNoTracking() on wo.Id equals a.WorkOrderId
                          where wo.SiteId == site && wo.ScheduledStart >= fromInstant && wo.ScheduledStart < toInstant && a.AssigneeUserId != null && ids.Contains(a.AssigneeUserId.Value)
                                && a.State == WorkOrderAssignmentStates.Active && wo.Status != WorkOrderStatuses.Cancelled && wo.Status != WorkOrderStatuses.Declined
                          select new { User = a.AssigneeUserId!.Value, wo.Id, wo.EstimatedHours }).Distinct().ToListAsync(ct);
        var lines = new List<CraftCapacityLine>();
        foreach (var g in people.GroupBy(p => primary.TryGetValue(p.Id, out var c) ? c : (null, NoPrimaryCraft)).OrderBy(g => g.Key.Name == NoPrimaryCraft)
                     .ThenBy(g => g.Key.Name, StringComparer.OrdinalIgnoreCase))
        {
            decimal available = 0;
            foreach (var p in g)
            {
                for (var d = first; d <= last; d = d.AddDays(1)) available += model.Day(p.Id, d).Available;
            }

            var members = g.Select(p => p.Id).ToHashSet();
            var scheduled = load.Where(x => members.Contains(x.User)).Sum(x => x.EstimatedHours ?? 0);
            lines.Add(new CraftCapacityLine(g.Key.Name, g.Key.Type, g.Count(), available, available, scheduled));
        }

        return new CraftsView(site, zone, first, last,
            [.. people.Select(p => new CraftPerson(p.Id, p.Name, p.Name, crafts.GetValueOrDefault(p.Id) ?? []))], lines);
    }

    // ================================================================================================ helpers

    /// <summary>The person's crafts (every qualification, the retired types included), primary first then by name.</summary>
    private async Task<Dictionary<Guid, IReadOnlyList<PersonCraft>>> CraftsOfAsync(IReadOnlyList<Guid> users, CancellationToken ct)
    {
        var rows = await (from q in db.Set<Qualification>().AsNoTracking()
                          join t in db.Set<QualificationType>().AsNoTracking() on q.QualificationTypeId equals t.Id
                          where users.Contains(q.UserId)
                          select new { q.UserId, q.Id, q.QualificationTypeId, t.Name, q.IsPrimary, TypeStatus = t.Status, q.Status, q.ExpiresOn }).ToListAsync(ct);
        return rows.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => (IReadOnlyList<PersonCraft>)
        [
            .. g.OrderByDescending(r => r.IsPrimary).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .Select(r => new PersonCraft(r.Id, r.QualificationTypeId, r.Name, r.Name, r.IsPrimary, r.IsPrimary, r.TypeStatus != ActiveType, r.Status, r.ExpiresOn)),
        ]);
    }

    /// <summary>
    /// The craft each person counts under once (K126): the primary qualification's type (not revoked); with no primary, the only craft of a
    /// person who has exactly one; nobody else is in the map (they count under <see cref="NoPrimaryCraft"/>).
    /// </summary>
    private async Task<Dictionary<Guid, (Guid? Type, string Name)>> PrimaryCraftsAsync(IReadOnlyList<Guid> users, CancellationToken ct)
    {
        var rows = await (from q in db.Set<Qualification>().AsNoTracking()
                          join t in db.Set<QualificationType>().AsNoTracking() on q.QualificationTypeId equals t.Id
                          where users.Contains(q.UserId) && QualificationHolding.NotWithdrawn.Contains(q.Status) /* Run 14 R6 (R6-1): the shared holding rule; a suspended craft does not count */
                          select new { q.UserId, q.QualificationTypeId, t.Name, q.IsPrimary }).ToListAsync(ct);
        var result = new Dictionary<Guid, (Guid?, string)>();
        foreach (var g in rows.GroupBy(r => r.UserId))
        {
            var p = g.FirstOrDefault(r => r.IsPrimary) ?? (g.Select(r => r.QualificationTypeId).Distinct().Count() == 1 ? g.First() : null);
            if (p is not null) result[g.Key] = (p.QualificationTypeId, p.Name);
        }

        return result;
    }

    /// <summary>
    /// The person's name; 404 for an unknown person and (Gate 4 G4-C6) for one who holds no grant at any of the caller's
    /// scheduling.availability sites (an all-sites grant of the person counts everywhere; an all-sites caller sees everyone).
    /// </summary>
    private async Task<string> PersonNameAsync(Guid userId, CancellationToken ct)
    {
        var name = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == userId && u.Id != SystemActor.Id).Select(u => u.FullName).SingleOrDefaultAsync(ct)
                   ?? throw new NotFoundException(PersonEntity);
        var mine = await SitesAsync(Actions.Availability, ct);
        if (mine is null || mine.AllSites) return name;
        var theirs = await access.ForUserAsync(userId, null, ct);
        if (!theirs.Grants.Values.Any(g => g.AllSites || g.SiteIds.Overlaps(mine.SiteIds))) throw new NotFoundException(PersonEntity);
        return name;
    }

    /// <summary>The caller's first scheduling.view site by name (a screen that did not name its site).</summary>
    private async Task<Guid> FirstVisibleSiteAsync(CancellationToken ct)
    {
        var sites = await SitesAsync(Actions.View, ct);
        var all = await (from s in db.Set<Site>().AsNoTracking()
                         join n in db.Set<LocationNode>().AsNoTracking() on s.Id equals n.Id
                         orderby n.Name
                         select s.Id).ToListAsync(ct);
        foreach (var id in all)
        {
            if (InScope(sites, id)) return id;
        }

        throw new NotFoundException("Site");
    }
}
