using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>Qualification status from dates (PLT-18 AC2): a pure, deterministic calculation; "expiring" is never stored.</summary>
public static class QualificationStatus
{
    public const string Valid = "valid";
    public const string Expiring = "expiring";
    public const string Expired = "expired";
    public const string Revoked = "revoked";

    /// <summary>Run 14 R6 (REF-59, M246): a suspended qualification is not held; it returns to valid only by reinstate.</summary>
    public const string Suspended = "suspended";

    /// <summary>
    /// Run 14 R6 (spec 2.5, risk 1): the stored statuses that may still be held (the dates decide). A database query filters on these instead of
    /// "not revoked", so a suspended qualification is never counted as held.
    /// </summary>
    public static readonly string[] NotWithdrawn = QualificationHolding.NotWithdrawn;

    /// <summary>Run 14 R6: the stored statuses a qualification can still leave (every one but the terminal revoked): a suspended one is ended by a deactivation too.</summary>
    public static readonly string[] NotTerminal = QualificationHolding.NotTerminal;

    /// <summary>
    /// Run 14 R6 (REF-59, spec 2.5): THE holding rule every reader uses. Held only when the status is valid (or expiring, computed), the ended
    /// date is null or after <paramref name="onDate"/> and the expiry is null or on or after it. Suspended, revoked, expired and ended are not held.
    /// </summary>
    public static bool Holds(string status, DateOnly? endedOn, DateOnly? expiresOn, DateOnly onDate) => QualificationHolding.Holds(status, endedOn, expiresOn, onDate);

    /// <summary>Expired when the expiry date is before today; expiring when it falls within the window (today counts); otherwise valid.</summary>
    [RuleGoverned] // window from platform.identity_defaults / qualification.expiring_days
    public static string Compute(string storedStatus, DateOnly? expiresOn, DateOnly today, int expiringWindowDays)
    {
        if (storedStatus is Revoked or Suspended) return storedStatus;
        if (expiresOn is not { } e) return Valid;
        if (e < today) return Expired;
        return e <= today.AddDays(expiringWindowDays) ? Expiring : Valid;
    }
}

