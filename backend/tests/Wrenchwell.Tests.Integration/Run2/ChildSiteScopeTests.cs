using System.Net;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round B, L-R3 (decision D13): retire (modes "retire" and "detach"), transfer request and transfer completion with
/// "children follow" check EVERY child asset before anything changes: Assets.Edit at the child's own site plus the child's
/// edit restriction. One refused child refuses the whole action with 403 "Child assets at a site you cannot change." and
/// nothing is written (status, location, parent pointer, row version, audit). Fixture: one organization per test key with
/// site S1 (the seeded site) and S2 (Structure.Site2); a parent P at S1 and a child C at a location in S2 (a parent in
/// another location is allowed with the acknowledged warning). Site-limited callers are created with site ids [S1].
/// </summary>
public sealed class ChildSiteScopeTests(TestDatabase fx)
{
    private const string Refused = "Child assets at a site you cannot change.";

    private const string SnapshotSql =
        "SELECT status || '|' || location_id::text || '|' || coalesce(parent_asset_id::text, '-') || '|' || row_version::text FROM app.asset WHERE id = @id";

    private static string Suffix() => " " + Guid.NewGuid().ToString("N")[..4];

    private static string Tag(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..14].ToUpperInvariant();

    private Task<string> SnapshotAsync(Guid org, Guid id) => fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, SnapshotSql, ("id", id)));

    private Task<long> AssetAuditAsync(Guid org, params Guid[] ids) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = ANY(@ids) AND action LIKE 'asset.%'", ("ids", ids));

    private Task<long> RetiredAuditAsync(Guid org, Guid id) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.retired' AND entity_id = @id", ("id", id));

    /// <summary>Parent at S1 (Room 1), child at S2 (Garage), created by the all-sites administrator.</summary>
    private async Task<(ApprovalOrg O, R4Assets.Structure S, ApiClient Admin, Guid Parent, Guid Child)> TreeAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key);
        var s = await fx.StructureAsync(o, Suffix()); // several tests share an organization key: site codes stay unique
        var admin = await fx.AdminAsync(o);
        var parent = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Booster set", Tag("P")));
        var child = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, s.Site2Room, "Booster motor", Tag("C"), parent: parent,
            ack: [AssetWarningCodes.ParentInOtherLocation]));
        return (o, s, admin, parent, child);
    }

    private async Task<ApiClient> SiteLimitedAsync(ApprovalOrg o, string role, string who, params Guid[] sites)
    {
        var email = $"{who}.{Guid.NewGuid():N}"[..24] + $"@{o.Org.Code}.test";
        await fx.CreateUserAsync(o.Org.OrgId, $"{who} limited", email, role, sites);
        return await fx.SessionAsync(o.Org.Code, email);
    }

    private static object Retire(Guid reason, string children, int rowVersion) => new { reasonValueId = reason, children, rowVersion };

    [Theory] // L-R3 AC1: a planner with Assets.Edit at S1 only retires P (child C at S2) in mode retire / detach: 403 with the stated text; P and C unchanged; no asset audit written
    [InlineData("retire")]
    [InlineData("detach")]
    public async Task LR3_AC1_GivenS1OnlyPlannerAndChildAtS2_WhenRetiringParent_Then403AndNothingChanges(string mode)
    {
        var (o, _, admin, parent, child) = await TreeAsync("r2b-r3-ac1");
        var planner = await SiteLimitedAsync(o, BaselineRoles.Planner, "plan", o.Org.SiteId);
        var reason = await fx.ListValueAsync(o.Org.OrgId, "Retirement reason", "end_of_life");
        var beforeP = await SnapshotAsync(o.Org.OrgId, parent);
        var beforeC = await SnapshotAsync(o.Org.OrgId, child);
        var auditBefore = await AssetAuditAsync(o.Org.OrgId, parent, child);

        var res = await planner.PostAsync($"/api/v1/assets/{parent}/retire", Retire(reason, mode, await R4Assets.RowVersionAsync(admin, parent)));

        var problem = await R4Assets.ProblemAsync(res, HttpStatusCode.Forbidden);
        Assert.Equal(Refused, (string?)problem["detail"]);
        Assert.Equal(beforeP, await SnapshotAsync(o.Org.OrgId, parent));
        Assert.Equal(beforeC, await SnapshotAsync(o.Org.OrgId, child)); // in detach mode C still has P as its parent
        Assert.Equal(0L, await RetiredAuditAsync(o.Org.OrgId, parent));
        Assert.Equal(auditBefore, await AssetAuditAsync(o.Org.OrgId, parent, child));
    }

    [Fact] // L-R3 AC1 (disclosure, Priya Nair lens): the refusal names neither the child nor its site
    public async Task LR3_AC1_GivenRefusedChild_WhenRetiring_ThenRefusalDoesNotNameChildOrSite()
    {
        var (o, s, admin, parent, child) = await TreeAsync("r2b-r3-ac1");
        var planner = await SiteLimitedAsync(o, BaselineRoles.Planner, "plan", o.Org.SiteId);
        var reason = await fx.ListValueAsync(o.Org.OrgId, "Retirement reason", "end_of_life");
        var childView = await R4Assets.DetailAsync(admin, child);
        var res = await planner.PostAsync($"/api/v1/assets/{parent}/retire", Retire(reason, "retire", await R4Assets.RowVersionAsync(admin, parent)));
        var body = await res.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.DoesNotContain((string)childView["shortCode"]!, body, StringComparison.Ordinal);
        Assert.DoesNotContain("Booster motor", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Second Depot", body, StringComparison.Ordinal);
        Assert.DoesNotContain(s.Site2.ToString(), body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // L-R3 AC2: an all-sites administrator who does not hold the role named by C's edit restriction retires P in mode detach: 403, nothing changes (today it passes)
    public async Task LR3_AC2_GivenEditRestrictionOnChildNotHeld_WhenRetiringParentInDetachMode_Then403AndNothingChanges()
    {
        var (o, _, admin, parent, child) = await TreeAsync("r2b-r3-ac2");
        var supervisorRole = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Supervisor);
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/asset-restrictions",
            new { appliesTo = "asset", targetId = child, roleIds = new[] { supervisorRole }, reason = "Only supervisors change this motor" }));
        var reason = await fx.ListValueAsync(o.Org.OrgId, "Retirement reason", "end_of_life");
        var beforeP = await SnapshotAsync(o.Org.OrgId, parent);
        var beforeC = await SnapshotAsync(o.Org.OrgId, child);
        var auditBefore = await AssetAuditAsync(o.Org.OrgId, parent, child);

        var res = await admin.PostAsync($"/api/v1/assets/{parent}/retire", Retire(reason, "detach", await R4Assets.RowVersionAsync(admin, parent)));

        await R4Assets.ProblemAsync(res, HttpStatusCode.Forbidden);
        Assert.Equal(beforeP, await SnapshotAsync(o.Org.OrgId, parent));
        Assert.Equal(beforeC, await SnapshotAsync(o.Org.OrgId, child));
        Assert.Equal(auditBefore, await AssetAuditAsync(o.Org.OrgId, parent, child));
    }

    [Fact] // L-R3 AC3: the S1-only planner requests a children-follow transfer of P to another S1 location: 403 at request time, no transfer row
    public async Task LR3_AC3_GivenS1OnlyPlanner_WhenRequestingChildrenFollowTransfer_Then403AndNoTransferRow()
    {
        var (o, s, _, parent, child) = await TreeAsync("r2b-r3-ac3");
        var planner = await SiteLimitedAsync(o, BaselineRoles.Planner, "plan", o.Org.SiteId);
        var reason = await fx.ListValueAsync(o.Org.OrgId, "Transfer reason", "relocation");
        var beforeC = await SnapshotAsync(o.Org.OrgId, child);

        var res = await planner.PostAsync("/api/v1/transfers", new { assetId = parent, toLocationId = s.Room2, reasonValueId = reason, childrenFollow = true });

        var problem = await R4Assets.ProblemAsync(res, HttpStatusCode.Forbidden);
        Assert.Equal(Refused, (string?)problem["detail"]);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_transfer WHERE asset_id = ANY(@ids)", ("ids", new[] { parent, child })));
        Assert.Equal(beforeC, await SnapshotAsync(o.Org.OrgId, child));
    }

    [Fact] // L-R3 AC3: an approved children-follow transfer (requested by Ada, approved by Bea) completed by an S1-only supervisor (Transfers.Approve at S1): 403, no completed row for C, C not moved
    public async Task LR3_AC3_GivenApprovedChildrenFollowTransfer_WhenS1OnlySupervisorCompletes_Then403AndChildNotMoved()
    {
        var (o, s, admin, parent, child) = await TreeAsync("r2b-r3-ac3c");
        var admin2 = await fx.Admin2Async(o);
        var reason = await fx.ListValueAsync(o.Org.OrgId, "Transfer reason", "relocation");
        var created = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/transfers", new { assetId = parent, toLocationId = s.Room2, reasonValueId = reason, childrenFollow = true }));
        var tid = (string)created["id"]!;
        var mine = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/transfers/{tid}"));
        var approved = await R2.OkJsonAsync(await admin2.PostAsync($"/api/v1/transfers/{tid}/approve", new { rowVersion = (int)mine["rowVersion"]! }));
        Assert.Equal("approved", (string?)approved["status"]); // control: set up as the administrators

        var supervisor = await SiteLimitedAsync(o, BaselineRoles.Supervisor, "sup", o.Org.SiteId);
        var beforeP = await SnapshotAsync(o.Org.OrgId, parent);
        var beforeC = await SnapshotAsync(o.Org.OrgId, child);

        var res = await supervisor.PostAsync($"/api/v1/transfers/{tid}/complete", new { rowVersion = (int)approved["rowVersion"]! });

        await R4Assets.ProblemAsync(res, HttpStatusCode.Forbidden);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_transfer WHERE asset_id = @c AND status = 'completed'", ("c", child)));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_transfer WHERE asset_id = @p AND status = 'completed'", ("p", parent)));
        Assert.Equal(beforeP, await SnapshotAsync(o.Org.OrgId, parent));
        Assert.Equal(beforeC, await SnapshotAsync(o.Org.OrgId, child)); // C location unchanged
        Assert.Equal("approved", (string?)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/transfers/{tid}")))["status"]);
    }

    [Fact] // L-R3 AC4 positive control: an all-sites administrator retires P (mode retire) with children at S1 and S2: 200 and all three retired
    public async Task LR3_AC4_GivenAllSitesAdministrator_WhenRetiringParentWithChildrenAtTwoSites_Then200AndAllRetired()
    {
        var (o, s, admin, parent, child) = await TreeAsync("r2b-r3-ac4");
        var child1 = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, s.Room1, "Booster valve", Tag("V"), parent: parent));
        var reason = await fx.ListValueAsync(o.Org.OrgId, "Retirement reason", "end_of_life");

        var retired = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{parent}/retire", Retire(reason, "retire", await R4Assets.RowVersionAsync(admin, parent))));

        Assert.Equal("retired", (string)retired["status"]!);
        Assert.Equal("retired", (string)(await R4Assets.DetailAsync(admin, child))["status"]!);
        Assert.Equal("retired", (string)(await R4Assets.DetailAsync(admin, child1))["status"]!);
        Assert.Equal(1L, await RetiredAuditAsync(o.Org.OrgId, parent));
    }

    [Fact] // L-R3 AC4 no partial effect: a planner with Edit at S1 and S2 but not S3 retires P with children at S1, S2, S3: 403 and none of the three changed
    public async Task LR3_AC4_GivenPlannerWithoutThirdChildSite_WhenRetiringParent_Then403AndNoChildChanged()
    {
        var o = await R2.OrgAsync(fx, "r2b-r3-ac4b");
        var s = await fx.StructureAsync(o, Suffix());
        var admin = await fx.AdminAsync(o);
        var site3 = await fx.CreateSiteAsync(o.Org.OrgId, "Third Depot " + Guid.NewGuid().ToString("N")[..4], "D3" + Guid.NewGuid().ToString("N")[..4]);
        var site3Room = await fx.LocationAsync(o.Org.OrgId, site3, "Yard");
        var parent = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Chiller", Tag("P")));
        var ack = new[] { AssetWarningCodes.ParentInOtherLocation };
        var kids = new[]
        {
            await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, s.Room1, "Chiller part S1", Tag("K1"), parent: parent)),
            await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, s.Site2Room, "Chiller part S2", Tag("K2"), parent: parent, ack: ack)),
            await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, site3Room, "Chiller part S3", Tag("K3"), parent: parent, ack: ack)),
        };
        var planner = await SiteLimitedAsync(o, BaselineRoles.Planner, "plan2", o.Org.SiteId, s.Site2);
        var reason = await fx.ListValueAsync(o.Org.OrgId, "Retirement reason", "end_of_life");
        var before = new List<string> { await SnapshotAsync(o.Org.OrgId, parent) };
        foreach (var k in kids) before.Add(await SnapshotAsync(o.Org.OrgId, k));
        var auditBefore = await AssetAuditAsync(o.Org.OrgId, [parent, .. kids]);

        var res = await planner.PostAsync($"/api/v1/assets/{parent}/retire", Retire(reason, "retire", await R4Assets.RowVersionAsync(admin, parent)));

        var problem = await R4Assets.ProblemAsync(res, HttpStatusCode.Forbidden);
        Assert.Equal(Refused, (string?)problem["detail"]);
        var after = new List<string> { await SnapshotAsync(o.Org.OrgId, parent) };
        foreach (var k in kids) after.Add(await SnapshotAsync(o.Org.OrgId, k));
        Assert.Equal(before, after); // none of the three children (nor the parent) changed
        Assert.Equal(auditBefore, await AssetAuditAsync(o.Org.OrgId, [parent, .. kids]));
    }
}
