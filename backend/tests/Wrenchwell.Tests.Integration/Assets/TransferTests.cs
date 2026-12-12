using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Assets;

/// <summary>Transfers with approval, reason and history (AST-17, AST-02 S5). Round R4Assets.</summary>
public sealed class TransferTests(TestDatabase fx)
{
    [Fact] // AST-17 S1, S2, S3, S5 + AST-02 S5: a request does not move; the requester cannot approve; completion moves with children; completed is frozen
    public async Task AST17_GivenRequest_WhenApprovedByAnotherAndCompleted_ThenMovesWithChildrenAndFreezes()
    {
        var o = await R2.OrgAsync(fx, "ast-transfer");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var admin2 = await fx.Admin2Async(o);
        var system = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Cooling system", "SYS-1"));
        var kids = new List<Guid>();
        for (var i = 1; i <= 3; i++) kids.Add(await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, s.Room1, $"Component {i}", $"SYS-1-C{i}", parent: system)));
        var oosReason = await fx.ListValueAsync(o.Org.OrgId, "Out-of-service reason", "breakdown");
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{system}/status", new { status = "out_of_service", reasonValueId = oosReason, rowVersion = await R4Assets.RowVersionAsync(admin, system) }));

        var reason = await fx.ListValueAsync(o.Org.OrgId, "Transfer reason", "relocation");
        var noReason = await admin.PostAsync("/api/v1/transfers", new { assetId = system, toLocationId = s.Room2, childrenFollow = true });
        Assert.NotNull((await R4Assets.ProblemAsync(noReason, (HttpStatusCode)422))["errors"]!["reasonValueId"]);

        var created = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/transfers", new { assetId = system, toLocationId = s.Room2, reasonValueId = reason, childrenFollow = true }));
        var tid = Guid.Parse((string)created["id"]!);
        Assert.StartsWith("TR-", (string)created["reference"]!);
        Assert.Equal(s.Room1.ToString(), (string)(await R4Assets.DetailAsync(admin, system))["locationId"]!); // S1: unchanged

        // a second open transfer for the same asset is a conflict
        await R4Assets.ProblemAsync(await admin.PostAsync("/api/v1/transfers", new { assetId = system, toLocationId = s.Site2Room, reasonValueId = reason, childrenFollow = false }), HttpStatusCode.Conflict);

        // the approver was notified; S2: the requester cannot approve (403) and the detail says why
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = 'transfer_requested' AND n.recipient_user_id = @u", ("u", o.Admin2Id)));
        var mine = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/transfers/{tid}"));
        Assert.False((bool)mine["canApprove"]!);
        Assert.Contains("different person", (string)mine["approveUnavailableReason"]!);
        var self = await admin.PostAsync($"/api/v1/transfers/{tid}/approve", new { rowVersion = (int)mine["rowVersion"]! });
        await R4Assets.ProblemAsync(self, HttpStatusCode.Forbidden);
        var awaiting = await R2.OkJsonAsync(await admin2.GetAsync("/api/v1/transfers?awaitingMe=true"));
        Assert.Equal(1, (int)awaiting["awaitingMeCount"]!);

        var approved = await R2.OkJsonAsync(await admin2.PostAsync($"/api/v1/transfers/{tid}/approve", new { rowVersion = (int)mine["rowVersion"]! }));
        Assert.Equal("approved", (string)approved["status"]!);
        Assert.Equal(R2.Admin2Name, (string)approved["approverName"]!);
        Assert.Equal(s.Room1.ToString(), (string)(await R4Assets.DetailAsync(admin, system))["locationId"]!); // still not moved before completion
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = 'transfer_decided' AND n.recipient_user_id = @u", ("u", o.Org.AdminId)));

        var completed = await R2.OkJsonAsync(await admin2.PostAsync($"/api/v1/transfers/{tid}/complete", new { rowVersion = (int)approved["rowVersion"]! }));
        Assert.Equal("completed", (string)completed["status"]!);
        Assert.Equal(3, completed["children"]!.AsArray().Count);
        Assert.Equal(s.Room2.ToString(), (string)(await R4Assets.DetailAsync(admin, system))["locationId"]!);
        foreach (var k in kids) Assert.Equal(s.Room2.ToString(), (string)(await R4Assets.DetailAsync(admin, k))["locationId"]!);
        // AST-02 S5: one audit event on the system names the children that followed
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.moved' AND entity_id = @id AND jsonb_array_length(new_value->'children_moved') = 3", ("id", system)));
        // history keeps the location at the time: the out-of-service event still names room 1
        var hist = (await R4Assets.DetailAsync(admin, system))["statusHistory"]!.AsArray();
        Assert.EndsWith("Room 1", (string)hist[0]!["locationPathAtTime"]!);
        Assert.Equal(4L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_transfer WHERE status = 'completed' AND to_location_id = @r", ("r", s.Room2)));

        // S5: a completed transfer cannot change (API 409; database freeze WW001)
        await R4Assets.ProblemAsync(await admin2.PostAsync($"/api/v1/transfers/{tid}/cancel", new { rowVersion = (int)completed["rowVersion"]! }), HttpStatusCode.Conflict);
        var pg = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "UPDATE app.asset_transfer SET reason_text = 'edited', row_version = row_version + 1 WHERE id = @id", ("id", tid)));
        Assert.Equal("WW001", pg.SqlState);
        Assert.Equal(3L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE entity_type = 'asset_transfer' AND entity_id = @id", ("id", tid)));
    }

    [Fact] // AST-17 S4: a cross-site request needs transfers.create on both sites; refused with the reason stated; reject needs a reason
    public async Task AST17_S4_GivenRequesterWithOneSite_WhenCrossSiteRequested_ThenRefusedWithReason()
    {
        var o = await R2.OrgAsync(fx, "ast-transfer-x");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var id = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Spare pump", "SPR-1"));
        var email = "planner@qa-ast-transfer-x.test";
        await fx.CreateUserAsync(o.Org.OrgId, "Pat Planner", email, BaselineRoles.Planner, [o.Org.SiteId]);
        var planner = await fx.SessionAsync(o.Org.Code, email);
        var reason = await fx.ListValueAsync(o.Org.OrgId, "Transfer reason", "loan");
        var res = await planner.PostAsync("/api/v1/transfers", new { assetId = id, toLocationId = s.Site2Room, reasonValueId = reason, childrenFollow = false });
        // the destination is outside the planner's sites: the location is not offered to them (field error), nothing is created
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or (HttpStatusCode)422, $"got {(int)res.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_transfer WHERE asset_id = @id", ("id", id)));

        // a user who can view site 2 but may only request at site 1 gets the stated both-sites reason
        var supEmail = "viewer@qa-ast-transfer-x.test";
        var plannerRole = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Planner);
        var auditorRole = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Auditor);
        var userId = await fx.CreateUserWithRoleAsync(o.Org.OrgId, "Vic Viewer", supEmail, plannerRole, [o.Org.SiteId]);
        await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            await sp.GetRequiredService<Wrenchwell.Modules.Identity.UserService>().AssignAsync(userId,
                new Wrenchwell.Modules.Identity.Contracts.AssignRoleRequest(auditorRole, true, null, "Read other sites"), default);
            return true;
        });
        var viewer = await fx.SessionAsync(o.Org.Code, supEmail);
        var cross = await viewer.PostAsync("/api/v1/transfers", new { assetId = id, toLocationId = s.Site2Room, reasonValueId = reason, childrenFollow = false });
        Assert.Contains("both sites", (string)(await R4Assets.ProblemAsync(cross, HttpStatusCode.Forbidden))["detail"]!);

        // reject needs a reason; a decided transfer is not decided twice
        var created = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/transfers", new { assetId = id, toLocationId = s.Site2Room, reasonValueId = reason, childrenFollow = false }));
        var tid = (string)created["id"]!;
        var admin2 = await fx.Admin2Async(o);
        await R4Assets.ProblemAsync(await admin2.PostAsync($"/api/v1/transfers/{tid}/reject", new { reason = " ", rowVersion = 1 }), (HttpStatusCode)422);
        var rejected = await R2.OkJsonAsync(await admin2.PostAsync($"/api/v1/transfers/{tid}/reject", new { reason = "Not needed", rowVersion = 1 }));
        Assert.Equal("rejected", (string)rejected["status"]!);
        await R4Assets.ProblemAsync(await admin2.PostAsync($"/api/v1/transfers/{tid}/approve", new { rowVersion = (int)rejected["rowVersion"]! }), HttpStatusCode.Conflict);
        Assert.Equal(s.Room1.ToString(), (string)(await R4Assets.DetailAsync(admin, id))["locationId"]!);
    }
}
