using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Meters.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Meters;

/// <summary>
/// Meter readings (AST-22, PLT-34, PMS-20 owner): manual entry, the API and CSV all go through <see cref="SubmitAsync"/>,
/// so every channel applies the same rules.
/// <list type="bullet">
/// <item>Idempotency (Consult_Anil_Raman, A24): source_ref is the client's key. The same key and payload returns the
/// original reading ("duplicate"); the same key with a different value or observed time is refused (409).</item>
/// <item>observed_at (device) and received_at (server) are both kept. A reading observed beyond the clock-skew
/// tolerance (rule platform.security_defaults/clock.skew_tolerance_seconds) in the future is rejected, never clamped;
/// one inside the tolerance is accepted and flagged future_time.</item>
/// <item>Out of order: a reading is placed by its observed time inside the epoch that time falls in; derived deltas are
/// computed at read time, so they are always in observed order; the current value is the latest observed counted
/// reading.</item>
/// <item>Decrease, rollover, conflict: <see cref="ReadingRules"/>. A decrease or conflict is stored, not current, raises
/// a meter_decrease data-quality item on the asset, and needs a reason (rollover, replaced, correction), which writes a
/// superseding row: readings are never updated (tg_reject_update) and the original stays with its audit.</item>
/// </list>
/// One audit event per accepted reading and per resolution, in the same transaction (PLT-22).
/// </summary>
public sealed class MeterReadingService(AppDbContext db, IAuditWriter audit, MeterAccess access, RuleLookup rules, IClock clock)
{
    public const string RecordType = "meter_reading";
    public const string DataQualityKind = "meter_decrease";

    /// <summary>Run 4 R5 (K85b, M051): the data-quality kind an outlier reading raises (one live item per asset; resolved with the readings).</summary>
    public const string OutlierDataQualityKind = "meter_outlier";
    public const int MaxBatch = 1000;

    private int? _tolerance;

    public async Task<int> FutureToleranceSecondsAsync(CancellationToken ct) =>
        _tolerance ??= await rules.IntAsync(RuleSets.Security, "clock.skew_tolerance_seconds", ct);

    private (decimal Factor, int MinReadings)? _outlierRules;

    /// <summary>K75: the outlier rule data (meters.readings outlier_delta_factor and outlier_min_readings), read once per scope.</summary>
    private async Task<(decimal Factor, int MinReadings)> OutlierRulesAsync(CancellationToken ct)
    {
        if (_outlierRules is { } cached) return cached;
        var factor = (await rules.GetAsync(MeterRuleKeys.RuleSet, MeterRuleKeys.OutlierDeltaFactor, null, ct)).Number
                     ?? throw new InvalidOperationException($"Rule {MeterRuleKeys.RuleSet}/{MeterRuleKeys.OutlierDeltaFactor} is not a number.");
        var min = await rules.IntAsync(MeterRuleKeys.RuleSet, MeterRuleKeys.OutlierMinReadings, ct);
        _outlierRules = (factor, min);
        return (factor, min);
    }

    /// <summary>K75: the outlier reason of a new normal reading against the counted readings of its epoch observed before it (null: not an outlier).</summary>
    private async Task<string?> OutlierReasonAsync(Guid meterId, Guid epochId, DateTimeOffset observed, decimal value, CancellationToken ct)
    {
        var (factor, min) = await OutlierRulesAsync(ct);
        if (min < 1) return null;
        var previous = await Counted(meterId).Where(r => r.MeterEpochId == epochId && r.ObservedAt < observed)
            .OrderByDescending(r => r.ObservedAt).ThenByDescending(r => r.ReceivedAt).Take(min)
            .Select(r => new Neighbour(r.Id, r.Value, r.ObservedAt)).ToListAsync(ct);
        return ReadingRules.OutlierReason(value, previous, factor, min);
    }

    // ---------------------------------------------------------------- submit

