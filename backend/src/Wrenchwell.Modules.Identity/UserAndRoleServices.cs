using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Users (PLT-15): invite, edit, deactivate (never delete), role assignments with site scope, last-administrator
/// protection, no self-grant. Runs inside the request's tenant scope.
/// </summary>
public sealed class UserService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, RuleLookup rules, Wrenchwell.Modules.Retention.Contracts.IRetentionStamper stamper,
    Wrenchwell.Modules.Notifications.Contracts.INotifier notifier, Wrenchwell.Modules.Operations.Contracts.ITenantLimits limits, IAccessEvaluator access, GrantCeiling ceiling,
    IEnumerable<IUserDeactivationListener> deactivationListeners, SigningAttestationGuard attestations, SigningGrantTrainingCheck training)
{
    /// <summary>
    /// Server sort (UX1 contract E): name (the item's fullName, also accepted as "fullName"), email, employee number and
    /// status. The Run 1 values "email", "-name" and "status" without a direction keep their Run 1 meaning.
    /// </summary>
    private static readonly SortMap<AppUser> ListSorts = SortMap<AppUser>.By(u => u.Id)
        .Key("name", u => u.FullName).Key("fullName", u => u.FullName).Key("email", u => u.EmailNormalized)
        .Key("employeeNumber", u => u.EmployeeNumberNormalized).Key("status", u => u.Status);

    public async Task<Page<UserListItem>> ListAsync(PageRequest req, CancellationToken ct = default)
    {
        var size = Math.Clamp(req.PageSize, 1, await rules.IntAsync(RuleSets.Operational, "page.max_size", ct));
        var q = db.Set<AppUser>().Where(u => u.Id != SystemActor.Id);
        if (!string.IsNullOrWhiteSpace(req.Status)) q = q.Where(u => u.Status == req.Status);
        if (!string.IsNullOrWhiteSpace(req.Search))
        {
            var s = req.Search.Trim().ToLowerInvariant();
            q = q.Where(u => u.EmailNormalized.Contains(s) || u.FullName.ToLower().Contains(s) || (u.EmployeeNumberNormalized != null && u.EmployeeNumberNormalized.Contains(s)));
        }

        var total = await q.CountAsync(ct);
        var legacy = string.IsNullOrWhiteSpace(req.Dir) ? req.Sort?.Trim() : null;
        q = legacy switch
        {
            "email" => q.OrderBy(u => u.EmailNormalized).ThenBy(u => u.Id),
            "-name" => q.OrderByDescending(u => u.FullName).ThenBy(u => u.Id),
            "status" => q.OrderBy(u => u.Status).ThenBy(u => u.FullName).ThenBy(u => u.Id),
            _ => ListSorts.Apply(q, new SortRequest(req.Sort, req.Dir)) ?? q.OrderBy(u => u.FullName).ThenBy(u => u.Id),
        };
        var page = Math.Max(1, req.Page);
        var users = await q.Skip((page - 1) * size).Take(size)
            .Select(u => new { u.Id, u.FullName, u.Email, u.EmployeeNumber, u.Status }).ToListAsync(ct);
        var ids = users.Select(u => u.Id).ToList();
        var now = clock.UtcNow;
        var roles = await (from ra in db.Set<RoleAssignment>()
                           join r in db.Set<Role>() on ra.RoleId equals r.Id
                           where ids.Contains(ra.UserId) && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                           select new { ra.UserId, r.Name }).ToListAsync(ct);
        var lastSignIn = await db.Set<Session>().Where(s => ids.Contains(s.UserId)).GroupBy(s => s.UserId)
            .Select(g => new { g.Key, Last = g.Max(s => s.StartedAt) }).ToDictionaryAsync(x => x.Key, x => x.Last, ct);
        var badges = await new PerformerQualificationStamper(db, clock).ForUsersAsync(ids, null, ct); // Run 14 R6 (REF-59-AC3)
        var items = users.Select(u => new UserListItem(u.Id, u.FullName, u.Email, u.EmployeeNumber, u.Status,
            roles.Where(r => r.UserId == u.Id).Select(r => r.Name).Distinct().OrderBy(n => n).ToList(),
            lastSignIn.TryGetValue(u.Id, out var l) ? l : null, badges.GetValueOrDefault(u.Id))).ToList();
        return new Page<UserListItem>(items, total, page, size);
    }

    public async Task<UserDetail> GetAsync(Guid id, CancellationToken ct = default)
    {
        var u = await db.Set<AppUser>().SingleOrDefaultAsync(x => x.Id == id && x.Id != SystemActor.Id, ct) ?? throw new NotFoundException("User");
        var assignments = await AssignmentsAsync(id, ct);
        var mfa = await db.Set<MfaFactor>().AnyAsync(f => f.UserId == id && f.Active && f.VerifiedAt != null, ct);
        var now = clock.UtcNow;
        var sessions = await db.Set<Session>().CountAsync(s => s.UserId == id && s.EndedAt == null && s.IdleExpiresAt > now, ct);
        return new UserDetail(u.Id, u.FullName, u.Email, u.EmployeeNumber, u.Status, u.PrimarySiteId, u.TimeZone, u.IsOperatorDriver,
            u.DeactivatedAt, u.DeactivationReason, mfa, u.RowVersion, assignments, sessions)
        {
            IdentityAttestation = await SigningAttestationGuard.SummaryAsync(db, id, ct), // Run 15 R2 (REC-25-AC2)
            Factors = await db.Set<MfaFactor>().AsNoTracking().Where(f => f.UserId == id && f.Active && f.VerifiedAt != null).OrderBy(f => f.EnrolledAt)
                .Select(f => new UserFactorView(f.Id, f.Label, f.Kind)).ToListAsync(ct), // Run 15 R3 (REC-32)
        };
    }

    public async Task<IReadOnlyList<RoleAssignmentView>> AssignmentsAsync(Guid userId, CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var rows = await (from ra in db.Set<RoleAssignment>()
                          join r in db.Set<Role>() on ra.RoleId equals r.Id
                          join sc in db.Set<SiteScope>() on ra.SiteScopeId equals sc.Id
                          where ra.UserId == userId && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                          orderby r.Name
                          select new { ra.Id, ra.RoleId, r.Name, sc.AppliesToAll, ra.SiteScopeId, ra.EffectiveFrom, ra.EffectiveTo, ra.GrantReason }).ToListAsync(ct);
        var scopeIds = rows.Select(r => r.SiteScopeId).ToList();
        var sites = await db.Set<SiteScopeSite>().Where(s => scopeIds.Contains(s.SiteScopeId)).ToListAsync(ct);
        return rows.Select(r => new RoleAssignmentView(r.Id, r.RoleId, r.Name, r.AppliesToAll,
            sites.Where(s => s.SiteScopeId == r.SiteScopeId).Select(s => s.SiteId).ToList(), r.EffectiveFrom, r.EffectiveTo, r.GrantReason)).ToList();
    }

    public Task<InviteUserResult> InviteAsync(InviteUserRequest req, CancellationToken ct = default) => InviteAsync(req, null, ct);

    /// <summary>
    /// Run 7 ONB-R7-1 (RB-7): the same invitation made by a users import row; <paramref name="importBatchId"/> (null for the Users screen)
    /// is written into the user.invited payload with source import. Behaviour is otherwise unchanged.
    /// </summary>
    public async Task<InviteUserResult> InviteAsync(InviteUserRequest req, Guid? importBatchId, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(req.FullName)) errors["fullName"] = ["Enter the person's name."];
        if (string.IsNullOrWhiteSpace(req.Email) || !req.Email.Contains('@') || req.Email.Length > 320) errors["email"] = ["Enter a valid email address."];
        if (errors.Count > 0) throw new ValidationException(errors);
        // R6f finding 1 (D84): a person invites (a machine never receives a one-time accept link), and attaching a role at
        // invite needs users.administer, exactly like assigning one; users.create alone invites a person holding no role
        if (actor.ActorKind == ActorKind.ServiceAccount) throw new ForbiddenException("Only a person can invite users.");
        var roleId = req.RoleId is { } r && r != Guid.Empty ? r : (Guid?)null;
        if (roleId is not null && ActorKinds.IsEvaluated(actor.ActorKind)
            && !(await access.ForUserAsync(actor.ActorId, null, ct)).Has(Areas.Users, Actions.Administer))
        {
            throw new ForbiddenException("Attaching a role needs the users administer permission. Invite without a role, or ask an administrator.");
        }

        // R6k F7 (D91): an unknown or retired role is a field error (422), answered before the ceiling (which would be 403)
        if (roleId is { } named && !await db.Set<Role>().AnyAsync(x => x.Id == named && x.Status == "active", ct))
        {
            throw new ValidationException("roleId", "Choose an active role.");
        }

        // R6j C1 (D90): the grant ceiling is checked before anything is written, so a refused invitation leaves no user,
        // no invitation and no accept link behind (the shared GrantCeiling, R6k D91)
        // CO-R7-18 row 18 (G1, RS): a role on named sites with no site named is a field error, answered before the ceiling
        if (roleId is not null && !req.AllSites && !(req.SiteIds ?? []).Any()) throw new ValidationException("siteIds", "Choose at least one site, or all sites.");
        if (roleId is { } ceilingRole) await ceiling.EnsureRoleWithinAsync(ceilingRole, req.AllSites, req.SiteIds, ct);

        // a request-rate limit only (PLT-49); there is no seat limit on users (P2, PLT-42 AC3)
        await limits.EnsureWithinAsync(Wrenchwell.Modules.Operations.Contracts.LimitKinds.RequestsPerPeriod, 1, ct);
        var email = req.Email.Trim();
        if (await db.Set<AppUser>().AnyAsync(u => u.EmailNormalized == email.ToLower() && u.Status != "deactivated", ct))
        {
            throw new ValidationException("email", "A user with this email already exists in this organization.");
        }

        var user = new AppUser
        {
            OrgId = orgId, Id = Ids.New(), FullName = req.FullName.Trim(), Email = email, EmployeeNumber = Blank(req.EmployeeNumber),
            Status = "invited", PrimarySiteId = req.PrimarySiteId, IsOperatorDriver = req.IsOperatorDriver,
        };
        db.Add(user);
        await db.SaveChangesAsync(ct);
        IReadOnlyList<Wrenchwell.Modules.Identity.Contracts.GrantWarningView> warnings = [];
        if (roleId is { } attach)
        {
            (_, warnings) = await AssignCoreAsync(user.Id, new AssignRoleRequest(attach, req.AllSites, req.SiteIds, string.IsNullOrWhiteSpace(req.Reason) ? "Invited" : req.Reason), true, ct);
        }

        var token = Tokens.New();
        var ttl = await rules.IntAsync(RuleSets.Security, "invitation.ttl_hours", ct);
        var inv = new Invitation
        {
            OrgId = orgId, Id = Ids.New(), Email = email, InvitedBy = actor.ActorId,
            IntendedAssignments = JsonSerializer.Serialize(new { roleId, req.AllSites, siteIds = req.SiteIds ?? [] }),
            IssuedAt = clock.UtcNow, ExpiresAt = clock.UtcNow.AddHours(ttl), TokenHash = Tokens.Hash(token), ResultingUserId = user.Id,
        };
        db.Add(inv);
        await db.SaveChangesAsync(ct);
        object payload = importBatchId is { } batchId
            ? new { user.FullName, user.Email, user.EmployeeNumber, role_id = roleId, req.AllSites, req.IsOperatorDriver, import_batch_id = batchId, source = "import" }
            : new { user.FullName, user.Email, user.EmployeeNumber, role_id = roleId, req.AllSites, req.IsOperatorDriver };
        await audit.WriteAsync(new AuditEntry("user.invited", "app_user", user.Id, null, payload), ct);
        var acceptPath = $"/invitation#{orgId:N}.{token}"; // C-16: token in the fragment, never in the path
        await EmailInvitationAsync(user, acceptPath, inv.ExpiresAt, ct);
        return new InviteUserResult(user.Id, inv.Id, acceptPath, inv.ExpiresAt, warnings);
    }

    /// <summary>
    /// When the organization has its own mail server, the invitation is also emailed through the notification service
    /// (PLT-27/PLT-28); the one-time link is still returned to the administrator either way (decision D27).
    /// </summary>
    private async Task EmailInvitationAsync(AppUser user, string acceptPath, DateTimeOffset expiresAt, CancellationToken ct)
    {
        if (!await notifier.MailConfiguredAsync(ct)) return;
        var organization = await db.Set<TenantConfiguration>().Select(c => c.LicenseeDisplayName).SingleAsync(ct);
        await notifier.NotifyAsync(new Wrenchwell.Modules.Notifications.Contracts.NotifyRequest(
            Wrenchwell.Modules.Notifications.Contracts.NotificationTypes.Invitation, [user.Id],
            new Dictionary<string, string>
            {
                ["name"] = user.FullName, ["organization"] = organization, ["link"] = acceptPath,
                ["expires"] = expiresAt.ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture),
            }, "app_user", user.Id, SecretKeys: ["link"]), ct);
    }

    public async Task<UserDetail> UpdateAsync(Guid id, UpdateUserRequest req, CancellationToken ct = default)
    {
        var u = await db.Set<AppUser>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("User");
        if (u.RowVersion != req.RowVersion) throw new ConcurrencyException();
        if (string.IsNullOrWhiteSpace(req.FullName)) throw new ValidationException("fullName", "Enter the person's name.");
        if (req.TimeZone is not null && !await TimeZones.IsValidAsync(db, req.TimeZone, ct)) throw new ValidationException("timeZone", "Choose a time zone from the list.");
        var before = new { u.FullName, u.EmployeeNumber, u.PrimarySiteId, u.TimeZone };
        u.FullName = req.FullName.Trim();
        u.EmployeeNumber = Blank(req.EmployeeNumber);
        u.PrimarySiteId = req.PrimarySiteId;
        u.TimeZone = Blank(req.TimeZone);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("user.updated", "app_user", u.Id, before, new { u.FullName, u.EmployeeNumber, u.PrimarySiteId, u.TimeZone }), ct);
        return await GetAsync(id, ct);
    }

    public async Task<IReadOnlyList<DeactivationEndsQualifications.Ended>> DeactivateAsync(Guid id, DeactivateUserRequest req, CancellationToken ct = default)
    {
        // Run 13 R4 (FLT-47-AC2, RS roles): a deactivation (which ends inspector roles) is a person's action: an AI actor and a rule, import or sync
        // source are refused 403 (the system's own expiry of a sign-only account keeps working)
        if (actor.ActorKind is ActorKind.Ai or ActorKind.Rule || actor.Source is "import_batch" or "rule" or "sync" or "ai")
            throw new CodedException(403, RegulatedActorGuard.Code, RegulatedActorGuard.Message);
        if (string.IsNullOrWhiteSpace(req.Reason)) throw new ValidationException("reason", "Give a reason for deactivation.");
        if (id == actor.ActorId) throw new ForbiddenException("You cannot deactivate your own account.");
        var u = await db.Set<AppUser>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("User");
        if (u.RowVersion != req.RowVersion) throw new ConcurrencyException();
        if (u.Status == "deactivated") throw new ConflictException("This user is already deactivated.");
        await EnsureNotLastAdministratorAsync(id, null, ct);
        u.Status = "deactivated";
        u.DeactivatedAt = clock.UtcNow;
        u.DeactivatedBy = actor.ActorId;
        u.DeactivationReason = req.Reason.Trim();
        await SessionService.EndAllAsync(db, clock, id, "deactivated", ct);
        foreach (var k in await db.Set<ApiKey>().Where(k => k.UserId == id && k.RevokedAt == null).ToListAsync(ct)) k.RevokedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("user.deactivated", "app_user", u.Id, new { status = "active" }, new { u.Status }, req.Reason), ct);
        // the user's retention clock starts at deactivation (record type "user", trigger deactivated)
        await stamper.StampAsync(Wrenchwell.Modules.Retention.Contracts.RecordTypes.User, u.Id, u.DeactivatedAt!.Value, ct);
        // Run 3 R2a (spec Requests 5.2): other modules react in the same transaction (an intake link left without reviewers is disabled)
        foreach (var listener in deactivationListeners) await listener.UserDeactivatedAsync(u.Id, ct);
        // Run 13 R4 (FLT-47-AC2, FL6): the qualifications of types flagged ends_on_deactivation end on the business date, same transaction
        // Run 13 Gate 4 (CS13-25): the ended date is the date at the person's primary site (FLT-47 Design: the home site zone), else the organization's
        var ended = u.PrimarySiteId is { } home ? await R5Reads.LocalDateAsync(db, home, clock.UtcNow, ct) : await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        return await DeactivationEndsQualifications.EndAsync(db, audit, u.Id, ended, actor.ActorId, req.Reason.Trim(), ct);
    }

    /// <summary>PLT-15 AC5: a deactivated user is reactivated with a reason; history keeps the same permanent id.</summary>
    public async Task ReactivateAsync(Guid id, DeactivateUserRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Reason)) throw new ValidationException("reason", "Give a reason for reactivation.");
        var u = await db.Set<AppUser>().SingleOrDefaultAsync(x => x.Id == id && x.Id != SystemActor.Id, ct) ?? throw new NotFoundException("User");
        if (u.RowVersion != req.RowVersion) throw new ConcurrencyException();
        if (u.Status != "deactivated") throw new ConflictException("Only a deactivated user can be reactivated.");
        if (await db.Set<AppUser>().AnyAsync(x => x.Id != id && x.EmailNormalized == u.EmailNormalized && x.Status != "deactivated", ct))
        {
            throw new ConflictException("Another active user now uses this email address.");
        }

        var hasCredential = await db.Set<Credential>().AnyAsync(c => c.UserId == id, ct);
        var before = new { u.Status, u.DeactivatedAt, u.DeactivationReason };
        u.Status = hasCredential ? "active" : "invited";
        u.DeactivatedAt = null;
        u.DeactivatedBy = null;
        u.DeactivationReason = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("user.reactivated", "app_user", u.Id, before, new { u.Status }, req.Reason.Trim()), ct);
    }

    /// <summary>
    /// PLT-15 AC3: withdraw the pending invitation of an invited person (R6 closure, D82). The link stops working at once
    /// (acceptance needs a pending invitation); the person stays listed as invited and can be invited again; audited with
    /// old and new values and the reason.
    /// </summary>
    public async Task WithdrawInvitationAsync(Guid id, DeactivateUserRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Reason)) throw new ValidationException("reason", "Give a reason for withdrawing the invitation.");
        var u = await db.Set<AppUser>().SingleOrDefaultAsync(x => x.Id == id && x.Id != SystemActor.Id, ct) ?? throw new NotFoundException("User");
        if (u.RowVersion != req.RowVersion) throw new ConcurrencyException();
        var invitations = await db.Set<Invitation>().Where(i => i.ResultingUserId == id && i.Status == "pending").ToListAsync(ct);
        if (invitations.Count == 0) throw new ConflictException("There is no pending invitation to withdraw.");
        foreach (var inv in invitations) inv.Status = "withdrawn";
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("invitation.withdrawn", "app_user", u.Id, new { status = "pending", invitations = invitations.Count },
            new { status = "withdrawn", invitations = invitations.Count }, req.Reason.Trim()), ct);
    }

    /// <summary>PLT-16 AC6: the permissions a person held at the end of a business day (organization time zone).</summary>
    public async Task<object> EffectiveAccessAsync(Guid id, DateOnly? asOf, Wrenchwell.Modules.Access.Contracts.IAccessEvaluator access, CancellationToken ct = default)
    {
        if (!await db.Set<AppUser>().AnyAsync(x => x.Id == id && x.Id != SystemActor.Id, ct)) throw new NotFoundException("User");
        DateTimeOffset? at = null;
        if (asOf is { } day)
        {
            var next = day.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var org = db.ScopeOrgId!.Value;
            var start = await db.Database.SqlQuery<DateTimeOffset>(
                $"SELECT ({next}::date::timestamp AT TIME ZONE o.default_time_zone) AS \"Value\" FROM platform.organization o WHERE o.id = {org}").SingleAsync(ct);
            at = start.AddTicks(-10);
        }

        var result = await access.ForUserAsync(id, at, ct);
        return new
        {
            asOf,
            permissions = result.PermissionKeys.ToList(),
            sites = result.Grants.ToDictionary(g => g.Key, g => g.Value.AllSites ? (object)"all" : g.Value.SiteIds.ToList()),
        };
    }

    public async Task<Guid> AssignAsync(Guid userId, AssignRoleRequest req, CancellationToken ct = default) => (await AssignCoreAsync(userId, req, false, ct)).Id;

    /// <summary>Run 15 R4 (REC-47): the assignment with its advisory training warnings (the route answer {id, warnings}).</summary>
    public async Task<Wrenchwell.Modules.Identity.Contracts.RoleAssignedView> AssignWithWarningsAsync(Guid userId, AssignRoleRequest req, CancellationToken ct = default)
    {
        var (id, warnings) = await AssignCoreAsync(userId, req, false, ct);
        return new Wrenchwell.Modules.Identity.Contracts.RoleAssignedView(id, warnings);
    }

    private async Task<(Guid Id, IReadOnlyList<Wrenchwell.Modules.Identity.Contracts.GrantWarningView> Warnings)> AssignCoreAsync(Guid userId, AssignRoleRequest req, bool invitation,
        CancellationToken ct)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (userId == actor.ActorId && actor.ActorKind == ActorKind.User) throw new ForbiddenException("You cannot change your own roles.");
        if (string.IsNullOrWhiteSpace(req.Reason)) throw new ValidationException("reason", "Give a reason for the assignment.");
        var role = await db.Set<Role>().SingleOrDefaultAsync(r => r.Id == req.RoleId && r.Status == "active", ct) ?? throw new ValidationException("roleId", "Choose an active role.");
        if (!await db.Set<AppUser>().AnyAsync(u => u.Id == userId && u.Status != "deactivated", ct)) throw new NotFoundException("User");
        // CO-R7-18 row 18 (G1, RS): an empty named-site list is a field error, answered before the ceiling (never a vacuous pass)
        if (!req.AllSites && !(req.SiteIds ?? []).Any()) throw new ValidationException("siteIds", "Choose at least one site, or all sites.");
        await ceiling.EnsureRoleWithinAsync(role.Id, req.AllSites, req.SiteIds, ct);
        // Run 15 R2 (REC-25, PD13): attestation before a Part 11 signing permission. F1640 (RS): the role an INVITATION attaches is exempt (nobody can
        // be attested before the account exists); the signing-time backstop signature_identity_unverified and signersWithoutAttestation cover them
        if (!invitation) await attestations.EnsureAsync(role.Id, [userId], "user_role_assignment", ct);
        // Run 9 R4 (PEN-33, PEN-31-AC7; K526, RS identity): an external account's access is fixed when it is created: a further grant is refused,
        // and named external_role_not_read_only when the role holds more than view
        if (await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == userId, ct))
        {
            await ExternalAccountService.EnsureReadOnlyAsync(db, role.Id, clock.UtcNow, ct);
            throw new CodedException(422, IdentityR4Codes.ExternalRoleFixed, "An external account keeps the role it was created with. Create a new external account instead.");
        }

        Guid scopeId;
        if (req.AllSites)
        {
            scopeId = await db.Set<SiteScope>().Where(s => s.AppliesToAll).OrderBy(s => s.Id).Select(s => s.Id).FirstAsync(ct);
        }
        else
        {
            var siteIds = (req.SiteIds ?? []).Distinct().ToList();
            if (siteIds.Count == 0) throw new ValidationException("siteIds", "Choose at least one site, or all sites.");
            if (await db.Set<Site>().CountAsync(s => siteIds.Contains(s.Id), ct) != siteIds.Count) throw new ValidationException("siteIds", "One of the sites was not found.");
            var scope = new SiteScope { OrgId = orgId, Id = Ids.New(), AppliesToAll = false };
            db.Add(scope);
            foreach (var s in siteIds) db.Add(new SiteScopeSite { OrgId = orgId, Id = Ids.New(), SiteScopeId = scope.Id, SiteId = s });
            scopeId = scope.Id;
        }

        var ra = new RoleAssignment
        {
            OrgId = orgId, Id = Ids.New(), UserId = userId, RoleId = role.Id, SiteScopeId = scopeId, EffectiveFrom = clock.UtcNow,
            GrantedBy = actor.ActorId, GrantReason = req.Reason.Trim(),
        };
        db.Add(ra);
        await db.SaveChangesAsync(ct);
        // Run 15 R4 (REC-47, D6, RD5): the advisory e-record training warning after the row is saved and before the grant's audit row; never a block.
        // Run 16 R5 (FX16-43, RS-R5-6, F1863): an invitation's role is checked too when a person or an API key invites (a new account holds no
        // training, so ers_training_missing); the users import goes through InviteAsync, so it writes the same row per signer. An invitation made
        // by a system job (the dev seed, provisioning) answers no advisory (nobody is there to read it; the signers report still lists the state).
        // The attestation skip for invitations (F1640) is unchanged.
        IReadOnlyList<Wrenchwell.Modules.Identity.Contracts.GrantWarningView> warnings = invitation && !ActorKinds.IsEvaluated(actor.ActorKind) ? []
            : await training.CheckAsync(userId, role.Id, role.Name, req.AllSites ? null : (req.SiteIds ?? []).Distinct().ToList(), ct);
        await audit.WriteAsync(new AuditEntry("role_assignment.granted", "app_user", userId, null,
            new { role = role.Name, req.AllSites, site_ids = req.SiteIds ?? [] }, req.Reason), ct);
        return (ra.Id, warnings);
    }

    public async Task RevokeAssignmentAsync(Guid assignmentId, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("reason", "Give a reason.");
        var ra = await db.Set<RoleAssignment>().SingleOrDefaultAsync(x => x.Id == assignmentId && x.EffectiveTo == null, ct) ?? throw new NotFoundException("Role assignment");
        if (ra.UserId == actor.ActorId && actor.ActorKind == ActorKind.User) throw new ForbiddenException("You cannot change your own roles.");
        await EnsureNotLastAdministratorAsync(ra.UserId, ra.Id, ct);
        ra.EffectiveTo = clock.UtcNow;
        ra.RevokedBy = actor.ActorId;
        ra.RevokeReason = reason.Trim();
        await SessionService.EndAllAsync(db, clock, ra.UserId, "role_changed", ct);
        await db.SaveChangesAsync(ct);
        var role = await db.Set<Role>().Where(r => r.Id == ra.RoleId).Select(r => r.Name).SingleAsync(ct);
        await audit.WriteAsync(new AuditEntry("role_assignment.revoked", "app_user", ra.UserId, new { role }, null, reason), ct);
    }

    /// <summary>
    /// The last active holder of users.administer cannot be deactivated or lose the assignment that gives it
    /// (fn-idn-last-admin-protection).
    /// </summary>
    private async Task EnsureNotLastAdministratorAsync(Guid userId, Guid? removingAssignment, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var adminHolders = await (from ra in db.Set<RoleAssignment>()
                                  join u in db.Set<AppUser>() on ra.UserId equals u.Id
                                  join rp in db.Set<RolePermission>() on ra.RoleId equals rp.RoleId
                                  join p in db.Set<Permission>() on rp.PermissionId equals p.Id
                                  join sc in db.Set<SiteScope>() on ra.SiteScopeId equals sc.Id
                                  where u.Status == "active" && sc.AppliesToAll && p.Area == Areas.Users && p.Action == Actions.Administer
                                        && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                                        && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                                  select new { ra.UserId, ra.Id }).ToListAsync(ct);
        var remaining = adminHolders.Where(h => removingAssignment is null ? h.UserId != userId : h.Id != removingAssignment).Select(h => h.UserId).Distinct().Count();
        var isHolder = adminHolders.Any(h => h.UserId == userId);
        if (isHolder && remaining == 0) throw new ConflictException("This is the last administrator. Make someone else an administrator first.");
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>Roles and the permission catalog (PLT-16). Baseline roles keep their name; custom roles are data.</summary>
public sealed class RoleService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, GrantCeiling ceiling, SigningAttestationGuard attestations)
{
    /// <summary>PEN-31-AC4: the refusal code when administer or export is added to the Operator and Driver role.</summary>
    public const string OperatorRoleScopeCode = "role_scope_operator";

