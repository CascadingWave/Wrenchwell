using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 7 ONB-R7-1 users import (PLT-31; Functional Spec Onboarding v1 sections 3.3, 4.1, 5.1; rulings RB-1 to RB-8), template kind users v1.
/// A row becomes a PENDING INVITATION through the existing UserService.InviteAsync
/// (duplicate email, users.administer for a role, grant ceiling, user.invited audit with import_batch_id and source import, mail outbox),
/// never a user with a password, a session or an active status. The accept link returned by the invite is dropped here: it is never
/// returned, stored, staged or put in the error file; it travels only in the mail (RB-3). Create only (update refused 422
/// import_mode_not_supported); the commit needs the organization's mail server (409 mail_not_configured; the dry run warns); at most
/// imports.users max_rows rows per batch and daily_max invitations by import per organization in 24 hours (rule data, RB-4, 422
/// import_too_large); a service account is refused 403 person_only (RB-5). A role is named by its NAME and sites by site code, both
/// resolved inside the caller's organization only, an unknown or other-organization name being the same "not found" text (RB-8). Every
/// refusal of a row is a ROW error, never an exception (the import contract). Undo withdraws each pending invitation
/// (<see cref="UserService.WithdrawInvitationAsync"/>; nobody is deleted) and is refused when a person has accepted (RB-6). The staged rows,
/// source file and error file need users.view besides the batch (RB-7). Email addresses are never logged.
/// </summary>
public sealed class UserImportTemplate(AppDbContext db, ActorContext actor, IAccessEvaluator access, UserService users, GrantCeiling ceiling, RuleLookup rules,
    INotifier notifier, IClock clock) : IImportTemplate, IImportRowLimit, IImportColumnAliases, IImportRunGuard, IImportRowsPermission
{
    public const string Kind = "users";
    public const string RuleSet = "imports.users";
    public const string MaxRowsKey = "max_rows";
    public const string DailyMaxKey = "daily_max";
    public const string TargetRecordType = "app_user";

    private const int FullNameMax = 200;
    private const int EmailMax = 320;
    private const int EmployeeNumberMax = 40;
    private const char SiteSeparator = ';';

    /// <summary>Spec section 10: one row text for an unknown site code, whether it is a typo or another organization's code (RB-8).</summary>
    public const string SiteNotFound = "Site code not found.";

    /// <summary>One row text for an unknown role name, whether it is a typo or another organization's role (RB-8).</summary>
    public const string RoleNotFound = "Role not found. Name an active role of your organization.";

    public const string CeilingText = "You can grant only a role whose permissions you hold yourself on the chosen sites. Ask an administrator.";
    public const string RoleNeedsAdminister = "Attaching a role needs the users administer permission. Invite without a role, or ask an administrator.";
    public const string SameEmailInFile = "Another row of this file has the same email.";
    public const string AcceptedBlocker = "this person has accepted the invitation.";

    private readonly HashSet<string> _emailsThisRun = new(StringComparer.Ordinal);

    private static readonly string[] ControlCheckedColumns = ["full_name", "email", "employee_number"];

    /// <summary>Gate 4 CSE-R7-G4-08: one address as System.Net.Mail reads it, and nothing more (no display name, no second address).</summary>
    private static bool IsAddress(string email) =>
        System.Net.Mail.MailAddress.TryCreate(email, out var a) && string.Equals(a.Address, email, StringComparison.OrdinalIgnoreCase) && a.Host.Length > 0 && a.User.Length > 0;
    private (Guid Batch, bool DryRun) _run;

    public string TargetKind => Kind;

    public int Version => 1;

    public int ImportOrder => 10;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("external_key", true, "Your own key for the row (unique in the file); kept with the import only.", "P-0001"),
        new("full_name", true, "The person's name (1 to 200 characters).", "Ana Lopez"),
        new("email", true, "The person's email address; the invitation is mailed there.", "ana.lopez@example.com"),
        new("employee_number", false, "The employee number (up to 40 characters).", "E-1001"),
        new("role", false, "The NAME of an active role; blank = no role (attaching a role needs the users administer permission).", null),
        new("all_sites", false, "yes to give the role on all sites (with role only).", null),
        new("sites", false, "Site codes separated by ; for the role (with role only; either all_sites or sites).", null),
        new("primary_site", false, "The code of the person's primary site.", null),
    ];

    public (string Area, string Action) Permission => (Areas.Users, Actions.Create);

    /// <summary>RB-7: the staged rows are a staff directory, so reading them (and the files) also needs users.view.</summary>
    public (string Area, string Action) RowsPermission => (Areas.Users, Actions.View);

    /// <summary>Spec 5.1: alias header names accepted.</summary>
    public IReadOnlyDictionary<string, string> ColumnAliases { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["name"] = "full_name", ["e-mail"] = "email", ["employee_no"] = "employee_number",
    };

    public bool PersonOnly => true;

    public Task<int> MaxRowsAsync(CancellationToken ct = default) => rules.IntAsync(RuleSet, MaxRowsKey, ct);

    // ------------------------------------------------------------------------------------------------ guards (framework hooks)

    public Task BeforeStageAsync(int rows, CancellationToken ct = default) => EnsureDailyBoundAsync(rows, ct, serialise: false);

    public async Task<IReadOnlyList<string>> BeforeRunAsync(string mode, bool dryRun, int rows, CancellationToken ct = default)
    {
        if (mode != ImportModes.CreateOnly)
        {
            throw new CodedException(422, ImportErrors.ModeNotSupported,
                "The people import is create only: it makes invitations and never changes existing users. Choose create only.");
        }

        var mail = await notifier.MailConfiguredAsync(ct);
        if (dryRun) return mail ? [] : ["Invitations cannot be delivered: your organization has no mail server set up. Set up mail before you commit."];
        if (!mail)
        {
            throw new CodedException(409, ImportErrors.MailNotConfigured,
                "Invitations travel only by mail, and your organization has no mail server set up. Set up mail, then commit the import.");
        }

        await EnsureDailyBoundAsync(rows, ct, serialise: true);
        return [];
    }

    /// <summary>RB-4: invitations made by committed (or committed then undone) users imports of the organization in the last 24 hours plus this batch, against daily_max.</summary>
    private async Task EnsureDailyBoundAsync(int rows, CancellationToken ct, bool serialise)
    {
        // Gate 4 CSE-R7-G4-01: two commits of one organization at once are counted one after the other (a transaction lock until commit);
        // code review round 1 (1): only the commit takes it (an upload stages rows that the bound does not count; its check is advisory)
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (serialise) await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"imports.users.daily:" + org}, 0))", ct);
        var max = await rules.IntAsync(RuleSet, DailyMaxKey, ct);
        var since = clock.UtcNow.AddHours(-24);
        var made = await (from b in db.Set<ImportBatch>().AsNoTracking()
                          join t in db.Set<ImportTemplate>().AsNoTracking() on b.ImportTemplateId equals t.Id
                          // review fix round 2 (32): an undone batch's invitations were sent too, so it still counts by its commit time
                          where t.TargetKind == Kind && (b.Status == ImportBatchStatuses.Committed || b.Status == ImportBatchStatuses.Undone) && b.CommittedAt >= since
                          select (int?)b.RowsAccepted).SumAsync(ct) ?? 0;
        if (made + rows > max)
        {
            throw SizeRefusal.ImportTooLarge(made + rows, max,
                $"Your organization has made {made} invitations by import in the last 24 hours; with these {rows} rows that would be {made + rows}, and at most {max} are allowed. Import fewer rows or try again later.");
        }
    }

    // ------------------------------------------------------------------------------------------------ one row

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        if (_run != (context.BatchId, context.DryRun))
        {
            _run = (context.BatchId, context.DryRun);
            _emailsThisRun.Clear();
        }

        var key = ImportCells.Text(values, "external_key");
        var errors = new List<ImportMessage>();
        if (key is null) errors.Add(new("external_key", "The external key is required."));
        var fullName = ImportCells.Text(values, "full_name");
        if (fullName is null) errors.Add(new("full_name", "Enter the person's name."));
        else if (fullName.Length > FullNameMax) errors.Add(new("full_name", $"Keep the name to {FullNameMax} characters."));
        var email = ImportCells.Text(values, "email");
        if (email is null || email.Length > EmailMax || !IsAddress(email)) errors.Add(new("email", "Enter a valid email address."));
        else if (!_emailsThisRun.Add(email.ToLowerInvariant())) errors.Add(new("email", SameEmailInFile));
        var employee = ImportCells.Text(values, "employee_number");
        if (employee is { Length: > EmployeeNumberMax }) errors.Add(new("employee_number", $"Keep the employee number to {EmployeeNumberMax} characters."));

        var roleName = ImportCells.Text(values, "role");
        var allSitesText = ImportCells.Text(values, "all_sites");
        var allSites = false;
        if (allSitesText is not null && !ImportCells.TryBool(allSitesText, false, out allSites)) errors.Add(new("all_sites", "Enter yes, or leave all_sites blank."));
        var siteCodes = (ImportCells.Text(values, "sites") ?? string.Empty).Split(SiteSeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (roleName is null && (allSites || siteCodes.Count > 0)) errors.Add(new("sites", "Give a role to use sites."));
        if (roleName is not null && allSites && siteCodes.Count > 0) errors.Add(new("sites", "Use all_sites or sites, not both."));
        if (roleName is not null && !allSites && siteCodes.Count == 0) errors.Add(new("sites", "Choose at least one site, or all sites."));
        var primaryCode = ImportCells.Text(values, "primary_site");
        // Gate 4 CSE-R7-G4-08: a control character (CR, LF, TAB or another) in the name, the address or the employee number is refused,
        // checked on the cell as written (before trimming), so nothing of the kind reaches a stored user or the invitation mail
        foreach (var column in ControlCheckedColumns)
        {
            if (values.TryGetValue(column, out var cell) && cell is not null && cell.Any(char.IsControl))
                errors.Add(new(column, "Remove the line break or other control character from this cell."));
        }

        if (errors.Count > 0) return ImportRowOutcome.Fail(key, [.. errors]);

        // names resolve inside the caller's organization only (tenant filter and RLS); unknown and foreign read the same (RB-8)
        Guid? roleId = null;
        if (roleName is not null)
        {
            var lower = roleName.ToLowerInvariant();
            roleId = await db.Set<Role>().AsNoTracking().Where(r => r.Status == "active" && r.Name.ToLower() == lower).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
            if (roleId is null) errors.Add(new("role", RoleNotFound));
            else if (!await HoldsAsync(Areas.Users, Actions.Administer, ct)) errors.Add(new("role", RoleNeedsAdminister));
        }

        var siteIds = new List<Guid>();
        foreach (var code in siteCodes)
        {
            if (await SiteAsync(code, ct) is { } site) siteIds.Add(site);
            else
            {
                errors.Add(new("sites", SiteNotFound));
                break;
            }
        }

        Guid? primary = null;
        if (primaryCode is not null)
        {
            primary = await SiteAsync(primaryCode, ct);
            if (primary is null) errors.Add(new("primary_site", SiteNotFound));
            else if (roleId is not null && !allSites && !siteIds.Contains(primary.Value)) errors.Add(new("primary_site", "The primary site must be one of the person's sites."));
        }

        if (errors.Count > 0) return ImportRowOutcome.Fail(key, [.. errors]);

        // RB-2: the grant ceiling before anything is written; a refusal is a row error naming the role
        if (roleId is { } ceilingRole)
        {
            try
            {
                await ceiling.EnsureRoleWithinAsync(ceilingRole, allSites, allSites ? null : siteIds, ct);
            }
            catch (ForbiddenException)
            {
                return ImportRowOutcome.Fail(key, new ImportMessage("role", CeilingText));
            }
        }

        InviteUserResult invited;
        try
        {
            invited = await users.InviteAsync(new InviteUserRequest(fullName!, email!, employee, roleId, allSites, allSites ? null : siteIds,
                $"Imported in batch {context.BatchNumber}", primary), context.BatchId, ct);
        }
        catch (ValidationException v)
        {
            return ImportRowOutcome.Fail(key, [.. v.Errors.SelectMany(e => e.Value.Select(text => new ImportMessage(Column(e.Key), text)))]);
        }
        catch (ForbiddenException f)
        {
            return ImportRowOutcome.Fail(key, new ImportMessage(roleId is null ? null : "role", f.Message));
        }
        catch (ConflictException c)
        {
            return ImportRowOutcome.Fail(key, new ImportMessage(null, c.Message));
        }

        // RB-3: the accept link (invited.AcceptPath) is dropped here; only the user id goes back to the framework
        return new ImportRowOutcome(ImportOutcomes.Created, TargetRecordType, invited.UserId, key, []);
    }

    private static string? Column(string field) => field switch
    {
        "fullName" => "full_name",
        "email" => "email",
        "employeeNumber" => "employee_number",
        "roleId" => "role",
        "siteIds" => "sites",
        "primarySiteId" => "primary_site",
        _ => null,
    };

    private async Task<bool> HoldsAsync(string area, string action, CancellationToken ct) =>
        !ActorKinds.IsEvaluated(actor.ActorKind) || (await access.ForUserAsync(actor.ActorId, null, ct)).Has(area, action);

    /// <summary>A site by its short code (case ignored), inside the caller's organization.</summary>
    private async Task<Guid?> SiteAsync(string code, CancellationToken ct)
    {
        var lower = code.ToLowerInvariant();
        return await (from s in db.Set<Site>().AsNoTracking()
                      join n in db.Set<LocationNode>().AsNoTracking() on s.Id equals n.Id
                      where n.ShortCode != null && n.ShortCode.ToLower() == lower
                      select (Guid?)s.Id).FirstOrDefaultAsync(ct);
    }

    // ------------------------------------------------------------------------------------------------ undo (RB-6)

    public async Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default)
    {
        var user = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == targetRecordId).Select(u => new { u.Status }).SingleOrDefaultAsync(ct);
        if (user is null) return "this person is no longer listed.";
        if (user.Status != "invited" || await db.Set<Invitation>().AsNoTracking().AnyAsync(i => i.ResultingUserId == targetRecordId && i.Status == "accepted", ct))
        {
            return AcceptedBlocker;
        }

        return await db.Set<Invitation>().AsNoTracking().AnyAsync(i => i.ResultingUserId == targetRecordId && i.Status == "pending", ct)
            ? null
            : "this person's invitation is no longer pending.";
    }

    public async Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default)
    {
        // entry Permissions: undo withdraws invitations, so it needs users.administer besides the route's imports.administer
        if (!await HoldsAsync(Areas.Users, Actions.Administer, ct)) throw new ForbiddenException("Undoing a people import needs the users administer permission.");
        var rowVersion = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == targetRecordId).Select(u => u.RowVersion).SingleAsync(ct);
        await users.WithdrawInvitationAsync(targetRecordId, new DeactivateUserRequest(reason, rowVersion), ct);
    }
}
