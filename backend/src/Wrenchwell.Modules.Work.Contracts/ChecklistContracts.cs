using System.Globalization;

namespace Wrenchwell.Modules.Work.Contracts;

// ---------- Run 3 R4a: checklist templates, steps on work orders, inspection records, work order and permit templates ----------
// Functional Spec Checklists v1 sections 4, 5, 6, 7, 9, 12; R4a contract F54-F60. The pure rules below decide; the services
// (Modules.Work ChecklistTemplateService, WorkOrderStepService, WorkOrderService checklist partials) apply them with the
// database, permissions and audit. No regulatory number lives here: tolerances, counts and lengths come from the definition.

/// <summary>The states of a checklist template version (spec 4.2).</summary>
public static class ChecklistVersionStates
{
    public const string Draft = "draft";
    public const string Published = "published";
    public const string Superseded = "superseded";
    public const string Abandoned = "abandoned";
}

/// <summary>The six step types (spec 4.1, F55).</summary>
public static class ChecklistStepTypes
{
    public const string Check = "check";
    public const string Number = "number";
    public const string Text = "text";
    public const string Photo = "photo";
    public const string Signature = "signature";
    public const string PickList = "pick_list";

    public static IReadOnlyList<string> All { get; } = [Check, Number, Text, Photo, Signature, PickList];

    /// <summary>Run 9 R1b (PEN-07-AC4, K501): a step whose value is the result of a registered calculation over other steps (read-only on the order).</summary>
    public const string Calculated = "calculated";

    /// <summary>The step types a template step may have (the six of spec 4 plus <see cref="Calculated"/>; <see cref="All"/> stays the Run 3 six).</summary>
    public static IReadOnlyList<string> Accepted { get; } = [.. All, Calculated];
}

/// <summary>Run 9 R1b (PEN-07-AC4): the input map value that names another step of the same version ("step:&lt;sequence&gt;"); any other value is a constant.</summary>
public static class CalculatedStepInputs
{
    public const string StepPrefix = "step:";
}

/// <summary>Run 9 R1b (PEN-07-AC4): the result a calculated step reads in its view (stored as done or failed).</summary>
public static class CalculatedStepResults
{
    public const string Pass = "pass";
    public const string Fail = "fail";
}

/// <summary>Block modes of a before-start step (spec 4.1, 8).</summary>
public static class ChecklistBlockModes
{
    public const string Hard = "hard";
    public const string WarnReason = "warn_reason";

    public static IReadOnlyList<string> All { get; } = [Hard, WarnReason];
}

/// <summary>What a failed step does (spec 4.1, 7.4, 7.5).</summary>
public static class ChecklistOnFail
{
    public const string None = "none";
    public const string FollowUp = "follow_up";
    public const string Notify = "notify";
    public const string FollowUpAndNotify = "follow_up_and_notify";

    /// <summary>Run 12 R4 (S19, F528, M124): the failed item makes the follow-up order and sets the asset out of service in the step's transaction.</summary>
    public const string OutOfService = "out_of_service";

    public static IReadOnlyList<string> All { get; } = [None, FollowUp, Notify, FollowUpAndNotify, OutOfService];

    public static bool Notifies(string onFail) => onFail is Notify or FollowUpAndNotify;
}

/// <summary>Template kinds (spec 4.1).</summary>
public static class ChecklistKinds
{
    public const string Checklist = "checklist";
    public const string Inspection = "inspection";

    public static IReadOnlyList<string> All { get; } = [Checklist, Inspection];
}

/// <summary>Safety item kinds (spec 4.1, 8; definitions only in R4a).</summary>
public static class ChecklistSafetyKinds
{
    public const string Hazard = "hazard";
    public const string Ppe = "ppe";
    public const string Permit = "permit";
    public const string Loto = "loto";

    public static IReadOnlyList<string> All { get; } = [Hazard, Ppe, Permit, Loto];
}

/// <summary>Attachment rule targets (spec 4.1, 6).</summary>
public static class ChecklistTargetKinds
{
    public const string WorkOrderType = "work_order_type";
    public const string AssetClass = "asset_class";
    public const string Asset = "asset";
    public const string PackFlag = "pack_flag"; // Run 9 R6 (PEN-43): the asset carries a pack flag (the target id is the platform.pack_flag_definition id)

    public static IReadOnlyList<string> All { get; } = [WorkOrderType, AssetClass, Asset, PackFlag];
}

/// <summary>The results of a work order step (spec 5.1).</summary>
public static class StepResults
{
    public const string Pending = "pending";
    public const string Passed = "passed";
    public const string Failed = "failed";
    public const string Done = "done";
    public const string Skipped = "skipped";
    public const string NotApplicable = "not_applicable";
    public const string NothingFound = "nothing_found";

    /// <summary>The results a caller may send on the step route (nothing_found has its own route).</summary>
    public static IReadOnlyList<string> Recordable { get; } = [Passed, Failed, Done, Skipped, NotApplicable];
}

