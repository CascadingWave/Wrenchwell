using System.Text.Json.Nodes;

namespace Wrenchwell.Modules.Work.Contracts;

// Run 14 R4 (Functional Spec Refrigerant R4 sections 2.4, 2.7, 3.3, 4.3, 4.7, 4.8; REF-36 to REF-40, REF-46; F1398, F1402): the Work ports the
// pack services call. Every port is pack-neutral: verbs, notice types and the refusal event come from the subject record type's layout key
// clock_governance (data); a variant code, a template code or a number never appears here.

/// <summary>Run 14 R4 (spec 7): the clocks.* events of round R4 (F1345: a clock instance or template change outside the workorders.clock.* family).</summary>
public static class ClockR4Events
{
    /// <summary>A due moved by a recorded (customer-entered, on time, within the cap) submission; no approver (RR16).</summary>
    public const string ExtensionRecorded = "clocks.extension.recorded";

    /// <summary>A person moved the start of a subject clock (old and new start and due, kind, cause, actor).</summary>
    public const string StartCorrected = "clocks.clock.start_corrected";

    /// <summary>The start record of the clock's chain is under review (start_record_review_since set); nothing moved.</summary>
    public const string StartUnderReview = "clocks.clock.start_under_review";

    /// <summary>A person kept the start record (the review flag cleared).</summary>
    public const string StartReviewCleared = "clocks.clock.start_review_cleared";

    /// <summary>A person closed the clock as not applicable (closed_reason_kind not_applicable_start_corrected).</summary>
    public const string NotApplicable = "clocks.clock.not_applicable";

    /// <summary>A person changed the clock's variant (due recomputed, pauses kept, both dues kept in a variant correction row).</summary>
    public const string VariantChanged = "clocks.clock.variant_changed";

    public static readonly string[] All = [ExtensionRecorded, StartCorrected, StartUnderReview, StartReviewCleared, NotApplicable, VariantChanged];
}

/// <summary>Run 14 R4: the error codes of the R4 clock ports.</summary>
public static class ClockR4Codes
{
    public const string NoVariantOnVersion = "no_variant_on_version";
    public const string BeyondCap = "beyond_cap";
    public const string DuplicateSubmission = "duplicate_submission";
    public const string SubmissionLate = "submission_late";
}

/// <summary>Run 14 R4: the kinds of app.work_order_clock_correction (M240).</summary>
public static class ClockCorrectionKinds
{
    public const string Start = "start";
    public const string Variant = "variant";
    public const string StartRecord = "start_record";
    public const string SecondInput = "second_input";
    public static readonly string[] Subject = [Start, StartRecord, SecondInput];
}

/// <summary>Run 14 R4 (spec 2.7): the layout key clock_governance of a pack record type as the Work clock services read it.</summary>
/// Run 14 R7 (REF-73, F1465, additive): <paramref name="StartVerb"/> (start_verb) also admits its holder to the start correction route without the
/// decision verb and clocks.administer; <paramref name="MigrationVerb"/> (migration_verb) also admits its holder to a version change decision
/// without clocks.administer. Both are optional pack data (null: the as-built checks only).
public sealed record ClockGovernance(string? DecisionVerb, string? EditVerb, string? AssetField, string? NotifyTypePrefix, string? RefusedEvent, string? StartVerb = null,
    string? MigrationVerb = null)
{
    /// <summary>
    /// Run 13b R3 (HR17, HCF-50-AC2, spec 4.9 (c)): the record's running regulated clocks are listed at return as open (not only once breached);
    /// with no asset_field the record's own asset is the asset.
    /// </summary>
    public bool ListOpen { get; init; }
}

/// <summary>
/// Run 14 R4 (spec 4.1 step 5, 3.2): an inline start of a review-task clock with the engine's own start key (the event starter later finds the
/// task by its source event reference and counts it done). <see cref="SubjectKind"/>/<see cref="SubjectId"/> are the review task's subject.
/// </summary>
public sealed record ReviewClockStart(string ClockTemplateCode, string SubjectKind, Guid SubjectId, Guid SiteId, DateTimeOffset StartAt, DateOnly StartLocalDate, string SiteTzId,
    string StartEventRef, Guid? SourceRunId = null, bool LateDiscovered = false, string? Variant = null, DateOnly? SecondInputLocalDate = null, string? TriggeredByEvent = null,
    Guid? TriggeredByRef = null);

