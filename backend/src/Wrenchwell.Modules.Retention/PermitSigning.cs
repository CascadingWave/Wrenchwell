using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 9 R5 (PEN-34-AC5, D15): a permit signer slot is signed on the R3 record signature path. The caller (the permit service) has locked the
/// permit and checked the slot order, the one-signature-per-slot rule and separation of duties; this port runs the one signing ceremony (a
/// person; a Part 11 style signing with the password and the second factor at each slot, fork K667), stores the canonical content with its
/// hash in app.record_signature (subject kind work_order_permit, the slot number) in the caller's transaction, stamps the session's first
/// signing and audits records.signature.signed. A failed ceremony stores nothing and is audited by the ceremony in a unit of its own.
/// </summary>
public sealed class PermitSignaturePort(AppDbContext db, IAuditWriter audit, IClock clock, IActorContext actor, RecordSigningCore core,
    Wrenchwell.Modules.Config.Contracts.RegulatedRecordsPack regulatedRecords, IPolicyAckGate policyAcks, RecordsSideEffects side, Part11SignerChecks part11Checks) : IPermitSignaturePort
{
    public const string RecordTypeCode = "work_order_permit";

    public async Task<PermitSignatureResult> SignSlotAsync(Guid permitId, int slotNo, string meaning, Guid siteId, string? password, string? secondFactorCode,
        JsonElement content, int recordVersion, CancellationToken ct)
    {
        HumanSigner.Ensure(actor.ActorKind);
        // Run 15 R4 (REC-48, PD19, F1670): a permit slot is signed at the Part 11 style level: with the regulated records pack on at the site, the
        // written policy's revision in force must be acknowledged first (409 policy_ack_required, one records.signature.refused row in its own unit,
        // required, F1620); checked before the ceremony so no credential attempt is spent
        if (await policyAcks.RefusalAsync(actor.ActorId, siteId, PackSignatureLevels.Part11, ct) is { } policyRefusal)
        {
            await side.AuditRequiredAsync(new AuditEntry(RecordSigningEvents.Refused, SignatureEntityTypes.Permit, permitId, null,
                new { work_order_permit_id = permitId, slot_no = slotNo, code = policyRefusal.Code, level = PackSignatureLevels.Part11, actor_kind = ActorKinds.ToDb(actor.ActorKind) }, null,
                SiteId: siteId), ct);
            throw policyRefusal;
        }

        var checkedBy = await CeremonyAsync(permitId, slotNo, siteId, password, secondFactorCode, ct);
        HumanSigner.Ensure(actor.ActorKind);
        var signature = new RecordSignature
        {
            // Run 15 R1 (REC-02, REC-05, RC13): a core subject: the regulated records version while that pack is on at the site; the slot meaning's label
            MeaningLabel = await SignatureSnapshots.MeaningLabelAsync(db, meaning, ct),
            ContentVersionId = await SignatureSnapshots.CoreVersionAsync(db, siteId, await regulatedRecords.IsOnAsync(siteId, ct), clock.UtcNow, ct),
            // Run 9 Gate 4 S7: record_version is the permit's row version the signer signed (it was compared under the permit lock), not a constant
            Id = Ids.New(), PackRecordId = null, SubjectKind = R5Values.SubjectWorkOrderPermit, WorkOrderPermitId = permitId, SlotNo = slotNo, RecordVersion = recordVersion,
            SignerUserId = checkedBy.Result.SignerUserId, SignerNamePrinted = checkedBy.Result.SignerName, Meaning = meaning, SignedAt = await DbClock.NowAsync(db, ct), Level = checkedBy.Result.Level,
            AuthMethod = checkedBy.Result.AuthMethod, RecordHash = SignaturePolicy.RecordHash(content), HashAlg = Run9RecordValues.HashAlg, SignedContent = content.GetRawText(),
            ActorKind = Run9RecordValues.HumanActor, SessionId = checkedBy.Result.SessionId,
        };
        db.Add(signature);
        await db.SaveChangesAsync(ct);
        await core.MarkFirstSignedAsync(checkedBy.Session.Id, checkedBy.Result.AuthMethod, ct);
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.Signed, PackRecordEntityTypes.Signature, signature.Id, null,
            new
            {
                work_order_permit_id = permitId, slot_no = slotNo, record_version = recordVersion, signer_user_id = signature.SignerUserId, meaning, level = signature.Level,
                meaning_label = signature.MeaningLabel, content_version = await RecordSigningCore.ContentVersionAuditAsync(db, signature.ContentVersionId, ct),
                auth_method = signature.AuthMethod, session_id = signature.SessionId, hash_alg = signature.HashAlg, record_hash = Convert.ToHexStringLower(signature.RecordHash),
            }, null, SiteId: siteId, Signature: RecordSigningCore.AuditFields(signature)), ct);
        return new PermitSignatureResult(signature.Id, signature.SignerUserId, signature.SignerNamePrinted, signature.SignedAt, signature.Level, signature.AuthMethod); // K740: the stored (database) time
    }

    public async Task VerifyFactorsAsync(Guid permitId, Guid siteId, string? password, string? secondFactorCode, CancellationToken ct) =>
        await CeremonyAsync(permitId, null, siteId, password, secondFactorCode, ct);

    private async Task<RecordSigningCore.Checked> CeremonyAsync(Guid permitId, int? slotNo, Guid siteId, string? password, string? code, CancellationToken ct)
    {
        HumanSigner.Ensure(actor.ActorKind);
        // Run 15 G4 (CSE-1; PD13, PD14): the one shared signer check (identity attestation backstop, external signer) before the ceremony, its
        // refusal with one required records.signature.refused row in its own unit (F1620); never a failed attempt
        try
        {
            await part11Checks.EnsureSignerAsync(PackSignatureLevels.Part11, siteId, ct);
        }
        catch (CodedException refusal)
        {
            await side.AuditRequiredAsync(new AuditEntry(RecordSigningEvents.Refused, SignatureEntityTypes.Permit, permitId, null,
                new { work_order_permit_id = permitId, slot_no = slotNo, code = refusal.Code, level = PackSignatureLevels.Part11, actor_kind = ActorKinds.ToDb(actor.ActorKind) }, null,
                SiteId: siteId), ct);
            throw;
        }

        var type = await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(t => t.Code == RecordTypeCode, ct)
                   ?? throw new InvalidOperationException("The work_order_permit record type is not registered.");
        var session = await core.SessionAsync(ct);
        var siteToday = await R5Reads.LocalDateAsync(db, siteId, clock.UtcNow, ct);
        return await core.VerifyAsync(type.Id, PackSignatureLevels.Part11, SignatureEntityTypes.Permit, permitId, siteId, siteToday, password, code, session, ct);
    }
}
