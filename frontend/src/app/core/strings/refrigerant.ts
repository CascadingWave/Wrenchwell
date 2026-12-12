/**
 * Run 14 R1 (REF-01 to REF-10; spec R1 section 6): user-facing strings of the Refrigerant screens (notice, appliances, appliance, post a
 * transaction, provisional clocks) and of the Packs-screen "Adopt newer content" action. English only by decision P3; quantities in pounds
 * and ounces, money in USD; whole sentences with named placeholders ({name}), filled with fmt(). Imported only by lazy chunks.
 * Wording rule: the product records, calculates and reminds. It says "likely", never that a rule applies; it never says that a program or an
 * appliance meets a rule, and it never files anything with EPA. No paragraph numbers of the source.
 */
export const ref = {
  common: {
    dash: '-', loading: 'Loading...', req: '(required)', opt: '(optional)', cancel: 'Cancel', crumb: 'Refrigerant', site: 'Site', allSites: 'All my sites',
    unknown: 'unknown', unverified: 'Unverified', saving: 'Saving...', any: 'Any', yes: 'Yes', no: 'No',
    notSaved: 'Not saved: no answer from the server. Your entries are kept; try again.',
    reasonLength: 'Give a reason of 10 to 500 characters.',
  },
  nav: { label: 'Refrigerant screens', appliances: 'Appliances', post: 'Post a transaction', provisional: 'Provisional clocks', notice: 'Applicability notice',
    cylinders: 'Cylinders', settings: 'Settings' },
  notice: {
    title: 'Refrigerant applicability notice',
    intro: 'The notice of the HVAC and refrigerant pack in force at the chosen site, and the content versions in force. Wrenchwell records, calculates and reminds; it does not decide applicability.',
    versions: 'Content versions', version: 'Version', effective: 'Effective from', status: 'Status', reason: 'Why unverified',
    ruleSets: 'Rule-set content', ruleSet: 'Rule set', citation: 'Reference', effectiveTo: 'Effective to', open: 'open',
    unverifiedLine: 'The refrigerant pack content in force is unverified: {reason}',
    unverifiedPlain: 'The refrigerant pack content in force is unverified.',
    versionsCaption: 'Content versions of the refrigerant pack', ruleSetsCaption: 'Rule-set content of the refrigerant pack',
    summaryFailed: 'The content versions could not be read here.',
  },
  appliances: {
    title: 'Refrigerant appliances',
    intro: 'The appliances of the refrigerant class at your sites: rule set, category, full charge and what is still missing.',
    caption: 'Refrigerant appliances', what: 'appliances', tag: 'Tag', name: 'Name', equipment: 'Equipment', ruleSet: 'Rule set', category: 'Category',
    fullCharge: 'Full charge', state: 'Set up', incomplete: 'Incomplete', late: 'Late', noDate: 'no content date', complete: 'Complete',
    filterRuleSet: 'Rule set', filterIncomplete: 'Incomplete only', filterLate: 'Late only', filters: 'Filter appliances',
    empty: 'No appliances yet', emptyBody: 'An appliance of the refrigerant class is listed here once it is added or created while posting a transaction.',
    count: '{n} appliances', post: 'Post a transaction', missing: 'Missing: {items}', lb: '{v} lb',
  },
  ruleSets: { rule_84_106: 'Rule set 84_106', rule_82_157: 'Rule set 82_157', none: 'None', undetermined: 'Not chosen yet' } as Record<string, string>,
  missing: {
    full_charge: 'full charge', charge_method: 'charge method', category: 'category', install_date: 'install date', rule_set: 'rule set',
  } as Record<string, string>,
  appliance: {
    title: 'Appliance {tag}', what: 'appliance', on: 'Values in force on', summary: 'Values in force', attribute: 'Attribute', value: 'Value',
    from: 'Effective from', kind: 'Edit kind', history: 'History', historyLink: 'History of {label}', edit: 'Edit',
    editKinds: { changed: 'Changed', correction: 'Correction' } as Record<string, string>,
    summaryCaption: 'Values in force on {date}', completeness: 'Completeness', needs: 'Needs completion: {items}', ok: 'Nothing missing.',
    lateLine: 'Late: the full charge is not set and its content date has passed.', lateNoDate: 'No content date for this rule set.',
    advisory: 'Advisory', advisoryIntro: 'What looks likely from the values in force. It writes nothing and decides nothing; the rule set is your choice.',
    advisoryAsOf: 'As of {date}; rule set chosen: {set}', set: 'Set', verdict: 'Verdict', check: 'Check', state: 'Result', threshold: 'Compared with', source: 'Source',
    checksCaption: 'Checks of {set}', likely: 'Most likely: {set}',
    verdicts: { likely_covered: 'Likely covered', likely_not_covered: 'Likely not covered', insufficient_data: 'Not enough data' } as Record<string, string>,
    checkStates: { pass: 'Pass', fail: 'Fail', unknown: 'Unknown' } as Record<string, string>,
    transactions: 'Transactions', txCaption: 'Refrigerant transactions of this appliance', txEmpty: 'No transactions recorded on this appliance.',
    when: 'Occurred', direction: 'Direction', quantity: 'Quantity (lb)', type: 'Refrigerant', performer: 'Performed by', lateEntry: 'Late entry',
    postHere: 'Post a transaction', retrofit: 'Start a retrofit record', attributesLink: 'Open the asset record',
    dialogTitle: 'Edit {label}', dialogIntro: 'A protected value. A changed value takes effect from its date; a correction replaces a wrong value from its own date. The old row stays in the history.',
    editKind: 'Kind of edit', newValue: 'New value', chooseValue: 'Choose the value', effectiveFrom: 'Effective from', reason: 'Reason (10 to 500 characters)', save: 'Save the value',
    valueRequired: 'Enter the value.', dateRequired: 'Choose the date the value takes effect.', saved: 'The value was saved.',
    failed: 'The value was not saved.', needsAdminister: 'Editing a protected value needs refrigerant.administer.',
  },
  directions: { add: 'Add', recover: 'Recover', disposal_removal: 'Disposal removal' } as Record<string, string>,
  post: {
    title: 'Post a refrigerant transaction', what: 'transaction',
    intro: 'Record refrigerant added to, recovered from or removed for disposal from one appliance. The quantity is kept exactly as entered.',
    legend: 'Transaction', appliance: 'Appliance', chooseAppliance: 'Choose the appliance', newAppliance: 'New appliance', existing: 'Existing appliance',
    newName: 'Name of the new appliance', location: 'Location', chooseLocation: 'Choose the location', parent: 'Parent equipment', noParent: 'No parent equipment',
    newHint: 'The new appliance is created with this entry and listed as incomplete until its values are set.',
    direction: 'Direction', chooseDirection: 'Choose the direction', when: 'When', dateTime: 'Date and time', dateOnly: 'Date only',
    occurredAt: 'Date and time of the service ({zone})', occurredOn: 'Date of the service', dateOnlyHint: 'A date alone is recorded at noon site time.',
    pounds: 'Pounds', ounces: 'Ounces', quantityLegend: 'Quantity', exact: '{lb} lb {oz} oz = {total} lb', exactPounds: '{total} lb',
    notExact: 'This is {total} lb, more than four decimal places. Enter whole ounces or pounds to four places.',
    quantityInvalid: 'Give a quantity greater than zero.', ouncesRange: 'Ounces run from 0 to 15.9999; enter 16 or more as pounds.',
    numberInvalid: 'Enter a number, for example 12 or 12.5.',
    type: 'Refrigerant type', typeHint: 'As on the appliance, for example R-410A (1 to 60 characters).', typeRequired: 'Give the refrigerant type.',
    chooseType: 'Choose the refrigerant type', otherType: 'Other (type it)', typeOther: 'Refrigerant type not in the list',
    parts: 'Parts serviced and service type', part: 'Part', service: 'Service type', addPart: 'Add a part', removePart: 'Remove part {n}',
    choosePart: 'Choose the part', chooseService: 'Choose the service type', partsUnread: 'The part and service lists could not be read here; the entry can be posted without them.',
    notStated: 'not stated',
    performer: 'Performed by', me: 'Me ({name})', workOrder: 'Work order', woSearch: 'Find a work order by number or title', woFind: 'Find', noWorkOrder: 'No work order',
    woNone: 'No work order matches.',
    lateReasonRequired: 'Say why this entry is late in 3 to 500 characters.',
    lateReason: 'Why is this entry late? (3 to 500 characters)', lateHint: 'The server says this entry is late: say why.',
    acknowledge: 'I have read the warnings; post anyway', submit: 'Post the transaction', posting: 'Posting...',
    directionRequired: 'Choose the direction.', applianceRequired: 'Choose an appliance or name a new one.', nameRequired: 'Name the new appliance.',
    locationRequired: 'Choose the location of the new appliance.', dateRequired: 'Give the date of the service.',
    failed: 'The transaction was not posted. Your entries are kept.',
    duplicate: 'A similar appliance exists. Pick the existing appliance, or acknowledge and post again.',
    resultTitle: 'Transaction posted', resultBody: '{qty} lb, {direction}, on {date}.', applianceCreated: 'The new appliance was created and is listed as incomplete.',
    warnings: 'Warnings', calculation: 'Calculation', notCalculated: 'not calculated yet', openAppliance: 'Open the appliance', another: 'Post another',
  },
  provisional: {
    title: 'Provisional clocks',
    intro: 'Clocks opened where the advisory says one rule set looks likely and none is chosen yet. Each needs a decision: convert it to a regulated clock or void it.',
    caption: 'Open provisional clocks', what: 'provisional clocks', subject: 'Appliance', advisory: 'Advisory', startedOn: 'Started on', due: 'Due', status: 'Deadline', age: 'Age',
    ageDays: '{n} days', decide: 'Decide', decideFor: 'Decide clock started {date}', open: 'Open',
    empty: 'No open provisional clocks', emptyBody: 'A provisional clock appears here when one is opened at your sites.',
    dialogTitle: 'Decide the provisional clock', dialogIntro: 'Convert keeps the clock and makes it regulated; void closes it. Both are recorded with your reason.',
    decision: 'Decision', convert: 'Convert to a regulated clock', void: 'Void the clock', reason: 'Reason (10 to 500 characters)', save: 'Record the decision',
    decisionRequired: 'Choose convert or void.', saved: 'The decision was recorded.', failed: 'The decision was not recorded.',
    needsApprove: 'Deciding needs refrigerant.approve.',
  },
};