/// <summary>Run 14 R4: starts the review task (and its due clock) of a clock template inline; the caller checked the person and the verb.</summary>
public interface IReviewClockStarter
{
    /// <summary>The clock id (the existing one when the start key was already started); null when no active review template hosts the clock template for the subject kind.</summary>
    Task<Guid?> StartAsync(ReviewClockStart s, CancellationToken ct = default);
}

/// <summary>Run 14 R4: transitions of a review-task clock driven by a pack record (caller's unit of work, audited there).</summary>
public interface ISubjectClocks
{
    /// <summary>Completes the hosting review task with <paramref name="outcome"/> and satisfies the clock; false when the clock is already terminal.</summary>
    Task<bool> SatisfyAsync(Guid clockId, string outcome, string reason, CancellationToken ct = default);

    /// <summary>
    /// Run 13b R2 (HCF-29-AC3, spec 4.3, additive): satisfies the clock at <paramref name="satisfiedAt"/>, the person's entered instant of the
    /// act (an offline restoration within the limit synced after the due never reads as satisfied late); never later than now.
    /// </summary>
    Task<bool> SatisfyAtAsync(Guid clockId, string outcome, string reason, DateTimeOffset satisfiedAt, CancellationToken ct = default);

    /// <summary>Completes the hosting review task with <paramref name="outcome"/> and closes the clock (closed_reason_kind manual); false when already terminal.</summary>
    Task<bool> CloseAsync(Guid clockId, string outcome, string reason, CancellationToken ct = default);

    /// <summary>Sets start_record_review_since (the database clock) and audits clocks.clock.start_under_review; false when already flagged or terminal. A job may call it (nothing moves).</summary>
    Task<bool> FlagStartReviewAsync(Guid clockId, string cause, CancellationToken ct = default);

    /// <summary>A person clears the flag (clocks.clock.start_review_cleared); false when not flagged.</summary>
    Task<bool> ClearStartReviewAsync(Guid clockId, string reason, CancellationToken ct = default);

    /// <summary>A person closes the clock not applicable (closed_reason_kind not_applicable_start_corrected, task outcome not_applicable, clocks.clock.not_applicable).</summary>
    Task CloseNotApplicableAsync(Guid clockId, string reason, CancellationToken ct = default);
}

/// <summary>Run 14 R4 (spec 4.3): a person's correction of a subject clock (kind start, start_record or second_input; cause makes the apply idempotent).</summary>
public sealed record CorrectSubjectClock(DateOnly NewStartLocalDate, string? Reason, string? Cause = null, string Kind = ClockCorrectionKinds.StartRecord, DateTimeOffset? NewStartAt = null,
    DateOnly? NewSecondInputLocalDate = null);

public sealed record ClockCorrectionResult(Guid ClockId, Guid CorrectionId, DateOnly OldStartLocalDate, DateOnly OldDueLocalDate, DateOnly NewStartLocalDate, DateOnly NewDueLocalDate,
    bool Shortens, bool Replayed);

/// <summary>Run 14 R4 (spec 4.3): a person's correction of a subject clock (ClockCorrectionService).</summary>
public interface IClockCorrections
{
    Task<ClockCorrectionResult> CorrectSubjectClockAsync(Guid clockId, CorrectSubjectClock req, CancellationToken ct = default);
}

/// <summary>Run 14 R4 (REF-40): a person's variant change of a clock (ClockVariantService).</summary>
public interface IClockVariants
{
    Task<ClockVariantResult> ChangeVariantAsync(Guid clockId, ChangeClockVariant req, CancellationToken ct = default);
}

/// <summary>Run 14 R4 (REF-40): the variant to run the clock under (null = the normal length) and the person's reason.</summary>
public sealed record ChangeClockVariant(string? Variant, string? Reason);

public sealed record ClockVariantResult(Guid ClockId, string? OldVariant, string? NewVariant, DateOnly OldDueLocalDate, DateOnly NewDueLocalDate, Guid CorrectionId);

/// <summary>Run 14 R4 (spec 4.8, RR16): a recorded submission that moves a clock's due (no approver).</summary>
public sealed record RecordedExtension(Guid ClockId, DateOnly NewDueLocalDate, DateOnly? CapLocalDate, Guid SourceRecordId, DateOnly SubmittedOn, Guid? RequestClockId, string Reason);

/// <summary>Run 14 R4 (spec 4.8): applies a recorded extension (person; edit verb of the clock's governance plus clocks.administer); returns the extension row id.</summary>
public interface IRecordedClockExtensions
{
    Task<Guid> ApplyAsync(RecordedExtension r, CancellationToken ct = default);
}

