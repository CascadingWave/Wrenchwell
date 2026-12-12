using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 15 R4 (REC-47, D6, RD5, RS-2; spec Pack D R4 4.1 item 3): the advisory training warning at the grant of a signing permission. It runs
/// after the role assignment is saved and before its audit row, only while the regulated records pack is on at one of the assigned sites (or for
/// the organization) and only for a role holding a permission whose verb is sign (any area) in force now. The person is covered when a
/// qualification of the type "Electronic records and signature training" (the type the pack ships, found by its name) holds today; otherwise one
/// warning is answered and identity.qualification.warning_at_grant is written (entity app_user, the person). The grant is never blocked.
/// </summary>
public sealed class SigningGrantTrainingCheck(AppDbContext db, IClock clock, RegulatedRecordsPack pack, IAuditWriter audit)
{
    public const string Missing = "ers_training_missing";
    public const string Expired = "ers_training_expired";
    public const string Suspended = "ers_training_suspended";
    public const string Revoked = "ers_training_revoked";

    /// <summary>The qualification type code the pack ships (qualification_requirements[].qualification_type.code).</summary>
    public const string TypeCode = "ers_training";

    /// <summary>The type name used when the pinned content names none (the shipped label).</summary>
    public const string DefaultTypeName = "Electronic records and signature training";

    /// <summary>
    /// The warning code of a person's training state on <paramref name="today"/>: null when held (QualificationHolding.Holds), else missing (no
    /// row), revoked, suspended or expired (a past expiry or an ended qualification).
    /// </summary>
    public static string? WarningCode(string? status, DateOnly? endedOn, DateOnly? expiresOn, DateOnly today)
    {
        if (status is null) return Missing;
        if (QualificationHolding.Holds(status, endedOn, expiresOn, today)) return null;
        return status switch
        {
            QualificationHolding.Revoked => Revoked,
            QualificationHolding.Suspended => Suspended,
            _ => Expired,
        };
    }

    /// <summary>The warnings of granting <paramref name="roleId"/> to <paramref name="userId"/> at <paramref name="siteIds"/> (null: all sites); audited.</summary>
    public async Task<IReadOnlyList<GrantWarningView>> CheckAsync(Guid userId, Guid roleId, string roleName, IReadOnlyCollection<Guid>? siteIds, CancellationToken ct) =>
        (await CheckManyAsync([userId], roleId, roleName, siteIds, ct)).GetValueOrDefault(userId) ?? [];

    /// <summary>
    /// Run 16 fix round (OR31): the same check for several people at once (a team grant): the role, the sites, the pack and the type name are read
    /// once and the qualifications of all the people in one query; one warning_at_grant row per warned person, as <see cref="CheckAsync"/>.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<GrantWarningView>>> CheckManyAsync(IReadOnlyCollection<Guid> userIds, Guid roleId, string roleName,
        IReadOnlyCollection<Guid>? siteIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, IReadOnlyList<GrantWarningView>>();
        if (userIds.Count == 0) return result;
        var now = clock.UtcNow;
        var signs = await (from rp in db.Set<RolePermission>().AsNoTracking()
                           join p in db.Set<Permission>().AsNoTracking() on rp.PermissionId equals p.Id
                           where rp.RoleId == roleId && p.Action == "sign" && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                           select rp.Id).AnyAsync(ct);
        if (!signs) return result;
        var sites = siteIds is { Count: > 0 } named ? named.ToList() : await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        if (!await pack.IsOnAnywhereAsync(sites, ct)) return result;

        var typeName = await TypeNameAsync(ct);
        var normalized = typeName.Trim().ToLowerInvariant();
        var today = await BusinessDate.DateOfAsync(db, now, ct);
        var ids = userIds.Distinct().ToList();
        var all = (await (from q in db.Set<Qualification>().AsNoTracking()
                          join t in db.Set<QualificationType>().AsNoTracking() on q.QualificationTypeId equals t.Id
                          where ids.Contains(q.UserId) && t.NameNormalized == normalized
                          select new { q.UserId, q.Status, q.EndedOn, q.ExpiresOn, q.CreatedAt, q.Id }).ToListAsync(ct)).ToLookup(r => r.UserId);
        foreach (var userId in ids)
        {
            var rows = all[userId].ToList();
            if (rows.Any(r => WarningCode(r.Status, r.EndedOn, r.ExpiresOn, today) is null)) continue;
            var latest = rows.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).FirstOrDefault();
            var code = latest is null ? Missing : WarningCode(latest.Status, latest.EndedOn, latest.ExpiresOn, today) ?? Missing;
            var warning = new GrantWarningView(code, typeName, code == Expired ? latest?.ExpiresOn : null);
            await audit.WriteAsync(new AuditEntry(Run15R4IdentityEvents.WarningAtGrant, "app_user", userId, null,
                new { user_id = userId, role_id = roleId, role = roleName, state = code, qualification_type = typeName, expires_on = warning.ExpiresOn, site_ids = siteIds ?? [] }, null), ct);
            result[userId] = [warning];
        }

        return result;
    }

    /// <summary>The training type name the pinned regulated_records content ships (else the default label).</summary>
    private async Task<string> TypeNameAsync(CancellationToken ct)
    {
        var content = await PackSettingReads.ContentAsync(db, RegulatedRecordsPack.Code, null, ct);
        var name = (content?["qualification_requirements"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(q => q["qualification_type"] as JsonObject).FirstOrDefault(t => (string?)t?["code"] == TypeCode)?["name"]?.GetValue<string>();
        return string.IsNullOrWhiteSpace(name) ? DefaultTypeName : name.Trim();
    }
}
