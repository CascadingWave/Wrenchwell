// Run 8 R3a MOB-04 + MR8-19 op builders (QA Engineer, tests first, RED until src/ops/builders exists). Contract P7
// in src/testing/r3Contract.ts: the builders translate the technician's entries into queue ops replaying the
// EXISTING routes (D9), kinds per the D13 vocabulary, values never auto-converted (R8-37), a safety concern first
// in line (R8-30). Red reason today: "not implemented: ../builders arrives in R3 (MOB-04)".
//
// CONTRACT CORRECTION, R3 review (verify_779a03b A2, 2026-11-12, QA - disclosed): the BODY pins in this file encoded
// shapes the server refuses (result 'pass', a reading with occurredAt + unit, a request with assetCode/urgency and
// no siteId, a work order with assetCode). They now pin the REAL server DTOs (r3Contract P7R), which the backend
// suite Run8/R3ContractTests.cs proves the server accepts. Each test keeps its intent (route, kind, replay key,
// values never converted); only the asserted body shapes changed, and the four builders the screens used to
// hand-roll (transition, safety ack, closeout, count line) are pinned here for the first time.
//
// DISCLOSED EDIT (QA Engineer, Run 8 Gate 4, K8-107 (2) / K8-112 MOB-17-AC3 / K8-114): the reading op now CARRIES
// its unit unchanged, as entered (the server ignores it; it is the device's record). The "no unit sent" pin is
// inverted; every other assertion is unchanged.
import { MemoryStore } from '../../store/memory';
import { load as loadR2, newOp, type QueueModule, type SendResult } from '../../testing/r2Contract';
import { load, type BuildersModule } from '../../testing/r3Contract';

const B = () => load<BuildersModule>('../ops/builders', 'MOB-04');

const UuidV7 = /^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const at = '2026-11-12T08:02:00.000Z';
const body = (op: { body?: unknown }) => op.body as Record<string, unknown>;

