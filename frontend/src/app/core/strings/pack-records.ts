/**
 * User-facing strings of the Run 9 R2 screens (Functional Spec Pack enablement R2 section 6): pack records (list, new, detail), the
 * retention floor acknowledgment and anchors, the signature level panel, the acknowledgments report, the pending anchors tab, the asset
 * Attributes tab and the pack transaction dialog. English only by decision P3; whole sentences with named placeholders ({name}), filled
 * with fmt(). Imported only by lazy chunks (pack records, records, assets, parts), so none of it reaches the initial bundle.
 */
export const pk = {
  common: {
    req: '(required)', opt: '(optional)', cancel: 'Cancel', dash: '—', loading: 'Loading...', saving: 'Saving...', yes: 'Yes', no: 'No',
    decimalPlaces: '{label} allows {scale} decimal places.', decimalInvalid: '{label} must be a number, for example 12.50.', required: 'Enter {label}.',
    tooLong: 'Keep {label} to {max} characters.', notFound: 'Not found', notFoundBody: 'This record cannot be found. It may not exist, or it is outside your sites.',
  },
  types: {
    title: 'Pack records', intro: 'Records of the packs switched on for your organization. Choose a record type to see its records.', name: 'Record type',
    pack: 'Pack', regulated: 'Regulated', caption: 'Pack record types', none: 'No pack record types', noneBody: 'No pack with record types is switched on for your organization.',
    what: 'pack record types',
  },
  list: {
    crumb: 'Pack records', intro: 'Records of this type. A closed record takes dated addenda with a reason; it is never edited.', newRecord: 'New record',
    newWhy: 'Creating a record needs pack_records.create.', title: 'Title', status: 'Status', site: 'Site', asset: 'Asset', updated: 'Updated',
    caption: 'Records of this type', empty: 'No records of this type yet', emptyBody: 'Records appear here once they are created.', what: 'pack records',
    typeNotFound: 'This record type is not found', typeNotFoundBody: 'The record type cannot be found, or its pack is not switched on for your organization.',
    noun: 'records',
  },
  form: {
    newTitle: 'New record: {type}', titleField: 'Title', site: 'Site', chooseSite: 'Choose a site', create: 'Create', fields: 'Fields', created: 'Record {title} created.',
    titleRequired: 'Enter a title.', siteRequired: 'Choose a site.', save: 'Save', saved: 'Record saved.', choose: 'Choose', yes: 'Yes', no: 'No',
    fixBelow: 'Fix the fields marked below.', createFailed: 'The record was not created', saveFailed: 'The record was not saved',
  },
  detail: {
    status: 'Status', site: 'Site', type: 'Record type', version: 'Record version', closedAt: 'Closed', updated: 'Updated', closedBanner: 'Closed',
    closedBody: 'This record is closed. Add an addendum with a reason instead of editing it.', sealedBody: 'This record is regulated and closed: it cannot be reopened.',
    fieldsTitle: 'Fields', changeStatus: 'Change status', newStatus: 'New status', chooseStatus: 'Choose a status', statusChanged: 'Status changed to {status}.',
    statusRequired: 'Choose the new status.', sign: 'Sign', signTitle: 'Sign this record', signIntro: 'Your signature is recorded with its meaning, the record version and the time.',
    meaning: 'Meaning', meaningHint: 'What the signature means, for example approved or reviewed.', password: 'Password', code: 'Authenticator code',
    part11Hint: 'This record type needs a Part 11 style signature: your password and an authenticator code.', signed: 'Record signed.',
    meaningRequired: 'Say what the signature means.', passwordRequired: 'Enter your password.', codeRequired: 'Enter the 6-digit authenticator code.',
    addAddendum: 'Add addendum', addendumTitle: 'Add an addendum', addendumIntro: 'The stored field keeps its value; the addendum records the new value with a reason.',
    field: 'Field', chooseField: 'Choose a field', newValue: 'New value', reason: 'Reason', added: 'Addendum added.', fieldRequired: 'Choose the field.',
    valueRequired: 'Enter the new value.', reasonRequired: 'Give a reason (3 to 1000 characters).', reopen: 'Reopen', reopenTitle: 'Reopen this record',
    reopenIntro: 'Reopening returns the record to its first status. The reason is kept in the audit trail.', reopened: 'Record reopened.',
    reopenReasonRequired: 'Give a reason for reopening.', export: 'Export', exported: 'Export {ref} requested.', openExports: 'Open exports',
    placeHold: 'Place legal hold', addenda: 'Addenda', addendaNone: 'No addenda.', seq: 'No.', kind: 'Kind', oldValue: 'Old value', by: 'By', at: 'When',
    signatures: 'Signatures', signaturesNone: 'No signatures yet.', signer: 'Signer', level: 'Level', method: 'Method', hash: 'Hash', signedAt: 'Signed at',
    actions: 'Actions', viewOnly: 'Read only', failed: 'The change was not saved', what: 'pack record', conflict: 'Someone else saved this record. Reload to see their changes.',
    reload: 'Reload',
    // Run 12 R6b (F1016): the owner view of a record the reader reported (read-only on its own fields)
    ownerView: 'You reported this record. What was recorded is shown here; its signatures, entries and links are with the people who handle it.',
    personRecorded: 'Recorded',
  },
  levels: {
    title: 'Signature level', intro: 'The signature level a record of this type needs on a date. A stricter level applies from its date; a lower level needs another administrator to approve it.',
    caption: 'Signature levels', level: 'Level', effectiveFrom: 'Effective from', reason: 'Reason', proposedBy: 'Proposed by', approvedBy: 'Approved by',
    waiting: 'Waiting for approval', approve: 'Approve', approveWhy: 'You proposed this change; another administrator must approve it.', approved: 'Signature level approved.',
    formTitle: 'Change the signature level', save: 'Save level', propose: 'Propose lowering', lowerNote: 'This lowers the level: another administrator must approve it before it applies.',
    saved: 'Signature level saved.', proposed: 'Lower signature level proposed. Another administrator must approve it.', levelRequired: 'Choose a level.',
    dateRequired: 'Give the date the level applies from.', none: 'No signature level rows.', now: 'Level now: {level}', what: 'signature levels',
    simple: 'Simple', part11: 'Part 11 style',
  },
  floor: {
    floor: 'Source floor', floorValue: '{period} ({citation})', banner: 'Shorter than the source floor, acknowledged by {name} on {date}', ackTitle: 'Acknowledge a shorter period',
    ackIntro: 'Say why this organization keeps these records for less than the source requires. The acknowledgment is stored and listed on the acknowledgments report.',
    reason: 'Reason', save: 'Save with acknowledgment', reasonShort: 'Give a reason of at least 10 characters.', reasonLong: 'Keep the reason to 1000 characters.',
    anchor: 'Anchor', anchorOwn: "The record's own event", anchorLaterOf: 'Later of two events', anchorLinked: 'Linked record event', anchorEvent: 'Anchor event',
    secondEvent: 'Second event', linkRelation: 'Link relation', choose: 'Choose', anchorEventRequired: 'Choose the anchor event.', secondEventRequired: 'Choose the second event.',
    relationRequired: 'Choose the link relation.', pack: 'Pack', regulated: 'Regulated', levelNow: 'Level now', floorCol: 'Source floor',
  },
  acks: {
    title: 'Retention acknowledgments', crumb: 'Records', intro: 'Every retention period set shorter than its source floor, with who acknowledged it, why and when.',
    type: 'Record type', floor: 'Source floor', set: 'Set period', who: 'Acknowledged by', why: 'Reason', when: 'Acknowledged on', effective: 'Effective from',
    status: 'Status', from: 'From', to: 'To', recordType: 'Record type', any: 'Any', apply: 'Apply', filterLabel: 'Filter acknowledgments', exportList: 'Export list',
    exportWhy: 'Exporting needs records.export.', caption: 'Retention acknowledgments', empty: 'No acknowledgments', emptyBody: 'No retention period has been set shorter than its source floor.',
    what: 'acknowledgments', noun: 'acknowledgments', fileName: 'retention-acknowledgments.csv',
  },
  pending: {
    tabStamps: 'Retention status', tab: 'Pending anchors', intro: 'Records whose retention anchor has not happened yet: they have no retain-until date and are kept.',
    record: 'Record', type: 'Record type', missing: 'Missing anchor', caption: 'Records waiting for their retention anchor', empty: 'No records are waiting for an anchor',
    what: 'pending anchors',
  },
  attrs: {
    title: 'Attributes', intro: 'Values with the date they apply from. A change starts on a date; a correction replaces a value that was wrong from the start.',
    attribute: 'Attribute', value: 'Value in force', effectiveFrom: 'Effective from', kind: 'Kind', reason: 'Reason', actions: 'Actions', changed: 'Changed',
    correction: 'Corrected', protectedNote: 'Set by a person only', changedOn: 'Changed on', changedOnFor: 'Changed on: {label}', correct: 'Correct (was wrong from the start)',
    correctFor: 'Correct (was wrong from the start): {label}', history: 'History', historyFor: 'History: {label}', hideHistory: 'Hide history', none: 'No attribute values recorded.',
    noValue: 'No value', caption: 'Attribute values in force', historyCaption: 'History of {label}', recordedBy: 'Recorded by', recordedAt: 'Recorded at',
    changedTitle: 'New value of {label} from a date', correctTitle: 'Correct {label}', correctIntro: 'The corrected value replaces the old one from its own date ({date}). The old row stays in the history.',
    valueField: 'Value', save: 'Save', saveCorrection: 'Save correction', saved: 'Value saved.', corrected: 'Correction saved.', valueRequired: 'Enter the value.',
    dateRequired: 'Give the date the value applies from.', reasonRequired: 'Say why the old value was wrong.', reasonShort: 'Say why the old value was wrong (at least 10 characters).',
    correctedDate: 'Effective from (the corrected value)', viewOnly: 'Changing attributes needs assets.edit.', what: 'attributes', failed: 'The value was not saved',
  },
  stk: {
    action: 'Pack transaction', title: 'Pack transaction', intro: 'A stock movement of a type your pack defines. It is posted to the ledger with its type and can be reversed when the type allows it.',
    type: 'Transaction type', chooseType: 'Choose a type', bin: 'Bin', chooseBin: 'Choose a bin', quantity: 'Quantity', quantityHint: 'Signed as stored: a negative quantity takes stock out.',
    appliance: 'Appliance', applianceHint: 'The tag or short code of the asset.', reason: 'Reason', post: 'Post', posted: '{type} posted.', typeRequired: 'Choose the transaction type.',
    binRequired: 'Choose the bin.', quantityRequired: 'Enter a quantity other than zero.', quantityInvalid: 'Enter a number, for example -4.25.', assetRequired: 'Enter the tag of the asset.',
    assetNotFound: 'No asset matches {tag}.', reasonRequired: 'Give a reason.', noTypes: 'No pack transaction types are switched on for your organization.', failed: 'The movement was not posted',
    reverse: 'Reverse transaction', reversal: 'Reversal', reversed: 'Reversed',
  },
} as const;
