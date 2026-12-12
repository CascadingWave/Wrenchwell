using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Tenancy;

/// <summary>
/// Run 4 R1b: a site's time zone and its history (PLN-09; Clocks spec 7.3; Planning 4.4) and its calendar exclusions (PLN-08;
/// Clocks 7.5; Planning 4.5). Area scheduling at the site: view to read, administer to change (Administrator only by baseline, Q1,
/// RS). A site outside the caller's scheduling.view sites, or of another organization, answers 404 with no hint. A zone change
/// affects only the future: stored local dates and instants are never rewritten (D4). Every change is audited in the request's
/// transaction (SiteCalendarEvents).
/// </summary>
public sealed class SiteScheduleService(AppDbContext db, IAuditWriter audit, IActorContext actor, IAccessEvaluator access, IClock clock) : ISiteSchedule
{
    private const string SiteEntity = "Site";
    private const string ExclusionEntity = "Calendar exclusion";
    private const int ReasonMax = 500;
    private const int NameMax = 120;
    private const int RangeMaxDays = 366;
    private static readonly string[] OpenDeadline = ["running", "extended", "breached"];

    /// <summary>
    /// Review fix round 1 F4: the tolerated difference between a client's effectiveFrom and the server clock. The value is never used (the change is
    /// effective at the server clock); outside this tolerance it is refused so the caller learns that. A technical clock tolerance (no rule data for
    /// client clock skew exists; brief default 5 minutes), not a regulatory number.
    /// </summary>
    private static readonly TimeSpan EffectiveFromSkew = TimeSpan.FromMinutes(5);

    // ------------------------------------------------------------------------------------------------ time zone (PLN-09)

    public async Task<SiteTimeZoneView> TimeZoneAsync(Guid siteId, CancellationToken ct = default) => await ZoneViewAsync(await VisibleAsync(siteId, ct), ct);

    public async Task<SiteTimeZonePreview> PreviewTimeZoneAsync(Guid siteId, string? timeZone, CancellationToken ct = default)
    {
        var site = await VisibleAsync(siteId, ct);
        await EnsureAdministerAsync(site.Id, "You cannot change the time zone of this site.", ct);
        var valid = SiteDateMath.IsKnownZone(timeZone) && await TimeZones.IsValidAsync(db, timeZone!.Trim(), ct);
        var open = await OpenDeadlineClocksAsync(site.Id, ct);
        return new SiteTimeZonePreview(valid, open,
            "Stored due dates and the start dates of open clocks stay as they are; only future dates use the new zone.");
    }

