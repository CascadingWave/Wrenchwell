using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Modules.Tenancy;

/// <summary>
/// <see cref="IBusinessClock"/> over the site business calendar (PLT-39 pattern and exceptions; Run 3 R1b, WOM-06). The
/// calendar is read inside the caller's organization (row-level security) without a sites.view check: the response clock
/// of a work order is shown to whoever may see the order. The arithmetic is <see cref="BusinessClock.WorkingMinutes"/>.
/// </summary>
public sealed class SiteBusinessClock(SiteCalendarService calendars) : IBusinessClock, ISiteCalendarReader
{
    public Task<CalendarView?> ForSiteAsync(Guid siteId, CancellationToken ct = default) => calendars.ForTimingAsync(siteId, ct);

    public async Task<decimal?> WorkingMinutesAsync(Guid siteId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        var calendar = await calendars.ForTimingAsync(siteId, ct);
        return calendar is null ? null : BusinessClock.WorkingMinutes(calendar, from, to);
    }

    public async Task<Func<DateTimeOffset, DateTimeOffset, decimal>?> CounterAsync(Guid siteId, CancellationToken ct = default)
    {
        var calendar = await calendars.ForTimingAsync(siteId, ct);
        if (calendar is null || calendar.Pattern.Count == 0) return null;
        return (from, to) => BusinessClock.WorkingMinutes(calendar, from, to) ?? 0m;
    }
}
