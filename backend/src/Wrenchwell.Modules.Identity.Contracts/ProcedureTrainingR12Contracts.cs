namespace Wrenchwell.Modules.Identity.Contracts;

// Run 12 R1d (SAF-21, SAF-34, SAF-35; Addendum S9, S15; forks F505, F511, F540, F602 to F612): procedure retraining tasks, training records
// (scoped qualifications) and their certificate page, and the authorized-employee warning. Three-segment events (docs/audit/event-catalog.md).

/// <summary>The R1d identity audit events (spec R1 section 7, events 22 to 26).</summary>
public static class ProcedureTrainingEvents
{
    public const string RetrainingTaskCreated = "identity.retrainingtask.created";
    public const string RetrainingTaskCompleted = "identity.retrainingtask.completed";
    public const string RetrainingTaskCancelled = "identity.retrainingtask.cancelled";
    public const string CertificatePrinted = "identity.qualification.certificate_printed";
    public const string WarningShown = "identity.qualificationwarning.shown";

    /// <summary>Run 12 R4 (SAF-09-AC1, F775): an acknowledged qualification warning at assignment (user, reason, the requirement types), in the assignment's unit.</summary>
    public const string WarningAcknowledged = "identity.qualificationwarning.acknowledged";
}

/// <summary>The R1d identity problem codes.</summary>
public static class ProcedureTrainingCodes
{
    public const string TrainingRevisionMismatch = "training_revision_mismatch";
    public const string RoleCodeInvalid = "role_code_invalid";
    public const string TaskNotOpen = "retraining_task_not_open";
    public const string TriggerInvalid = "retraining_trigger_invalid";
    public const string ReasonRequired = "retraining_task_reason_required";

    /// <summary>Run 12 R1 review item 6: a training dated after the task site's local today.</summary>
    public const string TrainedOnFuture = "trained_on_future";
}

/// <summary>The entity types of the R1d identity events.</summary>
public static class ProcedureTrainingEntityTypes
{
    public const string RetrainingTask = "review_task";
    public const string Qualification = "qualification";
    public const string Warning = "work_order";
}

/// <summary>
/// S9 / F511 (SAF-21): retraining tasks of a procedure revision. Called by the approval of a revision in its transaction (no waiver): one open
/// review task per active holder of a qualification scoped to the document (role authorized or affected, any revision, not ended, not
/// revoked), subject the revision's header, assigned to the person, due on the approval's site-local date plus the kind's retraining due days
/// (pack data); identity.retrainingtask.created per task. Answers the number of tasks.
/// </summary>
public interface IProcedureRetraining
{
    Task<int> CreateForApprovalAsync(Guid documentId, int revisionNo, Guid headerId, Guid siteId, DateOnly dueOn, CancellationToken ct = default);
}

/// <summary>
/// S9 / S15 / F540 (SAF-35): the scope-aware warnings of a person on a work order at a check point (assignment, start): the lockout-required
/// assets of the order, the procedures linked to them and their document-subject requirements (scope document, role), and the asset-flag
/// requirement. Warnings only (D6), never a block. Codes: not_authorized, retraining_due, lockout_no_procedure.
/// </summary>
public interface IProcedureQualificationCheck
{
    Task<IReadOnlyList<ProcedureWarning>> ForWorkOrderAsync(Guid workOrderId, Guid userId, string checkAt, CancellationToken ct = default);

    /// <summary>
    /// Writes identity.qualificationwarning.shown: in its own unit for an assignment (it survives a refused assignment, SAF-35-AC7); in the
    /// caller's unit for a start (<paramref name="ownUnit"/> false: the start is never refused by a warning, and its transaction already holds
    /// the organization's audit sequence, which an own unit would wait for).
    /// </summary>
    Task ShownAsync(Guid workOrderId, Guid siteId, Guid userId, string checkAt, IReadOnlyList<ProcedureWarning> warnings, bool acknowledged, string? overrideReason,
        CancellationToken ct = default, bool ownUnit = true);
}

/// <summary>One scope-aware warning: the code, the procedure (when one is named), its identifier and the sentence shown.</summary>
public sealed record ProcedureWarning(string Code, Guid UserId, Guid? DocumentId, string? Identifier, Guid? AssetId, string TypeName, string Message);

/// <summary>GET /retraining-tasks: one task.</summary>
public sealed record RetrainingTaskView(Guid Id, Guid UserId, string? UserName, Guid DocumentId, int RevisionNo, Guid HeaderRecordId, DateOnly? DueOn, string State,
    string TriggerKind, string? Reason, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, Guid? QualificationId);

/// <summary>POST /retraining-tasks: tasks for other triggers (job_assignment_change, hazard_change, other) with a reason of 10 to 500 characters.</summary>
public sealed record CreateRetrainingTasks(IReadOnlyList<Guid>? UserIds, Guid? DocumentId, string? TriggerKind, string? Reason);

/// <summary>POST /retraining-tasks/{id}/complete: the training record (a scoped qualification); the trainer is a person or a name.</summary>
public sealed record CompleteRetrainingTask(Guid? TrainerUserId, string? TrainerName, DateOnly? TrainedOn, int? RevisionNo);

public sealed record CompletedRetrainingTask(Guid Id, string State, Guid QualificationId, int RevisionNo);

/// <summary>POST /retraining-tasks/{id}/cancel.</summary>
public sealed record CancelRetrainingTask(string? Reason);

/// <summary>GET /qualifications/{id}/certificate: the training record page (never a certification wording).</summary>
public sealed record TrainingRecordPage(Guid QualificationId, string Heading, string EmployeeName, string? RoleCode, string TypeName, Guid? DocumentId,
    string? ProcedureIdentifier, string? ProcedureTitle, int? RevisionNo, DateOnly? IssuedOn, DateOnly? EndedOn, string? TrainerName, string? EvidenceName, DateTimeOffset PrintedAt);

/// <summary>GET /qualifications/warnings: one warning shown (SAF-35-AC5).</summary>
public sealed record QualificationWarningRow(DateTimeOffset ShownAt, Guid UserId, string? UserName, Guid WorkOrderId, Guid? DocumentId, IReadOnlyList<string> Codes,
    string CheckAt, bool Acknowledged, string? OverrideReason);
