using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 15 R3 (REC-33, PD12, SA16): the signing lock guard of the one signing service, beside the PIN suspension. Every entry point of the
/// ceremony (step signature, closeout signatures, the record ceremony) asks it first; an open app.signing_lock row of the person refuses every
/// signature at any level with 403 signature_disabled_pending_reset. Not pack-gated (switching the pack off never bypasses it). Only an applied
/// signing_unlock credential request clears a lock; break-glass never does.
/// </summary>
public static class SigningLockGuard
{
    /// <summary>The id of the person's open lock, or null.</summary>
    public static async Task<Guid?> OpenLockAsync(AppDbContext db, Guid userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await db.Set<SigningLock>().AsNoTracking().Where(l => l.UserId == userId && l.ClearedAt == null).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
    }
}
