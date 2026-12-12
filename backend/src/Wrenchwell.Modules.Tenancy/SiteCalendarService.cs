using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Tenancy;

/// <summary>
/// Business calendar per site (PLT-39, Calendar tab of scr-plt-site-detail): a weekly working pattern (local times in the
/// site's zone) and dated exceptions held as data. An exception is never overwritten: a change keeps the earlier entry as
/// superseded and adds a new one (AC3); withdrawing marks the entry superseded by itself. Every change is audited and
/// listed in the configuration change log.
/// </summary>
public sealed class SiteCalendarService(AppDbContext db, SiteService sites, IAuditWriter audit, IConfigChangeLog changes) : ISiteCalendar
{
    public static readonly string[] Kinds = ["closed", "extra_working_day"];

    public async Task<CalendarView> GetAsync(Guid siteId, CancellationToken ct = default)
    {
        var (site, _) = await sites.LoadAsync(siteId, Actions.View, ct);
        return await ViewAsync(site, ct);
    }

    public async Task<CalendarView> SetPatternAsync(Guid siteId, SetWorkingPattern pattern, CancellationToken ct = default)
    {
        var (site, node) = await EditableAsync(siteId, ct);
        var errors = new Dictionary<string, string[]>();
        var days = new List<(short Weekday, TimeOnly Start, TimeOnly End)>();
        var i = 0;
        foreach (var d in pattern.Days ?? [])
        {
            var key = $"days[{i++}]";
            if (d.Weekday is < 0 or > 6) { errors[key] = ["Choose a weekday."]; continue; }
            if (!TryTime(d.Start, out var start) || !TryTime(d.End, out var end)) { errors[key] = ["Enter start and end as hh:mm."]; continue; }
            if (end <= start) { errors[key] = ["The end must be after the start."]; continue; } // PLT-39 AC5
            days.Add(((short)d.Weekday, start, end));
        }

        foreach (var g in days.GroupBy(d => d.Weekday))
        {
            var ordered = g.OrderBy(x => x.Start).ToList();
            for (var k = 1; k < ordered.Count; k++)
            {
                if (ordered[k].Start < ordered[k - 1].End) errors[$"weekday{g.Key}"] = ["Working periods of one day cannot overlap."];
            }
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        var calendar = await CalendarAsync(site, pattern.EffectiveFrom, ct);
        var existing = await db.Set<BusinessCalendarDay>().Where(x => x.CalendarId == calendar.Id).ToListAsync(ct);
        var old = existing.OrderBy(x => x.Weekday).ThenBy(x => x.StartLocal).Select(x => Text(x.Weekday, x.StartLocal, x.EndLocal)).ToList();
        db.RemoveRange(existing); // the pattern rows themselves are replaceable; the old pattern stays in the audit event
        await db.SaveChangesAsync(ct);
        foreach (var d in days) db.Add(new BusinessCalendarDay { Id = Ids.New(), CalendarId = calendar.Id, Weekday = d.Weekday, StartLocal = d.Start, EndLocal = d.End });
        await db.SaveChangesAsync(ct);
        var now = days.OrderBy(x => x.Weekday).ThenBy(x => x.Start).Select(x => Text(x.Weekday, x.Start, x.End)).ToList();
        var note = Note(pattern.Note);
        var a = await audit.WriteAsync(new AuditEntry("business_calendar.pattern_set", "business_calendar", calendar.Id, new { pattern = old }, new { pattern = now }, note, SiteId: site.Id), ct);
        await changes.RecordAsync(ConfigItemTypes.Calendar, calendar.Id, $"{node.Name}: working pattern set ({days.Count} periods)", note, a, ct);
        return await ViewAsync(site, ct);
    }

    public async Task<CalendarView> AddExceptionAsync(Guid siteId, SaveCalendarException req, CancellationToken ct = default)
    {
        var (site, node) = await EditableAsync(siteId, ct);
        var (start, end) = Validate(req);
        var calendar = await CalendarAsync(site, null, ct);
        if (await db.Set<BusinessCalendarException>().AnyAsync(x => x.CalendarId == calendar.Id && x.ExceptionDate == req.Date && x.SupersededById == null, ct))
        {
            throw new ValidationException("date", "This date already has an exception; change that entry instead.");
        }

        var e = New(calendar.Id, req, start, end);
        db.Add(e);
        await db.SaveChangesAsync(ct);
        var note = Note(req.Note);
        var a = await audit.WriteAsync(new AuditEntry("business_calendar.exception_added", "business_calendar_exception", e.Id, null, Snapshot(e), note, SiteId: site.Id), ct);
        await changes.RecordAsync(ConfigItemTypes.Calendar, e.Id, $"{node.Name}: calendar exception {e.ExceptionDate:yyyy-MM-dd} added ({Kind(e.Kind)})", note, a, ct);
        return await ViewAsync(site, ct);
    }

    /// <summary>PLT-39 AC3: the earlier entry is kept as superseded and a new entry is added.</summary>
    public async Task<CalendarView> ChangeExceptionAsync(Guid siteId, Guid exceptionId, SaveCalendarException req, CancellationToken ct = default)
    {
        var (site, node) = await EditableAsync(siteId, ct);
        var (start, end) = Validate(req);
        var calendar = await CalendarAsync(site, null, ct);
        var old = await db.Set<BusinessCalendarException>().SingleOrDefaultAsync(x => x.Id == exceptionId && x.CalendarId == calendar.Id, ct)
            ?? throw new NotFoundException("Calendar exception");
        if (old.SupersededById is not null) throw new ConflictException("This entry was already superseded; change the current entry.");
        if (req.Date != old.ExceptionDate && await db.Set<BusinessCalendarException>().AnyAsync(x => x.CalendarId == calendar.Id && x.ExceptionDate == req.Date && x.SupersededById == null, ct))
        {
            throw new ValidationException("date", "This date already has an exception; change that entry instead.");
        }

        // three steps keep every constraint satisfied: retire the old entry (self-reference), add the new one, then point at it
        old.SupersededById = old.Id;
        await db.SaveChangesAsync(ct);
        var e = New(calendar.Id, req, start, end);
        db.Add(e);
        await db.SaveChangesAsync(ct);
        old.SupersededById = e.Id;
        await db.SaveChangesAsync(ct);
        var note = Note(req.Note);
        var a = await audit.WriteAsync(new AuditEntry("business_calendar.exception_superseded", "business_calendar_exception", e.Id, Snapshot(old), Snapshot(e), note, SiteId: site.Id), ct);
        await changes.RecordAsync(ConfigItemTypes.Calendar, e.Id, $"{node.Name}: calendar exception {old.ExceptionDate:yyyy-MM-dd} superseded by a new entry", note, a, ct);
        return await ViewAsync(site, ct);
    }

    public async Task<CalendarView> WithdrawExceptionAsync(Guid siteId, Guid exceptionId, string? note, CancellationToken ct = default)
    {
        var (site, node) = await EditableAsync(siteId, ct);
        var calendar = await CalendarAsync(site, null, ct);
        var e = await db.Set<BusinessCalendarException>().SingleOrDefaultAsync(x => x.Id == exceptionId && x.CalendarId == calendar.Id, ct)
            ?? throw new NotFoundException("Calendar exception");
        if (e.SupersededById is not null) throw new ConflictException("This entry is no longer current.");
        e.SupersededById = e.Id;
        await db.SaveChangesAsync(ct);
        var clean = Note(note);
        var a = await audit.WriteAsync(new AuditEntry("business_calendar.exception_withdrawn", "business_calendar_exception", e.Id, new { state = "current" }, new { state = "withdrawn" }, clean, SiteId: site.Id), ct);
        await changes.RecordAsync(ConfigItemTypes.Calendar, e.Id, $"{node.Name}: calendar exception {e.ExceptionDate:yyyy-MM-dd} withdrawn", clean, a, ct);
        return await ViewAsync(site, ct);
    }

    private async Task<(Site Site, LocationNode Node)> EditableAsync(Guid siteId, CancellationToken ct)
    {
        var (site, node) = await sites.LoadAsync(siteId, Actions.Edit, ct);
        if (node.Status == "closed") throw new ConflictException("This site is closed. Reopen it to change its calendar.");
        return (site, node);
    }

    private async Task<BusinessCalendar> CalendarAsync(Site site, DateOnly? effectiveFrom, CancellationToken ct)
    {
        var calendar = await db.Set<BusinessCalendar>().SingleOrDefaultAsync(c => c.SiteId == site.Id, ct);
        if (calendar is not null) return calendar;
        calendar = new BusinessCalendar { Id = Ids.New(), SiteId = site.Id, EffectiveFrom = effectiveFrom ?? await BusinessDate.TodayAsync(db, ct) };
        db.Add(calendar);
        await db.SaveChangesAsync(ct);
        return calendar;
    }

    /// <summary>
    /// The calendar of a site in the caller's organization without a sites.view check (Run 3 R1b, the business clock of an
    /// order the caller is already authorized for); null when the site does not exist in this organization.
    /// </summary>
    internal async Task<CalendarView?> ForTimingAsync(Guid siteId, CancellationToken ct)
    {
        var site = await db.Set<Site>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == siteId, ct);
        return site is null ? null : await ViewAsync(site, ct);
    }

