using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using QRCoder;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>TOTP enrolment with recovery codes (PLT-13). Removing the only second factor is blocked.</summary>
public sealed class MfaService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, RuleLookup rules,
    IDataProtectionProvider protection, SignInService signIn, Microsoft.Extensions.Options.IOptions<IdentityOptions> options)
{
    public const string SecretPurpose = "ww.mfa.secret";

    /// <summary>Starts enrolment either for the signed-in user (ticket null, scope open) or from a sign-in ticket.</summary>
    public async Task<MfaEnrolStart> StartAsync(string? ticket, CancellationToken ct = default)
    {
        var opened = await EnterAsync(ticket, ct);
        try
        {
            var user = await CurrentUserAsync(ct);
            var secret = Totp.NewSecret();
            var factor = new MfaFactor
            {
                OrgId = user.OrgId, Id = Ids.New(), UserId = user.Id, Kind = "authenticator_app", Label = "Authenticator app",
                EnrolledAt = clock.UtcNow, Active = true, SecretEnc = protection.CreateProtector(SecretPurpose).Protect(secret),
            };
            db.Add(factor);
            await db.SaveChangesAsync(ct);
            if (opened) await db.CommitTenantScopeAsync(ct);
            var uri = Totp.OtpAuthUri(options.Value.Issuer, user.Email, secret);
            using var qr = new QRCodeGenerator().CreateQrCode(uri, QRCodeGenerator.ECCLevel.M);
            var svg = new SvgQRCode(qr).GetGraphic(4);
            return new MfaEnrolStart(factor.Id.ToString(), Grouped(Totp.ToBase32(secret)), uri, svg);
        }
        catch
        {
            if (opened) await db.RollbackTenantScopeAsync(ct);
            throw;
        }
    }

    public async Task<MfaEnrolResult> ConfirmAsync(MfaEnrolConfirm req, IPAddress? source, CancellationToken ct = default)
    {
        var opened = await EnterAsync(req.Ticket, ct);
        try
        {
            var user = await CurrentUserAsync(ct);
            if (!Guid.TryParse(req.EnrolmentId, out var factorId)) throw new ValidationException("code", "Start the setup again.");
            var factor = await db.Set<MfaFactor>().SingleOrDefaultAsync(f => f.Id == factorId && f.UserId == user.Id && f.VerifiedAt == null && f.Active, ct)
                ?? throw new ValidationException("code", "Start the setup again.");
            var window = await rules.IntAsync(RuleSets.Security, "mfa.totp_window_steps", ct);
            var secret = protection.CreateProtector(SecretPurpose).Unprotect(factor.SecretEnc!);
            var step = Totp.Verify(secret, (req.Code ?? string.Empty).Trim(), clock.UtcNow, window);
            if (step is null)
            {
                await audit.WriteAsync(new AuditEntry(SecurityActions.MfaFailed, "app_user", user.Id, null, new { stage = "enrolment" }), ct);
                if (opened) await db.CommitTenantScopeAsync(ct);
                throw new ValidationException("code", "Enter the 6-digit code. If it keeps failing, check that your device clock is correct.");
            }

            factor.VerifiedAt = clock.UtcNow;
            factor.LastUsedAt = DateTimeOffset.FromUnixTimeSeconds(step.Value * Totp.StepSeconds);
            if (!string.IsNullOrWhiteSpace(req.Label)) factor.Label = req.Label.Trim();
            var codes = await IssueRecoveryCodesAsync(user, ct);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(SecurityActions.MfaEnrolled, "mfa_factor", factor.Id, null, new { factor.Kind, factor.Label }), ct);
            SessionIssued? session = null;
            if (req.Ticket is not null) session = await signIn.IssueSessionAsync(user, "staff", source, ct, sharedDevice: signIn.TicketShared(req.Ticket));
            if (opened) await db.CommitTenantScopeAsync(ct);
            return new MfaEnrolResult(codes, session);
        }
        catch
        {
            if (opened && db.InTenantScope) await db.RollbackTenantScopeAsync(ct);
            throw;
        }
    }

    public async Task<IReadOnlyList<object>> ListFactorsAsync(Guid userId, CancellationToken ct = default) =>
        await db.Set<MfaFactor>().Where(f => f.UserId == userId && f.Active && f.VerifiedAt != null)
            .OrderBy(f => f.EnrolledAt).Select(f => (object)new
            {
                f.Id, f.Kind, f.Label, f.EnrolledAt, f.LastUsedAt,
                // C-02: a synced (backed-up) passkey is marked; no key material is listed
                BackedUp = db.Set<Passkey>().Where(p => p.MfaFactorId == f.Id).Select(p => (bool?)p.BackedUp).FirstOrDefault(),
            }).ToListAsync(ct);

    public async Task RemoveOwnFactorAsync(Guid userId, Guid factorId, CancellationToken ct = default)
    {
        var factors = await db.Set<MfaFactor>().Where(f => f.UserId == userId && f.Active && f.VerifiedAt != null).ToListAsync(ct);
        var factor = factors.SingleOrDefault(f => f.Id == factorId) ?? throw new NotFoundException("Factor");
        if (factors.Count == 1) throw new ConflictException("You cannot remove your only second factor. Add another first.");
        factor.Active = false;
        // Run 15 R3 (REC-32, spec Pack D R3 4.1): removing an own factor ends the person's other sessions (the current one stays)
        var others = await db.Set<Session>().CountAsync(s => s.UserId == userId && s.EndedAt == null && s.Id != actor.SessionId, ct);
        await SessionService.EndAllAsync(db, clock, userId, "revoked", ct, actor.SessionId);
        await db.SaveChangesAsync(ct);
        // C-02: a passkey removal is identity.passkey.removed (the passkey row is kept as history); TOTP keeps its event
        await audit.WriteAsync(new AuditEntry(factor.Kind == PasskeyService.Kind ? "identity.passkey.removed" : "mfa_factor.removed", "mfa_factor", factor.Id, new { factor.Label }, null), ct);
        await audit.WriteAsync(new AuditEntry(CredentialR3Events.Deauthorized, "mfa_factor", factor.Id, null,
            new { user_id = userId, factor_id = factor.Id, kind = factor.Kind, by = "self", sessions_ended = others, actor_kind = ActorKinds.ToDb(actor.ActorKind) }), ct);
    }

    /// <summary>Administrator reset of another user's second factor (sessions end; the user enrols again).</summary>
    public async Task ResetForUserAsync(Guid userId, string reason, CancellationToken ct = default)
    {
        if (userId == actor.ActorId) throw new ForbiddenException("You cannot reset your own second factor. Ask another administrator.");
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("reason", "Give a reason for the reset.");
        var factors = await db.Set<MfaFactor>().Where(f => f.UserId == userId && f.Active).ToListAsync(ct);
        foreach (var f in factors) f.Active = false;
        foreach (var rc in await db.Set<RecoveryCode>().Where(r => r.UserId == userId && r.UsedAt == null && r.VoidedAt == null).ToListAsync(ct)) rc.VoidedAt = clock.UtcNow;
        await SessionService.EndAllAsync(db, clock, userId, "revoked", ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SecurityActions.MfaReset, "app_user", userId, null, new { factors_removed = factors.Count }, reason), ct);
    }

    internal async Task<List<string>> IssueRecoveryCodesAsync(AppUser user, CancellationToken ct)
    {
        var count = await rules.IntAsync(RuleSets.Security, "mfa.recovery_code_count", ct);
        var existing = await db.Set<RecoveryCode>().Where(r => r.UserId == user.Id).ToListAsync(ct);
        foreach (var rc in existing.Where(r => r.UsedAt == null && r.VoidedAt == null)) rc.VoidedAt = clock.UtcNow;
        var batch = existing.Count == 0 ? 1 : existing.Max(r => r.BatchNumber) + 1;
        var codes = new List<string>();
        for (var i = 0; i < count; i++)
        {
            var raw = Totp.ToBase32(System.Security.Cryptography.RandomNumberGenerator.GetBytes(5));
            var code = $"{raw[..4]}-{raw[4..8]}";
            codes.Add(code);
            db.Add(new RecoveryCode
            {
                OrgId = user.OrgId, Id = Ids.New(), UserId = user.Id, CodeVerifier = SignInService.HashPassword(user, code),
                BatchNumber = batch, IssuedAt = clock.UtcNow,
            });
        }

        return codes;
    }

    internal async Task<bool> EnterAsync(string? ticket, CancellationToken ct)
    {
        if (ticket is null)
        {
            if (!db.InTenantScope) throw new UnauthenticatedException();
            return false;
        }

        var (orgId, userId) = signIn.ReadTicket(ticket, "enrol") ?? throw new UnauthenticatedException("The sign-in step expired. Start again.");
        await db.BeginTenantScopeAsync(orgId, ct);
        // UX1 contract B: an enrolment ticket is single use - once the person has a verified authenticator the ticket (in
        // the body or in the ww_enrol cookie) opens nothing; they sign in again and get the code prompt instead
        if (await HasVerifiedFactorAsync(userId, ct))
        {
            await db.RollbackTenantScopeAsync(ct);
            // 422 like Run 1's refusal of a repeated confirm (R6d: the finished enrolment is never confirmed twice)
            throw new ValidationException("ticket", "This first-time setup is already complete. Sign in again and enter the code from your authenticator app.");
        }

        actor.OrgId = orgId;
        actor.ActorId = userId;
        actor.ActorKind = ActorKind.User;
        return true;
    }

    private Task<bool> HasVerifiedFactorAsync(Guid userId, CancellationToken ct) =>
        db.Set<MfaFactor>().AnyAsync(f => f.UserId == userId && f.Active && f.VerifiedAt != null, ct);

    /// <summary>
    /// First-time setup resume (UX1 contract B, GET /auth/mfa/enrol/pending): inside the ticket's organization scope, the
    /// person's own sign-in email when their enrolment is still pending (active, no verified authenticator yet), else null.
    /// </summary>
    public async Task<string?> PendingEnrolmentEmailAsync(Guid userId, CancellationToken ct = default)
    {
        var email = await db.Set<AppUser>().Where(u => u.Id == userId && u.Status == "active").Select(u => u.Email).SingleOrDefaultAsync(ct);
        if (email is null || await HasVerifiedFactorAsync(userId, ct)) return null;
        return email;
    }

    internal async Task<AppUser> CurrentUserAsync(CancellationToken ct)
    {
        var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == actor.ActorId && u.Status == "active", ct) ?? throw new UnauthenticatedException();
        actor.ActorName = user.FullName;
        return user;
    }

    private static string Grouped(string s) => string.Join(' ', Enumerable.Range(0, (s.Length + 3) / 4).Select(i => s.Substring(i * 4, Math.Min(4, s.Length - i * 4))));
}

