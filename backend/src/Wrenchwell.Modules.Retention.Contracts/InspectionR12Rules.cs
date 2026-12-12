namespace Wrenchwell.Modules.Retention.Contracts;

// Run 12 R3 (periodic inspection, SAF-25 to SAF-33; Functional Spec Safety R3 sections 3.1, 3.6, 9; Addendum S11, S12, S40; forks F503).
// CONTRACT written red first by the QA Engineer (the shapes the unit tests Wrenchwell.Tests.Unit/Run12/InspectionRulesTests assume); the
// Developer implemented the members at the R3 build. Pure functions, nothing here touches the database; the site-local date of an instant
// comes from Packs.Contracts (IANA zones under invariant globalization).

/// <summary>The five register statuses of RPT-16 (spec 3.6), as stored in report rows.</summary>
public static class InspectionRegisterStatuses
{
    public const string Overdue = "overdue";
    public const string NeverInspected = "never_inspected";
    public const string DueSoon = "due_soon";
    public const string EventTriggered = "event_triggered";
    public const string Current = "current";
}

/// <summary>
/// The facts the register status is derived from, all on the site-local date (site time zone). <paramref name="DueDate"/> is the open clock's
/// due date (the hard maximum date); <paramref name="HasCertifiedInspection"/> is true when a locked lockout_inspection exists for the
/// procedure; <paramref name="ActiveMarker"/> an active procedure_inspection_marker; <paramref name="OpenUseTask"/> an open
/// safety.proc_inspection_use task; <paramref name="WarnLeadDays"/> the first warn lead of the clock template (60).
/// </summary>
public sealed record InspectionRegisterFacts(DateOnly Today, DateOnly DueDate, bool HasCertifiedInspection, bool ActiveMarker, bool OpenUseTask, int WarnLeadDays = 60);

/// <summary>
/// Spec 3.6 / SAF-33: overdue (today after the due date) &gt; never_inspected (no certified inspection, not yet overdue) &gt; due_soon (due within
/// the first warn lead, or a use task open) &gt; event_triggered (active marker, no open use task, maximum outside the lead) &gt; current.
/// </summary>
public static class InspectionRegisterRules
{
    /// <summary>The register status of one procedure.</summary>
    public static string Status(InspectionRegisterFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Today > facts.DueDate) return InspectionRegisterStatuses.Overdue;
        if (!facts.HasCertifiedInspection) return InspectionRegisterStatuses.NeverInspected;
        if (facts.DueDate.DayNumber - facts.Today.DayNumber <= facts.WarnLeadDays || facts.OpenUseTask) return InspectionRegisterStatuses.DueSoon;
        return facts.ActiveMarker ? InspectionRegisterStatuses.EventTriggered : InspectionRegisterStatuses.Current;
    }

    /// <summary>The sort rank of a status (0 = overdue first ... 4 = current); an unknown status ranks after current.</summary>
    public static int Rank(string status) => status switch
    {
        InspectionRegisterStatuses.Overdue => 0,
        InspectionRegisterStatuses.NeverInspected => 1,
        InspectionRegisterStatuses.DueSoon => 2,
        InspectionRegisterStatuses.EventTriggered => 3,
        InspectionRegisterStatuses.Current => 4,
        _ => 5,
    };
}

/// <summary>
/// SAF-25 / S40: the hard maximum of safety.proc_inspection. The due date is the anchor date (first approval, or the inspection date of the last
/// certified inspection, site-local) plus the clock template's hard maximum in calendar months, clamped to the month's last day (with the shipped
/// 12: 2026-03-31 -&gt; 2027-03-31; 2028-02-29 -&gt; 2029-02-28). The anniversary is the last allowed day: overdue from the first instant of the next
/// site-local day. Run 12 R4 (F776, stack rule PLT-37): the months are pack DATA (clock_templates hard_max_months with its citation), handed in,
/// never a literal here ([RuleGoverned]: the no-literal scan covers this type).
/// </summary>
[Wrenchwell.SharedKernel.RuleGoverned]
public static class InspectionClockRules
{
    /// <summary>The due date (hard maximum) counted from <paramref name="anchor"/>.</summary>
    public static DateOnly DueFrom(DateOnly anchor, int hardMaximumMonths) => anchor.AddMonths(hardMaximumMonths); // DateOnly.AddMonths clamps to the last day of the month