/// <summary>
/// Qualification types (PLT-18 AC6) and qualification records on a person (D6, PLT-18 AC1-AC3). Types in use can only be
/// made inactive; records are never deleted (a wrong one is revoked with a reason) and expired ones are never removed
/// automatically. Each change is an audit event with old and new values, which is the record's edit history.
/// </summary>
public sealed partial class QualificationService(AppDbContext db, ActorContext actor, IAuditWriter audit, RuleLookup rules, IFileService files,
    Wrenchwell.Modules.Access.Contracts.IAccessEvaluator access, IClock clock, IRefusalAudit refusals) : IQualificationCheck
{
    public const string EntityType = "qualification";

    /// <summary>C-03: evidence must be a PDF, PNG or JPEG (narrower than the general upload rule, which still applies).</summary>
    private static readonly Dictionary<string, string[]> EvidenceTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["application/pdf"] = [".pdf"], ["image/png"] = [".png"], ["image/jpeg"] = [".jpg", ".jpeg"],
    };

    // ---------- types ----------

    public async Task<IReadOnlyList<QualificationTypeView>> TypesAsync(string? status, CancellationToken ct = default)
    {
        var q = db.Set<QualificationType>().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(t => t.Status == status);
        return await q.OrderBy(t => t.NameNormalized)
            .Select(t => new QualificationTypeView(t.Id, t.Name, t.IssuerGuidance, t.RequiresExpiry, t.RequiresEvidence, t.Status,
                db.Set<Qualification>().Count(x => x.QualificationTypeId == t.Id), t.RowVersion, t.MaxValidityMonths, t.MaxValidityCitation)) // Run 12 R4b (F808)
            .ToListAsync(ct);
    }

    public async Task<Guid> SaveTypeAsync(Guid? id, SaveQualificationType req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var name = req.Name?.Trim();
        if (string.IsNullOrEmpty(name)) throw new ValidationException("name", "Name is required.");
        if (name.Length > 150) throw new ValidationException("name", "Use at most 150 characters.");
        var guidance = string.IsNullOrWhiteSpace(req.IssuerGuidance) ? null : req.IssuerGuidance.Trim();
        if (guidance is { Length: > 500 }) throw new ValidationException("issuerGuidance", "Use at most 500 characters.");
        if (await db.Set<QualificationType>().AnyAsync(t => t.NameNormalized == name.ToLowerInvariant() && t.Id != id, ct)) throw new ValidationException("name", "Another qualification type has this name.");
        if (id is null)
        {
            var t = new QualificationType { OrgId = orgId, Id = Ids.New(), Name = name, IssuerGuidance = guidance, RequiresExpiry = req.RequiresExpiry, RequiresEvidence = req.RequiresEvidence, Status = "active" };
            db.Add(t);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("qualification_type.created", "qualification_type", t.Id, null, new { t.Name, t.IssuerGuidance, t.RequiresExpiry, t.RequiresEvidence }), ct);
            return t.Id;
        }

        var x = await db.Set<QualificationType>().SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Qualification type");
        if (req.RowVersion is not { } rv || rv != x.RowVersion) throw new ConcurrencyException();
        var before = new { x.Name, x.IssuerGuidance, x.RequiresExpiry, x.RequiresEvidence };
        x.Name = name;
        x.IssuerGuidance = guidance;
        x.RequiresExpiry = req.RequiresExpiry;
        x.RequiresEvidence = req.RequiresEvidence;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("qualification_type.updated", "qualification_type", x.Id, before, new { x.Name, x.IssuerGuidance, x.RequiresExpiry, x.RequiresEvidence }), ct);
        return x.Id;
    }

    /// <summary>AC6: a type is never deleted; inactive types stay on existing records and are not offered for new ones.</summary>
    public async Task SetTypeStatusAsync(Guid id, bool active, CancellationToken ct = default)
    {
        var x = await db.Set<QualificationType>().SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Qualification type");
        var target = active ? "active" : "retired";
        if (x.Status == target) return;
        var before = x.Status;
        x.Status = target;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(active ? "qualification_type.reactivated" : "qualification_type.deactivated", "qualification_type", x.Id, new { status = before }, new { status = target }), ct);
    }

    // ---------- records ----------

    public async Task<IReadOnlyList<QualificationView>> ForUserAsync(Guid userId, CancellationToken ct = default)
    {
        if (!await db.Set<AppUser>().AnyAsync(u => u.Id == userId && u.Id != SystemActor.Id, ct)) throw new NotFoundException("User");
        var (today, window) = await WindowAsync(ct);
        var rows = await RecordsQuery().Where(r => r.Q.UserId == userId).ToListAsync(ct);
        var evidence = await EvidenceAsync(rows.Select(r => r.Q.EvidenceFileId), ct);
        return rows.Select(r => View(r.Q, r.TypeName, r.VerifiedByName, today, window, evidence, r.AssessorName, r.ScopeRefName)).OrderBy(v => v.TypeName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<QualificationView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var (today, window) = await WindowAsync(ct);
        var r = await RecordsQuery().SingleOrDefaultAsync(x => x.Q.Id == id, ct) ?? throw new NotFoundException("Qualification");
        await EnsureHolderInScopeAsync(r.Q.UserId, ct);
        return View(r.Q, r.TypeName, r.VerifiedByName, today, window, await EvidenceAsync([r.Q.EvidenceFileId], ct), r.AssessorName, r.ScopeRefName);
    }

    /// <summary>
    /// Run 12 R4 (SAF-36-AC5, RS isolation): another person's qualification is read only by a holder of qualifications.view at one of the sites
    /// the qualification's person works at (their own grants); otherwise the unknown-id 404 (never a 403 that would confirm the record exists).
    /// </summary>
    private async Task EnsureHolderInScopeAsync(Guid holderId, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind) || actor.ActorId == holderId) return;
        var mine = (await access.ForUserAsync(actor.ActorId, null, ct)).SitesFor($"{Wrenchwell.Modules.Access.Contracts.Areas.Qualifications}.{Wrenchwell.Modules.Access.Contracts.Actions.View}");
        if (mine is null) throw new NotFoundException("Qualification");
        if (mine.AllSites) return;
        var holder = (await access.ForUserAsync(holderId, null, ct)).OwnGrants.Values.Aggregate(new Wrenchwell.Modules.Access.Contracts.SiteSet(false, new HashSet<Guid>()), (a, b) => a.Union(b));
        if (!holder.AllSites && !holder.SiteIds.Overlaps(mine.SiteIds)) throw new NotFoundException("Qualification");
    }

    public async Task<Guid> AddAsync(Guid userId, SaveQualification req, CancellationToken ct = default) => await AddAsync(userId, req, null, ct);

    /// <summary>C-03: a new qualification, with its evidence file in the same request when one is given.</summary>
    public async Task<Guid> AddAsync(Guid userId, SaveQualification req, FileUpload? evidence, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (!await db.Set<AppUser>().AnyAsync(u => u.Id == userId && u.Id != SystemActor.Id, ct)) throw new NotFoundException("User");
        var type = req.QualificationTypeId is { } tid ? await db.Set<QualificationType>().SingleOrDefaultAsync(t => t.Id == tid && t.Status == "active", ct) : null;
        if (type is null) throw new ValidationException("qualificationTypeId", "Choose an active qualification type.");
        await RefusePersonOnlyAsync(userId, type.Id, "add_qualification", ct); // Run 14 R6 (REF-59-AC4, Q-R6-5)
        await EnsurePersonForEvaluationAsync(type, userId, ct);
        req = CappedValidity(req, type);
        CheckBasisSchema(req, type, evidence is not null); // Run 13 R4 (FLT-44, FLT-45; FL20): presence of the basis schema's items, before anything else
        Validate(req, type, hasEvidenceFile: evidence is not null);
        var scope = await ScopeOfAsync(req, ct); // Run 9 R4 (PEN-29, D13)
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var q = new Qualification
        {
            OrgId = orgId, Id = Ids.New(), UserId = userId, QualificationTypeId = type.Id, CertificateNumber = Blank(req.CertificateNumber), Issuer = Blank(req.Issuer),
            IssuedOn = req.IssuedOn, ExpiresOn = req.ExpiresOn, VerifiedBy = req.Verified ? actor.ActorId : null, VerifiedOn = req.Verified ? today : null, Status = "valid",
            EvaluatedOn = req.EvaluatedOn,
        };
        Apply(q, scope);
        db.Add(q);
        await db.SaveChangesAsync(ct);
        // Run 14 R6 (spec 2.2): the history row "added", effective from the issue date (else the holder's today), in this transaction
        var added = await WriteHistoryAsync(q, Data.Entities.Run14RefrigerantR6Values.ChangeAdded, Data.Entities.Run14RefrigerantR6Values.HistoryValid,
            q.IssuedOn ?? await HolderTodayAsync(userId, ct), null, ct);
        await audit.WriteAsync(new AuditEntry("qualification.added", EntityType, q.Id, null, WithHistory(Snapshot(q, type.Name), added.Id)), ct);
        if (evidence is not null) await LinkEvidenceAsync(q, evidence, ct);
        await ClearRetrainingAsync(q, ct); // PEN-29 spec 3.1: a qualification on the new revision clears the flag of the earlier one
        return q.Id;
    }

    /// <summary>
    /// Run 12 R4 (SAF-36, S38): under a type with an evaluation cap (pack data) the evaluation date is required (422 evaluated_on_required), the
    /// expiry defaults to the evaluation plus the cap and a later one is refused 422 qualification_validity_exceeds_maximum (nothing written).
    /// </summary>
    private static SaveQualification CappedValidity(SaveQualification req, QualificationType type)
    {
        var d = QualificationValidityRules.Decide(req.EvaluatedOn, req.ExpiresOn, type.MaxValidityMonths);
        if (d.Code == QualificationValidityCodes.EvaluatedOnRequired)
        {
            throw new CodedException(422, d.Code, $"Give the evaluation date: {type.Name} has a maximum validity counted from the evaluation.",
                new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["evaluatedOn"] = ["Give the evaluation date."] } });
        }

        if (d.Code == QualificationValidityCodes.ExceedsMaximum && d.MaxExpiry is { } max && type.MaxValidityMonths is { } cap)
        {
            throw new CodedException(422, d.Code, QualificationValidityRules.ExceedsMessage(max, cap),
                new Dictionary<string, object?> { ["maxExpiresOn"] = max, ["errors"] = new Dictionary<string, string[]> { ["expiresOn"] = [QualificationValidityRules.ExceedsMessage(max, cap)] } });
        }

        return req with { ExpiresOn = d.ExpiresOn };
    }

    /// <summary>
    /// Run 12 R4b (F808, SAF-36): an edit whose body leaves the evaluatedOn key OUT keeps the stored evaluation date (never 422 evaluated_on_required
    /// for a form that does not show it); a key sent (null included) is taken as sent, so an explicit null under a capped type stays refused.
    /// </summary>
    private static SaveQualification KeepAbsentEvaluation(SaveQualification req, Qualification q) => req.EvaluatedOnSent ? req : req with { EvaluatedOn = q.EvaluatedOn };

    /// <summary>
    /// Run 12 R4 (S27, F502, SAF-36-AC6): an evaluation under a capped type is recorded by a person only; any other actor is refused 403
    /// regulated_action_person_only with one records.regulatedaction.refused row in its own unit.
    /// </summary>
    private async Task EnsurePersonForEvaluationAsync(QualificationType type, Guid userId, CancellationToken ct)
    {
        if (type.MaxValidityMonths is null || RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, EntityType, userId, null,
            new
            {
                actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action = "record_evaluation", subject_kind = RegulatedSubjects.Certification,
                qualification_type_id = type.Id, user_id = userId, reason = "human_only", code = RegulatedActorGuard.Code,
            }), ct);
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
    }

    /// <summary>AC1: an edit keeps the earlier values in the audit history (old and new values), never overwritten silently.</summary>
    public async Task<Guid> UpdateAsync(Guid id, SaveQualification req, CancellationToken ct = default) => await UpdateAsync(id, req, null, ct);

    /// <summary>
    /// C-03: an edit, with a new or replacing evidence file in the same request when one is given. Answers the id of the record in force:
    /// Run 12 R1d (SAF-34-AC2, F609): a new role on a training record (a qualification scoped to a document) is a NEW qualification; the
    /// earlier one is kept and ends on the new one's issue date (the training history is never overwritten).
    /// </summary>
    public async Task<Guid> UpdateAsync(Guid id, SaveQualification req, FileUpload? evidence, CancellationToken ct = default)
    {
        // Run 14 R6 (review nit): the row lock of the status changes, so an edit and a suspend, reinstate or revoke at once read each other's status
        await LockAsync(id, ct);
        var q = await db.Set<Qualification>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Qualification");
        if (q.Status == "revoked") throw new ConflictException("This qualification is revoked and cannot be changed.");
        if (req.RowVersion is not { } rv || rv != q.RowVersion) throw new ConcurrencyException();
        var type = await db.Set<QualificationType>().SingleAsync(t => t.Id == q.QualificationTypeId, ct);
        await RefusePersonOnlyAsync(q.Id, type.Id, "update_qualification", ct); // Run 14 R6 (Q-R6-5)
        await EnsurePersonForEvaluationAsync(type, q.UserId, ct);
        req = CappedValidity(KeepAbsentEvaluation(req, q), type);
        CheckBasisSchema(req, type, evidence is not null || q.EvidenceFileId is not null); // Run 13 R4 (FLT-44, FL20)
        Validate(req, type, hasEvidenceFile: evidence is not null || q.EvidenceFileId is not null);
        await EnsureEndedNotShortenedAsync(q, req.EndedOn, ct); // Run 13 R4 (FLT-47 design): a written stamp never shortens
        if (req.EndedOn is { } newEnded && newEnded != q.EndedOn) await EnsureEndedWindowAsync(q, newEnded, ct); // Run 14 R6 (K4)
        var scope = await ScopeOfAsync(req, ct); // Run 9 R4 (PEN-29, D13)
        if (q.ScopeKind == QualificationScopes.Document && q.RoleCode is { } oldRole && scope.Role is { } newRole && newRole != oldRole)
            return await ChangeRoleAsync(q, type, req, scope, evidence, ct);
        var before = Snapshot(q, type.Name);
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var was = (q.CertificateNumber, q.Issuer, q.IssuedOn, q.ExpiresOn);
        q.CertificateNumber = Blank(req.CertificateNumber);
        q.Issuer = Blank(req.Issuer);
        q.IssuedOn = req.IssuedOn;
        q.ExpiresOn = req.ExpiresOn;
        q.EvaluatedOn = req.EvaluatedOn;
        Apply(q, scope);
        if (req.Verified && q.VerifiedBy is null)
        {
            q.VerifiedBy = actor.ActorId;
            q.VerifiedOn = today;
        }
        else if (!req.Verified)
        {
            q.VerifiedBy = null;
            q.VerifiedOn = null;
        }

        await db.SaveChangesAsync(ct);
        // Run 14 R6 (REF-60-AC2, spec 2.2): a change of the number, issuer or dates writes the history row "updated", effective from the holder's today
        Guid? historyId = null;
        if (was != (q.CertificateNumber, q.Issuer, q.IssuedOn, q.ExpiresOn))
            historyId = (await WriteHistoryAsync(q, Data.Entities.Run14RefrigerantR6Values.ChangeUpdated, HistoryStatusOf(q.Status), await HolderTodayAsync(q.UserId, ct), null, ct)).Id;
        await audit.WriteAsync(new AuditEntry("qualification.updated", EntityType, q.Id, before,
            historyId is { } hid ? WithHistory(Snapshot(q, type.Name), hid) : Snapshot(q, type.Name)), ct);
        if (evidence is not null) await LinkEvidenceAsync(q, evidence, ct);
        return q.Id;
    }

    /// <summary>SAF-34-AC2: the role change of a training record: the earlier record ends on the new issue date and a new record carries the new role.</summary>
    private async Task<Guid> ChangeRoleAsync(Qualification old, QualificationType type, SaveQualification req, ScopeFields scope, FileUpload? evidence, CancellationToken ct)
    {
        var issued = req.IssuedOn ?? await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        if (old.EndedOn is not null) throw new ConflictException("This training record has already ended; record the new role on a new record.");
        if (old.IssuedOn is { } was && issued < was) throw new CodedException(422, IdentityR4Codes.EndedBeforeIssued, "The new role cannot start before the earlier record was issued.");
        var before = Snapshot(old, type.Name);
        old.EndedOn = issued;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(IdentityR4Events.QualificationEnded, EntityType, old.Id, new { ended_on = (DateOnly?)null },
            new { ended_on = issued, role_code = old.RoleCode, replaced_by_role = scope.Role }, "Role changed", null, "ended_on"), ct);
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var q = new Qualification
        {
            OrgId = old.OrgId, Id = Ids.New(), UserId = old.UserId, QualificationTypeId = old.QualificationTypeId, CertificateNumber = Blank(req.CertificateNumber), Issuer = Blank(req.Issuer),
            IssuedOn = issued, ExpiresOn = req.ExpiresOn, VerifiedBy = req.Verified ? actor.ActorId : null, VerifiedOn = req.Verified ? today : null, Status = "valid",
        };
        Apply(q, scope with { EndedOn = null });
        db.Add(q);
        await db.SaveChangesAsync(ct);
        var added = await WriteHistoryAsync(q, Data.Entities.Run14RefrigerantR6Values.ChangeAdded, Data.Entities.Run14RefrigerantR6Values.HistoryValid, issued, null, ct); // Run 14 R6
        await audit.WriteAsync(new AuditEntry("qualification.added", EntityType, q.Id, before, WithHistory(Snapshot(q, type.Name), added.Id), "Role changed"), ct);
        if (evidence is not null) await LinkEvidenceAsync(q, evidence, ct);
        return q.Id;
    }

    // ---------- evidence (C-03, PLT-18; Identity addendum 4.1) ----------

    /// <summary>The qualification of this person, or 404 (another person's or another organization's id looks absent).</summary>
    private async Task<Qualification> OfPersonAsync(Guid userId, Guid id, CancellationToken ct) =>
        await db.Set<Qualification>().SingleOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct) ?? throw new NotFoundException("Qualification");

    /// <summary>Attach or replace the evidence file. The earlier file is kept (files are never deleted).</summary>
    public async Task<QualificationView> AttachEvidenceAsync(Guid userId, Guid id, FileUpload upload, int? rowVersion, CancellationToken ct = default)
    {
        var q = await OfPersonAsync(userId, id, ct);
        if (q.Status == "revoked") throw new ConflictException("This qualification is revoked and cannot be changed.");
        if (rowVersion is not { } rv || rv != q.RowVersion) throw new ConcurrencyException();
        await LinkEvidenceAsync(q, upload, ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Clear the evidence link; the stored file stays. Refused when nothing else would satisfy the type.</summary>
    public async Task<QualificationView> RemoveEvidenceAsync(Guid userId, Guid id, int? rowVersion, CancellationToken ct = default)
    {
        var q = await OfPersonAsync(userId, id, ct);
        if (q.Status == "revoked") throw new ConflictException("This qualification is revoked and cannot be changed.");
        if (rowVersion is not { } rv || rv != q.RowVersion) throw new ConcurrencyException();
        if (q.EvidenceFileId is not { } fileId) throw new NotFoundException("Evidence file");
        var type = await db.Set<QualificationType>().SingleAsync(t => t.Id == q.QualificationTypeId, ct);
        if (type.RequiresEvidence && string.IsNullOrWhiteSpace(q.CertificateNumber))
        {
            throw new ValidationException("evidence", "This qualification type needs a certificate number or an evidence file. Add a certificate number before removing the file.");
        }

        q.EvidenceFileId = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("identity.qualification.evidence_removed", EntityType, q.Id, new { file_id = fileId }, null), ct);
        return await GetAsync(id, ct);
    }

    /// <summary>The evidence file for download; every download is audited (never the content).</summary>
    public async Task<(string Name, string ContentType, byte[] Content)> DownloadEvidenceAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        var q = await OfPersonAsync(userId, id, ct);
        if (q.EvidenceFileId is not { } fileId) throw new NotFoundException("Evidence file");
        var read = await files.ReadAsync(fileId, ct) ?? throw new NotFoundException("Evidence file");
        await audit.WriteAsync(new AuditEntry("identity.qualification.evidence_downloaded", EntityType, q.Id, null, new { file_id = fileId, name = read.File.OriginalName }), ct);
        return (read.File.OriginalName, read.File.ContentType, read.Content);
    }

    private async Task LinkEvidenceAsync(Qualification q, FileUpload upload, CancellationToken ct)
    {
        var name = upload.FileName ?? string.Empty;
        var type = (upload.ContentType ?? string.Empty).Split(';')[0].Trim();
        if (name.Length > 0 && (!EvidenceTypes.TryGetValue(type, out var exts) || !exts.Contains(Path.GetExtension(name).ToLowerInvariant())))
        {
            throw new ValidationException("file", "Evidence must be a PDF, PNG or JPEG file.");
        }

        var stored = await files.StoreUploadAsync(upload, EntityType, q.Id, "file", ct);
        var old = q.EvidenceFileId;
        q.EvidenceFileId = stored.Id;
        await db.SaveChangesAsync(ct);
        if (old is null)
        {
            await audit.WriteAsync(new AuditEntry("identity.qualification.evidence_attached", EntityType, q.Id, null,
                new { file_id = stored.Id, name = stored.OriginalName, size_bytes = stored.SizeBytes, sha256 = stored.Sha256 }), ct);
        }
        else
        {
            await audit.WriteAsync(new AuditEntry("identity.qualification.evidence_replaced", EntityType, q.Id, new { file_id = old },
                new { file_id = stored.Id, name = stored.OriginalName, size_bytes = stored.SizeBytes, sha256 = stored.Sha256 }), ct);
        }
    }

    private async Task<Dictionary<Guid, EvidenceFileView>> EvidenceAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var wanted = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        if (wanted.Count == 0) return [];
        return await db.Set<FileObject>().AsNoTracking().Where(f => wanted.Contains(f.Id))
            .ToDictionaryAsync(f => f.Id, f => new EvidenceFileView(f.Id, f.OriginalName, f.SizeBytes, f.CreatedAt), ct);
    }

    /// <summary>A wrong or withdrawn qualification is revoked with a reason; the record stays (never deleted).</summary>
    /// <remarks>
    /// Run 14 R6 (spec 4.1): from valid or suspended (row lock), person-only for a person-only type, the reason 10 to 500 characters (the history
    /// CHECK; asked after the lookup, so an unknown or foreign id stays the unknown 404) and the history row "revoked" effective from the holder's
    /// site-local today, in this transaction. Revoked stays terminal.
    /// </remarks>
    public async Task RevokeAsync(Guid id, string? reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("reason", "Give a reason.");
        await LockAsync(id, ct);
        var q = await db.Set<Qualification>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Qualification");
        await RefusePersonOnlyAsync(q.Id, q.QualificationTypeId, "revoke_qualification", ct);
        if (q.Status == QualificationStatus.Revoked) throw new ConflictException("This qualification is already revoked.");
        var text = StatusReason(reason);
        var before = q.Status;
        q.Status = QualificationStatus.Revoked;
        await SaveStatusAsync(ct);
        var history = await WriteHistoryAsync(q, Data.Entities.Run14RefrigerantR6Values.ChangeRevoked, Data.Entities.Run14RefrigerantR6Values.HistoryRevoked,
            await HolderTodayAsync(q.UserId, ct), text, ct);
        await audit.WriteAsync(new AuditEntry("qualification.revoked", EntityType, q.Id, new { status = before }, new { status = QualificationStatus.Revoked, history_id = history.Id }, text), ct);
    }

    private static object WithHistory(object snapshot, Guid historyId)
    {
        var o = System.Text.Json.JsonSerializer.SerializeToNode(snapshot) as System.Text.Json.Nodes.JsonObject ?? [];
        o["history_id"] = historyId.ToString();
        return o;
    }

    public async Task<IReadOnlyList<QualificationHistoryRow>> HistoryAsync(Guid id, CancellationToken ct = default)
    {
        if (!await db.Set<Qualification>().AnyAsync(x => x.Id == id, ct)) throw new NotFoundException("Qualification");
        return await db.Set<AuditEvent>().Where(e => e.EntityType == EntityType && e.EntityId == id).OrderBy(e => e.Seq)
            .Select(e => new QualificationHistoryRow(e.OccurredAt, e.Action, e.ActorName, e.OldValue, e.NewValue, e.Reason)).ToListAsync(ct);
    }

    // ---------- assignment hook (AC3) ----------

    public async Task<IReadOnlyList<QualificationWarning>> CheckAssignmentAsync(Guid userId, IReadOnlyCollection<Guid>? requiredTypeIds = null, CancellationToken ct = default)
    {
        var (today, window) = await WindowAsync(ct);
        var rows = await RecordsQuery().Where(r => r.Q.UserId == userId).ToListAsync(ct);
        var views = rows.Select(r => View(r.Q, r.TypeName, r.VerifiedByName, today, window, null, r.AssessorName, r.ScopeRefName)).ToList();
        var warnings = new List<QualificationWarning>();
        // Run 14 R6 (REF-59-AC2, spec 5): a suspended qualification is named "suspended" (a per-type reason), never counted as held; a type also
        // held by another (valid) qualification of the person gets no suspended warning
        var heldTypes = views.Where(v => QualificationStatus.Holds(v.Status, v.EndedOn, v.ExpiresOn, today)).Select(v => v.QualificationTypeId).ToHashSet();
        foreach (var v in views.Where(v => requiredTypeIds is null || requiredTypeIds.Contains(v.QualificationTypeId)))
        {
            if (v.Status == QualificationStatus.Expired) warnings.Add(new QualificationWarning(userId, v.Id, v.TypeName, v.Status, v.ExpiresOn, $"{v.TypeName} expired on {v.ExpiresOn:yyyy-MM-dd}."));
            else if (v.Status == QualificationStatus.Expiring) warnings.Add(new QualificationWarning(userId, v.Id, v.TypeName, v.Status, v.ExpiresOn, $"{v.TypeName} expires on {v.ExpiresOn:yyyy-MM-dd}."));
            else if (v.Status == QualificationStatus.Suspended && !heldTypes.Contains(v.QualificationTypeId))
                warnings.Add(new QualificationWarning(userId, v.Id, v.TypeName, v.Status, v.ExpiresOn, $"{v.TypeName} is suspended."));
        }

        if (requiredTypeIds is not null)
        {
            // Run 9 R4: an ended one is not held; Run 14 R6: a suspended one is warned as suspended above, never as missing too. An expired one
            // keeps its expired warning (as built) and is not also missing.
            var held = views.Where(v => v.Status is QualificationStatus.Valid or QualificationStatus.Expiring or QualificationStatus.Expired or QualificationStatus.Suspended)
                .Select(v => v.QualificationTypeId).ToHashSet();
            foreach (var missing in requiredTypeIds.Where(t => !held.Contains(t)))
            {
                var name = await db.Set<QualificationType>().Where(t => t.Id == missing).Select(t => t.Name).FirstOrDefaultAsync(ct) ?? "Qualification";
                warnings.Add(new QualificationWarning(userId, null, name, "missing", null, $"No {name} on record."));
            }
        }

        return warnings;
    }

    public async Task RecordOverrideAsync(Guid userId, string subjectType, Guid subjectId, IReadOnlyList<QualificationWarning> warnings, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("reason", "Give a reason for assigning despite the warning.");
        if (!await db.Set<AppUser>().AnyAsync(u => u.Id == userId && u.Id != SystemActor.Id, ct)) throw new NotFoundException("User");
        await audit.WriteAsync(new AuditEntry(QualificationActions.WarningOverridden, "app_user", userId, null,
            new { subject_type = subjectType, subject_id = subjectId, warnings = warnings.Select(w => new { w.TypeName, w.Status, w.ExpiresOn }).ToList() }, reason.Trim()), ct);
    }

    private IQueryable<QRow> RecordsQuery() =>
        from q in db.Set<Qualification>()
        join t in db.Set<QualificationType>() on q.QualificationTypeId equals t.Id
        join v in db.Set<AppUser>() on q.VerifiedBy equals v.Id into vs
        from v in vs.DefaultIfEmpty()
        join a in db.Set<AppUser>() on q.AssessorUserId equals a.Id into ass
        from a in ass.DefaultIfEmpty()
        select new QRow
        {
            Q = q, TypeName = t.Name, VerifiedByName = v == null ? null : v.FullName, AssessorName = a == null ? null : a.FullName,
            // Run 9 R4 (PEN-29, K641): the display name of a document or asset class scope; a pack record scope is never named here (a visibility
            // rule may hide the record, so its title is not shown outside the record's own read path; the screen falls back to the id)
            ScopeRefName = q.ScopeKind == "document" ? db.Set<Document>().Where(d => d.Id == q.ScopeRefId).Select(d => d.Title).FirstOrDefault()
                : q.ScopeKind == "asset_class" ? db.Set<AssetClass>().Where(c => c.Id == q.ScopeRefId).Select(c => c.Name).FirstOrDefault()
                : null,
        };

    private sealed class QRow
    {
        public Qualification Q { get; init; } = default!;

        public string TypeName { get; init; } = default!;

        public string? VerifiedByName { get; init; }

        public string? AssessorName { get; init; }

        public string? ScopeRefName { get; init; }
    }

    private async Task<(DateOnly Today, int Window)> WindowAsync(CancellationToken ct) =>
        (await BusinessDate.DateOfAsync(db, clock.UtcNow, ct), await rules.IntAsync(IdentityRules.Set, IdentityRules.QualificationExpiringDays, ct));

    private static QualificationView View(Qualification q, string typeName, string? verifiedBy, DateOnly today, int window, IReadOnlyDictionary<Guid, EvidenceFileView>? evidence = null,
        string? assessorName = null, string? scopeRefName = null)
    {
        var status = StatusOf(q, today, window);
        int? days = q.ExpiresOn is { } e ? e.DayNumber - today.DayNumber : null;
        var file = q.EvidenceFileId is { } fid && evidence is not null && evidence.TryGetValue(fid, out var f) ? f : null;
        return new QualificationView(q.Id, q.UserId, q.QualificationTypeId, typeName, q.CertificateNumber, q.Issuer, q.IssuedOn, q.ExpiresOn, verifiedBy, q.VerifiedOn, status, days, q.RowVersion, file,
            q.ScopeKind, q.ScopeRefId, q.ScopeRevision, q.RoleCode, Json(q.Basis), Json(q.Attestations), q.AssessorUserId, assessorName, q.EndedOn, q.RetrainingForRevision, scopeRefName,
            q.EvaluatedOn); // Run 12 R4b (F808)
    }

    private static void Validate(SaveQualification req, QualificationType type, bool hasEvidenceFile = false)
    {
        var errors = new Dictionary<string, string[]>();
        if (type.RequiresExpiry && req.ExpiresOn is null) errors["expiresOn"] = ["This qualification type needs an expiry date."];
        // C-03 (D4): a certificate number OR an evidence file satisfies a type that requires evidence
        if (type.RequiresEvidence && string.IsNullOrWhiteSpace(req.CertificateNumber) && !hasEvidenceFile)
        {
            errors["certificateNumber"] = ["This qualification type needs a certificate number or an evidence file."];
        }
        if (req.CertificateNumber?.Trim() is { Length: > 100 }) errors["certificateNumber"] = ["Use at most 100 characters."];
        if (req.Issuer?.Trim() is { Length: > 200 }) errors["issuer"] = ["Use at most 200 characters."];
        if (req.IssuedOn is { } i && req.ExpiresOn is { } e && e < i) errors["expiresOn"] = ["The expiry date cannot be before the issue date."];
        if (errors.Count > 0) throw new ValidationException(errors);
    }

    private static object Snapshot(Qualification q, string typeName) => new
    {
        type = typeName, certificate_number = q.CertificateNumber, q.Issuer, issued_on = q.IssuedOn, expires_on = q.ExpiresOn, verified_on = q.VerifiedOn,
        scope_kind = q.ScopeKind, scope_ref_id = q.ScopeRefId, scope_revision = q.ScopeRevision, role_code = q.RoleCode, assessor_user_id = q.AssessorUserId, ended_on = q.EndedOn,
        basis = Json(q.Basis), attestations = Json(q.Attestations),
    };

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
