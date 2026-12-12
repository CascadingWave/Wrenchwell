using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 9 R4 (PEN-29, AM-04; Addendum D13, K530): a qualification can carry a scope (a document and revision, a pack record procedure and
/// revision, an asset class), a role (authorized, affected, other), structured basis values, attestation ticks, an assessor (a person of the
/// organization, a different field from the verifier) and an ended date. "Ended" is computed from ended_on (the stored status keeps its
/// meaning); a type-level qualification (no scope) behaves as before. The by-scope query lists who is qualified on a scope revision as of a date.
/// A scope target of another organization or outside the caller's sites answers the same 404 as an unknown id.
/// </summary>
public sealed partial class QualificationService
{
    public const string ScopeEntity = "Qualification scope";
    private const int BasisMax = 20;
    private const int AttestationsMax = 20;
    private const int KeyMax = 60;
    private const int ValueMax = 500;
    private const int TickTextMax = 300;

    /// <summary>The validated R4 fields of a save.</summary>
    private sealed record ScopeFields(string? Kind, Guid? RefId, int? Revision, string? Role, string? Basis, string? Attestations, Guid? Assessor, DateOnly? EndedOn);

    private async Task<ScopeFields> ScopeOfAsync(SaveQualification req, CancellationToken ct)
    {
        var kind = Blank(req.ScopeKind);
        var role = Blank(req.RoleCode);
        if (kind is null && (req.ScopeRefId is not null || req.ScopeRevision is not null))
            throw new CodedException(422, IdentityR4Codes.QualificationInvalid, "Choose what the qualification is scoped to (a document, a procedure or an asset class).");
        if (kind is not null && !QualificationScopes.Kinds.Contains(kind, StringComparer.Ordinal))
            throw new CodedException(422, IdentityR4Codes.QualificationInvalid, "The scope is a document, a procedure (pack record) or an asset class.");
        // Run 12 R1d (SAF-34-AC3, F608): a role outside the three is refused by its own code
        if (role is not null && !QualificationScopes.Roles.Contains(role, StringComparer.Ordinal))
            throw new CodedException(422, ProcedureTrainingCodes.RoleCodeInvalid, "The role is authorized, affected or other.");
        if (kind is not null)
        {
            if (req.ScopeRefId is not { } target || target == Guid.Empty) throw new CodedException(422, IdentityR4Codes.QualificationInvalid, "Choose the document, procedure or asset class.");
            if (kind == QualificationScopes.AssetClass && req.ScopeRevision is not null)
                throw new CodedException(422, IdentityR4Codes.QualificationInvalid, "An asset class has no revision: leave the revision empty.");
            if (kind != QualificationScopes.AssetClass && req.ScopeRevision is not { })
                throw new CodedException(422, IdentityR4Codes.QualificationInvalid, "Give the revision the qualification covers.");
            if (req.ScopeRevision is < 1) throw new CodedException(422, IdentityR4Codes.QualificationInvalid, "The revision is a whole number from 1.");
            var (name, latest) = await ScopeTargetAsync(kind, target, ct);
            if (req.ScopeRevision is { } rev && (latest is null || rev > latest))
                throw new CodedException(422, IdentityR4Codes.ScopeRevisionUnknown, $"{(kind == QualificationScopes.Document ? "Document" : "Procedure")} '{name}' has no revision {rev}.");
        }

        if (req.EndedOn is { } ended && req.IssuedOn is { } issued && ended < issued)
            throw new CodedException(422, IdentityR4Codes.EndedBeforeIssued, "The ended date cannot be before the issue date.");
        var basis = BasisJson(req.Basis);
        var attestations = AttestationsJson(req.Attestations);
        if (req.AssessorUserId is { } assessor && (assessor == SystemActor.Id || !await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == assessor, ct)))
            throw new NotFoundException("User");
        return new ScopeFields(kind, kind is null ? null : req.ScopeRefId, kind is null ? null : req.ScopeRevision, role, basis, attestations, req.AssessorUserId, req.EndedOn);
    }

    private static void Apply(Qualification q, ScopeFields f)
    {
        q.ScopeKind = f.Kind;
        q.ScopeRefId = f.RefId;
        q.ScopeRevision = f.Revision;
        q.RoleCode = f.Role;
        q.Basis = f.Basis;
        q.Attestations = f.Attestations;
        q.AssessorUserId = f.Assessor;
        q.EndedOn = f.EndedOn;
    }

    /// <summary>
    /// The name and the latest revision of a scope target the caller can see (a pack record and a document at one of the caller's
    /// qualifications sites; an asset class of the organization); anything else is the unknown-id 404 (RS isolation).
    /// </summary>
    private async Task<(string Name, int? Latest)> ScopeTargetAsync(string kind, Guid target, CancellationToken ct)
    {
        switch (kind)
        {
            case QualificationScopes.PackRecord:
            {
                var r = await db.Set<PackRecord>().AsNoTracking().Where(x => x.Id == target).Select(x => new { x.Title, x.RecordVersion, x.SiteId }).SingleOrDefaultAsync(ct)
                        ?? throw new NotFoundException(ScopeEntity);
                if (!await SeesSiteAsync(r.SiteId, ct)) throw new NotFoundException(ScopeEntity);
                return (r.Title, r.RecordVersion);
            }

            case QualificationScopes.Document:
            {
                var d = await db.Set<Document>().AsNoTracking().Where(x => x.Id == target).Select(x => new { x.Title, x.AssetId }).SingleOrDefaultAsync(ct)
                        ?? throw new NotFoundException(ScopeEntity);
                if (d.AssetId is { } assetId && await SiteOfAssetAsync(assetId, ct) is { } site && !await SeesSiteAsync(site, ct)) throw new NotFoundException(ScopeEntity);
                var latest = await db.Set<DocumentRevision>().AsNoTracking().Where(x => x.DocumentId == target).MaxAsync(x => (int?)x.RevisionNo, ct);
                return (d.Title, latest);
            }

            default:
            {
                var name = await db.Set<AssetClass>().AsNoTracking().Where(x => x.Id == target).Select(x => x.Name).SingleOrDefaultAsync(ct) ?? throw new NotFoundException(ScopeEntity);
                return (name, null);
            }
        }
    }

    private async Task<bool> SeesSiteAsync(Guid siteId, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return true;
        return (await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.Qualifications, Actions.View, siteId);
    }

    private async Task<Guid?> SiteOfAssetAsync(Guid assetId, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT r.id AS "Value" FROM app.asset a JOIN app.location_closure c ON c.org_id = a.org_id AND c.descendant_id = a.location_id
            JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root WHERE a.id = {assetId}
            """).Select(g => (Guid?)g).FirstOrDefaultAsync(ct);

    private static string? BasisJson(JsonElement? basis)
    {
        if (basis is not { } b || b.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (b.ValueKind != JsonValueKind.Object) throw new CodedException(422, IdentityR4Codes.QualificationInvalid, "The basis is a set of named values.");
        var o = new JsonObject();
        foreach (var p in b.EnumerateObject())
        {
            if (o.Count >= BasisMax) throw new CodedException(422, IdentityR4Codes.QualificationInvalid, $"Keep the basis to {BasisMax} values.");
            var key = p.Name.Trim();
            if (key.Length is 0 or > KeyMax) throw new CodedException(422, IdentityR4Codes.QualificationInvalid, $"A basis name has 1 to {KeyMax} characters.");
            var value = p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString(),
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => p.Value.GetRawText(),
                JsonValueKind.Null => null,
                _ => throw new CodedException(422, IdentityR4Codes.QualificationInvalid, $"Give {key} as text."),
            };
            if (value is { Length: > ValueMax }) throw new CodedException(422, IdentityR4Codes.QualificationInvalid, $"Keep {key} to {ValueMax} characters.");
            o[key] = value;
        }

        return o.Count == 0 ? null : o.ToJsonString();
    }

    private static string? AttestationsJson(IReadOnlyList<AttestationTick>? ticks)
    {
        if (ticks is null || ticks.Count == 0) return null;
        if (ticks.Count > AttestationsMax) throw new CodedException(422, IdentityR4Codes.QualificationInvalid, $"Keep the attestations to {AttestationsMax}.");
        var a = new JsonArray();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in ticks)
        {
            var code = t?.Code?.Trim();
            var text = t?.Text?.Trim();
            if (string.IsNullOrEmpty(code) || code.Length > KeyMax || !codes.Add(code))
                throw new CodedException(422, IdentityR4Codes.QualificationInvalid, $"Each attestation has its own code of 1 to {KeyMax} characters.");
            if (string.IsNullOrEmpty(text) || text.Length > TickTextMax) throw new CodedException(422, IdentityR4Codes.QualificationInvalid, $"Each attestation has a text of 1 to {TickTextMax} characters.");
            if (t!.Ticked is not { } ticked) throw new CodedException(422, IdentityR4Codes.QualificationInvalid, "Say whether each attestation is ticked.");
            a.Add(new JsonObject { ["code"] = code, ["text"] = text, ["ticked"] = ticked });
        }

        return a.ToJsonString();
    }

    private static JsonElement? Json(string? text) => text is null ? null : JsonDocument.Parse(text).RootElement.Clone();

    /// <summary>Revoked or suspended, then ended (from ended_on itself, the exclusive rule), then the PLT-18 date status.</summary>
    [RuleGoverned] // window from platform.identity_defaults / qualification.expiring_days
    private static string StatusOf(Qualification q, DateOnly today, int window)
    {
        if (q.Status is QualificationStatus.Revoked or QualificationStatus.Suspended) return q.Status;
        if (QualificationEndedRule.IsEndedOn(q.EndedOn, today)) return QualificationScopes.Ended; // Run 16 R3 (FX16-2, F1845; OR14): the shared EXCLUSIVE rule (ended from the ended date itself)
        return QualificationStatus.Compute(q.Status, q.ExpiresOn, today, window);
    }

    /// <summary>PEN-29 spec 3.1: a new qualification of a person on a later revision clears the retraining flag of their earlier ones.</summary>
    private async Task ClearRetrainingAsync(Qualification saved, CancellationToken ct)
    {
        if (saved.ScopeKind is null || saved.ScopeRevision is not { } revision) return;
        var flagged = await db.Set<Qualification>().Where(x => x.UserId == saved.UserId && x.Id != saved.Id && x.ScopeKind == saved.ScopeKind && x.ScopeRefId == saved.ScopeRefId
                                                          && x.RetrainingForRevision != null && x.RetrainingForRevision <= revision).ToListAsync(ct);
        foreach (var q in flagged)
        {
            var old = q.RetrainingForRevision;
            q.RetrainingForRevision = null;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(IdentityR4Events.RetrainingCleared, EntityType, q.Id, new { retraining_for_revision = old },
                new { retraining_for_revision = (int?)null, cleared_by_qualification_id = saved.Id, scope_revision = revision }), ct);
        }
    }

    /// <summary>PEN-29-AC4: the qualification ends on a date (a reason); "ended" shows from the next day, the stored status stays; set once.</summary>
    public async Task<QualificationView> EndAsync(Guid id, EndQualification req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var q = await db.Set<Qualification>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Qualification");
        var reason = Blank(req.Reason);
        if (reason is null || reason.Length < 3) throw new ValidationException("reason", "Say why the qualification ends.");
        if (reason.Length > 1000) throw new ValidationException("reason", "Keep the reason to 1000 characters.");
        if (req.EndedOn is not { } endedOn) throw new ValidationException("endedOn", "Give the date the qualification ends.");
        if (q.Status == QualificationStatus.Revoked) throw new ConflictException("This qualification is revoked and cannot be changed.");
        if (q.EndedOn is not null) throw new ConflictException("This qualification already has an ended date.");
        // Run 14 R6 (K4, spec 3.4): [issued_on, the holder's today plus one day], else 422 ended_on_out_of_range (the Run 9 code
        // qualification_ended_before_issued stays in the body as detailCode for an end before the issue date)
        await EnsureEndedWindowAsync(q, endedOn, ct);
        q.EndedOn = endedOn;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(IdentityR4Events.QualificationEnded, EntityType, q.Id, new { ended_on = (DateOnly?)null }, new { ended_on = endedOn }, reason), ct);
        return await GetAsync(id, ct);
    }

    /// <summary>
    /// Run 12 R1d (SAF-34-AC1, AC4, AC5): GET /qualifications/{id}/certificate: the training record page of a qualification (employee, role,
    /// procedure identifier and title, revision, date, trainer, evidence) under the heading "Training record" (never a certification wording);
    /// audited identity.qualification.certificate_printed in the request's unit, so no page is answered when the audit row cannot be written.
    /// Another organization's or an unknown id is the unknown-id 404.
    /// </summary>
    public async Task<TrainingRecordPage> CertificateAsync(Guid id, CancellationToken ct = default)
    {
        var r = await RecordsQuery().AsNoTracking().SingleOrDefaultAsync(x => x.Q.Id == id, ct) ?? throw new NotFoundException("Qualification");
        var q = r.Q;
        var employee = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == q.UserId).Select(u => u.FullName).SingleOrDefaultAsync(ct) ?? "Unknown";
        string? identifier = null;
        string? title = null;
        if (q.ScopeKind == QualificationScopes.Document && q.ScopeRefId is { } doc)
        {
            title = await db.Set<Document>().AsNoTracking().Where(d => d.Id == doc).Select(d => d.Title).SingleOrDefaultAsync(ct);
            identifier = (await R12Procedures.IdentifiersAsync(db, [doc], ct)).GetValueOrDefault(doc);
        }

        var basis = q.Basis is null ? null : JsonNode.Parse(q.Basis) as JsonObject;
        var trainer = r.AssessorName ?? (string?)basis?["trainer_name"];
        var evidence = q.EvidenceFileId is { } f ? await db.Set<FileObject>().AsNoTracking().Where(x => x.Id == f).Select(x => x.OriginalName).SingleOrDefaultAsync(ct) : null;
        var page = new TrainingRecordPage(q.Id, "Training record", employee, q.RoleCode, r.TypeName, q.ScopeKind == QualificationScopes.Document ? q.ScopeRefId : null, identifier, title,
            q.ScopeRevision, q.IssuedOn, q.EndedOn, trainer, evidence, clock.UtcNow);
        await audit.WriteAsync(new AuditEntry(ProcedureTrainingEvents.CertificatePrinted, EntityType, q.Id, null,
            new { qualification_id = q.Id, user_id = q.UserId, printed_by = actor.ActorId, document_id = page.DocumentId, revision_no = q.ScopeRevision, role_code = q.RoleCode }), ct);
        return page;
    }

    /// <summary>
    /// PEN-29-AC1, AC2, AC4: the people qualified on a scope (and revision) as of a date: not revoked, issued by then, not ended or expired by
    /// then; state=retraining lists only the ones flagged for a later revision. The target must be one the caller sees (else the unknown-id 404).
    /// </summary>
    public async Task<IReadOnlyList<QualifiedPerson>> ByScopeAsync(string? scopeKind, Guid? scopeRefId, int? revision, DateOnly? asOf, string? state, CancellationToken ct = default)
    {
        var kind = Blank(scopeKind);
        if (kind is null || !QualificationScopes.Kinds.Contains(kind, StringComparer.Ordinal))
            throw new CodedException(422, IdentityR4Codes.QualificationInvalid, "The scope is a document, a procedure (pack record) or an asset class.");
        if (scopeRefId is not { } target) throw new ValidationException("scopeRefId", "Choose the document, procedure or asset class.");
        var st = Blank(state) ?? "qualified";
        if (st is not ("qualified" or "retraining")) throw new ValidationException("state", "The state is qualified or retraining.");
        try
        {
            await ScopeTargetAsync(kind, target, ct);
        }
        catch (NotFoundException) when (kind == QualificationScopes.Document)
        {
            // Run 12 R1d (SAF-34-AC4, F613): a document scope the caller cannot see lists nobody (a random and another organization's id answer
            // alike, so the list is no oracle); the pack record and asset class scopes keep the Run 9 unknown-id 404
            return [];
        }

        var (today, window) = await WindowAsync(ct);
        var day = asOf ?? today;
        var endedFloor = QualificationEndedRule.CurrentEndedFloor(day); // Run 16 R3 (FX16-2): the shared rule (exclusive)
        var q = from x in db.Set<Qualification>().AsNoTracking()
                join u in db.Set<AppUser>().AsNoTracking() on x.UserId equals u.Id
                where x.ScopeKind == kind && x.ScopeRefId == target && QualificationStatus.NotWithdrawn.Contains(x.Status) // R6: suspended is not held
                      && (x.IssuedOn == null || x.IssuedOn <= day) && (x.EndedOn == null || x.EndedOn >= endedFloor) && (x.ExpiresOn == null || x.ExpiresOn >= day)
                select new { Q = x, u.FullName };
        if (revision is { } rev) q = q.Where(r => r.Q.ScopeRevision == rev);
        if (st == "retraining") q = q.Where(r => r.Q.RetrainingForRevision != null);
        var rows = await q.OrderBy(r => r.FullName).ThenBy(r => r.Q.Id).Take(1000).ToListAsync(ct);
        return [.. rows.Select(r => new QualifiedPerson(r.Q.Id, r.Q.UserId, r.FullName, r.Q.RoleCode, StatusOf(r.Q, day, window), r.Q.ExpiresOn, r.Q.ScopeRevision,
            r.Q.RetrainingForRevision))];
    }
}

/// <summary>
/// Run 9 R4 (K529, WOM-11-AC3; SAF-R9-38): the qualification_expiring reminder. A daily sweep of the organization: a qualification that is not
/// revoked or ended and whose expiry falls inside the qualification.expiring_days window (today counts) is reminded once per qualification and
/// expiry date (app.reminder_log item type qualification, claimed before sending), to the person only, by the seeded template.
/// </summary>
public sealed class QualificationReminderService(AppDbContext db, IClock clock, RuleLookup rules, Wrenchwell.Modules.Notifications.Contracts.INotifier notifier)
{
    public const string ItemType = "qualification";
    public const string Threshold = "expiring";

    [RuleGoverned] // window from platform.identity_defaults / qualification.expiring_days
    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var window = await rules.IntAsync(IdentityRules.Set, IdentityRules.QualificationExpiringDays, ct);
        // Run 12 R4 (SAF-36-AC1, S38): a type's own expiry reminder lead (pack data, expiry_warn_lead_days) replaces the platform window
        var widest = Math.Max(window, await db.Set<QualificationType>().AsNoTracking().MaxAsync(t => t.ExpiryWarnLeadDays, ct) ?? window);
        var last = today.AddDays(widest);
        var expEndedFloor = Wrenchwell.SharedKernel.QualificationEndedRule.CurrentEndedFloor(today); // Run 16 R3 (FX16-2)
        var due = (await (from q in db.Set<Qualification>().AsNoTracking()
                          join t in db.Set<QualificationType>().AsNoTracking() on q.QualificationTypeId equals t.Id
                          join u in db.Set<AppUser>().AsNoTracking() on q.UserId equals u.Id
                          where QualificationStatus.NotWithdrawn.Contains(q.Status) && q.ExpiresOn != null && q.ExpiresOn >= today && q.ExpiresOn <= last
                                && (q.EndedOn == null || q.EndedOn >= expEndedFloor) && u.Status != "deactivated"
                          select new { q.Id, q.UserId, ExpiresOn = q.ExpiresOn!.Value, TypeName = t.Name, u.FullName, u.PrimarySiteId, Lead = t.ExpiryWarnLeadDays }).ToListAsync(ct))
            .Where(q => q.ExpiresOn <= today.AddDays(q.Lead ?? window)).ToList();
        if (due.Count == 0) return 0;
        var anySite = await db.Set<Site>().AsNoTracking().OrderBy(s => s.Id).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        var sent = 0;
        foreach (var q in due)
        {
            if ((q.PrimarySiteId ?? anySite) is not { } site) continue;
            var id = Ids.New();
            var now = clock.UtcNow;
            var me = SystemActor.Id;
            var claimed = await db.Database.SqlQuery<Guid>($"""
                INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
                VALUES ({org}, {id}, {ItemType}, {q.Id}, {Threshold}, {q.ExpiresOn}, {q.UserId}, {site}, {today}, 'immediate', {now}, {me}, {me})
                ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
                RETURNING id AS "Value"
                """).ToListAsync(ct);
            if (claimed.Count == 0) continue;
            var day = q.ExpiresOn.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var result = await notifier.NotifyAsync(new Wrenchwell.Modules.Notifications.Contracts.NotifyRequest(
                Wrenchwell.Modules.Notifications.Contracts.NotificationTypes.QualificationExpiring, [q.UserId],
                new Dictionary<string, string> { ["qualification"] = q.TypeName, ["name"] = q.FullName, ["date"] = day },
                QualificationService.EntityType, q.Id, $"{Wrenchwell.Modules.Notifications.Contracts.NotificationTypes.QualificationExpiring}:{q.Id:N}:{day}"), ct);
            var row = await db.Set<ReminderLog>().SingleAsync(x => x.Id == claimed[0], ct);
            var notice = result.Recipients.FirstOrDefault(x => x.UserId == q.UserId);
            row.State = notice is null ? "suppressed" : "sent";
            row.SentAt = notice is null ? null : clock.UtcNow;
            row.NotificationId = notice?.NotificationId;
            await db.SaveChangesAsync(ct);
            if (notice is not null) sent++;
        }

        return sent;
    }
}
