/**
 * User-facing strings of Run 3 round R3b on the work order screens (WOM-09 assignment and the assignee panel, WOM-11
 * qualification warnings, WOM-34 approvals: scr-wom-assign, scr-wom-approval, scr-wom-detail). A file of its own so it loads
 * only with the lazily loaded work order screens (work-orders.ts is also read by the menu, so it sits in the initial bundle).
 * English only by decision P3; named placeholders filled with fmt() from core/i18n. Never "compliant".
 */
export const wo3 = {
  assign: {
    title: 'Assign {number}', crumb: 'Assign', formLabel: 'Assign work order', loading: 'Loading the work order...',
    intro: 'Assign to one or more people or to a team, or leave it in the unassigned pool.',
    people: 'Assign to', peopleHint: '(choose at least one person, or a team)', find: 'Find a person', findHint: 'Type part of a name to shorten the list.',
    noPeople: 'No active people to choose from.', noMatch: 'No one matches that name.',
    team: 'Team', noTeam: 'No team', teamHint: 'Anyone in the team can pick it up from the unassigned pool. Qualifications are checked when a person picks it.',
    checking: 'Checking qualifications...',
    warnTitle: 'Qualification warnings', warnBody: 'You can still assign. The warning is recorded on the work order and the person sees it before starting.',
    warnExpired: '{name}: {type} expired on {date}', warnExpiredNoDate: '{name}: {type} expired', warnExpiring: '{name}: {type} expires on {date}',
    warnMissing: '{name}: no {type} on record', warnOther: '{name}: {type}',
    ack: 'I understand and want to assign anyway', reason: 'Reason to assign anyway', reasonHint: 'Recorded with the work order history.',
    ackRequired: 'Tick the box to assign with these warnings, or choose someone else.', reasonRequired: 'Give a reason.',
    nobody: 'Choose someone to assign', nobodyBody: 'Select a person or a team, or leave the work order in the unassigned pool.',
    submit: 'Assign', submitAnyway: 'Assign anyway', submitTeam: 'Assign to team',
    saved: '{number} assigned to {names}. They have been notified.', savedSome: '{number} assigned to {names}. Not assigned: {refused}.',
    refusedTitle: 'Nobody was assigned', notSavedTitle: 'Assignment was not saved', notSavedBody: 'Your choices are still here.',
    deniedTitle: 'You cannot assign work orders', deniedBody: 'Needs work_orders.assign.',
    sealedTitle: 'This work order cannot be assigned now', sealedBody: 'It is {status}.',
    what: 'assignment',
  },
  panel: {
    assigned: 'Assigned', unassigned: 'Unassigned', assign: 'Assign', change: 'Change', changeName: 'Change who is assigned',
    inactive: '{name} (inactive)', team: '{name} (team)', warning: 'Qualification warning',
    pick: 'Pick this work order', picked: '{number} is now assigned to you.', takenTitle: 'Already taken', pickRefused: 'The work order was not picked',
    pickTitle: 'Pick {number}?', pickIntro: 'Your qualifications for this work order have warnings. You can still pick it; the warning is recorded.',
    pickAnyway: 'Pick anyway',
    approval: 'Approval', approvalLine: '{state}, round {round}', approvalDue: '{state}, due by {when}',
    approvalState: {
      pending: 'Pending', approved: 'Approved', declined: 'Declined', exempt_pending: 'Started without approval (after-the-fact approval due)',
      exempt_approved: 'Approved after the fact', exempt_lapsed: 'After-the-fact approval overdue', superseded: 'Replaced by a later round',
    } as Record<string, string>,
  },
  approvals: {
    title: 'Approvals', crumb: 'Approvals', intro: 'Work orders waiting for approval before work, by type or cost threshold.', link: 'Approvals',
    tabs: 'Approval lists', tabPending: 'Pending', tabLapsed: 'Lapsed',
    caption: 'Pending approvals', captionLapsed: 'Lapsed approvals', number: 'Number', titleCol: 'Title', requestedBy: 'Requested by', why: 'Why approval',
    estimate: 'Estimate (USD)', waiting: 'Waiting', actions: 'Actions', decide: 'Decide', decideName: 'Decide {number}',
    whyType: 'Type: {type}', whyTypeRequired: 'The type needs approval', whyCost: 'Cost over {threshold} threshold', whyAfterFact: 'Emergency started before approval', whyReapproval: 'Estimate raised after approval',
    own: 'You created this one; another approver must decide.', safety: 'Safety',
    count: '{count} waiting', countOne: '1 waiting', loading: 'Loading approvals...',
    empty: 'Nothing is waiting for approval', emptyBody: 'New work orders that need approval appear here and you are notified.',
    emptyLapsed: 'No approvals have lapsed', emptyLapsedBody: 'Work started in an emergency appears here when its after-the-fact approval is overdue.',
    errorTitle: 'The approvals could not be loaded', what: 'approvals',
    deniedTitle: 'You cannot approve work orders', deniedBody: 'Needs work_orders.approve. Ask an approver to decide.',
    minutes: '{n} min', hours: '{n} hours', hour: '1 hour', days: '{n} days', day: '1 day',
    dialog: 'Decide {number}', dialogIntro: '{title}. Estimate {estimate} USD.', dialogIntroNoCost: '{title}.', formLabel: 'Approval decision',
    decision: 'Decision', approve: 'Approve', decline: 'Decline',
    reason: 'Reason', chooseReason: 'Choose a reason', reasonText: 'Explain', reasonTextHint: 'Required when the reason is Other. The planner sees it.',
    giveReason: 'Give a reason to decline.', otherRequired: 'Explain the reason.',
    approved: '{number} approved. The planner has been notified.', declined: '{number} declined. The planner has been notified.',
    notSaved: 'The decision was not saved. Nothing was changed.',
  },
};
