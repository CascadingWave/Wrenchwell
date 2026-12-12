// Run 8 R5a (QA Engineer, tests first): the ONE place the R5a MOBILE contracts are written down, the r4Contract.ts
// precedent. Tests load each not-yet-existing module through `load()`, which turns a missing module into a NAMED red
// reason ("not implemented: ../app/+native-intent arrives in R5 (MR8-22)") instead of a compile error or a skip; every
// other import error is rethrown untouched. load() resolves a relative path against the CALLING test file's directory
// (the R4b fix). The Developer rules on any name difference at round time and updates THIS file only.
//
// Contract assumptions (grounded on disk; each open question is in the QA report):
// S1  A3 SERVER JSON SHAPE (K8-67 1+2; the backend QA pins the same shape - rename HERE only). Every changes page is
//     GET /api/v1/mobile/sync/changes?collection=<c>[&cursor=] -> { items: Row[], cursor: string } (SyncChangesView).
//     K8-71: the work_order row's TOP-LEVEL rowVersion is a SYNC STAMP (sum of the detail sources' row versions) - the
//       device compares it for idempotent apply; detail.rowVersion is the ORDER's own version and is what the stored
//       value.rowVersion carries (transition and step ops send it). The stamp is kept beside it (name: the Developer's).
//     work_order Row = SyncRecordRow camelCase {id, rowVersion, updatedAt, number, title, status, siteId, dueLocalDate}
//       + `detail` (ADDITIVE): {
//         steps: [{id, title, required, safety, stepType, rowVersion}]      (WorkOrderStepService; Label -> title;
//                safety true ONLY for a step whose type is itself a safety type in ChecklistStepTypes, else false -
//                K8-68 #1; that vocabulary has NO safety type today, so the download never sets it)
//         meters: [{id, name, unit, min, max, lastValue, cumulative}]   (NO decimals - no server source, K8-68 #2)
//         partLines: [{id, part, code, bin, binId, onHand, asOf}]   (K8-68 S2: bin = the display CODE, binId = the
//                GUID the issue route takes; the parts screen SENDS binId and SHOWS bin - a GUID is never shown)
//         allowedTransitions: string[]   (the SERVER's transition CODES - start, hold, release, cancel ... - never statuses)
//         rowVersion: number             (= the row's rowVersion)
//         permitRequired: boolean; permit: {number, validTo, cachedAt?} | null   (the safety panel)
//         closeoutRules: {failureCodeRequired, selfCertReason, whatWasDoneRequired}   (booleans)
//         priority: string; asset: string; location: string   (display NAMES)
//         safety: {acknowledged: boolean, items: [{id, kind, text, required}]}   (K8-70: the ORDER-level safety panel,
//                WorkOrderSafetyView; the checklist shows the items as ONE acknowledgement at the top when items exist
//                and acknowledged is false, and Acknowledge queues the existing buildSafetyAckOp (POST
//                /work-orders/{id}/safety-ack); an empty or acknowledged panel offers nothing; no item text invented)
//       }
//     ALIGNED to backend/tests/.../Run8/R5aFeedTests.cs F1-F3 and register K8-67/K8-68 (Developer coordination).
//     lookup Row = FLAT {id: 'auth_me' | 'signature_settings' | 'wo_lookups', rowVersion, updatedAt, ...fields}
//       (ALIGNED to the backend QA's pin, R5aFeedTests.cs F2): auth_me {permissions: string[]}; signature_settings
//       {part11: boolean, workstation: boolean}; wo_lookups {types, priorities, locations} in the WorkOrderContracts
//       shapes, camelCase: LookupType {valueId, code, label, closeoutLevel}, LookupPriority {valueId, code, label, rank,
//       emergency}, LookupLocation {id, siteId, name, path}. Lookup ids are NAMES (string ids, K8-68 S5).
//     asset Row = {id, rowVersion, updatedAt, code, name, siteId, locationId}   (flat)
//     count Row = {id, rowVersion, updatedAt, code, storeroom, lines: [{id, part, bin}]}   (flat; inventory.count only)
// S2  A3 DEVICE WRITE (K8-68 S1: the wire keeps `detail` NESTED; the apply MERGES detail onto the stored value) (the screens' EXISTING read paths, nothing re-shaped by the screens): ../sync/pull applyChanges(
//     store, collection, rows) (the existing export, extended):
//       work_order -> record id = row.id; record.value carries number/title/status/... AND every detail field at the
//         TOP level (value.steps, value.meters, value.partLines, value.permitRequired, value.permit, value.closeoutRules,
//         value.priority, value.asset, value.location, value.rowVersion) - the R3b screens read them there.
//       lookup -> record id = row.id, record.value carries the flat fields (value.permissions, value.part11 ...).
//       asset, count -> record id = row.id, record.value carries the flat fields.
//     The status screen offers labels for the server's CODES (start -> "Start work", hold -> "On hold"), queues the
//     CODE it was given, and never offers complete/close (whether the map lives in apply or the screen is the
//     Developer's; the test walks the screen).
//     WIRING: the running runtime pulls work_order, lookup, asset AND count each pass (one changes call per collection).
// S3  CLOSEOUT (K8-67 1, MOB-24-R8): the usual result is finding 'nothing_found'. closeoutRules.whatWasDoneRequired
//     true -> a text box testID 'ww-what-was-done' appears BEFORE Send; an empty box queues nothing; the typed text is
//     body.whatWasDone. false -> the body carries NO whatWasDone member. No closeout `template` is served (K8-68 S3);
//     no template or default text ever enters the body ('Routine work completed' and template.defaultWork are gone).
// S4  OFFLINE WORK-ORDER CREATE (MR8-19, K8-39 b discharged): request-new shows a kind choice "Request" | "Work order"
//     (mockup scr-mob-request-new) when lookup auth_me carries work_orders.create; "Work order" shows pickers whose
//     options are the wo_lookups LABELS (types, priorities) and NAMES (locations), pressed by text; the ids sent are
//     the types'/priorities' valueId and the location's id; Save queues buildWorkOrderOp - POST /api/v1/work-orders,
//     kind 'work_order', body {id (= opId, the client id), title (the "What is wrong" text), typeId, priorityId,
//     locationId, assetIds?: [resolved asset id]} and NO siteId (the location carries the site); the draft label shows.
//     The old "will be raised from this request when you are back online" line is gone.
// S5  DEEP LINKS (MR8-22 as narrowed by K8-67 4): ../domain/deepLink
//       routeDeepLink(url, {locked}) -> href string. Allowed: wrenchwell://wo/<uuid> and the path form /wo/<uuid> ->
//       '/wo/<uuid>' (lower-case canonical, NOTHING else carried - no query, no sub-route); wrenchwell://sign-in,
//       wrenchwell://unlock (and their path forms) -> '/sign-in', '/unlock'; the bare root -> '/'. Locked + a work-
//       order link -> NOT the work order (the unlock/entry path, '/unlock' or '/') and the work-order href is HELD;
//       takePendingLink() answers it ONCE (then null). Everything else (non-UUID, ../, unknown path, wipe,
//       settings/device, asset/<uuid> - not on K8-67's list - other schemes, https) -> NotFoundHref, nothing held.
//     ../app/+native-intent redirectSystemPath({path, initial}) delegates with locked = appLock().locked() ||
//       !session.hasAccess(). ../app/unlock: a successful unlock replaces to takePendingLink() ?? '/my-day'.
//     ../app/+not-found renders scr-mob-notfound's copy (NotFoundCopy) and "Go to My day" navigates to /my-day.
// S5b LOCK GUARD (K8-69 8): ../app/_layout's guard sends EVERY route to '/unlock' while the app is locked (appLock().
//     locked() with a session), however it was entered - a deep link, a push tap, a direct web load - checked on
//     route change (usePathname), not only on the AppState/interval ticks; /unlock, /sign-in and /sign-in/mfa are exempt.
// S6  DIAGNOSTICS (MR8-22, R8-51, K8-67 5): ../diag/log keeps <= 200 entries AND <= 1 MB (JSON of diagnostics());
//     the newest entry is always kept. Only allow-listed keys reach an entry; an allowed field whose VALUE is an
//     email, a JWT or a bearer string is not stored as such. ../app/settings/privacy (route /settings/privacy,
//     scr-mob-privacy) shows Location and Camera, a "Share diagnostics" BUTTON that calls react-native
//     Share.share({message}) with the buffer, and NO switch and no crash-report wording; nothing is sent (no client
//     call, no fetch). WIRING: settings/index has a "Privacy" row that pushes '/settings/privacy'.
// S7  MR8-33-AC1: sign-in shows "Passkey" and "Single sign-on" each with "Not available in the app yet"; pressing
//     them does nothing (no sign-in call, no navigation).
import type { StoredRecord } from '../store/types';

