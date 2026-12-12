using System.Reflection;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Purchasing;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 fix round 3, last fix commit, Orchestrator item A, QA qa29, red first, unit layer. PurchasingAccess.HasAllSitesAsync and
/// PurchasingNotices.AllSiteHoldersAsync decide an ORGANIZATION-WIDE (all-sites) purchasing requirement through EffectiveAccess.Grants (own
/// and delegated merged), so a delegated all-sites purchasing grant satisfies it. Ruling RS (CSE-FR3-5): a delegation never satisfies an
/// all-sites requirement. Developer's contract: both decide through <c>EffectiveAccess.OwnSitesFor(key) is { AllSites: true }</c>.
/// Seams (disclosed): a fake IAccessEvaluator answering a constructed EffectiveAccess per user (the FixR2UnitTests / FixR4OwnGrantsUnitTests
/// seam; a real delegation only carries the approve verb, a constructed DelegatedGrant pins the rule for any verb). PurchasingNotices is
/// built with null db, notifier, PurchasingAccess and lookups; its cached active-user list (private field <c>_active</c>) is set by reflection
/// so no database is read. Every member used exists today, so this file compiles before the fix.
/// </summary>
public sealed class FixR6LastUnitTests
{
    private static readonly Guid SiteA = Guid.Parse("0190a000-0000-7000-8000-0000000006a1");

    private static SiteSet All() => new(true, new HashSet<Guid>());

    private static SiteSet At(params Guid[] sites) => new(false, new HashSet<Guid>(sites));

    private static DelegatedGrant Delegated(string key, SiteSet sites) => new(key, sites, Guid.NewGuid(), Guid.NewGuid(), "QA delegator");

    private static string Key(string action) => $"{Areas.Purchasing}.{action}";

    /// <summary>Answers a fixed EffectiveAccess per user (EffectiveAccess.None for anyone else).</summary>
    private sealed class FakeAccess(IReadOnlyDictionary<Guid, EffectiveAccess> answers) : IAccessEvaluator
    {
        public Task<EffectiveAccess> ForUserAsync(Guid userId, DateTimeOffset? at = null, CancellationToken ct = default) =>
            Task.FromResult(answers.TryGetValue(userId, out var a) ? a : EffectiveAccess.None);
    }

    private static ActorContext Person(Guid id) => new() { OrgId = Guid.NewGuid(), ActorId = id, ActorKind = ActorKind.User, ActorName = "QA person", Source = "test" };

    private static Task<bool> HasAllSitesAsync(EffectiveAccess access, string action)
    {
        var me = Guid.NewGuid();
        return new PurchasingAccess(Person(me), new FakeAccess(new Dictionary<Guid, EffectiveAccess> { [me] = access })).HasAllSitesAsync(action, CancellationToken.None);
    }

    // ================================================================================================ PurchasingAccess.HasAllSitesAsync

    [Fact] // item A (RED today: Grants merges the delegation, so the delegated all-sites purchasing.approve answers true): a delegation never satisfies an organization-wide purchasing requirement
    public async Task LAST_A_GivenOnlyDelegatedAllSitesPurchasingApprove_WhenHasAllSites_ThenFalse()
    {
        var access = new EffectiveAccess(new Dictionary<string, SiteSet>(), [Delegated(Key(Actions.Approve), All())]);

        Assert.False(await HasAllSitesAsync(access, Actions.Approve), "a delegated-only purchasing.approve on all sites is not the caller's own all-sites grant (ruling RS)");
    }

    [Fact] // item A (RED today, as above): the rule holds for any verb (a constructed delegated purchasing.edit on all sites)
    public async Task LAST_A_GivenOnlyDelegatedAllSitesPurchasingEdit_WhenHasAllSites_ThenFalse()
    {
        var access = new EffectiveAccess(new Dictionary<string, SiteSet>(), [Delegated(Key(Actions.Edit), All())]);

        Assert.False(await HasAllSitesAsync(access, Actions.Edit), "a delegated-only purchasing.edit on all sites is not the caller's own all-sites grant (ruling RS)");
    }