/// <summary>Inspection record results and states (spec 9, 9.1).</summary>
public static class InspectionResults
{
    public const string Pass = "pass";
    public const string Fail = "fail";
    public const string Flagged = "flagged";
    public const string Recorded = "recorded";
    public const string Superseded = "superseded";
}

/// <summary>The audit events of the checklists area (contract "Events", three segments; spec wins over the entry names).</summary>
public static class ChecklistEvents
{
    public const string TemplateDrafted = "checklists.template.drafted";
    public const string TemplateEdited = "checklists.template.edited";
    public const string TemplatePublished = "checklists.template.published";
    public const string TemplateSuperseded = "checklists.template.superseded";
    public const string TemplateAbandoned = "checklists.template.abandoned";
    public const string TemplateWithdrawn = "checklists.template.withdrawn";
    public const string TemplateCreated = "checklists.template.created";
    public const string TemplateAttached = "checklists.template.attached";

    public const string StepRecorded = "checklists.step.recorded";
    public const string StepFailed = "checklists.step.failed";
    public const string StepSkipped = "checklists.step.skipped";
    public const string StepNothingFound = "checklists.step.nothing_found";
    public const string StepRevised = "checklists.step.revised";
    public const string StepFollowUpCreated = "checklists.step.follow_up_created";
    public const string StepPhotoAdded = "checklists.step.photo_added";

    public const string InspectionRecorded = "checklists.inspection.recorded";
    public const string InspectionSuperseded = "checklists.inspection.superseded";

    public const string PermitTemplateCreated = "checklists.permittemplate.created";
    public const string PermitTemplateUpdated = "checklists.permittemplate.updated";
    public const string PermitTemplateRetired = "checklists.permittemplate.retired";

    public const string WorkOrderTemplateCreated = "checklists.workordertemplate.created";
    public const string WorkOrderTemplateUpdated = "checklists.workordertemplate.updated";
    public const string WorkOrderTemplateRetired = "checklists.workordertemplate.retired";
}

/// <summary>Entity types the checklist audit events are written on.</summary>
public static class ChecklistEntityTypes
{
    public const string Template = "checklist_template";
    public const string Version = "checklist_template_version";
    public const string Step = "work_order_step";
    public const string InspectionRecord = "inspection_record";
    public const string PermitTemplate = "permit_template";
    public const string WorkOrderTemplate = "work_order_template";
}

/// <summary>The stable refusal codes of the round.</summary>
public static class ChecklistCodes
{
    public const string DraftOpen = "draft_open";
    public const string VersionNotPublished = "version_not_published";
    public const string VersionNotDraft = "version_not_draft";
    public const string PublishInvalid = "publish_invalid";
    public const string TemplateWithdrawn = "template_withdrawn";
    public const string TemplateNotPublished = "template_not_published";
    public const string SignatureRequired = "signature_required";
    public const string StepLocked = "step_locked";
    public const string NotInProgress = "wo_not_in_progress";
    public const string NothingFoundBlocked = "nothing_found_blocked";
    public const string StepNotFailed = "step_not_failed";
    public const string FollowUpExists = "follow_up_exists";
    public const string ChecklistIncomplete = "checklist_incomplete";
    public const string InspectionIncomplete = "inspection_incomplete";
    public const string PhotoTypeRefused = "photo_type_refused";
    public const string NotYourStep = "step_not_yours";
    public const string StepValueReadOnly = "step_value_read_only"; // Run 9 R1b (PEN-07-AC4): a calculated step is never typed into
    public const string StepNotSkippable = "step_not_skippable"; // review fix cluster E (fixitems_r4 4): a pack step whose skippable flag is false

    /// <summary>Run 15 R6 (Developer F1690): a number step with no unit (an empty_allowed starter shell, F1687) answered done without a unit in the request.</summary>
    public const string NumberUnitRequired = "number_unit_required";

    public const string NumberUnitRequiredMessage = "Enter the unit for this reading; the checklist step has none.";

    /// <summary>Run 15 R6 (Developer F1690): a unit sent with the reading of a number step that already has a different unit.</summary>
    public const string NumberUnitMismatch = "number_unit_mismatch";

    /// <summary>D6: the staff photo refusal, word for word (JPEG and PNG only by content sniffing).</summary>
    public const string PhotoTypeMessage = "Photos must be JPEG or PNG. Set the phone camera to Most Compatible.";

    /// <summary>Spec 5.2: shown with a number outside its range (the result is flagged, never blocked).</summary>
    public const string OutsideRange = "Outside range";
}

// ---------- pure template rules (spec 4.2 TV1-TV5) ----------

public sealed record ChoiceDefinition(string Value, string Label, bool Fails);

