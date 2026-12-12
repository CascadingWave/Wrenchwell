using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using SignInResult = Wrenchwell.Modules.Identity.Contracts.SignInResult;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

public sealed class IdentityOptions
{
    public const string Section = "Identity";

    /// <summary>Organization code used when the sign-in route names none (single-organization installations).</summary>
    public string? DefaultOrganization { get; set; }

    public string Issuer { get; set; } = "Wrenchwell";
}

/// <summary>
/// Local sign-in (PLT-13): organization resolved first (route or configured default, PDM "before authentication"),
/// user looked up under RLS, password verified, lockout with progressive delay, TOTP second factor, server-side session.
/// The same generic failure is returned for unknown accounts, deactivated users and wrong passwords.
/// </summary>
public sealed class SignInService(
    AppDbContext db,
    ActorContext actor,
    IAuditWriter audit,
    IClock clock,
    RuleLookup rules,
    IDataProtectionProvider protection,
    Microsoft.Extensions.Options.IOptions<IdentityOptions> options,
    Wrenchwell.Modules.Notifications.Contracts.INotifier notifier,
    IpAllowListService ipAllow)
{
    private static readonly PasswordHasher<object> Hasher = new();
    private readonly ITimeLimitedDataProtector _tickets = protection.CreateProtector("ww.signin.ticket").ToTimeLimitedDataProtector();

    public async Task<(Guid Id, string Name, string Status)?> ResolveOrganizationAsync(string? code, CancellationToken ct = default)
    {
        var c = string.IsNullOrWhiteSpace(code) ? options.Value.DefaultOrganization : code.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(c)) return null;
        using var _ = db.UnscopedRegistryRead();
        var org = await db.Set<Organization>().Where(o => o.Code == c).Select(o => new { o.Id, o.Name, o.Status }).SingleOrDefaultAsync(ct);
        return org is null ? null : (org.Id, org.Name, org.Status);
    }

    public async Task<SignInResult> SignInAsync(SignInRequest req, IPAddress? source, CancellationToken ct = default)
    {
        var org = await ResolveOrganizationAsync(req.Organization, ct);
        if (org is null) return new SignInResult("failed");
        if (org.Value.Status != "active") return new SignInResult("org_inactive");

        await db.BeginTenantScopeAsync(org.Value.Id, ct);
        try
        {
            var result = await SignInInScopeAsync(org.Value.Id, req, source, ct);
            await db.CommitTenantScopeAsync(ct);
            return result;
        }
        catch
        {
            await db.RollbackTenantScopeAsync(ct);
            throw;
        }
    }

    private async Task<SignInResult> SignInInScopeAsync(Guid orgId, SignInRequest req, IPAddress? source, CancellationToken ct)
    {
        actor.OrgId = orgId;
        actor.SourceAddress = source;
        actor.Source = "ui";
        var email = (req.Email ?? string.Empty).Trim().ToLowerInvariant();
        var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.EmailNormalized == email && u.Status == "active", ct);
        // Run 9 R3 (K526, RS-5): a sign-only account whose expiry passed signs in no more, even before the Worker job deactivates it
        if (user is not null && await ExternalAccessEndedAsync(user.Id, ct)) user = null;
        var credential = user is null ? null : await db.Set<Credential>().SingleOrDefaultAsync(c => c.UserId == user.Id, ct);
        if (user is null || credential is null)
        {
            Hasher.VerifyHashedPassword(new object(), DummyHash, req.Password ?? string.Empty); // equal timing
            await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "sign_in", Guid.Empty, null, new { reason = "unknown_or_inactive" }), ct);
            return new SignInResult("failed");
        }

        SetActor(user);
        var now = clock.UtcNow;
        if (credential.LockedUntil is { } locked && locked > now)
        {
            await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "app_user", user.Id, null, new { reason = "locked" }), ct);
            return new SignInResult("locked", LockedUntil: locked);
        }

        var verify = Hasher.VerifyHashedPassword(user, credential.PasswordVerifier, req.Password ?? string.Empty);
        if (verify == PasswordVerificationResult.Failed)
        {
            return await RegisterFailureAsync(user, credential, "wrong_password", ct);
        }

        if (verify == PasswordVerificationResult.SuccessRehashNeeded) credential.PasswordVerifier = Hasher.HashPassword(user, req.Password!);
        credential.FailedAttempts = 0;
        credential.LockedUntil = null;
        await db.SaveChangesAsync(ct);

        // PLT-19 AC3/AC4: outside the person's (or their team's) address ranges the answer is the generic failure, audited
        if (!await ipAllow.IsAllowedAsync(user.Id, source, ct))
        {
            await audit.WriteAsync(new AuditEntry(IdentityActions.IpDenied, "app_user", user.Id, null, new { path = "password", address = source?.ToString() }), ct);
            return new SignInResult("failed");
        }

        // C-02: any verified active second factor counts (authenticator app or passkey)
        var kinds = await db.Set<MfaFactor>().Where(f => f.UserId == user.Id && f.Active && f.VerifiedAt != null).Select(f => f.Kind).Distinct().ToListAsync(ct);
        var hasFactor = kinds.Count > 0;

        // PLT-12 AC4 (R6d): with the Regulated records pack on and an aging value set, a password past its age signs nobody
        // in; the person sets a new one (with their second factor when they have one) and then signs in again with it
        if (credential.MustChange || await PasswordAgedAsync(credential, ct))
        {
            await audit.WriteAsync(new AuditEntry(SecurityActions.PasswordExpired, "app_user", user.Id, null, new { password_set_at = credential.PasswordSetAt, must_change = credential.MustChange }), ct);
            return new SignInResult("password_expired", Ticket(orgId, user.Id, PasswordChangeTicket), NeedsCode: hasFactor) { Reason = credential.MustChange ? "must_change" : null };
        }

        var shared = req.SharedDevice == true; // R4b F62: carried through the second step to the session
        if (hasFactor) return new SignInResult("mfa_required", Ticket(orgId, user.Id, "mfa", shared), Methods: await MethodsAsync(user.Id, kinds, ct));

        // PLT-53 AC8: the operator and driver MFA exemption applies to the badge path only (BadgeService); a password
        // sign-in by an operator is treated like any staff sign-in (round R5 fix: the exemption used to apply here too)
        // Run 13b R4 (HCF-41-AC7, F1515, RS-11): an external_read account needs an enrolled factor whatever the organization rule (code rule)
        var mfaRequired = await rules.BoolAsync(RuleSets.Security, "mfa.required_for_staff", ct) || await IsExternalReadAccountAsync(user.Id, ct);
        if (mfaRequired) return new SignInResult("mfa_enrolment_required", Ticket(orgId, user.Id, "enrol", shared));

        return new SignInResult("signed_in", Session: await IssueSessionAsync(user, "staff", source, ct, sharedDevice: shared));
    }

    public async Task<SignInResult> VerifyMfaAsync(MfaVerifyRequest req, IPAddress? source, CancellationToken ct = default)
    {
        var (orgId, userId) = ReadTicket(req.Ticket, "mfa") ?? throw new UnauthenticatedException("The sign-in step expired. Start again.");
        await db.BeginTenantScopeAsync(orgId, ct);
        try
        {
            actor.OrgId = orgId;
            actor.SourceAddress = source;
            var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == userId && u.Status == "active", ct) ?? throw new UnauthenticatedException();
            SetActor(user);
            var credential = await db.Set<Credential>().SingleAsync(c => c.UserId == user.Id, ct);
            if (credential.LockedUntil is { } locked && locked > clock.UtcNow)
            {
                await db.CommitTenantScopeAsync(ct);
                return new SignInResult("locked", LockedUntil: locked);
            }

            bool ok;
            if (!string.IsNullOrWhiteSpace(req.RecoveryCode))
            {
                ok = await UseRecoveryCodeAsync(user, req.RecoveryCode, ct);
            }
            else
            {
                ok = await VerifyTotpAsync(user.Id, req.Code ?? string.Empty, ct);
            }

            SignInResult result;
            if (!ok)
            {
                await audit.WriteAsync(new AuditEntry(SecurityActions.MfaFailed, "app_user", user.Id), ct);
                result = await RegisterFailureAsync(user, credential, "wrong_code", ct);
                if (result.Status == "failed") result = result with { Ticket = req.Ticket };
            }
            else
            {
                credential.FailedAttempts = 0;
                await db.SaveChangesAsync(ct);
                result = new SignInResult("signed_in", Session: await IssueSessionAsync(user, "staff", source, ct, sharedDevice: TicketShared(req.Ticket)));
            }

            await db.CommitTenantScopeAsync(ct);
            return result;
        }
        catch
        {
            await db.RollbackTenantScopeAsync(ct);
            throw;
        }
    }

    private const string PasswordChangeTicket = "pwchange";

    /// <summary>
    /// PLT-12 AC4 as amended by AM-05 (Run 9 R3, D39, K524): password aging is active whenever the organization has set an aging value, pack on
    /// or off; a pack whose content declares a default (the Regulated records pack) only supplies the value at switch-on when it is unset.
    /// (Before AM-05 the value was ignored while the Regulated records pack was off.)
    /// </summary>
    private async Task<bool> PasswordAgedAsync(Credential credential, CancellationToken ct)
    {
        var days = await db.Set<TenantConfiguration>().Select(c => c.PasswordAgingDays).SingleAsync(ct);
        if (days is not { } d) return false;
        // Run 15 R3 (REC-31, F1649): the approved periodic credential review mode replaces aging (the access review is the control)
        return PasswordAging.IsExpired(credential.PasswordSetAt, d, clock.UtcNow) && !await CredentialPolicy.PeriodicAsync(db, clock.UtcNow, ct);
    }

    /// <summary>
    /// Run 13b R4 (F1560, RS, DBE-R4 finding): a person holding an external account (sign-only or external_read) never signs in through single
    /// sign-on: those paths issue a session without the app's own factor step and the account's expiry check, so the account signs in by
    /// password and factor only.
    /// </summary>
    public async Task<bool> HoldsExternalAccountAsync(Guid userId, CancellationToken ct = default) =>
        await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == userId, ct);

    /// <summary>Run 13b R4 (HCF-41-AC7, F1515): the person holds an external_read account (an auditor's access): a factor is always needed.</summary>
    private async Task<bool> IsExternalReadAccountAsync(Guid userId, CancellationToken ct) =>
        await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == userId && a.Kind == R3Values.ExternalReadKind, ct);

    /// <summary>Run 9 R3 (K526, RS-5): the person's external account (sign-only) has expired or ended.</summary>
    private async Task<bool> ExternalAccessEndedAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        return await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == userId && (a.Status != R3Values.AccountActive || a.ExpiresAt <= now), ct);
    }

    public const string RegulatedRecordsPack = Wrenchwell.Modules.Config.Contracts.RegulatedRecordsPack.Code; // Run 15 R1 (F1606): one constant

    /// <summary>
    /// PLT-12 AC4: replaces a password stopped by aging. The ticket comes from the sign-in step that verified the old
    /// password; a person with a second factor also gives a current code. No session is issued: the person signs in again
    /// with the new password (re-authentication). Other sessions are ended and the change is audited.
    /// </summary>
    public async Task ChangeExpiredPasswordAsync(ExpiredPasswordChange req, IPAddress? source, CancellationToken ct = default)
    {
        var (orgId, userId) = ReadTicket(req.Ticket, PasswordChangeTicket) ?? throw new UnauthenticatedException("The sign-in step expired. Start again.");
        await db.BeginTenantScopeAsync(orgId, ct);
        try
        {
            actor.OrgId = orgId;
            actor.SourceAddress = source;
            actor.Source = "ui";
            var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == userId && u.Status == "active", ct) ?? throw new UnauthenticatedException();
            SetActor(user);
            var credential = await db.Set<Credential>().SingleAsync(c => c.UserId == user.Id, ct);
            var now = clock.UtcNow;
            if (credential.LockedUntil is { } locked && locked > now) throw new UnauthenticatedException("This account is locked. Try again later.");
            // Run 15 R2 (F1603, O5): a recalled credential (must_change) is changed through the same ticket as an aged password
            if (!credential.MustChange && !await PasswordAgedAsync(credential, ct)) throw new ConflictException("Your password does not need to be changed. Sign in with it.");
            // C-02: with an authenticator app the current code is asked; a person with only passkeys gives a recovery code
            var kinds = await db.Set<MfaFactor>().Where(f => f.UserId == user.Id && f.Active && f.VerifiedAt != null).Select(f => f.Kind).Distinct().ToListAsync(ct);
            var hasFactor = kinds.Count > 0;
            if (hasFactor && !(kinds.Contains("authenticator_app") ? await VerifyTotpAsync(user.Id, req.Code ?? string.Empty, ct) : await UseRecoveryCodeAsync(user, req.Code ?? string.Empty, ct)))
            {
                await audit.WriteAsync(new AuditEntry(SecurityActions.MfaFailed, "app_user", user.Id, null, new { stage = "password_aging" }), ct);
                await RegisterFailureAsync(user, credential, "wrong_code", ct);
                await db.CommitTenantScopeAsync(ct);
                throw new ValidationException("code", "Enter the current 6-digit code from your authenticator app.");
            }

            var history = new[] { credential.PasswordVerifier }.Concat(credential.PreviousVerifiers).ToList();
            await new PasswordPolicy(db).EnsureAcceptableAsync(user, req.NewPassword, history, ct);
            credential.PreviousVerifiers = history.Take(20).ToArray();
            credential.PasswordVerifier = HashPassword(user, req.NewPassword!);
            credential.PasswordSetAt = now;
            credential.MustChange = false;
            foreach (var s in await db.Set<Session>().Where(s => s.UserId == user.Id && s.EndedAt == null).ToListAsync(ct))
            {
                s.EndedAt = now;
                s.EndedReason = "revoked";
            }

            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(SecurityActions.PasswordChanged, "app_user", user.Id, null, new { reason = "password aging" }), ct);
            await db.CommitTenantScopeAsync(ct);
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }

    internal async Task<bool> VerifyTotpAsync(Guid userId, string code, CancellationToken ct) => await VerifyTotpFactorAsync(userId, code, ct) is not null;

    /// <summary>Run 16 R4 (FX16-13, C6): the authenticator factor the code matched (null = no match or a replayed step), so a caller records THAT factor.</summary>
    internal async Task<Guid?> VerifyTotpFactorAsync(Guid userId, string code, CancellationToken ct)
    {
        var window = await rules.IntAsync(RuleSets.Security, "mfa.totp_window_steps", ct);
        var protector = protection.CreateProtector(MfaService.SecretPurpose);
        var factors = await db.Set<MfaFactor>().Where(f => f.UserId == userId && f.Active && f.VerifiedAt != null && f.Kind == "authenticator_app").ToListAsync(ct);
        foreach (var f in factors)
        {
            var secret = protector.Unprotect(f.SecretEnc!);
            var step = Totp.Verify(secret, code.Trim(), clock.UtcNow, window);
            if (step is null) continue;
            var stepStart = DateTimeOffset.FromUnixTimeSeconds(step.Value * Totp.StepSeconds);
            if (f.LastUsedAt is { } last && last >= stepStart) return null; // a code works within one time step only (no replay)
            // Run 18 R1 (E1c FX18-5, F1976, RS identity): the step is claimed by ONE conditional update, so the same code sent to two API
            // copies at the same moment is accepted once and the other request gets the normal refused-code answer (counted and audited
            // by the caller) instead of a 412 from the row-version check
            var claimed = await db.Database.ExecuteSqlAsync($"""
                UPDATE app.mfa_factor SET last_used_at = {stepStart}, row_version = row_version + 1, updated_by = {actor.ActorId}
                WHERE org_id = {f.OrgId} AND id = {f.Id} AND (last_used_at IS NULL OR last_used_at < {stepStart})
                """, ct);
            db.Entry(f).State = EntityState.Detached; // the row moved on in the database (row_version bumped); never saved from this copy
            return claimed == 1 ? f.Id : null;
        }

        return null;
    }

    internal async Task<bool> UseRecoveryCodeAsync(AppUser user, string code, CancellationToken ct)
    {
        var normalized = code.Trim().ToUpperInvariant();
        var codes = await db.Set<RecoveryCode>().Where(r => r.UserId == user.Id && r.UsedAt == null && r.VoidedAt == null).ToListAsync(ct);
        foreach (var rc in codes)
        {
            if (Hasher.VerifyHashedPassword(user, rc.CodeVerifier, normalized) == PasswordVerificationResult.Failed) continue;
            rc.UsedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(SecurityActions.RecoveryCodeUsed, "app_user", user.Id, null, new { remaining = codes.Count - 1 }), ct);
            return true;
        }

        return false;
    }

    private async Task<SignInResult> RegisterFailureAsync(AppUser user, Credential credential, string reason, CancellationToken ct)
    {
        var threshold = (await db.Set<TenantConfiguration>().Select(c => new { c.LockoutThreshold, c.LockoutMinutes }).SingleAsync(ct));
        credential.FailedAttempts++;
        DateTimeOffset? lockedUntil = null;
        if (credential.FailedAttempts >= threshold.LockoutThreshold)
        {
            // progressive delay: base minutes doubled for each further threshold reached; never permanent
            var level = Math.Min(credential.FailedAttempts / threshold.LockoutThreshold - 1, 6);
            lockedUntil = clock.UtcNow.AddMinutes(threshold.LockoutMinutes * Math.Pow(2, level));
            // RF1-01: never shorten a longer lock already set in this request (a suspected passkey clone locks for an administrator)
            if (credential.LockedUntil is { } existing && existing > lockedUntil) lockedUntil = existing;
            credential.LockedUntil = lockedUntil;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "app_user", user.Id, null, new { reason, attempts = credential.FailedAttempts }), ct);
        if (lockedUntil is not null)
        {
            await audit.WriteAsync(new AuditEntry(SecurityActions.Lockout, "app_user", user.Id, null, new { locked_until = lockedUntil }), ct);
            // PLT-13 AC4: administrators are alerted; the alert names the person and the end time, never the password tried
            await notifier.NotifyAdministratorsAsync(Wrenchwell.Modules.Notifications.Contracts.NotificationTypes.AccountLocked,
                new Dictionary<string, string> { ["name"] = user.FullName, ["until"] = lockedUntil.Value.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture) },
                "app_user", user.Id, $"lock:{user.Id:N}:{lockedUntil.Value.ToUnixTimeSeconds()}", ct);
            return new SignInResult("locked", LockedUntil: lockedUntil);
        }

        return new SignInResult("failed");
    }

    /// <summary>
    /// Creates the server-side session. The badge path (PLT-53, R5) passes its own shorter idle and absolute limits and
    /// the claimed device id; every other path uses the organization's session settings.
    /// </summary>
    public async Task<SessionIssued> IssueSessionAsync(AppUser user, string kind, IPAddress? source, CancellationToken ct,
        int? idleMinutesOverride = null, int? absoluteMinutesOverride = null, string? deviceId = null, bool sharedDevice = false)
    {
        // PLT-19: every path that issues a session (second factor, single sign-on, badge) honours the address ranges
        await ipAllow.EnsureAllowedAsync(user, source, kind, ct);
        var cfg = await db.Set<TenantConfiguration>().Select(c => new { c.SessionIdleMinutes, c.SessionAbsoluteMinutes }).SingleAsync(ct);
        var now = clock.UtcNow;
        var idleMinutes = idleMinutesOverride ?? await RoleIdleOverrideAsync(user.Id, ct) ?? cfg.SessionIdleMinutes;
        // R4b F62 (spec 10, D9): a staff session declared shared ends after the shared-device idle time (rule data) when that is shorter
        var declared = sharedDevice && kind == "staff";
        if (declared) idleMinutes = Math.Min(idleMinutes, await rules.IntAsync(RuleSets.WorkOrderSignature, RuleSets.SignatureSharedIdleMinutes, ct));
        var absoluteMinutes = absoluteMinutesOverride ?? cfg.SessionAbsoluteMinutes;
        var token = Tokens.New();
        var session = new Session
        {
            OrgId = user.OrgId, Id = Ids.New(), UserId = user.Id, Kind = kind, TokenHash = Tokens.Hash(token),
            StartedAt = now, LastActivityAt = now, IdleExpiresAt = now.AddMinutes(idleMinutes), AbsoluteExpiresAt = now.AddMinutes(absoluteMinutes),
            SourceAddress = source, DeviceIdClaimed = deviceId, SharedDeviceDeclared = declared,
        };
        db.Add(session);
        await db.SaveChangesAsync(ct);
        actor.SessionId = session.Id;
        await audit.WriteAsync(new AuditEntry(SecurityActions.SignIn, "app_user", user.Id, null, new { session_kind = kind, shared_device = declared }), ct);
        return new SessionIssued(user.OrgId, user.Id, session.Id, $"{user.OrgId:N}.{token}", session.IdleExpiresAt, session.AbsoluteExpiresAt);
    }

    internal async Task<int?> RoleIdleOverrideAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        return await (from ra in db.Set<RoleAssignment>()
                      join r in db.Set<Role>() on ra.RoleId equals r.Id
                      where ra.UserId == userId && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now) && r.SessionTimeoutOverrideMinutes != null
                      select r.SessionTimeoutOverrideMinutes).MinAsync(ct);
    }

    public string Ticket(Guid orgId, Guid userId, string purpose) => Ticket(orgId, userId, purpose, false);

    /// <summary>R4b F62: a ticket of a sign-in that ticked "This is a shared device" carries a fourth part.</summary>
    public string Ticket(Guid orgId, Guid userId, string purpose, bool sharedDevice) =>
        _tickets.Protect($"{purpose}|{orgId:N}|{userId:N}" + (sharedDevice ? "|" + SharedTicketMark : string.Empty), TimeSpan.FromMinutes(10));

    private const string SharedTicketMark = "shared";

    /// <summary>R4b F62: whether a valid ticket was issued for a sign-in that declared a shared device.</summary>
    public bool TicketShared(string? ticket)
    {
        if (string.IsNullOrWhiteSpace(ticket)) return false;
        try
        {
            var parts = _tickets.Unprotect(ticket).Split('|');
            return parts.Length == 4 && parts[3] == SharedTicketMark;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }

    public (Guid OrgId, Guid UserId)? ReadTicket(string? ticket, string purpose)
    {
        if (string.IsNullOrWhiteSpace(ticket)) return null;
        try
        {
            var parts = _tickets.Unprotect(ticket).Split('|');
            if (parts.Length is not (3 or 4) || parts[0] != purpose || (parts.Length == 4 && parts[3] != SharedTicketMark)) return null;
            return (Guid.ParseExact(parts[1], "N"), Guid.ParseExact(parts[2], "N"));
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    /// <summary>C-02: the methods offered at the second step (never shown before the password is accepted).</summary>
    private async Task<IReadOnlyList<string>> MethodsAsync(Guid userId, IReadOnlyCollection<string> kinds, CancellationToken ct)
    {
        var methods = new List<string>();
        if (kinds.Contains("authenticator_app")) methods.Add("totp");
        if (kinds.Contains(PasskeyService.Kind)) methods.Add("passkey");
        if (await db.Set<RecoveryCode>().AnyAsync(r => r.UserId == userId && r.UsedAt == null && r.VoidedAt == null, ct)) methods.Add("recovery");
        return methods;
    }

    /// <summary>C-02: the passkey path counts failures exactly like a wrong code.</summary>
    internal Task<SignInResult> RegisterFailureFor(AppUser user, Credential credential, string reason, CancellationToken ct) => RegisterFailureAsync(user, credential, reason, ct);

    internal void SetActorFor(AppUser user) => SetActor(user);

    private void SetActor(AppUser user)
    {
        actor.ActorId = user.Id;
        actor.ActorKind = ActorKind.User;
        actor.ActorName = user.FullName;
    }

    internal static string HashPassword(AppUser user, string password) => Hasher.HashPassword(user, password);

    internal static bool VerifyPassword(AppUser user, string verifier, string password) =>
        Hasher.VerifyHashedPassword(user, verifier, password) != PasswordVerificationResult.Failed;

    private static readonly string DummyHash = Hasher.HashPassword(new object(), Tokens.New());
}

/// <summary>The aging decision (PLT-12 AC4); the number of days is organization data, never a literal here (PLT-37).</summary>
public static class PasswordAging
{
    [RuleGoverned]
    public static bool IsExpired(DateTimeOffset passwordSetAt, int agingDays, DateTimeOffset now) => passwordSetAt.AddDays(agingDays) <= now;
}
