/**
 * Strings of Run 3 round R5a (contract F68-F75): the execute screen's Time, Downtime, Parts, Photos, asset outcome and Asset
 * history sections, the scr-wom-time-add dialog, the correction and ask-for-a-fix dialogs and the planner's read views on
 * scr-wom-detail. Imported only by lazily loaded work order components, so none of it is in the initial bundle (it is at its
 * budget). English only by decision P3. No compliance or legal sign-off statements (stack rules section 1).
 */
export const w5 = {
  hours: '{h} h',
  tabs: { time: 'Time and downtime', parts: 'Parts', files: 'Photos and files' },
  time: {
    title: 'Time', startTimer: 'Start timer', stop: 'Stop timer', running: 'Running since {time}', add: 'Add time',
    none: 'No time recorded yet.', estimate: 'Estimate {e} h. Actual {a} h. Variance {v}.', noEstimate: 'No estimate. Actual {a} h.',
    over: 'Over the estimate', listLabel: 'Time entries', late: 'Late entry: {reason}', lateNoReason: 'Late entry',
    corrected: 'Corrected to {hours} by {name} on {time}. Reason: {reason}', was: 'Recorded {hours}',
    fixAsked: 'Fix asked: {reason}', fixAskedNoReason: 'Fix asked', overLimit: 'This timer has run past the limit. Stop it, then ask for a fix if the time is wrong.',
    askFix: 'Ask for a fix', askFixName: 'Ask for a fix: {name} {hours} {date}', correct: 'Correct time', correctName: 'Correct time: {name} {hours} {date}',
    runningLabel: 'Running', rate: 'Rate {rate} USD per hour', cost: 'Cost {cost} USD',
    timerElsewhere: 'Your timer is running on another work order. Stop it there first.', started: 'Timer started.', stopped: 'Timer stopped: {hours}.',
    notInProgress: 'Time can be recorded once the work is started.', closed: 'Time cannot be added to a Closed work order. Corrections are made as addenda.',
    loadFailed: 'Time could not be loaded.',
  },
  add: {
    title: 'Add time', intro: 'Time is recorded per person per work order, by timer or by hand.', person: 'Person',
    personHint: 'Defaults to you. Entering time for someone else needs the edit permission.', me: '{name} (you)', date: 'Date', hours: 'Hours',
    hoursHint: 'Hours and tenths, for example 1.5.', note: 'Note', late: 'Late-entry reason', lateHint: 'The time is entered after the fact; say why.',
    save: 'Add time', hoursRange: 'Enter hours between 0.1 and 24.', dateRequired: 'Enter the date.', dateFuture: 'Date cannot be in the future.',
    lateRequired: 'Enter the reason for the late entry.', overEstimate: 'This takes the work order over its estimate: {after} h of {est} h. Add a note to explain.',
    added: '{hours} added for {name}.',
  },
  fix: {
    title: 'Ask for a fix', intro: 'Say what is wrong with this entry. A supervisor files the correction; your entry stays as recorded.',
    reason: 'Reason', save: 'Send the request', sent: 'Fix requested. A supervisor is notified.',
  },
  correct: {
    title: 'Correct time', intro: 'The original entry is kept. The technician is notified and sees both values.', hours: 'Hours', date: 'Date',
    note: 'Note', reason: 'Reason', save: 'Save correction', saved: 'Correction saved. The technician is notified.',
    noChange: 'Change the hours, the date or the note.', current: 'Recorded now: {hours} on {date}.',
  },
  down: {
    title: 'Downtime', intro: 'Record when an asset on this job goes down and when it is back in service. Overlapping times count once.',
    down: 'Asset is down', up: 'Back in service', downNow: 'Down now', running: 'In service', none: 'No downtime recorded on this job.',
    total: 'Downtime {h} h', interval: '{from} to {to}', open: 'Since {from}', noAssets: 'No asset on this work order.',
    downTitle: 'Asset is down', upTitle: 'Back in service', asset: 'Asset', reason: 'Reason', start: 'Start', end: 'End', late: 'Late-entry reason',
    timeHint: 'Defaults to now. Times in {zone}.', save: 'Save', reasonRequired: 'Choose the reason.', timeRequired: 'Enter the time.',
    timeFuture: 'The time cannot be in the future.', saved: 'Downtime recorded.', noReasons: 'No out-of-service reasons are available. Ask an administrator.',
    sources: { manual: 'Recorded on the asset', work_order: 'Recorded on a work order', out_of_service: 'Out of service', import: 'Imported' } as Record<string, string>,
    loadFailed: 'Downtime could not be loaded.',
  },
  parts: {
    title: 'Parts', notice: 'Parts are listed here for the record. Stock is not tracked yet.', add: 'Add part', none: 'No parts listed.',
    quantity: 'Quantity', availability: 'Availability', unitCost: 'Unit cost', state: 'State', notTracked: 'Not tracked', notAvailable: 'Not available',
    planned: 'Planned', used: 'Used', markUsed: 'Mark used', markUsedName: 'Mark used: {name}', review: 'Needs review', usd: '{v} USD',
    dialogTitle: 'Add part', description: 'Description', descHint: 'Type to see parts already entered on work orders, so the same part is not listed twice.',
    unit: 'Unit', unitDefault: 'each', itemRef: 'Part number', itemRefHint: 'Leave blank for a one-off part. A one-off part is marked for review.',
    cost: 'Unit cost (USD)', costHint: 'Leave blank when the cost is not known.', asset: 'Asset', wholeOrder: 'The whole work order', save: 'Add part',
    descRequired: 'Enter a description.', qtyRange: 'Enter a quantity more than 0.', costInvalid: 'Enter a cost of 0 or more, or leave it blank.',
    added: 'Part {name} added.', updated: 'Part {name} marked used.', loadFailed: 'Parts could not be loaded.',
    // Run 5 R2b (WOM-21, INV-15, INV-02, INV-04; r2_design.md section 9): catalogue lines, reserve and issue from the storeroom
    r5: {
      actions: { reserve: 'Reserve', unreserve: 'Unreserve', issue: 'Issue', return: 'Return', substitute: 'Substitute', not_used: 'Not used' } as Record<string, string>,
      actionName: '{action}: {name}', done: { reserve: '{name} reserved.', unreserve: '{name} unreserved.', not_used: '{name} marked not used.' } as Record<string, string>,
      states: { planned: 'Planned', reserved: 'Reserved', issued: 'Issued', returned: 'Returned', not_used: 'Not used', used: 'Used' } as Record<string, string>,
      reserved: 'Reserved', backorder: 'Backorder', issued: 'Issued', returned: 'Returned', hazard: 'Hazard', notChecked: 'Not checked',
      orTyped: 'Or describe a part that is not in the catalogue', suggestions: 'Parts for this asset', suggestionLine: '{part} {description}: {q} for {asset}',
      addSuggestion: 'Add', addSuggestionName: 'Add {part}', suggestionAdded: 'Part {name} added.',
      issueTitle: 'Issue {name}', bin: 'Bin', chooseBin: 'Choose the bin', binOption: '{room} / {bin} (available {q})', quantity: 'Quantity', unit: 'Unit',
      binRequired: 'Choose the bin.', issueSave: 'Issue to work order', overrideReason: 'Override reason', overrideSave: 'Override and issue',
      overrideHint: 'Recorded with your name and shown in the negative stock override report.', overrideRequired: 'Give an override reason of 3 to 500 characters.',
      binOnHand: 'Bin on hand: {q}.', issued_: '{name} issued.', issueFailed: 'Not issued', noBins: 'No bin holds this part at the order site.',
      returnTitle: 'Return {name}', returnIntro: 'Issued {issued}, returned so far {returned}.', mode: 'Where it goes', restock: 'Return to stock', scrap: 'Scrap',
      reason: 'Reason', reasonHint: 'Required for scrap.', reasonRequired: 'Give a reason for the scrap.', returnSave: 'Return', returned_: '{name} returned.',
      returnFailed: 'Not returned',
      substituteTitle: 'Substitute {name}', substituteIntro: 'Replace the part on this line with an alternate.', alternate: 'Alternate part',
      chooseAlternate: 'Choose the alternate', alternateRequired: 'Choose the alternate part.', needsApproval: 'Needs approval', approved: 'Approved alternate',
      noAlternates: 'This part has no alternate that may replace it.', substituteSave: 'Substitute', substituted: '{name} substituted.', substituteFailed: 'Not substituted',
      reasonText: 'Give a reason of 3 to 500 characters.', qtyBad: 'Enter a quantity greater than 0.',
      // Run 5 R3b (INV-18, INV-19): a direct purchase for this order, and the line cost of a direct line
      requestPurchase: 'Request purchase', lineCost: 'Line cost',
      // Run 5 R4b (INV-16, K237): the earliest expected date of an open purchase order
      onOrderExpected: '{text}, on order: expected {date}',
    },
  },
  other: {
    title: 'Other costs', add: 'Add other cost', none: 'No other costs.', dialogTitle: 'Add other cost', description: 'Description', category: 'Category',
    amount: 'Amount (USD)', date: 'Date', save: 'Add cost', descRequired: 'Enter a description.', categoryRequired: 'Choose the category.',
    amountInvalid: 'Enter an amount of 0 or more.', dateRequired: 'Enter the date.', added: 'Cost {name} added.', noCategories: 'No cost categories are available. Ask an administrator.',
  },
  files: {
    title: 'Photos', intro: 'Add photos from the camera or the gallery, several at a time, and files. Photos must be JPEG or PNG.',
    label: 'Label', before: 'Before', after: 'After', noLabel: 'No label', takePhoto: 'Take photo', gallery: 'Choose from gallery', file: 'Attach a file',
    attached: 'Attached', notAttached: 'Not attached', refused: 'Refused', uploading: 'Uploading', retry: 'Retry', retryName: 'Retry {name}',
    none: 'No photos or files yet.', photoMessage: 'Photos must be JPEG or PNG. Set the phone camera to Most Compatible.',
    download: 'Download {name}', listLabel: 'Photos and files on this work order', closed: 'Files cannot be added to a Closed work order. Corrections are made as addenda.',
    loadFailed: 'Photos and files could not be loaded.', held: 'Waiting for the safety check',
  },
  lines: {
    title: 'Assets on this job', outcome: 'Outcome', none: 'Not recorded', record: 'Record outcome', recordName: 'Record outcome: {name}',
    remove: 'Remove', removeName: 'Remove {name}', actions: 'Actions',
    outcomes: { done: 'Done', not_done: 'Not done', failed: 'Failed', not_applicable: 'Not applicable' } as Record<string, string>,
    failedAt: 'Failed at {time}', failedUnknown: 'Failure time not known',
    dialogTitle: 'Asset outcome', failureAt: 'When did it fail?', unknown: 'The failure time is not known', notes: 'Notes', save: 'Save outcome',
    outcomeRequired: 'Choose the outcome.', failureRequired: 'Enter when it failed, or tick that the time is not known.', saved: 'Outcome saved for {name}.',
    removeTitle: 'Remove asset from this work order', removeIntro: 'The asset line is kept with the reason. An asset with steps, time or downtime recorded stays on the work order.',
    reason: 'Reason', removeSave: 'Remove asset', hasWork: 'This asset has steps, time or downtime recorded, so it stays on the work order.',
    removed: '{name} removed from the work order.', technicianOwned: 'The technician recorded this value. Ask them to change it.',
  },
  history: {
    title: 'Asset history', intro: 'The most recent failures on this asset first.', loadMore: 'Load more', none: 'No failures recorded on this asset.',
    seeAll: 'See the full history of {name}', failed: 'Failed', completed: 'Completed {time}', loadFailed: 'The asset history could not be loaded.',
  },
};