    private async Task<CalendarView> ViewAsync(Site site, CancellationToken ct)
    {
        var calendar = await db.Set<BusinessCalendar>().SingleOrDefaultAsync(c => c.SiteId == site.Id, ct);
        if (calendar is null) return new CalendarView(site.Id, site.TimeZone, null, null, [], []);
        var days = await db.Set<BusinessCalendarDay>().Where(d => d.CalendarId == calendar.Id).OrderBy(d => d.Weekday).ThenBy(d => d.StartLocal).ToListAsync(ct);
        var ex = await db.Set<BusinessCalendarException>().Where(e => e.CalendarId == calendar.Id).OrderBy(e => e.ExceptionDate).ThenByDescending(e => e.CreatedAt).ToListAsync(ct);
        return new CalendarView(site.Id, site.TimeZone, calendar.Id, calendar.EffectiveFrom,
            days.Select(d => new WorkingPeriod(d.Weekday, Hm(d.StartLocal), Hm(d.EndLocal))).ToList(),
            ex.Select(e => new CalendarExceptionView(e.Id, e.ExceptionDate, e.Kind, e.StartLocal is { } s ? Hm(s) : null, e.EndLocal is { } en ? Hm(en) : null,
                e.RepeatsYearly, e.Note, e.SupersededById is null ? "current" : e.SupersededById == e.Id ? "withdrawn" : "superseded",
                e.SupersededById == e.Id ? null : e.SupersededById, e.CreatedAt, e.Name, e.ExclusionKind, e.Affects)).ToList()); // Run 4 R1a: exclusion fields (retired rows carry superseded_by_id = id, so they read as withdrawn)
    }

