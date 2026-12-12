using Wrenchwell.Modules.Tenancy.Contracts;
namespace Wrenchwell.Modules.Work.Contracts;

// ---------- after the seal (Run 3 R6b): addenda, correction requests, reopen, follow-up, retention banner, labour rates ----------
// Contract R6b F105-F112 with F115-F117; Functional Spec Closeout v1 sections 4, 6.1 V6, 6.3 SL2-SL5, 9.1, 9.2, 10.2, 13.

/// <summary>The R6b audit events (three segments). Reopen and follow-up use WorkOrderEvents.Reopened and WorkOrderEvents.FollowUpCreated.</summary>
public static class AddendumEvents
{
    public const string Added = "workorders.addendum.added";
    public const string CorrectionRequested = "workorders.correction.requested";
    public const string CorrectionFiled = "workorders.correction.filed";
    public const string CorrectionDeclined = "workorders.correction.declined";
    public const string LaborRateChanged = "workorders.laborrate.changed";
}

/// <summary>Audit entity types of the round.</summary>
public static class AddendumEntityTypes
{
    public const string Addendum = "work_order_addendum";
    public const string CorrectionRequest = "work_order_correction_request";
    public const string LaborRate = "labor_rate";
}

/// <summary>The R6b refusal codes (wo_sealed is WorkOrderCodes.Sealed; use_addendum stays on the R5a time and file routes, F117).</summary>
public static class AddendumCodes
{
    public const string NotSealed = "wo_not_sealed";
    public const string RequestDecided = "wo_correction_decided";
    public const string FollowUpNotAllowed = "wo_follow_up_not_allowed";

    /// <summary>The member of a wo_sealed refusal that offers the addendum (F105 / F117: "offer": "addendum").</summary>
    public const string OfferKey = "offer";

    public const string OfferAddendum = "addendum";
}

/// <summary>Notification types of the round (seeded with templates in system-seed.json).</summary>
public static class AddendumNotices
{
    public const string CorrectionRequested = "work_order_correction_requested";
    public const string Reopened = "work_order_reopened";
}

/// <summary>The input an addendum is checked on (pure; the old value is never an input: the server reads it from the record).</summary>
public sealed record AddendumInput(string? Reason, string? TargetKind, Guid? TargetId, string? FieldName, string? NewValue, string? Body, string? CostImpactNote,
    bool HasAttachment);

/// <summary>
/// The addendum rules (spec 4, 6.3 SL2, 9.2 rules 3-4; F105, F112): the target kinds, the sealed status that takes addenda, the field
/// checks and the next sequence number per order. The labels a screen and a print use are here word for word.
/// </summary>
public static class AddendumRules
{
    public const string Label = "Addendum";
    public const string CommentLabel = "Comment (not an addendum)";
    public const string CommentsHeading = "Comments after closing - not a correction";

    /// <summary>The reason cap (M042 reason 1 to 1000).</summary>
    public const int ReasonMax = 1000;

    /// <summary>The new value and body cap (M042 up to 4000).</summary>
    public const int TextMax = 4000;

    /// <summary>The field name cap (M042 1 to 100).</summary>
    public const int FieldNameMax = 100;

    public const string TargetField = "field";
    public const string TargetTimeEntry = "time_entry";
    public const string TargetStep = "step";
    public const string TargetAttachment = "attachment";
    public const string TargetCost = "cost";
    public const string TargetOther = "other";

    private static readonly string[] Kinds = [TargetField, TargetTimeEntry, TargetStep, TargetAttachment, TargetCost, TargetOther];

    /// <summary>The six target kinds, in the spec's order.</summary>
    public static IReadOnlyList<string> TargetKinds => Kinds;

    /// <summary>The target kinds that name a row of the order (target id required).</summary>
    public static bool NeedsTargetId(string? kind) => kind is TargetTimeEntry or TargetStep or TargetAttachment;

    /// <summary>SL2: addenda exist only on a sealed (Closed) order.</summary>
    public static bool Allowed(string orderStatus) => orderStatus == WorkOrderStatuses.Closed;

    /// <summary>Field errors (empty when valid): reason required and capped; kind in the list; the field or the row named; something recorded.</summary>
    public static IReadOnlyDictionary<string, string> Errors(AddendumInput input)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var reason = input.Reason?.Trim();
        if (string.IsNullOrEmpty(reason)) errors["reason"] = "Give the reason for the addendum.";
        else if (reason.Length > ReasonMax) errors["reason"] = $"Keep the reason to {ReasonMax} characters.";
        if (input.TargetKind is null || !Kinds.Contains(input.TargetKind, StringComparer.Ordinal))
        {
            errors["targetKind"] = "Choose what is corrected: a field, a time entry, a step, an attachment, the cost or other.";
        }

