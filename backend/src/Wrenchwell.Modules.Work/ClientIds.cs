using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 8 MR8-10 (D10, R8-13): shared checks of a client-supplied record id on the execution create routes. The idiom is
/// WorkOrderCreation (spec 2.5): a non-v7 id is 422 invalid_id; the same id with the same payload replays the original;
/// a different payload (or a record the caller cannot see) is 422 client_id_conflict with no detail; the id never
/// authorizes anything.
/// </summary>
public static class ClientIds
{
    public static void EnsureV7(Guid? id)
    {
        if (id is { } v && !Ids.IsVersion7(v))
        {
            throw new CodedException(422, ExecutionCodes.InvalidId, "The id must be a version 7 UUID.");
        }
    }

    public static CodedException Conflict(string what) =>
        new(422, ExecutionCodes.ClientIdConflict, $"This id was already used for a different {what}.");

    /// <summary>
    /// Replay-compare equality for instants: PostgreSQL stores microseconds while DateTimeOffset carries 100 ns ticks,
    /// so a byte-identical replay reads back an instant up to 1 µs away. Equality within 1 ms is the same payload.
    /// </summary>
    public static bool SameInstant(DateTimeOffset stored, DateTimeOffset requested) =>
        (stored - requested.ToUniversalTime()).Duration() < TimeSpan.FromMilliseconds(1);
}
