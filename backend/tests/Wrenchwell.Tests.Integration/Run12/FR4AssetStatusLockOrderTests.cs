using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Eq;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 final-head fix round, item FR-4, integration half (QA, guards; head 1bf9ec85): work\fixitems_final.txt item 4 (LOW, timing only).
/// AssetService.ChangeStatusAsync (AssetService.Status.cs:25) takes the row lock (FOR NO KEY UPDATE) BEFORE LoadAsync checks site visibility, so
/// an out-of-site assets.edit holder holds the lock for the 404 path (milliseconds). The order itself is pinned structurally
/// (Wrenchwell.Tests.Structural Run12RoundFRTests FR4a, red); a deterministic integration test cannot observe a held lock (no concurrency or
/// fault injection, role file). These guards pin that moving the lock keeps every answer (each lives here once; the Developer honours it or
/// raises it):
/// FR4a. (guard) Ivo, a person (source ui) with assets.view and assets.edit at Main Plant only, moving a Plant 1 truck to standby gets exactly
///       the unknown-id answer and no audit row; the truck stays in service.
/// FR4b. (guard) Ivo moving the Main Plant truck to standby with its current row version succeeds (standby); with a stale row version (the
///       version before a first move) the answer is the concurrency refusal or the 409 asset_status_changed (the re-read of the row version
///       after the lock keeps the SAF-60-AC6 answer; R4CraneTests SAF60_AC6 holds the same-second race).
/// FR4c. (guard, cross-org) Bravo's administrator naming Alpha's truck gets the unknown-id answer; the truck unchanged.
/// Synthetic data only; R12Eq world; fixed dates (2027-05-03 Chicago).
/// </summary>
public sealed class FR4AssetStatusLockOrderTests(TestDatabase fx)
{
    private sealed record Sites(Eq E, R2Pack.Person Ivo, Guid AtPlant1, Guid AtMain);

    private async Task<Sites> SitesAsync(string key)
    {
        var e = await WorldAsync(fx, "fr4" + key, Chi(2027, 5, 3, 8));
        var atPlant1 = await AssetAsync(fx, e, e.Truck, "Truck T-051", "T051");
        var atMain = await AssetAsync(fx, e, e.Truck, "Truck T-052", "T052", site: e.X.Main);
        var ivo = await R4P.PersonAsync(fx, e.X, "Ivo", [e.X.Main], "assets.view", "assets.edit");
        Now = Chi(2027, 5, 3, 9);
        return new Sites(e, ivo, atPlant1, atMain);
    }

    private static Task<Exception?> MoveAsync(Guid org, Guid actor, Guid asset, string status, int rowVersion) =>
        R12Rec.InvokeAsync(org, ActorKind.User, actor, "ui", "AssetService", "ChangeStatusAsync", new { status, rowVersion }, [asset]);

    [Fact] // FR4a (guard): Ivo (Main Plant only, a person) moves a Plant 1 truck to standby -> the unknown-id answer, no audit row, the truck in service
    public async Task FR4_GivenAssetAtSiteNotVisible_WhenPersonMoves_ThenUnknownIdAnswerAndNoRow()
    {
        var s = await SitesAsync("a");
        var rv = await R4Assets.RowVersionAsync(s.E.X.AdminA, s.AtPlant1);
        var unknown = await MoveAsync(s.E.Org, s.Ivo.Id, Guid.CreateVersion7(), "standby", 1);
        var seq = await R12Rec.SeqAsync(fx, s.E.Org);
        var invisible = await MoveAsync(s.E.Org, s.Ivo.Id, s.AtPlant1, "standby", rv);
        Assert.True(invisible is not null && unknown is not null, $"both refused: {R12Rec.Show(invisible)} / {R12Rec.Show(unknown)}");
        Assert.Equal(R12Rec.Show(unknown), R12Rec.Show(invisible));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, s.E.Org, seq));
        Assert.Equal("in_service", await AssetStatusAsync(fx, s.E.Org, s.AtPlant1));
    }

    [Fact] // FR4b (guard): Ivo moves the Main Plant truck to standby (current row version) -> standby; a second move with the stale row version -> refused (concurrency or 409 asset_status_changed), still standby
    public async Task FR4_GivenVisibleAsset_WhenPersonMoves_ThenMovedAndStaleRowVersionRefused()
    {
        var s = await SitesAsync("b");
        var rv = await R4Assets.RowVersionAsync(s.E.X.AdminA, s.AtMain);
        var ok = await MoveAsync(s.E.Org, s.Ivo.Id, s.AtMain, "standby", rv);
        Assert.True(ok is null, $"Ivo moves the visible truck to standby: {R12Rec.Show(ok)}");
        Assert.Equal("standby", await AssetStatusAsync(fx, s.E.Org, s.AtMain));
        var stale = await MoveAsync(s.E.Org, s.Ivo.Id, s.AtMain, "mothballed", rv);
        Assert.True(stale is ConcurrencyException || stale is CodedException { Status: 409 },
            $"the stale row version is refused after the lock (the row version re-read): {R12Rec.Show(stale)}");
        Assert.Equal("standby", await AssetStatusAsync(fx, s.E.Org, s.AtMain));
    }

    [Fact] // FR4c (guard, cross-org): Bravo's administrator (a person) names Alpha's Plant 1 truck -> the unknown-id answer; no audit row in Alpha; the truck unchanged
    public async Task FR4_CrossOrg_GivenAlphaAsset_WhenBravoMoves_ThenUnknownIdAnswer()
    {
        var s = await SitesAsync("c");
        var bravo = await R12Pack.OrgAsync(fx, "fr4c-b", Now);
        var rv = await R4Assets.RowVersionAsync(s.E.X.AdminA, s.AtPlant1);
        var unknown = await MoveAsync(bravo.Org, bravo.AdminAId, Guid.CreateVersion7(), "standby", 1);
        var seq = await R12Rec.SeqAsync(fx, s.E.Org);
        var alpha = await MoveAsync(bravo.Org, bravo.AdminAId, s.AtPlant1, "standby", rv);
        Assert.Equal(R12Rec.Show(unknown), R12Rec.Show(alpha));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, s.E.Org, seq));
        Assert.Equal("in_service", await AssetStatusAsync(fx, s.E.Org, s.AtPlant1));
    }
}
