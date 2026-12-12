using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Wrenchwell.Data;

/// <summary>
/// Run 15 G4 (CR2-1; moved here for OR37-1, the orchestrator's R3-R7 review finding 1): the tracked entries of a moment (state, current and
/// original values, modified properties), taken before an observer runs inside a savepoint, to put back after the savepoint is rolled back.
/// Only the observer's work is undone: what was tracked since is detached, and every earlier entry (the caller's own, saved or not) gets its
/// snapshot state and values back, so a caller's unsaved audit row, status event or edit is saved by the caller's next save as before.
/// </summary>
public sealed class TrackerSnapshot
{
    private sealed record Item(object Entity, EntityState State, PropertyValues Current, PropertyValues Original, HashSet<string> Modified);

    private readonly List<Item> items = [];
    private readonly HashSet<object> entities = new(ReferenceEqualityComparer.Instance);

    public static TrackerSnapshot Take(DbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        var s = new TrackerSnapshot();
        foreach (var e in db.ChangeTracker.Entries().ToList()) // Entries() detects changes first, so the states are current
        {
            s.entities.Add(e.Entity);
            s.items.Add(new Item(e.Entity, e.State, e.CurrentValues.Clone(), e.OriginalValues.Clone(),
                e.State == EntityState.Modified ? [.. e.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name)] : []));
        }

        return s;
    }

    /// <summary>
    /// Run 15 G4 (OR37-1): one observer call inside a savepoint of the ambient transaction (without one: a plain guarded call). On a failure
    /// (not a cancellation) the savepoint is rolled back, the tracker restored (only the observer's work goes) and <paramref name="failed"/> is
    /// told; the caller's work is never blocked. Used by the work-order and inspection failure observers.
    /// </summary>
    public static async Task InObserverSavepointAsync(DbContext db, Func<Task> work, Action<Exception> failed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(failed);
        var tx = db.Database.CurrentTransaction;
        var point = "ww_observer_" + Guid.NewGuid().ToString("N");
        var before = Take(db);
        if (tx is not null) await tx.CreateSavepointAsync(point, ct);
        try
        {
            await work();
            if (tx is not null) await tx.ReleaseSavepointAsync(point, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(point, CancellationToken.None);
            before.Restore(db, rolledBack: tx is not null);
            failed(ex);
        }
    }

    /// <summary>Detaches what was tracked since; with <paramref name="rolledBack"/>, puts every earlier entry back as it was.</summary>
    public void Restore(DbContext db, bool rolledBack)
    {
        ArgumentNullException.ThrowIfNull(db);
        foreach (var entry in db.ChangeTracker.Entries().Where(x => !entities.Contains(x.Entity)).ToList()) entry.State = EntityState.Detached;
        if (!rolledBack) return;
        foreach (var i in items)
        {
            var e = db.Entry(i.Entity);
            // OR37-1: the state first, then the values: moving a Modified entry to Unchanged reverts its modified properties to their original
            // values, so setting the state after the values would throw away a caller's unsaved edit
            e.State = i.State == EntityState.Modified ? EntityState.Unchanged : i.State;
            e.OriginalValues.SetValues(i.Original);
            e.CurrentValues.SetValues(i.Current);
            if (i.State == EntityState.Modified)
                foreach (var p in e.Properties.Where(p => i.Modified.Contains(p.Metadata.Name))) p.IsModified = true;
        }
    }
}
