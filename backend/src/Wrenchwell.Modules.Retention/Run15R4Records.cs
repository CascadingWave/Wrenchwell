using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 15 R4 (REC-48, PD19, RS-1; spec Pack D R4 4.2 item 4): the policy gate at Part 11 style signing. Evaluated in the signing transaction after
/// the record row lock: the pack on at the site, the protected setting policy_ack_block in force there (default true), the policy documents that
/// apply at the site and the revision in force on the site's date; an acknowledgment of an earlier (or of an upcoming) revision never counts.
/// </summary>
public sealed class PolicyAckGate(AppDbContext db, IClock clock, RegulatedRecordsPack pack, Wrenchwell.Modules.Assets.Contracts.IRestrictedDocumentTypes restricted) : IPolicyAckGate
{
    public async Task<CodedException?> RefusalAsync(Guid userId, Guid siteId, string level, CancellationToken ct = default)
    {
        if (level != PolicyAckRules.Part11) return null;
        if (!await pack.IsOnAsync(siteId, ct)) return null;
        var day = await R5Reads.LocalDateAsync(db, siteId, clock.UtcNow, ct);
        if (!await PolicyDocumentsQuery.BlockAsync(db, siteId, day, ct)) return null;
        var policies = await PolicyDocumentsQuery.PoliciesAsync(db, siteId, day, ct);
        if (policies.Count == 0) return null;
        var acked = await PolicyDocumentsQuery.AcknowledgedAsync(db, userId, [.. policies.Select(p => p.DocumentId)], ct);
        // Run 16 R4 (FX16-24, RS-R16-24, conservative = no leak): a policy of a document type restricted from the signer still blocks, but its entry
        // names no title, and the text says one of the policies is restricted (the deadlock is stated: ask an administrator)
        var hidden = await PolicyRestriction.HiddenDocumentIdsAsync(db, await restricted.HiddenTypeValueIdsAsync(ct), policies.Select(p => p.DocumentId), ct);
        var missing = policies
            .Select(p => (Policy: p, InForce: p.InForce(day)))
            .Where(p => PolicyAckRules.Decide(true, level, true, p.InForce, (IReadOnlyCollection<int>?)acked.GetValueOrDefault(p.Policy.DocumentId) ?? []) is not null)
            .Select(p => new Dictionary<string, object?>
            {
                ["documentId"] = p.Policy.DocumentId, ["title"] = hidden.Contains(p.Policy.DocumentId) ? null : p.Policy.Title, ["revisionNo"] = p.InForce,
            })
            .ToList();
        var text = missing.Any(m => m["title"] is null) ? PolicyAckCodes.RequiredText + " " + PolicyRestriction.RestrictedText : PolicyAckCodes.RequiredText;
        return missing.Count == 0 ? null
            : new CodedException(409, PolicyAckCodes.Required, text, new Dictionary<string, object?> { ["documents"] = missing });
    }
}

