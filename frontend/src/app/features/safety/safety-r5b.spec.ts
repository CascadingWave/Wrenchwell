import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { saf } from '../../core/strings/safety';
import { RvwList } from '../reviews/rvw-list';
import { recordText } from '../reviews/models';
import { safetyRoutes } from './safety.routes';

/**
 * Run 12 R5b fix slice (QA24, red first): the R5 runtime validation defects (dev_scratch\r5\runtime_validation_r5.md) on the lockout detail.
 * R5-D1 / F868 (RS identity): the detail reads its person lists (responsible, handover, notice) from the record-scoped people read
 *   GET /lockout-records/{id}/people -> { items: [{ id, name }] } (active people at the record's site, id and display name only), never from
 *   GET /users (users.view, which a Technician with the Authorized Employee template does not hold). The callers below hold exactly the
 *   Authorized Employee verbs (pack_records view/create/edit/sign) and NO users.view. Cross-org / other-site refusal of that route is backend
 *   (INT Run12 R5bFixTests); the screen side proves the record-scoped route is the one asked (sibling: another record asks its own id).
 * R5-D2 / R5-D3 (phone width): jsdom has no layout engine, so the assertion reads the CSS cascade (the R4c chip approach): the component's own
 *   styles plus the global src/styles/ww.css loaded into the document; rules inside a media query that applies at 320 px count. The cards of the
 *   card grid (direct children of .lk-cards) can shrink below their content's min-content width: either the winning min-width of every card is 0
 *   or the grid's winning grid-template-columns starts with minmax(0, ...). Every table of the detail sits in a .ww-tablewrap whose winning
 *   overflow-x is auto or scroll (the table scrolls inside its own container). For D3 the action buttons (Join the group, Apply device, Accept
 *   the handover) are inside a card that can shrink, and no card or form around them is taken out of the flow (position absolute / fixed /
 *   sticky) or stacked (a z-index), so a neighbouring card cannot sit over them. The live proof of D3 (a tap at 320 px is not intercepted) is
 *   the E2E run12-r5 chain with the known-defect annotation removed - owed after the fix.
 * Observation O-1: the review queue's Record column shows the task's recordLabel (the record's human title) when the API carries it, never the
 *   id fragment (frontend guard; the API side - ReviewTaskView has no recordLabel today - is backend R5bFixTests).
 * Synthetic fixtures; no procedure text. Existing specs are not changed.
 */

const S1 = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ME = 'u-me';
const OTHER = 'u-2';
const THIRD = 'u-3';

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

@Component({ template: '' })
class Blank {}

const NOTICE = {
  packId: 'p1', packCode: 'safety_energy_control', packName: 'Energy control', code: 'energy_control_applicability', version: 1, effectiveFrom: '2026-01-01',
  citation: 'none stated', textStatus: 'placeholder', body: 'Placeholder notice.', statements: [], confirmed: true,
};

const LAYOUT = {
  code: 'lockout_record', name: 'Lockout record (per job)', regulated: true, statuses: [], fields: [],
  layout: {
    layoutVersion: 1,
    entryKinds: [
      { code: 'device', fields: [
        { code: 'code', label: 'Device identifier', kind: 'text', required: true, maxLength: 40 },
        { code: 'device_kind', label: 'Device kind', kind: 'choice', choices: ['lock', 'tag'] },
        { code: 'point_label', label: 'Isolation point', kind: 'text', maxLength: 200 },
        { code: 'energy_type', label: 'Energy type', kind: 'choice', choices: ['electrical', 'pneumatic'] },
      ] },
      { code: 'step', fields: [{ code: 'code', kind: 'choice', choices: ['shutdown', 'isolation', 'verification_of_isolation', 'verification_continues', 'area_inspected'] },
        { code: 'method', kind: 'choice', choices: ['try_start', 'test_instrument', 'other'] }] },
    ],
  },
};

function record(over: Record<string, unknown> = {}) {
  return {
    id: 'r1', status: 'open', siteId: 's1', workOrderId: 'w1', workOrderNumber: 'WO-1042', workOrderStatus: 'in_progress', assetId: 'a1', procedureRevisionId: 'rev1',
    procedureDocumentId: 'doc1', procedureRevisionNo: 3, procedureIdentifier: 'ECP-07', groupMode: true, workDescription: 'Replace the conveyor motor', noProcedureReason: null,
    openedAt: '2026-11-18T13:30:00Z', closedAt: null, sealedRegulated: false, rowVersion: 1, removalByOtherAvailable: false, shiftEndAt: null,
    devices: [], steps: [], notifications: [], participants: [], responsible: [], pendingHandover: null, warnings: [], ...over,
  };
}

