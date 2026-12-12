// Run 8 R5b (QA Engineer, tests first): the ONE place the R5b MOBILE contracts are written down (the r5Contract.ts
// precedent). Four R2 Must entries were found partly UNBUILT at R5 grounding (head 413ba3c): MOB-06 AC2, MOB-10 AC1/AC4,
// MOB-19 AC2/AC4 and MOB-25-R8 AC2. The suites are src/screens-tests/r5b-*.test.tsx. Not-yet-existing modules load
// through r5Contract's load() (re-exported here, so the caller-directory resolution still sees the TEST file), which
// turns a missing module into a NAMED red. The Developer rules on any name difference at round time and updates THIS
// file only.
//
// B1  MOB-06-AC2 DOCUMENT VIEWER (scr-mob-wo-detail "Document missing offline", scr-mob-docs). The downloaded work
//     order record carries value.documents: [{id, name, offline}] (metadata always rides the work order; the server
//     half - the detail field - is MR8-13's and is aligned by the Developer). The file itself, when downloaded, is the
//     local-store record collection 'document', id = the document id, value {name, mime, localUri}.
//     - ../app/wo/[id] lists a "Documents" section: one row per document showing its name and, when there is no
//       downloaded file, the mockup's row text "Not downloaded. Connect to load it."; pressing a row pushes
//       '/wo/<woId>/doc/<docId>'.
//     - ../app/wo/[id]/doc/[docId] (NEW, params {id, docId}) - downloaded file -> an element testID 'ww-doc-viewer' and
//       the file name, no "Not downloaded" text; NOT downloaded (no 'document' record, or no localUri) -> the AC text
//       DocMissingText AND the file name (from the work order's documents), never an empty page.
// B2  MOB-10-AC1 + R8-23 LATE ENTRY (scr-mob-time states "Add time" and "Late entry").
//     - ../config/lateMargin (NEW): setLateMarginMinutes(m: number | null) / lateMarginMinutes(): number | null. null =
//       not downloaded yet. Fed from GET /api/v1/mobile/config `lateEntryMarginMinutes` (MobileConfigService
//       LateEntryMarginMinutes; rule workorders.timestamps) - that wiring and its persistence are the Developer's.
//     - ../app/wo/[id]/time shows "Add time by hand"; it opens a form with TextInputs testID 'ww-time-start' and
//       'ww-time-end' (format "YYYY-MM-DD HH:MM", DEVICE local time - QA assumption, see the report), "Save time" and
//       "Cancel". Late = needsLateReason(start, now, lateMarginMinutes() ?? 5) (R8-23: 5-minute fallback before the
//       margin is downloaded). Late -> "Late entry", the banner LateBanner(margin), ONE TextInput testID
//       'ww-late-reason' and "Required."; Save is refused (nothing queued) while the reason is empty or whitespace;
//       with a reason, Save queues ONE buildTimeAddOp: path /api/v1/work-orders/<id>/time, body {hours, occurredAt =
//       start ISO, lateReason = the user's trimmed text (NEVER OfflineLate), id}. Not late -> no reason field.
// B3  MOB-10-AC4 REGULATED RECORD TIMES: ../ui/RecordTimes (NEW) export RecordTimes({recordedAt, occurredAt,
//     enteredBy, timeZone}) renders "Time of record HH:MM (server)" and "Occurred HH:MM as entered by <name>", both in
//     the SITE time zone (24 h). recordedAt null (not received yet) -> no "Time of record" line and nothing labelled
//     "(server)" - the device clock is never shown as the server time. Where a regulated record is opened is wired by
//     the Developer (no device feed of recorded_at exists yet - see the report).
// B4  MOB-19-AC4 BIOMETRIC (expo-local-authentication; scr-mob-unlock "Biometric prompt", scr-mob-pin-setup). ../auth/appLock
//     gains: canOfferBiometricAsync() (hasHardwareAsync && isEnrolledAsync), biometricAvailableAsync() (offerable AND
//     the user turned it on AND a PIN exists), setBiometricEnabledAsync(on), unlockWithBiometricAsync(): UnlockOutcome |
//     {ok:false, reason:'biometric_failed'|'biometric_unavailable', requireOnline:false}. unlockWithBiometricAsync checks
//     the online-required lockout, the 30 s delay, the offline grant and the PIN verifier BEFORE any platform prompt
//     (never a bypass of the PIN-failure counter); it calls authenticateAsync with disableDeviceFallback: true (the phone
//     passcode never stands in for the app PIN); a failed/cancelled prompt changes no PIN counter; success unlocks the
//     app lock and does NOT reset the PIN failure counter.
//     - ../app/unlock: biometricAvailableAsync() true -> "Use your fingerprint or face" + "Use PIN instead", and the
//       platform prompt starts by itself; ok -> replace(takePendingLink() ?? '/my-day'); a failed/cancelled prompt ->
//       the PIN entry ("Enter your PIN", ww-unlock-pin) with a "Use fingerprint" button that prompts again; a locked_out
//       / grant_expired answer -> the existing online-required state, no PIN field. false -> the PIN entry only.
//     - ../app/pin-setup: canOfferBiometricAsync() true -> a checkbox (accessibilityRole 'checkbox', accessibilityState
//       .checked) named "Also allow fingerprint or face"; Save PIN with it checked -> setPinAsync, THEN
//       setBiometricEnabledAsync(true) only when the PIN was accepted; unchecked -> never setBiometricEnabledAsync(true).
// B5  MOB-19-AC2 APP-SWITCHER BLANK: ../app/_layout renders a full-screen cover testID PrivacyCoverId with NO text the
//     moment AppState goes 'inactive' or 'background' (locked or not - the OS snapshot is taken at that moment, before
//     the 120 s lock engages) and removes it on 'active'. OS-level snapshot protection is an owed device check.
// B6  MOB-25-R8-AC2: after Stop (and after Save time) with no network the time screen shows SavedNotSent, stays on the
//     screen (no router push/replace/back) and shows no error.
// B7  MOB-06-AC2 + MOB-10-AC4 SERVER DETAIL ON THE DEVICE (backend pin: backend/tests/.../Run8/R5bDetailFeedTests.cs
//     D1-D4). The work_order changes row's detail gains documents [{id, name}] (id = the work-order attachment id),
//     timeEntries [{id, occurredAt, recordedAt, enteredBy, hours, late, lateReason}] (recordedAt = the SERVER time of
//     record, enteredBy = the display NAME of the person who typed it) and siteTimeZone (IANA, the order's site).
//     - ../sync/pull applyChanges(store, 'work_order', rows) (the existing export): value.documents = detail.documents
//       in the SERVER's order, each with offline = a 'document' record with a non-empty value.localUri exists for that
//       id (the B1 'downloaded' test) at apply time; value.timeEntries and value.siteTimeZone merge unchanged (K8-68 S1).
//     - ../app/wo/[id] renders, for EACH value.timeEntries entry, RecordTimes({recordedAt, occurredAt, enteredBy,
//       timeZone: value.siteTimeZone}) - "Time of record HH:MM (server)" and "Occurred HH:MM as entered by <name>" in
//       the site zone. No timeEntries -> no "Time of record" text.
export { load, fn } from './r5Contract';

