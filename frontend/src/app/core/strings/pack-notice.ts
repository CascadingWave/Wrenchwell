/**
 * Run 13 R1 (FLT-08; F4-FLT-08-3; spec R1 section 6): the shared strings of the applicability notice (ww-pack-notice), used by every pack
 * family that ships a notice (Safety, Fleet). Moved here unchanged from core/strings/safety.ts, which re-exports them as saf.notice, so the
 * Safety text stays the same. English only by decision P3; named placeholders filled with fmt(). Imported only by lazy chunks.
 * Wording rule: the product records information and reminds; it never says that a site meets a rule or decides applicability.
 */
export const packNotice = {
  title: 'Applicability notice',
  region: 'Applicability notice of {pack}',
  placeholder: 'This notice text is a placeholder until your organization or counsel supplies it.',
  statements: 'Listed exclusions and statements',
  counsel: 'Counsel to confirm',
  notRead: 'Sections not read', // Run 14 R1 (REF-01): the statements of group not_read
  turnsOn: 'This switch turns on', // Run 14 R1 (REF-01): the notice item's turns_on list
  reference: 'Reference: {citation}',
  confirmLine: 'Notice version {version} effective {date}: confirm',
  confirmed: 'Notice version {version} effective {date} confirmed for this site.',
  confirmNeedsEdit: 'A person with configuration.edit confirms a newer notice version.',
  confirmFailed: 'The notice confirmation was not saved',
  none: 'No applicability notice is in force at this site.',
  pickSite: 'Choose one site in the site switcher to read its applicability notice.',
};

/** Run 13 R1 (FLT-09 AC4; spec R1 section 6): the content status of a pack content version on the Packs and Pack content screens. */
export const packContentStatus = {
  unverified: 'Unverified',
  reason: 'Unverified: {reason}',
  inForce: 'The content in force is unverified.',
};
