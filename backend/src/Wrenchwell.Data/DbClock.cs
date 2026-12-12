using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data;

/// <summary>
/// Run 9 R7 (PEN-51-AC6, DE4; decision K740, conservative, RS signatures): the time of record of every signature is the database clock, read in the
/// caller's transaction, never the host clock (IClock). One helper for every signed_at writer.
/// </summary>
public static class DbClock
{
    public static async Task<DateTimeOffset> NowAsync(AppDbContext db, CancellationToken ct = default) =>
        await db.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct);
}