    /// <summary>Run 9 Gate 4 S6: the refusal code of an edit of a system-managed role (the Sign-only signer role).</summary>
    public const string SystemManagedRoleCode = "role_system_managed";

    public async Task<IReadOnlyList<PermissionItem>> CatalogAsync(CancellationToken ct = default) =>
        await db.Set<Permission>().OrderBy(p => p.Area).ThenBy(p => p.Action)
            .Select(p => new PermissionItem(p.Area + "." + p.Action, p.Area, p.Action, p.Description, p.Sensitive)).ToListAsync(ct);

    public async Task<IReadOnlyList<RoleListItem>> ListAsync(string? status, CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var q = db.Set<Role>().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
        return await q.OrderByDescending(r => r.Baseline).ThenBy(r => r.Name)
            .Select(r => new RoleListItem(r.Id, r.Name, r.Description, r.Baseline, r.Status,
                db.Set<RolePermission>().Count(rp => rp.RoleId == r.Id && rp.EffectiveTo == null),
                db.Set<RoleAssignment>().Where(ra => ra.RoleId == r.Id && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)).Select(ra => ra.UserId).Distinct().Count()))
            .ToListAsync(ct);
    }

    public async Task<RoleDetail> GetAsync(Guid id, CancellationToken ct = default)
    {
        var r = await db.Set<Role>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Role");
        var perms = await (from rp in db.Set<RolePermission>()
                           join p in db.Set<Permission>() on rp.PermissionId equals p.Id
                           where rp.RoleId == id && rp.EffectiveTo == null
                           orderby p.Area, p.Action
                           select p.Area + "." + p.Action).ToListAsync(ct);
        return new RoleDetail(r.Id, r.Name, r.Description, r.Baseline, r.Status, r.SessionTimeoutOverrideMinutes, r.RowVersion, perms);
    }

    public async Task<Guid> SaveAsync(Guid? id, SaveRoleRequest req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (string.IsNullOrWhiteSpace(req.Name)) throw new ValidationException("name", "Enter a role name.");
        if (req.SessionTimeoutOverrideMinutes is <= 0) throw new ValidationException("sessionTimeoutOverrideMinutes", "Enter a positive number of minutes or leave it empty.");
        var catalog = await db.Set<Permission>().ToDictionaryAsync(p => p.Area + "." + p.Action, p => p.Id, ct);
        var unknown = req.Permissions.Where(p => !catalog.ContainsKey(p)).ToList();
        if (unknown.Count > 0) throw new ValidationException("permissions", $"Unknown permission: {unknown[0]}.");
        var name = req.Name.Trim();
        if (await db.Set<Role>().AnyAsync(r => r.NameNormalized == name.ToLower() && r.Id != id, ct)) throw new ValidationException("name", "A role with this name already exists.");

        // Run 9 Gate 4 S6: the organization's "Sign-only signer" role is system managed (pack_records view and sign only, SignOnlyAccountService):
        // it is never edited (its permissions can never widen), and a role of that name is created only with exactly those permissions
        if (string.Equals(name, SignOnlyAccountService.RoleName, StringComparison.OrdinalIgnoreCase))
        {
            if (id is not null) throw new CodedException(409, SystemManagedRoleCode, $"The {SignOnlyAccountService.RoleName} role is managed by the system and cannot be edited.");
            if (!req.Permissions.ToHashSet().SetEquals(SignOnlyAccountService.RolePermissionKeys))
                throw new CodedException(409, SystemManagedRoleCode, $"The {SignOnlyAccountService.RoleName} role is managed by the system; choose another name.");
        }

        Role role;
        if (id is null)
        {
            role = new Role { OrgId = orgId, Id = Ids.New(), Name = name, Description = req.Description?.Trim(), SessionTimeoutOverrideMinutes = req.SessionTimeoutOverrideMinutes };
            db.Add(role);
        }
        else
        {
            role = await db.Set<Role>().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Role");
            // Run 9 Gate 4 S6: the system-managed sign-only role is refused whatever name the edit sends (a rename is an edit too)
            if (role.NameNormalized == SignOnlyAccountService.RoleName.ToLowerInvariant())
                throw new CodedException(409, SystemManagedRoleCode, $"The {SignOnlyAccountService.RoleName} role is managed by the system and cannot be edited.");
            if (req.RowVersion != role.RowVersion) throw new ConcurrencyException();
            if (role.Status != "active") throw new ConflictException("A retired role cannot be edited.");
            if (role.Baseline && role.Name != name) throw new ValidationException("name", "Baseline roles keep their name.");
            role.Name = name;
            role.Description = req.Description?.Trim();
            role.SessionTimeoutOverrideMinutes = req.SessionTimeoutOverrideMinutes;
        }

        var current = await db.Set<RolePermission>().Where(rp => rp.RoleId == role.Id && rp.EffectiveTo == null).ToListAsync(ct);
        var currentKeys = current.ToDictionary(rp => catalog.First(c => c.Value == rp.PermissionId).Key);
        var wanted = req.Permissions.ToHashSet();
        if (role.Baseline && role.Name == "Administrator" && !wanted.Contains("users.administer"))
        {
            throw new ValidationException("permissions", "The Administrator role must keep users administer.");
        }

        // Run 3 R1b PEN-31-AC4 (WorkOrders spec 8): the Operator and Driver baseline role can never hold administer or export
        // in any area; adding one is refused with the reason (nothing is written)
        if (role.Baseline && role.Name == Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.OperatorDriver
            && wanted.Where(k => !currentKeys.ContainsKey(k)).FirstOrDefault(k => k.EndsWith($".{Actions.Administer}", StringComparison.Ordinal) || k.EndsWith($".{Actions.Export}", StringComparison.Ordinal)) is { } refused)
        {
            throw new CodedException(422, OperatorRoleScopeCode,
                $"The {Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.OperatorDriver} role cannot be given administer or export permissions ({refused}). Operators and drivers report problems and see their own requests; give these permissions through another role.");
        }

        // Run 15 R2 (REC-25, PD13): a role edit that ADDS pack_records.sign needs an identity attestation of every current holder (direct or team)
        if (id is not null && wanted.Contains($"{Areas.PackRecords}.{Actions.Sign}") && !currentKeys.ContainsKey($"{Areas.PackRecords}.{Actions.Sign}"))
        {
            var t = clock.UtcNow;
            var holders = await db.Set<RoleAssignment>().Where(ra => ra.RoleId == role.Id && ra.EffectiveFrom <= t && (ra.EffectiveTo == null || ra.EffectiveTo > t)).Select(ra => ra.UserId)
                .Concat(from tra in db.Set<TeamRoleAssignment>() join tm in db.Set<TeamMember>() on tra.TeamId equals tm.TeamId
                        where tra.RoleId == role.Id && tm.LeftOn == null && tra.EffectiveFrom <= t && (tra.EffectiveTo == null || tra.EffectiveTo > t) select tm.UserId)
                .Distinct().ToListAsync(ct);
            await attestations.EnsureAddingSignAsync(role.Id, holders, ct);
        }

        // R6f finding 2 (D84): a non-person actor (service account) never widens any role, held or not
        if (actor.ActorKind == ActorKind.ServiceAccount && wanted.Any(k => !currentKeys.ContainsKey(k)))
        {
            throw new ForbiddenException("Adding permissions to a role needs a person.");
        }

        // PLT-16 AC4 no self-grant (R6d finding, D81): adding permissions to a role the editor holds - directly or through a
        // live team membership - would widen the editor's own access. Narrowing is allowed; another person may widen it.
        if (id is not null && actor.ActorKind == ActorKind.User && wanted.Any(k => !currentKeys.ContainsKey(k)))
        {
            var holdsDirectly = await db.Set<RoleAssignment>().AnyAsync(ra => ra.UserId == actor.ActorId && ra.RoleId == role.Id && ra.EffectiveTo == null, ct);
            var holdsThroughTeam = await (from tm in db.Set<TeamMember>()
                                          join tra in db.Set<TeamRoleAssignment>() on tm.TeamId equals tra.TeamId
                                          where tm.UserId == actor.ActorId && tm.LeftOn == null && tra.RoleId == role.Id && tra.EffectiveTo == null
                                          select tm.Id).AnyAsync(ct);
            if (holdsDirectly || holdsThroughTeam)
            {
                throw new ForbiddenException("You cannot add permissions to a role you hold yourself. Ask another administrator.");
            }
        }

        // R6k F2 (D91): every permission added (new role or edit) must be one the editor holds on all sites; a role has no
        // site, so the widening reaches every holder everywhere. Narrowing is allowed. Operator console and system jobs skip.
        await ceiling.EnsureKeysHeldOnAllSitesAsync(wanted.Where(k => !currentKeys.ContainsKey(k)).ToList(), ct);

        var now = clock.UtcNow;
        foreach (var (key, rp) in currentKeys.Where(k => !wanted.Contains(k.Key))) rp.EffectiveTo = now; // dated, never deleted
        foreach (var key in wanted.Where(k => !currentKeys.ContainsKey(k)))
        {
            db.Add(new RolePermission { OrgId = orgId, Id = Ids.New(), RoleId = role.Id, PermissionId = catalog[key], EffectiveFrom = now, GrantedBy = actor.ActorId });
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(id is null ? "role.created" : "role.updated", "role", role.Id,
            id is null ? null : new { permissions = currentKeys.Keys.OrderBy(k => k).ToList() },
            new { role.Name, role.Description, role.SessionTimeoutOverrideMinutes, permissions = wanted.OrderBy(k => k).ToList() }), ct);
        return role.Id;
    }

    public async Task RetireAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var role = await db.Set<Role>().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Role");
        if (role.Baseline) throw new ConflictException("Baseline roles cannot be retired.");
        var now = clock.UtcNow;
        var holders = await db.Set<RoleAssignment>().Where(ra => ra.RoleId == id && (ra.EffectiveTo == null || ra.EffectiveTo > now)).CountAsync(ct);
        if (holders > 0) throw new ConflictException($"This role is assigned to {holders} user(s). Remove the assignments first.");
        role.Status = "retired";
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("role.retired", "role", id, new { status = "active" }, new { role.Status }, reason), ct);
    }
}

