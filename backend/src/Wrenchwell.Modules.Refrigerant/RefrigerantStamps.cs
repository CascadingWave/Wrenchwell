using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R6 (REF-60 to REF-63; spec 2.6; RC10, F1317): the refrigerant module's adapter over THE one certification stamper
/// (<see cref="ICertificationStamper"/>, Identity): the pack-own rows (transactions, their reversals and corrections, cylinder events) are
/// stamped once, in the posting transaction, as at the occurred-at instant of the work at the row's site. The R1 stub is gone (R6 swaps it,
/// F1317); rows stamped by the stub keep their basis_current flags (never rewritten, spec 2.6). Column mapping: performer_cert = the canonical
/// stamp, supervisor_cert = the stamp's supervisor object alone (null when none named), stamp_flags = the stamp's flags. Never blocks: a person
/// unknown to the organization is the stamper's unknown 404; any other failure is the stamper's stamp_unavailable.
/// </summary>
public sealed class RefrigerantStamps(AppDbContext db, ICertificationStamper stamper, RefrigerantPackIdentity pack)
{
    /// <summary>The record kinds this module stamps (the stamp's RecordKind).</summary>
    public const string KindTransaction = "refrigerant_transaction";
    public const string KindCylinderEvent = "refrigerant_cylinder_event";

    /// <summary>The stamp columns of a pack-own row and the answer's stampWarnings.</summary>
    public sealed record Columns(Guid? PerformerUserId, string? PerformerName, string PerformerCert, Guid? SupervisorUserId, string? SupervisorCert, List<string> Flags,
        IReadOnlyList<RefrigerantStampWarning> Warnings);

    /// <summary>
    /// Stamps the work of <paramref name="performerUserId"/> (null: an external performer named <paramref name="externalName"/>, a contractor)
    /// with <paramref name="supervisorUserId"/> as at <paramref name="occurredAt"/> at <paramref name="siteId"/> (the asset feeds the type match).
    /// </summary>
    public async Task<Columns> StampAsync(Guid? performerUserId, string? externalName, Guid? supervisorUserId, DateTimeOffset occurredAt, Guid siteId, string recordKind,
        Guid? assetId, CancellationToken ct = default)
    {
        var s = await stamper.StampAsync(new CertificationStampRequest(performerUserId, supervisorUserId, occurredAt, siteId, recordKind, null, assetId, PackCode: pack.PackCode), ct);
        var name = performerUserId is null ? externalName : s.PerformerName;
        if (performerUserId is { } id && name is null) name = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == id).Select(u => u.FullName).SingleOrDefaultAsync(ct);
        if (name is { Length: > 200 }) name = name[..200];
        if (name is { Length: < 3 }) name = null; // the column takes 3 to 200 characters; the user id carries the person
        return new Columns(performerUserId, name, s.Json, s.SupervisorUserId ?? supervisorUserId, s.SupervisorJson, [.. s.Flags],
            [.. s.Warnings.Select(w => new RefrigerantStampWarning(w.Code, w.Message, w.UserId))]);
    }

    /// <summary>The person a post names must exist in the organization (else the unknown 404, the same body for another organization's id).</summary>
    public async Task EnsurePersonAsync(Guid userId, CancellationToken ct = default)
    {
        if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == userId, ct)) throw new NotFoundException("User");
    }
}