    /// <summary>The successor's due date after a certified inspection that occurred at <paramref name="occurredAt"/> (its site-local date + the hard maximum).</summary>
    public static DateOnly SuccessorDue(DateTimeOffset occurredAt, string timeZoneId, int hardMaximumMonths) =>
        DueFrom(Wrenchwell.Packs.Contracts.LayoutVersionResolver.LocalDate(occurredAt, timeZoneId), hardMaximumMonths);

    /// <summary>True when the site-local date of <paramref name="now"/> is after <paramref name="due"/> (S40).</summary>
    public static bool IsOverdue(DateOnly due, DateTimeOffset now, string timeZoneId) => Wrenchwell.Packs.Contracts.LayoutVersionResolver.LocalDate(now, timeZoneId) > due;
}

/// <summary>
/// SAF-27 / S12: the look-back of the procedure-user set (work-order assignees of pinning orders, lockout applicants), as long as the clock
/// template's hard maximum. The window runs from the inspection date minus that many calendar months (inclusive) to the inspection date
/// (inclusive), site-local dates. Run 12 R4 (F776): the months are handed in from the pack data.
/// </summary>
[Wrenchwell.SharedKernel.RuleGoverned]
public static class ProcedureUserWindow
{
    /// <summary>The first day of the window (inclusive).</summary>
    public static DateOnly Start(DateOnly inspectionDate, int windowMonths) => inspectionDate.AddMonths(-windowMonths);

    /// <summary>True when a use on <paramref name="usedOn"/> falls inside the window of <paramref name="inspectionDate"/>.</summary>
    public static bool Contains(DateOnly usedOn, DateOnly inspectionDate, int windowMonths) => usedOn >= Start(inspectionDate, windowMonths) && usedOn <= inspectionDate;
}

/// <summary>
/// A layout condition (S5e, R3 required_if; B-11 canonical shape required_when {field_key, equals | in[]}): the field is required at certify
/// only when the value of <paramref name="FieldKey"/> is one of <paramref name="In"/> (ordinal, a bool compared as "true"/"false").
/// </summary>
public sealed record PackRequiredWhen(string FieldKey, IReadOnlyList<string> In);

/// <summary>One certify field with an optional condition and its label (the label names the field in the message).</summary>
public sealed record PackCertifyField(string Code, string Label, string? RequiredAt, PackRequiredWhen? RequiredWhen = null);

/// <summary>
/// SAF-28, SAF-30 / F503: required-at-certify with conditions. A field is required at the final signature when required_at is "certify", or
/// when its condition holds (then required_at is implied); null, empty and whitespace-only are missing. Codes in layout order.
/// </summary>
public static class PackConditionalCertifyRules
{
    /// <summary>The missing codes in layout order (empty when complete); the first one is the field the message names.</summary>
    public static IReadOnlyList<string> Missing(IReadOnlyList<PackCertifyField> fields, IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(values);
        var missing = new List<string>();
        foreach (var f in fields)
        {
            if (IsRequired(f, values) && (!values.TryGetValue(f.Code, out var v) || string.IsNullOrWhiteSpace(v))) missing.Add(f.Code);
        }

        return missing;
    }

    /// <summary>True when the field is required for these values (required_at certify, or its condition holds).</summary>
    public static bool IsRequired(PackCertifyField field, IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(values);
        if (string.Equals(field.RequiredAt, PackCertifyRules.RequiredAtCertify, StringComparison.Ordinal)) return true;
        return field.RequiredWhen is { } when && values.TryGetValue(when.FieldKey, out var control) && control is not null && when.In.Contains(control, StringComparer.Ordinal);
    }
}
