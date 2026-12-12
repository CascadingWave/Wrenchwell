using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

/// <summary>A tolerance comparison judged by the registered calculation (FDA-27): the mode, the entered value, the span, the exact limits, the runs and their verdicts.</summary>
internal sealed record JudgedPoint(string Mode, decimal Input, decimal? Span, decimal FoundLimit, decimal? LeftLimit, Guid FoundRunId, Guid? LeftRunId, bool FoundIn, bool? LeftIn);

/// <summary>The validated calibration record extension of a profile site (FDA-26).</summary>
internal sealed record ValidExtension(string RecordKind, DateTimeOffset? OccurredAt, bool LateEntry, string? LateReason, Guid? ProcedureDocumentRevisionId, string? ProcedureText,
    Guid? StandardAssetId, DateOnly? StandardCertExpiry, string? EnvironmentText, bool? AdjustmentMade, string? CorrectionReason, Guid? SourceWorkOrderId, string ProfileCode,
    string ProfileVersion);

/// <summary>GET /inventory/calibration/profile (spec Pack D R6 4.9): the rounding set of the profile.</summary>
public sealed record CalibrationRoundingSetView(string Code, string? Status, DateOnly? EffectiveFrom, string? CompareRounding, string? RoundingScale);

/// <summary>GET /inventory/calibration/profile (spec Pack D R6 4.9): what the record form shows or hides (the server still enforces).</summary>
public sealed record CalibrationProfileView(bool Applies, string? ProfileCode, string? Version, IReadOnlyList<string> Kinds, IReadOnlyDictionary<string, IReadOnlyList<string>> RequiredFields,
    bool EnvironmentRequired, IReadOnlyList<string> ToleranceModes, CalibrationRoundingSetView? RoundingSet, bool ReturnRequiresPass);

/// <summary>
/// Run 15 R6 (Pack D Food F2: FDA-24 to FDA-28; spec Pack D R6 3.3 to 4.10; PD26; F1684, F1685): the calibration record extension. Applies only
/// where CalibrationProfileReads finds a profile at the instrument's site (the generic content key calibration_profile; no pack is named here);
/// elsewhere every rule of the record stays as before (PD1). A point's verdict is never computed here: the registered calculation
/// tolerance_compare v1 judges the as-found and the as-left (deterministic, exact compare, formula text stored with the run) and the point stores
/// the runs' limits, ids and booleans, which the database re-checks (M276). The late entry is judged against the server clock at save (F1685).
/// </summary>
public sealed partial class CalibrationService
{
    private const string ToleranceCalculation = "tolerance_compare";
    private const int ToleranceCalculationVersion = 1;
    private const string SkewKey = "clock.skew_tolerance_seconds"; // the rule the calculation runner reads for a future instant (spec O2)
    private const int ShortTextMax = 300;
    private const int ReasonMin = 3;
    private const int ReasonMax = 500;
    private const int PercentDecimals = 4;
    private const decimal PercentMax = 100m;
    private const string FieldOccurredAt = "occurred_at";
    private const string FieldProcedure = "procedure";
    private const string FieldStandard = "reference_standard";
    private const string FieldAdjustment = "adjustment_choice";
    private const string FieldAsLeft = "as_left";
    private const string FieldEnvironment = "environment";
    private const string NoParameterSetText = "The calibration tolerance rule has not been approved yet. An administrator approves it under Calculations.";

    // ------------------------------------------------------------------ CL1/CL2 at a profile site

