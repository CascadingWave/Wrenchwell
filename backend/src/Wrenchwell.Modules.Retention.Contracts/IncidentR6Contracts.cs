namespace Wrenchwell.Modules.Retention.Contracts;

// Run 12 R6 part B (SAF-66, SAF-67; Addendum S21, S27, S42; forks F530, F920, F921): the incident seams other modules use. The Work module
// converts a request to an incident only through IIncidentIntake (it never references the Retention module); the corrective work order of an
// incident is a pack record action (PackRecordService.CreateCorrectiveWorkOrderAsync) over the Work module's ICorrectiveWorkOrders.

/// <summary>
/// SAF-67 (D10): the incident a request becomes. <see cref="SiteId"/>, <see cref="LocationNodeId"/> and <see cref="AssetId"/> come from the
/// request; <see cref="OccurredAt"/> is the submission time unless the reviewer gave one; <see cref="WhatHappened"/> is the request description
/// (cut to the layout's cap); <see cref="Title"/> names the request reference.
/// </summary>
public sealed record IncidentIntakeRequest(Guid SiteId, Guid? LocationNodeId, Guid? AssetId, string? IncidentType, string? Severity, DateTimeOffset OccurredAt,
    string? WhatHappened, string Title);

/// <summary>
/// SAF-67 (D10, S27, F502): the incident create of the request conversion. <see cref="EnsurePersonAsync"/> runs FIRST: a non-person caller
/// (AI, rule, API key, system job, or a person's id behind an import or sync) gets 403 regulated_action_person_only with exactly one
/// records.regulatedaction.refused row written in its own unit. <see cref="CreateAsync"/> creates the incident through the pack record create
/// (type, list values, required fields, caps, visibility rule, notices and follow-ups as any incident) in the caller's unit of work and answers
/// its id.
/// </summary>
public interface IIncidentIntake
{
    Task EnsurePersonAsync(Guid? siteId, CancellationToken ct = default);

    Task<IncidentIntakeResult> CreateAsync(IncidentIntakeRequest request, CancellationToken ct = default);
}

/// <summary>
/// Run 12 review fix I7 (fixitems_r6b 7): the incident made; <see cref="WhatHappenedShortened"/> is true when the request description was cut to
/// the layout field's cap (the conversion's audit row says so; the request keeps the full text).
/// </summary>
public sealed record IncidentIntakeResult(Guid Id, bool WhatHappenedShortened);

/// <summary>
/// SAF-66 AC1 (D8): POST /pack-records/{id}/corrective-work-orders. <see cref="PriorityId"/> is a work order priority; the location is the
/// asset's (or <see cref="LocationId"/>, else the record's location, else its site); <see cref="DueOn"/> the order's due date.
/// </summary>
public sealed record CreateCorrectiveWorkOrder(string? Title, string? Description, Guid? PriorityId, Guid? AssetId, DateOnly? DueOn, Guid? LocationId = null,
    Guid? EntryId = null); // Run 13 R4 (FLT-48): the repair entry the work order is for (its link role names the entry)

/// <summary>SAF-66 (D8): the corrective work order and the pack record link (kind work_order) written in one transaction (201; a replay 200).</summary>
public sealed record CorrectiveWorkOrderView(Guid WorkOrderId, string WorkOrderNumber, Guid LinkId);