function callerDir(): string | null {
  const lines = (new Error().stack ?? '').split('\n').slice(1);
  for (const line of lines) {
    const m = /((?:[A-Za-z]:)?[\\/][^():]*)\.[cm]?[jt]sx?:\d+:\d+/.exec(line);
    if (m === null || /[\\/]testing[\\/]r[45]Contract$/.test(m[1])) continue;
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    return (require('path') as { dirname(p: string): string }).dirname(m[1]);
  }

  return null;
}

export function load<T>(modulePath: string, entry: string): T {
  const dir = modulePath.startsWith('.') ? callerDir() : null;
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const resolved = dir !== null ? (require('path') as { resolve(...p: string[]): string }).resolve(dir, modulePath) : modulePath;
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    return require(resolved) as T;
  } catch (e) {
    const err = e as { code?: string; message?: string };
    if (err.code === 'MODULE_NOT_FOUND' && (String(err.message).includes(`'${resolved}'`) || String(err.message).includes(`'${modulePath}'`))) {
      throw new Error(`not implemented: ${modulePath} arrives in R5 (${entry})`);
    }
    throw e;
  }
}

/** A named red for an export that does not exist yet on an EXISTING module. */
export function fn<T>(mod: unknown, name: string, entry: string): T {
  const f = (mod as Record<string, unknown>)[name];
  if (typeof f !== 'function') throw new Error(`not implemented: ${name} arrives in R5 (${entry})`);
  return f as T;
}

