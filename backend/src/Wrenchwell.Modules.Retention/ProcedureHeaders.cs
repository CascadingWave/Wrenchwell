using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R1d (S5, S6; F503, F515, F604, F605): the header pack record of each procedure revision. A header is an ordinary pack record of the
/// kind's header record type (created through <see cref="PackRecordService"/>, so its records.packrecord.created row, its layout version and its
/// person-only gate are the usual ones), linked to its revision by a pack_record_link of kind document_revision (records.packlink.added). A new
/// revision's header copies the fields and the active entries of the approved one. The approval signature names the revision (subject
/// document_revision, record_version = the revision's row version at signing) and locks the header in the same transaction.
/// </summary>
public sealed class ProcedureHeaders(AppDbContext db, IAuditWriter audit, IClock clock, PackRecordService records, PackRecordAccess access, ISigningCeremony ceremony,
    RegulatedActorGate gate, Part11SignerChecks part11Checks, IPolicyAckGate policyAcks, RecordsSideEffects side) : IProcedureHeaders
{
    /// <summary>Run 15 final review (S2, F1693): the signing mark of the approval (see <see cref="IProcedureHeaders.MarkSigningAsync"/>).</summary>
    public Task<bool> MarkSigningAsync(CancellationToken ct = default) => side.MarkSigningAsync(ct);

    public Task ReleaseSigningAsync(bool owned, CancellationToken ct = default) => side.ReleaseSigningAsync(owned, ct);

    public Task<Guid> CreateAsync(string recordTypeCode, Guid siteId, string title, IReadOnlyDictionary<string, string?> fields, Guid revisionId, int revisionNo,
        CancellationToken ct = default) => CreateHeaderAsync(recordTypeCode, siteId, title, fields, revisionId, revisionNo, copy: false, ct);

    private async Task<Guid> CreateHeaderAsync(string recordTypeCode, Guid siteId, string title, IReadOnlyDictionary<string, string?> fields, Guid revisionId, int revisionNo,
        bool copy, CancellationToken ct)
    {
        // S27 / F522: the header's link is a regulated write too (the procedure route ran the guard first; this is the writer's own check)
        if (await gate.RegulatedActorTypeAsync(recordTypeCode, siteId, ct) == RegulatedActorGate.Outcome.Run9SourceRefused) throw PersonOnly();
        var known = await KnownFieldsAsync(recordTypeCode, ct);
        var values = fields.Where(f => f.Value is not null && known.Contains(f.Key)).ToDictionary(f => f.Key, f => JsonSerializer.SerializeToElement(f.Value));
        // Run 12 R6 cluster G (F881): a copy of the approved header keeps its protected attributes (internal flag, no route sets it)
        var req = new CreatePackRecord(recordTypeCode, siteId, null, null, title, values);
        var view = copy ? await records.CreateCopyAsync(req, ct) : await records.CreateAsync(req, ct);
        await LinkAsync(view.Id, view.RecordTypeCode, siteId, revisionId, revisionNo, ct);
        return view.Id;
    }

    public async Task<Guid> CopyAsync(Guid sourceHeaderId, Guid revisionId, int revisionNo, string title, CancellationToken ct = default)
    {
        if (await gate.RegulatedActorRecordAsync(sourceHeaderId, RegulatedActorGate.ActionEntry, ct) == RegulatedActorGate.Outcome.Run9SourceRefused)
            throw PersonOnly(); // S27 / F522: the copied entries are regulated writes (the writer's own check)
        var (source, type) = await records.VisibleAsync(sourceHeaderId, track: false, ct);
        var id = await CreateHeaderAsync(type.Code, source.SiteId, title, PackRecordFields.Read(source.Fields), revisionId, revisionNo, copy: true, ct);
        var created = await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == id, ct);
        var layout = PackLayout.Of(type, created.LayoutVersion);
        var entries = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == sourceHeaderId).OrderBy(e => e.Seq).ToListAsync(ct);
        var seq = 0;
        foreach (var e in entries)
        {
            var kind = layout?.Entry(e.EntryKind);
            if (kind is null || kind.Statuses.FirstOrDefault(s => s.Code == e.Status).Closing) continue; // a withdrawn entry is not carried over
            var copy = new PackRecordEntry
            {
                Id = Ids.New(), PackRecordId = id, EntryKind = e.EntryKind, Seq = ++seq, Fields = e.Fields, Status = kind.Statuses[0].Code, PostLock = kind.PostLock,
                ActorUserId = access.ActorId, OccurredAt = clock.UtcNow,
            };
            db.Add(copy);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(PackRecordR12Events.EntryAdded, PackRecordR12EntityTypes.Entry, copy.Id, null,
                new
                {
                    pack_record_id = id, record_type = type.Code, entry_kind = copy.EntryKind, seq = copy.Seq, status = copy.Status, fields = PackRecordFields.Read(copy.Fields),
                    occurred_at = copy.OccurredAt, post_lock = copy.PostLock, copied_from_entry_id = e.Id,
                }, null, SiteId: created.SiteId), ct);
        }

        return id;
    }

    public async Task<IReadOnlyList<string>> MissingAtApprovalAsync(Guid headerId, CancellationToken ct = default)
    {
        var (row, type) = await records.VisibleAsync(headerId, track: false, ct);
        var layout = PackLayout.Of(type, row.LayoutVersion);
        if (layout is null) return [];
        var values = PackRecordFields.Read(row.Fields);
        var counts = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id)
            .GroupBy(e => new { e.EntryKind, e.Status }).Select(g => new { g.Key.EntryKind, g.Key.Status, N = g.Count() }).ToListAsync(ct);
        return Missing(layout.Json, values, (kind, open) => counts.Where(c => c.EntryKind == kind && open.Contains(c.Status)).Sum(c => c.N));
    }

    /// <summary>
    /// F503 / S5e: the required_at certify fields left blank, then the entry kinds with fewer active entries than min_count_at_certify, in
    /// layout order; a field or entry kind whose not_required_when names values the header holds is skipped (the attached form, SAF-16-AC3).
    /// </summary>
    public static IReadOnlyList<string> Missing(JsonObject layout, IReadOnlyDictionary<string, string?> values, Func<string, IReadOnlyCollection<string>, int> activeCount)
    {
        var missing = new List<string>();
        bool Skipped(JsonObject item) =>
            item["not_required_when"] is JsonObject when && when.Count > 0
            && when.All(p => string.Equals(values.GetValueOrDefault(p.Key)?.Trim(), (string?)p.Value, StringComparison.Ordinal));
        foreach (var f in (layout["fields"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if ((string?)f["required_at"] != PackCertifyRules.RequiredAtCertify || Skipped(f)) continue;
            var code = (string?)f["code"];
            if (code is not null && string.IsNullOrWhiteSpace(values.GetValueOrDefault(code))) missing.Add(code);
        }

        foreach (var k in (layout["entry_kinds"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (k["min_count_at_certify"] is not JsonValue mv || !mv.TryGetValue<int>(out var min) || min < 1 || Skipped(k)) continue;
            var code = (string?)k["code"];
            if (code is null) continue;
            var open = (k["statuses"] as JsonArray ?? []).OfType<JsonObject>().Where(s => !((bool?)s["closing"] ?? false)).Select(s => (string)s["code"]!).ToList();
            if (activeCount(code, open) < min) missing.Add(code);
        }

        return missing;
    }

    public async Task<Guid> SignRevisionAsync(ProcedureRevisionSigning request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        HumanSigner.Ensure(access.Kind); // the one human-only guard of every signature writer (the document route ran the regulated-actor guard first)
        var (row, type) = await records.VisibleAsync(request.HeaderId, track: false, ct);
        // Run 15 final review (S2, F1620, F1693): a refusal of this signing writes its required records.signature.refused row (own unit), after
        // the signing's writes are rolled back to the mark (the approval's mark, set before its audit rows, is kept when present)
        var marked = await side.MarkSigningAsync(ct);
        try
        {
            if (row.LockedAt is not null) throw PackRecordService.Locked();
            var level = await records.LevelNowAsync(type.Id, row.SiteId, ct);
            var password = string.IsNullOrWhiteSpace(request.Password) ? null : request.Password.Trim();
            var code = string.IsNullOrWhiteSpace(request.SecondFactorCode) ? null : request.SecondFactorCode.Trim();
            if (level == PackSignatureLevels.Part11 && (password is null || code is null))
                throw new CodedException(403, PackRecordCodes.CredentialsRequired, PackRecordCodes.CredentialsRequiredText);
            // R1+R2 review fix (item 1; REC-30, REC-25-AC4): the Part 11 device check and identity attestation backstop at the revision's site, before the ceremony
            await part11Checks.EnsureAsync(level, request.SiteId, ct);
            // Run 15 final review (S2; REC-48, PD19): the written policy's revision in force must be acknowledged before a Part 11 style signature (before the ceremony)
            if (await policyAcks.RefusalAsync(access.ActorId, request.SiteId, level, ct) is { } policyRefusal) throw policyRefusal;
            var checkedBy = await ceremony.VerifyAsync(new SigningCeremonyRequest(level, Assets.Contracts.AssetR5EntityTypes.DocumentRevision, request.RevisionId, request.SiteId,
                password, null, code), ct);
            var revisionVersion = await db.Database.SqlQuery<int>($"SELECT row_version AS \"Value\" FROM app.document_revision WHERE id = {request.RevisionId}").SingleAsync(ct);
            var entries = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id).OrderBy(e => e.Seq)
                .Select(e => new { e.Id, e.EntryKind, e.Seq, e.Status, e.Fields }).ToListAsync(ct);
            var content = JsonSerializer.SerializeToElement(new SortedDictionary<string, object?>(StringComparer.Ordinal)
            {
                ["document_id"] = request.DocumentId, ["entries"] = entries.Select(e => new SortedDictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["entry_kind"] = e.EntryKind, ["fields"] = new SortedDictionary<string, string?>(PackRecordFields.Read(e.Fields), StringComparer.Ordinal), ["id"] = e.Id, ["seq"] = e.Seq,
                    ["status"] = e.Status,
                }).ToList(),
                ["header"] = PackRecordService.SignedContent(row, type), ["revision_id"] = request.RevisionId, ["revision_no"] = request.RevisionNo, ["revision_row_version"] = revisionVersion,
            });
            var signature = new RecordSignature
            {
                // Run 15 R1 (REC-02, REC-05): the content version of the header's pack and the meaning label read in this request
                MeaningLabel = await SignatureSnapshots.MeaningLabelAsync(db, request.Meaning, ct), ContentVersionId = await SignatureSnapshots.PackVersionAsync(db, type.PackCode, request.SiteId, clock.UtcNow, ct),
                Id = Ids.New(), PackRecordId = null, DocumentRevisionId = request.RevisionId, SubjectKind = Run12SafetyValues.SubjectDocumentRevision, RecordVersion = revisionVersion,
                SignerUserId = checkedBy.SignerUserId, SignerNamePrinted = checkedBy.SignerName, Meaning = request.Meaning, SignedAt = await DbClock.NowAsync(db, ct),
                Level = checkedBy.Level, AuthMethod = checkedBy.AuthMethod, RecordHash = SignaturePolicy.RecordHash(content), HashAlg = Run9RecordValues.HashAlg,
                SignedContent = content.GetRawText(), ActorKind = Run9RecordValues.HumanActor, SessionId = checkedBy.SessionId,
            };
            db.Add(signature);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
            {
                db.Entry(signature).State = EntityState.Detached;
                throw new CodedException(409, AssetR5Codes.AlreadyApproved, $"Revision {request.RevisionNo} is already approved.");
            }

            await audit.WriteAsync(new AuditEntry(ProcedureEvents.RevisionSigned, AssetR5EntityTypes.DocumentRevision, request.RevisionId, null,
                new
                {
                    document_id = request.DocumentId, revision_no = request.RevisionNo, signature_id = signature.Id, header_record_id = row.Id, record_version = revisionVersion,
                    signer_user_id = signature.SignerUserId, signer_name = signature.SignerNamePrinted, meaning = signature.Meaning, level = signature.Level,
                    auth_method = signature.AuthMethod, device_class = checkedBy.DeviceClass, hash_alg = signature.HashAlg, record_hash = Convert.ToHexStringLower(signature.RecordHash),
                }, null, SiteId: request.SiteId), ct);
            // F604: the header is locked by the approval signature when its layout locks on signing (the shipped procedure layout does; a layout
            // without the closing status locked keeps its header open, the revision itself is frozen by tg_document_revision_frozen)
            if (PackLayout.Of(type, row.LayoutVersion) is { LockOnSigning: true }) await records.LockAsync(row, type, signature.Id, ct);
            await side.ReleaseSigningAsync(marked, ct);
            return signature.Id;
        }
        catch (CodedException ex) when (SigningRefusalAudit.IsAuditedRefusal(ex.Code)) /* OR22: one list for both signing sites */ /* Run 16 R4 (FX16-20): a lost race or a locked record is no refusal (409 kept, no row) */ // as PackRecordService.SignAsync
        {
            // a wrong factor or the throttle is audited by the ceremony itself
            await side.AuditRefusalAfterRollbackAsync(new AuditEntry(RecordSigningEvents.Refused, PackRecordEntityTypes.Record, row.Id, null,
                new
                {
                    pack_record_id = row.Id, record_type = type.Code, slot_no = (int?)null, code = ex.Code, route = "procedure_revision_approval",
                    document_id = request.DocumentId, document_revision_id = request.RevisionId, revision_no = request.RevisionNo,
                }, null, SiteId: request.SiteId), ct);
            throw;
        }
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private static CodedException PersonOnly() => new(403, RegulatedActorGuard.Code, RegulatedActorGuard.Message);

    private async Task LinkAsync(Guid headerId, string typeCode, Guid siteId, Guid revisionId, int revisionNo, CancellationToken ct)
    {
        var link = new PackRecordLink
        {
            Id = Ids.New(), PackRecordId = headerId, LinkKind = Run12SafetyValues.LinkDocumentRevision, TargetId = revisionId, TargetRevisionNo = revisionNo, Role = "header",
        };
        db.Add(link);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.LinkAdded, PackRecordR12EntityTypes.Link, link.Id, null,
            new { pack_record_id = headerId, record_type = typeCode, link_kind = link.LinkKind, target_id = revisionId, target_revision_no = revisionNo, role = link.Role },
            null, SiteId: siteId), ct);
    }

    /// <summary>The field codes of the layout in force of a header type (a value the layout does not name is not written, the fixture kinds have fewer fields).</summary>
    private async Task<HashSet<string>> KnownFieldsAsync(string recordTypeCode, CancellationToken ct)
    {
        var type = await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(t => t.Code == recordTypeCode, ct) ?? throw new NotFoundException(PackTypeCatalog.TypeEntity);
        return PackRecordFields.Shape(type, type.CurrentLayoutVersion).Fields.Select(f => f.Code).ToHashSet(StringComparer.Ordinal);
    }
}
