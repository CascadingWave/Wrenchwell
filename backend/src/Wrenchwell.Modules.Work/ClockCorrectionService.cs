using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 14 R4 (Functional Spec Refrigerant R4 section 4.3; REF-36, REF-46; F1398, F1402): a person's correction of a subject clock's start (kind
/// start or start_record) or second date (kind second_input): the due is recomputed with the pauses kept, the old and new start and due are
/// kept in an append-only correction row (corrected_by = the person, never a system actor), a cause (restatement:&lt;row&gt;) is applied once per
/// clock, a breached clock whose new due is today or later runs again, audited clocks.clock.start_corrected. Person only; the decision verb of
/// the clock's governance (else clocks.administer) at the clock's site. Callers: the exceedance decision start_record_move and POST
/// /clocks/instances/{id}/corrections (which also needs clocks.administer).
/// </summary>
public sealed class ClockCorrectionService(DeadlineClocks clocks, ClockR4Guard guard) : IClockCorrections
{
    private const int ReasonMin = 10;
    private const int ReasonMax = 500;

    public async Task<ClockCorrectionResult> CorrectSubjectClockAsync(Guid clockId, CorrectSubjectClock req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (c, site, _) = await guard.PersonOnClockAsync(clockId, "clock_correction", ClockR4Guard.Verb.Decision, alsoAdminister: false, ct);
        var reason = ClockR4Guard.CleanReason(req.Reason, ReasonMin, ReasonMax);
        var result = await clocks.CorrectSubjectCoreAsync(c, site, req, reason, ct);
        if (!result.Replayed) await clocks.ClearFlagForCorrectionAsync(c, ct);
        return result;
    }

    /// <summary>The route POST /clocks/instances/{id}/corrections: a person's start correction (kind start) with clocks.administer too, or (Run 14 R7,
    /// REF-73) with the governance start_verb alone.</summary>
    public async Task<ClockCorrectionResult> CorrectFromRouteAsync(Guid clockId, CorrectClockInstanceStart req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (c, site, _) = await guard.PersonOnClockForStartAsync(clockId, "clock_correction_route", ct);
        var reason = ClockR4Guard.CleanReason(req.Reason, ReasonMin, ReasonMax);
        if (req.NewStartLocalDate is not { } start) throw new ValidationException("newStartLocalDate", "Enter the corrected start date.");
        return await clocks.CorrectSubjectCoreAsync(c, site, new CorrectSubjectClock(start, reason, null, ClockCorrectionKinds.Start), reason, ct);
    }
}

/// <summary>The body of POST /clocks/instances/{id}/corrections.</summary>
public sealed record CorrectClockInstanceStart(DateOnly? NewStartLocalDate, string? Reason);

/// <summary>
/// Run 14 R4 (REF-40; spec 3.3, 5): the shutdown variant of a clock. A person with the decision verb of the clock's governance (else
/// clocks.administer) changes the variant (or back to none) with a reason: the due is recomputed from the version's variant length with the
/// pauses kept, the old and new due and variant are kept in a variant correction row, audited clocks.clock.variant_changed. A version without a
/// variant answers 422 no_variant_on_version. Callers: the exceedance decision and POST /clocks/instances/{id}/variant (with clocks.administer).
/// </summary>
public sealed class ClockVariantService(DeadlineClocks clocks, ClockR4Guard guard) : IClockVariants
{
    private const int ReasonMin = 10;
    private const int ReasonMax = 500;

    public async Task<ClockVariantResult> ChangeVariantAsync(Guid clockId, ChangeClockVariant req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (c, site, _) = await guard.PersonOnClockAsync(clockId, "clock_variant", ClockR4Guard.Verb.Decision, alsoAdminister: false, ct);
        var reason = ClockR4Guard.CleanReason(req.Reason, ReasonMin, ReasonMax);
        return await clocks.ChangeVariantCoreAsync(c, site, Clean(req.Variant), reason, ct);
    }

    /// <summary>The route POST /clocks/instances/{id}/variant (clocks.administer too).</summary>
    public async Task<ClockVariantResult> ChangeFromRouteAsync(Guid clockId, ChangeClockVariant req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (c, site, _) = await guard.PersonOnClockAsync(clockId, "clock_variant_route", ClockR4Guard.Verb.Decision, alsoAdminister: true, ct, allowOrderClock: true);
        var reason = ClockR4Guard.CleanReason(req.Reason, ReasonMin, ReasonMax);
        return await clocks.ChangeVariantCoreAsync(c, site, Clean(req.Variant), reason, ct);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>
/// Run 14 R4 (REF-46; spec 4.8; RR16): a recorded submission moves a clock's due with NO approver (status recorded): a person with the edit verb
/// of the clock's governance and clocks.administer; the new due after the current one and not after the cap; the request window's due not
/// before the submission date; one recorded row per clock, source record and request window (409 duplicate_submission). Audited
/// clocks.extension.recorded. R5's REF-54 uses the same port.
/// </summary>
public sealed class RecordedClockExtensionService(DeadlineClocks clocks, ClockR4Guard guard) : IRecordedClockExtensions
{
    private const int ReasonMax = 1000;

    public async Task<Guid> ApplyAsync(RecordedExtension r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var (c, site, _) = await guard.PersonOnClockAsync(r.ClockId, "recorded_extension", ClockR4Guard.Verb.Edit, alsoAdminister: true, ct);
        var reason = ClockR4Guard.CleanReason(r.Reason, 1, ReasonMax);
        return await clocks.ApplyRecordedCoreAsync(c, site, r, reason, ct);
    }
}