    private async Task<ValidInput> ValidateProfileAsync(CalibrationBody body, Asset asset, InventoryR4Support.SiteFacts site, Guid? self, CalibrationProfileReads.Profile profile,
        DateTimeOffset recordedAt, CalibrationRecord? existing, CancellationToken ct)
    {
        var ext = body.Extension ?? new CalibrationExtensionBody(null, null, null, null, null, null, null, null, null, null, null);
        var now = clock.UtcNow;
        var rules = new RuleLookup(db, clock);

        // kind (immutable after the first save)
        var kind = Clean(ext.RecordKind) ?? existing?.RecordKind ?? Run15R6Values.KindCalibration;
        if (existing is not null && kind != existing.RecordKind) throw new ValidationException("extension.recordKind", "The kind of a saved record cannot change; record a new one.");
        if (!profile.Kinds.Contains(kind, StringComparer.Ordinal))
            throw new CodedException(UnprocessableStatus, CalibrationR6Codes.KindNotInProfile, $"Choose a record kind of the calibration profile: {string.Join(", ", profile.Kinds)}.");

        // occurred at: never in the future beyond the clock tolerance; the performed date is its site-local date
        var occurred = ext.OccurredAt?.ToUniversalTime();
        if (occurred is { } future && future > now.AddSeconds(await rules.IntAsync(RuleSets.Security, SkewKey, ct)))
            throw new CodedException(UnprocessableStatus, CalibrationR6Codes.OccurredAtInFuture, "The time the work was done cannot be in the future.", Field("extension.occurredAt", "The time cannot be in the future."));
        DateOnly performedOn;
        if (occurred is { } at)
        {
            performedOn = SiteDateMath.ToSiteLocalDate(at, site.TimeZone);
            if (body.PerformedOn is { } sent && sent != performedOn)
                throw new CodedException(UnprocessableStatus, CalibrationR6Codes.PerformedOnMismatch, $"The calibration date is the site's date of the time it was done ({performedOn:yyyy-MM-dd}).",
                    Field("performedOn", $"Use {performedOn:yyyy-MM-dd}."));
        }
        else performedOn = body.PerformedOn ?? throw new ValidationException("performedOn", "Enter the date of the calibration.");
        if (performedOn > support.TodayAt(site)) throw new CodedException(UnprocessableStatus, InventoryR4Errors.PerformedOnInFuture, "The calibration date cannot be in the future.");

        // late entry (F1685): against the server's recorded-at, never a client field
        var margin = await rules.IntAsync(RuleSets.WorkOrderTimestamps, RuleSets.WorkOrderLateMarginMinutes, ct);
        var late = occurred is { } o && recordedAt - o > TimeSpan.FromMinutes(margin);
        var lateReason = Clean(ext.LateReason);
        if (late && (lateReason is null || lateReason.Length < ReasonMin))
            throw new CodedException(UnprocessableStatus, CalibrationR6Codes.LateReasonRequired, $"This calibration is recorded more than {margin} minutes after it was done. Say why it is entered late.",
                Field("extension.lateReason", $"Give the reason in {ReasonMin} to {ReasonMax} characters."));
        if (lateReason is { Length: > ReasonMax }) throw new ValidationException("extension.lateReason", $"Keep the reason to {ReasonMax} characters.");
        if (!late) lateReason = null;

        // method, reference standard, environment
        // Run 16 R5 (FX16-44, RS-R5-5, conservative): an APPROVED revision of a document the caller may see; hidden, absent, draft, superseded and
        // another organization's revisions answer the same 422 and the same text (no existence leak)
        // OR25: only a NEW or CHANGED revision is checked; a draft keeps its stored revision even after it was superseded or hidden (never re-checked)
        if (ext.ProcedureDocumentRevisionId is { } rev && rev != existing?.ProcedureDocumentRevisionId && !await revisions.IsVisibleApprovedAsync(rev, ct))
            throw new CodedException(UnprocessableStatus, CalibrationR6Codes.ProcedureRevisionInvalid, "Choose an approved revision of a document you can see.",
                Field("extension.procedureDocumentRevisionId", "Choose an approved revision of a document you can see."));
        var procedure = Clean(ext.ProcedureText);
        if (procedure is { Length: > ShortTextMax }) throw new ValidationException("extension.procedureText", $"Keep the method reference to {ShortTextMax} characters.");
        Asset? standardAsset = null;
        if (ext.StandardAssetId is { } std)
        {
            standardAsset = await db.Set<Asset>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == std, ct);
            if (standardAsset is not { MeasuringInstrument: true })
                throw new CodedException(UnprocessableStatus, CalibrationR6Codes.StandardNotAnInstrument, "Choose a measuring instrument of this organization as the reference standard.",
                    Field("extension.standardAssetId", "Choose a measuring instrument."));
        }

        var environment = Clean(ext.EnvironmentText);
        if (environment is { Length: > ShortTextMax }) throw new ValidationException("extension.environmentText", $"Keep the environment to {ShortTextMax} characters.");

