using System.Reflection;
using System.Runtime.ExceptionServices;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Imports;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 fix round 3, Orchestrator ruling CSE-FR3-5, QA qa27, red first, unit layer. A delegated grant counts for SITE-SCOPED checks of exactly
/// its verb (EffectiveAccess.SitesFor, pinned by FixR4GrantsUnitTests), but it NEVER satisfies an ALL-SITES (organization-wide) requirement.
/// The Developer adds <c>SiteSet? OwnSitesFor(string key)</c>: the principal's OWN grants of exactly that key, no delegated grant, and no
/// delegated-use report (the onDelegatedUse callback never fires). AllSitesFilter and FirstStepsService decide through it (structural half:
/// Structural/Run7FixR4Tests FR_R7_4_*, amended by qa27; live half: Integration/Run7/FixR4OwnGrantsTests).
/// Seam (disclosed): OwnSitesFor is called by reflection, as FixR4GrantsUnitTests does, so this file compiles before the helper exists; the
/// tests are red at run time ("OwnSitesFor(string) not found") until it exists.
/// </summary>
public sealed class FixR4OwnGrantsUnitTests
{
    private static readonly Guid SiteA = Guid.Parse("0190a000-0000-7000-8000-0000000000a1");
    private static readonly Guid SiteB = Guid.Parse("0190a000-0000-7000-8000-0000000000b1");

    private static SiteSet All() => new(true, new HashSet<Guid>());

    private static SiteSet At(params Guid[] sites) => new(false, new HashSet<Guid>(sites));

    private static DelegatedGrant Delegated(string key, SiteSet sites) => new(key, sites, Guid.NewGuid(), Guid.NewGuid(), "QA delegator");

    /// <summary>An EffectiveAccess with <paramref name="own"/> and <paramref name="delegated"/>, recording every delegated use.</summary>
    private static (EffectiveAccess Access, List<DelegatedGrant> Used) Access(Dictionary<string, SiteSet> own, params DelegatedGrant[] delegated)
    {
        var used = new List<DelegatedGrant>();
        return (new EffectiveAccess(own, delegated, used.Add), used);
    }

    /// <summary>EffectiveAccess.OwnSitesFor(key), by reflection (see the class summary).</summary>
    private static SiteSet? OwnSitesFor(EffectiveAccess access, string key)
    {
        var m = typeof(EffectiveAccess).GetMethod("OwnSitesFor", BindingFlags.Public | BindingFlags.Instance, [typeof(string)]);
        Assert.True(m is not null && m.ReturnType == typeof(SiteSet), "EffectiveAccess.OwnSitesFor(string) returning SiteSet? exists (CSE-FR3-5): not found");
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

    [Fact] // CSE-FR3-5: an own all-sites grant answers all sites, no delegated use reported
    public void CSE_FR3_5_GivenOwnAllSitesGrant_WhenOwnSitesFor_ThenAllSitesAndNoDelegatedUse()
    {
        var (a, used) = Access(new() { ["records.approve"] = All() });

        var s = OwnSitesFor(a, "records.approve");

        Assert.True(s is { AllSites: true }, "own records.approve on all sites answers all sites, got " + Show(s));
        Assert.Empty(used);
    }

    [Fact] // CSE-FR3-5: a delegated all-sites grant of the same key ALONE answers null (a delegation never satisfies an all-sites requirement), no use reported
    public void CSE_FR3_5_GivenOnlyDelegatedAllSitesGrant_WhenOwnSitesFor_ThenNullAndNoDelegatedUse()
    {
        var (a, used) = Access(new(), Delegated("records.approve", All()));

        var s = OwnSitesFor(a, "records.approve");

        Assert.True(s is null, "a delegated records.approve on all sites is not an own grant: expected null, got " + Show(s));
        Assert.Empty(used);
    }

    [Fact] // CSE-FR3-5: own Site A plus delegated Site B answers {Site A} only, no use reported
    public void CSE_FR3_5_GivenOwnSiteAAndDelegatedSiteB_WhenOwnSitesFor_ThenSiteAOnlyAndNoDelegatedUse()
    {
        var (a, used) = Access(new() { ["assets.approve"] = At(SiteA) }, Delegated("assets.approve", At(SiteB)));

        var s = OwnSitesFor(a, "assets.approve");

        Assert.True(s is { AllSites: false } && s.SiteIds.SetEquals([SiteA]), "own Site A plus delegated Site B answers {Site A} only, got " + Show(s));
        Assert.Empty(used);
    }

    [Fact] // CSE-FR3-5: own Site A plus a delegated ALL-SITES grant of the key answers {Site A}: never widened to all sites by the delegation, no use reported
    public void CSE_FR3_5_GivenOwnSiteAAndDelegatedAllSites_WhenOwnSitesFor_ThenSiteAOnlyNotAllSites()
    {
        var (a, used) = Access(new() { ["checklists.approve"] = At(SiteA) }, Delegated("checklists.approve", All()));

        var s = OwnSitesFor(a, "checklists.approve");

        Assert.True(s is { AllSites: false } && s.SiteIds.SetEquals([SiteA]), "own Site A plus a delegated all-sites grant answers {Site A}, got " + Show(s));
        Assert.Empty(used);
    }

    // qa28 amendment (ruling RS, item 5): was ..._ThenOnlySitesForCountsIt, asserting SitesFor answers ALL SITES for a delegated all-sites grant
    // and reports its use. Ruling RS (repeated in the review of a783ab9): SitesFor ignores a delegated grant's AllSites flag (it adds only the
    // site ids it names), so neither helper answers all sites here; the delegation adds nothing, so no use is reported either.
    [Fact] // CSE-FR3-5 / ruling RS: a delegated all-sites grant alone: OwnSitesFor answers null, and SitesFor answers null or {} (never all sites); no delegated use reported
    public void CSE_FR3_5_GivenOnlyDelegatedAllSitesGrant_WhenSitesForVersusOwnSitesFor_ThenNeitherAnswersAllSites()
    {
        var grant = Delegated("records.approve", All());
        var (a, used) = Access(new(), grant);

        var own = OwnSitesFor(a, "records.approve");
        Assert.True(own is null, "OwnSitesFor ignores the delegation: expected null, got " + Show(own));
        Assert.Empty(used);

        var siteScoped = a.SitesFor("records.approve"); // qa28 amendment (ruling RS, item 5)
        Assert.True(siteScoped is null || (!siteScoped.AllSites && siteScoped.SiteIds.Count == 0),
            "SitesFor ignores a delegated grant's all-sites flag (ruling RS): expected null or {}, got " + Show(siteScoped)); // qa28 amendment (ruling RS, item 5)
        Assert.Empty(used); // qa28 amendment (ruling RS, item 5)
    }

    private sealed class FakeAccess(EffectiveAccess answer) : IAccessEvaluator
    {
        public Task<EffectiveAccess> ForUserAsync(Guid userId, DateTimeOffset? at = null, CancellationToken ct = default) => Task.FromResult(answer);
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);
    }