        var field = input.FieldName?.Trim();
        if (input.TargetKind == TargetField && string.IsNullOrEmpty(field)) errors["fieldName"] = "Choose the field that is corrected.";
        else if (field is { Length: > FieldNameMax }) errors["fieldName"] = $"Keep the field name to {FieldNameMax} characters.";
        if (NeedsTargetId(input.TargetKind) && input.TargetId is null) errors["targetId"] = "Choose the record that is corrected.";
        if (input.NewValue is { Length: > TextMax }) errors["newValue"] = $"Keep the new value to {TextMax} characters.";
        if (input.Body is { } b && b.Trim().Length > TextMax) errors["body"] = $"Keep the text to {TextMax} characters.";
        if (input.CostImpactNote is { } c && c.Trim().Length > ReasonMax) errors["costImpactNote"] = $"Keep the cost note to {ReasonMax} characters.";
        if (input.NewValue is null && string.IsNullOrWhiteSpace(input.Body) && !input.HasAttachment && !errors.ContainsKey("body"))
        {
            errors["body"] = "Give the corrected value, a text or a file.";
        }

        return errors;
    }

    /// <summary>Max + 1 of the order's sequence numbers; 1 for the first (gaps are never reused).</summary>
    public static int NextSeq(IEnumerable<int> existing)
    {
        var max = 0;
        foreach (var s in existing) max = Math.Max(max, s);
        return max + 1;
    }
}

/// <summary>F107: one "Ask for a fix" entry point, routed by the order's status.</summary>
public static class CorrectionRouting
{
    public const string TimeEntryCorrection = "time_entry_correction";
    public const string CorrectionRequest = "work_order_correction_request";

    public static string For(string orderStatus) => orderStatus == WorkOrderStatuses.Closed ? CorrectionRequest : TimeEntryCorrection;
}

/// <summary>SL3/SL4: a correction request is requested, then once filed or declined.</summary>
public static class CorrectionRequestStates
{
    public const string Requested = "requested";
    public const string Filed = "filed";
    public const string Declined = "declined";

    public static bool CanDecide(string state) => state == Requested;
}

/// <summary>The facts the reopen guard decides on (pure).</summary>
/// <remarks>Run 4 R1b CO-1 (CSE-15 ruling 3, F19): the window counts from <see cref="FirstClosedAt"/> (a later close never restarts it) by business
/// date in <see cref="SiteTimeZone"/> (the order's site zone); <see cref="LastClosedAt"/> stays for the "no close time" refusal of imported orders.</remarks>
public sealed record ReopenFacts(string Status, bool? SealedRegulated, string CloseoutLevel, bool TypeRegulatedLive, DateTimeOffset? LastClosedAt,
    DateTimeOffset? FirstClosedAt = null, string? SiteTimeZone = null);

/// <summary>The reopen verdict: allowed, or the refusal code, the reason in words and (window) the last allowed date.</summary>
public sealed record ReopenVerdict(bool Allowed, string? Code, string? Reason, DateOnly? LastAllowedDate);

/// <summary>
/// WO15 / SL5 (F90, F91, F108): only a Closed order; a sealed regulated record never (addenda only, whatever the window); otherwise inside
/// the window counted from the last close (inclusive: exactly the window is still inside). The window is rule data
/// (closeout.reopen_window_days), passed in, never a literal.
/// </summary>
public static class ReopenRules
{
    public const string SealedRegulatedCode = "wo_sealed_regulated";
    public const string WindowCode = "wo_reopen_window";
    public const string RegulatedReason = "Regulated records take addenda only";

    /// <summary>F91: the snapshot when present (closed after M041); else the live rule (level regulated_inspection or the type's flag).</summary>
    public static bool IsSealedRegulated(bool? snapshot, string closeoutLevel, bool typeRegulatedLive) =>
        snapshot ?? (closeoutLevel == CloseoutLevels.RegulatedInspection || typeRegulatedLive);

