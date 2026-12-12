namespace Wrenchwell.Modules.Work.Contracts;

// Run 12 R3 (periodic inspection, SAF-25 to SAF-33; Functional Spec Safety R3 sections 3.1, 4; Addendum S11, S22; forks F509, F739). The
// review task engine (PEN-10) stays generic: the subject an event names, the start of the due clock and the event written with the task come
// from a hook a module registers (the Retention module's inspection triggers); the record services complete, renew and create tasks through
// IReviewTaskEngine; a completion notifies IReviewTaskCompletedHook in the completion's transaction.

/// <summary>The audit row an event-created review task comes from (the event starter reads it after the organization's cursor).</summary>
public sealed record ReviewEventRow(Guid AuditId, string Action, string EntityType, Guid EntityId, Guid? SiteId, DateTimeOffset OccurredAt, string? Payload);

/// <summary>The template the row matched (create_on_event_code), as the hooks read it.</summary>
public sealed record ReviewEventTemplate(Guid Id, string Code, string? PackCode, string CreateOnEventCode, IReadOnlyList<string> SubjectKinds, string ClockTemplateCode,
    bool RenewsOnComplete);

/// <summary>
/// One task to create from the row: the subject, its site, the instant its due clock starts from (the event's business time, or the start of the
/// clock it shares a maximum with), the use that triggered it (write-once triggered_by_event / triggered_by_ref) and the audit event written with
/// the task in the same transaction (null = none beyond reviews.task.created).
/// Run 14 R3 (RR13, spec 4, H4; additive): <paramref name="StartLocalDate"/> and <paramref name="SiteTzId"/> are the site-local start date and the
/// zone the due clock stores at its start (for example the posting's stamp, never the site's zone of today); null = the start instant read in
/// the site's zone. The version in force is chosen by that local date.
/// </summary>
public sealed record ReviewEventSubject(string SubjectKind, Guid SubjectId, Guid SiteId, DateTimeOffset StartAt, string? TriggeredByEvent = null, Guid? TriggeredByRef = null,
    string? CreatedEvent = null, IReadOnlyDictionary<string, object?>? CreatedPayload = null, DateOnly? StartLocalDate = null, string? SiteTzId = null);

/// <summary>
/// The subjects of an event-created task for a template (S11): null when the hook does not decide this template and row (the PEN-10 rule then
/// applies: the row's own entity when the template lists its kind), an empty list when no task is due (for example a later revision's approval).
/// </summary>
public interface IReviewEventSubjects
{
    Task<IReadOnlyList<ReviewEventSubject>?> SubjectsAsync(ReviewEventTemplate template, ReviewEventRow row, CancellationToken ct = default);
}

/// <summary>A completed review task as the completion hook reads it.</summary>
public sealed record CompletedReviewTask(Guid TaskId, Guid TemplateId, string TemplateCode, Guid SiteId, string SubjectKind, Guid? SubjectId, Guid? AssigneeUserId,
    string? TriggeredByEvent, Guid? TriggeredByRef, Guid CompletedBy, DateTimeOffset CompletedAt);

/// <summary>Told inside the completion's transaction when a person completes a review task (POST /reviews/tasks/{id}/complete); a failure rolls the completion back.</summary>
public interface IReviewTaskCompletedHook
{
    Task CompletedAsync(CompletedReviewTask task, CancellationToken ct = default);
}

/// <summary>The successor a renewing template opens when its task completes (null when the template does not renew).</summary>
public sealed record RenewedReviewTask(Guid CompletedTaskId, Guid? SuccessorTaskId, DateOnly? SuccessorDue);

/// <summary>
/// The review task engine as the record services use it (Run 12 R3, spec 4 InspectionCertificationService and DeviationService): complete an
/// open task from a record's signature (the person's action; the due clock is satisfied) and open the successor of a renews_on_complete
/// template from <c>renewFrom</c>; create a per-person task of a template without a due clock. Every change is audited in the caller's unit of work.
/// </summary>
public interface IReviewTaskEngine
{
    Task<RenewedReviewTask> CompleteFromRecordAsync(Guid taskId, string outcome, DateTimeOffset renewFrom, CancellationToken ct = default);

    Task<Guid> CreatePersonTaskAsync(string templateCode, string subjectKind, Guid subjectId, Guid siteId, Guid assigneeUserId, DateOnly? dueOn, string triggeredByEvent,
        Guid triggeredByRef, CancellationToken ct = default);

    /// <summary>
    /// Run 12 R5 (SAF-40, spec R5 2.4): one open task of a pack review template assigned to the template's role (or role template) holders at the
    /// site, no due clock; triggered_by_event and triggered_by_ref stamped; reviews.task.created in the caller's unit. Null when an open task of
    /// the template already exists on the subject (the open review covers it).
    /// </summary>
    Task<Guid?> CreateRoleTaskAsync(string templateCode, string subjectKind, Guid subjectId, Guid siteId, string triggeredByEvent, Guid triggeredByRef,
        CancellationToken ct = default);

    /// <summary>
    /// Run 12 R6 cluster G (fixitems_r5 3): whether the organization's review template <paramref name="templateCode"/> is set up for a role task on
    /// <paramref name="subjectKind"/> (present, active, the subject kind among its subject kinds) - the same conditions under which
    /// <see cref="CreateRoleTaskAsync"/> refuses. A caller whose follow-up task is optional skips it when this is false.
    /// </summary>
    Task<bool> RoleTemplateUsableAsync(string templateCode, string subjectKind, CancellationToken ct = default);

    /// <summary>
    /// Run 12 R6 (SAF-07 AC3): one open task of a pack review template on a pack record, due on <paramref name="dueOn"/> (a date computed from
    /// the record and an organization rule value; no due clock), assigned to the template's role (or role template) holders at the site, with
    /// its trigger code and reason (the rule value it was computed from). Idempotent by <paramref name="sourceEventRef"/>: null when the template
    /// is not set up for the subject kind, or a task with this reference already exists. reviews.task.created in the caller's unit.
    /// </summary>
    Task<Guid?> CreateFollowUpTaskAsync(string templateCode, string subjectKind, Guid subjectId, Guid siteId, DateOnly dueOn, string sourceEventRef, string? triggerCode,
        string? triggerReason, CancellationToken ct = default) => Task.FromResult<Guid?>(null);
}
