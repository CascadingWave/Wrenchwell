using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 15 R3 (F1649): the credential and access review policy values, read as protected regulated_records pack settings in force for the
/// organization today (the default of the content the switch pinned; nothing when the pack never switched on).
/// </summary>
public static class CredentialPolicy
{
    public static async Task<PackSettingReads.SettingValue> ValueAsync(AppDbContext db, string key, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await PackSettingReads.ResolveAsync(db, RegulatedRecordsPack.Code, null, key, await BusinessDate.DateOfAsync(db, now, ct), ct);
    }

    /// <summary>The approved periodic credential review mode (aging off; the access review is the control).</summary>
    public static async Task<bool> PeriodicAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct) => (await ValueAsync(db, CredentialPolicyKeys.Periodic, now, ct)).Bool;

    /// <summary>A whole-number policy value (0 when unset).</summary>
    public static async Task<int> IntAsync(AppDbContext db, string key, DateTimeOffset now, CancellationToken ct) => (await ValueAsync(db, key, now, ct)).Int ?? 0;
}

/// <summary>
/// Run 15 R3 (REC-33; spec Pack D R3 5): the signing locks of the organization (users.administer: open and cleared history, one by id; another
/// organization's id is the unknown-id 404 by RLS) and the caller's own signing state.
/// </summary>
public sealed class SigningLockService(AppDbContext db, IActorContext actor)
{
    public const string Entity = "Signing lock";

    public async Task<IReadOnlyList<SigningLockView>> ListAsync(bool? open, CancellationToken ct = default)
    {
        var q = db.Set<SigningLock>().AsNoTracking();
        if (open is { } o) q = o ? q.Where(l => l.ClearedAt == null) : q.Where(l => l.ClearedAt != null);
        return await ViewsAsync(await q.OrderByDescending(l => l.LockedAt).ThenByDescending(l => l.Id).Take(500).ToListAsync(ct), ct);
    }

    public async Task<SigningLockView> GetAsync(Guid id, CancellationToken ct = default) =>
        (await ViewsAsync([await db.Set<SigningLock>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException(Entity)], ct))[0];

    public async Task<SigningStatusView> StatusAsync(CancellationToken ct = default)
    {
        var open = await db.Set<SigningLock>().AsNoTracking().Where(l => l.UserId == actor.ActorId && l.ClearedAt == null).Select(l => new { l.Id, l.LockedAt }).FirstOrDefaultAsync(ct);
        return new SigningStatusView(open is not null, open?.LockedAt, open?.Id);
    }

    private async Task<List<SigningLockView>> ViewsAsync(IReadOnlyList<SigningLock> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.UserId).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var recIds = rows.Where(r => r.RecordId != null).Select(r => r.RecordId!.Value).Distinct().ToList();
        var packLabels = await (from p in db.Set<PackRecord>().AsNoTracking()
                                join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                                where recIds.Contains(p.Id)
                                select new { p.Id, Label = t.Name + ": " + p.Title }).ToDictionaryAsync(x => x.Id, x => x.Label, ct);
        return [.. rows.Select(r => new SigningLockView(r.Id, r.UserId, names.GetValueOrDefault(r.UserId), r.LockedAt, r.Failures, r.WindowMinutes, r.RecordType, r.RecordId, r.SiteId,
            r.ClearedAt, r.ClearedBy, r.ClearedByRequestId)
        {
            RecordLabel = r.RecordId is { } id && packLabels.TryGetValue(id, out var label) ? label : r.RecordType,
        })];
    }
}

