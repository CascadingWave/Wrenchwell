/**
 * User-facing strings for Run 3 round R7a (contract F121-F130): the work order list's search, filters, columns, saved views,
 * Export CSV and selection (scr-wom-list), bulk actions (scr-wom-bulk), the print view additions (scr-wom-print), the QR deep link
 * landing (/w/:code), the planned/unplanned choice (scr-wom-add) and the PM seams on the detail (scr-wom-detail). English only by
 * decision P3; whole sentences with named placeholders ({name}), filled with fmt(). Imported only by lazy screens, so none of it
 * reaches the initial bundle.
 */
export const w7 = {
  words: {
    notEvaluated: 'Not evaluated', notClosedMark: 'Not closed - working copy', generated: 'Generated', pmLine: 'PM schedule (arrives with the PM module)',
    imported: 'Imported - unsigned', plannedRequired: 'Choose planned or unplanned work.',
  },
  list: {
    type: 'Filter: type', priority: 'Filter: priority', safety: 'Filter: safety flag', safetyOn: 'Safety flagged', safetyOff: 'Not safety flagged',
    assigned: 'Filter: assigned to', anyone: 'Anyone', mine: 'Assigned to me', unassigned: 'Unassigned', any: 'Any',
    more: 'More filters', planned: 'Filter: planned or unplanned', plannedYes: 'Planned work', plannedNo: 'Unplanned work',
    generated: 'Filter: generated', generatedYes: 'Generated', generatedNo: 'Not generated', imported: 'Filter: imported', importedYes: 'Imported', importedNo: 'Not imported',
    dueFrom: 'Due from', dueTo: 'Due to', custom: 'Filter: custom field', noCustom: 'No custom field', customValue: 'Custom field value', customMin: 'Custom field from',
    customMax: 'Custom field to', customHint: 'One custom field at a time. Text matches part of the value; a choice matches exactly.',
    columns: 'Columns', columnsHint: 'Show custom fields as columns. The export uses the same columns.',
    sort: 'Sort by', sortDefault: 'Newest first', sortNumber: 'Number', sortPriority: 'Priority', sortDue: 'Due', sortCreated: 'Created', sortUpdated: 'Last updated',
    dir: 'Order', asc: 'Ascending', desc: 'Descending', sortChip: 'Sorted by {column}, {dir}',
    exportCsv: 'Export CSV', exportHint: 'Export needs work_orders.export and is audited.', exportFailed: 'The export could not be prepared. Nothing was changed.',
    exportDenied: 'You cannot export the list. Needs work_orders.export.', importHistory: 'Import history',
    selectAll: 'Select all work orders on this page', select: 'Select {number}', bulk: 'Bulk actions ({count} selected)', bulkNone: 'Bulk actions',
    bulkWhy: 'Tick the work orders to change first.', type1: 'Type', assignedCol: 'Assigned', cards: 'Work orders',
    typeChip: 'Type: {value}', priorityChip: 'Priority: {value}', safetyChip: 'Safety: {value}', assignedChip: 'Assigned: {value}', plannedChip: '{value}',
    generatedChip: '{value}', importedChip: '{value}', dueChip: 'Due {from} to {to}', customChip: '{field}: {value}', open: 'Open {number}', dueLine: 'Due {date}',
  },
  bulk: {
    title: 'Bulk actions', pageTitle: 'Bulk actions - Wrenchwell', crumb: 'Bulk actions', intro: 'Apply one change to the work orders you selected. Closed and Cancelled work orders are skipped.',
    selected: '{count} work orders selected', selectedOne: '1 work order selected', item: '{number} {title} ({status})', formLabel: 'Bulk action',
    action: 'Action', chooseAction: 'Choose an action', assign: 'Assign', reprioritize: 'Change priority', hold: 'Put on hold', release: 'Release from hold', cancel: 'Cancel',
    assignTo: 'Assign to', choosePerson: 'Choose a person', team: 'Team', noTeam: 'No team', assignHint: 'Qualification is checked for each work order. Warnings are listed in the results.',
    priority: 'New priority', choosePriority: 'Choose a priority', priorityHint: 'Response targets are recalculated from the time of change; the old priority stays in each history.',
    holdReason: 'Hold reason', cancelReason: 'Cancel reason', chooseReason: 'Choose a reason', reasonText: 'Reason details', releaseHint: 'Each work order on hold returns to the status it had before.',
    apply: 'Apply to {count} work orders', applyOne: 'Apply to 1 work order', back: 'Back to the list', actionRequired: 'Choose an action.', personRequired: 'Choose a person or a team.',
    priorityRequired: 'Choose a priority.', none: 'No work orders selected', noneBody: 'Go back to the list and tick the work orders to change.',
    deniedTitle: 'You cannot run bulk actions', deniedBody: 'Needs work_orders.edit; Assign also needs work_orders.assign.',
    applied: 'Applied to {applied} of {total} work orders', appliedBody: '{refused} were skipped. Nothing else was changed.', appliedAll: 'Nothing was skipped.',
    results: 'Bulk results', number: 'Number', result: 'Result', why: 'Why', changed: 'Changed', skipped: 'Skipped',
    errorTitle: 'The bulk action was not saved', errorBody: 'No work order was changed.', what: 'bulk action',
    loading: 'Loading the choices...',
  },
  print: {
    time: 'Time', timeNone: 'No time recorded.', person: 'Person', date: 'Date', hours: 'Hours', hoursValue: '{hours} h', parts: 'Parts', partsNone: 'No parts listed.',
    part: 'Part', quantity: 'Quantity', availability: 'Availability', unitCost: 'Unit cost', state: 'State', notUsed: 'Not used', qrHint: 'Scan to open this work order on a phone.',
  },
  qr: { name: 'QR code for {number}', title: 'QR code', hint: 'Scan with a phone camera to open this work order. You sign in first.', failed: 'The QR code could not be drawn.' },
  landing: {
    title: 'Opening work order', pageTitle: 'Work order not found - Wrenchwell', loading: 'Finding the work order...', notFound: 'Work order not found or no access',
    notFoundBody: 'The code does not match a work order you can open. Check the label, or ask a planner.', back: 'Go to work orders',
    errorTitle: 'The work order could not be opened', what: 'work order link',
  },
  seams: {
    title: 'Planning', brokeIn: 'Broke into the schedule', override: 'Override', overrideName: 'Override broke into the schedule',
    dialog: 'Override broke into the schedule', dialogIntro: 'Until the PM module supplies a freeze point this is Not evaluated. An override is kept with who and why.',
    value: 'Broke into the schedule', yes: 'Yes', no: 'No', reason: 'Reason', save: 'Save override', valueRequired: 'Choose Yes or No.', reasonRequired: 'Give a reason.',
    saved: 'Broke into the schedule set to {value}.', overridden: 'Overridden by {who}: {reason}', plannedLocked: 'Generated and PM-linked work orders are always planned.',
  },
  add: { planned: 'Planned or unplanned', plannedWork: 'Planned work', unplannedWork: 'Unplanned work', plannedHint: 'Planned work was scheduled ahead; unplanned work came up.' },
  requests: {
    exportCsv: 'Export CSV', exportFailed: 'The export could not be prepared. Nothing was changed.', exportDenied: 'You cannot export requests. Needs requests.export.',
  },
  importKind: 'Work orders (historical, closed)',
};
