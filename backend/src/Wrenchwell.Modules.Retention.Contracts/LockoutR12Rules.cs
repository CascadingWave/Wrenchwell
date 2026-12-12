using System.Globalization;

namespace Wrenchwell.Modules.Retention.Contracts;

// Run 12 R5 (per-job lockout record, SAF-37 to SAF-44; Functional Spec Safety R5 sections 2 to 4, 9; Addendum S5, S16, S22, S27, S39, S41;
// forks F501 to F504, F532; B-3, B-31). CONTRACT SKELETON written red first by the QA Engineer (QA22): the names and pure-rule shapes the unit
// tests (Wrenchwell.Tests.Unit/Run12/LockoutRulesTests) and the integration tests (Run12/R12LockoutSupport.cs) assume. The constants are the
// agreed names; every rule member throws until the Developer implements it. This assembly references only SharedKernel; nothing here touches
// the database.

/// <summary>The codes of the shipped lockout structure (record types, entry kinds, statuses, step codes, notification types, the review template).</summary>
public static class LockoutValues
{
    public const string RecordType = "lockout_record";
    public const string ExchangeType = "procedure_exchange";

    // entry kinds of the lockout_record layout (B-3: R1 pack_record_entry columns, fields immutable at insert)
    public const string Device = "device";
    public const string Step = "step";
    public const string Notification = "notification";
    public const string Participant = "participant";
    public const string Responsible = "responsible";
    public const string HandoverAck = "handover_ack";
    public const string RemovalException = "removal_exception";

    // statuses (layout data; forward moves only)
    public const string Applied = "applied";
    public const string Removed = "removed";
    public const string RemovedByOther = "removed_by_other";
    public const string Done = "done";
    public const string Skipped = "skipped";
    public const string Open = "open";
    public const string Recorded = "recorded";
    public const string Active = "active";
    public const string Left = "left";
    public const string Current = "current";
    public const string Transferred = "transferred";

    // the step codes in rule order (apply) and the release steps (S16: never blocking, out of order is flagged)
    public static readonly string[] ApplySteps =
        ["energy_hazard_knowledge", "shutdown", "isolation", "device_application", "stored_energy_relieved", "verification_of_isolation"];

    public const string VerificationContinues = "verification_continues";
    public static readonly string[] ReleaseSteps = ["area_inspected", "employees_positioned", "affected_notified_after"];

    // notification types (manifest, S26) and the review task template (S1)
    public const string OpenAtCompletionType = "lockout_open_at_completion";
    public const string NoResponsibleType = "lockout_no_responsible";
    public const string RemovedByOtherType = "lockout_removed_by_other";
    public const string RemovedByOtherReview = "lockout_removed_by_other_review";

    /// <summary>The procedure header field (layout data, S16) that offers removal by another person.</summary>
    public const string RemovalExceptionField = "removal_exception_defined";
}

/// <summary>The audit events R5 adds (F504/B-6: entry events fold into records.packentry.*; the create is records.packrecord.created).</summary>
public static class LockoutEvents
{
    public const string OpenAtCompletion = "records.lockoutrecord.open_at_completion";
    public const string ShiftEndAlerted = "records.lockoutrecord.shift_end_alerted";
}

/// <summary>The refusal codes and texts of the lockout routes (spec 5; the entries' acceptance texts).</summary>
public static class LockoutCodes
{
    public const string EntryActorIsCaller = "entry_actor_is_caller";
    public const string EntryActorIsCallerText = "A device is recorded under the person who applies it. Ask that person to record it.";
    public const string WorkOrderClosed = "work_order_closed";
    public const string WorkOrderClosedText = "This work order is closed. Open the lockout record on a new work order.";
    public const string RevisionNotApproved = "revision_not_approved";
    public const string ProcedureRequired = "procedure_required";
    public const string SkipReasonRequired = "skip_reason_required";
    public const string SkipReasonRequiredText = "Enter a reason for skipping this step (3 to 500 characters).";
    public const string RemovalByApplierOnly = "removal_by_applier_only";
    public const string RemovalByApplierOnlyText = "Only the person who applied this device can record its removal.";
    public const string EntryAlreadyRemoved = "entry_already_removed";
    public const string RemovalExceptionNotDefined = "removal_exception_not_defined";
    public const string RemovalExceptionNotDefinedText = "The pinned procedure does not define removal by another person. The option is not available.";
    public const string ParticipantHasAppliedDevice = "participant_has_applied_device";
    public const string ParticipantHasAppliedDeviceText = "Remove your device before leaving the group.";
    public const string NotTheIncomingEmployee = "not_the_incoming_employee";
    public const string NotTheCurrentResponsible = "not_the_current_responsible";
    public const string NoHandoverPending = "no_handover_pending";
    public const string HandoverSamePerson = "handover_same_person";
    public const string CloseRequirementsOpen = "close_requirements_open";
    public const string FieldsInvalid = "fields_invalid";
    public const string Forbidden = "forbidden";

