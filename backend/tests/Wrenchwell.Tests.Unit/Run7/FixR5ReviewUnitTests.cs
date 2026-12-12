using System.Reflection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 fix round 3, the independent review of a783ab9 (fixitems_fixround.txt), QA qa28, red first, unit layer.
/// - REV_5 (Orchestrator ruling RS, CSE-FR3-5, repeated): EffectiveAccess.SitesFor IGNORES a delegated grant's AllSites flag: a delegated
///   grant adds only the explicit site ids it names, so a delegated all-sites grant adds nothing; a delegate holding only such a grant gets
///   null or an empty set from SitesFor (never all sites), and AssetAccess.SitesAsync never answers null (= every site) for them. A delegated
///   grant naming Site B still adds B. The integration half (a delegate holding an all-sites delegated records.approve or checklists.approve
///   cannot release a hold, approve a purge or a retention proposal, or publish a checklist) is qa27's Integration/Run7/FixR4OwnGrantsTests
///   (reused, not duplicated).
/// - REV_2 (FR-R7-2): public static TimeSpan ExportPlan.SnapshotHolderIdleTimeout defaults to 10 minutes (reached by reflection so this file
///   compiles before the member exists).
/// </summary>
public sealed class FixR5ReviewUnitTests
{
    private static readonly Guid SiteA = Guid.Parse("0190a000-0000-7000-8000-0000000005a1");
    private static readonly Guid SiteB = Guid.Parse("0190a000-0000-7000-8000-0000000005b1");

    private static SiteSet All() => new(true, new HashSet<Guid>());

    private static SiteSet At(params Guid[] sites) => new(false, new HashSet<Guid>(sites));

    private static DelegatedGrant Delegated(string key, SiteSet sites) => new(key, sites, Guid.NewGuid(), Guid.NewGuid(), "QA delegator");

    /// <summary>An EffectiveAccess with <paramref name="own"/> and <paramref name="delegated"/>, recording every delegated use.</summary>
    private static (EffectiveAccess Access, List<DelegatedGrant> Used) Access(Dictionary<string, SiteSet> own, params DelegatedGrant[] delegated)
    {
        var used = new List<DelegatedGrant>();
        return (new EffectiveAccess(own, delegated, used.Add), used);
    }

    private static string Show(SiteSet? s) => s is null ? "null" : s.AllSites ? "all sites" : "{" + string.Join(",", s.SiteIds.OrderBy(x => x)) + "}";

    private static string Show(IReadOnlyCollection<Guid>? s) => s is null ? "null (every site)" : "{" + string.Join(",", s.OrderBy(x => x)) + "}";

    // ================================================================================================ item 5: EffectiveAccess.SitesFor

    [Theory] // REV-5 (RED today: SitesFor unions the delegated SiteSet.All, so the answer is all sites): a delegate whose only grant of the key is a delegated ALL-SITES grant gets null or an empty set from SitesFor, never all sites and no site
    [InlineData("assets.approve")]
    [InlineData("assets.export")]
    [InlineData("records.approve")]
    [InlineData("checklists.approve")]
    public void REV_5_GivenOnlyDelegatedAllSitesGrant_WhenSitesFor_ThenNullOrEmptyNeverAllSites(string key)
    {
        var (a, _) = Access(new(), Delegated(key, All()));

        var s = a.SitesFor(key);

        Assert.True(s is null || (!s.AllSites && s.SiteIds.Count == 0), $"a delegated all-sites {key} adds no site (ruling RS): expected null or {{}}, got {Show(s)}");
    }

    [Fact] // REV-5 (RED today: the delegated all-sites grant is counted and its use reported): a delegated all-sites grant that adds nothing is not reported as a delegated use (nothing is done on the delegator's behalf)
    public void REV_5_GivenOnlyDelegatedAllSitesGrant_WhenSitesFor_ThenNoDelegatedUseReported()
    {
        var (a, used) = Access(new(), Delegated("assets.approve", All()));

        _ = a.SitesFor("assets.approve");

        Assert.Empty(used);
    }

    [Fact] // REV-5 (RED today: own Site A united with a delegated SiteSet.All is all sites): own Site A plus a delegated ALL-SITES grant of the same key answers {Site A}
    public void REV_5_GivenOwnSiteAAndDelegatedAllSites_WhenSitesFor_ThenSiteAOnly()
    {
        var (a, used) = Access(new() { ["assets.approve"] = At(SiteA) }, Delegated("assets.approve", All()));

        var s = a.SitesFor("assets.approve");

        Assert.True(s is { AllSites: false } && s.SiteIds.SetEquals([SiteA]), "own Site A plus a delegated all-sites grant answers {Site A}, got " + Show(s));
        Assert.Empty(used);
    }

    [Fact] // REV-5 sibling (green today): own ALL-SITES grant answers all sites whatever is delegated, no delegated use reported
    public void REV_5_GivenOwnAllSitesAndDelegatedSiteB_WhenSitesFor_ThenAllSitesAndNoUse()
    {
        var (a, used) = Access(new() { ["assets.approve"] = All() }, Delegated("assets.approve", At(SiteB)));

        var s = a.SitesFor("assets.approve");

        Assert.True(s is { AllSites: true }, "an own all-sites grant answers all sites, got " + Show(s));
        Assert.Empty(used);
    }

