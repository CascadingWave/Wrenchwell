import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../../app.routes';
import { Session } from '../../core/session';
import { ACCESS_ADMIN, ACCESS_URL, ADMIN_PERMS, Blank, Opened, SITE, SITE2, buttons, path, pump, seen, settle, step, text } from './reports-spec-kit';
import { HOME_URL, dashboard, tileOf } from './reports-spec-kit-r3';

/**
 * Run 7 R3 (QA qa12, red first): the "First steps" card on Home (scr-rpt-home; ONB-R7-4 AC3 to AC5, AC7). Contract
 * frontend/e2e/run7-r3-contract.md section 9. Shown above BOTH Home branches (role dashboard and card page) only when the person holds
 * imports.administer on all sites (Session.canOnAllSites); otherwise no request to GET /onboarding/first-steps. The card: h2 "First
 * steps", "<n> of 9 done", an ordered list of the nine steps in server order, each with a state chip (Done / To do / Blocked), a link to
 * the server's link, and "Needs <needs>" (no link) when blocked. All done: no card. A failed read fails quietly inside the card ("First
 * steps could not be loaded." and "Try again"), with no alert and Home unchanged. No form inside the card.
 */

afterEach(() => { seen.length = 0; });

const FIRST_STEPS_URL = '/api/v1/onboarding/first-steps';
const LABELS = ['Add a site', 'Add asset classes', 'Add locations', 'Add assets', 'Print labels', 'Invite people', 'Set up a PM schedule', 'Set up mail',
  'Finish the import sequence'];
const LINKS: Record<string, string> = {
  site: '/admin/sites', classes: '/assets/classes', locations: '/locations', assets: '/assets', labels: '/assets/labels', people: '/admin/users',
  schedules: '/scheduling/pm', mail: '/admin/settings', import_sequence: '/reports/imports-exports/onboarding',
};
const IDS = Object.keys(LINKS);

type StepRow = { id: string; state: 'done' | 'todo' | 'blocked'; count: number; link: string | null; needs: string | null };
function firstSteps(done: string[], over: Partial<Record<string, Partial<StepRow>>> = {}) {
  return {
    asOf: '2026-11-11T15:00:00Z',
    steps: IDS.map((id) => ({ id, state: done.includes(id) ? 'done' : 'todo', count: id === 'assets' && done.includes(id) ? 10 : done.includes(id) ? 1 : 0,
      link: LINKS[id], needs: null, ...(over[id] ?? {}) })),
  };
}
const FOUR = ['site', 'assets', 'people', 'mail'];

function homeRoutes(): Routes {
  const shell = routes.find((r) => r.path === '' && !!r.children)!.children!;
  const h = shell.find((r) => r.path === '' && r.pathMatch === 'full')!;
  const list: Route[] = [{ path: '', pathMatch: 'full', title: h.title, loadComponent: h.loadComponent }];
  return list;
}

const ADMINISTER = [...ADMIN_PERMS, 'imports.view', 'imports.create', 'imports.administer', 'users.view'];

async function openHome(permissions: string[], allSites: string[], table: Record<string, unknown>): Promise<Opened> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([...homeRoutes(), { path: '**', component: Blank }])] });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, allSitesPermissions: allSites, sites: [SITE, SITE2],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  const all = { [ACCESS_URL]: ACCESS_ADMIN, [HOME_URL]: dashboard(), ...table };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/');
  await pump(http, all);
  await nav;
  await settle(h);
  await pump(http, all, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http, table: all };
}

const card = (el: HTMLElement) => [...el.querySelectorAll('section')].find((s) => [...s.querySelectorAll('h2')].some((h) => text(h) === 'First steps')) as HTMLElement | undefined;
const asked = () => seen.filter((r) => path(r.request) === FIRST_STEPS_URL).length;