/// <summary>
/// Run 15 R3 (REC-34, PD12, RC19; spec Pack D R3 4.3): the periodic test of authenticators. While the regulated records pack is on and the
/// credential check interval is set, the Worker gives each active signer (pack_records.sign or work_orders.sign) a check once per interval: pending
/// with a verified authenticator app (notice credential.check_due), not_testable with passkeys only (never a pass), failed with no verified active
/// factor (listed for the administrator). A pending check past its due date lapses once (credential.check_lapsed). The person completes their own
/// check with a code of the authenticator app (the time-step replay guard applies); a wrong code is audited (no code stored) and counts against
/// neither the sign-in lockout nor the signing throttle, with its own limit. Insert and lapse are idempotent (unique key, conditional update).
/// </summary>
public sealed class CredentialCheckService(AppDbContext db, IActorContext actor, IAuditWriter audit, IRefusalAudit refusals, IClock clock, RuleLookup rules, INotifier notifier,
    SignInService signIn, RegulatedRecordsPack pack)
{
    public const string Entity = "Credential check";
    private const string AuthenticatorApp = Run15R3Values.CheckKindAuthenticatorApp;

    // ------------------------------------------------------------------------------------------------ the Worker step (system actor, one organization)

    public async Task<object> RunJobAsync(CancellationToken ct = default)
    {
        var sites = await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        if (!await pack.IsOnAnywhereAsync(sites, ct)) return new { skipped = "pack_off" };
        var now = clock.UtcNow;
        var interval = await CredentialPolicy.IntAsync(db, CredentialPolicyKeys.CheckInterval, now, ct);
        if (interval <= 0) return new { skipped = "interval_not_set" };
        var today = await BusinessDate.DateOfAsync(db, now, ct);
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        // one Worker at a time per organization (two Workers give one row and one notice per person and date)
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"ww.credential_check." + org.ToString("N")}, 0))", ct);

        // the lapse first: a pending check past its due date moves once
        var lapsed = 0;
        foreach (var due in await db.Set<CredentialCheck>().AsNoTracking().Where(c => c.Result == Run15R3Values.CheckPending).ToListAsync(ct))
        {
            if (!CredentialCheckRules.IsLapsed(due.DueOn, today)) continue;
            var moved = await db.Database.ExecuteSqlAsync($"""
                UPDATE app.credential_check SET result = 'lapsed', reason_code = 'lapsed', updated_by = {SystemActor.Id}, row_version = row_version + 1
                WHERE id = {due.Id} AND result = 'pending'
                """, ct);
            if (moved != 1) continue;
            lapsed++;
            await audit.WriteAsync(new AuditEntry(CredentialR3Events.CheckLapsed, CredentialR3Events.CheckEntity, due.Id, new { result = Run15R3Values.CheckPending },
                new { check_id = due.Id, user_id = due.UserId, due_on = due.DueOn, result = Run15R3Values.CheckLapsed, reason_code = Run15R3Values.ReasonLapsed }), ct);
            var name = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == due.UserId).Select(u => u.FullName).SingleOrDefaultAsync(ct) ?? string.Empty;
            await notifier.NotifyAdministratorsAsync(CredentialR3Notices.CheckLapsed,
                new Dictionary<string, string> { ["name"] = name, ["due_on"] = due.DueOn.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) },
                CredentialR3Events.CheckEntity, due.Id, $"{CredentialR3Notices.CheckLapsed}:{due.Id:N}", ct);
        }

        var grace = await CredentialPolicy.IntAsync(db, CredentialPolicyKeys.CheckGrace, now, ct);
        var dueOn = CredentialCheckRules.DueOn(today, grace);
        var signers = await SigningHoldersQuery.SignersAsync(db, now, ct);
        var latest = await db.Set<CredentialCheck>().AsNoTracking().Where(c => signers.Contains(c.UserId)).GroupBy(c => c.UserId)
            .Select(g => new { UserId = g.Key, At = g.Max(c => c.RequestedAt) }).ToDictionaryAsync(x => x.UserId, x => x.At, ct);
        var factors = await db.Set<MfaFactor>().AsNoTracking().Where(f => signers.Contains(f.UserId) && f.Active && f.VerifiedAt != null).Select(f => new { f.UserId, f.Kind }).ToListAsync(ct);
        var created = 0;
        foreach (var person in signers.Order())
        {
            DateOnly? last = latest.TryGetValue(person, out var at) ? await BusinessDate.DateOfAsync(db, at, ct) : null;
            if (!CredentialCheckRules.IsDue(last, today, interval)) continue;
            var kinds = factors.Where(f => f.UserId == person).Select(f => f.Kind).ToHashSet(StringComparer.Ordinal);
            var (result, reason, action) = kinds.Contains(AuthenticatorApp) ? (Run15R3Values.CheckPending, (string?)null, CredentialR3Events.CheckRequested)
                : kinds.Count > 0 ? (Run15R3Values.CheckNotTestable, Run15R3Values.ReasonNoAuthenticatorApp, CredentialR3Events.CheckNotTestable)
                : (Run15R3Values.CheckFailed, Run15R3Values.ReasonNoActiveFactor, CredentialR3Events.CheckFailed);
            var ids = await db.Database.SqlQuery<Guid>($"""
                INSERT INTO app.credential_check (org_id, id, user_id, kind, due_on, result, reason_code, created_by, updated_by)
                VALUES ({org}, uuidv7(), {person}, {AuthenticatorApp}, {dueOn}, {result}, NULLIF({reason ?? string.Empty}, ''), {SystemActor.Id}, {SystemActor.Id})
                ON CONFLICT (org_id, user_id, kind, due_on) DO NOTHING
                RETURNING id AS "Value"
                """).ToListAsync(ct);
            if (ids.Count == 0) continue;
            created++;
            await audit.WriteAsync(new AuditEntry(action, CredentialR3Events.CheckEntity, ids[0], null,
                new { check_id = ids[0], user_id = person, kind = AuthenticatorApp, due_on = dueOn, result, reason_code = reason }), ct);
            if (result == Run15R3Values.CheckPending)
            {
                await notifier.NotifyAsync(new NotifyRequest(CredentialR3Notices.CheckDue, [person],
                    new Dictionary<string, string> { ["due_on"] = dueOn.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) },
                    CredentialR3Events.CheckEntity, ids[0], $"{CredentialR3Notices.CheckDue}:{ids[0]:N}"), ct);
            }
        }

        return new { created, lapsed };
    }

    // ------------------------------------------------------------------------------------------------ the person's own check

    public async Task<CredentialCheckView> MineAsync(CancellationToken ct = default)
    {
        var row = await db.Set<CredentialCheck>().AsNoTracking().Where(c => c.UserId == actor.ActorId && c.Result == Run15R3Values.CheckPending)
            .OrderByDescending(c => c.RequestedAt).FirstOrDefaultAsync(ct);
        return row is null ? new CredentialCheckView(null, actor.ActorId, null, null, null, null, null, null, null) : (await ViewsAsync([row], ct))[0];
    }

    public async Task<CredentialCheckView> CompleteAsync(CompleteCredentialCheck req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new CodedException(403, RegulatedActorGuard.Code, "Only the person completes their own authenticator check.");
        var me = actor.ActorId;
        CredentialCheck row;
        if (req.CheckId is { } named)
        {
            // another person's or another organization's check id is the unknown-id 404 (nothing written)
            row = await db.Set<CredentialCheck>().SingleOrDefaultAsync(c => c.Id == named && c.UserId == me, ct) ?? throw new NotFoundException(Entity);
        }
        else
        {
            row = await db.Set<CredentialCheck>().Where(c => c.UserId == me && c.Result == Run15R3Values.CheckPending).OrderByDescending(c => c.RequestedAt).FirstOrDefaultAsync(ct)
                  ?? throw new CodedException(409, CredentialR3Codes.NoOpenCheck, "You have no authenticator check open.");
        }

        if (row.Result != Run15R3Values.CheckPending) throw new CodedException(409, CredentialR3Codes.NoOpenCheck, "This authenticator check is no longer open.");

        // its own limit: the signature throttle values counted on this check's own failed-attempt event
        var window = await rules.IntAsync(RuleSets.WorkOrderSignature, RuleSets.SignatureFailureWindowMinutes, ct);
        var limit = await rules.IntAsync(RuleSets.WorkOrderSignature, RuleSets.SignatureFailureThrottleCount, ct);
        var from = clock.UtcNow.AddMinutes(-window);
        var wrong = await db.Set<AuditEvent>().AsNoTracking().CountAsync(e => e.Action == CredentialR3Events.CheckAttemptFailed && e.ActorId == me && e.OccurredAt >= from, ct);
        // Run 15 final review (C6): a count of 0 or less is "not set" (the throttle is off), as signature.failure_disable_count 0; never a 429 on every attempt
        if (CredentialCheckThrottle.IsThrottled(limit, wrong)) throw new CodedException(429, CredentialR3Codes.CheckThrottled, "Too many wrong codes. Wait a few minutes, then try again.");

        // Run 16 R4 (FX16-13, C6): the factor recorded is the one the code MATCHED (was the oldest active factor)
        var code = req.Code?.Trim() ?? string.Empty;
        var factor = code.Length == 0 ? null : await signIn.VerifyTotpFactorAsync(me, code, ct);
        if (factor is null)
        {
            await refusals.WriteRequiredAsync(new AuditEntry(CredentialR3Events.CheckAttemptFailed, CredentialR3Events.CheckEntity, row.Id, null,
                new { check_id = row.Id, user_id = me, actor_kind = ActorKinds.ToDb(actor.ActorKind) }), ct);
            throw new ValidationException("code", "That code was not accepted. Enter the current 6-digit code from your authenticator app.");
        }

        var moved = await db.Database.ExecuteSqlAsync($"""
            UPDATE app.credential_check SET result = 'passed', checked_at = now(), factor_id = {factor}, updated_by = {me}, row_version = row_version + 1
            WHERE id = {row.Id} AND result = 'pending'
            """, ct);
        if (moved != 1) throw new CodedException(409, CredentialR3Codes.NoOpenCheck, "This authenticator check is no longer open.");
        await audit.WriteAsync(new AuditEntry(CredentialR3Events.CheckPassed, CredentialR3Events.CheckEntity, row.Id, new { result = Run15R3Values.CheckPending },
            new { check_id = row.Id, user_id = me, factor_id = factor, result = Run15R3Values.CheckPassed }), ct);
        return await GetAsync(row.Id, ct);
    }

    // ------------------------------------------------------------------------------------------------ the administrator's lists

    public async Task<IReadOnlyList<CredentialCheckView>> ListAsync(string? result, CancellationToken ct = default)
    {
        var q = db.Set<CredentialCheck>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(result)) q = q.Where(c => c.Result == result.Trim());
        return await ViewsAsync(await q.OrderByDescending(c => c.RequestedAt).ThenByDescending(c => c.Id).Take(500).ToListAsync(ct), ct);
    }

    public async Task<CredentialCheckView> GetAsync(Guid id, CancellationToken ct = default) =>
        (await ViewsAsync([await db.Set<CredentialCheck>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException(Entity)], ct))[0];

    private async Task<List<CredentialCheckView>> ViewsAsync(IReadOnlyList<CredentialCheck> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.UserId).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return [.. rows.Select(r => new CredentialCheckView(r.Id, r.UserId, names.GetValueOrDefault(r.UserId), r.Kind, r.DueOn, r.RequestedAt, r.CheckedAt, r.Result, r.ReasonCode))];
    }
}

