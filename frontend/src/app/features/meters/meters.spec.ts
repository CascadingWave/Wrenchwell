import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';
import { Session } from '../../core/session';
import { AssetActionDialog } from '../assets/dialogs';
import { localInZone, sourceLink, zonedToMs } from '../assets/models';
import { MeterHistoryPage } from './meter-history';
import { AssetMetersSection, readingDone } from './meters-section';
import {
  AssetMeters, DailyPage, MeterDetail, MeterSummary, ReadingPage, change, defaultMeter, enterReadingDialog, num, parseNumber, readingErrors, reasonDialog,
} from './models';

const ZONE = 'America/Chicago';
const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: ZONE };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Pat Planner', email: 'planner@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

function type(el: HTMLElement, selector: string, value: string): void {
  const input = el.querySelector(selector) as HTMLInputElement;
  input.value = value;
  input.dispatchEvent(new Event('input'));
  input.dispatchEvent(new Event('change'));
}

const HOURS: MeterSummary = {
  id: 'm1', assetId: 'a1', name: 'Run hours', kind: 'cumulative', unitValueId: 'u-h', unitCode: 'hours', unitLabel: 'Hours', source: 'manual', rolloverValue: null,
  plausibleMin: null, plausibleMax: null, status: 'active', currentEpochNo: 1, current: { id: 'r2', value: 4120, lifetimeValue: 4120, observedAt: '2026-10-30T13:00:00Z', source: 'manual' },
  needsReasonCount: 1, latestNeedsReasonId: 'r3', latestNeedsReasonValue: 4090, hasReadings: true, rowVersion: 3,
};
const ODO: MeterSummary = {
  ...HOURS, id: 'm2', name: 'Odometer', unitCode: 'miles', unitLabel: 'Miles', rolloverValue: 1_000_000, current: null, needsReasonCount: 0, latestNeedsReasonId: null,
  latestNeedsReasonValue: null, hasReadings: false,
};

describe('meter helpers (AST-22)', () => {
  it('formats readings without rounding and changes with a sign', () => {
    expect(num(4120.5)).toBe('4,120.5');
    expect(num(0.000001)).toBe('0.000001');
    expect(num(null)).toBe('-');
    expect(change(8.5)).toBe('+8.5');
    expect(change(-3)).toBe('-3');
    expect(change(null)).toBe('-');
  });

  it('parses typed numbers and refuses anything else (boundary checklist)', () => {
    expect(parseNumber('1,200.5')).toBe(1200.5);
    expect(parseNumber(' 0 ')).toBe(0);
    expect(parseNumber('')).toBeNaN();
    expect(parseNumber('   ')).toBeNaN();
    expect(parseNumber('12a')).toBeNaN();
    expect(parseNumber('1e5')).toBeNaN();
  });

  it('checks a reading: required, number, not negative on a cumulative meter, below the rollover value, not in the future', () => {
    const now = Date.parse('2026-10-30T15:00:00Z');
    const at = localInZone(now - 3600_000, ZONE);
    expect(readingErrors({ value: '', observedAt: at }, HOURS, ZONE, now)).toEqual({ value: 'This field is required.' });
    expect(readingErrors({ value: 'ten', observedAt: at }, HOURS, ZONE, now)).toEqual({ value: 'Enter a number.' });
    expect(readingErrors({ value: '-1', observedAt: at }, HOURS, ZONE, now)).toEqual({ value: 'A cumulative reading cannot be negative.' });
    expect(readingErrors({ value: '-1', observedAt: at }, { kind: 'gauge', rolloverValue: null }, ZONE, now)).toEqual({});
    expect(readingErrors({ value: '1000000', observedAt: at }, ODO, ZONE, now)).toEqual({ value: 'The reading must be below the rollover value of 1,000,000.' });
    expect(readingErrors({ value: '5', observedAt: localInZone(now + 86_400_000, ZONE) }, HOURS, ZONE, now)).toEqual({ observedAt: 'The observed time cannot be in the future.' });
    expect(readingErrors({ value: '5', observedAt: '' }, HOURS, ZONE, now)).toEqual({ observedAt: 'Enter a date and time.' });
    expect(readingErrors({ value: '5', observedAt: at, note: 'x'.repeat(451) }, HOURS, ZONE, now)).toEqual({ note: 'Use 450 characters or fewer.' });
  });

  it('picks the meter that needs a reason for the action bar, never a retired one', () => {
    expect(defaultMeter([ODO, HOURS])).toBe('m1');
    expect(defaultMeter([{ ...HOURS, status: 'retired' }, ODO])).toBe('m2');
    expect(defaultMeter([])).toBe('');
  });

  it('says what happened to a submitted reading', () => {
    expect(readingDone({ outcome: 'accepted', flags: [] })).toBe('Reading saved.');
    expect(readingDone({ outcome: 'accepted', flags: ['decrease'] })).toBe('Reading saved and flagged: Decrease, needs reason. It needs a reason before it counts.');
    expect(readingDone({ outcome: 'accepted', flags: ['future_time'] })).toBe('Reading saved.');
    expect(readingDone({ outcome: 'accepted', flags: [], rollover: true })).toBe('Reading saved. The meter rolled over; a new epoch started.');
    expect(readingDone({ outcome: 'duplicate', flags: [] })).toBe('This reading was already recorded; nothing new was saved.');
  });

  it('links a daily meter event on the timeline to that meter history (AST-25 S1)', () => {
    expect(sourceLink({ detailRef: 'meter_day:m1:2026-10-30', subjectId: 'a1' } as never)).toEqual({ link: ['/assets', 'a1', 'meters', 'm1'], fragment: 'm-readings' });
  });
});