    // warnings (never a block, D6)
    public const string NotAuthorizedForProcedure = "not_authorized_for_procedure";
    public const string AffectedNotNotifiedBefore = "affected_not_notified_before_application";
    public const string ReleaseStepsIncomplete = "release_steps_incomplete";
    public const string NoCoordinatorText = "No overall coordinator named";
    public const string ShiftEndNotSetText = "Shift end is not set for this site; no shift-end alert is sent";
}

/// <summary>SAF-42, SAF-44, SAF-40: the notifier dedupe keys (one notice per recipient per key).</summary>
public static class LockoutDedupeKeys
{
    /// <summary>lockout_open_at_completion:{recordId}:{yyyy-MM-dd} (the site-local date of the sweep).</summary>
    public static string OpenAtCompletion(Guid recordId, DateOnly siteLocalDate) =>
        string.Create(CultureInfo.InvariantCulture, $"{LockoutValues.OpenAtCompletionType}:{recordId:D}:{siteLocalDate:yyyy-MM-dd}");

    /// <summary>lockout_no_responsible:{recordId}:{shiftEndUtc:yyyyMMddHHmm} (the shift end in UTC).</summary>
    public static string NoResponsible(Guid recordId, DateTimeOffset shiftEndUtc) =>
        string.Create(CultureInfo.InvariantCulture, $"{LockoutValues.NoResponsibleType}:{recordId:D}:{shiftEndUtc.UtcDateTime:yyyyMMddHHmm}");

    /// <summary>lockout_removed_by_other:{entryId} (the device entry).</summary>
    public static string RemovedByOther(Guid deviceEntryId) => $"{LockoutValues.RemovedByOtherType}:{deviceEntryId:D}";
}

/// <summary>One working period of the site calendar for a weekday (local times in the site zone; end after start, PLT-39).</summary>
public sealed record SitePeriod(TimeOnly Start, TimeOnly End);

/// <summary>SAF-42 / S16: the shift end from the site calendar (never invented).</summary>
public static class LockoutShiftRules
{
    /// <summary>
    /// The shift end of <paramref name="localDate"/> in UTC: the latest end of the day's working periods in <paramref name="timeZoneId"/>; null
    /// when the calendar has no period that day (no shift end: no alert, the screen says so).
    /// </summary>
    public static DateTimeOffset? ShiftEndUtc(DateOnly localDate, IReadOnlyList<SitePeriod> periods, string timeZoneId) 
    {
        ArgumentNullException.ThrowIfNull(periods);
        if (periods.Count == 0) return null;
        var end = periods.Max(p => p.End);
        var zone = Wrenchwell.Packs.Contracts.LayoutVersionResolver.Zone(timeZoneId);
        var local = localDate.ToDateTime(end, DateTimeKind.Unspecified);
        // a wall time inside a spring-forward gap does not exist: the clock reads that time one hour later
        if (zone.IsInvalidTime(local)) local = local.AddHours(1);
        // Run 12 R6 cluster G (F882): a wall time inside the fall-back hour happens twice; the shift end is deliberately the EARLIER instant of
        // the pair (the larger offset, daylight time), so an open-lockout alert never comes late
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    /// <summary>An alert is due when there is a shift end, now is at or after it, the record opened before it and no responsible is current.</summary>
    public static bool AlertDue(DateTimeOffset now, DateTimeOffset? shiftEndUtc, DateTimeOffset openedAt, bool hasCurrentResponsible) =>
        shiftEndUtc is { } end && !hasCurrentResponsible && now >= end && openedAt < end;
}

/// <summary>A refusal decided by a pure rule: Status 0 means allowed (then <see cref="Outcome"/> names the result).</summary>
public sealed record LockoutDecision(int Status, string? Code, string? Outcome)
{
    public bool Allowed => Status == 0;
}

/// <summary>The three facts of a removal by another person (SAF-40): who verified the applier is not at the facility and when, the contact efforts, the informed choice.</summary>
public sealed record RemovalFacts(string? VerifiedBy, DateTimeOffset? VerifiedAt, string? ContactEfforts, string? ApplierInformed, DateTimeOffset? InformedAt);

/// <summary>SAF-39, SAF-40, SAF-41: the device and participant rules (who may move what; forward only).</summary>
public static class LockoutEntryRules
{
    /// <summary>
    /// Removal by the caller: an entry already removed or removed_by_other is 409 entry_already_removed; a caller who is not the applier is 403
    /// removal_by_applier_only; else allowed with outcome "removed".
    /// </summary>
    public static LockoutDecision Remove(string currentStatus, Guid applier, Guid caller) =>
        IsRemoved(currentStatus) ? new(409, LockoutCodes.EntryAlreadyRemoved, null)
        : applier != caller ? new(403, LockoutCodes.RemovalByApplierOnly, null)
        : new(0, null, LockoutValues.Removed);

