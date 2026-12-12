using System.Globalization;
using System.Text.Json.Serialization;

namespace Wrenchwell.Modules.Work.Contracts;

// ---------- the parts placeholder and other costs (Run 3 R5a: WOM-21, WOM-22; spec 4.2, 7.5; D15; contract F70) ----------

/// <summary>
/// The parts placeholder rules (D15): no stock logic; a one-off part is flagged for review; a missing unit cost is "Not available"
/// (never 0); availability is "Not tracked" (never a number); one-off descriptions match regardless of case and spacing.
/// </summary>
public static class PartLineRules
{
    public const string StockNotice = "Parts are listed here for the record. Stock is not tracked yet.";

    /// <summary>Run 5 R2 (WOM-21): the notice of an order whose parts come from the catalogue (reserved and issued from a storeroom).</summary>
    public const string StockNoticeCatalogue = "Catalogue parts are reserved and issued from the storeroom; a part not in the catalogue is listed for the record.";
    public const string NotTracked = "Not tracked";
    public const string CostNotAvailable = "Not available";
    public const string SafetyWarning = "Unreviewed part on a safety-flagged asset";

    /// <summary>D15 / WOM-22: set when the part is not from any catalogue.</summary>
    public static bool ReviewFlag(bool nonCatalogue) => nonCatalogue;

    /// <summary>Quantity x unit cost; null when the unit cost was not entered (never 0).</summary>
    public static decimal? LineCost(decimal quantity, decimal? unitCostUsd) => unitCostUsd is { } c ? quantity * c : null;

    /// <summary><see cref="CostNotAvailable"/> for a missing cost, else the amount with two decimals (invariant).</summary>
    public static string CostText(decimal? cost) => cost is { } c ? c.ToString("F2", CultureInfo.InvariantCulture) : CostNotAvailable;

    /// <summary>For matching only: trimmed, inner whitespace collapsed, lower case (invariant).</summary>
    public static string NormalizeDescription(string? text) =>
        string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    /// <summary>WOM-22-AC2: the same description after normalising (case, trailing and doubled spaces make no new variant).</summary>
    public static bool SameDescription(string? a, string? b) =>
        a is not null && b is not null && NormalizeDescription(a) is { Length: > 0 } na && na == NormalizeDescription(b);

    /// <summary>WOM-22-AC3: the warning for an unreviewed line on a safety-flagged order, or null (never a hard stop).</summary>
    public static string? SafetyWarningFor(bool reviewFlag, bool orderSafetyFlag) => reviewFlag && orderSafetyFlag ? SafetyWarning : null;

    public static bool QuantityValid(decimal? quantity) => quantity is > 0;
}

/// <summary>POST /work-orders/{id}/part-lines. <see cref="UnitCostUsd"/> needs work_orders.view_costs.</summary>
public sealed record AddPartLineRequest(Guid? WorkOrderAssetId, string? ItemRef, string? Description, decimal? Quantity, string? Unit, decimal? UnitCostUsd, bool? NonCatalogue,
    Guid? PartId = null, Guid? UnitId = null, Guid? StoreroomId = null, bool? Reserve = null,
    Guid? Id = null); // Run 5 R2: a catalogue line (WOM-21); Run 8 MR8-10 (D10): optional client UUIDv7 id, idempotent

/// <summary>Run 5 R2 (spec 9.2): issue from a bin, optionally above the bin quantity under the negative-stock override.</summary>
public sealed record IssuePartLineRequest(Guid? BinId, decimal? Quantity, Guid? UnitId, PartOverrideInput? Override,
    string? WarningReason = null); // Run 9 R6 (PEN-46): the reason to go ahead despite a part check warning

public sealed record PartOverrideInput(string? Reason);

/// <summary>Run 5 R2: return issued parts, to stock (restock) or as scrap.</summary>
public sealed record ReturnPartLineRequest(decimal? Quantity, string? Mode, Guid? BinId, Guid? ReasonCodeId, string? ReasonText);

/// <summary>Run 5 R2 (INV-02): replace the line's part by an alternate; an unapproved pair needs the override permission and a reason.</summary>
public sealed record SubstitutePartLineRequest(Guid? PartId, string? Reason);

public sealed record PartLineReasonRequest(string? ReasonCode);

/// <summary>
/// Run 5 R2: availability of a catalogue line (available | short | reserved | issued | not_tracked) and its display text; Run 5 R4 (K237):
/// <see cref="OnOrderExpected"/> the earliest expected date of what is on order for the site, null when none.
/// </summary>
public sealed record PartLineAvailability(string State, decimal? Available, decimal? Short, string Text, DateOnly? OnOrderExpected = null);

/// <summary>Run 5 R2 (WOM-21) state table of a part line: planned &gt; reserved &gt; issued &gt; returned | not_used; used for legacy text lines.</summary>
public static class PartLineStates
{
    public const string Planned = "planned";
    public const string Reserved = "reserved";
    public const string Issued = "issued";
    public const string Returned = "returned";
    public const string Used = "used";
    public const string NotUsed = "not_used";

    public const string ActReserve = "reserve";
    public const string ActUnreserve = "unreserve";
    public const string ActIssue = "issue";
    public const string ActReturn = "return";
    public const string ActSubstitute = "substitute";
    public const string ActNotUsed = "not_used";
    public const string ActMarkUsed = "mark_used";

    public sealed record Row(string Id, string Transition, string[] From, string? To, string Who, string Event);