const SECTION: AssetMeters = { assetId: 'a1', assetLabel: 'AST-000001 Transfer pump', timeZone: ZONE, permissions: { canRecord: true, canEdit: true }, meters: [HOURS, ODO] };

describe('asset record Meters section (scr-ast-asset-detail, AST-22)', () => {
  function sectionBed(permissions: string[]) {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    signInAs(permissions);
    const f = TestBed.createComponent(AssetMetersSection);
    f.componentRef.setInput('assetId', 'a1');
    f.componentInstance.ngOnChanges();
    f.detectChanges();
    return { f, el: f.nativeElement as HTMLElement, http: TestBed.inject(HttpTestingController) };
  }

  it('shows the mockup columns, the current reading, a decrease that needs a reason, and the actions', async () => {
    const { f, el, http } = sectionBed(['meters.view', 'meters.create', 'meters.edit']);
    (await request(http, '/api/v1/meters/lookups')).flush({ units: [], kinds: ['cumulative', 'gauge'], sources: ['manual', 'api', 'csv'], futureToleranceSeconds: 300 });
    (await request(http, '/api/v1/assets/a1/meters')).flush(SECTION);
    await settle(f);
    expect([...el.querySelectorAll('thead th')].map((t) => t.textContent?.trim())).toEqual(['Meter', 'Unit', 'Source', 'Epoch', 'Current reading', 'Flag']); // UX1: sort buttons
    const rows = [...el.querySelectorAll('tbody tr')].map((r) => [...r.querySelectorAll('td')].map((c) => c.textContent?.trim()));
    expect(rows).toEqual([
      ['Run hours', 'Hours', 'Manual', 'Epoch 1', '4,120', '-'],
      ['Run hours', 'Hours', 'Manual', 'Epoch 1', '4,090 (decrease)', 'Needs reason'],
      ['Odometer', 'Miles', 'Manual', 'Epoch 1', 'No readings yet', '-'],
    ]);
    expect(el.querySelector('a.ww-rec')?.getAttribute('href')).toBe('/assets/a1/meters/m1');
    expect([...el.querySelectorAll('.ww-actions .ww-btn')].map((b) => b.textContent?.trim()))
      .toEqual(['Add meter', 'Enter reading', 'Replace meter', 'Correct reading', 'Give reason for decrease']);
    expect(el.querySelector('label[for="mtr-pick"]')?.textContent).toBe('Meter for the actions below');
    expect(el.querySelector('.ww-hint')?.textContent).toBe('Unit is fixed once readings exist. A lower cumulative reading is not current until a reason is given.');
  });

  it('a viewer without meters.create or meters.edit sees no actions; without meters.view nothing is requested', async () => {
    const view = sectionBed(['meters.view']);
    (await request(view.http, '/api/v1/assets/a1/meters')).flush({ ...SECTION, permissions: { canRecord: false, canEdit: false } });
    await settle(view.f);
    expect(view.el.querySelector('.ww-actions')).toBeNull();
    TestBed.resetTestingModule();

    const none = sectionBed([]);
    await settle(none.f);
    none.http.expectNone('/api/v1/assets/a1/meters');
    expect(none.el.textContent).toContain('Meters are not available to your role.');
  });
});

