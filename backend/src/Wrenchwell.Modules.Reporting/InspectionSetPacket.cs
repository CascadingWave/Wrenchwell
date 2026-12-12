using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>Run 15 R3 (REC-36, spec 4.5): the filter of an inspection_set request (the object the REC-40 signature search builds).</summary>
public sealed record InspectionSetFilter(string[]? RecordTypeCodes, DateOnly? From, DateOnly? To, Guid? SignerUserId, string? Meaning, string? Status, Guid? SiteId);

/// <summary>
/// Run 15 R3 (REC-36, REC-37; spec Pack D R3 4.5, PD16; the site_file model): the inspection copy of a SET of pack records. POST /exports
/// {kind record_packet, entityType inspection_set, entityId null, filter}. The set is the pack records of the filter's record types (all pack
/// types when none is named) in the range (the site business day the record's creation or one of its signatures was recorded), with the
/// signature filters (signer, meaning, status) read by the same query as the REC-40 search, so the copy holds exactly the screen's records.
/// For every record the requester may read (records.export AND pack_records.view at the record's site, own grants; the type not hidden from
/// them, IRecordVisibility) the packet holds the record with its entries, addenda and links, its signatures with their verify result (R1's
/// one classifier, ISignatureCopy) in verify.json and signatures.csv, the audit trail of the record and its children (hidden types left out,
/// hidden fields masked) and a readable index.html. Records the requester cannot read are never listed: they are counted
/// (records_excluded) with reason codes only. The range and the caller-visible count are computed BEFORE the build; a size estimate over
/// the packet rule's max_total_mb (reporting.packet) answers 422 packet_too_large with one records.inspectioncopy.refused row in its own unit
/// and nothing queued (recounted at the build, which then fails with the same row). The request writes reporting.packet.created (and a
/// records.packrecord.viewed per audit_reads record of another creator) in the job's transaction; the job writes records.inspectioncopy.built
/// with the counts. Another organization's records are absent by RLS (an empty, counted set).
/// </summary>
public sealed class InspectionSetPacket(AppDbContext db, IActorContext actor, IAccessEvaluator evaluator, IAuditWriter audit, IFileService files, IRetentionStamper stamper,
    IClock clock, RuleLookup rules, IRecordVisibility visibility, ISignatureCopy signatures, PacketSafetyKinds safety, IRefusalAudit refusals, IServiceScopeFactory scopes,
    ILogger<InspectionSetPacket> log)
{
    private const string AttachedType = "background_job_record";
    private const string PacketVia = "packet";
    private const string AuditWriteFailed = "audit_write_failed";
    private const string FilterKey = "filter";

    /// <summary>The progress key holding the built copy's completeness block (counts, partial, excluded_reasons).</summary>
    public const string CompletenessKey = "completeness";
    private const int ProgressEvery = 25;
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The rights of an inspection set (request, build and download): records.export as an own grant at one site or more.</summary>
    public static bool HoldsRights(EffectiveAccess granted)
    {
        ArgumentNullException.ThrowIfNull(granted);
        return granted.OwnSitesFor($"{Areas.Records}.{Actions.Export}") is { } s && (s.AllSites || s.SiteIds.Count > 0);
    }

    // ------------------------------------------------------------------------------------------------ request

    public async Task<Guid> RequestAsync(IReadOnlyList<string> formats, JsonElement? filterJson, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var me = actor.ActorId;
        var filter = Parse(filterJson, from, to);
        var granted = await evaluator.ForUserAsync(me, null, ct);
        if (!HoldsRights(granted)) throw new ForbiddenException("An inspection copy needs the records export permission.");
        var set = await SelectAsync(granted, me, filter, null, ct);
        var cap = await CapBytesAsync(ct);
        var estimate = set.Included.Sum(c => c.Bytes);
        if (estimate > cap)
        {
            await TooLargeAsync(filter, set, estimate, cap, null, ct);
            throw new CodedException(422, SiteFilePacketCodes.TooLarge,
                "The records of this filter are more than one copy can hold. Narrow the dates or the record types; nothing was queued.");
        }

        var reads = set.Included.Where(c => c.AuditReads && c.CreatedBy != me).ToList();
        var job = new BackgroundJobRecord
        {
            OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(), JobKind = ReportingDeliveryKinds.RecordPacket, Status = "queued",
            QueuedAt = clock.UtcNow, RelatedType = PacketSectionRules.InspectionSet, RelatedId = null, Progress = Progress(0, set.Included.Count, filter).ToJsonString(),
        };
        db.Add(job);
        await db.SaveChangesAsync(ct);
        try
        {
            await audit.WriteAsync(new AuditEntry(ReportingEvents.PacketCreated, ReportingEntityTypes.Export, job.Id, null,
                new
                {
                    record_type = PacketSectionRules.InspectionSet, kind = PacketSectionRules.InspectionSet, from = filter.From, to = filter.To, record_types = filter.RecordTypeCodes,
                    records_included = set.Included.Count, records_excluded = set.Excluded, formats, requested_by = me, outcome = "queued",
                }, null), ct);
            foreach (var r in reads)
            {
                await audit.WriteAsync(new AuditEntry(PackR6Events.PackRecordViewed, PackRecordEntityTypes.Record, r.Id, null,
                    new { via = PacketVia, record_type = r.TypeCode, packet_id = job.Id }, null, r.SiteId), ct);
            }
        }
        catch (Exception ex) when (ex is not DomainException and not OperationCanceledException)
        {
            // the job and its audit rows commit together; a refused row fails the request and the job rolls back with it (audit before bytes)
            throw new CodedException(500, AuditWriteFailed, "The copy request could not be recorded. Nothing was queued; try again.");
        }

        return job.Id;
    }

    private static InspectionSetFilter Parse(JsonElement? json, DateOnly? from, DateOnly? to)
    {
        InspectionSetFilter? f = null;
        if (json is { ValueKind: JsonValueKind.Object } j)
        {
            try
            {
                f = j.Deserialize<InspectionSetFilter>(Web);
            }
            catch (JsonException)
            {
                throw new ValidationException("filter", "The filter could not be read.");
            }
        }
        else if (json is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
        {
            throw new ValidationException("filter", "The filter could not be read.");
        }

        f ??= new InspectionSetFilter(null, null, null, null, null, null, null);
        f = f with
        {
            RecordTypeCodes = [.. (f.RecordTypeCodes ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.Ordinal)],
            From = f.From ?? from, To = f.To ?? to, Meaning = Blank(f.Meaning), Status = Blank(f.Status),
        };
        if (f.From is { } a && f.To is { } b && b < a) throw new ValidationException("to", "The end date is before the start date.");
        if (f.Status is not (null or PackSignaturesSource.StatusValid or PackSignaturesSource.StatusContentChanged))
            throw new ValidationException("status", "Choose valid or content_changed.");
        return f;
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private async Task<long> CapBytesAsync(CancellationToken ct) =>
        (long)await rules.IntAsync(ReportingDeliveryRules.PacketSet, ReportingDeliveryRules.PacketMaxTotalMb, ct) * 1024 * 1024;

    /// <summary>The one records.inspectioncopy.refused row of a set over the cap, in its own unit (a failed insert fails the caller): counts and codes only.</summary>
    private Task TooLargeAsync(InspectionSetFilter f, Selection set, long bytes, long cap, Guid? jobId, CancellationToken ct) =>
        refusals.WriteRequiredAsync(new AuditEntry(InspectionCopyEvents.Refused, ReportingEntityTypes.Export, jobId ?? actor.ActorId, null,
            new
            {
                reason = SiteFilePacketCodes.TooLarge, kind = PacketSectionRules.InspectionSet, from = f.From, to = f.To, records_included = set.Included.Count,
                records_excluded = set.Excluded, estimated_bytes = bytes, cap_bytes = cap, stage = jobId is null ? "request" : "build", packet_id = jobId,
            }, null), ct);

    // ------------------------------------------------------------------------------------------------ the set

    private sealed class CandidateSql
    {
        public Guid Id { get; set; }
        public Guid SiteId { get; set; }
        public string TypeCode { get; set; } = "";
        public Guid CreatedBy { get; set; }
        public bool AuditReads { get; set; }
        public long Bytes { get; set; }
    }

    private sealed record Selection(List<CandidateSql> Included, int Excluded, HashSet<string> Reasons);

    /// <summary>
    /// The set for <paramref name="me"/>: candidates by the filter (RLS: the organization's records only), then each kept only when readable by
    /// the requester; the others counted with their reason code. <paramref name="logged"/> (the build): an audit_reads record of another creator
    /// is kept only when its viewed row of this packet exists (else record_unreadable).
    /// </summary>
    private async Task<Selection> SelectAsync(EffectiveAccess granted, Guid me, InspectionSetFilter f, IReadOnlySet<Guid>? logged, CancellationToken ct)
    {
        var codes = f.RecordTypeCodes ?? [];
        var anyType = codes.Length == 0;
        // the signature filters read the REC-40 query (the same records as the screen); without one, a signature recorded in the range also brings its record in
        var signed = (await PackSignaturesSource.QueryAsync(db, new PackSignaturesSource.SignatureQuery(null, [], codes, f.From, f.To, f.SignerUserId, null, f.Meaning, null,
            f.Status, f.SiteId), int.MaxValue, ct)).Select(r => r.RecordId).Distinct().ToArray();
        var bySignature = f.SignerUserId is not null || f.Meaning is not null || f.Status is not null;
        var lo = f.From ?? DateOnly.MinValue;
        var hi = f.To ?? DateOnly.MaxValue;
        var candidates = await db.Database.SqlQuery<CandidateSql>($"""
            SELECT p.id AS "Id", p.site_id AS "SiteId", t.code AS "TypeCode", p.created_by AS "CreatedBy", t.audit_reads AS "AuditReads",
              (octet_length(p.fields::text) + coalesce((SELECT sum(octet_length(coalesce(x.signed_content::text, ''))) FROM app.record_signature x
                                                        WHERE x.org_id = p.org_id AND x.pack_record_id = p.id), 0))::bigint AS "Bytes"
            FROM app.pack_record p
            JOIN rules.record_type t ON t.id = p.record_type_id
            JOIN app.site st ON st.org_id = p.org_id AND st.id = p.site_id
            LEFT JOIN LATERAL (SELECT min(e.occurred_at) AS at FROM audit.audit_event e
                               WHERE e.org_id = p.org_id AND e.entity_type = {PackRecordEntityTypes.Record} AND e.entity_id = p.id AND e.action = {PackRecordEvents.Created}) rec ON true
            WHERE t.pack_code IS NOT NULL
              AND ({anyType} OR t.code = ANY({codes}))
              AND ({f.SiteId}::uuid IS NULL OR p.site_id = {f.SiteId})
              AND (p.id = ANY({signed})
                   OR (NOT {bySignature} AND ((coalesce(rec.at, p.created_at) AT TIME ZONE st.time_zone)::date BETWEEN {lo} AND {hi}
                                              OR (p.occurred_at IS NOT NULL AND (p.occurred_at AT TIME ZONE st.time_zone)::date BETWEEN {lo} AND {hi}))))
            ORDER BY p.created_at, p.id
            """).ToListAsync(ct);
        var hidden = await visibility.HiddenTypesForAsync(me, ct);
        var exportSites = granted.OwnSitesFor($"{Areas.Records}.{Actions.Export}");
        var included = new List<CandidateSql>();
        var reasons = new HashSet<string>(StringComparer.Ordinal);
        var excluded = 0;
        foreach (var c in candidates)
        {
            string? reason = null;
            if (hidden.Contains(c.TypeCode)) reason = CopyCompleteness.RecordTypeHidden;
            else if (exportSites is not { } s || !(s.AllSites || s.SiteIds.Contains(c.SiteId)) || !granted.HasForSite(Areas.PackRecords, Actions.View, c.SiteId))
                reason = CopyCompleteness.NoExportPermissionAtSite;
            else if (logged is not null && c.AuditReads && c.CreatedBy != me && !logged.Contains(c.Id)) reason = CopyCompleteness.RecordUnreadable;
            if (reason is null)
            {
                included.Add(c);
                continue;
            }

            excluded++;
            reasons.Add(reason);
        }

        return new Selection(included, excluded, reasons);
    }

    // ------------------------------------------------------------------------------------------------ the job

    /// <summary>The filter a job was requested with (kept in its progress object), or null when the job is not a set.</summary>
    private static InspectionSetFilter? FilterOf(string? progress)
    {
        if (progress is null || JsonNode.Parse(progress)?[FilterKey] is not JsonObject f) return null;
        return f.Deserialize<InspectionSetFilter>(Web);
    }

    /// <summary>The completeness block of a built set read from its job's progress (null before the build or for another kind).</summary>
    public static (JsonObject? Counts, bool? Partial, IReadOnlyList<string>? Reasons) CompletenessOf(string? progress)
    {
        if (progress is null || JsonNode.Parse(progress)?[CompletenessKey] is not JsonObject c) return (null, null, null);
        return (c["counts"]?.DeepClone() as JsonObject, (bool?)c["partial"], (c["excluded_reasons"] as JsonArray)?.Select(x => (string?)x).OfType<string>().ToList());
    }

    private static JsonObject Progress(int done, int total, InspectionSetFilter f) => new()
    {
        ["sectionsDone"] = done, ["sectionsTotal"] = total, ["from"] = f.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["to"] = f.To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), [FilterKey] = JsonSerializer.SerializeToNode(f, Web),
    };

    /// <summary>
    /// Builds the set of job <paramref name="job"/> for its requester (system actor; the requester's rights and visibility rechecked: a right
    /// lost meanwhile fails the job and stores no file).
    /// </summary>
    public async Task RunAsync(BackgroundJobRecord job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var filter = FilterOf(job.Progress) ?? throw new InvalidOperationException("inspection set without its filter");
        var requester = job.CreatedBy;
        var granted = await evaluator.ForUserAsync(requester, null, ct);
        if (!HoldsRights(granted)) throw new InvalidOperationException("The requester no longer holds the rights an inspection copy needs.");
        var logged = (await db.Database.SqlQuery<Guid>($"""
                SELECT e.entity_id AS "Value" FROM audit.audit_event e WHERE e.action = {PackR6Events.PackRecordViewed} AND e.new_value ->> 'packet_id' = {job.Id.ToString()}
                """).ToListAsync(ct)).ToHashSet();
        var set = await SelectAsync(granted, requester, filter, logged, ct);
        var cap = await CapBytesAsync(ct);
        var asOf = clock.UtcNow;
        var ids = set.Included.Select(c => c.Id).ToArray();
        var hidden = await visibility.HiddenTypesForAsync(requester, ct);

        // the records with their entries, addenda and links (hidden fields out), one query per table
        var records = await JsonRowsAsync($"SELECT p.id AS \"Id\", (to_jsonb(p) || jsonb_build_object('record_type', t.code))::text AS \"Value\" FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE p.id = ANY({ids})", ct);
        var entries = await JsonRowsAsync($"SELECT e.pack_record_id AS \"Id\", to_jsonb(e)::text AS \"Value\" FROM app.pack_record_entry e WHERE e.pack_record_id = ANY({ids}) ORDER BY e.seq, e.id", ct);
        var addenda = await JsonRowsAsync($"SELECT a.pack_record_id AS \"Id\", to_jsonb(a)::text AS \"Value\" FROM app.pack_record_addendum a WHERE a.pack_record_id = ANY({ids}) ORDER BY a.seq, a.id", ct);
        var links = await JsonRowsAsync($"SELECT l.pack_record_id AS \"Id\", to_jsonb(l)::text AS \"Value\" FROM app.pack_record_link l WHERE l.pack_record_id = ANY({ids}) ORDER BY l.created_at, l.id", ct);
        var hiddenTargets = await PackLinkRoleMask.HiddenTargetsAsync(db, links.Select(l => PackLinkRoleMask.TargetOf(l.Row)).OfType<Guid>(), hidden, ct);
        links.RemoveAll(l => PackLinkRoleMask.TargetOf(l.Row) is { } t && hiddenTargets.Contains(t));
        if (PackLinkRoleMask.Hides(hidden)) foreach (var l in links) PackLinkRoleMask.Row(l.Row);
        var sigs = await signatures.ForRecordsAsync(ids, ct);

        var fieldsByType = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        var entriesOut = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var ordered = new List<(CandidateSql C, JsonObject Record)>();
        var done = 0;
        foreach (var c in set.Included)
        {
            if (!fieldsByType.TryGetValue(c.TypeCode, out var hiddenFields)) fieldsByType[c.TypeCode] = hiddenFields = await visibility.HiddenFieldsForAsync(requester, c.TypeCode, ct);
            JsonObject Masked(JsonObject o)
            {
                PackFieldMask.Strip(o, hiddenFields);
                return RecordPacketService.Clean(o, costs: false);
            }

            var record = Masked(records.FirstOrDefault(r => r.Id == c.Id).Row ?? []);
            var doc = new JsonObject
            {
                ["record"] = record.DeepClone(),
                ["entries"] = new JsonArray([.. entries.Where(e => e.Id == c.Id).Select(e => (JsonNode)Masked(e.Row))]),
                ["addenda"] = new JsonArray([.. addenda.Where(a => a.Id == c.Id).Where(a => !(a.Row["field_code"] is JsonValue v && v.TryGetValue<string>(out var code) && hiddenFields.Contains(code)))
                    .Select(a => (JsonNode)Masked(a.Row))]),
                ["links"] = new JsonArray([.. links.Where(l => l.Id == c.Id).Select(l => (JsonNode)RecordPacketService.Clean(l.Row, costs: false))]),
                ["signatures"] = new JsonArray([.. sigs.Where(s => s.RecordId == c.Id).Select(s => (JsonNode)SignatureCopyFiles.Row(s))]),
            };
            entriesOut[$"records/{c.Id}.json"] = Encoding.UTF8.GetBytes(doc.ToJsonString(Indented));
            ordered.Add((c, record));
            if (++done % ProgressEvery == 0) await ProgressOutOfBandAsync(job.Id, done, set.Included.Count, filter, ct);
        }

        // the audit trail of the records and their children (hidden types left out, hidden fields masked; untracked copies)
        var trailIds = ids.Concat(sigs.Select(s => s.SignatureId)).Concat(RowIds(entries)).Concat(RowIds(addenda)).Concat(RowIds(links)).Distinct().ToList();
        var trailRows = await db.Set<AuditEvent>().AsNoTracking().Where(e => trailIds.Contains(e.EntityId)).WithoutHiddenPackRecords(db, [.. hidden]).OrderBy(e => e.Seq).ToListAsync(ct);
        var before = trailRows.Select(e => (e.OldValue, e.NewValue)).ToList();
        await safety.MaskTrailAsync(requester, trailRows, ct);
        var masked = trailRows.Where((e, i) => !string.Equals(e.OldValue, before[i].OldValue, StringComparison.Ordinal) || !string.Equals(e.NewValue, before[i].NewValue, StringComparison.Ordinal)).Count();
        var reasons = new HashSet<string>(set.Reasons, StringComparer.Ordinal);
        if (masked > 0) reasons.Add(CopyCompleteness.TrailRowsMasked);
        var trail = trailRows.Select(e => new JsonObject
        {
            ["seq"] = e.Seq, ["occurred_at"] = e.OccurredAt.ToString("O", CultureInfo.InvariantCulture), ["actor"] = e.ActorName, ["actor_kind"] = e.ActorKind, ["action"] = e.Action,
            ["entity_type"] = e.EntityType, ["entity_id"] = e.EntityId.ToString(), ["field"] = e.FieldName, ["old_value"] = ParseNode(e.OldValue), ["new_value"] = ParseNode(e.NewValue),
            ["reason"] = e.Reason,
        }).ToList();
        string[] trailCols = ["seq", "occurred_at", "actor", "actor_kind", "action", "entity_type", "entity_id", "field", "reason"];

        entriesOut[SignatureCopyFiles.VerifyJson] = SignatureCopyFiles.Json(sigs);
        entriesOut[SignatureCopyFiles.SignaturesCsv] = SignatureCopyFiles.Csv(sigs);
        string[] recordCols = ["id", "record_type", "title", "status", "site_id", "record_version", "created_at", "closed_at"];
        entriesOut["records.csv"] = CsvText.Write(recordCols, ordered.Select(o => (IReadOnlyList<object?>)[.. recordCols.Select(k => Cell(o.Record[k]))]));
        entriesOut["audit_trail.json"] = Encoding.UTF8.GetBytes(new JsonArray([.. trail.Select(t => (JsonNode)t.DeepClone())]).ToJsonString(Indented));
        entriesOut["audit_trail.csv"] = CsvText.Write(trailCols, trail.Select(t => (IReadOnlyList<object?>)[.. trailCols.Select(k => Cell(t[k]))]));
        var completeness = CopyCompleteness.Block(set.Included.Count, set.Excluded, sigs.Count, reasons);
        entriesOut["index.html"] = Html(filter, asOf, ordered, sigs, trail, completeness);
        var bytes = entriesOut.Values.Sum(b => (long)b.Length);
        if (bytes > cap)
        {
            // the authoritative recount at the build: over the cap the job fails with the request's refusal row and stores no file
            await TooLargeAsync(filter, set, bytes, cap, job.Id, ct);
            throw new InvalidOperationException($"{SiteFilePacketCodes.TooLarge}: the inspection copy exceeds the packet cap at assembly.");
        }

        var hashes = entriesOut.ToDictionary(e => e.Key, e => Convert.ToHexStringLower(SHA256.HashData(e.Value)), StringComparer.Ordinal);
        var manifest = new JsonObject
        {
            ["packet_id"] = job.Id.ToString(), ["record_type"] = PacketSectionRules.InspectionSet, ["schema_version"] = CopyCompleteness.SchemaVersion,
            ["sections"] = new JsonArray([.. PacketSectionRules.Sections(PacketSectionRules.InspectionSet, true).Select(x => (JsonNode)JsonValue.Create(x)!)]),
            ["from"] = filter.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["to"] = filter.To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            [FilterKey] = JsonSerializer.SerializeToNode(filter, Web), ["as_of"] = asOf.ToString("O", CultureInfo.InvariantCulture), ["requested_by"] = requester.ToString(),
            ["statement"] = "This copy lists the records you may read with their signatures and the verify result of each; it is not a certification.",
            ["audit_trail_masked_rows"] = masked,
        };
        foreach (var (k, v) in completeness) manifest[k] = v?.DeepClone();
        manifest["files"] = new JsonObject(hashes.Select(h => KeyValuePair.Create(h.Key, (JsonNode?)JsonValue.Create(h.Value))));
        entriesOut["manifest.json"] = Encoding.UTF8.GetBytes(manifest.ToJsonString(Indented));

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entriesOut)
            {
                await using var s = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                await s.WriteAsync(content, ct);
            }
        }

        var zipBytes = ms.ToArray();
        var stored = await files.StoreAsync($"inspection-copy-{asOf.UtcDateTime:yyyyMMdd-HHmmss}.zip", "application/zip", zipBytes, AttachedType, job.Id, ct);
        await stamper.StampAsync(ReportingDeliveryKinds.RecordTypePacket, job.Id, asOf, ct);
        var finalProgress = Progress(set.Included.Count, set.Included.Count, filter);
        finalProgress[CompletenessKey] = completeness.DeepClone(); // the job view states the manifest's counts (RecordPacketService.FindAsync)
        var final = finalProgress.ToJsonString();
        await db.Database.ExecuteSqlAsync($"UPDATE app.background_job_record SET progress = {final}::jsonb, row_version = row_version + 1 WHERE id = {job.Id}", ct);
        await audit.WriteAsync(new AuditEntry(InspectionCopyEvents.Built, ReportingEntityTypes.Export, job.Id, null,
            new
            {
                kind = PacketSectionRules.InspectionSet, records_included = set.Included.Count, records_excluded = set.Excluded, signatures_included = sigs.Count,
                partial = (bool?)completeness["partial"] ?? false, excluded_reasons = CopyCompleteness.Reasons.Where(reasons.Contains).ToList(), file_count = entriesOut.Count,
                bytes = zipBytes.LongLength, packet_sha256 = stored.Sha256,
            }, null), ct);
    }

    private static IEnumerable<Guid> RowIds(IEnumerable<(Guid Id, JsonObject Row)> rows) =>
        rows.Select(r => Guid.TryParse((string?)r.Row["id"], out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty);

    private sealed class IdJson
    {
        public Guid Id { get; set; }
        public string Value { get; set; } = "";
    }

    private async Task<List<(Guid Id, JsonObject Row)>> JsonRowsAsync(FormattableString sql, CancellationToken ct) =>
        [.. (await db.Database.SqlQuery<IdJson>(sql).ToListAsync(ct)).Select(r => (r.Id, JsonNode.Parse(r.Value) as JsonObject ?? []))];

    private static JsonNode? ParseNode(string? json)
    {
        if (json is null) return null;
        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return JsonValue.Create(json);
        }
    }

    private static object? Cell(JsonNode? n) => n switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<long>(out var l) => l,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        _ => n.ToJsonString(),
    };

    /// <summary>The set job's progress written out of band (its own short unit) so a status read sees it move; a failed write is logged and skipped.</summary>
    private async Task ProgressOutOfBandAsync(Guid jobId, int done, int total, InspectionSetFilter f, CancellationToken ct)
    {
        if (actor.OrgId is not { } org) return;
        var json = Progress(done, total, f).ToJsonString();
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var a = scope.ServiceProvider.GetRequiredService<ActorContext>();
            a.OrgId = org;
            a.ActorId = actor.ActorId;
            a.ActorKind = actor.ActorKind;
            a.ActorName = actor.ActorName;
            a.Source = actor.Source;
            var unit = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await unit.BeginTenantScopeAsync(org, ct);
            try
            {
                await unit.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '2s'", ct);
                await unit.Database.ExecuteSqlAsync(
                    $"UPDATE app.background_job_record SET progress = {json}::jsonb, row_version = row_version + 1 WHERE id = {jobId} AND status = 'running'", ct);
                await unit.CommitTenantScopeAsync(ct);
            }
            catch
            {
                if (unit.InTenantScope) await unit.RollbackTenantScopeAsync(CancellationToken.None);
                throw;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning("Inspection copy progress not written for job {JobId}: {ErrorType}", jobId, ex.GetType().Name);
        }
    }

    /// <summary>The readable copy: the completeness line, then per record its facts and its Signatures table with each verify result, then the trail.</summary>
    private static byte[] Html(InspectionSetFilter f, DateTimeOffset asOf, IReadOnlyList<(CandidateSql C, JsonObject Record)> records, IReadOnlyList<SignatureCopyRow> sigs,
        IReadOnlyList<JsonObject> trail, JsonObject completeness)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
        static string T(JsonNode? n) => n switch
        {
            null => string.Empty,
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            _ => n.ToJsonString(),
        };
        var counts = completeness["counts"]!;
        var title = "Inspection copy" + (f.RecordTypeCodes is { Length: > 0 } c ? ": " + string.Join(", ", c) : string.Empty)
                    + $", {f.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "the earliest record"} to {f.To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "the as-of date"}";
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>").Append(E(title)).Append("</title><style>")
          .Append("body{font-family:system-ui,sans-serif;color:#000}table{border-collapse:collapse;width:100%;margin-bottom:12px}td,th{border:1px solid #000;padding:4px;text-align:left;font-size:12px;vertical-align:top}")
          .Append("@media print{h2{break-before:auto}table{break-inside:auto}}</style></head><body>");
        sb.Append("<h1>").Append(E(title)).Append("</h1>");
        sb.Append("<p class=\"ww-asof\">As of ").Append(E(asOf.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture))).Append(". Contains only what you may see.</p>");
        sb.Append("<p class=\"ww-counts\">Records included: ").Append(E(T(counts["records_included"]))).Append(". Records not included: ").Append(E(T(counts["records_excluded"])))
          .Append(". Signatures included: ").Append(E(T(counts["signatures_included"]))).Append(".</p>");
        if ((bool?)completeness["partial"] == true)
        {
            sb.Append("<p class=\"ww-partial\">This copy is partial. Reasons: ")
              .Append(E(string.Join(", ", (completeness["excluded_reasons"] as JsonArray ?? []).Select(x => (string?)x)))).Append(".</p>");
        }

        foreach (var (cand, record) in records)
        {
            sb.Append("<h2>").Append(E(T(record["title"]))).Append(" (").Append(E(cand.TypeCode)).Append(", ").Append(E(T(record["status"]))).Append(")</h2>");
            sb.Append("<table><tbody><tr><th>Record id</th><td>").Append(E(cand.Id.ToString())).Append("</td></tr><tr><th>Record version</th><td>")
              .Append(E(T(record["record_version"]))).Append("</td></tr>");
            if (record["fields"] is JsonObject fields)
                foreach (var (k, v) in fields) sb.Append("<tr><th>").Append(E(k)).Append("</th><td>").Append(E(T(v))).Append("</td></tr>");
            sb.Append("</tbody></table>");
            SignatureCopyFiles.AppendHtml(sb, [.. sigs.Where(s => s.RecordId == cand.Id)]);
        }

        sb.Append("<h2>Audit trail (").Append(trail.Count.ToString(CultureInfo.InvariantCulture)).Append(")</h2><table><thead><tr><th>Seq</th><th>Occurred at</th><th>Actor</th><th>Action</th><th>Entity</th></tr></thead><tbody>");
        foreach (var t in trail)
        {
            sb.Append("<tr><td>").Append(E(T(t["seq"]))).Append("</td><td>").Append(E(T(t["occurred_at"]))).Append("</td><td>").Append(E(T(t["actor"]))).Append("</td><td>")
              .Append(E(T(t["action"]))).Append("</td><td>").Append(E(T(t["entity_type"]))).Append("</td></tr>");
        }

        sb.Append("</tbody></table><p>Files and their SHA-256 hashes are listed in manifest.json; verify.json and signatures.csv hold the same signature rows.</p></body></html>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}
