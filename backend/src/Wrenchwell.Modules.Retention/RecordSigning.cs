using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 9 R3: a short unit of work of its own for what must outlive a refused request (the records.signature.refused and records.clearance.refused
/// audit rows): the caller's organization, actor, session and request; committed even though the request itself fails (the WorkSideEffects pattern).
/// </summary>
public sealed class RecordsSideEffects(IServiceScopeFactory scopes, IActorContext actor, AppDbContext requestDb)
{

    /// <summary>Run 15 R6 (F1693): the savepoint of the request's signing work (one per request: the outermost mark wins).</summary>
    private const string SigningSavepoint = "ww_signing_work";

    private bool _signingMarked;

    /// <summary>
    /// Run 15 R6 (F1693; Tier 1 candidate): marks the start of a signing's writes in the request's transaction (a savepoint). A refusal raised
    /// after the signing wrote an audit row (the signature's records.signature.signed, a lock hook's row: e.g. 422 pm_performed_date_in_future
    /// from the PM completion of the lock) holds audit.audit_chain_head FOR UPDATE in the request's transaction; its required refusal row, written
    /// in a unit of its own, would wait on that lock until it timed out (a 500 in place of the refusal). <see cref="AuditRefusalAfterRollbackAsync"/>
    /// rolls the signing's writes back to this mark first (a lock taken after a savepoint is released when the savepoint is rolled back to), so the
    /// refusal row is written and the original refusal answered. Returns whether this call set the mark (an outer caller's mark is kept: a
    /// refusal then rolls back to it, which also undoes that caller's audit rows of the same failing request).
    /// </summary>
    public async Task<bool> MarkSigningAsync(CancellationToken ct)
    {
        if (_signingMarked || requestDb.Database.CurrentTransaction is not { } tx) return false;
        await tx.CreateSavepointAsync(SigningSavepoint, ct);
        _signingMarked = true;
        return true;
    }

    /// <summary>Run 15 R6 (F1693): the signing succeeded; the mark this caller set is released (never on an error path: an aborted transaction refuses it).</summary>
    public async Task ReleaseSigningAsync(bool owned, CancellationToken ct)
    {
        if (!owned || !_signingMarked) return;
        _signingMarked = false;
        if (requestDb.Database.CurrentTransaction is { } tx) await tx.ReleaseSavepointAsync(SigningSavepoint, ct);
    }

    /// <summary>
    /// Run 15 R6 (F1693): the required refusal row of a signing (F1620), after the signing's writes are rolled back to the mark (when one is set).
    /// The refused request stores nothing anyway; rolling back first releases the audit chain head the signing's own audit rows locked. A
    /// rollback that fails, or a row that cannot be written, is still the 500 of F1620 (never a clean refusal).
    /// </summary>
    public async Task AuditRefusalAfterRollbackAsync(AuditEntry entry, CancellationToken ct)
    {
        if (_signingMarked && requestDb.Database.CurrentTransaction is { } tx)
        {
            _signingMarked = false;
            try
            {
                await tx.RollbackToSavepointAsync(SigningSavepoint, CancellationToken.None);
            }
            catch (Exception e) when (e is PostgresException or NpgsqlException or InvalidOperationException)
            {
                throw new SigningRefusalNotAuditedException(e);
            }
        }

        await AuditRequiredAsync(entry, ct);
    }

    public async Task RunAsync(Func<IServiceProvider, Task> work, CancellationToken ct = default)
    {
        if (actor.OrgId is not { } org) return;
        await using var scope = scopes.CreateAsyncScope();
        var a = scope.ServiceProvider.GetRequiredService<ActorContext>();
        a.OrgId = org;
        a.ActorId = actor.ActorId;
        a.ActorKind = actor.ActorKind;
        a.ActorName = actor.ActorName;
        a.SessionId = actor.SessionId;
        a.RequestId = actor.RequestId;
        a.SourceAddress = actor.SourceAddress;
        // a refusal row of a machine actor whose source is not an audit source (an AI or sync caller) is recorded with the job source;
        // the actor kind and the refused caller's kind in the payload say who it was
        a.Source = AuditSources.Of(actor.Source); // R1+R2 review fix (item 7): the one allow-list (Audit.Contracts)
        a.ClientOperationKey = actor.ClientOperationKey;
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.BeginTenantScopeAsync(org, ct);
        try
        {
            await work(scope.ServiceProvider);
            await db.CommitTenantScopeAsync(ct);
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>One audit row in its own unit; a failure to write it never replaces the refusal the caller is about to answer.</summary>
    public async Task AuditAsync(AuditEntry entry, CancellationToken ct)
    {
        try
        {
            await RunAsync(sp => sp.GetRequiredService<IAuditWriter>().WriteAsync(entry, ct), ct);
        }
        catch (Exception e) when (e is PostgresException or DbUpdateException or InvalidOperationException)
        {
            // the refusal stands; a refused audit row is never half-written (its own transaction rolled back)
        }
    }

    /// <summary>
    /// Run 15 R1 (PD10, fork F1620): the refusal row of a SIGNING in its own unit, required: a refusal whose audit row cannot be written is a
    /// server error (500), never a clean refusal (the CloseoutService own-transaction pattern). Non-signing refusals keep <see cref="AuditAsync"/>.
    /// </summary>
    public async Task AuditRequiredAsync(AuditEntry entry, CancellationToken ct)
    {
        try
        {
            await RunAsync(sp => sp.GetRequiredService<IAuditWriter>().WriteAsync(entry, ct), ct);
        }
        catch (Exception e) when (e is PostgresException or DbUpdateException or InvalidOperationException)
        {
            throw new SigningRefusalNotAuditedException(e);
        }
    }
}

/// <summary>Run 15 R1 (F1620): a signing refusal whose audit row could not be written; answered 500 (never the refusal itself).</summary>
public sealed class SigningRefusalNotAuditedException(Exception inner)
    : RefusalNotRecordedException("The signing was refused, but the refusal could not be recorded. Try again; if it keeps failing, tell your administrator.", inner);

/// <summary>
/// Run 9 R3 shared signing core of record subjects (pack records and certifications): the session, the sign-only account, the SSO-only rule
/// (K522), the step-up mode of the type (K523) and the ceremony of the one signing service, then the session's first-signing stamp. The caller
/// has already checked the subject, the slot rules and separation of duties, and inserts the signature after this.
/// </summary>
public sealed class RecordSigningCore(IClock clock, IActorContext actor, ISigningCeremony ceremony, ISignatureStepUp stepUp, PackRecordAccess access,
    StepUpSettingService stepUps, SigningDeviceCheck devices)
{
    public sealed record Checked(SigningCeremonyResult Result, SigningSession Session, bool SharedDevice);

    /// <summary>The session of the caller (an ended session is "sign in again"), and whether it is a shared device.</summary>
    public async Task<(SigningSession Session, bool Shared)> SessionAsync(CancellationToken ct)
    {
        var session = actor.SessionId is { } sid ? await stepUp.SessionAsync(sid, ct) : null;
        if (session is null || session.UserId != actor.ActorId) throw new UnauthenticatedException("Your session ended. Sign in again to sign.");
        return (session, SignaturePolicy.DeviceClass(session.Kind, session.SharedDeviceDeclared) == DeviceClasses.Shared);
    }

    /// <summary>
    /// What is asked, then the ceremony: a sign-only person gives the password and the code at every signing (D10); Part 11 gives both, or the
    /// password again in a personal session that already signed when the type's approved step-up mode is session_relaxed (K523); an SSO-only
    /// person cannot give a Part 11 password (K522, named code). Simple follows the D9 device rules.
    /// </summary>
    public async Task<Checked> VerifyAsync(Guid typeId, string level, string subjectType, Guid subjectId, Guid siteId, DateOnly siteToday, string? password, string? code,
        (SigningSession Session, bool Shared) s, CancellationToken ct)
    {
        var now = clock.UtcNow;
        // Run 15 R2 (REC-30, PD15): the device check first (off by default; Part 11 with the pack on at the record's site only)
        if (level == PackSignatureLevels.Part11) await devices.EnsureAsync(siteId, s.Session, ct);
        // Run 15 R2 (REC-18, RC10): a badge sign-in never gives a Part 11 signature (a declared shared device keeps the both-every-time rule)
        if (level == PackSignatureLevels.Part11 && s.Session.Kind == SignaturePolicy.SessionKindSharedDevice)
            throw new CodedException(403, SigningR2Codes.BadgeSessionNotAllowed, SigningR2Codes.BadgeSessionNotAllowedText);
        // Run 15 R2 (REC-20, F1603): a recalled credential signs nothing until the person sets a new password (every tenant)
        // Run 15 R3 (REC-31): and a password that aged during a live session while the regulated records pack is on at the site
        if (await stepUp.CredentialBlockAsync(actor.ActorId, siteId, ct) is not null)
            throw new CodedException(403, SigningR2Codes.CredentialResetPending, SigningR2Codes.CredentialResetPendingText);
        var account = await access.SignOnlyAccountAsync(ct);
        if (account is not null && (account.Status != R3Values.AccountActive || account.ExpiresAt <= now))
            throw new CodedException(403, RecordSigningCodes.AccountExpired, RecordSigningCodes.AccountExpiredText);
        string? requirement = null;
        if (account is not null) requirement = SigningCeremonyRequest.RequireBoth;
        else if (level == PackSignatureLevels.Part11)
        {
            // Run 9 R3-FIX A: "already signed in the session" means a signing with both components (first_two_factor_signed_at), never any signing
            requirement = !s.Shared && s.Session.FirstTwoFactorSignedAt is not null && await stepUps.ModeAsync(typeId, siteToday, ct) == R3Values.StepUpRelaxed
                ? SigningCeremonyRequest.RequireInSession
                : SigningCeremonyRequest.RequireBoth;
        }

        if (requirement is not null && !await stepUp.HasPasswordAsync(actor.ActorId, ct))
            throw new CodedException(403, RecordSigningCodes.SsoPasswordUnavailable, RecordSigningCodes.SsoPasswordText);
        // Run 15 R2 (REC-15, PD9): both components means the password and an authenticator app; a passkey-only person is refused by name before
        // the ceremony (never a failed attempt, nothing counted)
        if (requirement == SigningCeremonyRequest.RequireBoth && !await stepUp.HasAuthenticatorAppAsync(actor.ActorId, ct))
            throw new CodedException(403, SigningR2Codes.SecondFactorUnavailable, SigningR2Codes.SecondFactorUnavailableText);
        var result = await ceremony.VerifyAsync(new SigningCeremonyRequest(level, subjectType, subjectId, siteId, password, null, code, requirement, RecordSigningEvents.AttemptFailed), ct);
        return new Checked(result, s.Session, s.Shared);
    }

    /// <summary>
    /// PEN-21 / PEN-22: stamps the session's first signing time, once, in the signing's transaction (R3-FIX A: and the first two-component one,
    /// once). The callers ignore whether this call set a stamp (R3-FIX2 R3d-5: comment only).
    /// </summary>
    public Task MarkFirstSignedAsync(Guid sessionId, string authMethod, CancellationToken ct) => stepUp.MarkFirstSignedAsync(sessionId, clock.UtcNow, authMethod, ct);

    public static string HashPrefix(byte[] hash) => Convert.ToHexString(hash).ToLowerInvariant()[..12];

    /// <summary>Run 15 R1 (REC-05, D3): the stored label snapshot wins; a row signed before M264 falls back to the live label and says so (RC12).</summary>
    public static RecordSignatureView View(RecordSignature s, string? liveLabel) => new(s.Id, s.SlotNo, s.SignerUserId, s.SignerNamePrinted, s.Meaning, s.MeaningLabel ?? liveLabel, s.SignedAt,
        s.ClientTime, s.CapturedOffline, s.RecordVersion, s.HashAlg, HashPrefix(s.RecordHash), s.Level, s.AuthMethod, s.SessionId, s.OverrideReason, s.PackRecordId,
        s.CertificationId)
    {
        MeaningLabelSnapshot = s.MeaningLabel is not null, ContentVersionId = s.ContentVersionId, SubjectKind = s.SubjectKind, PackRecordAddendumId = s.PackRecordAddendumId,
    };

    /// <summary>Run 15 R1 (REC-02): the content version id and number an audit payload of a signing names (null when none).</summary>
    public static async Task<object?> ContentVersionAuditAsync(AppDbContext db, Guid? id, CancellationToken ct)
    {
        if (id is not { } v) return null;
        var version = await db.Set<PackContentVersion>().AsNoTracking().Where(x => x.Id == v).Select(x => x.Version).SingleOrDefaultAsync(ct);
        return new { id = v, version };
    }

    public static AuditSignatureFields AuditFields(RecordSignature s) => new(s.SignerUserId, s.Meaning, s.SignedAt, s.RecordHash);

    /// <summary>
    /// Run 15 R4 (REC-52, PD14, RS-4): a sign-only account at part11 while the regulated records pack is on at the site is refused
    /// external_signer_part11_refused (<paramref name="status"/>: 403 at signing, 422 at slot assignment) unless the protected setting
    /// regulated_records.allow_external_signers_part11 in force at the site allows it. A simple level and a staff person are unchanged.
    /// </summary>
    public static async Task EnsureExternalSignerAsync(AppDbContext db, RegulatedRecordsPack pack, IClock clock, bool signOnly, string level, Guid siteId, int status, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentNullException.ThrowIfNull(clock);
        if (!signOnly || level != PackSignatureLevels.Part11 || !await pack.IsOnAsync(siteId, ct)) return;
        var day = await R5Reads.LocalDateAsync(db, siteId, clock.UtcNow, ct);
        if (ExternalSignerRule.Refuses(true, level, true, await ExternalSignerRule.AllowedAsync(db, siteId, day, ct)))
            throw new CodedException(status, ExternalSignerRule.Code, ExternalSignerRule.Text);
    }

    /// <summary>The active people holding a role now (for notices to a role).</summary>
    public static async Task<List<Guid>> RoleHoldersAsync(AppDbContext db, Guid roleId, DateTimeOffset now, CancellationToken ct) =>
        await (from ra in db.Set<RoleAssignment>().AsNoTracking()
               join u in db.Set<AppUser>().AsNoTracking() on ra.UserId equals u.Id
               where ra.RoleId == roleId && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now) && u.Status == "active"
               select u.Id).Distinct().ToListAsync(ct);

    internal static bool IsUnique(DbUpdateException e) => e.InnerException is PostgresException { SqlState: "23505" };

    internal static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>The config list value of a list by name (case-insensitive) and code, active.</summary>
    internal static async Task<ConfigListValue?> ListValueAsync(AppDbContext db, string listName, string code, CancellationToken ct)
    {
        var normalized = listName.Trim().ToLowerInvariant();
        return await (from v in db.Set<ConfigListValue>().AsNoTracking()
                      join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                      where l.NameNormalized == normalized && v.Code == code && v.Active
                      select v).FirstOrDefaultAsync(ct);
    }
}

/// <summary>
/// Run 9 R3 record signatures by slot (PEN-19 to PEN-22, PEN-24 to PEN-27; spec 3.1, 3.2; forks K519 to K526). A signing locks the pack record
/// row (FOR UPDATE: two signings of one record are serialized, so slot order, single-slot uniqueness and group completion are decided on
/// committed rows), compares the record version, checks the slot (order of the earlier required slots, meaning, expected signer, identity
/// attestation, separation of duties as data with an allowed override), the offline rules (first online, never on a shared device), then the
/// factors through the one signing ceremony; it stores the canonical content with record_version and hash_alg, stamps the session's first
/// signing and audits records.signature.signed (and records.slot.completed when a group slot completes, records.separation.overridden with the
/// notice when an override was used) in the same transaction. A refusal stores nothing and is audited (records.signature.refused, ids and codes
/// only) in a unit of its own. Only a person signs (HumanSigner, D9).
/// </summary>
public sealed class RecordSignatureService(
    AppDbContext db, IAuditWriter audit, IClock clock, IActorContext actor, PackRecordAccess access, PackRecordService records, RecordSigningCore core,
    RecordsSideEffects side, INotifier notifier, StepUpSettingService stepUps, Wrenchwell.Modules.Identity.Contracts.IQualificationGate qualifications,
    IRecordVisibility visibility, RegulatedActorGate gate, InspectionEligibilityService eligibility, PackPinSigning pins, IPackRecordRepairers repairers,
    Wrenchwell.Modules.Config.Contracts.RegulatedRecordsPack regulatedRecords, IAccessEvaluator delegations, IPolicyAckGate policyAcks, Part11SignerChecks part11Checks)
{
    public const string Entity = "Signature";
    private const int OverrideMin = 10;
    private const int ReasonMin = 3;
    private const int ReasonMax = 1000;

    /// <summary>
    /// Run 12 Gate 4 self-close review round 2 (CR2-5, ruling F1105; the F880 order): a person acting through a refused source (an import or a
    /// sync replay under a person's id) is site-evaluated, so the record is loaded under visibility first: an unknown or unseen record is the
    /// unknown-id 404 with no refusal row; a visible one then meets the person-only guard (403, one row). Actor kinds that are not evaluated
    /// against a person's site grants (AI, rule, job, service account; F893, F522) keep the guard first, before any load.
    /// </summary>
    private async Task VisibleBeforeGuardAsync(Guid recordId, CancellationToken ct)
    {
        // Run 14 R5 (F1430, refined to F1105 exactly): a person acting through a refused source meets visibility first (unseen = the unknown 404,
        // no row) on every layout, R5 included; non-person actor kinds keep the guard first (403). No layout key changes this order.
        if (actor.ActorKind == ActorKind.User && RegulatedActorGuard.IsRefusedSource(actor.Source))
            _ = await records.VisibleAsync(recordId, track: false, ct);
    }

    public async Task<RecordSignatureView> SignAsync(Guid recordId, SignRecordSlot req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        EnsureNoOtherSigner(req);
        await RegulatedActorSignAsync(recordId, req, ct);
        return await SignCoreAsync(recordId, req, null, ct);
    }

    /// <summary>
    /// Run 15 R2 (REC-19-AC2, spec 4.3 item 1): the signer is always the session owner; a body naming another signer (signerUserId, signer,
    /// onBehalfOf) is refused 422 naming the field, before anything is read.
    /// </summary>
    internal static void EnsureNoOtherSigner(SignRecordSlot req)
    {
        foreach (var (field, value) in new[] { ("signerUserId", req.SignerUserId), ("signer", req.Signer), ("onBehalfOf", req.OnBehalfOf) })
        {
            if (value is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
                throw new ValidationException(field, $"A signature is always given by the signed-in person. Remove {field} and sign as yourself.");
        }
    }

    /// <summary>The person-only gate of a slot signature (S27, F522, F588), before the record is read under the pack_records rules.</summary>
    private async Task RegulatedActorSignAsync(Guid recordId, SignRecordSlot req, CancellationToken ct)
    {
        await VisibleBeforeGuardAsync(recordId, ct); // Run 12 Gate 4 (CR2-5, F1105)
        // Run 12 R1c (S27, F502, F522, F588): a regulated Run 12 type refuses every non-person by name with one refusal row (no records.signature.refused
        // beside it); a Run 9 regulated type keeps signature_human_only, now for the import, rule, sync, AI and system sources under a person's id too
        if (await gate.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionSign, ct) == RegulatedActorGate.Outcome.Run9SourceRefused)
        {
            await RefusedAsync(recordId, null, req.SlotNo, SignatureCodes.HumanOnly, "human_only", ct);
            throw new CodedException(403, SignatureCodes.HumanOnly, HumanSigner.Message);
        }

        if (!HumanSigner.IsPerson(actor.ActorKind))
        {
            await RefusedAsync(recordId, null, req.SlotNo, SignatureCodes.HumanOnly, "human_only", ct);
            HumanSigner.Ensure(actor.ActorKind);
        }

        // Run 15 R1 (REC-13, QA finding REC13): a person acting through a refused source (an import, a rule, a sync replay, an AI hook or a system
        // path under a person's id) is refused human_only on every record type, before the session is read (the record was loaded under
        // visibility first, F1105: an unseen record is the unknown-id 404 with no row); one refusal row, no signature
        if (RegulatedActorGuard.IsRefusedSource(actor.Source))
        {
            await RefusedAsync(recordId, null, req.SlotNo, SignatureCodes.HumanOnly, "human_only", ct);
            throw new CodedException(403, SignatureCodes.HumanOnly, HumanSigner.Message);
        }
    }

    /// <summary>
    /// Run 13 R2 (FL8, contract 7): the slot signature of a record the caller created through the internal path (a driver acting through
    /// checklists.execute holds no pack_records.sign or view): the record is read without the pack_records rules (the caller decided its own
    /// permission at the record's site) and the signer's PIN was verified by the caller before it wrote anything (<paramref name="verified"/>).
    /// </summary>
    internal async Task<RecordSignatureView> SignInternalAsync(Guid recordId, SignRecordSlot req, RecordSigningCore.Checked? verified, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        await RegulatedActorSignAsync(recordId, req, ct);
        return await SignCoreAsync(recordId, req, new InternalSigning(verified), ct);
    }

    private sealed record InternalSigning(RecordSigningCore.Checked? Verified);

    private async Task<RecordSignatureView> SignCoreAsync(Guid recordId, SignRecordSlot req, InternalSigning? inner, CancellationToken ct)
    {
        // PEN-25-AC3: a sign-only account past its expiry is refused by name (before the record is looked up), even before the Worker job ran
        if (!await access.SignOnlyActiveAsync(clock.UtcNow, ct)) throw new CodedException(403, RecordSigningCodes.AccountExpired, RecordSigningCodes.AccountExpiredText);

        PackRecord row;
        RecordType type;
        if (inner is null)
        {
            (row, type) = await records.VisibleAsync(recordId, track: false, ct);
            try
            {
                await records.EnsureAsync(Actions.Sign, row.SiteId, ct);
            }
            catch (ForbiddenException)
            {
                if (actor.ActorKind != ActorKind.User || !await delegations.HasActiveDelegationAsync(actor.ActorId, Areas.PackRecords, ct)) throw;
                // Run 15 R2 (REC-19, RC5): a delegate refused the sign verb at the record's site is answered by name, with its refusal row
                await RefusedAsync(row.Id, type.Code, req.SlotNo, SigningR2Codes.DelegateNotAllowed, "delegate", ct);
                throw new ForbiddenException(SigningR2Codes.DelegateNotAllowedText, $"{Areas.PackRecords}.{Actions.Sign}", row.SiteId, SigningR2Codes.DelegateNotAllowed);
            }
        }
        else
        {
            row = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct) ?? throw new NotFoundException(PackRecordService.Entity);
            type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        }

        // two signings of one record are serialized on its row: order, uniqueness and group completion read committed rows
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {recordId} FOR UPDATE", ct);
        row = await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == recordId, ct);
        // Run 15 R6 (F1693): the signing's writes start here; a refusal raised after one of its audit rows (the lock's PM completion: 422
        // pm_performed_date_in_future) rolls them back to this mark before its required refusal row is written (RefusedAsync)
        var marked = await side.MarkSigningAsync(ct);
        try
        {
            var view = await SignLockedAsync(row, type, req, inner, ct);
            await side.ReleaseSigningAsync(marked, ct);
            return view;
        }
        catch (CodedException ex) when (ex.Code is not (SignatureCodes.CredentialInvalid or SignatureCodes.Throttled))
        {
            var reason = ex.Extensions is { } x && x.TryGetValue("reason", out var r) ? r as string : null;
            // Run 14 R5 (REF-53-AC2, REF-57): a template_required refusal names the template codes in its row
            var templates = ex.Extensions is { } y && y.TryGetValue("templates", out var tc) ? tc : null;
            await RefusedAsync(row.Id, type.Code, req.SlotNo, ex.Code!, reason, ct, templates, PolicyDocumentIds(ex));
            throw;
        }
    }

    private async Task<RecordSignatureView> SignLockedAsync(PackRecord row, RecordType type, SignRecordSlot req, InternalSigning? inner, CancellationToken ct)
    {
        var me = actor.ActorId;
        var now = clock.UtcNow;
        if (req.RecordVersion is { } v && v != row.RecordVersion)
            throw new CodedException(409, RecordSigningCodes.RecordVersionChanged, RecordSigningCodes.VersionChangedText);
        var rules = await RulesAsync(type.Id, ct);
        // Run 13 R3 (FLT-40, spec 5 slots_when): a layout may make a slot apply only when a field holds a value (own report: slot 1; outside: slot 2)
        if (PackLayout.Of(type, row.LayoutVersion) is { } slotLayout) rules = PackSlotConditions.Applicable(slotLayout, rules, PackRecordFields.Read(row.Fields));
        if (rules.Count == 0) throw new CodedException(409, SignatureCodes.NotExpected, "This record type has no signature slots. Use the record's sign action.");
        // Run 9 R3-FIX D: a slotted type always compares the version the signer saw (no recordVersion never skips the staleness check)
        if (req.RecordVersion is null) throw new ValidationException("recordVersion", "recordVersion required: give the version of the record you read.");
        if (req.SlotNo is not { } slotNo) throw new ValidationException("slotNo", "Choose the slot you sign.");
        var rule = rules.SingleOrDefault(r => r.SlotNo == slotNo) ?? throw new CodedException(409, SignatureCodes.NotExpected, $"This record type has no slot {slotNo}.");
        var meaning = CleanOf(req.Meaning);
        if (meaning is not null && !string.Equals(meaning, rule.MeaningCode, StringComparison.OrdinalIgnoreCase))
            throw new CodedException(422, RecordSigningCodes.MeaningNotAllowed, $"Slot {rule.SlotNo} is signed with the meaning {rule.MeaningCode}.");
        // Run 15 R1 (REC-08, F1618): the slot's list value must still be active (a retired pack-added value refuses, naming it); its label is read
        // in this request and stored with the signature (D3)
        var meaningValue = await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == rule.MeaningId).Select(v => new { v.Label, v.Active }).SingleOrDefaultAsync(ct);
        if (meaningValue is { Active: false })
            throw new CodedException(422, RecordSigningCodes.MeaningRetired, RecordSigningCodes.MeaningRetiredText(meaningValue.Label),
                new Dictionary<string, object?> { ["meaning"] = rule.MeaningCode, ["label"] = meaningValue.Label });
        var meaningLabel = SignatureSnapshots.Bound(meaningValue?.Label) ?? SignatureSnapshots.Bound(rule.MeaningCode);
        // Run 13 R2 (FL8, contract 8; FLT-23 AC3): a PIN only on a slot whose pack data allows one (422 pin_not_allowed before anything is checked)
        var allowPin = await pins.AllowPinAsync(type, slotNo, row.SiteId, ct);
        if (!allowPin && CleanOf(req.Pin) is not null) throw new CodedException(422, PackPinCodes.PinNotAllowed, "This signature is not given with a PIN. Sign it as the screen asks.");

        var signatures = await db.Set<RecordSignature>().AsNoTracking().Where(s => s.PackRecordId == row.Id && s.SlotNo != null).ToListAsync(ct);
        var roster = await db.Set<RecordSlotAssignment>().AsNoTracking().Where(a => a.PackRecordId == row.Id && a.WithdrawnAt == null).ToListAsync(ct);
        var mine = signatures.Where(s => s.SlotNo == slotNo).ToList();
        // the expected signer: a group slot's roster (asked first: a person off the roster is never "already signed"); a single slot's
        // assignees when it has any; a sign-only person only where assigned
        var assigned = roster.Where(a => a.SlotNo == slotNo).Select(a => a.AssignedUserId).ToHashSet();
        var account = await access.SignOnlyAccountAsync(ct);
        // Run 9 R3-FIX C: a sign-only account signs only its own record type and slot (re-checked here: an assignment outside it never counts)
        if (account is not null && !await AccountScopeAllowsAsync(account, type.Id, slotNo, rule.Id, ct))
            throw new CodedException(403, SignatureCodes.NotExpected, "You are not expected to sign this slot.");
        var mustBeAssigned = rule.SignerMode == R3Values.GroupMode || assigned.Count > 0 || account is not null;
        if (rule.SignerMode == R3Values.GroupMode && !assigned.Contains(me) && !mine.Any(s => s.SignerUserId == me))
            throw new CodedException(403, SignatureCodes.NotExpected, "You are not expected to sign this slot.");
        if (Complete(rule, mine, roster) || mine.Any(s => s.SignerUserId == me))
            throw new CodedException(409, SignatureCodes.AlreadySigned, "This slot is already signed.");
        // Run 12 R1c (S5f): a locked record takes addenda only (after the already-signed answer, so a doubled final signature keeps its code, SAF-18 AC7);
        // Run 12 R3 (S36, SAF-29-AC2): a slot marked allow_after_lock is still acknowledged by its roster (never an edit of the record)
        var afterLock = row.LockedAt is not null;
        if (afterLock && !rule.AllowAfterLock) throw PackRecordService.Locked();
        foreach (var earlier in rules.Where(r => r.SlotNo < slotNo && r.Required).OrderBy(r => r.SlotNo))
        {
            if (!Complete(earlier, signatures.Where(s => s.SlotNo == earlier.SlotNo).ToList(), roster))
                throw new CodedException(409, RecordSigningCodes.OutOfOrder, RecordSigningCodes.OutOfOrderText(earlier.SlotNo, earlier.SlotLabel, earlier.MeaningCode));
        }

        // Run 12 R1c (S5f slot_signers, SAF-18 AC4): a slot whose layout names a user_ref field is signed only by the person in that field
        var layout = PackLayout.Of(type, row.LayoutVersion);
        // Run 14 R5 (spec 2.4, 3.9, RR20; REF-57): the layout's verb at the record's site, then the signing-path template check (role ASSIGNMENTS at
        // the record's site; a sign-only account issued for this type and slot passed its scope check above), before the named-signer check
        await records.EnsureLayoutVerbAsync(layout, row.SiteId, ct);
        await records.EnsureSigningTemplateAsync(layout, row.SiteId, account is not null, ct);
        await records.EnsureSlotTemplateAsync(layout, row.SiteId, slotNo, account is not null, ct); // Run 15 R2 (REC-27, RC4): per-meaning authority
        // Run 13 R3 (FLT-36 AC1, FLT-37 AC1; opt-in layout data slot_signer_check): the certify items are checked before the slot signer (an empty
        // inspector field has no signer yet) and a person who is not the named signer is answered with the layout's status (409); other layouts as before
        var signerCheck = PackSlotConditions.SignerCheck(layout);
        var certifyFirst = signerCheck.AfterCertify && layout is not null && rules.Where(r => r.Required).All(r => r.SlotNo == slotNo
            || Complete(r, signatures.Where(s => s.SlotNo == r.SlotNo).ToList(), roster));
        if (certifyFirst && !afterLock) await records.EnsureCertifyAllAsync(layout!, row, ct); // Run 14 R5 (REF-53-AC4): one refusal listing all

        if (layout?.SlotSigner(slotNo) is { } signerField
            && !(Guid.TryParse(PackRecordFields.Read(row.Fields).GetValueOrDefault(signerField), out var named) && named == me))
            throw new CodedException(signerCheck.Status, PackRecordR12Codes.NotSlotSigner, PackRecordR12Codes.NotSlotSignerText);
        // Run 12 R1c (S5e, S5f, F501, F503): the signature that completes the last required slot is the final one: its certify fields are
        // checked first, and it locks the record in this transaction when the layout locks on signing
        var requiredSlots = rules.Where(r => r.Required).Select(r => r.SlotNo).ToList();
        var pending = new RecordSignature { SignerUserId = me, SlotNo = slotNo };
        var completedAfter = rules
            .Where(r => r.Required && Complete(r, [.. signatures.Where(s => s.SlotNo == r.SlotNo), .. r.SlotNo == slotNo ? [pending] : Array.Empty<RecordSignature>()], roster))
            .Select(r => r.SlotNo).ToList();
        var final = !afterLock && layout is not null && requiredSlots.Count > 0 && requiredSlots.All(completedAfter.Contains);
        if (final)
        {
            await FleetR4LayoutRules.EnsureEntriesClearedAsync(db, type, row, ct); // Run 13 R4 (FLT-48-AC3, FLT-49-AC3): every entry_clearance item closed first
            // Run 12 R3 (SAF-31) and Run 14 R5 (REF-53-AC4): the certify fields, the must_be_true statements and the required entry kinds, listed together
            await records.EnsureCertifyAllAsync(layout!, row, ct);
        }

        var locks = final && PackLockRule.LocksAt(type.Regulated, layout!.LockOnSigning, requiredSlots, completedAfter);
        // Run 14 R5 (G1, G2; spec 4; RR18): at the final signature of a layout with record hooks, preconditions or on_lock effects, the asset row is
        // locked first (two starts of one appliance serialize), the module's hooks derive their fields, the preconditions decide (refusals audited by
        // the caller in their own unit) and their frozen evidence is written; all before the content is hashed
        var r5Hooks = final ? records.R5Hooks(type.Code) : [];
        var hasPreconditions = final && layout!.Json["sign_preconditions"] is System.Text.Json.Nodes.JsonArray { Count: > 0 };
        var hasLockEffects = locks && layout!.Json[PackRecordEffects.OnLock] is System.Text.Json.Nodes.JsonArray { Count: > 0 };
        if (final && (r5Hooks.Count > 0 || hasPreconditions || hasLockEffects))
        {
            if (row.AssetId is { } lockedAsset) await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.asset WHERE id = {lockedAsset} FOR UPDATE", ct);
            // the preconditions first: they write no audit row, so a refusal's own-unit audit row never waits on the audit chain head a hook's
            // audit row holds in this transaction (REF-48-AC3: the refusal row was lost behind it); their evidence is in the fields the hooks read
            if (hasPreconditions)
                row = await records.WriteSignatureFieldsAsync(row, await records.Preconditions.EnsureAsync(layout!.Json, row, PackRecordFields.Read(row.Fields), ct), ct);
            foreach (var hook in r5Hooks)
            {
                if (await hook.PrepareFinalSignAsync(await records.HookContextAsync(row, type, ct), ct) is { Count: > 0 } derived)
                    row = await records.WriteSignatureFieldsAsync(row, derived, ct);
            }
        }

        // Run 15 R7 (FDA-39 O1, spec 4.8): the signature that locks the record into its closing status needs the fields that status requires
        // (required_for_status, layout data), as a status change does (422 required_fields_missing; nothing is signed)
        if (locks) FleetR4LayoutRules.EnsureFieldsForStatus(layout!.Json, PackRecordFields.Read(row.Fields), layout.LockedStatus ?? Run12SafetyValues.LockedStatus);
        if (mustBeAssigned && !assigned.Contains(me)) throw new CodedException(403, SignatureCodes.NotExpected, "You are not expected to sign this slot.");
        if (rule.RequireIdentityAttestation
            && !await db.Set<UserIdentityAttestation>().AsNoTracking().AnyAsync(a => a.UserId == me && a.RevokedAt == null, ct))
            throw new CodedException(403, RecordSigningCodes.IdentityUnverified, RecordSigningCodes.IdentityUnverifiedText);

        // Run 9 R4 (PEN-30-AC4, AC6, AC7; K527): the requirement rows of the record type (and slot), re-evaluated in this signing transaction
        var required = await qualifications.ForRecordTypeAsync(type.Code, slotNo, Wrenchwell.Modules.Identity.Contracts.QualificationScopes.AtSigning, ct);
        // Run 15 R6 (F1695): an acknowledged warning is recorded only after the signature lands (below), never before the ceremony
        Wrenchwell.Modules.Identity.Contracts.PendingQualificationOverride? qualificationOverride;
        string? qualificationWarning = null;
        try
        {
            qualificationOverride = await qualifications.CheckSigningDeferredAsync(me, required, CleanOf(req.QualificationAckReason), PackRecordEntityTypes.Record, row.Id, row.SiteId, ct);
        }
        catch (CodedException qx) when (qx.Code == Wrenchwell.Modules.Identity.Contracts.IdentityR4Codes.QualificationWarning && QualificationWarnOnly(layout) && CleanOf(req.QualificationAckReason) is null)
        {
            // Run 15 R7 (FDA-36, PD27, D6; layout data qualification_warning_only): a warn-mode requirement of this layout warns and does not
            // block: the signature goes on without an acknowledgment reason, the answer carries the warning and the override row records it
            qualificationWarning = qx.Message;
            qualificationOverride = await qualifications.CheckSigningDeferredAsync(me, required, QualificationWarnedReason, PackRecordEntityTypes.Record, row.Id, row.SiteId, ct);
        }

        var siteToday = await records.SiteTodayAsync(row.SiteId, ct);
        var (excluded, reasonSet) = await ExcludedAsync(rule, row, layout, signatures, rules, siteToday, ct);
        var overrideReason = CleanOf(req.OverrideReason);
        if (excluded.Count > 0)
        {
            var reason = excluded[0];
            var ext = new Dictionary<string, object?> { ["reason"] = reason, ["excluded"] = excluded };
            if (reasonSet is not null) ext["reason_set"] = reasonSet; // Run 12 R3 (S12, SAF-27): which procedure-user set
            var text = SodText(layout, reason, reasonSet);
            if (!rule.AllowOverride)
            {
                if (overrideReason is not null) throw new CodedException(403, RecordSigningCodes.OverrideNotAllowed, RecordSigningCodes.OverrideNotAllowedText, ext);
                throw new CodedException(403, RecordSigningCodes.SeparationOfDuties, text, ext);
            }

            if (overrideReason is null) throw new CodedException(403, RecordSigningCodes.SeparationOfDuties, text, ext);
            if (overrideReason.Length < OverrideMin || overrideReason.Length > ReasonMax)
                throw new CodedException(422, RecordSigningCodes.OverrideReasonRequired, RecordSigningCodes.OverrideReasonText, ext);
        }
        else
        {
            overrideReason = null;
        }

        var session = await core.SessionAsync(ct);
        var offline = req.CapturedOffline == true;
        if (offline && session.Shared) throw new CodedException(403, RecordSigningCodes.OfflineSharedDevice, RecordSigningCodes.OfflineSharedText);
        if (offline && session.Session.FirstSignedAt is null) throw new CodedException(409, RecordSigningCodes.FirstOnlineRequired, RecordSigningCodes.FirstOnlineText);

        var level = await records.LevelNowAsync(type.Id, row.SiteId, ct);
        // Run 15 R2 (REC-25-AC4, PD13) and R4 (REC-52, PD14), one shared check since Run 15 G4 (CSE-1): with the regulated records pack on at the
        // record's site, a Part 11 signer needs an unrevoked identity attestation whether or not the slot sets the flag, and a sign-only account
        // gives no Part 11 style signature unless the protected setting allows it; then (REC-48, PD19) the written policy. All before the ceremony
        await part11Checks.EnsureSignerAsync(level, row.SiteId, ct);
        if (await policyAcks.RefusalAsync(me, row.SiteId, level, ct) is { } policyRefusal) throw policyRefusal;
        var password = CleanOf(req.Password) ?? CleanOf(req.Credential);
        var code = CleanOf(req.SecondFactorCode) ?? CleanOf(req.SecondFactor);
        // Run 13 R2 (FL8): the signer's own PIN on a slot that allows it (verified by the internal caller before it wrote anything), else the ceremony
        var checkedBy = inner?.Verified ?? await pins.VerifyAsync(allowPin, level, CleanOf(req.Pin), session, row.SiteId, ct)
                        ?? await core.VerifyAsync(type.Id, level, PackRecordEntityTypes.Record, row.Id, row.SiteId, siteToday, password, code, session, ct);

        // Run 13 R3 (FLT-37 AC1; layout data signer_name_fields): the final signature writes the signer's printed name into the layout's field, so
        // the signed content carries it (the record version stays the one the signer read)
        if (final && layout is not null && PackSlotConditions.SignerNameField(layout, slotNo) is { } nameField)
            row = await records.StampSignerNameAsync(row, nameField, checkedBy.Result.SignerName, ct);
        // Run 15 R1 (REC-09, PD4): content shape v2 (the entries) for an entry-bearing layout, v1 otherwise; hashed once
        var content = await records.SigningContentAsync(row, type, ct);
        // Run 16 R5 (FX16-39): ONE instant per signature: the database clock read once decides the content version in force AND is the signed-at
        var signedAt = await DbClock.NowAsync(db, ct);
        var contentVersion = await SignatureSnapshots.PackVersionAsync(db, type.PackCode, row.SiteId, signedAt, ct); // REC-02: never input
        HumanSigner.Ensure(actor.ActorKind);
        var signature = new RecordSignature
        {
            MeaningLabel = meaningLabel, ContentVersionId = contentVersion,
            Id = Ids.New(), PackRecordId = row.Id, SubjectKind = R3Values.SubjectPackRecord, RecordVersion = row.RecordVersion, SignerUserId = checkedBy.Result.SignerUserId,
            SignerNamePrinted = checkedBy.Result.SignerName, Meaning = rule.MeaningCode, SignedAt = signedAt, Level = checkedBy.Result.Level, AuthMethod = checkedBy.Result.AuthMethod,
            RecordHash = SignaturePolicy.RecordHash(content), HashAlg = Run9RecordValues.HashAlg, SignedContent = content.GetRawText(), ActorKind = Run9RecordValues.HumanActor,
            SessionId = checkedBy.Result.SessionId, SlotNo = slotNo, SlotRuleId = rule.Id, SlotGroup = rule.SignerMode == R3Values.GroupMode, OverrideReason = overrideReason,
            CapturedOffline = offline, ClientTime = offline ? req.ClientTime : null, DeviceId = offline ? Bounded(req.DeviceId, 200) : null,
        };
        db.Add(signature);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (RecordSigningCore.IsUnique(e))
        {
            db.Entry(signature).State = EntityState.Detached;
            throw new CodedException(409, SignatureCodes.AlreadySigned, "This slot is already signed.");
        }

        if (checkedBy.Session.Id is var sid) await core.MarkFirstSignedAsync(sid, checkedBy.Result.AuthMethod, ct);
        var label = signature.MeaningLabel;
        var contentVersionAudit = await RecordSigningCore.ContentVersionAuditAsync(db, contentVersion, ct);
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.Signed, PackRecordEntityTypes.Signature, signature.Id, null,
            new
            {
                pack_record_id = row.Id, record_type = type.Code, slot_no = slotNo, slot_rule_id = rule.Id, record_version = row.RecordVersion, signer_user_id = signature.SignerUserId,
                meaning = rule.MeaningCode, meaning_label = signature.MeaningLabel, content_version = contentVersionAudit, content_schema = SignatureVerifier.SchemaOf(content), level = signature.Level, auth_method = signature.AuthMethod, device_class = checkedBy.Result.DeviceClass, session_id = signature.SessionId,
                hash_alg = signature.HashAlg, record_hash = Convert.ToHexStringLower(signature.RecordHash), captured_offline = offline, client_time = signature.ClientTime,
                device_id = signature.DeviceId,
            }, null, SiteId: row.SiteId, Signature: RecordSigningCore.AuditFields(signature)), ct);
        // Run 15 R6 (F1695): the qualification warning's override row and notice, in the signature's transaction, after it landed
        if (qualificationOverride is not null) await qualifications.RecordOverrideAsync(qualificationOverride, ct);
        if (overrideReason is not null) await OverriddenAsync(row, rule, signature, excluded, overrideReason, ct);
        if (rule.SignerMode == R3Values.GroupMode && Complete(rule, [.. mine, signature], roster))
        {
            await audit.WriteAsync(new AuditEntry(RecordSigningEvents.SlotCompleted, PackRecordEntityTypes.Record, row.Id, null,
                new { pack_record_id = row.Id, slot_no = slotNo, slot_rule_id = rule.Id, signatures = mine.Count + 1, last_signature_id = signature.Id }, null, SiteId: row.SiteId), ct);
        }

        // Run 14 R5 (spec 3.1, 3.2, 3.9, 7; REF-49-AC1, REF-51-AC1): the final signature of a layout with record hooks or sign preconditions is also
        // audited records.packsignature.signed naming the record, with what the preconditions found (the covering devices and their dates)
        if (final && (r5Hooks.Count > 0 || hasPreconditions))
            await audit.WriteAsync(new AuditEntry(PackRecordEvents.SignatureSigned, PackRecordEntityTypes.Signature, signature.Id, null,
                new
                {
                    pack_record_id = row.Id, record_type = type.Code, slot_no = slotNo, signature_id = signature.Id, record_version = row.RecordVersion,
                    signer_user_id = signature.SignerUserId, meaning = rule.MeaningCode, meaning_label = signature.MeaningLabel, content_version = contentVersionAudit,
                    preconditions = hasPreconditions ? records.Preconditions.Details : null,
                }, null, SiteId: row.SiteId), ct);
        if (locks) await records.LockAsync(row, type, signature.Id, ct); // Run 12 R1c (S5f, F501): in the signature's transaction
        // Run 14 R5 (G1 on_lock): the layout's effects in the signature's transaction (a failure, its audit row included, rolls the signature back)
        if (hasLockEffects) await records.Effects.RunAsync(layout!.Json, PackRecordEffects.OnLock, await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == row.Id, ct), ct);
        if (final) await records.ReviewTasksSignedAsync(row, type, ct); // Run 13 R4 (FLT-49-AC3): the review tasks the final signature completes
        if (r5Hooks.Count > 0) // Run 13b R2: the hooks' audit rows after the signature (never before the refusal checks)
        {
            var signedRow = await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == row.Id, ct);
            foreach (var hook in r5Hooks) await hook.FinalSignedAsync(await records.HookContextAsync(signedRow, type, ct), ct);
        }
        await records.SlotSignedAsync(row.Id, slotNo, signature.Id, afterLock, ct); // Run 12 R3 (SAF-26, SAF-29): the slot's hooks in this transaction
        var signedView = RecordSigningCore.View(signature, label);
        return qualificationWarning is null ? signedView : signedView with { Warnings = [qualificationWarning] }; // Run 15 R7 (D6): the warning shown
    }

    /// <summary>Run 15 R7 (D6): the override reason recorded when a warn-only layout's signer was shown the qualification warning (no reason asked).</summary>
    private const string QualificationWarnedReason = "Signed with the qualification warning shown; this record type warns and does not block (D6)";

    /// <summary>Run 15 R7 (FDA-36, D6): layout data qualification_warning_only true: a warn-mode qualification requirement never blocks this layout's signing.</summary>
    private static bool QualificationWarnOnly(PackLayout? layout) => layout?.Json["qualification_warning_only"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>PEN-26-AC3: the override is audited and the rule's notice role (else the administrators) is told once per signature.</summary>
    private async Task OverriddenAsync(PackRecord row, SignatureSlotRule rule, RecordSignature signature, IReadOnlyList<string> excluded, string reason, CancellationToken ct)
    {
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.SeparationOverridden, PackRecordEntityTypes.Signature, signature.Id, null,
            new { pack_record_id = row.Id, slot_no = rule.SlotNo, slot_rule_id = rule.Id, excluded, signer_user_id = signature.SignerUserId }, reason, SiteId: row.SiteId), ct);
        var data = new Dictionary<string, string>
        {
            ["name"] = signature.SignerNamePrinted, ["record"] = row.Title, ["slot"] = rule.SlotLabel, ["reason"] = reason,
            ["excluded"] = string.Join(", ", excluded),
        };
        var dedupe = $"{R3Notices.SodOverride}:{signature.Id:N}";
        if (rule.OverrideNoticeRoleId is { } role)
        {
            var to = await RecordSigningCore.RoleHoldersAsync(db, role, clock.UtcNow, ct);
            if (to.Count > 0) await notifier.NotifyAsync(new NotifyRequest(R3Notices.SodOverride, to, data, PackRecordEntityTypes.Record, row.Id, dedupe), ct);
            return;
        }

        await notifier.NotifyAdministratorsAsync(R3Notices.SodOverride, data, PackRecordEntityTypes.Record, row.Id, dedupe, ct);
    }

    /// <summary>A refusal row (ids, codes and the actor kind; never a name, a password or a code typed) in a unit of its own.</summary>
    /// <remarks>Run 15 R6 (F1693): after the signing's writes (and an internal caller's, FleetDriverService) are rolled back to the signing mark.</remarks>
    private Task RefusedAsync(Guid recordId, string? typeCode, int? slotNo, string code, string? reason, CancellationToken ct, object? templates = null,
        IReadOnlyList<Guid>? documentIds = null) =>
        side.AuditRefusalAfterRollbackAsync(new AuditEntry(RecordSigningEvents.Refused, PackRecordEntityTypes.Record, recordId, null,
            new { pack_record_id = recordId, record_type = typeCode, slot_no = slotNo, code, reason, actor_kind = ActorKinds.ToDb(actor.ActorKind), templates, document_ids = documentIds },
            null), ct);

    /// <summary>Run 16 R4 (FX16-24): the policy documents a policy_ack_required refusal names (ids only, never a title), else null.</summary>
    internal static IReadOnlyList<Guid>? PolicyDocumentIds(CodedException ex) =>
        ex.Code == PolicyAckCodes.Required && ex.Extensions is { } x && x.TryGetValue("documents", out var d) && d is IEnumerable<Dictionary<string, object?>> docs
            ? [.. docs.Select(m => m.GetValueOrDefault("documentId")).OfType<Guid>()]
            : null;

    private static string SodText(PackLayout? layout, string reason, string? reasonSet) =>
        (reasonSet is not null ? layout?.SeparationMessage(reasonSet) : null) ?? layout?.SeparationMessage(reason) ?? (reason, reasonSet) switch
        {
            (SeparationSets.ProcedureUser, ProcedureUserReasons.WorkOrderAssignee) => RecordSigningCodes.WorkOrderAssigneeText,
            (SeparationSets.ProcedureUser, ProcedureUserReasons.LockoutApplicant) => RecordSigningCodes.LockoutApplicantText,
            (SeparationSets.ProcedureUser, _) => RecordSigningCodes.ProcedureUserText,
            (SeparationSets.Performer, _) => RecordSigningCodes.PerformerText,
            (SeparationSets.RecordCreator, _) => RecordSigningCodes.RecordCreatorText,
            _ => RecordSigningCodes.EarlierSignerText,
        };

    /// <summary>
    /// PEN-26 (D11): the sets of the slot rule the signer is in. performer = a signer of a completer slot of the record; earlier_signer = a signer
    /// of an earlier slot; procedure_user = a person authorized on (or assigned to) the record's procedure on the site's date.
    /// </summary>
    /// <remarks>Run 12 R3 (S12, SAF-26-AC3): record_creator = the person who created the record; the procedure user of a layout's document
    /// reference is the S12 set (with its reason set); a Run 9 text reference keeps the procedure authorization store.</remarks>
    private async Task<(List<string> Sets, string? ReasonSet)> ExcludedAsync(SignatureSlotRule rule, PackRecord row, PackLayout? layout, IReadOnlyList<RecordSignature> signatures,
        IReadOnlyList<SignatureSlotRule> rules, DateOnly siteToday, CancellationToken ct)
    {
        var me = actor.ActorId;
        var found = new List<string>();
        string? reasonSet = null;
        foreach (var set in rule.ExcludedSets)
        {
            bool hit;
            switch (set)
            {
                case SeparationSets.Performer:
                    hit = signatures.Any(s => s.SignerUserId == me && rules.Any(r => r.SlotNo == s.SlotNo && r.SignerRole == "completer"));
                    break;
                case SeparationSets.EarlierSigner:
                    hit = signatures.Any(s => s.SignerUserId == me && s.SlotNo < rule.SlotNo);
                    break;
                case SeparationSets.RecordCreator:
                    hit = row.CreatedBy == me;
                    break;
                case SeparationSets.Repairer: // Run 13b R2 (HR12, RC6, HCF-24)
                    hit = await repairers.IsRepairerAsync(row.Id, me, ct);
                    break;
                case SeparationSets.ProcedureUser:
                    var r = await ProcedureUserAsync(rule, row, layout, siteToday, ct);
                    hit = r is not null;
                    if (hit && reasonSet is null && r != SeparationSets.ProcedureUser) reasonSet = r;
                    break;
                default:
                    hit = false;
                    break;
            }

            if (hit) found.Add(set);
        }

        return (found, reasonSet);
    }

    /// <summary>The reason the signer is a procedure user (an S12 reason set, or procedure_user for the Run 9 store), else null.</summary>
    private async Task<string?> ProcedureUserAsync(SignatureSlotRule rule, PackRecord row, PackLayout? layout, DateOnly day, CancellationToken ct)
    {
        if (rule.ProcedureRefField is not { } field) return null;
        var procedure = PackRecordFields.Read(row.Fields).GetValueOrDefault(field)?.Trim();
        if (string.IsNullOrEmpty(procedure)) return null;
        var me = actor.ActorId;
        if (layout?.CertifyFields is not null && Guid.TryParse(procedure, out var documentId)
            && layout.Json["fields"] is System.Text.Json.Nodes.JsonArray fa
            && fa.OfType<System.Text.Json.Nodes.JsonObject>().Any(f => (string?)f["code"] == field && (string?)f["kind"] == "document_ref"))
        {
            // S12: the procedure-user set on the inspection date (never the old procedure_authorization store)
            return await eligibility.ReasonAsync(me, documentId, row.SiteId, await eligibility.InspectionDateAsync(row, ct), ct);
        }

        return await db.Set<ProcedureAuthorization>().AsNoTracking()
            .AnyAsync(p => p.UserId == me && p.ProcedureRef == procedure && p.EffectiveFrom <= day && (p.EffectiveTo == null || p.EffectiveTo >= day), ct)
            ? SeparationSets.ProcedureUser
            : null;
    }

    /// <summary>A slot is complete: single = one signature; group = min_signers reached, else every active roster person signed (a non-empty roster).</summary>
    private static bool Complete(SignatureSlotRule rule, IReadOnlyCollection<RecordSignature> slotSignatures, IReadOnlyList<RecordSlotAssignment> roster)
    {
        if (rule.SignerMode != R3Values.GroupMode) return slotSignatures.Count > 0;
        if (slotSignatures.Count == 0) return false;
        if (rule.MinSigners is { } min) return slotSignatures.Count >= min;
        var expected = roster.Where(a => a.SlotNo == rule.SlotNo).Select(a => a.AssignedUserId).ToHashSet();
        return expected.Count > 0 && expected.All(u => slotSignatures.Any(s => s.SignerUserId == u));
    }

    /// <summary>
    /// Run 9 R3-FIX C: whether a sign-only account's scope covers the slot: its record type and slot number when set, and its slot rule when set
    /// (that rule, or another version of the same type and slot: a pack update re-issues the rule of a slot).
    /// </summary>
    private async Task<bool> AccountScopeAllowsAsync(ExternalAccount account, Guid typeId, int slotNo, Guid ruleId, CancellationToken ct)
    {
        if (account.RecordTypeId is { } t && t != typeId) return false;
        if (account.SlotNo is { } n && n != slotNo) return false;
        if (account.SlotRuleId is not { } r || r == ruleId) return true;
        return await db.Set<SignatureSlotRule>().AsNoTracking().AnyAsync(x => x.Id == r && x.RecordTypeId == typeId && x.SlotNo == slotNo, ct);
    }

    private async Task<List<SignatureSlotRule>> RulesAsync(Guid typeId, CancellationToken ct) =>
        await db.Set<SignatureSlotRule>().AsNoTracking().Where(r => r.RecordTypeId == typeId && r.EffectiveTo == null).OrderBy(r => r.SlotNo).ToListAsync(ct);

    private async Task<string?> MeaningLabelAsync(Guid meaningId, CancellationToken ct) =>
        await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == meaningId).Select(v => v.Label).SingleOrDefaultAsync(ct);

    // ------------------------------------------------------------------------------------------------ reads

    /// <summary>
    /// Q5 / K523: what the signing dialog asks for a slot of a record now: Part 11 (or a sign-only account) asks the password and the code, or
    /// the password alone in a personal session that already signed when the type's approved mode is session_relaxed; simple follows D9.
    /// </summary>
    public async Task<RecordSignaturePolicyView> PolicyAsync(Guid recordId, int? slotNo, CancellationToken ct = default)
    {
        HumanSigner.Ensure(actor.ActorKind);
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct);
        // Run 9 R3-FIX B: the step-up facts are for a signer of the record's site. R3-FIX2 R3d-2: the refusal names pack_records.sign and the site
        if (!await access.HasAsync(Actions.Sign, row.SiteId, ct))
            throw new ForbiddenException("You cannot do this to pack records at this site.", $"{Areas.PackRecords}.{Actions.Sign}", row.SiteId);
        var (session, shared) = await core.SessionAsync(ct);
        var level = await records.LevelNowAsync(type.Id, row.SiteId, ct);
        var siteToday = await records.SiteTodayAsync(row.SiteId, ct);
        var mode = await stepUps.ModeAsync(type.Id, siteToday, ct);
        var signOnly = await access.SignOnlyAccountAsync(ct) is not null;
        var first = session.FirstTwoFactorSignedAt is null; // Run 9 R3-FIX A: no two-component signing in the session yet
        IReadOnlyList<string> requires = signOnly || (level == PackSignatureLevels.Part11 && (first || shared || mode != R3Values.StepUpRelaxed))
            ? [SignatureFactors.Credential, SignatureFactors.SecondFactor]
            : level == PackSignatureLevels.Part11 ? [SignatureFactors.Credential]
            : shared ? [SignatureFactors.Credential, SignatureFactors.Pin] : [];
        var meaning = slotNo is { } n
            ? await db.Set<SignatureSlotRule>().AsNoTracking().Where(r => r.RecordTypeId == type.Id && r.SlotNo == n && r.EffectiveTo == null).Select(r => r.MeaningCode).SingleOrDefaultAsync(ct)
            : null;
        // Run 15 R1 (REC-09, spec Pack D R1 4.6): what the signing screen shows before the credential prompt: the name that will be recorded, the
        // version and title, a summary of what one signature signs (counts, never field values), the supplied statement (a placeholder is never
        // shown) and the active meanings
        var entryCount = PackRecordService.SignsEntries(type, row.LayoutVersion) ? (await PackRecordService.SignedEntriesAsync(db, row.Id, ct)).Count : 0;
        var on = await regulatedRecords.IsOnAsync(row.SiteId, ct);
        // Run 15 R4 (REC-48 item 8, RC13): the customer's own statement (a protected setting, approved by a second administrator) ahead of the content item
        var (customerText, customerVersion) = on ? await CustomerStatementAsync(db, row.SiteId, siteToday, ct) : (null, 0);
        var statement = SigningStatementResolver.ResolveWithCustomer(await SignatureSnapshots.SigningStatementsAsync(db, row.SiteId, on, clock.UtcNow, ct), siteToday,
            customerText, customerVersion);
        return new RecordSignaturePolicyView(level, shared ? DeviceClasses.Shared : DeviceClasses.Personal, requires, mode, first,
            requires.Contains(SignatureFactors.Pin) ? 1 : requires.Count, signOnly, slotNo, meaning)
        {
            SignerName = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == actor.ActorId).Select(u => u.FullName).SingleOrDefaultAsync(ct),
            RecordVersion = row.RecordVersion, RecordTitle = row.Title,
            ContentSummary = new SigningContentSummaryView(type.Code, type.Name, row.Status, PackRecordFields.Read(row.Fields).Count, entryCount),
            Statement = statement, Meanings = await PackRecordService.SigningMeaningsAsync(db, ct),
        };
    }

    /// <summary>
    /// Run 15 R4 (REC-48 item 8, RC13): the customer's statement text in force at the site (regulated_records.signing_statement_text) and its
    /// version: the number of approved rows of the setting up to the one in force, by approval time (null text: none in force).
    /// </summary>
    internal static async Task<(string? Text, int Version)> CustomerStatementAsync(AppDbContext db, Guid siteId, DateOnly day, CancellationToken ct)
    {
        var value = await PackSettingReads.ResolveAsync(db, Wrenchwell.Modules.Config.Contracts.RegulatedRecordsPack.Code, siteId, SigningStatementResolver.SettingKey, day, ct);
        if (value.RowId is not { } rowId || string.IsNullOrWhiteSpace(value.Text)) return (null, 0);
        var approved = await db.Set<PackSiteSetting>().AsNoTracking()
            .Where(r => r.PackCode == Wrenchwell.Modules.Config.Contracts.RegulatedRecordsPack.Code && r.SettingKey == SigningStatementResolver.SettingKey && r.ApprovedAt != null)
            .OrderBy(r => r.ApprovedAt).ThenBy(r => r.Id).Select(r => r.Id).ToListAsync(ct);
        return (value.Text, approved.IndexOf(rowId) + 1);
    }

    public async Task<IReadOnlyList<RecordSignatureView>> ListAsync(Guid recordId, CancellationToken ct = default)
    {
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct, requirePackOn: false); // AM-09: readable while the pack is off
        // Run 15 R4 (REC-50, RC11): the signatures of the record's signed addenda are listed too (subject pack_record_addendum)
        var addendumIds = await db.Set<PackRecordAddendum>().AsNoTracking().Where(a => a.PackRecordId == row.Id).Select(a => a.Id).ToListAsync(ct);
        var rows = await db.Set<RecordSignature>().AsNoTracking()
            .Where(s => s.PackRecordId == row.Id || (s.PackRecordAddendumId != null && addendumIds.Contains(s.PackRecordAddendumId.Value)))
            .OrderBy(s => s.SignedAt).ThenBy(s => s.Id).ToListAsync(ct);
        var rules = await db.Set<SignatureSlotRule>().AsNoTracking().Where(r => r.RecordTypeId == row.RecordTypeId).ToListAsync(ct);
        var meaningIds = rules.Select(r => r.MeaningId).Distinct().ToList();
        var labels = await db.Set<ConfigListValue>().AsNoTracking().Where(v => meaningIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        await records.SubReadViewedAsync(row, type, ct); // Run 12 review fix I5 (F1034): the read's viewed row
        return [.. rows.Select(s => RecordSigningCore.View(s, rules.FirstOrDefault(r => r.Id == s.SlotRuleId) is { } r ? labels.GetValueOrDefault(r.MeaningId) : null))];
    }

    public async Task<IReadOnlyList<SlotStateView>> SlotsAsync(Guid recordId, CancellationToken ct = default)
    {
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct, requirePackOn: false); // AM-09: readable while the pack is off
        var rules = await RulesAsync(type.Id, ct);
        var signatures = await db.Set<RecordSignature>().AsNoTracking().Where(s => s.PackRecordId == row.Id && s.SlotNo != null).ToListAsync(ct);
        var roster = await db.Set<RecordSlotAssignment>().AsNoTracking().Where(a => a.PackRecordId == row.Id && a.WithdrawnAt == null).ToListAsync(ct);
        var meaningIds = rules.Select(r => r.MeaningId).Distinct().ToList();
        var labels = await db.Set<ConfigListValue>().AsNoTracking().Where(v => meaningIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        var result = new List<SlotStateView>();
        var slotLayout = PackLayout.Of(type, row.LayoutVersion);
        var signOnly = await access.SignOnlyAccountAsync(ct) is not null;
        foreach (var r in rules)
        {
            var mine = signatures.Where(s => s.SlotNo == r.SlotNo).ToList();
            var blocker = rules.Where(e => e.SlotNo < r.SlotNo && e.Required).OrderBy(e => e.SlotNo)
                .FirstOrDefault(e => !Complete(e, signatures.Where(s => s.SlotNo == e.SlotNo).ToList(), roster));
            var (state, reason) = Complete(r, mine, roster) ? (r.SignerMode == R3Values.GroupMode ? "complete" : "signed", (string?)null)
                : blocker is not null ? ("blocked", RecordSigningCodes.OutOfOrderText(blocker.SlotNo, blocker.SlotLabel, blocker.MeaningCode))
                : ("open", null);
            result.Add(new SlotStateView(r.SlotNo, r.SlotLabel, r.MeaningCode, r.Required, r.SignerMode, r.MinSigners, state, reason, r.AllowOverride,
                labels.GetValueOrDefault(r.MeaningId), [.. mine.OrderBy(s => s.SignedAt).ThenBy(s => s.Id)
                    .Select(s => new SlotSignatureView(s.SignerNamePrinted, s.SignedAt) { MeaningLabel = s.MeaningLabel ?? labels.GetValueOrDefault(r.MeaningId) })])
            {
                // Run 15 R2 (REC-27, contract C5): the caller's authority now, per slot (readable while the pack is off, AM-09)
                CallerMaySign = await records.CallerMaySignSlotAsync(slotLayout, row.SiteId, r.SlotNo, signOnly, ct), RequiredTemplates = SlotTemplates.Of(slotLayout, r.SlotNo),
            });
        }

        await records.SubReadViewedAsync(row, type, ct); // Run 12 review fix I5 (F1034): the read's viewed row
        return result;
    }

    /// <summary>PEN-27-AC2: every active assignment of the record with its state (signed with the time, or pending).</summary>
    public async Task<IReadOnlyList<PendingSignerView>> PendingAsync(Guid recordId, CancellationToken ct = default)
    {
        var (row, _) = await records.VisibleAsync(recordId, track: false, ct, requirePackOn: false); // AM-09: readable while the pack is off
        var roster = await db.Set<RecordSlotAssignment>().AsNoTracking().Where(a => a.PackRecordId == row.Id && a.WithdrawnAt == null).OrderBy(a => a.SlotNo).ThenBy(a => a.CreatedAt).ToListAsync(ct);
        var signatures = await db.Set<RecordSignature>().AsNoTracking().Where(s => s.PackRecordId == row.Id && s.SlotNo != null).ToListAsync(ct);
        var ids = roster.Select(a => a.AssignedUserId).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return [.. roster.Select(a =>
        {
            var signed = signatures.FirstOrDefault(s => s.SlotNo == a.SlotNo && s.SignerUserId == a.AssignedUserId);
            return new PendingSignerView(a.SlotNo, a.AssignedUserId, names.GetValueOrDefault(a.AssignedUserId) ?? string.Empty, signed is null ? "pending" : "signed", signed?.SignedAt, a.Id);
        })];
    }

    // ------------------------------------------------------------------------------------------------ assignments (PEN-25, PEN-27)

    public async Task<SlotAssignmentView> AssignAsync(Guid recordId, AssignSlot req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        // Run 12 Gate 4 (CSE-31): the roster of a regulated record is a regulated write: a person only (S27, one refusal row), before anything else
        await VisibleBeforeGuardAsync(recordId, ct); // Run 12 Gate 4 (CR2-5, F1105)
        await records.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionSlotAssign, ct);
        access.EnsurePerson();
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct);
        await records.EnsureAsync(Actions.Edit, row.SiteId, ct);
        await EnsureRosterOpenAsync(row, type, RegulatedActorGate.ActionSlotAssign, ct);
        if (req.SlotNo is not { } slotNo) throw new ValidationException("slotNo", "Choose the slot.");
        if (req.UserId is not { } userId) throw new ValidationException("userId", "Choose the person.");
        var slotRule = await db.Set<SignatureSlotRule>().AsNoTracking().FirstOrDefaultAsync(r => r.RecordTypeId == type.Id && r.SlotNo == slotNo && r.EffectiveTo == null, ct)
                       ?? throw new ValidationException("slotNo", $"This record type has no slot {slotNo}.");
        if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == userId && u.Status != "deactivated", ct)) throw new NotFoundException("User");
        // Run 9 R3-FIX C: a sign-only person is assigned only to the record type and slot of the account
        var external = await db.Set<ExternalAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.UserId == userId && a.Kind == R3Values.SignOnlyKind, ct);
        if (external is not null && !await AccountScopeAllowsAsync(external, type.Id, slotNo, slotRule.Id, ct))
            throw new ValidationException("userId", "This sign-only account signs another record type or slot; it cannot be assigned here.");
        // Run 15 R4 (REC-52, PD14): a sign-only person is not assigned to a slot of a type at part11 now (422), unless the protected setting allows it
        if (external is not null)
            await RecordSigningCore.EnsureExternalSignerAsync(db, regulatedRecords, clock, true, await records.LevelNowAsync(type.Id, row.SiteId, ct), row.SiteId, 422, ct);
        // Run 9 R4 (PEN-33, orchestrator: fix C applies to external_read): a view-only external account is never expected to sign
        if (await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == userId && a.Kind == R3Values.ExternalReadKind, ct))
            throw new CodedException(422, RecordSigningCodes.ExternalReadNoSlot, "An external read account only reads records; it cannot be assigned a slot.");
        var row2 = new RecordSlotAssignment { Id = Ids.New(), PackRecordId = row.Id, SlotNo = slotNo, AssignedUserId = userId, AssignedBy = actor.ActorId };
        db.Add(row2);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (RecordSigningCore.IsUnique(e))
        {
            db.Entry(row2).State = EntityState.Detached;
            throw new ConflictException("This person is already assigned to the slot.");
        }

        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.SlotAssigned, RecordSigningEntityTypes.SlotAssignment, row2.Id, null,
            new { pack_record_id = row.Id, slot_no = slotNo, assigned_user_id = userId }, null, SiteId: row.SiteId), ct);
        return await AssignmentViewAsync(row2, ct);
    }

    public async Task<SlotAssignmentView> WithdrawAsync(Guid recordId, Guid assignmentId, WithdrawAssignment req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await VisibleBeforeGuardAsync(recordId, ct); // Run 12 Gate 4 (CR2-5, F1105)
        await records.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionSlotWithdraw, ct); // Run 12 Gate 4 (CSE-31): a person only (S27)
        access.EnsurePerson();
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct);
        await records.EnsureAsync(Actions.Edit, row.SiteId, ct);
        var a = await db.Set<RecordSlotAssignment>().SingleOrDefaultAsync(x => x.Id == assignmentId && x.PackRecordId == row.Id, ct) ?? throw new NotFoundException("Assignment");
        var reason = CleanOf(req.Reason);
        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax) throw new ValidationException("reason", $"Say why, in {ReasonMin} to {ReasonMax} characters.");
        if (a.WithdrawnAt is not null) throw new ConflictException("This assignment is already withdrawn.");
        await EnsureRosterOpenAsync(row, type, RegulatedActorGate.ActionSlotWithdraw, ct);
        if (await db.Set<RecordSignature>().AsNoTracking().AnyAsync(s => s.PackRecordId == row.Id && s.SlotNo == a.SlotNo && s.SignerUserId == a.AssignedUserId, ct))
            throw new ConflictException("This person already signed the slot; a signature is never withdrawn.");
        a.WithdrawnAt = clock.UtcNow;
        a.WithdrawnBy = actor.ActorId;
        a.WithdrawReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.SlotWithdrawn, RecordSigningEntityTypes.SlotAssignment, a.Id, new { withdrawn = false },
            new { pack_record_id = row.Id, slot_no = a.SlotNo, assigned_user_id = a.AssignedUserId, withdrawn = true }, reason, SiteId: row.SiteId), ct);
        return await AssignmentViewAsync(a, ct);
    }

    /// <summary>
    /// Run 12 Gate 4 (CSE-31, S36): the slot roster changes only while the record is open: the row is locked FOR UPDATE (a final signature at the
    /// same moment is decided before or after), a locked record answers 409 record_locked and a closed one 409 record_sealed, each with exactly
    /// one records.regulatedaction.refused row in its own unit. The people already on an allow_after_lock roster still acknowledge after the lock.
    /// </summary>
    private async Task EnsureRosterOpenAsync(PackRecord row, RecordType type, string action, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {row.Id} FOR UPDATE", ct);
        var parent = await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == row.Id, ct);
        if (parent.LockedAt is not null)
        {
            await gate.SealedRefusalAsync(parent, type.Code, action, ct, PackRecordR12Codes.RecordLocked);
            throw PackRecordService.Locked();
        }

        if (parent.ClosedAt is not null)
        {
            await gate.SealedRefusalAsync(parent, type.Code, action, ct);
            throw new CodedException(409, PackRecordCodes.RecordSealed, PackRecordCodes.SealedText);
        }
    }

    private async Task<SlotAssignmentView> AssignmentViewAsync(RecordSlotAssignment a, CancellationToken ct)
    {
        var name = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == a.AssignedUserId).Select(u => u.FullName).SingleOrDefaultAsync(ct);
        return new SlotAssignmentView(a.Id, a.PackRecordId, a.SlotNo, a.AssignedUserId, name, a.CreatedAt, a.WithdrawnAt, a.WithdrawReason);
    }

    /// <summary>GET /signing/slot-rules?recordType= : the slot rules in force of the organization (one type or all).</summary>
    public async Task<IReadOnlyList<SlotRuleView>> SlotRulesAsync(string? recordType, CancellationToken ct = default)
    {
        // Run 9 R3-FIX S1: a sign-only account reads nothing of the organization's slot rules (as GET /certifications)
        if (await access.ExternalAsync(ct)) return [];
        var types = await db.Set<RecordType>().AsNoTracking().Where(t => t.PackCode != null).ToDictionaryAsync(t => t.Id, t => t.Code, ct);
        var q = db.Set<SignatureSlotRule>().AsNoTracking().Where(r => r.EffectiveTo == null);
        if (!string.IsNullOrWhiteSpace(recordType))
        {
            var ids = types.Where(t => t.Value == recordType.Trim()).Select(t => t.Key).ToList();
            q = q.Where(r => ids.Contains(r.RecordTypeId));
        }

        var rows = await q.OrderBy(r => r.RecordTypeId).ThenBy(r => r.SlotNo).ToListAsync(ct);
        return [.. rows.Select(r => new SlotRuleView(r.Id, types.GetValueOrDefault(r.RecordTypeId) ?? string.Empty, r.SlotNo, r.SlotLabel, r.MeaningCode, r.SignerRole, r.Required,
            r.SignerMode, r.MinSigners, r.ExcludedSets, r.ProcedureRefField, r.AllowOverride, r.RequireIdentityAttestation, r.SignOnlyMaxDays, r.EffectiveFrom))];
    }

    // ------------------------------------------------------------------------------------------------ verify (PEN-19, K521, D38)

    /// <summary>
    /// Re-checks a record signature (audit.view): no stored content = content_not_stored (never verified); stored content that no longer hashes
    /// to record_hash = stored_content_altered; else the live record rebuilt = verified or changed_after_signing. Audited in this transaction.
    /// </summary>
    public async Task<VerifyResultView> VerifyAsync(Guid signatureId, CancellationToken ct = default)
    {
        var (s, live, siteId, _) = await LiveAsync(signatureId, ct);
        // Run 15 R1 (REC-10, PD3, PD4): the one classifier (the builder of the stored schema, the subject key, the locked-status rule)
        var result = SignatureVerifier.Classify(live.Input(s));

        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.Verified, PackRecordEntityTypes.Signature, s.Id, null,
            new { pack_record_id = s.PackRecordId, certification_id = s.CertificationId, work_order_permit_id = s.WorkOrderPermitId, result, hash_alg = s.HashAlg, record_version = s.RecordVersion }, null, SiteId: siteId), ct);
        return new VerifyResultView(s.Id, result, Convert.ToHexString(s.RecordHash).ToLowerInvariant(), s.HashAlg, s.RecordVersion);
    }

    public async Task<AsSignedView> AsSignedAsync(Guid signatureId, CancellationToken ct = default)
    {
        var (s, _, _, typeCode) = await LiveAsync(signatureId, ct);
        if (s.SignedContent is null) return new AsSignedView(s.Id, null, s.RecordVersion, s.HashAlg, VerifyResults.LegacyNotice);
        // Run 9 R4-FIX3 V2 (PEN-32-AC3): the fields hidden from the reader are taken out of a copy for the response only; the stored content and
        // its hash are never changed (verify reads the stored content)
        var hidden = typeCode is null ? new HashSet<string>() : await visibility.HiddenFieldsAsync(typeCode, ct);
        if (hidden.Count > 0 && System.Text.Json.Nodes.JsonNode.Parse(s.SignedContent) is { } copy && PackFieldMask.Strip(copy, hidden))
            return new AsSignedView(s.Id, JsonSerializer.SerializeToElement(copy), s.RecordVersion, s.HashAlg, null);
        using var doc = JsonDocument.Parse(s.SignedContent);
        return new AsSignedView(s.Id, doc.RootElement.Clone(), s.RecordVersion, s.HashAlg, null);
    }

    /// <summary>
    /// The signature and the live content of its subject (a record outside the caller's sites answers the unknown-id 404), with the record type
    /// code of a pack record's signature (null for a certification's). Run 9 R4-FIX3 (sweep): the signature of a certification of a pack record
    /// whose type is hidden from the caller answers the unknown-id 404 too.
    /// </summary>
    private async Task<(RecordSignature S, RecordSignatureLive Live, Guid SiteId, string? TypeCode)> LiveAsync(Guid signatureId, CancellationToken ct)
    {
        var s = await db.Set<RecordSignature>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == signatureId, ct) ?? throw new NotFoundException(Entity);
        // Run 15 R4 (REC-50, RC11): a signed pack addendum is verified against its frozen addendum row, under the record's visibility
        if (s.PackRecordAddendumId is { } addendumId)
        {
            var addendum = await db.Set<PackRecordAddendum>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == addendumId, ct) ?? throw new NotFoundException(Entity);
            var (arow, atype) = await NotFoundAsSameAsync(() => records.VisibleAsync(addendum.PackRecordId, track: false, ct, requirePackOn: false));
            return (s, RecordSignatureLive.ForAddendum(arow, addendum, s.RecordVersion), arow.SiteId, atype.Code);
        }

        if (s.PackRecordId is { } recordId)
        {
            // Run 15 R1 (D1, REC-04, REC-14): verify and as-signed stay served after the owning pack is switched off; every visibility check stays
            var (row, type) = await NotFoundAsSameAsync(() => records.VisibleAsync(recordId, track: false, ct, requirePackOn: false));
            // a driver review entry signature (FLT-31); R1+R2 review fix (item 5): an unreadable entry row is checked stored-only
            if (s.EntryId is { } entryId)
                return (s, RecordSignatureLive.ForEntryOf(row, type, await db.Set<PackRecordEntry>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == entryId, ct)), row.SiteId, type.Code);
            return (s, await RecordSignatureLive.PackRecordAsync(db, row, type, ct), row.SiteId, type.Code);
        }

        if (s.WorkOrderPermitId is { } permitId)
        {
            // Run 9 Gate 4 S7: a permit slot signature is verified against the live permit (the one content builder): the permit's site is its work
            // order's site, else its own; outside the caller's work order view sites, or for an external account, the unknown-id 404
            var p = await db.Set<WorkOrderPermit>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == permitId, ct) ?? throw new NotFoundException(Entity);
            var site = p.WorkOrderId is { } wid
                ? await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == wid).Select(w => (Guid?)w.SiteId).SingleOrDefaultAsync(ct)
                : p.SiteId;
            if (site is not { } permitSite || await access.ExternalAsync(ct) || !await access.HasInAreaAsync(Areas.WorkOrders, Actions.View, permitSite, ct))
                throw new NotFoundException(Entity);
            string? signerRole = null;
            if (s.SignedContent is not null)
            {
                using var signedDoc = JsonDocument.Parse(s.SignedContent);
                if (signedDoc.RootElement.TryGetProperty("signer_role", out var r) && r.ValueKind == JsonValueKind.String) signerRole = r.GetString();
            }

            // the slot (number, meaning, signer role) is of the version signed; the permit's own values are read live
            return (s, RecordSignatureLive.Of(PermitSignedContent.Build(p.FieldValues, s.Meaning, p.Id, p.PermitNumber, p.PermitTemplateId, p.PermitTemplateVersionId, signerRole, s.SlotNo ?? 0,
                p.SubjectId, p.SubjectKind, p.WorkOrderId), p.Id, RecordSignatureLive.PermitKey), permitSite, null);
        }

        // Run 9 Gate 4 V7: an external account (sign-only or external read) reads none of the organization's certifications, so a certification's
        // signature answers it the unknown-id 404
        if (await access.ExternalAsync(ct)) throw new NotFoundException(Entity);
        var hiddenTypes = (await visibility.HiddenTypesAsync(ct)).ToList();
        var cert = await db.Set<Certification>().AsNoTracking().Where(c => c.Id == s.CertificationId).WithoutHiddenSubjects(db, hiddenTypes).SingleOrDefaultAsync(ct)
                   ?? throw new NotFoundException(Entity);
        if (!await access.HasAsync(Actions.View, cert.SiteId, ct)) throw new NotFoundException(Entity);
        return (s, RecordSignatureLive.Of(CertificationService.Content(cert), cert.Id, RecordSignatureLive.IdKey), cert.SiteId, null);
    }

    private static async Task<T> NotFoundAsSameAsync<T>(Func<Task<T>> f)
    {
        try
        {
            return await f();
        }
        catch (NotFoundException)
        {
            throw new NotFoundException(Entity);
        }
    }

    private static string? CleanOf(string? s) => RecordSigningCore.Clean(s);

    private static string? Bounded(string? s, int max) => CleanOf(s) is { } t ? (t.Length > max ? t[..max] : t) : null;
}

