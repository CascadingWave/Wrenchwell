/**
 * User-facing strings of the Run 9 R1 review task screens (PEN-10: scr-rvw-task-list, scr-rvw-task-detail, scr-rvw-template-list). English
 * only by decision P3; whole sentences with named placeholders ({name}), filled with fmt(). Imported only by the lazy reviews chunk, so none of
 * it reaches the initial bundle.
 */
export const rvw = {
  common: { req: '(required)', opt: '(optional)', dash: '-', loading: 'Loading...', back: 'Back', cancel: 'Cancel', crumb: 'Work orders', reason: 'Reason' },
  list: {
    title: 'Review tasks', pageTitle: 'Review tasks - Wrenchwell',
    intro: 'Records waiting for a second look. Each task has a due date counted by its clock, in the site time zone. Claim a task to take it.',
    tabs: 'Review task queues', open: 'Open', late: 'Late', done: 'Done', caption: 'Review tasks: {tab}', record: 'Record', review: 'Review', role: 'Role', due: 'Due',
    state: 'State', claimedBy: 'Claimed by', actions: 'Actions', claim: 'Claim', claimWhy: 'Claiming needs reviews.approve.', claimed: 'Task claimed.',
    templates: 'Review templates', empty: { open: 'No open review tasks', late: 'No late review tasks', done: 'No finished review tasks' } as Record<string, string>,
    emptyBody: 'Review tasks are created by their templates when a record needs a review.', loading: 'Loading review tasks', what: 'review tasks',
    count: '{count} tasks', countOne: '1 task', notClaimed: 'Not claimed', failed: 'The task was not claimed',
  },
  states: { open: 'Open', late: 'Late', done: 'Done', cancelled: 'Cancelled' } as Record<string, string>,
  subjects: { work_order: 'Work order', calc_run: 'Calculation run', asset: 'Asset', location: 'Location', pack_record: 'Record', batch: 'Batch' } as Record<string, string>,
  detail: {
    title: 'Review task', pageTitle: 'Review task - Wrenchwell', template: 'Review', record: 'Record', subject: 'Subject', role: 'Role', state: 'State',
    claimedBy: 'Claimed by', you: 'You', someone: 'Another person', outcome: 'Outcome', cancelReason: 'Cancel reason', items: 'Batch items', created: 'Created',
    clock: 'Due clock', due: 'Due', clockState: 'Clock', explanation: 'How the due date was counted', extensions: 'Extension requests', late: 'Late',
    extensionLine: '{status}: new due {date} {zone}. {reason}', claim: 'Claim', extend: 'Extend', complete: 'Complete', cancel: 'Cancel task',
    needApprove: 'Needs reviews.approve.', needAdminister: 'Needs reviews.administer.', notOpen: 'This task is no longer open.',
    claimedByOther: 'Someone else has claimed this task.', notFound: 'Review task not found', what: 'review task',
    extendTitle: 'Request extension', extendIntro: 'A local date at the site ({zone}). Another person decides the request.', newDue: 'New due date',
    sendExtension: 'Request extension', dueRequired: 'Enter the new due date.', reasonRequired: 'Give a reason.',
    completeTitle: 'Complete the review', completeIntro: 'Record the outcome of the review. The due clock is satisfied with it.', outcomeHint: 'For example: accepted, or not accepted with the reason.',
    outcomeRequired: 'Give the outcome of the review.', completeTask: 'Complete task', cancelTitle: 'Cancel the review task', cancelIntro: 'The task and its due clock are closed. The reason is recorded.',
    cancelTask: 'Cancel task', keep: 'Keep the task', done: { claim: 'Task claimed.', extend: 'Extension requested.', complete: 'Review completed.', cancel: 'Review task cancelled.' } as Record<string, string>,
    failed: 'The change was not saved',
    clockStates: { running: 'Running', extended: 'Extended', breached: 'Breached', satisfied: 'Satisfied', closed: 'Closed', paused: 'Paused' } as Record<string, string>,
    extStatuses: { requested: 'Requested', approved: 'Approved', refused: 'Refused', withdrawn: 'Withdrawn' } as Record<string, string>,
  },
  templates: {
    title: 'Review templates', pageTitle: 'Review templates - Wrenchwell', crumb: 'Administration',
    intro: 'A review template names the role that reviews, the clock that counts its due date and the records it applies to.',
    code: 'Code', name: 'Name', role: 'Role', clockTemplate: 'Clock template', subjects: 'Applies to', options: 'Options', state: 'State', batch: 'Batches allowed',
    signature: 'Signature required', active: 'Active', retired: 'Retired', empty: 'No review templates yet', emptyBody: 'A pack or an administrator adds review templates.',
    loading: 'Loading review templates', what: 'review templates', count: '{count} templates', countOne: '1 template',
  },
};
