/**
 * User-facing strings of Run 2 Round E: custody of portable assets and tools (AST-30, INV-29). English only by decision
 * P3; whole sentences with named placeholders ({name}), filled with fmt() from core/i18n. Wording from the mockups
 * design/ui-spec/scr-ast-custody-*.html.
 */
export const cus = {
  nav: { custody: 'Custody' },
  common: {
    req: '(required)', opt: '(optional)', dash: '-', cancel: 'Cancel', openCustody: 'Open custody', loading: 'Loading custody...', tryAgain: 'Try again',
    fixFields: 'Fix {count} fields before saving', fixField: 'Fix 1 field before saving', fixBelow: 'Fix the fields marked below.',
    notFoundTitle: 'Not found', notFoundBody: 'It may belong to another organization or no longer be available to you. Nothing further is disclosed.',
    unavailableTitle: 'Custody is unavailable',
    unavailableBody: 'The service did not respond. Values are not shown because they cannot be confirmed. Try again shortly.',
    reference: 'Reference: {ref}.',
    conditionRequired: 'Choose a condition.', conditionPlaceholder: 'Choose a condition', dueRequired: 'Enter the date the item is due back.',
    notes: 'Notes', holder: 'Holder', dueBack: 'Due back', conditionNow: 'Condition now', asset: 'Asset',
    consumables: 'Consumable parts are issued from stock, not checked out.', // INV-29-AC3
    overdueBy: 'Overdue by {days} {unit}', overdue: 'Overdue', day: 'day', days: 'days', out: 'Out', returned: 'Returned', returnedLate: 'Returned late',
    dueSoon: 'Due soon ({when})', today: 'today', tomorrow: 'tomorrow', notYet: '(not yet)',
  },
  // ---------- scr-ast-custody-list ----------
  list: {
    title: 'Custody: who has what', crumb: 'Custody: who has what', intro: 'Portable assets and tools that are checked out now.', checkOut: 'Check out an asset',
    filterLabel: 'Filter custody', show: 'Show', all: 'All out now', dueSoon: 'Due soon', overdue: 'Overdue', mine: 'Mine', clear: 'Clear filter',
    caption: 'Who has what', asset: 'Asset', holder: 'Holder', checkedOut: 'Checked out', dueBack: 'Due back', state: 'State',
    loading: 'Loading custody list...', empty: 'Nothing is checked out',
    emptyBody: 'When someone checks out a portable asset or tool, it appears here with the holder and due-back date.', noResults: 'Nothing matches this filter',
    overdueTitle: '{count} items are overdue', overdueTitleOne: '1 item is overdue', overdueBody: 'Holders and the people who checked them out have been notified.',
    errorTitle: 'The list could not be loaded', unavailableTitle: 'The custody list is unavailable', what: 'custody list',
    noun: 'records', zoneNote: 'Times in the site time zone.', holderUnknown: 'Not shown', tryAgain: 'Try again',
  },
  // ---------- scr-ast-custody-checkout ----------
  checkout: {
    title: 'Check out an asset', crumbAssets: 'Assets', crumbCustody: 'Custody', intro: 'Record who has it and when it is due back.', formLabel: 'Check out an asset',
    holderHint: 'Defaults to you.', holderSelfOnly: 'You can check out for yourself. Checking out for someone else needs custody edit.',
    dueHint: 'Date the item should be returned, in site time ({zone}). Overdue items are flagged and the holder is reminded.',
    conditionHint: 'Chosen from the condition list.',
    submit: 'Check out', saving: 'Checking out...', done: '{asset} checked out to {holder}, due back {due}.',
    alreadyTitle: 'This asset is already checked out', alreadyBody: '{holder} has had {asset} since {since}. Only one holder at a time.',
    alreadyBodyNoName: '{asset} has been out since {since}. Only one holder at a time.', someone: 'Someone',
    notPortableTitle: 'This asset cannot be checked out',
    notPortableBody: 'The class {class} is not marked portable. Portable classes are set on the asset class.',
    unavailableTitle: 'This asset is {status}', unavailableBody: '{asset} cannot be checked out while it is {status}.',
    notSavedTitle: 'Check-out was not saved', deniedTitle: 'You cannot check this out',
    deniedBody: 'You do not have permission to check out assets at this site.',
    needAsset: 'Choose an asset to check out: scan its label or use Check out on the asset page.',
    what: 'check-out', assetLine: '{asset} ({class}, {location})', openAsset: 'Open the asset',
    // Run 12 R4 (SAF-36-AC3, F505, F540): the holder's qualification warning (never a block; the Run 3 acknowledge pattern)
    warnTitle: 'Qualification warning for {holder}',
    warnBody: 'The holder does not hold a current qualification this asset class asks for at check-out. You can check out anyway with a reason; the warning and the reason are recorded.',
    warnReason: 'Reason for checking out anyway', warnConfirm: 'Check out anyway',
    warnMissing: '{holder} holds no {type} record.', warnExpired: "{holder}'s {type} expired on {date}.",
  },
  // ---------- scr-ast-custody-checkin ----------
  checkin: {
    title: 'Check in an asset', intro: 'Record the condition it comes back in.', formLabel: 'Check in an asset',
    asset: 'Asset', holder: 'Holder', checkedOut: 'Checked out', checkedOutValue: '{date}, condition {condition}', dueBack: 'Due back', conditionNow: 'Condition now',
    notes: 'Notes', notesHint: 'Optional. Describe the condition, any damage and what was done.',
    outOfService: 'Also take this item out of service', outOfServiceHint: 'Sets the asset to Out of service with the reason Damaged in use.',
    outOfServiceWhy: 'You need permission to edit assets at this site to take this item out of service. Ask a supervisor.',
    reason: 'Reason', reasonHint: 'You are checking this in for someone else. A reason may be needed; it is recorded in the audit trail.', reasonRequired: 'Give a reason for checking this in for someone else.',
    submit: 'Check in', saving: 'Checking in...', done: '{asset} checked in, condition {condition}.',
    lateTitle: 'This is {days} {unit} late', lateBody: 'Due back was {due}. The late return is recorded; nobody is notified again.',
    notOutTitle: 'This asset is not checked out', notOutBody: 'It was checked in on {when} by {who}.', notOutBodyNoWho: 'It was checked in on {when}.',
    deniedTitle: 'You cannot check this in', deniedBody: 'Only the holder or someone who manages custody can check it in.',
    notSavedTitle: 'Check-in was not saved', noOpenRecord: 'This asset has no open custody record.', what: 'check-in',
  },
  // ---------- custody panel of scr-ast-asset-detail ----------
  panel: {
    tab: 'Custody', heading: 'Custody', current: 'Current holder', checkedOutLine: '{date} by {who}', checkedOut: 'Checked out', dueBack: 'Due back', conditionOut: 'Condition out',
    checkIn: 'Check in', checkOut: 'Check out', changeDue: 'Change due date', available: 'Available', notOut: 'Not checked out.', readOnly: 'Read only for this role',
    historyTitle: 'History', historyCaption: 'Custody history', holder: 'Holder', out: 'Out', back: 'Back', conditionIn: 'Condition in', state: 'State',
    noHistoryTitle: 'No custody history', noHistoryBody: 'This asset has not been checked out.', loading: 'Loading custody...',
    notPortable: 'Custody applies to portable assets. The class {class} is not portable.', unavailableTitle: 'Custody is unavailable',
    overdueTitle: 'Overdue by {days} {unit}', overdueBody: 'Due back {due}.', changeDueTitle: 'Change the due date for {asset}',
    changeDueIntro: 'The new date must be after now and within the allowed period from the original check-out.', newDue: 'New due date', changeDueReason: 'Reason',
    changeDueConfirm: 'Change due date', changeDueRequired: 'Enter the new due date.', changeDueDone: 'Due date changed.',
    what: 'custody',
  },
  // ---------- Out banner and guards on the asset record ----------
  banner: {
    out: 'Checked out to {holder} since {since}, due back {due}', outNoHolder: 'Checked out since {since}, due back {due}', overdueMark: 'Overdue',
    title: 'Out', retireWhy: 'Unavailable: checked out to {holder}.', retireWhyNoHolder: 'Unavailable: checked out.',
  },
  // ---------- asset list ----------
  assetList: { out: 'Out', outOverdue: 'Out, overdue', filter: 'Checked out', chip: 'Checked out only' },
  // ---------- class form ----------
  classForm: {
    portable: 'Portable (can be checked out)', portableHint: 'Assets of a portable class can be checked out to a person and checked in with a condition.',
    openCustodyTitle: 'This class has assets that are checked out', openCustodyBody: 'Check them in first, then clear Portable. Nothing was changed.',
  },
} as const;