// ---------------------------------------------------------------- S1 server rows
export const A3Collections = ['work_order', 'lookup', 'asset', 'count'] as const;
export const LookupIds = { authMe: 'auth_me', signatureSettings: 'signature_settings', woLookups: 'wo_lookups' } as const;

export type ServerStep = { id: string; title: string; stepType: string; required: boolean; safety: boolean; rowVersion: number };
export type ServerMeter = { id: string; name: string; unit: string; min: number | null; max: number | null; lastValue: number | null; cumulative: boolean };
export type ServerPartLine = { id: string; part: string; code: string; bin: string; binId: string; onHand: number; asOf: string };
export type CloseoutRules = { failureCodeRequired: boolean; selfCertReason: boolean; whatWasDoneRequired: boolean };
export type WorkOrderDetail = {
  steps: ServerStep[];
  meters: ServerMeter[];
  partLines: ServerPartLine[];
  allowedTransitions: string[];
  rowVersion: number;
  permitRequired: boolean;
  permit: { number: string; validTo: string; cachedAt?: string } | null;
  closeoutRules: CloseoutRules;
  priority: string;
  asset: string;
  location: string;
  safety: SafetyPanel;
};
export type SafetyItem = { id: string; kind: string; text: string; required: boolean };
export type SafetyPanel = { acknowledged: boolean; items: SafetyItem[] };
export type ServerWorkOrderRow = {
  id: string; rowVersion: number; updatedAt: string; number: string; title: string; status: string;
  siteId: string; dueLocalDate: string | null; detail: WorkOrderDetail;
};

export const WoId = '0192f3a0-7b2e-7c11-9d4a-5e6f7a8b9c0d';
/** The bin GUID the part-issue route takes (partLines[].binId); never shown on screen. */
export const BinId = '0192f3a0-0000-7000-8000-00000000b1a3';

export function serverWorkOrderRow(o: { id?: string; rowVersion?: number; detail?: Partial<WorkOrderDetail>; status?: string } = {}): ServerWorkOrderRow {
  const rowVersion = o.rowVersion ?? 4;
  return {
    id: o.id ?? WoId,
    rowVersion,
    updatedAt: '2026-11-12T06:58:00.000Z',
    number: 'WO-001284',
    title: 'Transfer pump 2 bearing',
    status: o.status ?? 'scheduled',
    siteId: '0192f3a0-0000-7000-8000-0000000051e1',
    dueLocalDate: '2026-11-12',
    detail: {
      steps: [
        { id: 'st-1', title: 'Lock out pump 2', required: true, safety: false, stepType: 'check', rowVersion: 1 },
        { id: 'st-2', title: 'Check bearing temperature', required: true, safety: false, stepType: 'number', rowVersion: 1 },
        { id: 'st-3', title: 'Supervisor sign-off', required: true, safety: false, stepType: 'signature', rowVersion: 2 },
      ],
      meters: [{ id: 'm-1', name: 'Bearing temperature', unit: 'degC', min: 0, max: 120, lastValue: 61.5, cumulative: false }],
      partLines: [{ id: 'pl-1', part: 'Bearing 6205', code: 'PRT-6205', bin: 'A-03', binId: BinId, onHand: 4, asOf: '2026-11-12T06:30:00.000Z' }],
      allowedTransitions: ['start', 'hold', 'complete'],
      rowVersion,
      permitRequired: false,
      permit: null,
      closeoutRules: { failureCodeRequired: false, selfCertReason: false, whatWasDoneRequired: false },
      priority: 'Emergency',
      asset: 'AST-000142 Transfer pump 2',
      location: 'Boiler house',
      safety: { acknowledged: false, items: [] },
      ...o.detail,
    },
  };
}

