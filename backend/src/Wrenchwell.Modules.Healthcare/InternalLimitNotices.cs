using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations;
using Wrenchwell.Modules.Healthcare.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Healthcare;

/// <summary>
/// Run 13b R2 (HR7, HCF-21-AC4): the internal limit notice, NOTIFY ONLY. For each open impairment that snapshotted an internal limit, once when
/// the elapsed time (from the stored start, exact seconds, strictly more than) passes that limit, the holders of the roles the licensee named in
/// healthcare.escalation_roles are told (claimed once per record by the notification dedupe key) and healthcare.impairment.internal_limit_passed
/// is written once. It never moves the regulated flag, never closes, extends or ends a record (a shorter internal limit moves only this early
/// notice; a longer one moves only this internal notice). Run as the system job per organization.
/// </summary>
public sealed class InternalLimitNotices(AppDbContext db, IAuditWriter audit, INotifier notifier, IClock clock, HealthcarePackIdentity pack,
    Wrenchwell.Modules.Access.Contracts.IAccessEvaluator evaluator)
{
    public const string NoticeType = "hcf_impairment_internal_limit";

    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        var rows = await (from r in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                          where t.Code == HcfR2Codes.Impairment && r.ClosedAt == null
                          orderby r.CreatedAt, r.Id
                          select r).Take(ImpairmentRows.MaxRecords).ToListAsync(ct);
        var now = clock.UtcNow;
        var sent = 0;
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == pack.PackCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        foreach (var r in rows)
        {
            // review fix (FX2-B): the pack in force at the record's site, and the record's effective fields (addenda applied)
            if (packId is null || !await PackOnAsync(packId.Value, r.SiteId, ct)) continue;
            var f = await PackRecordVehicles.EffectiveFieldsAsync(db, r.Id, r.Fields, ct);
            if (ImpairmentService.Int(f.GetValueOrDefault("internal_limit_hours")) is not { } hours || hours <= 0) continue;
            var start = ImpairmentService.Instant(f.GetValueOrDefault("start_at"));
            if (start is null) continue;
            var restored = ImpairmentService.Instant(f.GetValueOrDefault("restored_at"));
            var e = ImpairmentElapsedMath.Compute(start.Value, restored, now, hours);
            if (!e.OverLimit) continue;
            if (await db.Set<AuditEvent>().AsNoTracking().AnyAsync(a => a.Action == HcfR2Events.InternalLimitPassed && a.EntityId == r.Id, ct)) continue;
            var recipients = await RecipientsAsync(r.SiteId, now, ct);
            // review fix (FX2-B): nobody named yet means nothing sent and NO once-only row, so a later setting still sends the notice
            if (recipients.Count == 0) continue;
            await notifier.NotifyAsync(new NotifyRequest(NoticeType, recipients, new Dictionary<string, string> { ["record"] = r.Title, ["hours"] = hours.ToString(CultureInfo.InvariantCulture) },
                "pack_record", r.Id, $"hcf_internal_limit:{r.Id:D}"), ct);
            await audit.WriteAsync(new AuditEntry(HcfR2Events.InternalLimitPassed, "pack_record", r.Id, null,
                new { internal_limit_hours = hours, elapsed_seconds = e.ElapsedSeconds, recipients = recipients.Count }, null, SiteId: r.SiteId), ct);
            sent++;
        }

        return sent;
    }

    private Task<IReadOnlyList<Guid>> RecipientsAsync(Guid siteId, DateTimeOffset now, CancellationToken ct) =>
        NamedRoleRecipients.HoldersAsync(db, pack.PackCode, siteId, "healthcare.escalation_roles", now, ct, evaluator);

    /// <summary>
    /// Review fix (FX3-3): the pack in force at the site: the site's own switch row wins over the organization's (a site switched off is off), and
    /// a row counts only between its effective dates (the PackSwitchInForce rule of the switch's business date).
    /// </summary>
    private async Task<bool> PackOnAsync(Guid packId, Guid siteId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var rows = await db.Set<PackSwitch>().AsNoTracking().Where(s => s.PackId == packId && (s.SiteId == siteId || s.SiteId == null)
            && s.EffectiveFrom <= now && (s.EffectiveTo == null || s.EffectiveTo > now)).Select(s => new { s.SiteId, s.State, s.EffectiveFrom }).ToListAsync(ct);
        var site = rows.Where(r => r.SiteId == siteId).OrderByDescending(r => r.EffectiveFrom).FirstOrDefault();
        var org = rows.Where(r => r.SiteId == null).OrderByDescending(r => r.EffectiveFrom).FirstOrDefault();
        return (site?.State ?? org?.State) == "on";
    }
}

