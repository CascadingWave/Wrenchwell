/**
 * Strings of the shared wizard frame, step indicator and status tracker (UX1; Wrenchwell_UI_Standard_v2.md section 10).
 * Step labels of each flow live with the flow (Standard 10.9 table).
 */
export const wiz = {
  states: {
    done: 'Done', current: 'Current', upcoming: 'Upcoming', attention: 'Needs attention', skipped: 'Not needed',
    rejected: 'Rejected', cancelled: 'Cancelled', withdrawn: 'Withdrawn', suspended: 'Suspended',
  } as Record<string, string>,
  steps: 'Steps', progress: 'Progress', stepOf: 'Step {n} of {total}: {label}', goTo: 'Go back to step {n}: {label}',
  showSteps: 'Show all steps', cancel: 'Cancel', back: 'Back', next: 'Next', errorsTitle: 'Fix these before you go on:',
  transferCaption: 'Transfer progress', purgeCaption: 'Purge policy progress',
  transfer: { requested: 'Requested', approved: 'Approved', completed: 'Completed' },
  purge: { draft: 'Draft and preview', approved: 'Approved', executed: 'Executed' },
};
