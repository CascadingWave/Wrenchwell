// Run 8 R3a (QA Engineer, tests first): the ONE place the R3 PURE-module contracts are written down, the r2Contract.ts
// precedent. Screens are R3b and are NOT contracted here. The tests load each module through `load()`, which turns a
// missing module into a NAMED red reason ("not implemented: ../scan/parse arrives in R3 (MOB-12)") instead of a skip.
// The Developer rules on any name difference at round time and updates THIS file only (the R8Support.cs precedent).
//
// Contract assumptions (each lives here once; QA pins are grounded on disk and flagged in the QA report):
// P1  ../domain/permits    permitStartGate(permit {validTo} | null, nowMs, cachedAtMs) -> {allowed:true} |
//                          {allowed:false, message}; the message STARTS with the exact MOB-05-AC1 wording
//                          "Permit expired or missing: connect to check" and carries the as-of time ("as of <time>",
//                          time text from cachedAtMs - format is the Developer's, the test asserts "as of" + non-empty
//                          remainder). closeoutGate(...) ALWAYS answers {allowed:true} (D25: closing is never blocked;
//                          the server flags permit_expired_offline at apply - server territory, not this module's).
// P2  ../scan/parse        parseScanPayload(raw) -> {kind:'asset'|'part'|'location'|'work_order', code} |
//                          {kind:'unknown'}; caps raw at 2048 chars BEFORE matching, then normalises (trim/uppercase).
//                          Pinned label grammars FROM DISK (no "WW"-prefixed asset shape exists on disk - QA finding):
//                            part      P-<digits>            (InventoryAdmin.cs "Codes P-nnnnnn", resolver prefix P-)
//                            location  B-<digits>            (bin labels, same file, prefix B-)
//                            work order WO-[yyyy-]<digits>   (M029: numbering default prefix "WO-", 6 digits)
//                            asset     <letters><-><digits>  (numbering asset_short_code: "A00042", "CWP-01",
//                                                             mockup scr-mob-scan typed sample "AST-000142")
//                          matched in that order (explicit prefixes before the asset shape). NEVER returns a URL or
//                          anything executable: a URL, oversize junk and a malformed deep link each answer
//                          {kind:'unknown'} (MOB-12-AC2). NOTE the open question in the QA report: printed asset labels
//                          encode "{PublicBaseUrl}/a/<code>" (LabelService.cs) - whether parse extracts that one label
//                          URL form or the scanner layer does is an Orchestrator/Developer call; no test pins it.
//                          createCodeIndex(records {kind, code, id}[]) builds the offline index; resolveOffline(code,
//                          index) -> {kind:'hit', record} | {kind:'not_downloaded'}; codes match case-insensitively
//                          (the server compares upper-cased). debounceScan() -> (code, nowMs) => boolean; a repeat of
//                          the SAME code within 1500 ms answers false (R8-36); a different code is always accepted.
// P3  ../domain/measure    validateReading(value, meter {unit, min?, max?, decimals?, lastValue?, cumulative?}) ->
//                          {ok:true} | {error} | {confirm:'decrease', message}; out-of-range message EXACTLY
//                          "Expected <min> to <max> <unit>" (MOB-17-AC1); a decrease on a cumulative meter answers the
//                          confirm shape with the last value in the message (AC2); more decimals than the meter allows
//                          is an {error}. validateQuantity(value, {wholeOnly}) refuses negatives always and fractions
//                          for whole-only units (AC4). Values are NEVER auto-converted (R8-37).
// P4  ../media/photos      compressionPlan(width, height, bytes) -> {longEdge, quality, targetMaxBytes}: longEdge is
//                          min(1600, the source long edge) (never upscaled - QA pin), quality 0.7, targetMaxBytes
//                          1_572_864 (1.5 MB). canAddPhoto(countOnRecord) -> {allowed:true} | {allowed:false, message
//                          "Up to 10 photos per record"} (the 11th is refused). quotaState(usedBytesToday, quotaMb) ->
//                          {state:'ok'} | {state:'paused', message "Photo upload paused: daily limit"} (D29).
// P5  ../media/uploadQueue createUploadQueue({store?, send, isApplied, quota?, now?}) -> {enqueue(photo {clientFileId,
//                          recordOpId, bytes}), tick(), all()}. tick() STARTS uploads and resolves without awaiting
//                          them (nothing ever blocks or waits on a closeout op); at most 2 in flight; an upload is
//                          eligible ONLY when isApplied(recordOpId) is true; a failed send retries with backoff (QA
//                          pin: not on an immediate re-tick, retried once now has advanced 60 s) under the SAME
//                          clientFileId; all() rows {clientFileId, state waiting|uploading|uploaded|failed, attempts,
//                          originalKept} keep originalKept true until the upload is confirmed; quota() === 'paused'
//                          starts nothing new and discards nothing.
// P6  ../auth/signing      buildDeviceAttestation({deviceId, verifiedAtMs}) -> {method:'device_pin', deviceId,
//                          verifiedAt ISO}; buildSignatureOp({workOrderId, subjectType, subjectId, meaning, signer,
//                          occurredAt, attestation}) -> a queueable op whose serialised form NEVER contains a PIN,
//                          password or credential value (G9); signingGate({part11, online, workstation,
//                          sameUserVerified}) -> 'sign' | 'needs_connection' (part11 && !online, MOB-18-AC3; no op) |
//                          'reauth_required' (workstation mode without THAT user's own verification - a platform
//                          biometric/phone unlock never counts, MOB-18-AC2).
// CONTRACT CORRECTION, R3 review (verify_779a03b A1/A2, 2026-11-12, QA): the P7 and P11 op BODY pins below were
// written by assumption and did not match the server DTOs. They now state the REAL contracts, proven server-side
// by backend Run8/R3ContractTests.cs. Where a line below still shows an older shape, the P7R block wins:
// P7R step result   PUT  .../steps/{step}            {result passed|failed|not_applicable|skipped|done (the builder
//                                                     normalises pass/fail/n/a), value?, note?, rowVersion, occurredAt}
//     transition    POST .../transitions             {transition start|hold|release|cancel|... (NAMED, never a target
//                                                     status), rowVersion (the WO's), reasonText?, occurredAt}  kind transition
//     time          POST .../time/start {id}; .../time/{entryId}/stop {endedAt}; .../time {id, hours, note?, occurredAt, lateReason?}
//     reading       POST /meters/{id}/readings       {id, value, observedAt (NOT occurredAt), sourceRef, note?, clientTime?, deviceId?} - no unit member
//     safety ack    POST .../safety-ack              {occurredAt, lateReason?} - no stepId member                kind safety_ack
//     closeout      POST .../closeout                {finding nothing_found|found, whatWasDone (NOT workDone), selfCertReason?,
//                                                     occurredAt, lateReason?} - never a photo id, never failureCodeId   kind closeout
//     count line    PUT  /inventory/counts/{id}/lines/{lineId}  {countedQuantity}, ONE op per counted line        kind other
//     request       POST /requests                   {id, siteId (REQUIRED), locationId (REQUIRED by the server too),
//                                                     assetId? (the asset record's Guid, never a code), description,
//                                                     suggestedUrgency? (NOT urgency), safetyConcern}  kind request|request_safety
//     work order    POST /work-orders                {id, title, locationId, typeId, priorityId, assetIds?}  kind work_order (no siteId - site comes from the location)
//     signature     POST /signatures                 {id, subjectType 'work_order_step', subjectId = a STEP id, meaning,
//                                                     occurredAt, lateReason, deviceAttestation{method 'device_pin',
//                                                     deviceId = the DEVICE ROW id (session deviceRowIdAsync, NOT the
//                                                     install id), verifiedAt}} - still NO credential anywhere (G9)
//     Seed pins the corrected screen tests add (rename HERE, never silently): asset value {code, name, siteId,
//     locationId} (request-new takes the site, location and the asset Guid = the record id from it); the sign screen
//     signs the work order's step whose stepType is 'signature' (steps[] entries carry stepType) and reads the device
//     row id through ../auth/session deviceRowIdAsync (mocked in the suite).
// P7  ../ops/builders      buildStepResultOp(wo, step, {result, value?, note?, rowVersion, occurredAt}) PUT
//                          /api/v1/work-orders/{wo}/steps/{step} kind step_result; buildTimeStartOp/buildTimeStopOp/
//                          buildTimeAddOp POST .../time/start, .../time/{entryId}/stop, .../time kind time_entry;
//                          buildReadingOp(meter, value, unit, occurredAt) POST /api/v1/meters/{id}/readings kind
//                          reading, body carries value and unit UNCHANGED plus a deterministic sourceRef for dedupe
//                          (MOB-04-AC4); buildNoteOp(wo, text) kind note, refuses > 4000 chars (CommentContracts
//                          BodyMax); buildPartIssueOp(wo, partLine, qty, bin, {operationId}) kind stock_issue, path
//                          .../part-lines/{line}/issue, THROWS without an operationId; buildRequestOp(draft) POST
//                          /api/v1/requests with a client UUIDv7 body id and a provisionalCode (R2 domain alphabet),
//                          kind 'request' - or kind 'request_safety' when draft.safetyConcern (R8-30), and
//                          createQueue's drain picks a ready request_safety head BEFORE other records (MR8-19-AC2);
//                          buildWorkOrderOp(draft) POST /api/v1/work-orders, kind work_order, UUIDv7 id +
//                          provisionalCode. Op kinds use the D13 vocabulary (R8Support A12).
// P8  ../domain/closeoutPlan  threeTapPlan(template {defaultFinding, defaultWork}, rules {failureCodeRequired,
//                          selfCertReason}) -> {steps, why?}: routine = EXACTLY ['closeout','use_usual','send'] (3
//                          taps, R8-32); failureCodeRequired injects 'failure_code' BEFORE 'send' with a non-empty
//                          why text (MOB-24-R8-AC2); selfCertReason injects 'self_cert_reason' BEFORE 'send'.
// P9  ../ui/controls       Button ({title, onPress, variant?}) testID 'ww-button': primary at least 48x48 via
//                          minHeight/minWidth and text >= 16 with scaling never disabled; ListRow ({title, status?})
//                          testID 'ww-list-row': >= 48 high, a status renders as its TEXT word (+ icon), never colour
//                          alone. ../ui/contrast exports contrast(fg, bg) (WCAG relative luminance, '#RRGGBB').
// P10 ../location/policy   oneShotLocation({userAction, request, read}) -> {ok:true, coords} | {ok:false, message}:
//                          without a user action it answers ok:false and NEVER calls request or read (MOB-16-AC1);
//                          a denied permission answers the exact message "Location is off. Pick a site from the list"
//                          and never calls read; granted reads ONCE (one-shot).
import type { NewOp } from './r2Contract';

