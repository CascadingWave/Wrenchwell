import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AppDialog } from '../../shell/app-dialog';
import { Blank, buttons, isOff, path, settle, text, tick } from '../reports/reports-spec-kit';
import { ImportWizardPage } from './import-wizard';
import { importRoutes } from './imports.routes';
import { ImportTemplateView } from './models';

/**
 * Run 7 review fix round 2, items 35 and 36 (QA qa14, red first). The import wizard step 2 column mapping against the server rule
 * ImportPlan.CheckHeader (backend/src/Wrenchwell.Modules.Imports/ImportPlan.cs): a header is read as a column only when its TRIMMED,
 * LOWER-CASED text equals a template column name or an alias; row_number and error (the error file's own columns) are skipped.
 * Developer's chosen behaviour (asserted):
 *  (35) a header FITS only on that exact match. A looser match ("Location code", "location-code" for location_code) is PRE-FILLED in the
 *       mapping table, but the wizard is in the mapping state and the upload SENDS the column map. "location_code" and " LOCATION_CODE "
 *       fit with no mapping (no table, no columnMap key).
 *  (36) "Ignore this column" on a header whose trimmed lower-case text equals a template column name or alias is BLOCKED with
 *       "This column has the name of a template column. Rename it in the file to leave it out." (option disabled or a field error) and
 *       Next is blocked; the error file's row_number and error columns are not rows of the mapping table (nor keys of the map);
 *       chooseKind (another template) re-suggests the mapping for the new template (no names from the old template left in the map).
 * Harness as import-wizard-r7-r3.spec.ts (QA qa12).
 */

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const PERMS = ['imports.view', 'imports.create', 'locations.create', 'assets.create', 'users.create', 'users.administer', 'users.view'];
const TEMPLATES_URL = '/api/v1/imports/templates';
const IGNORE_BLOCKED = 'This column has the name of a template column. Rename it in the file to leave it out.';
const NOT_NEEDED = "The file's headers match the template. No column mapping is needed.";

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
  for (const old of [...document.querySelectorAll('[data-r7fix2-imp]')]) old.remove();
  const app = document.createElement('div');
  app.className = 'ww-app';
  app.setAttribute('data-r7fix2-imp', '');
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
const mapSelect = (o: Opened, header: string) =>
  [...o.el.querySelectorAll('select')].find((s) => s.getAttribute('aria-label') === `Template column for ${header}`
    || text(o.el.querySelector(`label[for="${s.id}"]`)) === `Template column for ${header}`) as HTMLSelectElement | undefined;
const mappingTable = (o: Opened) => [...o.el.querySelectorAll('table')].find((t) => text(t.querySelector('caption')) === 'Column mapping');
const tableRows = (o: Opened) => [...(mappingTable(o)?.querySelectorAll('tbody th[scope="row"]') ?? [])].map((t) => text(t));
const uploads = (o: Opened) => o.http.match((r) => r.method === 'POST' && path(r) === '/api/v1/imports');
const wizard = (o: Opened) => o.h.routeDebugElement!.componentInstance as ImportWizardPage;

