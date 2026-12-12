using System.Reflection;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Imports;
using Wrenchwell.Modules.Locations;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 review fix round 2 (QA qa13, red first), unit layer. Item 31 (MEDIUM, roles, RS): FirstStepsService.GetAsync and
/// LocationExport.ExportSitesAsync read EffectiveAccess.Grants, which includes DELEGATED grants, where AllSitesFilter reads OwnGrants. A real
/// delegation only ever carries {area}.approve (AccessEvaluator), so imports.administer and locations.export cannot be delegated through
/// HTTP; the rule is pinned here with a fake IAccessEvaluator answering an EffectiveAccess whose only grant of the verb is delegated.
/// Seams: FirstStepsService(db, actor, access, clock) refuses with ForbiddenException BEFORE any database read; LocationExport's private
/// ExportSitesAsync(CancellationToken) answers the caller's export sites (null = every site), read by reflection.
/// </summary>
public sealed class FixR2UnitTests
{
    private static readonly Guid SiteA = Guid.Parse("0190a000-0000-7000-8000-00000000000a");

    private sealed class FakeAccess(EffectiveAccess answer) : IAccessEvaluator
    {
        public Task<EffectiveAccess> ForUserAsync(Guid userId, DateTimeOffset? at = null, CancellationToken ct = default) => Task.FromResult(answer);
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 11, 11, 12, 0, 0, TimeSpan.Zero);
    }

    private static ActorContext Person() => new() { OrgId = Guid.NewGuid(), ActorId = Guid.NewGuid(), ActorKind = ActorKind.User, ActorName = "QA person", Source = "test" };

    private static SiteSet All() => new(true, new HashSet<Guid>());

    private static SiteSet At(params Guid[] sites) => new(false, new HashSet<Guid>(sites));

    private static DelegatedGrant Delegated(string key, SiteSet sites) => new(key, sites, Guid.NewGuid(), Guid.NewGuid(), "QA delegator");

    // ================================================================================================ FirstStepsService

    [Fact] // fix item 31 (RED today: the delegated imports.administer on all sites passes the gate and the service goes on to the database, a NullReferenceException here)
    public async Task FIX2_31_GivenImportsAdministerOnlyThroughDelegation_WhenFirstStepsRead_ThenForbidden()
    {
        // Developer, fix round 3 FR-R7-4 (disclosed amendment): the one rule counts a delegation only for the verb it delegates, so the
        // delegated grant here is another verb of the area (imports.approve); it must never pass the imports.administer gate
        var access = new EffectiveAccess(new Dictionary<string, SiteSet>(), [Delegated("imports.approve", All())]);
        var svc = new FirstStepsService(null!, Person(), new FakeAccess(access), new FixedClock());

        var ex = await Record.ExceptionAsync(() => svc.GetAsync());

        Assert.True(ex is ForbiddenException, $"a delegated-only imports.administer is not the caller's own all-sites grant: expected ForbiddenException, got {ex?.GetType().Name ?? "no exception"}: {ex?.Message}");
    }

    [Fact] // fix item 31 sibling: the caller's OWN imports.administer on all sites passes the gate (the service then reads the database: null here, so any exception but ForbiddenException)
    public async Task FIX2_31_GivenOwnImportsAdministerOnAllSites_WhenFirstStepsRead_ThenGatePasses()
    {
        var access = new EffectiveAccess(new Dictionary<string, SiteSet> { ["imports.administer"] = All() });
        var svc = new FirstStepsService(null!, Person(), new FakeAccess(access), new FixedClock());

        var ex = await Record.ExceptionAsync(() => svc.GetAsync());

        Assert.False(ex is ForbiddenException, "the own all-sites grant is not refused: " + ex?.Message);
    }

    // ================================================================================================ LocationExport.ExportSitesAsync

    private static async Task<IReadOnlyCollection<Guid>?> ExportSitesAsync(EffectiveAccess access)
    {
        var export = new LocationExport(null!, Person(), new FakeAccess(access), null!, null!);
        var m = typeof(LocationExport).GetMethod("ExportSitesAsync", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(CancellationToken)])
                ?? throw new InvalidOperationException("seam: LocationExport.ExportSitesAsync(CancellationToken) not found");
        return await (Task<IReadOnlyCollection<Guid>?>)m.Invoke(export, [CancellationToken.None])!;
    }

    [Fact] // fix item 31 (RED today: a delegated locations.export on all sites plus own locations.view at Site A answers Site A; without an own export grant the export sites are none)
    public async Task FIX2_31_GivenLocationsExportOnlyThroughDelegation_WhenExportSitesRead_ThenNoSite()
    {
        // Developer, fix round 3 FR-R7-4 (disclosed amendment): a delegation of another verb (locations.approve) never widens the export sites
        var access = new EffectiveAccess(new Dictionary<string, SiteSet> { ["locations.view"] = At(SiteA) }, [Delegated("locations.approve", All())]);

        var sites = await ExportSitesAsync(access);

        Assert.True(sites is not null && sites.Count == 0, $"a delegated-only export grant does not widen the export sites: expected none, got {(sites is null ? "every site" : string.Join(",", sites))}");
    }

    [Fact] // fix item 31 sibling: own locations.export and locations.view at Site A answer Site A
    public async Task FIX2_31_GivenOwnLocationsExportAtSiteA_WhenExportSitesRead_ThenSiteA()
    {
        var access = new EffectiveAccess(new Dictionary<string, SiteSet> { ["locations.view"] = At(SiteA), ["locations.export"] = At(SiteA) });

        var sites = await ExportSitesAsync(access);

        Assert.NotNull(sites);
        Assert.Equal([SiteA], sites!.ToArray());
    }
}