public sealed record StepDefinition(int Sequence, string StepType, string Label, bool Required, bool BeforeStart, string? BlockMode, Guid? UnitValueId,
    decimal? MinValue, decimal? MaxValue, int? MaxLength, int? MinCount, string? Meaning, IReadOnlyList<ChoiceDefinition>? Choices,
    string? LimitKey = null); // Run 13b R3 (F1553): a number step with a limit key takes its unit from the licensee's limit set

public sealed record SafetyItemDefinition(string Kind, string Text, Guid? DocumentRevisionId, Guid? PermitTemplateId);

/// <summary>One thing that blocks publishing; <see cref="Sequence"/> and <see cref="StepLabel"/> name the step (null for the version or a safety item).</summary>
public sealed record PublishProblem(int? Sequence, string? StepLabel, string Message);

public static class ChecklistTemplateRules
{
    /// <summary>A pick-list needs at least this many choices (spec 4.2 TV3).</summary>
    public const int MinChoices = 2;

    /// <summary>TV3: everything that blocks publishing, one entry per problem, naming the step (empty = publishable).</summary>
    public static IReadOnlyList<PublishProblem> PublishProblems(IReadOnlyList<StepDefinition> steps, IReadOnlyList<SafetyItemDefinition> safety, bool emptyAllowed = false)
    {
        var problems = new List<PublishProblem>();
        // Run 13 R1 (FL14): a template a pack ships empty (empty_allowed) publishes with no steps; any other needs one
        if (steps.Count == 0 && !emptyAllowed) problems.Add(new PublishProblem(null, null, "Add at least one step."));
        foreach (var s in steps.OrderBy(s => s.Sequence))
        {
            PublishProblem P(string message) => new(s.Sequence, s.Label, $"Step {s.Sequence.ToString(CultureInfo.InvariantCulture)} \"{s.Label}\": {message}");
            switch (s.StepType)
            {
                case ChecklistStepTypes.Number:
                    // Run 13b R3 (HR20, F1553, relaxing): a step that names a limit key reads its unit and limits from the licensee's limit set
                    // Run 15 R6 (FDA-18, spec Pack D R6 3.1, relaxing): a pack starter shell (empty_allowed) ships a number step with no unit (the licensee's own)
                    if (s.UnitValueId is null && s.LimitKey is null && !emptyAllowed) problems.Add(P("choose the unit."));
                    if (s.MinValue is { } min && s.MaxValue is { } max && min > max) problems.Add(P("the minimum is above the maximum."));
                    break;
                case ChecklistStepTypes.PickList:
                    var choices = s.Choices ?? [];
                    // Run 15 R6 (FDA-18, relaxing): a pack starter shell (empty_allowed) may ship a pick list with NO choices (the licensee lists its own)
                    if (emptyAllowed && choices.Count == 0) break;
                    if (choices.Count < MinChoices) problems.Add(P($"give at least {MinChoices.ToString(CultureInfo.InvariantCulture)} choices."));
                    else if (choices.Select(c => c.Value).Distinct(StringComparer.Ordinal).Count() != choices.Count) problems.Add(P("each choice needs its own value."));
                    break;
                case ChecklistStepTypes.Signature:
                    if (string.IsNullOrWhiteSpace(s.Meaning)) problems.Add(P("choose what the signature means."));
                    break;
                case ChecklistStepTypes.Photo:
                    if (s.MinCount is < 1) problems.Add(P("ask for at least one photo."));
                    break;
                case ChecklistStepTypes.Text:
                    if (s.MaxLength is < 1) problems.Add(P("allow at least one character."));
                    break;
            }

            if (s.BeforeStart && string.IsNullOrWhiteSpace(s.BlockMode)) problems.Add(P("a before-start step needs a block mode (hard stop or warn with a reason)."));
        }

        foreach (var item in safety.Where(i => i.Kind == ChecklistSafetyKinds.Loto && i.DocumentRevisionId is null))
        {
            problems.Add(new PublishProblem(null, null, $"Lockout/tagout \"{item.Text}\": pin the procedure revision (no \"latest\")."));
        }

        return problems;
    }

    /// <summary>TV2: only a draft's content may change.</summary>
    public static bool Editable(string versionState) => versionState == ChecklistVersionStates.Draft;

    /// <summary>TV1: null when a new draft may be opened from this version.</summary>
    public static string? DraftRefusal(string fromState, bool openDraftExists) =>
        fromState != ChecklistVersionStates.Published ? ChecklistCodes.VersionNotPublished : openDraftExists ? ChecklistCodes.DraftOpen : null;

    /// <summary>TV3: publish only from draft.</summary>
    public static string? PublishRefusal(string versionState) => versionState == ChecklistVersionStates.Draft ? null : ChecklistCodes.VersionNotDraft;

    /// <summary>TV4: abandon only from draft.</summary>
    public static string? AbandonRefusal(string versionState) => versionState == ChecklistVersionStates.Draft ? null : ChecklistCodes.VersionNotDraft;