/// <summary>Run 14 R4 (REF-39): one change of a clock as the views list it (correction, variant, pause, resume, extension, flag, decision).</summary>
public sealed record ClockChangeView(string Kind, string ActorKind, Guid? ActorId, string? ActorName, DateTimeOffset At, string? Reason, string? OldValue, string? NewValue, bool? Shortens = null,
    string? Cause = null);

public sealed record ClockPauseSpan(Guid Id, DateTimeOffset PausedAt, DateOnly PausedOn, DateTimeOffset? ResumedAt, DateOnly? ResumedOn, string? Reason, string PauseKind, string? EndKind,
    int? DaysShifted);

public sealed record ClockExtensionSpan(Guid Id, string Status, DateOnly NewDueLocalDate, DateOnly? SubmittedOn, Guid? SourceRecordId, DateOnly? CapLocalDate, Guid? RequestClockId,
    DateTimeOffset At, string Reason);

/// <summary>Run 14 R4 (REF-39, spec 2.2 and 5): the display fields of a review-task clock whose task subject is a record.</summary>
public sealed record SubjectClockView(Guid ClockId, Guid? TaskId, Guid? SubjectId, string TemplateCode, string TemplateName, string Status, DateOnly StartLocalDate,
    DateOnly DueLocalDate, DateOnly OriginalDueLocalDate, string SiteTzId, int DaysLeft, string? Variant, string? VariantLabel, string StartEvent, string? StartEventRef,
    int ContentVersion, string? Citation, DateOnly? EffectiveFrom, int Length, string Unit, DateOnly? SecondInputLocalDate, DateOnly? CapLocalDate, bool LateDiscovered,
    string? ClosedReasonKind, DateTimeOffset? StartRecordReviewSince, bool Regulated, Guid? SourceRunId, IReadOnlyList<ClockPauseSpan> Pauses,
    IReadOnlyList<ClockExtensionSpan> Extensions, IReadOnlyList<ClockChangeView> Changes, bool Informational);

/// <summary>Run 14 R4: the clocks of review tasks whose subject is one of the records (the caller checked the record's visibility).</summary>
public interface ISubjectClockViews
{
    Task<IReadOnlyList<SubjectClockView>> ForSubjectsAsync(IReadOnlyCollection<Guid> subjectIds, CancellationToken ct = default);
}

/// <summary>
/// Run 14 R4 (spec 2.7, 4.7): the pure readings of pack data the clock services share: the clock_governance of a record type's stored layouts
/// (the record's layout version first, else the newest layout carrying the key) and the informational clock codes of content (an "optional"
/// list anywhere under ruleSets, or a clock_templates item with optional true).
/// </summary>
public static class ClockR4Data
{
    private const string Key = "clock_governance";

    public static ClockGovernance? Governance(string? layouts, int? version)
    {
        if (string.IsNullOrEmpty(layouts) || JsonNode.Parse(layouts) is not JsonArray all) return null;
        var list = all.OfType<JsonObject>().ToList();
        var chosen = list.FirstOrDefault(l => version is { } v && (int?)l["layout_version"] == v && Of(l) is not null)
                     ?? list.Where(l => Of(l) is not null).OrderByDescending(l => (int?)l["layout_version"] ?? 0).FirstOrDefault();
        if (chosen is null || Of(chosen) is not { } g) return null;
        return new ClockGovernance(Text(g["decision_verb"]), Text(g["edit_verb"]), Text(g["asset_field"]), Text(g["notify_type_prefix"]), Text(g["refused_event"]),
            Text(g["start_verb"]), Text(g["migration_verb"]))
        {
            ListOpen = g["list_open"] is JsonValue lo && lo.TryGetValue<bool>(out var listOpen) && listOpen,
        };
    }

    /// <summary>Adds the informational codes of a ruleSets item (any "optional" array of codes, at any depth).</summary>
    public static void CollectOptional(JsonNode? n, ISet<string> codes)
    {
        ArgumentNullException.ThrowIfNull(codes);
        switch (n)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                {
                    if (k == "optional" && v is JsonArray a)
                    {
                        foreach (var x in a)
                            if (x is JsonValue s && s.TryGetValue<string>(out var code)) codes.Add(code);
                    }
                    else CollectOptional(v, codes);
                }

                break;
            case JsonArray arr:
                foreach (var x in arr) CollectOptional(x, codes);
                break;
        }
    }

    /// <summary>Whether a clock_templates item is marked optional (informational).</summary>
    public static bool IsOptionalItem(JsonObject item) => item?["optional"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static JsonObject? Of(JsonObject layout) => layout[Key] as JsonObject ?? layout["layout"]?[Key] as JsonObject;

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
}
