using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Notifications;

/// <summary>Audit actions of the push surface (docs/audit/event-catalog.md, Run 8 section; MobileEvents carries the same strings).</summary>
internal static class PushAudit
{
    public const string Registered = "mobile.push.registered";
    public const string Unregistered = "mobile.push.unregistered";
    public const string SettingsChanged = "mobile.push.settings_changed";
}

/// <summary>Data Protection purposes of the push ciphertext columns (house *_enc convention, the mail secret pattern).</summary>
internal static class PushProtection
{
    public const string TokenPurpose = "Wrenchwell.PushToken.v1";
    public const string CredentialPurpose = "Wrenchwell.PushCredential.v1";

    public static byte[] ProtectToken(IDataProtectionProvider p, string token) => p.CreateProtector(TokenPurpose).Protect(Encoding.UTF8.GetBytes(token));

    public static string UnprotectToken(IDataProtectionProvider p, byte[] enc) => Encoding.UTF8.GetString(p.CreateProtector(TokenPurpose).Unprotect(enc));

    public static byte[] ProtectCredential(IDataProtectionProvider p, string credential) =>
        p.CreateProtector(CredentialPurpose).Protect(Encoding.UTF8.GetBytes(credential));
}

/// <summary>Reads of the push state shared by the notifier, the preferences and the dispatch job.</summary>
public static class PushState
{
    /// <summary>The organization's push provider setting in force (approved, not superseded), or null (push off, PH-2).</summary>
    public static Task<PushProviderSetting?> InForceAsync(AppDbContext db, CancellationToken ct) =>
        db.Set<PushProviderSetting>().AsNoTracking().Where(s => s.ApprovedAt != null && s.SupersededAt == null).OrderByDescending(s => s.Version).FirstOrDefaultAsync(ct);

    /// <summary>True when the organization has push enabled (R8-46: push is off until the organization enables it).</summary>
    public static async Task<bool> EnabledAsync(AppDbContext db, CancellationToken ct) => (await InForceAsync(db, ct))?.Enabled == true;

    /// <summary>The live registrations of a person for a provider, on devices that are still active (a revoked or wiped phone gets nothing).</summary>
    public static IQueryable<PushRegistration> Live(AppDbContext db, Guid userId, string provider) =>
        db.Set<PushRegistration>().Where(r => r.UserId == userId && r.Provider == provider && r.InvalidAt == null
            && db.Set<MobileDevice>().Any(d => d.Id == r.DeviceId && d.Status == "active"));
}

