/**
 * User-facing strings of Run 3 round R4a (checklist templates, work order templates, permit templates, inspection records:
 * WOM-13, WOM-14, WOM-48, WOM-01 template path). English only by decision P3; whole sentences with named placeholders
 * ({name}), filled with fmt() from core/i18n. Imported only by lazily loaded files (features/checklists and the work order
 * screens), never by the shell, so nothing here adds to the initial bundle. Wording from the mockups
 * design/ui-spec/scr-chk-template-list, -template-editor and -inspection-record. Word rules: never "compliant" or
 * "certified" (an inspection result is Pass, Fail or Flagged).
 */
export const chk = {
  common: {
    req: '(required)', opt: '(optional)', dash: '-', cancel: 'Cancel', back: 'Back', yes: 'Yes', no: 'No', loading: 'Loading...', saving: 'Saving...',
    tryAgain: 'Try again', reload: 'Reload', edit: 'Edit', actions: 'Actions', active: 'Active', retired: 'Retired',
    fixFields: 'Fix {count} fields before saving', fixField: 'Fix 1 field before saving', fixBelow: 'Fix the fields marked below.',
    notSavedTitle: 'The change was not saved', notSavedBody: 'Your entries are still here. Nothing was changed.',
    reasonLabel: 'Reason', reasonRequired: 'Enter a reason.', tooLong: 'Use {max} characters or fewer.', zone: 'Times shown in {zone}.',
  },
  // the step types of the editor (spec 4.1) and the template kinds
  stepType: { check: 'Pass / fail', number: 'Number', text: 'Text', photo: 'Photo', signature: 'Signature', pick_list: 'Pick list' } as Record<string, string>,
  kind: { checklist: 'Checklist', inspection: 'Inspection' } as Record<string, string>,
  versionState: { draft: 'Draft', published: 'Published', superseded: 'Superseded', abandoned: 'Abandoned' } as Record<string, string>,
  // spec 9: the stored result of an inspection (never a compliance statement)
  inspectionResult: { pass: 'Pass', fail: 'Fail', flagged: 'Flagged' } as Record<string, string>,
  progress: '{done} of {total} done',

  // ---------- scr-chk-template-list ----------
  list: {
    title: 'Checklist templates', crumbWo: 'Work orders', intro: 'Reusable checklists for work orders, assets and asset classes. Published versions never change.',
    add: 'Add template', addWhy: 'Needs checklists.create. Ask a planner or an administrator.', tabs: 'Template lists',
    tabChecklists: 'Checklists', tabWot: 'Work order templates', tabPermits: 'Permits',
    filterLabel: 'Filter templates', search: 'Search', status: 'Filter: status', any: 'Any', apply: 'Apply filters', clear: 'Clear all filters',
    statusDraft: 'Draft', statusPublished: 'Published', statusWithdrawn: 'Withdrawn',
    caption: 'Checklist templates', name: 'Name', kind: 'Kind', version: 'Version', attached: 'Attached to', statusCol: 'Status', lastPublished: 'Last published',
    versionWithDraft: 'v{v} (new draft open)', versionOnly: 'v{v}', newVersion: 'New version', editDraft: 'Edit draft', view: 'View',
    openName: 'Open {name}', loading: 'Loading templates...', noun: 'templates', count: 'Showing {n} templates.',
    empty: 'No checklist templates yet', emptyBody: 'Create a template and attach it to an asset class or a work order type.',
    noResults: 'No templates match', noResultsBody: 'Try a different search or clear the status filter.',
    deniedTitle: 'You do not have access to checklist templates', deniedBody: 'This needs the permission checklists.view. Ask an administrator to grant it. Nothing was changed.',
    what: 'checklist template', readOnly: 'Read only for this role. You can open templates but not change them.',
  },

  // ---------- scr-chk-template-editor ----------
  editor: {
    newTitle: 'New checklist template', crumbNew: 'New template', intro: 'Edit a draft, then publish it as a new version. Step types: pass or fail, number, text, photo, signature, pick list.',
    formLabel: 'Checklist template', name: 'Name', nameRequired: 'Enter a name.', kind: 'Kind', description: 'Description',
    produces: 'Produces an inspection record', producesHint: 'When the work order is completed, the results are kept as an inspection record per asset.',
    appliesTo: 'Attachment rules', appliesHint: 'Attach to an asset class or a work order type. Without a rule, planners choose the checklist on the work order.',
    ruleKind: 'Attach to', ruleTarget: 'Which one', chooseTarget: 'Choose one', ruleAuto: 'Add automatically to new work orders',
    ruleKinds: { work_order_type: 'Work order type', asset_class: 'Asset class', asset: 'Asset' } as Record<string, string>,
    addRule: 'Add rule', removeRule: 'Remove rule {name}', noRules: 'No attachment rules.', ruleAutoYes: 'added automatically', ruleAutoNo: 'offered',
    ruleText: '{kind}: {target} ({how})', ruleTargetRequired: 'Choose what to attach to.', ruleCaption: 'Attachment rules', ruleCol: 'Rule',
    versionLine: 'Version: {state} v{v}. Published versions are locked. Work orders keep the version they were created with.',
    versionNew: 'Version: new draft v1. Published versions are locked. Work orders keep the version they were created with.',
    stepsH: 'Steps', stepsCaption: 'Steps', colNo: '#', colText: 'Step text', colType: 'Type', colRequired: 'Required', colOnFail: 'On fail',
    noSteps: 'No steps yet. Add the first step.', stepCount: '{count} steps', up: 'Up', down: 'Down', remove: 'Remove',
    upName: 'Move step {n} up', downName: 'Move step {n} down', editName: 'Edit step {n}', removeName: 'Remove step {n}',
    typeNumberUnit: 'Number ({unit})', typePick: 'Pick list: {choices}', typePickEmpty: 'Pick list: (no options)', typeSignature: 'Signature ({meaning})',
    onFail: { none: '-', follow_up: 'Failed step offers a follow-up', notify: 'Failed step notifies', follow_up_and_notify: 'Offers a follow-up and notifies' } as Record<string, string>,
    addStep: 'Add step', saveDraft: 'Save draft', publish: 'Publish version', discard: 'Discard draft', newVersion: 'Create new version', withdraw: 'Withdraw template',
    lockedTitle: 'Version v{v} is published and locked', lockedBody: 'Create a new version to change it.',
    supersededTitle: 'Version v{v} is superseded', supersededBody: 'A later version is used for new work orders. Work orders made with this version keep it.',
    abandonedTitle: 'Version v{v} was abandoned', abandonedBody: 'It was never published. It is kept for the record.',
    withdrawnTitle: 'This template is withdrawn', withdrawnBody: 'It is not offered for new work orders. Open work orders keep their version.',
    openDraft: 'A draft v{v} is open.', openDraftLink: 'Open draft v{v}',
    saved: 'Draft v{v} saved.', published: 'Version v{v} published.', drafted: 'Draft v{v} created from v{from}.', discarded: 'Draft v{v} discarded.', withdrawn: 'Template {name} withdrawn.',
    publishTitle: 'Publish {name} v{v}?',
    publishBody: 'It becomes the version used for new work orders. Work orders already created keep their version. A published version cannot be edited; make a new version instead.',
    publishConfirm: 'Publish', publishUnsaved: 'Save the draft first. Publishing uses the saved draft.',
    fixPublish: 'Fix {count} things before publishing', fixPublishOne: 'Fix 1 thing before publishing', publishRefused: 'The version was not published',
    needsApprove: 'Publishing needs checklists.approve. Ask a supervisor or an administrator.',
    needsEdit: 'Changing templates needs checklists.edit. Ask an administrator.',
    deniedTitle: 'You do not have access to editing checklist templates',
    discardTitle: 'Discard draft v{v}?', discardBody: 'The draft is kept as abandoned; it is never deleted. The published version stays in use.',
    withdrawTitle: 'Withdraw {name}?', withdrawBody: 'It will not be offered for new work orders. Open work orders keep their version.',
    conflictTitle: 'This draft changed while you were editing', conflictBody: 'Reload to see the latest version. Your entries are kept until you reload.',
    notSaved: 'The draft was not saved', notFound: 'This template does not exist or was removed',
    history: 'Version history', historyCaption: 'Versions', colVersion: 'Version', colState: 'State', colPublishedAt: 'Published', colNote: 'Change note',
    viewVersion: 'View v{v}', viewing: 'Shown', zone: 'Times shown in {zone}.',
    // client checks before publishing (TV3); the server repeats every one
    vNoSteps: 'Add at least one step.', vText: 'Step {n} needs text.', vUnit: 'Step {n} {label} needs a unit.', vChoices: 'Step {n} {label}: a pick list needs at least 2 options.',
    problemAt: 'Step {n} {label}: {message}',
    vMeaning: 'Step {n} {label}: a signature step needs a meaning.', vBlock: 'Step {n} {label}: a step done before work starts needs a block mode.',
    vLoto: 'Safety item {n}: a lockout/tagout item needs a pinned document revision.', vSafetyText: 'Safety item {n} needs text.',
    // safety items (definitions; shown on orders in R4b)
    safetyH: 'Safety items', safetyCaption: 'Safety items', colKind: 'Kind', colItem: 'Item', noSafety: 'No safety items.', addSafety: 'Add safety item',
    safetyKinds: { hazard: 'Hazard', ppe: 'PPE', permit: 'Permit', loto: 'Lockout/tagout' } as Record<string, string>,
    removeItem: 'Remove safety item {n}', editItem: 'Edit safety item {n}',
  },

  // ---------- the step and safety item side forms of the editor ----------
  step: {
    addTitle: 'Add step', editTitle: 'Edit step {n}', formLabel: 'Checklist step', text: 'Step text', help: 'Help for the technician', type: 'Type',
    unit: 'Unit', chooseUnit: 'Choose a unit', noUnits: 'No units can be listed for your role. Ask an administrator to add the step unit.',
    min: 'Minimum', max: 'Maximum', rangeHint: 'Values outside the range are flagged as Outside range; they are not blocked.',
    maxLength: 'Longest answer (characters)', minCount: 'Photos needed', meaning: 'Meaning', chooseMeaning: 'Choose a meaning',
    meanings: { completed: 'Completed', inspected: 'Inspected', verified: 'Verified', acknowledged: 'Acknowledged' } as Record<string, string>,
    options: 'Options (one per line)', optionsHint: 'At least 2 options.', failing: 'Options that fail (one per line)', failingHint: 'Each must be one of the options above.',
    required: 'Required to complete the checklist', repeat: 'Repeat for each asset on the work order', beforeStart: 'Must be done before work starts',
    blockMode: 'If not done before work starts', chooseBlock: 'Choose what happens', blockModes: { hard: 'Start is blocked', warn_reason: 'Start needs a reason' } as Record<string, string>,
    onFail: 'When it fails', onFailHint: 'The technician confirms a follow-up; nothing is created silently.',
    onFails: { none: 'Nothing more', follow_up: 'Offer a follow-up work order', notify: 'Notify', follow_up_and_notify: 'Offer a follow-up and notify' } as Record<string, string>,
    save: 'Save step', textRequired: 'Enter the step text.', number: 'Enter a number.', minMax: 'The minimum must not be above the maximum.',
    choicesFew: 'Enter at least 2 options.', failNotOption: 'Each failing option must be one of the options.', whole: 'Enter a whole number of 1 or more.',
    unitRequired: 'Choose a unit.',
  },
  safety: {
    addTitle: 'Add safety item', editTitle: 'Edit safety item {n}', formLabel: 'Safety item', kind: 'Kind', text: 'Item text', required: 'Must be acknowledged',
    permit: 'Permit template', choosePermit: 'Choose a permit template', revision: 'Document revision id',
    revisionHint: 'The pinned lockout/tagout procedure revision, chosen explicitly (never "latest").', save: 'Save item',
    textRequired: 'Enter the item text.', revisionRequired: 'Enter the document revision id.', permitRequired: 'Choose a permit template.',
  },

  // ---------- work order templates tab (WOM-01 template path, F60) ----------
  wot: {
    add: 'New work order template', caption: 'Work order templates', name: 'Name', title: 'Title', description: 'Description', type: 'Type', chooseType: 'Choose a type',
    priority: 'Priority', choosePriority: 'Choose a priority', hours: 'Estimated hours', checklist: 'Checklist', noChecklist: 'No checklist',
    planned: 'Planned work', save: 'Save template', addTitle: 'New work order template', editTitle: 'Edit {name}',
    nameRequired: 'Enter a name.', titleRequired: 'Enter a title.', titleLength: 'Use 3 to 200 characters.', typeRequired: 'Choose a type.', priorityRequired: 'Choose a priority.',
    hoursBad: 'Enter hours of 0 or more.', empty: 'No work order templates yet', emptyBody: 'A work order template fills in a new work order: title, type, priority and a checklist.',
    saved: 'Work order template {name} saved.', retire: 'Retire', retireName: 'Retire {name}', editName: 'Edit {name}', retireTitle: 'Retire {name}?',
    retireBody: 'It is no longer offered on new work orders. Work orders made from it keep their details.', retired: 'Work order template {name} retired.',
    status: 'Status', loading: 'Loading work order templates...', what: 'work order template', needsEdit: 'Needs checklists.edit. Ask an administrator.',
    formLabel: 'Work order template',
  },

  // ---------- permit templates tab (definitions; the permit flow is R4b) ----------
  permit: {
    add: 'New permit template', caption: 'Permit templates', name: 'Name', legal: 'Legally required', legalHint: 'No override at start: the work order cannot start without it.',
    legalYes: 'Yes - no override at start', validity: 'Valid for (hours)', number: 'Requires a permit number', active: 'Active', save: 'Save permit template',
    addTitle: 'New permit template', editTitle: 'Edit {name}', editName: 'Edit {name}', nameRequired: 'Enter a name.', validityBad: 'Enter whole hours of 1 or more.',
    empty: 'No permit templates yet', emptyBody: 'Permit templates are referenced by safety items on checklists.', saved: 'Permit template {name} saved.',
    status: 'Status', validityCol: 'Valid for', numberCol: 'Number needed', hours: '{h} hours', loading: 'Loading permit templates...', what: 'permit template',
    needsAdmin: 'Needs checklists.administer. Ask an administrator.', formLabel: 'Permit template',
  },

  // ---------- scr-chk-inspection-record ----------
  record: {
    title: 'Inspection record', crumb: 'Inspection', intro: 'The stored result of an inspection. A record is never edited; corrections go on the work order.',
    occurred: 'Inspection date and time', recorded: 'Recorded by the system', recordedNote: '{time} (cannot be changed)', equipment: 'Equipment',
    equipmentNote: '(identifier at the time of the inspection)', inspector: 'Inspector', description: 'What was inspected', result: 'Result', state: 'Record status',
    states: { recorded: 'Recorded', superseded: 'Superseded' } as Record<string, string>,
    readings: 'Readings', colReading: 'Reading', colValue: 'Value', colUnit: 'Unit', colRange: 'Range', colIn: 'Within range', outside: 'Outside range',
    range: '{min} to {max}', rangeMin: '{min} or more', rangeMax: 'up to {max}', noReadings: 'No readings on this record.',
    supersededTitle: 'Superseded', supersededBody: 'A later record replaced this one when the work order was completed again. This record stays as it was.',
    openLater: 'Open the later record', workOrder: 'Work order', openWo: 'Open work order {number}', print: 'Print',
    notFound: 'This inspection record does not exist or was removed', what: 'inspection record',
    deniedTitle: 'You do not have access to this inspection record', deniedBody: 'This needs the permission checklists.view. Ask an administrator to grant it.',
  },

  // ---------- read-only steps on scr-wom-detail (spec 5.2) ----------
  steps: {
    title: 'Steps', none: 'No checklist on this work order.', orderGroup: 'Work order', caption: 'Steps for {group}', colNo: '#', colStep: 'Step', colType: 'Type', colResult: 'Result',
    results: { pending: 'Not done', passed: 'Passed', failed: 'Failed', done: 'Done', skipped: 'Skipped', not_applicable: 'Not applicable', nothing_found: 'Nothing found' } as Record<string, string>,
    skippedWhy: 'Skipped: {reason}', failedValue: 'Failed: {value}', valueUnit: '{value} {unit}', outside: 'Outside range', followUp: 'Follow-up work order', loadError: 'The steps could not be loaded',
    recordedHere: 'Steps are recorded on the work screen.', records: 'Inspection records', recordLink: 'Inspection record {when} ({result})', superseded: 'Superseded',
  },
};