/// <summary>
/// Run 13b R2 (HCF-20, HCF-26): the active holders (assignment in force) of the roles a list setting names at the site (role template codes or
/// role names; a JSON list, or comma-separated text); nobody when unset or empty (a fact shown, never a default audience).
/// </summary>
public static class NamedRoleRecipients
{
    /// <summary>Review fix (FX2-C): only holders who may view the subject's area at the site are told (healthcare for a record; requests for a request).</summary>
    private static async Task<List<Guid>> ViewersAsync(List<Guid> users, Guid siteId, Wrenchwell.Modules.Access.Contracts.IAccessEvaluator evaluator, string area, CancellationToken ct)
    {
        var result = new List<Guid>();
        foreach (var u in users)
            if ((await evaluator.ForUserAsync(u, null, ct)).HasForSite(area, Wrenchwell.Modules.Access.Contracts.Actions.View, siteId))
                result.Add(u);
        return result;
    }

    public static IReadOnlyList<string> Names(System.Text.Json.Nodes.JsonNode? value) => value switch
    {
        System.Text.Json.Nodes.JsonArray a => [.. a.Select(x => x?.ToString().Trim().ToLowerInvariant()).OfType<string>().Where(t => t.Length > 0)],
        System.Text.Json.Nodes.JsonValue v when v.TryGetValue<string>(out var text) =>
            [.. text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(n => n.ToLowerInvariant())],
        _ => [],
    };

    public static async Task<IReadOnlyList<Guid>> HoldersAsync(AppDbContext db, string packCode, Guid siteId, string key, DateTimeOffset now, CancellationToken ct,
        Wrenchwell.Modules.Access.Contracts.IAccessEvaluator? evaluator = null, string? viewArea = null)
    {
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleAsync(ct);
        var value = await PackSettingReads.ResolveAsync(db, packCode, siteId, key, SiteDateMath.ToSiteLocalDate(now, zone), ct);
        var names = Names(value.Value).ToList();
        if (names.Count == 0) return [];
        var holders = await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                      join role in db.Set<Role>().AsNoTracking() on ra.RoleId equals role.Id
                      join u in db.Set<AppUser>().AsNoTracking() on ra.UserId equals u.Id
                      join sc in db.Set<SiteScope>().AsNoTracking() on ra.SiteScopeId equals sc.Id
                      where (names.Contains(role.NameNormalized) || (role.TemplateCode != null && names.Contains(role.TemplateCode))) && role.Status == "active"
                            && u.Status == "active" && u.Id != SystemActor.Id && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                            // review fix (FX2-C): the assignment of the NAMED role covers the record's site (all sites, or this site in its scope)
                            && (sc.AppliesToAll || db.Set<SiteScopeSite>().Any(x => x.SiteScopeId == sc.Id && x.SiteId == siteId))
                      select u.Id).Distinct().OrderBy(x => x).ToListAsync(ct);
        return evaluator is null ? holders : await ViewersAsync(holders, siteId, evaluator, viewArea ?? Wrenchwell.Modules.Access.Contracts.Areas.Healthcare, ct);
    }
}
