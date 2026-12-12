using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 15 R7 (FDA-33, FDA-35; spec Pack D R7 4.3, 4.5; RC8, Ruling R7-5): calls the registered failure and instrument observers in the
/// creating transaction, each inside its own savepoint. An observer that throws is rolled back to its savepoint (its rows and the locks it
/// took are released), the change tracker is put back as it was before the call (OR37-1: only the observer's entries go), and the failure is logged; the order, step or inspection that told it is
/// never blocked (D4). No pack is named here: the observers are the pack modules'.
/// </summary>
public sealed class WorkFailureObservers(AppDbContext db, IEnumerable<IWorkOrderFailureObserver> failures, IEnumerable<IStepInstrumentObserver> instruments,
    ILogger<WorkFailureObservers> log)
{
    public async Task FailureAsync(WorkOrderFailureEvent e, CancellationToken ct)
    {
        foreach (var o in failures) await InSavepointAsync(() => o.FailureAsync(e, ct), e.SourceKind, e.SourceId, ct);
    }

    public async Task InstrumentNamedAsync(StepInstrumentNamed e, CancellationToken ct)
    {
        foreach (var o in instruments) await InSavepointAsync(() => o.InstrumentNamedAsync(e, ct), WorkOrderFailureSources.Step, e.StepId, ct);
    }

    /// <summary>
    /// The observer call inside a savepoint of the request's transaction (without a transaction: a plain guarded call). Run 15 G4 (OR37-1): on a
    /// failure only the observer's work is undone: the tracker is snapshotted before the call; after the rollback to the savepoint what was
    /// tracked since is detached and every earlier entry (the caller's, saved or not) is put back as it was, so the caller's unsaved audit row,
    /// status event or step edit is never dropped (an observer's own save inside the savepoint flushed it, and the rollback undid that flush).
    /// </summary>
    private async Task InSavepointAsync(Func<Task> work, string sourceKind, Guid sourceId, CancellationToken ct)
    {
        await TrackerSnapshot.InObserverSavepointAsync(db, work, ex => log.LogWarning(ex,
            "An observer of {SourceKind} {SourceId} failed; rolled back to its savepoint, the work was saved", sourceKind, sourceId), ct);
    }
}
