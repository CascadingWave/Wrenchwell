/**
 * Strings of the Run 3 R7b draft capture (MOB-25, contract F134): the notice after a reload restores a draft captured while
 * typing or when the page went away, and the connection banner's text where such a form is on the page. The idle-timeout notice
 * (en.common.draftRestored) is unchanged; and MOB-25-AC1's Retry. Imported only by lazily loaded code (the restore directive and
 * S2 feature screens), so none of it is in the initial bundle.
 */
export const drf = {
  restored: 'Draft restored',
  /** F135: the connection banner's text on a page with a form that keeps the draft (the form carries it, so it stays out of the initial bundle). */
  kept: 'You are offline - changes will be kept here and sent when you reconnect',
  /** MOB-25-AC1: the button that sends a save whose answer never arrived again (same body, same client operation id). */
  retry: 'Retry',
};