/** Run 14 R1 (REF-02; spec R1 section 6): the Packs screen's "Adopt newer content" action (its own export: the Packs chunk takes only these). */
export const packAdopt = {
  action: 'Adopt newer content', title: 'Adopt newer content of {pack}',
  intro: 'Read what changes before adopting. Nothing changes until you confirm with a reason.',
  toVersion: 'Version to adopt', chooseVersion: 'Choose the version', scope: 'Where', organization: 'The whole organization', site: 'One site', chooseSite: 'Choose the site',
  preview: 'Preview the change', previewing: 'Reading the preview...', noNewer: 'No newer content version is installed for this pack.',
  fromTo: 'From version {from} to version {to}, effective {date}.',
  itemsCaption: 'Content items by key', key: 'Key', added: 'Added', changed: 'Changed', removed: 'Removed',
  notices: 'Notices to read and confirm', noticeLine: '{code}, version {version}', confirmNotice: 'I have read notice {code} version {version}',
  notYetApplied: 'Not yet applied by this build', clocks: 'Open regulated clocks', clocksCaption: 'Open regulated clocks and their due dates',
  elsewhere: 'Open regulated clocks at sites you cannot see: {n}.', applied: 'Applied: {items}.', notApplied: 'Not yet applied by this build: {items}.',
  alreadyOn: 'This content version is already in force here.', packOff: 'The pack is not on here.', notNewer: 'This version is not newer than the content in force.',
  notEffective: 'This version is not effective yet.',
  clock: 'Clock', startedOn: 'Started on', dueNow: 'Due now', dueNew: 'Due under the new content', notKnown: 'not known', noClocks: 'No open regulated clocks.',
  reason: 'Reason (1 to 500 characters)', reasonRequired: 'Give the reason for adopting.', confirm: 'Adopt this content',
  noticesRequired: 'Confirm each notice before adopting.', adopted: 'The newer content was adopted.', failed: 'The content was not adopted.',
  stale: 'The preview is out of date; read it again before adopting.',
};