/// <summary>Validates and slides browser sessions in their own short tenant scope (TA 6.1, C7).</summary>
public sealed class SessionService(IDbContextFactory<AppDbContext> factory, IClock clock, RuleLookupFactory ruleFactory) : ISessionValidator
{
    public async Task<SessionPrincipal?> ValidateAsync(string cookieValue, IPAddress? source, CancellationToken ct = default)
    {
        var dot = cookieValue.IndexOf('.');
        if (dot != 32 || !Guid.TryParseExact(cookieValue[..dot], "N", out var orgId)) return null;
        var hash = Tokens.Hash(cookieValue[(dot + 1)..]);

        await using var db = await factory.CreateDbContextAsync(ct);
        using (db.UnscopedRegistryRead())
        {
            var status = await db.Set<Organization>().Where(o => o.Id == orgId).Select(o => o.Status).SingleOrDefaultAsync(ct);
            if (status != "active") return null;
        }

        await db.BeginTenantScopeAsync(orgId, ct);
        var now = clock.UtcNow;
        // read untracked: the browser sends several requests at once after an idle pause and they all validate the same
        // session, so every write below is one conditional UPDATE that concurrent callers cannot fail (session slide fix)
        var session = await db.Set<Session>().AsNoTracking().SingleOrDefaultAsync(s => s.TokenHash == hash && s.EndedAt == null, ct);
        if (session is null)
        {
            await db.RollbackTenantScopeAsync(ct);
            return null;
        }

        var user = await db.Set<AppUser>().Where(u => u.Id == session.UserId).Select(u => new { u.FullName, u.Email, u.Status }).SingleAsync(ct);
        // a badge (shared-device) session stays limited to the Operator and Driver role (PLT-53 AC6): if the person now
        // holds any other role, or is no longer an operator, the session ends rather than carry the wider permissions
        var badgeWidened = session.Kind == "shared_device" && user.Status == "active"
            && await BadgeService.EligibilityProblemAsync(db, now, await db.Set<AppUser>().SingleAsync(u => u.Id == session.UserId, ct), ct) is not null;
        if (user.Status != "active" || badgeWidened || session.IdleExpiresAt <= now || session.AbsoluteExpiresAt <= now)
        {
            var reason = user.Status != "active" ? "deactivated" : badgeWidened ? "role_changed" : "timed_out";
            // only the first caller ends the session; a parallel caller finds it already ended and changes nothing
            await db.Set<Session>().Where(s => s.Id == session.Id && s.EndedAt == null).ExecuteUpdateAsync(u => u
                .SetProperty(s => s.EndedAt, now).SetProperty(s => s.EndedReason, reason)
                .SetProperty(s => s.UpdatedBy, SystemActor.Id).SetProperty(s => s.RowVersion, s => s.RowVersion + 1), ct);
            await db.CommitTenantScopeAsync(ct);
            return null;
        }

        var rules = ruleFactory.Create(db);
        var warning = await rules.IntAsync(RuleSets.Security, "session.warning_seconds", ct);
        var idleExpiresAt = await SlideAsync(db, session, now, ct);
        await db.CommitTenantScopeAsync(ct);
        return new SessionPrincipal(orgId, session.UserId, session.Id, user.FullName, user.Email, idleExpiresAt, session.AbsoluteExpiresAt, warning);
    }

