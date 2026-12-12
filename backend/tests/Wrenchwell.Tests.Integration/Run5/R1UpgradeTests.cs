using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R1a, O6 / CO-1-AC2, CO-1-AC4, CO-1-AC5: existing organizations gain the inventory and purchasing baseline grants, the seven numbering
/// rows and the baseline units through the provisioning upgrade path (ITenantProvisioning.EnsureBaselineUpgradesAsync, what
/// TenantBaselineUpgrades runs at Worker start). Technique copied from Run 4 PermissionBackfillTests and Run 3 WorkOrderUpgradeTests: an
/// organization provisioned before Run 5 is simulated by removing those rows as the superuser with triggers off (test setup only; the product
/// never deletes them). Expected baselines are build contract section 2 (binding); numbering is contract section 7. Red until the round exists.
/// </summary>
public sealed class R1UpgradeTests(TestDatabase fx)
{
    private const string TwoAreas = "'inventory','purchasing'";

    private const string GrantsByRole = $"""
        SELECT r.name || ':' || p.area || '.' || p.action
        FROM app.role r JOIN app.role_permission rp ON rp.role_id = r.id AND rp.effective_to IS NULL JOIN platform.permission p ON p.id = rp.permission_id
        WHERE r.baseline AND p.area IN ({TwoAreas})
        ORDER BY 1
        """;

    private static readonly string[] InventoryAll = ["view", "create", "edit", "receive", "issue", "adjust", "transfer", "count", "override", "import", "export", "administer"];
    private static readonly string[] PurchasingAll = ["view", "create", "edit", "approve", "order", "receive", "import", "export", "administer"];

    /// <summary>Contract section 2: the live grants of every baseline role in the two areas (roles holding nothing are absent).</summary>
    private static readonly string[] ExpectedGrants = BuildExpected();

    private static string[] BuildExpected()
    {
        var map = new Dictionary<string, string[]>
        {
            [BaselineRoles.Administrator] = [.. InventoryAll.Select(v => "inventory." + v), .. PurchasingAll.Select(v => "purchasing." + v)],
            [BaselineRoles.Storeroom] =
            [
                .. InventoryAll.Where(v => v is not ("administer" or "override")).Select(v => "inventory." + v),
                "purchasing.view", "purchasing.create", "purchasing.edit", "purchasing.order", "purchasing.receive",
            ],
            [BaselineRoles.Planner] = ["inventory.view"],
            [BaselineRoles.Supervisor] = ["inventory.view", "inventory.count", "inventory.override", "inventory.edit", "purchasing.view", "purchasing.approve"],
            [BaselineRoles.Technician] = ["inventory.view"],
            [BaselineRoles.Auditor] = ["inventory.view", "inventory.export", "purchasing.view", "purchasing.export"],
        };
        return [.. map.SelectMany(kv => kv.Value.Select(v => $"{kv.Key}:{v}")).Order(StringComparer.Ordinal)];
    }

    /// <summary>Contract section 7: kind -> prefix, 6 digits, never yearly.</summary>
    private static readonly string[] ExpectedNumbering =
    [
        "bin_code|B-|6|never", "count_sheet|CNT-|6|never", "part_code|P-|6|never", "purchase_order|PO-|6|never", "receipt|RCV-|6|never",
        "requisition|REQ-|6|never", "transfer|TRF-|6|never",
    ];

    private const string NumberingRows = """
        SELECT applies_to || '|' || prefix || '|' || digits || '|' || restart_rule FROM app.numbering_sequence
        WHERE applies_to IN ('part_code','bin_code','transfer','count_sheet','requisition','purchase_order','receipt') ORDER BY 1
        """;

    private static List<string> Sorted(IEnumerable<string> rows) => [.. rows.Order(StringComparer.Ordinal)];

    private Task<List<string>> GrantsAsync(Guid org) => fx.AsAppAsync(org, c => Sql.RowsAsync(c, GrantsByRole));

