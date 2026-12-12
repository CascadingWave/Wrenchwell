using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 9 R3 identity attestations (PEN-23-AC1 to AC3, AC5, AC6): an administrator records how and when a person's identity was verified (a
/// method of the "Identity verification method" list); never self-made (the database CHECK backs the 422); revoked once with a reason, never
/// edited or deleted. A slot rule with require_identity_attestation refuses a signer without an unrevoked attestation (RecordSignatureService).
/// </summary>
public sealed class IdentityAttestationService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock)
{
    public const string Entity = "Identity attestation";
    private const string MethodList = "identity verification method";

    public async Task<IReadOnlyList<AttestationView>> ListAsync(Guid userId, CancellationToken ct = default)
    {
        await EnsureUserAsync(userId, ct);
        var rows = await db.Set<UserIdentityAttestation>().AsNoTracking().Where(a => a.UserId == userId).OrderByDescending(a => a.CreatedAt).ToListAsync(ct);
        return await ViewsAsync(rows, ct);
    }

    public async Task<AttestationView> RecordAsync(Guid userId, RecordAttestation req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can attest an identity.");
        await EnsureUserAsync(userId, ct);
        if (userId == actor.ActorId) throw new CodedException(422, IdentityR3Codes.VerifierMustDiffer, "Another administrator must verify your identity.");
        var method = req.MethodCode?.Trim();
        if (string.IsNullOrEmpty(method) || !(await MethodsAsync(ct)).ContainsKey(method))
            throw new CodedException(422, IdentityR3Codes.MethodUnknown, "Choose a method from the Identity verification method list.");
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        if (req.VerifiedOn is not { } on) throw new ValidationException("verifiedOn", "Give the date the identity was verified.");
        if (on > today) throw new ValidationException("verifiedOn", "The verification date cannot be in the future.");
        var note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();
        if (note is { Length: > 1000 }) throw new ValidationException("note", "Keep the note to 1000 characters.");
        var row = new UserIdentityAttestation { Id = Ids.New(), UserId = userId, MethodCode = method, VerifiedByUserId = actor.ActorId, VerifiedOn = on, Note = note };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(IdentityR3Events.AttestationRecorded, IdentityR3EntityTypes.Attestation, row.Id, null,
            new { user_id = userId, method_code = method, verified_by_user_id = actor.ActorId, verified_on = on }), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    public async Task<AttestationView> RevokeAsync(Guid userId, Guid id, RevokeAttestation req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can revoke an attestation.");
        await EnsureUserAsync(userId, ct);
        var row = await db.Set<UserIdentityAttestation>().SingleOrDefaultAsync(a => a.Id == id && a.UserId == userId, ct) ?? throw new NotFoundException(Entity);
        if (row.RevokedAt is not null) throw new ConflictException("This attestation is already revoked.");
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < 3 || reason.Length > 1000) throw new ValidationException("reason", "Say why, in 3 to 1000 characters.");
        row.RevokedAt = clock.UtcNow;
        row.RevokedBy = actor.ActorId;
        row.RevokedReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(IdentityR3Events.AttestationRevoked, IdentityR3EntityTypes.Attestation, row.Id, new { revoked = false },
            new { user_id = userId, revoked = true }, reason), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    private async Task EnsureUserAsync(Guid userId, CancellationToken ct)
    {
        if (userId == SystemActor.Id || !await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == userId, ct)) throw new NotFoundException("User");
    }

    private async Task<Dictionary<string, string>> MethodsAsync(CancellationToken ct) =>
        (await (from v in db.Set<ConfigListValue>().AsNoTracking()
                join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                where l.NameNormalized == MethodList && v.Active
                select new { v.Code, v.Label }).ToListAsync(ct)).GroupBy(v => v.Code).ToDictionary(g => g.Key, g => g.First().Label, StringComparer.Ordinal);

    private async Task<List<AttestationView>> ViewsAsync(IReadOnlyList<UserIdentityAttestation> rows, CancellationToken ct)
    {
        var methods = await MethodsAsync(ct);
        var ids = rows.Select(r => r.VerifiedByUserId).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return [.. rows.Select(r => new AttestationView(r.Id, r.UserId, r.MethodCode, methods.GetValueOrDefault(r.MethodCode), r.VerifiedByUserId, names.GetValueOrDefault(r.VerifiedByUserId),
            r.VerifiedOn, r.Note, r.CreatedAt, r.RevokedAt, r.RevokedBy, r.RevokedReason))];
    }
}