/// <summary>Accepting an invitation sets the first password; sign-in then asks for the second factor (PLT-13).</summary>
public sealed class InvitationService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, PasswordPolicy policy)
{
    public async Task<InvitationView?> PeekAsync(string token, CancellationToken ct = default) =>
        await WithInvitationAsync(token, async (inv, user, org) =>
        {
            var min = await db.Set<TenantConfiguration>().Select(c => c.PasswordMinLength).SingleAsync(ct);
            return new InvitationView(org.Code, org.Name, inv.Email, user.FullName, inv.ExpiresAt, min);
        }, commit: false, ct);

    public async Task<bool> AcceptAsync(string token, AcceptInvitationRequest req, CancellationToken ct = default) =>
        await WithInvitationAsync(token, async (inv, user, _) =>
        {
            actor.ActorId = user.Id;
            actor.ActorKind = ActorKind.User;
            actor.ActorName = user.FullName;
            await policy.EnsureAcceptableAsync(user, req.Password, [], ct);
            // UX1 first-time setup step 1: the person may correct their own name (1-200 characters, no control characters)
            string? oldName = null;
            if (req.FullName is { } fn)
            {
                var name = fn.Trim();
                if (name.Length is < 1 or > 200 || UnsafeText.HasInvisible(name)) throw new ValidationException("fullName", "Enter your name (1 to 200 characters).");
                if (name != user.FullName)
                {
                    oldName = user.FullName;
                    user.FullName = name;
                    actor.ActorName = name;
                }
            }

            db.Add(new Credential
            {
                OrgId = user.OrgId, Id = Ids.New(), UserId = user.Id, PasswordVerifier = SignInService.HashPassword(user, req.Password),
                PasswordSetAt = clock.UtcNow,
            });
            user.Status = "active";
            inv.Status = "accepted";
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("user.invitation_accepted", "app_user", user.Id, new { status = "invited" }, new { user.Status }), ct);
            if (oldName is not null) await audit.WriteAsync(new AuditEntry("user.updated", "app_user", user.Id, new { full_name = oldName }, new { full_name = user.FullName }, FieldName: "full_name"), ct);
            return true;
        }, commit: true, ct) ;

    private async Task<T?> WithInvitationAsync<T>(string token, Func<Invitation, AppUser, (string Code, string Name), Task<T>> work, bool commit, CancellationToken ct)
    {
        var dot = token.IndexOf('.');
        if (dot != 32 || !Guid.TryParseExact(token[..dot], "N", out var orgId)) return default;
        (string Code, string Name) orgInfo;
        using (db.UnscopedRegistryRead())
        {
            var org = await db.Set<Organization>().Where(o => o.Id == orgId).Select(o => new { o.Code, o.Name, o.Status }).SingleOrDefaultAsync(ct);
            if (org is null || org.Status != "active") return default;
            orgInfo = (org.Code, org.Name);
        }

        await db.BeginTenantScopeAsync(orgId, ct);
        try
        {
            actor.OrgId = orgId;
            var hash = Tokens.Hash(token[(dot + 1)..]);
            var inv = await db.Set<Invitation>().SingleOrDefaultAsync(i => i.TokenHash == hash && i.Status == "pending", ct);
            if (inv is null || inv.ExpiresAt <= clock.UtcNow || inv.ResultingUserId is null)
            {
                await db.RollbackTenantScopeAsync(ct);
                return default;
            }

            var user = await db.Set<AppUser>().SingleAsync(u => u.Id == inv.ResultingUserId && u.Status == "invited", ct);
            var result = await work(inv, user, orgInfo);
            if (commit) await db.CommitTenantScopeAsync(ct);
            else await db.RollbackTenantScopeAsync(ct);
            return result;
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(ct);
            throw;
        }
    }
}

