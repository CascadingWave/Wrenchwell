using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13 R2 (FL8; contract 8; FLT-23 AC3, FLT-24 AC2 to AC4, FLT-31 AC3): the signer's own PIN on a pack record signature. A slot rule allows a
/// PIN only when its pack data says allow_pin (a PIN sent for any other slot is 422 pin_not_allowed). On a slot that allows it, a shared-device
/// session (a badge sign-in) must send the signer's own badge PIN on every signature (403 pin_required, 403 pin_invalid); a personal session
/// confirms without one (a PIN it sends is checked the same way). The PIN is checked against the signer's own badge in a unit of work of its
/// own, so a wrong PIN counts toward the badge lockout even though the signature is refused; the caller verifies BEFORE it writes anything.
/// </summary>
public sealed class PackPinSigning(AppDbContext db, IActorContext actor, RecordsSideEffects side, ISigningPreCheck preCheck)
{
    /// <summary>Whether the slot rule <paramref name="slotNo"/> of the type allows a PIN (signature_slot_rules[].allow_pin of the content in force at the site).</summary>
    public async Task<bool> AllowPinAsync(RecordType type, int slotNo, Guid siteId, CancellationToken ct)
    {
        if (type.PackCode is not { } pack) return false;
        var content = await PackSettingReads.ContentAsync(db, pack, siteId, ct);
        return content?["signature_slot_rules"] is JsonArray rules
               && rules.OfType<JsonObject>().Any(r => (string?)r["record_type"] == type.Code && (int?)r["slot_no"] == slotNo && r["allow_pin"] is JsonValue v && v.TryGetValue<bool>(out var b) && b);
    }

    /// <summary>
    /// The PIN ceremony of a slot that allows a PIN at the simple level, or null when the ordinary ceremony applies (a personal session confirming
    /// without a PIN, or a level above simple). Throws 422 pin_not_allowed, 403 pin_required or 403 pin_invalid.
    /// </summary>
    /// <remarks>
    /// Run 15 G4 (CSE-2): a slot that allows a PIN runs the ceremony's common pre-check first (<see cref="ISigningPreCheck"/>: an open signing
    /// lock 403 signature_disabled_pending_reset, a credential block 403 signature_credential_reset_pending), before any PIN is checked, so a PIN
    /// never signs past a lock or a recalled credential; the caller writes the required refusal row.
    /// </remarks>
    public async Task<RecordSigningCore.Checked?> VerifyAsync(bool allowPin, string level, string? pin, (SigningSession Session, bool Shared) session, Guid siteId,
        CancellationToken ct)
    {
        var given = string.IsNullOrWhiteSpace(pin) ? null : pin.Trim();
        if (!allowPin)
        {
            if (given is not null) throw new CodedException(422, PackPinCodes.PinNotAllowed, "This signature is not given with a PIN. Sign it as the screen asks.");
            return null;
        }

        await preCheck.EnsureMaySignAsync(actor.ActorId, siteId, ct);

        if (level != PackSignatureLevels.Simple) return null;
        if (given is null)
        {
            if (session.Shared) throw new CodedException(403, PackPinCodes.PinRequired, "This is a shared device: enter your own PIN to sign.");
            return null;
        }

        var outcome = BadgePinOutcome.Invalid;
        var me = actor.ActorId;
        await side.RunAsync(async sp => outcome = await sp.GetRequiredService<IBadgePinCheck>().CheckAsync(me, given, ct), ct);
        if (outcome != BadgePinOutcome.Valid)
        {
            throw new CodedException(403, PackPinCodes.PinInvalid, outcome == BadgePinOutcome.Locked
                ? "Your badge is locked after too many wrong PINs. " + PackPinCodes.AskAdministrator + "."
                : "The PIN is not right. Enter your own PIN.");
        }

        var name = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == me).Select(u => u.FullName).SingleAsync(ct);
        var result = new SigningCeremonyResult(PackSignatureLevels.Simple, SignatureAuthMethods.Pin, session.Shared ? DeviceClasses.Shared : DeviceClasses.Personal, me, name,
            session.Session.Id);
        return new RecordSigningCore.Checked(result, session.Session, session.Shared);
    }

    /// <summary>A signature refusal row (ids and the code only, never the PIN typed) in a unit of its own (records.signature.refused).</summary>
    /// <remarks>Run 15 G4 (CSE-2, F1620): a signing refusal row is required (a refusal whose row cannot be written is a 500).</remarks>
    public Task RefusedAsync(Guid recordId, string? typeCode, string code, Guid? siteId, CancellationToken ct) =>
        side.AuditRequiredAsync(new AuditEntry(RecordSigningEvents.Refused, PackRecordEntityTypes.Record, recordId, null,
            new { pack_record_id = recordId, record_type = typeCode, slot_no = (int?)null, code, actor_kind = ActorKinds.ToDb(actor.ActorKind), signer_user_id = actor.ActorId },
            null, SiteId: siteId), ct);
}
