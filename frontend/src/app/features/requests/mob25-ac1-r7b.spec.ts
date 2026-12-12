import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { Me, Session } from '../../core/session';
import { AppDialog, LeaveChoice } from '../../shell/app-dialog';
import { Toast } from '../../shell/toast';
import { OpApi } from '../work-orders/op-api';
import { WoTime } from '../work-orders/wo-time';
import { RequestDetailPage } from './detail';
import { PublicForm } from './models';
import { PublicFormPage } from './public';

/**
 * Run 3 R7b, MOB-25-AC1 on the three S2 forms that do not show it yet (QA, red first; Developer request after the R7b handback):
 * the public intake form (requests/public.ts), the triage decline dialog (requests/detail.ts) and the time entry add dialog
 * (work-orders/wo-time.ts). Each form is driven to a save whose answer never arrives (ApiError status 0, the "no response" a
 * browser sees offline). Then, for every form:
 *   - the exact text "Not saved, no connection" is shown;
 *   - a button "Retry" is offered;
 *   - the typed text is still in its field;
 *   - no success message (no toast, no navigation to the sent page, no success wording);
 *   - Retry sends the same call again: same path, the same body, and the same X-Client-Operation-Id where the form has one (time
 *     add always has one; the decline and public form are compared only if the first call carried one; the public form's
 *     idempotency key is its form token, which is in the body);
 *   - after Retry succeeds, the success path runs once.
 * Pattern: work-orders-r1b.spec.ts (scr-wom-add lost-answer Retry) and comments-r5b.spec.ts (Retry on status 0). Here the transport
 * is faked one level up (Api and OpApi), so the specs do not depend on which of the two the Developer uses for a form: every write
 * of either fake is recorded in one list. QA assumption: the button text is exactly "Retry" on all three (the public form's
 * existing "Send again" button does not satisfy this; the Developer's request names "Retry").
 */
const NOT_SAVED = 'Not saved, no connection';

type Call = { method: string; path: string; body: unknown; op: string | null };

const me = (permissions: string[]): Me => ({
  user: { id: 'u-me', name: 'Toni Tech', email: 'ops@x.test' },
  organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'UTC' },
  permissions, sites: [],
  session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
}) as Me;

@Component({ template: '<p>sent page</p>' })
class SentPage {}

async function settle(h: { detectChanges(): void }, rounds = 10): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

function type(root: HTMLElement, selector: string, value: string, event: 'input' | 'change' = 'input'): void {
  const el = root.querySelector(selector) as HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement | null;
  expect(el, selector).not.toBeNull();
  el!.value = value;
  el!.dispatchEvent(new Event(event, { bubbles: true }));
}

function button(root: HTMLElement, text: RegExp): HTMLButtonElement | null {
  return (Array.from(root.querySelectorAll('button')).find((b) => text.test((b.textContent ?? '').trim())) as HTMLButtonElement | undefined) ?? null;
}

function submit(form: Element | null): void {
  expect(form, 'the form').not.toBeNull();
  form!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
}

/**
 * Fakes of Api and OpApi: GETs answered by the route table; every write recorded; the first write fails with status 0 (no
 * answer), later writes answer okBody.
 */
function fakes(gets: (path: string) => unknown, okBody: unknown) {
  const writes: Call[] = [];
  let failures = 1;
  const write = (method: string) => async (path: string, body: unknown, third?: unknown): Promise<unknown> => {
    const op = typeof third === 'string' ? third : third && typeof third === 'object' ? ((third as Record<string, string>)['X-Client-Operation-Id'] ?? null) : null;
    writes.push({ method, path, body: JSON.parse(JSON.stringify(body ?? null)), op });
    if (failures > 0) {
      failures--;
      throw new ApiError(0, null, null);
    }
    return okBody;
  };
  const api = {
    get: vi.fn(async (path: string) => gets(path)),
    post: vi.fn(write('POST')),
    put: vi.fn(write('PUT')),
    patch: vi.fn(write('PATCH')),
    postWithHeaders: vi.fn(async (path: string, body: unknown, headers: Record<string, string>) => ({ body: await write('POST')(path, body, headers), header: () => null })),
  };
  const opApi = { post: vi.fn(write('POST')), put: vi.fn(write('PUT')), upload: vi.fn(), uploadWith: vi.fn() };
  return { api, opApi, writes };
}

function baseProviders(api: unknown, opApi: unknown, toast: { show: ReturnType<typeof vi.fn> }, routeValue: unknown) {
  return [
    provideHttpClient(), provideHttpClientTesting(),
    provideRouter([{ path: 'r/:token/sent', component: SentPage }]),
    { provide: Api, useValue: api },
    { provide: OpApi, useValue: opApi },
    { provide: Toast, useValue: toast },
    { provide: ActivatedRoute, useValue: routeValue },
    { provide: AppDialog, useValue: { confirmLeave: vi.fn(async (): Promise<LeaveChoice> => 'keep') } },
  ];
}

