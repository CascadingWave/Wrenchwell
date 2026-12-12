using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Mobile;

/// <summary>
/// Run 8 R4a: remote wipe (MOB-20; DeviceRegistry spec DR-4, DR-5, DS2, DS7; D26; R8-40, R8-41; K8-57) and the
/// administrator's mode flag (DR-7, K8-57). The state machine: active (or revoked) -> wipe_requested -> wipe_acknowledged
/// -> wiped; a request may be cancelled only while it is still wipe_requested. The device learns of it through the status
/// poll, authenticated by the device secret ONLY (never the bearer), so it works after a revoke and through the final-sync
/// window; at "wiped" the secret is retired (DS7) and every session and refresh family of the device ends. The row is
/// retired, never deleted, and the server keeps every record the device sent (MOB-20-AC3).
/// Audit (K8-57 (3), DR-5): every request is mobile.device.wipe_requested with final_sync, the last unsynced count and the
/// reason ("wipe now" is final_sync false); mobile.device.wipe_confirmed is written ONLY on the device's "wiped" report.
/// </summary>
public sealed partial class DeviceRegistryService
{
    private static readonly string[] Modes = ["personal", "workstation"];

    /// <summary>POST /devices/{id}/wipe (devices.administer). A reason is required; another organization's id answers not found.</summary>
    public async Task RequestWipeAsync(Guid id, WipeDeviceRequest req, CancellationToken ct = default)
    {
        var reason = Reason(req.Reason) ?? throw new ValidationException("reason", "Give a reason for the wipe.");
        var finalSync = req.FinalSync ?? true;
        var device = await db.Set<MobileDevice>().SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Device");
        if (device.Status is not ("active" or "revoked")) throw new ConflictException("A wipe is already requested or done for this device.");
        int? window = finalSync
            ? MobileSettingBounds.FinalSyncWindowSeconds.Clamp((await rules.TryGetAsync(MobileSettingBounds.SecuritySet, MobileSettingBounds.FinalSyncWindowSeconds.Key, null, ct))?.Number)
            : null;
        var before = device.Status;
        device.Status = "wipe_requested";
        device.WipeRequestedAt = clock.UtcNow;
        device.WipeRequestedBy = actor.ActorId;
        device.WipeFinalSyncWindowS = window;
        // K8-61 (3): "wipe now" ends every session and refresh token of the device at the request; a final-sync wipe keeps
        // the bearer only until requested_at + the window (MobileAuthService.ValidateAccessAsync)
        if (!finalSync) await EndCredentialsAsync(id, device.WipeRequestedAt.Value, ct);
        // R4a (MR8-20, K8-58): a phone ordered wiped gets no further push - its registrations are invalidated now, not at a
        // "wiped" report a lost phone may never send. A cancelled wipe does not revive them; the app re-registers on next start.
        await push.InvalidateForDeviceAsync(id, "device_wipe_requested", ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.DeviceWipeRequested, "mobile_device", id, new { status = before },
            new { status = device.Status, final_sync = finalSync, final_sync_window_s = window, unsynced_count = device.LastUnsyncedCount }, reason), ct);
    }

    /// <summary>POST /devices/{id}/cancel-wipe (devices.administer): back to the status before the request; only while wipe_requested (409 otherwise).</summary>
    public async Task<string> CancelWipeAsync(Guid id, CancelWipeRequest req, CancellationToken ct = default)
    {
        var device = await db.Set<MobileDevice>().SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Device");
        if (device.Status != "wipe_requested") throw new ConflictException("Only a wipe the device has not yet acknowledged can be cancelled.");
        device.Status = device.RevokedAt is null ? "active" : "revoked";
        device.WipeRequestedAt = null;
        device.WipeRequestedBy = null;
        device.WipeFinalSyncWindowS = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.DeviceUpdated, "mobile_device", id, new { status = "wipe_requested" },
            new { status = device.Status, wipe_cancelled = true }, Reason(req.Reason)), ct);
        return device.Status;
    }

    /// <summary>PUT /devices/{id}/mode (devices.administer; DR-7, K8-57): the only way the mode changes; audited with old and new.</summary>
    public async Task<string> SetModeAsync(Guid id, SetDeviceModeRequest req, CancellationToken ct = default)
    {
        var mode = req.Mode?.Trim();
        if (mode is null || !Modes.Contains(mode, StringComparer.Ordinal)) throw new ValidationException("mode", "The mode must be personal or workstation.");
        var device = await db.Set<MobileDevice>().SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Device");
        if (device.Status == "wiped") throw new ConflictException("This device was wiped.");
        if (device.Mode == mode) return mode;
        var old = device.Mode;
        device.Mode = mode;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.DeviceUpdated, "mobile_device", id, new { mode = old }, new { mode }), ct);
        return mode;
    }

    /// <summary>
    /// GET /mobile/devices/{id}/status (Public, device secret ONLY, DS2): what the app must do. Answers for a revoked device;
    /// a wrong, missing or retired secret - or another organization's device - is the same 401. Reads no tenant data.
    /// </summary>
    public Task<DeviceStatusView> PollStatusAsync(Guid deviceId, string? deviceSecret, CancellationToken ct = default) =>
        AsDeviceAsync(deviceId, deviceSecret, write: false, device =>
        {
            var status = device.Status switch
            {
                "active" => "ok",
                _ => device.Status, // revoked | wipe_requested | wipe_acknowledged (a wiped device has no secret left)
            };
            var inWipe = device.Status is "wipe_requested" or "wipe_acknowledged";
            var window = inWipe ? device.WipeFinalSyncWindowS : null;
            return Task.FromResult(new DeviceStatusView(status, window is not null, window ?? 0));
        }, ct);

    /// <summary>
    /// POST /mobile/devices/{id}/status (Public, device secret ONLY): the app's acknowledgement. wipe_acknowledged only
    /// after a request; wiped after a request or an acknowledgement - it retires the secret (DS7), ends every session and
    /// refresh family of the device and is the ONLY place mobile.device.wipe_confirmed is written. A report nobody asked
    /// for changes nothing (409); an unknown state is 422.
    /// </summary>
    public Task<string> ReportStatusAsync(Guid deviceId, string? deviceSecret, DeviceStatusReport report, CancellationToken ct = default) =>
        AsDeviceAsync(deviceId, deviceSecret, write: true, async device =>
        {
            var state = report.State?.Trim();
            if (state is not ("wipe_acknowledged" or "wiped")) throw new ValidationException("state", "The state must be wipe_acknowledged or wiped.");
            if (report.UnsyncedCount is < 0) throw new ValidationException("unsyncedCount", "The unsynced count cannot be negative.");
            var allowed = state == "wipe_acknowledged" ? device.Status == "wipe_requested" : device.Status is "wipe_requested" or "wipe_acknowledged";
            if (!allowed) throw new ConflictException("No wipe was requested for this device.");
            var now = clock.UtcNow;
            var before = device.Status;
            if (report.UnsyncedCount is { } n) device.LastUnsyncedCount = n;
            device.LastSeenAt = now;
            device.Status = state;
            if (state == "wiped")
            {
                device.SecretHash = null; // DS7: the device secret dies with the erase; poll and intake now answer 401
                await EndCredentialsAsync(device.Id, now, ct);
            }

            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(state == "wiped" ? MobileEvents.DeviceWipeConfirmed : MobileEvents.DeviceWipeAcknowledged,
                "mobile_device", device.Id, new { status = before },
                new { status = state, unsynced_count = device.LastUnsyncedCount, final_sync = device.WipeFinalSyncWindowS is not null }), ct);
            return state;
        }, ct);

    /// <summary>
    /// The device-secret credential (R8-40, DS2; the quarantine intake is the model, K8-25): the secret carries its
    /// organization ("{orgN}.{token}"), so the call scopes to that organization BEFORE verifying the sha256 in constant
    /// time. Every failure is the same 401. A write acts as the device's registering user (received-from attribution).
    /// </summary>
    private async Task<T> AsDeviceAsync<T>(Guid deviceId, string? deviceSecret, bool write, Func<MobileDevice, Task<T>> work, CancellationToken ct)
    {
        if (ParseSecret(deviceSecret) is not { } orgId) throw new UnauthenticatedException();
        var opened = false;
        if (!db.InTenantScope)
        {
            using (db.UnscopedRegistryRead())
            {
                var status = await db.Set<Organization>().Where(o => o.Id == orgId).Select(o => o.Status).SingleOrDefaultAsync(ct);
                if (status != "active") throw new UnauthenticatedException();
            }

            await db.BeginTenantScopeAsync(orgId, ct);
            opened = true;
        }
        else if (db.ScopeOrgId != orgId)
        {
            throw new UnauthenticatedException();
        }

        try
        {
            var device = await db.Set<MobileDevice>().SingleOrDefaultAsync(d => d.Id == deviceId, ct) ?? throw new UnauthenticatedException();
            var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(deviceSecret!));
            if (device.SecretHash is not { } stored || !CryptographicOperations.FixedTimeEquals(stored, hash)) throw new UnauthenticatedException();
            if (write)
            {
                actor.OrgId = orgId;
                actor.ActorId = device.RegisteredByUserId;
                actor.ActorKind = ActorKind.User;
                actor.Source = "api";
            }

            var result = await work(device);
            if (opened && db.InTenantScope) await db.CommitTenantScopeAsync(CancellationToken.None);
            return result;
        }
        catch
        {
            if (opened && db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }

    private static Guid? ParseSecret(string? secret)
    {
        if (string.IsNullOrEmpty(secret) || secret.Length > 200) return null;
        var dot = secret.IndexOf('.');
        return dot == 32 && Guid.TryParseExact(secret[..dot], "N", out var orgId) ? orgId : null;
    }

    private static string? Reason(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(500, s.Trim().Length)];
}
