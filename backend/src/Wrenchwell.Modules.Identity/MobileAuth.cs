using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Mobile token sign-in (Run 8 MR8-05, Addendum 5.1, D2-D4): opaque bearer access token (15 minutes, app memory only)
/// and rotating device-bound refresh token, both stored as sha256 only, over the EXISTING password, MFA, throttle,
/// lockout and alert code of <see cref="SignInService"/>. The cookie path is untouched. Lives in the Identity module so
/// the TOTP and recovery verifiers keep their internal visibility (fork K8-03).
/// </summary>
public sealed class MobileAuthService(
    AppDbContext db,
    ActorContext actor,
    IAuditWriter audit,
    IClock clock,
    RuleLookup rules,
    IDataProtectionProvider protection,
    SignInService signIn,
    IpAllowListService ipAllow,
    Wrenchwell.Modules.Notifications.Contracts.INotifier notifier,
    Wrenchwell.Modules.Notifications.Contracts.IPushRegistrationInvalidator push,
    IOfflineGrantSigner grants)
{
    /// <summary>Access token life: 15 minutes FIXED by ruling R8-44 (a product decision, not a regulatory number).</summary>
    public const int AccessMinutes = MobileSettingBounds.AccessMinutes;

    /// <summary>Rotation grace (Addendum 3.6): a rotated refresh token answers with the same successor once inside this window.</summary>
    public static readonly TimeSpan RotationGrace = TimeSpan.FromSeconds(10);

    // admin-set bounds, clamped in code whatever the rule row says (Gate 3 fork F-G3-3; D4, R8-44); R4a: the ONE shared
    // table (MobileSettingBounds) that the device settings screen refuses at save time against (K8-10, K8-49)

    private const string GracePurpose = "ww.mobile.refresh_grace";

    public async Task<MobileAuthResult> SignInAsync(MobileSignInRequest req, IPAddress? source, CancellationToken ct = default)
    {
        ValidateDevice(req.Device);
        var first = await signIn.SignInAsync(new Contracts.SignInRequest(req.Organization, req.Email, req.Password), source, ct);
        switch (first.Status)
        {
            case "mfa_required":
                return new MobileAuthResult("mfa_required", first.Ticket, first.Methods?.Where(m => m is "totp" or "recovery").ToList());
            case "signed_in" when first.Session is { } s:
                // the org does not require MFA and the user has no factor: the reused service issued a staff (cookie)
                // session; convert it to the mobile pair in one scope (the cookie value is never returned to the app)
                return await ConvertAsync(s, req.Device, source, ct);
            default:
                return new MobileAuthResult(first.Status, first.Ticket, LockedUntil: first.LockedUntil);
        }
    }

    public async Task<MobileAuthResult> VerifyMfaAsync(MobileMfaVerifyRequest req, IPAddress? source, CancellationToken ct = default)
    {
        ValidateDevice(req.Device);
        var result = await signIn.VerifyMfaAsync(new Contracts.MfaVerifyRequest(req.Ticket, req.Code, req.RecoveryCode), source, ct);
        if (result.Status == "signed_in" && result.Session is { } s) return await ConvertAsync(s, req.Device, source, ct);
        return new MobileAuthResult(result.Status, result.Ticket, LockedUntil: result.LockedUntil);
    }

    /// <summary>Ends the staff session the reused flow issued and issues the mobile session, device-bound (same org scope).</summary>
    private async Task<MobileAuthResult> ConvertAsync(Contracts.SessionIssued issued, MobileDeviceInfo info, IPAddress? source, CancellationToken ct)
    {
        await db.BeginTenantScopeAsync(issued.OrgId, ct);
        try
        {
            var now = clock.UtcNow;
            var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == issued.UserId && u.Status == "active", ct) ?? throw new UnauthenticatedException();
            actor.SetUser(issued.OrgId, user.Id, user.FullName, null);
            actor.SourceAddress = source;

            var staff = await db.Set<Session>().SingleAsync(s => s.Id == issued.SessionId, ct);
            staff.EndedAt = now;
            staff.EndedReason = "revoked"; // ck_session allows a fixed reason set; the cookie session is replaced by the mobile pair

            var device = await UpsertDeviceAsync(user, info, now, ct);
            if (device is null)
            {
                await db.SaveChangesAsync(ct);
                await db.CommitTenantScopeAsync(ct);
                return new MobileAuthResult("failed"); // revoked device or install conflict: same generic refusal (PLT-13)
            }

            var tokens = await IssueAsync(user, device, source, now, ct);
            await db.CommitTenantScopeAsync(ct);
            return new MobileAuthResult("signed_in", Tokens: tokens);
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// One row per install (uq_mobile_device_install). A revoked or wiping install, or an install id already registered
    /// by a DIFFERENT user on a personal device (clone suspicion, DeviceRegistry edge case 1), refuses sign-in; the
    /// suspicion is audited. A wiped install must register again as a new install id (DR-6).
    /// </summary>
    private async Task<MobileDevice?> UpsertDeviceAsync(AppUser user, MobileDeviceInfo info, DateTimeOffset now, CancellationToken ct)
    {
        var device = await db.Set<MobileDevice>().SingleOrDefaultAsync(d => d.InstallId == info.InstallId, ct);
        if (device is null)
        {
            // review fix R1a-8 (DS4): a NEW personal install beyond the user's cap is refused here, before any token is
            // issued, with the same generic refusal as an install conflict; existing installs still sign in
            var cap = await MobileRules.PersonalDeviceCapAsync(rules, ct);
            var active = await db.Set<MobileDevice>().CountAsync(d => d.RegisteredByUserId == user.Id && d.Status == "active" && d.Mode == "personal", ct);
            if (active >= cap)
            {
                await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "app_user", user.Id, null, new { reason = "device_cap", active }), ct);
                return null;
            }

            device = new MobileDevice
            {
                OrgId = user.OrgId, Id = Ids.New(), InstallId = info.InstallId, RegisteredByUserId = user.Id,
                Platform = info.Platform, DeviceName = Bound(info.DeviceName, 100), OsVersion = Bound(info.OsVersion, 60),
                AppVersion = Bound(info.AppVersion, 40), Build = Bound(info.Build, 40),
                SecretHash = Tokens.Hash(Tokens.New()), // placeholder until the register call issues the real secret (R8-40)
                LastSeenAt = now,
            };
            db.Add(device);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(MobileEvents.DeviceRegistered, "mobile_device", device.Id, null,
                new { platform = device.Platform, mode = device.Mode }), ct);
            return device;
        }

        // K8-105: the sign-in's own pending changes (the replaced staff session) are saved first, so a concurrency retry
        // below re-saves the device row alone
        if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync(ct);
        for (var attempt = 1; ; attempt++)
        {
            if (device.Status != "active")
            {
                await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "mobile_device", device.Id, null, new { reason = "device_" + device.Status }), ct);
                return null;
            }

            if (device.Mode == "personal" && device.RegisteredByUserId != user.Id)
            {
                await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "mobile_device", device.Id, null, new { reason = "install_conflict" }), ct);
                return null;
            }

            device.LastSeenAt = now;
            device.AppVersion = Bound(info.AppVersion, 40) ?? device.AppVersion;
            device.OsVersion = Bound(info.OsVersion, 60) ?? device.OsVersion;
            try
            {
                await db.SaveChangesAsync(ct);
                return device;
            }
            catch (DbUpdateConcurrencyException) when (attempt < DeviceUpsertAttempts)
            {
                // K8-105 (ruling): the device's own report (or an administrator) saved the same row meanwhile. The concurrency
                // check stays: the row is RE-READ and the sign-in's changes re-applied - and the refusals re-checked against
                // what was saved (a device revoked meanwhile is refused) - a bounded number of times, never a refused sign-in
                await db.Entry(device).ReloadAsync(ct);
                if (db.Entry(device).State == EntityState.Detached) return null; // the row is gone: refused (never a guess)
            }
        }
    }

    /// <summary>K8-105: how many times the sign-in's device save is tried before a concurrency conflict answers 412.</summary>
    internal const int DeviceUpsertAttempts = 5;

    private async Task<MobileTokens> IssueAsync(AppUser user, MobileDevice device, IPAddress? source, DateTimeOffset now, CancellationToken ct)
    {
        await ipAllow.EnsureAllowedAsync(user, source, "mobile", ct); // PLT-19: every session-issuing path honours the ranges
        var idleDays = await BoundAsync(MobileSettingBounds.RefreshIdleDays, ct);
        var absoluteDays = await BoundAsync(MobileSettingBounds.RefreshAbsoluteDays, ct);
        var access = Tokens.New();
        var session = new Session
        {
            OrgId = user.OrgId, Id = Ids.New(), UserId = user.Id, Kind = "mobile",
            TokenHash = Tokens.Hash(Tokens.New()), // never a presented value: the cookie validator must match nothing
            StartedAt = now, LastActivityAt = now,
            IdleExpiresAt = now.AddDays(idleDays), AbsoluteExpiresAt = now.AddDays(absoluteDays),
            SourceAddress = source, MobileDeviceId = device.Id, DeviceIdClaimed = device.InstallId.ToString("N"),
            AccessTokenHash = Tokens.Hash(access), AccessExpiresAt = now.AddMinutes(AccessMinutes),
        };
        db.Add(session);
        var refresh = Tokens.New();
        var tokenRow = new MobileRefreshToken
        {
            OrgId = user.OrgId, Id = Ids.New(), SessionId = session.Id, DeviceId = device.Id, FamilyId = Ids.New(),
            TokenHash = Tokens.Hash(refresh), IssuedAt = now, ExpiresAt = now.AddDays(idleDays),
        };
        db.Add(tokenRow);
        await db.SaveChangesAsync(ct);
        actor.SessionId = session.Id;
        // K8-61 (7)+S4: a session for a DIFFERENT person on this device (a workstation or badge switch, any issue path:
        // sign-in, MFA verify, badge) ends the previous people's push registrations here; this person's own stay live
        await push.InvalidateForDeviceUsersAsync(device.Id, "device_user_changed", null, user.Id, ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.SessionIssued, "mobile_device", device.Id, null,
            new { session_kind = "mobile", platform = device.Platform }), ct);
        await RaiseIdempotencyRetentionAsync(user, now, ct); // MR8-09: first device registration raises the window
        var (grant, grantExpires) = await GrantAsync(user.OrgId, user.Id, device.Id, now, ct);
        return new MobileTokens(Compose(user.OrgId, access), session.AccessExpiresAt!.Value, Compose(user.OrgId, refresh),
            tokenRow.ExpiresAt, grant, grantExpires, device.Id);
    }

    /// <summary>
    /// Rotation (Addendum 3.6): one conditional UPDATE claims the presented token; the loser of a race sees zero rows.
    /// A rotated token inside the 10 s grace answers with the SAME successor once; beyond it the whole family is
    /// revoked, the device flagged, the event audited and Administrators notified (MR8-05-AC2).
    /// </summary>
    public async Task<MobileAuthResult> RefreshAsync(MobileRefreshRequest req, IPAddress? source, CancellationToken ct = default)
    {
        if (Parse(req.RefreshToken) is not var (orgId, raw)) throw new UnauthenticatedException();
        await db.BeginTenantScopeAsync(orgId, ct);
        try
        {
            var now = clock.UtcNow;
            var hash = Tokens.Hash(raw);
            actor.OrgId = orgId;
            actor.SourceAddress = source;
            var claimed = await db.Set<MobileRefreshToken>()
                .Where(t => t.TokenHash == hash && t.RotatedAt == null && t.RevokedAt == null && t.ExpiresAt > now && t.DeviceId == req.DeviceId)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.RotatedAt, now)
                    .SetProperty(t => t.UpdatedBy, SystemActor.Id).SetProperty(t => t.RowVersion, t => t.RowVersion + 1), ct);
            if (claimed == 1)
            {
                var result = await RotateAsync(orgId, hash, source, now, ct);
                await db.CommitTenantScopeAsync(ct);
                return result;
            }

            var stale = await db.Set<MobileRefreshToken>().AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
            if (stale is { RotatedAt: { } rotated, RevokedAt: null } && now - rotated <= RotationGrace && stale.DeviceId == req.DeviceId)
            {
                // the same successor, once: the stored grace response is cleared as it is read
                var grace = await TakeGraceAsync(stale.Id, ct);
                if (grace is not null)
                {
                    await db.CommitTenantScopeAsync(ct);
                    return new MobileAuthResult("signed_in", Tokens: grace);
                }
            }

            // review fix R1a-2: ONLY a genuinely rotated token replayed beyond the grace is reuse (Addendum 3.6). An
            // expired, signed-out, admin-revoked or device-mismatched token is a plain refusal with no side effects, and
            // an already-revoked family is never re-flagged or re-notified.
            if (stale is { RotatedAt: not null, RevokedAt: null }) await OnReuseAsync(stale, now, ct);
            // K8-136 F1: a caller who proved the token (hash and device match) learns whether the person or the device is
            // gone (user_deactivated / device_revoked); every other refusal stays the plain 401
            var refusal = stale is not null && stale.DeviceId == req.DeviceId
                ? await RefusalAsync(stale.SessionId, stale.DeviceId, ct)
                : new UnauthenticatedException();
            await db.CommitTenantScopeAsync(ct);
            throw refusal;
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task<MobileAuthResult> RotateAsync(Guid orgId, byte[] presentedHash, IPAddress? source, DateTimeOffset now, CancellationToken ct)
    {
        var row = await db.Set<MobileRefreshToken>().SingleAsync(t => t.TokenHash == presentedHash, ct);
        var session = await db.Set<Session>().SingleOrDefaultAsync(s => s.Id == row.SessionId && s.EndedAt == null, ct);
        var device = await db.Set<MobileDevice>().SingleOrDefaultAsync(d => d.Id == row.DeviceId && d.Status == "active", ct);
        var user = session is null ? null : await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == session.UserId && u.Status == "active", ct);
        if (session is null || device is null || user is null || session.AbsoluteExpiresAt <= now || session.IdleExpiresAt <= now)
        {
            // D37: a deactivated user, revoked device or expired session answers 401; K8-136 F1 names the first two
            throw await RefusalAsync(row.SessionId, row.DeviceId, ct);
        }

        actor.SetUser(orgId, user.Id, user.FullName, session.Id);
        // review fix R1a-9 (PLT-19): rotation honours the address ranges like every session-issuing path; the throw
        // rolls the claim back in RefreshAsync, so the presented token is NOT consumed and NOT treated as reuse
        await ipAllow.EnsureAllowedAsync(user, source, "mobile", ct);
        var idleDays = await BoundAsync(MobileSettingBounds.RefreshIdleDays, ct);
        var access = Tokens.New();
        var refresh = Tokens.New();
        var successor = new MobileRefreshToken
        {
            OrgId = orgId, Id = Ids.New(), SessionId = session.Id, DeviceId = device.Id, FamilyId = row.FamilyId,
            TokenHash = Tokens.Hash(refresh), IssuedAt = now, ExpiresAt = now.AddDays(idleDays),
        };
        db.Add(successor);
        session.AccessTokenHash = Tokens.Hash(access);
        session.AccessExpiresAt = now.AddMinutes(AccessMinutes);
        session.LastActivityAt = now;
        var slid = now.AddDays(idleDays);
        session.IdleExpiresAt = slid < session.AbsoluteExpiresAt ? slid : session.AbsoluteExpiresAt;
        device.LastSeenAt = now;
        var (grant, grantExpires) = await GrantAsync(orgId, user.Id, device.Id, now, ct);
        var tokens = new MobileTokens(Compose(orgId, access), session.AccessExpiresAt.Value, Compose(orgId, refresh),
            successor.ExpiresAt, grant, grantExpires, device.Id);
        // the grace copy answers a replay of the just-rotated token once inside 10 s (a lost response in a dead zone)
        row.GraceResponseEnc = Encoding.UTF8.GetBytes(
            protection.CreateProtector(GracePurpose).ToTimeLimitedDataProtector().Protect(JsonSerializer.Serialize(tokens), RotationGrace));
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.SessionRefreshed, "mobile_device", device.Id, null, new { family_rotations = 1 }), ct);
        return new MobileAuthResult("signed_in", Tokens: tokens);
    }

    /// <summary>K8-136 F1: the refusal of a proven token - user_deactivated, device_revoked or the plain 401 (<see cref="MobileRefreshRefusal"/>).</summary>
    private async Task<DomainException> RefusalAsync(Guid sessionId, Guid deviceId, CancellationToken ct)
    {
        var deviceStatus = await db.Set<MobileDevice>().AsNoTracking().Where(d => d.Id == deviceId)
            .Select(d => d.RevokedAt != null ? "revoked" : d.Status).SingleOrDefaultAsync(ct);
        var userId = await db.Set<Session>().AsNoTracking().Where(s => s.Id == sessionId).Select(s => (Guid?)s.UserId).SingleOrDefaultAsync(ct);
        var userStatus = userId is { } u
            ? await db.Set<AppUser>().AsNoTracking().Where(x => x.Id == u).Select(x => x.Status).SingleOrDefaultAsync(ct)
            : null;
        return MobileRefreshRefusal.For(userStatus, deviceStatus);
    }

    private async Task<MobileTokens?> TakeGraceAsync(Guid rowId, CancellationToken ct)
    {
        var row = await db.Set<MobileRefreshToken>().SingleAsync(t => t.Id == rowId, ct);
        if (row.GraceResponseEnc is null) return null;
        string plain;
        try
        {
            plain = protection.CreateProtector(GracePurpose).ToTimeLimitedDataProtector().Unprotect(Encoding.UTF8.GetString(row.GraceResponseEnc));
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null; // expired grace: handled as reuse by the caller
        }

        row.GraceResponseEnc = null; // once
        await db.SaveChangesAsync(ct);
        return JsonSerializer.Deserialize<MobileTokens>(plain);
    }

    /// <summary>Reuse beyond grace (D2): the whole family is revoked, every session of it ends, the device is flagged.</summary>
    private async Task OnReuseAsync(MobileRefreshToken presented, DateTimeOffset now, CancellationToken ct)
    {
        var family = await db.Set<MobileRefreshToken>().Where(t => t.FamilyId == presented.FamilyId).ToListAsync(ct);
        foreach (var t in family)
        {
            t.RevokedAt ??= now;
            t.GraceResponseEnc = null;
        }

        // 'presented' was read untracked; the flag lands on the tracked family copy of the same row
        (family.SingleOrDefault(t => t.Id == presented.Id) ?? presented).ReuseDetected = true;
        var sessionIds = family.Select(t => t.SessionId).Distinct().ToList();
        foreach (var s in await db.Set<Session>().Where(s => sessionIds.Contains(s.Id) && s.EndedAt == null).ToListAsync(ct))
        {
            s.EndedAt = now;
            s.EndedReason = "revoked";
            s.AccessTokenHash = null;
            s.AccessExpiresAt = null;
        }

        var device = await db.Set<MobileDevice>().SingleOrDefaultAsync(d => d.Id == presented.DeviceId, ct);
        var owner = device is null ? null : await db.Set<AppUser>().Where(u => u.Id == device.RegisteredByUserId).Select(u => u.FullName).SingleOrDefaultAsync(ct);
        var familyUsers = await db.Set<Session>().Where(s => sessionIds.Contains(s.Id)).Select(s => s.UserId).Distinct().ToListAsync(ct);
        await db.SaveChangesAsync(ct);
        // K8-61 (7)+S3: the family's person gets no further push on this device once the family is revoked for reuse
        foreach (var userId in familyUsers) await push.InvalidateForDeviceUsersAsync(presented.DeviceId, "refresh_reuse", userId, null, ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.SessionRefreshReuseDetected, "mobile_device", presented.DeviceId, null,
            new { family_size = family.Count, sessions_ended = sessionIds.Count }), ct);
        await notifier.NotifyAdministratorsAsync("mobile_refresh_reuse", new Dictionary<string, string> { ["name"] = owner ?? "a registered user" },
            "mobile_device", presented.DeviceId, $"reuse:{presented.Id:N}", ct);
    }

    /// <summary>Signs out: ends the session, revokes its refresh family, clears access (MR8-05). Queue handling is on the device (D32).</summary>
    public async Task SignOutAsync(Guid sessionId, string? refreshToken, CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var session = await db.Set<Session>().SingleOrDefaultAsync(s => s.Id == sessionId && s.EndedAt == null, ct);
        if (session is null) return;
        session.EndedAt = now;
        session.EndedReason = "signed_out";
        session.AccessTokenHash = null;
        session.AccessExpiresAt = null;
        // K8-61 (7): signing out ends this person's push registrations on THIS device only (their other devices keep theirs)
        if (session.MobileDeviceId is { } signedOutDevice) await push.InvalidateForDeviceUsersAsync(signedOutDevice, "signed_out", session.UserId, null, ct);
        foreach (var t in await db.Set<MobileRefreshToken>().Where(t => t.SessionId == sessionId && t.RevokedAt == null).ToListAsync(ct))
        {
            t.RevokedAt = now;
            t.GraceResponseEnc = null;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.SessionEnded, "session", sessionId, null, new { reason = "signed_out" }), ct);
    }

    /// <summary>
    /// Bearer validation for the middleware: own short scope like the cookie validator; matches ONLY kind 'mobile' rows
    /// by access_token_hash, so a session cookie value can never authenticate here and vice versa.
    /// </summary>
    public async Task<MobileSessionPrincipal?> ValidateAccessAsync(string bearerValue, CancellationToken ct = default)
    {
        if (Parse(bearerValue) is not var (orgId, raw)) return null;
        var hash = Tokens.Hash(raw);
        var scope = await ScopedDbAsync(orgId, ct);
        if (scope is null) return null;
        var (sdb, dispose) = scope;
        try
        {
            var now = clock.UtcNow;
            var session = await sdb.Set<Session>().AsNoTracking()
                .SingleOrDefaultAsync(s => s.AccessTokenHash == hash && s.Kind == "mobile" && s.EndedAt == null, ct);
            if (session is null || session.AccessExpiresAt is not { } exp || exp <= now || session.AbsoluteExpiresAt <= now || session.IdleExpiresAt <= now) return null;
            var user = await sdb.Set<AppUser>().Where(u => u.Id == session.UserId)
                .Select(u => new { u.FullName, u.Email, u.Status }).SingleOrDefaultAsync(ct);
            if (user is null || user.Status != "active") return null; // D37: deactivated answers 401
            var device = await sdb.Set<MobileDevice>().Where(d => d.Id == session.MobileDeviceId)
                .Select(d => new { d.Id, d.Status, d.Platform, d.InstallId, d.RevokedAt, d.WipeRequestedAt, d.WipeFinalSyncWindowS }).SingleOrDefaultAsync(ct);
            if (device is null || device.Status is "revoked" or "wiped" || device.RevokedAt is not null) return null; // revoke is immediate (PLT-62-AC2)
            // K8-61 (3): during a wipe the bearer lives only inside the final-sync window (requested_at + window); "wipe now"
            // (no window) and an acknowledged wipe past the window answer 401 - the device-secret poll still reaches the device
            if (device.Status is "wipe_requested" or "wipe_acknowledged"
                && (device.WipeFinalSyncWindowS is not { } window || device.WipeRequestedAt is not { } requested || requested.AddSeconds(window) <= now)) return null;
            return new MobileSessionPrincipal(orgId, session.UserId, session.Id, device.Id, device.Platform, user.FullName, user.Email, device.InstallId);
        }
        finally
        {
            await dispose();
        }
    }

    private sealed record ScopedDb(AppDbContext Db, Func<Task> Done);

    private async Task<ScopedDb?> ScopedDbAsync(Guid orgId, CancellationToken ct)
    {
        // validation happens before TenantScopeMiddleware; use the request's context only if it is not already scoped
        if (db.InTenantScope) return new ScopedDb(db, () => Task.CompletedTask);
        using (db.UnscopedRegistryRead())
        {
            var status = await db.Set<Organization>().Where(o => o.Id == orgId).Select(o => o.Status).SingleOrDefaultAsync(ct);
            if (status != "active") return null;
        }

        await db.BeginTenantScopeAsync(orgId, ct);
        return new ScopedDb(db, async () => { if (db.InTenantScope) await db.CommitTenantScopeAsync(CancellationToken.None); });
    }

    /// <summary>
    /// The offline grant (D4; K8-130 MOB-21-AC3): a readable payload {u, d, o, iat, exp, ph, kid} signed with the
    /// installation's ES256 key, which the DEVICE verifies (an edited grant reads expired). Every issue path - sign-in,
    /// MFA verify, badge (all through IssueAsync) and refresh - signs here. Every offline write is still re-authorised at apply.
    /// </summary>
    private async Task<(string Grant, DateTimeOffset ExpiresAt)> GrantAsync(Guid orgId, Guid userId, Guid deviceId, DateTimeOffset now, CancellationToken ct)
    {
        var hours = await BoundAsync(MobileSettingBounds.OfflineSignInHours, ct);
        var expires = now.AddHours(hours);
        return (grants.Sign(new OfflineGrantClaims(userId, deviceId, orgId, now, expires, hours)), expires);
    }

    /// <summary>
    /// MR8-09 (D10, R8-12, RS): the organization's first mobile device raises idempotency.key_retention_hours to 720 by
    /// a system-approved org version of platform.request_limits (the one operator-installed per-organization set),
    /// audited through the rules change log convention. The platform default stays 72 for everyone else.
    /// </summary>
    private async Task RaiseIdempotencyRetentionAsync(AppUser user, DateTimeOffset now, CancellationToken ct)
    {
        var devices = await db.Set<MobileDevice>().CountAsync(ct);
        if (devices != 1) return;
        var current = await rules.IntAsync(RuleSets.RequestLimits, "idempotency.key_retention_hours", ct);
        if (current >= 720) return;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var baseVersion = await db.Set<RuleSet>().Where(s => s.Name == RuleSets.RequestLimits).MaxAsync(s => (int?)s.Version, ct) ?? 1;
        var set = new RuleSet
        {
            OrgId = user.OrgId, Id = Ids.New(), Name = RuleSets.RequestLimits, Version = baseVersion + 1,
            SourceCitation = "Run 8 D10/R8-12: retention must cover the mobile offline window (system change at first device registration)",
            EffectiveFrom = today, Status = "approved", ApprovedBy = SystemActor.Id, ApprovedAt = now,
        };
        db.Add(set);
        db.Add(new RuleValue
        {
            OrgId = user.OrgId, Id = Ids.New(), RuleSetId = set.Id, RuleKey = "idempotency.key_retention_hours",
            ValueKind = "number", ValueNumber = 720, Unit = "hours", EffectiveFrom = today,
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("rules.version.approved", "rule_set", set.Id, new { key_retention_hours = current },
            new { key_retention_hours = 720 }, "First mobile device registered: idempotency retention raised to cover the offline window (D10)"), ct);
    }

    private async Task<int> BoundAsync(MobileSettingBounds.Setting setting, CancellationToken ct) =>
        setting.Clamp((await rules.TryGetAsync(setting.Set, setting.Key, null, ct))?.Number);

    /// <summary>
    /// Run 8 R4a (PLT-53-R8): the issue step of the badge sign-in on the device, run INSIDE the badge service's tenant
    /// scope after the badge and PIN verified. Null (the generic refusal, never tokens) when the address is outside the
    /// person's allow-list (PLT-19-R8-AC2: the denial is audited in its own unit, the route answers the badge's generic
    /// text) or the install is revoked, wiping or another person's (the same refusals as the password path). The session is
    /// an ordinary mobile session of a person whose ONLY role is the baseline Operator and Driver (badge eligibility), so it
    /// carries exactly that limited action set.
    /// </summary>
    public async Task<MobileTokens?> IssueForBadgeAsync(AppUser user, MobileDeviceInfo info, IPAddress? source, CancellationToken ct = default)
    {
        ValidateDevice(info);
        if (!await ipAllow.IsAllowedAsync(user.Id, source, ct))
        {
            await ipAllow.RecordDenialInOwnUnitAsync(user, source, "mobile_badge", ct);
            return null;
        }

        actor.SetUser(user.OrgId, user.Id, user.FullName, null);
        actor.SourceAddress = source;
        var now = clock.UtcNow;
        var device = await UpsertDeviceAsync(user, info, now, ct);
        if (device is null) return null;
        return await IssueAsync(user, device, source, now, ct);
    }

    /// <summary>The install details are present and name a known platform (422 otherwise), checked before any credential is.</summary>
    public static void EnsureDevice(MobileDeviceInfo? info) => ValidateDevice(info!);

    private static void ValidateDevice(MobileDeviceInfo info)
    {
        if (info is null) throw new ValidationException("device", "The install details are missing.");
        if (info.InstallId == Guid.Empty) throw new ValidationException("device", "The install id is missing.");
        if (info.Platform is not ("ios" or "android" or "web")) throw new ValidationException("device", "The platform must be ios, android or web.");
    }

    private static string? Bound(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim() is var t && t.Length <= max ? t : t[..max];

    internal static string Compose(Guid orgId, string token) => $"{orgId:N}.{token}";

    internal static (Guid OrgId, string Token)? Parse(string value)
    {
        var dot = value.IndexOf('.');
        if (dot != 32 || !Guid.TryParseExact(value[..dot], "N", out var orgId)) return null;
        return (orgId, value[(dot + 1)..]);
    }
}

/// <summary>A validated mobile bearer: who, which organization, which session and device.</summary>
/// <param name="InstallId">review fix R1a-10: the authenticated install, the audit device_id of every bearer request.</param>
public sealed record MobileSessionPrincipal(Guid OrgId, Guid UserId, Guid SessionId, Guid DeviceId, string Platform, string FullName, string Email, Guid InstallId);