/** The common MOB-25-AC1 checks after the lost answer. */
function expectNotSavedKept(root: HTMLElement, toast: { show: ReturnType<typeof vi.fn> }, field: string, typed: string, successWords: RegExp): void {
  expect(root.textContent ?? '').toContain(NOT_SAVED);
  expect(button(root, /^Retry$/), 'a Retry button').not.toBeNull();
  expect((root.querySelector(field) as HTMLInputElement | HTMLTextAreaElement).value).toBe(typed);
  expect(toast.show).not.toHaveBeenCalled();
  expect(root.textContent ?? '').not.toMatch(successWords);
}

// ================================================================================================ public intake form

describe('MOB-25-AC1 public intake form (scr-wrq-public-form)', () => {
  const FORM: PublicForm = {
    status: 'enabled', emergencyNotice: null, siteName: null, locations: [{ id: 'loc-1', label: 'Pump room' }],
    photosAccepted: false, maxPhotos: 0, formToken: 'form-token-r7b', categories: [],
  };

  it('MOB25_AC1_GivenPublicFormSendWithNoAnswer_WhenShown_ThenNotSavedRetryTextKeptAndNoSuccess', async () => {
    const toast = { show: vi.fn() };
    const { api, opApi, writes } = fakes((p) => (p.includes('/form') ? { ...FORM, locations: [...FORM.locations] } : {}), { referenceCode: 'ABCD2345' });
    TestBed.configureTestingModule({
      providers: baseProviders(api, opApi, toast, { snapshot: { paramMap: convertToParamMap({ token: 'tok-r7b' }), queryParamMap: convertToParamMap({}) } }),
    });
    TestBed.inject(Session).me.set(null);
    const f = TestBed.createComponent(PublicFormPage);
    document.body.appendChild(f.nativeElement);
    try {
      f.detectChanges();
      await settle(f);
      const root = f.nativeElement as HTMLElement;
      type(root, '#pf-what', 'Hand dryer grinding in the north washroom');
      type(root, '#pf-where', 'loc-1', 'change');
      type(root, '#pf-name', 'Rory Reporter');
      type(root, '#pf-mail', 'rory@example.test');
      f.detectChanges();
      submit(root.querySelector('form[data-ww-form="wrq-public-form"]'));
      await settle(f);

      expect(writes.length, 'one send').toBe(1);
      expectNotSavedKept(root, toast, '#pf-what', 'Hand dryer grinding in the north washroom', /Report received|was sent/i);
      expect((root.querySelector('#pf-mail') as HTMLInputElement).value).toBe('rory@example.test');

      button(root, /^Retry$/)!.click();
      await settle(f);
      expect(writes.length, 'Retry sends once more').toBe(2);
      expect(writes[1].path).toBe(writes[0].path);
      expect(writes[1].body).toEqual(writes[0].body); // the same body and the same form token: the server answers the original reference
      expect((writes[1].body as Record<string, unknown>)['formToken']).toBe('form-token-r7b');
      if (writes[0].op) expect(writes[1].op).toBe(writes[0].op);
    } finally {
      f.destroy();
    }
  });
});

// ================================================================================================ triage decline

