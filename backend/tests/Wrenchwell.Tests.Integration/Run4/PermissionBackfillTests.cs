using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R1a, O6 and fork K6 (Addendum D24 + A1, change set section 8, PLT-59-AC4): existing organizations gain the four new
/// permission areas (scheduling, clocks, automation, projects) through the provisioning upgrade path
/// (ITenantProvisioning.EnsureBaselineUpgradesAsync, what TenantBaselineUpgrades runs at Worker start).
/// Technique copied from Run 3 WorkOrderUpgradeTests and Run 2 CustodyRecordIsolationTests: an organization provisioned before
/// Run 4 is simulated by removing its four-area grants as the superuser with triggers off (test setup only; the product never
/// deletes them). Expected baselines are fork K5 (binding). Red until the areas, the seed rows, M046 and the upgrade exist.
/// </summary>
public sealed class PermissionBackfillTests(TestDatabase fx)
{
    private const string FourAreas = "'scheduling','clocks','automation','projects'";

    private const string GrantsByRole = $"""
        SELECT r.name || ':' || p.area || '.' || p.action
        FROM app.role r JOIN app.role_permission rp ON rp.role_id = r.id AND rp.effective_to IS NULL JOIN platform.permission p ON p.id = rp.permission_id
        WHERE r.baseline AND p.area IN ({FourAreas})
        ORDER BY 1
        """;

    private const string GrantCount = $"""
        SELECT count(*) FROM app.role_permission rp JOIN platform.permission p ON p.id = rp.permission_id
        WHERE p.area IN ({FourAreas}) AND rp.effective_to IS NULL
        """;

    private const string RoleUpdated = "SELECT count(*) FROM audit.audit_event WHERE action = 'role.updated'";

    /// <summary>Fork K5 (change set section 8): the live four-area grants of every baseline role (roles holding nothing are absent).</summary>
    private static readonly string[] ExpectedGrants = BuildExpected();

    private static string[] BuildExpected()
    {
        var map = new Dictionary<string, string[]>
        {
            [BaselineRoles.Administrator] =
            [
                "scheduling.view", "scheduling.create", "scheduling.edit", "scheduling.approve", "scheduling.suspend", "scheduling.administer", "scheduling.move",
                "scheduling.freeze", "scheduling.availability", "scheduling.generate", "scheduling.export", "clocks.view", "clocks.administer",
                "automation.view", "automation.create", "automation.edit", "automation.enable", "automation.administer",
                "projects.view", "projects.create", "projects.edit", "projects.administer",
            ],
            [BaselineRoles.Planner] =
            [
                "scheduling.view", "scheduling.create", "scheduling.edit", "scheduling.move", "scheduling.availability", "scheduling.generate",
                "clocks.view", "projects.view", "projects.create", "projects.edit",
            ],
            [BaselineRoles.Supervisor] =
            [
                "scheduling.view", "scheduling.create", "scheduling.edit", "scheduling.move", "scheduling.availability", "scheduling.generate",
                "scheduling.approve", "scheduling.suspend", "scheduling.freeze", "scheduling.export",
                "clocks.view", "projects.view", "projects.create", "projects.edit", "projects.administer",
            ],
            [BaselineRoles.Technician] = ["scheduling.view"],
            [BaselineRoles.Auditor] = ["scheduling.view", "scheduling.export", "clocks.view", "automation.view", "projects.view"],
        };
        return [.. map.SelectMany(kv => kv.Value.Select(v => $"{kv.Key}:{v}")).Order(StringComparer.Ordinal)];
    }

    private static List<string> Sorted(IEnumerable<string> rows) => [.. rows.Order(StringComparer.Ordinal)];

    private Task<List<string>> GrantsAsync(Guid org) => fx.AsAppAsync(org, c => Sql.RowsAsync(c, GrantsByRole));