    private static ActorContext Person() => new() { OrgId = Guid.NewGuid(), ActorId = Guid.NewGuid(), ActorKind = ActorKind.User, ActorName = "QA person", Source = "test" };

    [Fact] // CSE-FR3-5 (RED today: SitesFor counts the delegated grant of EXACTLY imports.administer, so the gate passes and the service reads the null database): the first steps all-sites gate refuses a delegated-only imports.administer on all sites before any database read, and reports no delegated use
    public async Task CSE_FR3_5_GivenImportsAdministerOnlyDelegatedOnAllSites_WhenFirstStepsRead_ThenForbiddenAndNoDelegatedUse()
    {
        var (access, used) = Access(new(), Delegated("imports.administer", All()));
        var svc = new FirstStepsService(null!, Person(), new FakeAccess(access), new FixedClock());

        var ex = await Record.ExceptionAsync(() => svc.GetAsync());

        Assert.True(ex is ForbiddenException,
            $"a delegated imports.administer on all sites never satisfies the all-sites gate: expected ForbiddenException, got {ex?.GetType().Name ?? "no exception"}: {ex?.Message}");
        Assert.Empty(used);
    }

    [Fact] // CSE-FR3-5 (RED today, as above): own imports.administer at Site A plus the same key delegated on all sites is still refused (the delegation never widens to all sites)
    public async Task CSE_FR3_5_GivenOwnImportsAdministerAtSiteAAndDelegatedAllSites_WhenFirstStepsRead_ThenForbidden()
    {
        var (access, used) = Access(new() { ["imports.administer"] = At(SiteA) }, Delegated("imports.administer", All()));
        var svc = new FirstStepsService(null!, Person(), new FakeAccess(access), new FixedClock());

        var ex = await Record.ExceptionAsync(() => svc.GetAsync());

        Assert.True(ex is ForbiddenException,
            $"own Site A plus a delegated all-sites imports.administer is not all sites: expected ForbiddenException, got {ex?.GetType().Name ?? "no exception"}: {ex?.Message}");
        Assert.Empty(used);
    }

    [Fact] // CSE-FR3-5: neither an own nor a delegated grant of the key: null, no use reported
    public void CSE_FR3_5_GivenNoGrantOfTheKey_WhenOwnSitesFor_ThenNull()
    {
        var (a, used) = Access(new() { ["records.view"] = All() }, Delegated("assets.approve", All()));

        Assert.Null(OwnSitesFor(a, "records.approve"));
        Assert.Empty(used);
    }
}
