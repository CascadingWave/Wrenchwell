import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { ExecuteView } from './models-r4b';
import { WoSafety } from './wo-safety';

/**
 * Run 9 Gate 4 K773 (PD-1 option a): the Add permit dialog of the safety panel renders one plain input per field of the chosen permit's newest
 * published version (fieldsSchema, in schema order: text, number, date, choice), sends them as fieldValues with the versioned body, and shows
 * the server's 422 "fieldValues.<key>" error under that field's own input. The Issued and Expires inputs are gone (the server sets the times
 * since Gate 4 H1). A template without a published version, or one the person cannot read, keeps the version-less behaviour with no field
 * inputs. Fixtures are synthetic.
 */

const SITE = { id: 's1', name: 'North Plant', shortCode: 'NP1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Toni Tech', email: 'tech@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const VIEW = {
  id: 'wo1', number: 'WO-4100', title: 'Weld bracket', status: 'approved', siteId: 's1', siteTimeZone: 'America/Chicago', rowVersion: 3,
  safety: {
    items: [
      { kind: 'hazard', text: 'Hot surface', required: true },
      { kind: 'permit', text: 'Hot work permit', required: true, permitTemplateId: 'pt1', legallyRequired: true },
    ],
    permits: [], acknowledged: true,
  },
} as unknown as ExecuteView;

const FIELDS = [
  { key: 'location_detail', label: 'Work location', type: 'text', required: true, choices: null },
  { key: 'heat_kw', label: 'Heat input', type: 'number', required: false, choices: null },
  { key: 'watch_until', label: 'Fire watch until', type: 'date', required: false, choices: null },
  { key: 'extinguisher', label: 'Extinguisher', type: 'choice', required: true, choices: ['CO2', 'Dry powder'] },
];

const version = (id: string, versionNo: number, state: string, fieldsSchema: unknown[]) => ({ id, permitTemplateId: 'pt1', versionNo, state, fieldsSchema, signerSlots: [] });
const DETAIL = {
  id: 'pt1', name: 'Hot work permit', legallyRequired: true, validityHours: 8, requiresNumber: true, active: true, rowVersion: 1,
  versions: [version('v3', 3, 'draft', [{ key: 'ignored', label: 'Draft only', type: 'text', required: true }]), version('v2', 2, 'published', FIELDS), version('v1', 1, 'retired', [])],
};
const LIST = { items: [{ id: 'pt1', name: 'Hot work permit', validityHours: 8, active: true }] };

const LIST_URL = '/api/v1/checklists/permit-templates';
const DETAIL_URL = '/api/v1/checklists/permit-templates/pt1';
const POST_URL = '/api/v1/work-orders/wo1/permits';

const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

type Mounted = { el: HTMLElement; http: HttpTestingController; detect: () => void };

async function mount(): Promise<Mounted> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  signInAs(['work_orders.view', 'work_orders.execute', 'checklists.view']);
  const http = TestBed.inject(HttpTestingController);
  const f = TestBed.createComponent(WoSafety);
  f.componentRef.setInput('view', VIEW);
  f.componentRef.setInput('ackable', true);
  f.detectChanges();
  return { el: f.nativeElement as HTMLElement, http, detect: () => f.detectChanges() };
}

/** Answers the GETs in the table (a value of { status } answers that error), several rounds so chained reads settle. */
async function pump(m: Mounted, table: Record<string, unknown>, rounds = 5): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    m.detect();
    for (const r of m.http.match((x) => x.method === 'GET' && x.url in table)) {
      const v = table[r.request.url] as { status?: number };
      if (v && typeof v.status === 'number' && v.status >= 400) r.flush({ title: 'Forbidden', status: v.status }, { status: v.status, statusText: 'Error' });
      else r.flush(v as object);
    }
    await tick();
  }
  m.detect();
}

async function openDialog(m: Mounted, detail: unknown = DETAIL): Promise<HTMLFormElement> {
  const add = [...m.el.querySelectorAll('button')].find((b) => text(b) === 'Add permit') as HTMLButtonElement;
  add.click();
  await pump(m, { [LIST_URL]: LIST, [DETAIL_URL]: detail });
  return m.el.querySelector('form[data-ww-form="wom-permit"]') as HTMLFormElement;
}

