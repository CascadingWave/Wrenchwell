namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 4 R4 (K48): the cancel cause of a PM order cancelled by a Scheduling decision (retire "cancel" = retired_cancelled), handed to the
/// completion listener that cancels the cycle in the order's own cancel step (the cause is written in the same UPDATE as the outcome;
/// a cancelled cycle is frozen afterwards). Scoped: one request or job unit of work. An order without a registered cause is order_cancelled.
/// </summary>
public sealed class PmCycleCauseScope
{
    private readonly Dictionary<Guid, string> _causes = [];

    internal void Set(Guid workOrderId, string cause) => _causes[workOrderId] = cause;

    internal string? Take(Guid workOrderId) => _causes.Remove(workOrderId, out var cause) ? cause : null;
}
