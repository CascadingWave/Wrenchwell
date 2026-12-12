/**
 * User-facing strings of Run 9 R1 on the clock screens (PEN-02 to PEN-05, PEN-07): hour clocks, the minimum wait, pause and resume, the
 * start event and its repeat policy on the template form, and the version change list. English only by decision P3; whole sentences with
 * named placeholders ({name}), filled with fmt(). Imported only by the lazy clock chunk, so none of it reaches the initial bundle.
 */
export const clkR9 = {
  units: { hours: 'Hours' } as Record<string, string>,
  rule: { hours: '{n} hours', hour: '1 hour' },
  form: {
    hoursTitle: 'Hour clocks', warnHours: 'Warning leads (hours)', warnHoursHint: 'Hours before the due time, separated by commas (for example 4, 1). For hour clocks.',
    escalationHours: 'Escalation (hours)', escalationHoursHint: 'Hours after the due time when the clock escalates, separated by commas. For hour clocks.',
    pauseTitle: 'Pause', pauseAllowed: 'Pause allowed', pauseReasonRequired: 'A pause needs a reason', pauseEvent: 'Pause event', resumeEvent: 'Resume event',
    pauseEventHint: 'Optional: an event that pauses or resumes the clock by itself.', pauseExtendsCap: 'A pause also moves the cap',
    waitTitle: 'Minimum wait', minWait: 'Minimum wait', minWaitHint: 'The clock cannot be closed before this time has passed since the start.',
    minWaitUnit: 'Minimum wait counted in', earlyClose: 'Early close', earlyCloseNone: 'No minimum wait',
    earlyCloses: { block: 'Refuse a close before the earliest close', reason: 'Allow an early close with a reason' } as Record<string, string>,
    waitUnits: { hours: 'Hours', days: 'Days' } as Record<string, string>,
    eventTitle: 'Start event', startEventFilter: 'Start event filter', startEventFilterHint: 'Optional JSON, for example {"severity": "high"}. Only matching events start the clock.',
    filterInvalid: 'Enter the filter as a JSON object, for example {"severity": "high"}.',
    repeat: 'Repeat events', repeats: { earliest_wins: 'One clock; the earliest event wins', each_event: 'A new clock for each event' } as Record<string, string>,
    numbersInvalid: 'Enter whole numbers separated by commas.',
  },
  tryIt: { startAt: 'Start time', startAtHint: 'Site date and time.', startAtRequired: 'Enter the start time.', dueAt: 'Due' },
  panel: {
    actionsCol: 'Actions', paused: 'Paused', pause: 'Pause', resume: 'Resume', pauseTitle: 'Pause clock', pauseIntro: 'The clock stops counting until it is resumed. The reason is recorded.',
    needApprove: 'Needs work_orders.approve.', pausedWhy: 'Resume the clock first.', earliestClose: 'Earliest close {when}', earliestCloseBlock: 'no close before then',
    earliestCloseReason: 'an earlier close needs a reason', sourceRun: 'Source calculation run', hoursLeft: '{n} hours remaining', hourLeft: '1 hour remaining',
    lessThanHour: 'Less than 1 hour remaining', pauseHistory: 'Pause history', pausedAt: 'Paused at', resumedAt: 'Resumed at', reason: 'Reason', daysShifted: 'Days shifted',
    by: 'By', stillPaused: 'Still paused', pausedTotal: 'Paused {n} days in total', clockRegion: 'Clock {name}',
    done: { pause: 'Clock paused.', resume: 'Clock resumed.' } as Record<string, string>,
  },
  versionChanges: {
    title: 'Clock version changes', pageTitle: 'Clock version changes - Wrenchwell', crumb: 'Clocks',
    intro: 'Proposals to move a running clock to another version of its template. Another person decides each proposal; a change that shortens the due date says so.',
    caption: 'Clock version changes', clock: 'Clock', from: 'From', to: 'To', dueBefore: 'Due before', dueAfter: 'Due after', shortens: 'Shortens', state: 'State',
    proposedBy: 'Proposed by', actions: 'Actions', yes: 'Yes, shortens', no: 'No', approve: 'Approve', reject: 'Reject', loading: 'Loading version changes',
    approveChange: 'Approve change', rejectChange: 'Reject change', cancel: 'Cancel', req: '(required)', opt: '(optional)', dash: '-',
    empty: 'No version changes', emptyBody: 'Proposals to move a clock to another version appear here.', what: 'version changes',
    needAdminister: 'Needs clocks.administer.', ownProposal: 'You proposed this change; another person decides it.', notOpen: 'Already decided.',
    approveTitle: 'Approve the version change', rejectTitle: 'Reject the version change', decideIntro: '{clock}: v{from} to v{to}, due {before} becomes {after}.',
    note: 'Note', noteRequired: 'Give a note.', acceptShortening: 'I accept that this change shortens the due date', shorteningRequired: 'Confirm the shorter due date.',
    approved: 'Version change approved.', rejected: 'Version change rejected.', failed: 'The decision was not saved', clockOf: 'Clock {id}',
    states: { proposed: 'Proposed', approved: 'Approved', rejected: 'Rejected', withdrawn: 'Withdrawn' } as Record<string, string>,
  },
};