/// <summary>The R3 notification types (system-seed.json notification_types and templates).</summary>
public static class R3Notices
{
    public const string SodOverride = "signature.sod_override";
    public const string ClearanceOverride = "status.clearance_override";
}

/// <summary>
/// Run 9 R3 step-up settings per record type (PEN-21-AC6, AC7; K523, D35, RS-3): relaxed ("first in session two components, later the
/// password again") exists only for record types whose signatures live in app.record_signature (pack types and certification); off by default
/// (no row, or no approved row in force = strict); drafted by one administrator and approved by another; withdrawn with a reason.
/// </summary>
public sealed class StepUpSettingService(AppDbContext db, IAuditWriter audit, IClock clock, IActorContext actor, IApprovalPolicy approvals, PackRecordAccess access,
    Wrenchwell.Modules.Config.Contracts.RegulatedRecordsPack regulatedRecords,
    ISiteSchedule siteSchedule)
{
    public const string Entity = "Step-up setting";

    /// <summary>Run 15 R2 (PD1): the drafting refusal while the regulated records pack is off (409).</summary>
    public const string PackNotActive = "pack_not_active";
    private const int ReasonMin = 10;
    private const int ReasonMax = 1000;

    /// <summary>The mode in force for the type on the date: the latest approved row on or before it, else strict.</summary>
    public async Task<string> ModeAsync(Guid recordTypeId, DateOnly day, CancellationToken ct = default) =>
        await db.Set<RecordTypeStepUpSetting>().AsNoTracking()
            .Where(r => r.RecordTypeId == recordTypeId && r.Status == R3Values.StepUpApproved && r.EffectiveFrom <= day)
            .OrderByDescending(r => r.EffectiveFrom).ThenByDescending(r => r.ApprovedAt).Select(r => r.StepUpMode).FirstOrDefaultAsync(ct) ?? R3Values.StepUpStrict;

    public async Task<IReadOnlyList<StepUpSettingView>> ListAsync(CancellationToken ct = default)
    {
        if (await access.ExternalAsync(ct)) return []; // Run 9 R3-FIX S1: nothing for a sign-only account
        var rows = await db.Set<RecordTypeStepUpSetting>().AsNoTracking().OrderByDescending(r => r.CreatedAt).ToListAsync(ct);
        return await ViewsAsync(rows, ct);
    }

    public async Task<StepUpSettingView> DraftAsync(DraftStepUpSetting req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        HumanOnly();
        // Run 15 R2 (PD1, RC7c, RS-R2-6): drafting a step-up setting needs the regulated records pack on for the organization; approve, withdraw
        // and an approved row in force are unchanged (existing signing never stops)
        if (!await regulatedRecords.IsOnAsync(null, ct)) throw new CodedException(409, PackNotActive, "Switch on the regulated records pack before drafting a step-up setting.");
        var code = RecordSigningCore.Clean(req.RecordTypeCode);
        var type = await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(t => (req.RecordTypeId != null && t.Id == req.RecordTypeId) || (req.RecordTypeId == null && t.Code == code), ct)
                   ?? throw new NotFoundException("Record type");
        if (!SupportsRelaxed(type))
            throw new CodedException(422, RecordSigningCodes.StepUpModeNotSupported, "This record type always asks for both factors at every signing; its step-up mode cannot be changed.");
        var mode = RecordSigningCore.Clean(req.StepUpMode);
        if (mode is not (R3Values.StepUpStrict or R3Values.StepUpRelaxed)) throw new ValidationException("stepUpMode", "Choose strict or session_relaxed.");
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        if (req.EffectiveFrom is not { } from) throw new ValidationException("effectiveFrom", "Give the date the setting starts.");
        if (from < today) throw new ValidationException("effectiveFrom", "The effective date cannot be in the past.");
        var reason = RecordSigningCore.Clean(req.Reason);
        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax) throw new ValidationException("reason", $"Say why, in {ReasonMin} to {ReasonMax} characters.");
        var row = new RecordTypeStepUpSetting
        {
            Id = Ids.New(), RecordTypeId = type.Id, StepUpMode = mode, Status = R3Values.StepUpDraft, EffectiveFrom = from, Reason = reason, DraftedBy = actor.ActorId,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (RecordSigningCore.IsUnique(e))
        {
            db.Entry(row).State = EntityState.Detached;
            throw new CodedException(409, RecordSigningCodes.StepUpDraftOpen, "This record type already has a draft setting. Approve or withdraw it first.");
        }

        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.StepUpDrafted, RecordSigningEntityTypes.StepUpSetting, row.Id, null,
            new { record_type = type.Code, step_up_mode = mode, effective_from = from, status = row.Status }, reason), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    public async Task<StepUpSettingView> ApproveAsync(Guid id, CancellationToken ct = default)
    {
        HumanOnly();
        var row = await db.Set<RecordTypeStepUpSetting>().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (row.Status != R3Values.StepUpDraft) throw new ConflictException("Only a draft setting can be approved.");
        approvals.EnsureSeparateApprover(row.DraftedBy, actor.ActorId, "You drafted this setting; another administrator must approve it.");
        var today = await LatestSiteTodayAsync(ct); // Run 9 R3-FIX F: the date basis of ModeAsync (site-local), the latest of the sites
        if (row.EffectiveFrom < today) throw new CodedException(422, PackRecordCodes.EffectiveDatePassed, PackRecordCodes.EffectiveDatePassedText);
        row.Status = R3Values.StepUpApproved;
        row.ApprovedBy = actor.ActorId;
        row.ApprovedAt = clock.UtcNow;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.StepUpApproved, RecordSigningEntityTypes.StepUpSetting, row.Id, new { status = R3Values.StepUpDraft },
            new { record_type_id = row.RecordTypeId, step_up_mode = row.StepUpMode, effective_from = row.EffectiveFrom, status = row.Status }), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    public async Task<StepUpSettingView> WithdrawAsync(Guid id, WithdrawStepUpSetting req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        HumanOnly();
        var row = await db.Set<RecordTypeStepUpSetting>().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity);
        var reason = RecordSigningCore.Clean(req.Reason);
        if (reason is null || reason.Length < 3 || reason.Length > ReasonMax) throw new ValidationException("reason", "Say why the setting is withdrawn.");
        // Run 9 R3-FIX F: an approved setting already in force at any site (its site-local today, as ModeAsync reads it) is not withdrawn
        var today = await LatestSiteTodayAsync(ct);
        if (!(row.Status == R3Values.StepUpDraft || (row.Status == R3Values.StepUpApproved && row.EffectiveFrom > today)))
            throw new ConflictException("Only a draft, or an approved setting not yet in force, can be withdrawn.");
        var old = row.Status;
        row.Status = R3Values.StepUpWithdrawn;
        row.WithdrawnBy = actor.ActorId;
        row.WithdrawnAt = clock.UtcNow;
        row.WithdrawReason = reason;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.StepUpWithdrawn, RecordSigningEntityTypes.StepUpSetting, row.Id, new { status = old },
            new { record_type_id = row.RecordTypeId, status = row.Status }, reason), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    /// <summary>
    /// Run 9 R3-FIX F: the latest site-local date of the organization's sites now (never earlier than the organization business date), the
    /// basis of approve and withdraw, so a setting ModeAsync already applies at a site counts as in force.
    /// </summary>
    private async Task<DateOnly> LatestSiteTodayAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var latest = await BusinessDate.DateOfAsync(db, now, ct);
        foreach (var site in await db.Set<LocationNode>().AsNoTracking().Where(n => n.IsRoot).Select(n => n.Id).ToListAsync(ct))
        {
            var day = SiteDateMath.ToSiteLocalDate(now, await siteSchedule.ZoneAtAsync(site, now, ct));
            if (day > latest) latest = day;
        }

        return latest;
    }

    /// <summary>K523: a type whose signatures live in app.record_signature (a pack record type, or certification); never work orders, requests or comments.</summary>
    public static bool SupportsRelaxed(RecordType t) =>
        (t.PackCode is not null && t.TableName == PackTypeCatalog.PackRecordTable) || t.Code == CertificationValues.RecordTypeCode;

    private void HumanOnly()
    {
        if (actor.ActorKind != ActorKind.User) throw new CodedException(403, PackRecordCodes.ActorNotAllowed, "Only a person can change a step-up setting.");
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("This setting was changed by someone else. Reload and try again.");
        }
    }

    private async Task<List<StepUpSettingView>> ViewsAsync(IReadOnlyList<RecordTypeStepUpSetting> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.RecordTypeId).Distinct().ToList();
        var codes = await db.Set<RecordType>().AsNoTracking().Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Code, ct);
        return [.. rows.Select(r => new StepUpSettingView(r.Id, r.RecordTypeId, codes.GetValueOrDefault(r.RecordTypeId) ?? string.Empty, r.StepUpMode, r.Status, r.EffectiveFrom,
            r.Reason, r.DraftedBy, r.ApprovedBy, r.ApprovedAt, r.WithdrawnAt, r.WithdrawReason))];
    }
}

