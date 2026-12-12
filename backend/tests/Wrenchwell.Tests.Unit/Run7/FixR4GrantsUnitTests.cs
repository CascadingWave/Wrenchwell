using System.Reflection;
using System.Runtime.ExceptionServices;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 fix round 3 FR-R7-4 (one rule for own versus delegated grants), QA qa25, red first, unit layer. The Developer's chosen behaviour:
/// EffectiveAccess gets ONE helper, <c>SiteSet? SitesFor(string key)</c>: the principal's own grants of that key united with the delegated
/// grants of EXACTLY that key (a delegated assets.approve never counts for assets.edit or assets.export); null when neither holds the key;
/// the onDelegatedUse callback fires only when a delegated grant is part of the answer. AllSitesFilter, FirstStepsService,
/// LocationExport.ExportSitesAsync and AssetAccess.SitesAsync use it (structural half: Structural/Run7FixR4Tests FR_R7_4_*).
/// Seam (disclosed): SitesFor is called by reflection so this file compiles before the helper exists and every other suite of the shared
/// worktree keeps building (another QA builds in parallel); the tests are red at run time ("SitesFor(string) not found") until it exists.
/// </summary>
public sealed class FixR4GrantsUnitTests
{
    private static readonly Guid SiteA = Guid.Parse("0190a000-0000-7000-8000-00000000000a");
    private static readonly Guid SiteB = Guid.Parse("0190a000-0000-7000-8000-00000000000b");

    private static SiteSet All() => new(true, new HashSet<Guid>());

    private static SiteSet At(params Guid[] sites) => new(false, new HashSet<Guid>(sites));

    private static DelegatedGrant Delegated(string key, SiteSet sites) => new(key, sites, Guid.NewGuid(), Guid.NewGuid(), "QA delegator");

    /// <summary>An EffectiveAccess with <paramref name="own"/> and <paramref name="delegated"/>, recording every delegated use.</summary>
    private static (EffectiveAccess Access, List<DelegatedGrant> Used) Access(Dictionary<string, SiteSet> own, params DelegatedGrant[] delegated)
    {
        var used = new List<DelegatedGrant>();
        return (new EffectiveAccess(own, delegated, used.Add), used);
    }

    /// <summary>EffectiveAccess.SitesFor(key), by reflection (see the class summary).</summary>
    private static SiteSet? SitesFor(EffectiveAccess access, string key)
    {
        var m = typeof(EffectiveAccess).GetMethod("SitesFor", BindingFlags.Public | BindingFlags.Instance, [typeof(string)]);
        Assert.True(m is not null && m.ReturnType == typeof(SiteSet), "EffectiveAccess.SitesFor(string) returning SiteSet? exists (FR-R7-4): not found");
        try
        {
            return (SiteSet?)m!.Invoke(access, [key]);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }

    private static string Show(SiteSet? s) => s is null ? "null" : s.AllSites ? "all sites" : "{" + string.Join(",", s.SiteIds.OrderBy(x => x)) + "}";

    [Fact] // FR-R7-4: own grants only: the own sites of the key, no delegated use reported
    public void FR_R7_4_GivenOwnGrantOnly_WhenSitesFor_ThenOwnSitesAndNoDelegatedUse()
    {
        var (a, used) = Access(new() { ["assets.export"] = At(SiteA) });

        var s = SitesFor(a, "assets.export");

        Assert.True(s is { AllSites: false } && s.SiteIds.SetEquals([SiteA]), "own assets.export at Site A answers {Site A}, got " + Show(s));
        Assert.Empty(used);
    }

    [Fact] // FR-R7-4: a delegated approve only: the delegated sites, and the delegated use is reported once with that grant
    public void FR_R7_4_GivenDelegatedApproveOnly_WhenSitesForApprove_ThenDelegatedSitesAndUseReported()
    {
        var grant = Delegated("assets.approve", At(SiteB));
        var (a, used) = Access(new(), grant);

        var s = SitesFor(a, "assets.approve");

        Assert.True(s is { AllSites: false } && s.SiteIds.SetEquals([SiteB]), "delegated assets.approve at Site B answers {Site B}, got " + Show(s));
        Assert.Equal(new[] { grant }, used);
    }

    [Theory] // FR-R7-4: a delegated assets.approve (all sites) does NOT count for another verb of the same area: null, no delegated use
    [InlineData("assets.edit")]
    [InlineData("assets.export")]
    public void FR_R7_4_GivenDelegatedApprove_WhenSitesForAnotherVerb_ThenNullAndNoUse(string key)
    {
        var (a, used) = Access(new(), Delegated("assets.approve", All()));

        var s = SitesFor(a, key);

        Assert.True(s is null, $"a delegated assets.approve never answers {key}: expected null, got {Show(s)}");
        Assert.Empty(used);
    }

    [Fact] // FR-R7-4: own approve at Site A united with a delegated approve at Site B: {A, B}, the delegated use reported (its part is used)
    public void FR_R7_4_GivenOwnSiteAAndDelegatedSiteB_WhenSitesFor_ThenUnionAndUseReported()
    {
        var grant = Delegated("assets.approve", At(SiteB));
        var (a, used) = Access(new() { ["assets.approve"] = At(SiteA) }, grant);

        var s = SitesFor(a, "assets.approve");

        Assert.True(s is { AllSites: false } && s.SiteIds.SetEquals([SiteA, SiteB]), "own Site A plus delegated Site B answers {Site A, Site B}, got " + Show(s));
        Assert.Equal(new[] { grant }, used);
    }

    [Fact] // FR-R7-4: own assets.export plus a delegated assets.approve: SitesFor(assets.export) uses the own grant only, so no delegated use is reported
    public void FR_R7_4_GivenOwnExportAndDelegatedApprove_WhenSitesForExport_ThenNoDelegatedUse()
    {
        var (a, used) = Access(new() { ["assets.export"] = At(SiteA) }, Delegated("assets.approve", All()));

        var s = SitesFor(a, "assets.export");

        Assert.True(s is { AllSites: false } && s.SiteIds.SetEquals([SiteA]), "own assets.export at Site A answers {Site A} (the delegated approve never widens it), got " + Show(s));
        Assert.Empty(used);
    }

    [Fact] // FR-R7-4: neither an own nor a delegated grant of the key: null
    public void FR_R7_4_GivenNoGrantOfTheKey_WhenSitesFor_ThenNull()
    {
        var (a, used) = Access(new() { ["assets.view"] = All() });

        Assert.Null(SitesFor(a, "assets.export"));
        Assert.Empty(used);
    }
}
