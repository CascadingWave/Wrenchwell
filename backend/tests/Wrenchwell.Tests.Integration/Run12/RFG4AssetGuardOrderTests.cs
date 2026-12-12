using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Eq;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster G item 4 (QA25, red first; head 9ffcec86): work\fixitems_r5.txt item 4 (LOW Confirmed) under ruling F880 (RS
/// assets, conservative; supersedes F851, refines F836). AssetService.ChangeStatusAsync runs the person-only guard on the raw row (row-level
/// security only) BEFORE the site visibility check, so a non-person actor of the same organization without access to the asset's site gets
/// 403 regulated_action_person_only and a refusal row for an asset at another site (a cross-site existence oracle). QA contract (each lives
/// here once; the Developer honours it or raises it):
/// G4a. The asset is loaded under site visibility FIRST: an asset the actor cannot see answers exactly what an unknown id answers (the same
///      exception type, code and message - the unknown-id 404) and writes NO audit row (no records.regulatedaction.refused).
/// G4b. A visible asset: the person-only guard still refuses the non-person with 403 regulated_action_person_only and exactly ONE refusal row
///      (actor kind user, human_only), the asset unchanged (guard, green today).
/// G4c. Cross-organization: a Bravo replay naming Alpha's asset answers the unknown-id answer; no audit row in Alpha.
/// The actor: Ivo, a person of the organization holding assets.view and assets.edit at Main Plant (x.Main) only, behind an import replay
/// (ActorKind.User, source import_batch) and a sync replay (source sync) - the non-person actors of F522 that are evaluated against a user's
/// site grants (the AI, rule, service-account and job kinds are not site-evaluated and are covered by R5F836Tests). The move: in service to
/// standby (an idle move, person-only since R4). Synthetic data only; R12Eq world; fixed dates (2027-05-03 Chicago).
/// </summary>
public sealed class RFG4AssetGuardOrderTests(TestDatabase fx)
{
    public static TheoryData<string> Replays() => new() { "import_batch", "sync" };

    private sealed record Sites(Eq E, R2Pack.Person Ivo, Guid AtPlant1, Guid AtMain);

    private async Task<Sites> SitesAsync(string key)
    {
        var e = await WorldAsync(fx, "rfg4" + key, Chi(2027, 5, 3, 8));
        var atPlant1 = await AssetAsync(fx, e, e.Truck, "Truck T-041", "T041");
        var atMain = await AssetAsync(fx, e, e.Truck, "Truck T-042", "T042", site: e.X.Main);
        var ivo = await R4P.PersonAsync(fx, e.X, "Ivo", [e.X.Main], "assets.view", "assets.edit");
        Now = Chi(2027, 5, 3, 9);
        return new Sites(e, ivo, atPlant1, atMain);
    }

    private static Task<Exception?> StandbyAsync(Guid org, Guid actor, string source, Guid asset, int rowVersion) =>
        R12Rec.InvokeAsync(org, ActorKind.User, actor, source, "AssetService", "ChangeStatusAsync", new { status = "standby", rowVersion }, [asset]);

    [Theory] // G4a (red): Ivo (Main Plant only) behind an import or sync replay moves a Plant 1 truck to standby -> the same answer as an unknown id, no audit row (today 403 regulated_action_person_only and a refusal row: the oracle)
    [MemberData(nameof(Replays))]
    public async Task G4_GivenAssetAtSiteNotVisible_WhenNonPersonMoves_ThenUnknownIdAnswerAndNoRow(string source)
    {
        var s = await SitesAsync("a" + source[..2]);
        var rv = await R4Assets.RowVersionAsync(s.E.X.AdminA, s.AtPlant1);
        var unknown = await StandbyAsync(s.E.Org, s.Ivo.Id, source, Guid.CreateVersion7(), 1);
        var seq = await R12Rec.SeqAsync(fx, s.E.Org);
        var invisible = await StandbyAsync(s.E.Org, s.Ivo.Id, source, s.AtPlant1, rv);
        Assert.True(invisible is not null && unknown is not null, $"both refused: {R12Rec.Show(invisible)} / {R12Rec.Show(unknown)}");
        Assert.Equal(R12Rec.Show(unknown), R12Rec.Show(invisible));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, s.E.Org, seq));
        Assert.Equal("in_service", await AssetStatusAsync(fx, s.E.Org, s.AtPlant1));
    }

    [Theory] // G4b sibling (guard): the same replay on the Main Plant truck Ivo can see -> 403 regulated_action_person_only with exactly one refusal row; the truck stays in service
    [MemberData(nameof(Replays))]
    public async Task G4_Sibling_GivenVisibleAsset_WhenNonPersonMoves_ThenPersonOnlyWithOneRow(string source)
    {
        var s = await SitesAsync("s" + source[..2]);
        var rv = await R4Assets.RowVersionAsync(s.E.X.AdminA, s.AtMain);
        var seq = await R12Rec.SeqAsync(fx, s.E.Org);
        var ex = await StandbyAsync(s.E.Org, s.Ivo.Id, source, s.AtMain, rv);
        Assert.True(R12Rec.IsPersonOnly(ex), $"{source} moves the visible truck: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, s.E.Org, seq, "user", source + " moves a visible truck to standby");
        Assert.Equal("in_service", await AssetStatusAsync(fx, s.E.Org, s.AtMain));
    }

    [Fact] // G4c cross-org: a Bravo import replay (its administrator) naming Alpha's Plant 1 truck -> the unknown-id answer; no audit row in Alpha; the truck unchanged
    public async Task G4_CrossOrg_GivenAlphaAsset_WhenBravoReplayMoves_ThenUnknownIdAnswer()
    {
        var s = await SitesAsync("x");
        var bravo = await R12Pack.OrgAsync(fx, "rfg4x-b", Now);
        var rv = await R4Assets.RowVersionAsync(s.E.X.AdminA, s.AtPlant1);
        var unknown = await StandbyAsync(bravo.Org, bravo.AdminAId, "import_batch", Guid.CreateVersion7(), 1);
        var seq = await R12Rec.SeqAsync(fx, s.E.Org);
        var alpha = await StandbyAsync(bravo.Org, bravo.AdminAId, "import_batch", s.AtPlant1, rv);
        Assert.Equal(R12Rec.Show(unknown), R12Rec.Show(alpha));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, s.E.Org, seq));
        Assert.Equal("in_service", await AssetStatusAsync(fx, s.E.Org, s.AtPlant1));
    }
}
