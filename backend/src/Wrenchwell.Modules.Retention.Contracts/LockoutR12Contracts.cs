namespace Wrenchwell.Modules.Retention.Contracts;

// Run 12 R5 (per-job lockout record, SAF-37 to SAF-44; Functional Spec Safety R5 section 5; forks F502, F504, F509, F837, F838): the request and
// answer shapes of the /lockout-records and /procedure-exchanges routes. A lockout record is a pack_record of type lockout_record whose mutable
// data are R1's pack_record_entry rows (fields immutable at insert, status moves only); a procedure exchange is a pack_record of type
// procedure_exchange closed through the existing status route. Nothing here touches the database.

/// <summary>POST /lockout-records: the work order, the revision when the order has no pin, group mode and the set-once texts.</summary>
public sealed record CreateLockoutRecord(Guid? WorkOrderId, Guid? ProcedureRevisionId, bool? GroupMode, string? WorkDescription, string? NoProcedureReason);

/// <summary>POST /lockout-records/{id}/devices: a device applied by the caller (naming anyone else, appliedBy or onBehalfOf, is 422 entry_actor_is_caller).</summary>
public sealed record ApplyLockoutDevice(string? DeviceId, string? DeviceKind, string? PointLabel, string? EnergyType, Guid? AppliedBy = null, Guid? OnBehalfOf = null);

/// <summary>POST /lockout-records/{id}/devices/{entryId}/remove: the applier's removal (removedAt between the application and now; default now).</summary>
public sealed record RemoveLockoutDevice(DateTimeOffset? RemovedAt);

/// <summary>Who verified the applier is not at the facility, and when (SAF-40).</summary>
public sealed record ApplierNotAtFacility(string? VerifiedBy, DateTimeOffset? VerifiedAt);

/// <summary>POST /lockout-records/{id}/devices/{entryId}/remove-by-other: the three facts of a removal by another person (SAF-40).</summary>
public sealed record RemoveLockoutDeviceByOther(ApplierNotAtFacility? ApplierNotAtFacility, string? ContactEfforts, string? ApplierInformed, DateTimeOffset? InformedAt);

/// <summary>POST /lockout-records/{id}/steps: a step done, skipped (reason) or verification_continues open; {verification_continues, done, continuesReason} ends it.</summary>
public sealed record RecordLockoutStep(string? Code, string? Status, string? Method, string? MethodNote, DateTimeOffset? VerifiedAt, string? Reason, string? ContinuesReason);

/// <summary>POST /lockout-records/{id}/notifications: the affected employees told before application or after release.</summary>
public sealed record RecordLockoutNotice(string? Phase, IReadOnlyList<Guid>? NotifiedUserIds, IReadOnlyList<string>? NotifiedNames, string? How);

/// <summary>POST /lockout-records/{id}/participants: the caller joins the group (a userId other than the caller is 422 entry_actor_is_caller).</summary>
public sealed record JoinLockoutGroup(string? Crew, Guid? UserId);

/// <summary>POST /lockout-records/{id}/participants/{entryId}/leave.</summary>
public sealed record LeaveLockoutGroup(string? Reason);

/// <summary>POST /lockout-records/{id}/responsible: role responsible or coordinator; replacing a current one needs pack_records.approve and a reason.</summary>
public sealed record NameLockoutResponsible(string? Role, Guid? UserId, string? Reason);

/// <summary>POST /lockout-records/{id}/handover: side offgoing (toUserId) or oncoming.</summary>
public sealed record LockoutHandover(string? Side, Guid? ToUserId);

/// <summary>One entry written by a lockout route: the R1 entry columns plus the warning codes computed at the write (never a block, D6).</summary>
public sealed record LockoutEntryView(Guid Id, string EntryKind, int Seq, string Status, IReadOnlyDictionary<string, string?> Fields, IReadOnlyList<string> Warnings,
    Guid ActorUserId, DateTimeOffset OccurredAt, DateTimeOffset? RecordedAt, Guid? RefEntryId, DateTimeOffset? StatusChangedAt, Guid? StatusChangedBy, string? StatusReason,
    DateTimeOffset? StatusOccurredAt);

/// <summary>A device of the detail: who applied it, its status and whether a removal by another person is offered (the pinned procedure defines it).</summary>
public sealed record LockoutDeviceView(Guid Id, string DeviceId, string? DeviceKind, string? PointLabel, string? EnergyType, string Status, Guid AppliedBy, string? AppliedByName,
    DateTimeOffset AppliedAt, Guid? RemovedBy, string? RemovedByName, DateTimeOffset? RemovedAt, bool RemovalByOtherAvailable, IReadOnlyList<string> Warnings);

