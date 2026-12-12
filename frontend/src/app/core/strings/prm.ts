/**
 * Run 12 R2d (SAF-01, SAF-47 to SAF-53; spec R2 section 6; F536): user-facing strings of the permit screens (board, detail, new, print, review)
 * and the shared cancel dialog. English only by decision P3; whole sentences with named placeholders ({name}), filled with fmt(). Imported
 * only by the lazy permits route tree and the lazy work order chunk (the safety panel's cancel dialog), so none of it reaches the initial
 * bundle. Wording rule (O6): the product records information and reminds; it never says that a permit, a site or a person meets a rule.
 */
export const prm = {
  common: {
    crumb: 'Permits', dash: '-', loading: 'Loading...', cancel: 'Cancel', close: 'Close', req: 'Required', opt: 'Optional', choose: 'Choose...',
    yes: 'Yes', no: 'No', saving: 'Saving...', failed: 'The change was not saved', retry: 'Try again', reload: 'Read it again',
    notSaved: 'Not saved: no answer from the server. Your entries are kept; try again.', site: 'Site', status: 'Status', template: 'Permit',
    anyStatus: 'Any open status', anyTemplate: 'Any permit', filter: 'Show', minutes: '{n} min', zoneNote: 'Times are site times ({zone}).',
    reasonLength: 'Give a reason of {min} to {max} characters.', denied: 'You cannot do this at this site.',
  },
  nav: { label: 'Permit screens', board: 'Permit board', create: 'New permit', review: 'Program review' },
  statuses: { pending: 'Pending', current: 'Current', expired: 'Past end', cancelled: 'Cancelled', declined: 'Declined' } as Record<string, string>,
  states: {
    pending: 'Pending signatures', current: 'Current', expiring: 'Ending soon', past_end_not_cancelled: 'Past end, not cancelled',
    parent_cancelled_child_open: 'Parent cancelled, this one open',
  } as Record<string, string>,
  board: {
    title: 'Permit board', intro: 'Open permits at the site: pending, current and past their end but not cancelled. Past end first, then least time left.',
    what: 'the permit board', caption: 'Open permits', number: 'Number', permit: 'Permit', subject: 'Subject', supervisor: 'Supervisor', ends: 'Ends',
    left: 'Time left', entrants: 'Entrants', state: 'State', none: 'No open permits', noneBody: 'No permit at this site matches the filter.',
    noSite: 'You have no site to show permits for.', open: 'Open permit {number}', noNumber: '(no number)', more: 'Show more',
    pastBy: '{n} min past end', leftMin: '{n} min', newPermit: 'New permit',
  },
  detail: {
    what: 'the permit', notFound: 'Permit not found', notFoundBody: 'It does not exist or is not at one of your sites.', back: 'Permit board',
    fields: 'Fields', fieldsReadOnly: 'A slot is signed or the permit is closed: the fields no longer change.', save: 'Save draft', saved: 'Draft saved.',
    savedGaps: 'Draft saved. Fields still empty are needed before the first signature.', conflict: 'Someone else changed this permit. Read it again; your entries are kept.',
    duration: 'Duration (minutes)', durationMax: 'At most {max} minutes for this permit.', durationFixed: 'The duration is fixed once the permit is current.',
    entries: 'Entries after signing', entriesCaption: 'Entries made after the permit was signed', entriesNone: 'No entries yet.', entryField: 'Field', entryValue: 'Value',
    tester: 'Tester', enteredBy: 'Entered by', enteredAt: 'Entered', addEntry: 'Add entry', addEntryTitle: 'Add an entry', entryAdded: 'Entry added.',
    testerLabel: 'Tester initials or name', testerHint: 'Up to 40 characters.', testerMax: 'Keep the tester to 1 to 40 characters.', valueRequired: 'Enter a value.',
    slots: 'Signatures', slotsCaption: 'Signer slots', slot: 'Slot', meaning: 'Meaning', role: 'Role', signer: 'Signed by', signedAt: 'Signed', sign: 'Sign',
    signName: 'Sign slot {n}: {meaning}', signWhat: 'permit slot {n}', signed: 'Slot {n} signed.', required: 'Required', notSigned: 'Not signed',
    fixFields: 'Complete the fields marked below before signing.', neededToSign: 'Needed before signing.', neededToCancel: 'Needed before cancelling.',
    links: 'Links', linksCaption: 'Links of this permit', linksNone: 'No links.', linkKind: 'Kind', target: 'Target', since: 'Since', ended: 'Ended',
    children: 'Permits that depend on this one', childrenNone: 'No linked permit depends on this one.', print: 'Print', cancelPermit: 'Cancel permit',
    cancelled: 'Permit {number} cancelled.', issued: 'Issued', expires: 'Ends', cancelledAt: 'Cancelled', cancelReason: 'Cancel reason', version: 'Version {n}',
    hardStop: 'Work does not start without this permit current.', workOrder: 'Work order', subject: 'Subject', durationLine: 'Duration {n} minutes',
    personNone: 'Choose...',
  },
  cancel: {
    title: 'Cancel permit {number}', intro: 'Cancelling ends the permit. Enter what was found; anything entered here is kept with the permit.',
    reason: 'Reason for cancelling', reasonRequired: 'Give the reason for cancelling the permit.', reasonMax: 'Keep the reason to 500 characters.',
    atCancel: 'Entries at cancel', problems: 'Problems noted', children: 'Linked permits', childrenIntro: 'Each open permit that depends on this one is cancelled or kept.',
    childCancel: 'Cancel it too', childKeep: 'Keep it open', childDecision: 'Decision for {number}', childRequired: 'Choose cancel or keep for {number}.',
    override: 'Reason for cancelling as a permit administrator', overrideIntro: 'You do not hold the role this permit names for cancelling. A permit administrator gives a reason.',
    overrideRequired: 'Give the reason you cancel as a permit administrator.', notAllowed: 'Only the role this permit names, or a permit administrator, can cancel it.',
    waitNotReached: 'This permit can be closed from {time}; its minimum wait has not passed.', waitAnchorMissing: 'Enter {field} first: the minimum wait runs from it.',
    password: 'Password', code: 'Authenticator code', signNote: 'This permit is cancelled with your signature.', passwordRequired: 'Enter your password.',
    codeInvalid: 'Enter the 6-digit code.', submit: 'Cancel permit', keep: 'Keep permit', loading: 'Reading the permit...', failed: 'The permit was not cancelled',
  },
  create: {
    title: 'New permit', intro: 'A permit on an asset or a location. A draft may be saved with fields still empty; they are needed before the first signature.',
    from: 'Start from', fromTemplate: 'A permit', fromGroup: 'A permit group', group: 'Permit group code', groupHint: 'The asset\'s flag decides which permit of the group applies.',
    templateRequired: 'Choose a permit.', groupRequired: 'Enter the permit group.', noVersion: 'This permit has no published version in force.',
    subjectKind: 'On', asset: 'Asset', location: 'Location', locationId: 'Location', subjectRequired: 'Choose what the permit is on.', number: 'Permit number',
    duration: 'Duration (minutes)', durationHint: 'At most {max} minutes for this permit.', durationRange: 'Enter whole minutes from 1 to {max}.',
    durationNeeded: 'Enter the duration in minutes.', save: 'Save draft', created: 'Permit saved as a draft.', useGroup: 'Create it from group {group}',
    modeByAsset: 'The asset\'s flag decides which of these permits applies.', failed: 'The permit was not saved', locationsNone: 'No locations to choose from.',
  },
  print: {
    title: 'Permit print page', printNow: 'Print', back: 'Back to the permit', qr: 'QR code of this permit', qrFor: 'QR code opening {target}', opens: 'Opens {target}',
    fields: 'Fields', entries: 'Entries after signing', signatures: 'Signatures', none: 'None.', issued: 'Issued: {time}', ends: 'Ends: {time}',
    cancelled: 'Cancelled: {time}', reason: 'Cancel reason: {reason}', hardStop: 'Work does not start without this permit current.', version: 'Version {n}',
  },
  review: {
    title: 'Permit program review', intro: 'Issued permits of templates with a program review: problem permits and permits due by date. A closed review record linking a permit marks it reviewed.',
    what: 'the review list', caption: 'Permits for program review', needsReview: 'Only permits not yet reviewed', permit: 'Permit', subject: 'Subject', issued: 'Issued',
    cancelledBy: 'Cancelled by', problems: 'Problems', because: 'Listed because', reviewedIn: 'Reviewed in', due: 'Review due', none: 'No permits to review',
    noneBody: 'No permit at this site matches the filter.', noSite: 'You have no site to show the review list for.', records: 'Program review records',
    newRecord: 'New program review record', openRecord: 'Open review record', reasons: { problems: 'Problems noted', incident: 'Incident', by_date: 'By date' } as Record<string, string>,
    from: 'Issued from', to: 'Issued to', rangeInvalid: 'The end date is before the start date.',
  },
  panel: { duration: 'Duration (minutes)', durationHint: 'At most {max} minutes for this permit.', durationRange: 'Enter whole minutes from 1 to {max}.' },
};
