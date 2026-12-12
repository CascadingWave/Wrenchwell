using System.Net;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Password reset by email (PLT-21, R1 carry item; Priya Nair: single-use link, short expiry, no secret in the mail
/// body at rest). The request always gets the same answer, whether or not the address exists, is deactivated or has no
/// password. A known active account gets a single-use token (only its SHA-256 is stored) that expires after the rule
/// data's password_reset.ttl_minutes; the link travels in the path (never a query string) and is handed to the
/// notification service as a secret key (D44), so it is encrypted at rest and never shown in the inbox. A new request
/// supersedes earlier open ones. Completing the reset applies the password policy, ends every session, clears a lockout
/// and is a security event.
/// </summary>
public sealed class PasswordResetService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, RuleLookup rules, PasswordPolicy policy,
    SignInService signIn, INotifier notifier)
{
    public const string LinkPrefix = "/password-reset#"; // C-16: token in the fragment

    public async Task RequestAsync(PasswordResetRequestBody req, IPAddress? source, CancellationToken ct = default)
    {
        var org = await signIn.ResolveOrganizationAsync(req.Organization, ct);
        var email = (req.Email ?? string.Empty).Trim().ToLowerInvariant();
        if (org is not { Status: "active" } || email.Length is 0 or > 320) return;

        await db.BeginTenantScopeAsync(org.Value.Id, ct);
        try
        {
            actor.OrgId = org.Value.Id;
            actor.SourceAddress = source;
            actor.Source = "ui";
            var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.EmailNormalized == email && u.Status == "active", ct);
            var hasPassword = user is not null && await db.Set<Credential>().AnyAsync(c => c.UserId == user.Id, ct);
            if (user is null || !hasPassword)
            {
                // nothing is sent and nothing reveals it; the attempt is still a security event without the address
                await audit.WriteAsync(new AuditEntry(SecurityActions.PasswordResetRequested, "sign_in", Guid.Empty, null, new { outcome = "no_account" }), ct);
                await db.CommitTenantScopeAsync(ct);
                return;
            }

            actor.ActorId = user.Id;
            actor.ActorKind = ActorKind.User;
            actor.ActorName = user.FullName;
            var now = clock.UtcNow;

            // R6f finding 10 (D84): one reset email per account per cooldown (rule data); a request inside it sends nothing,
            // keeps the earlier link valid and gets the same generic answer; the throttled attempt is a security event
            var cooldown = await rules.IntAsync(IdentityRules.Set, IdentityRules.PasswordResetCooldownMinutes, ct);
            if (await db.Set<PasswordResetRequest>().AnyAsync(r => r.UserId == user.Id && r.RequestedAt > now.AddMinutes(-cooldown), ct))
            {
                await audit.WriteAsync(new AuditEntry(SecurityActions.PasswordResetRequested, "app_user", user.Id, null, new { outcome = "throttled" }), ct);
                await db.CommitTenantScopeAsync(ct);
                return;
            }

            await IssueForUserAsync(user, source, "sent", ct);
            await db.CommitTenantScopeAsync(ct);
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// Run 15 R2 (REC-20, R3 4.1 password_recall): a single-use reset link issued to the person only, inside the caller's tenant scope (an approved
    /// credential request); earlier open links are superseded; the administrator never sees the link (it travels as a secret key of the notice).
    /// </summary>
    public async Task IssueForUserAsync(AppUser user, IPAddress? source, string outcome, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        var now = clock.UtcNow;
        foreach (var open in await db.Set<PasswordResetRequest>().Where(r => r.UserId == user.Id && r.UsedAt == null && r.ExpiresAt > now).ToListAsync(ct))
        {
            open.UsedAt = now; // superseded by the new request
        }

        var ttl = await rules.IntAsync(RuleSets.Security, "password_reset.ttl_minutes", ct);
        var token = Tokens.New();
        var row = new PasswordResetRequest
        {
            OrgId = user.OrgId, Id = Ids.New(), UserId = user.Id, TokenHash = Tokens.Hash(token), RequestedAt = now, ExpiresAt = now.AddMinutes(ttl),
            RequestedFrom = source,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SecurityActions.PasswordResetRequested, "app_user", user.Id, null, new { outcome, expires_at = row.ExpiresAt }), ct);
        await notifier.NotifyAsync(new NotifyRequest(NotificationTypes.PasswordReset, [user.Id],
            new Dictionary<string, string> { ["name"] = user.FullName, ["link"] = $"{LinkPrefix}{user.OrgId:N}.{token}" },
            "app_user", user.Id, SecretKeys: ["link"]), ct);
    }

    public async Task<PasswordResetPeek?> PeekAsync(string token, CancellationToken ct = default) =>
        await WithRequestAsync(token, async (r, user, orgName) =>
        {
            var min = await db.Set<TenantConfiguration>().Select(c => c.PasswordMinLength).SingleAsync(ct);
            return new PasswordResetPeek(orgName, r.ExpiresAt, min);
        }, commit: false, ct);

    /// <summary>Sets the new password; false when the link is unknown, used or expired (the caller answers a generic not-found).</summary>
    public async Task<bool> CompleteAsync(string token, PasswordResetCompleteBody req, CancellationToken ct = default) =>
        await WithRequestAsync(token, async (r, user, _) =>
        {
            actor.ActorId = user.Id;
            actor.ActorKind = ActorKind.User;
            actor.ActorName = user.FullName;
            var cred = await db.Set<Credential>().SingleAsync(c => c.UserId == user.Id, ct);
            var history = new[] { cred.PasswordVerifier }.Concat(cred.PreviousVerifiers).ToList();
            await policy.EnsureAcceptableAsync(user, req.Password, history, ct);
            var now = clock.UtcNow;
            cred.PreviousVerifiers = history.Take(20).ToArray();
            cred.PasswordVerifier = SignInService.HashPassword(user, req.Password!);
            cred.PasswordSetAt = now;
            cred.MustChange = false;
            cred.FailedAttempts = 0;
            cred.LockedUntil = null;
            r.UsedAt = now;
            await SessionService.EndAllAsync(db, clock, user.Id, "revoked", ct);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(IdentityActions.PasswordReset, "app_user", user.Id, null, new { request_id = r.Id }), ct);
            return true;
        }, commit: true, ct);

    private async Task<T?> WithRequestAsync<T>(string token, Func<PasswordResetRequest, AppUser, string, Task<T>> work, bool commit, CancellationToken ct)
    {
        var dot = token.IndexOf('.');
        if (dot != 32 || !Guid.TryParseExact(token[..dot], "N", out var orgId)) return default;
        string orgName;
        using (db.UnscopedRegistryRead())
        {
            var org = await db.Set<Organization>().Where(o => o.Id == orgId).Select(o => new { o.Name, o.Status }).SingleOrDefaultAsync(ct);
            if (org is null || org.Status != "active") return default;
            orgName = org.Name;
        }

        await db.BeginTenantScopeAsync(orgId, ct);
        try
        {
            actor.OrgId = orgId;
            var hash = Tokens.Hash(token[(dot + 1)..]);
            var r = await db.Set<PasswordResetRequest>().SingleOrDefaultAsync(x => x.TokenHash == hash, ct);
            var user = r is null ? null : await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == r.UserId && u.Status == "active", ct);
            if (r is null || user is null || r.UsedAt is not null || r.ExpiresAt <= clock.UtcNow)
            {
                await db.RollbackTenantScopeAsync(ct);
                return default;
            }

            var result = await work(r, user, orgName);
            if (commit) await db.CommitTenantScopeAsync(ct);
            else await db.RollbackTenantScopeAsync(ct);
            return result;
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }
}