    private static (TimeOnly? Start, TimeOnly? End) Validate(SaveCalendarException req)
    {
        var errors = new Dictionary<string, string[]>();
        if (!Kinds.Contains(req.Kind)) errors["kind"] = ["Choose closed or extra working day."];
        TimeOnly? start = null, end = null;
        var hasStart = !string.IsNullOrWhiteSpace(req.Start);
        var hasEnd = !string.IsNullOrWhiteSpace(req.End);
        if (hasStart) start = TryTime(req.Start, out var s) ? s : null;
        if (hasEnd) end = TryTime(req.End, out var e) ? e : null;
        if ((hasStart && start is null) || (hasEnd && end is null)) errors["start"] = ["Enter start and end as hh:mm."];
        else if (req.Kind == "extra_working_day" && (start is null || end is null)) errors["start"] = ["An extra working day needs a start and an end."];
        else if (start is not null && end is not null && end <= start) errors["end"] = ["The end must be after the start."];
        else if ((start is null) != (end is null)) errors["end"] = ["Give both a start and an end, or neither."];
        if (req.Note is { Length: > 500 }) errors["note"] = ["Keep the note to 500 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        return (start, end);
    }

    private static BusinessCalendarException New(Guid calendarId, SaveCalendarException req, TimeOnly? start, TimeOnly? end) => new()
    {
        Id = Ids.New(), CalendarId = calendarId, ExceptionDate = req.Date, Kind = req.Kind, StartLocal = start, EndLocal = end, RepeatsYearly = req.RepeatsYearly,
        Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(),
    };

    private static object Snapshot(BusinessCalendarException e) => new
    {
        date = e.ExceptionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), e.Kind, start = e.StartLocal?.ToString("HH:mm", CultureInfo.InvariantCulture),
        end = e.EndLocal?.ToString("HH:mm", CultureInfo.InvariantCulture), e.RepeatsYearly, e.Note,
    };

    private static bool TryTime(string? s, out TimeOnly t) =>
        TimeOnly.TryParseExact((s ?? string.Empty).Trim(), ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out t);

    private static string Hm(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static string Text(short weekday, TimeOnly start, TimeOnly end) =>
        $"{CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames[weekday]} {Hm(start)}-{Hm(end)}";

    private static string Kind(string kind) => kind == "closed" ? "closed" : "extra working day";

    private static string? Note(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim().Length > 1000 ? throw new ValidationException("note", "Keep the note to 1000 characters.") : note.Trim();
}