/// <summary>
/// Run 9 R3 procedure authorizations (PEN-26, D11): who is authorized on (or assigned to) a procedure from a date; the procedure_user set of a
/// slot rule reads them. Recorded and ended by an administrator (pack_records.administer), audited; never deleted.
/// </summary>
public sealed class ProcedureAuthorizationService(AppDbContext db, IAuditWriter audit, IActorContext actor, PackRecordAccess access)
{
    public const string Entity = "Procedure authorization";
    private static readonly string[] Bases = ["assigned", "authorized"];

    public async Task<IReadOnlyList<ProcedureAuthorizationView>> ListAsync(string? procedureRef, CancellationToken ct = default)
    {
        if (await access.ExternalAsync(ct)) return []; // Run 9 R3-FIX S1: internal staff names and ids are never shown to a sign-only account
        var q = db.Set<ProcedureAuthorization>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(procedureRef)) q = q.Where(p => p.ProcedureRef == procedureRef.Trim());
        var rows = await q.OrderBy(p => p.ProcedureRef).ThenBy(p => p.EffectiveFrom).ToListAsync(ct);
        return await ViewsAsync(rows, ct);
    }

    public async Task<ProcedureAuthorizationView> RecordAsync(RecordProcedureAuthorization req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new CodedException(403, PackRecordCodes.ActorNotAllowed, "Only a person can record a procedure authorization.");
        var procedure = RecordSigningCore.Clean(req.ProcedureRef);
        if (procedure is null || procedure.Length > 100) throw new ValidationException("procedureRef", "Name the procedure (up to 100 characters).");
        if (req.UserId is not { } userId) throw new ValidationException("userId", "Choose the person.");
        var basis = RecordSigningCore.Clean(req.Basis);
        if (basis is null || !Bases.Contains(basis)) throw new ValidationException("basis", "Choose assigned or authorized.");
        if (req.EffectiveFrom is not { } from) throw new ValidationException("effectiveFrom", "Give the date it starts.");
        if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == userId, ct)) throw new NotFoundException("User");
        var row = new ProcedureAuthorization { Id = Ids.New(), ProcedureRef = procedure, UserId = userId, Basis = basis, EffectiveFrom = from };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.ProcedureRecorded, RecordSigningEntityTypes.ProcedureAuthorization, row.Id, null,
            new { procedure_ref = procedure, user_id = userId, basis, effective_from = from }), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    public async Task<ProcedureAuthorizationView> EndAsync(Guid id, EndProcedureAuthorization req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new CodedException(403, PackRecordCodes.ActorNotAllowed, "Only a person can end a procedure authorization.");
        var row = await db.Set<ProcedureAuthorization>().SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (req.EffectiveTo is not { } to) throw new ValidationException("effectiveTo", "Give the last date of the authorization.");
        if (to < row.EffectiveFrom) throw new ValidationException("effectiveTo", "The end cannot be before the start.");
        if (row.EffectiveTo is not null) throw new ConflictException("This authorization has already ended.");
        row.EffectiveTo = to;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.ProcedureEnded, RecordSigningEntityTypes.ProcedureAuthorization, row.Id, new { effective_to = (DateOnly?)null },
            new { procedure_ref = row.ProcedureRef, user_id = row.UserId, effective_to = to }), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    private async Task<List<ProcedureAuthorizationView>> ViewsAsync(IReadOnlyList<ProcedureAuthorization> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.UserId).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return [.. rows.Select(r => new ProcedureAuthorizationView(r.Id, r.ProcedureRef, r.UserId, names.GetValueOrDefault(r.UserId), r.Basis, r.EffectiveFrom, r.EffectiveTo))];
    }
}

