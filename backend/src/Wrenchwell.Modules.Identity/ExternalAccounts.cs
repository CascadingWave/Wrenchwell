using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>Run 13b R4 (HCF-41-AC4): one access log row of an external account.</summary>
public sealed record ExternalAccessLogRow(string RecordType, Guid RecordId, DateTimeOffset At, string Kind);

/// <summary>
/// Run 9 R4 (PEN-33, PEN-31-AC7; K526, D36, K625, PK11): time-limited external read accounts (kind external_read of the one table
/// app.external_account). A named person from outside is invited with a view-only role (every permission of the role is a view), named sites,
/// record types and a record date range, and a mandatory expiry no later than external_account.max_lifetime_days after the grant date. The role
/// assignment ends at the end of the expiry date in the organization's zone (access ends even before the Worker job runs); sign-in is refused
/// from then; the job expires the account and deactivates the user (never deleted). An extension is an audited administrator action on the same
/// account and user, with a reason and a new expiry within the rule maximum from the day of the extension; extending an expired account
/// reactivates it (K625, the only way back from expired).
/// </summary>
public sealed class ExternalAccountService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, RuleLookup rules, UserService users,
    Wrenchwell.Modules.Access.Contracts.IAccessEvaluator access)
{
    public const string Entity = "External account";
    private const int ReasonMin = 3;
    private const int ReasonMax = 1000;

    public async Task<IReadOnlyList<ExternalAccountView>> ListAsync(string? kind, CancellationToken ct = default)
    {
        var q = db.Set<ExternalAccount>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(a => a.Kind == kind.Trim());
        var rows = await q.OrderByDescending(a => a.CreatedAt).ThenBy(a => a.Id).Take(500).ToListAsync(ct);
        return await ViewsAsync(rows, ct);
    }

    public async Task<ExternalAccountView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var row = await db.Set<ExternalAccount>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException(Entity);
        return (await ViewsAsync([row], ct))[0];
    }

    public async Task<ExternalAccountView> CreateAsync(CreateExternalAccount req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can invite an external account.");
        var sites = (req.SiteIds ?? []).Where(s => s != Guid.Empty).Distinct().ToArray();
        if (sites.Length == 0) throw new CodedException(422, IdentityR4Codes.ExternalAccountInvalid, "Choose at least one site.");
        if (await db.Set<Site>().AsNoTracking().CountAsync(s => sites.Contains(s.Id), ct) != sites.Length) throw new ValidationException("siteIds", "One of the sites was not found.");
        var types = (req.RecordTypeCodes ?? []).Select(c => c?.Trim() ?? string.Empty).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        if (types.Length == 0) throw new CodedException(422, IdentityR4Codes.ExternalAccountInvalid, "Choose at least one record type.");
        var known = await db.Set<RecordType>().AsNoTracking().Where(t => types.Contains(t.Code) && t.PackCode != null).Select(t => t.Code).ToListAsync(ct);
        if (known.Count != types.Length) throw new CodedException(422, IdentityR4Codes.ExternalAccountInvalid, "One of the record types is not a pack record type.");
        if (req.DateFrom is not { } from || req.DateTo is not { } to) throw new CodedException(422, IdentityR4Codes.ExternalAccountInvalid, "Give the record date range (from and to).");
        if (to < from) throw new CodedException(422, IdentityR4Codes.ExternalAccountInvalid, "The record date range ends before it starts.");
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var expiresOn = await ExpiryAsync(req.ExpiresOn, today, null, ct);
        if (req.RoleId is not { } roleId || roleId == Guid.Empty) throw new ValidationException("roleId", "Choose the view-only role.");
        if (!await db.Set<Role>().AsNoTracking().AnyAsync(r => r.Id == roleId && r.Status == "active", ct)) throw new ValidationException("roleId", "Choose an active role.");
        await EnsureReadOnlyAsync(db, roleId, clock.UtcNow, ct);

        var expiresAt = await EndOfDayAsync(expiresOn, ct);
        var invited = await users.InviteAsync(new InviteUserRequest(req.Name ?? string.Empty, req.Email ?? string.Empty, null, roleId, false, sites,
            $"External read account until {expiresOn:yyyy-MM-dd}", null), ct);
        await EndRoleAtAsync(invited.UserId, roleId, expiresAt, ct);
        var row = new ExternalAccount
        {
            Id = Ids.New(), UserId = invited.UserId, Kind = R4Values.ExternalReadKind, Status = R3Values.AccountActive, ExpiresAt = expiresAt, ExpiresOn = expiresOn, RoleId = roleId,
            SiteIds = sites, RecordTypeCodes = types, DateFrom = from, DateTo = to,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(IdentityR4Events.ExternalAccountCreated, IdentityR4EntityTypes.ExternalAccount, row.Id, null,
            new
            {
                user_id = row.UserId, kind = row.Kind, role_id = roleId, site_ids = sites, record_type_codes = types, date_from = from, date_to = to, expires_on = expiresOn,
                expires_at = expiresAt,
            }), ct);
        return (await ViewsAsync([row], ct))[0] with { AcceptPath = invited.AcceptPath };
    }

    /// <summary>Run 13b R4 (HCF-41-AC4, HR26): the event name of a read of an external account's access log.</summary>
    public const string AccessLogReadEvent = "identity.externalaccount.accesslog.read";

    /// <summary>
    /// Run 13b R4 (HCF-41-AC4, HR26, spec 2.7): the access log of an external account: the audit rows the account's person wrote (what it read and
    /// did: record type, record id, instant, kind), newest first, bounded to the last 2,000 rows (no new table; the rows are kept as audit rows
    /// are, never purged). The read itself is audited. A foreign or unknown account id is the unknown-id 404.
    /// </summary>
    public async Task<IReadOnlyList<ExternalAccessLogRow>> AccessLogAsync(Guid id, CancellationToken ct = default)
    {
        var account = await db.Set<ExternalAccount>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException(Entity);
        // Gate 4 fix (CSE-3, RS): users.administer AT EVERY ONE of the account's sites (all sites for an account named with none); otherwise the
        // account reads as unknown (404), so a site-limited administrator never reads another site's access trail
        var granted = await access.ForUserAsync(actor.ActorId, null, ct);
        var sites = account.SiteIds ?? [];
        var covers = sites.Length == 0
            ? granted.SitesFor($"{Wrenchwell.Modules.Access.Contracts.Areas.Users}.{Wrenchwell.Modules.Access.Contracts.Actions.Administer}")?.AllSites == true
            : sites.All(s => granted.HasForSite(Wrenchwell.Modules.Access.Contracts.Areas.Users, Wrenchwell.Modules.Access.Contracts.Actions.Administer, s));
        if (!covers) throw new NotFoundException(Entity);
        var rows = await db.Set<AuditEvent>().AsNoTracking().Where(e => e.ActorId == account.UserId).OrderByDescending(e => e.Seq).Take(2000)
            .Select(e => new { e.EntityType, e.EntityId, e.OccurredAt, e.Action, e.NewValue }).ToListAsync(ct);
        await audit.WriteAsync(new AuditEntry(AccessLogReadEvent, "external_account", account.Id, null, new { account_user_id = account.UserId, rows = rows.Count }, null), ct);
        return [.. rows.Select(r => new ExternalAccessLogRow(RecordTypeOf(r.NewValue) ?? r.EntityType, r.EntityId, r.OccurredAt, r.Action))];
    }

    private static string? RecordTypeOf(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload) || !payload.Contains("record_type", StringComparison.Ordinal)) return null;
        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(payload)?["record_type"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public async Task<ExternalAccountView> ExtendAsync(Guid id, ExtendExternalAccount req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can extend an external account.");
        var row = await db.Set<ExternalAccount>().SingleOrDefaultAsync(a => a.Id == id && a.Kind == R4Values.ExternalReadKind, ct) ?? throw new NotFoundException(Entity);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "Send the row version you read.");
        if (rv != row.RowVersion) throw QualificationRequirementService.Concurrent();
        if (row.Status == R3Values.AccountDeactivated) throw new CodedException(409, IdentityR4Codes.ExternalAccountEnded, "This account was deactivated. Invite the person again.");
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < ReasonMin) throw new CodedException(422, IdentityR4Codes.ReasonRequired, "Say why the account is extended.");
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var expiresOn = await ExpiryAsync(req.NewExpiresOn, today, row.ExpiresOn, ct);
        var expiresAt = await EndOfDayAsync(expiresOn, ct);
        var oldOn = row.ExpiresOn;
        var oldStatus = row.Status;
        var reactivate = row.Status == R3Values.AccountExpired;
        row.ExpiresOn = expiresOn;
        row.ExpiresAt = expiresAt;
        row.ExtendedCount++;
        row.LastExtensionReason = reason;
        if (reactivate) row.Status = R3Values.AccountActive; // K625: the trigger lets an extension bring an expired external_read account back
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw QualificationRequirementService.Concurrent();
        }

        await EndRoleAtAsync(row.UserId, row.RoleId, expiresAt, ct);
        if (reactivate || await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == row.UserId && u.Status == "deactivated", ct))
        {
            var user = await db.Set<AppUser>().AsNoTracking().SingleAsync(u => u.Id == row.UserId, ct);
            if (user.Status == "deactivated") await users.ReactivateAsync(user.Id, new DeactivateUserRequest(reason, user.RowVersion), ct);
        }

        await audit.WriteAsync(new AuditEntry(IdentityR4Events.ExternalAccountExtended, IdentityR4EntityTypes.ExternalAccount, row.Id,
            new { expires_on = oldOn, status = oldStatus },
            new { user_id = row.UserId, expires_on = expiresOn, expires_at = expiresAt, extension_count = row.ExtendedCount, status = row.Status, reactivated = reactivate }, reason), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    /// <summary>PEN-33-AC2: a role whose every permission is a view (any area); otherwise 422 naming the permissions to remove.</summary>
    public static async Task EnsureReadOnlyAsync(AppDbContext db, Guid roleId, DateTimeOffset now, CancellationToken ct)
    {
        var held = await (from rp in db.Set<RolePermission>().AsNoTracking()
                          join p in db.Set<Permission>().AsNoTracking() on rp.PermissionId equals p.Id
                          where rp.RoleId == roleId && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                          select new { p.Area, p.Action }).ToListAsync(ct);
        var wider = held.Where(p => p.Action != ExternalAccess.ReadOnlyVerb).Select(p => $"{p.Area}.{p.Action}").Distinct().Order(StringComparer.Ordinal).ToList();
        if (wider.Count > 0)
            throw new CodedException(422, IdentityR4Codes.RoleNotReadOnly, $"An external account can only hold view access. Remove: {string.Join(", ", wider)}.");
    }

    /// <summary>The expiry date: given, after today (and after the current expiry when extending), at most the rule maximum after today.</summary>
    [RuleGoverned] // platform.identity_defaults / external_account.max_lifetime_days
    private async Task<DateOnly> ExpiryAsync(DateOnly? requested, DateOnly today, DateOnly? current, CancellationToken ct)
    {
        if (requested is not { } on) throw Refused(IdentityR4Codes.ExternalAccountInvalid, "Give the date the access ends.");
        if (on <= today) throw Refused(IdentityR4Codes.ExternalAccountInvalid, "The access must end after today.");
        if (current is { } c && on <= c) throw Refused(IdentityR4Codes.ExternalAccountInvalid, $"Choose a date after the current end, {c:yyyy-MM-dd}.");
        var max = await rules.IntAsync(ExternalAccountRules.Set, ExternalAccountRules.MaxLifetimeDays, ct);
        var latest = today.AddDays(max);
        if (on > latest)
            throw Refused(IdentityR4Codes.LifetimeExceeded, $"An external account can last at most {max} days. The latest allowed date is {latest:yyyy-MM-dd}.");
        return on;
    }

    /// <summary>A 422 refusal of an external account request (outside the [RuleGoverned] member so its status code is not a rule literal).</summary>
    private static CodedException Refused(string code, string text) => new(422, code, text);

    /// <summary>The first instant after the expiry date in the organization's time zone (the end of that day).</summary>
    private async Task<DateTimeOffset> EndOfDayAsync(DateOnly day, CancellationToken ct)
    {
        var next = day.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        return await db.Database.SqlQuery<DateTimeOffset>(
            $"SELECT ({next}::date::timestamp AT TIME ZONE o.default_time_zone) AS \"Value\" FROM platform.organization o WHERE o.id = {org}").SingleAsync(ct);
    }

    /// <summary>
    /// The account's role assignment ends at the expiry instant (RS-5: access ends even if the Worker job is late). Run 9 R4-FIX2 R4-4: only the
    /// assignments of the account's own role (as the sign-only sibling, IdentityR3); another role the person holds keeps its own end.
    /// </summary>
    private async Task EndRoleAtAsync(Guid userId, Guid? roleId, DateTimeOffset at, CancellationToken ct)
    {
        if (roleId is not { } role) return;
        foreach (var ra in await db.Set<RoleAssignment>().Where(x => x.UserId == userId && x.RoleId == role && x.RevokedBy == null).ToListAsync(ct)) ra.EffectiveTo = at;
        await db.SaveChangesAsync(ct);
    }

    private async Task<List<ExternalAccountView>> ViewsAsync(IReadOnlyList<ExternalAccount> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.UserId).ToList();
        var people = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => new { u.FullName, u.Email }, ct);
        var roleIds = rows.Where(r => r.RoleId != null).Select(r => r.RoleId!.Value).Distinct().ToList();
        var roles = await db.Set<Role>().AsNoTracking().Where(r => roleIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        return [.. rows.Select(r => new ExternalAccountView(r.Id, r.UserId, people.GetValueOrDefault(r.UserId)?.FullName ?? string.Empty, people.GetValueOrDefault(r.UserId)?.Email ?? string.Empty,
            r.Kind, r.Status, r.RoleId, r.RoleId is { } rid ? roles.GetValueOrDefault(rid) : null, r.SiteIds ?? [], r.RecordTypeCodes ?? [], r.DateFrom, r.DateTo, r.ExpiresOn, r.ExpiresAt,
            r.ExtendedCount, r.LastExtensionReason, r.DeactivatedAt, r.DeactivatedReason, r.CreatedAt, r.RowVersion))];
    }
}
