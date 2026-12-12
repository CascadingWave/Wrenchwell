// Run 8 R5b MOB-10-AC1 + R8-23 (r5bContract B2): the organization's late-entry margin as downloaded from GET
// /api/v1/mobile/config `lateEntryMarginMinutes` (MobileConfigService, rule workorders.timestamps). Rule DATA, never a
// number of the device's own: null = not downloaded yet, and the capture screens then fall back to R8-23's 5 minutes
// (fail toward more prompting). Fed and persisted by auth/appLock's config refresh at every sign-in.
let margin: number | null = null;

export function setLateMarginMinutes(m: number | null): void {
  margin = typeof m === 'number' && Number.isFinite(m) && m >= 0 ? m : null;
}

export function lateMarginMinutes(): number | null {
  return margin;
}