/// <summary>A step row of the detail (several rows for one code are allowed; the latest by seq is current).</summary>
public sealed record LockoutStepView(Guid Id, int Seq, string Code, string Status, Guid ActorUserId, string? ActorName, DateTimeOffset OccurredAt, string? Method,
    string? MethodNote, string? VerifiedAt, bool OutOfOrder, string? Reason, string? StatusReason);

/// <summary>A notice of the detail (before application or after release).</summary>
public sealed record LockoutNoticeView(Guid Id, string Phase, IReadOnlyList<Guid> NotifiedUserIds, IReadOnlyList<string> NotifiedNames, string? How, Guid ActorUserId,
    DateTimeOffset OccurredAt);

/// <summary>A participant of a group lockout and whether the person is exposed (a device of theirs is applied).</summary>
public sealed record LockoutParticipantView(Guid EntryId, Guid UserId, string? Name, string? Crew, string Status, bool Exposed);

/// <summary>A responsible or coordinator entry (one current per role).</summary>
public sealed record LockoutResponsibleView(Guid EntryId, string Role, Guid UserId, string? Name, string Status, string? Basis, Guid NamedBy);

/// <summary>A pending hand-over: the off-going person acknowledged, the named on-coming person has not.</summary>
public sealed record LockoutPendingHandoverView(Guid FromUserId, string? FromName, Guid ToUserId, string? ToName, DateTimeOffset AcknowledgedAt);

/// <summary>GET /lockout-records/{id}.</summary>
public sealed record LockoutRecordView(
    Guid Id, string Status, Guid SiteId, Guid? WorkOrderId, string? WorkOrderNumber, string? WorkOrderStatus, Guid? AssetId, Guid? ProcedureRevisionId,
    Guid? ProcedureDocumentId, int? ProcedureRevisionNo, string? ProcedureIdentifier, bool GroupMode, string? WorkDescription, string? NoProcedureReason,
    DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt, bool SealedRegulated, int RowVersion, bool RemovalByOtherAvailable, DateTimeOffset? ShiftEndAt,
    IReadOnlyList<LockoutDeviceView> Devices, IReadOnlyList<LockoutStepView> Steps, IReadOnlyList<LockoutNoticeView> Notifications,
    IReadOnlyList<LockoutParticipantView> Participants, IReadOnlyList<LockoutResponsibleView> Responsible, LockoutPendingHandoverView? PendingHandover,
    IReadOnlyList<string> Warnings);

/// <summary>GET /lockout-records/open: one open lockout record with its work order status, the devices applied and the current responsible.</summary>
public sealed record LockoutOpenItem(Guid Id, Guid SiteId, Guid? WorkOrderId, string? WorkOrderNumber, string? WorkOrderStatus, int DevicesApplied, Guid? ResponsibleUserId,
    string? ResponsibleName, DateTimeOffset OpenedAt);

/// <summary>GET /lockout-records/skipped-steps: a skipped or out-of-order step with its record, work order and person.</summary>
public sealed record LockoutSkippedItem(Guid EntryId, Guid RecordId, Guid SiteId, Guid? WorkOrderId, string? WorkOrderNumber, string Code, string Status, string? Reason,
    bool OutOfOrder, Guid ActorUserId, string? ActorName, DateTimeOffset OccurredAt);

/// <summary>POST /procedure-exchanges: the work order, the exchange kind and the layout fields (JSON strings, D3).</summary>
public sealed record CreateProcedureExchange(Guid? WorkOrderId, string? ExchangeKind, IReadOnlyDictionary<string, string?>? Fields);

/// <summary>A signature of a procedure exchange slot.</summary>
public sealed record ProcedureExchangeSignatureView(int SlotNo, string? SlotLabel, Guid SignerUserId, string SignerName, DateTimeOffset SignedAt, string Meaning);

/// <summary>GET /procedure-exchanges/{id}.</summary>
public sealed record ProcedureExchangeView(Guid Id, string Status, Guid SiteId, Guid? WorkOrderId, string? WorkOrderNumber, IReadOnlyDictionary<string, string?> Fields,
    IReadOnlyList<ProcedureExchangeSignatureView> Signatures, DateTimeOffset CreatedAt, DateTimeOffset? ClosedAt, bool SealedRegulated, int RowVersion);

/// <summary>
/// Run 12 R5b (R5-D1, F868, RS identity): GET /lockout-records/{id}/people - one active person at the record's site for the record's person
/// lists (responsible, handover, notices): the id and the display name only, nothing else about the user.
/// </summary>
public sealed record LockoutPersonView(Guid Id, string Name);

/// <summary>Run 12 review fix L3 (F1036): GET /lockout-records/{id}/people - the people and whether the cap cut the list.</summary>
public sealed record LockoutPeoplePage(IReadOnlyList<LockoutPersonView> Items, bool Truncated);