/** The record-scoped people read (F868): id and display name only. */
const PEOPLE = { items: [{ id: ME, name: 'Dana Whitfield' }, { id: OTHER, name: 'Sam Ortiz' }, { id: THIRD, name: 'Lee Park' }] };

/** NO '/api/v1/users' here: a request to it stays unanswered and is counted. */
const BASE: Record<string, unknown> = {
  '/api/v1/packs/notices': [NOTICE],
  '/api/v1/pack-records/types': { items: [LAYOUT] },
  '/api/v1/lockout-records/r1/people': PEOPLE,
};

/** The Authorized Employee verbs (S22): no users.view. */
const TECHNICIAN = ['pack_records.view', 'pack_records.create', 'pack_records.edit', 'pack_records.sign'];

async function open(url: string, permissions: string[], answers: Record<string, unknown>) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'safety', children: safetyRoutes }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  const session = TestBed.inject(Session);
  session.me.set({
    user: { id: ME, name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [S1],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  session.siteId.set('s1');
  const table: Record<string, unknown> = { ...BASE, ...answers };
  const gets: TestRequest[] = [];
  const h = await RouterTestingHarness.create();
  const round = async () => {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      gets.push(r);
      r.flush(table[path(r.request)] as object);
    }
    await tick();
    h.detectChanges();
  };
  const settle = async (n = 10) => {
    for (let i = 0; i < n; i++) await round();
  };
  const nav = h.navigateByUrl(url);
  await settle(8);
  await nav;
  await settle(12);
  const el = () => h.routeNativeElement as HTMLElement;
  const post = async (p: string) => {
    await settle(2);
    const [r] = http.match((x) => x.method === 'POST' && path(x) === p);
    return r ?? null;
  };
  const input = (sel: string, v: string) => {
    const x = el().querySelector(sel) as HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;
    x.value = v;
    x.dispatchEvent(new Event(x instanceof HTMLSelectElement ? 'change' : 'input', { bubbles: true }));
  };
  const submit = async (sel: string) => {
    const f = el().querySelector(sel) as HTMLFormElement;
    f.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(2);
  };
  /** Every GET to /api/v1/users made so far (answered or not). */
  const usersAsked = () => gets.filter((r) => path(r.request) === '/api/v1/users').length + http.match((x) => path(x) === '/api/v1/users').length;
  return { h, http, el, gets, settle, post, input, submit, usersAsked };
}

const optionTexts = (sel: HTMLSelectElement | null) => Array.from(sel?.options ?? []).filter((o) => o.value).map((o) => text(o));

// ================================================================================================ R5-D1 / F868

describe('Run 12 R5b: the lockout detail reads its people from the record (R5-D1, F868)', () => {
  it('R5B_D1_GivenTechnicianWithoutUsersView_WhenTheDetailOpens_ThenPeopleComeFromTheRecordRouteAndUsersIsNeverAsked', async () => {
    const o = await open('/safety/lockout/r1', TECHNICIAN, { '/api/v1/lockout-records/r1': record() });
    expect(o.gets.filter((r) => path(r.request) === '/api/v1/lockout-records/r1/people').length, 'GET /lockout-records/r1/people is asked').toBeGreaterThan(0);
    expect(o.usersAsked(), 'GET /users (users.view) is never asked by the lockout detail').toBe(0);
    expect(optionTexts(o.el().querySelector('#lr-user'))).toEqual(['Dana Whitfield', 'Sam Ortiz', 'Lee Park']);
  });

  it('R5B_D1_GivenTechnician_WhenNamingTheResponsiblePerson_ThenThePickedPersonIsPosted', async () => {
    const o = await open('/safety/lockout/r1', TECHNICIAN, { '/api/v1/lockout-records/r1': record() });
    o.input('#lr-user', OTHER);
    await o.submit('form[data-ww-form="lockout-responsible"]');
    const p = await o.post('/api/v1/lockout-records/r1/responsible');
    expect(p, 'the responsible form posts').not.toBeNull();
    expect(p!.request.body).toEqual({ role: 'responsible', userId: OTHER, reason: null });
  });

  it('R5B_D1_GivenTechnicianIsTheCurrentResponsible_WhenHandingOver_ThenTheOthersAreOfferedAndThePickIsPosted', async () => {
    const o = await open('/safety/lockout/r1', TECHNICIAN, { '/api/v1/lockout-records/r1': record({
      responsible: [{ entryId: 'e5', role: 'responsible', userId: ME, name: 'Dana Whitfield', status: 'current', basis: 'named', namedBy: ME }],
    }) });
    expect(optionTexts(o.el().querySelector('#lh-to')), 'the on-coming person list is the record people minus the caller').toEqual(['Sam Ortiz', 'Lee Park']);
    o.input('#lh-to', THIRD);
    await o.submit('form[data-ww-form="lockout-handover"]');
    const p = await o.post('/api/v1/lockout-records/r1/handover');
    expect(p, 'the handover form posts').not.toBeNull();
    expect(p!.request.body).toEqual({ side: 'offgoing', toUserId: THIRD });
  });

  it('R5B_D1_GivenTechnician_WhenRecordingANotice_ThenThePeopleAreTickableAndNotifiedIdsShowAsNames', async () => {
    const o = await open('/safety/lockout/r1', TECHNICIAN, { '/api/v1/lockout-records/r1': record({
      notifications: [{ id: 'n1', phase: 'before', notifiedUserIds: [THIRD], notifiedNames: [], how: 'in_person', occurredAt: '2026-11-18T13:40:00Z' }],
    }) });
    expect(text(o.el().querySelector(`label[for="ln-p-${OTHER}"]`))).toBe('Sam Ortiz');
    expect(text(o.el()), 'a recorded notice names the person, not the id').toContain('Lee Park');
    o.input('#ln-phase', 'after');
    (o.el().querySelector(`#ln-p-${OTHER}`) as HTMLInputElement).click();
    o.input('#ln-how', 'In person at the line');
    await o.submit('form[data-ww-form="lockout-notice"]');
    const p = await o.post('/api/v1/lockout-records/r1/notifications');
    expect(p, 'the notice form posts').not.toBeNull();
    expect(p!.request.body).toEqual({ phase: 'after', notifiedUserIds: [OTHER], notifiedNames: [], how: 'In person at the line' });
  });

  it('R5B_D1_SIBLING_GivenAnotherRecord_WhenOpened_ThenItsOwnPeopleRouteIsAskedNotTheFirstRecords', async () => {
    const o = await open('/safety/lockout/r2', TECHNICIAN, {
      '/api/v1/lockout-records/r2': record({ id: 'r2' }),
      '/api/v1/lockout-records/r2/people': { items: [{ id: OTHER, name: 'Sam Ortiz' }] },
    });
    const asked = o.gets.map((r) => path(r.request)).filter((p) => p.endsWith('/people'));
    expect(asked.length, 'a people read is asked').toBeGreaterThan(0);
    expect(new Set(asked)).toEqual(new Set(['/api/v1/lockout-records/r2/people']));
    expect(o.usersAsked()).toBe(0);
    expect(optionTexts(o.el().querySelector('#lr-user'))).toEqual(['Sam Ortiz']);
  });
});

// ================================================================================================ R5-D2 / R5-D3 (cascade reading)

type Fs = { readFileSync(p: string, enc: 'utf8'): string; existsSync(p: string): boolean };
const proc = (globalThis as unknown as { process: { cwd(): string; getBuiltinModule(m: string): unknown } }).process;
const fs = proc.getBuiltinModule('node:fs') as Fs;

function wwCss(): string {
  for (const p of [`${proc.cwd()}/src/styles/ww.css`, `${proc.cwd()}/frontend/src/styles/ww.css`]) if (fs.existsSync(p)) return fs.readFileSync(p, 'utf8');
  throw new Error(`src/styles/ww.css not found from ${proc.cwd()}`);
}

function specificity(sel: string): [number, number, number] {
  const s = sel.replace(/::?(before|after|first-line|first-letter|marker|placeholder)\b/g, '');
  const ids = (s.match(/#[\w-]+/g) ?? []).length;
  const classes = (s.match(/\.[\w-]+/g) ?? []).length + (s.match(/\[[^\]]+\]/g) ?? []).length + (s.match(/:(?!:)[\w-]+/g) ?? []).length;
  const types = (s.replace(/\[[^\]]+\]/g, '').match(/(^|[\s>+~])[a-zA-Z][\w-]*/g) ?? []).length;
  return [ids, classes, types];
}

const cmp = (a: [number, number, number], b: [number, number, number]) => a[0] - b[0] || a[1] - b[1] || a[2] - b[2];

/** A media query that applies on a 320 px phone (print and wide-only rules do not). */
function mediaApplies(t: string): boolean {
  if (/print/i.test(t)) return false;
  const min = /min-width:\s*(\d+)px/i.exec(t);
  if (min && Number(min[1]) > 320) return false;
  const max = /max-width:\s*(\d+)px/i.exec(t);
  return !max || Number(max[1]) >= 320;
}

/**
 * The value of <paramref name="prop"/> that wins the cascade for the element (document stylesheets incl. the component's emulated styles, and
 * the inline style). <paramref name="also"/> maps a shorthand to the longhand value it sets (overflow -> overflow-x).
 */
function winning(el: Element, prop: string, also?: { prop: string; pick: (v: string) => string }): string | null {
  type Win = { important: boolean; spec: [number, number, number]; order: number; value: string };
  let best: Win | null = null;
  let order = 0;
  const visit = (rules: CSSRuleList) => {
    for (const rule of Array.from(rules)) {
      order++;
      const mr = rule as CSSMediaRule;
      if (mr.media && mr.cssRules) {
        if (mediaApplies(mr.media.mediaText)) visit(mr.cssRules);
        continue;
      }
      const sr = rule as CSSStyleRule;
      if (!sr.selectorText || !sr.style) continue;
      let value = sr.style.getPropertyValue(prop);
      let important = sr.style.getPropertyPriority(prop) === 'important';
      if (!value && also) {
        const v = sr.style.getPropertyValue(also.prop);
        if (v) {
          value = also.pick(v);
          important = sr.style.getPropertyPriority(also.prop) === 'important';
        }
      }
      if (!value) continue;
      for (const sel of sr.selectorText.split(',').map((x) => x.trim())) {
        if (/::/.test(sel)) continue;
        let hit = false;
        try {
          hit = el.matches(sel);
        } catch {
          hit = false;
        }
        if (!hit) continue;
        const cand: Win = { important, spec: specificity(sel), order, value: value.trim() };
        const b: Win | null = best;
        if (!b || (cand.important !== b.important ? cand.important : cmp(cand.spec, b.spec) > 0 || (cmp(cand.spec, b.spec) === 0 && cand.order >= b.order))) best = cand;
      }
    }
  };
  for (const sheet of Array.from(document.styleSheets)) {
    try {
      visit(sheet.cssRules);
    } catch {
      /* an unreadable sheet is skipped */
    }
  }
  const inline = (el as HTMLElement).style?.getPropertyValue(prop);
  const won = best as Win | null;
  if (inline && !won?.important) return inline.trim();
  return won?.value ?? null;
}

const isZero = (v: string | null) => v !== null && /^0(px|%|rem|em)?$/.test(v);

/** The card grid lets its items shrink: grid-template-columns minmax(0, ...) on .lk-cards, or min-width 0 on the card itself. */
function cardShrinks(card: Element): { minWidth: string | null; columns: string | null; ok: boolean } {
  const grid = card.parentElement as Element;
  const columns = winning(grid, 'grid-template-columns');
  const minWidth = winning(card, 'min-width');
  return { minWidth, columns, ok: isZero(minWidth) || (columns !== null && /^minmax\(\s*0(px)?\s*,/.test(columns)) };
}

const POSITIONED = /^(absolute|fixed|sticky)$/;

describe('Run 12 R5b: the lockout detail fits a phone (R5-D2, R5-D3)', () => {
  let style: HTMLStyleElement | undefined;

  beforeEach(() => {
    style = document.createElement('style');
    style.setAttribute('data-qa', 'ww-css');
    style.textContent = wwCss();
    document.head.appendChild(style);
  });

  afterEach(() => style?.remove());

  const busy = () => record({
    devices: [
      { id: 'd1', deviceId: 'L-1700-NORTH-RUNWAY-HOIST-MAIN', deviceKind: 'lock', pointLabel: 'Main disconnect of the north runway hoist, panel MCC-4 bucket 12', energyType: 'electrical',
        status: 'applied', appliedBy: OTHER, appliedByName: 'Sam Ortiz', appliedAt: '2026-11-18T14:00:00Z', removedBy: null, removedByName: null, removedAt: null, removalByOtherAvailable: false,
        warnings: ['not_authorized_for_procedure'] },
    ],
    steps: [
      { id: 's1', seq: 1, code: 'verification_of_isolation', status: 'done', actorUserId: ME, actorName: 'Dana Whitfield', occurredAt: '2026-11-18T14:10:00Z', method: 'other',
        methodNote: 'Tried the local start, the remote start and the panel start; none moved the hoist', verifiedAt: '2026-11-18T14:09:00Z', outOfOrder: true, reason: null, statusReason: null },
    ],
    participants: [{ entryId: 'p1', userId: OTHER, name: 'Sam Ortiz', crew: 'B', status: 'active', exposed: true }],
    responsible: [{ entryId: 'e5', role: 'responsible', userId: OTHER, name: 'Sam Ortiz', status: 'current', basis: 'named', namedBy: OTHER }],
    pendingHandover: { fromUserId: OTHER, fromName: 'Sam Ortiz', toUserId: ME, toName: 'Dana Whitfield', acknowledgedAt: '2026-11-18T20:00:00Z' },
  });

  it('control: the cascade reader sees the component styles and ww.css (.lk-cards is a grid; .ww-tablewrap scrolls on x)', async () => {
    const o = await open('/safety/lockout/r1', TECHNICIAN, { '/api/v1/lockout-records/r1': busy() });
    const grid = o.el().querySelector('.lk-cards');
    expect(grid, 'the card grid is rendered').not.toBeNull();
    expect(winning(grid!, 'display')).toBe('grid');
    const wrap = o.el().querySelector('.ww-tablewrap');
    expect(wrap).not.toBeNull();
    expect(winning(wrap!, 'overflow-x', { prop: 'overflow', pick: (v) => v.split(/\s+/)[0] })).toMatch(/^(auto|scroll)$/);
  });

  it('control: with a probe rule (.lk-cards > * {min-width:0}, test-local, not the fix) the D2 and D3 checks are satisfiable', async () => {
    const probe = document.createElement('style');
    probe.textContent = '.lk-cards > *{min-width:0}';
    document.head.appendChild(probe);
    try {
      const o = await open('/safety/lockout/r1', TECHNICIAN, { '/api/v1/lockout-records/r1': busy() });
      const cards = Array.from(o.el().querySelectorAll('.lk-cards > *'));
      expect(cards.length).toBeGreaterThanOrEqual(7);
      for (const card of cards) expect(cardShrinks(card).ok).toBe(true);
      for (const card of cards) expect(winning(card, 'position') ?? 'static').not.toMatch(POSITIONED);
      for (const name of [saf.lockout.join, saf.lockout.applyDevice, saf.lockout.accept]) {
        const b = Array.from(o.el().querySelectorAll('button')).find((x) => text(x) === name)!;
        expect(b, name).toBeTruthy();
        for (let x: Element | null = b; x && !x.classList.contains('lk-cards'); x = x.parentElement) expect(winning(x, 'position') ?? 'static').not.toMatch(POSITIONED);
      }
    } finally {
      probe.remove();
    }
  });

  it('R5B_D2_GivenThePhoneWidth_WhenTheDetailShows_ThenEveryCardOfTheGridCanShrinkBelowItsContent', async () => {
    const o = await open('/safety/lockout/r1', TECHNICIAN, { '/api/v1/lockout-records/r1': busy() });
    const cards = Array.from(o.el().querySelectorAll('.lk-cards > *'));
    expect(cards.length, 'links, warnings, steps, devices, notices, participants, responsible, release').toBeGreaterThanOrEqual(7);
    for (const card of cards) {
      const r = cardShrinks(card);
      expect({ card: card.getAttribute('aria-labelledby') ?? card.getAttribute('data-testid') ?? card.tagName, ...r }).toEqual({
        card: card.getAttribute('aria-labelledby') ?? card.getAttribute('data-testid') ?? card.tagName, minWidth: r.minWidth, columns: r.columns, ok: true,
      });
    }
  });

  it('R5B_D2_GivenWideTables_WhenTheDetailShows_ThenEachTableScrollsInsideItsOwnContainerWithNoFixedWidth', async () => {
    const o = await open('/safety/lockout/r1', TECHNICIAN, { '/api/v1/lockout-records/r1': busy() });
    const tables = Array.from(o.el().querySelectorAll('.lk-cards table'));
    expect(tables.length, 'steps, devices and participants tables').toBeGreaterThanOrEqual(3);
    for (const t of tables) {
      const wrap = t.closest('.ww-tablewrap');
      expect(wrap, 'the table is inside a .ww-tablewrap').not.toBeNull();
      expect(wrap!.closest('.lk-cards > *'), 'the wrap is inside a card of the grid').not.toBeNull();
      expect(winning(wrap!, 'overflow-x', { prop: 'overflow', pick: (v) => v.split(/\s+/)[0] })).toMatch(/^(auto|scroll)$/);
      const mw = winning(wrap!, 'min-width');
      expect(mw === null || mw === 'auto' || isZero(mw), `the wrap has no min-width (${mw})`).toBe(true);
      expect(cardShrinks(wrap!.closest('.lk-cards > *')!).ok, 'the card around the wrap can shrink, so the wrap is the scroller').toBe(true);
    }
  });

  it('R5B_D3_GivenThePhoneWidth_WhenJoinApplyAndAcceptShow_ThenTheirCardsShrinkAndNothingAroundThemIsLiftedOutOfTheFlow', async () => {
    const o = await open('/safety/lockout/r1', TECHNICIAN, { '/api/v1/lockout-records/r1': busy() });
    const byText = (t: string) => Array.from(o.el().querySelectorAll('button')).find((b) => text(b) === t) as HTMLButtonElement | undefined;
    const targets: [string, HTMLButtonElement | undefined][] = [
      [saf.lockout.join, byText(saf.lockout.join)], [saf.lockout.applyDevice, byText(saf.lockout.applyDevice)], [saf.lockout.accept, byText(saf.lockout.accept)],
    ];
    for (const [name, b] of targets) {
      expect(b, `${name} is on the screen`).toBeTruthy();
      const card = b!.closest('.lk-cards > *');
      expect(card, `${name} is inside a card of the grid`).not.toBeNull();
      expect({ name, shrinks: cardShrinks(card!).ok }).toEqual({ name, shrinks: true });
      for (let x: Element | null = b!; x && x !== card!.parentElement; x = x.parentElement) {
        expect({ name, el: x.className || x.tagName, position: winning(x, 'position') ?? 'static' }).toEqual({ name, el: x.className || x.tagName, position: expect.not.stringMatching(POSITIONED) });
      }
    }
    for (const card of Array.from(o.el().querySelectorAll('.lk-cards > *'))) {
      const z = winning(card, 'z-index');
      expect({ card: card.getAttribute('aria-labelledby'), z: z ?? 'auto', position: winning(card, 'position') ?? 'static' })
        .toEqual({ card: card.getAttribute('aria-labelledby'), z: 'auto', position: expect.not.stringMatching(POSITIONED) });
    }
  });
});

// ================================================================================================ O-1 review queue label

describe('Run 12 R5b: the review queue names the record (observation O-1)', () => {
  const TASK = {
    id: 'k1', templateId: 't1', templateCode: 'lockout_removed_by_other_review', templateName: 'Review of a lockout device removed by another person', siteId: 's1',
    subjectKind: 'pack_record', subjectId: '01a1f1b8-0000-7000-8000-000000000001', batchRef: null, batchItems: null,
    recordLabel: 'Lockout record WO-001042: Replace platen seal', assigneeRoleName: null, state: 'open', late: false, clockId: null, dueLocalDate: null, claimedBy: null,
  };

  it('R5B_O1_GivenAPackRecordTaskWithItsLabel_WhenTheRecordTextIsMade_ThenTheLabelNotTheIdFragment', () => {
    expect(recordText(TASK)).toBe('Lockout record WO-001042: Replace platen seal');
    expect(recordText(TASK)).not.toContain('01a1f1b8');
  });

  it('R5B_O1_GivenTheQueue_WhenTheRemovalTaskIsListed_ThenTheRecordColumnShowsTheRecordTitle', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: '**', component: Blank }])] });
    const http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).me.set({
      user: { id: ME, name: 'Ada Admin', email: 'ada@acme.test' },
      organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
      permissions: ['reviews.view'], sites: [S1],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    } as never);
    const f = TestBed.createComponent(RvwList);
    f.detectChanges();
    for (let i = 0; i < 20; i++) {
      for (const r of http.match((x) => x.method === 'GET' && path(x) === '/api/v1/reviews/tasks')) r.flush({ items: [TASK] });
      await tick();
      f.detectChanges();
    }
    const row = text((f.nativeElement as HTMLElement).querySelector('tbody tr'));
    expect(row).toContain('Lockout record WO-001042: Replace platen seal');
    expect(row).not.toContain('01a1f1b8');
  });
});
