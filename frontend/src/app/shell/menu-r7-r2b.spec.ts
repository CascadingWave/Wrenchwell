import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { CanActivateFn, Router, UrlTree, provideRouter } from '@angular/router';
import { Session } from '../core/session';
import { schedulingRoutes } from '../features/scheduling/scheduling.routes';
import { MENU, SideMenu } from './menu';
import { Preferences } from './preferences';
import { Toast } from './toast';

/**
 * Run 7 R2b (QA, red first), CO-R7-16 AC10 D2 (Gate 3: the Backlog sibling found at Gate 3 follows the same rule): GET /scheduling/board and
 * GET /scheduling/backlog answer 403 to a holder of scheduling.view alone (EnsureBoardReaderAsync: one of the board verbs create, edit,
 * approve, suspend, administer, move, freeze, availability, generate, export is needed), so the "Schedule board" and "Backlog" menu items and
 * their routes must follow the same rule. MenuItem gains an optional anyOf?: string[] (additive; items without it unchanged).
 * QA assumptions: the item keeps permission 'scheduling.view' and adds anyOf = the board verbs (or carries the board verbs in anyOf alone);
 * the route guard sends a person without a board verb to /denied. Frozen week is not asserted (its API rule is the Developer's check).
 */
@Component({ template: '' })
class Blank {}

const BOARD_VERBS = ['create', 'edit', 'approve', 'suspend', 'administer', 'move', 'freeze', 'availability', 'generate', 'export'].map((v) => `scheduling.${v}`);
const GATED: [string, string][] = [['Schedule board', '/scheduling/board'], ['Backlog', '/scheduling/backlog']];

class FakePreferences {
  readonly store = signal<Record<string, unknown>>({});
  readonly set = vi.fn((key: string, value: unknown) => this.store.update((s) => ({ ...s, [key]: value })));
  readonly load = vi.fn(async () => undefined);
  get<T>(key: string, fallback: T): T {
    const v = this.store()[key];
    return v === undefined ? fallback : (v as T);
  }
}

const settle = async () => { for (let i = 0; i < 6; i++) await new Promise((r) => setTimeout(r, 0)); };

function me(permissions: string[]) {
  return {
    user: { id: 'u-me', name: 'Tess Tech', email: 'tech@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  };
}

const item = (route: string) => MENU.flatMap((g) => g.items).find((i) => i.route === route)!;

describe('MENU, Run 7 R2b D2 (board-verb items)', () => {
  it('CO_R7_16_AC10_GivenTheMenu_WhenRead_ThenBoardAndBacklogCarryAnyOfTheBoardVerbs', () => {
    for (const [label, route] of GATED) {
      const i = item(route) as unknown as { label: string; anyOf?: string[] };
      expect(i.label).toBe(label);
      expect(i.anyOf, `${route} carries anyOf (RED today: the field does not exist)`).toBeTruthy();
      expect([...(i.anyOf ?? [])].sort(), `${route} anyOf = the board verbs of PlanningBoard.BoardVerbs`).toEqual([...BOARD_VERBS].sort());
    }
    // items without anyOf are unchanged (additive field)
    expect((item('/scheduling/pm') as unknown as { anyOf?: string[] }).anyOf).toBeUndefined();
  });
});

describe('SideMenu, Run 7 R2b D2', () => {
  let f: ComponentFixture<SideMenu>;
  let el: HTMLElement;

  async function open(permissions: string[]): Promise<void> {
    const prefs = new FakePreferences();
    prefs.store.set({ 'menu.groups': MENU.map((g) => g.id) });
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: '**', component: Blank }]),
        { provide: Preferences, useValue: prefs }, { provide: Toast, useValue: { show: vi.fn() } }],
    });
    const http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).me.set(me(permissions));
    await TestBed.inject(Router).navigateByUrl('/');
    f = TestBed.createComponent(SideMenu);
    el = f.nativeElement;
    document.body.appendChild(el);
    f.detectChanges();
    for (let i = 0; i < 4; i++) {
      await settle();
      for (const r of http.match((x) => x.url === '/api/v1/me/recents')) r.flush({ items: [] });
      for (const r of http.match((x) => x.url.split('?')[0] === '/api/v1/reports/access')) {
        r.flush({ dashboards: false, catalog: false, draftKpi: false, approveKpi: false, editTargets: false, export: false, viewCosts: 'none' });
      }
      f.detectChanges();
    }
  }

  afterEach(() => el?.remove());
  const links = () => [...el.querySelectorAll('a[href^="/scheduling"]')].map((a) => a.getAttribute('href'));

  it('CO_R7_16_AC10_GivenATechnicianWithViewOnly_WhenRendered_ThenNoBoardAndNoBacklogButMyDay', async () => {
    await open(['scheduling.view', 'work_orders.view']);
    expect(links(), 'My day stays (scheduling.view)').toContain('/scheduling/my-day');
    for (const [, route] of GATED) expect(links(), `${route} hidden for view alone (RED today: shown, then 403)`).not.toContain(route);
  });

  it('CO_R7_16_AC10_GivenAnyBoardVerbHolder_WhenRendered_ThenBoardAndBacklogShown', async () => {
    for (const verb of ['scheduling.move', 'scheduling.export']) {
      TestBed.resetTestingModule();
      await open(['scheduling.view', verb]);
      for (const [, route] of GATED) expect(links(), `${route} for view + ${verb}`).toContain(route);
      el.remove();
    }
  });
});

describe('scheduling routes, Run 7 R2b D2 guard', () => {
  async function guardResult(path: string, permissions: string[]): Promise<boolean | UrlTree> {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: '**', component: Blank }])] });
    TestBed.inject(Session).me.set(me(permissions));
    const route = schedulingRoutes.find((r) => r.path === path)!;
    expect(route, `route ${path}`).toBeTruthy();
    let result: boolean | UrlTree = true;
    for (const g of (route.canActivate ?? []) as CanActivateFn[]) {
      const r = await TestBed.runInInjectionContext(() => g({} as never, { url: `/scheduling/${path}` } as never)) as boolean | UrlTree;
      if (r !== true) { result = r; break; }
    }
    return result;
  }

  for (const path of ['board', 'backlog']) {
    it(`CO_R7_16_AC10_GivenViewOnly_WhenOpening_${path}_ThenDenied`, async () => {
      const r = await guardResult(path, ['scheduling.view', 'work_orders.view']);
      expect(r instanceof UrlTree ? r.toString() : r, `/scheduling/${path} for view alone goes to /denied (RED today: allowed)`).toBe('/denied');
    });

    it(`CO_R7_16_AC10_GivenABoardVerb_WhenOpening_${path}_ThenAllowed`, async () => {
      expect(await guardResult(path, ['scheduling.view', 'scheduling.freeze'])).toBe(true);
    });
  }
});
