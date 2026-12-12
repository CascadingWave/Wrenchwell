using Wrenchwell.Modules.Scheduling.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 4 R4 (spec 12, Addendum D12/D22, fork K51): the parts port until Run 5 (inventory) exists. Registered as a singleton like
/// NoScheduleFreezePoint; every call completes and does nothing (no reservation, no audit, no notification, no outside call).
/// </summary>
public sealed class NoPmPartsEvents : IPmPartsEvents
{
    public Task PartsPlannedAsync(PartsPlanned e, CancellationToken ct = default) => Task.CompletedTask;

    public Task PmSuspendedAsync(PmInstancesChanged e, CancellationToken ct = default) => Task.CompletedTask;

    public Task PmRetiredAsync(PmInstancesChanged e, CancellationToken ct = default) => Task.CompletedTask;

    public Task PmRescheduledAsync(PmRescheduled e, CancellationToken ct = default) => Task.CompletedTask;

    public Task OrderReleasedAsync(PmOrderReleased e, CancellationToken ct = default) => Task.CompletedTask;
}