/**
 * Run 14 R2 (REF-11 to REF-21; spec R2 section 8): the strings of the reason codes, the calculation result, the transaction detail (reverse,
 * correct, contractor documentation), the cylinder register and the refrigerant settings. Same wording rule as `ref`.
 */
export const refR2 = {
  reasons: {
    leak_service: 'Leak service', new_installation: 'New installation', post_retrofit: 'After a retrofit', seasonal_variance: 'Seasonal variance', other: 'Other reason',
    seasonal_removal: 'Seasonal removal', leak_service_removal: 'Removal for a leak repair', retrofit_removal: 'Removal for a retrofit', other_removal: 'Other removal',
  } as Record<string, string>,
  post: {
    reason: 'Reason code', chooseReason: 'Choose the reason', reasonRequired: 'Choose the reason for this addition.',
    reasonText: 'Reason text (3 to 500 characters)', reasonTextRequired: 'Describe the reason in 3 to 500 characters.',
    season: 'I confirm the season changed since the earlier removal', seasonHint: 'Seasonal variance is checked against the earlier seasonal removal; if the check fails the entry is kept as leak service.',
    seasonRequired: 'Confirm the season change, or choose another reason.',
    eventRef: 'Service event reference', eventHint: 'Entries with the same reference are treated as one service event.',
    source: 'Who did the service', own: 'Our staff', contractor: 'A contractor', company: 'Contractor company', technician: 'Contractor technician name',
    companyRequired: 'Name the contractor company.', technicianRequired: 'Name the contractor technician.',
    cylinder: 'Cylinder', noCylinder: 'No cylinder', cylinderHint: 'Active cylinders at the appliance site with the same refrigerant type.',
  },
  calc: {
    title: 'Leak-rate calculation', state: 'Result', reason: 'Why', rate: 'Leak rate', ratePercent: '{rate} %', open: 'Open the calculation',
    none: 'not calculated yet', noneHint: 'No calculation ran for this entry (for example the leak-rate method is not chosen for this site, or the parameters are awaiting a second person).',
    states: { exceeds: 'Above the leak-rate limit', does_not_exceed: 'At or below the leak-rate limit', unknown: 'Unknown', needs_review: 'Needs review', not_required: 'Not required',
      recorded: 'Recorded' } as Record<string, string>,
    reasons: {
      computed: 'calculated', full_charge_missing: 'no full charge on that date', full_charge_not_positive: 'the full charge is not above zero', rule_set_missing: 'rule set not chosen',
      category_missing: 'category not set', limit_not_loaded: 'the limit is not loaded', exempt_reason: 'the reason code needs no rate', voided_by_reversal: 'reversed',
      before_effective_date: 'before the first-use date', rule_set_none: 'rule set none', method_not_chosen: 'method not chosen for this site',
      parameters_not_approved: 'parameters not approved', actor_not_permitted: 'the person may not run calculations',
    } as Record<string, string>,
    inputs: 'Inputs', results: 'Results and steps', parameterSet: 'Parameter set', parameterLine: '{code} version {version}', chain: 'Run chain',
    run: 'Run', supersededBy: 'Replaced by', actor: 'By', why: 'Why', when: 'Recorded', key: 'Name', value: 'Value', current: 'current',
    unavailable: 'No calculation is stored for this entry.',
  },
  tx: {
    title: 'Refrigerant transaction', what: 'transaction', fields: 'Entry', occurred: 'Occurred', recorded: 'Recorded', direction: 'Direction', quantity: 'Quantity',
    entered: 'Entered as {lb} lb {oz} oz', type: 'Refrigerant type', reasonCode: 'Reason code', reasonText: 'Reason text', eventRef: 'Service event', source: 'Service by',
    company: 'Contractor company', performer: 'Performed by', cylinder: 'Cylinder', fullCharge: 'Full charge used', parts: 'Parts serviced', workOrder: 'Work order',
    late: 'Late entry', lateReason: 'Late reason', appliance: 'Appliance', open: 'Open', lineage: 'Lineage', reverses: 'Reverses', corrects: 'Corrects', none: 'None',
    reversedChip: 'Reversed', reversalChip: 'Reversal', correctionChip: 'Correction', lateChip: 'Late entry', docPending: 'Contractor, documentation pending',
    docComplete: 'Contractor, documented', documentation: 'Contractor documentation', docState: 'Documentation',
    reverse: 'Reverse', correct: 'Correct', document: 'Record documentation',
    reverseTitle: 'Reverse this entry', reverseIntro: 'A reversal entry cancels this one; nothing is deleted. Its calculation is marked reversed.',
    correctTitle: 'Correct this entry', correctIntro: 'The entry is reversed and a corrected entry is posted in one step; nothing is deleted.',
    reason: 'Reason (10 to 500 characters)', save: 'Record', newDate: 'Date and time of the service ({zone})', newQuantity: 'Quantity in pounds (up to four decimals)',
    keep: 'Leave blank to keep the value', quantityInvalid: 'Enter pounds with up to four decimal places.',
    reversed: 'The entry was reversed.', corrected: 'The entry was corrected.', failed: 'Not recorded.',
    docTitle: 'Contractor documentation', docIntro: 'The six items of the contractor service record. A newer record keeps the earlier one in the history.',
    certType: 'Certification type', certNumber: 'Certification number', documentId: 'Document id', documentHint: 'The id of the document in Documents (open the document and copy its id).',
    receivedOn: 'Received on', docRequired: 'Fill all six items.', documentInvalid: 'Enter the id of a document (a UUID).', documented: 'The documentation was recorded.',
    codes: {
      already_reversed: 'This entry is already reversed.', reversal_of_reversal: 'A reversal entry cannot be reversed.', not_a_contractor_row: 'Only a contractor entry takes documentation.',
      documentation_successor_exists: 'A newer documentation record exists; reload the entry.', cylinder_retired: 'The cylinder is retired.',
      cylinder_type_mismatch: 'The cylinder holds another refrigerant type.', method_not_chosen: 'The leak-rate method is not chosen for this site.',
    } as Record<string, string>,
    refresh: 'Refresh calculations', refreshed: 'Calculations refreshed: {n}.', refreshNone: 'Nothing to refresh.',
  },
  cyl: {
    title: 'Refrigerant cylinders', intro: 'The cylinders at your sites with the expected amount on hand from their receipts, recoveries, additions and dispositions.',
    what: 'cylinders', caption: 'Refrigerant cylinders', code: 'Cylinder code', type: 'Refrigerant type', condition: 'Condition', containerClass: 'Container class',
    size: 'Size (lb)', tare: 'Tare (lb)', site: 'Site', expected: 'Expected on hand (lb)', lastCount: 'Last count', status: 'Status', notes: 'Notes',
    overdrawn: 'overdrawn', filters: 'Filter cylinders', statusAny: 'Any status', active: 'Active', retired: 'Retired', search: 'Search code',
    register: 'Register a cylinder', registerTitle: 'Register a cylinder', registered: 'The cylinder was registered.', empty: 'No cylinders yet',
    emptyBody: 'A cylinder is listed here once it is registered.', count: '{n} cylinders', chooseSite: 'Choose the site', chooseType: 'Choose the type',
    conditions: { virgin_purchased: 'New (purchased)', recovered: 'Recovered', reclaimed: 'Reclaimed' } as Record<string, string>,
    classes: { disposable: 'Disposable', refillable: 'Refillable' } as Record<string, string>,
    required: 'Fill this field.', decimalInvalid: 'Enter pounds with up to four decimal places.',
    detail: 'Cylinder {code}', balance: 'Balance', received: 'Received', recoveredIn: 'Recovered in', addedOut: 'Added out', disposedOut: 'Disposed out',
    events: 'Events', eventsCaption: 'Cylinder events', kind: 'Event', when: 'Occurred', qty: 'Quantity (lb)', variance: 'Variance (lb)', outside: 'outside tolerance',
    within: 'within tolerance', reversedChip: 'Reversed', reverse: 'Reverse', reverseTitle: 'Reverse this event', reverseReason: 'Reason (10 to 500 characters)',
    reversed: 'The event was reversed.', record: 'Record an event', eventKind: 'Kind of event', chooseKind: 'Choose the event',
    kinds: { receive: 'Receive', weigh_out: 'Weigh out', weigh_in: 'Weigh in', count: 'Count', disposition: 'Disposition', variance_note: 'Variance note' } as Record<string, string>,
    occurredAt: 'Date and time ({zone})', quantity: 'Quantity (lb)', gross: 'Gross weight (lb)', netLb: 'Net weight (lb)', supplier: 'Supplier', invoice: 'Invoice reference',
    countedNet: 'Counted net (lb)', countHint: 'Give gross and tare, or the net weight.', countResult: 'Expected {expected} lb, counted {counted} lb, variance {variance} lb (tolerance {tolerance} lb): {verdict}.',
    dispositionCode: 'Disposition', chooseDisposition: 'Choose the disposition',
    dispositions: { held: 'Held', returned_to_supplier: 'Returned to supplier', sent_to_reclaimer: 'Sent to a reclaimer', destroyed: 'Destroyed', sold: 'Sold', other: 'Other' } as Record<string, string>,
    recipient: 'Recipient name', reclaimer: 'The recipient is a reclaimer', disposedOn: 'Disposed on',
    noticeTitle: 'Sale to a recipient that is not a reclaimer',
    noticeBody: 'Before selling refrigerant to a recipient that is not a reclaimer, check with your refrigerant program owner what the sale needs. Wrenchwell records the sale; it does not decide whether it is allowed.',
    noticeAck: 'I have read this notice', noticeRequired: 'Acknowledge the notice to record this sale.',
    varianceOf: 'Count with the variance', chooseCount: 'Choose the count', note: 'Note (3 to 1000 characters)', lateReason: 'Late reason (3 to 500 characters)',
    save: 'Record the event', recorded: 'The event was recorded.', retire: 'Retire', retireTitle: 'Retire this cylinder', retireReason: 'Reason (10 to 500 characters)',
    retiredDone: 'The cylinder was retired.', retiredLine: 'Retired {when}: {reason}',
    codes: { cylinder_code_exists: 'A cylinder with this code exists.', cylinder_retired: 'The cylinder is retired.', already_reversed: 'This event is already reversed.' } as Record<string, string>,
    failed: 'Not recorded.',
  },
  settings: {
    title: 'Refrigerant settings', intro: 'The refrigerant settings per site. A change is drafted with a reason and a start date, and takes effect when another person approves it.',
    what: 'settings', value: 'In force', source: 'Source', drafts: 'Drafts', noDrafts: 'No drafts.', draft: 'Draft a change', newValue: 'New value', reason: 'Reason (3 to 500 characters)',
    effectiveFrom: 'Effective from', saveDraft: 'Save the draft', approve: 'Approve', withdraw: 'Withdraw', withdrawReason: 'Reason for withdrawing (3 to 500 characters)',
    reasonRequired: 'Give a reason of 3 to 500 characters.', effectiveRequired: 'Choose the start date.', valueInvalid: 'Enter a whole number.', valueRequired: 'Choose a value.',
    drafted: 'The draft was saved.', approved: 'The setting was approved.', withdrawn: 'The draft was withdrawn.',
    draftLine: '{value} from {from}, drafted by {who}: {reason}', locked: 'Locked: calculations exist at this scope. A method change after calculations is a separate workflow.',
    approverMustDiffer: 'Another person approves a draft; you drafted this one.', notDraft: 'This draft is no longer open; the list was read again.',
    labels: {
      'refrigerant.leak_rate_method': 'Leak-rate method', 'refrigerant.cylinder_tolerance_oz': 'Cylinder count tolerance (oz)',
      'refrigerant.contractor_documentation_days': 'Days to receive contractor documentation (0 = no reminder)', 'refrigerant.late_margin_minutes': 'Minutes after which an entry is late',
      'refrigerant.future_tolerance_minutes': 'Minutes an entry may be ahead of the clock',
    } as Record<string, string>,
    methods: { not_chosen: 'Not chosen', annualizing: 'Annualizing', rolling_average: 'Rolling average' } as Record<string, string>,
    sources: { pack_default: 'Pack default', organization: 'Organization', site: 'This site' } as Record<string, string>,
    viewOnly: 'Changing a setting needs refrigerant.administer.',
  },
};

