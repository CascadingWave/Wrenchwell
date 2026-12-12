// Run 8 R5 review fix round (QA Engineer, tests first): the ONE place the fix-round MOBILE contracts are written down
// (the r5Contract.ts / r5bContract.ts precedent). Findings: register K8-82 (verify_c3bc098.md a1-a10 + the keep-mine
// extra, verify_d0850a7.md b1/b8) and K8-83 (MOB-06 reopened: the device never downloaded a file). Suites:
// src/screens-tests/r5fix-*.test.tsx. Not-yet-existing modules load through load() (a NAMED red). expo-file-system and
// expo-sharing are NOT installed at authoring time (K8-83 adds them): the suites mock them VIRTUALLY, so they run red for
// the right reason now and keep working once installed. The Developer rules on any name difference and updates THIS
// file only.
//
// F-b1  BIOMETRIC IS WRITTEN BOTH WAYS (verify_d0850a7 #1). ../app/pin-setup: after setPinAsync answers ok it ALWAYS
//       calls setBiometricEnabledAsync(canOffer && box ticked) - an unticked box, or a phone that cannot offer
//       biometric, writes false (an old '1' never survives a re-enrolment). A refused PIN writes nothing.
//       ../auth/session eraseDeviceKeysAsync also erases 'ww.bio.enabled' and 'ww.config.late_margin_minutes'
//       (OtherDeviceKeys) - MOB-20-AC4 / R8-41: no 'ww.' keystore entry survives a wipe.
// F-b8  NO FUTURE HAND TIME (verify_d0850a7 #8; regulated time record). ../app/wo/[id]/time "Add time by hand": a start
//       OR an end later than now + 2 minutes (the server's clock tolerance) is refused with FutureTimeText and queues
//       nothing. The wording is the server's own refusal (WorkOrderExecutionSupport EntryTimingAsync); scr-mob-time has
//       no future-time state, so no mockup text exists to copy.
// F-a1  A DETAIL-LESS ROW NEVER OVERWRITES (verify_c3bc098 #1/#7). ../sync/pull applyChanges(store, 'work_order', rows):
//       a row whose `detail` is null/absent, over a stored record, MERGES its summary fields over the stored value and
//       KEEPS the stored rowVersion, steps, partLines, closeoutRules (every detail field); it writes NO syncVersion, so a
//       later FULL row with the same stamp still applies.
// F-a2  FETCH WHAT THE MANIFEST NAMES BUT THE DEVICE LACKS (verify_c3bc098 #2). GET /api/v1/mobile/sync/manifest gains
//       (backend QA, SyncManifestView) `assets: string[]` and `counts: string[]` - arrays of ids, beside the existing
//       `workOrders: [{id, rowVersion, ...}]`. QA ASSUMPTION: plain id strings (the backend QA's pin rules; rename HERE).
//       Each runtime pass (../sync/runtime, the running engine): every manifest id of work_order, asset and count that
//       the store does not hold (at the start of the pass, or after the changes pages) is asked with
//       POST /api/v1/mobile/sync/fetch {collection, ids} (at most 200 ids a call) and the answer applied with
//       applyChanges. An id the store already holds is never asked.
// F-a3  MANIFEST REMOVAL FOR ASSETS AND COUNTS (verify_c3bc098 #3): ../sync/pull applyManifest(store, collection, list)
//       accepts the id-string lists as well as [{id}] and the runtime applies it to 'asset' and 'count' each pass - a
//       record no longer named leaves the store (site scope, D28). The queue and ledger are never touched.
// F-a6  A SAFETY CONCERN IN WORK ORDER MODE IS NEVER DROPPED (verify_c3bc098 #6, R8-30). scr-mob-request-new shows NO
//       Safety concern toggle in EITHER mode (mockup states Create / Missing information / Created offline), so the
//       mockup does not decide it; the existing toggle (R3b, MR8-19) stays in both modes. Work order mode + Safety
//       concern on + a valid form: Save queues FIRST buildRequestOp({description, siteId, locationId, assetId?,
//       safetyConcern: true}) (kind 'request_safety', POST /api/v1/requests; siteId = the picked location's siteId,
//       else the resolved asset's) and THEN the buildWorkOrderOp - two ops, request first in queue order.
// F-a8  OFFLINE RELEASE SHOWS THE PRIOR STATUS (verify_c3bc098 #8). The downloaded detail carries priorStatus (server:
//       WorkOrderView.PriorStatus; merged by applyChanges like every detail field). ../app/wo/[id]/status: a queued
//       'release' sets the LOCAL status to value.priorStatus, or 'approved' when absent - never 'in_progress'.
// F-a9  THE HELD DEEP LINK (verify_c3bc098 #9). ../domain/deepLink routeDeepLink/takePendingLink (existing).
//       - ../app/sign-in and ../app/sign-in/mfa: signed_in with a PIN -> router.replace(takePendingLink() ?? '/my-day');
//         signed_in WITHOUT a PIN -> '/pin-setup' and the held link is taken and DROPPED (never opened later).
//       - ../auth/session signOutAsync: once it resolves, takePendingLink() answers null. The wiring must be live when
//         ONLY the session and deepLink modules are loaded (the session seam - every sign-out path passes through it).
//       - ../app/workstation: a badge sign-in (a workstation user switch) opens '/my-day' and DROPS the held link.
// F-K   KEEP MINE USES THE ORDER'S OWN VERSION (verify_c3bc098 extra A). ../app/sync/conflict/[opId] with no stored
//       current fetches /sync/fetch and resubmits items[0].detail.rowVersion ?? items[0].rowVersion - never the K8-71
//       top-level stamp when a detail is present.
// F-M6  MOB-06 FILES ON THE DEVICE (K8-83; ACs 1, 3, 4; R8-22; D27).
//   M1  FILE STORE: a downloaded file is the local-store record collection 'document', id = the file's id (marked
//       document: documentId; job SDS: partAttachmentId; order attachment: the work-order attachment id), value
//       DocumentFile {name, mime, localUri, mb, lastUsedMs}; mb = getInfoAsync(localUri).size / 1 048 576.
//       expo-file-system: downloadAsync(url, localUri, {headers}) / getInfoAsync / deleteAsync (the legacy API - in SDK 58
//       it lives at 'expo-file-system/legacy'; the suites mock BOTH paths with the same functions).
//   M2  RUNTIME DOWNLOAD (each pass, after the changes pages): the manifest's `documents` [{documentId, title}] and `sds`
//       [{partAttachmentId, partId}] plus every stored work order's value.documents [{id, name}] that the store does not
//       already hold as a 'document' with a localUri are downloaded; each download's URL contains the file's id (order
//       attachment: /api/v1/work-orders/<woId>/attachments/<id>/content; part SDS: /api/v1/parts/<partId>/attachments/
//       <id>/content; marked document: the Developer's route - NO document content route exists on disk today, flagged).
//       The limit is GET /api/v1/mobile/config storageLimitMb (500 when not answered). R8-22: when used >= limit the
//       pass downloads nothing more; a file that would cross the limit is deleted again and no record is kept; the pass
//       records limitReached.
//   M3  DOWNLOAD STATE: the record collection 'download_state', id 'horizon', value DownloadState {through: 'YYYY-MM-DD'
//       (manifest asOf date + horizonDays), lastUpdatedAt: ISO (the manifest asOf), horizonDays, mbPerDay?: number,
//       limitReached?: boolean, requestedDays?: number}. QA ASSUMPTION (the Developer names it).
//   M4  ../app/my-day OFFLINE (AC1): shows DownloadedThrough(through, lastUpdatedAt) = "Downloaded through 18 Nov, last
//       updated 07:12" (the date as day + short month; the time HH:MM 24 h, DEVICE local - QA assumption).
//   M5  ../app/settings/download (scr-mob-download): used = the sum of the 'document' records' mb (rounded), limit =
//       config storageLimitMb -> UsedLine "212 of 500 MB used" (the MOCKUP's wording; MOB-06 prose says "Used 212 of 500
//       MB" - the suites accept either, the mockup is the UI source). used >= limit -> the mockup's Storage full state
//       "Storage limit reached" + "Your unsent entries are never removed." (R8-22 says so). "Download more work" runs
//       planDownloadMore({usedMb: real, limitMb, mbPerDay: DownloadState.mbPerDay, days: 7}) and shows its message
//       ("Limit reached: 4 of 7 days added"), stores requestedDays = horizonDays + daysAdded, and evicts nothing that is
//       not a cached 'document' (queue, ledger, photos untouched). Spec note (domain.test.ts, standing): AC3's "needs 60
//       MB" for 7 days fits only 2 days in 20 MB; the observable "4 of 7" holds at 5 MB a day.
//   M6  ../sync/files (NEW) evictAsync(store, needMb): Promise<string[]> - evictionPlan over the 'document' records ONLY
//       (kind 'cached', lastUsedMs, mb): least recently used first until needMb is freed; each evicted file is
//       deleteAsync'd and its record removed; returns the evicted ids. Queue ops, the ledger and every other collection
//       (photos, work orders) are never candidates (AC4).
//   M7  ../app/wo/[id]/doc/[docId] "Open document" hands the local file to expo-sharing shareAsync(localUri, {mimeType})
//       - never Linking.openURL on file:// (Android FileUriExposedException, d0850a7 #3) - and stamps the record's
//       lastUsedMs = now (the LRU clock).
export { load, fn } from './r5Contract';