/// <summary>
/// Run 9 R3 security contact (PEN-23-AC4, AC5): the role whose active holders receive the security alerts (account locked, signature failures,
/// unauthorized use) together with the administrators, never instead of them. Null = administrators only. Audited.
/// </summary>
public sealed class SecurityContactService(AppDbContext db, IAuditWriter audit)
{
    public async Task<SecurityContactView> GetAsync(CancellationToken ct = default)
    {
        var roleId = await db.Set<TenantConfiguration>().AsNoTracking().Select(c => c.SecurityContactRoleId).SingleOrDefaultAsync(ct);
        var name = roleId is { } r ? await db.Set<Role>().AsNoTracking().Where(x => x.Id == r).Select(x => x.Name).SingleOrDefaultAsync(ct) : null;
        return new SecurityContactView(roleId, name);
    }

    public async Task<SecurityContactView> SetAsync(SetSecurityContact req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (req.RoleId is { } roleId && !await db.Set<Role>().AsNoTracking().AnyAsync(r => r.Id == roleId && r.Status == "active", ct)) throw new NotFoundException("Role");
        var config = await db.Set<TenantConfiguration>().SingleAsync(ct);
        var old = config.SecurityContactRoleId;
        config.SecurityContactRoleId = req.RoleId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(IdentityR3Events.SecurityContactChanged, IdentityR3EntityTypes.TenantConfiguration, config.Id,
            new { security_contact_role_id = old }, new { security_contact_role_id = req.RoleId }), ct);
        return await GetAsync(ct);
    }
}

/// <summary>
/// Run 9 R3 unauthorized-use alert (PEN-23-AC4): when a person's denials of sensitive actions (sign, approve) reach the rule count within the
/// rule window (rule set platform.security_defaults), one security.alert.unauthorized_use row is written and the administrators and the
/// security contact are told (security.unauthorized_use); at most one alert per person per window.
/// </summary>
public sealed class SecurityAlerts(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, RuleLookup rules, INotifier notifier) : ISecurityAlerts
{
    private static readonly string[] SensitiveActions = [Actions.Sign, Actions.Approve];