/// <summary>Password policy (fn-idn-password-policy): length and history from tenant configuration, bundled common list.</summary>
public sealed class PasswordPolicy(AppDbContext db)
{
    private static readonly Lazy<HashSet<string>> Common = new(() =>
    {
        using var s = typeof(PasswordPolicy).Assembly.GetManifestResourceStream("Wrenchwell.Modules.Identity.common-passwords.txt");
        if (s is null) return [];
        using var r = new StreamReader(s);
        return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
    });

    public async Task EnsureAcceptableAsync(AppUser user, string? password, IReadOnlyList<string> previousVerifiers, CancellationToken ct)
    {
        var cfg = await db.Set<TenantConfiguration>().Select(c => new { c.PasswordMinLength, c.PasswordHistoryDepth }).SingleAsync(ct);
        var p = password ?? string.Empty;
        if (p.Length < cfg.PasswordMinLength) throw new ValidationException("password", $"Use at least {cfg.PasswordMinLength} characters.");
        if (p.Length > 256) throw new ValidationException("password", "Use at most 256 characters.");
        if (Common.Value.Contains(p)) throw new ValidationException("password", "This password is too common. Choose another.");
        var local = user.Email.Split('@')[0];
        if (local.Length >= 4 && p.Contains(local, StringComparison.OrdinalIgnoreCase)) throw new ValidationException("password", "Do not use your email name in the password.");
        foreach (var v in previousVerifiers.Take(cfg.PasswordHistoryDepth))
        {
            if (SignInService.VerifyPassword(user, v, p)) throw new ValidationException("password", "Choose a password you have not used recently.");
        }
    }
}