    /// <summary>The longest a session goes without its last activity being moved forward (slides at most once a minute, to limit writes).</summary>
    public static readonly TimeSpan SlideInterval = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Slides the idle expiry (keeping the idle window, never past the absolute expiry) when the last activity is more
    /// than <see cref="SlideInterval"/> old. One conditional UPDATE that only matches while the last activity is still
    /// that old: of several requests validating the same session at once exactly one moves it, the others match no row
    /// and read the winner's expiry. It never throws a concurrency error, so the slide can never fail a request.
    /// </summary>
    private static async Task<DateTimeOffset> SlideAsync(AppDbContext db, Session session, DateTimeOffset now, CancellationToken ct)
    {
        var threshold = now - SlideInterval;
        if (session.LastActivityAt >= threshold) return session.IdleExpiresAt;
        var idle = session.IdleExpiresAt - session.LastActivityAt;
        var idleExpiresAt = now + idle < session.AbsoluteExpiresAt ? now + idle : session.AbsoluteExpiresAt;
        var moved = await db.Set<Session>().Where(s => s.Id == session.Id && s.EndedAt == null && s.LastActivityAt < threshold).ExecuteUpdateAsync(u => u
            .SetProperty(s => s.LastActivityAt, now).SetProperty(s => s.IdleExpiresAt, idleExpiresAt)
            .SetProperty(s => s.UpdatedBy, SystemActor.Id).SetProperty(s => s.RowVersion, s => s.RowVersion + 1), ct);
        if (moved == 1) return idleExpiresAt;
        // another request slid it first (its commit is visible to this statement)
        return await db.Set<Session>().Where(s => s.Id == session.Id).Select(s => s.IdleExpiresAt).SingleAsync(ct);
    }