/// <summary>
/// Push registrations of the caller's own device (MR8-20, contract P1/P2). The token is stored as Data Protection ciphertext
/// only and never logged, audited or returned. One live registration per device and provider: a re-registration invalidates
/// the live one first (history kept, PH-3). Invalidation is final; rows leave only through the purge (R8-47).
/// </summary>
public sealed class PushRegistrationService(AppDbContext db, IActorContext actor, IAuditWriter audit, IClock clock, IDataProtectionProvider protection)
    : IPushRegistrationInvalidator
{
    private const int MaxTokenLength = 2048;

    /// <summary>Registers a token for <paramref name="callerDeviceId"/> (the bearer's own device); another device answers not found.</summary>
    public async Task<PushRegistrationCreated> RegisterAsync(Guid callerDeviceId, RegisterPushRequest req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var errors = new Dictionary<string, string[]>();
        if (req.DeviceId is null || req.DeviceId == Guid.Empty) errors["deviceId"] = ["Give the device id."];
        if (req.Provider is null || !PushProviders.All.Contains(req.Provider)) errors["provider"] = ["Choose a supported push provider."];
        if (string.IsNullOrWhiteSpace(req.Token)) errors["token"] = ["Give the push token."];
        else if (req.Token.Length > MaxTokenLength) errors["token"] = [$"The push token is longer than {MaxTokenLength} characters."];
        if (req.Platform is null || !PushProviders.Platforms.Contains(req.Platform)) errors["platform"] = ["Choose ios, android or web."];
        if (errors.Count > 0) throw new ValidationException(errors);

        // MR8-20-AC1: only the bearer's own, active device; anything else answers like a device that does not exist
        if (req.DeviceId != callerDeviceId) throw new NotFoundException("Device");
        var device = await db.Set<MobileDevice>().AsNoTracking().Where(d => d.Id == callerDeviceId && d.Status == "active").Select(d => new { d.Id }).SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException("Device");

        var now = clock.UtcNow;
        var live = await db.Set<PushRegistration>().Where(r => r.DeviceId == device.Id && r.Provider == req.Provider && r.InvalidAt == null).ToListAsync(ct);
        foreach (var old in live) old.InvalidAt = now;
        if (live.Count > 0) await db.SaveChangesAsync(ct); // the partial unique index allows one live row: invalidate first

        var row = new PushRegistration
        {
            OrgId = orgId, Id = Ids.New(), UserId = actor.ActorId, DeviceId = device.Id, Provider = req.Provider!, Platform = req.Platform!,
            TokenEnc = PushProtection.ProtectToken(protection, req.Token!.Trim()), RegisteredAt = now,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PushAudit.Registered, "push_registration", row.Id, live.Count == 0 ? null : new { replaced = live.Select(l => l.Id).ToList() },
            new { device_id = device.Id, provider = row.Provider, platform = row.Platform }), ct);
        return new PushRegistrationCreated(row.Id);
    }

    /// <summary>Unregisters one of the caller's own registrations (invalid_at set); another person's or organization's id answers not found.</summary>
    public async Task UnregisterAsync(Guid id, CancellationToken ct = default)
    {
        var row = await db.Set<PushRegistration>().SingleOrDefaultAsync(r => r.Id == id && r.UserId == actor.ActorId, ct) ?? throw new NotFoundException("Push registration");
        if (row.InvalidAt is not null) return; // already invalid: nothing changes (an invalidation is final)
        row.InvalidAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PushAudit.Unregistered, "push_registration", row.Id, new { invalid_at = (DateTimeOffset?)null },
            new { invalid_at = row.InvalidAt, device_id = row.DeviceId, provider = row.Provider, cause = "unregistered" }), ct);
    }

    /// <summary>PH-3: a revoked or wiped device gets no push; every live registration of it is invalidated and audited.</summary>
    public Task<int> InvalidateForDeviceAsync(Guid deviceId, string reason, CancellationToken ct = default) =>
        InvalidateAsync(deviceId, reason, null, null, ct);

    /// <summary>K8-61 (7, S3, S4): one user's registrations on the device, or every user's but one.</summary>
    public Task<int> InvalidateForDeviceUsersAsync(Guid deviceId, string reason, Guid? onlyUserId, Guid? exceptUserId, CancellationToken ct = default)
    {
        if ((onlyUserId is null) == (exceptUserId is null)) throw new ArgumentException("Give exactly one of onlyUserId or exceptUserId.");
        return InvalidateAsync(deviceId, reason, onlyUserId, exceptUserId, ct);
    }

    private async Task<int> InvalidateAsync(Guid deviceId, string reason, Guid? onlyUserId, Guid? exceptUserId, CancellationToken ct)
    {
        var q = db.Set<PushRegistration>().Where(r => r.DeviceId == deviceId && r.InvalidAt == null);
        if (onlyUserId is { } only) q = q.Where(r => r.UserId == only);
        if (exceptUserId is { } except) q = q.Where(r => r.UserId != except);
        var live = await q.ToListAsync(ct);
        if (live.Count == 0) return 0;
        var now = clock.UtcNow;
        foreach (var r in live) r.InvalidAt = now;
        await db.SaveChangesAsync(ct);
        foreach (var r in live)
        {
            await audit.WriteAsync(new AuditEntry(PushAudit.Unregistered, "push_registration", r.Id, new { invalid_at = (DateTimeOffset?)null },
                new { invalid_at = now, device_id = deviceId, provider = r.Provider, cause = NotificationData.Trim(reason, 100) }), ct);
        }

        return live.Count;
    }
}

