using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data;

/// <summary>IANA zone names as the database knows them (the same list the time-zone trigger validates against).</summary>
public static class TimeZones
{
    public static async Task<bool> IsValidAsync(AppDbContext db, string? zone, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(zone) || zone.Length > 64) return false;
        return await db.Database.SqlQuery<bool>($"SELECT EXISTS (SELECT 1 FROM pg_timezone_names WHERE name = {zone}) AS \"Value\"").SingleAsync(ct);
    }

    public static async Task<IReadOnlyList<string>> ListAsync(AppDbContext db, CancellationToken ct = default) =>
        await db.Database.SqlQuery<string>($"SELECT name AS \"Value\" FROM pg_timezone_names WHERE name LIKE '%/%' AND name NOT LIKE 'posix/%' AND name NOT LIKE 'Etc/%' ORDER BY name").ToListAsync(ct);
}