/// <summary>
/// Run 9 R3 certifications (PEN-28, D12): an append-only certification of a subject (an asset or a pack record) by a person, signed in the same
/// transaction through the record signing core (one app.record_signature row, subject_kind certification, with its stored content). A
/// correction is a new row (supersedes_certification_id); the effective certification of a subject and type is the latest by certified_at.
/// Only a person certifies (HumanSigner; the database CHECK and the K520-style backstop back it).
/// </summary>
public sealed class CertificationService(
    AppDbContext db, IAuditWriter audit, IActorContext actor, PackRecordAccess access, PackRecordService records, RecordSigningCore core,
    IRecordVisibility visibility, RecordsSideEffects side, IClock clock, Wrenchwell.Modules.Config.Contracts.RegulatedRecordsPack regulatedRecords,
    Part11SignerChecks part11Checks, IPolicyAckGate policyAcks)
{
    public const string Entity = "Certification";
    public const string SubjectEntity = "Certification subject";
    private const string SupersededMessage = "This certification is no longer the effective one (it was already corrected). Correct the effective certification instead.";

    public async Task<CertificationView> CreateAsync(CreateCertification req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        HumanSigner.Ensure(actor.ActorKind);
        var typeCode = RecordSigningCore.Clean(req.CertificationTypeCode);
        var subjectType = RecordSigningCore.Clean(req.SubjectType);
        if (subjectType is null || !CertificationValues.SubjectTypes.Contains(subjectType)) throw new ValidationException("subjectType", "Choose asset or pack_record.");
        if (req.SubjectId is not { } subjectId) throw new ValidationException("subjectId", "Say what is certified.");
        var siteId = await SubjectSiteAsync(subjectType, subjectId, ct);
        await records.EnsureAsync(Actions.Sign, siteId, ct);
        if (await access.ExternalAsync(ct))
        {
            await RefusedAsync(subjectType, subjectId, siteId, SignatureCodes.NotExpected, ct); // Run 9 Gate 4 S4
            throw new ForbiddenException("A sign-only account signs its assigned slots only.");
        }
        var certType = typeCode is null ? null : await RecordSigningCore.ListValueAsync(db, R3Values.CertificationTypeList, typeCode, ct)
                       ?? throw new CodedException(422, RecordSigningCodes.CertificationTypeUnknown, "Choose a certification type from the list.");
        if (certType is null) throw new CodedException(422, RecordSigningCodes.CertificationTypeUnknown, "Choose a certification type from the list.");
        var outcome = RecordSigningCore.Clean(req.Outcome);
        if (outcome is null || !CertificationValues.Outcomes.Contains(outcome)) throw new ValidationException("outcome", "Choose certified, repair_unnecessary or not_certified.");
        // Run 13 R2 (FLT-28 AC4, FLT-29 AC5; F1218): a certification of a type its pack data marks irreversible is never superseded (the original kept;
        // a correction is a dated addendum of the record), whatever the subject named
        if (req.SupersedesId is { } prior && await db.Set<Certification>().AsNoTracking().Where(c => c.Id == prior).Select(c => new { c.CertificationTypeCode, c.SiteId })
                .SingleOrDefaultAsync(ct) is { } earlier
            && await PackSettingReads.CertificationTypeAsync(db, earlier.CertificationTypeCode, earlier.SiteId, ct) is { } item && item["irreversible"] is System.Text.Json.Nodes.JsonValue irr
            && irr.TryGetValue<bool>(out var irreversible) && irreversible)
            throw new CodedException(409, PackCertificationCodes.Irreversible, PackCertificationCodes.IrreversibleText);
        var reason = RecordSigningCore.Clean(req.Reason);
        if (reason is null || reason.Length < 3 || reason.Length > 2000) throw new ValidationException("reason", "Say what was found, in 3 to 2000 characters.");
        if (req.SupersedesId is { } sup
            && !await db.Set<Certification>().AsNoTracking().AnyAsync(c => c.Id == sup && c.SubjectType == subjectType && c.SubjectId == subjectId && c.CertificationTypeId == certType.Id, ct))
            throw new ValidationException("supersedesId", "Choose an earlier certification of the same subject and type.");
        // Run 9 R3-FIX G: a correction supersedes the effective certification, once.
        // Run 9 R3-FIX2 R3d-1 (RS): two concurrent corrections of one certification are serialized on the predecessor before the check, so the
        // second sees the first's successor and is refused 409. The lock is a transaction-scoped advisory lock keyed on (org, predecessor): the
        // application role holds SELECT and INSERT only on the append-only app.certification, and SELECT ... FOR UPDATE needs UPDATE privilege
        // (K643). M098 ux_certification_supersedes (one successor per certification) is the database backstop (23505 -> the same 409).
        if (req.SupersedesId is { } locked)
        {
            var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"records:certification:supersede:" + org + ":" + locked}, 0))", ct);
        }

        if (req.SupersedesId is { } predecessor
            && ((await EffectiveAsync(db, subjectType, subjectId, certType.Id, ct))?.Id != predecessor
                || await db.Set<Certification>().AsNoTracking().AnyAsync(c => c.SupersedesCertificationId == predecessor, ct)))
            throw new ConflictException(SupersededMessage);

        var catalogType = await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(t => t.Code == CertificationValues.RecordTypeCode, ct)
                          ?? throw new InvalidOperationException("The certification record type is not registered.");
        var level = await records.LevelNowAsync(catalogType.Id, siteId, ct);
        var session = await core.SessionAsync(ct);
        var siteToday = await records.SiteTodayAsync(siteId, ct);
        RecordSigningCore.Checked checkedBy;
        try
        {
            // Run 15 G4 (CSE-1, CSE-3; PD13, PD14, PD19): the shared signer check and the written policy, before the ceremony (the catch below writes
            // the required refusal row)
            await part11Checks.EnsureSignerAsync(level, siteId, ct);
            if (await policyAcks.RefusalAsync(actor.ActorId, siteId, level, ct) is { } policyRefusal) throw policyRefusal;
            checkedBy = await core.VerifyAsync(catalogType.Id, level, RecordSigningEntityTypes.Certification, subjectId, siteId, siteToday,
                RecordSigningCore.Clean(req.Password) ?? RecordSigningCore.Clean(req.Credential), RecordSigningCore.Clean(req.SecondFactorCode) ?? RecordSigningCore.Clean(req.SecondFactor),
                session, ct);
        }
        catch (CodedException ex) when (ex.Code is not (null or SignatureCodes.CredentialInvalid or SignatureCodes.Throttled))
        {
            // Run 9 Gate 4 S4: the expired sign-only account, the SSO-only person and a missing factor are audited like a slot refusal (a wrong
            // factor and the throttle are audited by the ceremony itself)
            await RefusedAsync(subjectType, subjectId, siteId, ex.Code!, ct);
            throw;
        }

        var now = await DbClock.NowAsync(db, ct); // K740 (PEN-51-AC6, DE4): certified_at and its signature carry the database clock
        HumanSigner.Ensure(actor.ActorKind);
        var cert = new Certification
        {
            Id = Ids.New(), CertificationTypeId = certType.Id, CertificationTypeCode = certType.Code, CertifierUserId = actor.ActorId, SignerActorKind = R3Values.PersonActor,
            Outcome = outcome, SubjectType = subjectType, SubjectId = subjectId, SiteId = siteId, Reason = reason, CertifiedAt = now, SupersedesCertificationId = req.SupersedesId,
        };
        db.Add(cert);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: CertificationValues.SupersedesUnique })
        {
            throw new ConflictException(SupersededMessage);
        }
        var content = Content(cert);
        var signature = new RecordSignature
        {
            // Run 15 R1 (REC-02, REC-05, RC13): the outcome's list label (else the code); the regulated records version while that pack is on at the site
            MeaningLabel = await SignatureSnapshots.MeaningLabelAsync(db, outcome, ct),
            ContentVersionId = await SignatureSnapshots.CoreVersionAsync(db, siteId, await regulatedRecords.IsOnAsync(siteId, ct), clock.UtcNow, ct),
            Id = Ids.New(), PackRecordId = null, SubjectKind = R3Values.SubjectCertification, CertificationId = cert.Id, RecordVersion = 1,
            SignerUserId = checkedBy.Result.SignerUserId, SignerNamePrinted = checkedBy.Result.SignerName, Meaning = outcome, SignedAt = now, Level = checkedBy.Result.Level,
            AuthMethod = checkedBy.Result.AuthMethod, RecordHash = SignaturePolicy.RecordHash(content), HashAlg = Run9RecordValues.HashAlg, SignedContent = content.GetRawText(),
            ActorKind = Run9RecordValues.HumanActor, SessionId = checkedBy.Result.SessionId,
        };
        db.Add(signature);
        await db.SaveChangesAsync(ct);
        await core.MarkFirstSignedAsync(checkedBy.Session.Id, checkedBy.Result.AuthMethod, ct);
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.CertificationRecorded, RecordSigningEntityTypes.Certification, cert.Id, null,
            new
            {
                certification_type = certType.Code, certification_type_id = certType.Id, outcome, subject_type = subjectType, subject_id = subjectId, certified_at = now,
                supersedes_certification_id = req.SupersedesId, signature_id = signature.Id,
            }, reason, SiteId: siteId), ct);
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.Signed, PackRecordEntityTypes.Signature, signature.Id, null,
            new
            {
                certification_id = cert.Id, record_version = 1, signer_user_id = signature.SignerUserId, meaning = outcome, meaning_label = signature.MeaningLabel,
                content_version = await RecordSigningCore.ContentVersionAuditAsync(db, signature.ContentVersionId, ct), level = signature.Level, auth_method = signature.AuthMethod,
                session_id = signature.SessionId, hash_alg = signature.HashAlg, record_hash = Convert.ToHexStringLower(signature.RecordHash),
            }, null, SiteId: siteId, Signature: RecordSigningCore.AuditFields(signature)), ct);
        return await ViewAsync(cert, ct);
    }

    /// <summary>
    /// Run 13 R2 (FLT-28, FLT-29; F1218): a certification decided by a certification policy (the caller checked the certifier permission, the
    /// reason rule of the type, the completed work order and the separation sets, and ran the signing ceremony once: <paramref name="checkedBy"/>):
    /// the certification row (reason only where the type asks for one, the linked work order), its signature and the two audit rows, in the
    /// caller's unit of work. certified_at is the database clock.
    /// </summary>
    internal async Task<Certification> CreateForPolicyAsync(string typeCode, string outcome, string subjectType, Guid subjectId, Guid siteId, string? reason, Guid? linkedWorkOrderId,
        RecordSigningCore.Checked checkedBy, CancellationToken ct)
    {
        HumanSigner.Ensure(actor.ActorKind);
        var certType = await RecordSigningCore.ListValueAsync(db, R3Values.CertificationTypeList, typeCode, ct)
                       ?? throw new CodedException(422, RecordSigningCodes.CertificationTypeUnknown, "Choose a certification type from the list.");
        var now = await DbClock.NowAsync(db, ct);
        var cert = new Certification
        {
            Id = Ids.New(), CertificationTypeId = certType.Id, CertificationTypeCode = certType.Code, CertifierUserId = actor.ActorId, SignerActorKind = R3Values.PersonActor,
            // Run 13 fix round 1 (F1265-M): certified_at is the database clock of this transaction, the same value as the signature and the audit payload
            Outcome = outcome, SubjectType = subjectType, SubjectId = subjectId, SiteId = siteId, Reason = reason, CertifiedAt = now, LinkedWorkOrderId = linkedWorkOrderId,
        };
        db.Add(cert);
        await db.SaveChangesAsync(ct);
        var content = Content(cert);
        var signature = new RecordSignature
        {
            // Run 15 R1 (REC-02, REC-05, RC13): the outcome's list label (else the code); the regulated records version while that pack is on at the site
            MeaningLabel = await SignatureSnapshots.MeaningLabelAsync(db, outcome, ct),
            ContentVersionId = await SignatureSnapshots.CoreVersionAsync(db, siteId, await regulatedRecords.IsOnAsync(siteId, ct), clock.UtcNow, ct),
            Id = Ids.New(), PackRecordId = null, SubjectKind = R3Values.SubjectCertification, CertificationId = cert.Id, RecordVersion = 1,
            SignerUserId = checkedBy.Result.SignerUserId, SignerNamePrinted = checkedBy.Result.SignerName, Meaning = outcome, SignedAt = now, Level = checkedBy.Result.Level,
            AuthMethod = checkedBy.Result.AuthMethod, RecordHash = SignaturePolicy.RecordHash(content), HashAlg = Run9RecordValues.HashAlg, SignedContent = content.GetRawText(),
            ActorKind = Run9RecordValues.HumanActor, SessionId = checkedBy.Result.SessionId,
        };
        db.Add(signature);
        await db.SaveChangesAsync(ct);
        await core.MarkFirstSignedAsync(checkedBy.Session.Id, checkedBy.Result.AuthMethod, ct);
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.CertificationRecorded, RecordSigningEntityTypes.Certification, cert.Id, null,
            new
            {
                certification_type = certType.Code, certification_type_id = certType.Id, outcome, subject_type = subjectType, subject_id = subjectId, certified_at = now,
                supersedes_certification_id = (Guid?)null, signature_id = signature.Id, linked_work_order_id = linkedWorkOrderId,
            }, reason, SiteId: siteId), ct);
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.Signed, PackRecordEntityTypes.Signature, signature.Id, null,
            new
            {
                certification_id = cert.Id, record_version = 1, signer_user_id = signature.SignerUserId, meaning = outcome, meaning_label = signature.MeaningLabel,
                content_version = await RecordSigningCore.ContentVersionAuditAsync(db, signature.ContentVersionId, ct), level = signature.Level, auth_method = signature.AuthMethod,
                session_id = signature.SessionId, hash_alg = signature.HashAlg, record_hash = Convert.ToHexStringLower(signature.RecordHash),
            }, null, SiteId: siteId, Signature: RecordSigningCore.AuditFields(signature)), ct);
        return cert;
    }

    /// <summary>Run 13 R2 (FLT-28): the certification signing ceremony of the caller at the site (the level of the certification record type).</summary>
    internal async Task<RecordSigningCore.Checked> VerifyForPolicyAsync(Guid subjectId, Guid siteId, string? password, string? code, CancellationToken ct)
    {
        var catalogType = await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(t => t.Code == CertificationValues.RecordTypeCode, ct)
                          ?? throw new InvalidOperationException("The certification record type is not registered.");
        var level = await records.LevelNowAsync(catalogType.Id, siteId, ct);
        // Run 15 G4 (CSE-1, CSE-3): the shared signer check and the written policy before the ceremony; a refusal writes its required row
        try
        {
            await part11Checks.EnsureSignerAsync(level, siteId, ct);
            if (await policyAcks.RefusalAsync(actor.ActorId, siteId, level, ct) is { } policyRefusal) throw policyRefusal;
        }
        catch (CodedException ex) when (ex.Code is not null)
        {
            await RefusedAsync(PackRecordEntityTypes.Record, subjectId, siteId, ex.Code, ct);
            throw;
        }

        var session = await core.SessionAsync(ct);
        var siteToday = await records.SiteTodayAsync(siteId, ct);
        return await core.VerifyAsync(catalogType.Id, level, RecordSigningEntityTypes.Certification, subjectId, siteId, siteToday, password, code, session, ct);
    }

    /// <summary>Run 9 Gate 4 S4: a refused certification signing (records.signature.refused: the subject, the code; never a typed value), in a unit of its own.</summary>
    private Task RefusedAsync(string subjectType, Guid subjectId, Guid siteId, string code, CancellationToken ct) =>
        side.AuditRequiredAsync( // Run 15 R1 (F1620): a signing refusal row is required
            new AuditEntry(RecordSigningEvents.Refused, subjectType == "pack_record" ? PackRecordEntityTypes.Record : subjectType, subjectId, null,
            new { subject_kind = R3Values.SubjectCertification, subject_type = subjectType, subject_id = subjectId, code, actor_kind = ActorKinds.ToDb(actor.ActorKind) }, null,
            SiteId: siteId), ct);

    /// <summary>The content of a certification as signed (RFC 8785 canonical JSON is hashed).</summary>
    public static JsonElement Content(Certification c) => JsonSerializer.SerializeToElement(new SortedDictionary<string, object?>(StringComparer.Ordinal)
    {
        ["certification_type"] = c.CertificationTypeCode, ["certified_at"] = c.CertifiedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture),
        ["certifier_user_id"] = c.CertifierUserId, ["id"] = c.Id, ["outcome"] = c.Outcome, ["reason"] = c.Reason, ["subject_id"] = c.SubjectId, ["subject_type"] = c.SubjectType,
        ["supersedes_certification_id"] = c.SupersedesCertificationId,
    });

    public async Task<CertificationView> GetAsync(Guid id, CancellationToken ct = default)
    {
        // Run 9 R4-FIX3 (sweep b, PEN-32-AC1): a certification of a pack record whose type is hidden from the caller answers the unknown-id 404
        var c = await (await VisibleCertificationsAsync(ct)).SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (!await access.HasAsync(Actions.View, c.SiteId, ct) || await access.ExternalAsync(ct)) throw new NotFoundException(Entity);
        return await ViewAsync(c, ct);
    }

    /// <summary>Run 9 R4-FIX3 (sweep b): the certifications without those of the pack records of a type hidden from the caller (one query).</summary>
    private async Task<IQueryable<Certification>> VisibleCertificationsAsync(CancellationToken ct) =>
        db.Set<Certification>().AsNoTracking().WithoutHiddenSubjects(db, (await visibility.HiddenTypesAsync(ct)).ToList());

    public async Task<IReadOnlyList<CertificationView>> ListAsync(CancellationToken ct = default)
    {
        if (await access.ExternalAsync(ct)) return [];
        var sites = await access.SitesAsync(Actions.View, ct);
        var q = await VisibleCertificationsAsync(ct);
        if (sites is not null) q = q.Where(c => sites.Contains(c.SiteId));
        var rows = await q.OrderByDescending(c => c.CertifiedAt).Take(500).ToListAsync(ct);
        var result = new List<CertificationView>();
        foreach (var c in rows) result.Add(await ViewAsync(c, ct, withSignature: false));
        return result;
    }

    /// <summary>The effective certification of each type for a subject (the latest by certified_at); the subject outside the caller's sites answers 404.</summary>
    public async Task<IReadOnlyList<CertificationView>> ForSubjectAsync(string? subjectType, Guid? subjectId, CancellationToken ct = default)
    {
        var type = RecordSigningCore.Clean(subjectType);
        if (type is null || !CertificationValues.SubjectTypes.Contains(type) || subjectId is not { } id) throw new NotFoundException(SubjectEntity);
        if (await access.ExternalAsync(ct)) return []; // Run 9 R3-FIX S1: as GET /certifications
        await SubjectSiteAsync(type, id, ct);
        var rows = await db.Set<Certification>().AsNoTracking().Where(c => c.SubjectType == type && c.SubjectId == id).ToListAsync(ct);
        var result = new List<CertificationView>();
        foreach (var g in rows.GroupBy(c => c.CertificationTypeId)) result.Add(await ViewAsync(g.OrderByDescending(c => c.CertifiedAt).ThenByDescending(c => c.CreatedAt).First(), ct));
        return result;
    }

    /// <summary>The effective certification of a subject for a certification type (the latest by certified_at), or null.</summary>
    public static async Task<Certification?> EffectiveAsync(AppDbContext db, string subjectType, Guid subjectId, Guid certificationTypeId, CancellationToken ct) =>
        await db.Set<Certification>().AsNoTracking().Where(c => c.SubjectType == subjectType && c.SubjectId == subjectId && c.CertificationTypeId == certificationTypeId)
            .OrderByDescending(c => c.CertifiedAt).ThenByDescending(c => c.CreatedAt).FirstOrDefaultAsync(ct);

    /// <summary>The site of a subject the caller can view (an asset by its location; a pack record by its own site); else the unknown-id 404.</summary>
    private async Task<Guid> SubjectSiteAsync(string subjectType, Guid subjectId, CancellationToken ct)
    {
        Guid? site;
        if (subjectType == "pack_record")
        {
            try
            {
                site = (await records.VisibleAsync(subjectId, track: false, ct)).Row.SiteId;
            }
            catch (NotFoundException)
            {
                throw new NotFoundException(SubjectEntity);
            }
        }
        else if (subjectType == "hold")
        {
            // Run 9 R5 (K535): a hold is certified at its own site (the site of its asset or location)
            site = await db.Set<Hold>().AsNoTracking().Where(h => h.Id == subjectId).Select(h => (Guid?)h.SiteId).SingleOrDefaultAsync(ct);
        }
        else
        {
            var location = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == subjectId).Select(a => (Guid?)a.LocationId).SingleOrDefaultAsync(ct);
            site = location is { } loc ? await db.Database.SqlQuery<Guid>($"""
                SELECT r.id AS "Value" FROM app.location_closure c JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
                WHERE c.descendant_id = {loc}
                """).Select(g => (Guid?)g).FirstOrDefaultAsync(ct) : null;
        }

        if (site is not { } s || !await access.HasAsync(Actions.View, s, ct)) throw new NotFoundException(SubjectEntity);
        return s;
    }

    private async Task<CertificationView> ViewAsync(Certification c, CancellationToken ct, bool withSignature = true)
    {
        var label = await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == c.CertificationTypeId).Select(v => v.Label).SingleOrDefaultAsync(ct) ?? c.CertificationTypeCode;
        var name = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == c.CertifierUserId).Select(u => u.FullName).SingleOrDefaultAsync(ct);
        RecordSignatureView? sig = null;
        if (withSignature && await db.Set<RecordSignature>().AsNoTracking().SingleOrDefaultAsync(s => s.CertificationId == c.Id, ct) is { } s) sig = RecordSigningCore.View(s, label);
        return new CertificationView(c.Id, c.CertificationTypeCode, label, c.Outcome, c.SubjectType, c.SubjectId, c.SiteId, c.Reason, c.CertifierUserId, name, c.CertifiedAt,
            c.SupersedesCertificationId, sig);
    }

    /// <summary>GET /status-clearance-rules: the clearance rules in force of the organization.</summary>
    public async Task<IReadOnlyList<ClearanceRuleView>> ClearanceRulesAsync(CancellationToken ct = default)
    {
        if (await access.ExternalAsync(ct)) return []; // Run 9 R3-FIX S1: nothing for a sign-only account
        var rows = await db.Set<StatusClearanceRule>().AsNoTracking().Where(r => r.EffectiveTo == null).ToListAsync(ct);
        var ids = rows.Select(r => r.RecordTypeId).Distinct().ToList();
        var codes = await db.Set<RecordType>().AsNoTracking().Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Code, ct);
        return [.. rows.Select(r => new ClearanceRuleView(r.Id, codes.GetValueOrDefault(r.RecordTypeId) ?? string.Empty, r.StatusCode, r.CertificationTypeCode, r.TemplateCode,
            r.AllowOverride, r.EffectiveFrom))];
    }
}