function set(c: HTMLInputElement | HTMLSelectElement, value: string): void {
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

const labelOf = (form: HTMLElement, control: Element) => text(form.querySelector(`label[for="${control.id}"]`));
const fieldControls = (form: HTMLElement) => [...form.querySelectorAll('[data-ww-permit-field]')] as (HTMLInputElement | HTMLSelectElement)[];

async function submit(m: Mounted, form: HTMLFormElement): Promise<void> {
  form.dispatchEvent(new Event('submit', { cancelable: true }));
  await pump(m, { [DETAIL_URL]: DETAIL });
}

describe('Run 9 Gate 4 K773 Add permit dialog: fields of the published version', () => {
  // Run 12 R6 (disclosed amendment, F1008): the safety panel now also reads its safety data sheet section (GET /work-orders/{id}/safety/sds,
  // SAF-64); that read is answered empty here before the no-open-request check, which keeps its meaning for every other request
  afterEach(() => {
    const http = TestBed.inject(HttpTestingController);
    for (const r of http.match((x) => x.method === 'GET' && /\/work-orders\/[^/]+\/safety\/sds$/.test(x.url.split('?')[0]))) r.flush({ items: [] });
    http.verify({ ignoreCancelled: true });
  });

  it('K773_GivenAPublishedVersionWithFields_WhenTheDialogOpens_ThenOneLabelledInputPerFieldInSchemaOrder', async () => {
    const m = await mount();
    const form = await openDialog(m);
    const controls = fieldControls(form);
    expect(controls.map((c) => c.getAttribute('data-ww-permit-field'))).toEqual(['location_detail', 'heat_kw', 'watch_until', 'extinguisher']);
    expect(controls.map((c) => (c.tagName === 'SELECT' ? 'select' : (c as HTMLInputElement).type))).toEqual(['text', 'number', 'date', 'select']);
    expect(controls.map((c) => labelOf(form, c))).toEqual(['Work location (required)', 'Heat input', 'Fire watch until', 'Extinguisher (required)']);
    expect((controls[0] as HTMLInputElement).maxLength).toBe(1000);
    const options = [...(controls[3] as HTMLSelectElement).options].map((o) => o.value);
    expect(options).toEqual(['', 'CO2', 'Dry powder']);
    // the draft version's field is never shown; the inputs follow the permit number in tab order
    expect(form.querySelector('[data-ww-permit-field="ignored"]')).toBeNull();
    const all = [...form.querySelectorAll('input, select')];
    expect(all.indexOf(controls[0])).toBeGreaterThan(all.indexOf(form.querySelector('#sf-n')!));
  });

  it('K773_GivenTheDialog_WhenOpened_ThenTheIssuedAndExpiresInputsAreGone', async () => {
    const m = await mount();
    const form = await openDialog(m);
    const labels = [...form.querySelectorAll('label')].map((l) => text(l));
    expect(labels.some((l) => /^Issued/.test(l) || /^Expires/.test(l))).toBe(false);
    expect(form.querySelector('input[type="datetime-local"]')).toBeNull();
  });

  it('K773_GivenFilledFields_WhenSaved_ThenTheVersionedBodyCarriesFieldValuesAndNoTimes', async () => {
    const m = await mount();
    const form = await openDialog(m);
    set(form.querySelector('#sf-n') as HTMLInputElement, 'HW-0412');
    const [loc, heat, date, choice] = fieldControls(form);
    set(loc, '  Mezzanine rail, grid C4 ');
    set(heat, '12.5');
    set(date, '2026-11-20');
    set(choice, 'CO2');
    m.detect();
    await submit(m, form);
    const post = m.http.expectOne((r) => r.method === 'POST' && r.url === POST_URL);
    expect(post.request.body).toEqual({
      permitTemplateId: 'pt1', permitNumber: 'HW-0412', permitTemplateVersionId: 'v2',
      fieldValues: { location_detail: 'Mezzanine rail, grid C4', heat_kw: 12.5, watch_until: '2026-11-20', extinguisher: 'CO2' },
    });
    post.flush({ id: 'p1', status: 'current' }, { status: 201, statusText: 'Created' });
    await pump(m, {});
  });

  it('K773_GivenOptionalFieldsLeftEmpty_WhenSaved_ThenOnlyTheGivenValuesAreSent', async () => {
    const m = await mount();
    const form = await openDialog(m);
    set(form.querySelector('#sf-n') as HTMLInputElement, 'HW-0413');
    const [loc, , , choice] = fieldControls(form);
    set(loc, 'Pump skid');
    set(choice, 'Dry powder');
    m.detect();
    await submit(m, form);
    const post = m.http.expectOne((r) => r.method === 'POST' && r.url === POST_URL);
    expect(post.request.body['fieldValues']).toEqual({ location_detail: 'Pump skid', extinguisher: 'Dry powder' });
    post.flush({ id: 'p1', status: 'current' }, { status: 201, statusText: 'Created' });
    await pump(m, {});
  });

  it('K773_GivenARequiredFieldEmpty_WhenSaved_ThenItsOwnErrorIsShownAndAssociatedAndNothingIsSent', async () => {
    const m = await mount();
    const form = await openDialog(m);
    set(form.querySelector('#sf-n') as HTMLInputElement, 'HW-0414');
    m.detect();
    await submit(m, form);
    m.http.expectNone((r) => r.method === 'POST');
    const loc = fieldControls(form)[0];
    expect(loc.getAttribute('aria-invalid')).toBe('true');
    const err = form.querySelector(`#${loc.getAttribute('aria-describedby')}`);
    expect(text(err)).toBe('Enter Work location.');
    expect(loc.closest('.ww-field')?.classList.contains('is-invalid')).toBe(true);
    expect(fieldControls(form)[3].getAttribute('aria-invalid')).toBe('true');
    expect(fieldControls(form)[1].getAttribute('aria-invalid')).toBe('false');
  });

  it('K773_GivenTheServerRefusesAField_WhenSaved_ThenTheFieldValuesKeyErrorShowsUnderThatInput', async () => {
    const m = await mount();
    const form = await openDialog(m);
    set(form.querySelector('#sf-n') as HTMLInputElement, 'HW-0415');
    const [loc, heat, , choice] = fieldControls(form);
    set(loc, 'Grid C4');
    set(heat, '7');
    set(choice, 'CO2');
    m.detect();
    await submit(m, form);
    const post = m.http.expectOne((r) => r.method === 'POST' && r.url === POST_URL);
    post.flush({ title: 'Invalid', status: 422, detail: 'One or more fields are invalid.', errors: { 'fieldValues.heat_kw': ['Heat input is a number.'], permitNumber: ['Enter the permit number.'] } },
      { status: 422, statusText: 'Unprocessable Entity' });
    await pump(m, {});
    const heatNow = fieldControls(form)[1];
    expect(heatNow.getAttribute('aria-invalid')).toBe('true');
    expect(text(form.querySelector(`#${heatNow.getAttribute('aria-describedby')}`))).toBe('Heat input is a number.');
    expect(text(form.querySelector('#sf-n-e'))).toBe('Enter the permit number.');
    expect(fieldControls(form)[0].getAttribute('aria-invalid')).toBe('false');
  });

  it('K773_GivenNoPublishedVersion_WhenTheDialogOpens_ThenNoFieldInputsAndTheVersionLessBody', async () => {
    const m = await mount();
    const noVersion = { ...DETAIL, versions: [version('v3', 3, 'draft', FIELDS)] };
    const form = await openDialog(m, noVersion);
    expect(fieldControls(form)).toEqual([]);
    set(form.querySelector('#sf-n') as HTMLInputElement, 'HW-0416');
    m.detect();
    form.dispatchEvent(new Event('submit', { cancelable: true }));
    await pump(m, { [DETAIL_URL]: noVersion });
    const post = m.http.expectOne((r) => r.method === 'POST' && r.url === POST_URL);
    expect(post.request.body).toEqual({ permitTemplateId: 'pt1', permitNumber: 'HW-0416' });
    post.flush({ id: 'p1', status: 'current' }, { status: 201, statusText: 'Created' });
    await pump(m, {});
  });

  it('K773_GivenThePersonCannotReadTheTemplate_WhenTheDialogOpens_ThenNoFieldInputsAndTodaysBody', async () => {
    const m = await mount();
    const form = await openDialog(m, { status: 403 });
    expect(fieldControls(form)).toEqual([]);
    set(form.querySelector('#sf-n') as HTMLInputElement, 'HW-0417');
    m.detect();
    form.dispatchEvent(new Event('submit', { cancelable: true }));
    await pump(m, { [DETAIL_URL]: { status: 403 } });
    const post = m.http.expectOne((r) => r.method === 'POST' && r.url === POST_URL);
    expect(post.request.body).toEqual({ permitTemplateId: 'pt1', permitNumber: 'HW-0417' });
    post.flush({ title: 'Refused', status: 422, detail: 'This permit has a published version: choose the version and enter the permit under it.', code: 'permit_version_required' },
      { status: 422, statusText: 'Unprocessable Entity' });
    await pump(m, {});
    expect(text(form.querySelector('[role="alert"]'))).toContain('choose the version');
  });
});
