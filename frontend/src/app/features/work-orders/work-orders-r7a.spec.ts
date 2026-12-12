import {
  BULK_OPERATIONS, GENERATED_BADGE, IMPORTED_LABEL, NOT_CLOSED_MARK, NOT_EVALUATED, PLANNED_REQUIRED, PM_LINE, SAVED_VIEWS_LIST_ID,
  brokeInBody, brokeInLabel, bulkAllowed, bulkBody, bulkOffered, bulkSummary, columnsParam, exportUrl, landingRoute, listParams, plannedError, plannedLocked,
  printMark, requestExportUrl, viewFilters, viewState, woDeepLink,
} from './models-r7a';

/**
 * Run 3 R7a frontend helpers (QA, red first; contract F121-F128). Expected exports of features/work-orders/models-r7a.ts (QA proposal, pure
 * functions; the Developer rules at Gate 3). API shapes: backend tests Run3/R7aQa.cs H1-H14.
 *   SAVED_VIEWS_LIST_ID = 'work-orders' (F121: preference key filters.work-orders through ww-saved-filters)
 *   BULK_OPERATIONS = ['assign', 'reprioritize', 'hold', 'release', 'cancel'] (F123; the mockup's "Change due date" is not in spec 7.9 - finding)
 *   NOT_EVALUATED = 'Not evaluated'; NOT_CLOSED_MARK = 'Not closed - working copy'; GENERATED_BADGE = 'Generated';
 *   PM_LINE = 'PM schedule (arrives with the PM module)'; IMPORTED_LABEL contains "Imported" and "unsigned" (WOM-44-AC2);
 *   PLANNED_REQUIRED = 'Choose planned or unplanned work.'
 *   listParams(s: ListState) -> Record<string, string>: H1 query names; blank/undefined/null dropped; booleans 'true'/'false'; columns joined ','
 *     ListState = { q?, status?, typeId?, priorityId?, siteId?, locationId?, assigneeId?, safety?, planned?, generated?, imported?, dueFrom?, dueTo?,
 *       customFieldId?, customValue?, customMin?, customMax?, customFrom?, customTo?, sort?, dir?, columns?: string[], page?: number, pageSize?: number }
 *   exportUrl(s) -> '/api/v1/work-orders/export.csv?' + listParams(s) without page and pageSize (F124: the same query as the list)
 *   requestExportUrl(p: Record<string, string>) -> '/api/v1/requests/export.csv?' + p without page, pageSize and blanks
 *   viewFilters(s) -> Record<string, string> (listParams without page/pageSize: what a saved view stores); viewState(f) -> ListState (inverse:
 *     booleans parsed, columns split; unknown keys ignored)
 *   columnsParam(cols: string[]) -> distinct, in order, joined ','
 *   bulkBody(operation, ids: string[], params: object, clientId) -> { operation, ids, params, clientId }
 *   bulkAllowed(op) -> true only for BULK_OPERATIONS (never close, verify, sign, complete, approve, start, reopen)
 *   bulkSummary(results: { id, outcome, reason? }[]) -> { applied, refused, total, text } with text 'Applied to 3 of 5 work orders' (scr-wom-bulk)
 *   bulkOffered(viewportWidth, canEdit) -> false at phone width (<= 760 px, the shell's phone breakpoint) or without edit (WOM-37-AC5)
 *   woDeepLink(origin, qrCode) -> `${origin}/w/${qrCode}` (one slash; spec 7.10; WOM-39-AC2: nothing else in the text)
 *   landingRoute(v: { id, status }, technician: boolean) -> '/work/:id' for a technician on an open order, else '/work-orders/:id' (Closed,
 *     Cancelled and Declined always open the detail: status first, no execute actions - WOM-39-AC5)
 *   brokeInLabel(v: boolean | null | undefined) -> NOT_EVALUATED | 'Yes' | 'No'; brokeInBody(value, reason, rowVersion) -> { value, reason (trimmed), rowVersion }
 *   plannedError(v: boolean | null) -> PLANNED_REQUIRED when null/undefined (the radio has no default, F128), else ''
 *   plannedLocked(v: { generated?: boolean | null; pmScheduleId?: string | null }) -> true when generated or PM-linked
 *   printMark(status) -> NOT_CLOSED_MARK on an open order; '' for closed, cancelled, declined (F125)
 */
