/**
 * Run 5 R2b strings of the parts screens added in R2 (scr-prt-review, scr-stk-transfer-list, scr-stk-transfer-form, the part detail tabs
 * "Alternates and suitability" and "Attachments") and of the two shared pieces used outside the parts chunk (the part picker and the hazard
 * banner). Lazy: imported only by lazily loaded screens. `pick` and `hazard` are separate exports so a work order, PM or asset chunk that
 * uses the picker does not pull the parts screen copy. The labels named in r2_design.md section 9 are E2E selectors: keep them exactly.
 */
export const pick = {
  label: 'Catalogue part', hint: 'Type a part number, a description or a P- label code.', searching: 'Searching...', none: 'No active part matches.',
  choose: 'Choose {part}', picked: 'Picked: {part}', change: 'Change part', failed: 'The catalogue could not be searched.', hazard: 'Hazard',
  results: 'Matching parts',
};

export const hazard = {
  title: 'Hazardous part', body: 'Read the safety data sheet before you handle this part.', open: 'Open safety data sheet', none: 'No safety data sheet on file',
};

export const prt2 = {
  common: { req: '(required)', opt: '(optional)', cancel: 'Cancel', dash: '-', loading: 'Loading...', reason: 'Reason', reasonRequired: 'Give a reason of 3 to 500 characters.' },
  review: {
    title: 'Parts to review', pageTitle: 'Parts to review - Wrenchwell',
    intro: 'Parts typed on a work order that are not in the catalogue. Link each to a part, create a part, or dismiss it.',
    tabs: { open: 'Open', decided: 'Decided' }, caption: 'Parts to review', order: 'Work order', description: 'Description typed', quantity: 'Quantity',
    asset: 'Asset', entered: 'Entered by and when', actions: 'Actions', outcome: 'Decision', critical: 'Critical asset', age: '{n} days ago', today: 'today',
    link: 'Link to part', create: 'Create part', dismiss: 'Dismiss', linkName: 'Link to part: {line}', createName: 'Create part: {line}', dismissName: 'Dismiss: {line}',
    linkTitle: 'Link {line} to a part', linkIntro: 'Linking posts no issue: cost and stock follow the part from now on.', linkSave: 'Link to part',
    createTitle: 'Create a part from {line}', createSave: 'Create part and link line', partNumber: 'New part number', partDescription: 'Description',
    unit: 'Stock unit', chooseUnit: 'Choose the stock unit', partNumberRequired: 'Enter the part number.', descriptionRequired: 'Enter a description.',
    unitRequired: 'Choose the stock unit.', partRequired: 'Choose the part.',
    dismissTitle: 'Dismiss {line}', dismissIntro: 'The line stays on the work order as typed. The reason is recorded.', dismissSave: 'Dismiss line',
    linked: '{line} linked.', created: 'Part created and {line} linked.', dismissed: '{line} dismissed.', failed: 'Nothing was changed',
    states: { open: 'Open', none: 'Open', linked: 'Linked', created: 'Part created', dismissed: 'Dismissed' } as Record<string, string>,
    empty: 'No lines to review', emptyBody: 'Every part used on a work order is in the catalogue.', emptyDecided: 'No decisions yet', what: 'parts to review',
    showing: '{n} lines', showingOne: '1 line',
  },
  transfers: {
    title: 'Transfers', pageTitle: 'Transfers - Wrenchwell', intro: 'Transfers between bins, storerooms and sites, with an In transit state.',
    newTransfer: 'New transfer', createWhy: 'Creating a transfer needs the permission inventory.transfer.', filterForm: 'Filter transfers', state: 'State',
    all: 'All', apply: 'Apply filters', caption: 'Transfers', number: 'Transfer', from: 'From', to: 'To', lines: 'Lines', shipped: 'Shipped', created: 'Created',
    aged: 'Aged', agedHint: 'In transit for longer than the aging limit.', lineCount: '{n} lines', lineOne: '1 line',
    states: { draft: 'Draft', in_transit: 'In transit', received: 'Received', cancelled: 'Cancelled' } as Record<string, string>,
    empty: 'No transfers yet', emptyBody: 'A transfer moves stock between bins, storerooms or sites and shows it as In transit until it is received.',
    noMatch: 'No transfers match', clear: 'Clear filters', what: 'transfers', ledgerLink: 'Transfers',
  },
  transfer: {
    titleNew: 'New transfer', title: 'Transfer {number}', pageTitle: 'Transfer - Wrenchwell', formLabel: 'Transfer',
    intro: 'Draft, ship and receive a transfer between bins, storerooms or sites.', state: 'State: {state}',
    fromRoom: 'From storeroom', toRoom: 'To storeroom', chooseRoom: 'Choose the storeroom', reference: 'Reference', note: 'Note',
    linesTitle: 'Transfer lines', line: 'Line {n}', part: 'Part', fromBin: 'From bin', toBin: 'To bin', chooseBin: 'Choose the bin', quantity: 'Quantity',
    addLine: 'Add line', removeLine: 'Remove line', removeLineName: 'Remove line {n}', noLines: 'Add at least one line.',
    save: 'Save draft', ship: 'Ship transfer', receive: 'Receive at destination', cancel: 'Cancel transfer', back: 'Back to transfers',
    receiveWhy: 'Needs transfer permission at the destination site', editWhy: 'Changing a transfer needs the permission inventory.transfer at the source site.',
    roomRequired: 'Choose the storeroom.', partRequired: 'Choose the part.', binRequired: 'Choose the bin.', quantityBad: 'Enter a quantity greater than 0.',
    sameBin: 'The bins must differ.', caption: 'Transfer lines', shippedCol: 'Shipped', receivedCol: 'Received', shortfallCol: 'Shortfall', unit: 'Unit',
    saved: 'Transfer {number} saved.', shippedDone: 'Transfer {number} shipped. The quantity is In transit.', receivedDone: 'Transfer {number} received.',
    cancelledDone: 'Transfer {number} cancelled.', failed: 'The transfer was not saved', shipFailed: 'The transfer was not shipped',
    receiveTitle: 'Receive {number}', receiveIntro: 'Enter what arrived per line. A shortfall needs a reason.', received: 'Received quantity ({unit})',
    receivedLine: '{part}: shipped {q}', shortfallReason: 'Shortfall reason', chooseReason: 'Choose a reason', shortfallRequired: 'Choose a reason for the shortfall.',
    receivedBad: 'Enter 0 up to the shipped quantity.', receiveSave: 'Receive', receiveFailed: 'The transfer was not received',
    cancelTitle: 'Cancel {number}', cancelIntro: 'A transfer in transit is reversed at the source. Nothing is deleted.', cancelSave: 'Cancel transfer',
    cancelFailed: 'The transfer was not cancelled', inTransit: 'In transit: on hand at the source is reduced now; the destination rises when the transfer is received.',
    agedChip: 'Aged', notFound: 'Transfer not found', notFoundBody: 'It does not exist or is outside your sites.', what: 'transfer', keep: 'Keep transfer',
  },
  context: {
    tabs: { alternates: 'Alternates and suitability', attachments: 'Attachments' },
    alternates: 'Alternate parts', alternatesCaption: 'Alternate parts', alternatesIntro: 'An alternate is used only after approval.',
    part: 'Part', direction: 'Direction', approval: 'Approval', note: 'Note', actions: 'Actions',
    directions: { both: 'Either way', one_way: 'May replace this part', one_way_reverse: 'This part may replace it' } as Record<string, string>,
    approvedBy: 'Approved by {name}', approved: 'Approved', needsApproval: 'Needs approval', retired: 'Retired',
    addAlternate: 'Add alternate', approve: 'Approve', remove: 'Remove', approveName: 'Approve {part}', removeName: 'Remove {part}', noAlternates: 'No alternates yet.',
    alternateTitle: 'Add an alternate to {part}', alternatePart: 'Alternate part', directionField: 'Direction', partRequired: 'Choose the alternate part.',
    alternateDone: 'Alternate {part} added.', approvedDone: 'Alternate {part} approved.', removedDone: 'Alternate {part} removed.',
    suitability: 'Suitability per asset class', suitabilityCaption: 'Suitability per asset class', assetClass: 'Asset class', suitable: 'Suitable',
    notSuitable: 'Not suitable', setSuitability: 'Set suitability', clear: 'Clear', clearName: 'Clear {cls}', noSuitability: 'No asset class rules: the part suits every class.',
    suitabilityTitle: 'Set suitability of {part}', chooseClass: 'Choose the asset class', classRequired: 'Choose the asset class.', suitabilityDone: 'Suitability for {cls} saved.',
    clearedDone: 'Suitability for {cls} cleared.',
    attachments: 'Attachments', attachmentsCaption: 'Attachments', title: 'Title', kind: 'Kind', added: 'Added', status: 'Status',
    kinds: { photo: 'Photo', sds: 'Safety data sheet', other: 'Other' } as Record<string, string>,
    current: 'Current', superseded: 'Superseded', held: 'Waiting for the file check', open: 'Open', openName: 'Open {title}',
    upload: 'Upload attachment', uploadTitle: 'Upload an attachment to {part}', file: 'File', fileRequired: 'Choose a file.', kindField: 'Kind',
    uploadIntro: 'A new safety data sheet supersedes the current one. Photos lose their location data.', uploaded: 'Attachment uploaded.',
    removedAttachment: 'Attachment removed.', noAttachments: 'No attachments yet.', failed: 'Nothing was changed', editAllSitesWhy: 'Changing the catalogue needs the edit permission at every site.', editWhy: 'Changing the catalogue needs the permission inventory.edit.',
    untitled: 'Untitled',
  },
};