function pick(s: HTMLSelectElement | undefined, value: string): void {
  if (!s) throw new Error('no mapping select');
  s.value = value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

describe('FIX2_35 import wizard: a header fits only on an exact trimmed lower-case name or alias (server CheckHeader rule)', () => {
  for (const header of ['Location code', 'location-code']) {
    it(`FIX2_35 GivenHeader "${header}" For location_code_WhenChosen_ThenMappingStatePrefilledAndTheUploadSendsTheColumnMap`, async () => {
      const o = await openWizard('/imports/new/step/2?kind=assets');
      await chooseCsv(o, 'assets.csv', `external_key,name,${header}\r\nA1,Pump 1,NG1\r\n`);
      expect(text(o.el.querySelector('#w2-map')), 'no "Not needed": the server would not read this header').not.toBe(NOT_NEEDED);
      expect(mappingTable(o), 'the mapping table is shown').toBeTruthy();
      expect(mapSelect(o, header)?.value, 'the loose match is pre-filled').toBe('location_code');
      expect(uploads(o).length).toBe(0);
      nextBtn(o).click();
      await settle(o.h);
      const up = await request(o, '/api/v1/imports', 'POST');
      const body = up.request.body as { columnMap?: Record<string, string> };
      expect(body.columnMap, 'the column map is sent').toBeTruthy();
      expect(body.columnMap![header], `the map carries "${header}" -> location_code`).toBe('location_code');
    });
  }

  for (const header of ['location_code', ' LOCATION_CODE ']) {
    it(`FIX2_35 sibling GivenHeader "${header}"_WhenChosen_ThenItFitsAndNoColumnMapIsSent`, async () => {
      const o = await openWizard('/imports/new/step/2?kind=assets');
      await chooseCsv(o, 'assets.csv', `external_key,name,${header}\r\nA1,Pump 1,NG1\r\n`);
      expect(text(o.el.querySelector('#w2-map'))).toBe(NOT_NEEDED);
      expect(mappingTable(o)).toBeUndefined();
      nextBtn(o).click();
      const up = await request(o, '/api/v1/imports', 'POST');
      expect('columnMap' in (up.request.body as Record<string, unknown>), 'no columnMap key when the headers fit').toBe(false);
    });
  }
});

describe('FIX2_36 import wizard: Ignore on a template-named header, the error file columns, a template change', () => {
  it('FIX2_36 GivenAHeaderNamedLikeATemplateColumn_WhenIgnoreIsChosen_ThenBlockedWithTheRenameMessageAndNoUpload', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    await chooseCsv(o, 'sites.csv', 'external_key,name,short_code,Notes\r\nS1,North,NG1,first\r\n');
    expect(mappingTable(o), 'Notes is not a column: the mapping table').toBeTruthy();
    const sc = mapSelect(o, 'short_code')!;
    expect(sc.value).toBe('short_code');
    pick(sc, '');
    await settle(o.h);
    const ignore = [...sc.options].find((x) => x.value === '');
    expect(text(o.el), 'the rename message is shown').toContain(IGNORE_BLOCKED);
    expect(ignore?.disabled === true || mapSelect(o, 'short_code')!.value === '', 'the option is disabled or the choice stays with its error').toBe(true);
    expect(isOff(nextBtn(o)), 'Next blocked').toBe(true);
    nextBtn(o).click();
    await settle(o.h);
    expect(uploads(o).length, 'nothing uploaded').toBe(0);
  });

  it('FIX2_36 GivenAHeaderNamedLikeAnAlias_WhenIgnoreIsChosen_ThenBlockedWithTheRenameMessage', async () => {
    const o = await openWizard('/imports/new/step/2?kind=users');
    await chooseCsv(o, 'people.csv', 'external_key,full_name,email,E-mail,Notes\r\nP1,Theo,theo@example.test,t@example.test,x\r\n');
    pick(mapSelect(o, 'E-mail'), '');
    await settle(o.h);
    expect(text(o.el)).toContain(IGNORE_BLOCKED);
    expect(isOff(nextBtn(o))).toBe(true);
  });

  it('FIX2_36 sibling GivenAHeaderThatIsNoTemplateName_WhenIgnored_ThenAllowedAndTheMapLeavesItOut (pin)', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    await chooseCsv(o, 'sites.csv', 'external_key,name,short_code,Notes\r\nS1,North,NG1,first\r\n');
    pick(mapSelect(o, 'Notes'), '');
    await settle(o.h);
    expect(text(o.el)).not.toContain(IGNORE_BLOCKED);
    expect(isOff(nextBtn(o))).toBe(false);
    nextBtn(o).click();
    const up = await request(o, '/api/v1/imports', 'POST');
    const map = (up.request.body as { columnMap?: Record<string, string> }).columnMap ?? {};
    expect('Notes' in map).toBe(false);
  });

  it('FIX2_36 GivenAReuploadedErrorFile_WhenChosen_ThenRowNumberAndErrorAreNotRowsOfTheMappingTableNorKeysOfTheMap', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    await chooseCsv(o, 'sites-errors.csv', 'Code,name,row_number,error\r\nS1,North,2,External key is required.\r\n');
    expect(mappingTable(o), 'Code is not a column: the mapping table').toBeTruthy();
    expect(tableRows(o), 'the error file columns are not offered for mapping').toEqual(['Code', 'name']);
    pick(mapSelect(o, 'Code'), 'external_key');
    await settle(o.h);
    expect(isOff(nextBtn(o))).toBe(false);
    nextBtn(o).click();
    const up = await request(o, '/api/v1/imports', 'POST');
    const map = (up.request.body as { columnMap?: Record<string, string> }).columnMap ?? {};
    expect(Object.keys(map).filter((k) => /^(row_number|error)$/i.test(k.trim()))).toEqual([]);
  });

  it('FIX2_36 GivenAMappingForOneTemplate_WhenChooseKindPicksAnother_ThenTheMappingIsSuggestedAgainForTheNewTemplate', async () => {
    const o = await openWizard('/imports/new/step/2?kind=locations');
    await chooseCsv(o, 'mixed.csv', 'Code,short_code,email\r\nS1,NG1,a@example.test\r\n');
    const w = wizard(o);
    expect(w.mapping(), 'locations: short_code fills short_code').toEqual(['', 'short_code', '']);
    w.chooseKind('users');
    await settle(o.h);
    expect(w.mapping(), 'users: no locations column is left; email fills email').toEqual(['', '', 'email']);
    const users = new Set(TEMPLATES.find((t) => t.kind === 'users')!.columns.map((c) => c.name));
    expect(w.mapping().filter((x) => !!x && !users.has(x)), 'no names from the old template').toEqual([]);
  });
});
