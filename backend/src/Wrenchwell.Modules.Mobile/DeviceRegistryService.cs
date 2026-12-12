using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Mobile;

/// <summary>
/// Device registry (PLT-62, MOB-23; DeviceRegistry spec sections 4-5): registration completes the install row the
/// sign-in created, the registry lists native devices AND browser sessions, revoke ends every session and refresh
/// family of the device in the same transaction. Rows are retired, never deleted (D35).
/// </summary>
public sealed partial class DeviceRegistryService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, RuleLookup rules,
    Wrenchwell.Modules.Notifications.Contracts.IPushRegistrationInvalidator push)
{
    /// <summary>
    /// Completes registration of the caller's own install and issues the device secret EXACTLY once (DR-1, R8-40, DS2).
    /// Idempotent by install id: a repeat answers the device id with no secret. The caller must be signed in on this
    /// device (the endpoint passes the bearer's device id).
    /// </summary>
    public async Task<RegisterDeviceResult> RegisterAsync(Guid bearerDeviceId, RegisterDeviceRequest req, CancellationToken ct = default)
    {
        var device = await db.Set<MobileDevice>().SingleOrDefaultAsync(d => d.InstallId == req.Device.InstallId, ct) ?? throw new NotFoundException("Device");
        if (device.Id != bearerDeviceId) throw new NotFoundException("Device"); // another install's id answers not found (spec 4)
        if (device.Status != "active") throw new NotFoundException("Device");
        var cap = await MobileRules.PersonalDeviceCapAsync(rules, ct); // review fix R1a-8: the one shared cap reader
        if (device.Mode == "personal" && device.SecretIssuedAt is null)
        {
            var active = await db.Set<MobileDevice>().CountAsync(
                d => d.RegisteredByUserId == device.RegisteredByUserId && d.Status == "active" && d.Mode == "personal" && d.Id != device.Id, ct);
            if (active >= cap) throw new ConflictException($"This account already has {active + 1} active devices. Revoke one in the registry first.");
        }

        Apply(device, req.Device);
        string? secret = null;
        var reissued = false;
        if (device.SecretIssuedAt is null)
        {
            // R2 (K8-25): the secret carries the organization like the refresh token ("{orgN}.{token}"), so the
            // quarantine intake - the one pre-auth caller of this credential - can scope BEFORE verifying the hash.
            secret = $"{device.OrgId:N}.{NewToken()}";
            device.SecretHash = HashToken(secret);
            device.SecretIssuedAt = clock.UtcNow;
        }
        else if (req.MissingSecret == true)
        {
            // fix 3 (74739ad #1, RS, K8-30): the answer that carried the one-time secret was lost on the wire, so the
            // bearer's OWN active install may ask for a ROTATION - the old hash dies with the swap, the reissue is
            // audited, and the quarantine intake credential is never permanently stranded. Bounded by construction:
            // a valid bearer on this very install (the id checks above), never another device, never pre-auth.
            secret = $"{device.OrgId:N}.{NewToken()}";
            device.SecretHash = HashToken(secret);
            device.SecretIssuedAt = clock.UtcNow;
            reissued = true;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.DeviceUpdated, "mobile_device", device.Id, null,
            reissued ? new { registered = true, mode = device.Mode, reissued = true } : (object)new { registered = true, mode = device.Mode }), ct);
        return new RegisterDeviceResult(device.Id, secret);
    }

    /// <summary>App-reported details of the caller's own device (MOB-23). A different device's id answers not found.</summary>
    public async Task UpdateOwnAsync(Guid bearerDeviceId, Guid deviceId, UpdateOwnDeviceRequest req, CancellationToken ct = default)
    {
        if (deviceId != bearerDeviceId) throw new NotFoundException("Device");
        var device = await db.Set<MobileDevice>().SingleOrDefaultAsync(d => d.Id == deviceId && d.Status == "active", ct) ?? throw new NotFoundException("Device");
        Apply(device, new MobileDeviceInfo(device.InstallId, device.Platform, req.DeviceName, req.OsVersion, req.AppVersion, req.Build));
        if (req.UnsyncedCount is { } n and >= 0) device.LastUnsyncedCount = n;
        device.LastSeenAt = clock.UtcNow;
        var damaged = req.StoreDamaged == true;
        if (damaged)
        {
            // Run 8 W5a (MR8-11-AC5, K8-101 (5)): one damaged-store report adds one (M208); a report without the flag adds nothing
            device.StoreDamagedCount += 1;
            device.LastStoreDamagedAt = device.LastSeenAt;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.DeviceUpdated, "mobile_device", device.Id, null,
            damaged ? new { unsynced = device.LastUnsyncedCount, store_damaged = true, store_damaged_count = device.StoreDamagedCount } : (object)new { unsynced = device.LastUnsyncedCount }), ct);
    }

    /// <summary>The registry (PLT-62-AC1): native devices and open browser sessions, no secret or token value, paged.</summary>
    public async Task<(IReadOnlyList<DeviceRow> Items, int Total)> ListAsync(string? kind, string? status, int page, int pageSize, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var now = clock.UtcNow;
        var staleDays = Math.Clamp(await RuleOr("device_stale_days", 14, ct), 1, 365);
        var staleBefore = now.AddDays(-staleDays);
        // review fix R1a-6: browser sessions are always "active", so a status filter other than active excludes them;
        // each source is counted in the database and fetched only up to the requested page, then merged by last seen
        var wantNative = kind is null or "native";
        var wantBrowser = (kind is null or "browser") && (string.IsNullOrWhiteSpace(status) || status == "active");
        var reach = page * pageSize;
        var native = db.Set<MobileDevice>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) native = native.Where(d => d.Status == status);
        var browser = db.Set<Session>().AsNoTracking().Where(s => s.EndedAt == null && s.Kind != "mobile" && s.Kind != "api");
        var total = (wantNative ? await native.CountAsync(ct) : 0) + (wantBrowser ? await browser.CountAsync(ct) : 0);
        var rows = new List<DeviceRow>();
        if (wantNative)
        {
            rows.AddRange(await (from d in native
                                 join u in db.Set<AppUser>() on d.RegisteredByUserId equals u.Id
                                 orderby d.LastSeenAt descending
                                 select new DeviceRow(d.Id, "native", u.Id, u.FullName, d.DeviceName, d.Platform, d.AppVersion, d.Mode, d.Status,
                                     d.LastSeenAt, d.LastSyncAt, d.LastUnsyncedCount,
                                     d.Status == "active" && (d.LastSyncAt == null || d.LastSyncAt < staleBefore), d.StoreDamagedCount)).Take(reach).ToListAsync(ct));
        }

        if (wantBrowser)
        {
            rows.AddRange(await (from s in browser
                                 join u in db.Set<AppUser>() on s.UserId equals u.Id
                                 orderby s.LastActivityAt descending
                                 select new DeviceRow(s.Id, "browser", u.Id, u.FullName, s.DeviceDescription, null, null, null,
                                     "active", s.LastActivityAt, null, null, false, null)).Take(reach).ToListAsync(ct));
        }

        var ordered = rows.OrderByDescending(r => r.LastSignInAt ?? DateTimeOffset.MinValue).ThenBy(r => r.Id);
        return (ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList(), total);
    }

    public async Task<DeviceDetail> GetAsync(Guid id, CancellationToken ct = default)
    {
        var staleDays = Math.Clamp(await RuleOr("device_stale_days", 14, ct), 1, 365);
        var staleBefore = clock.UtcNow.AddDays(-staleDays);
        var d = await db.Set<MobileDevice>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Device");
        var user = await db.Set<AppUser>().Where(u => u.Id == d.RegisteredByUserId).Select(u => u.FullName).SingleAsync(ct);
        var row = new DeviceRow(d.Id, "native", d.RegisteredByUserId, user, d.DeviceName, d.Platform, d.AppVersion, d.Mode, d.Status,
            d.LastSeenAt, d.LastSyncAt, d.LastUnsyncedCount, d.Status == "active" && (d.LastSyncAt == null || d.LastSyncAt < staleBefore), d.StoreDamagedCount);
        return new DeviceDetail(row, d.RevokedAt, d.RevokedReason, d.WipeRequestedAt, d.RowVersion);
    }

    /// <summary>
    /// Revoke (PLT-62-AC2, DR-3): ONE transaction ends every session with this device and revokes every refresh family,
    /// sets status revoked with when, who and why, audits, and never touches server data. Tokens end at once because the
    /// server holds sessions (D2). An Administrator may revoke their own device (edge case 5; the screen warns).
    /// K8-61 (3)+S6: on a device mid-wipe (wipe_requested / wipe_acknowledged) the same cut applies but the wipe status is
    /// kept, with the revoke's when, who and why recorded beside it; an already revoked or wiped device is 409.
    /// </summary>
    public async Task RevokeAsync(Guid id, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 3) throw new ValidationException("reason", "Give a reason for the revoke.");
        var device = await db.Set<MobileDevice>().SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Device");
        // K8-61 (3)+S6: a device mid-wipe may still be revoked - every credential is cut at once and the wipe status and
        // intent are KEPT (the app still learns of the wipe through the device-secret poll); revoked and wiped stay 409
        if (device.Status is not ("active" or "wipe_requested" or "wipe_acknowledged") || device.RevokedAt is not null)
        {
            throw new ConflictException("This device is not active.");
        }
        var now = clock.UtcNow;
        var before = device.Status;
        if (device.Status == "active") device.Status = "revoked";
        device.RevokedAt = now;
        device.RevokedBy = actor.ActorId;
        device.RevokedReason = reason.Trim();
        await EndCredentialsAsync(id, now, ct);

        // R4a (MR8-20): a revoked phone keeps no live push registration - invalidated (audited) in this same unit of work
        await push.InvalidateForDeviceAsync(id, "device_revoked", ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.DeviceRevoked, "mobile_device", id, new { status = before }, new { status = device.Status }, reason.Trim()), ct);
    }

    /// <summary>Ends every open session of the device and revokes every live refresh token (revoke, "wipe now", wiped).</summary>
    private async Task EndCredentialsAsync(Guid deviceId, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var s in await db.Set<Session>().Where(s => s.MobileDeviceId == deviceId && s.EndedAt == null).ToListAsync(ct))
        {
            s.EndedAt = now;
            s.EndedReason = "revoked";
            s.AccessTokenHash = null;
            s.AccessExpiresAt = null;
        }

        foreach (var t in await db.Set<MobileRefreshToken>().Where(t => t.DeviceId == deviceId && t.RevokedAt == null).ToListAsync(ct))
        {
            t.RevokedAt = now;
            t.GraceResponseEnc = null;
        }
    }

    private void Apply(MobileDevice device, MobileDeviceInfo info)
    {
        if (!string.IsNullOrWhiteSpace(info.DeviceName)) device.DeviceName = Bound(info.DeviceName, 100);
        if (!string.IsNullOrWhiteSpace(info.OsVersion)) device.OsVersion = Bound(info.OsVersion, 60);
        if (!string.IsNullOrWhiteSpace(info.AppVersion)) device.AppVersion = Bound(info.AppVersion, 40);
        if (!string.IsNullOrWhiteSpace(info.Build)) device.Build = Bound(info.Build, 40);
    }

    private static string? Bound(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim() is var t && t.Length <= max ? t : t[..max];

    private async Task<int> RuleOr(string key, int fallback, CancellationToken ct)
    {
        var v = await rules.TryGetAsync(RuleSets.MobileSecurity, key, null, ct);
        return v?.Number is { } n ? (int)n : fallback;
    }

    /// <summary>High-entropy token, sha256 stored only (module-local: cross-module calls go through Contracts).</summary>
    internal static string NewToken() =>
        Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static byte[] HashToken(string token) => System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token));
}