export const DocMissingText = 'Not downloaded: connect to load this document';
export const DocRowMissingText = 'Not downloaded. Connect to load it.';
export const DocViewerId = 'ww-doc-viewer';

export type DocMeta = { id: string; name: string; offline: boolean };
export type LateMarginModule = { setLateMarginMinutes(m: number | null): void; lateMarginMinutes(): number | null };
export const LateFallbackMinutes = 5; // R8-23
export const LateBanner = (minutes: number): string =>
  `This time is more than ${minutes} minutes older than now. A reason is saved with it and the entry is marked late.`;
export const TimeIds = { start: 'ww-time-start', end: 'ww-time-end', reason: 'ww-late-reason' } as const;

export type RecordTimesProps = { recordedAt: string | null; occurredAt: string; enteredBy: string; timeZone: string };

export type BiometricOutcome =
  | { ok: true }
  | { ok: false; reason: string; requireOnline: boolean; delayUntilMs?: number };
export type BiometricLockModule = {
  canOfferBiometricAsync(): Promise<boolean>;
  biometricAvailableAsync(): Promise<boolean>;
  setBiometricEnabledAsync(on: boolean): Promise<void>;
  unlockWithBiometricAsync(): Promise<BiometricOutcome>;
};
export const BiometricCopy = {
  prompt: 'Use your fingerprint or face',
  usePin: 'Use PIN instead',
  useFingerprint: 'Use fingerprint',
  enrol: 'Also allow fingerprint or face',
} as const;

export const PrivacyCoverId = 'ww-privacy-cover';
export const SavedNotSent = /Saved on this device, not yet sent/;

/** "YYYY-MM-DD HH:MM" in DEVICE local time (the B2 input format). */
export function localInput(d: Date): string {
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}

/** A Date rounded down to the minute (what the B2 inputs can express). */
export function minuteFloor(ms: number): Date {
  return new Date(Math.floor(ms / 60_000) * 60_000);
}

// ---------------------------------------------------------------- B7 server detail extras
export type ServerDocument = { id: string; name: string };
export type ServerTimeEntry = {
  id: string; occurredAt: string; recordedAt: string; enteredBy: string; hours: number | null; late: boolean; lateReason: string | null;
};
export type DetailExtras = { documents?: ServerDocument[]; timeEntries?: ServerTimeEntry[]; siteTimeZone?: string };

/** A server work_order row (r5Contract S1) whose detail also carries the B7 fields. */
export function withDetailExtras<R extends { detail: object }>(row: R, extras: DetailExtras): R {
  return { ...row, detail: { ...row.detail, ...extras } };
}
