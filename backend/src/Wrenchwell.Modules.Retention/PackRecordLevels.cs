using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 9 R2 signature level per record type, effective-dated (PEN-14 AC1 to AC6; Functional Spec Pack enablement R2 section 3.2; forks K514,
/// D8, D35). A stricter level is in force from its date at once (approved by the saver, records.signaturelevel.set); a lower one is stored
/// proposed (records.signaturelevel.proposed) until a different administrator approves it before its date (records.signaturelevel.approved,
/// records.approve). No back-dating: the effective date is today or later ("today" reads IClock, K575). The level of a signature is the
/// latest approved row on or before the signing date, else the pack's default level (the switch-on row normally exists).
/// </summary>
public sealed class PackRecordSignatureLevelService(AppDbContext db, IAuditWriter audit, IClock clock, IActorContext actor, IApprovalPolicy approvals, PackTypeCatalog catalog,
    Wrenchwell.Modules.Access.Contracts.IRecordVisibility visibility, PackRecordAccess access, IRefusalAudit refusals)
    : IRecordTypeSignatureLevel
{
    public const string Entity = "Signature level";

    public async Task<string> LevelAsync(Guid recordTypeId, DateOnly onDate, CancellationToken ct = default)
    {
        var rows = await db.Set<RecordTypeSignatureLevel>().AsNoTracking().Where(r => r.RecordTypeId == recordTypeId && r.ApprovedAt != null && r.EffectiveFrom <= onDate)
            .Select(r => new { r.EffectiveFrom, r.Level }).ToListAsync(ct);
        var fallback = await db.Set<RecordType>().AsNoTracking().Where(t => t.Id == recordTypeId).Select(t => t.SignatureLevel).SingleOrDefaultAsync(ct);
        return Resolve(rows.Select(r => (r.EffectiveFrom, r.Level)), fallback);
    }

    /// <summary>The pure resolver: the level of the latest approved row on or before the date, else the type's default, else simple.</summary>
    public static string Resolve(IEnumerable<(DateOnly EffectiveFrom, string Level)> approvedOnOrBefore, string? typeDefault) =>
        approvedOnOrBefore.OrderByDescending(r => r.EffectiveFrom).Select(r => r.Level).FirstOrDefault() ?? typeDefault ?? PackSignatureLevels.Simple;

    public async Task<IReadOnlyList<SignatureLevelView>> ListAsync(string typeCode, CancellationToken ct = default)
    {
        var type = await TypeAsync(typeCode, ct, read: true); // Run 12 R6b (R6-D4, F1018): every pack-coded type the retention page lists answers
        var rows = await db.Set<RecordTypeSignatureLevel>().AsNoTracking().Where(r => r.RecordTypeId == type.Id).OrderBy(r => r.EffectiveFrom).ToListAsync(ct);
        return await ViewsAsync(type, rows, ct);
    }

    public async Task<SignatureLevelView> SaveAsync(string typeCode, SaveSignatureLevel req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var type = await TypeAsync(typeCode, ct);
        await RegulatedActorLevelAsync(type, ActionLevelChange, null, ct); // Run 15 R4 (REC-50, RC8): one refusal row per non-person attempt
        if (actor.ActorKind != ActorKind.User) throw new CodedException(403, PackRecordCodes.ActorNotAllowed, "Only a person can change a signature level.");
        var errors = new Dictionary<string, string[]>();
        var level = req.Level?.Trim();
        if (level is null || !PackSignatureLevels.All.Contains(level)) errors["level"] = ["Choose simple or part11."];
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        if (req.EffectiveFrom is not { } from) errors["effectiveFrom"] = ["Give the date the level starts."];
        else if (from < today) errors["effectiveFrom"] = ["The effective date cannot be in the past."];
        var reason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();
        if (reason is { Length: > 1000 }) errors["reason"] = ["Keep the reason to 1000 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var before = await LevelAsync(type.Id, req.EffectiveFrom!.Value, ct);
        var lowering = PackSignatureLevels.Rank(level!) < PackSignatureLevels.Rank(before);
        var now = clock.UtcNow;
        var row = new RecordTypeSignatureLevel
        {
            Id = Ids.New(), RecordTypeId = type.Id, Level = level!, EffectiveFrom = req.EffectiveFrom.Value, Reason = reason, ProposedBy = actor.ActorId, ProposedAt = now,
            ApprovedBy = lowering ? null : actor.ActorId, ApprovedAt = lowering ? null : now,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505", ConstraintName: Run9RecordValues.LevelDateUnique })
        {
            db.Entry(row).State = EntityState.Detached;
            throw new CodedException(409, PackRecordCodes.LevelExists, $"A signature level for {type.Name} from {row.EffectiveFrom:yyyy-MM-dd} already exists.");
        }

        await audit.WriteAsync(new AuditEntry(lowering ? PackRecordEvents.LevelProposed : PackRecordEvents.LevelSet, PackRecordEntityTypes.Level, row.Id,
            new { record_type = type.Code, level = before },
            new { record_type = type.Code, level = row.Level, effective_from = row.EffectiveFrom, approved = !lowering }, reason), ct);
        return (await ViewsAsync(type, [row], ct))[0];
    }

    public async Task<SignatureLevelView> ApproveAsync(string typeCode, Guid id, CancellationToken ct = default)
    {
        var type = await TypeAsync(typeCode, ct);
        var row = await db.Set<RecordTypeSignatureLevel>().SingleOrDefaultAsync(r => r.Id == id && r.RecordTypeId == type.Id, ct) ?? throw new NotFoundException(Entity);
        await RegulatedActorLevelAsync(type, ActionLevelApprove, row.Id, ct); // Run 15 R4 (REC-50, RC8)
        if (actor.ActorKind != ActorKind.User) throw new CodedException(403, PackRecordCodes.ActorNotAllowed, "Only a person can approve a signature level.");
        if (row.ApprovedAt is not null) throw new ConflictException("This signature level is already approved.");
        approvals.EnsureSeparateApprover(row.ProposedBy, actor.ActorId, PackRecordCodes.ProposerText);
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        if (row.EffectiveFrom < today) throw new CodedException(422, PackRecordCodes.EffectiveDatePassed, PackRecordCodes.EffectiveDatePassedText);
        row.ApprovedBy = actor.ActorId;
        row.ApprovedAt = clock.UtcNow;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("This signature level was changed by someone else. Reload and try again.");
        }

        await audit.WriteAsync(new AuditEntry(PackRecordEvents.LevelApproved, PackRecordEntityTypes.Level, row.Id, new { approved = false },
            new { record_type = type.Code, level = row.Level, effective_from = row.EffectiveFrom, approved = true }), ct);
        return (await ViewsAsync(type, [row], ct))[0];
    }

    public const string ActionLevelChange = "level_change";
    public const string ActionLevelApprove = "level_approve";

    /// <summary>
    /// Run 15 R4 (REC-50, RC8; spec Pack D R4 4.4 item 3): a level change or approval by anyone but a person acting directly (an API key, a rule,
    /// an import, a sync replay, an AI hook, a job) is refused 403 pack_record_actor_not_allowed (the existing client code) after exactly one
    /// records.regulatedaction.refused row (subject record_type_level, the action, the record type, the actor kind and source) in its own unit
    /// (the RegulatedActorGuard rule; required: never a clean refusal without its row).
    /// </summary>
    private async Task RegulatedActorLevelAsync(RecordType type, string action, Guid? levelId, CancellationToken ct)
    {
        if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        await refusals.WriteRequiredAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, "record_type", type.Id, null,
            new
            {
                actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action, subject_kind = RegulatedSubjects.RecordTypeLevel, record_type = type.Code,
                level_id = levelId, reason = "human_only", code = PackRecordCodes.ActorNotAllowed,
            }, null), ct);
        throw new CodedException(403, PackRecordCodes.ActorNotAllowed, "Only a person can change or approve a signature level.");
    }

    /// <summary>
    /// The type of the level routes: on for the organization (else the unknown-type 404). Run 9 Gate 4 V1: a type hidden from the caller, and any
    /// type for an external account (which reads none of the organization's signing configuration), answer the same unknown-type 404.
    /// </summary>
    private async Task<RecordType> TypeAsync(string? typeCode, CancellationToken ct, bool read = false)
    {
        var type = read ? await catalog.AnyPackTypeOnForOrganizationAsync(typeCode, ct) : await catalog.OnForOrganizationAsync(typeCode, ct);
        if (await access.ExternalAsync(ct) || (await visibility.HiddenTypesAsync(ct)).Contains(type.Code)) throw new NotFoundException(PackTypeCatalog.TypeEntity);
        return type;
    }

    private async Task<List<SignatureLevelView>> ViewsAsync(RecordType type, IReadOnlyList<RecordTypeSignatureLevel> rows, CancellationToken ct)
    {
        var ids = rows.SelectMany(r => new[] { r.ProposedBy, r.ApprovedBy ?? Guid.Empty }).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return rows.Select(r => new SignatureLevelView(r.Id, type.Code, r.Level, r.EffectiveFrom, r.Reason, r.ProposedBy, names.GetValueOrDefault(r.ProposedBy), r.ProposedAt,
            r.ApprovedBy, r.ApprovedBy is { } a ? names.GetValueOrDefault(a) : null, r.ApprovedAt)).ToList();
    }
}
