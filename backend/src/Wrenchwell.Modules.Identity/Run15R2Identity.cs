using Microsoft.Extensions.DependencyInjection;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 15 R2 (REC-20, REC-25; RS-R2-2): who holds a signing permission and who holds an area verb, read inside the caller's tenant scope (RLS):
/// a person holds a verb through an active role assignment or a live team's role (any site), as an active, non-external user. A Part 11
/// signing permission holder holds pack_records.sign, or an active sign-only account, or an active slot roster entry.
/// </summary>
public static class SigningHolders
{
    /// <summary>The active people holding <paramref name="area"/>.<paramref name="action"/> now at any site (own role or live team).</summary>
    public static Task<HashSet<Guid>> HoldersAsync(AppDbContext db, string area, string action, DateTimeOffset now, CancellationToken ct) =>
        SigningHoldersQuery.HoldersAsync(db, area, action, now, ct); // Run 15 R3: the one query, shared with the access review (Data)

    /// <summary>RS-R2-2: whether the person holds a Part 11 signing permission now.</summary>
    public static async Task<bool> IsHolderAsync(AppDbContext db, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        if ((await HoldersAsync(db, Areas.PackRecords, Actions.Sign, now, ct)).Contains(userId)) return true;
        if (await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == userId && a.Kind == R3Values.SignOnlyKind && a.Status == R3Values.AccountActive && a.ExpiresAt > now, ct))
            return true;
        return await db.Set<RecordSlotAssignment>().AsNoTracking().AnyAsync(a => a.AssignedUserId == userId && a.WithdrawnAt == null, ct);
    }

    /// <summary>
    /// Run 16 R3 (FX16-10, C3, RS-R16-10, conservative): the ONE signer definition of the credential rules: a Part 11 holder (IsHolderAsync:
    /// pack_records.sign, sign-only external account, slot assignee) OR a work_orders.sign holder (the SigningHoldersQuery.SignersAsync set the
    /// credential check and the access review read). The reset rule uses it, so resetting an operator or a baseline Technician needs a second
    /// administrator. The attestation guard keeps RC2 (pack_records.sign only) and does not use it.
    /// </summary>
    public static async Task<bool> IsSignerAsync(AppDbContext db, Guid userId, DateTimeOffset now, CancellationToken ct) =>
        await IsHolderAsync(db, userId, now, ct) || (await SigningHoldersQuery.SignersAsync(db, now, userId, ct)).Contains(userId); // OR18: one person, not the set
}

/// <summary>
/// Run 15 R2 (REC-25, PD13, RC2): while the regulated records pack is on for the organization (or a site), a role that grants pack_records.sign is
/// given (directly or to a team) only to people holding an unrevoked identity attestation: 422 identity_attestation_required, with one
/// identity.roleassignment.refused row in its own unit (required). The attestation is read FOR SHARE, so a revoke committed first wins and a
/// grant never follows a committed revoke. work_orders.sign is out of scope (RC2: operators hold it).
/// </summary>
public sealed class SigningAttestationGuard(AppDbContext db, IClock clock, RegulatedRecordsPack pack, IRefusalAudit refusals, IActorContext actor)
{
    public Task EnsureAsync(Guid roleId, IReadOnlyCollection<Guid> people, string route, CancellationToken ct) => CoreAsync(roleId, people, route, false, ct);

    /// <summary>A role edit that adds pack_records.sign: every current holder needs an attestation.</summary>
    public Task EnsureAddingSignAsync(Guid roleId, IReadOnlyCollection<Guid> people, CancellationToken ct) => CoreAsync(roleId, people, "role_edit", true, ct);

    private async Task CoreAsync(Guid roleId, IReadOnlyCollection<Guid> people, string route, bool addsSign, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(people);
        // a system job (tenant provisioning, the test and demo fixtures) is not a grant by a person; every person and machine caller is checked
        if (people.Count == 0 || actor.ActorKind == ActorKind.SystemJob) return;
        var now = clock.UtcNow;
        var signs = addsSign || await (from rp in db.Set<RolePermission>().AsNoTracking()
                           join p in db.Set<Permission>().AsNoTracking() on rp.PermissionId equals p.Id
                           where rp.RoleId == roleId && p.Area == Areas.PackRecords && p.Action == Actions.Sign && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                           select rp.Id).AnyAsync(ct);
        if (!signs) return;
        var sites = await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        if (!await pack.IsOnAnywhereAsync(sites, ct)) return;
        var missing = new List<Guid>();
        foreach (var person in people.Distinct())
        {
            var held = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM app.user_identity_attestation WHERE user_id = {person} AND revoked_at IS NULL FOR SHARE").ToListAsync(ct);
            if (held.Count == 0) missing.Add(person);
        }

        if (missing.Count == 0) return;
        foreach (var person in missing)
        {
            await refusals.WriteRequiredOrFailAsync(new AuditEntry(CredentialRequestEvents.RoleAssignmentRefused, "app_user", person, null,
                new { user_id = person, role_id = roleId, route, code = SigningR2Codes.IdentityAttestationRequired, permission = $"{Areas.PackRecords}.{Actions.Sign}" }, null), ct);
        }

        throw new CodedException(422, SigningR2Codes.IdentityAttestationRequired, SigningR2Codes.IdentityAttestationRequiredText,
            new Dictionary<string, object?> { ["userIds"] = missing });
    }