    [Fact] // item A (RED today: Grants unites own Site A with the delegated all sites into all sites): an own one-site grant is never widened to all sites by a delegation
    public async Task LAST_A_GivenOwnSiteAAndDelegatedAllSitesPurchasingApprove_WhenHasAllSites_ThenFalse()
    {
        var access = new EffectiveAccess(new Dictionary<string, SiteSet> { [Key(Actions.Approve)] = At(SiteA) }, [Delegated(Key(Actions.Approve), All())]);

        Assert.False(await HasAllSitesAsync(access, Actions.Approve), "own purchasing.approve at Site A plus a delegated all-sites grant is not all sites (ruling RS)");
    }

    [Fact] // item A sibling (green today and after): the caller's OWN all-sites grant satisfies the requirement
    public async Task LAST_A_GivenOwnAllSitesPurchasingEdit_WhenHasAllSites_ThenTrue()
    {
        var access = new EffectiveAccess(new Dictionary<string, SiteSet> { [Key(Actions.Edit)] = All() });

        Assert.True(await HasAllSitesAsync(access, Actions.Edit), "own purchasing.edit on all sites satisfies the organization-wide requirement");
    }

    // ================================================================================================ PurchasingNotices.AllSiteHoldersAsync

    /// <summary>
    /// PurchasingNotices over the given users (their access answered by the fake evaluator); the active-user cache <c>_active</c> is planted
    /// by reflection, so the null database is never read.
    /// </summary>
    private static async Task<IReadOnlyList<Guid>> AllSiteHoldersAsync(IReadOnlyDictionary<Guid, EffectiveAccess> users, params string[] actions)
    {
        var notices = new PurchasingNotices(null!, null!, new FakeAccess(users), null!, null!);
        var field = typeof(PurchasingNotices).GetField("_active", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.True(field is not null && field.FieldType == typeof(List<Guid>),
            "seam: PurchasingNotices keeps its active users in a private List<Guid>? _active (planted so no database is read): not found");
        field!.SetValue(notices, users.Keys.OrderBy(u => u).ToList());
        return await notices.AllSiteHoldersAsync(actions, CancellationToken.None);
    }

    [Fact] // item A (RED today: the delegated all-sites purchasing.approve holder is listed): only OWN all-sites holders receive the organization-wide vendor notice
    public async Task LAST_A_GivenOwnAndDelegatedAllSitesApproveHolders_WhenAllSiteHolders_ThenOnlyOwnHolderListed()
    {
        var own = Guid.Parse("0190a000-0000-7000-8000-0000000006b1");
        var delegatedOnly = Guid.Parse("0190a000-0000-7000-8000-0000000006b2");
        var users = new Dictionary<Guid, EffectiveAccess>
        {
            [own] = new(new Dictionary<string, SiteSet> { [Key(Actions.Approve)] = All() }),
            [delegatedOnly] = new(new Dictionary<string, SiteSet>(), [Delegated(Key(Actions.Approve), All())]),
        };

        var to = await AllSiteHoldersAsync(users, Actions.Approve);

        Assert.Contains(own, to);
        Assert.DoesNotContain(delegatedOnly, to);
    }

    [Fact] // item A (RED today, as above, for any verb and for own Site A widened by a delegation): neither a delegated-only purchasing.edit on all sites nor own Site A plus a delegated all-sites grant is an all-sites holder
    public async Task LAST_A_GivenDelegatedAllSitesEditAndWidenedSiteAHolders_WhenAllSiteHolders_ThenNeitherListed()
    {
        var delegatedOnly = Guid.Parse("0190a000-0000-7000-8000-0000000006c1");
        var widened = Guid.Parse("0190a000-0000-7000-8000-0000000006c2");
        var users = new Dictionary<Guid, EffectiveAccess>
        {
            [delegatedOnly] = new(new Dictionary<string, SiteSet>(), [Delegated(Key(Actions.Edit), All())]),
            [widened] = new(new Dictionary<string, SiteSet> { [Key(Actions.Edit)] = At(SiteA) }, [Delegated(Key(Actions.Edit), All())]),
        };

        var to = await AllSiteHoldersAsync(users, Actions.Edit, Actions.Approve);

        Assert.DoesNotContain(delegatedOnly, to);
        Assert.DoesNotContain(widened, to);
    }
}