    /// <summary>TV3: publishing another version supersedes the published one; others keep their state.</summary>
    public static string StateWhenAnotherPublished(string versionState) =>
        versionState == ChecklistVersionStates.Published ? ChecklistVersionStates.Superseded : versionState;
}

// ---------- pure resolution rules (spec 5 copy at creation, 6 resolution order) ----------

public sealed record AttachmentRule(string TargetKind, Guid TargetId, bool AutoAttach);

/// <summary>PublishedVersionId null = never published; Withdrawn = checklist_template.status withdrawn.</summary>
public sealed record CandidateTemplate(Guid TemplateId, Guid? PublishedVersionId, bool Withdrawn, IReadOnlyList<AttachmentRule> Rules);

public sealed record AssetRef(Guid AssetId, Guid ClassId);

/// <summary>Attached: copied onto the order (explicit, then auto-attach, each once); Offered: the picker's other candidates.</summary>
public sealed record ChecklistResolution(IReadOnlyList<Guid> Attached, IReadOnlyList<Guid> Offered);

public static class ChecklistResolver
{
    public static ChecklistResolution Resolve(IReadOnlyList<Guid> explicitIds, IReadOnlyList<CandidateTemplate> templates, Guid typeId, IReadOnlyList<AssetRef> assets)
    {
        var attached = new List<Guid>();
        foreach (var id in explicitIds)
        {
            if (!attached.Contains(id)) attached.Add(id);
        }

        var assetIds = assets.Select(a => a.AssetId).ToHashSet();
        var classIds = assets.Select(a => a.ClassId).ToHashSet();
        bool Matches(AttachmentRule r) => r.TargetKind switch
        {
            ChecklistTargetKinds.WorkOrderType => r.TargetId == typeId,
            ChecklistTargetKinds.AssetClass => classIds.Contains(r.TargetId),
            ChecklistTargetKinds.Asset => assetIds.Contains(r.TargetId),
            _ => false,
        };

        var live = templates.Where(t => !t.Withdrawn && t.PublishedVersionId is not null).ToList();
        foreach (var t in live.Where(t => t.Rules.Any(r => r.AutoAttach && Matches(r))))
        {
            if (!attached.Contains(t.TemplateId)) attached.Add(t.TemplateId);
        }

        var offered = live.Where(t => !attached.Contains(t.TemplateId) && t.Rules.Any(Matches)).Select(t => t.TemplateId).Distinct().ToList();
        return new ChecklistResolution(attached, offered);
    }

    /// <summary>F59: null when an explicit choice may be copied.</summary>
    public static string? ExplicitRefusal(CandidateTemplate template) =>
        template.Withdrawn ? ChecklistCodes.TemplateWithdrawn : template.PublishedVersionId is null ? ChecklistCodes.TemplateNotPublished : null;

    /// <summary>Spec 5: once per asset line (repeat_per_asset with lines) or once for the order (null).</summary>
    public static IReadOnlyList<Guid?> CopyTargets(bool repeatPerAsset, IReadOnlyList<Guid> assetLineIds) =>
        repeatPerAsset && assetLineIds.Count > 0 ? [.. assetLineIds.Select(l => (Guid?)l)] : [null];
}

// ---------- pure step rules (spec 5.1 ST1-ST6, 7.1, 7.2) ----------

public sealed record StepSnapshot(Guid Id, Guid? WorkOrderAssetId, string StepType, string Label, bool Required, string Result, decimal? MinValue,
    decimal? MaxValue, int? MaxLength, int? MinCount, IReadOnlyList<ChoiceDefinition>? Choices);

public sealed record StepInput(string Result, string? Value, string? ChoiceValue, int PhotoCount, string? SkipReason);

/// <summary>Errors: field name to messages (the ValidationException shape); empty when the input is accepted.</summary>
public sealed record StepOutcome(string Result, string? ValueText, decimal? ValueNumber, bool OutOfTolerance, IReadOnlyDictionary<string, string[]> Errors);

public static class StepResultRules
{
    /// <summary>The longest stored value text (work_order_step.value_text).</summary>
    public const int ValueTextMax = 4000;

    /// <summary>The longest skip reason (work_order_step.skip_reason).</summary>
    public const int SkipReasonMax = 500;

