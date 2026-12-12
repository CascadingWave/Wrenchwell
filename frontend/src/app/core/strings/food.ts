/**
 * Run 15 R5 (FDA-01 to FDA-11; spec Pack D R5 4.9): user-facing strings of the Food screens and of the R5 additions to the asset flags, the part
 * food grade and the content adopt preview. English only (P3); whole sentences with named placeholders ({name}), filled with fmt(). Imported
 * only by lazy chunks, so none of it reaches the initial bundle.
 * Wording rule (FDA-04, PD24): the product records, calculates and reminds; it never judges food, equipment or a plant. Every string here passes
 * the closed word list of tests/Wrenchwell.Tests.Structural/Food/banned-words.json (whole words, no negation exception).
 */
export const food = {
  common: {
    dash: '-', loading: 'Loading...', crumb: 'Food', site: 'Site', chooseSite: 'Choose the site', req: '(required)', opt: '(optional)',
    pickSite: 'Choose a site in the site switcher to see its Food records.', loadFailed: 'This could not be loaded. Try again.', retry: 'Try again',
  },
  nav: {
    label: 'Food screens', home: 'Food home', notice: 'Applicability notice', broken: 'Broken and missing parts', settings: 'Food settings', // Run 15 R6
  },
  home: {
    title: 'Food',
    intro: 'Food records of your sites: what was recorded and when. The lists show facts; they never say whether food, equipment or a plant is safe.',
    content: 'Food content version {version}', contentUnknown: 'The Food content version in force here is not stated by the server.',
    noticeLine: 'Notice {code}, version {version}, effective {date}.', reference: 'Source as retrieved: {citation}', counsel: 'Counsel to confirm',
    statements: 'What the notice states', notRead: 'Sections not read', noNotice: 'No Food notice is in force at this site (the pack may be off here).',
    confirmLink: 'Read and confirm the notice', lists: 'Food lists', open: 'Open',
    unclassified: 'Assets with no food-contact classification',
    unclassifiedDef: 'Live assets at a site where Food is on that carry none of the three food-contact values.',
    warnings: 'Part warnings on food-contact assets',
    warningsDef: 'Stored warnings of the Food part checks, and non-stock part lines on food-contact surface assets listed as not evaluated.',
    approvals: 'Part substitutions on food assets',
    approvalsDef: 'Alternate parts substituted under the override on orders of food assets, with who approved the substitution and the reason.',
    broken: 'Broken and missing parts', brokenDef: 'Parts recorded as broken or missing on food-contact or food-area assets.',
    suitability: 'The approved-for list of a part is your part suitability by asset class; a class mismatch stays refused.',
    // Run 15 R6 (FDA-14, FDA-21, FDA-24): the three R6 lists, run through the existing report screen
    releaseSkips: 'Skipped release steps',
    releaseSkipsDef: 'Required clean-and-release steps recorded as skipped, with the reason, who skipped them, when, and whether the notice was sent.',
    facilityRepairs: 'Facility repairs tagged for food safety',
    facilityRepairsDef: 'Work orders carrying the food-safety relevance tag, with the area from the location and the status.',
    instrumentsNoSchedule: 'Instruments with no calibration schedule',
    instrumentsNoScheduleDef: 'Measuring instruments with no PM that completes from a calibration record and no approved record; "next due differs" marks two due dates that disagree.',
    release: 'The clean-and-release checklist is attached when a work order is created on a food-contact surface asset. A required step may be skipped with a reason; the skip is recorded and the food safety role is told.',
    attach: 'The lubricant and removed-parts checklist is attached when a work order is created on a flagged asset; an asset flagged later gets it on its next order.',
  },
  notice: {
    title: 'Food applicability notice',
    intro: 'The notice of the Food pack in force at the chosen site. Wrenchwell records information and reminds; it does not decide applicability.',
  },
  broken: {
    listTitle: 'Broken and missing parts', listIntro: 'Parts found broken or missing on food assets, newest first.', caption: 'Broken and missing part records',
    add: 'Record a broken or missing part', empty: 'No broken or missing part is recorded at this site.',
    found: 'Found', asset: 'Asset', part: 'Part', kind: 'Broken or missing', status: 'Status', record: 'Record',
    kinds: { broken: 'Broken', missing: 'Missing' } as Record<string, string>,
    statuses: { open: 'Open', closed: 'Closed' } as Record<string, string>,
    newTitle: 'Record a broken or missing part',
    newIntro: 'Record a part found broken or missing on a food-contact or food-area asset. The food safety role is told when it is saved.',
    site: 'Site', assetLabel: 'Asset (it must carry a food-contact or food-area flag)', partLabel: 'Part (3 to 200 characters)',
    kindLabel: 'What was found', workOrder: 'Work order it was found on (its id)', note: 'Note (up to 500 characters)',
    occurredAt: 'When it was found (site time, {zone})', occurredHint: 'Leave blank for now.', save: 'Save the record', saving: 'Saving...',
    siteRequired: 'Choose the site.', assetRequired: 'Choose the asset.', partRequired: 'Name the part in 3 to 200 characters.',
    kindRequired: 'Choose broken or missing.', noteLong: 'Keep the note to 500 characters.',
    saved: 'The record was saved.', replayed: 'This record was already saved; it is shown again.', failed: 'The record was not saved.',
    notSaved: 'Not saved: no answer from the server. Your entries are kept; try again.',
    offers: 'Next steps offered', draft: 'Draft a corrective action',
    draftNotAvailable: 'Drafting a corrective action is not available yet; it comes with a later release. Nothing was created.',
    draftAvailable: 'A corrective action draft can be made from this record after you confirm it. Nothing is created until you do.',
    offerOther: 'Offer {kind} (needs your confirmation).',
    workOrderShort: 'Work order', noteShort: 'Note',
    detailTitle: 'Broken or missing part', sourceRef: 'Record key', createdAt: 'Recorded at', notFound: 'This record is not available to you.',
    back: 'Back to the list', viewRecord: 'Open the record',
  },
  flags: {
    reasonRequired: 'This flag needs a reason: write 3 to 500 characters in the note.',
    familyConflict: 'This asset already carries another value of the same flag group. Clear that value first, with its own reason, then set this one.',
    noteHint: 'Some flags need a reason of 3 to 500 characters.', noteShort: 'Write at least 3 characters, or leave the note blank.',
    clearTitle: 'Clear {flag} on {asset}', clearIntro: 'The flag is cleared now and the change is recorded with your note.', clearConfirm: 'Clear the flag',
    note: 'Note', shown: 'Flags', shownLabel: 'Flags on this asset',
  },
  foodGrade: {
    action: 'Change food grade', title: 'Change food grade of {part}',
    intro: 'Food grade is changed here only, by a person, with a reason. The change and the reason are recorded.',
    current: 'Food grade now: {value}', value: 'Food grade', notRecorded: 'Not recorded', yes: 'Yes', no: 'No',
    reason: 'Reason (3 to 500 characters)', reasonRequired: 'Give the reason in 3 to 500 characters.', save: 'Save the food grade', saving: 'Saving...',
    saved: 'Food grade was changed.', failed: 'Food grade was not changed.', conflict: 'Someone else changed this part. Reload it and try again.',
    protectedText: 'Food grade is not changed by the part edit. Use "Change food grade" with a reason.',
    editHint: 'Food grade is changed with "Change food grade" below the form (a reason is recorded).',
  },
  // Run 15 R6 (FDA-15, FDA-26; spec 4.2, 4.3, 4.8): the protected Food settings (another administrator approves a draft)
  settings: {
    title: 'Food settings', what: 'Food settings',
    intro: 'The protected Food settings in force at the chosen site. A change is drafted with a reason and takes effect when a different administrator approves it.',
    site: 'Site', organization: 'Organization (all sites)', value: 'Value in force', source: 'From', drafts: 'Drafts',
    sources: { site: 'Site setting', organization: 'Organization setting', pack_default: 'Pack default' } as Record<string, string>,
    noDrafts: 'No draft.', draftLine: '{value} from {from}, drafted by {who}: {reason}', draft: 'Draft a change', newValue: 'New value', reason: 'Reason',
    reasonHint: '3 to 500 characters.', reasonRequired: 'Give a reason of 3 to 500 characters.', effectiveFrom: 'Effective from', effectiveHint: 'Site date; not in the past.',
    effectiveRequired: 'Enter the date the change takes effect.', valueRequired: 'Choose on or off.', saveDraft: 'Save draft', approve: 'Approve', withdraw: 'Withdraw',
    withdrawReason: 'Reason for withdrawing', drafted: 'Draft saved. Another administrator approves it.', approved: 'Setting approved.', withdrawn: 'Draft withdrawn.',
    approverMustDiffer: 'A different administrator must approve this draft.', notDraft: 'This draft was already approved or withdrawn. The list is read again.',
    locked: 'This setting cannot be changed here now.', failed: 'The setting was not changed.', notSaved: 'Not saved: no answer from the server. Try again.',
    readOnly: 'Changing a Food setting needs configuration.edit at the site.', on: 'On', off: 'Off', cancel: 'Cancel',
    labels: {
      'food.release_verification_required': 'A second person verifies the release of food-contact work',
      'food.calibration_environment_required': 'The calibration record states the environment',
    } as Record<string, string>,
    help: {
      'food.release_verification_required': 'On: a work order on a food-contact surface asset needs a different person to verify it before it closes. The person who did the work never verifies it.',
      'food.calibration_environment_required': 'On: a calibration record at this site needs the environment (for example temperature and humidity) before it can be approved.',
    } as Record<string, string>,
    holdHelp: 'A person decides on a hold for release: record downtime with your own out-of-service reason, for example "Awaiting clean-and-release". Attachment happens when a work order is created; a flag set later attaches to the next order.',
  },
  // Run 15 R7 (FDA-31, FDA-36, FDA-40, FDA-41, FDA-42; spec Pack D R7 4.1, 4.6 to 4.9): scan chips, offers, reclassify, review tasks
  r7: {
    chips: {
      current: 'Calibration in date', due_soon: 'Calibration due soon', overdue: 'Calibration overdue', never: 'Not calibrated yet',
      release: 'Clean-and-release pending', label: 'Status of this asset',
    } as Record<string, string>,
    types: { fda_corrective_action: 'Corrective action', fda_correction: 'Correction', fda_record_review: 'Records review' } as Record<string, string>,
    offers: {
      title: 'Record what happened next', startAction: 'Start a corrective action', startCorrection: 'Start a correction', startOther: 'Start a {type} record',
      confirmTitle: 'Start a {type} record?',
      confirmIntro: 'A draft {type} record is created from this source and opened for you. Nothing is created until you press Create the draft. A person decides what it records.',
      confirm: 'Create the draft', creating: 'Creating...', cancel: 'Cancel', failed: 'The draft was not created.',
      notSaved: 'Not created: no answer from the server. Try again.', opened: 'Records opened from this', none: 'No record was opened from this yet.',
      line: '{title} ({type}, {status})',
    },
    reclassify: {
      action: 'Reclassify', title: 'Reclassify {from} as {to}',
      intro: 'A new {to} draft is made from this record and both stay in the history. An open record moves to Reclassified; a closed record gets a dated addendum and is never reopened.',
      reason: 'Reason (10 to 1000 characters)', reasonHint: 'Say why a person classed it the other way.', reasonRequired: 'Give the reason in 10 to 1000 characters.',
      save: 'Reclassify', saving: 'Reclassifying...', cancel: 'Cancel', failed: 'The record was not reclassified.', notSaved: 'Not saved: no answer from the server. Try again.',
    },
    sealed: {
      title: 'This record takes dated addenda only', addendum: 'Add a dated addendum',
      body: 'A closed or reclassified record is not changed in place. Record the change as a dated addendum with a reason.',
    },
    warnings: 'The signature was recorded. Read the following:',
    reviews: {
      title: 'Food review tasks', crumb: 'Review tasks', what: 'Food review tasks',
      intro: 'Records review tasks of the Food pack. A task is completed by a signed review record: record the review, then sign it in slot 1.',
      caption: 'Open Food review tasks', record: 'Record', review: 'Review', due: 'Due', state: 'State', actions: 'Actions', outcome: 'Outcome',
      empty: 'No open Food review task at your sites.', recordReview: 'Record the review', recording: 'Opening...', open: 'Open the task',
      failed: 'The review record was not opened.', notSaved: 'Not opened: no answer from the server. Try again.', needCreate: 'Recording a review needs pack_records.create at the site.',
      late: 'Late', openState: 'Open', doneState: 'Done', link: 'Food review tasks', linkDef: 'Records reviews of corrections, corrective actions and approved calibration records.',
    },
    outcomes: { reviewed: 'Reviewed', finding: 'Finding recorded' } as Record<string, string>,
    codes: {
      draft_not_offered: 'This source does not offer that record type now (for example the step is no longer failed). Nothing was created.',
      reclassify_not_allowed: 'Only a correction can be reclassified as a corrective action, and the other way round.',
      record_sealed_regulated: 'This record is closed or reclassified and takes dated addenda only.',
      pack_not_active: 'The Food pack is not on at this site, so this record cannot be created here.',
      review_completed_by_record: 'This review task is completed by its signed review record, not by Complete. Use Record the review.',
      finding_text_required: 'A review with a finding needs the finding in words.',
    } as Record<string, string>,
  },
  // Run 15 R8 (FDA-47 to FDA-49, FDA-52, FDA-54, FDA-55, FDA-57; spec Pack D R8 4.1 to 4.9): floor list, record identity, occurrence texts,
  // retention source, instrument file, report version, switch-off blockers
  r8: {
    floor: {
      title: 'Food floor list', crumb: 'Floor list', what: 'Food floor list',
      intro: 'Your Food work at one site: work orders, review tasks and calibration drafts. Tap an item to open it; the work is done on its own screen.',
      site: 'Site', refresh: 'Refresh', refreshing: 'Reading...', scan: 'Scan a label', caption: 'Food items assigned to you, overdue first',
      asOf: 'As of {when}', due: 'Due {when}', noDue: 'No due time', overdue: 'Overdue', asset: 'Asset {tag}',
      empty: 'Nothing is assigned to you at this site.', emptyBody: 'Items appear here when a Food work order, review task or calibration draft is yours.',
      notOn: 'Food records are not on at this site, or the site is not one of yours. Choose another site.', noSites: 'You have no site to show.',
      kinds: { work_order: 'Work order', review_task: 'Review task', calibration_draft: 'Calibration draft' } as Record<string, string>,
    },
    occurrence: {
      late: 'This record is entered more than {minutes} minutes after the time of the work. Say why it is entered late in the reason field.',
      future: 'The time of the work is later than now. Give the time the work was done.',
    },
    identity: {
      title: 'Facility and performer', facility: 'Facility', address: 'Address', occurred: 'Time of the work (site time)', recorded: 'Recorded at (site time)',
      performer: 'Performed by', initials: 'Initials',
    },
    retention: { citation: 'Retention source' },
    packet: {
      request: 'Request the instrument file', requesting: 'Requesting...', kind: 'Instrument',
      intro: 'One packet of this instrument: its calibrations, certificates, readings, retention and audit trail. A person hands it over.',
      queued: 'The instrument file is being prepared. Find it under Audit packets.', open: 'Audit packets',
      notOffered: 'An instrument file is not available for this asset (Food is off at its site, or the asset is not a measuring instrument).',
      denied: 'An instrument file needs records.export at the instrument site and reports.export.', failed: 'The instrument file was not requested.',
      notSaved: 'Not requested: no answer from the server. Try again.',
    },
    reports: { version: 'Definition version {version}' },
    results: { pass: 'Pass', fail: 'Fail', adjusted: 'Adjusted' } as Record<string, string>,
    blockers: { open_review_task: 'Open review task', open_regulated_record: 'Open regulated record' } as Record<string, string>,
  },
  adopt: {
    changedCaption: 'Changed items, old and new', key: 'Key', code: 'Item', oldValue: 'Old value', newValue: 'New value', oldCitation: 'Old source',
    newCitation: 'New source', oldEffective: 'Old effective from', newEffective: 'New effective from',
    kept: 'Kept as they are (changes not applied over your own items)', keptHint: 'New items of these keys are added; changed items you may already use stay as they are.',
  },
} as const;
