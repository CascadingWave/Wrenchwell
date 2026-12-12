// Run 3 R6a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R6A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   public sealed record AssetRisk(bool SafetyCritical, int? CriticalityRank);   // rank 1 = highest consequence; null = no criticality
//   public static class VerificationRules
//   {
//       public const string None = "none";
//       public const string SelfCertify = "self_certify";
//       public const string SeparateVerifier = "separate_verifier";
//       public const string RemoteOnCall = "remote_on_call";
//       // F98: low-risk = not safety-critical AND (no criticality OR rank > lowRiskExcludedRankMax) - ranks, never labels
//       public static bool IsLowRisk(AssetRisk asset, int lowRiskExcludedRankMax);
//       // Closeout spec 6.2 table, first match wins (computed at V1 and stored on the round):
//       //   1 level safety_critical or the order's safety flag -> SeparateVerifier
//       //   2 an out-of-service episode of this order and EVERY asset low-risk -> SelfCertify
//       //   3 an out-of-service episode and ANY asset not low-risk -> SeparateVerifier
//       //   4 the type's verification_required -> SeparateVerifier
//       //   5 otherwise -> None
//       public static string Mode(string level, bool safetyFlag, bool outOfServiceEpisode, IReadOnlyCollection<AssetRisk> assets, bool typeVerificationRequired,
//           int lowRiskExcludedRankMax);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R6a: the verification mode table (Closeout spec 6.2; WOM-28; contract F93, F98). The low-risk threshold is passed in (rule data
/// closeout.low_risk_excluded_rank_max, default 1), never literal in the rules. VerificationTests (integration) proves the HTTP side.
/// </summary>
public sealed class VerificationModeTests
{
    private static readonly AssetRisk Plain = new(false, null);
    private static readonly AssetRisk RankA = new(false, 1);
    private static readonly AssetRisk RankB = new(false, 2);
    private static readonly AssetRisk RankC = new(false, 3);
    private static readonly AssetRisk Safety = new(true, 3);

    [Theory] // F98: by rank against the setting; the safety flag always wins; no criticality is low-risk unless safety-critical
    [InlineData(false, null, 1, true)]
    [InlineData(false, 1, 1, false)]
    [InlineData(false, 2, 1, true)]
    [InlineData(false, 2, 2, false)]
    [InlineData(false, 3, 2, true)]
    [InlineData(false, 1, 0, true)]
    [InlineData(true, null, 1, false)]
    [InlineData(true, 3, 0, false)]
    public void WOM28_GivenAssetRisk_WhenLowRiskEvaluated_ThenRankAndSafetyFlagDecide(bool safety, int? rank, int excludedRankMax, bool lowRisk) =>
        Assert.Equal(lowRisk, VerificationRules.IsLowRisk(new AssetRisk(safety, rank), excludedRankMax));

    [Fact] // row 1: safety_critical level or the safety flag -> separate verifier, never self (even with an episode on a low-risk asset)
    public void WOM28_GivenSafetyCriticalLevelOrFlag_WhenModeComputed_ThenSeparateVerifier()
    {
        Assert.Equal(VerificationRules.SeparateVerifier, VerificationRules.Mode("safety_critical", false, false, [Plain], false, 1));
        Assert.Equal(VerificationRules.SeparateVerifier, VerificationRules.Mode("routine", true, false, [Plain], false, 1));
        Assert.Equal(VerificationRules.SeparateVerifier, VerificationRules.Mode("routine", true, true, [RankC], false, 1));
        Assert.Equal(VerificationRules.SeparateVerifier, VerificationRules.Mode("safety_critical", false, true, [RankC], false, 1));
    }

    [Fact] // rows 2-3: out of service: all assets low-risk -> self-certify; any not low-risk (multi-asset) -> separate verifier
    public void WOM28_GivenOutOfServiceEpisode_WhenModeComputed_ThenSelfCertifyOnlyWhenEveryAssetLowRisk()
    {
        Assert.Equal(VerificationRules.SelfCertify, VerificationRules.Mode("routine", false, true, [RankC], false, 1));
        Assert.Equal(VerificationRules.SelfCertify, VerificationRules.Mode("breakdown", false, true, [RankC, RankB, Plain], false, 1));
        Assert.Equal(VerificationRules.SeparateVerifier, VerificationRules.Mode("breakdown", false, true, [RankC, RankA], false, 1));
        Assert.Equal(VerificationRules.SeparateVerifier, VerificationRules.Mode("routine", false, true, [RankC, Safety], false, 1));
        Assert.Equal(VerificationRules.SelfCertify, VerificationRules.Mode("routine", false, true, [RankA], false, 0)); // the setting moved: A counts as low-risk
    }

    [Fact] // row 2 beats row 4 (first match wins): a low-risk out-of-service repair on a type that requires verification self-certifies
    public void WOM28_GivenEpisodeAndTypeRequiresVerification_WhenModeComputed_ThenFirstMatchWins()
    {
        Assert.Equal(VerificationRules.SelfCertify, VerificationRules.Mode("routine", false, true, [RankC], true, 1));
        Assert.Equal(VerificationRules.SeparateVerifier, VerificationRules.Mode("routine", false, false, [RankC], true, 1));
    }

    [Fact] // row 5: nothing applies -> none (the completer's signature is the sign-off); regulated_inspection follows the type (default none)
    public void WOM28_GivenNothingApplies_WhenModeComputed_ThenNone()
    {
        Assert.Equal(VerificationRules.None, VerificationRules.Mode("routine", false, false, [RankA], false, 1));
        Assert.Equal(VerificationRules.None, VerificationRules.Mode("breakdown", false, false, [Plain, RankB], false, 1));
        Assert.Equal(VerificationRules.None, VerificationRules.Mode("regulated_inspection", false, false, [RankA], false, 1));
        Assert.Equal(VerificationRules.SeparateVerifier, VerificationRules.Mode("regulated_inspection", false, false, [RankA], true, 1));
    }

    [Fact] // the mode values are the closeout row's stored codes
    public void WOM28_GivenModeConstants_WhenRead_ThenStoredCodes()
    {
        Assert.Equal("none", VerificationRules.None);
        Assert.Equal("self_certify", VerificationRules.SelfCertify);
        Assert.Equal("separate_verifier", VerificationRules.SeparateVerifier);
        Assert.Equal("remote_on_call", VerificationRules.RemoteOnCall);
    }
}
