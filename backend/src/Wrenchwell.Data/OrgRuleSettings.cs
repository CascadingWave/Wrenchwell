using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Data;

/// <summary>
/// Run 9 R7 (PEN-51, PEN-53): settings held as rule values that an administrator changes at once (no draft and approval: operational settings,
/// not regulatory figures; the UpdateApprovals precedent of SettingsService). A change is a new approved organization version of the rule set
/// from today (the earlier organization versions are superseded); the current value is the newest organization version's value, else the
/// platform default (read without an as-of date, so a moved clock never hides a saved setting). The caller writes the change audit row.
/// </summary>
public static class OrgRuleSettings
{
    /// <summary>The current value of <paramref name="key"/> in <paramref name="setName"/> for the organization (its newest version, else the platform default).</summary>
    public static async Task<RuleValue?> CurrentAsync(AppDbContext db, string setName, string key, CancellationToken ct = default)
    {
        var rows = await (from s in db.Set<RuleSet>().AsNoTracking()
                          join v in db.Set<RuleValue>().AsNoTracking() on s.Id equals v.RuleSetId
                          where s.Name == setName && v.RuleKey == key && (s.Status == "approved" || s.Status == "superseded")
                          select new { s.OrgId, s.Version, s.Status, Value = v }).ToListAsync(ct);
        var own = rows.Where(r => r.OrgId != null).OrderByDescending(r => r.Version).FirstOrDefault();
        if (own is not null) return own.Value;
        return rows.Where(r => r.OrgId == null && r.Status == "approved").OrderByDescending(r => r.Version).Select(r => r.Value).FirstOrDefault();
    }

    /// <summary>A new approved organization version of <paramref name="setName"/> holding <paramref name="values"/> (number or text), from today.</summary>
    public static async Task<RuleSet> WriteAsync(AppDbContext db, string setName, IReadOnlyList<(string Key, decimal? Number, string? Text, string? Unit)> values, string citation,
        Guid approvedBy, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var today = await BusinessDate.TodayAsync(db, ct);
        var previous = await db.Set<RuleSet>().Where(s => s.Name == setName && s.OrgId == orgId && s.Status == "approved").ToListAsync(ct);
        foreach (var p in previous)
        {
            p.Status = "superseded";
            if ((p.EffectiveTo is null || p.EffectiveTo > today) && today > p.EffectiveFrom) p.EffectiveTo = today;
        }

        var version = (await db.Set<RuleSet>().Where(s => s.Name == setName && s.OrgId == orgId).MaxAsync(s => (int?)s.Version, ct) ?? 0) + 1;
        var set = new RuleSet
        {
            OrgId = orgId, Id = Ids.New(), Name = setName, Version = version, EffectiveFrom = today, Status = "approved", SourceCitation = citation, ApprovedBy = approvedBy,
            ApprovedAt = now,
        };
        db.Add(set);
        foreach (var (key, number, text, unit) in values)
        {
            db.Add(new RuleValue
            {
                OrgId = orgId, Id = Ids.New(), RuleSetId = set.Id, RuleKey = key, ValueKind = number is null ? "text" : "number", ValueNumber = number, ValueText = number is null ? text : null,
                Unit = unit, Citation = citation, EffectiveFrom = today,
            });
        }

        await db.SaveChangesAsync(ct);
        return set;
    }
}
