using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Platform;

/// <summary>
/// Operator accounts (scr-plt-operator-list / scr-plt-operator-form, PLT-43 AC6/AC7): a separate realm in
/// platform.operator; never deleted, only deactivated; the console administrator manages; an administrator cannot
/// deactivate or reset their own account (another administrator does). A new account gets a one-time setup link,
/// returned once, to set its password; the second factor is enrolled at first sign-in.
/// </summary>
public sealed class OperatorAccountService(PlatformDbContext db, IClock clock, IOneTimeCodes codes, OperatorContext op, IOptions<OperatorOptions> options)
{
    public async Task<IReadOnlyList<OperatorListItem>> ListAsync(string? search, string? status, CancellationToken ct = default)
    {
        op.Require();
        var q = db.Set<Operator>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLowerInvariant();
            q = q.Where(o => o.Name.ToLower().Contains(s) || o.EmailNormalized.Contains(s));
        }

        var rows = await q.OrderBy(o => o.Name).Take(500).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var enrolled = await db.Set<OperatorMfaFactor>().Where(f => ids.Contains(f.OperatorId) && f.Active && f.VerifiedAt != null).Select(f => f.OperatorId).Distinct().ToListAsync(ct);
        var withPassword = await db.Set<OperatorCredential>().Where(c => ids.Contains(c.OperatorId)).Select(c => c.OperatorId).ToListAsync(ct);
        return rows.Select(o => new OperatorListItem(o.Id, o.Name, o.Email, o.OperatorRole, o.Status, enrolled.Contains(o.Id), withPassword.Contains(o.Id))).ToList();
    }

    public async Task<OperatorDetail> GetAsync(Guid id, CancellationToken ct = default)
    {
        op.Require();
        var o = await db.Set<Operator>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Operator");
        var enrolled = await db.Set<OperatorMfaFactor>().AnyAsync(f => f.OperatorId == id && f.Active && f.VerifiedAt != null, ct);
        var password = await db.Set<OperatorCredential>().AnyAsync(c => c.OperatorId == id, ct);
        return new OperatorDetail(o.Id, o.Name, o.Email, o.OperatorRole, o.Status, enrolled, password, o.CreatedBy == SystemActor.Id, o.RowVersion);
    }

    public async Task<OperatorCreated> CreateAsync(SaveOperatorRequest req, CancellationToken ct = default)
    {
        RequireAdministrator();
        var (name, email, role) = Validate(req);
        if (await db.Set<Operator>().AnyAsync(o => o.EmailNormalized == email.ToLower(), ct)) throw new ConflictException("This email is already used by another operator.");
        var account = new Operator { Id = Ids.New(), Name = name, Email = email, OperatorRole = role, Status = "active" };
        db.Add(account);
        var (path, expires) = NewSetupLink(account.Id);
        PlatformStore.Log(db, clock, op, OperatorActions.Created, entityType: "operator", entityId: account.Id, detail: new { role });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        return new OperatorCreated(account.Id, path, expires);
    }

    public async Task<OperatorDetail> UpdateAsync(Guid id, SaveOperatorRequest req, CancellationToken ct = default)
    {
        RequireAdministrator();
        var account = await db.Set<Operator>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Operator");
        if (req.RowVersion != account.RowVersion) throw new ConcurrencyException();
        var (name, email, role) = Validate(req);
        if (await db.Set<Operator>().AnyAsync(o => o.Id != id && o.EmailNormalized == email.ToLower(), ct)) throw new ConflictException("This email is already used by another operator.");
        if (id == op.OperatorId && role != OperatorRoles.ConsoleAdministrator) throw new ForbiddenException("You cannot remove your own console administrator role. Ask another administrator.");
        var before = new { account.Name, account.Email, account.OperatorRole };
        account.Name = name;
        account.Email = email;
        account.OperatorRole = role;
        PlatformStore.Log(db, clock, op, OperatorActions.Updated, entityType: "operator", entityId: id, detail: new { before, after = new { name, email, role } });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeactivateAsync(Guid id, string? reason, CancellationToken ct = default)
    {
        RequireAdministrator();
        if (id == op.OperatorId) throw new ForbiddenException("You cannot deactivate your own account. Ask another administrator.");
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("reason", "Give a reason.");
        var account = await db.Set<Operator>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Operator");
        if (account.Status == "deactivated") throw new ConflictException("This operator is already deactivated.");
        account.Status = "deactivated";
        await OperatorAuthService.EndSessionsAsync(db, clock, id, "deactivated", ct);
        PlatformStore.Log(db, clock, op, OperatorActions.Deactivated, entityType: "operator", entityId: id, detail: new { reason = reason.Trim() });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
    }

    public async Task ReactivateAsync(Guid id, string? reason, CancellationToken ct = default)
    {
        RequireAdministrator();
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("reason", "Give a reason.");
        var account = await db.Set<Operator>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Operator");
        if (account.Status == "active") throw new ConflictException("This operator is already active.");
        account.Status = "active";
        PlatformStore.Log(db, clock, op, OperatorActions.Reactivated, entityType: "operator", entityId: id, detail: new { reason = reason.Trim() });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
    }

    /// <summary>MFA reset by another console administrator: factors and recovery codes voided, sessions ended; enrolment at next sign-in.</summary>
    public async Task ResetMfaAsync(Guid id, string? reason, CancellationToken ct = default)
    {
        RequireAdministrator();
        if (id == op.OperatorId) throw new ForbiddenException("You cannot reset your own second factor. Ask another console administrator.");
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("reason", "Give a reason for the reset.");
        _ = await db.Set<Operator>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Operator");
        var factors = await db.Set<OperatorMfaFactor>().Where(f => f.OperatorId == id && f.Active).ToListAsync(ct);
        foreach (var f in factors) f.Active = false;
        foreach (var rc in await db.Set<OperatorRecoveryCode>().Where(r => r.OperatorId == id && r.UsedAt == null && r.VoidedAt == null).ToListAsync(ct)) rc.VoidedAt = clock.UtcNow;
        await OperatorAuthService.EndSessionsAsync(db, clock, id, "revoked", ct);
        PlatformStore.Log(db, clock, op, OperatorActions.MfaReset, entityType: "operator", entityId: id, detail: new { factors_removed = factors.Count, reason = reason.Trim() });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
    }

    /// <summary>
    /// Bootstrap of the first operator (Tools create-operator; PLT-43 AC8): a console administrator with a password from a
    /// file, created by the system actor. No default credentials exist anywhere. Refused when the email is taken.
    /// </summary>
    public static async Task<Guid> CreateBootstrapAsync(PlatformDbContext db, IClock clock, string email, string name, string password, int minLength, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@')) throw new ValidationException("email", "Give a valid email address.");
        if (string.IsNullOrWhiteSpace(name)) throw new ValidationException("name", "Give the operator's name.");
        if (password.Length < minLength) throw new ValidationException("password", $"The password must have at least {minLength} characters.");
        var normalized = email.Trim().ToLowerInvariant();
        if (await db.Set<Operator>().AnyAsync(o => o.EmailNormalized == normalized, ct)) throw new ConflictException("An operator with this email already exists.");
        var account = new Operator
        {
            Id = Ids.New(), Name = name.Trim(), Email = email.Trim(), OperatorRole = OperatorRoles.ConsoleAdministrator, Status = "active",
            CreatedBy = SystemActor.Id, UpdatedBy = SystemActor.Id,
        };
        db.Add(account);
        await OperatorAuthService.SetPasswordAsync(db, account, password, clock.UtcNow, ct);
        PlatformStore.Log(db, clock, account.Id, Ids.New(), null, OperatorActions.Created, entityType: "operator", entityId: account.Id, detail: new { bootstrap = true });
        await PlatformStore.SaveAsync(db, SystemActor.Id, ct);
        return account.Id;
    }

    private (string Path, DateTimeOffset Expires) NewSetupLink(Guid operatorId)
    {
        var token = codes.NewToken();
        var now = clock.UtcNow;
        var expires = now.AddHours(options.Value.SetupLinkHours);
        db.Add(new OperatorPasswordResetRequest { Id = Ids.New(), OperatorId = operatorId, TokenHash = codes.HashToken(token), RequestedAt = now, ExpiresAt = expires, RequestedFrom = op.SourceAddress });
        return ($"/operator/sign-in#setup={token}", expires); // C-16: token in the fragment
    }

    private void RequireAdministrator()
    {
        op.Require();
        if (!op.IsConsoleAdministrator) throw new ForbiddenException("Only the console administrator adds or changes operators.");
    }

    private static (string Name, string Email, string Role) Validate(SaveOperatorRequest req)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(req.Name)) errors["name"] = ["Enter the operator name."];
        else if (req.Name.Trim().Length > 200) errors["name"] = ["Use at most 200 characters."];
        if (string.IsNullOrWhiteSpace(req.Email) || !req.Email.Contains('@') || req.Email.Trim().Length > 320) errors["email"] = ["Enter a valid email address."];
        if (req.Role is null || !OperatorRoles.All.Contains(req.Role)) errors["role"] = ["Choose the operator role."];
        if (errors.Count > 0) throw new ValidationException(errors);
        return (req.Name!.Trim(), req.Email!.Trim(), req.Role!);
    }
}
