using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>Rule data of round R6 (platform.identity_defaults): qualification warning window, the longest key lifetime and the password-reset cooldown (R6f).</summary>
public static class IdentityRules
{
    public const string Set = "platform.identity_defaults";
    public const string QualificationExpiringDays = "qualification.expiring_days";
    public const string ApiKeyMaxLifetimeDays = "api_key.max_lifetime_days";
    public const string PasswordResetCooldownMinutes = "password_reset.cooldown_minutes";
}

/// <summary>Audit actions of round R6 identity work.</summary>
public static class IdentityActions
{
    public const string ApiKeyRefused = "security.api_key_refused";
    public const string ApiKeyCreated = "api_key.created";
    public const string ApiKeyRevoked = "api_key.revoked";
    public const string IpDenied = "security.sign_in_ip_denied";
    public const string PasswordReset = "security.password_reset";
}

/// <summary>
/// Service accounts and their API keys (PLT-20). A service account is a non-human principal of one organization with a
/// fixed set of permission keys (never administer, approve or sign: those need a person) and a human owner; it has no
/// password and cannot sign in interactively. A key is shown once at creation; only its SHA-256 and a public prefix are
/// stored. Scopes of a key are a subset of the account's permissions; a key expires with no grace and can be revoked.
/// </summary>
public sealed class ServiceAccountService(AppDbContext db, IAuditWriter audit, IClock clock, RuleLookup rules, ActorContext actor, IAccessEvaluator access)
{
    /// <summary>Actions a machine may hold: reading, recording and exporting data; never approving, signing or administering.</summary>
    public static readonly string[] MachineActions = [Actions.View, Actions.Create, Actions.Edit, Actions.Export];

    /// <summary>
    /// R6f finding 2 (D84): areas that govern who may do what (identity, access, delegation, address allow-lists, organization
    /// settings and rule data) are never machine scopes, whatever the action; a key that could reach them could widen access.
    /// </summary>
    public static readonly string[] HumanOnlyAreas =
        [Areas.Users, Areas.Roles, Areas.Teams, Areas.ServiceAccounts, Areas.Delegations, Areas.Configuration, Areas.Organization];