    [Fact] // CO-1-AC2 / CO-1-AC4 / CO-1-AC5 control: a new organization holds the contract 2 baselines, the 7 numbering rows, the 12 seeded units; the Storeroom description no longer says "later"; the upgrade adds nothing
    public async Task CO1_AC2_GivenNewOrganization_WhenProvisioned_ThenBaselinesNumberingUnitsAndUpgradeAddsNothing()
    {
        var o = await R2.OrgAsync(fx, "r5-upg-new");
        var org = o.Org.OrgId;

        Assert.Equal(ExpectedGrants, Sorted(await GrantsAsync(org)));
        Assert.Equal(ExpectedNumbering, await fx.AsAppAsync(org, c => Sql.RowsAsync(c, NumberingRows)));
        Assert.Equal(12L, await fx.CountAsync(org, "SELECT count(*) FROM app.unit_of_measure WHERE seeded"));
        Assert.Equal(0L, await fx.CountAsync(org, "SELECT count(*) FROM app.unit_of_measure WHERE seeded AND (scale < 0 OR scale > 4)"));
        Assert.Equal(0L, await fx.CountAsync(org, "SELECT count(*) FROM app.role WHERE baseline AND name = @n AND description ILIKE '%later%'", ("n", BaselineRoles.Storeroom)));
        Assert.Equal(0, await fx.RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync()));
    }

    [Fact] // O6 / CO-1-AC2 / CO-1-AC4: an organization provisioned before Run 5 gains exactly the contract 2 grants (granted by the system actor), the 7 numbering rows and the 12 units; a custom role and organization B are untouched; a second run changes nothing
    public async Task O6_GivenOrganizationWithoutRun5Rows_WhenUpgradeRuns_ThenGrantsNumberingUnitsAdded_CustomAndOtherOrgUntouched_Idempotent()
    {
        var o = await R2.OrgAsync(fx, "r5-upg-old");
        var b = await R2.OrgAsync(fx, "r5-upg-other");
        var org = o.Org.OrgId;
        var system = SystemActor.Id;

        var custom = await fx.AsAppAsync(org, async c =>
        {
            var id = await Sql.ScalarAsync<Guid>(c, "INSERT INTO app.role (org_id, id, name, baseline, created_by, updated_by) VALUES (@o, uuidv7(), 'Parts runner (custom)', false, @a, @a) RETURNING id",
                ("o", org), ("a", system));
            await Sql.ExecAsync(c, """
                INSERT INTO app.role_permission (org_id, id, role_id, permission_id, granted_by, created_by, updated_by)
                SELECT @o, uuidv7(), @r, p.id, @a, @a, @a FROM platform.permission p WHERE p.area = 'assets' AND p.action = 'view'
                """, ("o", org), ("r", id), ("a", system));
            return id;
        }, commit: true);

        // simulate an organization provisioned before Run 5 (superuser, triggers off, test setup only)
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
            await Sql.ExecAsync(super, $"DELETE FROM app.role_permission rp USING platform.permission p WHERE rp.org_id = @o AND p.id = rp.permission_id AND p.area IN ({TwoAreas})", ("o", org));
            await Sql.ExecAsync(super, "DELETE FROM app.numbering_sequence WHERE org_id = @o AND applies_to IN ('part_code','bin_code','transfer','count_sheet','requisition','purchase_order','receipt')", ("o", org));
            await Sql.ExecAsync(super, "DELETE FROM app.unit_of_measure WHERE org_id = @o", ("o", org));
            await tx.CommitAsync();
        }

        Assert.Empty(await GrantsAsync(org));
        Assert.Empty(await fx.AsAppAsync(org, c => Sql.RowsAsync(c, NumberingRows)));
        var bGrants = Sorted(await GrantsAsync(b.Org.OrgId));

        var added = await fx.RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync());

        Assert.Equal(ExpectedGrants.Length, added);
        Assert.Equal(ExpectedGrants, Sorted(await GrantsAsync(org)));
        Assert.Equal([system.ToString()], await fx.AsAppAsync(org, c => Sql.RowsAsync(c, $"""
            SELECT DISTINCT rp.granted_by::text FROM app.role_permission rp JOIN platform.permission p ON p.id = rp.permission_id WHERE p.area IN ({TwoAreas})
            """)));
        Assert.Equal(ExpectedNumbering, await fx.AsAppAsync(org, c => Sql.RowsAsync(c, NumberingRows)));
        Assert.Equal(12L, await fx.CountAsync(org, "SELECT count(*) FROM app.unit_of_measure WHERE seeded"));

        Assert.Equal(["assets.view"], await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT p.area || '.' || p.action FROM app.role_permission rp JOIN platform.permission p ON p.id = rp.permission_id WHERE rp.role_id = @r
            """, ("r", custom))));
        Assert.Equal(bGrants, Sorted(await GrantsAsync(b.Org.OrgId)));

        // second run and the provisioning entry point: nothing added, nothing duplicated
        Assert.Equal(0, await fx.RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync()));
        await fx.RunAsync(org, async sp => { await sp.GetRequiredService<ITenantProvisioning>().EnsureTenantBaselineAsync("ignored"); return true; });
        Assert.Equal(ExpectedGrants, Sorted(await GrantsAsync(org)));
        Assert.Equal(ExpectedNumbering, await fx.AsAppAsync(org, c => Sql.RowsAsync(c, NumberingRows)));
        Assert.Equal(12L, await fx.CountAsync(org, "SELECT count(*) FROM app.unit_of_measure WHERE seeded"));
    }

    [Fact] // CO-1-AC4: the first part and bin codes of a new organization are P-000001 and B-000001 (6 digits, contract 7)
    public async Task CO1_AC4_GivenNewOrganization_WhenFirstPartAndBinCreated_ThenCodesStartAtOne()
    {
        var x = await Inv.CtxAsync(fx, "upg-codes");
        var part = await Inv.PartAsync(x);
        var (_, main) = await Inv.StoreroomAsync(fx, x, x.SiteA);

        Assert.Equal("P-000001", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT short_code FROM app.part WHERE id = @p", ("p", part))));
        Assert.Equal("B-000001", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT short_code FROM app.stock_location WHERE id = @b", ("b", main))));
    }
}