    /// <summary>ST1/ST2/ST3/ST5: the stored outcome of one input on one step.</summary>
    public static StepOutcome Evaluate(StepSnapshot step, StepInput input)
    {
        var errors = new Dictionary<string, string[]>();
        StepOutcome Refused(string field, string message)
        {
            errors[field] = [message];
            return new StepOutcome(input.Result, null, null, false, errors);
        }

        if (input.Result == StepResults.Skipped)
        {
            var reason = input.SkipReason?.Trim();
            if (string.IsNullOrEmpty(reason)) return Refused("skipReason", "Say why the step is skipped.");
            if (reason.Length > SkipReasonMax) return Refused("skipReason", $"Keep the reason to {SkipReasonMax.ToString(CultureInfo.InvariantCulture)} characters.");
            return new StepOutcome(StepResults.Skipped, null, null, false, errors);
        }

        if (input.Result == StepResults.NotApplicable) return new StepOutcome(StepResults.NotApplicable, null, null, false, errors);

        switch (step.StepType)
        {
            case ChecklistStepTypes.Check:
                if (input.Result is not (StepResults.Passed or StepResults.Failed)) return Refused("result", "Choose Pass or Fail.");
                return new StepOutcome(input.Result, null, null, false, errors);

            case ChecklistStepTypes.Number:
            {
                if (input.Result is not (StepResults.Done or StepResults.Failed)) return Refused("result", "Enter the reading.");
                var typed = input.Value?.Trim();
                if (string.IsNullOrEmpty(typed) || !TryParseNumber(typed, out var number)) return Refused("value", "Enter a number, for example 7.125.");
                if (typed.Length > ValueTextMax) return Refused("value", "The number is too long.");
                return new StepOutcome(input.Result, typed, number, OutOfTolerance(number, step.MinValue, step.MaxValue), errors);
            }

            case ChecklistStepTypes.Text:
            {
                if (input.Result is not (StepResults.Done or StepResults.Failed)) return Refused("result", "Enter the text.");
                var text = input.Value?.Trim();
                if (string.IsNullOrEmpty(text)) return Refused("value", "Enter the text.");
                var max = Math.Min(step.MaxLength ?? ValueTextMax, ValueTextMax);
                if (text.Length > max) return Refused("value", $"Keep it to {max.ToString(CultureInfo.InvariantCulture)} characters.");
                return new StepOutcome(input.Result, text, null, false, errors);
            }

            case ChecklistStepTypes.Photo:
            {
                if (input.Result is not (StepResults.Done or StepResults.Failed)) return Refused("result", "Add the photos.");
                var needed = Math.Max(step.MinCount ?? 1, 1);
                if (input.PhotoCount < needed) return Refused("photoIds", $"Add at least {needed.ToString(CultureInfo.InvariantCulture)} photo(s).");
                return new StepOutcome(input.Result, null, null, false, errors);
            }

            case ChecklistStepTypes.PickList:
            {
                if (input.Result is not (StepResults.Done or StepResults.Failed)) return Refused("result", "Choose one of the choices.");
                var value = input.ChoiceValue?.Trim();
                var choice = (step.Choices ?? []).FirstOrDefault(c => c.Value == value);
                if (string.IsNullOrEmpty(value) || choice is null) return Refused("choiceValue", "Choose one of the choices.");
                return new StepOutcome(choice.Fails || input.Result == StepResults.Failed ? StepResults.Failed : StepResults.Done, choice.Value, null, false, errors);
            }

            default:
                return Refused("result", "This step is recorded by signing.");
        }
    }

    /// <summary>A number as typed: optional sign, digits, at most one decimal point, no exponent, no spaces.</summary>
    public static bool TryParseNumber(string typed, out decimal value) =>
        decimal.TryParse(typed, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);

    /// <summary>Spec 7.2: outside [min, max] inclusive; an open bound never flags.</summary>
    public static bool OutOfTolerance(decimal value, decimal? min, decimal? max) => (min is { } lo && value < lo) || (max is { } hi && value > hi);

    /// <summary>ST1 / F56 guard by order status and step type.</summary>
    public static string? RecordRefusal(string orderStatus, bool beforeStart, string stepType)
    {
        if (orderStatus is WorkOrderStatuses.Completed or WorkOrderStatuses.Closed or WorkOrderStatuses.Cancelled or WorkOrderStatuses.Declined) return ChecklistCodes.StepLocked;
        if (stepType == ChecklistStepTypes.Signature) return ChecklistCodes.SignatureRequired;
        if (orderStatus == WorkOrderStatuses.InProgress) return null;
        if (beforeStart && orderStatus is WorkOrderStatuses.Approved or WorkOrderStatuses.Planned or WorkOrderStatuses.Scheduled) return null;
        return ChecklistCodes.NotInProgress;
    }

    private static readonly string[] NothingFoundBlockingTypes = [ChecklistStepTypes.Number, ChecklistStepTypes.Photo, ChecklistStepTypes.Signature];

    /// <summary>R4b SG1 guard of a signature step signed through POST /signatures: the same order rules as recording, without the signature refusal.</summary>
    public static string? SignRefusal(string orderStatus, bool beforeStart)
    {
        if (orderStatus is WorkOrderStatuses.Completed or WorkOrderStatuses.Closed or WorkOrderStatuses.Cancelled or WorkOrderStatuses.Declined) return ChecklistCodes.StepLocked;
        if (orderStatus == WorkOrderStatuses.InProgress) return null;
        if (beforeStart && orderStatus is WorkOrderStatuses.Approved or WorkOrderStatuses.Planned or WorkOrderStatuses.Scheduled) return null;
        return ChecklistCodes.NotInProgress;
    }