/// <summary>
/// The organization's push provider settings (MR8-20-AC2/AC3, D41, K8-56; contract P3). Versioned by supersede: a change that
/// leaves push ENABLED is a proposal a DIFFERENT administrator approves; a change that turns push off applies at once (never
/// blocked). The cw_relay provider needs the hosted-exception acknowledgement (DE8c, PLT-04); a live provider other than the
/// fake needs a credential, stored as Data Protection ciphertext and only ever shown as "Set".
/// Run 8 W6-F (K8-109 B1, ruling K8-110): a provider with no sender wired in this process cannot be enabled - neither proposed nor
/// approved (422 on provider) - so no organization believes a push went out that never could.
/// </summary>
public sealed class PushSettingsService(AppDbContext db, IActorContext actor, IAuditWriter audit, IClock clock, IDataProtectionProvider protection, IPushSenders senders)
{
    public const string PendingApproval = "pending_approval";
    public const string Applied = "applied";
    private const int MaxCredentialLength = 8000;

    public async Task<PushSettingsView> GetAsync(CancellationToken ct = default)
    {
        var current = await PushState.InForceAsync(db, ct);
        var pending = await db.Set<PushProviderSetting>().AsNoTracking().Where(s => s.ApprovedAt == null && s.SupersededAt == null).FirstOrDefaultAsync(ct);
        PushSettingsProposal? proposal = null;
        if (pending is not null)
        {
            var name = await db.Set<AppUser>().Where(u => u.Id == pending.ProposedBy).Select(u => u.FullName).SingleOrDefaultAsync(ct);
            proposal = new PushSettingsProposal(pending.Id, pending.Version, pending.Provider, pending.PayloadMode, pending.Enabled, pending.CredentialEnc is { Length: > 0 },
                pending.ProposedBy, name, pending.ProposedAt);
        }

        return current is null
            ? new PushSettingsView(PushProviders.Fake, PushProviders.PayloadMinimal, false, null, null, null, true, false, 0, proposal)
            : new PushSettingsView(current.Provider, current.PayloadMode, current.Enabled, current.CredentialEnc is { Length: > 0 } ? "Set" : null,
                current.HostedExceptionAcknowledgedAt, current.HostedExceptionAcknowledgedBy, current.QuietHoursRespected, current.BadgeCountEnabled, current.Version, proposal);
    }