    public static ReopenVerdict Check(ReopenFacts facts, int windowDays, DateTimeOffset now)
    {
        if (facts.Status != WorkOrderStatuses.Closed)
        {
            return new ReopenVerdict(false, WorkOrderCodes.InvalidTransition, "Only a closed work order can be reopened.", null);
        }

        if (IsSealedRegulated(facts.SealedRegulated, facts.CloseoutLevel, facts.TypeRegulatedLive)) return new ReopenVerdict(false, SealedRegulatedCode, RegulatedReason, null);
        if ((facts.FirstClosedAt ?? facts.LastClosedAt) is not { } closed)
        {
            // fail closed: an order with no close time (imported, sealed on load) cannot be placed in the window
            return new ReopenVerdict(false, WindowCode, "This work order has no close time, so the reopen window cannot apply. Record an addendum.", null);
        }

        // CO-1: business dates in the site zone, from the FIRST close (never exact hours, never the UTC date)
        var zone = string.IsNullOrWhiteSpace(facts.SiteTimeZone) ? "UTC" : facts.SiteTimeZone;
        var last = SiteDateMath.ToSiteLocalDate(closed, zone).AddDays(windowDays);
        if (SiteDateMath.ToSiteLocalDate(now, zone) > last)
        {
            return new ReopenVerdict(false, WindowCode,
                $"The reopen window of {windowDays} days from the first close ended on {last:yyyy-MM-dd} ({zone}). Record an addendum instead.", last);
        }

        return new ReopenVerdict(true, null, null, last);
    }

    /// <summary>Whole days left in the window (never below 0).</summary>
    public static int DaysLeft(DateTimeOffset lastClosedAt, int windowDays, DateTimeOffset now)
    {
        var left = lastClosedAt.AddDays(windowDays) - now;
        return left <= TimeSpan.Zero ? 0 : (int)Math.Floor(left.TotalDays);
    }

    /// <summary>V6 at reopen: every round not already superseded becomes superseded.</summary>
    public static bool SupersededAtReopen(string roundState) => roundState != "superseded";
}

/// <summary>The parent facts a follow-up is mapped from (pure).</summary>
public sealed record FollowUpParent(Guid Id, string Title, string? Description, string? CloseoutNote, string Status, Guid PriorityId, Guid LocationId,
    IReadOnlyList<Guid> AssetIds, bool PlannedWork, IReadOnlyList<Guid> FileIds);

/// <summary>The follow-up order to create (through WorkOrderCreation).</summary>
public sealed record FollowUpDraft(string Title, string? Description, Guid PriorityId, Guid LocationId, IReadOnlyList<Guid> AssetIds, bool PlannedWork,
    string Source, Guid ParentWorkOrderId, IReadOnlyList<Guid> FileIds, string TypeCode);

/// <summary>
/// Spec 10.2 (WOM-32, F109): title "Follow-up: parent title" unless one is given; description from the closeout note, else the parent's;
/// priority the parent's unless given; assets, location and files by reference; never planned; source follow_up; the parent id; type
/// corrective. No assignee, signatures, time or failure data.
/// </summary>
public static class FollowUpMapping
{
    public const string Source = WorkOrderSources.FollowUp;
    public const string TitlePrefix = "Follow-up: ";
    public const string DefaultTypeCode = "corrective";

    /// <summary>The work order title cap.</summary>
    public const int TitleMax = 200;

    public static bool Allowed(string parentStatus) => parentStatus is WorkOrderStatuses.Completed or WorkOrderStatuses.Closed;

    public static FollowUpDraft Map(FollowUpParent parent, string? title, string? description, Guid? priorityId)
    {
        var t = string.IsNullOrWhiteSpace(title) ? DefaultTitle(parent.Title) : title.Trim();
        var d = !string.IsNullOrWhiteSpace(description) ? description.Trim()
            : !string.IsNullOrWhiteSpace(parent.CloseoutNote) ? parent.CloseoutNote.Trim()
            : parent.Description;
        return new FollowUpDraft(t, d, priorityId ?? parent.PriorityId, parent.LocationId, [.. parent.AssetIds], false, Source, parent.Id, [.. parent.FileIds],
            DefaultTypeCode);
    }

    private static string DefaultTitle(string parentTitle)
    {
        var room = TitleMax - TitlePrefix.Length;
        var p = parentTitle.Trim();
        return TitlePrefix + (p.Length > room ? p[..room].TrimEnd() : p);
    }
}

// ---------- wire shapes ----------

/// <summary>POST /work-orders/{id}/addenda (H1) and the body of POST .../correction-requests/{id}/file (without correctionRequestId).</summary>
public sealed record AddAddendumRequest(string? Reason, string? TargetKind, Guid? TargetId, string? FieldName, string? NewValue, string? Body, string? CostImpactNote,
    Guid? CorrectionRequestId, CloseoutSignatureInput? Signature, DateTimeOffset? OccurredAt);

