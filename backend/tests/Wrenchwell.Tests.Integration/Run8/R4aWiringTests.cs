using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4a wiring (standing rule: a module nobody calls is not built). ONE test per new server module proving the RUNNING
/// app path reaches it. RED FIRST. Contract P10/P11 in <see cref="R8Push"/>.
/// - PushDispatchJob: the Worker's notification step (NotificationJobs.RunAsync, called by OrganizationJobs.RunCycleAsync)
///   delivers a due push through the provider - no direct job call in this test.
/// - IPushProvider / FakePushProvider: the API host's container resolves IPushProvider to the FakePushProvider and the
///   fixture's container (the Worker composition) does the same; PushDispatchJob resolves from a scope.
/// - Settings service and wipe commands: reached only through their HTTP routes in R4aDeviceSettingsTests /
///   R4aPushRegistrationSettingsTests / R4aWipeTests (the endpoint resolving the real service IS the wiring proof there).
/// - PushRegistrationPurgeJob: source-level wiring in Structural Run8RoundR4aTests (its run signature is the Developer's).
/// </summary>
public sealed class R4aWiringTests(TestDatabase fx)
{
    [Fact] // PLT-27-R8 / K8-46: the Worker's notification cycle (not a direct job call) sends a due push exactly once
    public async Task Wiring_GivenDuePush_WhenWorkerNotificationCycleRuns_ThenPushDispatched()
    {
        var o = await R2.OrgAsync(fx, "r8-push-wiring");
        await R8Push.EnablePushAsync(fx, o);
        var (u, _, _) = await R8Push.PushUserAsync(fx, o, "wr1");
        var n = await R8Push.NotifyAsync(fx, o.Org.OrgId, "work_order_emergency", u.Id);
        Assert.Single(await R8Push.PushRowsAsync(fx, o.Org.OrgId, n)); // detector: there is a due push row

        await fx.NotificationCycleAsync(o.Org.OrgId);
        Assert.Single(R8Push.SentFor(fx, n));
        Assert.StartsWith("sent|", (await R8Push.PushRowsAsync(fx, o.Org.OrgId, n)).Single(), StringComparison.Ordinal);
    }

    [Fact] // K8-53: both compositions (API host and Worker/fixture) resolve IPushProvider to the in-process FakePushProvider; PushDispatchJob resolves from a scope
    public async Task Wiring_GivenCompositions_WhenResolving_ThenFakeProviderAndDispatchJob()
    {
        var seam = R8Push.FindType("IPushProvider");
        var fake = R8Push.FindType("FakePushProvider");
        var job = R8Push.FindType("PushDispatchJob");
        Assert.True(seam is { IsInterface: true }, "IPushProvider interface exists (Notifications.Contracts)");
        Assert.NotNull(fake);
        Assert.NotNull(job);

        Assert.Equal(fake, fx.Api.Services.GetRequiredService(seam!).GetType());
        Assert.Equal(fake, fx.Services.GetRequiredService(seam!).GetType());
        Assert.Same(fx.Services.GetRequiredService(seam!), fx.Services.GetRequiredService(seam!)); // a singleton: what it records is visible to the tests
        await using var scope = fx.Services.CreateAsyncScope();
        Assert.NotNull(scope.ServiceProvider.GetService(job!));
    }
}