/// <summary>
/// Run 15 R4 (REC-48, PD19, RS-1, F1614; spec Pack D R4 4.2 items 3, 5, 6): the person's own acknowledgment of the revision in force of a written
/// policy (a controlled document whose "Controlled document type" value is in regulated_records.policy_ack_document_kinds). Person only (a non-person
/// actor or a refused source: 403 regulated_action_person_only and one identity.policyack.refused row in its own unit); a personal session only
/// (a shared device: 403 policy_ack_shared_device, one row); the document must be a policy of the organization while the pack is on (else the
/// unknown-id 404); the revision must be the one in force (409 policy_ack_revision_not_current with the current number); confirm true (422);
/// the file hash as stored (422 policy_ack_file_changed). The insert and identity.policyack.acknowledged share one transaction; a transaction
/// advisory lock and the unique key make a second call 409 already_acknowledged with the first row's id and time. The DB clock stamps the time.
/// </summary>
public sealed class PolicyAcknowledgmentService(AppDbContext db, IActorContext actor, IAuditWriter audit, IRefusalAudit refusals, IClock clock, RegulatedRecordsPack pack,
    RecordSigningCore core, IAccessEvaluator access, Wrenchwell.Modules.Assets.Contracts.IRestrictedDocumentTypes restricted)
{
    public const string Entity = "Document";

    public async Task<PolicyAcknowledgmentView> AcknowledgeAsync(Guid documentId, int revisionNo, string? fileSha256, bool confirm, CancellationToken ct = default)
    {
        // a person only, before anything is read (the RegulatedActorGuard rule; one refusal row in its own unit, required)
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            await RefusedAsync(documentId, revisionNo, RegulatedActorGuard.Code, ct);
            RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
        }

        if (!await PackOnAsync(ct)) throw new NotFoundException(Entity);
        var (session, shared) = await core.SessionAsync(ct);
        if (shared || session.Kind == SignaturePolicy.SessionKindSharedDevice)
        {
            await RefusedAsync(documentId, revisionNo, PolicyAckCodes.SharedDevice, ct);
            throw new CodedException(403, PolicyAckCodes.SharedDevice, PolicyAckCodes.SharedDeviceText);
        }

        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var policy = (await PolicyDocumentsQuery.PoliciesAsync(db, null, today, ct, documentId)).SingleOrDefault() ?? throw new NotFoundException(Entity);
        // Run 16 R4 (FX16-24): a policy of a type restricted from the person is the unknown-id 404 (no row, no refusal row naming it)
        if ((await PolicyRestriction.HiddenDocumentIdsAsync(db, await restricted.HiddenTypeValueIdsAsync(ct), [documentId], ct)).Count > 0) throw new NotFoundException(Entity);
        var inForce = policy.InForce(today);
        if (inForce is not { } current || current != revisionNo)
            throw new CodedException(409, PolicyAckCodes.RevisionNotCurrent, PolicyAckCodes.RevisionNotCurrentText, new Dictionary<string, object?> { ["currentRevisionNo"] = inForce });
        if (!confirm) throw new CodedException(422, PolicyAckCodes.ConfirmRequired, PolicyAckCodes.ConfirmRequiredText, new Dictionary<string, object?> { ["field"] = "confirm" });
        var revision = policy.Revisions.Single(r => r.RevisionNo == current);
        var stored = await db.Set<FileObject>().AsNoTracking().Where(f => f.Id == revision.FileObjectId).Select(f => f.Sha256).SingleOrDefaultAsync(ct);
        var sent = fileSha256?.Trim().ToLowerInvariant();
        if (stored is null || sent is null || !string.Equals(stored.ToLowerInvariant(), sent, StringComparison.Ordinal))
            throw new CodedException(422, PolicyAckCodes.FileChanged, PolicyAckCodes.FileChangedText, new Dictionary<string, object?> { ["field"] = "fileSha256" });

        var me = actor.ActorId;
        var key = $"policy_acknowledgment:{db.ScopeOrgId}:{me}:{documentId}:{current}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({key}))", ct);
        if (await FirstAsync(me, documentId, current, ct) is { } existing) throw Already(existing);
        var name = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == me).Select(u => u.FullName).SingleAsync(ct);
        var row = new PolicyAcknowledgment
        {
            Id = Ids.New(), UserId = me, DocumentId = documentId, RevisionId = revision.Id, RevisionNo = current, DocumentKindCode = policy.TypeCode, DocumentTitle = Bound(policy.Title),
            FileSha256 = stored.ToLowerInvariant(), SignerNamePrinted = Bound(name), SessionId = session.Id, CreatedBy = me, UpdatedBy = me,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" })
        {
            db.Entry(row).State = EntityState.Detached;
            throw Already(await FirstAsync(me, documentId, current, ct) ?? row);
        }

        var at = await db.Set<PolicyAcknowledgment>().AsNoTracking().Where(a => a.Id == row.Id).Select(a => a.AcknowledgedAt).SingleAsync(ct);
        await audit.WriteAsync(new AuditEntry(Run15R4IdentityEvents.PolicyAcknowledged, Run15R4IdentityEvents.PolicyAckEntity, row.Id, null,
            new
            {
                user_id = me, document_id = documentId, revision_id = revision.Id, revision_no = current, document_kind_code = policy.TypeCode, file_sha256 = row.FileSha256,
                session_id = row.SessionId, acknowledged_at = at,
            }, null, SiteId: policy.SiteId), ct);
        return View(row, at, policy.Title, name);
    }

    /// <summary>GET .../pending: the caller's own revisions to acknowledge (in force, not acknowledged) and upcoming ones (approved, not yet effective).</summary>
    public async Task<IReadOnlyList<PendingPolicyView>> PendingAsync(CancellationToken ct = default)
    {
        if (!HumanSigner.IsPerson(actor.ActorKind) || !await PackOnAsync(ct)) return [];
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var policies = await PolicyDocumentsQuery.PoliciesAsync(db, null, today, ct);
        // Run 16 R4 (FX16-24): policies of a type restricted from the person are not listed
        var hiddenPending = await PolicyRestriction.HiddenDocumentIdsAsync(db, await restricted.HiddenTypeValueIdsAsync(ct), policies.Select(p => p.DocumentId), ct);
        policies = [.. policies.Where(p => !hiddenPending.Contains(p.DocumentId))];
        if (policies.Count == 0) return [];
        var blocking = await PolicyDocumentsQuery.BlockAsync(db, null, today, ct);
        var acked = await PolicyDocumentsQuery.AcknowledgedAsync(db, actor.ActorId, [.. policies.Select(p => p.DocumentId)], ct);
        var fileIds = policies.SelectMany(p => p.Revisions.Select(r => r.FileObjectId)).Distinct().ToList();
        var hashes = await db.Set<FileObject>().AsNoTracking().Where(f => fileIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Sha256.ToLowerInvariant(), ct);
        string? Hash(PolicyDocumentsQuery.PolicyDocument p, int n) => p.Revisions.FirstOrDefault(r => r.RevisionNo == n) is { } r ? hashes.GetValueOrDefault(r.FileObjectId) : null;
        var items = new List<PendingPolicyView>();
        foreach (var p in policies)
        {
            var mine = acked.GetValueOrDefault(p.DocumentId) ?? [];
            if (p.InForce(today) is { } inForce && !mine.Contains(inForce))
                items.Add(new PendingPolicyView(p.DocumentId, p.Title, inForce, p.Revisions.FirstOrDefault(r => r.RevisionNo == inForce)?.EffectiveDate, blocking, "in_force") { FileSha256 = Hash(p, inForce) });
            foreach (var n in p.Upcoming(today).Where(n => !mine.Contains(n)))
                items.Add(new PendingPolicyView(p.DocumentId, p.Title, n, p.Revisions.First(r => r.RevisionNo == n).EffectiveDate, blocking, "upcoming") { FileSha256 = Hash(p, n) });
        }

        return items;
    }

    /// <summary>GET ...?userId=&amp;documentId=: audit.view at every site reads any person's rows; anyone else reads only their own.</summary>
    public async Task<IReadOnlyList<PolicyAcknowledgmentView>> ListAsync(Guid? userId, Guid? documentId, CancellationToken ct = default)
    {
        var me = actor.ActorId;
        var auditor = (await access.ForUserAsync(me, null, ct)).Grants.TryGetValue($"{Areas.Audit}.{Actions.View}", out var g) && g.AllSites;
        var who = auditor ? userId : me;
        if (!auditor && userId is { } other && other != me) return [];
        var q = db.Set<PolicyAcknowledgment>().AsNoTracking();
        if (who is { } u) q = q.Where(a => a.UserId == u);
        if (documentId is { } d) q = q.Where(a => a.DocumentId == d);
        var rows = await q.OrderBy(a => a.AcknowledgedAt).ThenBy(a => a.Id).Take(5000).ToListAsync(ct);
        // Run 16 R4 (FX16-24): rows of a document type restricted from the caller: hidden for a non-auditor; an auditor (audit.view at all sites)
        // keeps the row (audit access is not document access) with the title snapshot blank
        var hiddenRows = await PolicyRestriction.HiddenDocumentIdsAsync(db, await restricted.HiddenTypeValueIdsAsync(ct), rows.Select(r => r.DocumentId).Distinct(), ct);
        if (!auditor) rows = [.. rows.Where(r => !hiddenRows.Contains(r.DocumentId))];
        return [.. rows.Select(r => View(r, r.AcknowledgedAt, hiddenRows.Contains(r.DocumentId) ? null : r.DocumentTitle, r.SignerNamePrinted))];
    }

    private async Task<bool> PackOnAsync(CancellationToken ct) =>
        await pack.IsOnAnywhereAsync(await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct), ct);

    private Task<PolicyAcknowledgment?> FirstAsync(Guid user, Guid document, int revision, CancellationToken ct) =>
        db.Set<PolicyAcknowledgment>().AsNoTracking().FirstOrDefaultAsync(a => a.UserId == user && a.DocumentId == document && a.RevisionNo == revision, ct);

    private static CodedException Already(PolicyAcknowledgment first) =>
        new(409, PolicyAckCodes.AlreadyAcknowledged, PolicyAckCodes.AlreadyAcknowledgedText,
            new Dictionary<string, object?> { ["id"] = first.Id, ["acknowledgedAt"] = first.AcknowledgedAt });

    private static PolicyAcknowledgmentView View(PolicyAcknowledgment r, DateTimeOffset at, string? title, string? name) =>
        new(r.Id, r.UserId, r.DocumentId, r.RevisionNo, at, r.FileSha256, r.SessionId) { DocumentTitle = title, SignerNamePrinted = name };

    private static string Bound(string s) => s.Length > 200 ? s[..200] : s;

    /// <summary>One identity.policyack.refused row (ids and the code only) in its own unit; a refusal is never answered without it.</summary>
    private Task RefusedAsync(Guid documentId, int revisionNo, string code, CancellationToken ct) =>
        refusals.WriteRequiredAsync(new AuditEntry(Run15R4IdentityEvents.PolicyAckRefused, Entity.ToLowerInvariant(), documentId, null,
            new { document_id = documentId, revision_no = revisionNo, code, actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source }, null), ct);
}

/// <summary>Run 16 R4 (FX16-24, RS-R16-24): the policy documents whose document type is restricted from the caller (IRestrictedDocumentTypes).</summary>
internal static class PolicyRestriction
{
    public const string RestrictedText = "One of these policies is restricted: ask an administrator to give you access, or to review the restricted-document roles.";

    public static async Task<HashSet<Guid>> HiddenDocumentIdsAsync(AppDbContext db, IReadOnlyCollection<Guid> hidden, IEnumerable<Guid> documentIds, CancellationToken ct)
    {
        var ids = documentIds.Distinct().ToList();
        if (hidden.Count == 0 || ids.Count == 0) return [];
        var types = hidden.ToList();
        return [.. await db.Set<ControlledDocument>().AsNoTracking().Where(c => ids.Contains(c.DocumentId) && types.Contains(c.DocumentTypeValueId)).Select(c => c.DocumentId).ToListAsync(ct)]; // the register row of the document (policy ids are document ids)
    }
}