    [Fact] // REV-5 (RED today: the all-sites delegation makes the union all sites): a delegated all-sites grant and a delegated Site B grant of the same key answer {Site B}; the Site B delegation's use is reported, the all-sites one's is not
    public void REV_5_GivenDelegatedAllSitesAndDelegatedSiteB_WhenSitesFor_ThenSiteBOnly()
    {
        var wide = Delegated("assets.approve", All());
        var siteB = Delegated("assets.approve", At(SiteB));
        var (a, used) = Access(new(), wide, siteB);

        var s = a.SitesFor("assets.approve");

        Assert.True(s is { AllSites: false } && s.SiteIds.SetEquals([SiteB]), "a delegated all-sites grant adds nothing, the Site B one adds B: expected {Site B}, got " + Show(s));
        Assert.Contains(siteB, used);
        Assert.DoesNotContain(wide, used);
    }

    [Fact] // REV-5 sibling (green today): a delegated grant naming Site B on top of own Site A still adds B (the site-scoped rule keeps counting named sites), its use reported
    public void REV_5_GivenOwnSiteAAndDelegatedSiteB_WhenSitesFor_ThenBothAndUseReported()
    {
        var grant = Delegated("assets.approve", At(SiteB));
        var (a, used) = Access(new() { ["assets.approve"] = At(SiteA) }, grant);

        var s = a.SitesFor("assets.approve");

        Assert.True(s is { AllSites: false } && s.SiteIds.SetEquals([SiteA, SiteB]), "own Site A plus delegated Site B answers {Site A, Site B}, got " + Show(s));
        Assert.Equal(new[] { grant }, used);
    }

    // ================================================================================================ item 5: AssetAccess.SitesAsync

    private sealed class FakeAccess(EffectiveAccess answer) : IAccessEvaluator
    {
        public Task<EffectiveAccess> ForUserAsync(Guid userId, DateTimeOffset? at = null, CancellationToken ct = default) => Task.FromResult(answer);
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);
    }

    private static ActorContext Person() => new() { OrgId = Guid.NewGuid(), ActorId = Guid.NewGuid(), ActorKind = ActorKind.User, ActorName = "QA person", Source = "test" };

    /// <summary>AssetAccess.SitesAsync for a person with <paramref name="access"/>; SitesAsync reads no database (the context is never touched).</summary>
    private static Task<IReadOnlyCollection<Guid>?> SitesAsync(EffectiveAccess access, string action) =>
        new AssetAccess(null!, Person(), new FakeAccess(access), new FixedClock()).SitesAsync(Areas.Assets, action, CancellationToken.None);

    [Theory] // REV-5 (RED today: SitesFor answers all sites, so SitesAsync answers null = every site): a delegate holding ONLY a delegated all-sites assets.<verb> gets an empty site list from AssetAccess.SitesAsync, never null
    [InlineData("approve")]
    [InlineData("export")]
    [InlineData("view")]
    public async Task REV_5_GivenOnlyDelegatedAllSitesAssetsVerb_WhenAssetAccessSitesAsync_ThenEmptyNeverAllSites(string action)
    {
        var (a, _) = Access(new(), Delegated($"assets.{action}", All()));

        var sites = await SitesAsync(a, action);

        Assert.True(sites is { Count: 0 }, $"a delegated all-sites assets.{action} never gives the all-sites (null) result: expected {{}}, got {Show(sites)}");
    }

    [Fact] // REV-5 (RED today, as above): own assets.approve at Site A plus the same key delegated on all sites: SitesAsync answers {Site A}, not null
    public async Task REV_5_GivenOwnSiteAAndDelegatedAllSitesAssetsApprove_WhenAssetAccessSitesAsync_ThenSiteAOnly()
    {
        var (a, _) = Access(new() { ["assets.approve"] = At(SiteA) }, Delegated("assets.approve", All()));

        var sites = await SitesAsync(a, "approve");

        Assert.True(sites is not null && sites.Count == 1 && sites.Contains(SiteA), "own Site A plus a delegated all-sites grant: expected {Site A}, got " + Show(sites));
    }

    [Fact] // REV-5 siblings (green today): own all-sites assets.view gives null (every site); a delegated Site B assets.approve alone gives {Site B}
    public async Task REV_5_GivenOwnAllSitesOrDelegatedSiteB_WhenAssetAccessSitesAsync_ThenNullOrSiteB()
    {
        var (own, _) = Access(new() { ["assets.view"] = All() });
        Assert.Null(await SitesAsync(own, "view"));

        var (delegatedB, _) = Access(new(), Delegated("assets.approve", At(SiteB)));
        var sites = await SitesAsync(delegatedB, "approve");
        Assert.True(sites is not null && sites.Count == 1 && sites.Contains(SiteB), "a delegated Site B assets.approve: expected {Site B}, got " + Show(sites));
    }

    // ================================================================================================ item 2: holder idle timeout default

    [Fact] // REV-2 (RED today: the member does not exist; the holder's idle timeout is a fixed '120s' in BeginSnapshotAsync): ExportPlan.SnapshotHolderIdleTimeout is a public static settable TimeSpan whose default is 10 minutes
    public void REV_2_GivenExportPlan_WhenSnapshotHolderIdleTimeoutRead_ThenTenMinutesByDefault()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
        var p = typeof(ExportPlan).GetProperty("SnapshotHolderIdleTimeout", flags);
        var f = typeof(ExportPlan).GetField("SnapshotHolderIdleTimeout", flags);
        object? value = p is { PropertyType: var pt, CanWrite: true } && pt == typeof(TimeSpan) ? p.GetValue(null)
            : f is { FieldType: var ft, IsInitOnly: false, IsLiteral: false } && ft == typeof(TimeSpan) ? f.GetValue(null) : null;

        Assert.True(value is TimeSpan, "public static settable TimeSpan ExportPlan.SnapshotHolderIdleTimeout exists (review item 2): not found");
        Assert.Equal(TimeSpan.FromMinutes(10), (TimeSpan)value!);
    }
}
