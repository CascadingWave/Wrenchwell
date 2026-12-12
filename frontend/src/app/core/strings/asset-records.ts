/**
 * User-facing strings for round R5c: the asset record's Documents, Warranties, Parts list and Cost sections and the
 * class fields on Add asset and asset detail (Standards Guide C4). English only by decision P3; whole sentences with
 * named placeholders ({name}), filled with fmt() from core/i18n.
 */
export const rec = {
  common: {
    req: '(required)', opt: '(optional)', dash: '-', cancel: 'Cancel', save: 'Save', saving: 'Saving...', loading: 'Loading...', yes: 'Yes', no: 'No',
    fixBelow: 'Fix the fields marked below.', current: 'Current',
  },
  docs: {
    title: 'Documents', caption: 'Documents', colTitle: 'Title', colType: 'Type', colCategory: 'Category', colRevision: 'Revision', colHash: 'File hash',
    colOffline: 'Offline wanted', colStatus: 'Status', revisionValue: 'Rev {current}', revisionOlder: 'Rev {current} (Rev {older} readable)',
    revisionOlderMany: 'Rev {current} (Revs {older} readable)', rules: 'Allowed file types: {types}. Size limit: {size} (rule data: {citation}). A correction is a new revision.',
    add: 'Add document', addRevision: 'Add revision', archive: 'Archive', archived: 'Archived', currentState: 'Current', empty: 'No documents yet',
    emptyBody: 'Add a manual, drawing, photo or procedure. Every revision stays readable.', loading: 'Loading documents...',
    what: 'documents', whatData: 'Documents', unavailableTitle: 'Documents are unavailable', unavailableBody: 'The service did not respond. Documents are not shown because they cannot be confirmed. Try again shortly.',
    formTitle: 'Add document', docTitle: 'Title', category: 'Category', chooseCategory: 'Choose a category', description: 'Description', file: 'File',
    fileHint: 'Allowed: {types}; up to {size}. The file is stored with its SHA-256 hash.', revisionNote: 'Revision note', effectiveDate: 'Effective date',
    titleRequired: 'Title is required.', categoryRequired: 'Choose a category.', fileRequired: 'Choose a file to upload.', fileTooLarge: 'The file is too large. The limit is {size}.',
    fileType: 'This file type is not accepted. Allowed: {types}.', tooLong: 'Keep this to {max} characters.',
    added: 'Document added.', revised: 'Revision {n} added; earlier revisions stay readable.', archivedDone: 'Document archived. It stays readable.',
    noun: 'documents', savedToast: 'Document {title} saved.', revisionToast: 'Revision {n} of {title} saved.',
    reviseTitle: 'Add revision to {title}', reviseIntro: 'The new file becomes the current revision. Revision {current} and earlier stay readable; nothing is overwritten.',
    history: 'Revision history of {title}', historyCaption: 'Revisions of {title}', colRevNo: 'Revision', colFile: 'File', colSize: 'Size', colNote: 'Note',
    colEffective: 'Effective', colUploaded: 'Uploaded', colBy: 'By', download: 'Download', downloadNamed: 'Download revision {n} of {title}', superseded: 'Superseded {when}',
    archiveTitle: 'Archive {title}?', archiveBody: 'An archived document stays listed, readable and downloadable. It is never deleted. Give the reason.',
    archiveReason: 'Reason for archiving', archiveRequired: 'Give a reason for archiving.', offline: 'You are offline. Documents open only with a connection; offline viewing arrives with the mobile app in a later release.',
    noDelete: 'Documents are archived, never deleted.', showHistory: 'Show revisions of {title}', hideHistory: 'Hide revisions of {title}',
  },
  warranties: {
    title: 'Warranties', caption: 'Warranties', colProvider: 'Provider', colStart: 'Start', colEnd: 'End', colLead: 'Lead time (days)', colStatus: 'Status',
    colTerms: 'Terms', colDocs: 'Documents', empty: 'No warranties yet', emptyBody: 'Add a warranty to be alerted before it expires.', loading: 'Loading warranties...',
    add: 'Add warranty', formTitle: 'Add warranty', provider: 'Provider', start: 'Start date', end: 'End date', terms: 'Terms', lead: 'Alert lead time (days)',
    leadHint: 'Default {days} days from rule data ({citation}). An alert is sent once when the lead time is reached.', documents: 'Linked documents',
    documentsHint: 'Choose documents of this asset (add them under Documents first).', noDocuments: 'This asset has no documents to link yet.',
    providerRequired: 'Provider is required.', startRequired: 'Start date is required.', endRequired: 'End date is required.',
    endBeforeStart: 'The end date cannot be before the start date.', leadRequired: 'Enter the alert lead time in days.', leadWhole: 'Enter a whole number of days, 0 or more.',
    added: 'Warranty added.', noun: 'warranties', savedToast: 'Warranty from {provider} saved.', states: { not_started: 'Not started', active: 'Active', expiring: 'Expiring', expired: 'Expired' } as Record<string, string>,
    alertFrom: 'Alert from {date}', expiredNote: 'Expired warranties stay on record; they are never deleted.',
    what: 'warranties', whatData: 'Warranties', unavailableTitle: 'Warranties are unavailable', unavailableBody: 'The service did not respond. Warranties are not shown because they cannot be confirmed. Try again shortly.',
  },
  parts: {
    title: 'Parts list', caption: 'Parts list', colDescription: 'Part description', colQuantity: 'Quantity', colLink: 'Part link', colNote: 'Note', noneYet: 'none yet',
    placeholder: 'Each line names a part by description; Link to part ties it to a catalogue part, so its criticality and the work order parts suggestions follow the asset.',
    empty: 'No parts list lines yet', emptyBody: 'Add the spare parts this asset needs.', loading: 'Loading the parts list...', add: 'Add part line', formTitle: 'Add part line',
    description: 'Part description', quantity: 'Quantity', note: 'Note', descriptionRequired: 'Part description is required.', quantityRequired: 'Quantity is required.',
    quantityPositive: 'Quantity must be greater than 0.', quantityDecimals: 'Use at most three decimal places.', added: 'Part line added.',
    noun: 'part lines', savedToast: 'Part line {description} saved.',
    // Run 5 R2b (AST-20, INV-06): link a line to a catalogue part (POST /assets/{id}/bom/{lineId}/link)
    link: 'Link to part', linkName: 'Link to part: {description}', linked: 'Linked part', linkedName: 'Open the linked part of {description}', linkTitle: 'Link {description} to a part',
    linkSave: 'Link', linkDone: 'Line {description} linked to {part}.', linkRequired: 'Choose the part.', linkFailed: 'The line was not linked', unlink: 'Remove link',
    what: 'parts list', whatData: 'Parts list', unavailableTitle: 'The parts list is unavailable', unavailableBody: 'The service did not respond. Lines are not shown because they cannot be confirmed. Try again shortly.',
  },
  cost: {
    downtimeNoun: 'downtime periods',
    title: 'Cost of ownership', caption: 'Cost of ownership lines', colLine: 'Line', colAmount: 'Amount (USD)', colIncluded: 'In total', colDefinition: 'How it is computed',
    notRecorded: 'Not recorded', providedWithWorkOrders: 'Provided with work orders', reference: 'Reference only', total: 'Cost of ownership so far',
    rate: 'Downtime cost rate per hour', downtimeCaption: 'Downtime intervals priced', colStart: 'Start', colEnd: 'End', colHours: 'Hours', colRate: 'Rate per hour',
    colCost: 'Cost', colNotCounted: 'Not counted because', stillOut: 'Still out of service', noDowntime: 'No out-of-service intervals in the status history.',
    computedAt: 'Computed {when}; never stored.', loading: 'Computing cost of ownership...', rateSource: { asset: 'asset rate', class: 'class rate' } as Record<string, string>,
    what: 'cost of ownership', whatData: 'Cost of ownership', unavailableTitle: 'Cost of ownership is unavailable',
    unavailableBody: 'The service did not respond. Figures are not shown because they cannot be confirmed. Try again shortly.',
  },
  fields: {
    title: 'Class fields', caption: 'Class fields', fromClass: 'Default fields of the class {cls}. Values can be edited.', notFromClass: 'kept from an earlier class',
    empty: 'This class has no default fields.', save: 'Save class fields', saved: 'Class fields saved.', loading: 'Loading class fields...', yes: 'Yes', no: 'No',
    choose: 'Choose a value', required: '{label} is required.', number: '{label}: enter a number, for example 12.5.', date: '{label}: enter a date as YYYY-MM-DD.',
    addTitle: 'Class fields', addHint: 'Pre-filled from the class defaults; change any value before saving.', addLoading: 'Loading the class fields...',
    noClear: 'A saved value can be changed but not cleared.',
    what: 'class fields', whatData: 'Class fields', unavailableTitle: 'Class fields are unavailable', unavailableBody: 'The service did not respond. Values are not shown because they cannot be confirmed. Try again shortly.',
  },
};