    /// <summary>ST4: the required number, photo and signature steps of the scope still pending.</summary>
    public static IReadOnlyList<StepSnapshot> NothingFoundMissing(IReadOnlyList<StepSnapshot> scope) =>
        [.. scope.Where(s => s.Required && s.Result == StepResults.Pending && NothingFoundBlockingTypes.Contains(s.StepType))];

    /// <summary>ST4: the steps "nothing found" passes - the pending check steps of the scope.</summary>
    public static IReadOnlyList<Guid> NothingFoundTargets(IReadOnlyList<StepSnapshot> scope) =>
        [.. scope.Where(s => s.StepType == ChecklistStepTypes.Check && s.Result == StepResults.Pending).Select(s => s.Id)];

    /// <summary>ST6 guard: a follow-up only from a failed step.</summary>
    public static string? FollowUpRefusal(string result) => result == StepResults.Failed ? null : ChecklistCodes.StepNotFailed;

    /// <summary>C10 / F58: the required steps without a result.</summary>
    public static IReadOnlyList<StepSnapshot> MissingForCompletion(IReadOnlyList<StepSnapshot> steps) =>
        [.. steps.Where(s => s.Required && s.Result == StepResults.Pending)];
}

// ---------- API shapes: templates (C1-C3) ----------

public sealed record AttachmentInput(string? TargetKind, Guid? TargetId, bool? AutoAttach);

public sealed record CreateChecklistTemplate(Guid? Id, string? Name, string? Kind, string? Description, bool? ProducesInspectionRecord, bool? Regulated,
    IReadOnlyList<AttachmentInput>? Attachments);

public sealed record EditChecklistTemplate(string? Name, string? Description, bool? ProducesInspectionRecord, bool? Regulated, IReadOnlyList<AttachmentInput>? Attachments,
    int? RowVersion);

public sealed record ChoiceInput(string? Value, string? Label, bool? Fails);

public sealed record StepDefinitionInput(Guid? Id, int? Sequence, string? StepType, string? Label, string? HelpText, bool? Required, bool? BeforeStart, string? BlockMode,
    bool? RepeatPerAsset, Guid? UnitValueId, decimal? MinValue, decimal? MaxValue, Guid? MeterId, int? MaxLength, int? MinCount, bool? AllowBeforeAfter, string? Meaning,
    Guid? SignerRoleId, IReadOnlyList<ChoiceInput>? Choices, string? OnFail, IReadOnlyList<Guid>? NotifyRoleIds, IReadOnlyList<Guid>? NotifyUserIds, Guid? FollowUpTypeId,
    bool? OfferOutOfService,
    // Run 9 R1b (PEN-07-AC4): a calculated step names its calculation, version, parameter set, input map, result and pass result
    string? CalculationName = null, int? CalculationVersion = null, string? ParameterSetCode = null, IReadOnlyDictionary<string, string>? InputMap = null,
    string? ResultName = null, string? PassResultName = null,
    string? LimitKey = null, string? OnOutOfRange = null, // Run 9 R6 (PEN-44): a number step's stored-limit key and its out-of-range action
    bool? NoteRequiredOnRange = null); // Run 13b R3 (HCF-44, M261): a reading outside its limit needs a note (number steps only)

public sealed record SafetyItemInput(Guid? Id, string? Kind, string? Text, Guid? PpeValueId, Guid? PermitTemplateId, Guid? DocumentRevisionId, bool? Required);

public sealed record SaveChecklistVersion(string? ChangeNote, IReadOnlyList<StepDefinitionInput>? Steps, IReadOnlyList<SafetyItemInput>? SafetyItems, int? RowVersion);

/// <summary>Body of draft, publish, abandon and withdraw.</summary>
public sealed record ChecklistVersionAction(string? ChangeNote, string? Reason, int? RowVersion);

public sealed record AttachmentView(Guid Id, string TargetKind, Guid TargetId, string TargetLabel, bool AutoAttach);

public sealed record ChecklistVersionSummary(Guid Id, int VersionNo, string State, string? ChangeNote, DateTimeOffset? PublishedAt, string? PublishedByName, DateTimeOffset CreatedAt);

public sealed record ChecklistTemplateListItem(Guid Id, string Name, string Kind, string Status, bool ProducesInspectionRecord, Guid? CurrentVersionId, int? CurrentVersionNo,
    DateTimeOffset? LastPublishedAt, bool HasDraft, IReadOnlyList<AttachmentView> Attachments, int RowVersion);

public sealed record ChecklistTemplatePage(IReadOnlyList<ChecklistTemplateListItem> Items, int Total);

