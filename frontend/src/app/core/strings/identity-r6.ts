/**
 * Run 14 R6 (REF-59 to REF-63; spec R6 section 9): the strings of the qualification status dialog and history, and of the person
 * certification badge. Plain words: a badge names what is on record, never a claim (no "certified", no "compliant").
 */
export const idnR6 = {
  status: {
    suspendTitle: 'Suspend {type}', reinstateTitle: 'Reinstate {type}',
    suspendIntro: 'The qualification is not held from the effective day on; records of work on or after that day show it suspended. The history keeps every change.',
    reinstateIntro: 'The qualification is held again from the effective day on. The suspension stays in the history.',
    effectiveOn: 'Effective from', effectiveHint: 'The first day it applies, from the start of that day (not later than today).',
    reason: 'Reason', required: 'Required', save: 'Save', cancel: 'Cancel', suspend: 'Suspend', reinstate: 'Reinstate', statusHistory: 'Status history',
    reasonRequired: 'Give a reason of 10 to 500 characters.', refused: 'The change was not saved.',
  },
  history: {
    title: 'Status history of {type}', change: 'Change', statusCol: 'Status', number: 'Number', effective: 'Effective from', recorded: 'Recorded', reason: 'Reason',
    enteredLater: 'entered later', reconstructed: 'reconstructed from earlier records', none: 'No status history.', loading: 'Loading the status history', dash: '-',
    kinds: { added: 'Added', updated: 'Updated', suspended: 'Suspended', reinstated: 'Reinstated', revoked: 'Revoked', backfilled: 'Added (before history)' } as Record<string, string>,
    statuses: { valid: 'Valid', suspended: 'Suspended', revoked: 'Revoked' } as Record<string, string>,
  },
  badge: {
    none: 'No certification', suspended: 'Suspended', revoked: 'Revoked', expired: 'Expired', apprentice: 'Apprentice', unknown: 'Not known',
    title: 'Certification on record {date}', label: 'Certification: {text}',
  },
  stampForm: { supervisor: 'Supervising technician', none: 'None named' },
  stamp: {
    chips: 'Qualification as at that day', saved: 'Saved. {text}', listed: 'Listed for review.',
    flags: {
      no_certification: 'No active certification on record for this person', certification_suspended: 'The certification on record was suspended that day',
      certification_revoked: 'The certification on record was revoked that day', certification_expired: 'The certification on record had expired that day',
      type_mismatch: 'The certification type on record does not match this appliance', apprentice_no_supervisor: 'Apprentice work with no supervisor named',
      supervisor_not_certified: 'The supervisor named has no active certification on record', supervisor_is_performer: 'The supervisor named is the same person',
      performer_external: 'Performed by a contractor (their own stated details kept)', stamp_unavailable: 'The qualification record could not be read; saved anyway',
      stamp_basis_current: 'Stamped from the record as it was then (before history)',
    } as Record<string, string>,
  },
};
