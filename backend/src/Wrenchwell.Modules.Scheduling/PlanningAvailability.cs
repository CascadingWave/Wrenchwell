using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using PV = Wrenchwell.Data.Entities.Run4PlanningValues;

namespace Wrenchwell.Modules.Scheduling;

public sealed partial class PlanningService
{
    private const string AvailabilityEntity = "Availability entry";
    private const int AvailabilityReasonMax = 500; // person_availability.reason_text / removed_reason CHECK (M053)
    private const int LeaveTypeMax = 60;
    private const int PeriodsPerDayMax = 6;

    private static readonly string[] LocalFormats = ["yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd"];

    // ================================================================================================ availability (K104, spec 4.3, 6.2 AV1-AV3)

    public async Task<IReadOnlyList<AvailabilityEntry>> AvailabilityAsync(Guid? userId, DateOnly? from, DateOnly? to, bool includeRemoved, CancellationToken ct = default)
    {
        var sites = await SitesAsync(Actions.Availability, ct);
        var q = db.Set<PersonAvailability>().AsNoTracking();
        if (userId is { } u) q = q.Where(a => a.UserId == u);
        if (!includeRemoved) q = q.Where(a => a.State == PV.AvailabilityActive);
        if (from is { } f)
        {
            var fl = f.ToDateTime(TimeOnly.MinValue);
            q = q.Where(a => (a.Kind == PV.AvailabilityWorkingHours && (a.EffectiveTo == null || a.EffectiveTo >= f)) || (a.Kind == PV.AvailabilityLeave && a.EndsLocal >= fl));
        }

        if (to is { } t)
        {
            var tl = t.AddDays(1).ToDateTime(TimeOnly.MinValue);
            q = q.Where(a => (a.Kind == PV.AvailabilityWorkingHours && a.EffectiveFrom <= t) || (a.Kind == PV.AvailabilityLeave && a.StartsLocal < tl));
        }

        var rows = (await q.OrderBy(a => a.UserId).ThenBy(a => a.Kind).ThenBy(a => a.EffectiveFrom).ThenBy(a => a.StartsLocal).ThenBy(a => a.Id).ToListAsync(ct))
            .Where(a => a.SiteId is null || InScope(sites, a.SiteId.Value)).ToList();
        var names = await NamesAsync(rows.Select(a => a.UserId), ct);
        // Gate 4 G4-C3 (R-P5): the private reason of an every-site entry is answered only to an all-sites availability holder
        var allSites = await AllSitesAvailabilityAsync(sites, ct);
        return [.. rows.Select(a => Entry(a, names.GetValueOrDefault(a.UserId), privateHidden: a.SiteId is null && !allSites))];
    }

