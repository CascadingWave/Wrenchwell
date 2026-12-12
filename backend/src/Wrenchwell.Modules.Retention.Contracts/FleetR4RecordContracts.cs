namespace Wrenchwell.Modules.Retention.Contracts;

// Run 13 R4 (FLT-48, FLT-49; Functional Spec Fleet R4 sections 3, 7; Addendum FL21; build contract r4_contract.md items 5, 7). Generic over
// layout data: the order, roadside and evidence behaviour is read from layout keys (sets_out_of_service, entry_clearance, completion,
// flag_open_entries, record_review_tasks, one_of_required, required_for_status); no pack or record type code is named here.

/// <summary>The R4 records audit events (three segments; backticked rows of docs/audit/event-catalog.md).</summary>
public static class RecordsFleetR4Events
{
    /// <summary>A required repair entry of an order completed (its linked work order completed, or a completion note).</summary>
    public const string RepairCompleted = "records.oosorder.repair_completed";

    /// <summary>A sticker applied or removed entry of an order (who, when, before_repairs_complete).</summary>
    public const string StickerRecorded = "records.oosorder.sticker_recorded";

    /// <summary>Run 13 Gate 4 code review round 1 (CR1-2): an open order's vehicle corrected from one vehicle to another (FLT-58); the vehicle first named stays out of service, held by no order, and keeps its WOM-47 sign-off (F1295).</summary>
    public const string VehicleMoved = "records.oosorder.vehicle_moved";

    /// <summary>A record's review task clock created already past its due (keyed late), written on the record.</summary>
    public const string ClockStartedLate = "records.roadside.clock_started_late";
}

/// <summary>The R4 records refusal codes.</summary>
public static class RecordsFleetR4Codes
{
    /// <summary>409: a required repair whose linked work order is not completed (and no completion note for a repair without one).</summary>
    public const string RepairWorkOrderNotCompleted = "repair_work_order_not_completed";

    /// <summary>422: neither of the layout's one-of fields is answered.</summary>
    public const string OneOfRequired = "required_fields_missing";
}
