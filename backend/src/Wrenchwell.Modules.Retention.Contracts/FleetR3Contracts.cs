namespace Wrenchwell.Modules.Retention.Contracts;

// ---------- Run 13 R3 (Pack B Fleet, maintenance, retention and periodic inspection: FLT-21, FLT-22, FLT-36 to FLT-40; Functional Spec Fleet R3
// sections 3, 5, 7; build contract r3_contract.md items 2 to 6, 9). Generic: no pack, record type or flag code is named here; the layouts and
// the pack's retention_policies carry the data. ----------

/// <summary>The audit events of the round the Retention module owns (spec 7, contract 2; each a backticked row of docs/audit/event-catalog.md).</summary>
public static class FleetMaintenanceEvents
{
    /// <summary>A pack added (or versioned) a policy slot on a registered core record type (a platform job record of the loader, F555).</summary>
    public const string CorePolicyAdded = "records.retentionpolicy.core_policy_added";

    /// <summary>The final signature of a component-set record by its own inspector (slot whose signing event is certified).</summary>
    public const string PeriodicCertified = "records.periodic.certified";

    /// <summary>The failed components of a signed component-set record became a corrective work order (before the lock, same transaction).</summary>
    public const string FailureOrdersCreated = "records.periodic.failure_orders_created";

    /// <summary>A follow-up record was linked to its original (the layout's follow-up role).</summary>
    public const string FollowupLinked = "records.periodic.followup_linked";

    /// <summary>The final signature of an outside record (slot whose signing event is outside_recorded): recorded, never certified.</summary>
    public const string OutsideRecorded = "records.periodic.outside_recorded";

    /// <summary>A pack record page (report or summary) was printed; written before the page is answered (no unaudited print).</summary>
    public const string PackRecordPrinted = "records.packrecord.printed";
}

/// <summary>The refusal codes of the round (contract 3: existing codes are reused where they exist).</summary>
public static class FleetMaintenanceCodes
{
    /// <summary>422: a follow-up names a component key that is not in the original's set.</summary>
    public const string ComponentNotInOriginal = "component_not_in_original";

    /// <summary>409: the summary of a record whose final signature is missing.</summary>
    public const string SummaryRequiresSigned = "summary_requires_signed_report";

    /// <summary>409: the summary of a set whose latest result of a component is not a pass (the failing labels are listed).</summary>
    public const string SummaryRequiresAllPass = "summary_requires_all_pass";
}

/// <summary>The kinds of printed page (records.packrecord.printed kind).</summary>
public static class PackPrintKinds
{
    public const string Report = "report";
    public const string Summary = "summary";
}

/// <summary>
/// GET /pack-records/{id}/print and /summary (FLT-38; seam P10): the page model a lazy screen renders. Dates are site-local; ValidThrough is the
/// derived valid-through date of the record's set (null when none); QrSvg is a server-generated QR of the signed-in record link.
/// </summary>
public sealed record PackRecordPrintView(string Kind, Guid RecordId, string RecordTypeCode, string Title, DateOnly? InspectionDate, IReadOnlyList<DateOnly> FollowUpDates,
    string? EntityName, string? EntityAddress, string? CompanyNumber, string? SerialNumber, string? Statement, DateOnly? ValidThrough, bool Signed, string QrSvg, string? Note,
    IReadOnlyList<PackPrintComponent> Components, IReadOnlyDictionary<string, string?> Fields, string? SignerName, DateTimeOffset? SignedAt)
{
    /// <summary>Run 15 R1 (REC-07, spec Pack D R1 4.11): every signature of the record in slot order (record-level signatures last); additive.</summary>
    public IReadOnlyList<PackPrintSignature> Signatures { get; init; } = [];

    /// <summary>Run 15 R4 (REC-52, RC4): the linked outside signature scans with their label (attachments, never signatures); additive.</summary>
    public IReadOnlyList<PackOutsideSignatureView> OutsideSignatures { get; init; } = [];

    /// <summary>
    /// Run 15 R8 (FDA-48, spec 3.3; additive): the facility (the record's site) on its own line beside the entity, when the record's layout asks
    /// for the identity block (print_identity): the site name, its address, the occurred-at and recorded-at in the site's time zone (the zone
    /// named), and the performer by printed name as of signing (the first signature, else the record's creator). Null otherwise.
    /// </summary>
    public string? FacilityName { get; init; }

    public string? FacilityAddress { get; init; }

    public string? OccurredAtSite { get; init; }

    public string? RecordedAtSite { get; init; }

    public string? PerformerNamePrinted { get; init; }

    /// <summary>Run 15 R8 (FDA-47-AC4, RC7): initials derived from the printed name at render (never stored), only while the layout's initials setting is on.</summary>
    public string? PerformerInitials { get; init; }
}

/// <summary>
/// Run 15 R8 (FDA-47-AC4, RC7): the initials shown beside a printed name (derived at render, never stored): the first letter of the first and of
/// the last word, upper case; one word gives one letter; a blank name gives none.
/// </summary>
public static class PrintedNames
{
    public static string? Initials(string? name)
    {
        var words = (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return null;
        var first = char.ToUpperInvariant(words[0][0]).ToString();
        return words.Length == 1 ? first : first + char.ToUpperInvariant(words[^1][0]);
    }
}

/// <summary>Run 15 R1 (REC-07): one signature block of the print page: printed name, time, meaning and its stored label, level and version.</summary>
public sealed record PackPrintSignature(int? SlotNo, string SignerName, string? MeaningLabel, string Meaning, DateTimeOffset SignedAt, string Level, int RecordVersion, bool VersionCurrent);

/// <summary>One component of the printed set: the latest result of its key across the set and the date of that result.</summary>
public sealed record PackPrintComponent(string Key, string Label, string Result, DateOnly? Date);

/// <summary>
/// One clock slot of a record's retention (FLT-21, FLT-22; seam P6): the anchor the slot's policy names, its site-local date and the end date
/// (anchor date plus the period of the slot's policy in force).
/// </summary>
public sealed record RetentionSlotView(int ClockSlot, string AnchorEvent, DateOnly AnchorDate, DateOnly? EndDate);

/// <summary>The slots of a record and whether a slot policy applies to it at all (a record with slot policies and a missing anchor has no end date).</summary>
public sealed record RetentionSlotsResult(bool SlotPoliciesApply, IReadOnlyList<RetentionSlotView> Slots)
{
    /// <summary>
    /// Run 15 Gate 4 (D22, FDA-49-AC1; additive): when EVERY applicable slot has an end date, the end the stamping pass would record (the latest
    /// slot end, the pass's own rule) and the policy of that slot; null while any applicable slot lacks its anchor. Computed at read, never stored.
    /// </summary>
    public DateOnly? ComputedRetainUntil { get; init; }

    public Guid? ComputedPolicyId { get; init; }
}

/// <summary>Run 13 R3 (FLT-21): reads the slot stamps of a record (any module that shows a retention view).</summary>
public interface IRetentionSlots
{
    Task<RetentionSlotsResult> SlotsAsync(string recordTypeCode, Guid recordId, CancellationToken ct = default);
}
