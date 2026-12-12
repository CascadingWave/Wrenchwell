/**
 * User-facing strings of the Run 9 R3 screens (Functional Spec Pack enablement R3 section 6): signature verification and as-signed content,
 * signature slot rules, step-up settings, sign-only accounts, certifications and the pack record slot signing. English only by decision P3;
 * whole sentences with named placeholders ({name}), filled with fmt(). Imported only by lazy chunks, so none of it reaches the initial bundle.
 */
export const sg = {
  common: {
    req: '(required)', opt: '(optional)', cancel: 'Cancel', dash: '—', loading: 'Loading...', saving: 'Saving...', yes: 'Yes', no: 'No',
    failed: 'The action was not completed', notFound: 'Not found', notFoundBody: 'This item cannot be found. It may not exist, or it is outside your sites.',
    reason: 'Reason', reasonRequired: 'Give a reason of at least 3 characters.', slotN: 'Slot {n}',
  },
  results: {
    verified: 'Verified', changed_after_signing: 'Changed after signing', stored_content_altered: 'Stored content altered',
    superseded_stored_only: 'Superseded (stored content checked)', content_not_stored: 'Content not stored',
  } as Record<string, string>,
  verify: {
    crumb: 'Audit trail', title: 'Signature', intro: 'Check that the signed content still matches its hash, and read the content as it was signed.',
    tabVerify: 'Verification', tabAsSigned: 'As signed', verify: 'Verify', verifying: 'Checking...', result: 'Result', hash: 'Hash', hashAlg: 'Algorithm',
    version: 'Record version', signer: 'Signer', meaning: 'Meaning', signedAt: 'Signed at', slot: 'Slot', status: 'Status', field: 'Field', value: 'Value',
    notRun: 'Not checked yet. Verify recomputes the hash of the stored content and compares it with the record now.',
    legacy: 'As-signed content not stored (signed before Run 9).', fields: 'Signed fields', none: 'No fields were signed.', what: 'the signature',
    kindUnknown: 'This kind of signature cannot be shown here.',
  },
  slots: {
    title: 'Signature slots', intro: 'The signature slots of each record type, from the packs switched on. Slots come from the pack; they are read only here.',
    caption: 'Signature slot rules', type: 'Record type', slot: 'Slot', label: 'Label', meaning: 'Meaning', role: 'Signer role', mode: 'Mode', min: 'Minimum signers',
    excluded: 'Excluded sets', override: 'Override allowed', attestation: 'Identity attestation', cap: 'Sign-only cap (days)', none: 'No signature slots',
    noneBody: 'No switched-on pack defines signature slots.', what: 'signature slots', group: 'Group', single: 'Single',
  },
  stepUp: {
    title: 'Step-up settings', intro: 'How often a signer re-enters both factors, per record type. A draft takes effect only once another administrator approves it.',
    caption: 'Step-up settings', type: 'Record type', mode: 'Mode', status: 'Status', from: 'Effective from', reason: 'Reason', by: 'Drafted by', approvedBy: 'Approved by',
    actions: 'Actions', strict: 'Strict (both factors every signing)', session_relaxed: 'Relaxed (one factor after the first signing in a session)',
    draft: 'Draft: another administrator must approve', approved: 'Approved', withdrawn: 'Withdrawn', superseded: 'Superseded',
    newTitle: 'Draft a setting', chooseType: 'Choose a record type', chooseMode: 'Choose a mode', save: 'Save draft', approve: 'Approve', withdraw: 'Withdraw',
    withdrawTitle: 'Withdraw this draft', withdrawIntro: 'The draft stays on the history with your reason; it never takes effect.', none: 'No step-up settings',
    noneBody: 'Every record type uses strict step-up until a setting is approved.', what: 'step-up settings', drafted: 'Draft saved. Another administrator must approve it.',
    approvedNotice: 'Setting approved.', withdrawnNotice: 'Draft withdrawn.', typeRequired: 'Choose a record type.', modeRequired: 'Choose a mode.',
    fromRequired: 'Enter the date it takes effect.',
  },
  signOnly: {
    crumb: 'Users', title: 'Sign-only accounts', intro: 'External people who sign one slot of one record type until their account expires. They never see other screens.',
    caption: 'Sign-only accounts', name: 'Name', email: 'Email', status: 'Status', type: 'Record type', slot: 'Slot', expires: 'Expires at', extended: 'Extensions',
    newAccount: 'New sign-only account', newWhy: 'Creating an account needs users.administer.', none: 'No sign-only accounts', noneBody: 'Sign-only accounts appear here once created.',
    what: 'sign-only accounts', active: 'Active', expired: 'Expired', deactivated: 'Deactivated', newTitle: 'New sign-only account',
    newIntro: 'The account signs only the slot chosen here, until it expires. The expiry is in the site time zone.', chooseType: 'Choose a record type', chooseSlot: 'Choose a slot',
    create: 'Create account', created: 'Account created. Send this one-time link to the person so they can set their password:', open: 'Open the account',
    capHint: 'This slot allows at most {days} days.', nameRequired: 'Enter the name.', emailRequired: 'Enter a valid email address.', typeRequired: 'Choose a record type.',
    slotRequired: 'Choose a slot.', expiresRequired: 'Enter the expiry.', extend: 'Extend', deactivate: 'Deactivate', extendTitle: 'Extend the account',
    extendIntro: 'The new expiry must stay within the slot cap.', newExpiry: 'New expiry', deactivateTitle: 'Deactivate the account',
    deactivateIntro: 'A deactivated account never signs again and is never reactivated.', extendedNotice: 'Expiry extended.', deactivatedNotice: 'Account deactivated.',
    lastReason: 'Last extension reason', deactivatedAt: 'Deactivated at', deactivatedReason: 'Deactivation reason', closedNote: 'An expired or deactivated account is never reactivated.',
    zoneNote: 'Times are in {zone}.',
  },
  cert: {
    crumb: 'Pack records', title: 'Certifications', intro: 'Signed certifications of assets and records. A correction is a new certification; none is edited or deleted.',
    caption: 'Certifications', type: 'Certification type', subjectType: 'Subject type', subject: 'Subject', outcome: 'Outcome', certifier: 'Certifier', at: 'Certified at',
    standing: 'Status', effective: 'Effective', superseded: 'Superseded', reason: 'Reason', newCert: 'New certification', newWhy: 'Certifying needs pack_records.sign.',
    none: 'No certifications', noneBody: 'Certifications appear here once recorded.', what: 'certifications', newTitle: 'New certification',
    newIntro: 'Your signature is recorded with its meaning, the record version and the time.', chooseType: 'Choose a certification type', chooseSubjectType: 'Choose a subject type',
    chooseSubject: 'Choose a subject', asset: 'Asset', pack_record: 'Pack record', password: 'Password', code: 'Authenticator code',
    codeHint: 'Asked when certifications sign at the Part 11 style level.', sign: 'Sign and record', recorded: 'Certification recorded.',
    typeRequired: 'Choose a certification type.', outcomeRequired: 'Choose an outcome.', passwordRequired: 'Enter your password.', signature: 'Signature',
    signer: 'Signer', meaning: 'Meaning', version: 'Record version', hashAlg: 'Algorithm', hash: 'Hash prefix', signedAt: 'Signed at', verifyLink: 'Verify this signature',
    supersedes: 'Supersedes', recordId: 'Record id',
    // Run 9 R4-FIX2 K650 (b): the 422 for a client operation id already used for a different request (an earlier attempt may have been recorded)
    reusedCheck: 'Your earlier attempt may already have been recorded, so nothing new was signed. The list was read again: check the list before you certify again.',
  },
  outcomes: { certified: 'Certified', repair_unnecessary: 'Repair unnecessary', not_certified: 'Not certified' } as Record<string, string>,
  pack: {
    slotsTitle: 'Signature slots', slotsCaption: 'Signature slots of this record',
    // Run 9 R4-FIX3 Z5: the failed slots read
    slotsWhat: 'signature slots', slotsUnavailableTitle: 'Signature slots are unavailable',
    slotsUnavailableBody: 'The service did not respond. Signing is not offered because the slots cannot be confirmed. Try again shortly.', slot: 'Slot', label: 'Label', meaning: 'Meaning', state: 'State', signers: 'Signers',
    note: 'Note', action: 'Action', signSlot: 'Sign slot {n}', open: 'Open', blocked: 'Blocked', signed: 'Signed', complete: 'Complete', pending: 'Pending',
    roster: 'Group acknowledgment', rosterCaption: 'People asked to acknowledge', person: 'Person', at: 'Signed at', dialogTitle: 'Sign slot {n}',
    dialogSlot: 'Slot {n} - {label}', password: 'Password', code: 'Authenticator code', override: 'Override reason', overrideHint: 'The slot allows an override; your reason is kept with the signature.',
    sign: 'Sign', signedNotice: 'Slot {n} signed.',
    // Run 9 R4-FIX2 K650 (b): the 422 for a client operation id already used for a different request (an earlier attempt may have been recorded)
    reusedCheck: 'Your earlier attempt may already have been recorded, so nothing new was signed. The record was read again: check its signatures before you sign again.', passwordRequired: 'Enter your password.', codeRequired: 'Enter the 6-digit code from your authenticator app.',
    overrideRequired: 'Give the reason for the override.', capturedOffline: 'Captured offline at', serverTime: 'Recorded at',
    // Run 13 fix round 2 (A6): the qualification reason box of the slot dialog (FLT-46-AC2), moved here from the component
    qualReason: 'Reason to sign without the qualification', qualReasonRequired: 'Give the reason, in 3 to 1000 characters.',
  },
};