    /// <summary>True for the two removed statuses (forward only: a removed device takes no second move).</summary>
    public static bool IsRemoved(string status) =>
        string.Equals(status, LockoutValues.Removed, StringComparison.Ordinal) || string.Equals(status, LockoutValues.RemovedByOther, StringComparison.Ordinal);

    /// <summary>
    /// Removal by another person, checked in this order: no pack_records.approve 403 forbidden; the pinned procedure does not define the exception
    /// 409 removal_exception_not_defined; already removed 409 entry_already_removed; else allowed with outcome "removed_by_other".
    /// </summary>
    public static LockoutDecision RemoveByOther(string currentStatus, bool exceptionDefined, bool callerHoldsApprove) =>
        !callerHoldsApprove ? new(403, LockoutCodes.Forbidden, null)
        : !exceptionDefined ? new(409, LockoutCodes.RemovalExceptionNotDefined, null)
        : IsRemoved(currentStatus) ? new(409, LockoutCodes.EntryAlreadyRemoved, null)
        : new(0, null, LockoutValues.RemovedByOther);

    /// <summary>
    /// The invalid facts (empty when valid), each "field needs ..." naming the request field: verifiedBy 2 to 200 characters, verifiedAt present and
    /// not after <paramref name="now"/>, contactEfforts 10 to 1000 characters ("contactEfforts needs 10 to 1000 characters"), applierInformed
    /// informed or before_resuming, informedAt present when informed. Lengths count the trimmed text.
    /// </summary>
    public static IReadOnlyList<string> FactsInvalid(RemovalFacts facts, DateTimeOffset now) 
    {
        ArgumentNullException.ThrowIfNull(facts);
        var problems = new List<string>();
        var by = facts.VerifiedBy?.Trim() ?? "";
        if (by.Length is < 2 or > 200) problems.Add("verifiedBy needs 2 to 200 characters");
        if (facts.VerifiedAt is not { } at) problems.Add("verifiedAt needs a time");
        else if (at > now) problems.Add("verifiedAt needs a time that is not in the future");
        var efforts = facts.ContactEfforts?.Trim() ?? "";
        if (efforts.Length is < 10 or > 1000) problems.Add("contactEfforts needs 10 to 1000 characters");
        var informed = facts.ApplierInformed?.Trim();
        if (informed is not ("informed" or "before_resuming")) problems.Add("applierInformed needs informed or before_resuming");
        else if (informed == "informed" && facts.InformedAt is null) problems.Add("informedAt needs the time the applier was informed");
        else if (informed == "informed" && facts.InformedAt > now) problems.Add("informedAt needs a time that is not in the future");
        return problems;
    }

    /// <summary>Leaving the group with any applied device of the caller is 409 participant_has_applied_device; else allowed ("left").</summary>
    public static LockoutDecision Leave(int appliedDevicesOfCaller) =>
        appliedDevicesOfCaller > 0 ? new(409, LockoutCodes.ParticipantHasAppliedDevice, null) : new(0, null, LockoutValues.Left);

