using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// UX1 Gate 4 self-review (Developer): opening the asset that is already the newest recent item writes nothing (no update,
/// no audit row); the import draft lifetime counts from the draft's last activity, not its upload.
/// </summary>
public sealed class ReviewFixTests(TestDatabase fx)
{
    [Fact]
    public async Task Recents_GivenSameAssetOpenedAgain_WhenAlreadyNewest_ThenNoWriteAndNoAudit()
    {
        var o = await R2.OrgAsync(fx, "ux1-review-recents");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var asset = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Review pump", "RVW-1"));
        var (me, client) = await Ux.PersonAsync(fx, o.Org, "Ria Review", BaselineRoles.Technician);
        for (var i = 0; i < 3; i++) await R2.AssertStatusAsync(HttpStatusCode.NoContent, await Ux.PostRecentAsync(client, "asset", asset));
        Assert.Single(await fx.PreferenceAuditAsync(o.Org.OrgId, me, "recents"));
        Assert.Equal([asset.ToString()], await Ux.RecentIdsAsync(client));
    }

    [Fact]
    public async Task DraftExpiry_GivenOldUploadButRecentActivity_WhenJobRuns_ThenKept()
    {
        var d = await UxB.DraftOrgAsync(fx, "ux1-review-expiry");
        var draft = await UxB.StageDraftAsync(d, "RVX");
        // uploaded 40 days ago, last touched today (a dry run or other change moves updated_at)
        await fx.SuperExecAsync("UPDATE app.import_batch SET created_at = created_at - interval '40 days', row_version = row_version + 1 WHERE id = @b", ("b", draft));
        await fx.RunDraftExpiryJobAsync(d.O.Org.OrgId);
        Assert.Equal("validated", (await fx.StoredDiscardAsync(draft)).Status);
    }
}