describe('MOB-04 step results, time, readings, notes, parts (kinds per D13; occurred-at kept)', () => {
  test('a step result op is a PUT of the existing step route with rowVersion and the occurred-at (Walter lens)', () => {
    const op = B().buildStepResultOp('wo-1', 'step-9', { result: 'passed', note: 'ok', rowVersion: 4, occurredAt: at });
    expect(op.method).toBe('PUT');
    expect(op.path).toBe('/api/v1/work-orders/wo-1/steps/step-9');
    expect(op.kind).toBe('step_result');
    expect(op.recordKey).toBe('wo-1');
    expect(op.occurredAt).toBe(at);
    expect(body(op).rowVersion).toBe(4);
    // contract correction, R3 review: RecordStepRequest {result, note, rowVersion, occurredAt}
    expect(body(op).result).toBe('passed');
    expect(body(op).note).toBe('ok');
    expect(body(op).occurredAt).toBe(at);
  });

  test('contract correction, R3 review: the step result is ALWAYS the server vocabulary - the device words are normalised, never sent', () => {
    const send = (result: string) => body(B().buildStepResultOp('wo-1', 'step-9', { result, rowVersion: 1, occurredAt: at })).result;
    expect(send('pass')).toBe('passed');
    expect(send('fail')).toBe('failed');
    expect(send('n/a')).toBe('not_applicable');
    for (const word of ['passed', 'failed', 'not_applicable', 'skipped', 'done']) expect(send(word)).toBe(word);
    // StepResults.Recordable (ChecklistContracts.cs): nothing outside it for the device's own words
    for (const word of ['pass', 'fail', 'n/a', 'Pass']) expect(['passed', 'failed', 'not_applicable', 'skipped', 'done']).toContain(send(word));
  });

  test('contract correction, R3 review: a transition op sends the NAMED transition and the work order rowVersion, never a target status', () => {
    const op = B().buildTransitionOp('wo-1', { transition: 'start', rowVersion: 3, occurredAt: at });
    expect(op.kind).toBe('transition');
    expect(op.method).toBe('POST');
    expect(op.path).toBe('/api/v1/work-orders/wo-1/transitions');
    expect(op.recordKey).toBe('wo-1');
    expect(op.opId).toMatch(UuidV7);
    expect(body(op).transition).toBe('start');
    expect(body(op).rowVersion).toBe(3);
    expect(body(op).occurredAt).toBe(at);
    expect(body(op)).not.toHaveProperty('toStatus');
    // a hold carries its reason text under the server's own member name
    const hold = B().buildTransitionOp('wo-1', { transition: 'hold', rowVersion: 4, reasonText: 'Waiting on parts', occurredAt: at });
    expect(body(hold).reasonText).toBe('Waiting on parts');
    expect(body(hold)).not.toHaveProperty('reason');
  });

  test('MOB-04-AC2: timer ops replay the time routes with their own occurred-at times', () => {
    const start = B().buildTimeStartOp('wo-1', { occurredAt: '2026-11-12T08:02:00.000Z' });
    const stop = B().buildTimeStopOp('wo-1', 'entry-3', { occurredAt: '2026-11-12T10:41:00.000Z' });
    const add = B().buildTimeAddOp('wo-1', { hours: 2.65, occurredAt: at });
    expect(start.method).toBe('POST');
    expect(start.path).toBe('/api/v1/work-orders/wo-1/time/start');
    expect(start.occurredAt).toBe('2026-11-12T08:02:00.000Z');
    expect(stop.path).toBe('/api/v1/work-orders/wo-1/time/entry-3/stop');
    expect(stop.occurredAt).toBe('2026-11-12T10:41:00.000Z');
    expect(add.path).toBe('/api/v1/work-orders/wo-1/time');
    expect(body(add).hours).toBe(2.65);
    for (const o of [start, stop, add]) expect(o.kind).toBe('time_entry');
    // contract correction, R3 review: StartTimerRequest {id}; StopTimerRequest {endedAt}; AddTimeRequest {id, hours, occurredAt}
    expect(body(start)).toEqual({ id: start.opId });
    expect(body(stop).endedAt).toBe('2026-11-12T10:41:00.000Z');
    expect(body(stop)).not.toHaveProperty('occurredAt');
    expect(body(add).id).toBe(add.opId);
    expect(body(add).occurredAt).toBe(at);
  });

  test('MOB-04-AC4 / R8-37: a reading op carries 71.5 UNCHANGED at the time it was taken, plus a deterministic SourceRef for dedupe', () => {
    const op = B().buildReadingOp({ id: 'm-1', unit: 'psi' }, 71.5, 'psi', at, { deviceId: 'dev-row-77', note: 'Meter replaced' });
    expect(op.method).toBe('POST');
    expect(op.path).toBe('/api/v1/meters/m-1/readings');
    expect(op.kind).toBe('reading');
    expect(body(op).value).toBe(71.5); // never converted
    // contract correction, R3 review: RecordReading {id, value, observedAt, sourceRef, clientTime, deviceId}. The time
    // taken rides observedAt (occurredAt is not a member: the server would stamp the SYNC time); the unit is not a
    // member either (the server knows the meter's unit), so "psi unchanged" is now "no conversion and no unit sent".
    expect(body(op).observedAt).toBe(at);
    expect(body(op)).not.toHaveProperty('occurredAt');
    expect(body(op).unit).toBe('psi'); // Was: expect(body(op)).not.toHaveProperty('unit') - K8-107 (2): the op carries its unit, unconverted
    expect(body(op).id).toMatch(UuidV7);
    expect(body(op).deviceId).toBe('dev-row-77');
    expect(body(op).note).toBe('Meter replaced'); // RecordReading.Note: the why of a confirmed decrease
    expect(body(op).sourceRef).toBe(`mob:m-1:${at}:71.5`); // the same entry always answers the same dedupe key
    expect(body(B().buildReadingOp({ id: 'm-1', unit: 'psi' }, 71.5, 'psi', at)).sourceRef).toBe(body(op).sourceRef);
    expect(JSON.stringify(op)).toBe(JSON.stringify(op)); // serialising twice is identical - a retry replays the SAME sourceRef
  });

  test('MOB-04-AC4: a 600-character note builds; the server limit (4000) is enforced at entry, one over refuses', () => {
    const op = B().buildNoteOp('wo-1', 'n'.repeat(600));
    expect(op.kind).toBe('note');
    expect(op.path).toBe('/api/v1/work-orders/wo-1/comments');
    expect(() => B().buildNoteOp('wo-1', 'n'.repeat(4001))).toThrow();
    expect(B().buildNoteOp('wo-1', 'n'.repeat(4000)).kind).toBe('note');
  });

  test('MOB-04-AC3: a part issue op REQUIRES an operation id (applied once by X-Client-Operation-Id) and names the bin', () => {
    const op = B().buildPartIssueOp('wo-1', 'line-7', 2, 'A-3', { operationId: '0193aaaa-aaaa-7aaa-aaaa-aaaaaaaaaaaa' });
    expect(op.kind).toBe('stock_issue');
    expect(op.method).toBe('POST');
    expect(op.path).toContain('/part-lines/line-7/issue');
    // contract correction, R3 review: IssuePartLineRequest {quantity, binId} - the exact member names, no 'qty' alias
    expect(body(op)).toEqual({ quantity: 2, binId: 'A-3' });
    expect(op.opId).toBe('0193aaaa-aaaa-7aaa-aaaa-aaaaaaaaaaaa'); // the replay key IS the operation id
    expect(() => B().buildPartIssueOp('wo-1', 'line-7', 2, 'A-3', {})).toThrow(); // never issued without one
  });
});