    /// <summary>An entry names a person: only the caller (422 entry_actor_is_caller otherwise; a null name means the caller).</summary>
    public static LockoutDecision ActorIsCaller(Guid caller, Guid? named) =>
        named is { } n && n != caller ? new(422, LockoutCodes.EntryActorIsCaller, null) : new(0, null, null);
}

/// <summary>SAF-38 / S16: the step rules (never blocking; out of order is flagged, a skip needs a reason).</summary>
public static class LockoutStepRules
{
    /// <summary>
    /// True when <paramref name="code"/> is in <paramref name="sequence"/> and a code earlier in the sequence has no row in
    /// <paramref name="recorded"/> (done or skipped rows both count as recorded). A code outside the sequence is never out of order.
    /// </summary>
    public static bool IsOutOfOrder(string code, IReadOnlyList<string> sequence, IReadOnlyCollection<string> recorded) 
    {
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(recorded);
        var index = -1;
        for (var i = 0; i < sequence.Count; i++) if (string.Equals(sequence[i], code, StringComparison.Ordinal)) { index = i; break; }
        for (var i = 0; i < index; i++) if (!recorded.Contains(sequence[i])) return true;
        return false;
    }

    private static readonly string[] Methods = ["try_start", "test_instrument", "other"];

    /// <summary>True when the code is a step code of the shipped structure (apply, release or verification_continues).</summary>
    public static bool IsKnownCode(string code) =>
        LockoutValues.ApplySteps.Contains(code, StringComparer.Ordinal) || LockoutValues.ReleaseSteps.Contains(code, StringComparer.Ordinal)
        || string.Equals(code, LockoutValues.VerificationContinues, StringComparison.Ordinal);

    /// <summary>
    /// The refusal code for a step request, or null when valid: skipped needs a reason of 3 to 500 characters (trimmed) - skip_reason_required;
    /// open is allowed only for verification_continues, a code outside apply, release and verification_continues, verification_of_isolation done
    /// without a method (try_start, test_instrument, other) or without verifiedAt, other without a method note, a verifiedAt after
    /// <paramref name="now"/> or before <paramref name="openedAt"/> - fields_invalid.
    /// </summary>
    public static string? Problem(string code, string status, string? reason, string? method, string? methodNote, DateTimeOffset? verifiedAt, DateTimeOffset openedAt,
        DateTimeOffset now) 
    {
        if (string.IsNullOrWhiteSpace(code) || !IsKnownCode(code)) return LockoutCodes.FieldsInvalid;
        switch (status)
        {
            case LockoutValues.Skipped:
                var r = reason?.Trim() ?? "";
                return r.Length is < 3 or > 500 ? LockoutCodes.SkipReasonRequired : null;
            case LockoutValues.Open:
                return string.Equals(code, LockoutValues.VerificationContinues, StringComparison.Ordinal) ? null : LockoutCodes.FieldsInvalid;
            case LockoutValues.Done:
                if (string.Equals(code, "verification_of_isolation", StringComparison.Ordinal))
                {
                    if (method is null || !Methods.Contains(method, StringComparer.Ordinal)) return LockoutCodes.FieldsInvalid;
                    if (method == "other" && string.IsNullOrWhiteSpace(methodNote)) return LockoutCodes.FieldsInvalid;
                    if (verifiedAt is null) return LockoutCodes.FieldsInvalid;
                }
                if (verifiedAt is { } v && (v > now || v < openedAt)) return LockoutCodes.FieldsInvalid;
                return null;
            default:
                return LockoutCodes.FieldsInvalid;
        }
    }