        // the calibration job: an order of the organization; a PM cycle order must be this instrument's and kind's (422 pm_cycle_not_for_instrument)
        var job = ext.SourceWorkOrderId ?? existing?.SourceWorkOrderId;
        if (existing is not null && ext.SourceWorkOrderId is { } changed && changed != existing.SourceWorkOrderId)
            throw new ValidationException("extension.sourceWorkOrderId", "The calibration job of a saved record cannot change; record a new one.");
        if (job is { } wo)
        {
            if (!await db.Set<WorkOrder>().AsNoTracking().AnyAsync(w => w.Id == wo, ct)) throw new NotFoundException("Work order");
            await pmCompletion.EnsureCycleForInstrumentAsync(asset.Id, kind, wo, ct);
            procedure ??= await (from c in db.Set<PmCycle>().AsNoTracking()
                                 join p in db.Set<PmSchedule>().AsNoTracking() on c.PmScheduleId equals p.Id
                                 where c.WorkOrderId == wo
                                 select p.ProcedureRevision).FirstOrDefaultAsync(ct); // the PM's method revision is the default
        }

        // correction: a superseding record names its reason (RC5)
        var corrects = existing?.CorrectsRecordId ?? body.CorrectsRecordId;
        var correctionReason = Clean(ext.CorrectionReason);
        if (corrects is not null && (correctionReason is null || correctionReason.Length < ReasonMin))
            throw new CodedException(UnprocessableStatus, CalibrationR6Codes.CorrectionReasonRequired, "Say why this record corrects the earlier one.",
                Field("extension.correctionReason", $"Give the reason in {ReasonMin} to {ReasonMax} characters."));
        if (correctionReason is { Length: > ReasonMax }) throw new ValidationException("extension.correctionReason", $"Keep the reason to {ReasonMax} characters.");
        if (corrects is null) correctionReason = null;

