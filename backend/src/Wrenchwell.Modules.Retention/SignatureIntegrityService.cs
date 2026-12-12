using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 15 R1 (REC-10, PD3, PD4): the live side of one record signature for the classifier: the content builder of a stored schema (v1 or v2 for
/// a pack record; the one builder of a certification or a permit), the subject key and the locked-status rule (the record locked at the signed
/// version accepts its locked status for the status only).
/// </summary>
public sealed class RecordSignatureLive
{
    public const string IdKey = "id";
    public const string PermitKey = "permit_id";

    private readonly Func<string, JsonElement?> builder;
    private readonly Guid subject;
    private readonly string key;
    private readonly PackRecord? row;
    private readonly string? lockedStatus;

    private RecordSignatureLive(Func<string, JsonElement?> builder, Guid subject, string key, PackRecord? row, string? lockedStatus)
    {
        this.builder = builder;
        this.subject = subject;
        this.key = key;
        this.row = row;
        this.lockedStatus = lockedStatus;
    }

    /// <summary>A subject with one content builder (v1 only: a certification or a permit).</summary>
    public static RecordSignatureLive Of(JsonElement content, Guid subject, string key) =>
        new(schema => schema == SignatureVerifier.SchemaV1 ? content : null, subject, key, null, null);

    /// <summary>A pack record: v1 always, v2 from the entries that are not post_lock (read now only when a v2 rebuild may be asked).</summary>
    public static async Task<RecordSignatureLive> PackRecordAsync(AppDbContext db, PackRecord row, RecordType type, CancellationToken ct) =>
        ForPackRecord(row, type, await PackRecordService.SignedEntriesAsync(db, row.Id, ct));

    public static RecordSignatureLive ForPackRecord(PackRecord row, RecordType type, IReadOnlyList<PackRecordEntry> entries)
    {
        JsonElement? Build(string schema) => schema switch
        {
            SignatureVerifier.SchemaV1 => PackRecordService.SignedContent(row, type),
            SignatureVerifier.SchemaV2 => PackRecordService.SignedContentV2(row, type, entries),
            _ => null,
        };

        var locked = PackLayout.Of(type, row.LayoutVersion)?.LockedStatus ?? Run12SafetyValues.LockedStatus;
        return new RecordSignatureLive(Build, row.Id, IdKey, row, locked);
    }

    /// <summary>A driver review entry signature (FLT-31): the entry content rebuilt with the live record; the subject key is pack_record_id.</summary>
    public static RecordSignatureLive ForEntry(PackRecord row, RecordType type, PackRecordEntry entry) =>
        new(schema => schema == SignatureVerifier.SchemaV1 ? FleetDriverService.EntrySignedContent(row, type, entry) : null, row.Id, EntryRecordKey, row, null);

    /// <summary>
    /// R1+R2 review fix (item 5): an entry signature whose entry row cannot be read is checked stored-only (the stored text, its hash and the
    /// pack_record_id subject; never rebuilt as the record's own content, which would be a false mismatch), as a permit or certification is.
    /// </summary>
    public static RecordSignatureLive ForEntryOf(PackRecord row, RecordType type, PackRecordEntry? entry)
    {
        ArgumentNullException.ThrowIfNull(row);
        return entry is null ? new RecordSignatureLive(_ => null, row.Id, EntryRecordKey, null, null) : ForEntry(row, type, entry);
    }

    public const string EntryRecordKey = "pack_record_id";

    /// <summary>
    /// Run 15 R4 (REC-50, RC11): a signed pack addendum: the addendum_v1 content rebuilt from the frozen addendum row (and the record version the
    /// signature names); the subject key is addendum_id. The record's own content and slot signatures are never part of it.
    /// </summary>
    public static RecordSignatureLive ForAddendum(PackRecord row, PackRecordAddendum a, int recordVersion)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(a);
        var content = PackAddendumSignatures.Content(a.Id, a.PackRecordId, row.SiteId, a.Seq, a.Kind, a.FieldCode, a.OldValue, a.NewValue, a.Reason, recordVersion);
        return new RecordSignatureLive(schema => schema == SignatureVerifier.SchemaAddendumV1 ? content : null, a.Id, PackAddendumSignatures.SubjectKey, null, null);
    }

    /// <summary>The classifier input of <paramref name="s"/>: the locked status counts only when the record is locked at the signature's version.</summary>
    public SignatureVerifyInput Input(RecordSignature s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var locked = row is { LockedAt: not null } r && r.RecordVersion == s.RecordVersion ? lockedStatus : null;
        return new SignatureVerifyInput(s.SignedContent, s.RecordHash, subject, key, builder, locked, SignaturePolicy.RecordHash);
    }

    /// <summary>The current record version of a pack record subject (null for a certification or a permit).</summary>
    public int? CurrentVersion => row?.RecordVersion;
}