describe('Home First steps card (ONB-R7-4, Run 7 R3)', () => {
  it('ONB_R7_4_AC1_GivenTheAllSitesAdministrator_WhenHomeOpens_ThenTheCardShowsNOf9AndTheNineStepsInOrderWithStatesAndLinks', async () => {
    const o = await openHome(ADMINISTER, ['imports.administer'], { [FIRST_STEPS_URL]: firstSteps(FOUR) });
    const c = card(o.el);
    expect(c, 'the First steps card').toBeTruthy();
    expect(text(c)).toContain('4 of 9 done');
    expect(c!.querySelector('details'), 'collapses with details').toBeTruthy();
    const items = [...c!.querySelectorAll('ol > li')] as HTMLElement[];
    expect(items.length).toBe(9);
    items.forEach((li, i) => expect(text(li), `step ${i + 1}`).toContain(LABELS[i]));
    expect(text(items[0])).toContain('Done');
    expect(text(items[1])).toContain('To do');
    expect(text(items[3]), 'the count beside a done step').toMatch(/(?<![\d.])10(?![\d.])/);
    expect(items[1].querySelector('a')?.getAttribute('href')).toBe('/assets/classes');
    expect(items[8].querySelector('a')?.getAttribute('href')).toBe('/reports/imports-exports/onboarding');
    expect(c!.querySelector('form'), 'no form in the card (AC7)').toBeNull();
    expect(text(o.el.querySelector('h1')), 'Home keeps the organization name').toBe('Acme Facilities');
    expect(tileOf(o.el, 'Overdue work orders'), 'the dashboard tiles are unchanged').toBeTruthy();
  });

  it('ONB_R7_4_AC3_GivenTheCardPageBranch_WhenHomeOpens_ThenTheCardIsAboveItToo', async () => {
    const o = await openHome(['imports.view', 'imports.administer', 'users.view'], ['imports.administer'], { [FIRST_STEPS_URL]: firstSteps(FOUR) });
    expect(card(o.el), 'shown above the card page as well').toBeTruthy();
    expect(text(o.el.querySelector('h1'))).toBe('Acme Facilities');
  });

  it('ONB_R7_4_AC3_GivenImportsAdministerOnOneSiteOnly_WhenHomeOpens_ThenNoCardAndNoRequest', async () => {
    const o = await openHome(ADMINISTER, [], { [FIRST_STEPS_URL]: firstSteps(FOUR) });
    expect(card(o.el)).toBeUndefined();
    expect(asked() + o.http.match((r) => path(r) === FIRST_STEPS_URL).length, 'no first-steps request').toBe(0);
    expect(text(o.el)).not.toMatch(/of 9 done/);
  });

  it('ONB_R7_4_AC4_GivenABlockedStep_WhenShown_ThenNeedsTheVerbAndNoLink', async () => {
    const o = await openHome(ADMINISTER, ['imports.administer'],
      { [FIRST_STEPS_URL]: firstSteps(FOUR, { schedules: { state: 'blocked', link: null, needs: 'scheduling create' } }) });
    const row = ([...card(o.el)!.querySelectorAll('ol > li')] as HTMLElement[])[6];
    expect(text(row)).toContain('Set up a PM schedule');
    expect(text(row)).toContain('Blocked');
    expect(text(row)).toContain('Needs scheduling create');
    expect(row.querySelector('a'), 'a blocked step has no link').toBeNull();
  });

  it('ONB_R7_4_AC5_GivenAllNineDone_WhenHomeOpens_ThenNoCard', async () => {
    const o = await openHome(ADMINISTER, ['imports.administer'], { [FIRST_STEPS_URL]: firstSteps(IDS) });
    expect(card(o.el)).toBeUndefined();
    expect(text(o.el)).not.toContain('9 of 9 done');
  });

  it('ONB_R7_4_AC5_GivenTheReadFails_WhenHomeOpens_ThenTheCardFailsQuietlyWithTryAgainAndHomeWorks', async () => {
    const o = await openHome(ADMINISTER, ['imports.administer'], {});
    for (const r of o.http.match((x) => path(x) === FIRST_STEPS_URL)) r.flush({ status: 500, title: 'Error' }, { status: 500, statusText: 'Server Error' });
    await step(o);
    const c = card(o.el);
    expect(c, 'the card stays, failing quietly').toBeTruthy();
    expect(text(c)).toContain('First steps could not be loaded.');
    const retry = buttons(c!, /^Try again$/)[0];
    expect(retry, 'Try again inside the card').toBeTruthy();
    expect(o.el.querySelector('[role="alert"]'), 'no error banner for the card').toBeNull();
    expect(tileOf(o.el, 'Overdue work orders'), 'Home tiles keep working').toBeTruthy();
    retry.click();
    await step(o);
    expect(o.http.match((x) => path(x) === FIRST_STEPS_URL).length, 'Try again reads again').toBe(1);
  });
});
