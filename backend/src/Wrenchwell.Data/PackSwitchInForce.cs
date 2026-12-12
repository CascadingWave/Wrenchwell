using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data;

/// <summary>
/// Run 14 R7 (FXR6-3, F1470): the one predicate of "a pack switch row is on" for a business date: state on, effective_from on or before the
/// date and effective_to null or after it (both read as dates in the organization's time zone, as <see cref="BusinessDate"/>). A row that
/// starts after the date, or ended on or before it, is not on. No PackSwitch predicate on disk read effective_from (the R6 reads used state
/// and an open effective_to only), so this one is new (disclosed) and shared; callers needing "switched on" for a date read it here.
/// </summary>
public static class PackSwitchInForce
{
    /// <summary>The packs with at least one switch row (organization or site) on for <paramref name="today"/> in the current organization.</summary>
    public static async Task<List<Guid>> OnPackIdsAsync(AppDbContext db, DateOnly today, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var org = db.ScopeOrgId ?? throw new SharedKernel.TenantContextRequiredException();
        return await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT s.pack_id AS "Value" FROM app.pack_switch s JOIN platform.organization o ON o.id = s.org_id
            WHERE s.org_id = {org} AND s.state = 'on'
              AND (s.effective_from AT TIME ZONE o.default_time_zone)::date <= {today}
              AND (s.effective_to IS NULL OR (s.effective_to AT TIME ZONE o.default_time_zone)::date > {today})
            """).ToListAsync(ct);
    }
}