        // the points: a mode, the entered tolerance, the readings (scale 6); the verdict is the calculation's
        var points = body.Points ?? [];
        if (points.Count == 0) throw new CodedException(UnprocessableStatus, InventoryR4Errors.PointRequired, "Add at least one measurement point.");
        var leftRequired = kind == Run15R6Values.KindCalibration && profile.RequiredFields(kind).Contains(FieldAsLeft);
        var drafts = new List<(decimal Nominal, string Unit, decimal Found, decimal? Left, string Mode, decimal Input, decimal? Span)>();
        var errors = new Dictionary<string, string[]>();
        for (var i = 0; i < points.Count; i++)
        {
            var p = points[i];
            var mode = Clean(p.ToleranceMode);
            if (mode is null)
                throw new CodedException(UnprocessableStatus, CalibrationR6Codes.ToleranceModeRequired, $"Choose how the tolerance of point {i + 1} is given: absolute, percent of reading or percent of span.",
                    Field($"points[{i}].toleranceMode", "Choose the tolerance mode."));
            if (!profile.ToleranceModes.Contains(mode, StringComparer.Ordinal)) throw new ValidationException($"points[{i}].toleranceMode", "Choose absolute, percent of reading or percent of span.");
            if (Clean(p.ToleranceValue) is not { } raw || !decimal.TryParse(raw, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var input)
                || !StockMath.FitsScale(input, PointScale))
                throw new CodedException(UnprocessableStatus, CalibrationR6Codes.ToleranceInputInvalid, $"Enter the tolerance of point {i + 1} as a number with at most {PointScale} decimals.",
                    Field($"points[{i}].toleranceValue", "Enter the tolerance."));
            if (input < 0) throw new ValidationException($"points[{i}].toleranceValue", "A tolerance cannot be negative.");
            if (mode != Run15R6Values.ModeAbsolute && input > PercentMax) throw new ValidationException($"points[{i}].toleranceValue", "A percentage tolerance is at most 100.");
            if (mode != Run15R6Values.ModeAbsolute && decimal.Round(input, PercentDecimals) != input)
                throw new ValidationException($"points[{i}].toleranceValue", $"A percentage tolerance takes at most {PercentDecimals} decimals.");
            decimal? span = null;
            if (mode == Run15R6Values.ModePercentOfSpan)
            {
                if (p.Span is not { } s || s <= 0) throw new ValidationException($"points[{i}].span", "Enter the span of the instrument (greater than 0) for a percent-of-span tolerance.");
                span = s;
            }

            if (p.NominalValue is null) errors[$"points[{i}].nominalValue"] = ["Enter the nominal value."];
            if (p.AsFoundValue is null) errors[$"points[{i}].asFoundValue"] = ["Enter the as-found value."];
            if (leftRequired && p.AsLeftValue is null) errors[$"points[{i}].asLeftValue"] = ["Enter the as-left value (the calibration profile asks for it)."];
            var unit = p.Unit?.Trim();
            if (unit is null || unit.Length is < 1 or > 20) errors[$"points[{i}].unit"] = ["Enter the unit (1 to 20 characters)."];
            foreach (var v in new[] { p.NominalValue, p.AsFoundValue, p.AsLeftValue, span })
                if (v is { } x && !StockMath.FitsScale(x, PointScale))
                    throw new CodedException(UnprocessableStatus, InventoryErrors.ScaleExceeded, $"Measured values take at most {PointScale} decimals (point {i + 1}).");
            if (errors.Count == 0) drafts.Add((p.NominalValue!.Value, unit!, p.AsFoundValue!.Value, p.AsLeftValue, mode, input, span));
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        if (ext.AdjustmentMade is false && drafts.Any(d => d.Left is { } l && l != d.Found))
            throw new CodedException(UnprocessableStatus, CalibrationR6Codes.AdjustmentMismatch, "An as-left reading differs from its as-found reading, so the instrument was adjusted: answer adjusted yes.");
        if (ext.AdjustmentMade is true && drafts.All(d => d.Left is null))
            throw new CodedException(UnprocessableStatus, CalibrationR6Codes.AdjustmentMismatch, "Adjusted yes needs the as-left reading of the adjusted points.");

        // the rest of the record (as before)
        var provider = string.IsNullOrWhiteSpace(body.Provider) ? null : body.Provider.Trim();
        if (provider is { Length: > 200 }) throw new ValidationException("provider", "The provider is at most 200 characters.");
        if (body.PerformedByUserId is null && provider is null) throw new ValidationException("performedByUserId", "Name the person who performed it or the provider.");
        if (body.PerformedByUserId is { } u && !await db.Set<AppUser>().AnyAsync(x => x.Id == u, ct)) throw new ValidationException("performedByUserId", "Choose a person of this organization.");
        var standard = Clean(body.StandardUsed) ?? (standardAsset is { } sa ? $"{sa.Tag} {sa.Name}".Trim() : null);
        if (standard is null || standard.Length is < 1 or > ShortTextMax) throw new ValidationException("standardUsed", "Enter the reference standard used (1 to 300 characters).");
        var certRef = string.IsNullOrWhiteSpace(body.StandardCertificateRef) ? null : body.StandardCertificateRef.Trim();
        if (certRef is { Length: > 120 }) throw new ValidationException("standardCertificateRef", "The certificate reference is at most 120 characters.");
        var note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim();
        if (note is { Length: > 1000 }) throw new ValidationException("note", "The note is at most 1000 characters.");
        await CertificateAndCorrectsAsync(body.CertificateFileId, corrects, asset, self, ct);

        // the comparisons: one run for the as-found and one for the as-left of each point (stored by the runner, append-only)
        var runAt = occurred ?? now;
        var valid = new List<ValidPoint>();
        for (var i = 0; i < drafts.Count; i++)
        {
            var d = drafts[i];
            var (foundIn, foundLimit, foundRun) = await CompareAsync(d.Found, d.Nominal, d.Mode, d.Input, d.Span, runAt, site.Id, asset.Id, profile, i, ct);
            (bool In, decimal Limit, Guid Run)? left = d.Left is { } l ? await CompareAsync(l, d.Nominal, d.Mode, d.Input, d.Span, runAt, site.Id, asset.Id, profile, i, ct) : null;
            var display = Math.Round(foundLimit, PointScale, MidpointRounding.AwayFromZero);
            valid.Add(new ValidPoint(d.Nominal, d.Unit, d.Found, d.Left, display, display)
            {
                Judged = new JudgedPoint(d.Mode, d.Input, d.Span, foundLimit, left?.Limit, foundRun, left?.Run, foundIn, left?.In),
            });
        }

        var result = Result(valid.Select(p => (p.Judged!.FoundIn, p.Judged.LeftIn)).ToList());
        if (result != Run5R4Values.ResultFail && body.NextDue is null) throw new CodedException(UnprocessableStatus, InventoryR4Errors.NextDueRequired, "Enter the next due date.");
        if (result == Run5R4Values.ResultFail && body.NextDue is not null)
        {
            const string why = "A failed calibration has no next due date; leave it empty (the instrument shows as overdue until it passes).";
            throw new CodedException(UnprocessableStatus, InventoryR4Errors.NextDueNotAllowedOnFail, why, Field("nextDue", why));
        }

        if (body.NextDue is { } nd && nd <= performedOn) throw new ValidationException("nextDue", "The next due date is after the calibration date.");
        var extension = new ValidExtension(kind, occurred, late, lateReason, ext.ProcedureDocumentRevisionId, procedure, ext.StandardAssetId, ext.StandardCertExpiry, environment,
            ext.AdjustmentMade, correctionReason, job, existing?.ProfileCode ?? profile.Code, existing?.ProfileVersion ?? profile.ContentVersion);
        return new ValidInput(performedOn, body.PerformedByUserId, provider, standard, certRef, body.CertificateFileId, body.NextDue, note, corrects, valid, result)
        {
            Extension = extension,
        };
    }

