using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Labels.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Badge codes (fn-idn-badge-token): 20 characters of Crockford base32 (100 random bits), shown grouped in fives and
/// encoded in the badge QR with a "WWB:" prefix so the scanner can tell a badge from an asset label. The code carries
/// no identifier of any kind; only its SHA-256 is stored. Typing is forgiving: case, dashes, spaces and the prefix are
/// ignored, and O, I and L read as 0, 1 and 1.
/// </summary>
public static class BadgeCodes
{
    public const string Prefix = "WWB:";
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    public const int Length = 20;

    public static string New()
    {
        var bytes = RandomNumberGenerator.GetBytes(Length);
        return new string(bytes.Select(b => Alphabet[b & 31]).ToArray());
    }

    public static string Grouped(string code) => string.Join('-', Enumerable.Range(0, code.Length / 5).Select(i => code.Substring(i * 5, 5)));

    /// <summary>The canonical 20-character code, or null when the text cannot be a badge code (for example a bare user id).</summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().ToUpperInvariant();
        if (t.StartsWith(Prefix, StringComparison.Ordinal)) t = t[Prefix.Length..];
        var sb = new StringBuilder();
        foreach (var ch in t)
        {
            if (ch is '-' or ' ') continue;
            var c = ch switch { 'O' => '0', 'I' or 'L' => '1', _ => ch };
            if (!Alphabet.Contains(c)) return null;
            sb.Append(c);
        }

        return sb.Length == Length ? sb.ToString() : null;
    }

    public static byte[] Hash(string canonical) => SHA256.HashData(Encoding.ASCII.GetBytes(canonical));
}

/// <summary>PIN policy (PLT-53 AC7): digits only, length from rule data, no single repeated digit, no straight run such as 1234 or 4321.</summary>
public static class PinPolicy
{
    public static string? Problem(string? pin, int minLength, int maxLength)
    {
        if (string.IsNullOrEmpty(pin) || !pin.All(char.IsAsciiDigit)) return "Use digits only.";
        if (pin.Length < minLength || pin.Length > maxLength) return $"Use {minLength} to {maxLength} digits.";
        if (pin.Distinct().Count() == 1) return "A PIN of one repeated digit is not allowed.";
        var up = true;
        var down = true;
        for (var i = 1; i < pin.Length; i++)
        {
            if (pin[i] - pin[i - 1] != 1) up = false;
            if (pin[i - 1] - pin[i] != 1) down = false;
        }

        return up || down ? "A run of consecutive digits such as 1234 is not allowed." : null;
    }
}

/// <summary>
/// Per-device limit on failed badge PINs (PLT-53 AC7): failures from one device (its claimed id, else its address) in
/// the organization's lockout window, at most the lockout threshold. In memory per API process; the per-badge counter
/// in app.badge_token is the durable limit.
/// Run 17 R4 (S17-10): the key carries the source address, and the service also counts unrecognised badges per source address
/// (<see cref="AddressKey"/>), so rotating the client-claimed device id from one address does not reset the limit; a key whose
/// failures have all left the window is removed when it is next checked.
/// </summary>
public sealed class BadgeAttemptLimiter
{
    private readonly ConcurrentDictionary<string, List<DateTimeOffset>> _failures = new(StringComparer.Ordinal);

    public static string Key(Guid orgId, string? deviceId, IPAddress? source) =>
        // Gate 4 self-close review round 2 (CR2-1): a request without a device id gets its own device bucket at the address ("|dev:-"), checked at
        // 1 x and cleared by its own success; the address bucket (5 x) is a separate key that no success ever clears
        string.IsNullOrWhiteSpace(deviceId) ? $"{AddressKey(orgId, source)}|dev:-" : $"{orgId:N}|ip:{Address(source)}|dev:{deviceId.Trim()}";