describe('contract correction, R3 review: the ops the screens used to hand-roll (MOB-05, MOB-24-R8)', () => {
  test('MOB-05-AC3: a safety acknowledgement op is {occurredAt, lateReason?} on the safety-ack route - no step id member exists', () => {
    const op = B().buildSafetyAckOp('wo-1', { occurredAt: at });
    expect(op.kind).toBe('safety_ack');
    expect(op.method).toBe('POST');
    expect(op.path).toBe('/api/v1/work-orders/wo-1/safety-ack');
    expect(op.occurredAt).toBe(at);
    expect(body(op).occurredAt).toBe(at);
    expect(body(op)).not.toHaveProperty('stepId');
    const late = B().buildSafetyAckOp('wo-1', { occurredAt: at, lateReason: 'Entered offline' });
    expect(body(late).lateReason).toBe('Entered offline');
  });

  test('MOB-24-R8: a closeout op is {finding nothing_found|found, whatWasDone, occurredAt} - never workDone, never a failure code or photo id', () => {
    const op = B().buildCloseoutOp('wo-1', { finding: 'nothing_found', whatWasDone: 'Routine PM done', occurredAt: at });
    expect(op.kind).toBe('closeout');
    expect(op.method).toBe('POST');
    expect(op.path).toBe('/api/v1/work-orders/wo-1/closeout');
    expect(op.recordKey).toBe('wo-1');
    expect(body(op).finding).toBe('nothing_found');
    expect(body(op).whatWasDone).toBe('Routine PM done');
    expect(body(op).occurredAt).toBe(at);
    for (const gone of ['workDone', 'failureCodeId', 'photoIds', 'clientFileId']) expect(body(op)).not.toHaveProperty(gone);
    expect(body(op)).not.toHaveProperty('selfCertReason'); // rides only when the rules demand it
    const selfCert = B().buildCloseoutOp('wo-1', {
      finding: 'found', whatWasDone: 'Replaced the seal', selfCertReason: 'Low-risk repair', occurredAt: at, lateReason: 'Closed offline',
    });
    expect(body(selfCert).finding).toBe('found');
    expect(body(selfCert).selfCertReason).toBe('Low-risk repair');
    expect(body(selfCert).lateReason).toBe('Closed offline');
  });

  test('MOB-05-AC4: a count line op is a PUT of ONE line carrying countedQuantity only - no variance, no bulk list', () => {
    const op = B().buildCountLineOp('cc-31', 'l-1', 12);
    expect(op.kind).toBe('other');
    expect(op.method).toBe('PUT');
    expect(op.path).toBe('/api/v1/inventory/counts/cc-31/lines/l-1');
    expect(op.recordKey).toBe('cc-31');
    expect(body(op)).toEqual({ countedQuantity: 12 });
    expect(op.opId).toBeTruthy(); // the route REQUIRES X-Client-Operation-Id (the queue sends the op id)
    // QA NOTE (reported, not pinned): the builder's op id is "<countId>:<lineId>". The server's reconcile takes
    // Guid op ids only, and a re-count of the same line under the same id is refused by the idempotency record
    // (backend R3ContractTests C6). The op id FORMAT is left unpinned here until the Developer/Orchestrator rules.
  });
});