    public static readonly IReadOnlyList<Row> Rows =
    [
        new("PL1", "add", [], Planned, "work_orders.execute or .edit at the site", ExecutionEvents.PartLineAdded),
        new("PL2", ActReserve, [Planned], Reserved, "work_orders.execute or .edit; stock available", ExecutionEvents.PartLineReserved),
        new("PL3", ActUnreserve, [Reserved], Planned, "work_orders.execute or .edit", ExecutionEvents.PartLineUpdated),
        new("PL4", ActIssue, [Planned, Reserved, Issued], Issued, "work_orders.execute or .edit; order open; stock in the bin", ExecutionEvents.PartLineIssued),
        new("PL5", ActReturn, [Issued], Returned, "work_orders.execute or .edit; order open; quantity <= issued - returned", ExecutionEvents.PartLineReturned),
        new("PL6", ActSubstitute, [Planned, Reserved], null, "work_orders.execute or .edit; approved alternate or inventory.override", ExecutionEvents.PartLineSubstituted),
        new("PL7", ActNotUsed, [Planned, Reserved], NotUsed, "work_orders.execute or .edit, or the system at cancel and close", ExecutionEvents.PartLineReleased),
        new("PL8", "edit", [Planned, Reserved], null, "work_orders.execute or .edit", ExecutionEvents.PartLineUpdated),
        new("PL9", ActMarkUsed, [Planned], Used, "work_orders.execute or .edit; text lines only", ExecutionEvents.PartLineUpdated),
    ];

    /// <summary>The actions the line takes now (server decision shown to the client; lesson 22).</summary>
    public static IReadOnlyList<string> Allowed(string state, bool catalogue, bool orderTakesData, bool mayAct, bool fullyIssued)
    {
        if (!orderTakesData || !mayAct) return [];
        if (!catalogue) return state == Planned ? [ActMarkUsed, ActNotUsed] : [];
        return state switch
        {
            Planned => [ActReserve, ActIssue, ActSubstitute, ActNotUsed],
            Reserved => [ActUnreserve, ActIssue, ActSubstitute, ActNotUsed],
            Issued => fullyIssued ? [ActReturn] : [ActIssue, ActReturn],
            _ => [],
        };
    }
}

/// <summary>PUT /work-orders/{id}/part-lines/{lineId}: planned or used, and the quantity.</summary>
public sealed record UpdatePartLineRequest(string? State, decimal? Quantity, int? RowVersion);

/// <summary>
/// A part line. <see cref="Availability"/> is always "Not tracked". The cost members are omitted for a caller without
/// work_orders.view_costs; for one who holds it a missing unit cost is omitted and <see cref="CostText"/> says "Not available".
/// </summary>
public sealed record PartLineView(
    Guid Id,
    Guid WorkOrderId,
    Guid? WorkOrderAssetId,
    string? ItemRef,
    string Description,
    decimal Quantity,
    string? Unit,
    bool NonCatalogue,
    bool ReviewFlag,
    string State,
    string Source,
    string Availability,
    string? Warning,
    Guid EnteredBy,
    string? EnteredByName,
    DateTimeOffset CreatedAt,
    int RowVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? UnitCostUsd = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LineCostUsd = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CostText = null,
    // Run 5 R2 (WOM-21): the catalogue reference and the stock state of the line
    Guid? PartId = null,
    string? PartNumber = null,
    string? ShortCode = null,
    bool Hazardous = false,
    Guid? SdsFileId = null,
    Guid? StoreroomId = null,
    Guid? BinId = null,
    decimal ReservedQuantity = 0,
    decimal BackorderQuantity = 0,
    decimal IssuedQuantity = 0,
    decimal ReturnedQuantity = 0,
    PartLineAvailability? Stock = null,
    IReadOnlyList<string>? AllowedActions = null,
    string? ReviewState = null);

/// <summary>GET /work-orders/{id}/part-lines: the lines and the D15 notice.</summary>
public sealed record PartLinesView(IReadOnlyList<PartLineView> Items, string Notice, string Availability);

/// <summary>POST /work-orders/{id}/other-costs (a cost that is neither labor nor parts).</summary>
public sealed record AddOtherCostRequest(string? Description, Guid? CategoryId, decimal? AmountUsd, DateTimeOffset? OccurredAt, string? LateReason,
    Guid? Id = null); // Run 8 MR8-10 (D10): optional client UUIDv7 id, idempotent

public sealed record OtherCostView(
    Guid Id, Guid WorkOrderId, string Description, Guid CategoryId, string CategoryLabel, decimal AmountUsd, DateTimeOffset OccurredAt, DateTimeOffset RecordedAt,
    bool LateEntry, string? LateReason, Guid EnteredBy, string? EnteredByName, int RowVersion);

/// <summary>A line as the inventory seam sees it (Run 5): description, quantity, unit and the catalogue reference when there is one.</summary>
public sealed record WorkOrderPartLineSeam(Guid Id, Guid WorkOrderId, string? ItemRef, string Description, decimal Quantity, string? Unit, string State,
    Guid? PartId = null, decimal IssuedQuantity = 0, decimal ReturnedQuantity = 0); // Run 5 R2

/// <summary>
/// The parts seam for the inventory run (Run 5, F70). R5a ships the interface only: no reservation, issue or availability
/// lookup exists, so nothing implements a stock call yet (D15).
/// </summary>
public interface IWorkOrderParts
{
    Task<IReadOnlyList<WorkOrderPartLineSeam>> LinesAsync(Guid workOrderId, CancellationToken ct = default);

    /// <summary>
    /// R7a F129 (WOM-21 AC2; SF-31 built the conservative way): a planned line released because its order was cancelled (marked
    /// not_used in the cancel's transaction). Called once per line; a no-op until the inventory run reserves stock.
    /// </summary>
    Task ReleaseAsync(WorkOrderPartLineSeam line, CancellationToken ct = default);
}
