/**
 * Run 7 R3 (ONB-R7-6) user-facing strings of Export CSV on the asset list. Lazy: only features/assets imports this file (core/strings/assets
 * is in the menu's start-up bundle and is not changed). English only by decision P3.
 */
export const astR7 = {
  exportCsv: 'Export all (CSV)',
  exportHint: 'Exports everything at the chosen site, retired included. List filters are not applied.',
  exportFailed: 'The export could not be prepared. Try again.',
  exported: 'Download started.',
};

/**
 * Run 12 R4 (SAF-58 to SAF-61, SAF-59-AC3; spec 6: no new screen) user-facing strings of the scan banner, the return-to-service readiness list,
 * idle days, "Initial inspection pending", the idle date of the status dialog and Record alteration. Lazy (F727): only lazy screens import
 * this file; the shared tables core/strings/assets and core/strings/labels are in the start-up bundle and are not changed. Wording records
 * and reminds; it never certifies, and it carries no regulatory number (the tiers and their periods are pack data).
 */
export const astR12 = {
  scan: {
    oosTitle: 'OUT OF SERVICE: {reason}',
    oosSince: 'Out of service since {since}.',
    oosBody: 'A pre-use check of this asset cannot be passed until its return to service is recorded.',
    noReason: 'reason not recorded',
  },
  readiness: {
    title: 'Return to service', loading: 'Checking what the return to service needs...',
    intro: 'What the records show for a return to service of this asset. The list reminds; the return itself is refused while something is missing.',
    idleSince: 'Idle since {date} ({days} days).', idleSinceNoDays: 'Idle since {date}.',
    required: 'Inspections required', present: 'Inspections on record', missing: 'Still missing',
    presentLine: '{tier} inspection, performed {date}', none: 'None',
    confirmations: 'Confirmations', confirmationPassed: 'Confirmed', confirmationOpen: 'Not confirmed yet', missingConfirmations: 'Confirmations still open',
    ready: 'Ready: the records needed for the return to service are present.', notReady: 'Not ready: the items listed as missing must be recorded first.',
    noneRequired: 'No inspection is required for a return to service of this asset.',
    unavailable: 'The return-to-service list could not be loaded. Nothing is shown as ready because it cannot be confirmed.',
    tiers: { initial: 'Initial', frequent: 'Frequent', periodic: 'Periodic' } as Record<string, string>,
  },
  initialPending: 'Initial inspection pending',
  initialPendingBody: 'An initial inspection of this asset is open. The record reminds; it does not block use.',
  idleDate: {
    label: 'Idle since', hint: 'The site-local date the asset became idle. Today unless it became idle earlier; never a later date.',
    future: 'The idle date cannot be in the future.', required: 'Give the date the asset became idle.',
  },
  altered: {
    action: 'Record alteration', title: 'Record an alteration of {asset}', confirm: 'Record alteration',
    intro: 'Records that the asset was altered. An initial inspection follows when the asset class has one; the record reminds and does not block use.',
    on: 'Altered on', onHint: 'Site-local date; never later than today.', note: 'What was altered',
    noteRequired: 'Describe the alteration.', future: 'The alteration date cannot be after today.', done: 'Alteration recorded.',
  },
};

/**
 * Run 15 R7 (FDA-34; spec Pack D R7 4.4): the control type filter of the asset list (attr=control_type:<value>, the value in force today).
 * Lazy like the rest of this file. Shown only where a Food flag is known to the organization.
 */
export const astR15 = {
  controlType: 'Type of control in your plan',
  controlTypes: { process: 'Process', allergen: 'Allergen', sanitation: 'Sanitation', other: 'Other' } as Record<string, string>,
  chipControlType: 'Control type: {value}',
};
