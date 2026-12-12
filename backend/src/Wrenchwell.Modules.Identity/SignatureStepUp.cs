using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>Run 15 G4 (CSE-2): <see cref="ISigningPreCheck"/>, the one pre-check of the ceremony and the PIN path (open signing lock, then the credential block).</summary>
public sealed class SigningPreCheck(AppDbContext db, ISignatureStepUp stepUp) : ISigningPreCheck
{
    private const int Forbidden = 403; // Run 15 G4 ST-1: a named status code, as the other signing files declare it (WOM25 no-literal scan)

    public async Task EnsureMaySignAsync(Guid userId, Guid? siteId, CancellationToken ct = default)
    {
        if (await db.Set<SigningLock>().AsNoTracking().AnyAsync(l => l.UserId == userId && l.ClearedAt == null, ct))
            throw new CodedException(Forbidden, CredentialR3Codes.SigningDisabled, CredentialR3Codes.SigningDisabledText);
        if (await stepUp.CredentialBlockAsync(userId, siteId, ct) is not null)
            throw new CodedException(Forbidden, SigningR2Codes.CredentialResetPending, SigningR2Codes.CredentialResetPendingText);
    }
}

/// <summary>
/// <see cref="ISignatureStepUp"/> over the sign-in verifiers (R4b F63): the password verifier of app.credential, the badge PIN
/// verifier of the person's active badge (PLT-53) and the authenticator check of <see cref="SignInService"/> (with its
/// one-use-per-time-step guard). Runs in the caller's tenant scope. It writes nothing but the authenticator's last-used step and
/// the failure counter of the badge whose PIN matched, reset on a correct PIN (CR-5 F160; a wrong PIN counts against no badge,
/// F164 and F167); it never logs
/// or audits what it is given.
/// </summary>
public sealed class SignatureStepUp(AppDbContext db, SignInService signIn, IClock clock, Wrenchwell.Modules.Config.Contracts.RegulatedRecordsPack pack) : ISignatureStepUp
{
    private static readonly PasswordHasher<object> Hasher = new();

    /// <summary>
    /// The open session a signing is given on. Run 9 Gate 4 S1 (K743(b), K757): a mobile session on a device the administrator set to workstation
    /// mode (app.mobile_device.mode) is a SHARED device for signing, exactly as a sign-in that declared a shared device; so every signing path that
    /// reads the device class (the work order signature policy, the record signing core, the ceremony) treats it as shared.
    /// </summary>
    public async Task<SigningSession?> SessionAsync(Guid sessionId, CancellationToken ct = default) =>
        await db.Set<Session>().AsNoTracking().Where(s => s.Id == sessionId && s.EndedAt == null)
            .Select(s => new SigningSession(s.Id, s.UserId, s.Kind,
                s.SharedDeviceDeclared || (s.Kind == MobileSessionKind && s.MobileDeviceId != null
                    && db.Set<MobileDevice>().Any(d => d.Id == s.MobileDeviceId && d.Mode == WorkstationMode)),
                s.FirstSignedAt, s.FirstTwoFactorSignedAt)).SingleOrDefaultAsync(ct);

    private const string MobileSessionKind = "mobile";
    private const string WorkstationMode = "workstation";