export function load<T>(modulePath: string, entry: string): T {
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    return require(modulePath) as T;
  } catch (e) {
    const err = e as { code?: string; message?: string };
    if (err.code === 'MODULE_NOT_FOUND' && String(err.message).includes(`'${modulePath}'`)) {
      throw new Error(`not implemented: ${modulePath} arrives in R3 (${entry})`);
    }
    throw e;
  }
}

// ---------------------------------------------------------------- P1 permits
// Run 12 R2c (SAF-52, F534; QA permits-r12.test.ts G1 to G5): the cached permit may carry the server's SyncPermit fields (status, templateCode,
// hardStop, offlineAllowed, offlineStalenessMinutes, syncedAt); the optional fourth argument `online` judges an offline start (false); without
// it the Run 8 rule holds. An allowed answer may carry a warning and reasonRequired (internal permit started offline).
export type PermitsModule = {
  permitStartGate(permit: { validTo: string; status?: string | null; hardStop?: boolean | null; offlineAllowed?: boolean | null;
    offlineStalenessMinutes?: number | null; syncedAt?: string | null; templateCode?: string | null } | null, nowMs: number, cachedAtMs: number, online?: boolean):
    { allowed: true; warning?: string; reasonRequired?: boolean } | { allowed: false; message: string };
  closeoutGate(permit?: { validTo: string } | null, nowMs?: number): { allowed: true };
};