    /// <summary>REC-25-AC2: the latest attestation of the person (null when none).</summary>
    public static async Task<IdentityAttestationSummary?> SummaryAsync(AppDbContext db, Guid userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var row = await db.Set<UserIdentityAttestation>().AsNoTracking().Where(a => a.UserId == userId).OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id).FirstOrDefaultAsync(ct);
        if (row is null) return null;
        var label = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                           join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                           where l.NameNormalized == "identity verification method" && v.Code == row.MethodCode
                           select v.Label).FirstOrDefaultAsync(ct);
        var by = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == row.VerifiedByUserId).Select(u => u.FullName).SingleOrDefaultAsync(ct);
        return new IdentityAttestationSummary(row.MethodCode, label, row.VerifiedOn, by, row.RevokedAt is null ? "active" : "revoked");
    }
}

/// <summary>
/// Run 15 R2 (REC-20, PD12; fork F1602 with R3's names; F1636): a credential reset of another person by two people. POST /credential-requests
/// (users.administer) records the request (app.credential_reset_request, M266/M267): the caller cannot target themself (422 credential_self_target);
/// one pending request per person and kind (409 request_already_pending). A target who holds no signing permission is applied at once by the one
/// administrator; a signer waits for a second administrator (the approver pool: active users.administer holders other than the requester and the
/// target, notified); with no second administrator the requester applies it alone and the row is flagged (single_administrator, the
/// administrators notified, listed for the access review). Approve (another administrator; the requester 409 second_administrator_required, the
/// target 403) applies in the same transaction under the row lock (two approvals: one applies, the other 409 request_not_pending); past
/// expires_at (the database clock plus security.credential_request_expiry_hours) it is moved to expired and answers 409 request_expired. Reject
/// (a reason) and withdraw (the requester only) end it. Kinds built: second_factor_reset (factors inactive, recovery codes voided, sessions
/// ended) and password_recall (the verifier replaced by a discarded value, must_change set, sessions ended, a reset link to the person only;
/// no administrator ever sees or sets a secret). Every refusal writes identity.credentialreset.refused in its own unit. Another organization's
/// ids are the unknown-id 404 (RLS).
/// </summary>
public sealed class CredentialRequestService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, RuleLookup rules, IRefusalAudit refusals,
    INotifier notifier, MfaService mfa, PasswordResetService resets, IServiceScopeFactory scopes, RegulatedRecordsPack pack)
{
    public const string Entity = "Credential request";
    // Run 15 R3 (REC-32, REC-33): every kind is built (factor_deauthorize, recovery_codes_void and signing_unlock join R2's two)
    private static readonly string[] BuiltKinds = [.. Run15IdentityR2Values.Kinds];

    public async Task<IReadOnlyList<CredentialRequestView>> ListAsync(string? status, bool? flagged, CancellationToken ct = default)
    {
        var q = db.Set<CredentialResetRequest>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status.Trim());
        if (flagged is { } f) q = q.Where(r => r.SingleAdministrator == f);
        return await ViewsAsync(await q.OrderByDescending(r => r.RequestedAt).ThenByDescending(r => r.Id).Take(500).ToListAsync(ct), ct);
    }

    public async Task<CredentialRequestView> GetAsync(Guid id, CancellationToken ct = default) =>
        (await ViewsAsync([await db.Set<CredentialResetRequest>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity)], ct))[0];

    public async Task<CredentialRequestView> CreateAsync(CreateCredentialRequest req, IPAddress? source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await PersonAsync(null, req.TargetUserId, req.Kind, ct); // Run 15 R3 (REC-32-AC4): the refusal row first, with the actor kind
        if (req.TargetUserId is not { } target) throw new ValidationException("targetUserId", "Choose the person whose credential is reset.");
        var kind = req.Kind?.Trim();
        if (string.IsNullOrEmpty(kind) || !Run15IdentityR2Values.Kinds.Contains(kind))
            throw new ValidationException("kind", "Choose password_recall, second_factor_reset, factor_deauthorize, recovery_codes_void or signing_unlock.");
        if (!BuiltKinds.Contains(kind)) throw new CodedException(422, CredentialRequestCodes.KindNotAvailable, "This kind of credential request is not available yet.");
        var reason = req.Reason?.Trim();
        if (reason is null || reason.Length < Run15IdentityR2Values.ReasonMin || reason.Length > Run15IdentityR2Values.ReasonMax)
            throw new ValidationException("reason", $"Say why, in {Run15IdentityR2Values.ReasonMin} to {Run15IdentityR2Values.ReasonMax} characters.");
        var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == target && u.Id != SystemActor.Id && u.Status == "active", ct) ?? throw new NotFoundException("User");
        if (target == actor.ActorId)
        {
            await RefusedAsync(null, target, kind, CredentialRequestCodes.SelfTarget, ct);
            throw new CodedException(422, CredentialRequestCodes.SelfTarget, "You cannot reset your own credential. Ask another administrator.");
        }

        if (await db.Set<CredentialResetRequest>().AsNoTracking().AnyAsync(r => r.TargetUserId == target && r.Kind == kind && r.Status == Run15IdentityR2Values.StatusPending, ct))
            throw AlreadyPending();

        // Run 15 R3 (REC-32-AC1): a factor deauthorization names one active factor of the target (another person's factor: 422, nothing written)
        Guid? factorId = null;
        if (kind == Run15IdentityR2Values.KindFactorDeauthorize)
        {
            if (req.TargetFactorId is not { } f) throw new ValidationException("targetFactorId", "Choose the factor to deauthorize.");
            if (!await db.Set<MfaFactor>().AsNoTracking().AnyAsync(x => x.Id == f && x.UserId == target && x.Active, ct))
            {
                await RefusedAsync(null, target, kind, CredentialR3Codes.FactorNotOfTarget, ct);
                throw new CodedException(422, CredentialR3Codes.FactorNotOfTarget, "That factor is not an active factor of this person.");
            }

            factorId = f;
        }

        // Run 15 R3 (REC-33-AC3): a signing unlock names the target's open signing lock (none: 409)
        Guid? lockId = null;
        if (kind == Run15IdentityR2Values.KindSigningUnlock)
        {
            lockId = await db.Set<SigningLock>().AsNoTracking().Where(l => l.UserId == target && l.ClearedAt == null).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
            if (lockId is null) throw new CodedException(409, CredentialR3Codes.NoOpenLock, "This person's signing is not disabled.");
        }

        var now = clock.UtcNow;
        var dbNow = await DbClock.NowAsync(db, ct);
        var hours = await rules.IntAsync(RuleSets.Security, CredentialRequestRules.ExpiryHours, ct);
        // a signing unlock always follows the signer rule (spec Pack D R3 4.1)
        var signer = kind == Run15IdentityR2Values.KindSigningUnlock || await SigningHolders.IsSignerAsync(db, target, now, ct); // Run 16 R3 (FX16-10)
        var pool = (await SigningHolders.HoldersAsync(db, Areas.Users, Actions.Administer, now, ct)).Where(u => u != actor.ActorId && u != target).ToList();
        var row = new CredentialResetRequest
        {
            OrgId = user.OrgId, Id = Ids.New(), TargetUserId = target, Kind = kind, Reason = reason, RequestedBy = actor.ActorId, RequestedAt = dbNow, TargetIsSigner = signer,
            ExpiresAt = dbNow.AddHours(hours), CreatedBy = actor.ActorId, UpdatedBy = actor.ActorId, TargetFactorId = factorId, SigningLockId = lockId,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.Entry(row).State = EntityState.Detached;
            throw AlreadyPending();
        }

        await audit.WriteAsync(new AuditEntry(CredentialRequestEvents.Requested, CredentialRequestEvents.EntityType, row.Id, null,
            new { request_id = row.Id, target_user_id = target, kind, target_is_signer = signer, expires_at = row.ExpiresAt, actor_kind = ActorKinds.ToDb(actor.ActorKind) }, reason), ct);

        if (signer && pool.Count > 0)
        {
            await notifier.NotifyAsync(new NotifyRequest(CredentialRequestNotices.Pending, pool,
                new Dictionary<string, string> { ["name"] = user.FullName, ["kind"] = KindLabel(kind), ["by"] = actor.ActorName },
                CredentialRequestEvents.EntityType, row.Id, $"{CredentialRequestNotices.Pending}:{row.Id:N}"), ct);
            return (await ViewsAsync([row], ct))[0];
        }

        // a non-signer is reset at once by one administrator; a signer with no second administrator is applied alone and flagged (PD12)
        var single = signer;
        await ApplyAsync(row, user, actor.ActorId, single, dbNow, source, ct);
        if (single)
        {
            await notifier.NotifyAdministratorsAsync(CredentialRequestNotices.Flagged,
                new Dictionary<string, string> { ["name"] = user.FullName, ["kind"] = KindLabel(kind), ["by"] = actor.ActorName },
                CredentialRequestEvents.EntityType, row.Id, $"{CredentialRequestNotices.Flagged}:{row.Id:N}", ct);
        }

        return await GetAsync(row.Id, ct);
    }

    public async Task<CredentialRequestView> ApproveAsync(Guid id, IPAddress? source, CancellationToken ct = default)
    {
        await PersonAsync(id, null, null, ct);
        // a request past expires_at (the database clock) is moved to expired in a unit of its own and the approval answers 409 request_expired
        if (await ExpireIfDueAsync(id, ct)) throw new CodedException(409, CredentialRequestCodes.Expired, "This request expired before it was approved. Make a new request if it is still needed.");
        var peek = await db.Set<CredentialResetRequest>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (peek.Status != Run15IdentityR2Values.StatusPending) throw NotPending();
        if (peek.TargetUserId == actor.ActorId)
        {
            await RefusedAsync(peek.Id, peek.TargetUserId, peek.Kind, CredentialRequestCodes.TargetApproves, ct);
            throw new CodedException(403, CredentialRequestCodes.TargetApproves, "A request about you is decided by another administrator.");
        }

        if (peek.RequestedBy == actor.ActorId)
        {
            await RefusedAsync(peek.Id, peek.TargetUserId, peek.Kind, CredentialRequestCodes.SecondAdministratorRequired, ct);
            throw new CodedException(409, CredentialRequestCodes.SecondAdministratorRequired, "You made this request; another administrator must approve it.");
        }

        // Run 16 R5 (FX16-37, F1717): the expiry is read AFTER the row lock (an expiry during the lock wait is seen), as the reject does: a savepoint
        // before the lock; an expired request is moved to expired in its own unit (rolling back to the savepoint releases the lock) and answered 409
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(ApproveLockSavepoint, ct);
        var row = await LockedAsync(id, ct);
        if (row.Status != Run15IdentityR2Values.StatusPending) throw NotPending();
        var dbNow = await DbClock.NowAsync(db, ct);
        if (row.ExpiresAt <= dbNow)
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(ApproveLockSavepoint, CancellationToken.None);
            db.Entry(row).State = EntityState.Detached;
            await ExpireIfDueAsync(id, ct);
            throw new CodedException(409, CredentialRequestCodes.Expired, "This request expired before it was approved. Make a new request if it is still needed.");
        }

        if (tx is not null) await tx.ReleaseSavepointAsync(ApproveLockSavepoint, ct);
        var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == row.TargetUserId, ct) ?? throw new NotFoundException(Entity);
        await audit.WriteAsync(new AuditEntry(CredentialRequestEvents.Approved, CredentialRequestEvents.EntityType, row.Id, new { status = Run15IdentityR2Values.StatusPending },
            new { request_id = row.Id, target_user_id = row.TargetUserId, kind = row.Kind, approved_by = actor.ActorId, actor_kind = ActorKinds.ToDb(actor.ActorKind) }), ct);
        await ApplyAsync(row, user, actor.ActorId, false, dbNow, source, ct);
        return await GetAsync(row.Id, ct);
    }

    public async Task<CredentialRequestView> RejectAsync(Guid id, DecideCredentialRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await PersonAsync(id, null, null, ct);
        // Run 15 G4 (CR1-5): as the approval does, a request past expires_at is moved to expired (own unit) and the reject answers 409
        // request_expired, so the row records how it really ended (expired, no decider), never rejected
        if (await ExpireIfDueAsync(id, ct)) throw new CodedException(409, CredentialRequestCodes.Expired, "This request expired before it was decided. Make a new request if it is still needed.");
        var reason = DecisionReason(req.Reason);
        // Run 15 G4 (CR2-4): a savepoint before the row lock, so a request that expired while this call waited for the lock can be moved to
        // expired (and audited) in its own unit: rolling back to the savepoint releases the row lock (PostgreSQL releases row locks taken after a
        // savepoint on rollback to it), which the own-unit update needs
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(RejectLockSavepoint, ct);
        var row = await LockedAsync(id, ct);
        if (row.Status != Run15IdentityR2Values.StatusPending) throw NotPending();
        if (row.ExpiresAt <= await DbClock.NowAsync(db, ct))
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(RejectLockSavepoint, CancellationToken.None);
            db.Entry(row).State = EntityState.Detached;
            await ExpireIfDueAsync(id, ct); // the same expire-and-audit as the first check (status expired, no decider, one expired row)
            throw new CodedException(409, CredentialRequestCodes.Expired, "This request expired before it was decided. Make a new request if it is still needed.");
        }

        if (tx is not null) await tx.ReleaseSavepointAsync(RejectLockSavepoint, ct);
        // Run 16 R3 (FX16-1, RS-R16-1): the requester may not reject their own request (they withdraw it); refusal row in its own unit (required)
        if (row.RequestedBy == actor.ActorId)
        {
            await RefusedAsync(row.Id, row.TargetUserId, row.Kind, CredentialRequestCodes.RequesterRejects, ct);
            throw new CodedException(409, CredentialRequestCodes.RequesterRejects, "You made this request. Withdraw it instead, or ask another administrator to decide.");
        }

        if (row.TargetUserId == actor.ActorId)
        {
            await RefusedAsync(row.Id, row.TargetUserId, row.Kind, CredentialRequestCodes.TargetApproves, ct);
            throw new CodedException(403, CredentialRequestCodes.TargetApproves, "A request about you is decided by another administrator.");
        }

        var dbNow = await DbClock.NowAsync(db, ct);
        row.Status = Run15IdentityR2Values.StatusRejected;
        row.DecidedBy = actor.ActorId;
        row.DecidedAt = dbNow;
        row.DecisionReason = reason;
        row.UpdatedBy = actor.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CredentialRequestEvents.Rejected, CredentialRequestEvents.EntityType, row.Id, new { status = Run15IdentityR2Values.StatusPending },
            new { request_id = row.Id, target_user_id = row.TargetUserId, kind = row.Kind, status = row.Status, actor_kind = ActorKinds.ToDb(actor.ActorKind) }, reason), ct);
        return await GetAsync(row.Id, ct);
    }

    public async Task<CredentialRequestView> WithdrawAsync(Guid id, DecideCredentialRequest? req, CancellationToken ct = default)
    {
        await PersonAsync(id, null, null, ct);
        var reason = DecisionReason(req?.Reason);
        var row = await LockedAsync(id, ct);
        if (row.Status != Run15IdentityR2Values.StatusPending) throw NotPending();
        if (row.RequestedBy != actor.ActorId)
        {
            await RefusedAsync(row.Id, row.TargetUserId, row.Kind, "requester_only", ct);
            throw new ForbiddenException("Only the administrator who made the request can withdraw it.");
        }

        row.Status = Run15IdentityR2Values.StatusWithdrawn;
        row.DecidedAt = await DbClock.NowAsync(db, ct);
        row.DecisionReason = reason;
        row.UpdatedBy = actor.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CredentialRequestEvents.Withdrawn, CredentialRequestEvents.EntityType, row.Id, new { status = Run15IdentityR2Values.StatusPending },
            new { request_id = row.Id, target_user_id = row.TargetUserId, kind = row.Kind, status = row.Status, actor_kind = ActorKinds.ToDb(actor.ActorKind) }, reason), ct);
        return await GetAsync(row.Id, ct);
    }

    /// <summary>R3 4.1 (PD1): with the regulated records pack on (organization or a site), the direct administrator reset (POST /users/{id}/mfa-reset) is refused by name (own-unit row).</summary>
    public async Task EnsureDirectResetAllowedAsync(Guid target, CancellationToken ct = default)
    {
        var sites = await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        if (!await pack.IsOnAnywhereAsync(sites, ct)) return;
        await RefusedAsync(null, target, Run15IdentityR2Values.KindSecondFactorReset, CredentialRequestCodes.RequestRequired, ct);
        throw new CodedException(409, CredentialRequestCodes.RequestRequired, "With the regulated records pack on, a second-factor reset is a credential request decided by another administrator.");
    }

    // ------------------------------------------------------------------------------------------------ apply

    /// <summary>
    /// Run 16 R4 (FX16-26, RS-R16-26, conservative): the two-person floor re-derived at the point of change, never trusted from the stored flag:
    /// a signing unlock, or a target who is a signer now (the one signer definition, IsSignerAsync), is never applied by the person who requested
    /// it unless they are the sole administrator (single). Refused 409 second_administrator_required with one identity.credentialreset.refused row.
    /// </summary>
    // OR24 (reviewed): "single" is computed in the same request and transaction, immediately before the change: the request path passes
    // signer AND no second active administrator in the pool read just above it (the PD12 flagged case); the approve path passes false. It is
    // never read from the stored single_administrator flag.
    private async Task EnsureTwoPersonFloorAsync(CredentialResetRequest row, AppUser user, Guid decidedBy, bool single, CancellationToken ct)
    {
        if (single || decidedBy != row.RequestedBy) return;
        if (row.Kind != Run15IdentityR2Values.KindSigningUnlock && !await SigningHolders.IsSignerAsync(db, user.Id, clock.UtcNow, ct)) return;
        await RefusedAsync(row.Id, row.TargetUserId, row.Kind, CredentialRequestCodes.SecondAdministratorRequired, ct);
        throw new CodedException(409, CredentialRequestCodes.SecondAdministratorRequired, "This person is a signer; another administrator must approve the request.");
    }

    private async Task ApplyAsync(CredentialResetRequest row, AppUser user, Guid decidedBy, bool single, DateTimeOffset dbNow, IPAddress? source, CancellationToken ct)
    {
        await EnsureTwoPersonFloorAsync(row, user, decidedBy, single, ct); // Run 16 R4 (FX16-26): before any change
        if (row.Kind == Run15IdentityR2Values.KindSecondFactorReset)
        {
            await mfa.ResetForUserAsync(user.Id, row.Reason, ct);
            await notifier.NotifyAsync(new NotifyRequest(NotificationTypes.MfaReset, [user.Id], new Dictionary<string, string> { ["name"] = user.FullName },
                CredentialRequestEvents.EntityType, row.Id, $"{NotificationTypes.MfaReset}:{row.Id:N}"), ct);
        }
        else if (row.Kind == Run15IdentityR2Values.KindFactorDeauthorize)
        {
            // Run 15 R3 (REC-32-AC1): the one factor inactive, every session of the person ended
            var factor = await db.Set<MfaFactor>().SingleOrDefaultAsync(f => f.Id == row.TargetFactorId && f.UserId == user.Id, ct)
                         ?? throw new CodedException(422, CredentialR3Codes.FactorNotOfTarget, "That factor is not a factor of this person.");
            factor.Active = false;
            await SessionService.EndAllAsync(db, clock, user.Id, "revoked", ct);
            await db.SaveChangesAsync(ct);
        }
        else if (row.Kind == Run15IdentityR2Values.KindRecoveryCodesVoid)
        {
            // Run 15 R3 (REC-32-AC2): the unused recovery codes voided, every session ended; nothing secret is answered or audited
            foreach (var rc in await db.Set<RecoveryCode>().Where(r => r.UserId == user.Id && r.UsedAt == null && r.VoidedAt == null).ToListAsync(ct)) rc.VoidedAt = clock.UtcNow;
            await SessionService.EndAllAsync(db, clock, user.Id, "revoked", ct);
            await db.SaveChangesAsync(ct);
        }
        else if (row.Kind == Run15IdentityR2Values.KindSigningUnlock)
        {
            // the lock is cleared after the request is applied (the M268 trigger reads the applied request): R3EffectsAsync
        }
        else
        {
            var credential = await db.Set<Credential>().SingleOrDefaultAsync(c => c.UserId == user.Id, ct)
                             ?? throw new CodedException(422, CredentialRequestCodes.KindNotAvailable, "This person signs in through the company sign-in service and has no password here.");
            // nobody knows the new verifier (a discarded random value); the person sets a permanent secret through the reset link
            credential.PreviousVerifiers = [.. new[] { credential.PasswordVerifier }.Concat(credential.PreviousVerifiers).Take(20)];
            credential.PasswordVerifier = SignInService.HashPassword(user, Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
            credential.MustChange = true;
            await SessionService.EndAllAsync(db, clock, user.Id, "revoked", ct);
            await db.SaveChangesAsync(ct);
            await resets.IssueForUserAsync(user, source, "credential_recall", ct);
            await notifier.NotifyAsync(new NotifyRequest(CredentialRequestNotices.Password, [user.Id], new Dictionary<string, string> { ["name"] = user.FullName },
                CredentialRequestEvents.EntityType, row.Id, $"{CredentialRequestNotices.Password}:{row.Id:N}"), ct);
        }

        var tracked = await db.Set<CredentialResetRequest>().SingleAsync(r => r.Id == row.Id, ct);
        tracked.Status = Run15IdentityR2Values.StatusApplied;
        tracked.DecidedBy = decidedBy;
        tracked.DecidedAt = dbNow;
        tracked.AppliedAt = dbNow;
        tracked.SingleAdministrator = single;
        tracked.UpdatedBy = actor.ActorId;
        await db.SaveChangesAsync(ct);
        await R3EffectsAsync(tracked, user, decidedBy, ct);
        await audit.WriteAsync(new AuditEntry(CredentialRequestEvents.Applied, CredentialRequestEvents.EntityType, row.Id, new { status = Run15IdentityR2Values.StatusPending },
            new
            {
                request_id = row.Id, target_user_id = row.TargetUserId, kind = row.Kind, single_administrator = single, target_is_signer = row.TargetIsSigner, decided_by = decidedBy,
                actor_kind = ActorKinds.ToDb(actor.ActorKind),
            }), ct);
    }

    /// <summary>
    /// Run 15 R3 (REC-31-AC2, REC-32, REC-33-AC3): after the request is applied, a signing unlock clears the named open lock (cleared_by the decider,
    /// cleared_by_request_id this request; identity.signinglock.cleared); every applied request writes its effect event (ids and kinds only) and tells
    /// the person (credential.recalled).
    /// </summary>
    private async Task R3EffectsAsync(CredentialResetRequest row, AppUser user, Guid decidedBy, CancellationToken ct)
    {
        if (row.Kind == Run15IdentityR2Values.KindSigningUnlock && row.SigningLockId is { } lockId)
        {
            var cleared = await db.Database.ExecuteSqlAsync($"""
                UPDATE app.signing_lock SET cleared_at = now(), cleared_by = {decidedBy}, cleared_by_request_id = {row.Id}, updated_by = {actor.ActorId}, row_version = row_version + 1
                WHERE id = {lockId} AND user_id = {user.Id} AND cleared_at IS NULL
                """, ct);
            if (cleared != 1) throw new CodedException(409, CredentialR3Codes.NoOpenLock, "This person's signing lock was already cleared.");
            await audit.WriteAsync(new AuditEntry(CredentialR3Events.LockCleared, CredentialR3Events.LockEntity, lockId, new { cleared_at = (DateTimeOffset?)null },
                new { signing_lock_id = lockId, user_id = user.Id, cleared_by = decidedBy, cleared_by_request_id = row.Id, actor_kind = ActorKinds.ToDb(actor.ActorKind) }), ct);
        }
        else
        {
            var action = row.Kind == Run15IdentityR2Values.KindFactorDeauthorize ? CredentialR3Events.Deauthorized : CredentialR3Events.Recalled;
            await audit.WriteAsync(new AuditEntry(action, "app_user", user.Id, null,
                new { user_id = user.Id, request_id = row.Id, kind = row.Kind, factor_id = row.TargetFactorId, decided_by = decidedBy, actor_kind = ActorKinds.ToDb(actor.ActorKind) }), ct);
        }

        var recalledData = new Dictionary<string, string> { ["name"] = user.FullName, ["kind"] = KindLabel(row.Kind), ["by"] = actor.ActorName };
        await notifier.NotifyAsync(new NotifyRequest(CredentialR3Notices.Recalled, [user.Id], recalledData,
            CredentialRequestEvents.EntityType, row.Id, $"{CredentialR3Notices.Recalled}:{row.Id:N}"), ct);
        // Run 16 R5 (FX16-40): when the target is a signer, the security contacts get a copy (same data: no link, no secret); the person it is
        // about gets only their own notice
        if (row.TargetIsSigner) await notifier.NotifySecurityContactsAsync(CredentialR3Notices.Recalled, recalledData, CredentialRequestEvents.EntityType, row.Id,
            $"{CredentialR3Notices.Recalled}.sc:{row.Id:N}", ct, [user.Id]);
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private async Task<bool> ExpireIfDueAsync(Guid id, CancellationToken ct)
    {
        // in a unit of its own (the approval is refused and rolls back): a pending row past expires_at moves to expired once, audited in that unit
        if (actor.OrgId is not { } org) return false;
        await using var scope = scopes.CreateAsyncScope();
        var a = scope.ServiceProvider.GetRequiredService<ActorContext>();
        a.OrgId = org;
        a.ActorId = actor.ActorId;
        a.ActorKind = actor.ActorKind;
        a.ActorName = actor.ActorName;
        a.SessionId = actor.SessionId;
        a.RequestId = actor.RequestId;
        a.SourceAddress = actor.SourceAddress;
        a.Source = actor.Source;
        a.ClientOperationKey = actor.ClientOperationKey;
        var sdb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await sdb.BeginTenantScopeAsync(org, ct);
        try
        {
            var due = await sdb.Set<CredentialResetRequest>().AsNoTracking()
                .Where(r => r.Id == id && r.Status == Run15IdentityR2Values.StatusPending).Select(r => new { r.TargetUserId, r.Kind }).SingleOrDefaultAsync(ct);
            var moved = due is not null && await sdb.Database.ExecuteSqlAsync($"""
                UPDATE app.credential_reset_request SET status = 'expired', decided_at = greatest(now(), requested_at), updated_by = {actor.ActorId}, row_version = row_version + 1
                WHERE id = {id} AND status = 'pending' AND expires_at <= now()
                """, ct) == 1;
            if (moved)
                await scope.ServiceProvider.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(CredentialRequestEvents.Expired, CredentialRequestEvents.EntityType, id,
                    new { status = Run15IdentityR2Values.StatusPending },
                    new { request_id = id, target_user_id = due!.TargetUserId, kind = due.Kind, status = Run15IdentityR2Values.StatusExpired, code = CredentialRequestCodes.Expired }), ct);
            await sdb.CommitTenantScopeAsync(ct);
            return moved;
        }
        catch
        {
            if (sdb.InTenantScope) await sdb.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }

    private const string ApproveLockSavepoint = "credential_request_approve_lock";
    private const string RejectLockSavepoint = "credential_reject_lock"; // Run 15 G4 (CR2-4)

    private async Task<CredentialResetRequest> LockedAsync(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.credential_reset_request WHERE id = {id} FOR UPDATE", ct);
        var tracked = await db.Set<CredentialResetRequest>().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity);
        await db.Entry(tracked).ReloadAsync(ct);
        return tracked;
    }

    private Task RefusedAsync(Guid? requestId, Guid target, string kind, string code, CancellationToken ct) =>
        refusals.WriteRequiredOrFailAsync(new AuditEntry(CredentialRequestEvents.Refused, CredentialRequestEvents.EntityType, requestId ?? Guid.Empty, null,
            new { request_id = requestId, target_user_id = target, kind, code, actor_kind = ActorKinds.ToDb(actor.ActorKind) }, null), ct);

    /// <summary>Run 15 R3 (REC-32-AC4, PD10): a non-person actor is refused 403 with one identity.credentialreset.refused row (actor kind) written first.</summary>
    private async Task PersonAsync(Guid? requestId, Guid? target, string? kind, CancellationToken ct)
    {
        if (actor.ActorKind == ActorKind.User) return;
        await RefusedAsync(requestId, target ?? Guid.Empty, kind?.Trim() ?? "unknown", RegulatedActorGuard.Code, ct);
        throw new CodedException(403, RegulatedActorGuard.Code, "Only a person can make or decide a credential request.");
    }

    private static string DecisionReason(string? reason)
    {
        var r = reason?.Trim();
        if (r is null || r.Length < Run15IdentityR2Values.DecisionReasonMin || r.Length > Run15IdentityR2Values.DecisionReasonMax)
            throw new ValidationException("reason", $"Say why, in {Run15IdentityR2Values.DecisionReasonMin} to {Run15IdentityR2Values.DecisionReasonMax} characters.");
        return r;
    }

    private static string KindLabel(string kind) => kind.Replace('_', ' ');

    private static CodedException AlreadyPending() => new(409, CredentialRequestCodes.AlreadyPending, "A request of this kind for this person is already waiting for a decision.");

    private static CodedException NotPending() => new(409, CredentialRequestCodes.NotPending, "This request is no longer pending (it was decided, withdrawn or expired).");

    private async Task<List<CredentialRequestView>> ViewsAsync(IReadOnlyList<CredentialResetRequest> rows, CancellationToken ct)
    {
        var ids = rows.SelectMany(r => new[] { r.TargetUserId, r.RequestedBy, r.DecidedBy ?? Guid.Empty }).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return [.. rows.Select(r => new CredentialRequestView(r.Id, r.TargetUserId, names.GetValueOrDefault(r.TargetUserId), r.Kind, r.Status, r.Reason, r.RequestedBy,
            names.GetValueOrDefault(r.RequestedBy), r.RequestedAt, r.TargetIsSigner, r.SingleAdministrator, r.DecidedBy, r.DecidedBy is { } d ? names.GetValueOrDefault(d) : null,
            r.DecidedAt, r.DecisionReason, r.AppliedAt, r.ExpiresAt))];
    }

}