/// <summary>The signed-in user's own account: password change, sessions (scr-idn-account).</summary>
public sealed class AccountService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, PasswordPolicy policy, SignInService signIn)
{
    private const string LockedText = "This account is locked after too many attempts. Try again later.";

    public async Task ChangePasswordAsync(ChangePasswordRequest req, CancellationToken ct = default)
    {
        var user = await db.Set<AppUser>().SingleAsync(u => u.Id == actor.ActorId, ct);
        var cred = await db.Set<Credential>().SingleAsync(c => c.UserId == user.Id, ct);
        // Run 17 R4 (S17-8): the current password is a credential check like sign-in: while the account is locked nothing changes, and a
        // wrong current password counts toward the lockout (app.credential.failed_attempts, security.sign_in_failed); the refusal is
        // committed before the 422 so the request's rollback does not undo the count
        if (cred.LockedUntil is { } locked && locked > clock.UtcNow)
        {
            await audit.WriteAsync(new AuditEntry(SecurityActions.SignInFailed, "app_user", user.Id, null, new { reason = "locked", path = "password_change" }), ct);
            if (db.InTenantScope) await db.CommitTenantScopeAsync(ct);
            throw new ValidationException("currentPassword", LockedText);
        }

        if (!SignInService.VerifyPassword(user, cred.PasswordVerifier, req.CurrentPassword ?? string.Empty))
        {
            var failed = await signIn.RegisterFailureFor(user, cred, "wrong_current_password", ct);
            if (db.InTenantScope) await db.CommitTenantScopeAsync(ct);
            throw new ValidationException("currentPassword", failed.Status == "locked" ? LockedText : "The current password is not correct.");
        }

        cred.FailedAttempts = 0;

        var history = new[] { cred.PasswordVerifier }.Concat(cred.PreviousVerifiers).ToList();
        await policy.EnsureAcceptableAsync(user, req.NewPassword, history, ct);
        cred.PreviousVerifiers = history.Take(20).ToArray();
        cred.PasswordVerifier = SignInService.HashPassword(user, req.NewPassword);
        cred.PasswordSetAt = clock.UtcNow;
        cred.MustChange = false;
        foreach (var s in await db.Set<Session>().Where(s => s.UserId == user.Id && s.EndedAt == null && s.Id != actor.SessionId).ToListAsync(ct))
        {
            s.EndedAt = clock.UtcNow;
            s.EndedReason = "revoked";
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SecurityActions.PasswordChanged, "app_user", user.Id), ct);
    }

    public async Task<IReadOnlyList<SessionView>> SessionsAsync(Guid userId, CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var rows = await db.Set<Session>().Where(s => s.UserId == userId && s.EndedAt == null && s.IdleExpiresAt > now)
            .OrderByDescending(s => s.LastActivityAt).ToListAsync(ct);
        return rows.Select(s => new SessionView(s.Id, s.Kind, s.StartedAt, s.LastActivityAt, s.DeviceDescription, s.SourceAddress?.ToString(), s.Id == actor.SessionId)).ToList();
    }

    public async Task RevokeSessionAsync(Guid userId, Guid sessionId, CancellationToken ct = default)
    {
        var s = await db.Set<Session>().SingleOrDefaultAsync(x => x.Id == sessionId && x.UserId == userId && x.EndedAt == null, ct) ?? throw new NotFoundException("Session");
        s.EndedAt = clock.UtcNow;
        s.EndedReason = s.Id == actor.SessionId ? "signed_out" : "revoked";
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(s.EndedReason == "signed_out" ? SecurityActions.SignOut : SecurityActions.SessionRevoked, "session", s.Id), ct);
    }
}