// ---------------------------------------------------------------- P2 scan
export type ScanRecord = { kind: string; code: string; id: string };
export type ScanParse = { kind: 'asset' | 'part' | 'location' | 'work_order'; code: string } | { kind: 'unknown' };
export type ScanModule = {
  parseScanPayload(raw: string): ScanParse;
  createCodeIndex(records: ScanRecord[]): unknown;
  resolveOffline(code: string, index: unknown): { kind: 'hit'; record: ScanRecord } | { kind: 'not_downloaded' };
  debounceScan(windowMs?: number): (code: string, nowMs: number) => boolean;
};

// ---------------------------------------------------------------- P3 measure
export type MeterDef = { unit: string; min?: number; max?: number; decimals?: number; lastValue?: number; cumulative?: boolean };
export type MeasureModule = {
  validateReading(value: number, meter: MeterDef): { ok: true } | { error: string } | { confirm: 'decrease'; message: string };
  validateQuantity(value: number, o: { wholeOnly: boolean }): { ok: true } | { error: string };
};

// ---------------------------------------------------------------- P4/P5 media
export type PhotosModule = {
  compressionPlan(width: number, height: number, bytes: number): { longEdge: number; quality: number; targetMaxBytes: number };
  canAddPhoto(countOnRecord: number): { allowed: true } | { allowed: false; message: string };
  quotaState(usedBytesToday: number, quotaMb: number): { state: 'ok' } | { state: 'paused'; message: string };
};