    /// <summary>
    /// Orchestrator R3-R5 gate item 1 (RS identity): the per-address bucket allows this many times the device threshold, so one site behind a
    /// NAT address is not blocked by a few mis-scans on one terminal; the per-device limit is unchanged, and a request with no device id is
    /// keyed by its address and still limited at the device threshold.
    /// </summary>
    public const int AddressFactor = 5;

    /// <summary>The per-organization, per-source-address key (an IPv6 source by its /64, as the request limits do).</summary>
    public static string AddressKey(Guid orgId, IPAddress? source) => $"{orgId:N}|ip:{Address(source)}";

    private static string Address(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) return address.MapToIPv4().ToString();
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return address.ToString();
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    public bool Blocked(string key, DateTimeOffset now, TimeSpan window, int max)
    {
        if (!_failures.TryGetValue(key, out var list)) return false;
        lock (list)
        {
            list.RemoveAll(t => t <= now - window);
            if (list.Count > 0) return list.Count >= max;
            // nothing left in the window: the key goes (only this very list; a concurrent Fail re-adds a fresh one)
            _failures.TryRemove(new KeyValuePair<string, List<DateTimeOffset>>(key, list));
            return false;
        }
    }

    public void Fail(string key, DateTimeOffset now)
    {
        while (true)
        {
            var list = _failures.GetOrAdd(key, _ => []);
            lock (list)
            {
                // a list removed by Blocked between GetOrAdd and this lock is no longer held: add to the current one instead
                if (!_failures.TryGetValue(key, out var current) || !ReferenceEquals(current, list)) continue;
                list.Add(now);
                return;
            }
        }
    }

    public void Clear(string key) => _failures.TryRemove(key, out _);
}