    /// <summary>Manual entry and the single-reading API: a refused reading throws (422, 409, 404, 403).</summary>
    public async Task<ReadingResult> RecordAsync(Guid meterId, RecordReading req, string source, CancellationToken ct = default)
    {
        var (meter, asset) = await access.MeterAsync(meterId, ct, forUpdate: true);
        await access.EnsureAsync(Actions.Create, asset, "You do not have permission to record readings at this site.", ct);
        return await SubmitAsync(meter, asset, req.Value, req.ObservedAt, req.SourceRef, req.Note, req.ClientTime, req.DeviceId, source, null, ct, req.Id);
    }

    /// <summary>
    /// A machine client's batch (PLT-34 AC1): each reading is answered accepted, duplicate or rejected with a code and a
    /// reason; a meter of another organization or outside the caller's sites is rejected "not_found" exactly like a
    /// meter that never existed.
    /// </summary>
    public async Task<BatchResult> BatchAsync(BatchReadings req, CancellationToken ct = default)
    {
        var items = req.Readings ?? [];
        if (items.Count == 0) throw new ValidationException("readings", "Send at least one reading.");
        if (items.Count > MaxBatch) throw new ValidationException("readings", $"Send at most {MaxBatch} readings in one call.");
        var results = new List<ReadingResult>();
        foreach (var item in items)
        {
            if (item.MeterId is not { } meterId)
            {
                results.Add(Rejected(null, item.SourceRef, RejectCodes.Validation, "The meter id is required."));
                continue;
            }

            try
            {
                var (meter, asset) = await access.MeterAsync(meterId, ct, forUpdate: true);
                await access.EnsureAsync(Actions.Create, asset, "You do not have permission to record readings at this site.", ct);
                results.Add(await SubmitAsync(meter, asset, item.Value, item.ObservedAt, item.SourceRef, null, item.ClientTime, item.DeviceId, MeterSources.Api, null, ct));
            }
            catch (DomainException ex)
            {
                results.Add(Rejected(meterId, item.SourceRef, CodeOf(ex), ex is ValidationException v ? string.Join(" ", v.Errors.SelectMany(e => e.Value)) : ex.Message));
            }
        }

        return new BatchResult(results.Count(r => r.Outcome == ReadingOutcomes.Accepted), results.Count(r => r.Outcome == ReadingOutcomes.Duplicate),
            results.Count(r => r.Outcome == ReadingOutcomes.Rejected), results);
    }