export type UploadPhoto = { clientFileId: string; recordOpId: string; bytes: number };
export type UploadRow = { clientFileId: string; state: 'waiting' | 'uploading' | 'uploaded' | 'failed'; attempts: number; originalKept: boolean };
export interface UploadQueue {
  enqueue(photo: UploadPhoto): Promise<void>;
  tick(): Promise<void>;
  all(): Promise<UploadRow[]>;
}
export type UploadQueueModule = {
  createUploadQueue(o: {
    store?: unknown;
    send: (photo: UploadPhoto) => Promise<{ kind: 'ok' } | { kind: 'network'; error: string }>;
    isApplied: (recordOpId: string) => boolean;
    quota?: () => 'ok' | 'paused';
    now?: () => number;
  }): UploadQueue;
};

// ---------------------------------------------------------------- P6 signing
export type DeviceAttestation = { method: 'device_pin'; deviceId: string; verifiedAt: string };
export type SigningModule = {
  buildDeviceAttestation(o: { deviceId: string; verifiedAtMs: number }): DeviceAttestation;
  buildSignatureOp(o: {
    workOrderId: string; subjectType: string; subjectId: string; meaning: string; signer: string;
    occurredAt: string; attestation: DeviceAttestation; lateReason?: string; // contract correction, R3 review (finding 4)
  }): NewOp;
  signingGate(o: { part11: boolean; online: boolean; workstation: boolean; sameUserVerified: boolean }): 'sign' | 'needs_connection' | 'reauth_required';
};

