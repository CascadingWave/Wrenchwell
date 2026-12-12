using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data;

/// <summary>
/// Business dates come from the organization's time zone, never UTC (Standards Guide Part 3). The database converts,
/// so the IANA zone data is the same one the time-zone triggers validate against.
/// </summary>
public static class BusinessDate
{
    public static async Task<DateOnly> TodayAsync(AppDbContext db, CancellationToken ct = default) =>
        await DateOfAsync(db, DateTimeOffset.UtcNow, ct);

    public static async Task<DateOnly> DateOfAsync(AppDbContext db, DateTimeOffset instant, CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new SharedKernel.TenantContextRequiredException();
        var utc = instant.ToUniversalTime();
        return await db.Database.SqlQuery<DateOnly>(
            $"SELECT ({utc} AT TIME ZONE o.default_time_zone)::date AS \"Value\" FROM platform.organization o WHERE o.id = {org}").SingleAsync(ct);
    }
}