    /// <summary>
    /// The one submission path (manual, API, CSV). The meter row is locked by the caller. Throws a domain exception for a
    /// refused reading before anything is written; returns accepted or duplicate.
    /// </summary>
    public async Task<ReadingResult> SubmitAsync(Meter meter, MeterAsset asset, decimal? value, DateTimeOffset? observedAt, string? sourceRef, string? note,
        DateTimeOffset? clientTime, string? deviceId, string source, Guid? importBatchId, CancellationToken ct, Guid? clientId = null)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        // Run 8 MR8-10 (D10): an optional client UUIDv7 id on the reading row; the SourceRef dedupe below stays the first defence
        if (clientId is { } cid0 && !Ids.IsVersion7(cid0)) throw new CodedException(422, "invalid_id", "The id must be a version 7 UUID.");
        var now = clock.UtcNow;
        var errors = new Dictionary<string, string[]>();
        if (value is null) errors["value"] = ["Enter the reading."];
        if (observedAt is null && source != MeterSources.Manual) errors["observedAt"] = ["The observed time is required."];
        var key = string.IsNullOrWhiteSpace(sourceRef) ? null : sourceRef.Trim();
        if (key is null && source != MeterSources.Manual) errors["sourceRef"] = ["The source reference (idempotency key) is required."];
        else if (key is { Length: > 180 }) errors["sourceRef"] = ["Keep the source reference to 180 characters."];
        var cleanNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (cleanNote is { Length: > 500 }) errors["note"] = ["Keep the note to 500 characters."];
        var device = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId.Trim();
        if (device is { Length: > 100 }) errors["deviceId"] = ["Keep the device id to 100 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);

        // PostgreSQL keeps microseconds: compare and store at that precision so a replay of the same payload matches
        var observed = Micro((observedAt ?? now).ToUniversalTime());
        key ??= $"manual:{Ids.New()}";

        // idempotency first: a replay answers the original even when the meter has since been retired
        var existing = await db.Set<MeterReading>().Where(r => r.MeterId == meter.Id && r.SourceRef == key).OrderBy(r => r.ReceivedAt).FirstOrDefaultAsync(ct);
        if (existing is not null)
        {
            if (existing.Value == value!.Value && existing.ObservedAt == observed) return await ResultAsync(existing, ReadingOutcomes.Duplicate, false, ct);
            throw new ConflictException("A reading with this source reference already exists with a different value or time.");
        }

        // Run 8 MR8-10: the same client id with the same payload replays the original; anything else is 422 (spec 2.5)
        if (clientId is { } cid && await db.Set<MeterReading>().SingleOrDefaultAsync(r => r.Id == cid, ct) is { } priorById)
        {
            // review fix R1a-5: an omitted observedAt is not part of the payload (it defaults to receipt time), like the other client-id routes
            if (priorById.MeterId == meter.Id && priorById.Value == value!.Value && (observedAt is null || (priorById.ObservedAt - observed).Duration() < TimeSpan.FromMilliseconds(1)))
            {
                return await ResultAsync(priorById, ReadingOutcomes.Duplicate, false, ct);
            }

            throw new CodedException(422, "client_id_conflict", "This id was already used for a different reading.");
        }

        if (meter.Status == MeterStatuses.Retired) throw new ConflictException("This meter is retired and takes no readings.");
        if (!asset.Live) throw new ConflictException("This asset is retired or disposed; its meters take no readings.");
        var tolerance = await FutureToleranceSecondsAsync(ct);
        if (observed > now.AddSeconds(tolerance))
        {
            throw new ValidationException("observedAt", "The observed time is in the future beyond the clock tolerance. Check the device clock; the reading was not stored.");
        }

        var v = value!.Value;
        if (meter.Kind == MeterKinds.Cumulative && v < 0) throw new ValidationException("value", "A cumulative reading cannot be negative.");
        if (meter.RolloverValue is { } rv && v >= rv) throw new ValidationException("value", $"The reading must be below the rollover value of {ReadingRules.Format(rv)}.");
        if (Math.Abs(v) >= 100_000_000_000_000m) throw new ValidationException("value", "The reading is too large.");

        var epoch = await EpochForAsync(meter.Id, observed, ct);
        if (epoch.EpochNo == 1 && observed < epoch.StartedAt)
        {
            // the first epoch covers the meter's whole history before its first replacement or rollover: a back-filled
            // reading (CSV of last year's hours) moves its start back, so epochs always begin at or before their readings
            epoch.StartedAt = observed;
            await db.SaveChangesAsync(ct);
        }

        var (pred, succ, same) = await NeighboursAsync(meter.Id, epoch.Id, observed, null, ct);
        var verdict = ReadingRules.Classify(meter.Kind, v, meter.RolloverValue, pred, succ, same);
        var rollover = false;
        if (verdict.Class == ReadingClass.Rollover)
        {
            if (epoch.EndedAt is null && observed > epoch.StartedAt)
            {
                epoch = await StartEpochAsync(meter, epoch, observed, "rollover", ReadingRules.NextOffset(ResolveReasons.Rollover, epoch.StartingOffset, pred!.Value, v, meter.RolloverValue), ct);
                rollover = true;
            }
            else
            {
                verdict = new ReadingVerdict(ReadingClass.Decrease, null, $"Lower than the previous reading of {ReadingRules.Format(pred!.Value)}.");
            }
        }

        var flags = verdict.Flags.ToList();
        // PMS-20 AC5 (K75): a normal cumulative rise far above the recent average is stored flagged outlier and waits for a reason
        var outlier = verdict.Class == ReadingClass.Normal && !rollover && meter.Kind == MeterKinds.Cumulative && pred is not null
            ? await OutlierReasonAsync(meter.Id, epoch.Id, observed, v, ct)
            : null;
        if (outlier is not null) flags.Add(ReadingFlags.Outlier);
        if (observed > now) flags.Add(ReadingFlags.FutureTime);
        var reading = new MeterReading
        {
            OrgId = orgId, Id = clientId ?? Ids.New(), MeterId = meter.Id, MeterEpochId = epoch.Id, Value = v, ObservedAt = observed, ReceivedAt = now, Source = source,
            SourceRef = key, Flags = [.. flags], FlagReason = rollover ? "Rollover detected" : outlier, ClientTime = clientTime, DeviceId = device, ImportBatchId = importBatchId,
        };
        db.Add(reading);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } && clientId is not null)
        {
            // Run 8 MR8-10: the same client id arrived twice at once; the first one won the primary key
            throw new CodedException(422, "client_id_conflict", "This id was already used for a different reading.");
        }
        if (verdict.Class is ReadingClass.Decrease or ReadingClass.Conflict)
        {
            await RecordDataQualityAsync(meter, asset, reading, verdict, ct);
        }

        // Run 4 R5 (K85b): an outlier raises one meter_outlier data-quality item on the asset, like meter_decrease (resolved with its readings)
        if (outlier is not null) await RecordDataQualityAsync(meter, asset, reading, verdict with { Explanation = outlier }, ct, OutlierDataQualityKind);

        await audit.WriteAsync(new AuditEntry("meter_reading.recorded", RecordType, reading.Id, null, new
        {
            meter_id = meter.Id, asset_id = asset.Id, reading.Value, observed_at = reading.ObservedAt, received_at = reading.ReceivedAt, reading.Source, source_ref = reading.SourceRef,
            reading.Flags, epoch_no = epoch.EpochNo, rollover, explanation = verdict.Explanation ?? outlier, client_time = clientTime, import_batch_id = importBatchId,
        }, cleanNote, asset.SiteId), ct);
        return await ResultAsync(reading, ReadingOutcomes.Accepted, rollover, ct);
    }

    // ---------------------------------------------------------------- reasons and corrections

    /// <summary>
    /// Give a reason for a flagged reading (AST-22 S2). Correction writes a superseding reading with the corrected value.
    /// Rollover and replaced apply to the latest reading of the current epoch only: a new epoch starts at its observed
    /// time (reason rollover or replacement) and a superseding copy is counted there, so total life continues.
    /// </summary>
    public async Task<ReadingResult> ResolveAsync(Guid readingId, ResolveReading req, CancellationToken ct = default)
    {
        var (reading, meter, asset) = await LoadForChangeAsync(readingId, ct);
        if (!reading.Flags.Any(ReadingFlags.Blocking.Contains)) throw new ConflictException("This reading is not flagged; it needs no reason. Use Correct reading to change it.");
        if (req.Reason is null || !ResolveReasons.All.Contains(req.Reason)) throw new ValidationException("reason", "Choose rollover, replaced or correction.");
        var note = CleanNote(req.Note, "note", required: false);
        if (req.Reason == ResolveReasons.Correction)
        {
            if (req.CorrectedValue is not { } corrected) throw new ValidationException("correctedValue", "Enter the corrected value.");
            return await SupersedeAsync(reading, meter, asset, corrected, ResolveReasons.Correction, note, "meter_reading.resolved", ct);
        }

        if (!reading.Flags.Contains(ReadingFlags.Decrease)) throw new ConflictException("Only a decrease can be explained by a rollover or a replaced meter. Correct the reading instead.");
        var epoch = await db.Set<MeterEpoch>().SingleAsync(e => e.Id == reading.MeterEpochId, ct);
        var later = await Counted(meter.Id).AnyAsync(r => r.MeterEpochId == epoch.Id && r.ObservedAt > reading.ObservedAt, ct);
        if (epoch.EndedAt is not null || later || reading.ObservedAt <= epoch.StartedAt)
        {
            throw new ConflictException("Only the latest reading of the current epoch can start a new epoch. Correct this reading instead.");
        }

        var (pred, _, _) = await NeighboursAsync(meter.Id, epoch.Id, reading.ObservedAt, reading.Id, ct);
        var reason = req.Reason == ResolveReasons.Rollover ? "rollover" : "replacement";
        var offset = ReadingRules.NextOffset(req.Reason, epoch.StartingOffset, pred?.Value ?? 0m, reading.Value, meter.RolloverValue);
        var next = await StartEpochAsync(meter, epoch, reading.ObservedAt, reason, offset, ct);
        var copy = NewSuperseding(reading, next.Id, reading.Value, [], $"{Label(req.Reason)}{(note is null ? string.Empty : ": " + note)}");
        db.Add(copy);
        await db.SaveChangesAsync(ct);
        await ResolveDataQualityIfClearAsync(asset, ct);
        await audit.WriteAsync(new AuditEntry("meter_reading.resolved", RecordType, reading.Id,
            new { reading.Flags, epoch_no = epoch.EpochNo },
            new { reason = req.Reason, superseded_by = copy.Id, epoch_no = next.EpochNo, epoch_reason = reason, starting_offset = offset, meter_id = meter.Id },
            note ?? Label(req.Reason), asset.SiteId), ct);
        return await ResultAsync(copy, ReadingOutcomes.Accepted, req.Reason == ResolveReasons.Rollover, ct);
    }

    /// <summary>Correct any counted or flagged reading (PLT-34 AC6): a superseding row; the original remains, with audit.</summary>
    public async Task<ReadingResult> CorrectAsync(Guid readingId, CorrectReading req, CancellationToken ct = default)
    {
        var (reading, meter, asset) = await LoadForChangeAsync(readingId, ct);
        if (req.Value is not { } value) throw new ValidationException("value", "Enter the corrected value.");
        var note = CleanNote(req.Note, "note", required: true);
        return await SupersedeAsync(reading, meter, asset, value, ResolveReasons.Correction, note, "meter_reading.corrected", ct);
    }

    private async Task<ReadingResult> SupersedeAsync(MeterReading original, Meter meter, MeterAsset asset, decimal value, string reason, string? note, string action, CancellationToken ct)
    {
        if (meter.Kind == MeterKinds.Cumulative && value < 0) throw new ValidationException(Field(action), "A cumulative reading cannot be negative.");
        if (meter.RolloverValue is { } rv && value >= rv) throw new ValidationException(Field(action), $"The reading must be below the rollover value of {ReadingRules.Format(rv)}.");
        var (pred, succ, same) = await NeighboursAsync(meter.Id, original.MeterEpochId, original.ObservedAt, original.Id, ct);
        var verdict = ReadingRules.Classify(meter.Kind, value, null, pred, succ, same); // a corrected value is never read as a wrap
        var flags = verdict.Flags.ToList();
        if (original.Flags.Contains(ReadingFlags.FutureTime)) flags.Add(ReadingFlags.FutureTime);
        var copy = NewSuperseding(original, original.MeterEpochId, value, flags, $"{Label(reason)}{(note is null ? string.Empty : ": " + note)}");
        db.Add(copy);
        await db.SaveChangesAsync(ct);
        if (verdict.Class is ReadingClass.Decrease or ReadingClass.Conflict) await RecordDataQualityAsync(meter, asset, copy, verdict, ct);
        else await ResolveDataQualityIfClearAsync(asset, ct);
        await audit.WriteAsync(new AuditEntry(action, RecordType, original.Id,
            new { original.Value, original.Flags },
            new { superseded_by = copy.Id, copy.Value, copy.Flags, meter_id = meter.Id, explanation = verdict.Explanation },
            note ?? Label(reason), asset.SiteId), ct);
        return await ResultAsync(copy, ReadingOutcomes.Accepted, false, ct);
    }

    private async Task<(MeterReading Reading, Meter Meter, MeterAsset Asset)> LoadForChangeAsync(Guid readingId, CancellationToken ct)
    {
        var meterId = await db.Set<MeterReading>().Where(r => r.Id == readingId).Select(r => (Guid?)r.MeterId).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Reading");
        Meter meter;
        MeterAsset asset;
        try
        {
            (meter, asset) = await access.MeterAsync(meterId, ct, forUpdate: true);
        }
        catch (NotFoundException)
        {
            throw new NotFoundException("Reading");
        }

        await access.EnsureAsync(Actions.Edit, asset, "You do not have permission to change readings at this site.", ct);
        if (meter.Status == MeterStatuses.Retired) throw new ConflictException("This meter is retired; its readings cannot be changed.");
        var reading = await db.Set<MeterReading>().SingleAsync(r => r.Id == readingId, ct);
        if (await db.Set<MeterReading>().AnyAsync(s => s.SupersedesReadingId == readingId, ct)) throw new ConflictException("This reading has already been superseded. Change the newer reading instead.");
        return (reading, meter, asset);
    }

    private MeterReading NewSuperseding(MeterReading original, Guid epochId, decimal value, IEnumerable<string> flags, string reason)
    {
        var id = Ids.New();
        var suffix = $"#s{id.ToString("N")[..12]}";
        var key = original.SourceRef.Length + suffix.Length <= 200 ? original.SourceRef + suffix : $"supersede:{id}";
        return new MeterReading
        {
            OrgId = original.OrgId, Id = id, MeterId = original.MeterId, MeterEpochId = epochId, Value = value, ObservedAt = original.ObservedAt, ReceivedAt = clock.UtcNow,
            Source = original.Source, SourceRef = key, Flags = [.. flags], FlagReason = reason.Length > 500 ? reason[..500] : reason, SupersedesReadingId = original.Id,
            ClientTime = original.ClientTime, DeviceId = original.DeviceId,
        };
    }

    // ---------------------------------------------------------------- reads used by the meter screens

    /// <summary>Counted readings: not superseded and not flagged decrease, conflict or outlier (K75).</summary>
    internal IQueryable<MeterReading> Counted(Guid meterId) =>
        db.Set<MeterReading>().Where(r => r.MeterId == meterId
            && !r.Flags.Contains(ReadingFlags.Decrease) && !r.Flags.Contains(ReadingFlags.Conflict) && !r.Flags.Contains(ReadingFlags.Outlier)
            && !db.Set<MeterReading>().Any(s => s.SupersedesReadingId == r.Id));

    /// <summary>The current reading: the latest observed counted reading (AST-22 S4), with its total-life value.</summary>
    public async Task<CurrentReading?> CurrentAsync(Guid meterId, CancellationToken ct = default)
    {
        var row = await (from r in Counted(meterId)
                         join e in db.Set<MeterEpoch>() on r.MeterEpochId equals e.Id
                         orderby r.ObservedAt descending, r.ReceivedAt descending
                         select new { r.Id, r.Value, e.StartingOffset, r.ObservedAt, r.Source }).FirstOrDefaultAsync(ct);
        return row is null ? null : new CurrentReading(row.Id, row.Value, row.StartingOffset + row.Value, row.ObservedAt, row.Source);
    }

    /// <summary>Flagged readings still waiting for a reason (not superseded).</summary>
    public async Task<List<Neighbour>> NeedsReasonAsync(Guid meterId, CancellationToken ct = default) =>
        await db.Set<MeterReading>().Where(r => r.MeterId == meterId
                && (r.Flags.Contains(ReadingFlags.Decrease) || r.Flags.Contains(ReadingFlags.Conflict) || r.Flags.Contains(ReadingFlags.Outlier))
                && !db.Set<MeterReading>().Any(s => s.SupersedesReadingId == r.Id))
            .OrderByDescending(r => r.ObservedAt).Select(r => new Neighbour(r.Id, r.Value, r.ObservedAt)).ToListAsync(ct);

    internal async Task<Neighbour?> LatestCountedAsync(Guid meterId, Guid epochId, CancellationToken ct) =>
        await Counted(meterId).Where(r => r.MeterEpochId == epochId).OrderByDescending(r => r.ObservedAt).ThenByDescending(r => r.ReceivedAt)
            .Select(r => new Neighbour(r.Id, r.Value, r.ObservedAt)).FirstOrDefaultAsync(ct);

    /// <summary>The epoch an observed time falls in: the latest epoch started at or before it; earlier backfill goes to the first epoch.</summary>
    private async Task<MeterEpoch> EpochForAsync(Guid meterId, DateTimeOffset observed, CancellationToken ct) =>
        await db.Set<MeterEpoch>().Where(e => e.MeterId == meterId && e.StartedAt <= observed).OrderByDescending(e => e.EpochNo).FirstOrDefaultAsync(ct)
        ?? await db.Set<MeterEpoch>().Where(e => e.MeterId == meterId).OrderBy(e => e.EpochNo).FirstAsync(ct);

    private async Task<(Neighbour? Pred, Neighbour? Succ, Neighbour? Same)> NeighboursAsync(Guid meterId, Guid epochId, DateTimeOffset observed, Guid? except, CancellationToken ct)
    {
        var inEpoch = Counted(meterId).Where(r => r.MeterEpochId == epochId && r.Id != except);
        var pred = await inEpoch.Where(r => r.ObservedAt < observed).OrderByDescending(r => r.ObservedAt).ThenByDescending(r => r.ReceivedAt)
            .Select(r => new Neighbour(r.Id, r.Value, r.ObservedAt)).FirstOrDefaultAsync(ct);
        var succ = await inEpoch.Where(r => r.ObservedAt > observed).OrderBy(r => r.ObservedAt).ThenBy(r => r.ReceivedAt)
            .Select(r => new Neighbour(r.Id, r.Value, r.ObservedAt)).FirstOrDefaultAsync(ct);
        var same = await inEpoch.Where(r => r.ObservedAt == observed).OrderByDescending(r => r.ReceivedAt)
            .Select(r => new Neighbour(r.Id, r.Value, r.ObservedAt)).FirstOrDefaultAsync(ct);
        return (pred, succ, same);
    }

    private async Task<MeterEpoch> StartEpochAsync(Meter meter, MeterEpoch current, DateTimeOffset at, string reason, decimal offset, CancellationToken ct)
    {
        current.EndedAt = at;
        meter.CurrentEpochNo = current.EpochNo + 1;
        await db.SaveChangesAsync(ct);
        var next = new MeterEpoch
        {
            OrgId = meter.OrgId, Id = Ids.New(), MeterId = meter.Id, EpochNo = current.EpochNo + 1, StartingOffset = offset, StartedAt = at, Reason = reason,
        };
        db.Add(next);
        await db.SaveChangesAsync(ct);
        return next;
    }

    // ---------------------------------------------------------------- data quality (RPT-18 owns the list; kind meter_decrease)

    private async Task RecordDataQualityAsync(Meter meter, MeterAsset asset, MeterReading reading, ReadingVerdict verdict, CancellationToken ct, string kind = DataQualityKind)
    {
        // one live item per kind and subject (uq_data_quality_item_live): the asset's item stands for all its flagged readings
        if (await db.Set<DataQualityItem>().AnyAsync(d => d.Kind == kind && d.SubjectType == "asset" && d.SubjectId == asset.Id && d.Status != "resolved", ct)) return;
        db.Add(new DataQualityItem
        {
            OrgId = meter.OrgId, Id = Ids.New(), Kind = kind, SubjectType = "asset", SubjectId = asset.Id, DetectedAt = clock.UtcNow, DetectedByKind = "rule",
            Detail = JsonSerializer.Serialize(new { source = "Meter reading", meter_id = meter.Id, meter_name = meter.Name, reading_id = reading.Id, value = reading.Value, flags = reading.Flags, explanation = verdict.Explanation }),
            Status = "open",
        });
        await db.SaveChangesAsync(ct);
    }

    private async Task ResolveDataQualityIfClearAsync(MeterAsset asset, CancellationToken ct)
    {
        var meterIds = db.Set<Meter>().Where(m => m.AssetId == asset.Id).Select(m => m.Id);
        // Run 7 CO-R7-16 (RV-d): an Outlier reading no longer holds the decrease item open; each item follows its own readings
        var waiting = await db.Set<MeterReading>().AnyAsync(r => meterIds.Contains(r.MeterId)
            && (r.Flags.Contains(ReadingFlags.Decrease) || r.Flags.Contains(ReadingFlags.Conflict))
            && !db.Set<MeterReading>().Any(s => s.SupersedesReadingId == r.Id), ct);
        // Run 4 R5 (K85b): the outlier item follows its own readings (a decrease still waiting does not hold it open, and the other way round)
        var outliersWaiting = await db.Set<MeterReading>().AnyAsync(r => meterIds.Contains(r.MeterId) && r.Flags.Contains(ReadingFlags.Outlier)
            && !db.Set<MeterReading>().Any(s => s.SupersedesReadingId == r.Id), ct);
        if (!outliersWaiting) await ResolveItemsAsync(asset, OutlierDataQualityKind, ct);
        if (waiting) return;
        await ResolveItemsAsync(asset, DataQualityKind, ct);
    }

    private async Task ResolveItemsAsync(MeterAsset asset, string kind, CancellationToken ct)
    {
        var items = await db.Set<DataQualityItem>().Where(d => d.Kind == kind && d.SubjectType == "asset" && d.SubjectId == asset.Id && d.Status != "resolved").ToListAsync(ct);
        foreach (var i in items)
        {
            i.Status = "resolved";
            i.StatusReason = "Every flagged meter reading on this asset has a reason.";
            i.ResolvedAt = clock.UtcNow;
        }

        if (items.Count > 0) await db.SaveChangesAsync(ct);
    }

    // ---------------------------------------------------------------- results

    private async Task<ReadingResult> ResultAsync(MeterReading r, string outcome, bool rollover, CancellationToken ct)
    {
        var current = await CurrentAsync(r.MeterId, ct);
        return new ReadingResult(outcome, r.Id, r.MeterId, r.SourceRef, r.Flags, current?.Id == r.Id, rollover, null, null);
    }

    private static ReadingResult Rejected(Guid? meterId, string? sourceRef, string code, string message) =>
        new(ReadingOutcomes.Rejected, null, meterId, sourceRef, [], false, false, code, message);

    public static string CodeOf(DomainException ex) => ex switch
    {
        NotFoundException => RejectCodes.NotFound,
        ForbiddenException => RejectCodes.Forbidden,
        ValidationException v when v.Errors.ContainsKey("observedAt") && v.Errors["observedAt"].Any(m => m.Contains("future", StringComparison.Ordinal)) => RejectCodes.FutureTime,
        ValidationException => RejectCodes.Validation,
        ConflictException c when c.Message.Contains("source reference", StringComparison.Ordinal) => RejectCodes.KeyConflict,
        ConflictException c when c.Message.Contains("retired", StringComparison.Ordinal) => RejectCodes.Retired,
        _ => RejectCodes.Validation,
    };

    private static DateTimeOffset Micro(DateTimeOffset t) => new(t.Ticks - (t.Ticks % 10), t.Offset);

    private static string Field(string action) => action == "meter_reading.corrected" ? "value" : "correctedValue";

    private static string Label(string reason) => reason switch
    {
        ResolveReasons.Rollover => "Rollover",
        ResolveReasons.Replaced => "Meter replaced",
        _ => "Correction",
    };

    private static string? CleanNote(string? note, string field, bool required)
    {
        var n = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (n is null && required) throw new ValidationException(field, "Give a reason for the correction.");
        if (n is { Length: > 450 }) throw new ValidationException(field, "Keep the note to 450 characters.");
        return n;
    }
}
