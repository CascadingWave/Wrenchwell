using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R1a: existing organizations gain the four new permission areas (requests, work_orders, checklists, comments), their
/// baseline grants and the work order seeds through the provisioning upgrade path (WOM-41-AC4, F16 pattern, contract 2 and 3).
/// Precedent: CustodyRecordIsolationTests' F16 upgrade test. Setup simulates an organization provisioned before Run 3 by
/// removing those rows as the superuser with triggers off (test setup only; the product never deletes them), then calls
/// ITenantProvisioning.EnsureBaselineUpgradesAsync (what TenantBaselineUpgrades runs at Worker start).
/// Grants are asserted by area per baseline role (the verbs' modelling is the Developer's choice, spec 8); the exact
/// spec 8 verb matrix is asserted by WorkOrderRolesTests at HTTP level and by Run3RoundR1Tests on the definitions.
/// Red until the areas, grants, seeds, settings tables and the upgrade exist.
/// </summary>
public sealed class WorkOrderUpgradeTests(TestDatabase fx)
{
    private static readonly string[] NewAreas = ["checklists", "comments", "requests", "work_orders"];

    private const string AreasByRole = """
        SELECT r.name || ':' || string_agg(DISTINCT p.area, ',' ORDER BY p.area)
        FROM app.role r JOIN app.role_permission rp ON rp.role_id = r.id AND rp.effective_to IS NULL JOIN platform.permission p ON p.id = rp.permission_id
        WHERE r.baseline AND p.area IN ('requests', 'work_orders', 'checklists', 'comments')
        GROUP BY r.name ORDER BY r.name
        """;

    private const string GrantCount = """
        SELECT count(*) FROM app.role_permission rp JOIN platform.permission p ON p.id = rp.permission_id
        WHERE p.area IN ('requests', 'work_orders', 'checklists', 'comments') AND rp.effective_to IS NULL
        """;

    /// <summary>Spec 8 and contract 3: which of the four areas each baseline role holds anything in.</summary>
    private static readonly string[] ExpectedAreas =
    [
        $"{BaselineRoles.Administrator}:checklists,comments,requests,work_orders",
        $"{BaselineRoles.OperatorDriver}:checklists,comments,requests", // Run 4 R5 disclosed edit (Q4/K81, RS): checklists.execute for the pre-use check
        $"{BaselineRoles.Planner}:checklists,comments,requests,work_orders",
        $"{BaselineRoles.Auditor}:checklists,comments,requests,work_orders",
        $"{BaselineRoles.Requester}:comments,requests",
        $"{BaselineRoles.Storeroom}:work_orders",
        $"{BaselineRoles.Supervisor}:checklists,comments,requests,work_orders",
        $"{BaselineRoles.Technician}:checklists,comments,requests,work_orders",
    ];

    private static IEnumerable<string> Sorted(IEnumerable<string> rows) => rows.Order(StringComparer.Ordinal);