// ---------------------------------------------------------------- P7 builders
export type BuildersModule = {
  buildStepResultOp(wo: string, step: string, o: { result: string; value?: number | string; note?: string; rowVersion: number; occurredAt: string }): NewOp;
  buildTimeStartOp(wo: string, o: { occurredAt: string }): NewOp;
  buildTimeStopOp(wo: string, entryId: string, o: { occurredAt: string }): NewOp;
  buildTransitionOp(wo: string, o: { transition: string; rowVersion: number; reasonText?: string; occurredAt: string }): NewOp;
  buildTimeAddOp(wo: string, o: { hours: number; note?: string; occurredAt: string; lateReason?: string }): NewOp;
  buildReadingOp(meter: { id: string; unit: string }, value: number, unit: string, occurredAt: string, o?: { deviceId?: string; note?: string }): NewOp;
  buildSafetyAckOp(wo: string, o: { occurredAt: string; lateReason?: string }): NewOp;
  buildCloseoutOp(wo: string, o: { finding: string; whatWasDone: string; selfCertReason?: string; occurredAt: string; lateReason?: string }): NewOp;
  buildCountLineOp(countId: string, lineId: string, countedQuantity: number): NewOp;
  buildNoteOp(wo: string, text: string): NewOp;
  buildPartIssueOp(wo: string, partLine: string, qty: number, bin: string, o: { operationId?: string }): NewOp;
  // contract correction, R3 review: the drafts carry the server's own members (CreateRequest / CreateWorkOrder)
  buildRequestOp(draft: { description: string; siteId: string; assetId?: string; locationId?: string; suggestedUrgency?: string; safetyConcern?: boolean }): NewOp & { provisionalCode: string };
  buildWorkOrderOp(draft: { title: string; locationId: string; typeId: string; priorityId: string; assetIds?: string[] }): NewOp & { provisionalCode: string };
};

// ---------------------------------------------------------------- P8 closeout plan
export type CloseoutPlanModule = {
  threeTapPlan(template: { defaultFinding: string; defaultWork: string }, rules: { failureCodeRequired: boolean; selfCertReason: boolean }): { steps: string[]; why?: string };
};

// ---------------------------------------------------------------- P9 controls + contrast
export type ContrastModule = { contrast(fg: string, bg: string): number };