/// <summary>
/// Run 15 R3 (RC13; spec Pack D R3 4.9): an open signing lock and a pending credential request block switching the regulated records pack off for
/// the organization (with the pack off the controlled reset routes are unreachable and a lock would be stuck). A site-scope switch is not blocked:
/// both are organization-wide.
/// </summary>
public sealed class CredentialControlPackBlocker(AppDbContext db) : IPackSwitchBlocker
{
    public const string KindOpenLock = "open_signing_lock";
    public const string KindPendingRequest = "pending_credential_request";

    public async Task<IReadOnlyList<PackSwitchBlockItem>> FindAsync(string packCode, Guid? siteId, CancellationToken ct = default)
    {
        if (packCode != RegulatedRecordsPack.Code || siteId is not null) return [];
        var firstSite = await db.Set<Site>().AsNoTracking().OrderBy(s => s.CreatedAt).Select(s => s.Id).FirstOrDefaultAsync(ct);
        var names = db.Set<AppUser>().AsNoTracking();
        var locks = await (from l in db.Set<SigningLock>().AsNoTracking()
                           join u in names on l.UserId equals u.Id
                           where l.ClearedAt == null
                           select new { l.Id, l.SiteId, u.FullName, l.LockedAt }).ToListAsync(ct);
        var requests = await (from r in db.Set<CredentialResetRequest>().AsNoTracking()
                              join u in names on r.TargetUserId equals u.Id
                              where r.Status == Run15IdentityR2Values.StatusPending
                              select new { r.Id, r.Kind, u.FullName, r.RequestedAt }).ToListAsync(ct);
        return [.. locks.Select(l => new PackSwitchBlockItem(KindOpenLock, Run15R3Values.SigningLockRecordType, l.Id, $"Signing disabled: {l.FullName}", l.SiteId ?? firstSite, l.LockedAt)),
            .. requests.Select(r => new PackSwitchBlockItem(KindPendingRequest, Run15IdentityR2Values.RecordType, r.Id, $"Credential request ({r.Kind.Replace('_', ' ')}): {r.FullName}", firstSite, r.RequestedAt))];
    }
}

/// <summary>Run 16 R4 (FX16-13, C6): the credential check's own throttle: a limit of 0 or less is off (the rule floor keeps new values at 1 or more).</summary>
public static class CredentialCheckThrottle
{
    public static bool IsThrottled(int limit, int wrongAttempts) => limit > 0 && wrongAttempts >= limit;
}