    [Fact] // WOM-41-AC4 / contract 3: a newly provisioned organization already holds the areas per role, and the upgrade is a no-op for it
    public async Task WOM41_AC4_GivenNewOrganization_WhenProvisioned_ThenRolesHoldTheNewAreasAndUpgradeAddsNothing()
    {
        var o = await R2.OrgAsync(fx, "r3-upg-new");
        Assert.Equal(Sorted(ExpectedAreas), Sorted(await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, AreasByRole))));
        Assert.Equal(0, await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync()));
    }

    [Fact] // spec 8 / PEN-31 on the grants: Requester and Operator hold no work_orders permission at all and nothing named view_costs or execute
    public async Task WOM41_GivenNewOrganization_WhenReadingGrants_ThenRequesterAndOperatorHaveNoWorkOrderAccess()
    {
        var o = await R2.OrgAsync(fx, "r3-upg-new");
        var rows = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, """
            SELECT r.name || ':' || p.area || '.' || p.action FROM app.role r JOIN app.role_permission rp ON rp.role_id = r.id AND rp.effective_to IS NULL
            JOIN platform.permission p ON p.id = rp.permission_id WHERE r.baseline AND r.name IN (@req, @opr)
            """, ("req", BaselineRoles.Requester), ("opr", BaselineRoles.OperatorDriver)));
        Assert.DoesNotContain(rows, r => r.Contains(":work_orders.", StringComparison.Ordinal));
        // Run 4 R5 disclosed edit (Q4/K81, RS): the Operator's one execute grant is checklists.execute (pre-use check); still no work_orders execute and no view_costs
        Assert.DoesNotContain(rows, r => r.EndsWith(".view_costs", StringComparison.Ordinal) || (r.EndsWith(".execute", StringComparison.Ordinal) && r != $"{BaselineRoles.OperatorDriver}:checklists.execute"));
        Assert.Contains($"{BaselineRoles.Requester}:requests.create", rows);
        Assert.Contains($"{BaselineRoles.OperatorDriver}:requests.create", rows);
        Assert.DoesNotContain(rows, r => r.EndsWith(".administer", StringComparison.Ordinal) || r.EndsWith(".export", StringComparison.Ordinal));
    }

    [Fact] // WOM-41-AC4 + contract 2: an organization provisioned before Run 3 gains the four areas' baseline grants, the five work order lists, the work_order numbering sequence, the type and priority settings; a custom role and organization B are untouched; a second run is a no-op (O6)
    public async Task WOM41_AC4_GivenOrganizationWithoutRun3Rows_WhenUpgradeRuns_ThenGrantsAndSeedsAdded_CustomRoleAndOrgBUntouched_SecondRunNoOp()
    {
        var o = await R2.OrgAsync(fx, "r3-upg-old");
        var b = await R2.OrgAsync(fx, "r3-upg-other");
        var org = o.Org.OrgId;
        var system = SystemActor.Id;

        var custom = await fx.AsAppAsync(org, async c =>
        {
            var id = await Sql.ScalarAsync<Guid>(c, "INSERT INTO app.role (org_id, id, name, baseline, created_by, updated_by) VALUES (@o, uuidv7(), 'Gate clerk', false, @a, @a) RETURNING id",
                ("o", org), ("a", system));
            await Sql.ExecAsync(c, """
                INSERT INTO app.role_permission (org_id, id, role_id, permission_id, granted_by, created_by, updated_by)
                SELECT @o, uuidv7(), @r, p.id, @a, @a, @a FROM platform.permission p WHERE p.area = 'assets' AND p.action = 'view'
                """, ("o", org), ("r", id), ("a", system));
            return id;
        }, commit: true);

        // simulate an organization provisioned before Run 3 (superuser, triggers off, test setup only)
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
            await Sql.ExecAsync(super, "DELETE FROM app.role_permission rp USING platform.permission p WHERE rp.org_id = @o AND p.id = rp.permission_id AND p.area IN ('requests','work_orders','checklists','comments')", ("o", org));
            await Sql.ExecAsync(super, "DELETE FROM app.work_order_type_setting WHERE org_id = @o", ("o", org));
            await Sql.ExecAsync(super, "DELETE FROM app.work_order_priority_setting WHERE org_id = @o", ("o", org));
            await Sql.ExecAsync(super, "DELETE FROM app.work_order_status_setting WHERE org_id = @o", ("o", org));
            await Sql.ExecAsync(super, "DELETE FROM app.config_list_value v USING app.config_list l WHERE v.org_id = @o AND l.id = v.list_id AND l.owning_area = 'work_orders'", ("o", org));
            await Sql.ExecAsync(super, "DELETE FROM app.config_list WHERE org_id = @o AND owning_area = 'work_orders'", ("o", org));
            await Sql.ExecAsync(super, "DELETE FROM app.numbering_sequence WHERE org_id = @o AND applies_to = 'work_order'", ("o", org));
            await tx.CommitAsync();
        }

        Assert.Empty(await fx.AsAppAsync(org, c => Sql.RowsAsync(c, AreasByRole)));
        var bGrants = await fx.CountAsync(b.Org.OrgId, GrantCount);
        var bAudit = await fx.CountAsync(b.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'role.updated'");
        var auditBefore = await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'role.updated'");

        var added = await fx.RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync());

        Assert.True(added > 0, "the upgrade added grants");
        Assert.Equal(Sorted(ExpectedAreas), Sorted(await fx.AsAppAsync(org, c => Sql.RowsAsync(c, AreasByRole))));
        Assert.Equal(auditBefore + 8, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'role.updated'")); // one per baseline role changed
        Assert.Equal([system.ToString()], await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT DISTINCT rp.granted_by::text FROM app.role_permission rp JOIN platform.permission p ON p.id = rp.permission_id WHERE p.area IN ('requests','work_orders','checklists','comments')
            """)));
        Assert.Equal(["assets.view"], await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT p.area || '.' || p.action FROM app.role_permission rp JOIN platform.permission p ON p.id = rp.permission_id WHERE rp.role_id = @r
            """, ("r", custom))));

        // seeds (contract 2): the five lists with their values, the numbering sequence, the settings rows
        await AssertSeedsAsync(org);

        // organization B untouched
        Assert.Equal(bGrants, await fx.CountAsync(b.Org.OrgId, GrantCount));
        Assert.Equal(bAudit, await fx.CountAsync(b.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'role.updated'"));

        // second run (and the provisioning entry point): nothing added, nothing duplicated, no audit
        var grantsAfter = await fx.CountAsync(org, GrantCount);
        Assert.Equal(0, await fx.RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync()));
        await fx.RunAsync(org, async sp => { await sp.GetRequiredService<ITenantProvisioning>().EnsureTenantBaselineAsync("ignored"); return true; });
        Assert.Equal(grantsAfter, await fx.CountAsync(org, GrantCount));
        Assert.Equal(auditBefore + 8, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'role.updated'"));
        await AssertSeedsAsync(org);
    }

    private async Task AssertSeedsAsync(Guid org)
    {
        var lists = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT l.name_normalized || '=' || l.kind || ':' || string_agg(v.code, ',' ORDER BY v.code)
            FROM app.config_list l JOIN app.config_list_value v ON v.list_id = l.id
            WHERE l.owning_area = 'work_orders' GROUP BY l.name_normalized, l.kind ORDER BY l.name_normalized
            """));
        Assert.Contains("work order type=type:corrective,inspection,project,routine_pm,safety_critical", lists);
        Assert.Contains("work order priority=priority:emergency,low,routine,urgent", lists);
        Assert.Contains(lists, l => l.StartsWith("hold reason=reason:", StringComparison.Ordinal) && l.Contains("parts", StringComparison.Ordinal) && l.Contains("other", StringComparison.Ordinal));
        Assert.Contains(lists, l => l.StartsWith("cancel reason=reason:", StringComparison.Ordinal) && l.Contains("duplicate", StringComparison.Ordinal) && l.Contains("other", StringComparison.Ordinal));
        Assert.Contains(lists, l => l.StartsWith("decline reason=reason:", StringComparison.Ordinal) && l.Contains("other", StringComparison.Ordinal));
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM app.numbering_sequence WHERE applies_to = 'work_order' AND prefix = 'WO-' AND digits = 6"));
        Assert.Equal(5L, await fx.CountAsync(org, "SELECT count(*) FROM app.work_order_type_setting"));
        Assert.Equal(4L, await fx.CountAsync(org, "SELECT count(*) FROM app.work_order_priority_setting"));
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM app.work_order_priority_setting WHERE emergency"));
        Assert.Equal(2L, await fx.CountAsync(org, "SELECT count(*) FROM app.work_order_type_setting WHERE verification_required"));
        Assert.Equal(0L, await fx.CountAsync(org, "SELECT count(*) FROM app.work_order_type_setting WHERE approval_required"));
    }
}
