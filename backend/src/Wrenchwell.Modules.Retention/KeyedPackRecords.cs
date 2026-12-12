using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 14 R4 (REF-38; spec 2.4 M236, 3.1, 4.1; R3 H3, C4): the real <see cref="IExceedanceRecordLocator"/>: the pack record of the organization
/// whose write-once source_ref is exceedance:&lt;appliance&gt;:&lt;root run&gt; (RLS scopes it; the organization id is checked as well). Read only.
/// </summary>
public sealed class ExceedanceRecordLocator(AppDbContext db) : IExceedanceRecordLocator
{
    public async Task<Guid?> FindAsync(Guid orgId, Guid applianceAssetId, Guid rootRunId, CancellationToken ct = default)
    {
        var key = ExceedanceSourceRefs.Of(applianceAssetId, rootRunId);
        return await db.Set<PackRecord>().AsNoTracking().Where(r => r.OrgId == orgId && r.SourceRef == key).OrderBy(r => r.CreatedAt).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
    }
}

/// <summary>
/// Run 14 R4 (REF-38, REF-41, REF-43, REF-44; spec 3.1, 4.1, 4.4): <see cref="IKeyedPackRecords"/> over the pack record create (the internal
/// create: the caller decided the person and the module verb; the pack must be on at the site and the actor a person), the link insert and the
/// entry writes, each in the caller's unit of work with its audit row. Get-or-create holds pg_advisory_xact_lock of (organization, key), so a
/// replay, a double submit or two confirms of one key give one record; a 23505 on ux_pack_record_source_ref (a writer outside the lock) is
/// rolled back to a savepoint and answers the winner.
/// </summary>
public sealed class KeyedPackRecords(AppDbContext db, IAuditWriter audit, PackRecordService records, PackRecordAccess access, PackRecordLinkService links) : IKeyedPackRecords
{
    public async Task<KeyedPackRecord> GetOrCreateAsync(KeyedPackRecordRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var lockKey = $"{orgId:N}:{request.SourceRef}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        if (await FindAsync(request.RecordTypeCode, request.SourceRef, ct) is { } found) return new KeyedPackRecord(found, false);
        var fields = request.Fields.ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value), StringComparer.Ordinal);
        var tx = db.Database.CurrentTransaction;
        var point = "keyed_" + Guid.NewGuid().ToString("N");
        if (tx is not null) await tx.CreateSavepointAsync(point, ct);
        try
        {
            var made = await records.CreateInternalAsync(new CreatePackRecord(request.RecordTypeCode, request.SiteId, request.AssetId, request.LocationNodeId, request.Title, fields), ct,
                r => r.SourceRef = request.SourceRef);
            return new KeyedPackRecord(made.Row.Id, true);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505", ConstraintName: Run14RefrigerantR4Values.SourceRefUnique } && tx is not null)
        {
            await tx.RollbackToSavepointAsync(point, ct);
            db.ChangeTracker.Clear();
            return new KeyedPackRecord(await FindAsync(request.RecordTypeCode, request.SourceRef, ct) ?? throw new ConflictException("The record was created at the same moment. Reload."), false);
        }
    }

    public async Task<Guid?> FindAsync(string recordTypeCode, string sourceRef, CancellationToken ct = default) =>
        await (from r in db.Set<PackRecord>().AsNoTracking()
               join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
               where t.Code == recordTypeCode && r.SourceRef == sourceRef
               orderby r.CreatedAt
               select (Guid?)r.Id).FirstOrDefaultAsync(ct);

    public async Task<Guid> LinkAsync(Guid recordId, string linkKind, Guid targetId, string? role, CancellationToken ct = default)
    {
        await records.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionLink, ct); // S27 / Run 14 R4 (F1413): a person only, refusal audited, before anything else
        var (row, type) = await RowAsync(recordId, ct);
        // Run 14 R4 review fix R4-1: the link route's target check in its keyed form: the target exists in the organization and is at the
        // record's own site (the module decided the person and its verb there); otherwise it answers like an unknown target and nothing is linked
        if (!await links.TargetAllowedAsync(linkKind, targetId, row.SiteId, ct)) throw new NotFoundException(PackRecordLinkService.TargetEntity);
        if (await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == row.Id && l.LinkKind == linkKind && l.TargetId == targetId && l.EndedAt == null)
                .Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct) is { } open) return open;
        return (await PackRecordLinkService.InsertAsync(db, audit, row, type.Code, linkKind, targetId, null, role, ct)).Id;
    }

    public async Task<Guid> AddEntryAsync(Guid recordId, string entryKind, string? status, IReadOnlyDictionary<string, string?> fields, DateTimeOffset occurredAt, Guid? refEntryId,
        CancellationToken ct = default)
    {
        access.EnsurePerson(); // entries are a person's (M113 human actor); the module writes them in the person's request
        await records.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionEntry, ct); // S27 / Run 14 R4 (F1413): a person only, refusal audited, before anything else
        var (row, type) = await RowAsync(recordId, ct);
        var kind = PackLayout.Of(type, row.LayoutVersion)?.Entry(entryKind) ?? throw new CodedException(422, PackRecordCodes.FieldsInvalid, $"The layout has no entry kind {entryKind}.");
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {row.Id} FOR UPDATE", ct);
        var seq = (await db.Set<PackRecordEntry>().Where(e => e.PackRecordId == row.Id).MaxAsync(e => (int?)e.Seq, ct) ?? 0) + 1;
        var entry = new PackRecordEntry
        {
            Id = Ids.New(), PackRecordId = row.Id, EntryKind = kind.Code, Seq = seq, Fields = PackRecordFields.Write(fields), Status = status ?? kind.Statuses[0].Code,
            RefEntryId = refEntryId, PostLock = kind.PostLock, ActorUserId = access.ActorId, OccurredAt = occurredAt,
        };
        db.Add(entry);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.EntryAdded, PackRecordR12EntityTypes.Entry, entry.Id, null,
            new { pack_record_id = row.Id, record_type = type.Code, entry_kind = kind.Code, seq, status = entry.Status, fields, occurred_at = occurredAt, post_lock = kind.PostLock },
            null, SiteId: row.SiteId), ct);
        return entry.Id;
    }

    public async Task SetEntryStatusAsync(Guid recordId, Guid entryId, string status, string reason, CancellationToken ct = default)
    {
        await records.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionEntryStatus, ct); // S27 / Run 14 R4 (F1413): a person only, refusal audited, before anything else
        access.EnsurePerson();
        var (row, type) = await RowAsync(recordId, ct);
        var tracked = await db.Set<PackRecordEntry>().SingleOrDefaultAsync(e => e.Id == entryId && e.PackRecordId == row.Id, ct) ?? throw new NotFoundException(PackRecordEntryService.Entity);
        if (tracked.Status == status) return;
        var old = tracked.Status;
        tracked.Status = status;
        tracked.StatusChangedBy = access.ActorId;
        tracked.StatusReason = reason;
        tracked.StatusChangedAt = await DbClock.NowAsync(db, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.EntryStatusChanged, PackRecordR12EntityTypes.Entry, tracked.Id, new { status = old },
            new { pack_record_id = row.Id, entry_id = tracked.Id, record_type = type.Code, entry_kind = tracked.EntryKind, seq = tracked.Seq, status, changed_by = access.ActorId }, reason,
            SiteId: row.SiteId), ct);
    }

    public async Task SetFieldAsync(Guid recordId, string field, string? value, string reason, CancellationToken ct = default)
    {
        await records.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionEdit, ct); // S27 / Run 14 R4 (F1413): a person only, refusal audited, before anything else
        access.EnsurePerson();
        var row = await db.Set<PackRecord>().SingleOrDefaultAsync(r => r.Id == recordId, ct) ?? throw new NotFoundException(PackRecordService.Entity);
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        var fields = PackRecordFields.Read(row.Fields);
        var old = fields.GetValueOrDefault(field);
        if (old == value) return;
        fields[field] = value;
        row.Fields = PackRecordFields.Write(fields);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.Updated, PackRecordEntityTypes.Record, row.Id, new Dictionary<string, object?> { [field] = old },
            new Dictionary<string, object?> { ["record_type"] = type.Code, ["fields"] = new Dictionary<string, object?> { [field] = value } }, reason, SiteId: row.SiteId), ct);
    }

    /// <summary>Run 15 R7 (FDA-40): the module's closing status (module_statuses), closed and sealed in the caller's unit of work.</summary>
    public Task SealInModuleStatusAsync(Guid recordId, string status, string reason, CancellationToken ct = default) =>
        records.SealInModuleStatusAsync(recordId, status, reason, ct);

    /// <summary>Run 15 R7 (FDA-40; Ruling R7-2): a dated note addendum on a closed record, in the caller's unit of work.</summary>
    public Task<Guid> AddNoteAddendumAsync(Guid recordId, string reason, CancellationToken ct = default) => records.AddModuleNoteAddendumAsync(recordId, reason, ct);

    public async Task SetStatusAsync(Guid recordId, string status, string reason, CancellationToken ct = default)
    {
        await records.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionStatus, ct); // S27: a person only, refusal audited, before anything else
        access.EnsurePerson();
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {recordId} FOR UPDATE", ct);
        var row = await db.Set<PackRecord>().SingleOrDefaultAsync(r => r.Id == recordId, ct) ?? throw new NotFoundException(PackRecordService.Entity);
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        if (row.ClosedAt is not null) throw new CodedException(409, PackRecordCodes.RecordSealed, PackRecordCodes.SealedText);
        var to = PackRecordFields.Shape(type).Status(status) ?? throw new CodedException(422, PackRecordCodes.StatusInvalid, $"The record type has no status {status}.");
        if (to.Closing) throw new CodedException(422, PackRecordCodes.StatusInvalid, "A closing status is not set by the module.");
        if (row.Status == to.Code) return;
        var old = row.Status;
        row.Status = to.Code;
        row.RecordVersion++;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.StatusChanged, PackRecordEntityTypes.Record, row.Id, new { status = old },
            new { status = row.Status, record_version = row.RecordVersion, record_type = type.Code }, reason, SiteId: row.SiteId), ct);
    }

    private async Task<(PackRecord Row, RecordType Type)> RowAsync(Guid recordId, CancellationToken ct)
    {
        var row = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct) ?? throw new NotFoundException(PackRecordService.Entity);
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        return (row, type);
    }
}