    public async Task<AvailabilityEntry> AddAvailabilityAsync(SaveAvailability request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SiteId is { } site) await AvailabilitySiteAsync(site, ct);
        else await EnsureEverySiteAvailabilityAsync(ct); // Gate 4 G4-C3: an every-site entry is an all-sites change
        var v = await ValidateAvailabilityAsync(request, null, ct);
        var a = new PersonAvailability
        {
            Id = Ids.New(), UserId = v.UserId, Kind = v.Kind, SiteId = request.SiteId, EffectiveFrom = v.EffectiveFrom, EffectiveTo = v.EffectiveTo, WeeklyPattern = v.Pattern,
            LeaveType = v.LeaveType, StartsLocal = v.StartsLocal, EndsLocal = v.EndsLocal, ReasonText = v.Reason, State = PV.AvailabilityActive,
        };
        db.Add(a);
        await SaveAvailabilityAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.AvailabilityCreated, PlanningEntityTypes.Availability, a.Id, null, AvailabilityPayload(a), null, a.SiteId), ct);
        await LeaveOverlapNoticeAsync(a, ct);
        log.LogInformation("Availability entry {EntryId} ({Kind}) added for user {UserId}", a.Id, a.Kind, a.UserId);
        return Entry(a, (await NamesAsync([a.UserId], ct)).GetValueOrDefault(a.UserId));
    }

    public async Task<AvailabilityEntry> EditAvailabilityAsync(Guid id, SaveAvailability request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var a = await VisibleEntryAsync(id, ct);
        if (a.SiteId is null || request.SiteId is null) await EnsureEverySiteAvailabilityAsync(ct); // Gate 4 G4-C3: from or to every site
        if (request.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != a.RowVersion) throw new ConcurrencyException(Entry(a, null));
        if (a.State != PV.AvailabilityActive) throw new CodedException(409, PlanningCodes.AvailabilityRemoved, "This entry was removed and cannot change. Add a new entry.");
        if (request.SiteId is { } site && site != a.SiteId) await AvailabilitySiteAsync(site, ct);
        var v = await ValidateAvailabilityAsync(request with { UserId = request.UserId ?? a.UserId, Kind = request.Kind ?? a.Kind }, a, ct);
        if (v.UserId != a.UserId) throw new ValidationException("userId", "An entry stays with its person. Remove it and add a new one.");
        if (v.Kind != a.Kind) throw new ValidationException("kind", "An entry keeps its kind. Remove it and add a new one.");
        var old = AvailabilityPayload(a);
        a.SiteId = request.SiteId;
        a.EffectiveFrom = v.EffectiveFrom;
        a.EffectiveTo = v.EffectiveTo;
        a.WeeklyPattern = v.Pattern;
        a.LeaveType = v.LeaveType;
        a.StartsLocal = v.StartsLocal;
        a.EndsLocal = v.EndsLocal;
        a.ReasonText = v.Reason;
        await SaveAvailabilityAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.AvailabilityEdited, PlanningEntityTypes.Availability, a.Id, old, AvailabilityPayload(a), null, a.SiteId), ct);
        await LeaveOverlapNoticeAsync(a, ct);
        log.LogInformation("Availability entry {EntryId} edited", a.Id);
        return Entry(a, (await NamesAsync([a.UserId], ct)).GetValueOrDefault(a.UserId));
    }

    public async Task<AvailabilityEntry> RemoveAvailabilityAsync(Guid id, RemoveAvailability request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var a = await VisibleEntryAsync(id, ct);
        if (a.SiteId is null) await EnsureEverySiteAvailabilityAsync(ct); // Gate 4 G4-C3
        var reason = Clean(request.Reason) ?? throw new ValidationException("reason", "Say why the entry is removed.");
        if (reason.Length > AvailabilityReasonMax) throw new ValidationException("reason", $"Keep the reason to {AvailabilityReasonMax} characters.");
        if (a.State != PV.AvailabilityActive) throw new CodedException(409, PlanningCodes.AvailabilityRemoved, "This entry was already removed.");
        a.State = PV.AvailabilityRemoved;
        a.RemovedAt = clock.UtcNow;
        a.RemovedByUserId = Me;
        a.RemovedReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.AvailabilityRemoved, PlanningEntityTypes.Availability, a.Id, new { state = PV.AvailabilityActive },
            new { user_id = a.UserId, kind = a.Kind, site_id = a.SiteId, state = a.State }, reason, a.SiteId), ct);
        log.LogInformation("Availability entry {EntryId} removed", a.Id);
        return Entry(a, (await NamesAsync([a.UserId], ct)).GetValueOrDefault(a.UserId));
    }

    private sealed record CheckedAvailability(Guid UserId, string Kind, DateOnly? EffectiveFrom, DateOnly? EffectiveTo, string? Pattern, string? LeaveType, DateTime? StartsLocal,
        DateTime? EndsLocal, string? Reason);

    private async Task<CheckedAvailability> ValidateAvailabilityAsync(SaveAvailability r, PersonAvailability? existing, CancellationToken ct)
    {
        var e = new Dictionary<string, string[]>();
        if (r.UserId is not { } user || !await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == user && u.Id != SystemActor.Id && u.Status == "active", ct))
        {
            e["userId"] = ["Choose an active person of this organization."];
        }

        var kind = Clean(r.Kind)?.ToLowerInvariant();
        if (kind is not (PV.AvailabilityWorkingHours or PV.AvailabilityLeave)) e["kind"] = ["Choose working hours or leave."];
        var reason = Clean(r.ReasonText);
        if (reason is { Length: > AvailabilityReasonMax }) e["reasonText"] = [$"Keep the reason to {AvailabilityReasonMax} characters."];
        string? pattern = null, leaveType = null;
        DateTime? starts = null, ends = null;
        if (kind == PV.AvailabilityWorkingHours)
        {
            if (r.EffectiveFrom is null) e["effectiveFrom"] = ["Choose the date the working hours start."];
            else if (r.EffectiveTo is { } to && to < r.EffectiveFrom) e["effectiveTo"] = ["The end date cannot be before the start date."];
            pattern = PatternOf(r.WeeklyPattern, e);
        }
        else if (kind == PV.AvailabilityLeave)
        {
            leaveType = Clean(r.LeaveType);
            if (leaveType is null || leaveType.Length > LeaveTypeMax || !await LeaveTypeExistsAsync(leaveType, ct)) e["leaveType"] = ["Choose a leave type from the list."];
            starts = LocalTime(r.StartsLocal, "startsLocal", e);
            ends = LocalTime(r.EndsLocal, "endsLocal", e);
            if (starts is { } s && ends is { } en && en < s) e["endsLocal"] = ["The leave cannot end before it starts."];
        }

        if (e.Count > 0) throw new ValidationException(e);

        // AV1: active working hours of one person never overlap for one site key (the database refuses it too, 23P01)
        if (kind == PV.AvailabilityWorkingHours)
        {
            var f = r.EffectiveFrom!.Value;
            var t = r.EffectiveTo;
            var clash = await db.Set<PersonAvailability>().AsNoTracking()
                .Where(a => a.UserId == r.UserId && a.Kind == PV.AvailabilityWorkingHours && a.State == PV.AvailabilityActive && a.SiteId == r.SiteId
                            && (existing == null || a.Id != existing.Id) && (a.EffectiveTo == null || a.EffectiveTo >= f) && (t == null || a.EffectiveFrom <= t))
                .OrderBy(a => a.EffectiveFrom).Select(a => a.EffectiveFrom).FirstOrDefaultAsync(ct);
            if (clash is { } c)
            {
                throw new CodedException(422, PlanningCodes.AvailabilityOverlap, $"Working hours overlap an existing template from {Day(c)}.",
                    new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["effectiveFrom"] = [$"Working hours overlap an existing template from {Day(c)}."] } });
            }
        }

        return new CheckedAvailability(r.UserId!.Value, kind!, kind == PV.AvailabilityWorkingHours ? r.EffectiveFrom : null, kind == PV.AvailabilityWorkingHours ? r.EffectiveTo : null,
            pattern, leaveType, starts, ends, reason);
    }

    /// <summary>The weekly pattern: an object keyed by lower-case weekday, each a list of { start, end } HH:mm periods (end before start = a night shift).</summary>
    private static string? PatternOf(JsonObject? pattern, Dictionary<string, string[]> e)
    {
        if (pattern is null)
        {
            e["weeklyPattern"] = ["Give the working hours of the week."];
            return null;
        }

        var clean = new JsonObject();
        foreach (var (key, value) in pattern)
        {
            var day = key.Trim().ToLowerInvariant();
            if (!Enum.TryParse<DayOfWeek>(day, ignoreCase: true, out _) || int.TryParse(day, out _))
            {
                e["weeklyPattern"] = [$"'{key}' is not a weekday."];
                return null;
            }

            if (value is null) continue;
            if (value is not JsonArray periods || periods.Count > PeriodsPerDayMax)
            {
                e[$"weeklyPattern.{day}"] = [$"Give at most {PeriodsPerDayMax} periods of start and end times."];
                return null;
            }

            var list = new JsonArray();
            foreach (var p in periods)
            {
                if (p is not JsonObject o || !TimeOnly.TryParseExact((string?)o["start"], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var s)
                    || !TimeOnly.TryParseExact((string?)o["end"], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var en) || s == en)
                {
                    e[$"weeklyPattern.{day}"] = ["Each period has a start and an end (HH:mm), not the same time."];
                    return null;
                }

                list.Add(new JsonObject { ["start"] = s.ToString("HH:mm", CultureInfo.InvariantCulture), ["end"] = en.ToString("HH:mm", CultureInfo.InvariantCulture) });
            }

            clean[day] = list;
        }

        return clean.ToJsonString();
    }

    private static DateTime? LocalTime(string? text, string field, Dictionary<string, string[]> e)
    {
        var t = Clean(text);
        if (t is not null && DateTime.TryParseExact(t, LocalFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return DateTime.SpecifyKind(d, DateTimeKind.Unspecified);
        e[field] = ["Give the local date and time (yyyy-MM-ddTHH:mm)."];
        return null;
    }

    private async Task<bool> LeaveTypeExistsAsync(string code, CancellationToken ct)
    {
        var list = PV.LeaveTypeList.ToLowerInvariant();
        return await (from v in db.Set<ConfigListValue>().AsNoTracking()
                      join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                      where l.NameNormalized == list && v.Code == code && v.Active
                      select v.Id).AnyAsync(ct);
    }

    private async Task SaveAvailabilityAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23P01" })
        {
            throw new CodedException(422, PlanningCodes.AvailabilityOverlap, "Working hours overlap an existing template for this person and site.");
        }
    }

    private async Task<PersonAvailability> VisibleEntryAsync(Guid id, CancellationToken ct)
    {
        var a = await db.Set<PersonAvailability>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(AvailabilityEntity);
        if (a.SiteId is { } site && !InScope(await SitesAsync(Actions.Availability, ct), site)) throw new NotFoundException(AvailabilityEntity);
        return a;
    }

    /// <summary>
    /// Gate 4 G4-C3: scheduling.availability on every site (an all-sites grant, or a site list covering every site of the
    /// organization); a non-evaluated actor (system) passes.
    /// </summary>
    private async Task<bool> AllSitesAvailabilityAsync(SiteSet? sites, CancellationToken ct)
    {
        if (sites is null || sites.AllSites) return true;
        if (sites.SiteIds.Count == 0) return false;
        var orgSites = await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        return orgSites.All(sites.SiteIds.Contains);
    }

    private async Task EnsureEverySiteAvailabilityAsync(CancellationToken ct)
    {
        if (!await AllSitesAvailabilityAsync(await SitesAsync(Actions.Availability, ct), ct))
        {
            throw new ForbiddenException("An entry for every site needs availability rights on all sites. Choose one of your sites.");
        }
    }

    private async Task AvailabilitySiteAsync(Guid site, CancellationToken ct)
    {
        if (!await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == site, ct)) throw new NotFoundException("Site");
        if (!InScope(await SitesAsync(Actions.Availability, ct), site)) throw new NotFoundException("Site");
    }

    /// <summary>The audit payload of an entry: person, kind, site and dates; never the private leave reason (spec 10, R-P5).</summary>
    private static object AvailabilityPayload(PersonAvailability a) => new
    {
        user_id = a.UserId, kind = a.Kind, site_id = a.SiteId, effective_from = a.EffectiveFrom, effective_to = a.EffectiveTo, leave_type = a.LeaveType,
        starts_local = a.StartsLocal, ends_local = a.EndsLocal, state = a.State,
    };

    private static AvailabilityEntry Entry(PersonAvailability a, string? name, bool privateHidden = false) =>
        new(a.Id, a.UserId, name, a.Kind, a.SiteId, a.EffectiveFrom, a.EffectiveTo, a.WeeklyPattern is null ? null : JsonNode.Parse(a.WeeklyPattern) as JsonObject, a.LeaveType,
            a.StartsLocal, a.EndsLocal, privateHidden ? null : a.ReasonText, a.State, privateHidden ? null : a.RemovedReason, a.RemovedAt, a.RowVersion, a.CreatedAt);

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Set<AppUser>().AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    /// <summary>
    /// AV1 / AV2 (spec 7.6, K104): leave entered over booked jobs moves nothing; the board flags those cards and the planners (holders of
    /// scheduling.move at the orders' sites) get ONE schedule_leave_overlap notice per entry version.
    /// </summary>
    private async Task LeaveOverlapNoticeAsync(PersonAvailability a, CancellationToken ct)
    {
        if (a.Kind != PV.AvailabilityLeave || a.State != PV.AvailabilityActive || a.StartsLocal is not { } ls || a.EndsLocal is not { } le) return;
        var candidates = await (from wo in db.Set<WorkOrder>().AsNoTracking()
                                join asg in db.Set<WorkOrderAssignment>().AsNoTracking() on wo.Id equals asg.WorkOrderId
                                where asg.AssigneeUserId == a.UserId && asg.State == WorkOrderAssignmentStates.Active && wo.ScheduledStart != null
                                      && (a.SiteId == null || wo.SiteId == a.SiteId) && wo.Status != WorkOrderStatuses.Cancelled && wo.Status != WorkOrderStatuses.Declined
                                      && wo.Status != WorkOrderStatuses.Completed && wo.Status != WorkOrderStatuses.Closed
                                select new { wo.Id, wo.SiteId, wo.ScheduledStart, wo.ScheduledEnd }).Distinct().ToListAsync(ct);
        var zones = new Dictionary<Guid, string>();
        var hits = new List<(Guid Order, Guid Site)>();
        foreach (var c in candidates)
        {
            if (!zones.TryGetValue(c.SiteId, out var zone)) zones[c.SiteId] = zone = await PmShared.ZoneAsync(db, c.SiteId, ct);
            var s = Local(c.ScheduledStart!.Value, zone);
            var e = c.ScheduledEnd is { } se ? Local(se, zone) : s;
            if (s < le && (e > ls || (e == s && s >= ls))) hits.Add((c.Id, c.SiteId));
        }

        if (hits.Count == 0) return;
        var recipients = new HashSet<Guid>();
        foreach (var site in hits.Select(h => h.Site).Distinct())
        {
            foreach (var u in await ScheduleHoldersAsync(Actions.Move, site, ct)) recipients.Add(u);
        }

        if (recipients.Count == 0) return;
        var name = (await NamesAsync([a.UserId], ct)).GetValueOrDefault(a.UserId) ?? "A person";
        var data = new Dictionary<string, string>
        {
            ["person"] = name, ["count"] = hits.Count.ToString(CultureInfo.InvariantCulture), ["from"] = ls.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            ["to"] = le.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        };
        await notifier.NotifyAsync(new NotifyRequest(PlanningNotices.LeaveOverlap, [.. recipients], data, PlanningEntityTypes.Availability, a.Id,
            $"{PlanningNotices.LeaveOverlap}:{a.Id:N}:{a.RowVersion}"), ct);
        log.LogInformation("Leave entry {EntryId} overlaps {Count} booked order(s): {Recipients} planner notice(s)", a.Id, hits.Count, recipients.Count);
    }

    /// <summary>Active people holding scheduling.view and the verb at the site (the planners or supervisors told about a schedule fact).</summary>
    private async Task<List<Guid>> ScheduleHoldersAsync(string action, Guid site, CancellationToken ct)
    {
        var result = new List<Guid>();
        var users = await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active" && u.Id != SystemActor.Id).OrderBy(u => u.Id).Select(u => u.Id).ToListAsync(ct);
        foreach (var u in users)
        {
            var a = await access.ForUserAsync(u, null, ct);
            if (a.HasForSite(Areas.Scheduling, action, site) && a.HasForSite(Areas.Scheduling, Actions.View, site)) result.Add(u);
        }

        return result;
    }
}