/// <summary>
/// Run 9 R3 status clearance (PEN-28, D12; spec 3.7): a pack record moving to a status that has a clearance rule needs an effective
/// certification of the rule's type (certified or repair_unnecessary) for the record's asset (or the record itself). The rule of the record's
/// template (field "template") wins over the generic one. Without it the change is refused (409 status_clearance_required, audited in a unit of
/// its own), unless the rule allows an override and a holder of records.approve (K514 precedent) gives a reason (records.clearance.overridden, notice).
/// </summary>
public sealed class StatusClearance(AppDbContext db, IAuditWriter audit, IClock clock, PackRecordAccess access, RecordsSideEffects side, INotifier notifier)
{
    public const string TemplateField = "template";
    private const int OverrideMin = 10;

    public sealed record Overridden(StatusClearanceRule Rule, string Reason);

    /// <summary>Null when the status needs no clearance or is cleared; the override (to audit after the change) when an allowed override is used.</summary>
    public async Task<Overridden?> CheckAsync(PackRecord row, RecordType type, string toStatus, string? overrideReason, CancellationToken ct)
    {
        var rules = await db.Set<StatusClearanceRule>().AsNoTracking().Where(r => r.RecordTypeId == type.Id && r.StatusCode == toStatus && r.EffectiveTo == null).ToListAsync(ct);
        if (rules.Count == 0) return null;
        var template = PackRecordFields.Read(row.Fields).GetValueOrDefault(TemplateField);
        var rule = rules.FirstOrDefault(r => r.TemplateCode != null && r.TemplateCode == template) ?? rules.FirstOrDefault(r => r.TemplateCode == null);
        if (rule is null) return null;
        var (subjectType, subjectId) = row.AssetId is { } asset ? ("asset", asset) : ("pack_record", row.Id);
        var effective = await CertificationService.EffectiveAsync(db, subjectType, subjectId, rule.CertificationTypeId, ct);
        if (effective is not null && CertificationValues.Clearing.Contains(effective.Outcome)) return null;

        var label = await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == rule.CertificationTypeId).Select(v => v.Label).SingleOrDefaultAsync(ct) ?? rule.CertificationTypeCode;
        if (overrideReason is null) await RefuseAsync(row, rule, toStatus, effective, RecordSigningCodes.ClearanceRequired, 409, RecordSigningCodes.ClearanceText(label), ct);
        if (!rule.AllowOverride) await RefuseAsync(row, rule, toStatus, effective, RecordSigningCodes.ClearanceOverrideNotAllowed, 403, "This status cannot be cleared by an override.", ct);
        // the override is an approval of a records decision (records.approve, the K514 precedent; pack_records has no approve verb)
        if (!await access.HasInAreaAsync(Areas.Records, Actions.Approve, row.SiteId, ct)) throw new ForbiddenException("Only a person who approves records at this site can override a clearance.");
        if (overrideReason!.Length < OverrideMin) throw new CodedException(422, RecordSigningCodes.ClearanceOverrideReasonRequired, "Give the reason for the override in at least 10 characters.");
        return new Overridden(rule, overrideReason);
    }

    public async Task OverriddenAsync(PackRecord row, RecordType type, string fromStatus, Overridden o, CancellationToken ct)
    {
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.ClearanceOverridden, PackRecordEntityTypes.Record, row.Id, new { status = fromStatus },
            new { pack_record_id = row.Id, record_type = type.Code, status = row.Status, rule_id = o.Rule.Id, certification_type_id = o.Rule.CertificationTypeId, override_reason = o.Reason },
            o.Reason, SiteId: row.SiteId), ct);
        await notifier.NotifyAdministratorsAsync(R3Notices.ClearanceOverride,
            new Dictionary<string, string> { ["record"] = row.Title, ["status"] = row.Status, ["reason"] = o.Reason },
            PackRecordEntityTypes.Record, row.Id, $"{R3Notices.ClearanceOverride}:{row.Id:N}:{row.RecordVersion}", ct);
    }

    private async Task RefuseAsync(PackRecord row, StatusClearanceRule rule, string toStatus, Certification? effective, string code, int status, string text, CancellationToken ct)
    {
        await side.AuditAsync(new AuditEntry(RecordSigningEvents.ClearanceRefused, PackRecordEntityTypes.Record, row.Id, null,
            new
            {
                pack_record_id = row.Id, status = toStatus, rule_id = rule.Id, certification_type_id = rule.CertificationTypeId, template_code = rule.TemplateCode,
                effective_certification_id = effective?.Id, code, at = clock.UtcNow,
            }, null, SiteId: row.SiteId), ct);
        throw new CodedException(status, code, text);
    }
}

