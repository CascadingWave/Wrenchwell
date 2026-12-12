/**
 * User-facing strings of Run 3 rounds R1a (work order core: WOM-02, 03, 04, 05, 08, 41, 42) and R1b (WOM-06 priorities and the
 * response clock, MOB-02 typed asset code, MOB-08 retry). English only by decision P3;
 * whole sentences with named placeholders ({name}), filled with fmt() from core/i18n. Wording from the mockups
 * design/ui-spec/scr-wom-list, -add, -detail, -type-list and -status-reasons. Where the mockups name values the
 * functional spec replaced (closeout levels Quick/Standard/Signed, priority Normal, "Resume work order"), the spec words
 * are used: the four closeout levels below, priorities from the API, and "Release hold".
 * Word rules: Cancelled and Declined (never Rejected or canceled); never "compliant".
 */
export const wo = {
  nav: { workOrders: 'Work orders', types: 'Work order types', reasons: 'Work order reasons', priorities: 'Work order priorities' },
  common: {
    req: '(required)', opt: '(optional)', dash: '-', cancel: 'Cancel', back: 'Back', save: 'Save', tryAgain: 'Try again', reload: 'Reload',
    yes: 'Yes', no: 'No', active: 'Active', inactive: 'Inactive', retired: 'Retired', loading: 'Loading...', saving: 'Saving...',
    fixFields: 'Fix {count} fields before saving', fixField: 'Fix 1 field before saving', fixBelow: 'Fix the fields marked below.',
    notSavedTitle: 'The change was not saved', notSavedBody: 'Your entries are still here. Nothing was changed.',
    deniedAction: 'You cannot do this', tooLong: 'Use {max} characters or fewer.', zone: 'Times shown in {zone}.',
    readOnlyWhy: 'Needs work_orders.administer. Ask an administrator.', reference: 'Reference: {ref}.',
  },
  // the eleven statuses (spec 6.1); the screen shows the organization's label from the API when it has one
  status: {
    draft: 'Draft', pending_approval: 'Pending approval', approved: 'Approved', planned: 'Planned', scheduled: 'Scheduled', in_progress: 'In progress',
    on_hold: 'On hold', completed: 'Completed', closed: 'Closed', cancelled: 'Cancelled', declined: 'Declined',
  } as Record<string, string>,
  // the button of each transition (only those the server lists in allowedTransitions are drawn)
  action: {
    submit: 'Submit for approval', approve: 'Approve', decline: 'Decline', plan: 'Mark as planned', schedule: 'Schedule', unschedule: 'Unschedule',
    start: 'Start work', hold: 'Put on hold', release: 'Release hold', complete: 'Complete work order', return: 'Return to in progress',
    close: 'Close work order', reopen: 'Reopen', cancel: 'Cancel work order',
  } as Record<string, string>,
  // past tense of each transition for the history
  done: {
    create: 'Created', submit: 'Submitted for approval', approve: 'Approved', decline: 'Declined', plan: 'Planned', schedule: 'Scheduled',
    unschedule: 'Unscheduled', start: 'Started', hold: 'Held', release: 'Released', complete: 'Completed', return: 'Returned', close: 'Closed',
    reopen: 'Reopened', cancel: 'Cancelled', import: 'Imported',
  } as Record<string, string>,
  // closeout levels (spec Closeout section 5): the four fixed codes
  level: { routine: 'Routine', breakdown: 'Breakdown', safety_critical: 'Safety-critical', regulated_inspection: 'Regulated inspection' } as Record<string, string>,

  // ---------- scr-wom-list ----------
  list: {
    title: 'Work orders', crumb: 'All work orders', intro: 'Search, filter and act on work orders for your sites. Closed work orders are read only.',
    add: 'Add work order', addWhy: 'Needs work_orders.create. Ask a planner or supervisor, or raise a request.',
    filterLabel: 'Filter work orders', search: 'Search', searchHint: 'Number, title or asset.', status: 'Filter: status', anyStatus: 'Any status',
    apply: 'Apply filters', clear: 'Clear all filters', caption: 'Work orders', number: 'Number', titleCol: 'Title', priority: 'Priority', statusCol: 'Status',
    site: 'Site', asset: 'Asset', due: 'Due', flags: 'Flags', safety: 'Safety', noun: 'work orders', loading: 'Loading work orders...',
    empty: 'No work orders yet', emptyBody: 'Add the first work order. It gets its number when you save it.',
    noResults: 'No work orders match these filters', noResultsBody: 'Try fewer filters or a different search.',
    errorTitle: 'The work order list could not be loaded', unavailableTitle: 'Work order data is unavailable',
    unavailableBody: 'The service did not respond. Counts and statuses are not shown because they cannot be confirmed. Try again shortly.',
    deniedTitle: 'You cannot view work orders', what: 'work order list', searchChip: 'Search: {q}', statusChip: 'Status: {status}',
  },

  // ---------- scr-wom-add ----------
  add: {
    title: 'Add work order', crumb: 'Add work order', formLabel: 'Add work order',
    intro: 'One form. The number is assigned when you save. Save as Draft, or submit for approval when your type needs it.',
    titleLabel: 'Title', description: 'Description', type: 'Type', chooseType: 'Choose a type',
    typeHint: 'From the type list your administrator maintains. The type sets the closeout level and whether approval is needed.',
    typeLevel: 'Closeout level for this type: {level}.', priority: 'Priority', choosePriority: 'Choose a priority', location: 'Location',
    chooseLocation: 'Choose a location', locationHint: 'Where the work is done. The site comes from the location.', assets: 'Assets',
    assetsHint: 'Optional. Add the assets the work is on; a safety-critical asset sets the safety flag.', addAsset: 'Add an asset',
    removeAsset: 'Remove {asset}', noAssets: 'No assets added.', due: 'Due date', saveDraft: 'Save as Draft', saveSubmit: 'Save and submit for approval',
    titleRequired: 'Enter a title.', titleLength: 'Use 3 to 200 characters.', typeRequired: 'Choose a type.', priorityRequired: 'Choose a priority.',
    locationRequired: 'Choose a location.', descriptionLong: 'Keep the description to 4000 characters.',
    deniedTitle: 'You cannot add work orders', deniedBody: 'Needs work_orders.create. You can raise a request instead and a planner will review it.',
    noPriorities: 'The priority list could not be read with your role. Ask an administrator.', saved: '{number} saved as Draft.',
    submitted: '{number} saved and submitted for approval.', notSubmitted: '{number} was saved as Draft but not submitted: {why}',
    errorTitle: 'The work order was not saved', what: 'work order', loading: 'Loading the form...',
    safetyTitle: 'Safety flag will be on', safetyBody: 'A safety-critical type or asset sets the safety flag when you save.',
    // R1b MOB-08: a save whose answer was lost or failed on the server keeps the entries and offers Retry with the same id
    notSavedTitle: 'Not saved',
    notSavedRetry: 'The connection failed or the service did not answer. Your entries are still here. Retry sends the same work order again, so it is never added twice.',
    retry: 'Retry', alreadySaved: '{number} was already saved. It is shown here.',
    // R1b MOB-02-AC4: typed asset code entry (works without a camera)
    assetSearchHint: 'Type 3 or more characters of the name, tag or code, or press Enter.', assetResults: 'Matching assets', chooseAsset: 'Choose an asset',
    searching: 'Searching...', noMatch: 'No asset matches in your sites.', scan: 'Scan a label', hideScan: 'Close label entry',
    typedCode: 'Enter code by typing', typedHint: 'The code printed on the asset label.', find: 'Find asset', startCamera: 'Start camera', stopCamera: 'Stop camera',
    cameraLabel: 'Camera view of the label', codeRequired: 'Type the code printed on the label.', codeNotFound: 'No asset with code {code} in your sites.',
    codeMany: '{count} assets match {code}. Choose one from Matching assets.', added: '{asset} added.', cameraBlocked: 'The camera is not available. Type the code instead.',
  },

  // ---------- scr-wom-detail ----------
  detail: {
    crumb: 'Work orders', loading: 'Loading the work order...', statusTitle: 'Status: {status}', statusHeldTitle: 'Status: {status} - {reason}',
    subtitle: '{type}, {priority}. {location}.', created: 'Created {when} by {who}.', heldBy: 'Held by {who} on {when}.',
    nextSteps: 'Steps you can take', noSteps: 'No steps are open to you on this work order now.', tracker: 'Work order progress',
    trackApproved: 'Approved', trackScheduled: 'Scheduled', trackInProgress: 'In progress', trackCompleted: 'Completed', trackClosed: 'Closed', trackDraft: 'Draft',
    tabs: 'Work order sections', tabDetails: 'Details', tabHistory: 'History', details: 'Details', assets: 'Assets on this work order', noAssets: 'No assets; the work is at the location.',
    kvStatus: 'Status', kvType: 'Type', kvLevel: 'Closeout level', kvPriority: 'Priority', kvSite: 'Site', kvLocation: 'Location', kvDue: 'Due',
    kvScheduled: 'Scheduled start', kvPlanned: 'Planned or unplanned', planned: 'Planned work', unplanned: 'Unplanned work', kvHours: 'Estimated hours',
    kvCost: 'Estimated cost', kvContact: 'Contact', kvCreated: 'Created', kvSafety: 'Safety flag', safetyOn: 'On', safetyOff: 'Off',
    assetCol: 'Asset', tagCol: 'Tag', safetyCol: 'Safety-critical',
    // safety flag (WOM-08)
    safetyTitle: 'Safety flag on', safetyBody: 'This work order is safety-flagged. Closeout needs a verifier other than the person who completes the work.',
    safetyOverridden: 'Changed by override. Reason: {reason}', safetyChange: 'Change safety flag', safetyDialog: 'Change the safety flag',
    safetyIntro: 'An override is audited with your name and reason. You cannot change the flag on a work order you requested.',
    safetyFlagLabel: 'Safety flag on', safetyReason: 'Why the flag changes', safetyReasonRequired: 'Give the reason for the override.',
    safetySaved: 'Safety flag of {number} changed.', saveFlag: 'Save safety flag',
    // occurred-at and late entry (WOM-42)
    pastTime: 'Record a time in the past', pastIntro: 'Use this when the step happened earlier than now. The server records when you entered it.',
    occurredAt: 'Occurred at', occurredHint: 'Time in {zone}. Leave empty for now.', lateReason: 'Why is this entered late?',
    lateNeeded: 'Say why it is entered late, then take the step again.',
    // transition dialog
    holdTitle: 'Put {number} on hold', holdIntro: 'Choose the reason from the hold reason list. Release hold returns it to where it was.',
    cancelTitle: 'Cancel {number}', cancelIntro: 'A Cancelled work order stays on record and cannot be changed afterwards.',
    declineTitle: 'Decline {number}', declineIntro: 'A Declined work order stays on record with the reason.',
    scheduleTitle: 'Schedule {number}', scheduleIntro: 'Choose when the work starts.', scheduledStart: 'Scheduled start',
    scheduledHint: 'Time in {zone}.', scheduledRequired: 'Choose the scheduled start.',
    reason: 'Reason', chooseReason: 'Choose a reason', otherText: 'Describe the reason', otherHint: 'Needed when the reason is Other. Up to 200 characters.',
    reasonRequired: 'Choose a reason.', otherRequired: 'Describe the reason.', noReasons: 'No reasons are active in this list. An administrator adds them under Work order reasons.',
    stepDone: '{number}: {step}.', invalidTitle: 'This step is not available now', invalidBody: 'The work order changed. Steps you can take now: {allowed}.',
    invalidNone: 'The work order changed. No steps are open to you now.', refusedTitle: 'The step was not taken',
    // edit (PATCH)
    edit: 'Edit details', editTitle: 'Edit details', saveChanges: 'Save changes', editSaved: '{number} saved.', noChanges: 'Nothing changed.',
    // history
    historyCaption: 'Status history, newest first', historyEmpty: 'No history yet.', by: 'by {who}', reasonLine: 'Reason: {reason}',
    lateLine: 'Entered late: {reason}', recordedLine: 'Occurred {occurred}; recorded {recorded}.', historyError: 'The history could not be loaded.',
    // R1b WOM-06 response clock in the header
    clockRunning: 'Response: {left}', clockPaused: 'Response: Paused', clockStopped: 'Response: Stopped', clockBreached: 'Response: Breached',
    leftHoursMinutes: '{h} h {m} min left', leftHours: '{h} h left', leftMinutes: '{m} min left', priorityChip: 'Priority: {priority}',
    clockFallback: 'Counted in wall time: the site has no business calendar.', clockBusiness: 'Counted in business hours.',
    notFoundTitle: 'Not found', notFoundBody: 'It may belong to another organization or a site outside your scope. Nothing further is disclosed.',
    errorTitle: 'The work order could not be loaded', what: 'work order',
  },

  // ---------- scr-wom-type-list ----------
  types: {
    title: 'Work order types', crumb: 'Work order types',
    intro: 'Types set the closeout level and whether approval and a different verifier are needed.', add: 'Add type', caption: 'Work order types',
    name: 'Name', level: 'Closeout level', approval: 'Approval', verifier: 'Different verifier', planned: 'Planned by default', regulated: 'Regulated',
    statusCol: 'Status', inUse: 'In use', actions: 'Actions', edit: 'Edit', editNamed: 'Edit {name}', noun: 'types', loading: 'Loading types...',
    empty: 'No work order types yet', emptyBody: 'Add a type to start creating work orders.', notSet: 'Not set',
    addTitle: 'Add type', editTitle: 'Edit type: {name}', formLabel: 'Work order type', chooseLevel: 'Choose a closeout level',
    approvalLabel: 'Needs approval before work', verifierLabel: 'A different person verifies the work', plannedLabel: 'Planned work by default',
    regulatedLabel: 'Regulated work', activeLabel: 'Active', inUseNote: 'Used by work orders. Existing work orders keep their closeout level.',
    nameRequired: 'Enter a name.', levelRequired: 'Choose a closeout level.', saved: 'Type {name} saved.',
    deniedTitle: 'You cannot view work order types', errorTitle: 'The types could not be loaded', what: 'type list',
  },

  // ---------- scr-wom-priority-list (R1b WOM-06) ----------
  priorities: {
    title: 'Priorities', crumb: 'Priorities', caption: 'Priorities', noun: 'priorities', loading: 'Loading priorities...',
    intro: 'Each priority has a response target. The response clock starts when a work order is created or approved and stops when work starts. The safety flag is separate and is not a priority.',
    rank: 'Rank', name: 'Name', target: 'Respond within', basis: 'Clock basis', breach: 'When the target passes', emergencyCol: 'Approval exemption',
    statusCol: 'Status', inUse: 'In use', actions: 'Actions', edit: 'Edit', editNamed: 'Edit {name}', editTitle: 'Edit priority: {name}', formLabel: 'Priority',
    minutes: '{n} min', noTarget: 'No target', empty: 'No priorities yet', emptyBody: 'Work orders need a priority. Priorities come from the setup defaults.',
    nameLabel: 'Name', rankLabel: 'Rank', rankHint: '1 is most urgent. Lists sort by rank.', targetLabel: 'Respond within, minutes',
    targetHint: 'Whole minutes. Leave empty for no target (no response clock).', basisLabel: 'Clock basis', breachLabel: 'When the target passes',
    emergencyLabel: 'Emergency level (may start work before approval)', activeLabel: 'Active',
    inUseNote: 'Work orders with a running or stopped clock keep the target they started with. New targets apply to new clocks only.',
    nameRequired: 'Enter a name.', rankWhole: 'Enter a whole number of 1 or more.', targetWhole: 'Enter 1 or more, as whole minutes, or leave it empty.',
    saved: 'Priority {name} saved.', what: 'priority list', readOnly: 'Read only for this role',
  },
  clockBasis: { wall: 'Wall clock', business: 'Business hours' } as Record<string, string>,
  breachAction: { notify_supervisor: 'Notify supervisor', escalate: 'Escalate' } as Record<string, string>,

  // ---------- scr-wom-status-reasons ----------
  reasons: {
    title: 'Hold, cancel and decline reasons', crumb: 'Hold, cancel and decline reasons',
    intro: 'Putting a work order on hold, cancelling it or declining it needs a reason from these lists.', add: 'Add reason', tabs: 'Reason lists and statuses',
    tabHold: 'Hold reasons', tabCancel: 'Cancel reasons', tabDecline: 'Decline reasons', tabStatuses: 'Statuses',
    reason: 'Reason', statusCol: 'Status', actions: 'Actions', retire: 'Retire', retireNamed: 'Retire {name}', system: 'System reason', noun: 'reasons',
    empty: 'No reasons in this list yet', emptyBody: 'Work orders cannot use this step until at least one reason exists.',
    retiredNote: 'Retired reasons stay on the history of the work orders that used them.',
    addTitle: 'Add a {list} reason', formLabel: 'Reason', label: 'Reason', labelRequired: 'Enter the reason.', saved: 'Reason {name} added.',
    retireTitle: 'Retire {name}?', retireBody: 'It can no longer be chosen. Work orders that used it keep it in their history.', retireConfirm: 'Retire reason',
    retiredDone: 'Reason {name} retired.', refusedTitle: 'The reason was not changed',
    // statuses tab (WOM-04 AC4)
    statusesCaption: 'Work order statuses', statusLabel: 'Label', code: 'Code', visible: 'Shown', hidden: 'Hidden', hide: 'Hide', show: 'Show',
    hideNamed: 'Hide {name}', showNamed: 'Show {name}', rename: 'Relabel', renameNamed: 'Relabel {name}', neededBy: 'Needed: {reason}',
    blockedTitle: 'This status cannot be hidden', hiddenDone: 'Status {name} hidden.', shownDone: 'Status {name} shown.',
    relabelTitle: 'Relabel status {name}', relabelLabel: 'Label', relabelHint: 'Up to 60 characters. The code stays {code}.', relabelDone: 'Status relabelled to {name}.',
    deniedTitle: 'You cannot view these lists', errorTitle: 'The list could not be loaded', what: 'reason list', loading: 'Loading...',
  },
};