    /// <summary>One comparison through the registry (FDA-27): the run's verdict, its exact limit and its id. A refusal names the point's field.</summary>
    private async Task<(bool In, decimal Limit, Guid Run)> CompareAsync(decimal reading, decimal reference, string mode, decimal input, decimal? span, DateTimeOffset occurredAt,
        Guid siteId, Guid assetId, CalibrationProfileReads.Profile profile, int index, CancellationToken ct)
    {
        static JsonElement Text(string s) => JsonSerializer.SerializeToElement(s);
        static string F6(decimal d) => d.ToString("F" + PointScale.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        var inputs = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["reading"] = Text(F6(reading)), ["reference"] = Text(F6(reference)), ["tolerance_mode"] = Text(mode), ["tolerance_value"] = Text(F6(input)),
        };
        if (span is { } s) inputs["span"] = Text(F6(s));
        CalcRunView run;
        try
        {
            run = await runner.RunAsync(new CalcRunRequest(ToleranceCalculation, ToleranceCalculationVersion, inputs, occurredAt, siteId, "asset", assetId, null,
                profile.ParameterSetCode ?? string.Empty), ct);
        }
        catch (CodedException e) when (e.Code == CalculationCodes.NoParameterSet)
        {
            throw new CodedException(UnprocessableStatus, CalculationCodes.NoParameterSet, NoParameterSetText);
        }
        catch (CalcInputException e)
        {
            throw new ValidationException($"points[{index}].{(e.Field == "tolerance_value" ? "toleranceValue" : e.Field)}", e.Message);
        }

        var within = run.Results.TryGetValue("within_tolerance", out var w) && w == "true";
        var limit = decimal.Parse(run.Results["limit"], NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        return (within, limit, run.Id);
    }

    private async Task CertificateAndCorrectsAsync(Guid? certificateFileId, Guid? corrects, Asset asset, Guid? self, CancellationToken ct)
    {
        if (certificateFileId is { } file)
        {
            var f = await db.Set<FileObject>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == file, ct);
            var fits = f is not null
                       && ((f.AttachedToType == Run5R4Values.CalibrationRecordKind && (f.AttachedToId == null || f.AttachedToId == self))
                           || (f.AttachedToType == "asset" && f.AttachedToId == asset.Id));
            if (!fits || await db.Set<CalibrationRecord>().AnyAsync(x => x.CertificateFileId == file && x.Id != self, ct))
                throw new ValidationException("certificateFileId", "Upload the certificate for this calibration (a file of another record or subject cannot be used).");
        }

        if (corrects is { } c)
        {
            var corrected = await db.Set<CalibrationRecord>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == c, ct);
            if (corrected is null || corrected.AssetId != asset.Id || c == self) throw new ValidationException("correctsRecordId", "Choose a record of this instrument.");
        }
    }

    private static void ApplyExtension(CalibrationRecord r, ValidExtension? x, bool insert)
    {
        if (x is null) return;
        if (insert)
        {
            r.RecordKind = x.RecordKind;
            r.SourceWorkOrderId = x.SourceWorkOrderId;
            r.ProfileCode = x.ProfileCode;
            r.ProfileVersion = x.ProfileVersion;
        }

        r.OccurredAt = x.OccurredAt;
        r.LateEntry = x.LateEntry;
        r.LateReason = x.LateReason;
        r.ProcedureDocumentRevisionId = x.ProcedureDocumentRevisionId;
        r.ProcedureText = x.ProcedureText;
        r.StandardAssetId = x.StandardAssetId;
        r.StandardCertExpiry = x.StandardCertExpiry;
        r.EnvironmentText = x.EnvironmentText;
        r.AdjustmentMade = x.AdjustmentMade;
        r.CorrectionReason = r.CorrectsRecordId is null ? null : x.CorrectionReason;
    }

    private static object? ExtensionAudit(CalibrationRecord r, ValidInput input) => input.Extension is null ? null : new
    {
        recordKind = r.RecordKind, occurredAt = r.OccurredAt, lateEntry = r.LateEntry, lateReason = r.LateReason, procedureText = r.ProcedureText,
        procedureDocumentRevisionId = r.ProcedureDocumentRevisionId, standardAssetId = r.StandardAssetId, standardCertExpiry = r.StandardCertExpiry,
        adjustmentMade = r.AdjustmentMade, correctionReason = r.CorrectionReason, sourceWorkOrderId = r.SourceWorkOrderId, profileCode = r.ProfileCode,
        profileVersion = r.ProfileVersion, runIds = input.Points.Where(p => p.Judged is not null).SelectMany(p => new[] { (Guid?)p.Judged!.FoundRunId, p.Judged.LeftRunId })
            .Where(x => x is not null).ToList(),
    };

    // ------------------------------------------------------------------ CL3 at a profile site

    /// <summary>
    /// FDA-26 (spec Pack D R6 4.8): the fields the profile lists for the record's kind must be present at approval (422 naming the first, the list
    /// in missing); a late record has its reason; the work cannot have happened after the approval instant (ck_calibration_record_occurred_at).
    /// </summary>
    private async Task EnsureApprovableAsync(CalibrationRecord r, CalibrationProfileReads.Profile profile, IReadOnlyList<CalibrationPoint> points, Guid siteId, DateTimeOffset now,
        CancellationToken ct)
    {
        var required = profile.RequiredFields(r.RecordKind);
        var missing = new List<string>();
        if (required.Contains(FieldOccurredAt) && r.OccurredAt is null) missing.Add(CalibrationR6Codes.OccurredAtRequired);
        if (required.Contains(FieldProcedure) && r.ProcedureDocumentRevisionId is null && string.IsNullOrWhiteSpace(r.ProcedureText)) missing.Add(CalibrationR6Codes.ProcedureRequired);
        if (required.Contains(FieldStandard) && r.StandardAssetId is null) missing.Add(CalibrationR6Codes.StandardRequired);
        if (required.Contains(FieldAdjustment) && r.RecordKind == Run15R6Values.KindCalibration && r.AdjustmentMade is null) missing.Add(CalibrationR6Codes.AdjustmentChoiceRequired);
        if (required.Contains(FieldAsLeft) && r.RecordKind == Run15R6Values.KindCalibration && points.Any(p => p.AsLeftValue is null)) missing.Add(CalibrationR6Codes.AsLeftRequired);
        var environment = required.Contains(FieldEnvironment);
        if (!environment && profile.EnvironmentSetting is { Length: > 0 } key)
            environment = (await PackSettingReads.NowAsync(db, profile.PackCode, siteId, key, now, ct)).Bool;
        if (environment && string.IsNullOrWhiteSpace(r.EnvironmentText)) missing.Add(CalibrationR6Codes.EnvironmentRequired);
        if (r.LateEntry && r.LateReason is null) missing.Add(CalibrationR6Codes.LateReasonRequired);
        if (missing.Count > 0)
        {
            throw new CodedException(UnprocessableStatus, missing[0], "Before approval, the calibration profile asks for: " + string.Join(", ", missing.Select(m => m.Replace('_', ' '))) + ".",
                new Dictionary<string, object?> { ["missing"] = missing });
        }

        if (r.OccurredAt is { } at && at > now)
            throw new CodedException(UnprocessableStatus, CalibrationR6Codes.OccurredAtInFuture, "The calibration cannot be approved before the time it was done.");
    }

    /// <summary>
    /// FDA-28 (spec Pack D R6 4.10 steps 1 to 3; PD26): the instrument out of service (source calibration, reason key out_of_calibration, the
    /// approval instant; person only through the out-of-service step, no second episode), the profile's notice to its audience (else the site's
    /// Administrators; dedupe key calibration_oot:&lt;record&gt;) and inventory.calibration.out_of_service_set, all in the approving unit of work.
    /// </summary>
    private async Task<Guid?> OutOfToleranceAsync(CalibrationRecord r, Asset asset, Guid siteId, CalibrationProfileReads.Profile profile, IReadOnlyList<CalibrationPoint> points,
        string result, DateTimeOffset now, CancellationToken ct)
    {
        var set = await outOfService.SetByCheckAsync(new OutOfServiceByCheck(asset.Id, OutOfServiceSources.Calibration, null, $"Out of calibration: {r.Number}", null)
        {
            ReasonKey = CalibrationReasonKeys.OutOfCalibration, EffectiveAt = now,
        }, ct);
        var outCount = points.Count(p => !p.FoundInTolerance);
        var sent = 0;
        if (profile.NoticeType is { Length: > 0 } type)
        {
            sent = await audience.NotifyAudienceAsync(type, siteId, new Dictionary<string, string>
            {
                ["instrument"] = $"{asset.Tag} {asset.Name}".Trim(), ["record"] = r.Number, ["result"] = result, ["points_out"] = outCount.ToString(CultureInfo.InvariantCulture),
                ["text"] = "calibration found outside the recorded tolerance",
            }, InventoryEntityTypes.CalibrationRecord, r.Id, $"calibration_oot:{r.Id:N}", null, ct);
        }

        await audit.WriteAsync(new AuditEntry(InventoryEvents.CalibrationOutOfServiceSet, InventoryEntityTypes.CalibrationRecord, r.Id, null,
            new
            {
                record_id = r.Id, number = r.Number, asset_id = asset.Id, status_event_id = set.EventId, already_out_of_service = !set.Started, reason_key = CalibrationReasonKeys.OutOfCalibration,
                notice_type = profile.NoticeType, notice_count = sent, points_out = outCount, result,
            }, null, siteId), ct);
        return set.EventId;
    }

    // ------------------------------------------------------------------ views

    private async Task<List<CalibrationPointView>> PointViewsAsync(Guid recordId, CancellationToken ct)
    {
        var rows = await db.Set<CalibrationPoint>().AsNoTracking().Where(p => p.RecordId == recordId && p.RemovedAt == null).OrderBy(p => p.PointNo).ToListAsync(ct);
        var runIds = rows.SelectMany(p => new[] { p.FoundRunId, p.LeftRunId }).Where(x => x is not null).Select(x => x!.Value).Distinct().ToList();
        var formulas = runIds.Count == 0 ? new Dictionary<Guid, string?>()
            : (await db.Set<CalcRun>().AsNoTracking().Where(x => runIds.Contains(x.Id)).Select(x => new { x.Id, x.Results }).ToListAsync(ct))
            .ToDictionary(x => x.Id, x => JsonNode.Parse(x.Results)?["formula_text"]?.GetValue<string>());
        return [.. rows.Select(p => new CalibrationPointView(p.Id, p.PointNo, p.NominalValue, p.Unit, p.AsFoundValue, p.AsLeftValue, p.TolerancePlus, p.ToleranceMinus,
            p.FoundInTolerance, p.LeftInTolerance)
        {
            ToleranceMode = p.ToleranceMode, ToleranceInput = p.ToleranceInput, Span = p.SpanValue, FoundLimit = p.FoundLimit, LeftLimit = p.LeftLimit, FoundRunId = p.FoundRunId,
            LeftRunId = p.LeftRunId, FoundFormulaText = p.FoundRunId is { } f ? formulas.GetValueOrDefault(f) : null,
            LeftFormulaText = p.LeftRunId is { } l ? formulas.GetValueOrDefault(l) : null,
        })];
    }

    private async Task<CalibrationExtensionView> ExtensionViewAsync(CalibrationRecord r, CancellationToken ct)
    {
        var tag = r.StandardAssetId is { } s ? await db.Set<Asset>().AsNoTracking().Where(a => a.Id == s).Select(a => a.Tag).FirstOrDefaultAsync(ct) : null;
        // Run 16 R5 (FX16-44, RS-R5-5): a stored revision is never re-checked on read; its document is named only while the reader may see it
        var method = r.ProcedureDocumentRevisionId is { } rev ? await revisions.DescribeAsync(rev, ct) : null;
        return new CalibrationExtensionView(r.RecordKind, r.OccurredAt, r.LateEntry, r.LateReason, r.ProcedureDocumentRevisionId, r.ProcedureText, r.StandardAssetId, tag,
            r.StandardCertExpiry, r.EnvironmentText, r.AdjustmentMade, r.CorrectionReason, r.SourceWorkOrderId, r.PmCycleId, r.ProfileCode, r.ProfileVersion)
        {
            ProcedureDocumentId = method?.DocumentId, ProcedureDocumentTitle = method?.Title, ProcedureDocumentRevisionNo = method?.RevisionNo,
        };
    }

    private async Task<IReadOnlyList<Guid>> CorrectedByAsync(Guid recordId, CancellationToken ct) =>
        await db.Set<CalibrationRecord>().AsNoTracking().Where(x => x.CorrectsRecordId == recordId).OrderBy(x => x.CreatedAt).Select(x => x.Id).ToListAsync(ct);

    // ------------------------------------------------------------------ GET /inventory/calibration/profile (spec 4.9)

    /// <summary>The calibration profile in force at the asset's site (inventory.view there; another organization's or an invisible asset: the unknown-id 404).</summary>
    public async Task<CalibrationProfileView> ProfileAsync(Guid assetId, CancellationToken ct)
    {
        var asset = await db.Set<Asset>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == assetId, ct) ?? throw new NotFoundException("Asset");
        var siteId = await SiteOfAsync(asset, ct);
        await access.EnsureVisibleAsync(siteId, "Asset", ct);
        var now = clock.UtcNow;
        var profile = await CalibrationProfileReads.ForSiteAsync(db, siteId, ct, now);
        if (profile is null) return new CalibrationProfileView(false, null, null, [], new Dictionary<string, IReadOnlyList<string>>(), false, [], null, false);
        var environment = profile.AllRequiredFields.Values.Any(v => v.Contains(FieldEnvironment))
                          || (profile.EnvironmentSetting is { Length: > 0 } key && (await PackSettingReads.NowAsync(db, profile.PackCode, siteId, key, now, ct)).Bool);
        CalibrationRoundingSetView? rounding = null;
        if (profile.ParameterSetCode is { Length: > 0 } code)
        {
            var today = await R5Reads.LocalDateAsync(db, siteId, now, ct);
            var sets = await db.Set<CalcParameterSet>().AsNoTracking().Where(x => x.Code == code).OrderByDescending(x => x.SetVersion).ToListAsync(ct);
            var pick = sets.FirstOrDefault(x => x.Status == CalcParameterSetStates.Approved && x.EffectiveFrom <= today && (x.EffectiveTo == null || x.EffectiveTo > today))
                       ?? sets.FirstOrDefault(x => x.Status == CalcParameterSetStates.Draft) ?? sets.FirstOrDefault();
            var parameters = pick is null ? null : JsonNode.Parse(pick.Parameters) as JsonObject;
            rounding = new CalibrationRoundingSetView(code, pick?.Status, pick?.EffectiveFrom, (string?)parameters?["compare_rounding"], (string?)parameters?["rounding_scale"]);
        }

        return new CalibrationProfileView(true, profile.Code, profile.ContentVersion, profile.Kinds, profile.AllRequiredFields, environment, profile.ToleranceModes, rounding,
            profile.ReturnRequiresPass);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static Dictionary<string, object?> Field(string field, string message) =>
        new() { ["errors"] = new Dictionary<string, string[]> { [field] = [message] } };
}