/// <summary>
/// Run 15 R4 (REC-50, RC11, RS-6; spec Pack D R4 4.4 item 5): the signature of a pack addendum on a record type whose layout declares
/// addendum_signature {required: true, meaning}. One shared pre-check as a slot signing (person only, the sign verb at the record's site, the
/// identity attestation of a Part 11 signer while the pack is on, the external-signer rule, the written policy, the training requirements at
/// signing, the session and the ceremony at the type's level) BEFORE the addendum is written; then, in the same transaction, the addendum row
/// and one app.record_signature row of subject pack_record_addendum (content addendum_v1, sha256-jcs, the DB clock, the signer's printed name,
/// the meaning label and the content version), audited records.packaddendum.signed. The record, its slot signatures and its hash never move.
/// A refused pre-check stores nothing and writes records.signature.refused in its own unit (F1620; a wrong factor is audited by the ceremony).
/// </summary>
public sealed class PackAddendumSigning(AppDbContext db, IActorContext actor, IAuditWriter audit, RecordSigningCore core, PackRecordAccess access,
    RecordsSideEffects side, Wrenchwell.Modules.Identity.Contracts.IQualificationGate qualifications,
    IPolicyAckGate policyAcks, Part11SignerChecks part11Checks) // Run 15 G4 (CSE-1): the pack and attestation reads moved into the shared signer check
{
    /// <summary>A layout that requires a signed addendum without naming the meaning signs it as a review.</summary>
    private const string DefaultMeaning = "review";

    /// <summary>The ceremony and the meaning checked before the addendum is written.</summary>
    public sealed record Prepared(string Level, string Meaning, string? MeaningLabel, RecordSigningCore.Checked Checked)
    {
        /// <summary>Run 15 R6 (F1695): the acknowledged qualification warning, recorded by <see cref="SignAsync"/> once the signature landed.</summary>
        public Wrenchwell.Modules.Identity.Contracts.PendingQualificationOverride? QualificationOverride { get; init; }
    }

    /// <summary>The meaning code of the layout's addendum_signature when it is required (null: an unsigned addendum, as before R4).</summary>
    internal static string? RequiredMeaning(PackLayout? layout)
    {
        if (layout?.Json[PackAddendumSignatures.LayoutKey] is not System.Text.Json.Nodes.JsonObject sig || (bool?)sig["required"] != true) return null;
        return ((string?)sig["meaning"])?.Trim() is { Length: > 0 } m ? m : DefaultMeaning;
    }

    public async Task<Prepared> PrepareAsync(PackRecord row, RecordType type, string level, DateOnly siteToday, string meaning, AddPackAddendum req, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(req);
        HumanSigner.Ensure(actor.ActorKind);
        var password = RecordSigningCore.Clean(req.Password) ?? RecordSigningCore.Clean(req.Credential);
        var code = RecordSigningCore.Clean(req.SecondFactorCode) ?? RecordSigningCore.Clean(req.SecondFactor);
        // without the ceremony nothing is stored (a request shape, not a signing attempt)
        if (password is null || (level == PackSignatureLevels.Part11 && code is null))
            throw new CodedException(422, PackAddendumSignatures.Required, PackAddendumSignatures.RequiredText);
        try
        {
            return await PrepareCoreAsync(row, type, level, siteToday, meaning, password, code, RecordSigningCore.Clean(req.QualificationAckReason), ct);
        }
        catch (CodedException ex) when (ex.Code is not (null or SignatureCodes.CredentialInvalid or SignatureCodes.Throttled))
        {
            await side.AuditRequiredAsync(new AuditEntry(RecordSigningEvents.Refused, PackRecordEntityTypes.Record, row.Id, null,
                new { pack_record_id = row.Id, record_type = type.Code, slot_no = (int?)null, code = ex.Code, route = "addendum", actor_kind = ActorKinds.ToDb(actor.ActorKind) }, null,
                SiteId: row.SiteId), ct);
            throw;
        }
    }

    private async Task<Prepared> PrepareCoreAsync(PackRecord row, RecordType type, string level, DateOnly siteToday, string meaning, string password, string? code, string? qualReason,
        CancellationToken ct)
    {
        var me = actor.ActorId;
        if (!await access.HasAsync(Actions.Sign, row.SiteId, ct))
            throw new ForbiddenException("You cannot sign pack records at this site.", $"{Areas.PackRecords}.{Actions.Sign}", row.SiteId);
        var meaningValue = await RecordSigningCore.ListValueAsync(db, SignatureSnapshots.SignatureMeaningList, meaning, ct)
                           ?? throw new CodedException(422, RecordSigningCodes.MeaningNotAllowed, RecordSigningCodes.MeaningListText, new Dictionary<string, object?> { ["meaning"] = meaning });
        // Run 15 G4 (CSE-1): the one shared signer check (identity attestation backstop PD13, external signer PD14), then the written policy
        await part11Checks.EnsureSignerAsync(level, row.SiteId, ct);
        if (await policyAcks.RefusalAsync(me, row.SiteId, level, ct) is { } policyRefusal) throw policyRefusal;
        var required = await qualifications.ForRecordTypeAsync(type.Code, null, Wrenchwell.Modules.Identity.Contracts.QualificationScopes.AtSigning, ct);
        // Run 15 R6 (F1695): an acknowledged warning is recorded by SignAsync, after the addendum's signature lands
        var qualificationOverride = await qualifications.CheckSigningDeferredAsync(me, required, qualReason, PackRecordEntityTypes.Record, row.Id, row.SiteId, ct);
        var session = await core.SessionAsync(ct);
        var checkedBy = await core.VerifyAsync(type.Id, level, PackRecordEntityTypes.Record, row.Id, row.SiteId, siteToday, password, code, session, ct);
        return new Prepared(level, meaningValue.Code, SignatureSnapshots.Bound(meaningValue.Label) ?? SignatureSnapshots.Bound(meaningValue.Code), checkedBy)
        {
            QualificationOverride = qualificationOverride,
        };
    }

    /// <summary>The signature of the addendum just inserted (the caller's transaction); its id.</summary>
    public async Task<Guid> SignAsync(PackRecord row, RecordType type, PackRecordAddendum addendum, Prepared p, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(addendum);
        ArgumentNullException.ThrowIfNull(p);
        HumanSigner.Ensure(actor.ActorKind);
        var content = PackAddendumSignatures.Content(addendum.Id, row.Id, row.SiteId, addendum.Seq, addendum.Kind, addendum.FieldCode, addendum.OldValue, addendum.NewValue,
            addendum.Reason, row.RecordVersion);
        var signedAt = await DbClock.NowAsync(db, ct); // Run 16 R5 (FX16-39): one instant for the content version and the signed-at
        var contentVersion = await SignatureSnapshots.PackVersionAsync(db, type.PackCode, row.SiteId, signedAt, ct);
        var result = p.Checked.Result;
        var signature = new RecordSignature
        {
            Id = Ids.New(), PackRecordAddendumId = addendum.Id, SubjectKind = Run15R4Values.SubjectPackRecordAddendum, RecordVersion = row.RecordVersion,
            SignerUserId = result.SignerUserId, SignerNamePrinted = result.SignerName, Meaning = p.Meaning, MeaningLabel = p.MeaningLabel, ContentVersionId = contentVersion,
            SignedAt = signedAt, Level = result.Level, AuthMethod = result.AuthMethod, RecordHash = SignaturePolicy.RecordHash(content),
            HashAlg = Run9RecordValues.HashAlg, SignedContent = content.GetRawText(), ActorKind = Run9RecordValues.HumanActor, SessionId = result.SessionId,
        };
        db.Add(signature);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (RecordSigningCore.IsUnique(e))
        {
            db.Entry(signature).State = EntityState.Detached;
            throw new CodedException(409, SignatureCodes.AlreadySigned, "This addendum is already signed.");
        }

        await core.MarkFirstSignedAsync(p.Checked.Session.Id, result.AuthMethod, ct);
        await audit.WriteAsync(new AuditEntry(PackAddendumSignatures.Signed, PackRecordEntityTypes.Signature, signature.Id, null,
            new
            {
                pack_record_id = row.Id, record_type = type.Code, addendum_id = addendum.Id, seq = addendum.Seq, signature_id = signature.Id, record_version = row.RecordVersion,
                signer_user_id = signature.SignerUserId, meaning = signature.Meaning, meaning_label = signature.MeaningLabel,
                content_version = await RecordSigningCore.ContentVersionAuditAsync(db, contentVersion, ct), content_schema = PackAddendumSignatures.ContentSchema, level = signature.Level,
                auth_method = signature.AuthMethod, hash_alg = signature.HashAlg, record_hash = Convert.ToHexStringLower(signature.RecordHash),
            }, null, SiteId: row.SiteId, Signature: RecordSigningCore.AuditFields(signature)), ct);
        if (p.QualificationOverride is { } pending) await qualifications.RecordOverrideAsync(pending, ct); // Run 15 R6 (F1695)
        return signature.Id;
    }
}