    /// <summary>The end of verification_continues needs continuesReason work_ended or hazard_ended (fields_invalid otherwise; null when valid).</summary>
    public static string? EndProblem(string? continuesReason) =>
        continuesReason is "work_ended" or "hazard_ended" ? null : LockoutCodes.FieldsInvalid;
}

/// <summary>SAF-42 / spec 3.4: the handover state machine (off-going then on-coming; each acknowledgment under its own user).</summary>
public static class LockoutHandoverRules
{
    /// <summary>
    /// <paramref name="side"/> offgoing: the caller must be the current responsible (403 not_the_current_responsible), toUserId must be set and
    /// differ from the caller (409 handover_same_person), outcome "pending". oncoming: a pending handover must exist (409 no_handover_pending),
    /// the caller must be its toUserId (403 not_the_incoming_employee), outcome "transferred". Any other side is 422 fields_invalid.
    /// </summary>
    public static LockoutDecision Decide(Guid? currentResponsible, Guid? pendingTo, string side, Guid caller, Guid? toUserId) => side switch
    {
        "offgoing" => currentResponsible != caller ? new(403, LockoutCodes.NotTheCurrentResponsible, null)
            : toUserId is null ? new(422, LockoutCodes.FieldsInvalid, null)
            : toUserId == caller ? new(409, LockoutCodes.HandoverSamePerson, null)
            : new(0, null, "pending"),
        "oncoming" => pendingTo is null ? new(409, LockoutCodes.NoHandoverPending, null)
            : pendingTo != caller ? new(403, LockoutCodes.NotTheIncomingEmployee, null)
            : new(0, null, LockoutValues.Transferred),
        _ => new(422, LockoutCodes.FieldsInvalid, null),
    };
}

/// <summary>
/// One data-driven close requirement of a layout (S39 close_requires; generic, no lockout branch in core). Kinds:
/// <list type="bullet">
/// <item>all_in_status: every entry of <see cref="EntryKind"/> has a status in <see cref="Statuses"/>; one open item per entry, the
/// <see cref="Message"/> with {code} replaced by the entry's code (default the code).</item>
/// <item>latest_in_status: for each code of <see cref="EntryKind"/>, the latest row (highest seq) has a status in <see cref="Statuses"/>; the open
/// item is the code.</item>
/// <item>codes_present: each code of <see cref="Codes"/> has a latest row of <see cref="EntryKind"/> with a status in <see cref="Statuses"/>
/// (statuses null: any row); the open item is the code. <see cref="Or"/>, when set, satisfies the same code instead.</item>
/// <item>slots_signed: each slot of <see cref="Slots"/> is signed; the open item "Slot {n} ({label}) is not signed.", or (Run 12 R6b, R6-D1)
/// the <see cref="Message"/> when the layout gives one, with {slot} and {label} replaced.</item>
/// </list>
/// Run 12 R5b (R5-D4): the entry kinds name an open item in words when the layout gives them: a <see cref="Message"/> on any kind (slots_signed
/// since Run 12 R6b), with {code} and {label} replaced ({label} = the entry kind's code label from the layout's code_labels, see
/// <see cref="CloseFacts.CodeLabels"/>; default the code); with no message the item is that label when one exists, else the code (as before).
/// </summary>
public sealed record CloseRequirement(string Kind, string? EntryKind = null, IReadOnlyList<string>? Statuses = null, IReadOnlyList<string>? Codes = null,
    IReadOnlyList<int>? Slots = null, string? Message = null, CloseRequirement? Or = null);

/// <summary>An entry as the evaluator sees it: its kind, its code (the device id, the step code; for a notification its phase), status and seq.</summary>
public sealed record CloseEntry(string EntryKind, string? Code, string Status, int Seq);

/// <summary>
/// The facts a close is decided on. Run 12 R5b (R5-D4): <paramref name="CodeLabels"/> maps an entry kind to its code labels (layout data
/// code_labels, for example a step code to the step's name) so an open item is named in words.
/// </summary>
public sealed record CloseFacts(IReadOnlyList<CloseEntry> Entries, IReadOnlyCollection<int> SignedSlots, IReadOnlyDictionary<int, string>? SlotLabels = null,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? CodeLabels = null);

/// <summary>
/// Run 12 R5b (R5-D4): an open item - the code it concerns (the entry's code, the required code, or "slot:n") and its words. Run 12 review fix
/// L4 (fixitems_r5b 4), the contract: the codes array of the 409 close_requirements_open is NOT only entry codes - a slots_signed item carries
/// the synthetic code "slot:n" (n the slot number, never in the words), so a consumer must not read every code as an entry code. Two codes that
/// share one label give two items with the same words and distinct codes.
/// </summary>
public sealed record CloseItem(string Code, string Text);

/// <summary>S39: the generic close_requires evaluator PackRecordService.ChangeStatusAsync runs before a closing status (409 close_requirements_open).</summary>
public static class PackCloseRequirements
{
    /// <summary>The open items in requirement order, then entry order (empty when the record may close).</summary>
    public static IReadOnlyList<string> OpenItems(IReadOnlyList<CloseRequirement> requires, CloseFacts facts) => [.. Open(requires, facts).Select(i => i.Text)];

    /// <summary>Run 12 R5b (R5-D4): the open items with the code each concerns (the 409 body's items are the words, its codes the codes).</summary>
    public static IReadOnlyList<CloseItem> Open(IReadOnlyList<CloseRequirement> requires, CloseFacts facts)
    {
        ArgumentNullException.ThrowIfNull(requires);
        ArgumentNullException.ThrowIfNull(facts);
        var open = new List<CloseItem>();
        foreach (var r in requires) open.AddRange(Evaluate(r, facts));
        return open;
    }