    public async Task OnDeniedAsync(string permission, CancellationToken ct = default)
    {
        if (actor.ActorKind != ActorKind.User || !SensitiveActions.Any(a => permission.EndsWith("." + a, StringComparison.Ordinal))) return;
        var count = await rules.IntAsync(RuleSets.Security, SecurityAlertRules.Count, ct);
        var minutes = await rules.IntAsync(RuleSets.Security, SecurityAlertRules.WindowMinutes, ct);
        var now = clock.UtcNow;
        var from = now.AddMinutes(-minutes);
        var me = actor.ActorId;
        var sensitive = SensitiveActions.Select(a => "%." + a).ToArray();
        var denials = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM audit.audit_event
            WHERE action = {SecurityActions.AccessDenied} AND actor_id = {me} AND occurred_at >= {from} AND (new_value ->> 'permission') LIKE ANY ({sensitive})
            """).SingleAsync(ct);
        if (denials < count) return;
        if (await db.Set<AuditEvent>().AsNoTracking().AnyAsync(e => e.Action == IdentityR3Events.UnauthorizedUse && e.ActorId == me && e.OccurredAt >= from, ct)) return;
        await audit.WriteAsync(new AuditEntry(IdentityR3Events.UnauthorizedUse, "app_user", me, null,
            new { user_id = me, denials, window_minutes = minutes, permission }), ct);
        await notifier.NotifyAdministratorsAsync(NotificationTypes.SecurityUnauthorizedUse,
            new Dictionary<string, string>
            {
                ["name"] = actor.ActorName, ["count"] = denials.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["minutes"] = minutes.ToString(System.Globalization.CultureInfo.InvariantCulture), ["permission"] = permission,
            }, "app_user", me, $"{NotificationTypes.SecurityUnauthorizedUse}:{me:N}:{now.ToUnixTimeSeconds()}", ct);
    }
}

/// <summary>
/// Run 9 R3 sign-only accounts (PEN-25, K526, D10): a named person from outside invited to sign one slot of one record type, with a mandatory
/// expiry no later than the slot rule's sign_only_max_days from now; one app.external_account row of kind sign_only. The person accepts the
/// invitation and enrols an authenticator; the role "Sign-only signer" grants pack_records view and sign, and its assignment ends at the expiry
/// (so access ends even if the Worker job is late, RS-5); sign-in is also refused once the account is expired. Records: only those with a slot
/// assigned to the person. Every sign-only signing asks the password and the code. Expiry (the Worker job) and deactivation deactivate the
/// user and end the sessions; nothing is deleted. No anonymous link exists.
/// </summary>
public sealed class SignOnlyAccountService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, UserService users, RoleService roles,
    Wrenchwell.Modules.Retention.Contracts.IRecordTypeSignatureLevel levels, Wrenchwell.Modules.Config.Contracts.RegulatedRecordsPack regulatedRecords)
{
    public const string Entity = "Sign-only account";
    public const string RoleName = "Sign-only signer";
    private static readonly string[] RolePermissions = [$"{Areas.PackRecords}.{Actions.View}", $"{Areas.PackRecords}.{Actions.Sign}"];

    /// <summary>Run 9 Gate 4 S6: the only permissions the system-managed role holds (RoleService refuses any other set and every edit).</summary>
    public static IReadOnlyCollection<string> RolePermissionKeys => RolePermissions;

    public async Task<IReadOnlyList<SignOnlyAccountView>> ListAsync(CancellationToken ct = default)
    {
        var rows = await db.Set<ExternalAccount>().AsNoTracking().Where(a => a.Kind == R3Values.SignOnlyKind).OrderByDescending(a => a.CreatedAt).ToListAsync(ct);
        return await ViewsAsync(rows, ct);
    }

    public async Task<SignOnlyAccountView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var row = await db.Set<ExternalAccount>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.Kind == R3Values.SignOnlyKind, ct) ?? throw new NotFoundException(Entity);
        return (await ViewsAsync([row], ct))[0];
    }

    public async Task<SignOnlyAccountView> CreateAsync(CreateSignOnlyAccount req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can invite a sign-only signer.");
        var code = req.RecordTypeCode?.Trim();
        var type = await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(t => t.Code == code && t.PackCode != null, ct) ?? throw new NotFoundException("Record type");
        if (req.SlotNo is not { } slotNo) throw new ValidationException("slotNo", "Choose the slot the person signs.");
        var rule = await db.Set<SignatureSlotRule>().AsNoTracking().SingleOrDefaultAsync(r => r.RecordTypeId == type.Id && r.SlotNo == slotNo && r.EffectiveTo == null, ct);
        if (rule?.SignOnlyMaxDays is not { } maxDays)
            throw new CodedException(422, IdentityR3Codes.SignOnlyNotAllowedForSlot, "This slot cannot be signed by a sign-only account.");
        await EnsureExternalSignerAsync(type.Id, ct); // Run 15 R4 (REC-52, PD14): not for a type at part11 now (422), unless the protected setting allows it
        var now = clock.UtcNow;
        var expires = CheckExpiry(req.ExpiresAt, now, maxDays);

        var roleId = await SignOnlyRoleAsync(ct);
        var invited = await users.InviteAsync(new InviteUserRequest(req.Name ?? string.Empty, req.Email ?? string.Empty, null, roleId, true, null,
            $"Sign-only signer of {type.Code} slot {slotNo} until {expires:yyyy-MM-dd HH:mm} UTC", null), ct);
        await EndRoleAtAsync(invited.UserId, roleId, expires, ct);
        var row = new ExternalAccount
        {
            Id = Ids.New(), UserId = invited.UserId, Kind = R3Values.SignOnlyKind, Status = R3Values.AccountActive, ExpiresAt = expires, RecordTypeId = type.Id, SlotNo = slotNo,
            SlotRuleId = rule.Id,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(IdentityR3Events.SignOnlyCreated, IdentityR3EntityTypes.ExternalAccount, row.Id, null,
            new { user_id = row.UserId, kind = row.Kind, record_type = type.Code, slot_no = slotNo, expires_at = expires, max_days = maxDays }), ct);
        return (await ViewsAsync([row], ct))[0] with { AcceptPath = invited.AcceptPath };
    }

    /// <summary>
    /// Run 15 R4 (REC-52, PD14, RS-4): a sign-only account is not created for a record type whose signature level is part11 today while the
    /// regulated records pack is on for the organization or a site: 422 external_signer_part11_refused, unless the protected setting
    /// regulated_records.allow_external_signers_part11 (organization value) allows it.
    /// </summary>
    private async Task EnsureExternalSignerAsync(Guid typeId, CancellationToken ct)
    {
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var level = await levels.LevelAsync(typeId, today, ct);
        if (level != PolicyAckRules.Part11) return;
        var on = await regulatedRecords.IsOnAnywhereAsync(await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct), ct);
        if (ExternalSignerRule.Refuses(true, level, on, on && await ExternalSignerRule.AllowedAsync(db, null, today, ct)))
            throw new CodedException(422, ExternalSignerRule.Code, ExternalSignerRule.Text);
    }

    public async Task<SignOnlyAccountView> ExtendAsync(Guid id, ExtendSignOnlyAccount req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can extend a sign-only account.");
        var row = await db.Set<ExternalAccount>().SingleOrDefaultAsync(a => a.Id == id && a.Kind == R3Values.SignOnlyKind, ct) ?? throw new NotFoundException(Entity);
        var now = clock.UtcNow;
        if (row.Status != R3Values.AccountActive || row.ExpiresAt <= now) throw new CodedException(422, IdentityR3Codes.SignOnlyExpired, "This account has ended. Invite the person again.");
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < 3 || reason.Length > 1000) throw new ValidationException("reason", "Say why the account is extended.");
        var maxDays = await db.Set<SignatureSlotRule>().AsNoTracking().Where(r => r.Id == row.SlotRuleId).Select(r => r.SignOnlyMaxDays).SingleOrDefaultAsync(ct)
                      ?? throw new CodedException(422, IdentityR3Codes.SignOnlyNotAllowedForSlot, "This slot cannot be signed by a sign-only account.");
        var expires = CheckExpiry(req.ExpiresAt, now, maxDays);
        var old = row.ExpiresAt;
        row.ExpiresAt = expires;
        row.ExtendedCount++;
        row.LastExtensionReason = reason;
        await db.SaveChangesAsync(ct);
        await EndRoleAtAsync(row.UserId, await SignOnlyRoleAsync(ct), expires, ct);
        await audit.WriteAsync(new AuditEntry(IdentityR3Events.SignOnlyExtended, IdentityR3EntityTypes.ExternalAccount, row.Id, new { expires_at = old },
            new { user_id = row.UserId, expires_at = expires, extended_count = row.ExtendedCount }, reason), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    public async Task<SignOnlyAccountView> DeactivateAsync(Guid id, DeactivateSignOnlyAccount req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can deactivate a sign-only account.");
        var row = await db.Set<ExternalAccount>().SingleOrDefaultAsync(a => a.Id == id && a.Kind == R3Values.SignOnlyKind, ct) ?? throw new NotFoundException(Entity);
        if (row.Status != R3Values.AccountActive) throw new ConflictException("This account has already ended.");
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < 3 || reason.Length > 1000) throw new ValidationException("reason", "Say why the account is deactivated.");
        await EndAsync(row, R3Values.AccountDeactivated, reason, IdentityR3Events.SignOnlyDeactivated, ct);
        return (await ViewsAsync([row], ct))[0];
    }

    /// <summary>The Worker job (system actor): every active account whose expiry has passed is expired; idempotent (a second run finds nothing).</summary>
    public async Task<int> ExpireDueAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var due = await db.Set<ExternalAccount>().Where(a => a.Status == R3Values.AccountActive && a.ExpiresAt <= now).ToListAsync(ct);
        foreach (var row in due)
        {
            // Run 9 R4 (PEN-33-AC3, K526): an external_read account ends with its own event and the reason naming its expiry date
            if (row.Kind == R4Values.ExternalReadKind)
                await EndAsync(row, R3Values.AccountExpired, $"Account expired on {row.ExpiresOn:yyyy-MM-dd}", IdentityR4Events.ExternalAccountExpired, ct);
            else
                await EndAsync(row, R3Values.AccountExpired, IdentityR3Codes.SignOnlyExpiredReason, IdentityR3Events.SignOnlyExpired, ct);
        }

        return due.Count;
    }

    /// <summary>The account ends (expired or deactivated, final), its user is deactivated with the reason and the sessions end; never deleted.</summary>
    private async Task EndAsync(ExternalAccount row, string status, string reason, string action, CancellationToken ct)
    {
        var old = row.Status;
        row.Status = status;
        row.DeactivatedAt = clock.UtcNow;
        row.DeactivatedReason = reason;
        await db.SaveChangesAsync(ct);
        var user = await db.Set<AppUser>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == row.UserId, ct);
        if (user is not null && user.Status != "deactivated") await users.DeactivateAsync(user.Id, new DeactivateUserRequest(reason, user.RowVersion), ct);
        await audit.WriteAsync(new AuditEntry(action, IdentityR3EntityTypes.ExternalAccount, row.Id, new { status = old },
            new { user_id = row.UserId, status, reason, expires_at = row.ExpiresAt }, reason), ct);
    }

    private static DateTimeOffset CheckExpiry(DateTimeOffset? expiresAt, DateTimeOffset now, int maxDays)
    {
        if (expiresAt is not { } e) throw new ValidationException("expiresAt", "Give the time the access ends.");
        if (e <= now) throw new ValidationException("expiresAt", "The access must end in the future.");
        if (e > now.AddDays(maxDays)) throw new CodedException(422, IdentityR3Codes.SignOnlyExpiryTooLong, $"A sign-only account for this slot lasts at most {maxDays} days.");
        return e;
    }

    /// <summary>The organization's "Sign-only signer" role (pack_records view and sign only), created once through the role service.</summary>
    private async Task<Guid> SignOnlyRoleAsync(CancellationToken ct)
    {
        var normalized = RoleName.ToLowerInvariant();
        var existing = await db.Set<Role>().AsNoTracking().Where(r => r.NameNormalized == normalized && r.Status == "active").Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
        return existing ?? await roles.SaveAsync(null, new SaveRoleRequest(RoleName, "Run 9 R3 (PEN-25): people from outside who sign one assigned slot (pack records view and sign only).",
            null, RolePermissions, null), ct);
    }

    /// <summary>
    /// RS-5 backstop: the role assignment of the account ends one day after the expiry, so a stopped Worker never leaves the access open. From the
    /// expiry itself sign-in is refused, the records are hidden and a signing is refused by name (signature_account_expired, PEN-25-AC3).
    /// </summary>
    public static readonly TimeSpan RoleBackstop = TimeSpan.FromDays(1);

    private async Task EndRoleAtAsync(Guid userId, Guid roleId, DateTimeOffset expiry, CancellationToken ct)
    {
        var at = expiry + RoleBackstop;
        foreach (var ra in await db.Set<RoleAssignment>().Where(x => x.UserId == userId && x.RoleId == roleId && x.RevokedBy == null).ToListAsync(ct)) ra.EffectiveTo = at;
        await db.SaveChangesAsync(ct);
    }

    private async Task<List<SignOnlyAccountView>> ViewsAsync(IReadOnlyList<ExternalAccount> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.UserId).ToList();
        var people = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => new { u.FullName, u.Email }, ct);
        var typeIds = rows.Where(r => r.RecordTypeId != null).Select(r => r.RecordTypeId!.Value).Distinct().ToList();
        var codes = await db.Set<RecordType>().AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Code, ct);
        return [.. rows.Select(r => new SignOnlyAccountView(r.Id, r.UserId, people.GetValueOrDefault(r.UserId)?.FullName ?? string.Empty, people.GetValueOrDefault(r.UserId)?.Email ?? string.Empty,
            r.Kind, r.Status, r.RecordTypeId is { } t ? codes.GetValueOrDefault(t) : null, r.SlotNo, r.ExpiresAt, r.ExtendedCount, r.LastExtensionReason, r.DeactivatedAt,
            r.DeactivatedReason, r.CreatedAt))];
    }
}