/// <summary>
/// Run 15 R6 (FDA-28; spec Pack D R6 4.10; RC7): the passing-calibration rule of the return gate. An instrument whose profile says a return needs a
/// pass is refused when its latest approved record (by performed date, then approval time, either kind) failed, or when its open out-of-service
/// episode was set out of calibration and no passing or adjusted record was approved at or after the episode's start (an adjusted record that
/// itself started the episode counts: its as-left was in tolerance). A never-calibrated instrument out of service for another reason is not refused.
/// </summary>
public sealed class PassingCalibrationRule : IReturnCalibrationRule
{
    public Task<string?> RefusalAsync(ReturnCalibrationFacts facts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (!facts.IsInstrument || !facts.ProfileRequiresPass) return Task.FromResult<string?>(null);
        if (facts.LatestApproved is { Result: Run5R4Values.ResultFail } latest)
        {
            return Task.FromResult<string?>(
                $"The latest approved calibration of this instrument ({latest.Number}) found it outside its tolerance. Record and approve a passing calibration before it returns to service.");
        }

        if (facts.EpisodeReasonKey == CalibrationReasonKeys.OutOfCalibration && (facts.LatestPassingApprovedAt is not { } passed || facts.EpisodeStart is not { } start || passed < start))
            return Task.FromResult<string?>("This instrument was taken out of service out of calibration. Record and approve a passing calibration before it returns to service.");
        return Task.FromResult<string?>(null);
    }
}