describe('meter dialogs (AST-22)', () => {
  function dialogBed(data: ReturnType<typeof enterReadingDialog>) {
    const close = vi.fn();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), { provide: MAT_DIALOG_DATA, useValue: data }, { provide: MatDialogRef, useValue: { close } }],
    });
    const f = TestBed.createComponent(AssetActionDialog);
    f.detectChanges();
    return { f, el: f.nativeElement as HTMLElement, close, http: TestBed.inject(HttpTestingController) };
  }

  it('enter reading: refuses an empty value without a call, then posts the value, the site-local time as an instant and one idempotency key', async () => {
    const { f, el, close, http } = dialogBed(enterReadingDialog(HOURS, ZONE));
    expect(el.querySelector('h2')?.textContent).toBe('Enter reading for Run hours');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(f);
    expect(el.querySelector('#dlg-value-e')?.textContent).toBe('This field is required.');
    http.expectNone((r) => r.method === 'POST');

    const at = localInZone(Date.now() - 2 * 3600_000, ZONE);
    type(el, '#dlg-value', '4,130.5');
    type(el, '#dlg-observedAt', at);
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    const req = await request(http, '/api/v1/meters/m1/readings', 'POST');
    expect(req.request.body).toMatchObject({ value: 4130.5, observedAt: new Date(zonedToMs(at, ZONE)).toISOString(), note: null });
    expect(req.request.body.sourceRef).toMatch(/^ui:[0-9a-f-]{36}$/);
    req.flush({ outcome: 'accepted', readingId: 'r9', flags: [], current: true, rollover: false });
    await settle(f);
    expect(close).toHaveBeenCalledWith(expect.objectContaining({ readingId: 'r9' }));
  });

  it('give reason: a correction needs the corrected value; the server field error is shown at its field', async () => {
    const { f, el, http } = dialogBed(reasonDialog(HOURS, 'r3', 4090));
    expect(el.querySelector('#dlg-correctedValue')).toBeNull();
    (el.querySelector('#dlg-reason-correction') as HTMLInputElement).click();
    await settle(f);
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(f);
    expect(el.querySelector('#dlg-correctedValue-e')?.textContent).toBe('This field is required.');
    type(el, '#dlg-correctedValue', '4130');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    const req = await request(http, '/api/v1/meter-readings/r3/resolve', 'POST');
    expect(req.request.body).toEqual({ reason: 'correction', correctedValue: 4130, note: null });
    req.flush({ type: 'urn:wrenchwell:problem:validation', title: 'Validation failed', status: 422, detail: 'x', errors: { correctedValue: ['The reading must be below the rollover value of 100.'] } },
      { status: 422, statusText: 'Unprocessable Entity' });
    await settle(f);
    expect(el.querySelector('#dlg-correctedValue-e')?.textContent).toBe('The reading must be below the rollover value of 100.');
  });
});

const DETAIL: MeterDetail = {
  meter: HOURS, assetLabel: 'AST-000001 Transfer pump', assetStatus: 'in_service', timeZone: ZONE, permissions: { canRecord: true, canEdit: true },
  epochs: [{ epochNo: 1, reason: 'initial', startedAt: '2026-10-01T13:00:00Z', endedAt: null, startingOffset: 0 }],
};
const READINGS: ReadingPage = {
  items: [
    { id: 'r3', value: 4090, lifetimeValue: 4090, delta: null, observedAt: '2026-10-30T14:00:00Z', receivedAt: '2026-10-30T14:00:01Z', source: 'manual', sourceRef: 'ui:x', epochNo: 1, flags: ['decrease'], flagReason: null, supersedesReadingId: null, superseded: false, needsReason: true, recordedByName: 'Pat Planner' },
    { id: 'r2', value: 4120, lifetimeValue: 4120, delta: 8.5, observedAt: '2026-10-30T13:00:00Z', receivedAt: '2026-10-30T13:00:01Z', source: 'api', sourceRef: 'plc-2', epochNo: 1, flags: [], flagReason: null, supersedesReadingId: null, superseded: false, needsReason: false, recordedByName: null },
  ],
  total: 2, pageNumber: 1, pageSize: 50, timeZone: ZONE,
};
const DAILY: DailyPage = { items: [{ day: '2026-10-30', readings: 2, min: 4111.5, max: 4120, average: 4115.75, last: 4120, lastLifetime: 4120, usage: 8.5 }], total: 1, pageNumber: 1, pageSize: 31, timeZone: ZONE, kind: 'cumulative', unitLabel: 'Hours' };