describe('R7a words (F125, F128, WOM-07-AC3, WOM-44-AC2, WOM-45-AC1)', () => {
  it('uses the words of the contract', () => {
    expect(NOT_EVALUATED).toBe('Not evaluated');
    expect(NOT_CLOSED_MARK).toBe('Not closed - working copy');
    expect(GENERATED_BADGE).toBe('Generated');
    expect(PM_LINE).toBe('PM schedule (arrives with the PM module)');
    expect(IMPORTED_LABEL).toMatch(/Imported/);
    expect(IMPORTED_LABEL).toMatch(/unsigned/);
    expect(SAVED_VIEWS_LIST_ID).toBe('work-orders');
  });
});

describe('R7a list query (F122, WOM-37-AC1, WOM-40)', () => {
  it('drops blanks, writes booleans as text and joins the columns', () => {
    const p = listParams({
      q: ' pump ', status: 'in_progress', typeId: '', priorityId: undefined, safety: true, planned: false, generated: null, sort: 'due', dir: 'desc',
      columns: ['number', 'cf-1'], page: 2, pageSize: 25, customFieldId: 'cf-1', customValue: 'CC-210',
    });
    expect(p).toEqual({
      q: 'pump', status: 'in_progress', safety: 'true', planned: 'false', sort: 'due', dir: 'desc', columns: 'number,cf-1', page: '2', pageSize: '25',
      customFieldId: 'cf-1', customValue: 'CC-210',
    });
  });

  it('never sends a custom value without its field', () => {
    expect(listParams({ customValue: 'x' })).toEqual({});
    expect(listParams({ customMin: '3' })).toEqual({});
  });

  it('builds the export link from the same query, without paging (F124)', () => {
    const url = exportUrl({ q: 'pump', status: 'in_progress', sort: 'due', dir: 'desc', page: 3, pageSize: 50, columns: ['number', 'title'] });
    const [path, query] = url.split('?');
    expect(path).toBe('/api/v1/work-orders/export.csv');
    const qp = new URLSearchParams(query);
    expect(qp.get('q')).toBe('pump');
    expect(qp.get('status')).toBe('in_progress');
    expect(qp.get('sort')).toBe('due');
    expect(qp.get('columns')).toBe('number,title');
    expect(qp.has('page')).toBe(false);
    expect(qp.has('pageSize')).toBe(false);
  });

  it('escapes the search text in the export link', () => {
    const qp = new URLSearchParams(exportUrl({ q: 'a&b=c #1' }).split('?')[1]);
    expect(qp.get('q')).toBe('a&b=c #1');
  });

  it('builds the request list export link (WRQ-12-AC4)', () => {
    const url = requestExportUrl({ tab: 'needs_triage', q: 'tap', page: '2', pageSize: '25', siteId: '' });
    const [path, query] = url.split('?');
    expect(path).toBe('/api/v1/requests/export.csv');
    const qp = new URLSearchParams(query);
    expect(qp.get('tab')).toBe('needs_triage');
    expect(qp.get('q')).toBe('tap');
    expect(qp.has('page')).toBe(false);
    expect(qp.has('siteId')).toBe(false);
  });

  it('keeps custom columns distinct and in order', () => {
    expect(columnsParam(['number', 'cf-1', 'number', 'cf-2'])).toBe('number,cf-1,cf-2');
    expect(columnsParam([])).toBe('');
  });
});

describe('R7a saved views (F121, WOM-37-AC1 "reopening My open restores filters and sort")', () => {
  it('stores filters, sort and columns as text and restores the same state', () => {
    const state = { q: 'pump', status: 'in_progress', sort: 'due', dir: 'desc', planned: true, columns: ['number', 'due'], page: 4, pageSize: 50 };
    const f = viewFilters(state);
    expect(Object.values(f).every((v) => typeof v === 'string')).toBe(true);
    expect(f['page']).toBeUndefined();
    const back = viewState(f);
    expect(back.q).toBe('pump');
    expect(back.status).toBe('in_progress');
    expect(back.sort).toBe('due');
    expect(back.dir).toBe('desc');
    expect(back.planned).toBe(true);
    expect(back.columns).toEqual(['number', 'due']);
  });

  it('ignores keys it does not know', () => {
    expect(Object.keys(viewState({ status: 'draft', nonsense: 'x' }))).not.toContain('nonsense');
  });
});