    public async Task<SiteTimeZoneView> ChangeTimeZoneAsync(Guid siteId, ChangeSiteTimeZone request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var site = await VisibleAsync(siteId, ct, track: true);
        await EnsureAdministerAsync(site.Id, "You cannot change the time zone of this site.", ct);
        if (request.EditKind is not null) return await ChangeDatedAsync(site, request, ct); // Run 9 R2 (PEN-17-AC4, AM-16, K574)
        var errors = new Dictionary<string, string[]>();
        var zone = request.TimeZone?.Trim();
        if (string.IsNullOrEmpty(zone)) errors["timeZone"] = ["Choose the site time zone."];
        else if (!SiteDateMath.IsKnownZone(zone) || !await TimeZones.IsValidAsync(db, zone, ct)) errors["timeZone"] = ["Choose a time zone from the list (for example America/Chicago)."];
        else if (zone == site.TimeZone) errors["timeZone"] = ["The site already uses this time zone."];
        var reason = Clean(request.Reason);
        if (reason is null) errors["reason"] = ["Say why the time zone changes."];
        else if (reason.Length > ReasonMax) errors["reason"] = [$"Keep the reason to {ReasonMax} characters."];
        if (request.EffectiveDate is { } day && day != SiteDateMath.Today(clock, site.TimeZone))
        {
            // fork K30: the change takes effect today; a scheduled future switch is not built in this run (listed for Scott)
            errors["effectiveDate"] = [day < SiteDateMath.Today(clock, site.TimeZone)
                ? "The effective date cannot be in the past."
                : "The change takes effect today. A later switch date is not available yet: change the zone on that day."];
        }

        var now = clock.UtcNow;
        if (request.EffectiveFrom is { } sent && (sent < now - EffectiveFromSkew || sent > now + EffectiveFromSkew))
        {
            // review fix round 1 F4 (RULING): the change is effective at the server clock now, never back-dated or post-dated by the client
            errors["effectiveFrom"] = ["The change takes effect now. Leave the effective time empty; a past or later time is not used."];
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        if (request.RowVersion != site.RowVersion) throw new ConcurrencyException(await ZoneViewAsync(site, ct));

        var old = site.TimeZone;
        var effective = now; // F4: the client's effectiveFrom is never stored
        site.TimeZone = zone!;
        await db.SaveChangesAsync(ct);
        var open = await OpenDeadlineClocksAsync(site.Id, ct);
        var row = await RecordZoneAsync(db, site.Id, zone!, old, effective, reason!, actor.ActorId, open, ct);
        await audit.WriteAsync(new AuditEntry(SiteCalendarEvents.TimeZoneChanged, SiteCalendarEntityTypes.Site, site.Id,
            new { time_zone = old }, new { time_zone = zone, previous_time_zone = old, effective_from = effective, history_id = row.Id, open_deadline_clocks_keep_their_dates = open },
            reason, SiteId: site.Id), ct);
        return await ZoneViewAsync(site, ct);
    }

    // ------------------------------------------------------------------------------------------------ Run 9 R2: effective-dated zone edits (PEN-17)

    private const string EditChanged = "changed";
    private const string EditCorrection = "correction";
    private const int CorrectionReasonMin = 10;

    /// <summary>
    /// PEN-17-AC4 / AM-16-AC1 (K574): a changed zone from a site-local date (today or later; effective at that date's local midnight in the zone in
    /// force before it; the site's current zone moves only when the date is today), or a correction of a change entered by mistake (same
    /// effective instant, a reason of 10 or more characters; the recompute of what used the wrong zone is queued, K518). Stored dates are never
    /// rewritten (D4). The changed row is audited scheduling.sitetimezone.changed, the correction scheduling.sitetimezone.corrected (K515).
    /// </summary>
    private async Task<SiteTimeZoneView> ChangeDatedAsync(Site site, ChangeSiteTimeZone request, CancellationToken ct)
    {
        var kind = request.EditKind!.Trim();
        var errors = new Dictionary<string, string[]>();
        if (kind is not (EditChanged or EditCorrection)) errors["editKind"] = ["Choose changed (a new zone from a date) or correction (the zone was entered by mistake)."];
        var zone = request.TimeZone?.Trim();
        if (string.IsNullOrEmpty(zone)) errors["timeZone"] = ["Choose the site time zone."];
        else if (!SiteDateMath.IsKnownZone(zone) || !await TimeZones.IsValidAsync(db, zone, ct)) errors["timeZone"] = ["Choose a time zone from the list (for example America/Chicago)."];
        var reason = Clean(request.Reason);
        if (reason is null) errors["reason"] = ["Say why the time zone changes."];
        else if (reason.Length > ReasonMax) errors["reason"] = [$"Keep the reason to {ReasonMax} characters."];
        else if (kind == EditCorrection && reason.Length < CorrectionReasonMin) errors["reason"] = [$"Say why the zone was wrong, in at least {CorrectionReasonMin} characters."];
        if (request.EffectiveDate is null && (kind != EditCorrection || request.EffectiveFrom is null)) errors["effectiveDate"] = ["Give the date the zone applies from."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (request.RowVersion != site.RowVersion) throw new ConcurrencyException(await ZoneViewAsync(site, ct));
        var history = await db.Set<SiteTimeZoneHistory>().AsNoTracking().Where(h => h.SiteId == site.Id).ToListAsync(ct);
        var now = clock.UtcNow;
        var today = SiteDateMath.Today(clock, site.TimeZone);
        var open = await OpenDeadlineClocksAsync(site.Id, ct);
        if (kind == EditChanged)
        {
            var day = request.EffectiveDate!.Value;
            if (day < today) throw new ValidationException("effectiveDate", "The effective date cannot be in the past.");
            var before = ZoneAt(history, SiteDateMath.StartOfLocalDay(day, site.TimeZone).AddTicks(-1)) ?? site.TimeZone;
            var effective = SiteDateMath.StartOfLocalDay(day, before);
            if (zone == before) throw new ValidationException("timeZone", "The site already uses this time zone on that date.");
            var row = new SiteTimeZoneHistory
            {
                Id = Ids.New(), SiteId = site.Id, TzId = zone!, PreviousTzId = before, EffectiveFrom = effective, Reason = reason!, ChangedBy = actor.ActorId, OpenClockCount = open,
                EditKind = EditChanged,
            };
            db.Add(row);
            if (day == today) site.TimeZone = zone!; // in force now; a later date keeps the current zone until then
            await SaveZoneAsync(ct);
            await audit.WriteAsync(new AuditEntry(SiteCalendarEvents.TimeZoneChanged, SiteCalendarEntityTypes.Site, site.Id,
                new { time_zone = before },
                new { time_zone = zone, previous_time_zone = before, effective_date = day, effective_from = effective, edit_kind = EditChanged, history_id = row.Id, open_deadline_clocks_keep_their_dates = open },
                reason, SiteId: site.Id), ct);
        }
        else
        {
            // the change the correction replaces: by its instant (the history row's effectiveFrom) or by its site-local date
            var candidates = history.Where(h => h.EditKind == EditChanged && h.PreviousTzId != null).ToList();
            var target = request.EffectiveFrom is { } at
                ? candidates.FirstOrDefault(h => h.EffectiveFrom == at)
                : candidates.FirstOrDefault(h => SiteDateMath.ToSiteLocalDate(h.EffectiveFrom, h.PreviousTzId!) == request.EffectiveDate);
            if (target is null) throw new ValidationException("effectiveDate", "No time zone change starts then; record a changed zone instead.");
            var current = history.Where(h => h.EffectiveFrom == target.EffectiveFrom).OrderByDescending(h => h.EditKind == EditCorrection).ThenByDescending(h => h.CreatedAt)
                .ThenByDescending(h => h.Id).First();
            if (current.TzId == zone) throw new ValidationException("timeZone", "The change already has this time zone.");
            var row = new SiteTimeZoneHistory
            {
                Id = Ids.New(), SiteId = site.Id, TzId = zone!, PreviousTzId = current.TzId, EffectiveFrom = target.EffectiveFrom, Reason = reason!, ChangedBy = actor.ActorId,
                OpenClockCount = open, EditKind = EditCorrection,
            };
            db.Add(row);
            // the corrected change is the one in force now: the site's current zone is corrected too
            if (ZoneAt(history, now) == current.TzId && !history.Any(h => h.EffectiveFrom > target.EffectiveFrom && h.EffectiveFrom <= now)) site.TimeZone = zone!;
            await SaveZoneAsync(ct);
            await audit.WriteAsync(new AuditEntry(SiteCalendarEvents.TimeZoneCorrected, SiteCalendarEntityTypes.Site, site.Id,
                new { time_zone = current.TzId, history_id = current.Id },
                new { time_zone = zone, effective_from = target.EffectiveFrom, edit_kind = EditCorrection, history_id = row.Id, corrects_history_id = current.Id, open_deadline_clocks = open },
                reason, SiteId: site.Id), ct);
            db.Add(new BackgroundJobRecord
            {
                Id = Ids.New(), JobKind = Run9RecordValues.AttributeRecomputeJobKind, Status = "queued", QueuedAt = now, RelatedType = Run9RecordValues.RelatedZone, RelatedId = row.Id,
            });
            await db.SaveChangesAsync(ct);
        }

        return await ZoneViewAsync(site, ct);
    }

    private async Task SaveZoneAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505", ConstraintName: Run9RecordValues.ZoneFromUnique })
        {
            throw new ConflictException("A time zone change already starts at that moment. Correct it instead.");
        }
    }

    /// <summary>
    /// PEN-17 (AM-16): the zone of the site at an instant: the history row in force (the latest effective on or before it; at one instant a
    /// correction wins over the change it corrects, a later correction over an earlier one); the site's current zone when no row applies.
    /// </summary>
    public async Task<string> ZoneAtAsync(Guid siteId, DateTimeOffset instant, CancellationToken ct = default)
    {
        var history = await db.Set<SiteTimeZoneHistory>().AsNoTracking().Where(h => h.SiteId == siteId).ToListAsync(ct);
        return ZoneAt(history, instant)
               ?? await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleOrDefaultAsync(ct)
               ?? throw new NotFoundException(SiteEntity);
    }

    /// <summary>The pure ZoneAt rule over a site's history rows (null when no row is in force at the instant).</summary>
    public static string? ZoneAt(IEnumerable<SiteTimeZoneHistory> history, DateTimeOffset instant) =>
        history.Where(h => h.EffectiveFrom <= instant).OrderByDescending(h => h.EffectiveFrom).ThenByDescending(h => h.EditKind == EditCorrection)
            .ThenByDescending(h => h.CreatedAt).ThenByDescending(h => h.Id).Select(h => h.TzId).FirstOrDefault();

    /// <summary>One append-only history row (also the first row of a new site, DBE S2; the site-form path of fork K28 is retired by review fix F7).</summary>
    internal static async Task<SiteTimeZoneHistory> RecordZoneAsync(AppDbContext db, Guid siteId, string zone, string? previous, DateTimeOffset effective, string reason,
        Guid? changedBy, int? openClocks, CancellationToken ct)
    {
        var row = new SiteTimeZoneHistory
        {
            Id = Ids.New(), SiteId = siteId, TzId = zone, PreviousTzId = previous, EffectiveFrom = effective, Reason = reason,
            ChangedBy = previous is null ? null : changedBy, OpenClockCount = openClocks,
        };
        if (previous is null && changedBy is { } by && await db.Set<AppUser>().AnyAsync(u => u.Id == by, ct)) row.ChangedBy = by;
        db.Add(row);
        await db.SaveChangesAsync(ct);
        return row;
    }

    private async Task<SiteTimeZoneView> ZoneViewAsync(Site site, CancellationToken ct)
    {
        var name = await db.Set<LocationNode>().AsNoTracking().Where(n => n.Id == site.Id).Select(n => n.Name).SingleAsync(ct);
        var history = await db.Set<SiteTimeZoneHistory>().AsNoTracking().Where(h => h.SiteId == site.Id).OrderByDescending(h => h.EffectiveFrom).ThenByDescending(h => h.Id).ToListAsync(ct);
        var userIds = history.Where(h => h.ChangedBy != null).Select(h => h.ChangedBy!.Value).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        // "Unconfirmed" (Clocks 7.3): the zone was never changed after the site was created and equals the organization default
        var orgZone = await db.Database.SqlQuery<string>($"SELECT default_time_zone AS \"Value\" FROM platform.organization WHERE id = {db.ScopeOrgId}").SingleOrDefaultAsync(ct);
        var confirmed = history.Any(h => h.PreviousTzId != null) || !string.Equals(orgZone, site.TimeZone, StringComparison.Ordinal);
        return new SiteTimeZoneView(site.Id, name, site.TimeZone, confirmed, site.RowVersion,
            history.Select(h => new SiteTimeZoneHistoryItem(h.Id, h.TzId, h.PreviousTzId, h.EffectiveFrom, h.Reason, h.ChangedBy, h.ChangedBy is { } u ? names.GetValueOrDefault(u) : null,
                h.EditKind)).ToList(),
            SiteDateMath.Today(clock, site.TimeZone));
    }

    private Task<int> OpenDeadlineClocksAsync(Guid siteId, CancellationToken ct) =>
        // Run 9 R1b (K502): a clock without a work order counts at its own site
        db.Set<WorkOrderClock>().Where(c => c.RuleType == "deadline" && c.DeadlineStatus != null && OpenDeadline.Contains(c.DeadlineStatus)
            && (c.WorkOrderId == null ? c.SiteId == siteId : db.Set<WorkOrder>().Any(w => w.Id == c.WorkOrderId && w.SiteId == siteId))).CountAsync(ct);

    // ------------------------------------------------------------------------------------------------ exclusions (PLN-08)

    public async Task<SiteExclusionList> ExclusionsAsync(Guid siteId, bool includeRetired, CancellationToken ct = default)
    {
        var site = await VisibleAsync(siteId, ct);
        var calendar = await db.Set<BusinessCalendar>().AsNoTracking().SingleOrDefaultAsync(c => c.SiteId == site.Id, ct);
        if (calendar is null) return new SiteExclusionList(site.TimeZone, []);
        var rows = await db.Set<BusinessCalendarException>().AsNoTracking()
            .Where(e => e.CalendarId == calendar.Id && e.ExclusionKind != null && (includeRetired || e.RetiredAt == null))
            .OrderBy(e => e.ExceptionDate).ToListAsync(ct);
        var items = rows.GroupBy(e => e.RangeId ?? e.Id).Select(g =>
        {
            var first = g.OrderBy(e => e.ExceptionDate).First();
            var last = g.Max(e => e.ExceptionDate);
            return new SiteExclusionView(first.Id, first.RangeId, first.Name, first.ExclusionKind!, first.Affects, first.ExceptionDate, last, first.RepeatsYearly, first.Note,
                first.RetiredAt is null ? "active" : "retired", first.RetiredAt);
        }).OrderBy(x => x.FromDate).ToList();
        return new SiteExclusionList(site.TimeZone, items);
    }

    public async Task<SiteExclusionAdded> AddExclusionAsync(Guid siteId, AddSiteExclusion request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var site = await VisibleAsync(siteId, ct);
        await EnsureAdministerAsync(site.Id, "You cannot change the calendar exclusions of this site.", ct);
        var errors = new Dictionary<string, string[]>();
        var name = Clean(request.Name);
        if (name is null) errors["name"] = ["Name the holiday or shutdown."];
        else if (name.Length > NameMax) errors["name"] = [$"Keep the name to {NameMax} characters."];
        if (request.ExclusionKind is not (SiteExclusionKinds.Holiday or SiteExclusionKinds.Shutdown)) errors["exclusionKind"] = ["Choose holiday or shutdown."];
        var affects = string.IsNullOrWhiteSpace(request.Affects) ? SiteExclusionKinds.GenerationAndCapacity : request.Affects.Trim();
        if (affects is not (SiteExclusionKinds.GenerationAndCapacity or SiteExclusionKinds.CapacityOnly)) errors["affects"] = ["Choose what the exclusion affects."];
        if (request.FromDate is null) errors["fromDate"] = ["Enter the first date."];
        var to = request.ToDate ?? request.FromDate;
        if (request.FromDate is { } f && to is { } t)
        {
            if (t < f) errors["toDate"] = ["The last date cannot be before the first date."];
            else if (t.DayNumber - f.DayNumber + 1 > RangeMaxDays) errors["toDate"] = [$"One exclusion covers at most {RangeMaxDays} days."];
        }

        var note = Clean(request.Note);
        if (note is { Length: > ReasonMax }) errors["note"] = [$"Keep the note to {ReasonMax} characters."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var from = request.FromDate!.Value;
        var last = to!.Value;
        var calendar = await db.Set<BusinessCalendar>().SingleOrDefaultAsync(c => c.SiteId == site.Id, ct);
        if (calendar is null)
        {
            calendar = new BusinessCalendar { Id = Ids.New(), SiteId = site.Id, EffectiveFrom = from };
            db.Add(calendar);
            await db.SaveChangesAsync(ct);
        }

        var dates = Enumerable.Range(0, last.DayNumber - from.DayNumber + 1).Select(from.AddDays).ToList();
        var taken = await db.Set<BusinessCalendarException>().AsNoTracking()
            .Where(e => e.CalendarId == calendar.Id && e.SupersededById == null && dates.Contains(e.ExceptionDate)).Select(e => e.ExceptionDate).ToListAsync(ct);
        if (taken.Count > 0)
        {
            throw new ValidationException("fromDate", $"These dates already have a calendar entry: {string.Join(", ", taken.Order().Select(d => d.ToString("yyyy-MM-dd")))}. Remove that entry first.");
        }

        Guid? rangeId = Ids.New(); // every exclusion carries a range id (one row per date), so a single day is listed and retired the same way
        var rows = dates.Select(d => new BusinessCalendarException
        {
            Id = Ids.New(), CalendarId = calendar.Id, ExceptionDate = d, Kind = "closed", RepeatsYearly = request.RepeatsYearly ?? false, Note = note,
            Name = name, ExclusionKind = request.ExclusionKind, Affects = affects, RangeId = rangeId,
        }).ToList();
        db.AddRange(rows);
        await db.SaveChangesAsync(ct);
        var entityId = rangeId ?? rows[0].Id;
        await audit.WriteAsync(new AuditEntry(SiteCalendarEvents.ExclusionAdded, SiteCalendarEntityTypes.Exclusion, entityId, null,
            new { site_id = site.Id, name, exclusion_kind = request.ExclusionKind, affects, from_date = from, to_date = last, days = rows.Count, repeats_yearly = request.RepeatsYearly ?? false, range_id = rangeId },
            note, SiteId: site.Id), ct);
        var view = new SiteExclusionView(rows[0].Id, rangeId, name, request.ExclusionKind!, affects, from, last, request.RepeatsYearly ?? false, note, "active", null);
        // PLN-08 AC4: open generated orders due on these dates are listed for the planner and never moved
        var affected = await db.Set<WorkOrder>().AsNoTracking()
            .Where(w => w.SiteId == site.Id && w.Generated && w.DueDate != null && w.DueDate >= from && w.DueDate <= last
                        && w.Status != "closed" && w.Status != "cancelled" && w.Status != "declined")
            .OrderBy(w => w.DueDate).ThenBy(w => w.Number).Select(w => new AffectedOrder(w.Id, w.Number, w.DueDate)).ToListAsync(ct);
        return new SiteExclusionAdded(view, affected);
    }

    public async Task<SiteExclusionList> RetireExclusionAsync(Guid siteId, Guid exclusionId, RetireSiteExclusion request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var site = await VisibleAsync(siteId, ct);
        await EnsureAdministerAsync(site.Id, "You cannot change the calendar exclusions of this site.", ct);
        var reason = Clean(request.Reason);
        if (reason is null) throw new ValidationException("reason", "Say why the exclusion is removed.");
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        var calendar = await db.Set<BusinessCalendar>().AsNoTracking().SingleOrDefaultAsync(c => c.SiteId == site.Id, ct) ?? throw new NotFoundException(ExclusionEntity);
        var hit = await db.Set<BusinessCalendarException>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == exclusionId && e.CalendarId == calendar.Id && e.ExclusionKind != null, ct)
            ?? throw new NotFoundException(ExclusionEntity);
        if (hit.RetiredAt is not null) throw new ConflictException("This exclusion is already removed.");
        var rows = hit.RangeId is { } r
            ? await db.Set<BusinessCalendarException>().Where(e => e.CalendarId == calendar.Id && e.RangeId == r && e.RetiredAt == null).ToListAsync(ct)
            : await db.Set<BusinessCalendarException>().Where(e => e.Id == hit.Id).ToListAsync(ct);
        var now = clock.UtcNow;
        foreach (var e in rows)
        {
            // M046: retire = retired_at, retired_by AND superseded_by_id = id (the Run 1 "withdrawn" marker) in one UPDATE
            e.RetiredAt = now;
            e.RetiredBy = actor.ActorId;
            e.SupersededById = e.Id;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SiteCalendarEvents.ExclusionRemoved, SiteCalendarEntityTypes.Exclusion, hit.RangeId ?? hit.Id, new { state = "active" },
            new { state = "retired", site_id = site.Id, range_id = hit.RangeId, name = hit.Name, exclusion_kind = hit.ExclusionKind, from_date = rows.Min(x => x.ExceptionDate), to_date = rows.Max(x => x.ExceptionDate), days = rows.Count },
            reason, SiteId: site.Id), ct);
        return await ExclusionsAsync(site.Id, false, ct);
    }

    // ------------------------------------------------------------------------------------------------ access

    private async Task<Site> VisibleAsync(Guid siteId, CancellationToken ct, bool track = false)
    {
        var q = track ? db.Set<Site>() : db.Set<Site>().AsNoTracking();
        var site = await q.SingleOrDefaultAsync(s => s.Id == siteId, ct) ?? throw new NotFoundException(SiteEntity);
        if (!await HasAsync(Actions.View, site.Id, ct)) throw new NotFoundException(SiteEntity);
        return site;
    }

    private async Task EnsureAdministerAsync(Guid siteId, string message, CancellationToken ct)
    {
        if (!await HasAsync(Actions.Administer, siteId, ct)) throw new ForbiddenException(message);
    }

    private async Task<bool> HasAsync(string action, Guid siteId, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return true;
        var a = await access.ForUserAsync(actor.ActorId, null, ct);
        return a.HasForSite(Areas.Scheduling, action, siteId);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