public sealed record AddendumAttachmentView(Guid Id, Guid FileId, string FileName, string ContentType, long SizeBytes, string Label, bool Photo);

/// <summary>An addendum as the detail, the addendum mode and the print show it (labelled <see cref="AddendumRules.Label"/>).</summary>
public sealed record AddendumView(Guid Id, Guid WorkOrderId, int Seq, string Label, string Reason, string TargetKind, Guid? TargetId, string? FieldName, string? OldValue,
    string? NewValue, string? Body, string? CostImpactNote, Guid? CorrectionRequestId, Guid CreatedBy, string? CreatedByName, DateTimeOffset OccurredAt,
    DateTimeOffset RecordedAt, Guid? SignatureId, IReadOnlyList<AddendumAttachmentView> Attachments,
    bool ValuesHidden = false); // CSE-11 (F153): old and new values withheld (a cost, without work_orders.view_costs); server-decided

/// <summary>POST /work-orders/{id}/correction-requests (H5; F115: the original value is read by the server).</summary>
public sealed record RequestCorrectionRequest(string? TargetKind, Guid? TargetId, string? Reason, string? RequestedValue, string? FieldName);

public sealed record DeclineCorrectionRequest(string? Reason);

public sealed record CorrectionRequestView(Guid Id, Guid WorkOrderId, string Status, string TargetKind, Guid? TargetId, string Reason, string? OriginalValue,
    string? RequestedValue, Guid RequestedBy, string? RequestedByName, DateTimeOffset RecordedAt, Guid? AddendumId, Guid? DecidedBy, string? DecidedByName,
    DateTimeOffset? DecidedAt, string? DeclineReason,
    bool ValuesHidden = false); // CSE-11 (F153): original and requested values withheld (a cost, without work_orders.view_costs); server-decided

/// <summary>POST /work-orders/{id}/reopen (WO15).</summary>
public sealed record ReopenRequest(string? Reason, int? RowVersion);

/// <summary>The reopen state of a Closed order as the detail and the reopen mode show it.</summary>
public sealed record ReopenStateView(bool Allowed, string? Code, string? Reason, DateOnly? LastAllowedDate, int DaysLeft, int WindowDays, bool MayReopen);

/// <summary>POST /work-orders/{id}/follow-ups (H8) and the "Needs more work" part of the closeout body (F116).</summary>
public sealed record CreateFollowUpRequest(Guid? ClientId, string? Title, string? Description, Guid? PriorityId);

public sealed record FollowUpItemView(Guid Id, string Number, string Title, string Status, string StatusLabel, DateTimeOffset CreatedAt);

/// <summary>GET /work-orders/{id}/retention (H9; WOM-49): the banner of the detail.</summary>
public sealed record RetentionBannerView(Guid WorkOrderId, string RecordType, string RecordTypeName, bool Regulated, string? RetentionPeriod, DateOnly? RetainUntil,
    string Status, bool LegalHold, string Label, bool DeleteAvailable, IReadOnlyList<WorkOrderRetentionSlot>? Slots = null, string? Text = null); // Run 13 R3 (FLT-21): the clock slots

/// <summary>Run 13 R3 (FLT-21, seam P6): one clock slot of the order's retention: the anchor, its site-local date and the slot's end date.</summary>
public sealed record WorkOrderRetentionSlot(int ClockSlot, string AnchorEvent, DateOnly AnchorDate, DateOnly? EndDate);

/// <summary>The banner words (WOM-49 entry: "Retention: held" or "Retention: kept").</summary>
public static class RetentionBanner
{
    public const string Held = "held";
    public const string Kept = "kept";
    public const string HeldLabel = "Retention: held";
    public const string KeptLabel = "Retention: kept";
}

/// <summary>GET /admin/labor-rates: one version of a role's rate.</summary>
public sealed record LaborRateView(Guid Id, Guid RoleId, string RoleName, decimal RatePerHourUsd, DateOnly EffectiveFrom, bool Active, string? Note, Guid CreatedBy,
    string? CreatedByName, DateTimeOffset CreatedAt);

/// <summary>POST /admin/labor-rates: always a new version (append-only; F111).</summary>
public sealed record AddLaborRateRequest(Guid? RoleId, decimal? RatePerHourUsd, DateOnly? EffectiveFrom, string? Note);