// ---------------------------------------------------------------- R3b SCREEN pins (appended 2026-11-12, QA, tests first)
// P11 Screens are expo-router routes under src/app (Developer-FIXED): wo/index.tsx (list), wo/[id].tsx (detail with
//     the action bar), wo/[id]/status.tsx, wo/[id]/checklist.tsx, wo/[id]/time.tsx, wo/[id]/readings.tsx,
//     wo/[id]/notes.tsx, wo/[id]/parts.tsx, wo/[id]/closeout.tsx, wo/[id]/sign.tsx, request-new.tsx, scan.tsx,
//     camera.tsx (jest-testable layer only), countsheet/[id].tsx. Screen tests live OUTSIDE src/app in
//     src/screens-tests (the route scan never sees them), mock expo-router + ../sync/runtime (a REAL MemoryStore
//     world + REAL createQueue, send answers offline) + ../auth/session PARTIALLY (requireActual spread: uuidV7 and
//     the types stay real), and use the R3a modules REAL. STANDING WIRING RULE: every suite asserts at least once
//     that the screen's save path lands a REAL op in the queue (state 'queued', correct kind/path/body) - a called
//     mock is never the proof. Seeded record shapes the tests use (QA pins - rename HERE, never silently):
//       work_order value {number,title,status,priority,asset,location,rowVersion,scheduledAt, steps?,meters?,
//                         partLines?,allowedTransitions?,permitRequired?,permit?{number,validTo,cachedAt},
//                         routine?,template?{defaultFinding,defaultWork},closeoutRules?{failureCodeRequired,selfCertReason,
//                         whatWasDoneRequired}}  (R5a, K8-67/K8-68 S3: whatWasDoneRequired added; NO template is served by
//                         the real feed - a seeded template is a legacy test fixture only, never a source of closeout text)
//       asset      value {code,name}   - the offline code index is built from store.list('asset') via P2 createCodeIndex
//       count sheet collection 'count', value {code, storeroom, lines:[{id,part,bin}]}
//     Ops with no R3a builder, pinned to the D13 vocabulary (MobileSync.cs line 65):
//       transition POST /api/v1/work-orders/{wo}/transitions  kind 'transition'  body {transition, rowVersion, reasonText?,
//                  occurredAt} (contract correction, R3 review: was {toStatus, reason?, occurredAt} - see P7R)
//       closeout   POST /api/v1/work-orders/{wo}/closeout     kind 'closeout'    body NEVER carries a photo id/clientFileId
//       safety ack POST /api/v1/work-orders/{wo}/safety-ack   kind 'safety_ack'  body {occurredAt, ...}
//       cycle count: PUT /api/v1/inventory/counts/{id}/lines/{lineId} body {countedQuantity} ONLY, no 'variance' key,
//       kind 'other' (contract correction, R3 review: the bulk POST .../lines route never existed - see P7R).
//     Wording pins (AC text governs where a mockup differs - SA-4): status queued = "Saved on this device, not yet
//     sent" (WOM-36-AC2); the transition sheet NEVER offers Complete/Work complete (closeout is the route), even when
//     the cached allowedTransitions carries 'completed'; note counter "<n> / 4000"; closeout queued = "Saved on this
//     device"; safety request = EXACTLY "Not sent yet. Phone your supervisor if this is urgent" (MR8-19-AC2);
//     scan unknown = "Not downloaded. Connect to look it up or pick from your list" (MOB-12-AC4); scan hostile =
//     "Not a Wrenchwell label. Type the code or pick from the list" (MOB-12-AC2); part 11 offline = "Needs a
//     connection to sign" (MOB-18-AC3; the mockup's "Connection needed" headline is illustrative).
// P12 Cached permission set (MR8-19): the local store record collection 'lookup', id 'auth_me', value
//     {permissions: string[]} - "Work order" is offered on the create screen only when it holds 'work_orders.create'.
// P13 Sign screen (MOB-18): PIN re-entry goes through ../auth/appLock unlockWithPinAsync (the unlock module);
//     signature settings come from the local store record collection 'lookup', id 'signature_settings', value
//     {part11: boolean, workstation: boolean}; signingGate + buildSignatureOp (P6) are used REAL; the queued op's
//     serialised form NEVER contains the typed PIN or a 'pin' key; workstation mode demands a fresh own-PIN entry
//     PER signature (no second op without a second entry; phone unlock/biometric never offered there).
// P14 ../media/markup (MOB-11, arrives R3b): createMarkup() -> {add(el), undo(), elements(), flatten(base)}.
//     el: {type:'pen', points, colour} | {type:'arrow', from, to, colour} | {type:'label', text, colour}; a label
//     over 80 chars is refused ({ok:false}/throw - the tests accept a refusal, never a silent cut); colours limited
//     to the exported MarkupColours (exactly 3 high-contrast values); undo() removes the LAST element only;
//     flatten({width,height,uri}) answers ONE flattened image descriptor carrying the base size and every element
//     baked in (a single object - never a layer list for the server).
// P15 camera.tsx jest layer (MOB-11): exports addPhotoAsync({uploads, countOnRecord, recordOpId, raw:{width,height,
//     bytes,uri}, manipulate}) -> {refused: string} | {clientFileId: string}: refuses the 11th with P4 canAddPhoto's
//     message; calls manipulate with the P4 compressionPlan numbers (long edge min(1600, source), quality 0.7);
//     enqueues {clientFileId, recordOpId, bytes} into the R3a upload queue (P5) keyed by a FRESH clientFileId; and
//     resolves without awaiting any upload (nothing ever blocks the closeout flow). The screen's upload queue rides
//     the sync world as 'uploads' in tests (QA pin - rename here if the Developer wires it elsewhere).

// ---------------------------------------------------------------- P10 location
export type LocationModule = {
  oneShotLocation(o: {
    userAction: boolean;
    request: () => Promise<'granted' | 'denied'>;
    read: () => Promise<{ latitude: number; longitude: number }>;
  }): Promise<{ ok: true; coords: { latitude: number; longitude: number } } | { ok: false; message: string }>;
};