    public static async Task EndAllAsync(AppDbContext db, IClock clock, Guid userId, string reason, CancellationToken ct, Guid? keepSessionId = null)
    {
        var now = clock.UtcNow;
        var sessions = await db.Set<Session>().Where(s => s.UserId == userId && s.EndedAt == null && (keepSessionId == null || s.Id != keepSessionId)).ToListAsync(ct);
        foreach (var s in sessions)
        {
            s.EndedAt = now;
            s.EndedReason = reason;
            // Run 8 (D2, D37): a mobile session's access token dies with it
            s.AccessTokenHash = null;
            s.AccessExpiresAt = null;
        }

        // Run 8 (D2, D37): deactivation, password change or MFA reset also revokes the refresh families of those sessions
        var mobileIds = sessions.Where(s => s.Kind == "mobile").Select(s => s.Id).ToList();
        if (mobileIds.Count > 0)
        {
            foreach (var t in await db.Set<MobileRefreshToken>().Where(t => mobileIds.Contains(t.SessionId) && t.RevokedAt == null).ToListAsync(ct))
            {
                t.RevokedAt = now;
                t.GraceResponseEnc = null;
            }
        }
    }
}

/// <summary>Creates a <see cref="RuleLookup"/> over a context the caller owns.</summary>
public sealed class RuleLookupFactory(IClock clock)
{
    public RuleLookup Create(AppDbContext db) => new(db, clock);
}
