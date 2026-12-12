using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 6 R4a (PLT-32, D19, A8): the kind of the organization in scope, production or sandbox. ww_app reads only org_kind and
/// sandbox_seed_state of platform.organization (column grant), so this projects org_kind alone; org_kind is set once at provisioning.
/// A sandbox suppresses outbound email (outbox status suppressed), issues keys with the sandbox prefix, names exports SANDBOX-... and
/// answers X-Ww-Environment: sandbox.
/// </summary>
public static class OrgEnvironment
{
    public const string Header = "X-Ww-Environment";
    public const string FilePrefix = "SANDBOX-";

    public static async Task<string> KindAsync(AppDbContext db, Guid orgId, CancellationToken ct = default)
    {
        using var _ = db.UnscopedRegistryRead();
        return await db.Set<Organization>().Where(o => o.Id == orgId).Select(o => o.OrgKind).SingleOrDefaultAsync(ct) ?? Run6ReportingValues.OrgKindProduction;
    }

    /// <summary>The kind of the organization of the current tenant scope (production when none is in scope).</summary>
    public static async Task<string> CurrentKindAsync(AppDbContext db, CancellationToken ct = default) =>
        db.ScopeOrgId is { } org ? await KindAsync(db, org, ct) : Run6ReportingValues.OrgKindProduction;

    public static async Task<bool> IsSandboxAsync(AppDbContext db, CancellationToken ct = default) =>
        await CurrentKindAsync(db, ct) == Run6ReportingValues.OrgKindSandbox;
}
