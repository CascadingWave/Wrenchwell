/**
 * Run 13b R1 (HCF-06 to HCF-18; F1520): user-facing strings of the Healthcare screens. English only by decision P3; whole sentences with named
 * placeholders ({name}), filled with fmt(). Imported only by the lazy healthcare chunk, so none of it reaches the initial bundle.
 * Wording rule (HR27, HCF-47): the product records, calculates and reminds; it never judges a building, a record or a survey, and it names
 * no standards section. No patient information is asked for or shown anywhere (HR29).
 */
export const hcf = {
  common: {
    dash: '-', loading: 'Loading...', crumb: 'Healthcare', site: 'Site', unverified: 'Unverified',
    notSaved: 'Not saved: no answer from the server. Your entries are kept; try again.',
  },
  nav: {
    label: 'Healthcare screens', notice: 'Applicability notice', editions: 'Code editions', waivers: 'Waivers and State-code findings',
    supply: 'Emergency supply coverage', unflagged: 'Assets without the life-safety flag', outside: 'Tests by an outside party', records: 'All Healthcare records',
  },
  notice: {
    title: 'Healthcare applicability notice',
    intro: 'The notice of the Healthcare pack in force at the chosen site. Wrenchwell records information and reminds; it does not decide applicability.',
    unverifiedLine: 'The Healthcare pack content in force is unverified: {reason}',
    unverifiedPlain: 'The Healthcare pack content in force is unverified.',
    frequencies: 'The pack ships no test frequency: you set each frequency on your own PM, with your own source and effective date.',
  },
  doors: {
    title: 'Set door flags', nav: 'Door flags',
    intro: 'Mark doors with your own corridor and flammable-room flags. A door with a prohibited hardware value and one of these flags is listed in the door exceptions report.',
    report: 'Door exceptions (see applicability notice)', flag: 'Flag', corridor: 'Corridor door', flammable: 'Door to a room holding flammable materials',
    mode: 'Action', set: 'Set the flag', clear: 'Clear the flag', doors: 'Doors', none: 'No door of the pack class is listed for you.',
    reason: 'Reason (3 to 1000 characters)', apply: 'Apply to the chosen doors',
    outcome: 'Done: {set} changed, {unchanged} unchanged, {refused} refused, {notFound} not found.', loadFailed: 'The doors could not be loaded.',
    failed: 'The flags could not be changed. Try again.',
    truncated: 'Showing {shown} of {total} doors. Choose at most 200 doors per change.',
    more: 'Show more doors',
  },
  imp: {
    navBoard: 'Impairments', navHistory: 'Impairment history', title: 'Fire protection impairments', historyTitle: 'Fire protection impairment history',
    intro: 'Open and restored impairments of your sites. Elapsed time and "more than the limit" are worked out from the times you entered, not from when they reached the server.',
    open: 'Open an impairment', empty: 'No open impairments', emptyHistory: 'No closed impairments', caption: 'Fire protection impairments',
    record: 'Record', site: 'Site', building: 'Building or portion', system: 'System', startAt: 'Shut down at', elapsed: 'Elapsed', status: 'Status',
    over: 'More than the limit', noResponse: 'Limit passed with no response recorded', response: 'Response recorded', restoredAt: 'Restored at', late: 'Entered late',
    yes: 'Yes', no: 'No', minutes: '{h} h {m} min', limit: 'Limit applied: {h} hours (from the pack clock)', internalLimit: 'Your internal limit: {h} hours ({reason})',
    newTitle: 'Open a fire protection impairment', location: 'Building or portion affected', systemLabel: 'System (name it when it is not an asset)',
    reason: 'Why the system is shut down', lateReason: 'Why it is entered late (needed when it is entered late)', save: 'Open the impairment',
    detailTitle: 'Fire protection impairment', entries: 'Entries', respond: 'Record the response', choice: 'Response',
    evacuated: 'Building or portion evacuated', fireWatch: 'Fire watch established', notRequired: 'Not required: restored within the limit',
    occurredAt: 'When', saveResponse: 'Save the response',
    currentResponse: 'Response recorded now:', correctionLabel: 'Why the response is corrected (3 to 500 characters)',
    correctionReason: 'Say why the response is corrected, in 3 to 500 characters.', restore: 'Record the restoration', restoredAtLabel: 'Restored at', testNote: 'Test or check note',
    saveRestoration: 'Save the restoration', signHint: 'The sign-off is made by a different person after the linked test or check, on the record page.',
    offline: 'The limit was passed before this record reached the server; its warnings could not be sent while it was offline.',
    noRecipients: 'No roles are named for the warnings: nobody is told before the limit.',
    noEarlyWarning: 'No early warning is set by your organization: nobody is warned before the limit.',
    noEscalation: 'No roles are named for the escalation: nobody is told when the limit is passed.',
  },
  home: {
    title: 'Healthcare',
    intro: 'Life-safety records of your sites: what you filed and when. The lists show facts; they never say whether a building meets a requirement.',
    reports: 'Reports', records: 'Records',
  },
} as const;

/** The notice code of the pack (data of the pack; the route's data.noticeCode names the same code). */
export const HEALTHCARE_NOTICE = 'healthcare_applicability';

/** Run 13b R3 (HCF-47-AC3): the tag every Healthcare report name and tile label carries (the pack content uses the same text). */
export const HEALTHCARE_NOTICE_TAG = '(see applicability notice)';