describe('R7a bulk (F123, WOM-37-AC2/AC3/AC5, scr-wom-bulk)', () => {
  it('offers only the contract operations, never close, verify, sign or complete', () => {
    expect([...BULK_OPERATIONS]).toEqual(['assign', 'reprioritize', 'hold', 'release', 'cancel']);
    for (const op of BULK_OPERATIONS) expect(bulkAllowed(op)).toBe(true);
    for (const op of ['close', 'verify', 'sign', 'complete', 'approve', 'start', 'reopen', 'Close', '']) expect(bulkAllowed(op)).toBe(false);
  });

  it('sends one body with the client id', () => {
    expect(bulkBody('reprioritize', ['a', 'b'], { priorityId: 'p1' }, 'c1')).toEqual({ operation: 'reprioritize', ids: ['a', 'b'], params: { priorityId: 'p1' }, clientId: 'c1' });
  });

  it('summarises per-order results as the mockup says', () => {
    const s = bulkSummary([
      { id: '1', outcome: 'applied' }, { id: '2', outcome: 'refused', reason: 'Closed work orders cannot be changed' }, { id: '3', outcome: 'applied' },
      { id: '4', outcome: 'refused', reason: 'Not found' }, { id: '5', outcome: 'applied' },
    ]);
    expect(s.applied).toBe(3);
    expect(s.refused).toBe(2);
    expect(s.total).toBe(5);
    expect(s.text).toBe('Applied to 3 of 5 work orders');
  });

  it('offers no bulk controls on a phone or without edit (WOM-37-AC5)', () => {
    expect(bulkOffered(320, true)).toBe(false);
    expect(bulkOffered(760, true)).toBe(false);
    expect(bulkOffered(1280, true)).toBe(true);
    expect(bulkOffered(1280, false)).toBe(false);
  });
});

describe('R7a QR deep link (F127, WOM-39)', () => {
  it('is the origin plus /w/ plus the opaque code, nothing else (AC2)', () => {
    expect(woDeepLink('https://cmms.example.test', 'abcDEF123_-x')).toBe('https://cmms.example.test/w/abcDEF123_-x');
    expect(woDeepLink('https://cmms.example.test/', 'abcDEF123_-x')).toBe('https://cmms.example.test/w/abcDEF123_-x');
  });

  it('lands a technician on the execute screen of an open order, staff on the detail, and everyone on the detail of a Closed order (AC5)', () => {
    expect(landingRoute({ id: 'W1', status: 'in_progress' }, true)).toBe('/work/W1');
    expect(landingRoute({ id: 'W1', status: 'in_progress' }, false)).toBe('/work-orders/W1');
    for (const status of ['closed', 'cancelled', 'declined']) expect(landingRoute({ id: 'W1', status }, true)).toBe('/work-orders/W1');
  });
});

describe('R7a seams (F128, WOM-07, WOM-45)', () => {
  it('shows Not evaluated for an unknown broke-in value, never No (WOM-07-AC3)', () => {
    expect(brokeInLabel(null)).toBe('Not evaluated');
    expect(brokeInLabel(undefined)).toBe('Not evaluated');
    expect(brokeInLabel(true)).toBe('Yes');
    expect(brokeInLabel(false)).toBe('No');
  });

  it('sends the override with a trimmed reason (WOM-07-AC4)', () => {
    expect(brokeInBody(false, '  Freeze point moved  ', 7)).toEqual({ value: false, reason: 'Freeze point moved', rowVersion: 7 });
  });

  it('requires a planned or unplanned choice on the add form - no default (WOM-07-AC1)', () => {
    expect(plannedError(null)).toBe(PLANNED_REQUIRED);
    expect(plannedError(undefined as unknown as null)).toBe(PLANNED_REQUIRED);
    expect(plannedError(true)).toBe('');
    expect(plannedError(false)).toBe('');
  });

  it('locks the planned choice of a generated or PM-linked order (WOM-07-AC2, WOM-45-AC4)', () => {
    expect(plannedLocked({ generated: true })).toBe(true);
    expect(plannedLocked({ generated: false, pmScheduleId: 'PM1' })).toBe(true);
    expect(plannedLocked({ generated: false, pmScheduleId: null })).toBe(false);
    expect(plannedLocked({})).toBe(false);
  });
});

describe('R7a print (F125, WOM-38-AC1)', () => {
  it('marks an open order as a working copy and never a sealed one', () => {
    for (const status of ['draft', 'approved', 'in_progress', 'on_hold', 'completed']) expect(printMark(status)).toBe(NOT_CLOSED_MARK);
    for (const status of ['closed', 'cancelled', 'declined']) expect(printMark(status)).toBe('');
  });
});
