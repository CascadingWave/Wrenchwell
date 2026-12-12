using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The one signing service (Run 3 R4b: WOM-25, WOM-51; Functional Spec Checklists v1 sections 10 and 10.1 SG1, SG3; ruling D9;
/// contract F61-F64). Only a person signs (a service account, import or job is refused). The level and device rules of D9
/// decide what is asked: simple on a personal device = confirm; simple on a shared device = a fresh password or the person's
/// own PIN for every signature; Part-11-style (signature.part11_enabled) = password AND authenticator code at each signing.
/// The signer's printed name and the meaning are snapshots; record_hash is the SHA-256 of the canonical JSON of the subject
/// content as signed, which is how "Record changed after signing" is detected later. Signing a checklist signature step records
/// the step in the same transaction. A wrong credential is audited (workorders.signature.attempt_failed) and counted: after
/// the rule count within the rule window the person waits (429 with Retry-After) - never an account lock - and the
/// organization's administrators are told at the rule threshold or above (signature.failures); a wrong PIN counts no badge (no
/// badge is presented here, F164), and attempts of one person are serialized (CSE-8, F150). The service never logs or audits
/// what was typed.
/// </summary>
public sealed class SignatureService(
    AppDbContext db,
    IAuditWriter audit,
    WorkAccess access,
    IActorContext actor,
    IClock clock,
    WorkOrderService orders,
    WorkOrderNotices notices,
    ISignatureStepUp stepUp,
    RuleLookup rules,
    WorkSideEffects side,
    ILogger<SignatureService> log,
    IQualificationGate qualifications,
    Wrenchwell.Modules.Config.Contracts.RegulatedRecordsPack regulatedRecords,
    Wrenchwell.Modules.Retention.Contracts.IPolicyAckGate policyAcks,
    ISigningDeviceCheck devices,
    Wrenchwell.Modules.Retention.Contracts.IPart11SignerChecks signerChecks,
    ISigningPreCheck preCheck) : ISigningCeremony
{
    private const int Conflict = 409;
    private const int Unprocessable = 422;
    private const int Forbidden = 403;
    private const int TooMany = 429;
    private const long TicksPerMicrosecond = 10;
    private const string Entity = "Signature";
    private const string StepEntity = "Step";
    private const int DeviceIdMax = 200; // app.signature.device_id length (M038)
    private const int QualificationAckReasonMax = 1000; // Run 9 R4 (PEN-30-AC3): the stored qualification warning reason length

    // ------------------------------------------------------------------------------------------------ SG1 sign

    public async Task<(SignatureView View, bool Replayed)> SignAsync(SignRequest req, CancellationToken ct = default)
    {
        ClientIds.EnsureV7(req.Id);
        HumanSigner.Ensure(actor.ActorKind);
        // Run 15 R1 (REC-13, spec Pack D R1 4.10): a person acting through a refused source (an import, a rule, a sync replay, an AI hook or a
        // system path under a person's id) never signs: 403 signature_human_only, one refusal row in its own unit, no signature row
        if (RegulatedActorGuard.IsRefusedSource(actor.Source)) await RefuseSourceAsync(req.SubjectType?.Trim(), req.SubjectId, null, ct);
        var type = req.SubjectType?.Trim();
        if (string.IsNullOrEmpty(type) || !SignatureValues.SubjectTypes.Contains(type)) throw new ValidationException("subjectType", "Choose what is being signed.");
        if (req.SubjectId is not { } subjectId) throw new ValidationException("subjectId", "Say which record is being signed.");
        if (type != SignatureValues.SubjectWorkOrderStep) await RefuseNotExpectedAsync(type, subjectId, ct);

        var step = await db.Set<WorkOrderStep>().SingleOrDefaultAsync(s => s.Id == subjectId, ct) ?? throw new NotFoundException(StepEntity);
        var w = await orders.VisibleOrderAsync(step.WorkOrderId, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Sign, w.SiteId, "You cannot sign work order records at this site.", ct);
        await EnsureHolderAsync(w, ct);
        if (step.StepType != ChecklistStepTypes.Signature) throw new CodedException(Conflict, SignatureCodes.NotExpected, "This step is not a signature step.");
        if (StepResultRules.SignRefusal(w.Status, step.BeforeStart) is { } refusal)
        {
            throw new CodedException(Conflict, refusal, refusal == ChecklistCodes.StepLocked
                ? "The work is completed; the step can no longer be signed."
                : "Start the work order before signing its steps.");
        }

        // Run 8 MR8-10: a retry after a lost response replays the caller's own signature instead of 409 already_signed
        if (req.Id is { } clientId && await db.Set<Signature>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == clientId, ct) is { } prior)
        {
            // the MEANING is part of the payload: the same id with a different meaning is a different signature (422)
            var same = prior.SubjectType == type && prior.SubjectId == subjectId && prior.SignerUserId == actor.ActorId
                       && (string.IsNullOrWhiteSpace(req.Meaning) || string.Equals(prior.MeaningLabel, req.Meaning, StringComparison.OrdinalIgnoreCase));
            if (same) return (await GetAsync(prior.Id, ct), true);
            throw ClientIds.Conflict("signature");
        }

        if (step.Result != StepResults.Pending || step.SignatureId is not null) throw new CodedException(Conflict, SignatureCodes.AlreadySigned, "This step is already signed.");
        // Run 4 R1b CO-3 (CSE-12, fork K24, RS): the signer role of a step signature is set by the server (the person completing the step);
        // a client value is ignored, and a claimed role the person cannot hold is refused and audited (never the credential)
        var claimed = req.SignerRole?.Trim();
        if (!string.IsNullOrEmpty(claimed) && !await access.MayHoldSignerRoleAsync(claimed, w.SiteId, ct))
        {
            var who = actor.ActorId;
            await side.RunAsync(sp => sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(SignatureEvents.AttemptFailed, SignatureValues.SubjectWorkOrderStep, step.Id, null,
                new { work_order_id = w.Id, step_id = step.Id, signer_user_id = who, code = SignatureCodes.RoleNotHeld, claimed_role = SignatureValues.SignerRoles.Contains(claimed) ? claimed : "unknown" },
                "Signer role refused", SiteId: w.SiteId), ct), ct);
            throw new CodedException(Forbidden, SignatureCodes.RoleNotHeld, "You cannot sign in that role. Step signatures are recorded as the person completing the step.");
        }

        var role = SignatureValues.RoleCompleter;
        var meaning = await MeaningAsync(step.MeaningId, req.Meaning, ct) ?? throw new ValidationException("meaning", "Choose the meaning of the signature from the list.");
        // Run 9 R4 (PEN-30-AC3, K527): the order's required qualifications at signing (the template's types and the requirement rows); a gap warns
        // until a reason is given, a block row refuses; re-evaluated in this transaction
        var required = await qualifications.ForWorkOrderAsync(w.Id, QualificationScopes.AtSigning, ct);
        // Run 15 R6 (F1695): an acknowledged warning is recorded only after the signature lands (below), never before the ceremony or a refusal row
        var qualificationOverride = await qualifications.CheckSigningDeferredAsync(actor.ActorId, required, Trimmed(req.QualificationAckReason, QualificationAckReasonMax),
            SignatureValues.SubjectWorkOrderStep, step.Id, w.SiteId, ct);

        var me = actor.ActorId;
        await EnsureNotExternalAsync(ct); // Run 9 Gate 4 S6: an external (sign-only or read) account never signs a work order record
        var policy = await PolicyOfAsync(type, w.SiteId, ct);
        await EnsureR2SigningAsync(policy.Level, type, step.Id, w.Id, w.SiteId, ct); // Run 15 R2 (REC-15, REC-18, REC-20)
        // Run 9 Gate 4 S2 (K743(b), K757): a body carrying a device attestation IS an offline capture. The attestation is checked first (a Part 11
        // tenant 422, a device that is not the session's own active device 403: a PIN-only signing of a Part 11 record stays refused), then the
        // offline rules of every offline capture apply (never on a shared or workstation device 403, the first signing of a session online 409)
        string? offlineMethod = req.DeviceAttestation is { } attestation ? await ResolveOfflineMethodAsync(attestation, policy, ct) : null;
        var offline = offlineMethod is not null || req.CapturedOffline == true;
        // Run 9 R3 (PEN-22 server half, AM-22): the first signing of a session is online; offline capture never on a shared device
        await EnsureOfflineAllowedAsync(w, step.Id, offline, policy, ct);
        var where = new SigningWhere(w.Id, w.Number, w.SiteId);
        await RefuseIfLockedAsync(where, type, step.Id, SignatureEvents.Refused, ct); // Run 15 R3 (REC-33): an open signing lock refuses first
        var throttle = await ThrottleRulesAsync(ct);
        var now = clock.UtcNow;
        var failures = await FailuresAsync(db, me, now, throttle, ct);
        if (SignatureThrottle.WaitFor(failures, now, throttle) is { } wait) await ThrottledAsync(where, type, step.Id, SignatureEvents.Refused, throttle, ct);

        string method;
        if (offlineMethod is not null)
        {
            // Run 8 R3a (WOM-51-R8, R8-33): the offline path - the attestation replaces a factor ONLY under the
            // server's own re-checks; no credential travelled, so there is nothing to verify beyond the session,
            // the device identity and the tenant level (checked above). Everything else about the signature is the normal path.
            method = offlineMethod;
        }
        else
        {
            var givenPassword = !string.IsNullOrEmpty(req.Credential);
            var givenPin = !string.IsNullOrEmpty(req.Pin);
            var givenCode = !string.IsNullOrEmpty(req.SecondFactor);
            method = SignaturePolicy.AuthMethod(policy.Level, policy.Device, givenPassword, givenPin, givenCode)
                     ?? throw new CodedException(Unprocessable, SignatureCodes.FactorRequired, FactorMessage(policy.Level));
            await VerifyOrRecordFailureAsync(w, step.Id, type, policy, method, req, throttle, ct);
        }

        var timing = await orders.StepTimingAsync(req.OccurredAt, req.LateReason, ct);
        var contentVersion = await ContentVersionAsync(w.SiteId, ct); // Run 15 R1 (REC-02, RC13): never input
        var signerName = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == me).Select(u => u.FullName).SingleAsync(ct);
        var signatureId = req.Id ?? Ids.New(); // Run 8 MR8-10: the client id is the record id
        // K742 (G1): the time of record of a signature step is the database clock. Run 9 Gate 4 S3 (K760): one database instant for the operation,
        // reused for the step's recorded_at and the signature's signed_at
        var at = await DbClock.NowAsync(db, ct);
        // Run 9 Gate 4 review R1-1: occurred_at follows the closeout rule (OccurredAtOf): not back-dated it is that same database instant, a
        // back-dated one stays as given, and it is never after signed_at (a given time after the database instant is clamped to it)
        var occurred = OccurredAtOf(req.OccurredAt is null ? null : timing.Occurred, at);
        // Run 9 Gate 4 review R2-6: only an occurred_at kept as given (before the database instant) can be a late entry; a clamped one is the
        // signing's own instant, so the stored row is not late and carries no late reason
        var keptAsGiven = req.OccurredAt is not null && timing.Occurred < at;
        step.Result = StepResults.Done;
        step.CompletedBy = me;
        step.OccurredAt = occurred;
        step.RecordedAt = at;
        step.LateEntry = keptAsGiven && timing.Late;
        step.LateReason = keptAsGiven && timing.Late ? timing.LateReason : null;
        step.SignatureId = signatureId;
        await db.SaveChangesAsync(ct);

        // the hash is taken from the row as stored (the same representation every later check reads)
        var stored = await db.Set<WorkOrderStep>().AsNoTracking().SingleAsync(s => s.Id == step.Id, ct);
        var signature = new Signature
        {
            Id = signatureId, WorkOrderId = w.Id, SubjectType = type, SubjectId = step.Id, SignerUserId = me, SignerName = signerName, SignerRole = role,
            MeaningId = meaning.Id, MeaningLabel = meaning.Label, Level = policy.Level, AuthMethod = method, DeviceClass = policy.Device, SignedAt = at,
            OccurredAt = occurred, RecordHash = StepHash(stored), State = SignatureValues.Signed, ContentVersionId = contentVersion,
            // Run 9 R3 (K519): the constant-default columns are set explicitly; the order's version; the client time and device of an offline capture
            HashAlg = SignatureContentStore.HashAlg, SignerActorKind = SignatureContentStore.PersonActor, RecordVersion = w.RowVersion,
            // Run 9 Gate 4 S2: an attested capture stores the device time (the client time, else the attestation's verifiedAt) and the attested
            // device row id (re-checked above), never a free-text claim
            ClientTime = offline ? req.ClientTime ?? req.DeviceAttestation?.VerifiedAt : null,
            DeviceId = req.DeviceAttestation?.DeviceId is { } attested && offlineMethod is not null ? attested.ToString()
                : offline ? Trimmed(req.DeviceId, DeviceIdMax) : null,
        };
        db.Add(signature);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } && req.Id is not null)
        {
            throw ClientIds.Conflict("signature"); // Run 8 MR8-10: the same client id arrived twice at once
        }
        if (qualificationOverride is not null) await qualifications.RecordOverrideAsync(qualificationOverride, ct); // Run 15 R6 (F1695): the signature landed
        await SignatureContentStore.StoreAsync(db, signature, StepContent(stored), ct);
        await MarkFirstSignedAsync(now, method, ct); // the session stamp stays on the host clock on every signing path (K760 list: not a time of record)

        await audit.WriteAsync(new AuditEntry(ChecklistEvents.StepRecorded, ChecklistEntityTypes.Step, step.Id, null,
            new
            {
                work_order_id = w.Id, number = w.Number, label = step.Label, step_type = step.StepType, result = step.Result, signature_id = signatureId,
                occurred_at = step.OccurredAt, late_entry = step.LateEntry,
            }, step.LateReason, SiteId: w.SiteId), ct);
        await audit.WriteAsync(new AuditEntry(SignatureEvents.Signed, SignatureEntityTypes.Signature, signature.Id, null, AuditValues(signature, w), null, SiteId: w.SiteId), ct);
        log.LogInformation("Signature {SignatureId} on {SubjectType} {SubjectId} of work order {WorkOrderId} ({Level}, {Device})",
            signature.Id, type, step.Id, w.Id, policy.Level, policy.Device);
        return (View(signature, false), false);
    }

    // ------------------------------------------------------------------------------------------------ Run 9 R2: the signing ceremony of another subject

    /// <summary>
    /// Run 9 R2 (PEN-13, PEN-14; ISigningCeremony): the ceremony of this service for a subject outside work orders (a pack record), at the level
    /// the caller resolved. The same rules as a work order signature: only a person, an open session, the throttle, the factors checked in their
    /// own unit of work with failures audited and counted (workorders.signature.attempt_failed). Part 11 style needs the password and the
    /// authenticator code; at simple a password given is checked (credential), otherwise the device rules decide (session on a personal device).
    /// </summary>
    public async Task<SigningCeremonyResult> VerifyAsync(SigningCeremonyRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        HumanSigner.Ensure(actor.ActorKind);
        var session = actor.SessionId is { } sid ? await stepUp.SessionAsync(sid, ct) : null;
        if (session is null || session.UserId != actor.ActorId) throw new UnauthenticatedException("Your session ended. Sign in again to sign.");
        var device = SignaturePolicy.DeviceClass(session.Kind, session.SharedDeviceDeclared);
        var level = request.Level == SignatureLevels.Part11 ? SignatureLevels.Part11 : SignatureLevels.Simple;
        var policy = new SigningPolicy(level, device);
        // Run 15 R2 (REC-15, REC-18, REC-20): the ceremony refuses by name too (the record caller writes the refusal row; never a failed attempt)
        // Run 15 R3 (REC-33, SA16): an open signing lock refuses every signature of the person first (the record caller writes the refusal row)
        // Run 15 R3 (REC-31): a recalled credential, or a password that aged during the session (pack on at the site), signs nothing
        // Run 15 G4 (CSE-2): both through the one pre-check the badge PIN path also runs (ISigningPreCheck)
        await preCheck.EnsureMaySignAsync(actor.ActorId, request.SiteId, ct);
        if (level == SignatureLevels.Part11 && session.Kind == SignaturePolicy.SessionKindSharedDevice)
            throw new CodedException(Forbidden, SigningR2Codes.BadgeSessionNotAllowed, SigningR2Codes.BadgeSessionNotAllowedText);
        if (request.Requirement == SigningCeremonyRequest.RequireBoth && !await stepUp.HasAuthenticatorAppAsync(actor.ActorId, ct))
            throw new CodedException(Forbidden, SigningR2Codes.SecondFactorUnavailable, SigningR2Codes.SecondFactorUnavailableText);
        var throttle = await ThrottleRulesAsync(ct);
        var now = clock.UtcNow;
        var refusedEvent = RefusedEventOf(request.SubjectType, request.FailureEvent);
        if (SignatureThrottle.WaitFor(await FailuresAsync(db, actor.ActorId, now, throttle, ct), now, throttle) is not null)
            await ThrottledAsync(new SigningWhere(null, null, request.SiteId), request.SubjectType, request.SubjectId, refusedEvent, throttle, ct);

        var givenPassword = !string.IsNullOrEmpty(request.Credential);
        var givenPin = !string.IsNullOrEmpty(request.Pin);
        var givenCode = !string.IsNullOrEmpty(request.SecondFactor);
        // Run 9 R3 (PEN-21, PEN-25; K523): "both" = password and code (Part 11, every sign-only signing); "in_session" = the password again
        var method = request.Requirement switch
        {
            SigningCeremonyRequest.RequireBoth => givenPassword && givenCode && !givenPin ? SignatureAuthMethods.CredentialAndSecondFactor : null,
            SigningCeremonyRequest.RequireInSession => givenPassword && givenCode && !givenPin ? SignatureAuthMethods.CredentialAndSecondFactor
                : givenPassword && !givenPin ? SignatureAuthMethods.CredentialInSession : null,
            _ => level == SignatureLevels.Simple && givenPassword ? SignatureAuthMethods.Credential : SignaturePolicy.AuthMethod(level, device, givenPassword, givenPin, givenCode),
        } ?? throw new CodedException(request.Requirement is null ? Unprocessable : Forbidden, SignatureCodes.FactorRequired,
            FactorMessage(request.Requirement is null ? level : SignatureLevels.Part11));
        var req = new SignRequest(request.SubjectType, request.SubjectId, null, null, request.Credential, request.Pin, request.SecondFactor);
        await VerifyOrRecordFailureAsync(new SigningWhere(null, null, request.SiteId), request.SubjectId, request.SubjectType, policy, method, req, throttle, ct,
            request.FailureEvent ?? SignatureEvents.AttemptFailed, refusedEvent);
        var name = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == actor.ActorId).Select(u => u.FullName).SingleAsync(ct);
        return new SigningCeremonyResult(level, method, device, actor.ActorId, name, actor.SessionId);
    }

    // ------------------------------------------------------------------------------------------------ R6a closeout signatures (F102)

    /// <summary>
    /// Run 3 Gate 4 CR-1 (F156): the factors of one closeout-style signature, already checked by <see cref="PreVerifyAsync"/> BEFORE the
    /// caller wrote anything (no audit, so no audit-chain lock is held by the request while a failed attempt is recorded in its own
    /// unit of work). <see cref="SignForCloseoutAsync"/> only writes the signature from it and never checks a factor again (an
    /// authenticator code is used once).
    /// </summary>
    internal sealed record VerifiedSigning(Guid UserId, string SubjectType, Guid SubjectId, string Role, ConfigListValue Meaning, SigningPolicy Policy, string Method);

    /// <summary>
    /// Run 3 R6a (Closeout spec 6.1, 10.1; F102) and Gate 4 CR-1 (F156): the D9 checks of a completer's, verifier's, return-to-service or
    /// addendum signature - only a person; the level and device decide the factors; Part-11-style off unless the organization enables
    /// it; the throttle; the factors themselves, with a wrong credential audited and throttled in its own unit of work. Call it before
    /// the operation writes anything, then pass the result to <see cref="SignForCloseoutAsync"/>.
    /// </summary>
    internal async Task<VerifiedSigning> PreVerifyAsync(WorkOrder w, string subjectType, Guid subjectId, string role, string defaultMeaningCode, CloseoutSignatureInput input,
        CancellationToken ct)
    {
        if (actor.ActorKind != ActorKind.User) throw new CodedException(Forbidden, SignatureCodes.HumanOnly, "Only a person can sign.");
        // Run 15 R1 (REC-13): the closeout path refuses a person acting through a refused source the same way (one row in its own unit, 403)
        if (RegulatedActorGuard.IsRefusedSource(actor.Source)) await RefuseSourceAsync(subjectType, subjectId, w, ct);
        await EnsureNotExternalAsync(ct); // Run 9 Gate 4 S6
        var requested = string.IsNullOrWhiteSpace(input.Meaning) ? defaultMeaningCode : input.Meaning;
        var meaning = await MeaningAsync(null, requested, ct) ?? throw new ValidationException("signature", "Choose the meaning of the signature from the list.");
        var me = actor.ActorId;
        var policy = await PolicyOfAsync(subjectType, w.SiteId, ct);
        await EnsureR2SigningAsync(policy.Level, subjectType, subjectId, w.Id, w.SiteId, ct); // Run 15 R2 (REC-15, REC-18, REC-20)
        var where = new SigningWhere(w.Id, w.Number, w.SiteId);
        await RefuseIfLockedAsync(where, subjectType, subjectId, SignatureEvents.Refused, ct); // Run 15 R3 (REC-33)
        var throttle = await ThrottleRulesAsync(ct);
        var now = clock.UtcNow;
        if (SignatureThrottle.WaitFor(await FailuresAsync(db, me, now, throttle, ct), now, throttle) is not null)
            await ThrottledAsync(where, subjectType, subjectId, SignatureEvents.Refused, throttle, ct);

        var req = new SignRequest(subjectType, subjectId, requested, role, input.Credential, input.Pin, input.SecondFactor);
        var method = SignaturePolicy.AuthMethod(policy.Level, policy.Device, !string.IsNullOrEmpty(input.Credential), !string.IsNullOrEmpty(input.Pin),
                         !string.IsNullOrEmpty(input.SecondFactor))
                     ?? throw new CodedException(Unprocessable, SignatureCodes.FactorRequired, FactorMessage(policy.Level));
        await VerifyOrRecordFailureAsync(w, subjectId, subjectType, policy, method, req, throttle, ct);
        return new VerifiedSigning(me, subjectType, subjectId, role, meaning, policy, method);
    }

    /// <summary>
    /// The signature row of <paramref name="v"/> (checked by <see cref="PreVerifyAsync"/>), signed inside the caller's transaction. The
    /// record hash is taken from <paramref name="content"/>, the content as signed. Inserted BEFORE the order is closed (the seal refuses
    /// it after).
    /// </summary>
    internal async Task<Signature> SignForCloseoutAsync(WorkOrder w, VerifiedSigning v, JsonObject content, CancellationToken ct, Guid? id = null)
    {
        HumanSigner.Ensure(actor.ActorKind);
        if (v.UserId != actor.ActorId) throw new CodedException(Forbidden, SignatureCodes.HumanOnly, HumanSigner.Message);
        // Run 9 Gate 4 S3 (K760): one database instant for the signing: signed_at (K740) and occurred_at (so occurred_at is never after signed_at)
        var now = await DbClock.NowAsync(db, ct);
        var signerName = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == v.UserId).Select(u => u.FullName).SingleAsync(ct);
        using var doc = JsonDocument.Parse(content.ToJsonString());
        var signature = new Signature
        {
            Id = id ?? Ids.New(), WorkOrderId = w.Id, SubjectType = v.SubjectType, SubjectId = v.SubjectId, SignerUserId = v.UserId, SignerName = signerName, SignerRole = v.Role,
            MeaningId = v.Meaning.Id, MeaningLabel = v.Meaning.Label, Level = v.Policy.Level, AuthMethod = v.Method, DeviceClass = v.Policy.Device, SignedAt = now,
            OccurredAt = OccurredAtOf(null, now), RecordHash = SignaturePolicy.RecordHash(doc.RootElement), State = SignatureValues.Signed,
            HashAlg = SignatureContentStore.HashAlg, SignerActorKind = SignatureContentStore.PersonActor, RecordVersion = w.RowVersion,
            ContentVersionId = await ContentVersionAsync(w.SiteId, ct), // Run 15 R1 (REC-02, RC13)
        };
        db.Add(signature);
        await db.SaveChangesAsync(ct);
        await SignatureContentStore.StoreAsync(db, signature, content, ct); // Run 9 R3 (D33, K519): the content as signed, append-only
        await MarkFirstSignedAsync(clock.UtcNow, v.Method, ct); // the session stamp stays on the host clock (as RecordSigningCore)
        await audit.WriteAsync(new AuditEntry(SignatureEvents.Signed, SignatureEntityTypes.Signature, signature.Id, null, AuditValues(signature, w), null, SiteId: w.SiteId), ct);
        log.LogInformation("Signature {SignatureId} on {SubjectType} {SubjectId} of work order {WorkOrderId} ({Level}, {Device})",
            signature.Id, v.SubjectType, v.SubjectId, w.Id, v.Policy.Level, v.Policy.Device);
        return signature;
    }

    /// <summary>
    /// Run 9 Gate 4 S3 (K760) and review R1-1: the occurred_at of a signature signed at <paramref name="signedAt"/> (the database instant). Not
    /// back-dated (<paramref name="given"/> null) it is that instant; a back-dated time stays as given; it is never after signed_at (a given time
    /// later than the database instant, a host or device clock ahead, is clamped to it). The one rule of the step and the closeout signatures.
    /// </summary>
    internal static DateTimeOffset OccurredAtOf(DateTimeOffset? given, DateTimeOffset signedAt) => given is { } g && g < signedAt ? g : signedAt;

    /// <summary>SG2 (spec 6.1 V4, V6): signatures superseded, never erased (state, time and reason; the content stays).</summary>
    internal async Task SupersedeAsync(WorkOrder w, IReadOnlyCollection<Signature> signatures, string reason, CancellationToken ct)
    {
        var live = signatures.Where(x => x.State == SignatureValues.Signed).ToList();
        if (live.Count == 0) return;
        var now = await DbClock.NowAsync(db, ct); // Run 9 Gate 4 S3 (K760): superseded_at is the database clock (one read for the batch)
        foreach (var x in live)
        {
            x.State = SignatureValues.Superseded;
            x.SupersededAt = now;
            x.SupersedeReason = reason;
        }

        await db.SaveChangesAsync(ct);
        foreach (var x in live)
        {
            await audit.WriteAsync(new AuditEntry(SignatureEvents.Superseded, SignatureEntityTypes.Signature, x.Id, new { state = SignatureValues.Signed },
                new { work_order_id = w.Id, number = w.Number, subject_type = x.SubjectType, subject_id = x.SubjectId, state = x.State, superseded_at = now }, reason,
                SiteId: w.SiteId), ct);
        }
    }

    /// <summary>The subject types other than a checklist step are signed on their own screens (closeout, verification, approval: R6).</summary>
    private async Task RefuseNotExpectedAsync(string type, Guid subjectId, CancellationToken ct)
    {
        Guid? workOrderId = type switch
        {
            SignatureValues.SubjectWorkOrder or SignatureValues.SubjectWorkOrderCloseout => subjectId,
            SignatureValues.SubjectInspectionRecord => await db.Set<InspectionRecord>().AsNoTracking().Where(r => r.Id == subjectId).Select(r => (Guid?)r.WorkOrderId).SingleOrDefaultAsync(ct),
            SignatureValues.SubjectWorkOrderApproval => await db.Set<WorkOrderApproval>().AsNoTracking().Where(a => a.Id == subjectId).Select(a => (Guid?)a.WorkOrderId).SingleOrDefaultAsync(ct),
            _ => null,
        };
        if (workOrderId is not { } id) throw new NotFoundException(Entity);
        await orders.VisibleOrderAsync(id, ct);
        throw new CodedException(Conflict, SignatureCodes.NotExpected, "This record does not ask for a signature now.");
    }

    /// <summary>ST1 "who may do it": a holder of the order or a holder of work_orders.assign at its site (a supervisor).</summary>
    private async Task EnsureHolderAsync(WorkOrder w, CancellationToken ct)
    {
        // Run 4 R1b CO-3 (OBS-1): signing a step needs the execute right at the ORDER's site, not at some other site
        if (!await access.HasForSiteAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, ct)) throw new ForbiddenException("You cannot carry out work orders at this site, so you cannot sign its steps.");
        if (await access.HasForSiteAsync(Areas.WorkOrders, Actions.Assign, w.SiteId, ct)) return;
        if ((await notices.HoldersAsync(w.Id, ct)).Contains(actor.ActorId)) return;
        throw new ForbiddenException("Only the people working on this order, or a supervisor, can sign its steps.");
    }

    /// <summary>
    /// Run 8 R3a (WOM-51-R8): accepts the offline device-PIN attestation ONLY when the caller is a mobile-bearer
    /// session of the SAME user on the registered, ACTIVE device the attestation names, and the tenant signs at the
    /// simple level. A Part 11 tenant answers 422 offline_signature_not_allowed; any identity mismatch (another
    /// user's device, a revoked device, a cookie session) answers 403 - and the CLIENT quarantines the op (D13).
    /// M204 couples the stored method to the simple level at the database floor as well.
    /// </summary>
    private async Task<string> ResolveOfflineMethodAsync(DeviceAttestation attestation, SigningPolicy policy, CancellationToken ct)
    {
        if (policy.Level == SignatureLevels.Part11)
        {
            throw new CodedException(Unprocessable, SignatureCodes.OfflineNotAllowed,
                "This organization signs with full credentials. Offline signing is not available; connect to sign.");
        }

        if (attestation.Method != "device_pin" || attestation.DeviceId is not { } attestedDevice)
        {
            throw new ForbiddenException("This signature's device verification could not be accepted. Sign again while connected.");
        }

        var sessionDevice = await db.Set<Session>().AsNoTracking()
            .Where(s => s.Id == actor.SessionId && s.Kind == "mobile" && s.EndedAt == null)
            .Select(s => s.MobileDeviceId).SingleOrDefaultAsync(ct);
        if (sessionDevice is null || sessionDevice != attestedDevice)
        {
            throw new ForbiddenException("This signature's device verification could not be accepted. Sign again while connected.");
        }

        var deviceActive = await db.Set<MobileDevice>().AsNoTracking()
            .AnyAsync(d => d.Id == attestedDevice && d.Status == "active", ct);
        if (!deviceActive)
        {
            throw new ForbiddenException("This signature's device verification could not be accepted. Sign again while connected.");
        }

        return SignatureAuthMethods.DevicePinOffline;
    }

    private static string FactorMessage(string level) => level == SignatureLevels.Part11
        ? "Enter your password and the 6-digit code from your authenticator app."
        : "This is a shared device: enter your password or your personal PIN to sign.";

    private static async Task<bool> VerifiedAsync(ISignatureStepUp verifier, string method, Guid me, SignRequest req, CancellationToken ct) => method switch
    {
        SignatureAuthMethods.Session => true,
        SignatureAuthMethods.Credential => await verifier.VerifyPasswordAsync(me, req.Credential!, ct),
        SignatureAuthMethods.Pin => await verifier.VerifyPinAsync(me, req.Pin!, ct),
        SignatureAuthMethods.CredentialAndSecondFactor => await verifier.VerifyPasswordAsync(me, req.Credential!, ct) && await verifier.VerifySecondFactorAsync(me, req.SecondFactor!, ct),
        SignatureAuthMethods.CredentialInSession => await verifier.VerifyPasswordAsync(me, req.Credential!, ct),
        _ => false,
    };

    // ------------------------------------------------------------------------------------------------ SG3 failed attempts

    /// <summary>
    /// Checks the factors, or records the failed attempt and refuses (422 credential_invalid). CSE-8 (F150): the throttle check,
    /// the check of the factors and the failure write run in ONE unit of work of their own (the refused request rolls back) that
    /// holds a per-person advisory lock, so parallel attempts are serialized and cannot pass the throttle together. A failure
    /// writes the audit event (no typed value, only the method tried) and sends the administrators' notice when the failures in the
    /// window reach the rule threshold or more. No badge is counted (none is presented when signing, F164). Review round 2 (F167): in
    /// the same unit, a person whose wrong signature PINs within signature.pin_failures_suspend_hours reach
    /// signature.pin_failures_suspend_count is refused the PIN method (403 signature_pin_suspended; the password still signs); the
    /// crossing writes workorders.signature.pin_suspended and the administrators' signature.failures notice once per window. Session
    /// (confirm-only) signing has nothing to check and takes no lock.
    /// </summary>
    private Task VerifyOrRecordFailureAsync(WorkOrder w, Guid subjectId, string type, SigningPolicy policy, string method, SignRequest req, SignatureThrottleRules throttle,
        CancellationToken ct) => VerifyOrRecordFailureAsync(new SigningWhere(w.Id, w.Number, w.SiteId), subjectId, type, policy, method, req, throttle, ct);

    /// <summary>Run 9 R2 (ISigningCeremony): where a signing happens; a pack record has no work order (null id and number).</summary>
    private sealed record SigningWhere(Guid? Id, string? Number, Guid SiteId);

    private async Task VerifyOrRecordFailureAsync(SigningWhere w, Guid subjectId, string type, SigningPolicy policy, string method, SignRequest req, SignatureThrottleRules throttle,
        CancellationToken ct, string failureEvent = SignatureEvents.AttemptFailed, string refusedEvent = SignatureEvents.Refused)
    {
        if (method == SignatureAuthMethods.Session) return;
        var disableCount = await DisableCountAsync(ct);
        var refusalFailed = false;
        var me = actor.ActorId;
        var name = actor.ActorName;
        var pinRules = method == SignatureAuthMethods.Pin ? await PinSuspendRulesAsync(ct) : null;
        TimeSpan? wait = null;
        var verified = false;
        var pinSuspended = false;
        try
        {
        await side.RunAsync(async sp =>
        {
            var sdb = sp.GetRequiredService<AppDbContext>();
            await sdb.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"ww.signature." + me}, 0))", ct);
            var now = clock.UtcNow;
            wait = SignatureThrottle.WaitFor(await FailuresAsync(sdb, me, now, throttle, ct), now, throttle);
            if (wait is not null)
            {
                // Run 15 R3 (REC-33-AC5): the throttled attempt writes its refusal row in this unit and counts toward the disable count
                try
                {
                    await WriteThrottledRowAsync(sp, w, type, subjectId, refusedEvent, ct);
                }
                catch (Exception e) when (e is Npgsql.PostgresException or DbUpdateException or InvalidOperationException)
                {
                    refusalFailed = true;
                    throw;
                }

                await LockIfDueAsync(sp, sdb, me, name, w, type, subjectId, throttle, disableCount, now, ct);
                return;
            }

            // F167: the PIN method is paused for this person while the window holds the suspension count of wrong signature PINs
            if (pinRules is not null && SignaturePinSuspension.Suspended((await PinFailuresAsync(sdb, me, now, pinRules, ct)).Count, pinRules))
            {
                pinSuspended = true;
                return;
            }

            var verifier = sp.GetRequiredService<ISignatureStepUp>();
            verified = await VerifiedAsync(verifier, method, me, req, ct);
            if (verified) return;

            var audits = sp.GetRequiredService<IAuditWriter>();
            var notifier = sp.GetRequiredService<INotifier>();
            await audits.WriteAsync(new AuditEntry(failureEvent, type, subjectId, null,
                new { work_order_id = w.Id, number = w.Number, subject_type = type, level = policy.Level, device_class = policy.Device, method_tried = method },
                null, SiteId: w.SiteId), ct);
            var failures = await FailuresAsync(sdb, me, now, throttle, ct);
            var count = failures.Count;
            await LockIfDueAsync(sp, sdb, me, name, w, type, subjectId, throttle, disableCount, now, ct); // Run 15 R3 (REC-33)
            if (count > 0 && SignatureThrottle.NoticeDue(count, throttle))
            {
                var since = now.AddMinutes(-throttle.WindowMinutes).UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
                // Gate 4 CR-6 (F161): one notice per person per window - the dedupe key is the first failure of the window, so every later
                // failure of the same window (at or past the threshold) finds the notice already sent
                var first = failures.Min().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                await notifier.NotifyAdministratorsAsync(SafetyNoticeTypes.SignatureFailures,
                    new Dictionary<string, string> { ["name"] = name, ["count"] = count.ToString(CultureInfo.InvariantCulture), ["since"] = since },
                    "app_user", me, $"{SafetyNoticeTypes.SignatureFailures}:{me:N}:{first}", ct);
            }

            if (pinRules is null) return;

            // F167: the crossing of the PIN suspension count - the event and the administrators' notice once per person per window
            var pinFailures = await PinFailuresAsync(sdb, me, now, pinRules, ct);
            if (!SignaturePinSuspension.Suspended(pinFailures.Count, pinRules)) return;
            var from = now.AddHours(-pinRules.Hours);
            if (await sdb.Set<AuditEvent>().AsNoTracking().AnyAsync(e => e.Action == SignatureEvents.PinSuspended && e.ActorId == me && e.OccurredAt >= from, ct)) return;
            await audits.WriteAsync(new AuditEntry(SignatureEvents.PinSuspended, "app_user", me, null,
                new { user_id = me, pin_failure_count = pinFailures.Count, window_hours = pinRules.Hours, work_order_id = w.Id, number = w.Number }, null, SiteId: w.SiteId), ct);
            var pinFirst = pinFailures.Min().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            await notifier.NotifyAdministratorsAsync(SafetyNoticeTypes.SignatureFailures,
                new Dictionary<string, string>
                {
                    ["name"] = name, ["count"] = pinFailures.Count.ToString(CultureInfo.InvariantCulture),
                    ["since"] = from.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture),
                },
                "app_user", me, $"{SafetyNoticeTypes.SignatureFailures}:{me:N}:pin:{pinFirst}", ct);
            log.LogWarning("PIN signing paused for user {UserId} after {Count} wrong signature PINs", me, pinFailures.Count);
        }, ct);
        }
        catch (Exception e) when (refusalFailed)
        {
            throw new RefusalNotRecordedException("The signing was refused, but the refusal could not be recorded.", e);
        }

        if (wait is { } pause)
        {
            throw new CodedException(TooMany, SignatureCodes.Throttled, "Too many attempts. Wait a moment, then sign again.",
                new Dictionary<string, object?> { ["retryAfterSeconds"] = (long)Math.Ceiling(pause.TotalSeconds) });
        }

        if (pinSuspended) throw new CodedException(Forbidden, SignatureCodes.PinSuspended, SignatureCodes.PinSuspendedMessage);
        if (verified) return;
        log.LogWarning("Signing attempt refused for user {UserId} on {SubjectType} {SubjectId}", me, type, subjectId);
        throw new CodedException(Unprocessable, SignatureCodes.CredentialInvalid, SignatureCodes.NotRecognized);
    }

    /// <summary>F167: the times of the person's wrong signature PINs (attempt_failed with method_tried pin) inside the rule window.</summary>
    private static async Task<List<DateTimeOffset>> PinFailuresAsync(AppDbContext context, Guid userId, DateTimeOffset now, SignaturePinSuspendRules rules, CancellationToken ct)
    {
        var from = now.AddHours(-rules.Hours);
        return await context.Database.SqlQuery<DateTimeOffset>($"""
            SELECT occurred_at AS "Value" FROM audit.audit_event
            WHERE action IN ({SignatureEvents.AttemptFailed}, {RecordAttemptFailed}) AND actor_id = {userId} AND occurred_at >= {from} AND new_value ->> 'method_tried' = {SignatureAuthMethods.Pin}
            """).ToListAsync(ct);
    }

    private async Task<SignaturePinSuspendRules> PinSuspendRulesAsync(CancellationToken ct) => new(
        await rules.IntAsync(RuleSets.WorkOrderSignature, RuleSets.SignaturePinSuspendCount, ct),
        await rules.IntAsync(RuleSets.WorkOrderSignature, RuleSets.SignaturePinSuspendHours, ct));

    /// <summary>Run 9 R3: a failed record signing attempt counts toward the same per-person throttle as a work-order one.</summary>
    private const string RecordAttemptFailed = Wrenchwell.Modules.Retention.Contracts.RecordSigningEvents.AttemptFailed;

    // ------------------------------------------------------------------------------------------------ Run 15 R3 (REC-33): the signing lock

    private const string DisableCountKey = "signature.failure_disable_count";
    private const short LockFailuresMax = 1000; // app.signing_lock.failures CHECK (M268)

    /// <summary>signature.failure_disable_count of the organization (0 = not set: today's throttle only; an older organization version without the key reads the platform value).</summary>
    private async Task<int> DisableCountAsync(CancellationToken ct) =>
        (int)((await rules.TryGetAsync(RuleSets.WorkOrderSignature, DisableCountKey, null, ct))?.Number ?? 0);

    /// <summary>The refusal event of a signing subject: records.signature.refused for a record subject, workorders.signature.refused otherwise.</summary>
    private static string RefusedEventOf(string? subjectType, string? failureEvent) =>
        failureEvent == RecordAttemptFailed || subjectType is "pack_record" or "certification"
            ? Wrenchwell.Modules.Retention.Contracts.RecordSigningEvents.Refused
            : SignatureEvents.Refused;

    /// <summary>REC-33 (SA16, beside the PIN suspension): an open lock refuses with 403 signature_disabled_pending_reset; the refusal row is required (PD10).</summary>
    private async Task RefuseIfLockedAsync(SigningWhere w, string? subjectType, Guid? subjectId, string refusedEvent, CancellationToken ct)
    {
        if (await SigningLockGuard.OpenLockAsync(db, actor.ActorId, ct) is not { } lockId) return;
        var kind = ActorKinds.ToDb(actor.ActorKind);
        var signer = actor.ActorId;
        try
        {
            await side.RunAuditedAsync(sp => sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(refusedEvent, subjectType ?? SignatureValues.SubjectWorkOrderStep,
                subjectId ?? Guid.Empty, null,
                new { work_order_id = w.Id, subject_type = subjectType, subject_id = subjectId, code = CredentialR3Codes.SigningDisabled, signing_lock_id = lockId, signer_user_id = signer, actor_kind = kind },
                null, SiteId: w.SiteId), ct), ct);
        }
        catch (Exception e) when (e is Npgsql.PostgresException or DbUpdateException or InvalidOperationException)
        {
            throw new RefusalNotRecordedException("The signing was refused, but the refusal could not be recorded.", e);
        }

        throw new CodedException(Forbidden, CredentialR3Codes.SigningDisabled, CredentialR3Codes.SigningDisabledText);
    }

    /// <summary>
    /// REC-33-AC5 (PD12): a throttled attempt (429 signature_throttled) writes one refusal row in a unit of its own under the person's advisory lock
    /// (a row that cannot be written is a 500) and counts toward the disable count; then the 429. Run 15 G4 (OR37-8): when the recheck under
    /// the lock finds no wait (the window passed while the attempt waited), nothing is written or counted and this returns: the caller goes on.
    /// </summary>
    private async Task ThrottledAsync(SigningWhere w, string? subjectType, Guid? subjectId, string refusedEvent, SignatureThrottleRules throttle, CancellationToken ct)
    {
        var me = actor.ActorId;
        var name = actor.ActorName;
        var disableCount = await DisableCountAsync(ct);
        TimeSpan? wait = null;
        try
        {
            await side.RunAuditedAsync(async sp =>
            {
                var sdb = sp.GetRequiredService<AppDbContext>();
                await sdb.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"ww.signature." + me}, 0))", ct);
                var now = clock.UtcNow;
                wait = SignatureThrottle.WaitFor(await FailuresAsync(sdb, me, now, throttle, ct), now, throttle);
                // Run 15 G4 (OR37-8): the throttle cleared while the attempt waited for the lock: no refusal row, nothing counted; the ceremony goes on
                if (wait is null) return;
                await WriteThrottledRowAsync(sp, w, subjectType, subjectId, refusedEvent, ct);
                await LockIfDueAsync(sp, sdb, me, name, w, subjectType, subjectId, throttle, disableCount, now, ct);
            }, ct);
        }
        catch (Exception e) when (e is Npgsql.PostgresException or DbUpdateException or InvalidOperationException)
        {
            throw new RefusalNotRecordedException("The signing was refused, but the refusal could not be recorded.", e);
        }

        if (wait is not { } pause) return; // OR37-8: the caller continues the signing (the ceremony rechecks under the lock again)
        throw new CodedException(TooMany, SignatureCodes.Throttled, "Too many attempts. Wait a moment, then sign again.",
            new Dictionary<string, object?> { ["retryAfterSeconds"] = (long)Math.Ceiling(pause.TotalSeconds) });
    }

    private Task WriteThrottledRowAsync(IServiceProvider sp, SigningWhere w, string? subjectType, Guid? subjectId, string refusedEvent, CancellationToken ct) =>
        sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(refusedEvent, subjectType ?? SignatureValues.SubjectWorkOrderStep, subjectId ?? Guid.Empty, null,
            new { work_order_id = w.Id, subject_type = subjectType, subject_id = subjectId, code = SignatureCodes.Throttled, signer_user_id = actor.ActorId, actor_kind = ActorKinds.ToDb(actor.ActorKind) },
            null, SiteId: w.SiteId), ct);

    /// <summary>
    /// REC-33 (spec 4.2 item 1, RC11): under the person's advisory lock, the failed attempts (wrong factors and throttled attempts) inside the window
    /// AND after the person's latest cleared lock; at signature.failure_disable_count (set) one open lock is inserted (the partial unique index makes a
    /// race harmless), identity.signinglock.set audited and the emergency notice signature.disabled sent (dedupe by the lock), in this unit.
    /// </summary>
    private async Task LockIfDueAsync(IServiceProvider sp, AppDbContext sdb, Guid me, string name, SigningWhere w, string? subjectType, Guid? subjectId, SignatureThrottleRules throttle,
        int disableCount, DateTimeOffset now, CancellationToken ct)
    {
        if (disableCount <= 0) return;
        var windowStart = now.AddMinutes(-throttle.WindowMinutes);
        var cleared = await sdb.Set<SigningLock>().AsNoTracking().Where(l => l.UserId == me && l.ClearedAt != null).MaxAsync(l => (DateTimeOffset?)l.ClearedAt, ct);
        var from = cleared is { } c && c > windowStart ? c : windowStart;
        var recordRefused = Wrenchwell.Modules.Retention.Contracts.RecordSigningEvents.Refused;
        var count = await sdb.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM audit.audit_event
            WHERE actor_id = {me} AND occurred_at >= {from}
              AND (action IN ({SignatureEvents.AttemptFailed}, {RecordAttemptFailed})
                   OR (action IN ({SignatureEvents.Refused}, {recordRefused}) AND new_value ->> 'code' = {SignatureCodes.Throttled}))
            """).SingleAsync(ct);
        if (!SigningLockRules.ShouldDisable(count, disableCount)) return;
        if (await SigningLockGuard.OpenLockAsync(sdb, me, ct) is not null) return;
        var org = sdb.ScopeOrgId ?? throw new TenantContextRequiredException();
        string recordType;
        string label;
        if (subjectType == "pack_record" && subjectId is { } rid
            && await (from r in sdb.Set<PackRecord>().AsNoTracking()
                      join t in sdb.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                      where r.Id == rid
                      select new { t.Code, t.Name, r.Title }).SingleOrDefaultAsync(ct) is { } rec)
        {
            recordType = rec.Code;
            label = $"{rec.Name}: {rec.Title}";
        }
        else if (w.Id is not null)
        {
            recordType = "work_order";
            label = $"work order {w.Number}";
        }
        else
        {
            recordType = subjectType is { Length: > 0 } st && System.Text.RegularExpressions.Regex.IsMatch(st, "^[a-z][a-z0-9_]{0,99}$") ? st : "signature";
            label = recordType;
        }

        var failures = (short)Math.Min(count, LockFailuresMax);
        var window = (short)throttle.WindowMinutes;
        var inserted = await sdb.Database.SqlQuery<Guid>($"""
            INSERT INTO app.signing_lock (org_id, id, user_id, failures, window_minutes, record_type, record_id, site_id, created_by, updated_by)
            VALUES ({org}, uuidv7(), {me}, {failures}, {window}, {recordType}, NULLIF({subjectId ?? Guid.Empty}, '00000000-0000-0000-0000-000000000000'::uuid), {w.SiteId}, {me}, {me})
            ON CONFLICT (org_id, user_id) WHERE cleared_at IS NULL DO NOTHING
            RETURNING id AS "Value"
            """).ToListAsync(ct);
        if (inserted.Count == 0) return;
        var lockId = inserted[0];
        var at = (await DbClock.NowAsync(sdb, ct)).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
        await sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(CredentialR3Events.LockSet, CredentialR3Events.LockEntity, lockId, null,
            new { signing_lock_id = lockId, user_id = me, failures = (int)failures, window_minutes = (int)window, record_type = recordType, record_id = subjectId, site_id = w.SiteId, work_order_id = w.Id },
            null, SiteId: w.SiteId), ct);
        await sp.GetRequiredService<INotifier>().NotifyAdministratorsAsync(CredentialR3Notices.SignatureDisabled,
            new Dictionary<string, string> { ["name"] = name, ["count"] = count.ToString(CultureInfo.InvariantCulture), ["record"] = label, ["at"] = at },
            CredentialR3Events.LockEntity, lockId, $"{CredentialR3Notices.SignatureDisabled}:{lockId:N}", ct);
        log.LogWarning("Signing disabled for user {UserId} after {Count} failed attempts (lock {LockId})", me, count, lockId);
    }

    /// <summary>The times of the person's failed signing attempts inside the rule window.</summary>
    private static async Task<List<DateTimeOffset>> FailuresAsync(AppDbContext context, Guid userId, DateTimeOffset now, SignatureThrottleRules throttle, CancellationToken ct)
    {
        var from = now.AddMinutes(-throttle.WindowMinutes);
        return await context.Set<AuditEvent>().AsNoTracking()
            .Where(e => (e.Action == SignatureEvents.AttemptFailed || e.Action == RecordAttemptFailed) && e.ActorId == userId && e.OccurredAt >= from)
            .Select(e => e.OccurredAt).ToListAsync(ct);
    }

    private async Task<SignatureThrottleRules> ThrottleRulesAsync(CancellationToken ct) => new(
        await rules.IntAsync(RuleSets.WorkOrderSignature, RuleSets.SignatureFailureThrottleCount, ct),
        await rules.IntAsync(RuleSets.WorkOrderSignature, RuleSets.SignatureFailureWindowMinutes, ct),
        await rules.IntAsync(RuleSets.WorkOrderSignature, RuleSets.SignatureThrottleSeconds, ct),
        await rules.IntAsync(RuleSets.WorkOrderSignature, RuleSets.SignatureFailuresNoticeCount, ct));

    // ------------------------------------------------------------------------------------------------ the policy (D3)

    internal sealed record SigningPolicy(string Level, string Device);

    /// <summary>
    /// The caller's level and device class. The session must still be open (a shared session idle past the shared-device time
    /// has ended: sign in again). Part-11-style applies to every subject when the organization switches it on (the closeout
    /// level map of signature_policy arrives with the closeout screens, R6).
    /// </summary>
    /// <remarks>
    /// Run 15 R1 (REC-03, PD5; spec Pack D R1 4.3): the subject type maps to a core record kind through <see cref="CoreSignedKinds"/>; for a mapped
    /// kind an approved per-type level row in force (or the type's default) decides, in either direction (a lowering already needed a second
    /// administrator); no row and no default, or an unmapped subject, keep the organization rule (existing tenants change nothing).
    /// </remarks>
    private async Task<SigningPolicy> PolicyOfAsync(string? subjectType, Guid? siteId, CancellationToken ct)
    {
        var session = actor.SessionId is { } sid ? await stepUp.SessionAsync(sid, ct) : null;
        if (session is null || session.UserId != actor.ActorId) throw new UnauthenticatedException("Your session ended. Sign in again to sign.");
        var device = SignaturePolicy.DeviceClass(session.Kind, session.SharedDeviceDeclared);
        var part11 = await rules.BoolAsync(RuleSets.WorkOrderSignature, RuleSets.SignaturePart11Enabled, ct);
        var level = await TypeLevelAsync(subjectType, siteId, ct) ?? SignaturePolicy.Level(part11, PolicyAsksPart11);
        return new SigningPolicy(level, device);
    }

    /// <summary>Run 15 R1 (PD5): the per-type level of the subject's core record kind on the site's date, or null (the organization rule decides).</summary>
    private async Task<string?> TypeLevelAsync(string? subjectType, Guid? siteId, CancellationToken ct)
    {
        if (subjectType is null || CoreSignedKinds.RecordTypeFor(subjectType) is not { } code) return null;
        var type = await db.Set<RecordType>().AsNoTracking().Where(t => t.Code == code).Select(t => new { t.Id, t.SignatureLevel }).FirstOrDefaultAsync(ct);
        if (type is null) return null;
        var day = siteId is { } site ? await R5Reads.LocalDateAsync(db, site, clock.UtcNow, ct) : await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var row = await db.Set<RecordTypeSignatureLevel>().AsNoTracking()
            .Where(r => r.RecordTypeId == type.Id && r.ApprovedAt != null && r.EffectiveFrom <= day).OrderByDescending(r => r.EffectiveFrom).Select(r => r.Level).FirstOrDefaultAsync(ct);
        var level = row ?? type.SignatureLevel;
        return level is null ? null : level == SignatureLevels.Part11 ? SignatureLevels.Part11 : SignatureLevels.Simple;
    }

    /// <summary>Run 15 R1 (REC-02, RC13): the regulated records content version in force at the site while the pack is on there, else null.</summary>
    private async Task<Guid?> ContentVersionAsync(Guid siteId, CancellationToken ct) =>
        await SignatureSnapshots.CoreVersionAsync(db, siteId, await regulatedRecords.IsOnAsync(siteId, ct), clock.UtcNow, ct);

    /// <summary>
    /// Run 15 R1 (REC-13, PD10, F1620): the source refusal of a work-order signing: workorders.signature.refused with the actor kind and the source
    /// (never a credential) in its own unit; a refusal whose row cannot be written is a server error, never a clean 403.
    /// </summary>
    private async Task RefuseSourceAsync(string? subjectType, Guid? subjectId, WorkOrder? w, CancellationToken ct)
    {
        var kind = ActorKinds.ToDb(actor.ActorKind);
        var source = actor.Source;
        try
        {
            await side.RunAuditedAsync(sp => sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(SignatureEvents.Refused,
                subjectType ?? SignatureValues.SubjectWorkOrderStep, subjectId ?? Guid.Empty, null,
                new { work_order_id = w?.Id, subject_type = subjectType, subject_id = subjectId, code = SignatureCodes.HumanOnly, actor_kind = kind, source }, null, SiteId: w?.SiteId), ct), ct);
        }
        catch (Exception e) when (e is Npgsql.PostgresException or DbUpdateException or InvalidOperationException)
        {
            throw new RefusalNotRecordedException("The signing was refused, but the refusal could not be recorded.", e);
        }

        throw new CodedException(Forbidden, SignatureCodes.HumanOnly, HumanSigner.Message);
    }

    /// <summary>
    /// Run 15 R2 (REC-15, REC-18, REC-20; PD9, RC10, F1603): the named refusals of a work-order signing, decided before any factor is checked
    /// (never a failed attempt): a recalled credential signs nothing (signature_credential_reset_pending, every level); at Part 11 a badge sign-in
    /// is refused (signature_badge_session_not_allowed; a declared shared device keeps the both-every-time rule) and a person without an
    /// authenticator app is refused (signature_second_factor_unavailable). Each writes workorders.signature.refused in its own unit, required.
    /// </summary>
    private async Task EnsureR2SigningAsync(string level, string? subjectType, Guid? subjectId, Guid? workOrderId, Guid? siteId, CancellationToken ct)
    {
        string? code = null;
        string? text = null;
        CodedException? refusal = null;
        if (await stepUp.CredentialBlockAsync(actor.ActorId, siteId, ct) is not null) // Run 15 R3 (REC-31): must_change, or aged in the session (pack on)
        {
            code = SigningR2Codes.CredentialResetPending;
            text = SigningR2Codes.CredentialResetPendingText;
        }
        else if (level == SignatureLevels.Part11)
        {
            var session = actor.SessionId is { } sid ? await stepUp.SessionAsync(sid, ct) : null;
            // R1+R2 review fix (item 2; REC-30, PD15): the device check first, as on the record paths (off by default; the pack on at the site)
            CodedException? deviceRefusal = null;
            if (siteId is { } deviceSite)
            {
                try
                {
                    await devices.EnsureAsync(deviceSite, session, ct);
                }
                catch (CodedException dx) when (dx.Code == SigningR2Codes.DeviceNotAllowed)
                {
                    deviceRefusal = dx;
                }
            }

            if (deviceRefusal is not null)
            {
                refusal = deviceRefusal;
                code = deviceRefusal.Code;
                text = deviceRefusal.Message;
            }
            else if (session?.Kind == SignaturePolicy.SessionKindSharedDevice)
            {
                code = SigningR2Codes.BadgeSessionNotAllowed;
                text = SigningR2Codes.BadgeSessionNotAllowedText;
            }
            else if (!await stepUp.HasAuthenticatorAppAsync(actor.ActorId, ct))
            {
                code = SigningR2Codes.SecondFactorUnavailable;
                text = SigningR2Codes.SecondFactorUnavailableText;
            }
            else if (siteId is { } signerSite && await SignerRefusalAsync(level, signerSite, ct) is { } signerRefusal)
            {
                // Run 15 G4 (CSE-1; PD13, PD14): the one shared signer check of every Part 11 path (identity attestation backstop, external signer)
                refusal = signerRefusal;
                code = signerRefusal.Code;
                text = signerRefusal.Message;
            }
            else if (siteId is { } site && await policyAcks.RefusalAsync(actor.ActorId, site, level, ct) is { } policyRefusal)
            {
                // Run 15 R4 (REC-48, PD19): the written policy's revision in force must be acknowledged before a Part 11 style signature (409)
                refusal = policyRefusal;
                code = policyRefusal.Code;
                text = policyRefusal.Message;
            }
        }

        if (code is null) return;
        var kind = ActorKinds.ToDb(actor.ActorKind);
        var signer = actor.ActorId;
        try
        {
            await side.RunAuditedAsync(sp => sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(SignatureEvents.Refused,
                subjectType ?? SignatureValues.SubjectWorkOrderStep, subjectId ?? Guid.Empty, null,
                new { work_order_id = workOrderId, subject_type = subjectType, subject_id = subjectId, code, level, signer_user_id = signer, actor_kind = kind }, null, SiteId: siteId), ct), ct);
        }
        catch (Exception e) when (e is Npgsql.PostgresException or DbUpdateException or InvalidOperationException)
        {
            throw new RefusalNotRecordedException("The signing was refused, but the refusal could not be recorded.", e);
        }

        throw refusal ?? new CodedException(Forbidden, code, text!);

        // Run 15 G4 (CSE-1): the shared signer check's refusal (read only), or null
        async Task<CodedException?> SignerRefusalAsync(string signLevel, Guid signSite, CancellationToken token)
        {
            try
            {
                await signerChecks.EnsureSignerAsync(signLevel, signSite, token);
                return null;
            }
            catch (CodedException sx)
            {
                return sx;
            }
        }
    }

    private const bool PolicyAsksPart11 = true;

    public async Task<SignaturePolicyView> PolicyAsync(string? subjectType, Guid? subjectId, CancellationToken ct = default, int? slotNo = null)
    {
        if (actor.ActorKind != ActorKind.User) throw new CodedException(Forbidden, SignatureCodes.HumanOnly, "Only a person can sign.");
        string? subjectMeaning = null;
        string? policySubject = null; // Run 15 R1 (REC-03): the subject whose per-type level is read (none: the organization rule)
        Guid? policySite = null;
        if (subjectId is { } pid && string.Equals(subjectType?.Trim(), R5Values.SubjectWorkOrderPermit, StringComparison.Ordinal))
        {
            return await PermitSlotPolicyAsync(pid, slotNo, ct);
        }

        if (subjectId is { } sid)
        {
            if (!string.Equals(subjectType?.Trim(), SignatureValues.SubjectWorkOrderStep, StringComparison.Ordinal))
            {
                throw new ValidationException("subjectType", "The policy of a subject is given for checklist steps.");
            }

            var step = await db.Set<WorkOrderStep>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == sid, ct) ?? throw new NotFoundException(StepEntity);
            var w = await orders.VisibleOrderAsync(step.WorkOrderId, ct);
            // Run 9 Gate 4 review R2-3: the subject's policy is answered only to a person who may sign at the order's site (the signing's own
            // check, SignAsync): an order the caller cannot see is the unknown-id 404 above, one seen without work_orders.sign at its site is 403
            await access.EnsureAsync(Areas.WorkOrders, Actions.Sign, w.SiteId, "You cannot sign work order records at this site.", ct);
            if (step.MeaningId is { } m) subjectMeaning = await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == m).Select(v => v.Label).SingleOrDefaultAsync(ct);
            (policySubject, policySite) = (SignatureValues.SubjectWorkOrderStep, w.SiteId);
        }

        var policy = await PolicyOfAsync(policySubject, policySite, ct);
        var requirement = SignaturePolicy.Required(policy.Level, policy.Device);
        var meanings = await MeaningsAsync(ct);
        // Run 15 R1 (REC-09, PD6): the signer's name now and the signing statement in force (a supplied text only; a placeholder answers null)
        var on = await regulatedRecords.IsOnAsync(policySite, ct);
        var statement = Wrenchwell.Modules.Retention.Contracts.SigningStatementResolver.Resolve(
            await SignatureSnapshots.SigningStatementsAsync(db, policySite, on, clock.UtcNow, ct), await BusinessDate.DateOfAsync(db, clock.UtcNow, ct));
        return new SignaturePolicyView(policy.Level, policy.Device, SignaturePolicy.RequiresList(requirement), requirement.CredentialOrPin,
            await stepUp.HasPinAsync(actor.ActorId, ct), [.. meanings.Where(v => v.Active).Select(v => new SignatureMeaningView(v.Id, v.Code, v.Label))], subjectMeaning)
        {
            SignerName = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == actor.ActorId).Select(u => u.FullName).SingleOrDefaultAsync(ct),
            Statement = statement is null ? null : new SignatureStatementView(statement.Code, statement.Version, statement.Text),
        };
    }

    /// <summary>
    /// Run 12 R2e (D-R2-1): the policy of a permit signer slot. The permit port signs every slot Part 11 style (PermitSignaturePort, fork K667:
    /// the password and the second factor at each slot, never a PIN), whatever the organization's work-order switch, so the answer is Part 11.
    /// Answered only to a person who may sign at the permit's site: another organization's permit, one outside the caller's sites
    /// (work_orders.view there) and an unknown id are the same 404; seen without work_orders.sign at its site is 403 (as the signing itself).
    /// </summary>
    private async Task<SignaturePolicyView> PermitSlotPolicyAsync(Guid permitId, int? slotNo, CancellationToken ct)
    {
        const string permitEntity = "Permit";
        var p = await db.Set<WorkOrderPermit>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == permitId, ct) ?? throw new NotFoundException(permitEntity);
        var site = p.WorkOrderId is { } wid
            ? await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == wid).Select(w => (Guid?)w.SiteId).SingleOrDefaultAsync(ct)
            : p.SiteId;
        if (site is not { } s) throw new NotFoundException(permitEntity);
        await access.EnsureVisibleAsync(Areas.WorkOrders, s, permitEntity, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Sign, s, "You cannot sign permits at this site.", ct);
        string? slotMeaning = null;
        if (slotNo is { } n && p.PermitTemplateVersionId is { } vid)
        {
            var version = await db.Set<PermitTemplateVersion>().AsNoTracking().SingleOrDefaultAsync(v => v.Id == vid, ct);
            // Run 12 RF C (R2 delta): a slotNo that is not a slot of the version is refused (after the 404 and 403 above: no existence leak)
            var slot = PermitRules.Slots(version).FirstOrDefault(x => x.SlotNo == n)
                ?? throw new CodedException(Unprocessable, PermitR12Codes.SlotNoInvalid, "The slot number is not a signer slot of this permit.");
            slotMeaning = slot.Meaning;
        }

        var session = actor.SessionId is { } sessionId ? await stepUp.SessionAsync(sessionId, ct) : null;
        if (session is null || session.UserId != actor.ActorId) throw new UnauthenticatedException("Your session ended. Sign in again to sign.");
        var device = SignaturePolicy.DeviceClass(session.Kind, session.SharedDeviceDeclared);
        var requirement = SignaturePolicy.Required(SignatureLevels.Part11, device);
        var meanings = await MeaningsAsync(ct);
        return new SignaturePolicyView(SignatureLevels.Part11, device, SignaturePolicy.RequiresList(requirement), requirement.CredentialOrPin,
            await stepUp.HasPinAsync(actor.ActorId, ct), [.. meanings.Where(v => v.Active).Select(v => new SignatureMeaningView(v.Id, v.Code, v.Label))], slotMeaning);
    }

    private async Task<List<ConfigListValue>> MeaningsAsync(CancellationToken ct) =>
        await (from v in db.Set<ConfigListValue>().AsNoTracking()
               join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
               where l.NameNormalized == ConfigListNames.SignatureMeaning
               orderby v.SortOrder, v.Label
               select v).ToListAsync(ct);

    /// <summary>The step's own meaning (copied from the template), else the meaning named in the request (code, label or id).</summary>
    private async Task<ConfigListValue?> MeaningAsync(Guid? stepMeaning, string? requested, CancellationToken ct)
    {
        var meanings = await MeaningsAsync(ct);
        if (stepMeaning is { } id) return meanings.FirstOrDefault(v => v.Id == id);
        var text = requested?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return meanings.FirstOrDefault(v => v.Active && (string.Equals(v.Code, text, StringComparison.OrdinalIgnoreCase)
                                                         || string.Equals(v.Label, text, StringComparison.OrdinalIgnoreCase) || v.Id.ToString() == text));
    }

    // ------------------------------------------------------------------------------------------------ Run 9 R3: session rules, verify, as-signed

    /// <summary>
    /// PEN-22 server half (AM-22, D26): a signing marked as captured offline is refused on a shared-device session (403) and while the session
    /// has made no online signing yet (409 signature_first_online_required); each refusal is audited (workorders.signature.refused) in its own unit.
    /// </summary>
    private async Task EnsureOfflineAllowedAsync(WorkOrder w, Guid subjectId, bool capturedOffline, SigningPolicy policy, CancellationToken ct)
    {
        if (!capturedOffline) return;
        var session = actor.SessionId is { } sid ? await stepUp.SessionAsync(sid, ct) : null;
        string? code = policy.Device == DeviceClasses.Shared ? Wrenchwell.Modules.Retention.Contracts.RecordSigningCodes.OfflineSharedDevice
            : session?.FirstSignedAt is null ? Wrenchwell.Modules.Retention.Contracts.RecordSigningCodes.FirstOnlineRequired : null;
        if (code is null) return;
        await side.RunAsync(sp => sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(SignatureEvents.Refused, SignatureValues.SubjectWorkOrderStep, subjectId, null,
            new { work_order_id = w.Id, number = w.Number, subject_id = subjectId, code, captured_offline = true }, null, SiteId: w.SiteId), ct), ct);
        throw code == Wrenchwell.Modules.Retention.Contracts.RecordSigningCodes.OfflineSharedDevice
            ? new CodedException(Forbidden, code, Wrenchwell.Modules.Retention.Contracts.RecordSigningCodes.OfflineSharedText)
            : new CodedException(Conflict, code, Wrenchwell.Modules.Retention.Contracts.RecordSigningCodes.FirstOnlineText);
    }

    /// <summary>
    /// PEN-21 / PEN-22: the session's first signing time, stamped once in the signing's transaction. Run 9 R3-FIX A: the method is passed so only a
    /// signing with the credential and the second factor stamps the first two-component time (a Simple or credential-only signing never does).
    /// </summary>
    private async Task MarkFirstSignedAsync(DateTimeOffset now, string method, CancellationToken ct)
    {
        // Run 9 Gate 4 S2 (K757): an offline device-PIN signing is never the session's first (online) signing, so it never stamps it
        if (method == SignatureAuthMethods.DevicePinOffline) return;
        if (actor.SessionId is { } sid) await stepUp.MarkFirstSignedAsync(sid, now, method, ct);
    }

    /// <summary>
    /// Run 9 Gate 4 S6: a person holding an external account (sign-only or external read, app.external_account) never signs a work order record,
    /// whatever role permissions were given to them (re-checked here, not left to the role alone): 403 signature_not_expected.
    /// </summary>
    private async Task EnsureNotExternalAsync(CancellationToken ct)
    {
        if (actor.ActorKind != ActorKind.User) return;
        if (await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct))
            throw new CodedException(Forbidden, SignatureCodes.NotExpected, "An external account signs only the record slots it is assigned.");
    }

    private static string? Trimmed(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > max ? s.Trim()[..max] : s.Trim();

    /// <summary>
    /// PEN-19 / K521 (D38 audit.view): re-checks a work-order signature. No stored content (signed before Run 9, or a subject type with no
    /// signing path) is content_not_stored, never verified; stored content that no longer hashes to record_hash is stored_content_altered; a
    /// superseded signature is superseded_stored_only; a step is rebuilt live (changed_after_signing when it differs). The closeout kinds and
    /// addenda are signed on a closed order, which the M044 seal freezes, so their stored content is the live content. Audited
    /// (workorders.signature.verified) in the caller's transaction.
    /// </summary>
    public async Task<Wrenchwell.Modules.Retention.Contracts.VerifyResultView> VerifyAsync(Guid id, CancellationToken ct = default)
    {
        var s = await db.Set<Signature>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        var w = await orders.VisibleOrderAsync(s.WorkOrderId, ct);
        var stored = await db.Set<SignatureContent>().AsNoTracking().Where(c => c.SignatureId == s.Id).Select(c => c.SignedContent).SingleOrDefaultAsync(ct);
        // Run 15 R1 (REC-10, spec Pack D R1 4.7): the one classifier; a step is rebuilt live, another subject is sealed with its closed order (its
        // stored content is the live content), a superseded signature is checked stored-only
        JsonElement? live = null;
        string? key = null;
        if (s.State == SignatureValues.Signed && s.SubjectType == SignatureValues.SubjectWorkOrderStep)
        {
            key = "id";
            if (await db.Set<WorkOrderStep>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == s.SubjectId, ct) is { } liveStep)
            {
                using var stepDoc = JsonDocument.Parse(StepContent(liveStep).ToJsonString());
                live = stepDoc.RootElement.Clone();
            }
        }
        else if (s.State == SignatureValues.Signed && stored is not null)
        {
            using var sealedDoc = JsonDocument.Parse(stored);
            live = sealedDoc.RootElement.Clone();
        }

        var result = Wrenchwell.Modules.Retention.Contracts.SignatureVerifier.Classify(new Wrenchwell.Modules.Retention.Contracts.SignatureVerifyInput(stored, s.RecordHash, s.SubjectId, key,
            s.State == SignatureValues.Signed ? _ => live : null, null, SignaturePolicy.RecordHash));
        // a signed step whose row cannot be read is not the content signed (never "superseded")
        if (s.State == SignatureValues.Signed && s.SubjectType == SignatureValues.SubjectWorkOrderStep && result == Wrenchwell.Modules.Retention.Contracts.VerifyResults.SupersededStoredOnly)
            result = Wrenchwell.Modules.Retention.Contracts.VerifyResults.ChangedAfterSigning;

        var hash = Convert.ToHexString(s.RecordHash).ToLowerInvariant();
        await audit.WriteAsync(new AuditEntry(SignatureEvents.Verified, SignatureEntityTypes.Signature, s.Id, null,
            new { work_order_id = w.Id, subject_type = s.SubjectType, subject_id = s.SubjectId, result, hash_alg = s.HashAlg, record_version = s.RecordVersion }, null, SiteId: w.SiteId), ct);
        return new Wrenchwell.Modules.Retention.Contracts.VerifyResultView(s.Id, result, hash, s.HashAlg, s.RecordVersion);
    }

    /// <summary>PEN-19-AC2: the content exactly as signed (or the legacy notice when none was stored).</summary>
    public async Task<Wrenchwell.Modules.Retention.Contracts.AsSignedView> AsSignedAsync(Guid id, CancellationToken ct = default)
    {
        var s = await db.Set<Signature>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        await orders.VisibleOrderAsync(s.WorkOrderId, ct);
        var stored = await db.Set<SignatureContent>().AsNoTracking().Where(c => c.SignatureId == s.Id).Select(c => c.SignedContent).SingleOrDefaultAsync(ct);
        if (stored is null) return new Wrenchwell.Modules.Retention.Contracts.AsSignedView(s.Id, null, s.RecordVersion, s.HashAlg, Wrenchwell.Modules.Retention.Contracts.VerifyResults.LegacyNotice);
        using var doc = JsonDocument.Parse(stored);
        return new Wrenchwell.Modules.Retention.Contracts.AsSignedView(s.Id, doc.RootElement.Clone(), s.RecordVersion, s.HashAlg, null);
    }

    // ------------------------------------------------------------------------------------------------ read (D2)

    public async Task<SignatureView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var s = await db.Set<Signature>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        await orders.VisibleOrderAsync(s.WorkOrderId, ct);
        return View(s, !await HashMatchesAsync(s, ct));
    }

    /// <summary>The signatures of a work order's subjects (for the detail and inspection record screens).</summary>
    public async Task<IReadOnlyList<SignatureView>> OfOrderAsync(Guid workOrderId, CancellationToken ct = default)
    {
        await orders.VisibleOrderAsync(workOrderId, ct);
        var rows = await db.Set<Signature>().AsNoTracking().Where(x => x.WorkOrderId == workOrderId).OrderBy(x => x.SignedAt).ThenBy(x => x.Id).ToListAsync(ct);
        var result = new List<SignatureView>();
        foreach (var s in rows) result.Add(View(s, !await HashMatchesAsync(s, ct)));
        return result;
    }

    /// <summary>Spec 10.1: whether the live content of the subject still hashes to the stored record hash.</summary>
    private async Task<bool> HashMatchesAsync(Signature s, CancellationToken ct)
    {
        if (s.SubjectType != SignatureValues.SubjectWorkOrderStep) return true;
        var step = await db.Set<WorkOrderStep>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == s.SubjectId, ct);
        return step is not null && StepHash(step).AsSpan().SequenceEqual(s.RecordHash);
    }

    private static SignatureView View(Signature s, bool changed) =>
        new(s.Id, s.SubjectType, s.SubjectId, s.WorkOrderId, s.SignerUserId, s.SignerName, s.SignerRole, s.MeaningId, s.MeaningLabel, s.Level, s.AuthMethod, s.DeviceClass,
            s.SignedAt, s.OccurredAt, Convert.ToHexString(s.RecordHash).ToLowerInvariant(), s.State, s.SupersededAt, s.SupersedeReason, changed,
            changed ? SignatureCodes.ChangedAfterSigning : null, s.HashAlg, s.RecordVersion);

    private static object AuditValues(Signature s, WorkOrder w) => new
    {
        work_order_id = w.Id, number = w.Number, subject_type = s.SubjectType, subject_id = s.SubjectId, signer_user_id = s.SignerUserId, signer_name = s.SignerName,
        signer_role = s.SignerRole, meaning_id = s.MeaningId, meaning = s.MeaningLabel, level = s.Level, auth_method = s.AuthMethod, device_class = s.DeviceClass,
        signed_at = s.SignedAt, occurred_at = s.OccurredAt, record_hash = Convert.ToHexString(s.RecordHash).ToLowerInvariant(),
        record_version = s.RecordVersion, hash_alg = s.HashAlg, client_time = s.ClientTime, device_id = s.DeviceId, // Run 9 R3 (spec 7)
    };

    // ------------------------------------------------------------------------------------------------ the record hash (F63)

    /// <summary>
    /// The signed content of a step: what the person signed (identity, label, type, result and values, note, who and when, the
    /// meaning and the signature link). Row bookkeeping (row version, updated at) is not content. Times are taken at the
    /// database's microsecond precision, so a value read back hashes the same.
    /// </summary>
    internal static byte[] StepHash(WorkOrderStep s)
    {
        using var doc = JsonDocument.Parse(StepContent(s).ToJsonString());
        return SignaturePolicy.RecordHash(doc.RootElement);
    }

    /// <summary>Run 9 R3 (D33): the step content as signed (stored in app.signature_content; <see cref="StepHash"/> hashes it).</summary>
    internal static JsonObject StepContent(WorkOrderStep s)
    {
        return new JsonObject
        {
            ["id"] = s.Id.ToString(), ["workOrderId"] = s.WorkOrderId.ToString(), ["workOrderAssetId"] = s.WorkOrderAssetId?.ToString(), ["sequence"] = s.Sequence,
            ["stepType"] = s.StepType, ["label"] = s.Label, ["helpText"] = s.HelpText, ["result"] = s.Result, ["valueText"] = s.ValueText,
            ["valueNumber"] = s.ValueNumber?.ToString(CultureInfo.InvariantCulture), ["unit"] = s.Unit, ["choiceValue"] = s.ChoiceValue, ["note"] = s.Note,
            ["skipReason"] = s.SkipReason, ["completedBy"] = s.CompletedBy?.ToString(), ["occurredAt"] = Instant(s.OccurredAt), ["meaningId"] = s.MeaningId?.ToString(),
            ["signatureId"] = s.SignatureId?.ToString(),
        };
    }

    private static string? Instant(DateTimeOffset? t) =>
        t is { } v ? new DateTimeOffset(v.UtcTicks - (v.UtcTicks % TicksPerMicrosecond), TimeSpan.Zero).ToString("O", CultureInfo.InvariantCulture) : null;
}