export const FutureTimeText = 'The time cannot be in the future.';
export const ClockToleranceMs = 2 * 60_000;

export type DocumentFile = { name: string; mime: string; localUri: string; mb: number; lastUsedMs: number };
export type DownloadState = {
  through: string; lastUpdatedAt: string; horizonDays: number; mbPerDay?: number; limitReached?: boolean; requestedDays?: number;
};
export const DownloadStateId = { collection: 'download_state', id: 'horizon' } as const;

export const Mb = 1_048_576;
const MonthShort = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

/** "Downloaded through 18 Nov, last updated 07:12" (MOB-06-AC1). through is a date-only 'YYYY-MM-DD'. */
export function downloadedThrough(through: string, lastUpdatedAt: string): string {
  const [, m, d] = through.split('-').map(Number);
  const at = new Date(lastUpdatedAt);
  const p = (n: number) => String(n).padStart(2, '0');
  return `Downloaded through ${d} ${MonthShort[m - 1]}, last updated ${p(at.getHours())}:${p(at.getMinutes())}`;
}

/** scr-mob-download "212 of 500 MB used" (mockup) or "Used 212 of 500 MB" (MOB-06 prose). */
export const usedLine = (used: number, limit: number): RegExp => new RegExp(`(Used ${used} of ${limit} MB|${used} of ${limit} MB used)`);
export const StorageFullCopy = { title: 'Storage limit reached', never: 'Your unsent entries are never removed.' } as const;

export type FilesModule = { evictAsync(store: unknown, needMb: number): Promise<string[]> };

/** The manifest JSON the fix-round runtime reads (F-a2 + M2). */
export type ManifestBody = {
  asOf: string; horizonDays: number;
  workOrders: { id: string; rowVersion: number }[];
  documents: { documentId: string; title: string | null }[];
  sds: { partAttachmentId: string; partId: string }[];
  assets: string[];
  counts: string[];
};