public sealed record ChecklistTemplateView(Guid Id, string Name, string Kind, string? Description, bool ProducesInspectionRecord, bool Regulated, string Status,
    Guid? CurrentVersionId, DateTimeOffset? WithdrawnAt, IReadOnlyList<AttachmentView> Attachments, IReadOnlyList<ChecklistVersionSummary> Versions, int RowVersion,
    IReadOnlyList<string>? CurrentStepLabels = null); // Run 12 R4 (SAF-57-AC6): the step labels of the version in force (the items a starter lists)

public sealed record StepDefinitionView(Guid Id, int Sequence, string StepType, string Label, string? HelpText, bool Required, bool BeforeStart, string? BlockMode,
    bool RepeatPerAsset, Guid? UnitValueId, string? UnitLabel, decimal? MinValue, decimal? MaxValue, Guid? MeterId, int? MaxLength, int? MinCount, bool AllowBeforeAfter,
    string? Meaning, Guid? SignerRoleId, IReadOnlyList<ChoiceDefinition> Choices, string OnFail, IReadOnlyList<Guid> NotifyRoleIds, IReadOnlyList<Guid> NotifyUserIds,
    Guid? FollowUpTypeId, bool OfferOutOfService,
    string? CalculationName = null, int? CalculationVersion = null, string? ParameterSetCode = null, IReadOnlyDictionary<string, string>? InputMap = null,
    string? ResultName = null, string? PassResultName = null, // Run 9 R1b (PEN-07-AC4)
    string? LimitKey = null, string OnOutOfRange = "none"); // Run 9 R6 (PEN-44)

public sealed record SafetyItemView(Guid Id, int Sequence, string Kind, string? Text, Guid? PpeValueId, string? PpeLabel, Guid? PermitTemplateId, string? PermitName,
    bool? PermitLegallyRequired, Guid? DocumentRevisionId, string? DocumentRevisionLabel, bool Required);

public sealed record ChecklistVersionView(Guid Id, Guid TemplateId, int VersionNo, string State, string? ChangeNote, DateTimeOffset? PublishedAt, string? PublishedByName,
    DateTimeOffset? SupersededAt, DateTimeOffset? AbandonedAt, IReadOnlyList<StepDefinitionView> Steps, IReadOnlyList<SafetyItemView> SafetyItems,
    IReadOnlyList<PublishProblem> Problems, int RowVersion);

// ---------- API shapes: permit and work order templates (C12) ----------

/// <remarks>Run 12 R2 (S17j, F513): the mode selector trio (group, the pack flag that decides, the flag value that picks this template); all three or none; a person only.</remarks>
public sealed record SavePermitTemplate(Guid? Id, string? Name, bool? LegallyRequired, int? ValidityHours, bool? RequiresNumber, bool? Active, int? RowVersion,
    string? SelectorGroup = null, string? SelectorFlagCode = null, bool? SelectorWhenFlag = null);

public sealed record PermitTemplateView(Guid Id, string Name, bool LegallyRequired, int? ValidityHours, bool RequiresNumber, bool Active, Guid? PackId, DateTimeOffset? RetiredAt,
    int RowVersion);

public sealed record SaveWorkOrderTemplate(Guid? Id, string? Name, string? Title, string? Description, Guid? TypeId, Guid? PriorityId, Guid? AssetClassId,
    decimal? EstimatedHours, Guid? ChecklistTemplateId, IReadOnlyList<Guid>? RequiredQualificationTypeIds, bool? PlannedWork, int? RowVersion);

public sealed record WorkOrderTemplateView(Guid Id, string Name, string Title, string? Description, Guid? TypeId, string? TypeLabel, Guid? PriorityId, string? PriorityLabel,
    Guid? AssetClassId, string? AssetClassName, decimal? EstimatedHours, Guid? ChecklistTemplateId, string? ChecklistTemplateName, IReadOnlyList<Guid> RequiredQualificationTypeIds,
    bool PlannedWork, string Status, DateTimeOffset? RetiredAt, int RowVersion);

/// <summary>Body of retire (permit and work order templates).</summary>
public sealed record RetireTemplateRequest(string? Reason, int? RowVersion);

/// <summary>A checklist the add form offers for the chosen type and assets (spec 6; the picker when several non-auto candidates).</summary>
public sealed record ChecklistCandidate(Guid TemplateId, string Name, string Kind, bool AutoAttach, int? VersionNo);

// ---------- API shapes: steps on a work order (C5-C9) ----------

public sealed record StepProgress(int Done, int Total);

