/**
 * User-facing strings of the Run 9 R1 calculation screens (PEN-06, PEN-08: scr-calc-list, scr-calc-parameter-set-form, scr-calc-run-detail
 * and the run form). English only by decision P3; whole sentences with named placeholders ({name}), filled with fmt(). Imported only by the
 * lazy calculations chunk, so none of it reaches the initial bundle.
 */
export const calc = {
  common: {
    crumb: 'Administration', req: '(required)', opt: '(optional)', cancel: 'Cancel', dash: '-', loading: 'Loading...', saving: 'Saving...',
    list: 'Calculations',
  },
  list: {
    title: 'Calculations', pageTitle: 'Calculations - Wrenchwell',
    intro: 'Calculations are registered in the product by name and version. A pack supplies their parameter sets: values with a citation and effective dates. Every run is stored with its inputs, parameter set and version.',
    registered: 'Registered calculations', name: 'Calculation', version: 'Version', titleCol: 'What it calculates', citation: 'Citation', inputs: 'Inputs',
    results: 'Results', events: 'Events', none: 'None', sets: 'Parameter sets', code: 'Code', setVersion: 'Set version', status: 'Status', from: 'Effective from',
    to: 'Effective to', newRun: 'New run', newSet: 'New parameter set', newRunWhy: 'A run needs calculations.create.', newSetWhy: 'A parameter set needs calculations.edit.',
    noSets: 'No parameter sets yet', noSetsBody: 'A parameter set supplies the values a calculation uses, with their citation.', noCalcs: 'No calculations are registered',
    loading: 'Loading calculations', what: 'calculations',
    deniedTitle: 'You do not have access to calculations', deniedBody: 'This needs the permission calculations.view. Ask an administrator to grant it. Nothing was changed.',
  },
  statuses: { draft: 'Draft', approved: 'Approved', superseded: 'Superseded', withdrawn: 'Withdrawn' } as Record<string, string>,
  run: {
    formTitle: 'New run', formLabel: 'New calculation run',
    formIntro: 'Enter the inputs as written on the record. Decimals are typed as text with their digits, for example 6.000; they are never rounded on the way in.',
    calculation: 'Calculation', choose: 'Choose a calculation', parameterSet: 'Parameter set', setAuto: 'The approved set in force on the run date',
    occurredAt: 'Occurred at', occurredHint: 'Leave empty for now. The parameter set in force on this date is used.', site: 'Site', noSite: 'No site',
    run: 'Run', running: 'Running...', calcRequired: 'Choose a calculation.', required: 'Enter {name}.',
    decimal: 'Enter a decimal number with digits only, for example 6.000 (no exponent, no thousands separator).',
    decimalScale: 'Enter a decimal number with {n} digits after the point, for example {example}.', integer: 'Enter a whole number with digits only.',
    numberLike: 'Enter the number with digits only, for example 6.000 (no exponent).', bool: 'Choose true or false.', yes: 'true', no: 'false',
    notRun: 'The run was not stored', fix: 'Fix {count} fields before running', fixOne: 'Fix 1 field before running', stored: 'Run stored.',
  },
  set: {
    newTitle: 'New parameter set', title: 'Parameter set', pageTitle: 'Parameter set - Wrenchwell', newPageTitle: 'New parameter set - Wrenchwell',
    formLabel: 'Parameter set', intro: 'A parameter set gives a calculation its values, with the citation of their source and the dates they apply. A draft is approved by another person.',
    code: 'Code', codeHint: 'Lowercase letters, digits, dots and underscores, for example pack.leak.default.', calculation: 'Calculation', choose: 'Choose a calculation',
    parameters: 'Parameters', parametersHint: 'Values are typed as text with their digits; they are stored exactly as entered.', citation: 'Citation',
    effectiveFrom: 'Effective from', effectiveTo: 'Effective to', effectiveToHint: 'Leave empty while the set stays in force.', pack: 'Pack',
    saveDraft: 'Save draft', approve: 'Approve', withdraw: 'Withdraw', status: 'Status', setVersion: 'Set version', createdBy: 'Drafted by', approvedBy: 'Approved by',
    approvedAt: 'Approved at', you: 'You', other: 'Another person', saved: 'Parameter set {code} saved as a draft.', approved: 'Parameter set {code} approved.',
    withdrawn: 'Parameter set {code} withdrawn.', notSaved: 'The parameter set was not saved', notChanged: 'The parameter set was not changed',
    fix: 'Fix {count} fields before saving', fixOne: 'Fix 1 field before saving', codeRequired: 'Enter a code.', calcRequired: 'Choose a calculation.',
    citationRequired: 'Enter the citation.', fromRequired: 'Enter the effective from date.', valueRequired: 'Enter {name}.',
    ownDraft: 'You drafted this set; another person approves it.', needApprove: 'Approving needs calculations.approve.', needEdit: 'Needs calculations.edit.',
    notDraft: 'Only a draft is approved.', notFound: 'Parameter set not found', what: 'parameter set', readOnly: 'A saved set is not edited: draft a new set to change a value.',
    roundingModes: { half_away_from_zero: 'Half away from zero', half_even: 'Half to even' } as Record<string, string>,
  },
  detail: {
    title: 'Calculation run', pageTitle: 'Calculation run - Wrenchwell', intro: 'A stored run is never edited. A correction is a new run that supersedes this one.',
    calculation: 'Calculation', version: 'Version', parameterSet: 'Parameter set', asOf: 'As of', occurredAt: 'Occurred at', recordedAt: 'Recorded at', actor: 'Recorded by',
    inputs: 'Inputs', results: 'Results', events: 'Events emitted', chain: 'Corrections', supersedes: 'Supersedes run', supersededBy: 'Superseded by run',
    correctionReason: 'Correction reason', current: 'This is the current run.', replay: 'Replay', replaying: 'Replaying...', correct: 'Correct by addendum',
    replayMatch: 'Replay matches: the stored results were produced again from the stored inputs.', replayNoMatch: 'Replay does not match the stored results.',
    stored: 'Stored', replayed: 'Replayed', correctTitle: 'Correct by addendum', correctIntro: 'The run stays as recorded. A new run with the corrected inputs supersedes it.',
    reason: 'Reason', reasonRequired: 'Give the reason for the correction.', save: 'Store correction', needCreate: 'Needs calculations.create.',
    alreadySuperseded: 'This run is already superseded; correct the newest run.', notFound: 'Calculation run not found', what: 'calculation run', failed: 'The request failed',
    actors: { user: 'A person', system: 'The system', job: 'A background job' } as Record<string, string>,
  },
};
