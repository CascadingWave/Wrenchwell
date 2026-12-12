using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 13 Gate 4 (F1292, orchestrator ruling; test-side fix): the permit reminder claim is keyed on the expiry's site-local date
/// (uq_reminder_log_dedupe, M048: threshold and due_local_date), and the leads are due by the DATABASE clock (K749), so a test that places one
/// permit's expiry several times relative to the database clock must keep every placement on one site date. These helpers read the seconds to
/// the next site-local midnight (the permit's work order site, by the database clock) and place the issue and expiry in seconds. A placement
/// set is chosen so that every expiry falls on one side of that midnight; only when no such set exists (a band of about one minute) does the
/// test wait until the midnight is far enough away. Deterministic: no retry, no skip, no quarantine.
/// </summary>
internal static class F1292Placement
{
    /// <summary>The margin, in seconds, kept from the site midnight and from a lead boundary (the database clock moves while a test runs).</summary>
    public const int Margin = 15;

    /// <summary>Seconds from the database clock to the next site-local midnight of the permit's work order site.</summary>
    public static Task<double> SecondsToSiteMidnightAsync(TestDatabase fx, Guid org, Guid permit) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<double>(c, """
            SELECT extract(epoch FROM (date_trunc('day', clock_timestamp() AT TIME ZONE s.time_zone) + interval '1 day') - (clock_timestamp() AT TIME ZONE s.time_zone))::float8
            FROM app.work_order_permit p JOIN app.work_order w ON w.id = p.work_order_id JOIN app.site s ON s.id = w.site_id
            WHERE p.id = @p
            """, ("p", permit)));

    /// <summary>Set-up SQL: the permit's issue and expiry relative to the DATABASE clock, in seconds (negative = past).</summary>
    public static Task PlaceAsync(TestDatabase fx, Guid org, Guid permit, int issuedSeconds, int expiresSeconds) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, """
            UPDATE app.work_order_permit SET issued_at = clock_timestamp() + make_interval(secs => @i), expires_at = clock_timestamp() + make_interval(secs => @e),
                   row_version = row_version + 1 WHERE id = @p
            """, ("i", issuedSeconds), ("e", expiresSeconds), ("p", permit)), commit: true);

    /// <summary>
    /// Chooses expiry offsets (seconds), one per placement, from <paramref name="pick"/>, which returns null when no set fits the seconds to the
    /// site midnight; then it waits (rarely: the band without a fitting set is under 80 seconds) for the midnight to move and asks again.
    /// </summary>
    public static async Task<int[]> ChooseAsync(TestDatabase fx, Guid org, Guid permit, Func<double, int[]?> pick)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var s = await SecondsToSiteMidnightAsync(fx, org, permit);
            if (pick(s) is { } chosen) return chosen;
            await Task.Delay(TimeSpan.FromSeconds(30));
        }

        throw new InvalidOperationException("No placement set keeps the expiries on one site date (F1292).");
    }

    /// <summary>True when every expiry (seconds from now) is on one side of the midnight <paramref name="s"/> seconds away, with the margin.</summary>
    public static bool OneSiteDate(double s, params int[] expiries) =>
        expiries.All(e => e < s - Margin) || expiries.All(e => e > s + Margin + 10);
}