/// <summary>
/// Operator and driver badges (PLT-53): issue, revoke and PIN reset by an administrator; badge sign-in with the PIN.
/// Only a user marked operator/driver whose every current role is the baseline Operator and Driver role can hold or use
/// a badge, so a badge session can never carry wider permissions. Every issue, revoke, reset, sign-in and failure is
/// audited; the badge code and PIN never are.
/// </summary>
public sealed class BadgeService(
    AppDbContext db,
    ActorContext actor,
    IAuditWriter audit,
    IClock clock,
    RuleLookup rules,
    SignInService signIn,
    ICodeRenderer codes,
    IAccessEvaluator access,
    INotifier notifier,
    BadgeAttemptLimiter limiter)
{
    private static readonly PasswordHasher<object> Hasher = new();
    private static readonly string DummyVerifier = Hasher.HashPassword(new object(), "000000");

    // ---------- administration (scr-idn-user-detail, Badge and PIN) ----------

    public async Task<BadgeView> GetAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == userId, ct) ?? throw new NotFoundException("User");
        var problem = await EligibilityProblemAsync(user, ct);
        var b = await db.Set<BadgeToken>().Where(x => x.UserId == userId).OrderByDescending(x => x.IssuedAt).FirstOrDefaultAsync(ct);
        if (b is null) return new BadgeView(null, "none", null, null, null, null, 0, false, problem is null, problem);
        var status = b.RevokedAt is not null ? "revoked" : b.LockedUntil is { } l && l > clock.UtcNow ? "locked" : "issued";
        return new BadgeView(b.Id, status, b.IssuedAt, b.RevokedAt, b.RevokeReason, b.RevokedAt is null ? b.LockedUntil : null, b.FailedPinAttempts, true, problem is null, problem);
    }

    public async Task<BadgeIssued> IssueAsync(Guid userId, IssueBadgeRequest req, CancellationToken ct = default)
    {
        var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == userId, ct) ?? throw new NotFoundException("User");
        if (await EligibilityProblemAsync(user, ct) is { } problem) throw new ValidationException("user", problem);
        await CheckPinAsync(req.Pin, ct);
        var now = clock.UtcNow;
        foreach (var old in await db.Set<BadgeToken>().Where(x => x.UserId == userId && x.RevokedAt == null).ToListAsync(ct))
        {
            old.RevokedAt = now;
            old.RevokeReason = "Replaced by a new badge";
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("badge.revoked", "badge_token", old.Id, null, new { user_id = userId, replaced = true }, old.RevokeReason), ct);
        }

        var code = BadgeCodes.New();
        var badge = new BadgeToken
        {
            OrgId = user.OrgId, Id = Ids.New(), UserId = userId, TokenHash = BadgeCodes.Hash(code), PinVerifier = Hasher.HashPassword(user, req.Pin), IssuedAt = now,
        };
        db.Add(badge);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("badge.issued", "badge_token", badge.Id, null, new { user_id = userId, user.FullName }, Clean(req.Reason)), ct);
        var payload = BadgeCodes.Prefix + code;
        string orgName;
        using (db.UnscopedRegistryRead())
        {
            orgName = await db.Set<Organization>().Where(o => o.Id == user.OrgId).Select(o => o.Name).SingleAsync(ct);
        }

        return new BadgeIssued(badge.Id, BadgeCodes.Grouped(code), payload, codes.QrSvg(payload, "Q", 4), now, user.FullName, orgName);
    }

    public async Task<BadgeView> RevokeAsync(Guid userId, RevokeBadgeRequest req, CancellationToken ct = default)
    {
        var reason = Clean(req.Reason) ?? throw new ValidationException("reason", "Give a reason.");
        var badge = await db.Set<BadgeToken>().Where(x => x.UserId == userId && x.RevokedAt == null).OrderByDescending(x => x.IssuedAt).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Badge");
        badge.RevokedAt = clock.UtcNow;
        badge.RevokeReason = reason;
        // a revoked badge also ends the person's open shared-device sessions at once (PLT-53 AC4)
        foreach (var s in await db.Set<Session>().Where(s => s.UserId == userId && s.EndedAt == null && s.Kind == "shared_device").ToListAsync(ct))
        {
            s.EndedAt = clock.UtcNow;
            s.EndedReason = "revoked";
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("badge.revoked", "badge_token", badge.Id, null, new { user_id = userId }, reason), ct);
        return await GetAsync(userId, ct);
    }

    /// <summary>Sets a new PIN; also clears the failed-attempt count and any lock (the supervisor's unlock, scr-idn-badge-signin).</summary>
    public async Task<BadgeView> ResetPinAsync(Guid userId, ResetPinRequest req, CancellationToken ct = default)
    {
        var badge = await db.Set<BadgeToken>().Where(x => x.UserId == userId && x.RevokedAt == null).OrderByDescending(x => x.IssuedAt).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Badge");
        await CheckPinAsync(req.Pin, ct);
        var user = await db.Set<AppUser>().SingleAsync(u => u.Id == userId, ct);
        var wasLocked = badge.LockedUntil is { } l && l > clock.UtcNow;
        badge.PinVerifier = Hasher.HashPassword(user, req.Pin);
        badge.FailedPinAttempts = 0;
        badge.LockedUntil = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("badge.pin_reset", "badge_token", badge.Id, null, new { user_id = userId, unlocked = wasLocked }, Clean(req.Reason)), ct);
        return await GetAsync(userId, ct);
    }

    // ---------- badge sign-in (scr-idn-badge-signin) ----------

    /// <summary>Step 1: the badge is recognised and usable here. Unknown, revoked, other-organization and ineligible badges get the same answer.</summary>
    public Task<BadgeSignInResult> CheckAsync(BadgeCheckRequest req, IPAddress? source, CancellationToken ct = default) =>
        InScopeAsync(req.Organization, async orgId =>
        {
            var key = BadgeAttemptLimiter.Key(orgId, req.DeviceId, source);
            var addressKey = BadgeAttemptLimiter.AddressKey(orgId, source); // Run 17 R4 (S17-10): a new device id from the same address is still limited
            if (await BlockedAsync(key, ct) || await BlockedAsync(addressKey, ct, BadgeAttemptLimiter.AddressFactor)) return new BadgeSignInResult("rate_limited");
            var (badge, user) = await FindAsync(req.Code, ct);
            if (badge is null || user is null)
            {
                await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "badge", Guid.Empty, null, new { reason = "badge_not_recognised", path = "badge" }), ct);
                limiter.Fail(key, clock.UtcNow);
                limiter.Fail(addressKey, clock.UtcNow); // the device key never equals the address key (CR2-1)
                return new BadgeSignInResult("failed");
            }

            if (badge.LockedUntil is { } locked && locked > clock.UtcNow) return new BadgeSignInResult("locked", LockedUntil: locked);
            return new BadgeSignInResult("pin_required");
        }, ct);

    public Task<BadgeSignInResult> SignInAsync(BadgeSignInRequest req, IPAddress? source, CancellationToken ct = default) =>
        SignInCoreAsync(req.Organization, req.Code, req.Pin, req.DeviceId, source, async user =>
        {
            var idle = await rules.IntAsync(RuleSets.Security, "badge.idle_minutes", ct);
            var absolute = await rules.IntAsync(RuleSets.Security, "badge.session_minutes", ct);
            var session = await signIn.IssueSessionAsync(user, "shared_device", source, ct, idle, absolute, Device(req.DeviceId));
            return new BadgeSignInResult("signed_in", Session: session, UserName: user.FullName, SiteNames: await SiteNamesAsync(user.Id, ct));
        }, ct);

    /// <summary>
    /// Run 8 R4a (PLT-53-R8, K8-47, R8-43): badge + PIN on the device. The SAME recognition, eligibility, per-device limit,
    /// per-badge counter, lockout (the web threshold + security/badge.lockout_minutes, no number of its own) and audit as the
    /// web badge; only the issue step differs - <paramref name="issue"/> issues the mobile token pair inside this tenant
    /// scope and answers null for any refusal (an address outside the allow-list, a revoked or conflicting install), which
    /// is answered as the generic "failed" with the PIN counter left untouched.
    /// </summary>
    public async Task<MobileBadgeOutcome> MobileSignInAsync(string? organization, string? code, string? pin, string deviceKey, IPAddress? source,
        Func<AppUser, Task<Wrenchwell.Modules.Mobile.Contracts.MobileTokens?>> issue, CancellationToken ct = default)
    {
        Wrenchwell.Modules.Mobile.Contracts.MobileTokens? tokens = null;
        var result = await SignInCoreAsync(organization, code, pin, deviceKey, source, async user =>
        {
            tokens = await issue(user);
            return tokens is null ? new BadgeSignInResult("failed") : new BadgeSignInResult("signed_in", UserName: user.FullName);
        }, ct);
        return new MobileBadgeOutcome(result, result.Status == "signed_in" ? tokens : null);
    }

    private Task<BadgeSignInResult> SignInCoreAsync(string? organization, string? code, string? pin, string? deviceId, IPAddress? source,
        Func<AppUser, Task<BadgeSignInResult>> onVerified, CancellationToken ct) =>
        InScopeAsync(organization, async orgId =>
        {
            actor.SourceAddress = source;
            actor.Source = "ui";
            var key = BadgeAttemptLimiter.Key(orgId, deviceId, source);
            var addressKey = BadgeAttemptLimiter.AddressKey(orgId, source); // Run 17 R4 (S17-10)
            if (await BlockedAsync(key, ct) || await BlockedAsync(addressKey, ct, BadgeAttemptLimiter.AddressFactor))
            {
                await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "badge", Guid.Empty, null, new { reason = "device_rate_limited", path = "badge" }), ct);
                return new BadgeSignInResult("rate_limited");
            }

            var (badge, user) = await FindAsync(code, ct);
            if (badge is null || user is null)
            {
                Hasher.VerifyHashedPassword(new object(), DummyVerifier, pin ?? string.Empty); // equal timing
                await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "badge", Guid.Empty, null, new { reason = "badge_not_recognised", path = "badge" }), ct);
                limiter.Fail(key, clock.UtcNow);
                limiter.Fail(addressKey, clock.UtcNow); // the device key never equals the address key (CR2-1)
                return new BadgeSignInResult("failed");
            }

            actor.ActorId = user.Id;
            actor.ActorKind = ActorKind.User;
            actor.ActorName = user.FullName;
            var now = clock.UtcNow;
            if (badge.LockedUntil is { } locked && locked > now)
            {
                await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "badge_token", badge.Id, null, new { reason = "locked", path = "badge" }), ct);
                return new BadgeSignInResult("locked", LockedUntil: locked);
            }

            var threshold = await db.Set<TenantConfiguration>().Select(c => (int)c.LockoutThreshold).SingleAsync(ct);
            if (Hasher.VerifyHashedPassword(user, badge.PinVerifier, pin ?? string.Empty) == PasswordVerificationResult.Failed)
            {
                limiter.Fail(key, now);
                // Gate 4 self-close review (CR1-3): a wrong PIN counts toward the address bucket too, so rotating device ids does not spread PIN guesses
                limiter.Fail(addressKey, now);
                badge.FailedPinAttempts++;
                if (badge.FailedPinAttempts >= threshold)
                {
                    badge.LockedUntil = now.AddMinutes(await rules.IntAsync(RuleSets.Security, "badge.lockout_minutes", ct));
                    await db.SaveChangesAsync(ct);
                    await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "badge_token", badge.Id, null,
                        new { reason = "wrong_pin", attempts = (int)badge.FailedPinAttempts, path = "badge", device = Device(deviceId) }), ct);
                    await audit.WriteAsync(new AuditEntry(SecurityActions.Lockout, "badge_token", badge.Id, null,
                        new { user_id = user.Id, locked_until = badge.LockedUntil, path = "badge", device = Device(deviceId) }), ct);
                    // the supervisor notice (PLT-53 AC2): names the person and the end time, never the PIN tried
                    await notifier.NotifyAdministratorsAsync(NotificationTypes.AccountLocked,
                        new Dictionary<string, string>
                        {
                            ["name"] = user.FullName + " (badge)",
                            ["until"] = badge.LockedUntil.Value.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture),
                        },
                        "app_user", user.Id, $"badge-lock:{badge.Id:N}:{badge.LockedUntil.Value.ToUnixTimeSeconds()}", ct);
                    return new BadgeSignInResult("locked", badge.FailedPinAttempts, threshold, badge.LockedUntil);
                }

                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "badge_token", badge.Id, null,
                    new { reason = "wrong_pin", attempts = (int)badge.FailedPinAttempts, path = "badge", device = Device(deviceId) }), ct);
                return new BadgeSignInResult("failed", badge.FailedPinAttempts, threshold);
            }

            // the issue step (web: a shared-device session; device: the mobile token pair); a refusal there leaves the counter alone
            var outcome = await onVerified(user);
            if (outcome.Status != "signed_in") return outcome;
            badge.FailedPinAttempts = 0;
            await db.SaveChangesAsync(ct);
            // Gate 4 self-close review (CR1-3, CR2-1; final review FR-4): a success clears only its own device bucket (a request without a device id
            // has its own "|dev:-" bucket), never the address bucket: failures recorded at the address under other device ids keep counting
            limiter.Clear(key);
            await audit.WriteAsync(new AuditEntry(SecurityActions.BadgeSignIn, "badge_token", badge.Id, null, new { user_id = user.Id, device = Device(deviceId) }), ct);
            return outcome;
        }, ct);


    /// <summary>True when the user may hold and use a badge now (also checked on every request of a badge session).</summary>
    public static async Task<string?> EligibilityProblemAsync(AppDbContext db, DateTimeOffset now, AppUser user, CancellationToken ct)
    {
        if (!user.IsOperatorDriver) return "Badges are only for operator and driver users.";
        if (user.Status != "active") return "The user is not active.";
        var roles = await (from ra in db.Set<RoleAssignment>()
                           join r in db.Set<Role>() on ra.RoleId equals r.Id
                           where ra.UserId == user.Id && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                           select new { r.Name, r.Baseline }).ToListAsync(ct);
        if (roles.Count == 0) return "The user holds no role.";
        return roles.All(r => r.Baseline && r.Name == BaselineRoles.OperatorDriver)
            ? null
            : "Badge sign-in needs the Operator and Driver role only; this user holds other roles.";
    }

    private Task<string?> EligibilityProblemAsync(AppUser user, CancellationToken ct) => EligibilityProblemAsync(db, clock.UtcNow, user, ct);

    private async Task<(BadgeToken? Badge, AppUser? User)> FindAsync(string? code, CancellationToken ct)
    {
        var canonical = BadgeCodes.Normalize(code);
        if (canonical is null) return (null, null);
        var hash = BadgeCodes.Hash(canonical);
        var badge = await db.Set<BadgeToken>().SingleOrDefaultAsync(b => b.TokenHash == hash && b.RevokedAt == null, ct);
        if (badge is null) return (null, null);
        var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == badge.UserId, ct);
        if (user is null || await EligibilityProblemAsync(user, ct) is not null) return (null, null);
        return (badge, user);
    }

    private async Task<bool> BlockedAsync(string key, CancellationToken ct, int factor = 1)
    {
        var cfg = await db.Set<TenantConfiguration>().Select(c => new { c.LockoutThreshold, c.LockoutMinutes }).SingleAsync(ct);
        return limiter.Blocked(key, clock.UtcNow, TimeSpan.FromMinutes(cfg.LockoutMinutes), cfg.LockoutThreshold * factor);
    }

    private async Task<IReadOnlyList<string>> SiteNamesAsync(Guid userId, CancellationToken ct)
    {
        var a = await access.ForUserAsync(userId, null, ct);
        if (!a.Grants.TryGetValue($"{Areas.Assets}.{Actions.View}", out var set)) return [];
        var q = db.Set<LocationNode>().Where(n => n.IsRoot);
        if (!set.AllSites)
        {
            var ids = set.SiteIds.ToList();
            q = q.Where(n => ids.Contains(n.Id));
        }

        return await q.OrderBy(n => n.Name).Select(n => n.Name).ToListAsync(ct);
    }

    private async Task CheckPinAsync(string? pin, CancellationToken ct)
    {
        var min = await rules.IntAsync(RuleSets.Security, "badge.pin_min_length", ct);
        var max = await rules.IntAsync(RuleSets.Security, "badge.pin_max_length", ct);
        if (PinPolicy.Problem(pin, min, max) is { } p) throw new ValidationException("pin", p);
    }

    private async Task<BadgeSignInResult> InScopeAsync(string? organization, Func<Guid, Task<BadgeSignInResult>> work, CancellationToken ct)
    {
        var org = await signIn.ResolveOrganizationAsync(organization, ct);
        if (org is null) return new BadgeSignInResult("failed");
        if (org.Value.Status != "active") return new BadgeSignInResult("org_inactive");
        await db.BeginTenantScopeAsync(org.Value.Id, ct);
        try
        {
            actor.OrgId = org.Value.Id;
            var result = await work(org.Value.Id);
            await db.CommitTenantScopeAsync(ct);
            return result;
        }
        catch
        {
            await db.RollbackTenantScopeAsync(ct);
            throw;
        }
    }

    private static string? Device(string? deviceId) => string.IsNullOrWhiteSpace(deviceId) ? null : deviceId.Trim()[..Math.Min(100, deviceId.Trim().Length)];

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(500, s.Trim().Length)];
}

/// <summary>Run 8 R4a: the badge result and, when signed in on the device, the mobile token pair (never logged, never audited).</summary>
public sealed record MobileBadgeOutcome(BadgeSignInResult Result, Wrenchwell.Modules.Mobile.Contracts.MobileTokens? Tokens);