describe('meter history screen (AST-22 history, PLT-34)', () => {
  async function open() {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'assets/:id/meters/:meterId', component: MeterHistoryPage }])],
    });
    signInAs(['meters.view', 'meters.create', 'meters.edit']);
    const http = TestBed.inject(HttpTestingController);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/assets/a1/meters/m1');
    (await request(http, '/api/v1/meters/m1')).flush(DETAIL);
    (await request(http, '/api/v1/meters/m1/readings')).flush(READINGS);
    (await request(http, '/api/v1/meters/m1/daily')).flush(DAILY);
    await nav;
    await settle(harness.fixture);
    return { harness, http, el: harness.routeNativeElement as HTMLElement };
  }

  it('shows the summary, daily totals and every reading with its state; a flagged reading offers a reason, values come from the API', async () => {
    const { el } = await open();
    expect(el.querySelector('h1')?.textContent).toBe('Run hours history');
    expect(el.querySelector('[data-testid="current-value"]')?.textContent).toBe('4,120 Hours');
    const daily = [...el.querySelectorAll('table')[0].querySelectorAll('tbody td')].map((c) => c.textContent?.trim());
    expect(daily).toEqual(['2026-10-30', '2', '+8.5', '4,120', '4,120']);
    const readings = el.querySelectorAll('table')[1];
    expect(readings.querySelector('caption')?.textContent).toBe('Readings, newest first');
    const first = [...readings.querySelectorAll('tbody tr')[0].querySelectorAll('td')].map((c) => c.textContent?.trim());
    expect(first[1]).toBe('4,090');
    expect(first[6]).toContain('Needs reason');
    expect(readings.querySelector('tbody tr button')?.getAttribute('aria-label')).toContain('Give a reason for the reading of 4,090');
    const second = [...readings.querySelectorAll('tbody tr')[1].querySelectorAll('td')].map((c) => c.textContent?.trim());
    expect(second.slice(1, 4)).toEqual(['4,120', '+8.5', '4,120']);
    expect(second[6]).toBe('Counted');
  });

  it('entry form: blocks an empty value and a future time without a call, then posts and keeps one key per form until saved', async () => {
    const { harness, http, el } = await open();
    (el.querySelector('#r-value') as HTMLInputElement).value = '';
    el.querySelector('form.ww-form')!.dispatchEvent(new Event('submit'));
    await settle(harness.fixture);
    expect(el.querySelector('#r-value-e')?.textContent).toBe('This field is required.');
    http.expectNone((r) => r.method === 'POST');

    type(el, '#r-value', '4130');
    type(el, '#r-at', localInZone(Date.now() + 2 * 86_400_000, ZONE));
    el.querySelector('form.ww-form')!.dispatchEvent(new Event('submit'));
    await settle(harness.fixture);
    expect(el.querySelector('#r-at-e')?.textContent).toBe('The observed time cannot be in the future.');
    http.expectNone((r) => r.method === 'POST');

    const at = localInZone(Date.now() - 3600_000, ZONE);
    type(el, '#r-at', at);
    el.querySelector('form.ww-form')!.dispatchEvent(new Event('submit'));
    const first = await request(http, '/api/v1/meters/m1/readings', 'POST');
    const key = first.request.body.sourceRef;
    first.flush({ type: 'x', title: 'Service unavailable', status: 503, detail: 'down' }, { status: 503, statusText: 'Unavailable' });
    await settle(harness.fixture);
    el.querySelector('form.ww-form')!.dispatchEvent(new Event('submit'));
    const retry = await request(http, '/api/v1/meters/m1/readings', 'POST');
    expect(retry.request.body.sourceRef).toBe(key); // a retry after a failure cannot store the reading twice
    expect(retry.request.body).toMatchObject({ value: 4130, observedAt: new Date(zonedToMs(at, ZONE)).toISOString() });
  });
});