    public async Task<bool> VerifyPasswordAsync(Guid userId, string value, CancellationToken ct = default)
    {
        var user = await db.Set<AppUser>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId && u.Status == "active", ct);
        var verifier = await db.Set<Credential>().AsNoTracking().Where(c => c.UserId == userId).Select(c => c.PasswordVerifier).SingleOrDefaultAsync(ct);
        if (user is null || verifier is null) return false;
        return SignInService.VerifyPassword(user, verifier, value);
    }

    public async Task<bool> VerifyPinAsync(Guid userId, string value, CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var badges = await db.Set<BadgeToken>()
            .Where(b => b.UserId == userId && b.RevokedAt == null && (b.LockedUntil == null || b.LockedUntil <= now)).ToListAsync(ct);
        var matched = badges.FirstOrDefault(b => Hasher.VerifyHashedPassword(new object(), b.PinVerifier, value) != PasswordVerificationResult.Failed);
        if (matched is null) return false;
        // Gate 4 CR-5 (F160), review round 1 (F164): a correct PIN resets the failure counter of the badge it belongs to (the matching
        // badge only), exactly as a correct badge sign-in resets the presented badge only; no other badge of the person changes
        if (matched.FailedPinAttempts != 0)
        {
            matched.FailedPinAttempts = 0;
            await db.SaveChangesAsync(ct);
        }

        return true;
    }

    public Task<bool> HasPinAsync(Guid userId, CancellationToken ct = default) =>
        db.Set<BadgeToken>().AsNoTracking().AnyAsync(b => b.UserId == userId && b.RevokedAt == null, ct);

    public Task<bool> VerifySecondFactorAsync(Guid userId, string code, CancellationToken ct = default) => signIn.VerifyTotpAsync(userId, code, ct);

    /// <summary>
    /// Run 9 R3: one UPDATE of the session row (its row lock serializes two signings of one session; each stamp keeps the first time, coalesce).
    /// Run 9 R3-FIX A: a two-component signing (credential and second factor) also stamps first_two_factor_signed_at once; any other method
    /// leaves it as it is. The row is touched only while a stamp this call may set is still NULL (first_signed_at, or, for a two-component
    /// signing, first_two_factor_signed_at), so the result is true when this call set either stamp (a first signing of the session, or the first
    /// two-component one after an earlier one-component signing) and false when there was nothing left to stamp (R3-FIX2 R3d-5: comment only).
    /// </summary>
    public async Task<bool> MarkFirstSignedAsync(Guid sessionId, DateTimeOffset at, string authMethod, CancellationToken ct = default)
    {
        var twoFactor = authMethod == SignatureValues.AuthCredentialAndSecondFactor;
        return await db.Database.ExecuteSqlAsync($"""
            UPDATE app.session SET first_signed_at = coalesce(first_signed_at, {at}),
              first_two_factor_signed_at = CASE WHEN {twoFactor} THEN coalesce(first_two_factor_signed_at, {at}) ELSE first_two_factor_signed_at END,
              row_version = row_version + 1
            WHERE id = {sessionId} AND (first_signed_at IS NULL OR ({twoFactor} AND first_two_factor_signed_at IS NULL))
            """, ct) == 1;
    }

    public Task<bool> HasPasswordAsync(Guid userId, CancellationToken ct = default) => db.Set<Credential>().AsNoTracking().AnyAsync(c => c.UserId == userId, ct);

    /// <summary>Run 15 R2 (REC-15, PD9): an active, verified authenticator app (a passkey is never a Part 11 component).</summary>
    public Task<bool> HasAuthenticatorAppAsync(Guid userId, CancellationToken ct = default) =>
        db.Set<MfaFactor>().AsNoTracking().AnyAsync(f => f.UserId == userId && f.Active && f.VerifiedAt != null && f.Kind == AuthenticatorApp, ct);

    /// <summary>Run 15 R2 (REC-20, F1603): credential.must_change, read for every tenant.</summary>
    public Task<bool> MustChangeAsync(Guid userId, CancellationToken ct = default) =>
        db.Set<Credential>().AsNoTracking().AnyAsync(c => c.UserId == userId && c.MustChange, ct);

    /// <summary>
    /// Run 15 R3 (REC-31, spec Pack D R3 4.1): must_change for every tenant (F1603); a password that aged during a live session only while the
    /// regulated records pack is on at the site (PD1; the sign-in aging rule is unchanged), never in the approved periodic review mode.
    /// </summary>
    public async Task<string?> CredentialBlockAsync(Guid userId, Guid? siteId, CancellationToken ct = default)
    {
        var c = await db.Set<Credential>().AsNoTracking().Where(x => x.UserId == userId).Select(x => new { x.MustChange, x.PasswordSetAt }).SingleOrDefaultAsync(ct);
        if (c is null) return null;
        if (c.MustChange) return CredentialState.MustChange;
        var days = await db.Set<TenantConfiguration>().AsNoTracking().Select(x => x.PasswordAgingDays).SingleOrDefaultAsync(ct);
        var now = clock.UtcNow;
        var aged = days is { } d && PasswordAging.IsExpired(c.PasswordSetAt, d, now) && await pack.IsOnAsync(siteId, ct);
        return CredentialState.Decide(false, aged, aged && await CredentialPolicy.PeriodicAsync(db, now, ct));
    }

    /// <summary>Run 15 R2 (REC-30, RC9): the registry device of a mobile session and whether it is active; a browser session has none.</summary>
    public async Task<(Guid? DeviceId, bool Active)> SessionDeviceAsync(Guid sessionId, CancellationToken ct = default)
    {
        var device = await db.Set<Session>().AsNoTracking().Where(s => s.Id == sessionId && s.Kind == MobileSessionKind).Select(s => s.MobileDeviceId).SingleOrDefaultAsync(ct);
        if (device is not { } id) return (null, false);
        return (id, await db.Set<MobileDevice>().AsNoTracking().AnyAsync(d => d.Id == id && d.Status == "active", ct));
    }

    private const string AuthenticatorApp = "authenticator_app";
}