    public async Task<PushSettingsSaveResult> SaveAsync(SavePushSettingsRequest req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var current = await db.Set<PushProviderSetting>().Where(s => s.ApprovedAt != null && s.SupersededAt == null).FirstOrDefaultAsync(ct);
        var provider = req.Provider?.Trim();
        var payloadMode = string.IsNullOrWhiteSpace(req.PayloadMode) ? PushProviders.PayloadMinimal : req.PayloadMode.Trim();
        var errors = new Dictionary<string, string[]>();
        if (provider is null || !PushProviders.All.Contains(provider)) errors["provider"] = ["Choose a supported push provider."];
        if (!PushProviders.PayloadModes.Contains(payloadMode)) errors["payloadMode"] = ["Choose minimal or work order number."];
        if (req.Credential is { Length: > MaxCredentialLength }) errors["credential"] = [$"The credential is longer than {MaxCredentialLength} characters."];
        if (provider is not null && req.Enabled && !errors.ContainsKey("provider") && !senders.HasSender(provider)) errors["provider"] = [NoSender(provider)];
        if (errors.Count > 0) throw new ValidationException(errors);

        // the credential: a new value replaces it; none keeps the stored one of the same provider (the fake needs none)
        byte[]? credential = !string.IsNullOrWhiteSpace(req.Credential) ? PushProtection.ProtectCredential(protection, req.Credential.Trim())
            : current is not null && current.Provider == provider ? current.CredentialEnc : null;
        if (provider == PushProviders.Fake) credential = null;
        if (req.Enabled && provider != PushProviders.Fake && credential is null) errors["credential"] = ["Enter the provider credential to enable this provider."];

        Guid? ackBy = null;
        DateTimeOffset? ackAt = null;
        var now = clock.UtcNow;
        if (provider == PushProviders.CwRelay)
        {
            if (req.HostedExceptionAcknowledged == true)
            {
                ackBy = actor.ActorId;
                ackAt = now;
            }
            else if (current is { Provider: PushProviders.CwRelay, HostedExceptionAcknowledgedAt: not null })
            {
                ackBy = current.HostedExceptionAcknowledgedBy;
                ackAt = current.HostedExceptionAcknowledgedAt;
            }

            if (req.Enabled && ackAt is null)
            {
                errors["hostedExceptionAcknowledged"] = ["The CascadingWave relay is a hosted exception: acknowledge it to enable this provider."];
            }
        }

        if (errors.Count > 0) throw new ValidationException(errors);

        // one pending proposal per organization: a new one replaces the earlier proposal (which can then never be approved)
        var stale = await db.Set<PushProviderSetting>().Where(s => s.ApprovedAt == null && s.SupersededAt == null).ToListAsync(ct);
        foreach (var s in stale)
        {
            s.SupersededAt = now;
            s.SupersededBy = actor.ActorId;
        }

        if (stale.Count > 0) await db.SaveChangesAsync(ct);

        var version = (await db.Set<PushProviderSetting>().MaxAsync(s => (int?)s.Version, ct) ?? 0) + 1;
        var row = new PushProviderSetting
        {
            OrgId = orgId, Id = Ids.New(), Version = version, Provider = provider!, PayloadMode = payloadMode, Enabled = req.Enabled, CredentialEnc = credential,
            QuietHoursRespected = true, BadgeCountEnabled = false, HostedExceptionAcknowledgedBy = ackBy, HostedExceptionAcknowledgedAt = ackAt,
            ProposedBy = actor.ActorId, ProposedAt = now,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        if (row.Enabled) return new PushSettingsSaveResult(PendingApproval, row.Id); // D41: enabling needs a second administrator

        // turning push off (or changing a disabled configuration) is never blocked: it applies at once, approved by its proposer
        await ApplyAsync(row, current, credentialChanged: !string.IsNullOrWhiteSpace(req.Credential), ct);
        return new PushSettingsSaveResult(Applied, row.Id);
    }

    /// <summary>A second administrator approves a pending proposal; the proposer approving an enabling change is refused.</summary>
    public async Task<PushSettingsSaveResult> ApproveAsync(Guid proposalId, CancellationToken ct = default)
    {
        var row = await db.Set<PushProviderSetting>().SingleOrDefaultAsync(s => s.Id == proposalId, ct) ?? throw new NotFoundException("Push settings proposal");
        if (row.ApprovedAt is not null || row.SupersededAt is not null) throw new ConflictException("This proposal is no longer pending.");
        if (row.Enabled && row.ProposedBy == actor.ActorId)
        {
            throw new ConflictException("A different administrator must approve a change that enables push.");
        }

        // W6-F (K8-109 B1): a proposal made before the fix for a provider with no sender is never put in force
        if (row.Enabled && !senders.HasSender(row.Provider)) throw new ValidationException("provider", NoSender(row.Provider));
        var current = await db.Set<PushProviderSetting>().Where(s => s.ApprovedAt != null && s.SupersededAt == null).FirstOrDefaultAsync(ct);
        await ApplyAsync(row, current, credentialChanged: current is null ? row.CredentialEnc is not null : !SameBytes(current.CredentialEnc, row.CredentialEnc), ct);
        return new PushSettingsSaveResult(Applied, row.Id);
    }

    private async Task ApplyAsync(PushProviderSetting row, PushProviderSetting? current, bool credentialChanged, CancellationToken ct)
    {
        var now = clock.UtcNow;
        if (current is not null && current.Id != row.Id)
        {
            current.SupersededAt = now;
            current.SupersededBy = actor.ActorId;
            await db.SaveChangesAsync(ct); // one version in force: supersede first
        }

        row.ApprovedAt = now < row.ProposedAt ? row.ProposedAt : now;
        row.ApprovedBy = actor.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PushAudit.SettingsChanged, "push_provider_setting", row.Id,
            current is null ? null : new { version = current.Version, provider = current.Provider, payload_mode = current.PayloadMode, enabled = current.Enabled },
            new
            {
                version = row.Version, provider = row.Provider, payload_mode = row.PayloadMode, enabled = row.Enabled, credential_changed = credentialChanged,
                hosted_exception_acknowledged_by = row.HostedExceptionAcknowledgedBy, proposed_by = row.ProposedBy, approved_by = row.ApprovedBy,
            }), ct);
    }

    private static string NoSender(string provider) =>
        $"Push through {provider} is not available on this server: no sender is set up for it, so nothing would reach a phone. Contact CascadingWave support to set one up.";

    private static bool SameBytes(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);
}