    [Fact] // O6 / K6 control: a newly provisioned organization already holds the four areas per K5, and the upgrade adds nothing for it
    public async Task O6_GivenNewOrganization_WhenProvisioned_ThenBaselineRolesHoldTheFourAreasAndUpgradeAddsNothing()
    {
        var o = await R2.OrgAsync(fx, "r4-perm-new");
        Assert.Equal(ExpectedGrants, Sorted(await GrantsAsync(o.Org.OrgId)));
        Assert.Equal(0, await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync()));
    }

    [Fact] // O6 / K6 / PLT-59-AC4: an organization provisioned before Run 4 gains exactly the K5 grants with one role.updated audit per changed role (granted by the system actor); a custom role and organization B are untouched; an ended grant is not given back; a second run adds nothing
    public async Task O6_GivenOrganizationWithoutTheFourAreas_WhenUpgradeRuns_ThenBaselineGrantsAddedAuditedOncePerRole_EndedGrantNotRestored_Idempotent()
    {
        var o = await R2.OrgAsync(fx, "r4-perm-old");
        var b = await R2.OrgAsync(fx, "r4-perm-other");
        var org = o.Org.OrgId;
        var system = SystemActor.Id;

        var custom = await fx.AsAppAsync(org, async c =>
        {
            var id = await Sql.ScalarAsync<Guid>(c, "INSERT INTO app.role (org_id, id, name, baseline, created_by, updated_by) VALUES (@o, uuidv7(), 'Shift planner (custom)', false, @a, @a) RETURNING id",
                ("o", org), ("a", system));
            await Sql.ExecAsync(c, """
                INSERT INTO app.role_permission (org_id, id, role_id, permission_id, granted_by, created_by, updated_by)
                SELECT @o, uuidv7(), @r, p.id, @a, @a, @a FROM platform.permission p WHERE p.area = 'assets' AND p.action = 'view'
                """, ("o", org), ("r", id), ("a", system));
            return id;
        }, commit: true);

        // simulate an organization provisioned before Run 4 (superuser, triggers off, test setup only)
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
            await Sql.ExecAsync(super, $"DELETE FROM app.role_permission rp USING platform.permission p WHERE rp.org_id = @o AND p.id = rp.permission_id AND p.area IN ({FourAreas})", ("o", org));
            await tx.CommitAsync();
        }

        Assert.Empty(await GrantsAsync(org));
        var bGrants = await fx.CountAsync(b.Org.OrgId, GrantCount);
        var bAudit = await fx.CountAsync(b.Org.OrgId, RoleUpdated);
        var auditBefore = await fx.CountAsync(org, RoleUpdated);
        var seqBefore = await fx.CountAsync(org, "SELECT coalesce(max(seq), 0) FROM audit.audit_event");

        var added = await fx.RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync());

        Assert.Equal(ExpectedGrants.Length, added);
        Assert.Equal(ExpectedGrants, Sorted(await GrantsAsync(org)));
        // one role.updated per changed baseline role: Administrator, Planner/Scheduler, Supervisor/Approver, Technician, Read-only/Auditor
        Assert.Equal(auditBefore + 5, await fx.CountAsync(org, RoleUpdated));
        Assert.Equal(
            Sorted([BaselineRoles.Administrator, BaselineRoles.Planner, BaselineRoles.Supervisor, BaselineRoles.Technician, BaselineRoles.Auditor]),
            Sorted(await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
                SELECT r.name FROM audit.audit_event a JOIN app.role r ON r.id = a.entity_id WHERE a.action = 'role.updated' AND a.seq > @s
                """, ("s", seqBefore)))));
        // each audit lists only four-area keys as added
        Assert.Equal(0L, await fx.CountAsync(org, $"""
            SELECT count(*) FROM audit.audit_event a, jsonb_array_elements_text(a.new_value -> 'added') k
            WHERE a.action = 'role.updated' AND a.seq > @s AND split_part(k, '.', 1) NOT IN ({FourAreas})
            """, ("s", seqBefore)));
        Assert.Equal((long)ExpectedGrants.Length, await fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event a, jsonb_array_elements_text(a.new_value -> 'added') k WHERE a.action = 'role.updated' AND a.seq > @s
            """, ("s", seqBefore)));
        Assert.Equal([system.ToString()], await fx.AsAppAsync(org, c => Sql.RowsAsync(c, $"""
            SELECT DISTINCT rp.granted_by::text FROM app.role_permission rp JOIN platform.permission p ON p.id = rp.permission_id WHERE p.area IN ({FourAreas})
            """)));

        // the custom role is untouched: still exactly its one assets grant (no automatic grant of the new areas to custom roles)
        Assert.Equal(["assets.view"], await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT p.area || '.' || p.action FROM app.role_permission rp JOIN platform.permission p ON p.id = rp.permission_id WHERE rp.role_id = @r
            """, ("r", custom))));

        // organization B untouched
        Assert.Equal(bGrants, await fx.CountAsync(b.Org.OrgId, GrantCount));
        Assert.Equal(bAudit, await fx.CountAsync(b.Org.OrgId, RoleUpdated));

        // an administrator ends the Planner's scheduling grants (dated, never deleted): the upgrade does not give them back
        await fx.AsAppAsync(org, c => Sql.ExecAsync(c, """
            UPDATE app.role_permission rp SET effective_to = now(), row_version = rp.row_version + 1
            FROM platform.permission p, app.role r
            WHERE p.id = rp.permission_id AND p.area = 'scheduling' AND r.id = rp.role_id AND r.name = @n AND rp.effective_to IS NULL
            """, ("n", BaselineRoles.Planner)), commit: true);

        // second run (and a third through the provisioning entry point): nothing added, nothing restored, no audit
        Assert.Equal(0, await fx.RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync()));
        await fx.RunAsync(org, async sp => { await sp.GetRequiredService<ITenantProvisioning>().EnsureTenantBaselineAsync("ignored"); return true; });
        var expectedAfterEnd = ExpectedGrants.Where(g => !g.StartsWith($"{BaselineRoles.Planner}:scheduling.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(expectedAfterEnd, Sorted(await GrantsAsync(org)));
        Assert.Equal(auditBefore + 5, await fx.CountAsync(org, RoleUpdated));
    }

    [Fact] // K6: "never-held areas only": a role that still holds one grant in a new area (here the Technician's scheduling.view, ended) is not re-granted that area, while the other roles are backfilled
    public async Task O6_GivenAreaEverHeldByRole_WhenUpgradeRuns_ThenThatRoleNotBackfilledOthersAre()
    {
        var o = await R2.OrgAsync(fx, "r4-perm-ended");
        var org = o.Org.OrgId;

        // end the Technician's scheduling.view (dated), then remove every other four-area grant (never held) as test setup
        await fx.AsAppAsync(org, c => Sql.ExecAsync(c, """
            UPDATE app.role_permission rp SET effective_to = now(), row_version = rp.row_version + 1
            FROM platform.permission p, app.role r
            WHERE p.id = rp.permission_id AND p.area = 'scheduling' AND r.id = rp.role_id AND r.name = @n AND rp.effective_to IS NULL
            """, ("n", BaselineRoles.Technician)), commit: true);
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
            await Sql.ExecAsync(super, $"""
                DELETE FROM app.role_permission rp USING platform.permission p, app.role r
                WHERE rp.org_id = @o AND p.id = rp.permission_id AND p.area IN ({FourAreas}) AND r.id = rp.role_id AND r.name <> @n
                """, ("o", org), ("n", BaselineRoles.Technician));
            await tx.CommitAsync();
        }

        var added = await fx.RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync());

        var expected = ExpectedGrants.Where(g => !g.StartsWith($"{BaselineRoles.Technician}:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(expected.Length, added);
        Assert.Equal(expected, Sorted(await GrantsAsync(org)));
        Assert.Equal(0, await fx.RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync()));
    }
}
