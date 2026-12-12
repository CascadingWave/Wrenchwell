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
 * Run 7 Gate 4 self-close code review round 2, finding 7 (QA qa22, red first). The same-header block of round 1 (mapWhy) compares
 * case-sensitively while the server lowercases headers, and blocks columns the person leaves unmapped that the server would ignore.
 * Developer's chosen behaviour (asserted): the comparison is case-insensitive ("Email" and "email", or "Remarks" and "remarks" with one
 * mapped, block with 'Two columns of the file have the header "{header}". Rename one in the file.'); two UNMAPPED columns that are not
 * template names (two "Notes" both at Ignore) do NOT block: Next is allowed and the upload is sent. Sibling: two same headers where one is
 * mapped still block. Harness as import-wizard.cr1.spec.ts (QA qa21); nothing in cr1 is amended here.
 */

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const PERMS = ['imports.view', 'imports.create', 'locations.create', 'assets.create', 'users.create', 'users.administer', 'users.view'];
const TEMPLATES_URL = '/api/v1/imports/templates';

type Col = ImportTemplateView['columns'][number] & { aliases?: string[] };
const col = (name: string, required: boolean, aliases?: string[]): Col => ({ name, required, description: name, example: null as unknown as string, ...(aliases ? { aliases } : {}) });

const TEMPLATES: ImportTemplateView[] = [
  { kind: 'locations', version: 1, importOrder: 1, permissionArea: 'locations', permissionAction: 'create', canImport: true,
    columns: [col('external_key', true), col('name', true), col('parent', false), col('short_code', false)] },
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
  for (const old of [...document.querySelectorAll('[data-cr2-imp]')]) old.remove();
  const app = document.createElement('div');
  app.className = 'ww-app';
  app.setAttribute('data-cr2-imp', '');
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
/** The mapping selects of the rows whose header is <header> in any case (aria-label 'Template column for {header}'). */
const selectsFor = (o: Opened, header: string) =>
  [...o.el.querySelectorAll('select')].filter((s) => (s.getAttribute('aria-label') ?? '').toLowerCase() === `template column for ${header.toLowerCase()}`) as HTMLSelectElement[];

function pick(s: HTMLSelectElement | undefined, value: string): void {
  if (!s) throw new Error('no mapping select');
  s.value = value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

const REPEATED = 'Two columns of the file have the header "';
const repeatedOneOf = (o: Opened, ...headers: string[]) => headers.some((h) => text(o.el).includes(`Two columns of the file have the header "${h}". Rename one in the file.`));

async function expectBlockedNothingUploaded(o: Opened): Promise<void> {
  expect(isOff(nextBtn(o)), 'Next blocked').toBe(true);
  nextBtn(o).click();
  await settle(o.h);
  expect(uploads(o).length, 'nothing uploaded').toBe(0);
}

describe('CR2_7 import wizard: the same-header block is case-insensitive and ignores unmapped non-template columns', () => {
  it('CR2_7 GivenEmailAndemailInOneUsersFile_WhenChosen_ThenBlockedWithTheRenameMessage', async () => {
    const o = await openWizard('/imports/new/step/2?kind=users');
    await chooseCsv(o, 'people.csv', 'external_key,full_name,Email,email\r\nP1,Theo B,theo@example.test,theo2@example.test\r\n');
    expect(repeatedOneOf(o, 'Email', 'email'), `the repeated header (any case) is named with the rename message: ${text(o.el).slice(0, 600)}`).toBe(true);
    await expectBlockedNothingUploaded(o);
  });

  it('CR2_7 GivenRemarksAndremarksWithOneMapped_WhenChosen_ThenBlockedWithTheRenameMessage', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    await chooseCsv(o, 'sites.csv', 'external_key,name,Remarks,remarks\r\nS1,North,first,second\r\n');
    expect(mappingTable(o), 'Remarks is not a column: the mapping table').toBeTruthy();
    const selects = selectsFor(o, 'Remarks');
    expect(selects.length, 'two rows of the mapping table for Remarks / remarks').toBe(2);
    pick(selects[0], 'short_code');
    pick(selects[1], '');
    await settle(o.h);
    expect(repeatedOneOf(o, 'Remarks', 'remarks'), `the repeated header (any case) is named: ${text(o.el).slice(0, 600)}`).toBe(true);
    await expectBlockedNothingUploaded(o);
  });

  it('CR2_7 GivenTwoUnmappedNotesColumns_WhenBothLeftAtIgnore_ThenNotBlockedAndTheUploadIsSent', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    await chooseCsv(o, 'sites.csv', 'external_key,name,Notes,Notes\r\nS1,North,first,second\r\n');
    expect(mappingTable(o), 'Notes is not a column: the mapping table').toBeTruthy();
    const selects = selectsFor(o, 'Notes');
    expect(selects.length, 'two rows of the mapping table for Notes').toBe(2);
    expect(selects.map((s) => s.value), 'both Notes left at Ignore').toEqual(['', '']);
    expect(text(o.el), 'two ignored non-template columns: no rename message').not.toContain(REPEATED);
    expect(isOff(nextBtn(o)), 'Next allowed').toBe(false);
    nextBtn(o).click();
    const up = await request(o, '/api/v1/imports', 'POST');
    expect(up.request.body, 'the upload is sent').toBeTruthy();
  });

  it('CR2_7 sibling GivenTwoNotesColumnsWithOneMapped_WhenChosen_ThenStillBlocked', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    await chooseCsv(o, 'sites.csv', 'external_key,name,Notes,Notes\r\nS1,North,first,second\r\n');
    const selects = selectsFor(o, 'Notes');
    expect(selects.length, 'two rows of the mapping table for Notes').toBe(2);
    pick(selects[0], 'short_code');
    await settle(o.h);
    expect(repeatedOneOf(o, 'Notes'), 'the repeated header is named').toBe(true);
    await expectBlockedNothingUploaded(o);
  });
});
