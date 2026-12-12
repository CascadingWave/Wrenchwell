using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Platform;

/// <summary>
/// Operator realm sign-in (PLT-43 AC5-AC8): platform.operator* tables only, through <see cref="PlatformDbContext"/>
/// (ww_operator). Password, lockout with progressive delay, then a TOTP second factor that is REQUIRED: an operator
/// without a verified factor is sent to enrolment and receives no session until it is verified. One generic failure for
/// unknown, deactivated and wrong-password accounts. Tenant users are a different realm and never match here.
/// </summary>
public sealed class OperatorAuthService(
    PlatformDbContext db, IClock clock, IOneTimeCodes codes, IDataProtectionProvider protection, IOptions<OperatorOptions> options)
{
    private static readonly PasswordHasher<object> Hasher = new();
    private static readonly string DummyHash = Hasher.HashPassword(new object(), Guid.NewGuid().ToString("N"));
    public const string SecretPurpose = "ww.operator.mfa.secret";
    private readonly ITimeLimitedDataProtector _tickets = protection.CreateProtector("ww.operator.signin.ticket").ToTimeLimitedDataProtector();
    private OperatorOptions O => options.Value;

    public async Task<OperatorSignInResult> SignInAsync(OperatorSignInRequest req, IPAddress? source, Guid requestId, CancellationToken ct = default)
    {
        var email = (req.Email ?? string.Empty).Trim().ToLowerInvariant();
        var op = email.Length == 0 ? null : await db.Set<Operator>().SingleOrDefaultAsync(o => o.EmailNormalized == email, ct);
        var credential = op is null ? null : await db.Set<OperatorCredential>().SingleOrDefaultAsync(c => c.OperatorId == op.Id, ct);
        if (op is null || credential is null || op.Status != "active" || (O.BootstrapOnly && op.CreatedBy != SystemActor.Id))
        {
            Hasher.VerifyHashedPassword(new object(), DummyHash, req.Password ?? string.Empty); // equal timing
            if (op is not null)
            {
                PlatformStore.Log(db, clock, op.Id, requestId, source, OperatorActions.SignInFailed, detail: new { reason = op.Status != "active" ? "deactivated" : credential is null ? "no_password" : "bootstrap_only" });
                await PlatformStore.SaveAsync(db, op.Id, ct);
            }

            return new OperatorSignInResult("failed");
        }

        var now = clock.UtcNow;
        if (credential.LockedUntil is { } locked && locked > now)
        {
            PlatformStore.Log(db, clock, op.Id, requestId, source, OperatorActions.SignInFailed, detail: new { reason = "locked" });
            await PlatformStore.SaveAsync(db, op.Id, ct);
            return new OperatorSignInResult("locked", LockedUntil: locked);
        }

        var verify = Hasher.VerifyHashedPassword(op, credential.PasswordVerifier, req.Password ?? string.Empty);
        if (verify == PasswordVerificationResult.Failed) return await RegisterFailureAsync(op, credential, "wrong_password", requestId, source, ct);
        if (verify == PasswordVerificationResult.SuccessRehashNeeded) credential.PasswordVerifier = Hasher.HashPassword(op, req.Password!);
        credential.FailedAttempts = 0;
        credential.LockedUntil = null;
        await PlatformStore.SaveAsync(db, op.Id, ct);

        var hasFactor = await db.Set<OperatorMfaFactor>().AnyAsync(f => f.OperatorId == op.Id && f.Active && f.VerifiedAt != null, ct);
        return hasFactor
            ? new OperatorSignInResult("mfa_required", Ticket(op.Id, "mfa"))
            : new OperatorSignInResult("mfa_enrolment_required", Ticket(op.Id, "enrol"));
    }

    public async Task<OperatorSignInResult> VerifyMfaAsync(OperatorMfaVerifyRequest req, IPAddress? source, Guid requestId, CancellationToken ct = default)
    {
        var opId = ReadTicket(req.Ticket, "mfa") ?? throw new UnauthenticatedException("The sign-in step expired. Start again.");
        var op = await ActiveOperatorAsync(opId, ct) ?? throw new UnauthenticatedException();
        var credential = await db.Set<OperatorCredential>().SingleAsync(c => c.OperatorId == op.Id, ct);
        if (credential.LockedUntil is { } locked && locked > clock.UtcNow) return new OperatorSignInResult("locked", LockedUntil: locked);

        var ok = !string.IsNullOrWhiteSpace(req.RecoveryCode)
            ? await UseRecoveryCodeAsync(op, req.RecoveryCode, requestId, source, ct)
            : await VerifyTotpAsync(op.Id, req.Code ?? string.Empty, ct);
        if (!ok)
        {
            PlatformStore.Log(db, clock, op.Id, requestId, source, OperatorActions.MfaFailed);
            var failed = await RegisterFailureAsync(op, credential, "wrong_code", requestId, source, ct);
            return failed.Status == "failed" ? failed with { Ticket = req.Ticket } : failed;
        }

        credential.FailedAttempts = 0;
        return new OperatorSignInResult("signed_in", Session: await IssueSessionAsync(op, source, requestId, ct));
    }

    /// <summary>
    /// Run 17 R4 (S17-1): an enrolment ticket is single use, as the tenant MfaService.EnterAsync: once the operator has an active verified factor
    /// the ticket opens nothing (422); the operator signs in again and gets the code prompt instead.
    /// </summary>
    private async Task<Operator> EnrolOperatorAsync(string? ticket, CancellationToken ct)
    {
        var opId = ReadTicket(ticket, "enrol") ?? throw new UnauthenticatedException("The sign-in step expired. Start again.");
        var op = await ActiveOperatorAsync(opId, ct) ?? throw new UnauthenticatedException();
        if (await db.Set<OperatorMfaFactor>().AnyAsync(f => f.OperatorId == op.Id && f.Active && f.VerifiedAt != null, ct))
        {
            throw new ValidationException("ticket", "This first-time setup is already complete. Sign in again and enter the code from your authenticator app.");
        }

        return op;
    }

    public async Task<OperatorEnrolStart> EnrolStartAsync(OperatorEnrolStartRequest req, CancellationToken ct = default)
    {
        var op = await EnrolOperatorAsync(req.Ticket, ct);
        var secret = codes.NewTotpSecret();
        var factor = new OperatorMfaFactor
        {
            Id = Ids.New(), OperatorId = op.Id, Kind = "authenticator_app", Label = "Authenticator app", EnrolledAt = clock.UtcNow, Active = true,
            SecretEnc = protection.CreateProtector(SecretPurpose).Protect(secret),
        };
        db.Add(factor);
        await PlatformStore.SaveAsync(db, op.Id, ct);
        var uri = codes.OtpAuthUri(O.Issuer, op.Email, secret);
        return new OperatorEnrolStart(factor.Id.ToString(), Grouped(codes.Base32(secret)), uri, codes.QrSvg(uri));
    }

    public async Task<OperatorEnrolResult> EnrolConfirmAsync(OperatorEnrolConfirmRequest req, IPAddress? source, Guid requestId, CancellationToken ct = default)
    {
        var op = await EnrolOperatorAsync(req.Ticket, ct);
        if (!Guid.TryParse(req.EnrolmentId, out var factorId)) throw new ValidationException("code", "Start the setup again.");
        var factor = await db.Set<OperatorMfaFactor>().SingleOrDefaultAsync(f => f.Id == factorId && f.OperatorId == op.Id && f.VerifiedAt == null && f.Active, ct)
            ?? throw new ValidationException("code", "Start the setup again.");
        var secret = protection.CreateProtector(SecretPurpose).Unprotect(factor.SecretEnc);
        var step = codes.VerifyTotp(secret, (req.Code ?? string.Empty).Trim(), clock.UtcNow, O.TotpWindowSteps);
        if (step is null)
        {
            PlatformStore.Log(db, clock, op.Id, requestId, source, OperatorActions.MfaFailed, detail: new { stage = "enrolment" });
            await PlatformStore.SaveAsync(db, op.Id, ct);
            throw new ValidationException("code", "Enter the 6-digit code. If it keeps failing, check that your device clock is correct.");
        }

        factor.VerifiedAt = clock.UtcNow;
        factor.LastUsedAt = DateTimeOffset.FromUnixTimeSeconds(step.Value * codes.TotpStepSeconds);
        var recovery = await IssueRecoveryCodesAsync(op, ct);
        PlatformStore.Log(db, clock, op.Id, requestId, source, OperatorActions.MfaEnrolled, entityType: "operator_mfa_factor", entityId: factor.Id);
        var session = await IssueSessionAsync(op, source, requestId, ct);
        return new OperatorEnrolResult(recovery, session);
    }

    /// <summary>Sets the first password from the one-time setup link (created with the account; shown once).</summary>
    public async Task SetPasswordFromSetupAsync(string token, OperatorPasswordSetupRequest req, IPAddress? source, Guid requestId, CancellationToken ct = default)
    {
        var hash = codes.HashToken(token ?? string.Empty);
        var now = clock.UtcNow;
        var setup = await db.Set<OperatorPasswordResetRequest>().SingleOrDefaultAsync(r => r.TokenHash == hash && r.UsedAt == null && r.ExpiresAt > now, ct)
            ?? throw new NotFoundException("Setup link");
        var op = await ActiveOperatorAsync(setup.OperatorId, ct) ?? throw new NotFoundException("Setup link");
        var password = req.Password ?? string.Empty;
        if (password.Length < O.PasswordMinLength) throw new ValidationException("password", $"Use at least {O.PasswordMinLength} characters.");
        await SetPasswordAsync(db, op, password, now, ct);
        setup.UsedAt = now;
        PlatformStore.Log(db, clock, op.Id, requestId, source, OperatorActions.PasswordSet);
        await PlatformStore.SaveAsync(db, op.Id, ct);
    }

    internal static async Task SetPasswordAsync(PlatformDbContext db, Operator op, string password, DateTimeOffset now, CancellationToken ct)
    {
        var credential = await db.Set<OperatorCredential>().SingleOrDefaultAsync(c => c.OperatorId == op.Id, ct);
        if (credential is null)
        {
            db.Add(new OperatorCredential { Id = Ids.New(), OperatorId = op.Id, PasswordVerifier = Hasher.HashPassword(op, password), PasswordSetAt = now });
        }
        else
        {
            credential.PreviousVerifiers = [.. credential.PreviousVerifiers, credential.PasswordVerifier];
            credential.PasswordVerifier = Hasher.HashPassword(op, password);
            credential.PasswordSetAt = now;
            credential.FailedAttempts = 0;
            credential.LockedUntil = null;
        }
    }

    /// <summary>Validates an operator session cookie value and slides the idle expiry (at most once a minute).</summary>
    public async Task<OperatorPrincipal?> ValidateAsync(string cookieValue, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cookieValue) || cookieValue.Length > 100) return null;
        var hash = codes.HashToken(cookieValue);
        // read untracked: parallel console requests after an idle pause validate the same session, so each write below is
        // one conditional UPDATE that concurrent callers cannot fail; nothing stale stays tracked in this request's context
        // for a later save (sign-out) to trip over (session slide fix)
        var session = await db.Set<OperatorSession>().AsNoTracking().SingleOrDefaultAsync(s => s.TokenHash == hash && s.EndedAt == null, ct);
        if (session is null) return null;
        var op = await db.Set<Operator>().SingleAsync(o => o.Id == session.OperatorId, ct);
        var now = clock.UtcNow;
        if (op.Status != "active" || session.IdleExpiresAt <= now || session.AbsoluteExpiresAt <= now)
        {
            var reason = op.Status != "active" ? "deactivated" : "timed_out";
            await db.Set<OperatorSession>().Where(s => s.Id == session.Id && s.EndedAt == null).ExecuteUpdateAsync(u => u
                .SetProperty(s => s.EndedAt, now).SetProperty(s => s.EndedReason, reason)
                .SetProperty(s => s.UpdatedBy, op.Id).SetProperty(s => s.RowVersion, s => s.RowVersion + 1), ct);
            return null;
        }

        var idleExpiresAt = session.IdleExpiresAt;
        var threshold = now - SlideInterval;
        if (session.LastActivityAt < threshold)
        {
            // at most once a minute; only matches while the last activity is still that old, so exactly one of several
            // parallel requests moves it and the others read the winner's expiry
            var idle = session.IdleExpiresAt - session.LastActivityAt;
            var slid = now + idle < session.AbsoluteExpiresAt ? now + idle : session.AbsoluteExpiresAt;
            var moved = await db.Set<OperatorSession>().Where(s => s.Id == session.Id && s.EndedAt == null && s.LastActivityAt < threshold).ExecuteUpdateAsync(u => u
                .SetProperty(s => s.LastActivityAt, now).SetProperty(s => s.IdleExpiresAt, slid)
                .SetProperty(s => s.UpdatedBy, op.Id).SetProperty(s => s.RowVersion, s => s.RowVersion + 1), ct);
            idleExpiresAt = moved == 1 ? slid : await db.Set<OperatorSession>().Where(s => s.Id == session.Id).Select(s => s.IdleExpiresAt).SingleAsync(ct);
        }

        return new OperatorPrincipal(op.Id, session.Id, op.Name, op.Email, op.OperatorRole, idleExpiresAt, session.AbsoluteExpiresAt);
    }

    /// <summary>The operator session slides at most once a minute (same rule as staff sessions).</summary>
    public static readonly TimeSpan SlideInterval = TimeSpan.FromMinutes(1);

    public async Task SignOutAsync(OperatorContext op, CancellationToken ct = default)
    {
        var session = await db.Set<OperatorSession>().SingleOrDefaultAsync(s => s.Id == op.SessionId && s.EndedAt == null, ct);
        if (session is null) return;
        session.EndedAt = clock.UtcNow;
        session.EndedReason = "signed_out";
        PlatformStore.Log(db, clock, op, OperatorActions.SignOut);
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
    }

    public static async Task EndSessionsAsync(PlatformDbContext db, IClock clock, Guid operatorId, string reason, CancellationToken ct)
    {
        foreach (var s in await db.Set<OperatorSession>().Where(s => s.OperatorId == operatorId && s.EndedAt == null).ToListAsync(ct))
        {
            s.EndedAt = clock.UtcNow;
            s.EndedReason = reason;
        }
    }

    private async Task<OperatorSessionIssued> IssueSessionAsync(Operator op, IPAddress? source, Guid requestId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var token = codes.NewToken();
        var session = new OperatorSession
        {
            Id = Ids.New(), OperatorId = op.Id, TokenHash = codes.HashToken(token), StartedAt = now, LastActivityAt = now,
            IdleExpiresAt = now.AddMinutes(O.SessionIdleMinutes), AbsoluteExpiresAt = now.AddMinutes(O.SessionAbsoluteMinutes), SourceAddress = source,
        };
        if (session.IdleExpiresAt > session.AbsoluteExpiresAt) session.IdleExpiresAt = session.AbsoluteExpiresAt;
        db.Add(session);
        PlatformStore.Log(db, clock, op.Id, requestId, source, OperatorActions.SignIn, entityType: "operator_session", entityId: session.Id);
        await PlatformStore.SaveAsync(db, op.Id, ct);
        return new OperatorSessionIssued(op.Id, session.Id, token, session.IdleExpiresAt, session.AbsoluteExpiresAt);
    }

    private async Task<OperatorSignInResult> RegisterFailureAsync(Operator op, OperatorCredential credential, string reason, Guid requestId, IPAddress? source, CancellationToken ct)
    {
        credential.FailedAttempts++;
        DateTimeOffset? lockedUntil = null;
        if (credential.FailedAttempts >= O.LockoutThreshold)
        {
            // progressive delay: base minutes doubled for each further threshold reached; never permanent
            var level = Math.Min(credential.FailedAttempts / O.LockoutThreshold - 1, 6);
            lockedUntil = clock.UtcNow.AddMinutes(O.LockoutMinutes * Math.Pow(2, level));
            credential.LockedUntil = lockedUntil;
        }

        PlatformStore.Log(db, clock, op.Id, requestId, source, OperatorActions.SignInFailed, detail: new { reason, attempts = credential.FailedAttempts });
        if (lockedUntil is not null) PlatformStore.Log(db, clock, op.Id, requestId, source, OperatorActions.Lockout, detail: new { locked_until = lockedUntil });
        await PlatformStore.SaveAsync(db, op.Id, ct);
        return lockedUntil is null ? new OperatorSignInResult("failed") : new OperatorSignInResult("locked", LockedUntil: lockedUntil);
    }

    private async Task<bool> VerifyTotpAsync(Guid operatorId, string code, CancellationToken ct)
    {
        var protector = protection.CreateProtector(SecretPurpose);
        var factors = await db.Set<OperatorMfaFactor>().Where(f => f.OperatorId == operatorId && f.Active && f.VerifiedAt != null).ToListAsync(ct);
        foreach (var f in factors)
        {
            var step = codes.VerifyTotp(protector.Unprotect(f.SecretEnc), code.Trim(), clock.UtcNow, O.TotpWindowSteps);
            if (step is null) continue;
            var stepStart = DateTimeOffset.FromUnixTimeSeconds(step.Value * codes.TotpStepSeconds);
            if (f.LastUsedAt is { } last && last >= stepStart) return false; // one use per time step (no replay)
            // Run 18 R1 (E1c, F1976 applied to the operator console): one conditional update claims the step, so the same code sent to two
            // API copies at the same moment is accepted once (the other is the normal refused-code path, not a 412 at save)
            var claimed = await db.Database.ExecuteSqlAsync($"""
                UPDATE platform.operator_mfa_factor SET last_used_at = {stepStart}, row_version = row_version + 1, updated_by = {operatorId}
                WHERE id = {f.Id} AND (last_used_at IS NULL OR last_used_at < {stepStart})
                """, ct);
            db.Entry(f).State = EntityState.Detached;
            return claimed == 1;
        }

        return false;
    }

    private async Task<bool> UseRecoveryCodeAsync(Operator op, string code, Guid requestId, IPAddress? source, CancellationToken ct)
    {
        var normalized = code.Trim().ToUpperInvariant();
        var open = await db.Set<OperatorRecoveryCode>().Where(r => r.OperatorId == op.Id && r.UsedAt == null && r.VoidedAt == null).ToListAsync(ct);
        foreach (var rc in open)
        {
            if (Hasher.VerifyHashedPassword(op, rc.CodeVerifier, normalized) == PasswordVerificationResult.Failed) continue;
            rc.UsedAt = clock.UtcNow;
            PlatformStore.Log(db, clock, op.Id, requestId, source, OperatorActions.RecoveryCodeUsed, detail: new { remaining = open.Count - 1 });
            return true;
        }

        return false;
    }

    private async Task<List<string>> IssueRecoveryCodesAsync(Operator op, CancellationToken ct)
    {
        var existing = await db.Set<OperatorRecoveryCode>().Where(r => r.OperatorId == op.Id).ToListAsync(ct);
        foreach (var rc in existing.Where(r => r.UsedAt == null && r.VoidedAt == null)) rc.VoidedAt = clock.UtcNow;
        var batch = existing.Count == 0 ? 1 : existing.Max(r => r.BatchNumber) + 1;
        var list = new List<string>();
        for (var i = 0; i < O.RecoveryCodeCount; i++)
        {
            var raw = codes.Base32(System.Security.Cryptography.RandomNumberGenerator.GetBytes(5));
            var code = $"{raw[..4]}-{raw[4..8]}";
            list.Add(code);
            db.Add(new OperatorRecoveryCode { Id = Ids.New(), OperatorId = op.Id, CodeVerifier = Hasher.HashPassword(op, code), BatchNumber = batch, IssuedAt = clock.UtcNow });
        }

        return list;
    }

    private async Task<Operator?> ActiveOperatorAsync(Guid id, CancellationToken ct)
    {
        var op = await db.Set<Operator>().SingleOrDefaultAsync(o => o.Id == id && o.Status == "active", ct);
        if (op is not null && O.BootstrapOnly && op.CreatedBy != SystemActor.Id) return null;
        return op;
    }

    private string Ticket(Guid operatorId, string purpose) => _tickets.Protect($"{purpose}|{operatorId:N}", TimeSpan.FromMinutes(10));

    private Guid? ReadTicket(string? ticket, string purpose)
    {
        if (string.IsNullOrWhiteSpace(ticket)) return null;
        try
        {
            var parts = _tickets.Unprotect(ticket).Split('|');
            return parts.Length == 2 && parts[0] == purpose && Guid.TryParseExact(parts[1], "N", out var id) ? id : null;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    private static string Grouped(string s) => string.Join(' ', Enumerable.Range(0, (s.Length + 3) / 4).Select(i => s.Substring(i * 4, Math.Min(4, s.Length - i * 4))));

    internal static string HashPassword(Operator op, string password) => Hasher.HashPassword(op, password);
}