    /// <summary>
    /// Run 6 R1 (RPT-05 section 4, P 8 SA-5): areas whose machine verbs are narrower than <see cref="MachineActions"/>. Reports keys read
    /// and export only; saved reports and dashboards (create, edit) are human artifacts. approve and administer are outside MachineActions anyway.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> MachineAreaVerbs = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [Areas.Reports] = [Actions.View, Actions.Export],
    };

    private static readonly string[] ReportsMachineVerbs = MachineAreaVerbs[Areas.Reports];

    /// <summary>Whether a permission key (area.action) may be held by a machine.</summary>
    public static bool IsMachineScope(string key)
    {
        var dot = key.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0) return false;
        var area = key[..dot];
        var action = key[(dot + 1)..];
        if (MachineAreaVerbs.TryGetValue(area, out var verbs) && !verbs.Contains(action, StringComparer.Ordinal)) return false;
        return MachineActions.Contains(action, StringComparer.Ordinal) && !HumanOnlyAreas.Contains(area, StringComparer.Ordinal);
    }

    public async Task<IReadOnlyList<string>> AvailableScopesAsync(CancellationToken ct = default) =>
        (await db.Set<Permission>().Where(p => MachineActions.Contains(p.Action) && !HumanOnlyAreas.Contains(p.Area))
            .Where(p => p.Area != Areas.Reports || ReportsMachineVerbs.Contains(p.Action)) // Run 6 R1: reports keys view and export only
            .OrderBy(p => p.Area).ThenBy(p => p.Action)
            .Select(p => p.Area + "." + p.Action).ToListAsync(ct));

    /// <summary>
    /// R6f finding 2 (D84): a machine acts on every site, so a person may give an account or key only scopes they hold
    /// themselves on all sites (own grants, not delegated ones). Non-person actors cannot grant machine scopes at all.
    /// System jobs (seed, tools) are not evaluated.
    /// </summary>
    private async Task EnsureCreatorHoldsAsync(IEnumerable<string> scopes, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return;
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can grant scopes to a service account.");
        var mine = await access.ForUserAsync(actor.ActorId, null, ct);
        var beyond = scopes.Where(s => !mine.OwnGrants.TryGetValue(s, out var sites) || !sites.AllSites).ToList();
        if (beyond.Count > 0)
        {
            throw new ForbiddenException($"You can give a service account only permissions you hold on all sites yourself; you do not hold {beyond[0]} on all sites.");
        }
    }

    /// <summary>Server sort (UX1 contract E): name and status; default name ascending.</summary>
    private static readonly SortMap<ServiceAccount> ListSorts = SortMap<ServiceAccount>.By(a => a.Id).Key("name", a => a.NameNormalized).Key("status", a => a.Status);

    public async Task<Page<ServiceAccountListItem>> ListAsync(PageRequest q, CancellationToken ct = default)
    {
        var query = db.Set<ServiceAccount>().AsQueryable();
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var s = q.Search.Trim().ToLowerInvariant();
            query = query.Where(a => a.NameNormalized.Contains(s));
        }

        if (!string.IsNullOrWhiteSpace(q.Status)) query = query.Where(a => a.Status == q.Status);
        var total = await query.CountAsync(ct);
        var size = Math.Clamp(q.PageSize, 1, 100);
        var page = Math.Max(1, q.Page);
        var now = clock.UtcNow;
        var ordered = ListSorts.Apply(query, new SortRequest(q.Sort, q.Dir)) ?? query.OrderBy(a => a.NameNormalized).ThenBy(a => a.Id);
        var pageIds = await ordered.Skip((page - 1) * size).Take(size).Select(a => a.Id).ToListAsync(ct);
        var rows = await (from a in db.Set<ServiceAccount>()
                          join u in db.Set<AppUser>() on a.OwnerUserId equals u.Id
                          where pageIds.Contains(a.Id)
                          select new
                          {
                              a.Id, a.Name, a.OwnerUserId, Owner = u.FullName, OwnerActive = u.Status == "active", a.Status, a.Permissions,
                              Keys = db.Set<ApiKey>().Count(k => k.ServiceAccountId == a.Id && k.RevokedAt == null && k.ExpiresAt > now),
                          }).ToListAsync(ct);
        rows = [.. rows.OrderBy(r => pageIds.IndexOf(r.Id))];
        return new Page<ServiceAccountListItem>(
            rows.Select(r => new ServiceAccountListItem(r.Id, r.Name, r.OwnerUserId, r.Owner, r.OwnerActive, r.Status, ParsePermissions(r.Permissions), r.Keys)).ToList(),
            total, page, size);
    }

    public async Task<ServiceAccountDetail> GetAsync(Guid id, CancellationToken ct = default)
    {
        var a = await db.Set<ServiceAccount>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Service account");
        var owner = await db.Set<AppUser>().Where(u => u.Id == a.OwnerUserId).Select(u => new { u.FullName, u.Status }).SingleAsync(ct);
        var now = clock.UtcNow;
        var keys = await db.Set<ApiKey>().Where(k => k.ServiceAccountId == id).OrderByDescending(k => k.IssuedAt).ToListAsync(ct);
        return new ServiceAccountDetail(a.Id, a.Name, a.Purpose, a.OwnerUserId, owner.FullName, owner.Status == "active", a.Status, ParsePermissions(a.Permissions),
            a.RowVersion, keys.Select(k => KeyView(k, now)).ToList(), await AvailableScopesAsync(ct),
            await rules.IntAsync(IdentityRules.Set, IdentityRules.ApiKeyMaxLifetimeDays, ct));
    }

    public async Task<Guid> SaveAsync(Guid? id, SaveServiceAccount req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var errors = new Dictionary<string, string[]>();
        var name = req.Name?.Trim();
        if (string.IsNullOrEmpty(name)) errors["name"] = ["Name is required."];
        else if (name.Length > 120) errors["name"] = ["Use at most 120 characters."];
        var purpose = req.Purpose?.Trim();
        if (string.IsNullOrEmpty(purpose)) errors["purpose"] = ["Purpose is required."];
        else if (purpose.Length > 500) errors["purpose"] = ["Use at most 500 characters."];
        var scopes = (req.Scopes ?? []).Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (scopes.Count == 0) errors["scopes"] = ["Choose at least one scope."];
        else
        {
            var allowed = (await AvailableScopesAsync(ct)).ToHashSet(StringComparer.Ordinal);
            if (scopes.Any(s => !allowed.Contains(s))) errors["scopes"] = ["A service account can read, record, edit and export data; approving, signing, administering and managing users, roles, teams, delegations, service accounts or settings need a person."];
        }

        if (req.OwnerUserId is not { } ownerId || !await db.Set<AppUser>().AnyAsync(u => u.Id == ownerId && u.Status == "active", ct))
        {
            errors["ownerUserId"] = ["Choose an active person as the owner."];
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        var permissions = JsonSerializer.Serialize(scopes);

        if (id is null)
        {
            await EnsureCreatorHoldsAsync(scopes, ct);
            if (await db.Set<ServiceAccount>().AnyAsync(a => a.NameNormalized == name!.ToLowerInvariant(), ct)) throw new ValidationException("name", "Another service account has this name.");
            var created = new ServiceAccount
            {
                OrgId = orgId, Id = Ids.New(), Name = name!, Purpose = purpose, OwnerUserId = req.OwnerUserId!.Value, Status = "active", Permissions = permissions,
            };
            db.Add(created);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("service_account.created", "service_account", created.Id, null,
                new { created.Name, created.Purpose, owner_user_id = created.OwnerUserId, scopes }), ct);
            return created.Id;
        }

        var a = await db.Set<ServiceAccount>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Service account");
        if (req.RowVersion is not { } rv || rv != a.RowVersion) throw new ConcurrencyException();
        if (a.NameNormalized != name!.ToLowerInvariant() && await db.Set<ServiceAccount>().AnyAsync(x => x.Id != a.Id && x.NameNormalized == name.ToLowerInvariant(), ct))
        {
            throw new ValidationException("name", "Another service account has this name.");
        }

        var before = new { a.Name, a.Purpose, owner_user_id = a.OwnerUserId, scopes = ParsePermissions(a.Permissions) };
        await EnsureCreatorHoldsAsync(scopes.Where(s => !before.scopes.Contains(s)), ct); // only scopes being added are a new grant
        a.Name = name;
        a.Purpose = purpose;
        a.OwnerUserId = req.OwnerUserId!.Value;
        a.Permissions = permissions;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("service_account.updated", "service_account", a.Id, before, new { a.Name, a.Purpose, owner_user_id = a.OwnerUserId, scopes }), ct);
        return a.Id;
    }

    /// <summary>Disabling stops every key of the account at once (keys stay for the record); enabling again needs a reason.</summary>
    public async Task SetStatusAsync(Guid id, bool enabled, string? reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("reason", "Give a reason.");
        var a = await db.Set<ServiceAccount>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Service account");
        var target = enabled ? "active" : "disabled";
        if (a.Status == target) throw new ConflictException(enabled ? "This service account is already active." : "This service account is already disabled.");
        var before = a.Status;
        a.Status = target;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(enabled ? "service_account.enabled" : "service_account.disabled", "service_account", a.Id, new { status = before }, new { status = target }, reason.Trim()), ct);
    }

    /// <summary>Creates a key: the value is returned once and never stored (PLT-20 AC4). Expiry is required and capped by rule data.</summary>
    public async Task<ApiKeyCreated> CreateKeyAsync(Guid accountId, CreateApiKey req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var a = await db.Set<ServiceAccount>().SingleOrDefaultAsync(x => x.Id == accountId, ct) ?? throw new NotFoundException("Service account");
        if (a.Status != "active") throw new ConflictException("This service account is disabled. Enable it before creating a key.");
        if (!await db.Set<AppUser>().AnyAsync(u => u.Id == a.OwnerUserId && u.Status == "active", ct)) throw new ConflictException("The owner is deactivated. Choose a new owner first.");
        var errors = new Dictionary<string, string[]>();
        var accountScopes = ParsePermissions(a.Permissions);
        var scopes = (req.Scopes is { Count: > 0 } ? req.Scopes : accountScopes).Select(s => s.Trim()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (scopes.Any(s => !accountScopes.Contains(s))) errors["scopes"] = ["A key's scope must be within the service account's scopes."];
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct); // Run 13b R4 (FX13b-4): the business date of the injected clock (one clock)
        var maxDays = await rules.IntAsync(IdentityRules.Set, IdentityRules.ApiKeyMaxLifetimeDays, ct);
        if (req.ExpiresOn is not { } expiresOn) errors["expiresOn"] = ["Set an expiry date."];
        else if (expiresOn <= today) errors["expiresOn"] = ["Choose a date after today."];
        else if (expiresOn > today.AddDays(maxDays)) errors["expiresOn"] = [$"A key can last at most {maxDays} days."];
        var label = string.IsNullOrWhiteSpace(req.Label) ? a.Name : req.Label.Trim();
        if (label.Length > 120) errors["label"] = ["Use at most 120 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        await EnsureCreatorHoldsAsync(scopes, ct); // a key is a new all-sites grant

        // the key ends at the end of its expiry date in the organization's time zone
        var expiresAt = await db.Database.SqlQuery<DateTimeOffset>(
            $"SELECT (({req.ExpiresOn!.Value.AddDays(1)})::timestamp AT TIME ZONE o.default_time_zone) AS \"Value\" FROM platform.organization o WHERE o.id = {orgId}").SingleAsync(ct);
        var (key, prefix) = await NewKeyAsync(orgId, ct);
        var row = new ApiKey
        {
            OrgId = orgId, Id = Ids.New(), ServiceAccountId = a.Id, Label = label, KeyPrefix = prefix, KeyHash = Tokens.Hash(key), Scopes = [.. scopes],
            IssuedAt = clock.UtcNow, ExpiresAt = expiresAt,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(IdentityActions.ApiKeyCreated, "api_key", row.Id, null,
            new { service_account_id = a.Id, row.Label, key_prefix = prefix, scopes, expires_at = expiresAt }), ct);
        return new ApiKeyCreated(row.Id, key, prefix, scopes, expiresAt);
    }

    public async Task RevokeKeyAsync(Guid accountId, Guid keyId, string? reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("reason", "Give a reason.");
        var k = await db.Set<ApiKey>().SingleOrDefaultAsync(x => x.Id == keyId && x.ServiceAccountId == accountId, ct) ?? throw new NotFoundException("API key");
        if (k.RevokedAt is not null) throw new ConflictException("This key is already revoked.");
        k.RevokedAt = clock.UtcNow;
        k.RevokeReason = reason.Trim();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(IdentityActions.ApiKeyRevoked, "api_key", k.Id, new { revoked = false }, new { revoked = true, key_prefix = k.KeyPrefix }, reason.Trim()), ct);
    }

    /// <summary>
    /// Key format wwk_PREFIX.ORG.SECRET: the prefix is public (shown in lists), the organization routes the lookup, the secret is 256 random
    /// bits. Run 6 R4a (PLT-32): a sandbox organization issues wws_PREFIX.ORG.SECRET (the prefix kind follows org_kind).
    /// </summary>
    private async Task<(string Key, string Prefix)> NewKeyAsync(Guid orgId, CancellationToken ct)
    {
        var kindPrefix = ApiKeyHeader.PrefixOf(await OrgEnvironment.KindAsync(db, orgId, ct));
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var prefix = kindPrefix + Totp.ToBase32(RandomNumberGenerator.GetBytes(5));
            // key_prefix is unique across organizations; the check reads only this organization, the unique index catches the rest
            if (await db.Set<ApiKey>().AnyAsync(k => k.KeyPrefix == prefix, ct)) continue;
            return ($"{prefix}.{orgId:N}.{Tokens.New()}", prefix);
        }

        throw new InvalidOperationException("Could not mint a unique key prefix.");
    }

    public static ApiKeyView KeyView(ApiKey k, DateTimeOffset now) =>
        new(k.Id, k.Label, k.KeyPrefix, k.Scopes, k.IssuedAt, k.ExpiresAt, k.LastUsedAt, k.RevokedAt, k.RevokeReason,
            k.RevokedAt is not null ? "revoked" : k.ExpiresAt <= now ? "expired" : "active");

    public static IReadOnlyList<string> ParsePermissions(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

/// <summary>
/// Validates an API key from the X-Api-Key header in its own short tenant unit of work (like browser sessions, TA 6.1):
/// the organization comes from the key, the key row is found by its public prefix and compared by hash in fixed time,
/// then expiry (no grace), revocation, the account's status and its owner's status are checked on every request, so a
/// revocation or deactivation takes effect on the next call (no cache: propagation delay 0, within the documented
/// api_key.cache_seconds ceiling). Every use and every refusal of a known key is an audit event; the key is never logged.
/// </summary>
public sealed class ApiKeyValidator(IServiceScopeFactory scopes, IClock clock) : IApiKeyValidator
{
    public async Task<ApiKeyCheck> ValidateAsync(string key, string method, string route, IPAddress? source, CancellationToken ct = default)
    {
        var parts = key.Split('.');
        var presentedKind = parts.Length == 3 ? ApiKeyHeader.KindOf(parts[0]) : null;
        if (parts.Length != 3 || presentedKind is null || parts[0].Length > 16
            || !Guid.TryParseExact(parts[1], "N", out var orgId) || parts[2].Length < 20)
        {
            return new ApiKeyCheck(null, "malformed");
        }

        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        string orgKind;
        using (db.UnscopedRegistryRead())
        {
            var org = await db.Set<Organization>().Where(o => o.Id == orgId).Select(o => new { o.Status, o.OrgKind }).SingleOrDefaultAsync(ct);
            if (org?.Status != "active") return new ApiKeyCheck(null, "organization");
            orgKind = org.OrgKind;
        }

        // Run 6 R4a (PLT-32 rule 6): the key row is found by the random part of its prefix whatever kind is presented, so a key shown
        // with the other kind's prefix is recognised (and refused key_kind_mismatch) instead of passing as merely unknown
        var body = parts[0][ApiKeyHeader.Prefix.Length..];
        var candidates = ApiKeyHeader.Prefixes.Select(p => p + body).ToList();

        var actor = sp.GetRequiredService<ActorContext>();
        actor.OrgId = orgId;
        actor.Source = "api";
        actor.SourceAddress = source;
        await db.BeginTenantScopeAsync(orgId, ct);
        try
        {
            var now = clock.UtcNow;
            var row = await db.Set<ApiKey>().SingleOrDefaultAsync(k => candidates.Contains(k.KeyPrefix) && k.ServiceAccountId != null, ct);
            var canonical = row is null ? key : row.KeyPrefix + key[parts[0].Length..];
            if (row is null || !Tokens.FixedTimeEquals(row.KeyHash, Tokens.Hash(canonical)))
            {
                await db.RollbackTenantScopeAsync(ct);
                return new ApiKeyCheck(null, "unknown");
            }

            var account = await db.Set<ServiceAccount>().SingleAsync(a => a.Id == row.ServiceAccountId, ct);
            var ownerActive = await db.Set<AppUser>().AnyAsync(u => u.Id == account.OwnerUserId && u.Status == "active", ct);
            var accountScopes = ServiceAccountService.ParsePermissions(account.Permissions);
            // R6f finding 2 (D84): an account stored with a human-only area before the fix gets nothing from it
            var scopesNow = row.Scopes.Where(s => accountScopes.Contains(s) && ServiceAccountService.IsMachineScope(s)).Order(StringComparer.Ordinal).ToList();
            actor.SetServiceAccount(orgId, account.Id, account.Name, row.Id, scopesNow);
            actor.SourceAddress = source;
            var audit = sp.GetRequiredService<IAuditWriter>();

            string? refused = row.KeyPrefix != parts[0] || ApiKeyHeader.KindOf(row.KeyPrefix) != orgKind ? "key_kind_mismatch"
                : row.RevokedAt is not null ? "revoked"
                : row.ExpiresAt <= now ? "expired"
                : account.Status != "active" ? "account_disabled"
                : !ownerActive ? "owner_deactivated"
                : scopesNow.Count == 0 ? "no_scope"
                : null;
            if (refused is not null)
            {
                await audit.WriteAsync(new AuditEntry(IdentityActions.ApiKeyRefused, "api_key", row.Id, null, new { reason = refused, key_prefix = row.KeyPrefix, method, route }), ct);
                await db.CommitTenantScopeAsync(ct);
                return new ApiKeyCheck(null, refused);
            }

            // one conditional UPDATE, not a tracked save: parallel requests with the same key would otherwise collide on
            // row_version and fail with 412 (session slide fix sweep); last used only ever moves forward
            var by = db.Actor?.ActorId ?? SystemActor.Id; // what the audit-columns interceptor would stamp
            await db.Set<ApiKey>().Where(k => k.Id == row.Id && (k.LastUsedAt == null || k.LastUsedAt < now)).ExecuteUpdateAsync(u => u
                .SetProperty(k => k.LastUsedAt, now)
                .SetProperty(k => k.UpdatedBy, by).SetProperty(k => k.RowVersion, k => k.RowVersion + 1), ct);
            await audit.WriteAsync(new AuditEntry(SecurityActions.ApiKeyUsed, "api_key", row.Id, null, new { key_prefix = row.KeyPrefix, method, route }), ct);
            await db.CommitTenantScopeAsync(ct);
            return new ApiKeyCheck(new ApiKeyPrincipal(orgId, account.Id, account.Name, row.Id, scopesNow), null);
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }
}