export type ServerLookupRow = { id: string; rowVersion: number; updatedAt: string; [field: string]: unknown };
/** A FLAT lookup row (backend pin F2): the lookup's own fields sit beside id/rowVersion/updatedAt. */
export function serverLookupRow(id: string, fields: Record<string, unknown>, rowVersion = 1): ServerLookupRow {
  return { ...fields, id, rowVersion, updatedAt: '2026-11-12T06:58:00.000Z' };
}

export type ServerAssetRow = { id: string; rowVersion: number; updatedAt: string; code: string; name: string; siteId: string; locationId: string };
export function serverAssetRow(id: string, code: string, name: string, siteId: string, locationId: string): ServerAssetRow {
  return { id, rowVersion: 1, updatedAt: '2026-11-12T06:58:00.000Z', code, name, siteId, locationId };
}

export type ServerCountRow = { id: string; rowVersion: number; updatedAt: string; code: string; storeroom: string; lines: { id: string; part: string; bin: string }[] };
export function serverCountRow(id: string): ServerCountRow {
  return {
    id, rowVersion: 1, updatedAt: '2026-11-12T06:58:00.000Z', code: 'CC-000031', storeroom: 'Main stores',
    lines: [{ id: 'cl-1', part: 'Bearing 6205', bin: 'A-03' }, { id: 'cl-2', part: 'V-belt B42', bin: 'B-11' }],
  };
}

/** wo_lookups in the WorkOrderContracts shapes (LookupType / LookupPriority / LookupLocation, camelCase). */
export const WoLookupsValue = {
  types: [
    { valueId: '0192f3a0-0000-7000-8000-0000000000a1', code: 'corrective', label: 'Corrective', closeoutLevel: 'breakdown' },
    { valueId: '0192f3a0-0000-7000-8000-0000000000a2', code: 'inspection', label: 'Inspection', closeoutLevel: null },
  ],
  priorities: [
    { valueId: '0192f3a0-0000-7000-8000-0000000000b1', code: 'low', label: 'Low', rank: 4, emergency: false },
    { valueId: '0192f3a0-0000-7000-8000-0000000000b2', code: 'medium', label: 'Medium', rank: 3, emergency: false },
  ],
  locations: [
    { id: 'loc-9', siteId: 'site-1', name: 'Boiler house', path: 'Northgate Plant / Boiler house' },
    { id: 'loc-12', siteId: 'site-1', name: 'Packing hall', path: 'Northgate Plant / Packing hall' },
  ],
};

/** The record a screen suite seeds when it needs a lookup the way the device stores it (S2). */
export function lookupRecord(id: string, value: unknown): StoredRecord {
  return { collection: 'lookup', id, value, updatedAt: '2026-11-12T06:58:00.000Z' };
}

// ---------------------------------------------------------------- S5 deep links
export type DeepLinkModule = {
  routeDeepLink(url: string, o: { locked: boolean }): string;
  takePendingLink(): string | null;
};
export type NativeIntentModule = {
  redirectSystemPath(o: { path: string; initial: boolean }): string | Promise<string>;
};
/** The href every refused link lands on: an unmatched route renders src/app/+not-found.tsx. */
export const NotFoundHref = '/+not-found';
/** scr-mob-notfound's copy (K8-67 4: the mockup governs; MR8-22-AC1's "Link not supported" wording is amended). */
export const NotFoundCopy = {
  title: 'Not found',
  heading: 'That page is not available to you',
  body: 'The link may be old, or the job is not assigned to you.',
  action: 'Go to My day',
} as const;

// ---------------------------------------------------------------- S6 diagnostics
export const DiagMaxEntries = 200;
export const DiagMaxBytes = 1_048_576;
export type DiagModule = {
  log(event: string, fields?: Record<string, unknown>): void;
  diagnostics(): { at: string; event: string; fields?: Record<string, string | number> }[];
};

// ---------------------------------------------------------------- S7 sign-in honesty label
export const NotAvailableYet = 'Not available in the app yet';
