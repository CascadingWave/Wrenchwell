using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Healthcare;

/// <summary>
/// Gate 4 fix (CSE-1, RS): the record scope of the healthcare area's own reads (the impairment routes, the board and history, and the pack's
/// report row sources).
/// - A person holding an external_read account sees NOTHING of the healthcare area: their scoped record types and record dates are applied by
///   the generic pack-records path only, so the area never answers outside that scope (an impairment reads as an unknown id, a list is empty).
/// - A staff user's visibility rules apply: a record type hidden from them is hidden here too.
/// A system job is not narrowed.
/// </summary>
public sealed class HealthcareTypeScope(AppDbContext db, IActorContext actor, IRecordVisibility visibility)
{
    private bool? _external;
    private IReadOnlySet<string>? _hidden;

    /// <summary>True when the caller holds an external_read account (any state: an expired account is never a way back in).</summary>
    public async Task<bool> IsExternalAsync(CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind) || actor.ActorKind != ActorKind.User) return false;
        return _external ??= await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId && a.Kind == "external_read", ct);
    }

    /// <summary>True when the caller may not read records of <paramref name="typeCode"/> through the healthcare area.</summary>
    public async Task<bool> HidesAsync(string typeCode, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return false;
        if (await IsExternalAsync(ct)) return true;
        if (actor.ActorKind != ActorKind.User) return false;
        _hidden ??= await visibility.HiddenTypesForAsync(actor.ActorId, ct);
        return _hidden.Contains(typeCode);
    }
}