/** Run 14 R3 (spec 7, 8): the result panel, the series, the clocks panel, the self-test and the restated list (outcome words only, never a legal claim). */
export const refR3 = {
  states: { exceeds: 'Exceeds', does_not_exceed: 'Does not exceed', unknown: 'Unknown', needs_review: 'Needs review', not_required: 'Not required',
    provisional_exceeds: 'Provisionally exceeds (not the record)' } as Record<string, string>,
  reasons: {
    full_charge_missing: 'no full charge on that date', rule_set_undetermined: 'rule set not chosen', category_missing: 'category not set', exempt_reason: 'the reason code needs no rate',
    same_day_addition: 'a second addition the same day', method_not_chosen: 'method not chosen for this site', parameters_not_approved: 'content awaiting a second person',
    actor_not_permitted: 'the person may not run calculations', not_run: 'not calculated yet',
  } as Record<string, string>,
  result: {
    title: 'Leak-rate result', rate: 'Leak rate', threshold: 'Limit', parameterSet: 'Parameter set', parameterLine: '{code} version {version}', ruleSet: 'Rule set',
    steps: 'Show the full charge and the arithmetic', step: 'Step', value: 'Value', exactLine: '{display} % (exact {exact})', restated: 'Restated',
    restatedLine: '{from} restated as {to} by {who} on {when}: {why}', provisionalTitle: 'Provisional result, not the record',
    provisionalLine: 'Under the presumed rule set {set}: {state}, {rate}. The rule set is still to be chosen by a person.',
    shadowTitle: 'Shadow result, not the record', shadowLine: 'The other method gives {state}, {rate}. Shown for comparison only.',
    shadowNotAvailable: 'Not available: the content of the other method is awaiting a second person.', history: 'Results history', clocks: 'Clocks',
  },
  history: {
    title: 'Results history', intro: 'Each result as calculated that day, and the result that restated it after a late entry, a correction or a reversal.', what: 'results',
    appliance: 'Appliance', showRestated: 'Show restated results', occurred: 'Occurred', asCalculated: 'As calculated', restatedCol: 'Restated', by: 'By', restatedBy: 'Restated as',
    current: 'Current', empty: 'No results yet.',
  },
  clocks: {
    title: 'Clocks', intro: 'The clocks of this appliance, with the due date in the zone stored at the start. Lengths and counting are content awaiting counsel review.',
    unverified: 'Unverified', what: 'clocks', appliance: 'Appliance', clock: 'Clock', version: 'Template version', versionLine: 'Version {v} from {from}', start: 'Start',
    due: 'Due (zone)', daysLeft: 'Days left', status: 'Status', pauses: 'Pauses', pauseLine: 'Paused {from}, resumed {to} ({days} days added)', stillPaused: 'not yet',
    noPause: 'Does not pause', empty: 'No clocks on this appliance.', notPausedTitle: 'What does not pause',
    notPausedLine: 'The leak inspection schedule is not paused by mothballing (counsel to confirm).',
  },
  clockStatuses: { running: 'Running', paused: 'Paused', breached: 'Past due', closed: 'Closed', satisfied: 'Done' } as Record<string, string>,
  selfTest: {
    title: 'Calculation self-test', intro: 'Runs every shipped test case through the calculations and stores the outcome. The cases await practitioner review.', what: 'self-test runs',
    run: 'Run self-test', running: 'Running', ranAt: 'Ran at', outcome: 'Outcome', passed: 'Passed', failed: 'Failed', cases: 'Cases', vectors: 'Test set',
    casesLine: '{passed} of {total} passed', draft: 'Cases await practitioner review', empty: 'No self-test has run yet.', notRun: 'The self-test did not run.',
  },
  restatedList: {
    title: 'Restated results', intro: 'Appliances whose leak-rate result changed after a recalculation. A possible exceedance is for a person to review.', what: 'restated results',
    appliance: 'Appliance', change: 'Change', trigger: 'Why', when: 'When', changeLine: '{from} to {to}', empty: 'No restated results.',
  },
  triggers: { late_entry: 'Late entry', charge_correction: 'Full charge corrected', reversal: 'Entry reversed', catch_up: 'Catch-up', content: 'Content changed' } as Record<string, string>,
};