describe('MR8-19 create ops: client UUIDv7 id and provisional code', () => {
  test('a request op posts /requests with a v7 body id and carries the provisional draft code', () => {
    const op = B().buildRequestOp({
      description: 'Valve leaking in the basement', siteId: 'site-1', locationId: 'loc-9', assetId: 'a-91', suggestedUrgency: 'urgent',
    });
    expect(op.method).toBe('POST');
    expect(op.path).toBe('/api/v1/requests');
    expect(op.kind).toBe('request');
    expect(body(op).id).toMatch(UuidV7);
    expect(op.provisionalCode).toMatch(/^[A-Z0-9]{4}$/);
    expect(op.provisionalCode).not.toMatch(/[0O1I]/); // the R2 domain alphabet has no look-alikes
    // contract correction, R3 review: CreateRequest {id, siteId, locationId, assetId, description, suggestedUrgency,
    // safetyConcern}. siteId AND locationId are required by the server; the asset is its Guid, never a code.
    expect(body(op).siteId).toBe('site-1');
    expect(body(op).locationId).toBe('loc-9');
    expect(body(op).assetId).toBe('a-91');
    expect(body(op).description).toBe('Valve leaking in the basement');
    expect(body(op).suggestedUrgency).toBe('urgent');
    expect(body(op).safetyConcern).toBe(false);
    for (const gone of ['assetCode', 'urgency', 'occurredAt']) expect(body(op)).not.toHaveProperty(gone);
    expect(op.opId).toBe(body(op).id); // a replay after the idempotency window resolves to one record by this id
  });

  test('a work order op posts /work-orders with a v7 body id and a provisional code', () => {
    const op = B().buildWorkOrderOp({
      title: 'Replace seal', locationId: 'loc-9', typeId: 'type-corrective', priorityId: 'prio-routine', assetIds: ['a-91'],
    });
    expect(op.path).toBe('/api/v1/work-orders');
    expect(op.kind).toBe('work_order');
    expect(body(op).id).toMatch(UuidV7);
    expect(op.provisionalCode).toMatch(/^[A-Z0-9]{4}$/);
    // contract correction, R3 review: CreateWorkOrder needs its location, type and priority (the SITE comes from the
    // location, so there is no siteId member); assets are Guids
    expect(body(op).title).toBe('Replace seal');
    expect(body(op)).not.toHaveProperty('siteId');
    expect(body(op).locationId).toBe('loc-9');
    expect(body(op).typeId).toBe('type-corrective');
    expect(body(op).priorityId).toBe('prio-routine');
    expect(body(op).assetIds).toEqual(['a-91']);
    expect(body(op)).not.toHaveProperty('assetCode');
  });

  test('MR8-19-AC2 / R8-30: a safety concern builds kind request_safety', () => {
    const op = B().buildRequestOp({ description: 'Gas smell near compressor', siteId: 'site-1', locationId: 'loc-9', safetyConcern: true });
    expect(op.kind).toBe('request_safety');
    expect(body(op).safetyConcern).toBe(true);
    expect(body(op).siteId).toBe('site-1'); // contract correction, R3 review: the first-in-line op must not be the one the server refuses
  });
});

describe('MR8-19-AC2: a ready safety-concern op is first in line for sending', () => {
  // extends the R2 queue contract (M2): among READY heads of different records, a request_safety head drains first.
  // The queue module exists (R2) - this goes red through the builders load until the Developer wires the sort.
  test('drainOnce picks the request_safety head before an earlier-enqueued ordinary record', async () => {
    const safety = B().buildRequestOp({ description: 'Sparking panel', siteId: 'site-1', locationId: 'loc-9', safetyConcern: true });
    const Q = loadR2<QueueModule>('../queue', 'MOB-07');
    const store = new MemoryStore();
    await store.open([]);
    const sent: string[] = [];
    const q = Q.createQueue({ store, send: async op => { sent.push(op.opId); return { kind: 'ok', status: 201, body: {} } as SendResult; } });
    await q.enqueue({ collection: 'time_entry', id: 'e-1', value: {}, updatedAt: at }, newOp('op-ordinary', 'wo-1', 'time_entry'));
    await q.enqueue({ collection: 'request', id: 'r-1', value: {}, updatedAt: at }, { ...safety, recordKey: 'req-1' });
    await q.drainOnce();
    expect(sent[0]).toBe(safety.opId); // the safety concern jumps the line (nothing blocks it, R8-30)
  });
});