public sealed record WorkOrderStepView(Guid Id, Guid WorkOrderId, Guid? WorkOrderAssetId, int Sequence, Guid SourceTemplateId, string TemplateName, Guid SourceVersionId,
    int VersionNo, Guid SourceStepId, string StepType, string Label, string? HelpText, bool Required, bool BeforeStart, string? BlockMode, string? Unit, decimal? MinValue,
    decimal? MaxValue, int? MaxLength, int? MinCount, bool AllowBeforeAfter, IReadOnlyList<ChoiceDefinition> Choices, string OnFail, bool OfferOutOfService, string Result,
    string? ValueText, decimal? ValueNumber, bool OutOfTolerance, string? ToleranceMessage, string? ChoiceValue, string? Note, string? SkipReason, Guid? CompletedBy,
    string? CompletedByName, DateTimeOffset? OccurredAt, DateTimeOffset? RecordedAt, bool LateEntry, Guid? FollowUpWorkOrderId, IReadOnlyList<Guid> PhotoIds, int RowVersion,
    Guid? SignatureId = null, string? Meaning = null, // R4b F64: the signature of a signed signature step and the step's meaning label
    Guid? CalculationRunId = null) // Run 9 R1b (PEN-07-AC4): the run whose result a calculated step shows (result "pass" or "fail")
{
    /// <summary>Run 9 R6 (PEN-44): the limit key the step's range came from and what an out-of-range reading does.</summary>
    public string? LimitKey { get; init; }

    public string OnOutOfRange { get; init; } = "none";

    /// <summary>Run 9 R6 (PEN-45): the measuring instrument named on the reading, and the reason given for an overdue or out-of-service one.</summary>
    public Guid? InstrumentAssetId { get; init; }

    public string? InstrumentReason { get; init; }

    /// <summary>
    /// Run 15 R7 (FDA-41, spec 3.6): the confirm-only offers of a failed or skipped step whose pack step lists on_fail_record_types (record type
    /// code, its name, the draft-from route); empty otherwise. Nothing is created until a person confirms through draftFromUrl.
    /// </summary>
    public IReadOnlyList<StepOfferView> Offers { get; init; } = [];
}

/// <summary>Run 15 R7 (FDA-41): an offer of a step: POST draftFromUrl {sourceKind "step", sourceId the step id, recordTypeCode} after a person confirms.</summary>
public sealed record StepOfferView(string RecordTypeCode, string Label, string DraftFromUrl);

public sealed record WorkOrderStepGroup(Guid? WorkOrderAssetId, Guid? AssetId, string? AssetName, string? EquipmentIdentifier, StepProgress Progress,
    IReadOnlyList<WorkOrderStepView> Steps);

public sealed record WorkOrderStepsView(Guid WorkOrderId, StepProgress Progress, IReadOnlyList<WorkOrderStepGroup> Groups);

public sealed record RecordStepRequest(string? Result, string? Value, string? ChoiceValue, IReadOnlyList<Guid>? PhotoIds, string? Note, string? SkipReason,
    DateTimeOffset? OccurredAt, string? LateReason, int? RowVersion,
    Guid? InstrumentAssetId = null, string? InstrumentReason = null, // Run 9 R6 (PEN-45): the instrument of a reading step
    string? Unit = null); // Run 15 R6 (Developer F1690): the unit of a reading on a number step that has none (1 to 20 characters, trimmed)

public sealed record NothingFoundRequest(Guid? WorkOrderAssetId, DateTimeOffset? OccurredAt, string? LateReason);

public sealed record NothingFoundResult(int Passed, StepProgress Progress);

public sealed record StepPhotoView(Guid Id, Guid FileId, Guid StepId, string ContentType, long SizeBytes);

public sealed record FollowUpRequest(IReadOnlyList<Guid>? OtherStepIds, bool? CreateNew);

// ---------- API shapes: inspection records (C11) ----------

public sealed record InspectionReadingView(Guid Id, Guid StepId, int Sequence, string StepType, string Result, string Label, string? ValueText, decimal? ValueNumber,
    string? Unit, decimal? ToleranceMin, decimal? ToleranceMax, bool? InTolerance, string? Note);

public sealed record InspectionRecordListItem(Guid Id, Guid WorkOrderId, Guid? WorkOrderAssetId, Guid? AssetId, string? EquipmentIdentifier, Guid ChecklistTemplateId,
    string? Description, DateTimeOffset OccurredAt, DateTimeOffset RecordedAt, string InspectorName, string Result, string State, Guid? SupersededBy);

public sealed record InspectionRecordView(Guid Id, Guid WorkOrderId, string WorkOrderNumber, Guid? WorkOrderAssetId, Guid? AssetId, string? AssetName, Guid ChecklistTemplateId,
    Guid ChecklistVersionId, int VersionNo, DateTimeOffset OccurredAt, DateTimeOffset RecordedAt, bool LateEntry, string? LateReason, string SiteTimeZone, Guid InspectorUserId,
    string InspectorName, Guid? InspectorSignatureId, string? EquipmentIdentifier, string? Description, string Result, string State, Guid? SupersedesId, Guid? SupersededBy,
    DateTimeOffset? SupersededAt, IReadOnlyList<InspectionReadingView> Readings);