describe('MOB-25-AC1 triage decline dialog (scr-wrq-detail)', () => {
  const DETAIL = {
    id: 'rq-1', referenceCode: 'ABCD2345', status: 'in_review', statusLabel: 'In review', source: 'staff', siteName: 'North Plant',
    locationLabel: 'Pump room', assetName: null, description: 'Leak under the sink', suggestedUrgency: 'normal', safetyFlag: false,
    submittedAt: '2026-11-04T09:00:00Z', rowVersion: 3, allowedActions: ['decline'], comments: [], history: [], attachments: [],
  };

  it('MOB25_AC1_GivenDeclineWithNoAnswer_WhenShown_ThenNotSavedRetryTextKeptNoSuccessAndRetrySendsTheSameCall', async () => {
    const toast = { show: vi.fn() };
    const { api, opApi, writes } = fakes((p) => {
      if (p === '/requests/rq-1') return { ...DETAIL };
      if (p === '/requests/lookups') return { declineReasons: [{ valueId: 'dr-1', label: 'Not our equipment' }], sites: [], locations: [] };
      return { items: [] };
    }, { ...DETAIL, status: 'declined', allowedActions: [] });
    TestBed.configureTestingModule({
      providers: baseProviders(api, opApi, toast, { paramMap: of(convertToParamMap({ id: 'rq-1' })), snapshot: { paramMap: convertToParamMap({ id: 'rq-1' }), queryParamMap: convertToParamMap({}) }, queryParamMap: of(convertToParamMap({})) }),
    });
    TestBed.inject(Session).me.set(me(['requests.view', 'requests.triage']));
    const app = document.createElement('div');
    app.className = 'ww-app';
    const main = document.createElement('main');
    app.appendChild(main);
    document.body.appendChild(app);
    const f = TestBed.createComponent(RequestDetailPage);
    main.appendChild(f.nativeElement);
    try {
      f.detectChanges();
      await settle(f);
      const root = f.nativeElement as HTMLElement;
      const open = button(root, /^Decline$/);
      expect(open, 'the Decline action').not.toBeNull();
      open!.click();
      await settle(f);
      type(root, '#rq-dc-r', 'dr-1', 'change');
      type(root, '#rq-dc-t', 'This dryer belongs to the landlord; please call them.');
      f.detectChanges();
      submit(root.querySelector('form[data-ww-form="wrq-decline"]'));
      await settle(f);

      expect(writes.length, 'one decline').toBe(1);
      expect(writes[0].path).toBe('/requests/rq-1/decline');
      expectNotSavedKept(root, toast, '#rq-dc-t', 'This dryer belongs to the landlord; please call them.', /declined\. The requester sees/i);
      expect(root.querySelector('form[data-ww-form="wrq-decline"]'), 'the dialog stays open').not.toBeNull();

      button(root, /^Retry$/)!.click();
      await settle(f);
      expect(writes.length, 'Retry sends once more').toBe(2);
      expect(writes[1].path).toBe(writes[0].path);
      expect(writes[1].body).toEqual(writes[0].body); // same reason, message and rowVersion
      if (writes[0].op) expect(writes[1].op).toBe(writes[0].op);
      expect(toast.show).toHaveBeenCalledTimes(1); // the success path once, after the Retry
    } finally {
      f.destroy();
      app.remove();
    }
  });
});

// ================================================================================================ time entry add

@Component({
  imports: [WoTime],
  template: '<ww-wo-time [view]="view()" />',
})
class TimeHost {
  readonly view = signal({
    id: 'wo-1', number: 'WO-000001', title: 'Replace seal', status: 'in_progress', rowVersion: 4, siteTimeZone: 'UTC', assignees: [],
    estimatedHours: null, allowedTransitions: [],
  } as never);
}

describe('MOB-25-AC1 time entry add (scr-wom-time-add)', () => {
  it('MOB25_AC1_GivenAddTimeWithNoAnswer_WhenShown_ThenNotSavedRetryTextKeptNoSuccessAndRetryReusesTheOperationId', async () => {
    const toast = { show: vi.fn() };
    const { api, opApi, writes } = fakes((p) => (p === '/work-orders/wo-1/time' ? { entries: [], lateMarginMinutes: 60 } : { items: [] }), { id: 'te-1' });
    TestBed.configureTestingModule({ providers: baseProviders(api, opApi, toast, { snapshot: { paramMap: convertToParamMap({ id: 'wo-1' }) } }) });
    TestBed.inject(Session).me.set(me(['work_orders.view']));
    const app = document.createElement('div');
    app.className = 'ww-app';
    const main = document.createElement('main');
    app.appendChild(main);
    document.body.appendChild(app);
    const f = TestBed.createComponent(TimeHost);
    main.appendChild(f.nativeElement);
    try {
      f.detectChanges();
      await settle(f);
      const root = f.nativeElement as HTMLElement;
      const open = button(root, /^Add time$/);
      expect(open, 'the Add time action').not.toBeNull();
      open!.click();
      await settle(f);
      type(root, '#ta-h', '1.5');
      type(root, '#ta-n', 'Replaced the coupling insert');
      f.detectChanges();
      submit(root.querySelector('form[data-ww-form="wom-time-add"]'));
      await settle(f);

      expect(writes.length, 'one add').toBe(1);
      expect(writes[0].path).toBe('/work-orders/wo-1/time');
      expect(writes[0].op, 'time add carries a client operation id').toBeTruthy();
      expectNotSavedKept(root, toast, '#ta-n', 'Replaced the coupling insert', /Time added|added for/i);
      expect((root.querySelector('#ta-h') as HTMLInputElement).value).toBe('1.5');

      button(root, /^Retry$/)!.click();
      await settle(f);
      expect(writes.length, 'Retry sends once more').toBe(2);
      expect(writes[1].path).toBe(writes[0].path);
      expect(writes[1].body).toEqual(writes[0].body);
      expect(writes[1].op, 'the same X-Client-Operation-Id, so the server stores one entry').toBe(writes[0].op);
      expect(toast.show).toHaveBeenCalledTimes(1);
    } finally {
      f.destroy();
      app.remove();
    }
  });
});