    private static IEnumerable<CloseItem> Evaluate(CloseRequirement r, CloseFacts facts)
    {
        var ofKind = facts.Entries.Where(e => string.Equals(e.EntryKind, r.EntryKind, StringComparison.Ordinal)).OrderBy(e => e.Seq).ToList();
        switch (r.Kind)
        {
            case "all_in_status":
                foreach (var e in ofKind.Where(e => !InStatus(r.Statuses, e.Status))) yield return Named(r, e.Code ?? "", facts);
                break;
            case "latest_in_status":
                foreach (var g in ofKind.GroupBy(e => e.Code ?? "").OrderBy(g => g.Min(e => e.Seq)))
                    if (!InStatus(r.Statuses, g.MaxBy(e => e.Seq)!.Status)) yield return Named(r, g.Key, facts);
                break;
            case "codes_present":
                foreach (var code in r.Codes ?? [])
                    if (!CodePresent(r, code, facts) && (r.Or is null || !AllPresent(r.Or, facts))) yield return Named(r, code, facts);
                break;
            case "slots_signed":
                foreach (var slot in r.Slots ?? [])
                    if (!facts.SignedSlots.Contains(slot))
                        yield return new CloseItem(string.Create(CultureInfo.InvariantCulture, $"slot:{slot}"), SlotText(r, slot, facts));
                break;
            default:
                throw new InvalidOperationException($"Unknown close requirement kind '{r.Kind}'.");
        }
    }

    // Run 12 R6b (R6-D1): a slots_signed rule with a message names the open slot by that message ({slot} and {label} replaced; label default
    // "Slot n"); no message: "Slot {n} ({label}) is not signed." as before
    private static string SlotText(CloseRequirement r, int slot, CloseFacts facts)
    {
        var label = facts.SlotLabels is not null && facts.SlotLabels.TryGetValue(slot, out var l) ? l : null;
        var n = slot.ToString(CultureInfo.InvariantCulture);
        if (r.Message is { Length: > 0 } m)
            return OnePass(m, ("{slot}", n), ("{label}", label ?? "Slot " + n)); // Run 12 review fix L4: one pass, a replaced text is never expanded again
        return label is not null
            ? string.Create(CultureInfo.InvariantCulture, $"Slot {slot} ({label}) is not signed.")
            : string.Create(CultureInfo.InvariantCulture, $"Slot {slot} is not signed.");
    }

    // R5-D4: the message with {code} and {label}; no message: the label when the layout names the code, else the code (unchanged). Run 12 review
    // fix L4 (fixitems_r5b 4): both tokens are replaced in ONE pass, so a label that itself contains "{code}" (or a code containing "{label}")
    // stays as written; the code stays visible in CloseItem.Code
    private static CloseItem Named(CloseRequirement r, string code, CloseFacts facts)
    {
        var label = r.EntryKind is { } kind && facts.CodeLabels is not null && facts.CodeLabels.TryGetValue(kind, out var labels) && labels.TryGetValue(code, out var l) ? l : null;
        var text = r.Message is { } m ? OnePass(m, ("{label}", label ?? code), ("{code}", code)) : label ?? code;
        return new CloseItem(code, text);
    }

    /// <summary>Run 12 review fix L4: <paramref name="template"/> with each token replaced by its value in one left-to-right pass (values are never rescanned).</summary>
    private static string OnePass(string template, params (string Token, string Value)[] tokens)
    {
        var sb = new System.Text.StringBuilder(template.Length);
        var i = 0;
        while (i < template.Length)
        {
            var hit = Array.FindIndex(tokens, t => string.CompareOrdinal(template, i, t.Token, 0, t.Token.Length) == 0);
            if (hit < 0)
            {
                sb.Append(template[i]);
                i++;
                continue;
            }

            sb.Append(tokens[hit].Value);
            i += tokens[hit].Token.Length;
        }

        return sb.ToString();
    }

    // the alternative satisfies the item when every one of its codes is present
    private static bool AllPresent(CloseRequirement alt, CloseFacts facts) => (alt.Codes ?? []).All(c => CodePresent(alt, c, facts));

    private static bool CodePresent(CloseRequirement r, string code, CloseFacts facts)
    {
        var latest = facts.Entries
            .Where(e => string.Equals(e.EntryKind, r.EntryKind, StringComparison.Ordinal) && string.Equals(e.Code, code, StringComparison.Ordinal))
            .MaxBy(e => e.Seq);
        return latest is not null && InStatus(r.Statuses, latest.Status);
    }

    private static bool InStatus(IReadOnlyList<string>? statuses, string status) => statuses is null || statuses.Contains(status, StringComparer.Ordinal);
}