// Run 14 R4 (REF-36 to REF-47; spec R4 section 8): the exceedance, repair and verification screens (no claim words; structural wording scan).
export const refR4 = {
  nav: { exceedances: 'Exceedances', confirm: 'Confirm tasks' },
  list: {
    title: 'Refrigerant exceedances', intro: 'One record per exceeding leak-rate result, with its repair clock and repair work order. Red is past due.', what: 'exceedances',
    appliance: 'Appliance', date: 'Exceedance date', outcome: 'Outcome', due: 'Repair due', lateDiscovered: 'Late discovered', overdue: 'Past due', open: 'Open', empty: 'No exceedances.',
  },
  detail: {
    what: 'exceedance', summary: 'Exceedance', date: 'Exceedance date as recorded', ruleSet: 'Rule set', rate: 'Leak rate', threshold: 'Limit', calculation: 'Calculation',
    transaction: 'Transaction', transactionNotStored: 'transaction not stored', lateDiscovered: 'Late discovered', shutdown: 'Industrial process shutdown',
    clocks: 'Clocks', clock: 'Clock', start: 'Start', due: 'Due (zone)', daysLeft: 'Days left', status: 'Status', variant: 'Variant', changes: 'Changes',
    orders: 'Work orders', role: 'Role', number: 'Work order', unassigned: 'Unassigned', createOrder: 'Create work order', template: 'Template',
    leaks: 'Leaks', location: 'Location', component: 'Component', identified: 'Identified on', addLeak: 'Add leak', markRepaired: 'Mark repaired', notRepaired: 'Not repaired',
    repairedOn: 'Repaired on', statusReason: 'What was done', save: 'Save', tests: 'Verification tests', testKind: 'Test', testLeak: 'Leak', testMethod: 'Method', testResult: 'Result',
    normal: 'At normal operating conditions', notNormalReason: 'Why not normal', recordTest: 'Record test', initialTest: 'Initial verification test',
    followupTest: 'Follow-up verification test', held: 'Held', failed: 'Failed', lateEntry: 'late entry', warnings: 'Warnings', outcome: 'Outcome', anchor: 'Anchor',
    originalPeriod: 'Leaks outside the initial period', requests: 'Extension requests', newRequest: 'Record an extension request', condition: 'Condition',
    decisions: 'Decisions', decide: 'Record a decision', decisionKind: 'Decision', reason: 'Reason', restoreGap: 'A restore was recorded after this record was created ({date}). Check that later entries are present.',
    leaksUnresolved: 'Saved. The repair stays open until every leak is repaired or recorded not repaired.', locationRequired: 'Give the location of the leak.', choose: 'Choose',
    noLeaks: 'No leaks recorded.', noTests: 'No tests recorded.',
  },
  clockStatuses: { running: 'Running', paused: 'Paused', breached: 'Overdue', closed: 'Closed', satisfied: 'Satisfied', extended: 'Running (extended)' } as Record<string, string>,
  outcomes: { open: 'Open', verified: 'Verified', confirmed: 'Confirmed', presumed_repaired: 'Presumed repaired', failed: 'Failed' } as Record<string, string>,
  decisionKinds: { shutdown_required: 'Shutdown required', shutdown_not_required: 'Shutdown not required', start_record_not_applicable: 'Start record not applicable',
    start_record_keep: 'Keep the start record', start_record_move: 'Move the clock start to the restated date' } as Record<string, string>,
  roles: { repair: 'Repair', leak_inspection: 'Leak inspection', verification: 'Verification' } as Record<string, string>,
  templates: { ref_leak_inspection: 'Leak inspection', ref_initial_test: 'Initial verification test', ref_followup_test: 'Follow-up verification test' } as Record<string, string>,
  conditions: { radiological_contamination: 'Radiological contamination', other_law_makes_repair_impossible: 'Another law makes the repair impossible',
    components_unavailable: 'Components unavailable' } as Record<string, string>,
  confirm: {
    title: 'Possible exceedances to confirm', intro: 'A recalculation found results that now exceed. Confirm to record the exceedance (late discovered) or dismiss with a reason.',
    what: 'confirm tasks', appliance: 'Appliance', occurred: 'Result of', confirmBtn: 'Confirm', dismiss: 'Dismiss', reason: 'Why it is not an exceedance', empty: 'Nothing to confirm.',
  },
  request: {
    title: 'Extension request', what: 'extension request', condition: 'Condition', estimate: 'Estimated completion', capRule: 'Cap', epa: 'EPA notice', noEpaNotice: 'no EPA notice recorded',
    delivery: 'Record a components delivery', promised: 'Promised on', delivered: 'Delivered on', estimateChange: 'Record a new estimate', newEstimate: 'New estimate',
    submission: 'Record a submission', kind: 'Kind', kindRequest: 'Extension request', kindNotice: 'Estimate notice', submittedOn: 'Submitted on', channel: 'How it was submitted',
    epaNoticeOn: 'EPA notice on (if any)', note: 'Note', record: 'Record', entries: 'Recorded entries', clocks: 'Clocks', late: 'Recorded late; no date moved.',
    moved: 'Recorded on time; the repair due date moved to {date}.', filedNever: 'Wrenchwell records what you entered; it never files anything with EPA.',
  },
};

