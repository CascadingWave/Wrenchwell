using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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

/// <summary>
/// The record audit packet (RPT-17, digest R4.3, ADD D14; r4_contract.md section 0): POST /exports {kind:"record_packet"} queues ONE
/// background_job_record (kind record_packet; X-Client-Operation-Id makes a retry return the first request) after three checks, in order:
/// records.export on ALL sites as an own grant (403 packet_needs_all_sites), reports.export (403), the record visible to the requester at its
/// site (404, also for another organization's record). The Worker (OrganizationJobs.RunQueuedAsync) assembles a ZIP in one read: index.html (a
/// self-contained printable view with the as-of line), records/*.json and records/*.csv of the work order, its status history, comments,
/// attachment list, closeout and part lines, the audit trail of the record, the attachment FILES under files/, and manifest.json (SHA-256 of
/// every entry). Costs only with work_orders.view_costs at the order's site (otherwise ABSENT, never zero); internal comments only with
/// comments.view_internal there. The ZIP is a stored file with a retention stamp (rule reporting.packet packet_retention_days), readable by
/// the REQUESTER only (anyone else 404). One reporting.packet.created per packet (record, file count, bytes, packet hash; never content).
/// Packet kinds built now: work order (asset and PM schedule answer 422 packet_record_unsupported, listed for Gate 4).
/// </summary>
/// <remarks>
/// Run 9 R7 (PEN-48, AM-23; D23; T3): when the organization's pack-defined list of required items applies to the record type and its pack is in
/// force at the record's site, the packet opens with a cover sheet (cover.json, the FIRST section of index.html, and manifest.json "cover";
/// null otherwise, or when the request says cover false), built at the as-of instant and audited reporting.packet.cover_built in the job's
/// transaction (a refused audit row fails the job and stores no file).
/// <para>
/// Run 12 R6 (SAF-69; F531, F916, F918; D11): eight kinds (PacketSectionRules.Kinds). The five Safety kinds (procedure, pack_record, permit,
/// certification, asset_safety; <see cref="PacketSafetyKinds"/>) need records.export AT THE RECORD'S SITE and reports.export; a record out of
/// the requester's sites, an unknown id and another organization's id answer the same 404 and queue nothing. Their reporting.packet.created
/// (record_type, record_id) is written at REQUEST in the job row's transaction (a refused row: 500, no job) and never again at assembly; a
/// non-owner's record of an audit_reads type in the packet writes records.packrecord.viewed (via packet) there too. The three earlier kinds
/// are unchanged (records.export on all sites, 403 packet_needs_all_sites; the created row at assembly). Any other kind: 422
/// packet_record_unsupported naming the eight kinds.
/// </para>
/// </remarks>
public sealed class RecordPacketService(AppDbContext db, IActorContext actor, IAccessEvaluator evaluator, IAuditWriter audit, IFileService files,
    IRetentionStamper stamper, IClock clock, RuleLookup rules, CoverSheetBuilder covers, PacketSafetyKinds safety, FleetR4VehicleCover vehicleCover, DataPackageBuilder packages,
    IRefusalAudit refusals, IServiceScopeFactory scopes, ILogger<RecordPacketService> log, InspectionSetPacket sets)
{
    public const string EntityWorkOrder = "work_order";
    public const string EntityAsset = "asset";
    public const string EntityPmSchedule = "pm_schedule";
    private const string Entity = "Audit packet";
    private const string AttachedType = "background_job_record";
    // Run 7 CO-R7-13 (CSE-R6-48; ruling RS): the asset downtime rate (rate_per_hour) is cost information in the packet
    private static readonly Regex CostKey = new("(?i)(cost|price|amount|_usd|replacement_value|disposal_value|rate_per_hour)", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>K330: the server decision behind "Request audit packet" on the work order, asset and PM schedule screens (the request's first two checks).</summary>
    public async Task<bool> CanRequestAsync(CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind) || actor.ActorKind == ActorKind.ServiceAccount) return false;
        var granted = await evaluator.ForUserAsync(actor.ActorId, null, ct);
        // Run 7 CO-R7-13 (CSE-R6-31; ruling RS): the button follows the Audit packets page, whose route needs reports.view; the request
        // itself keeps its two checks
        return HoldsPacketRights(granted) && granted.Has(Areas.Reports, Actions.View);
    }

    /// <summary>
    /// The rights an audit packet needs: records.export on ALL sites (own grant) and reports.export. Run 7 CO-R7-7 (CSE-R6-42; ruling RS):
    /// checked when the packet is requested, again when the job assembles it (a right removed meanwhile ends the job failed, no file) and
    /// again when it is downloaded (403, no bytes, no download audit row): evidence handed outward must be allowed when made and when taken.
    /// </summary>
    private static bool HoldsPacketRights(EffectiveAccess granted) =>
        granted.OwnGrants.TryGetValue($"{Areas.Records}.{Actions.Export}", out var sites) && sites.AllSites && granted.Has(Areas.Reports, Actions.Export);

    // ------------------------------------------------------------------------------------------------ request (E-25)

    public async Task<Guid> RequestAsync(string? entityType, Guid? entityId, IReadOnlyList<string>? requestedFormats, CancellationToken ct, bool? cover = null, bool? includeTamperCheck = null,
        DateOnly? from = null, DateOnly? to = null, JsonElement? filter = null)
    {
        // Run 15 R3 (REC-36, REC-37): the inspection copy of a set of pack records (entityId null; its own rights, counts and size cap)
        if (entityType == PacketSectionRules.InspectionSet) return await sets.RequestAsync(Formats(requestedFormats), filter, from, to, ct);
        var me = actor.ActorId;
        var granted = await evaluator.ForUserAsync(me, null, ct);
        // Run 13b R4 (HCF-40): the site file of one site over a date range
        if (entityType == PacketSectionRules.SiteFile) return await RequestSiteFileAsync(entityId, requestedFormats, granted, cover, from, to, ct);
        // Run 12 R6 (F531); Run 13 R4 (FLT-50-AC3): the vehicle kind carries the requester's tamper-check choice on its job row
        if (PacketSectionRules.IsSafetyKind(entityType)) return await RequestSafetyAsync(entityType!, entityId, requestedFormats, granted, cover, ct, includeTamperCheck);
        if (!(granted.OwnGrants.TryGetValue($"{Areas.Records}.{Actions.Export}", out var sites) && sites.AllSites))
            throw new CodedException(403, ReportingDeliveryErrors.PacketNeedsAllSites, "An audit packet needs the records export permission on all sites; yours is limited to named sites.");
        if (!granted.Has(Areas.Reports, Actions.Export)) throw new ForbiddenException("An audit packet needs reports.export.");
        // Run 12 R6 (SAF-69 AC3): the answer names the eight kinds
        if (entityType is not (EntityWorkOrder or EntityAsset or EntityPmSchedule))
            throw new CodedException(422, ReportingDeliveryErrors.PacketRecordUnsupported, PacketSectionRules.UnsupportedText());
        var formats = Formats(requestedFormats);
        if (entityId is not { } id) throw new ValidationException("entityId", "Choose a record.");
        if (!await VisibleToAsync(granted, me, entityType, id, ct)) throw new NotFoundException("Record"); // another organization's record, an unknown one or out of view: 404

        var job = new BackgroundJobRecord
        {
            OrgId = OrgId, Id = Ids.New(), JobKind = ReportingDeliveryKinds.RecordPacket, Status = "queued", QueuedAt = clock.UtcNow, RelatedType = entityType, RelatedId = id,
            PacketCover = cover, // Run 9 R7 (PEN-48): false = no cover; null = a cover when a list applies
        };
        db.Add(job);
        await db.SaveChangesAsync(ct);
        return job.Id;
    }

    private static List<string> Formats(IReadOnlyList<string>? requested)
    {
        var formats = (requested ?? []).Distinct().ToList();
        if (formats.Count == 0 || formats.Any(f => f is not ("readable" or "electronic")))
            throw new CodedException(422, ReportingDeliveryErrors.FormatsInvalid, "Choose readable, electronic or both.");
        return formats;
    }

    /// <summary>
    /// Run 12 R6 (SAF-69; F531, F916, D11): a Safety kind packet. reports.export (403); the record seen by the requester at its site with
    /// records.export there (an unknown id, another organization's, a hidden type or a site outside their export sites: the one 404, no job);
    /// then the job row, reporting.packet.created (record_type, record_id) and a records.packrecord.viewed (via packet, packet_id) for each
    /// record of an audit_reads type the requester did not create, in ONE transaction: a refused audit row answers 500 and leaves no job.
    /// </summary>
    private async Task<Guid> RequestSafetyAsync(string kind, Guid? entityId, IReadOnlyList<string>? requestedFormats, EffectiveAccess granted, bool? cover, CancellationToken ct,
        bool? includeTamperCheck = null)
    {
        var me = actor.ActorId;
        if (kind == PacketSectionRules.Appliance) return await RequestApplianceAsync(entityId, requestedFormats, granted, cover, ct);
        if (kind == PacketSectionRules.Instrument) return await RequestInstrumentAsync(entityId, requestedFormats, granted, cover, ct); // Run 15 R8 (FDA-52)
        if (!granted.Has(Areas.Reports, Actions.Export)) throw new ForbiddenException("An audit packet needs reports.export.");
        var formats = Formats(requestedFormats);
        if (entityId is not { } id) throw new ValidationException("entityId", "Choose a record.");
        // Run 14 R5 (REF-56-AC5, AC6): a data package of a record the requester sees needs records.export there (403) and its layout's package key (422)
        if (kind == PacketSectionRules.DataPackage && await safety.VisibleSiteAsync(granted, me, kind, id, ct) is { } seen)
        {
            if (!PacketSafetyKinds.HoldsRights(granted, seen)) throw new ForbiddenException("A data package needs records.export at the record's site and reports.export.");
            await packages.LayoutAsync(id, me, ct);
        }

        if (await safety.VisibleSiteAsync(granted, me, kind, id, ct) is not { } site || !PacketSafetyKinds.HoldsRights(granted, site))
            throw new NotFoundException("Record"); // F531: out of the requester's export sites, unknown or another organization's: the one 404
        var reads = await safety.AuditedReadsAsync(granted, me, kind, id, ct);
        var job = new BackgroundJobRecord
        {
            OrgId = OrgId, Id = Ids.New(), JobKind = ReportingDeliveryKinds.RecordPacket, Status = "queued", QueuedAt = clock.UtcNow, RelatedType = kind, RelatedId = id,
            PacketCover = cover, PacketIncludeTamperCheck = kind == PacketSectionRules.Vehicle ? includeTamperCheck : null, // Run 13 R4 (FLT-50-AC3, M220)
        };
        db.Add(job);
        await db.SaveChangesAsync(ct);
        try
        {
            await audit.WriteAsync(new AuditEntry(ReportingEvents.PacketCreated, ReportingEntityTypes.Export, job.Id, null,
                kind == PacketSectionRules.DataPackage
                    ? new { record_type = kind, record_id = id, formats, requested_by = me, outcome = "queued", kind = PacketSectionRules.DataPackage, hash_alg = "sha256 (packet hash on reporting.packet.assembled)" }
                    : new { record_type = kind, record_id = id, formats, requested_by = me, outcome = "queued" }, null, site), ct);
            foreach (var r in reads)
            {
                await audit.WriteAsync(new AuditEntry(PackR6Events.PackRecordViewed, PackRecordEntityTypes.Record, r.Id, null,
                    new { via = PacketVia, record_type = r.TypeCode, packet_id = job.Id }, null, r.SiteId), ct);
            }
        }
        catch (Exception ex) when (ex is not DomainException and not OperationCanceledException)
        {
            // K-RPT4 (RS audit): the job and its audit rows commit together; a refused row fails the request and the job rolls back with it
            throw new CodedException(500, AuditWriteFailed, "The packet request could not be recorded. Nothing was queued; try again.");
        }

        return job.Id;
    }

    /// <summary>
    /// Run 14 R6 (REF-66; spec 4.5; F1453, F1340; RS export): the appliance packet. The appliance must be one the requester sees (an asset of a class
    /// declaring appliance_file, assets.view at its site; unknown, another organization's, out of view and non-appliance assets answer the one
    /// unknown 404), then the ESTABLISHED packet rule (F1453, stricter than the spec's "at the site"): records.export on all sites and
    /// reports.export (403), then each contributing module's permission at the appliance's site (F1340: the pack's export verb, 403). Then the
    /// job, reporting.packet.created (kind appliance, appliance_asset_id, sections) and a records.packrecord.viewed per audited-read record, in
    /// ONE transaction (a refused audit row leaves no job).
    /// </summary>
    private async Task<Guid> RequestApplianceAsync(Guid? entityId, IReadOnlyList<string>? requestedFormats, EffectiveAccess granted, bool? cover, CancellationToken ct)
    {
        var me = actor.ActorId;
        var formats = Formats(requestedFormats);
        if (entityId is not { } id) throw new ValidationException("entityId", "Choose a record.");
        if (await safety.VisibleSiteAsync(granted, me, PacketSectionRules.Appliance, id, ct) is not { } site) throw new NotFoundException("Record");
        await EnsureApplianceRightsAsync(granted, id, site, ct);
        var reads = await safety.AuditedReadsAsync(granted, me, PacketSectionRules.Appliance, id, ct);
        var sections = (await safety.ApplianceFileAsync(id, ct))?["sections"] is System.Text.Json.Nodes.JsonArray s ? s.Select(x => (string?)x).OfType<string>().ToList() : [];
        var job = new BackgroundJobRecord
        {
            OrgId = OrgId, Id = Ids.New(), JobKind = ReportingDeliveryKinds.RecordPacket, Status = "queued", QueuedAt = clock.UtcNow, RelatedType = PacketSectionRules.Appliance,
            RelatedId = id, PacketCover = cover,
        };
        db.Add(job);
        await db.SaveChangesAsync(ct);
        try
        {
            await audit.WriteAsync(new AuditEntry(ReportingEvents.PacketCreated, ReportingEntityTypes.Export, job.Id, null,
                new
                {
                    record_type = PacketSectionRules.Appliance, record_id = id, formats, requested_by = me, outcome = "queued", kind = PacketSectionRules.Appliance, appliance_asset_id = id,
                    sections = sections.Append(PacketSectionRules.AuditTrail).ToList(),
                }, null, site), ct);
            foreach (var r in reads)
            {
                await audit.WriteAsync(new AuditEntry(PackR6Events.PackRecordViewed, PackRecordEntityTypes.Record, r.Id, null,
                    new { via = PacketVia, record_type = r.TypeCode, packet_id = job.Id }, null, r.SiteId), ct);
            }
        }
        catch (Exception ex) when (ex is not DomainException and not OperationCanceledException)
        {
            throw new CodedException(500, AuditWriteFailed, "The packet request could not be recorded. Nothing was queued; try again.");
        }

        return job.Id;
    }

    /// <summary>
    /// Run 15 R8 (FDA-52, PD29; spec Pack D R8 3.5, 4.4; FX15-9): the instrument packet. The instrument must be one the requester sees (a measuring
    /// instrument of a class declaring instrument_file, assets.view at its site; unknown, another organization's, out of view and other assets
    /// answer the one unknown-id 404, nothing queued); then the Safety-kind rights at its site (records.export there and reports.export: 403,
    /// nothing queued). Then the job, reporting.packet.created (kind instrument, the asset and the sections) in ONE transaction.
    /// </summary>
    private async Task<Guid> RequestInstrumentAsync(Guid? entityId, IReadOnlyList<string>? requestedFormats, EffectiveAccess granted, bool? cover, CancellationToken ct)
    {
        var me = actor.ActorId;
        var formats = Formats(requestedFormats);
        if (entityId is not { } id) throw new ValidationException("entityId", "Choose an instrument.");
        if (await safety.VisibleSiteAsync(granted, me, PacketSectionRules.Instrument, id, ct) is not { } site) throw new NotFoundException("Record");
        if (!PacketSafetyKinds.HoldsRights(granted, site))
            throw new CodedException(403, "packet_needs_records_export", "An instrument packet needs records.export at the instrument's site and reports.export.");
        var sections = PacketSectionRules.Sections(PacketSectionRules.Instrument, canViewIncidents: false);
        var job = new BackgroundJobRecord
        {
            OrgId = OrgId, Id = Ids.New(), JobKind = ReportingDeliveryKinds.RecordPacket, Status = "queued", QueuedAt = clock.UtcNow, RelatedType = PacketSectionRules.Instrument,
            RelatedId = id, PacketCover = cover,
        };
        db.Add(job);
        await db.SaveChangesAsync(ct);
        try
        {
            await audit.WriteAsync(new AuditEntry(ReportingEvents.PacketCreated, ReportingEntityTypes.Export, job.Id, null,
                new
                {
                    record_type = PacketSectionRules.Instrument, record_id = id, formats, requested_by = me, outcome = "queued", kind = PacketSectionRules.Instrument, instrument_asset_id = id,
                    site_id = site, sections,
                }, null, site), ct);
        }
        catch (Exception ex) when (ex is not DomainException and not OperationCanceledException)
        {
            throw new CodedException(500, AuditWriteFailed, "The packet request could not be recorded. Nothing was queued; try again.");
        }

        return job.Id;
    }

    /// <summary>
    /// Run 13b R4 (HCF-40; spec 2.6, 4.4; HR24, HR27): the site file packet. The site resolves under RLS and the requester's site scope (a
    /// foreign, unknown or out-of-scope site answers the one unknown-id 404, never naming it), then records.export at the site (own grant; 403;
    /// reports.export is not needed) and each contributor's permission there (403). The size cap is counted BEFORE the build: attachment bytes
    /// above <see cref="SiteFilePacketCodes.MaxAttachmentBytes"/> answer 422 packet_too_large with one reporting.packet.refused row in its own
    /// unit and nothing queued. Then the job (progress 0 of the section count, with the range), reporting.packet.created (kind site_file, site,
    /// from, to, sections, formats) and a records.packrecord.viewed (via packet) per audited-read record, in ONE transaction. An empty range is
    /// still a packet.
    /// </summary>
    private async Task<Guid> RequestSiteFileAsync(Guid? entityId, IReadOnlyList<string>? requestedFormats, EffectiveAccess granted, bool? cover, DateOnly? from, DateOnly? to,
        CancellationToken ct)
    {
        var me = actor.ActorId;
        var formats = Formats(requestedFormats);
        if (entityId is not { } id) throw new ValidationException("entityId", "Choose a site.");
        if (await safety.VisibleSiteAsync(granted, me, PacketSectionRules.SiteFile, id, ct) is not { } site) throw new NotFoundException("Record");
        if (!PacketSafetyKinds.HoldsSiteFileRights(granted, site)) throw new ForbiddenException("A site file needs the records export permission at the site.");
        if (from is { } f && to is { } t && t < f) throw new ValidationException("to", "The end date is before the start date.");
        var content = await safety.SiteFileContentAsync(site, clock.UtcNow, ct);
        foreach (var permission in safety.SiteFilePermissions(content))
        {
            var dot = permission.IndexOf('.', StringComparison.Ordinal);
            if (dot <= 0 || !granted.HasForSite(permission[..dot], permission[(dot + 1)..], site))
                throw new CodedException(403, "packet_needs_pack_export", "A site file needs the export permission of the pack at the site.");
        }

        var sections = await safety.SiteFileSectionsAsync(me, content, ct);
        // The range is read twice: here (the request-time cap, an early answer before anything is queued) and again when the job builds
        // (SiteFilePartsAsync). Gate 4 fix (CSE-10): the build's read is the AUTHORITATIVE recount of the attachment bytes; files that grew
        // or were linked meanwhile fail the job with the same refusal (TooLargeAsync).
        var rows = await safety.SiteFileRowsAsync(granted, me, site, from, to, sections, content, ct);
        var (_, bytes) = await safety.SiteFileAttachmentsAsync(granted, site, rows, ct);
        if (bytes > SiteFilePacketCodes.MaxAttachmentBytes)
        {
            await TooLargeAsync(site, from, to, bytes, null, ct);
            throw new CodedException(422, SiteFilePacketCodes.TooLarge,
                "The files of this range are larger than one packet can hold. Ask for a narrower range of dates; nothing was queued.");
        }

        var reads = rows.Where(r => r.AuditReads && r.CreatedBy != me).GroupBy(r => r.Id).Select(g => g.First()).ToList();
        var listed = sections.Append(PacketSectionRules.AuditTrail).ToList();
        var job = new BackgroundJobRecord
        {
            OrgId = OrgId, Id = Ids.New(), JobKind = ReportingDeliveryKinds.RecordPacket, Status = "queued", QueuedAt = clock.UtcNow, RelatedType = PacketSectionRules.SiteFile,
            RelatedId = site, PacketCover = cover, Progress = ProgressJson(0, listed.Count, from, to),
        };
        db.Add(job);
        await db.SaveChangesAsync(ct);
        try
        {
            await audit.WriteAsync(new AuditEntry(ReportingEvents.PacketCreated, ReportingEntityTypes.Export, job.Id, null,
                new
                {
                    record_type = PacketSectionRules.SiteFile, record_id = site, kind = PacketSectionRules.SiteFile, site_id = site, from, to, sections = listed, formats,
                    requested_by = me, outcome = "queued",
                }, null, site), ct);
            foreach (var r in reads)
            {
                await audit.WriteAsync(new AuditEntry(PackR6Events.PackRecordViewed, PackRecordEntityTypes.Record, r.Id, null,
                    new { via = PacketVia, record_type = r.TypeCode, packet_id = job.Id }, null, r.SiteId), ct);
            }
        }
        catch (Exception ex) when (ex is not DomainException and not OperationCanceledException)
        {
            throw new CodedException(500, AuditWriteFailed, "The packet request could not be recorded. Nothing was queued; try again.");
        }

        return job.Id;
    }

    /// <summary>
    /// Run 13b R4 (HCF-40) and Gate 4 fix (CSE-10): the one reporting.packet.refused row of a site file over the cap, in its own unit
    /// (IRefusalAudit; a refused insert fails the caller), at the request (<paramref name="jobId"/> null) or when the job's recount finds it.
    /// </summary>
    private Task TooLargeAsync(Guid site, DateOnly? from, DateOnly? to, long bytes, Guid? jobId, CancellationToken ct) =>
        refusals.WriteRequiredAsync(new AuditEntry(SiteFilePacketCodes.Refused, ReportingEntityTypes.Export, jobId ?? site, null,
            new
            {
                reason = SiteFilePacketCodes.TooLarge, kind = PacketSectionRules.SiteFile, site_id = site, from, to, attachment_bytes = bytes, cap_bytes = SiteFilePacketCodes.MaxAttachmentBytes,
                stage = jobId is null ? "request" : "build", packet_id = jobId,
            },
            null, site), ct);

    /// <summary>
    /// Review nit (R4-2): the site file job's progress written OUT OF BAND, in its own short tenant unit, so a status read sees it move while
    /// the build's own transaction is still open. Only a running job is updated (row_version bumped as tg_bump_row_version requires); a lock
    /// wait is bounded, and a failed write is logged and skipped: progress is informational and never fails the build.
    /// </summary>
    private async Task ProgressOutOfBandAsync(Guid jobId, int done, int total, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        if (actor.OrgId is not { } org) return;
        var json = ProgressJson(done, total, from, to);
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
            log.LogWarning("Site file progress not written for job {JobId}: {ErrorType}", jobId, ex.GetType().Name);
        }
    }

    /// <summary>Run 13b R4 (M263): the job's progress object (sections done of the total) with the requested range the job builds.</summary>
    private static string ProgressJson(int done, int total, DateOnly? from, DateOnly? to) => new JsonObject
    {
        ["sectionsDone"] = done, ["sectionsTotal"] = total, ["from"] = from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["to"] = to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    }.ToJsonString();

    private static (int? Done, int? Total, DateOnly? From, DateOnly? To) ReadProgress(string? json)
    {
        if (json is null || Parse(json) is not JsonObject o) return (null, null, null, null);
        static DateOnly? D(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        static int? I(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
        return (I(o["sectionsDone"]), I(o["sectionsTotal"]), D(o["from"]), D(o["to"]));
    }

    /// <summary>The rights of a Safety kind packet (the site file needs records.export at the site only, HCF-40).</summary>
    private static bool HoldsKindRights(string? kind, EffectiveAccess granted, Guid site) =>
        kind == PacketSectionRules.SiteFile ? PacketSafetyKinds.HoldsSiteFileRights(granted, site) : PacketSafetyKinds.HoldsRights(granted, site);

    /// <summary>F1453 (the established packet rule) and F1340 (each contributor's permission at the appliance's site).</summary>
    private async Task EnsureApplianceRightsAsync(EffectiveAccess granted, Guid assetId, Guid site, CancellationToken ct)
    {
        if (!(granted.OwnGrants.TryGetValue($"{Areas.Records}.{Actions.Export}", out var sites) && sites.AllSites))
            throw new CodedException(403, ReportingDeliveryErrors.PacketNeedsAllSites, "An appliance packet needs the records export permission on all sites; yours is limited to named sites.");
        if (!granted.Has(Areas.Reports, Actions.Export)) throw new CodedException(403, "packet_needs_reports_export", "An appliance packet needs reports.export.");
        foreach (var permission in await safety.AppliancePermissionsAsync(assetId, ct))
        {
            var dot = permission.IndexOf('.', StringComparison.Ordinal);
            if (dot <= 0 || !granted.HasForSite(permission[..dot], permission[(dot + 1)..], site))
                throw new CodedException(403, "packet_needs_pack_export", "An appliance packet needs the export permission of the appliance's pack at its site.");
        }
    }

    private const string PacketVia = "packet";
    private const string AuditWriteFailed = "audit_write_failed";

    // ------------------------------------------------------------------------------------------------ status, file, cancel (E-26 to E-28)

    /// <summary>The packet view, or null when <paramref name="id"/> is not a packet (the caller falls back to the export manifests).</summary>
    public async Task<RecordPacketView?> FindAsync(Guid id, CancellationToken ct)
    {
        var job = await JobAsync(id, ct);
        if (job is null) return null;
        if (job.CreatedBy != actor.ActorId) throw new NotFoundException(Entity);
        var file = await FileOfAsync(job.Id, ct);
        var state = job.Status switch
        {
            "succeeded" when await ExpiredAsync(job, ct) => "expired",
            "succeeded" => "ready",
            "running" => "assembling",
            _ => job.Status,
        };
        var progress = ReadProgress(job.Progress); // Run 13b R4 (HCF-40, M263)
        var (counts, partial, reasons) = job.RelatedType == PacketSectionRules.InspectionSet ? InspectionSetPacket.CompletenessOf(job.Progress) : (null, null, null); // Run 15 R3 (REC-37)
        return new RecordPacketView(job.Id, ReportingDeliveryKinds.RecordPacket, job.RelatedType ?? EntityWorkOrder, job.RelatedId ?? Guid.Empty, state, job.QueuedAt, job.StartedAt,
            job.FinishedAt, file?.SizeBytes, null, job.Status == "failed" ? "The packet could not be assembled. Request it again." : null, file?.Sha256, progress.Done, progress.Total)
        {
            Counts = counts, Partial = partial, ExcludedReasons = reasons,
        };
    }

    /// <summary>K329: GET /reports/packets, the caller's OWN record packets (newest first), with the expiry and the download link when ready.</summary>
    public async Task<IReadOnlyList<RecordPacketListItem>> MineAsync(CancellationToken ct)
    {
        var me = actor.ActorId;
        var jobs = await db.Set<BackgroundJobRecord>().AsNoTracking().Where(j => j.JobKind == ReportingDeliveryKinds.RecordPacket && j.CreatedBy == me)
            .OrderByDescending(j => j.QueuedAt).ThenByDescending(j => j.Id).Take(200).ToListAsync(ct);
        var numbers = await LabelsAsync(jobs, me, ct);
        var days = await rules.IntAsync(ReportingDeliveryRules.PacketSet, ReportingDeliveryRules.PacketRetentionDays, ct);
        var now = clock.UtcNow;
        return [.. jobs.Select(j =>
        {
            DateTimeOffset? expires = j.Status == "succeeded" && j.FinishedAt is { } done ? done.AddDays(days) : null;
            var status = j.Status switch
            {
                "succeeded" when expires < now => "expired",
                "succeeded" => "ready",
                "running" => "assembling",
                _ => j.Status,
            };
            return new RecordPacketListItem(j.Id, j.RelatedType ?? EntityWorkOrder, j.RelatedId ?? Guid.Empty, j.RelatedId is { } w ? numbers.GetValueOrDefault(w) : null, status,
                j.QueuedAt, expires, status == "ready" ? ReportingDeliveryLinks.PacketFile(j.Id) : null);
        })];
    }

    /// <summary>
    /// Run 7 CO-R7-13 (CSE-R6-49): the list label of each packet by record type, one query per type over the page's ids: the work order
    /// number, the asset tag (else its short code), the PM schedule number. A record the caller can no longer view at its site (the
    /// request's visibility rule) is labelled null, never an error.
    /// </summary>
    private async Task<Dictionary<Guid, string>> LabelsAsync(IReadOnlyList<BackgroundJobRecord> jobs, Guid me, CancellationToken ct)
    {
        var labels = new Dictionary<Guid, string>();
        if (jobs.All(j => j.RelatedId is null)) return labels;
        Guid[] IdsOf(string type) => [.. jobs.Where(j => j.RelatedId != null && (j.RelatedType ?? EntityWorkOrder) == type).Select(j => j.RelatedId!.Value).Distinct()];
        var granted = await evaluator.ForUserAsync(me, null, ct);
        async Task AddAsync(string type, string sql, Func<Guid?, bool> sees, bool anySite)
        {
            var ids = IdsOf(type);
            if (ids.Length == 0) return;
            var rows = await db.Database.SqlQueryRaw<LabelRow>(sql, ids).ToListAsync(ct);
            foreach (var g in rows.GroupBy(r => r.Id))
            {
                var visible = anySite ? g.Any(r => sees(r.SiteId)) : sees(g.First().SiteId);
                if (visible && g.First().Label is { } label) labels[g.Key] = label;
            }
        }

        await AddAsync(EntityWorkOrder, "SELECT id AS \"Id\", number AS \"Label\", site_id AS \"SiteId\" FROM app.work_order WHERE id = ANY(@p0)",
            site => site is { } ws && granted.HasForSite(Areas.WorkOrders, Actions.View, ws), anySite: false);
        await AddAsync(EntityAsset, """
            SELECT a.id AS "Id", coalesce(nullif(a.tag, ''), a.short_code) AS "Label",
              (SELECT r.id FROM app.location_closure c JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
               WHERE c.org_id = a.org_id AND c.descendant_id = a.location_id LIMIT 1) AS "SiteId"
            FROM app.asset a WHERE a.id = ANY(@p0)
            """, site => site is { } s && granted.HasForSite(Areas.Assets, Actions.View, s), anySite: false);
        // a PM schedule is visible when one of its instance sites is in view (no instance site: the organization-level grant);
        // REL-R7-2 (review item 17): one row per distinct site, not one per instance
        await AddAsync(EntityPmSchedule, """
            SELECT DISTINCT p.id AS "Id", p.number AS "Label", i.site_id AS "SiteId"
            FROM app.pm_schedule p LEFT JOIN app.pm_instance i ON i.org_id = p.org_id AND i.pm_schedule_id = p.id AND i.site_id IS NOT NULL
            WHERE p.id = ANY(@p0)
            """, site => site is { } s ? granted.HasForSite(Areas.Scheduling, Actions.View, s) : granted.Has(Areas.Scheduling, Actions.View), anySite: true);
        // Run 12 R6 (SAF-69, D11): the Safety kinds (procedure title, pack record title, permit number, asset tag), by the same visibility rules
        foreach (var (id, label) in await safety.LabelsAsync(granted, me, PacketSectionRules.SafetyKinds.ToDictionary(k => k, IdsOf, StringComparer.Ordinal), ct))
            labels[id] = label;
        return labels;
    }

    private sealed class LabelRow
    {
        public Guid Id { get; set; }
        public string? Label { get; set; }
        public Guid? SiteId { get; set; }
    }

    public async Task<(string Name, byte[] Content)?> DownloadAsync(Guid id, CancellationToken ct)
    {
        var loaded = await StoredAsync(id, ct);
        if (loaded is not { } l) return null;
        await audit.WriteAsync(new AuditEntry(ReportingEvents.PacketDownloaded, ReportingEntityTypes.Export, l.Job.Id, null,
            new { record_type = l.Job.RelatedType, record_id = l.Job.RelatedId, bytes = l.File.SizeBytes, sha256 = l.File.Sha256 }), ct);
        return (l.Name, l.Content);
    }

    /// <summary>
    /// Run 9 R7 (PEN-49): the stored packet ZIP for a protected download, with the checks of <see cref="DownloadAsync"/> (requester only, the
    /// rights and the record's visibility rechecked, 409 when not ready, 410 when expired); null when the id is not a packet. No download row:
    /// the protected download writes export.protection.applied.
    /// </summary>
    public async Task<(string Name, byte[] Content)?> ContentAsync(Guid id, CancellationToken ct)
    {
        var loaded = await StoredAsync(id, ct);
        return loaded is { } l ? (l.Name, l.Content) : null;
    }

    /// <summary>
    /// Run 15 R3 (REC-37, spec 4.5, E8): POST /packets/{id}/verify. The stored packet (the checks of <see cref="DownloadAsync"/>: requester only,
    /// rights rechecked, 409 not ready, 410 packet_expired past the packet retention; another organization's id or an unknown one the 404, no row)
    /// is re-hashed against file_object.sha256 and every entry against manifest.files (a packet without a manifest checks its file hash only);
    /// each run writes one reporting.packet.hashes_verified (counts and the entry names only).
    /// </summary>
    public async Task<PacketHashCheck> VerifyAsync(Guid id, CancellationToken ct)
    {
        var l = await StoredAsync(id, ct) ?? throw new NotFoundException(Entity);
        var mismatches = new List<string>();
        if (Convert.ToHexStringLower(SHA256.HashData(l.Content)) != l.File.Sha256) mismatches.Add("The packet file changed after it was produced.");
        var checkedCount = 0;
        try
        {
            using var zip = new ZipArchive(new MemoryStream(l.Content), ZipArchiveMode.Read);
            var manifestEntry = zip.GetEntry("manifest.json");
            Dictionary<string, string>? expected = null;
            if (manifestEntry is not null)
            {
                await using var ms = manifestEntry.Open();
                expected = (await JsonNode.ParseAsync(ms, cancellationToken: ct))?["files"] is JsonObject f
                    ? f.Where(x => x.Value is JsonValue).ToDictionary(x => x.Key, x => (string?)x.Value ?? string.Empty, StringComparer.Ordinal)
                    : null;
                if (expected is null) mismatches.Add("manifest.json: no file list");
            }

            foreach (var (name, hash) in expected ?? [])
            {
                var entry = zip.GetEntry(name);
                if (entry is null)
                {
                    mismatches.Add($"{name}: missing");
                    continue;
                }

                await using var s = entry.Open();
                using var buf = new MemoryStream();
                await s.CopyToAsync(buf, ct);
                checkedCount++;
                if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(buf.ToArray())), hash, StringComparison.OrdinalIgnoreCase)) mismatches.Add($"{name}: hash differs");
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            mismatches.Add("The packet file is not a readable zip.");
        }

        await audit.WriteAsync(new AuditEntry(ReportingEvents.PacketHashesVerified, ReportingEntityTypes.Export, l.Job.Id, null,
            new { record_type = l.Job.RelatedType, passed = mismatches.Count == 0, files_checked = checkedCount, mismatches = mismatches.Count }), ct);
        return new PacketHashCheck(mismatches.Count == 0, checkedCount, mismatches);
    }

    private async Task<(BackgroundJobRecord Job, FileObject File, string Name, byte[] Content)?> StoredAsync(Guid id, CancellationToken ct)
    {
        var job = await JobAsync(id, ct);
        if (job is null) return null;
        if (job.CreatedBy != actor.ActorId) throw new NotFoundException(Entity);
        // Run 7 CO-R7-7 (CSE-R6-42): the rights are rechecked at download; a record the requester can no longer see answers 404
        var granted = await evaluator.ForUserAsync(actor.ActorId, null, ct);
        if (job.RelatedType == PacketSectionRules.InspectionSet)
        {
            // Run 15 R3 (REC-36): the set was built for its requester; records.export (own grant) is still needed when it is taken
            if (!InspectionSetPacket.HoldsRights(granted)) throw new ForbiddenException("Downloading this inspection copy needs the records export permission.");
        }
        else if (PacketSectionRules.IsSafetyKind(job.RelatedType))
        {
            // Run 12 R6 (F531): a Safety kind packet keeps the record-site rule at the download
            if (job.RelatedId is not { } sid || await safety.VisibleSiteAsync(granted, actor.ActorId, job.RelatedType!, sid, ct) is not { } site) throw new NotFoundException(Entity);
            if (!HoldsKindRights(job.RelatedType, granted, site))
                throw new ForbiddenException(job.RelatedType == PacketSectionRules.SiteFile
                    ? "Downloading this site file needs the records export permission at the site." // review nit (R4-4): site_file needs records.export only
                    : "Downloading this audit packet needs the records export permission at the record's site and reports.export.");
        }
        else
        {
            if (!HoldsPacketRights(granted)) throw new ForbiddenException("Downloading an audit packet needs the records export permission on all sites and reports.export.");
            if (job.RelatedId is { } rid && !await VisibleToAsync(granted, actor.ActorId, job.RelatedType ?? EntityWorkOrder, rid, ct)) throw new NotFoundException(Entity);
        }

        if (job.Status != "succeeded") throw new CodedException(409, ReportingDeliveryErrors.PacketNotReady, "This packet is not ready yet.");
        if (await ExpiredAsync(job, ct)) throw new CodedException(410, ReportingDeliveryErrors.PacketExpired, "This packet passed its retention period. Request a new one.");
        var file = await FileOfAsync(job.Id, ct) ?? throw new NotFoundException(Entity);
        var read = await files.ReadAsync(file.Id, ct) ?? throw new NotFoundException(Entity);
        return (job, file, read.File.OriginalName, read.Content);
    }

    public async Task<RecordPacketView?> CancelAsync(Guid id, CancellationToken ct)
    {
        var job = await db.Set<BackgroundJobRecord>().SingleOrDefaultAsync(j => j.Id == id && j.JobKind == ReportingDeliveryKinds.RecordPacket, ct);
        if (job is null) return null;
        if (job.CreatedBy != actor.ActorId) throw new NotFoundException(Entity);
        if (job.Status != "queued") throw new CodedException(409, ReportingDeliveryErrors.PacketNotCancellable, "Only a queued packet can be cancelled.");
        job.Status = "cancelled";
        job.FinishedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.PacketCancelled, ReportingEntityTypes.Export, job.Id, null, new { record_type = job.RelatedType, record_id = job.RelatedId }), ct);
        return await FindAsync(id, ct);
    }

    // ------------------------------------------------------------------------------------------------ the job (OrganizationJobs.RunQueuedAsync)

    /// <summary>
    /// Assembles the packet of job <paramref name="jobId"/> under the system actor, with the REQUESTER's cost and comment rights (K330: work
    /// order, asset or PM schedule; D14 parts per type, the same ZIP layout and events).
    /// </summary>
    public async Task RunAsync(Guid jobId, CancellationToken ct)
    {
        var job = await db.Set<BackgroundJobRecord>().AsNoTracking().SingleAsync(j => j.Id == jobId, ct);
        if (job.RelatedType == PacketSectionRules.InspectionSet)
        {
            await sets.RunAsync(job, ct); // Run 15 R3 (REC-36, REC-37)
            return;
        }

        var recordId = job.RelatedId ?? throw new InvalidOperationException("packet without a record");
        var type = job.RelatedType ?? EntityWorkOrder;
        var requester = job.CreatedBy;
        var granted = await evaluator.ForUserAsync(requester, null, ct);
        var safetyKind = PacketSectionRules.IsSafetyKind(type);
        // Run 7 CO-R7-7 (CSE-R6-42): the requester's rights and the record's visibility are rechecked when the job assembles; the job then
        // ends failed (the runner records it and writes reporting.packet.failed) and no file is stored
        if (safetyKind)
        {
            // Run 12 R6 (F531): a Safety kind keeps the record-site rule
            if (await safety.VisibleSiteAsync(granted, requester, type, recordId, ct) is not { } site) throw new InvalidOperationException("The requester can no longer see the record.");
            if (!HoldsKindRights(type, granted, site)) throw new InvalidOperationException("The requester no longer holds the rights an audit packet needs.");
            if (type == PacketSectionRules.Appliance) await EnsureApplianceRightsAsync(granted, recordId, site, ct); // Run 14 R6: rechecked when the job assembles
            if (type == PacketSectionRules.DataPackage)
            {
                await RunDataPackageAsync(job, recordId, requester, site, ct);
                return;
            }
        }
        else
        {
            if (!HoldsPacketRights(granted)) throw new InvalidOperationException("The requester no longer holds the rights an audit packet needs.");
            if (!await VisibleToAsync(granted, requester, type, recordId, ct)) throw new InvalidOperationException("The requester can no longer see the record.");
        }

        var asOf = clock.UtcNow;
        var siteFile = type == PacketSectionRules.SiteFile;
        var range = ReadProgress(job.Progress);
        IReadOnlyList<string> notices = [];
        PacketParts p;
        if (siteFile)
        {
            // Run 13b R4 (HCF-40): the site file's sections for the requester over the requested range, with the files its records name
            long attachmentBytes;
            (p, notices, attachmentBytes) = await SiteFilePartsAsync(job.Id, recordId, range.From, range.To, asOf, granted, requester, range.Total, ct);
            // Gate 4 fix (CSE-10): the authoritative recount of the attachment bytes in the build; over the cap the job fails with the request's
            // refusal (one reporting.packet.refused row in its own unit) and no file is stored
            if (attachmentBytes > SiteFilePacketCodes.MaxAttachmentBytes)
            {
                await TooLargeAsync(recordId, range.From, range.To, attachmentBytes, job.Id, ct);
                throw new InvalidOperationException($"{SiteFilePacketCodes.TooLarge}: the files of the range exceed the packet cap at assembly.");
            }
        }
        else
        p = safetyKind
            ? await SafetyPartsAsync(job.Id, type, recordId, granted, requester, ct)
            : type switch
            {
                EntityAsset => await AssetPartsAsync(recordId, granted, ct),
                EntityPmSchedule => await PmPartsAsync(recordId, granted, ct),
                _ => await WorkOrderPartsAsync(recordId, granted, ct),
            };

        // Run 12 R6 (SAF-69 AC2, K-RPT3): a Safety kind's trail leaves out the events of pack records of types hidden from the requester and their children
        var trailQuery = db.Set<AuditEvent>().AsNoTracking().Where(e => p.TrailIds.Contains(e.EntityId));
        if (safetyKind) trailQuery = trailQuery.WithoutHiddenPackRecords(db, await safety.HiddenTypesForAsync(requester, ct));
        var trailRows = await trailQuery.OrderBy(e => e.Seq).ToListAsync(ct);
        // Run 12 review fix I1 (fixitems_r6b 1, SECURITY): and the fields hidden from the requester are masked in every trail row (untracked copies)
        if (safetyKind) await safety.MaskTrailAsync(requester, trailRows, ct);
        var trail = trailRows.Select(e => Clean(new JsonObject
        {
            ["seq"] = e.Seq, ["occurred_at"] = e.OccurredAt.ToString("O", CultureInfo.InvariantCulture), ["actor"] = e.ActorName, ["actor_kind"] = e.ActorKind, ["action"] = e.Action,
            ["entity_type"] = e.EntityType, ["entity_id"] = e.EntityId.ToString(), ["field"] = e.FieldName, ["old_value"] = Parse(e.OldValue), ["new_value"] = Parse(e.NewValue),
            ["reason"] = e.Reason,
        }, p.Costs)).ToList();

        var entries = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var sections = new List<(string Title, IReadOnlyList<JsonObject> Rows, string[] Cols)>();
        void Part(string name, string title, IReadOnlyList<JsonObject> rows, string[] cols, bool section = true)
        {
            entries[$"records/{name}.json"] = Encoding.UTF8.GetBytes(new JsonArray([.. rows.Select(r => (JsonNode)r.DeepClone())]).ToJsonString(Indented));
            entries[$"records/{name}.csv"] = Csv(rows);
            if (section) sections.Add((title, rows, cols));
        }

        Part(type, "Record", [p.Record], [], section: false);
        foreach (var (name, title, rows, cols) in p.Parts) Part(name, title, rows, cols);
        Part("attachments", "Attachments", p.Attachments, ["name", "content_type", "size_bytes", "sha256", "uploaded_by", "uploaded_at"]);
        Part("audit_trail", type is PacketSectionRules.Appliance or PacketSectionRules.SiteFile or PacketSectionRules.Instrument ? "Audit trail (audit_trail)" : "Audit trail", trail, ["seq", "occurred_at", "actor", "action", "entity_type", "field", "reason"]); // Run 14 R6: the appliance packet names each section code; Run 15 R8: the instrument packet too
        var shipped = 0;
        var withheld = new List<object>();
        foreach (var a in p.Attachments)
        {
            if ((string?)a["status"] != "stored") continue;
            // CO-R7-11 (CSE-R6-39): the platform's held states (FileScan), and a held file is listed with its reason, never left out silently
            var scan = (string?)a["scan_status"];
            if (FileScan.IsHeld(scan))
            {
                withheld.Add(new { file_id = (string?)a["file_id"], name = (string?)a["name"], scan_status = scan, reason = FileScan.HeldReason(scan) });
                continue;
            }

            var fid = Guid.Parse((string)a["file_id"]!);
            if (entries.Keys.Any(k => k.StartsWith($"files/{fid:N}_", StringComparison.Ordinal)) || await files.ReadAsync(fid, ct) is not { } f) continue;
            entries[$"files/{fid:N}_{Safe((string?)a["name"] ?? "file")}"] = f.Content;
            shipped++;
        }

        // Run 9 R7 (PEN-48): the cover sheet (cover.json and the first section), audited in this transaction
        // Run 13b R4 (HCF-40): the site file's cover reads the required items of the subject "site" (the site is the record)
        var cover = job.PacketCover == false ? null : await covers.BuildAsync(siteFile ? PacketSectionRules.SiteSubject : type, recordId, p.Site, asOf, requester, ct);
        // Run 13 R4 (FLT-50, FLT-51; FL22): the vehicle file cover adds its facts (DVIR date range, disposal, files in retention, the tamper line)
        if (cover is not null && type == PacketSectionRules.Vehicle) await vehicleCover.AddAsync(cover, job, recordId, p.Site, asOf, granted, ct); // fix round 2 (A3): the requester's access
        if (cover is not null)
        {
            entries["cover.json"] = Encoding.UTF8.GetBytes(cover.ToJsonString(Indented));
            await audit.WriteAsync(new AuditEntry(ReportingR7Events.CoverBuilt, ReportingEntityTypes.Export, job.Id, null,
                new { record_type = type, record_id = recordId, as_of = asOf, counts = cover["counts"]?.DeepClone(), items = (cover["items"] as JsonArray)?.Count ?? 0, pack_codes = cover["pack_codes"]?.DeepClone() },
                null, p.Site), ct);
        }

        var heading = siteFile ? SiteFileTitle(p.Label, range.From, range.To) : null;
        entries["index.html"] = Html($"{p.Noun} {p.Label}", p.Record, sections, asOf, p.Costs, cover, heading, notices);
        var hashes = entries.ToDictionary(e => e.Key, e => Convert.ToHexStringLower(SHA256.HashData(e.Value)), StringComparer.Ordinal);
        // Run 13b R4 (HCF-40): the site file's manifest names its section codes in the packet's order first, then the title and notices
        if (siteFile)
        {
            entries["manifest.json"] = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                packet_id = job.Id, record_type = type, sections = p.Parts.Select(x => x.Name).Append(PacketSectionRules.AuditTrail).ToList(), site_id = recordId, title = heading,
                notices, from = range.From, to = range.To, as_of = asOf, requested_by = requester, financial_figures = p.Costs, statement = CoverSheetBuilder.Footer,
                attachments_listed = p.Attachments.Count, attachments_shipped = shipped, files_withheld = withheld, files = hashes, cover = cover?.DeepClone(),
            }, Indented));
        }
        // Run 15 R8 (FDA-52, PD24): the instrument packet's manifest names its section codes in order and carries the statement (no claim)
        else if (type == PacketSectionRules.Instrument)
        {
            entries["manifest.json"] = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                packet_id = job.Id, record_type = type, sections = p.Parts.Select(x => x.Name).Append(PacketSectionRules.AuditTrail).ToList(), record_id = recordId,
                record_number = p.Label, as_of = asOf, requested_by = requester, financial_figures = p.Costs, statement = PacketSafetyKinds.InstrumentStatement,
                attachments_listed = p.Attachments.Count, attachments_shipped = shipped, files_withheld = withheld, files = hashes, cover = cover?.DeepClone(),
            }, Indented));
        }
        // Run 14 R6 (REF-66, spec 4.5): the appliance packet's manifest names its section codes in the packet's order first
        else if (type == PacketSectionRules.Appliance)
        {
            entries["manifest.json"] = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                packet_id = job.Id, record_type = type, sections = p.Parts.Select(x => x.Name).Append(PacketSectionRules.AuditTrail).ToList(), record_id = recordId,
                record_number = p.Label, as_of = asOf, requested_by = requester, financial_figures = p.Costs, statement = "This appliance file is a list of facts, not a certification.",
                attachments_listed = p.Attachments.Count, attachments_shipped = shipped, files_withheld = withheld, files = hashes, cover = cover?.DeepClone(),
            }, Indented));
        }
        else
        entries["manifest.json"] = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            packet_id = job.Id, record_type = type, record_id = recordId, record_number = p.Label, as_of = asOf, requested_by = requester, financial_figures = p.Costs,
            internal_comments = p.InternalComments, attachments_listed = p.Attachments.Count, attachments_shipped = shipped, files_withheld = withheld, files = hashes,
            cycles_shown = p.CyclesShown, cycles_total = p.CyclesTotal, cover = cover?.DeepClone(),
        }, Indented));

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in entries)
            {
                var entry = zip.CreateEntry(name, name.StartsWith("files/", StringComparison.Ordinal) ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
                await using var s = entry.Open();
                await s.WriteAsync(bytes, ct);
            }
        }

        var content = ms.ToArray();
        var stored = await files.StoreAsync($"audit-packet-{type.Replace('_', '-')}-{Safe(p.Label)}.zip", "application/zip", content, AttachedType, job.Id, ct);
        await stamper.StampAsync(ReportingDeliveryKinds.RecordTypePacket, job.Id, asOf, ct);
        if (siteFile)
        {
            // Run 13b R4 (HCF-40, M263) and R4-2: every section is done, written in the job's transaction (the out-of-band writes moved the row
            // meanwhile, so a raw update against the current row_version, never the entity tracked when the job started)
            var total = p.Parts.Count + 1; // review fix (G4 r2): the BUILT count at the end (the content may differ from the request's)
            var finalProgress = ProgressJson(total, total, range.From, range.To);
            await db.Database.ExecuteSqlAsync($"UPDATE app.background_job_record SET progress = {finalProgress}::jsonb, row_version = row_version + 1 WHERE id = {job.Id}", ct);
        }

        if (safetyKind)
        {
            // Run 12 R6 (F916, K-RPT4): the Safety kinds' reporting.packet.created was written with the request, exactly one per packet.
            // Run 12 R6 (Developer ruling F991): their assembly leaves its own trace with the file count and the packet hash, keyed to the job;
            // written with the job's completion, so a refused row fails the job like cover_built.
            await audit.WriteAsync(new AuditEntry(ReportingEvents.PacketAssembled, ReportingEntityTypes.Export, job.Id, null,
                new { record_type = type, record_id = recordId, file_count = entries.Count, bytes = content.LongLength, packet_sha256 = stored.Sha256 }, null, p.Site), ct);
            return;
        }

        await audit.WriteAsync(new AuditEntry(ReportingEvents.PacketCreated, ReportingEntityTypes.Export, job.Id, null,
            new
            {
                record_type = type, record_id = recordId, formats = new[] { "readable", "electronic" }, file_count = entries.Count, bytes = content.LongLength,
                packet_sha256 = stored.Sha256, requested_by = requester, financial_figures = p.Costs, outcome = "ready",
            }, null, p.Site), ct);
    }

    /// <summary>
    /// Run 14 R5 (REF-56; RR21): the data package: index.html, package.json and package.csv only (no manifest), stored with its retention stamp;
    /// reporting.packet.assembled carries the file count and the packet hash (reporting.packet.created was written with the request).
    /// </summary>
    private async Task RunDataPackageAsync(BackgroundJobRecord job, Guid recordId, Guid requester, Guid site, CancellationToken ct)
    {
        var asOf = clock.UtcNow;
        var entries = await packages.BuildAsync(recordId, requester, asOf, ct);
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in entries)
            {
                await using var s = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                await s.WriteAsync(bytes, ct);
            }
        }

        var content = ms.ToArray();
        var stored = await files.StoreAsync($"data-package-{recordId:N}.zip", "application/zip", content, AttachedType, job.Id, ct);
        await stamper.StampAsync(ReportingDeliveryKinds.RecordTypePacket, job.Id, asOf, ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.PacketAssembled, ReportingEntityTypes.Export, job.Id, null,
            new { record_type = PacketSectionRules.DataPackage, record_id = recordId, file_count = entries.Count, bytes = content.LongLength, packet_sha256 = stored.Sha256 }, null, site), ct);
    }

    /// <summary>
    /// Run 12 R6 (SAF-69, D11): the parts of a Safety kind packet for the requester. A record of an audit_reads type they did not create is
    /// carried only when its records.packrecord.viewed of THIS packet (written with the request) exists.
    /// </summary>
    private async Task<PacketParts> SafetyPartsAsync(Guid jobId, string kind, Guid recordId, EffectiveAccess granted, Guid requester, CancellationToken ct)
    {
        var site = await safety.VisibleSiteAsync(granted, requester, kind, recordId, ct) ?? throw new InvalidOperationException("record_not_found");
        var reads = (await safety.AuditedReadsAsync(granted, requester, kind, recordId, ct)).Select(r => r.Id).ToList();
        var logged = new HashSet<Guid>();
        if (reads.Count > 0)
        {
            var viewed = await db.Set<AuditEvent>().AsNoTracking().Where(e => e.Action == PackR6Events.PackRecordViewed && reads.Contains(e.EntityId))
                .Select(e => new { e.EntityId, e.NewValue }).ToListAsync(ct);
            var packet = jobId.ToString();
            foreach (var v in viewed)
            {
                if (Parse(v.NewValue) is JsonObject nv && (string?)nv["packet_id"] == packet) logged.Add(v.EntityId);
            }
        }

        var s = await safety.PartsAsync(granted, requester, kind, recordId, site, logged, ct);
        return new PacketParts(s.Noun, s.Label, s.Site, s.Costs, false, s.Record, s.Parts, [], s.TrailIds);
    }

    /// <summary>
    /// Run 13b R4 (HCF-40): the site file's parts; an audit_reads record the requester did not create needs its viewed row of THIS packet.
    /// Gate 4 fix (CSE-10): also the recounted attachment bytes (the same file_object.size_bytes the request-time cap sums). R4-2: the
    /// progress moves per section (out of band) against the total the request stated.
    /// </summary>
    private async Task<(PacketParts Parts, IReadOnlyList<string> Notices, long AttachmentBytes)> SiteFilePartsAsync(Guid jobId, Guid siteId, DateOnly? from, DateOnly? to,
        DateTimeOffset asOf, EffectiveAccess granted, Guid requester, int? total, CancellationToken ct)
    {
        var packet = jobId.ToString();
        var logged = new HashSet<Guid>();
        foreach (var id in await db.Database.SqlQuery<Guid>($"""
                SELECT e.entity_id AS "Value" FROM audit.audit_event e WHERE e.action = {PackR6Events.PackRecordViewed} AND e.new_value ->> 'packet_id' = {packet}
                """).ToListAsync(ct))
            logged.Add(id);

        Func<int, Task>? sectionDone = total is { } t ? done => ProgressOutOfBandAsync(jobId, Math.Min(done, t), t, from, to, ct) : null;
        var (s, files, notices) = await safety.SiteFilePartsAsync(granted, requester, siteId, from, to, asOf, logged, ct, sectionDone);
        var bytes = files.Sum(f => (long?)f["size_bytes"] ?? 0L);
        var attachments = files.Select(f => Clean(f, s.Costs)).ToList();
        return (new PacketParts(s.Noun, s.Label, s.Site, s.Costs, false, s.Record, s.Parts, attachments, [.. s.TrailIds.Concat(attachments.Select(a => Guid.TryParse((string?)a["document_id"], out var d) ? d : Guid.Empty)).Where(g => g != Guid.Empty).Distinct()]), notices, bytes);
    }

    /// <summary>Run 13b R4 (HCF-40, HR24): "Site file: &lt;site&gt;, &lt;from&gt; to &lt;to&gt;, records on file".</summary>
    private static string SiteFileTitle(string site, DateOnly? from, DateOnly? to) =>
        $"Site file: {site}, {from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "the earliest record"} to {to?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "the as-of date"}, records on file";

    private sealed record PacketParts(string Noun, string Label, Guid? Site, bool Costs, bool InternalComments, JsonObject Record,
        IReadOnlyList<(string Name, string Title, IReadOnlyList<JsonObject> Rows, string[] Cols)> Parts, IReadOnlyList<JsonObject> Attachments, IReadOnlyList<Guid> TrailIds,
        int? CyclesShown = null, int? CyclesTotal = null);

    private const string AttachmentSelect = """
        jsonb_build_object('attachment_id', a.id, 'file_id', f.id, 'name', f.original_name, 'content_type', f.content_type, 'size_bytes', f.size_bytes,
          'sha256', f.sha256, 'uploaded_by', u.full_name, 'uploaded_at', a.created_at, 'status', f.status, 'scan_status', f.scan_status
        """;

    /// <summary>Work order (D14): the record, status history, comments, attachments and files, closeout, part lines, the audit trail.</summary>
    private async Task<PacketParts> WorkOrderPartsAsync(Guid woId, EffectiveAccess granted, CancellationToken ct)
    {
        var site = await SiteOfAsync(woId, ct) ?? throw new InvalidOperationException("record_not_found");
        var costs = granted.HasForSite(Areas.WorkOrders, Actions.ViewCosts, site);
        var internalComments = granted.HasForSite(Areas.Comments, Actions.ViewInternal, site);
        var record = Clean((await RowsAsync("SELECT to_jsonb(t)::text AS \"Value\" FROM app.work_order t WHERE t.id = @p0", woId, ct)).Single(), costs);
        var history = await CleanRowsAsync("SELECT to_jsonb(t)::text AS \"Value\" FROM app.work_order_status_event t WHERE t.work_order_id = @p0 ORDER BY t.occurred_at, t.id", woId, costs, ct);
        var comments = (await CleanRowsAsync("""
                SELECT (to_jsonb(t) || jsonb_build_object('author_name', u.full_name))::text AS "Value" FROM app.comment t
                LEFT JOIN app.app_user u ON u.org_id = t.org_id AND u.id = t.author_user_id
                WHERE t.subject_type = 'work_order' AND t.subject_id = @p0 AND t.status = 'posted' ORDER BY t.occurred_at, t.id
                """, woId, costs, ct)).Where(c => internalComments || (string?)c["visibility"] != "internal").ToList();
        var attachments = await CleanRowsAsync($"""
                SELECT ({AttachmentSelect}, 'label', a.label))::text AS "Value"
                FROM app.work_order_attachment a JOIN app.file_object f ON f.org_id = a.org_id AND f.id = a.file_id
                LEFT JOIN app.app_user u ON u.org_id = a.org_id AND u.id = a.created_by
                WHERE a.work_order_id = @p0 ORDER BY a.created_at, a.id
                """, woId, costs, ct);
        var closeout = await CleanRowsAsync("SELECT to_jsonb(t)::text AS \"Value\" FROM app.work_order_closeout t WHERE t.work_order_id = @p0 ORDER BY t.round_no, t.id", woId, costs, ct);
        var parts = await CleanRowsAsync("SELECT to_jsonb(t)::text AS \"Value\" FROM app.work_order_part_line t WHERE t.work_order_id = @p0 ORDER BY t.created_at, t.id", woId, costs, ct);
        var ids = new List<Guid> { woId };
        ids.AddRange(comments.Select(c => Guid.Parse((string)c["id"]!)));
        ids.AddRange(attachments.Select(a => Guid.Parse((string)a["attachment_id"]!)));
        ids.AddRange(RowIds(closeout)); // CSE-R6-11 (D14): closeout rounds and part lines are audited under their own ids
        ids.AddRange(RowIds(parts));
        return new PacketParts("Work order", (string?)record["number"] ?? woId.ToString(), site, costs, internalComments, record,
        [
            ("history", "Status history", history, ["occurred_at", "from_status", "to_status", "transition", "reason_text", "late_entry"]),
            ("comments", "Comments", comments, ["occurred_at", "author_name", "visibility", "body"]),
            ("closeout", "Closeout", closeout, []),
            ("part_lines", "Part lines", parts, []),
        ], attachments, ids);
    }

    /// <summary>Asset (D14): the record, status history, documents (every revision's file), its work orders (number and status only), the audit trail.</summary>
    private async Task<PacketParts> AssetPartsAsync(Guid assetId, EffectiveAccess granted, CancellationToken ct)
    {
        var site = await AssetSiteAsync(assetId, ct) ?? throw new InvalidOperationException("record_not_found");
        var costs = granted.HasForSite(Areas.WorkOrders, Actions.ViewCosts, site);
        var record = Clean((await RowsAsync("SELECT (to_jsonb(t) - 'search_vector')::text AS \"Value\" FROM app.asset t WHERE t.id = @p0", assetId, ct)).Single(), costs);
        var history = await CleanRowsAsync("SELECT to_jsonb(t)::text AS \"Value\" FROM app.asset_status_event t WHERE t.asset_id = @p0 ORDER BY t.effective_at, t.id", assetId, costs, ct);
        var attachments = await CleanRowsAsync($"""
                SELECT ({AttachmentSelect}, 'document_id', d.id, 'document_title', d.title, 'revision_no', a.revision_no, 'document_status', d.status))::text AS "Value"
                FROM app.document d JOIN app.document_revision a ON a.org_id = d.org_id AND a.document_id = d.id
                JOIN app.file_object f ON f.org_id = a.org_id AND f.id = a.file_object_id
                LEFT JOIN app.app_user u ON u.org_id = a.org_id AND u.id = a.created_by
                WHERE d.asset_id = @p0 ORDER BY d.title, a.revision_no, a.id
                """, assetId, costs, ct);
        var orders = await CleanRowsAsync("""
                SELECT jsonb_build_object('work_order_id', w.id, 'number', w.number, 'status', w.status,
                  'state', CASE WHEN w.status IN ('closed', 'cancelled') THEN 'closed' ELSE 'open' END)::text AS "Value"
                FROM app.work_order w WHERE EXISTS (SELECT 1 FROM app.work_order_asset wa WHERE wa.org_id = w.org_id AND wa.work_order_id = w.id AND wa.asset_id = @p0 AND wa.removed_at IS NULL)
                ORDER BY w.number
                """, assetId, costs, ct);
        var ids = new List<Guid> { assetId };
        ids.AddRange(attachments.Select(a => Guid.Parse((string)a["document_id"]!)).Distinct());
        ids.AddRange(RowIds(history)); // CSE-R6-11: the asset's own child rows (status events)
        return new PacketParts("Asset", (string?)record["tag"] ?? (string?)record["short_code"] ?? assetId.ToString(), site, costs, false, record,
        [
            ("history", "Status history", history, ["effective_at", "from_status", "to_status", "reason_text", "backdate_reason"]),
            ("work_orders", "Work orders", orders, ["number", "status", "state"]),
        ], attachments, ids);
    }

    /// <summary>PM schedule (D14): the record, its versions (snapshots), its cycles, the audit trail. A PM schedule has no comments or attachments.</summary>
    private async Task<PacketParts> PmPartsAsync(Guid pmId, EffectiveAccess granted, CancellationToken ct)
    {
        var sites = await PmSitesAsync(pmId, ct);
        var costs = sites.Count == 0 ? granted.Has(Areas.WorkOrders, Actions.ViewCosts) : sites.All(s => granted.HasForSite(Areas.WorkOrders, Actions.ViewCosts, s));
        var record = Clean((await RowsAsync("SELECT to_jsonb(t)::text AS \"Value\" FROM app.pm_schedule t WHERE t.id = @p0", pmId, ct)).Single(), costs);
        var versions = await CleanRowsAsync("SELECT to_jsonb(t)::text AS \"Value\" FROM app.pm_schedule_version t WHERE t.pm_schedule_id = @p0 ORDER BY t.version, t.id", pmId, costs, ct);
        // Run 7 CO-R7-7 (CSE-R6-41; ruling RS): only the cycles of instances at sites where the requester holds scheduling.view (a cycle
        // without a site follows the organization-level grant); the manifest says how many were shown of how many (counts only, no names).
        // Never widened to every instance site, and the requester is not refused.
        var allCycles = await RowsWithSiteAsync("""
                SELECT (to_jsonb(t) || jsonb_build_object('work_order_number', w.number))::text AS "Value", i.site_id AS "SiteId" FROM app.pm_cycle t
                LEFT JOIN app.pm_instance i ON i.org_id = t.org_id AND i.id = t.instance_id
                LEFT JOIN app.work_order w ON w.org_id = t.org_id AND w.id = t.work_order_id
                WHERE t.pm_schedule_id = @p0 ORDER BY t.due_local_date, t.id
                """, pmId, ct);
        var cycles = allCycles.Where(r => r.SiteId is { } cs ? granted.HasForSite(Areas.Scheduling, Actions.View, cs) : granted.Has(Areas.Scheduling, Actions.View))
            .Select(r => Clean(r.Row, costs)).ToList();
        var ids = new List<Guid> { pmId };
        ids.AddRange(versions.Select(v => Guid.Parse((string)v["id"]!)));
        ids.AddRange(RowIds(cycles)); // CSE-R6-11: the schedule's own child rows (cycles)
        return new PacketParts("PM schedule", (string?)record["number"] ?? pmId.ToString(), sites.Count == 1 ? sites[0] : null, costs, false, record,
        [
            ("history", "Versions", versions, ["version", "effective_date", "reason", "approved_at"]),
            ("cycles", "Cycles", cycles, ["cycle_key", "due_local_date", "hard_max_local_date", "work_order_number", "completed_local_date", "outcome", "late_days"]),
        ], [], ids, cycles.Count, allCycles.Count);
    }

    /// <summary>The ids of child rows (to_jsonb rows keep "id"; cost keys are cleaned already and the trail is cleaned again).</summary>
    private static IEnumerable<Guid> RowIds(IEnumerable<JsonObject> rows) =>
        rows.Select(r => Guid.TryParse((string?)r["id"], out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty);

    private async Task<List<JsonObject>> CleanRowsAsync(string sql, Guid id, bool costs, CancellationToken ct) =>
        [.. (await RowsAsync(sql, id, ct)).Select(r => Clean(r, costs))];

    /// <summary>Whether the requester may see the record (404 otherwise): the work order's or asset's site, or for a PM schedule one of its instance sites.</summary>
    private async Task<bool> VisibleToAsync(EffectiveAccess granted, Guid userId, string type, Guid id, CancellationToken ct)
    {
        if (PacketSectionRules.IsSafetyKind(type)) return await safety.VisibleSiteAsync(granted, userId, type, id, ct) is not null; // Run 12 R6 (D11)
        switch (type)
        {
            case EntityWorkOrder:
                return await SiteOfAsync(id, ct) is { } ws && granted.HasForSite(Areas.WorkOrders, Actions.View, ws);
            case EntityAsset:
                return await AssetSiteAsync(id, ct) is { } site && granted.HasForSite(Areas.Assets, Actions.View, site);
            default:
                if (!await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM app.pm_schedule WHERE id = {id}").AnyAsync(ct)) return false;
                var sites = await PmSitesAsync(id, ct);
                return sites.Count == 0 ? granted.Has(Areas.Scheduling, Actions.View) : sites.Any(s => granted.HasForSite(Areas.Scheduling, Actions.View, s));
        }
    }

    private async Task<Guid?> AssetSiteAsync(Guid assetId, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT r.id AS "Value" FROM app.asset a JOIN app.location_closure c ON c.org_id = a.org_id AND c.descendant_id = a.location_id
            JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root WHERE a.id = {assetId}
            """).Select(g => (Guid?)g).FirstOrDefaultAsync(ct);

    private async Task<List<Guid>> PmSitesAsync(Guid pmId, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"SELECT DISTINCT site_id AS \"Value\" FROM app.pm_instance WHERE pm_schedule_id = {pmId} AND site_id IS NOT NULL").ToListAsync(ct);

    /// <summary>A failed packet job (OrganizationJobs): one reporting.packet.failed with the error type only, never content.</summary>
    public async Task FailedAsync(Guid jobId, string errorType, CancellationToken ct)
    {
        var job = await db.Set<BackgroundJobRecord>().AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null) return;
        await audit.WriteAsync(new AuditEntry(ReportingEvents.PacketFailed, ReportingEntityTypes.Export, job.Id, null,
            new { record_type = job.RelatedType, record_id = job.RelatedId, error_type = errorType, outcome = "failed" }), ct);
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private Task<BackgroundJobRecord?> JobAsync(Guid id, CancellationToken ct) =>
        db.Set<BackgroundJobRecord>().AsNoTracking().SingleOrDefaultAsync(j => j.Id == id && j.JobKind == ReportingDeliveryKinds.RecordPacket, ct);

    private Task<FileObject?> FileOfAsync(Guid jobId, CancellationToken ct) =>
        db.Set<FileObject>().AsNoTracking().Where(f => f.AttachedToType == AttachedType && f.AttachedToId == jobId && f.Status == "stored")
            .OrderByDescending(f => f.CreatedAt).FirstOrDefaultAsync(ct);

    private async Task<bool> ExpiredAsync(BackgroundJobRecord job, CancellationToken ct)
    {
        if (job.FinishedAt is not { } done) return false;
        var days = await rules.IntAsync(ReportingDeliveryRules.PacketSet, ReportingDeliveryRules.PacketRetentionDays, ct);
        return done.AddDays(days) < clock.UtcNow;
    }

    private async Task<Guid?> SiteOfAsync(Guid woId, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"SELECT site_id AS \"Value\" FROM app.work_order WHERE id = {woId}").Select(g => (Guid?)g).FirstOrDefaultAsync(ct);

    private sealed class RowWithSite
    {
        public string Value { get; set; } = "";
        public Guid? SiteId { get; set; }
    }

    private async Task<List<(JsonObject Row, Guid? SiteId)>> RowsWithSiteAsync(string sql, Guid id, CancellationToken ct) =>
        [.. (await db.Database.SqlQueryRaw<RowWithSite>(sql, id).ToListAsync(ct)).Select(t => (JsonNode.Parse(t.Value) as JsonObject ?? [], t.SiteId))];

    private async Task<List<JsonObject>> RowsAsync(string sql, Guid id, CancellationToken ct) =>
        [.. (await db.Database.SqlQueryRaw<string>(sql, id).ToListAsync(ct)).Select(t => JsonNode.Parse(t) as JsonObject ?? [])];

    /// <summary>Secrets never (the export rule: *_enc, *_verifier, hashes of credentials); cost keys only with the cost right (ABSENT otherwise).</summary>
    internal static JsonObject Clean(JsonObject row, bool costs)
    {
        foreach (var key in row.Select(p => p.Key).ToList())
        {
            if (key.EndsWith("_enc", StringComparison.Ordinal) || key.EndsWith("_verifier", StringComparison.Ordinal) || key.EndsWith("_verifiers", StringComparison.Ordinal)
                || key is "token_hash" or "key_hash" or "device_id" || (!costs && CostKey.IsMatch(key)))
            {
                row.Remove(key);
                continue;
            }

            if (row[key] is JsonObject inner) Clean(inner, costs);
            else if (row[key] is JsonArray list) foreach (var o in list.OfType<JsonObject>()) Clean(o, costs);
        }

        return row;
    }

    private static JsonNode? Parse(string? json)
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

    private static byte[] Csv(IReadOnlyList<JsonObject> rows)
    {
        var header = rows.SelectMany(r => r.Select(p => p.Key)).Distinct(StringComparer.Ordinal).ToList();
        return CsvText.Write(header, rows.Select(r => (IReadOnlyList<object?>)[.. header.Select(h => Cell(r[h]))]));
    }

    /// <summary>
    /// Run 7 CO-R7-11 (CSE-R6-43): a typed CSV cell. A JSON number is a decimal (exact; a double beyond the decimal range) and is
    /// never neutralised; true/false is a bool; a string is text (neutralised by CsvText as before); null is empty; an object or array is
    /// its JSON text.
    /// </summary>
    private static object? Cell(JsonNode? n)
    {
        if (n is null) return null;
        if (n is JsonValue v)
        {
            switch (v.GetValueKind())
            {
                case JsonValueKind.String:
                    return Text(v);
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                    return false;
                case JsonValueKind.Null:
                    return null;
                case JsonValueKind.Number:
                    var raw = v.ToJsonString();
                    if (decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
                    return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && double.IsFinite(x) ? x : raw;
            }
        }

        return n.ToJsonString();
    }

    private static string Text(JsonNode? n) => n switch
    {
        null => string.Empty,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => n.ToJsonString(),
    };

    private static byte[] Html(string number, JsonObject record, IReadOnlyList<(string Title, IReadOnlyList<JsonObject> Rows, string[] Cols)> sections, DateTimeOffset asOf, bool costs,
        JsonObject? cover = null, string? heading = null, IReadOnlyList<string>? headerLines = null)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>").Append(heading is null ? "Audit packet " + E(number) : E(heading)).Append("</title><style>")
          .Append("body{font-family:system-ui,sans-serif;color:#000}table{border-collapse:collapse;width:100%;margin-bottom:12px}td,th{border:1px solid #000;padding:4px;text-align:left;font-size:12px;vertical-align:top}")
          .Append("@media print{h2{break-before:auto}table{break-inside:auto}}</style></head><body>");
        // Run 13b R4 (HCF-40, HR24, HR27): a site file is headed by its title and the applicability notice lines of its packs
        if (heading is null) sb.Append("<h1>Audit packet: ").Append(E(number)).Append("</h1>");
        else sb.Append("<h1>").Append(E(heading)).Append("</h1>");
        foreach (var line in headerLines ?? []) sb.Append("<p class=\"ww-notice\">").Append(E(line)).Append("</p>");
        sb.Append("<p class=\"ww-asof\">As of ").Append(E(asOf.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture))).Append(". ")
          .Append(costs ? "Cost figures are included." : "Cost figures are not included for your role.").Append(" Contains only what you may see.</p>");
        void Table(string title, IReadOnlyList<JsonObject> rows, params string[] cols)
        {
            sb.Append("<h2>").Append(E(title)).Append(" (").Append(rows.Count.ToString(CultureInfo.InvariantCulture)).Append(")</h2>");
            if (rows.Count == 0)
            {
                sb.Append("<p>None.</p>");
                return;
            }

            var use = cols.Length > 0 ? cols : [.. rows.SelectMany(r => r.Select(p => p.Key)).Distinct()];
            sb.Append("<table><thead><tr>");
            foreach (var c in use) sb.Append("<th>").Append(E(c)).Append("</th>");
            sb.Append("</tr></thead><tbody>");
            foreach (var r in rows)
            {
                sb.Append("<tr>");
                foreach (var c in use) sb.Append("<td>").Append(E(Text(r[c]))).Append("</td>");
                sb.Append("</tr>");
            }

            sb.Append("</tbody></table>");
        }

        if (cover is not null) CoverSheetBuilder.AppendHtml(sb, cover); // Run 9 R7 (PEN-48): the first section
        sb.Append("<h2>Record</h2><table><tbody>");
        foreach (var (k, v) in record) sb.Append("<tr><th>").Append(E(k)).Append("</th><td>").Append(E(Text(v))).Append("</td></tr>");
        sb.Append("</tbody></table>");
        foreach (var (title, rows, cols) in sections) Table(title, rows, cols);
        sb.Append("<p>Files and their SHA-256 hashes are listed in manifest.json.</p></body></html>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static string Safe(string name)
    {
        var s = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray());
        return s.Length > 100 ? s[..100] : s;
    }

    private Guid OrgId => db.ScopeOrgId ?? throw new TenantContextRequiredException();
}
