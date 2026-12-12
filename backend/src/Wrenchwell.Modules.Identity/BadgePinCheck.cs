using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 13 R2 (FL8, FLT-24 AC4, FLT-31 AC3): <see cref="IBadgePinCheck"/> over the person's active badge (the newest not revoked). A locked badge
/// answers Locked and changes nothing; a wrong PIN adds one to failed_pin_attempts and, at the organization's lockout threshold, locks the badge
/// for security badge.lockout_minutes with security.lockout and the administrators' account_locked notice (the badge sign-in's lockout, the same
/// counter); a correct PIN resets the counter. The PIN is never logged or audited.
/// </summary>
public sealed class BadgePinCheck(AppDbContext db, IClock clock, RuleLookup rules, IAuditWriter audit, INotifier notifier) : IBadgePinCheck
{
    private static readonly PasswordHasher<object> Hasher = new();

    public async Task<BadgePinOutcome> CheckAsync(Guid userId, string pin, CancellationToken ct = default)
    {
        // Run 13 Gate 4 code review round 1 (CR1-5): the FOR UPDATE lock below serializes guesses only while a transaction holds it, and the
        // failed-attempt increment and its sign_in_failed row must commit even though the signature is then refused: the check runs only inside
        // an open unit of work of its own (PackPinSigning runs it through RecordsSideEffects, which commits before the caller answers 403)
        if (!db.InTenantScope || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("The badge PIN check runs only inside an open unit of work (a tenant-scope transaction of its own); run it through RecordsSideEffects.");
        var now = clock.UtcNow;
        // Run 13 Gate 4 (CS13-4): the badge row is locked for the request's transaction, so parallel guesses are counted one after another (each
        // wrong PIN adds one and writes its sign_in_failed row; none loses a row_version race and answers an uncounted 409)
        var badge = (await db.Set<BadgeToken>().FromSqlInterpolated($"""
            SELECT * FROM app.badge_token WHERE user_id = {userId} AND revoked_at IS NULL ORDER BY issued_at DESC LIMIT 1 FOR UPDATE
            """).ToListAsync(ct)).FirstOrDefault();
        if (badge is null) return BadgePinOutcome.NoBadge;
        if (badge.LockedUntil is { } locked && locked > now) return BadgePinOutcome.Locked;
        var expired = badge.LockedUntil is not null;
        if (expired)
        {
            // Run 13 fix round 1 (3e): the lockout has passed; the counter starts again, so one wrong PIN after it is an ordinary wrong PIN
            badge.FailedPinAttempts = 0;
            badge.LockedUntil = null;
        }

        if (Hasher.VerifyHashedPassword(new object(), badge.PinVerifier, pin ?? string.Empty) != PasswordVerificationResult.Failed)
        {
            if (badge.FailedPinAttempts != 0 || expired)
            {
                badge.FailedPinAttempts = 0;
                await db.SaveChangesAsync(ct);
            }

            return BadgePinOutcome.Valid;
        }

        var threshold = await db.Set<TenantConfiguration>().Select(c => (int)c.LockoutThreshold).SingleAsync(ct);
        badge.FailedPinAttempts++;
        var lockedNow = badge.FailedPinAttempts >= threshold;
        if (lockedNow) badge.LockedUntil = now.AddMinutes(await rules.IntAsync(RuleSets.Security, "badge.lockout_minutes", ct));
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "badge_token", badge.Id, null,
            new { reason = "wrong_pin", attempts = (int)badge.FailedPinAttempts, path = "signature" }), ct);
        if (!lockedNow) return BadgePinOutcome.Invalid;
        await audit.WriteAsync(new AuditEntry(SecurityActions.Lockout, "badge_token", badge.Id, null, new { user_id = userId, locked_until = badge.LockedUntil, path = "signature" }), ct);
        var name = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == userId).Select(u => u.FullName).SingleAsync(ct);
        await notifier.NotifyAdministratorsAsync(NotificationTypes.AccountLocked,
            new Dictionary<string, string>
            {
                ["name"] = name + " (badge)",
                ["until"] = badge.LockedUntil!.Value.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture),
            },
            "app_user", userId, $"badge-lock:{badge.Id:N}:{badge.LockedUntil.Value.ToUnixTimeSeconds()}", ct);
        return BadgePinOutcome.Invalid;
    }

    public async Task<bool> LockedAsync(Guid userId, CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        return await db.Set<BadgeToken>().AsNoTracking().AnyAsync(b => b.UserId == userId && b.RevokedAt == null && b.LockedUntil != null && b.LockedUntil > now, ct);
    }
}
