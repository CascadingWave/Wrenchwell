import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AppDialog } from '../../shell/app-dialog';
import { Blank, buttons, isOff, path, settle, text, tick } from '../reports/reports-spec-kit';
import { importRoutes } from './imports.routes';
import { ImportTemplateView } from './models';

/**
 * Run 7 Gate 4 self-close code review round 1, finding 5 (QA qa21, red first). columnMap() keys the upload map by header text, so two file
 * columns with the same header collapse into one key. Developer's chosen behaviour (asserted): a file whose header row has the same text
 * twice shows the blocking reason 'Two columns of the file have the header "{header}". Rename one in the file.' and Next is blocked;
 * nothing is uploaded. Sibling: distinct headers are unaffected (no such reason, Next enabled, the upload is sent).
 * Harness as import-wizard.r7fix2.spec.ts (QA qa14).
 */

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const PERMS = ['imports.view', 'imports.create', 'locations.create', 'assets.create', 'users.create', 'users.administer', 'users.view'];
const TEMPLATES_URL = '/api/v1/imports/templates';

type Col = ImportTemplateView['columns'][number] & { aliases?: string[] };
const col = (name: string, required: boolean, aliases?: string[]): Col => ({ name, required, description: name, example: null as unknown as string, ...(aliases ? { aliases } : {}) });

const TEMPLATES: ImportTemplateView[] = [
  { kind: 'locations', version: 1, importOrder: 1, permissionArea: 'locations', permissionAction: 'create', canImport: true,
    columns: [col('external_key', true), col('name', true), col('parent', false), col('short_code', false)] },
  { kind: 'assets', version: 1, importOrder: 3, permissionArea: 'assets', permissionAction: 'create', canImport: true,
    columns: [col('external_key', true), col('name', true), col('location_code', true), col('tag', false)] },
  { kind: 'users', version: 1, importOrder: 9, permissionArea: 'users', permissionAction: 'create', canImport: true,
    columns: [col('external_key', true), col('full_name', true, ['name']), col('email', true, ['e-mail']), col('role', false), col('sites', false)] },
];

type Opened = { el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController };

async function openWizard(url: string): Promise<Opened> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([...importRoutes, { path: '**', component: Blank }]),
      { provide: AppDialog, useValue: { confirmLeave: async () => 'discard' } }],
  });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: ORG, permissions: PERMS, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const h = await RouterTestingHarness.create();
  for (const old of [...document.querySelectorAll('[data-cr1-imp]')]) old.remove();
  const app = document.createElement('div');
  app.className = 'ww-app';
  app.setAttribute('data-cr1-imp', '');
  const main = document.createElement('main');
  app.appendChild(main);
  document.body.appendChild(app);
  main.appendChild(h.fixture.nativeElement);
  const nav = h.navigateByUrl(url);
  await answer(http, TEMPLATES_URL, TEMPLATES);
  await nav;
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

async function answer(http: HttpTestingController, url: string, body: unknown, rounds = 40): Promise<void> {
  for (let i = 0; i < rounds + 30; i++) {
    const r = http.match((x) => x.method === 'GET' && path(x) === url);
    if (r.length) {
      for (const x of r) x.flush(body as object);
      return;
    }
    await tick();
    if (i >= rounds) await new Promise((res) => setTimeout(res, 20));
  }
}

async function request(o: Opened, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = o.http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick(i < 20 ? 0 : 20);
    o.h.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function chooseCsv(o: Opened, name: string, content: string): Promise<void> {
  const input = o.el.querySelector('#w2-file') as HTMLInputElement;
  expect(input, 'the Upload CSV field').toBeTruthy();
  Object.defineProperty(input, 'files', { value: [new File([content], name, { type: 'text/csv' })], configurable: true });
  input.dispatchEvent(new Event('input', { bubbles: true }));
  input.dispatchEvent(new Event('change', { bubbles: true }));
  for (let i = 0; i < 6; i++) {
    await tick(10);
    await settle(o.h);
  }
}

const nextBtn = (o: Opened) => buttons(o.el.querySelector('.ww-formfoot') ?? o.el, /^Next$/)[0];
const mappingTable = (o: Opened) => [...o.el.querySelectorAll('table')].find((t) => text(t.querySelector('caption')) === 'Column mapping');
const uploads = (o: Opened) => o.http.match((r) => r.method === 'POST' && path(r) === '/api/v1/imports');

function pick(s: HTMLSelectElement | undefined, value: string): void {
  if (!s) throw new Error('no mapping select');
  s.value = value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

const repeated = (h: string) => `Two columns of the file have the header "${h}". Rename one in the file.`;

describe('CR1_5 import wizard: two file columns with the same header', () => {
  // Developer (disclosed amendment, code review round 2 item 7): two UNUSED columns with one name are ignored by the server, so the wizard
  // no longer blocks them; the block now needs one of them mapped (the Full name case below, and import-wizard.cr2.spec.ts)
  it('CR1_5 GivenTwoIgnoredColumnsHeadedNotes_WhenChosen_ThenNotBlockedSinceRound2', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    await chooseCsv(o, 'sites.csv', 'external_key,name,Notes,Notes\r\nS1,North,first,second\r\n');
    expect(mappingTable(o), 'Notes is not a column: the mapping table').toBeTruthy();
    expect(text(o.el), 'two unused Notes columns are not blocked').not.toContain(repeated('Notes'));
    expect(isOff(nextBtn(o)), 'Next allowed').toBe(false);
  });

  it('CR1_5 GivenTwoColumnsHeadedFullName_WhenOneIsMappedAndOneIgnored_ThenBlockedNamingTheHeaderAndNothingUploaded', async () => {
    const o = await openWizard('/imports/new/step/2?kind=users');
    await chooseCsv(o, 'people.csv', 'Full name,Full name,external_key,email\r\nTheo,Theo B,P1,theo@example.test\r\n');
    const selects = [...o.el.querySelectorAll('select')].filter((s) => s.getAttribute('aria-label') === 'Template column for Full name');
    expect(selects.length, 'two rows of the mapping table for Full name').toBe(2);
    pick(selects[0], 'full_name');
    pick(selects[1], '');
    await settle(o.h);
    expect(text(o.el), 'the repeated header is named').toContain(repeated('Full name'));
    expect(isOff(nextBtn(o)), 'Next blocked').toBe(true);
    nextBtn(o).click();
    await settle(o.h);
    expect(uploads(o).length, 'nothing uploaded').toBe(0);
  });

  it('CR1_5 sibling GivenDistinctHeaders_WhenChosen_ThenNoRepeatedHeaderReasonAndTheUploadIsSent', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    await chooseCsv(o, 'sites.csv', 'external_key,name,Notes,Remarks\r\nS1,North,first,second\r\n');
    expect(text(o.el)).not.toContain('Two columns of the file have the header');
    expect(isOff(nextBtn(o)), 'Next enabled').toBe(false);
    nextBtn(o).click();
    const up = await request(o, '/api/v1/imports', 'POST');
    expect(up.request.body, 'the upload is sent').toBeTruthy();
  });
});