/**
 * Run 14 R5 (REF-48 to REF-58; spec R5 section 6): the inspection schedule, leak inspection, automatic leak detection, plans and requests,
 * chronic leakers, data packages and submissions, and the retirement record. The product records and reminds: it says "recorded" and "signed",
 * never that anything meets a rule, and it never submits anything to EPA.
 */
export const refR5 = {
  nav: { ald: 'Leak detection', plans: 'Plans and requests', chronic: 'Chronic leakers', epa: 'EPA packages and submissions' },
  sign: {
    title: 'Sign the record', intro: 'Your signature is stored with the record and the record is locked.', password: 'Your password', passwordRequired: 'Enter your password.',
    sign: 'Sign', cancel: 'Cancel', refused: 'Not signed', saveAndSign: 'Save and sign', saved: 'Saved as a draft; it is not signed.',
  },
  schedule: {
    title: 'Leak inspection schedule', what: 'the inspection schedule', states: { active: 'Active', not_started: 'Not started', released: 'Released' } as Record<string, string>,
    state: 'State', band: 'Band', suggested: 'Suggested band', followUp: 'Follow-up test date', nextDue: 'Next due', lastInspection: 'Last inspection', overdue: 'Overdue',
    startsAt: 'The schedule starts at the follow-up test date, not on the day it is recorded.',
    mothball: 'The schedule continues while the appliance is mothballed.', mothballed: 'The appliance is mothballed; the schedule keeps running.',
    start: 'Start schedule', record: 'Record inspection', release: 'Release', window: 'Release window', from: 'From', to: 'To', results: 'Results', states2: 'States',
    blockers: 'Why a release is not possible yet', bands: { quarterly: 'Quarterly', annual: 'Annual' } as Record<string, string>,
  },
  start: {
    title: 'Start the inspection schedule', exceedance: 'Exceedance', followUp: 'Held follow-up verification test', band: 'Band', suggested: 'Suggested from the content:',
    none: 'No suggestion (category or full charge unknown)', overrideReason: 'Why the band differs from the suggestion', lateReason: 'Why this is entered late (if late)',
    choose: 'Choose', noTests: 'No held follow-up verification test is recorded on this exceedance.',
  },
  release: {
    title: 'Release the inspection schedule', evidence: 'Results in the window', attest: 'I reviewed the results of every period of the window', reason: 'Reason (10 to 500 characters)',
    refusedWindow: 'The release window ends on {date}.',
  },
  inspection: {
    title: 'Record a leak inspection', date: 'Inspection date', method: 'Method', addMethod: 'Add method', methods: 'Methods recorded', warning: 'None of the methods locates a leak.',
    leak: 'Leak found (location)', component: 'Component', part: 'Part not inspected', category: 'Why not inspected', ald: 'Covering leak detection unit (id)',
    certify: 'I inspected every visible and accessible part of the appliance', noMethod: 'Add at least one method.',
  },
  ald: {
    title: 'Automatic leak detection', what: 'the leak detection units', empty: 'No leak detection unit is recorded.', tag: 'Tag', name: 'Name', detail: 'Leak detection unit',
    coverage: 'Coverage', audit: 'Audit and calibration', alerts: 'Alerts', newAlert: 'Record an alert', alertAt: 'Alert time', location: 'Location', appliance: 'Appliance (id)',
    resolve: 'Resolve', closeReason: 'Resolved as', run: 'Calculation run (id)', note: 'Note', advisory: 'Advisory list (information only)',
  },
  plans: {
    title: 'Plans and requests', what: 'the plans', empty: 'No plan or request is recorded.', signers: 'Who may sign', noOfficial: 'No official is assigned at this site.',
    since: 'since', status: 'Status', type: 'Type', clocks: 'Clocks',
  },
  chronic: {
    title: 'Chronic leakers', year: 'Year', run: 'Run for the closed year', preview: 'Preview (not the record)', appliance: 'Appliance', state: 'State', percent: 'Percent',
    due: 'Statement due', statement: 'Statement', empty: 'No result for this year.', states: { flagged: 'Flagged', not_flagged: 'Not flagged', not_required: 'Not required', unknown: 'Unknown' } as Record<string, string>,
  },
  epa: {
    title: 'EPA packages and submissions', intro: 'A data package lists the facts from your records; it is not a filing. Submissions are recorded by you.',
    record: 'Record id', generate: 'Generate package', queued: 'The package is being prepared; download it from your exports.', submissions: 'Submissions recorded',
    noNotice: 'No EPA notice recorded.',
  },
  retirement: {
    title: 'Retirement and disposal record', performedOn: 'Performed on', unusable: 'Date the circuit became unusable', parts: 'Parts', noRemoval: 'Why no refrigerant was removed',
    advisory: 'The retirement record is not yet signed.', blockers: 'Open items before retiring', save: 'Save draft',
  },
};