/// <summary>
/// Run 15 R1 (REC-12, PD17; spec Pack D R1 4.9; forks F1624): the bulk verify of both signature stores of one organization (RLS; no visibility
/// filter inside the run). app.record_signature and app.signature (with app.signature_content) are read by keyset on (signed_at, id), 500 rows
/// a page; every row goes through the one classifier: a pack record signature is rebuilt live (an older-version signature whose rebuild differs
/// is superseded_by_later_version: counted, never a mismatch, an ordinary edit is not tampering); a work-order step signature is rebuilt from
/// the live step, another work-order subject is sealed with its closed order (its stored content is the live content), a superseded work-order
/// signature is checked stored-only. One app.signature_verification_run row and one records.signature.verifiedall audit row are written in the
/// caller's unit of work; a second run appends a second row. The answer names a mismatch's ids only when the caller can see its record.
/// </summary>
public sealed class SignatureIntegrityService(AppDbContext db, IAuditWriter audit, IActorContext actor, PackRecordAccess access, IRecordVisibility visibility,
    IWorkSignatureContent workContent) : ISignatureIntegrity
{
    public const int PageSize = 500;
    public const string EntityType = "signature_verification_run";

    private sealed record Hit(SignatureMismatchView Item, string Area, Guid? SiteId, string? RecordType);

    public Task<SignatureVerificationRunView> VerifyAllAsync(string trigger, CancellationToken ct = default) => VerifyAllAsync(trigger, null, ct);

    public async Task<SignatureVerificationRunView> VerifyAllAsync(string trigger, int? maxRows, CancellationToken ct = default)
    {
        if (maxRows is < 0) throw new ArgumentOutOfRangeException(nameof(maxRows), maxRows, "The row cap is zero or more.");
        var budget = maxRows ?? int.MaxValue;
        if (!Run15RecordsR1Values.Triggers.Contains(trigger)) throw new ArgumentOutOfRangeException(nameof(trigger), trigger, "Unknown verify trigger.");
        if (trigger == Run15RecordsR1Values.TriggerManual && actor.ActorKind != ActorKind.User)
            throw new ForbiddenException("A manual signature verification is run by a person.");
        var started = await DbClock.NowAsync(db, ct);
        var byResult = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var byStore = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var byAlg = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var hits = new List<Hit>();
        var mismatchCount = 0;

        void Count(string store, string alg, string result)
        {
            byResult[result] = byResult.GetValueOrDefault(result) + 1;
            byStore[store] = byStore.GetValueOrDefault(store) + 1;
            byAlg[alg] = byAlg.GetValueOrDefault(alg) + 1;
        }

        void Mismatch(Hit h)
        {
            mismatchCount++;
            if (hits.Count < Run15RecordsR1Values.MaxStoredMismatches) hits.Add(h);
        }

        budget -= await RecordStoreAsync(Count, Mismatch, budget, ct);
        await WorkOrderStoreAsync(Count, Mismatch, budget, ct);

        var finished = await DbClock.NowAsync(db, ct);
        var checkedCount = byStore.Values.Sum();
        var verified = byResult.GetValueOrDefault(VerifyResults.Verified);
        var run = new SignatureVerificationRun
        {
            Id = Ids.New(), StartedAt = started, FinishedAt = finished < started ? started : finished, Trigger = trigger, CheckedCount = checkedCount, VerifiedCount = verified,
            Counts = JsonSerializer.Serialize(new { by_result = byResult, by_store = byStore }), HashAlgCounts = JsonSerializer.Serialize(byAlg), MismatchCount = mismatchCount,
            FirstMismatch = hits.Count > 0 ? JsonSerializer.Serialize(Stored(hits[0].Item)) : null, Mismatches = JsonSerializer.Serialize(hits.Select(h => Stored(h.Item))),
            RunBy = trigger == Run15RecordsR1Values.TriggerManual ? actor.ActorId : null, ActorKind = ActorKinds.ToDb(actor.ActorKind),
        };
        db.Add(run);
        await db.SaveChangesAsync(ct);
        var first = hits.Count > 0 ? hits[0].Item : null;
        await audit.WriteAsync(new AuditEntry(RecordSigningEvents.VerifiedAll, EntityType, run.Id, null,
            new
            {
                trigger, checked_count = checkedCount, verified_count = verified, mismatch_count = mismatchCount, counts = byResult, counts_by_store = byStore, hash_alg_counts = byAlg,
                first_mismatch = first is null ? null : new { store = first.Store, kind = first.Kind, signature_id = first.SignatureId, record_id = first.RecordId, result = first.Result },
            }, null), ct);

        // the caller's answer: ids only of what the caller can see; the rest counted "at sites you cannot see"
        var shown = new List<SignatureMismatchView>();
        foreach (var h in hits)
        {
            shown.Add(await VisibleAsync(h, ct) ? h.Item : h.Item with { SignatureId = null, RecordId = null, SignerUserId = null, SignedAt = null });
        }

        var hidden = shown.Count(m => m.SignatureId is null) + (mismatchCount - hits.Count);
        var listed = shown.Where(m => m.SignatureId is not null).ToList();
        return new SignatureVerificationRunView(run.Id, trigger, run.StartedAt, run.FinishedAt, checkedCount, verified, mismatchCount, byResult, byStore, byAlg,
            listed.FirstOrDefault() ?? (mismatchCount > 0 ? shown.FirstOrDefault() : null), listed, hidden,
            hidden > 0 ? $"{hidden} mismatch{(hidden == 1 ? string.Empty : "es")} {SignatureIntegrityValues.HiddenNote}." : null);
    }

    private static object Stored(SignatureMismatchView m) => new
    {
        store = m.Store, kind = m.Kind, signature_id = m.SignatureId, record_id = m.RecordId, signer_user_id = m.SignerUserId, signed_at = m.SignedAt, result = m.Result,
    };

    private async Task<bool> VisibleAsync(Hit h, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return true;
        if (await access.ExternalAsync(ct) || h.SiteId is not { } site) return false;
        if (h.RecordType is { } code && (await visibility.HiddenTypesAsync(ct)).Contains(code)) return false;
        return h.Area == Areas.PackRecords ? await access.HasAsync(Actions.View, site, ct) : await access.HasInAreaAsync(h.Area, Actions.View, site, ct);
    }

    // ------------------------------------------------------------------------------------------------ app.record_signature

    /// <summary>Verifies up to <paramref name="budget"/> rows of app.record_signature; answers the number read.</summary>
    private async Task<int> RecordStoreAsync(Action<string, string, string> count, Action<Hit> mismatch, int budget, CancellationToken ct)
    {
        DateTimeOffset? lastAt = null;
        var lastId = Guid.Empty;
        var read = 0;
        while (true)
        {
            if (read >= budget) return read;
            var pageIds = await PageIdsAsync("record_signature", lastAt, lastId, Math.Min(PageSize, budget - read), ct);
            if (pageIds.Count == 0) return read;
            read += pageIds.Count;
            var page = (await db.Set<RecordSignature>().AsNoTracking().Where(s => pageIds.Contains(s.Id)).ToListAsync(ct)).OrderBy(s => s.SignedAt).ThenBy(s => s.Id).ToList();
            var recordIds = page.Where(s => s.PackRecordId != null).Select(s => s.PackRecordId!.Value).Distinct().ToList();
            var rows = await db.Set<PackRecord>().AsNoTracking().Where(r => recordIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);
            var typeIds = rows.Values.Select(r => r.RecordTypeId).Distinct().ToList();
            var types = await db.Set<RecordType>().AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
            var entries = (await db.Set<PackRecordEntry>().AsNoTracking().Where(e => recordIds.Contains(e.PackRecordId) && !e.PostLock).ToListAsync(ct))
                .GroupBy(e => e.PackRecordId).ToDictionary(g => g.Key, g => (IReadOnlyList<PackRecordEntry>)[.. g.OrderBy(e => e.Seq)]);
            var certIds = page.Where(s => s.CertificationId != null).Select(s => s.CertificationId!.Value).Distinct().ToList();
            var certs = await db.Set<Certification>().AsNoTracking().Where(c => certIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
            var permitIds = page.Where(s => s.WorkOrderPermitId != null).Select(s => s.WorkOrderPermitId!.Value).Distinct().ToList();
            var permits = await db.Set<WorkOrderPermit>().AsNoTracking().Where(p => permitIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
            var permitOrders = permits.Values.Where(p => p.WorkOrderId != null).Select(p => p.WorkOrderId!.Value).Distinct().ToList();
            var entryIds = page.Where(s => s.EntryId != null).Select(s => s.EntryId!.Value).Distinct().ToList();
            var signedEntries = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => entryIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
            // Run 15 R4 (REC-50, RC11): the frozen addenda a signature names (subject pack_record_addendum) and their records and types
            var addendumIds = page.Where(s => s.PackRecordAddendumId != null).Select(s => s.PackRecordAddendumId!.Value).Distinct().ToList();
            var addenda = await db.Set<PackRecordAddendum>().AsNoTracking().Where(a => addendumIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
            var addendumRecordIds = addenda.Values.Select(a => a.PackRecordId).Where(id => !rows.ContainsKey(id)).Distinct().ToList();
            foreach (var extra in await db.Set<PackRecord>().AsNoTracking().Where(r => addendumRecordIds.Contains(r.Id)).ToListAsync(ct)) rows[extra.Id] = extra;
            var extraTypeIds = rows.Values.Select(r => r.RecordTypeId).Where(id => !types.ContainsKey(id)).Distinct().ToList();
            foreach (var t in await db.Set<RecordType>().AsNoTracking().Where(t => extraTypeIds.Contains(t.Id)).ToListAsync(ct)) types[t.Id] = t;
            var orderSites = await db.Set<WorkOrder>().AsNoTracking().Where(w => permitOrders.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.SiteId, ct);

            foreach (var s in page)
            {
                RecordSignatureLive? live = null;
                Guid? recordId = null, siteId = null;
                string kind = s.SubjectKind, area = Areas.PackRecords;
                string? typeCode = null;
                if (s.PackRecordAddendumId is { } aid && addenda.TryGetValue(aid, out var addendum) && rows.TryGetValue(addendum.PackRecordId, out var arow)
                    && types.TryGetValue(arow.RecordTypeId, out var atype))
                {
                    live = RecordSignatureLive.ForAddendum(arow, addendum, s.RecordVersion);
                    (recordId, siteId, typeCode) = (addendum.PackRecordId, arow.SiteId, atype.Code);
                }
                else if (s.PackRecordId is { } rid && rows.TryGetValue(rid, out var row) && types.TryGetValue(row.RecordTypeId, out var type))
                {
                    live = s.EntryId is { } eid
                        ? RecordSignatureLive.ForEntryOf(row, type, signedEntries.GetValueOrDefault(eid)) // R1+R2 review fix (item 5)
                        : RecordSignatureLive.ForPackRecord(row, type, entries.GetValueOrDefault(rid) ?? []);
                    (recordId, siteId, typeCode) = (rid, row.SiteId, type.Code);
                }
                else if (s.CertificationId is { } cid && certs.TryGetValue(cid, out var cert))
                {
                    live = RecordSignatureLive.Of(CertificationService.Content(cert), cert.Id, RecordSignatureLive.IdKey);
                    (recordId, siteId) = (cid, cert.SiteId);
                }
                else if (s.WorkOrderPermitId is { } pid && permits.TryGetValue(pid, out var p))
                {
                    string? signerRole = null;
                    if (s.SignedContent is not null)
                    {
                        using var signedDoc = JsonDocument.Parse(s.SignedContent);
                        if (signedDoc.RootElement.ValueKind == JsonValueKind.Object && signedDoc.RootElement.TryGetProperty("signer_role", out var r) && r.ValueKind == JsonValueKind.String)
                            signerRole = r.GetString();
                    }

                    live = RecordSignatureLive.Of(PermitSignedContent.Build(p.FieldValues, s.Meaning, p.Id, p.PermitNumber, p.PermitTemplateId, p.PermitTemplateVersionId, signerRole,
                        s.SlotNo ?? 0, p.SubjectId, p.SubjectKind, p.WorkOrderId), p.Id, RecordSignatureLive.PermitKey);
                    (recordId, siteId, area) = (pid, p.WorkOrderId is { } wid && orderSites.TryGetValue(wid, out var ws) ? ws : p.SiteId, Areas.WorkOrders);
                }

                string result;
                if (live is null)
                {
                    // a subject row that cannot be read: the stored text is still checked (never verified against nothing)
                    result = SignatureVerifier.Classify(new SignatureVerifyInput(s.SignedContent, s.RecordHash, Guid.Empty, null, null, null, SignaturePolicy.RecordHash));
                }
                else
                {
                    result = SignatureVerifier.Classify(live.Input(s));
                    if (result == VerifyResults.ChangedAfterSigning && live.CurrentVersion is { } current && s.RecordVersion < current)
                        result = VerifyResults.SupersededByLaterVersion;
                }

                count(SignatureIntegrityValues.StoreRecord, s.HashAlg, result);
                if (SignatureIntegrityValues.MismatchResults.Contains(result))
                {
                    mismatch(new Hit(new SignatureMismatchView(SignatureIntegrityValues.StoreRecord, kind, s.Id, recordId ?? s.PackRecordId ?? s.CertificationId ?? s.WorkOrderPermitId,
                        s.SignerUserId, s.SignedAt, result), area, siteId, typeCode));
                }
            }

            lastAt = page[^1].SignedAt;
            lastId = page[^1].Id;
        }
    }

    // ------------------------------------------------------------------------------------------------ app.signature (work orders)

    private async Task WorkOrderStoreAsync(Action<string, string, string> count, Action<Hit> mismatch, int budget, CancellationToken ct)
    {
        DateTimeOffset? lastAt = null;
        var lastId = Guid.Empty;
        var read = 0;
        while (true)
        {
            if (read >= budget) return;
            var pageIds = await PageIdsAsync("signature", lastAt, lastId, Math.Min(PageSize, budget - read), ct);
            if (pageIds.Count == 0) return;
            read += pageIds.Count;
            var page = (await db.Set<Signature>().AsNoTracking().Where(s => pageIds.Contains(s.Id)).ToListAsync(ct)).OrderBy(s => s.SignedAt).ThenBy(s => s.Id).ToList();
            var ids = page.Select(s => s.Id).ToList();
            var stored = await db.Set<SignatureContent>().AsNoTracking().Where(c => ids.Contains(c.SignatureId)).ToDictionaryAsync(c => c.SignatureId, c => c.SignedContent, ct);
            var stepIds = page.Where(s => s.SubjectType == SignatureValues.SubjectWorkOrderStep && s.State == SignatureValues.Signed).Select(s => s.SubjectId).Distinct().ToList();
            var steps = await workContent.StepContentsAsync(stepIds, ct);
            var orderIds = page.Select(s => s.WorkOrderId).Distinct().ToList();
            var sites = await db.Set<WorkOrder>().AsNoTracking().Where(w => orderIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.SiteId, ct);
            foreach (var s in page)
            {
                var text = stored.GetValueOrDefault(s.Id);
                Func<string, JsonElement?>? live = null;
                string? key = null;
                if (s.State == SignatureValues.Signed)
                {
                    if (s.SubjectType == SignatureValues.SubjectWorkOrderStep)
                    {
                        key = RecordSignatureLive.IdKey;
                        live = schema => schema == SignatureVerifier.SchemaV1 && steps.TryGetValue(s.SubjectId, out var step) ? step : null;
                    }
                    else if (text is not null)
                    {
                        // a closeout, verification, approval or addendum signature is sealed with its closed order: the stored content is the live content
                        var sealedContent = JsonDocument.Parse(text).RootElement.Clone();
                        live = _ => sealedContent;
                    }
                }

                var result = SignatureVerifier.Classify(new SignatureVerifyInput(text, s.RecordHash, s.SubjectId, key, live, null, SignaturePolicy.RecordHash));
                if (s.State == SignatureValues.Signed && s.SubjectType == SignatureValues.SubjectWorkOrderStep && result == VerifyResults.SupersededStoredOnly)
                    result = VerifyResults.ChangedAfterSigning; // the step row is gone: it cannot be the content signed
                count(SignatureIntegrityValues.StoreWorkOrder, s.HashAlg, result);
                if (SignatureIntegrityValues.MismatchResults.Contains(result))
                {
                    mismatch(new Hit(new SignatureMismatchView(SignatureIntegrityValues.StoreWorkOrder, s.SubjectType, s.Id, s.WorkOrderId, s.SignerUserId, s.SignedAt, result),
                        Areas.WorkOrders, sites.TryGetValue(s.WorkOrderId, out var site) ? site : null, null));
                }
            }

            lastAt = page[^1].SignedAt;
            lastId = page[^1].Id;
        }
    }

    /// <summary>The next keyset page of ids of a signature table by (signed_at, id) (the organization's rows by RLS; the table name is a constant of this class).</summary>
    private async Task<List<Guid>> PageIdsAsync(string table, DateTimeOffset? lastAt, Guid lastId, int limit, CancellationToken ct) => table switch
    {
        "record_signature" => lastAt is { } a
            ? await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM app.record_signature WHERE (signed_at, id) > ({a}, {lastId}) ORDER BY signed_at, id LIMIT {limit}").ToListAsync(ct)
            : await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM app.record_signature ORDER BY signed_at, id LIMIT {limit}").ToListAsync(ct),
        "signature" => lastAt is { } b
            ? await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM app.signature WHERE (signed_at, id) > ({b}, {lastId}) ORDER BY signed_at, id LIMIT {limit}").ToListAsync(ct)
            : await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM app.signature ORDER BY signed_at, id LIMIT {limit}").ToListAsync(ct),
        _ => throw new ArgumentOutOfRangeException(nameof(table)),
    };
}
