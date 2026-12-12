namespace Wrenchwell.Modules.Food.Contracts;

/// <summary>
/// Run 15 R5 (FDA-11, spec Pack D R5 4.7): POST /api/v1/food/broken-parts. A broken or missing part found on a food-contact or food-area asset:
/// the part as text (3 to 200), kind broken or missing, the work order it was found on (optional), a note (0 to 500), when it was found
/// (optional; the database clock otherwise) and the client's record key (a replay of the key answers the record already made).
/// </summary>
public sealed record RecordBrokenPart(Guid? SiteId, Guid? AssetId, string? Part, string? Kind, Guid? WorkOrderId, string? Note, DateTimeOffset? OccurredAt, string? ClientRecordKey);

/// <summary>An offer the answer makes; nothing is created until a person confirms it (R7 builds the corrective action draft).</summary>
public sealed record FoodOffer(string Kind, bool RequiresConfirm, bool Available);

/// <summary>A broken-part record as the Food routes answer it (the record itself is a pack record: GET /pack-records/{id} reads it too).</summary>
public sealed record BrokenPartView(Guid Id, string RecordTypeCode, Guid SiteId, Guid? AssetId, string? AssetTag, string Part, string Kind, string Status, Guid? WorkOrderId,
    string? Note, DateTimeOffset? OccurredAt, string? SourceRef, DateTimeOffset CreatedAt, Guid CreatedBy)
{
    /// <summary>Only on the create answer: the confirm-only offers (FDA-11-AC1, PD28).</summary>
    public IReadOnlyList<FoodOffer>? Offers { get; init; }
}

/// <summary>Run 15 R5 (spec Pack D R5 6): the Food module's events (three segments; docs/audit/event-catalog.md).</summary>
public static class FoodEvents
{
    /// <summary>The food-contact surface value was set on an asset with open work and the food safety audience was told (once per flag assignment).</summary>
    public const string FlagChangeNoticed = "food.flag.change_noticed";

    /// <summary>A person recorded a broken or missing part (one food_broken_part record) and its notice was raised.</summary>
    public const string BrokenPartRecorded = "food.brokenpart.recorded";

    /// <summary>A non-person actor (or a person through an import, rule, sync, AI or system source) tried to record a broken part; own unit.</summary>
    public const string BrokenPartRefused = "food.brokenpart.refused";

    /// <summary>Run 15 R7 (FDA-35): a failure on equipment carrying the preventive-control flag was noticed to the food safety audience (once per source).</summary>
    public const string ControlFailureNoticed = "food.control.failure_noticed";

    /// <summary>Run 15 R7 (FDA-36): a person opened the review record of a complete-by-record review task.</summary>
    public const string ReviewRecordCreated = "food.review.record_created";

    /// <summary>Run 15 R7 (FDA-36): the signed review record completed its review task (outcome reviewed or finding recorded).</summary>
    public const string ReviewCompleted = "food.review.completed";

    /// <summary>Run 15 R7 (FDA-36): a non-person caller of the review record route was refused (own unit).</summary>
    public const string ReviewRefused = "food.review.refused";

    /// <summary>Run 15 R7 (FDA-41): a person confirmed an offer and a draft corrective action or correction was created from its source.</summary>
    public const string DraftCreated = "food.action.draft_created";

    /// <summary>Run 15 R7 (FDA-41): a non-person caller of draft-from was refused (own unit).</summary>
    public const string DraftRefused = "food.action.draft_refused";

    /// <summary>Run 15 R7 (FDA-40): a person reclassified a correction into a corrective action or back, with a reason (both records stay).</summary>
    public const string Reclassified = "food.action.reclassified";

    /// <summary>Run 15 R7 (FDA-40): a non-person caller of reclassify was refused (own unit).</summary>
    public const string ReclassifyRefused = "food.action.reclassify_refused";

    /// <summary>
    /// Run 15 R8 (FDA-56, PD10, F1620; spec Pack D R8 4.8, 6): a non-person caller (or a person through an import, sync, rule or AI source) of a
    /// protected Food write (the calibration record and edit, the instrument flag at a Food site) was refused: actor kind, source, action code and
    /// target id; one row per attempt, in its own unit (required: an unwritable row is a 500).
    /// </summary>
    public const string ActionRefused = "food.action.refused";

    /// <summary>Run 15 R8 (FDA-53, spec 3.4, 6): rows of a food_outside_records batch naming a regulated type were refused (one row per batch: the count and the code).</summary>
    public const string ImportRowRefused = "food.import.row_refused";

    public static readonly string[] All =
    [
        FlagChangeNoticed, BrokenPartRecorded, BrokenPartRefused, ControlFailureNoticed, ReviewRecordCreated, ReviewCompleted, ReviewRefused, DraftCreated,
        DraftRefused, Reclassified, ReclassifyRefused, ActionRefused, ImportRowRefused,
    ];
}

/// <summary>
/// Run 15 R8 (FDA-55; spec Pack D R8 4.7): one item of GET /api/v1/food/floor: the kind (calibration_draft, review_task, work_order), a title, the
/// asset when there is one, the due instant, the state in words (never a colour only) and the link of the existing screen that completes it.
/// </summary>
public sealed record FoodFloorItem(string Kind, string Title, Guid Id, Guid? AssetId, string? AssetTag, DateTimeOffset? DueAt, string State, bool Overdue, string Link);

/// <summary>Run 15 R8 (FDA-55): the floor list of one site for the caller (overdue first, then by due); read only.</summary>
public sealed record FoodFloorView(Guid SiteId, IReadOnlyList<FoodFloorItem> Items, DateTimeOffset AsOf);

/// <summary>
/// Run 15 R7 (FDA-41; spec Pack D R7 4.7): POST /api/v1/pack-records/draft-from: the source a person confirms an offer of (sourceKind step,
/// calibration or pack_record; its id), the record type offered, and an optional client record key (kept in the answer only; the record is keyed
/// by its source and type).
/// </summary>
public sealed record DraftFromRequest(string? SourceKind, Guid? SourceId, string? RecordTypeCode, string? ClientRecordKey);

/// <summary>Run 15 R7 (FDA-40; spec 4.9): POST /api/v1/pack-records/{id}/reclassify: the other record type, the reason (10 to 1000) and the client's operation key.</summary>
public sealed record ReclassifyRequest(string? ToRecordType, string? Reason, string? ClientOperationKey);

/// <summary>Run 15 R7 (FDA-36, FDA-40, FDA-41): a pack record a Food route made or found (read it in full through GET /pack-records/{id}).</summary>
public sealed record FoodRecordAnswer(Guid Id, string RecordTypeCode, string Status, Guid SiteId, string? SourceRef, string? SourceKind, Guid? SourceId, bool Created);

/// <summary>Run 15 R7 (FDA-41; spec 4.7 step 6): GET /api/v1/pack-records/by-source: a record opened from the source ("Records opened from this").</summary>
public sealed record SourceRecordView(Guid Id, string RecordTypeCode, string RecordTypeName, string Title, string Status, Guid SiteId, string LinkKind, string? Role,
    DateTimeOffset CreatedAt);

/// <summary>Run 16 R5 (FX16-46): one record a source offers to draft (GET /pack-records/offers; the StepOfferView shape).</summary>
public sealed record SourceOfferView(string RecordTypeCode, string Label, string DraftFromUrl);
