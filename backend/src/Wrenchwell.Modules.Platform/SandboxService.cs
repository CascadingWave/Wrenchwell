using System.Net.Mail;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Platform;

/// <summary>
/// Sandbox organizations (PLT-32, D19 revised by A8; digest R4.7 E-29 to E-31; RS7: the operator creates them, never a tenant). Reads and
/// writes only the platform schema through <see cref="PlatformDbContext"/> (ww_operator; OperatorBoundaryTests): a sandbox is an
/// organization of kind sandbox (org_kind set once at insert, WW003 on any later change), provisioned from a sandbox-kind template;
/// everything inside it (baseline, first administrator, the synthetic seed and the reporting.sandbox.created / reset audit in its own
/// chain) runs through <see cref="ITenantSideEffects"/> in that organization's scope. No tenant data is ever copied in. Reset is a
/// REPLACEMENT (A8: an in-place wipe is unsafe with append-only ledgers and the hash-chained audit): the old sandbox goes through the
/// offboarding states (offboarding, then offboarded: its sessions end, its keys stop with its status) and a new sandbox is provisioned
/// from the same template with a fresh seed under a numbered code (the old code stays taken by the offboarded record).
/// </summary>
public sealed partial class SandboxService(PlatformDbContext db, IClock clock, OperatorContext op, ITenantSideEffects tenant, TemplateService templates,
    ILogger<SandboxService>? log = null)
{
    private const string Kind = Run6ReportingValues.OrgKindSandbox;

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,38}[a-z0-9]$")]
    private static partial Regex CodePattern();

    [GeneratedRegex("-r[0-9]+$")]
    private static partial Regex ResetSuffix();

    [GeneratedRegex(@" \(reset [0-9]+\)$")]
    private static partial Regex ResetNameSuffix();

    public async Task<IReadOnlyList<SandboxListItem>> ListAsync(string? search, string? status, CancellationToken ct = default)
    {
        op.Require();
        var q = db.Set<Organization>().AsNoTracking().Where(o => o.OrgKind == Kind);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
        var rows = await q.OrderBy(o => o.Code).Select(o => new { o.Id, o.Code, o.Name, o.Status, o.SandboxSeedState, o.SandboxParentOrgId, o.CreatedAt, o.SandboxLastResetAt })
            .ToListAsync(ct);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            rows = [.. rows.Where(r => r.Code.Contains(s, StringComparison.OrdinalIgnoreCase) || r.Name.Contains(s, StringComparison.OrdinalIgnoreCase))];
        }

        var parents = rows.Where(r => r.SandboxParentOrgId is not null).Select(r => r.SandboxParentOrgId!.Value).Distinct().ToList();
        var codes = await db.Set<Organization>().AsNoTracking().Where(o => parents.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Code, ct);
        return [.. rows.Select(r => new SandboxListItem(r.Id, r.Code, r.Name, r.SandboxParentOrgId is { } p ? codes.GetValueOrDefault(p) : null, r.Status,
            r.SandboxSeedState, r.CreatedAt, r.SandboxLastResetAt, null))];
    }

    public async Task<SandboxResult> CreateAsync(CreateSandboxRequest req, CancellationToken ct = default)
    {
        op.Require();
        var errors = new Dictionary<string, string[]>();
        var name = req.Name?.Trim() ?? string.Empty;
        var code = req.Code?.Trim().ToLowerInvariant() ?? string.Empty;
        var tz = req.DefaultTimeZone?.Trim() ?? string.Empty;
        var email = req.FirstAdminEmail?.Trim() ?? string.Empty;
        if (req.TemplateId is null) errors["templateId"] = ["Choose a sandbox template."];
        if (name.Length is 0 or > 200) errors["name"] = ["Enter a name of 1 to 200 characters."];
        if (!CodePattern().IsMatch(code)) errors["code"] = ["Use 3 to 40 letters, digits or hyphens, starting and ending with a letter or digit."];
        if (tz.Length == 0 || !await db.Database.SqlQuery<bool>($"SELECT EXISTS (SELECT 1 FROM pg_timezone_names WHERE name = {tz}) AS \"Value\"").SingleAsync(ct))
        {
            errors["defaultTimeZone"] = ["Choose a time zone from the list."];
        }

        if (!IsEmail(email)) errors["firstAdminEmail"] = ["Enter a valid email address."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var template = await db.Set<ProvisioningTemplate>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == req.TemplateId, ct);
        if (template is null || !template.Active || TemplateService.KindOf(template) != TemplateKinds.Sandbox)
        {
            throw new CodedException(422, SandboxErrors.TemplateInvalid, "Choose an active sandbox template. A production template cannot make a sandbox.");
        }

        if (req.ParentOrgId is { } parentId
            && !await db.Set<Organization>().AnyAsync(o => o.Id == parentId && o.OrgKind == Run6ReportingValues.OrgKindProduction && o.Status != TenantStatuses.Offboarded, ct))
        {
            throw new CodedException(422, SandboxErrors.ParentInvalid, "A sandbox is made for an existing production organization.");
        }

        var content = await templates.ContentAsync(template, ct);
        await EnsureFreeAsync(code, name, ct);
        var id = await InsertAsync(name, code, tz, template, req.ParentOrgId, $"Sandbox from {template.Name} v{template.Version}", ct);
        return await CompleteAsync(id, code, email, content, SandboxActions.Created, null, null, ct);
    }

    public async Task<SandboxResult> ResetAsync(Guid id, ResetSandboxRequest req, CancellationToken ct = default)
    {
        op.Require();
        var old = await db.Set<Organization>().SingleOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException("Tenant");
        if (old.OrgKind != Kind) throw new CodedException(409, SandboxErrors.OnlyOperation, "Only a sandbox organization can be reset. A production organization is never reset.");
        // G4 R4_03 + review round 2 (B, C): a failed reset may be retried when the record is an ORIGINAL sandbox (it has an offboard_started
        // lifecycle event; a replacement only has created and sandbox_created, so a retired half-built replacement answers the normal 409),
        // its seed state is reset_failed and its status is offboarded, or offboarding after a failure inside the offboarding steps (finished below)
        // Run 7 CO-R7-1 F3 (ruling RS): a retry also needs the record's own sandbox_reset event, so a sandbox offboarded through the
        // registry (offboard_started only) is never finished by a reset, which would skip the export and keep-or-purge gate
        var retry = old.SandboxSeedState == Run6ReportingValues.SandboxResetFailed
            && (old.Status == TenantStatuses.Offboarded || old.Status == TenantStatuses.Offboarding)
            && await db.Set<TenantLifecycleEvent>().AnyAsync(e => e.OrgId == old.Id && e.EventKind == TenantLifecycleKinds.OffboardStarted, ct)
            && await db.Set<TenantLifecycleEvent>().AnyAsync(e => e.OrgId == old.Id && e.EventKind == Run6ReportingValues.LifecycleSandboxReset, ct);
        if (!retry && (old.Status is not (TenantStatuses.Active or TenantStatuses.Suspended) || old.SandboxSeedState is Run6ReportingValues.SandboxResetting or Run6ReportingValues.SandboxSeeding))
        {
            throw new CodedException(409, SandboxErrors.Resetting, "This sandbox is being provisioned, reset or retired.");
        }

        var reason = req.Reason?.Trim() ?? string.Empty;
        if (reason.Length is 0 or > 1000) throw new ValidationException("reason", "Give a reason of 1 to 1000 characters.");
        if (!string.Equals(req.ConfirmCode?.Trim(), old.Code, StringComparison.OrdinalIgnoreCase))
        {
            throw new CodedException(422, SandboxErrors.ConfirmCodeMismatch, "Type the sandbox's short code to confirm the reset.");
        }

        var template = await db.Set<ProvisioningTemplate>().AsNoTracking().SingleAsync(t => t.Id == old.ProvisionedFromTemplateId, ct);
        var content = await templates.ContentAsync(template, ct);

        // Run 7 CO-R7-1 (SB-F1, F6): the CLAIM is the one save that moves the old row to resetting (first-time and retry paths). It runs
        // BEFORE the guarded section: a concurrency loser (another request committed its claim first: the row version moved) answers 409
        // and writes nothing (its log and event rows are discarded with the tracker), and any other failure of the claim leaves the row as
        // it was (never reset_failed for a sandbox whose reset never started).
        old.SandboxSeedState = Run6ReportingValues.SandboxResetting;
        if (!retry)
        {
            old.Status = TenantStatuses.Offboarding;
            AddEvent(old.Id, TenantLifecycleKinds.OffboardStarted, reason);
        }

        AddEvent(old.Id, Run6ReportingValues.LifecycleSandboxReset, reason);
        // review F5: the operator-action audit entry, the same shape on both paths (operator, reason, sandbox_reset), marked on a retry
        PlatformStore.Log(db, clock, op, OperatorActions.OffboardingStarted, old.Id, "organization", old.Id, Detail(reason, retry));
        try
        {
            await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        }
        catch (Exception ex) when (LostClaimRace(ex))
        {
            db.ChangeTracker.Clear();
            throw new CodedException(409, SandboxErrors.Resetting, "This sandbox is being provisioned, reset or retired.");
        }
        catch (Exception)
        {
            db.ChangeTracker.Clear();
            throw;
        }

        // review round 2 (C) and F1: everything after the claim - the offboarding steps, the identity and the replacement - is ONE guarded
        // section, so any failure (cancellation included, A) ends with the old record reset_failed, never resetting
        Guid? newId = null;
        try
        {
            // 1. the old sandbox goes through the offboarding states; its sessions end now and its keys stop with its status
            await OffboardOldAsync(old, reason, retry, ct);

            // 2. a new sandbox from the same template, a fresh seed, a numbered code (the offboarded record keeps the old code)
            var (code, name) = await NextIdentityAsync(old.Code, old.Name, ct);
            var email = $"admin@{code}.sandbox.test";
            newId = await InsertAsync(name, code, old.DefaultTimeZone, template, old.SandboxParentOrgId, $"Sandbox reset of {old.Code}: {reason}", ct);
            var result = await CompleteAsync(newId.Value, code, email, content, SandboxActions.Reset, reason, old.Id, ct);
            db.ChangeTracker.Clear();
            var replaced = await db.Set<Organization>().SingleAsync(o => o.Id == old.Id, ct);
            replaced.SandboxSeedState = Run6ReportingValues.SandboxReady; // as before G4: a distinct "replaced" state needs a CHECK widening (carried, R4-3 Low part)
            replaced.SandboxLastResetAt = clock.UtcNow;
            await PlatformStore.SaveAsync(db, op.OperatorId, ct);
            return result;
        }
        catch (Exception)
        {
            // review round 2 (A): cancellation too (a client abort mid-reset); the recovery writes use CancellationToken.None and the exception is rethrown
            // Run 7 CO-R7-1 F167: the recovery is guarded on its own; if it fails, nothing more is written, only the recovery exception's type
            // name is logged (never the exception object) and the ORIGINAL exception propagates
            try
            {
                await RecoverAsync(old.Id, newId, reason);
            }
            catch (Exception recoveryEx)
            {
                log?.LogError("Sandbox reset recovery failed for {OrgId} with {ExceptionType}; the original failure is rethrown", old.Id, recoveryEx.GetType().Name);
            }

            throw;
        }
    }

    /// <summary>
    /// Run 7 CO-R7-1: the claim lost to a concurrent writer of the same row: the row version moved (DbUpdateConcurrencyException), or the
    /// database chose this transaction as the victim of a deadlock or a serialization failure (40P01, 40001; surfaced directly or wrapped
    /// by the execution strategy). Either way the claim's transaction rolled back and nothing of this request was written.
    /// </summary>
    private static bool LostClaimRace(Exception ex)
    {
        for (var e = (Exception?)ex; e is not null; e = e.InnerException)
        {
            if (e is DbUpdateConcurrencyException) return true;
            if (e is Npgsql.PostgresException { SqlState: "40P01" or "40001" }) return true;
        }

        return false;
    }

    private static object Detail(string reason, bool retry) => retry ? new { reason, sandbox_reset = true, retry = true } : new { reason, sandbox_reset = true };

    /// <summary>
    /// Run 7 CO-R7-1 F7: the offboarding steps after the claim, shared by the first-time path and a retry of a reset that failed inside
    /// them (status still offboarding); a retry of a record already offboarded has nothing left to do here.
    /// </summary>
    private async Task OffboardOldAsync(Organization old, string reason, bool retry, CancellationToken ct)
    {
        if (old.Status != TenantStatuses.Offboarding) return;
        await tenant.RecordLifecycleAsync(old.Id, "organization.offboarding_started", reason, endSessions: true, op.Actor, ct);
        old.Status = TenantStatuses.Offboarded;
        PlatformStore.Log(db, clock, op, OperatorActions.Offboarded, old.Id, "organization", old.Id, Detail(reason, retry));
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
    }

    /// <summary>
    /// The recovery of a reset that failed after its claim: the old record (re-read, so a third writer's row version is respected) becomes
    /// reset_failed, and the replacement built by THIS request is retired: review F2 (a half-built one, still provisioning or seeding) and
    /// Run 7 F159 (ruling RS: a completed, active and ready one whose old record could not be finalised; its first-administrator invitation
    /// is already issued, so a retry starts from a clean pair and two live replacements can never exist). Retired means offboarded with
    /// seed state reset_failed (existing values); no tenant data is deleted.
    /// </summary>
    private async Task RecoverAsync(Guid oldId, Guid? newId, string reason)
    {
        db.ChangeTracker.Clear();
        var failed = await db.Set<Organization>().SingleAsync(o => o.Id == oldId, CancellationToken.None);
        failed.SandboxSeedState = Run6ReportingValues.SandboxResetFailed;
        if (newId is { } replacementId
            && await db.Set<Organization>().SingleOrDefaultAsync(o => o.Id == replacementId, CancellationToken.None) is { } replacement
            && replacement.Status != TenantStatuses.Offboarded)
        {
            replacement.Status = TenantStatuses.Offboarded;
            replacement.SandboxSeedState = Run6ReportingValues.SandboxResetFailed;
            PlatformStore.Log(db, clock, op, OperatorActions.Offboarded, replacement.Id, "organization", replacement.Id,
                new { reason, sandbox_reset = true, replacement_failed = true, replaces = oldId });
        }

        await PlatformStore.SaveAsync(db, op.OperatorId, CancellationToken.None);
    }

    private async Task EnsureFreeAsync(string code, string name, CancellationToken ct)
    {
        var lowered = name.ToLowerInvariant();
        if (await db.Set<Organization>().AnyAsync(o => o.Code == code || o.NameNormalized == lowered, ct))
        {
            throw new CodedException(409, SandboxErrors.CodeTaken, "That name or short code is already in use. Names and short codes must be unique across the installation.");
        }
    }

    private async Task<(string Code, string Name)> NextIdentityAsync(string oldCode, string oldName, CancellationToken ct)
    {
        var baseCode = ResetSuffix().Replace(oldCode, string.Empty);
        var baseName = ResetNameSuffix().Replace(oldName, string.Empty);
        for (var n = 1; n < 1000; n++)
        {
            var suffix = $"-r{n}";
            var code = (baseCode.Length + suffix.Length > 40 ? baseCode[..(40 - suffix.Length)] : baseCode).TrimEnd('-') + suffix;
            var nameSuffix = $" (reset {n})";
            var name = (baseName.Length + nameSuffix.Length > 200 ? baseName[..(200 - nameSuffix.Length)] : baseName) + nameSuffix;
            var lowered = name.ToLowerInvariant();
            if (!await db.Set<Organization>().AnyAsync(o => o.Code == code || o.NameNormalized == lowered, ct)) return (code, name);
        }

        throw new ConflictException("No free code is left for this sandbox. Create a new sandbox instead.");
    }

    private async Task<Guid> InsertAsync(string name, string code, string tz, ProvisioningTemplate template, Guid? parent, string note, CancellationToken ct)
    {
        var org = new Organization
        {
            Id = Ids.New(), Code = code, Name = name, Status = TenantStatuses.Provisioning, ProvisionedFromTemplateId = template.Id, ProvisionedTemplateVersion = template.Version,
            DeploymentMode = "hosted", DefaultTimeZone = tz, OrgKind = Kind, SandboxParentOrgId = parent, SandboxSeedState = Run6ReportingValues.SandboxSeeding,
        };
        db.Add(org);
        AddEvent(org.Id, "created", Truncate(note, 1000));
        AddEvent(org.Id, Run6ReportingValues.LifecycleSandboxCreated, Truncate(note, 1000));
        PlatformStore.Log(db, clock, op, OperatorActions.TenantProvisioned, org.Id, "organization", org.Id,
            new { template = template.Name, template_version = template.Version, code, org_kind = Kind, sandbox_parent_org_id = parent });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        return org.Id;
    }

    /// <summary>The tenant side (baseline, first administrator, synthetic seed and its audit), then the sandbox is active and ready.</summary>
    private async Task<SandboxResult> CompleteAsync(Guid id, string code, string email, TemplateContent content, string action, string? reason, Guid? replaces, CancellationToken ct)
    {
        var name = await db.Set<Organization>().Where(o => o.Id == id).Select(o => o.Name).SingleAsync(ct);
        var outcome = await tenant.ProvisionAsync(id, name, email, "First administrator", content, op.Actor, ct);
        await tenant.SeedSandboxAsync(id, action, reason, replaces, op.Actor, ct);
        await tenant.RefreshUsageAsync(id, ct);
        db.ChangeTracker.Clear();
        var org = await db.Set<Organization>().SingleAsync(o => o.Id == id, ct);
        org.Status = TenantStatuses.Active;
        org.SandboxSeedState = Run6ReportingValues.SandboxReady;
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        return new SandboxResult(id, code, org.Status, Run6ReportingValues.SandboxReady, replaces, outcome.FirstAdminAcceptPath, outcome.FirstAdminInvitationExpiresAt);
    }

    private void AddEvent(Guid orgId, string kind, string? reason) =>
        db.Add(new TenantLifecycleEvent { OrgId = orgId, Id = Ids.New(), EventKind = kind, OccurredAt = clock.UtcNow, OperatorId = op.OperatorId, Reason = reason });

    private static bool IsEmail(string email) =>
        email.Length is > 0 and <= 320 && email.Contains('@') && MailAddress.TryCreate(email, out var a) && a.Address == email;

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