/** Run 14 R6 (REF-62, REF-64, REF-66; spec R6 section 9): the appliance retention and pressure class panels and the appliance packet dialog. */
export const refR6 = {
  retention: {
    title: 'Retention', intro: 'How long the records of this appliance are kept (the default after the end is keep).', until: 'Kept until {date}',
    noEnd: 'No end date while the appliance is in service: the appliance record is kept until a period after its retired date as recorded.', status: 'Status: {status}',
    hidden: 'Retention is shown to people who can view records.', loading: 'Loading retention',
  },
  pressure: { title: 'Pressure class', notLoaded: 'Pressure classes not loaded', hint: 'A later content version lists the pressure classes; until then no type match is checked.' },
  packet: {
    button: 'Appliance packet', title: 'Request the appliance packet', kind: 'Kind', kindName: 'Appliance file', formats: 'Formats', readable: 'Readable (HTML in a ZIP)',
    electronic: 'Electronic (JSON and CSV)', cover: 'A list of facts from your records, not a filing.', request: 'Request', cancel: 'Cancel', formatRequired: 'Choose at least one format.',
    requested: 'The appliance packet was requested. It appears on the packets page when it is ready.', open: 'Open packets',
  },
};

/** Run 14 R7 (REF-71): quick add from a phone browser. Plain words; no compliance or certification claims (the claims scan). */
export const refR7 = {
  quick: {
    title: 'Add refrigerant', intro: 'Pick the cylinder, enter the pounds and ounces, choose the reason and save. The result shows at once.',
    loading: 'Looking up the appliance', offline: 'You are offline; use the app to queue', notFound: 'No refrigerant appliance was found for this code.',
    notFoundBody: 'The code may be mistyped or belong to another site. Ask your supervisor, or add the appliance below.', unavailable: 'The appliance could not be read. Try again.',
    appliance: 'Appliance', location: 'Location', type: 'Refrigerant type', fullCharge: 'Full charge', fullChargeLb: '{lb} lb', unknown: 'unknown', lastResult: 'Last result',
    cylinder: 'Cylinder', noCylinder: 'No cylinder', noCylinderReason: 'Why no cylinder (optional)', pounds: 'Pounds', ounces: 'Ounces',
    reason: 'Reason', save: 'Save', saving: 'Saving', another: 'Add more', openAppliance: 'Open the appliance',
    ouncesRange: 'Ounces run from 0 to 15.9; enter 16 or more as pounds.', quantityRequired: 'Enter the pounds and ounces added.', reasonRequired: 'Choose the reason.',
    typeMissing: 'This appliance has no refrigerant type on record. Ask the coordinator to complete the appliance before adding refrigerant here.',
    failed: 'The entry was not saved. Check the fields and try again.', notSaved: 'The entry was not saved. Check the connection and try again.',
    savedTitle: 'Saved', result: 'Result', rate: 'Rate', formula: 'Formula and rules', reviewStarted: 'A repair review was started.', openReview: 'Open the review',
    states: { exceeds: 'exceeds', does_not_exceed: 'does not exceed', unknown: 'unknown', needs_review: 'needs review', not_required: 'not required', recorded: 'recorded' } as Record<string, string>,
    reasons: { full_charge_missing: 'the full charge is not set', full_charge_unknown: 'the full charge is not set', full_charge_not_positive: 'the full charge is not above zero',
      exempt_reason: 'this reason needs no rate' } as Record<string, string>,
    newTitle: 'New appliance', newHint: 'No appliance is on this equipment yet. Give a name and the refrigerant type; the rest can be completed later.',
    newName: 'Appliance name', newType: 'Refrigerant type', newAdd: 'Add a new appliance', nameRequired: 'Enter a name for the appliance.', typeRequired: 'Enter the refrigerant type.',
  },
  report: { formula: 'Formula and rules', formulaLabel: 'Formula', rules: 'Rules' },
};
