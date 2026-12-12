import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { ExecuteView } from './models-r4b';
import { WoSafety } from './wo-safety';

/**
 * Run 17 R2 (F1923): the Add permit dialog's duration label marker says "Required" (prm.common.req) when the chosen permit template's newest
 * published version has durationRequired true (GET /checklists/permit-templates/{id} versions[].durationRequired), and "Optional"
 * (prm.common.opt) otherwise: false, absent, only a draft requiring it, or the template not readable. Fixtures are synthetic.
 */

const SITE = { id: 's1', name: 'North Plant', shortCode: 'NP1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

const VIEW = {
  id: 'wo1', number: 'WO-4170', title: 'Confined space entry', status: 'approved', siteId: 's1', siteTimeZone: 'America/Chicago', rowVersion: 3,
  safety: {
    items: [{ kind: 'permit', text: 'Confined space permit', required: true, permitTemplateId: 'pt1', legallyRequired: true }],
    permits: [], acknowledged: true,
  },
} as unknown as ExecuteView;

const version = (id: string, versionNo: number, state: string, extra: Record<string, unknown> = {}) =>
  ({ id, permitTemplateId: 'pt1', versionNo, state, fieldsSchema: [], signerSlots: [], maxDurationMinutes: 240, ...extra });
const detail = (versions: unknown[]) => ({ id: 'pt1', name: 'Confined space permit', legallyRequired: true, validityHours: 8, requiresNumber: true, active: true, rowVersion: 1, versions });
const LIST = { items: [{ id: 'pt1', name: 'Confined space permit', validityHours: 8, active: true }] };

const LIST_URL = '/api/v1/checklists/permit-templates';
const DETAIL_URL = '/api/v1/checklists/permit-templates/pt1';

const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

type Mounted = { el: HTMLElement; http: HttpTestingController; detect: () => void };

function mount(): Mounted {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Toni Tech', email: 'tech@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions: ['work_orders.view', 'work_orders.execute', 'checklists.view'], sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const http = TestBed.inject(HttpTestingController);
  const f = TestBed.createComponent(WoSafety);
  f.componentRef.setInput('view', VIEW);
  f.componentRef.setInput('ackable', true);
  f.detectChanges();
  return { el: f.nativeElement as HTMLElement, http, detect: () => f.detectChanges() };
}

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

/** Opens the dialog with the given template detail answer and returns the text of the duration label's marker. */
async function durationMarker(detailAnswer: unknown): Promise<{ marker: string; label: string }> {
  const m = mount();
  const add = [...m.el.querySelectorAll('button')].find((b) => text(b) === 'Add permit') as HTMLButtonElement;
  add.click();
  await pump(m, { [LIST_URL]: LIST, [DETAIL_URL]: detailAnswer });
  const form = m.el.querySelector('form[data-ww-form="wom-permit"]') as HTMLFormElement;
  const label = form.querySelector('label[for="sf-d"]');
  return { marker: text(label?.querySelector('.ww-req')), label: text(label) };
}

describe('Run 17 R2 F1923 Add permit dialog: the duration marker follows the published version', () => {
  afterEach(() => {
    const http = TestBed.inject(HttpTestingController);
    for (const r of http.match((x) => x.method === 'GET' && /\/work-orders\/[^/]+\/safety\/sds$/.test(x.url.split('?')[0]))) r.flush({ items: [] });
    http.verify({ ignoreCancelled: true });
  });

  it('F1923_GivenThePublishedVersionRequiresADuration_WhenTheDialogOpens_ThenTheMarkerSaysRequired', async () => {
    const r = await durationMarker(detail([version('v2', 2, 'published', { durationRequired: true }), version('v1', 1, 'retired')]));
    expect(r.marker).toBe('Required');
    expect(r.label).toBe('Duration (minutes) Required');
  });

  it('F1923_GivenThePublishedVersionDoesNotRequireADuration_WhenTheDialogOpens_ThenTheMarkerSaysOptional', async () => {
    const r = await durationMarker(detail([version('v2', 2, 'published', { durationRequired: false })]));
    expect(r.marker).toBe('Optional');
  });

  it('F1923_GivenNoDurationRequiredFlag_WhenTheDialogOpens_ThenTheMarkerSaysOptional', async () => {
    const r = await durationMarker(detail([version('v2', 2, 'published')]));
    expect(r.marker).toBe('Optional');
  });

  it('F1923_GivenOnlyADraftRequiresADurationAndThePublishedDoesNot_WhenTheDialogOpens_ThenTheMarkerSaysOptional', async () => {
    const r = await durationMarker(detail([version('v3', 3, 'draft', { durationRequired: true }), version('v2', 2, 'published', { durationRequired: false })]));
    expect(r.marker).toBe('Optional');
  });

  it('F1923_GivenTheNewestPublishedRequiresItAndAnOlderPublishedDoesNot_WhenTheDialogOpens_ThenTheMarkerSaysRequired', async () => {
    const r = await durationMarker(detail([version('v1', 1, 'published', { durationRequired: false }), version('v2', 2, 'published', { durationRequired: true })]));
    expect(r.marker).toBe('Required');
  });

  it('F1923_GivenTheTemplateCannotBeRead_WhenTheDialogOpens_ThenTheMarkerSaysOptional', async () => {
    const r = await durationMarker({ status: 403 });
    expect(r.marker).toBe('Optional');
  });
});
