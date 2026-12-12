using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Tests.Integration.Infrastructure;

/// <summary>Round R5b helpers: label formats, prints, operator users and badges. Synthetic data only.</summary>
public static class R5Labels
{
    public static async Task<Guid> FormatIdAsync(ApiClient client, string kind, string codeKind)
    {
        var formats = await R2.OkArrayAsync(await client.GetAsync("/api/v1/labels/formats"));
        return Guid.Parse((string)formats.First(f => (string)f!["kind"]! == kind && (string)f!["codeKind"]! == codeKind)!["id"]!);
    }

    public static Task<HttpResponseMessage> PrintAsync(ApiClient client, IEnumerable<Guid> assets, Guid format, string? reason = null, string? output = null, int copies = 1) =>
        client.PostAsync("/api/v1/labels/print", new { selection = new { assetIds = assets.ToArray() }, formatId = format, copies, reprintReason = reason, output, deviceId = "qa-device" });

    /// <summary>An active operator and driver user holding only the Operator and Driver role (no password: badge only).</summary>
    public static Task<Guid> OperatorAsync(this TestDatabase fx, Guid orgId, string name, string email) =>
        fx.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var role = await sp.GetRequiredService<ITenantProvisioning>().RoleIdAsync(BaselineRoles.OperatorDriver);
            var invited = await sp.GetRequiredService<UserService>().InviteAsync(new InviteUserRequest(name, email, null, role, true, null, "Test fixture", null, IsOperatorDriver: true));
            var user = await db.Set<AppUser>().SingleAsync(x => x.Id == invited.UserId);
            user.Status = "active";
            (await db.Set<Invitation>().SingleAsync(x => x.Id == invited.InvitationId)).Status = "accepted";
            await db.SaveChangesAsync();
            return user.Id;
        });

    /// <summary>Gives a user a password credential (so a password sign-in can be attempted).</summary>
    public static Task<bool> PasswordAsync(this TestDatabase fx, Guid orgId, Guid userId) =>
        fx.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var user = await db.Set<AppUser>().SingleAsync(x => x.Id == userId);
            db.Add(new Credential
            {
                OrgId = orgId, Id = Wrenchwell.SharedKernel.Ids.New(), UserId = userId, PasswordSetAt = DateTimeOffset.UtcNow,
                PasswordVerifier = new Microsoft.AspNetCore.Identity.PasswordHasher<object>().HashPassword(user, fx.Password),
            });
            await db.SaveChangesAsync();
            return true;
        });

    public static async Task<string> IssueBadgeAsync(ApiClient admin, Guid userId, string pin = "2580")
    {
        var issued = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/users/{userId}/badge", new { pin, reason = "Issued for test" }));
        return (string)issued["code"]!;
    }

    public static async Task<(ApiClient Client, HttpResponseMessage Response)> BadgeSignInAsync(TestDatabase fx, string orgCode, string code, string pin, string device = "qa-tablet-1")
    {
        var client = new ApiClient(fx.Api);
        var res = await client.PostAsync("/api/v1/auth/badge/sign-in", new { organization = orgCode, code, pin, deviceId = device });
        return (client, res);
    }

    public static async Task<JsonObject> Json(HttpResponseMessage res) => (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!;

    public static async Task AssertStatusAsync(HttpResponseMessage res, HttpStatusCode expected) => await R2.AssertStatusAsync(expected, res);
}
