import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { safetyRoutes } from './safety.routes';

/**
 * Run 12 R1g (QA, red first): findings of the R1 runtime validation (dev_scratch\r1\runtime_validation_r1.md).
 * D2 (SAF-17, SAF-35; Developer ruling reversing fork F645): /safety/no-procedure and /safety/authorization-warnings open on the site chosen in
 *    the shell's site switcher (Session.siteId, as the site-scoped report pages do: scheduling/pln-backlog.ts picks the switcher's site) and
 *    never send GET /assets/no-procedure or GET /qualifications/warnings without siteId (the API answers 422 "Choose the site."); the
 *    "All my sites" option is removed. With the switcher on all sites ('') for a multi-site person, either the page asks for a site without
 *    calling the API or it calls with one of the person's own sites (the pln-backlog fallback): what is pinned is "no request without siteId".
 * D3 (SAF-16): the procedure list's Status badge and the detail's status line show the human label of the document status "current" (the label
 *    the asset documents tab uses for it: rec.docs.currentState "Current", core/strings/asset-records.ts), never the raw code "current".
 * Synthetic fixtures; no procedure text.
 */

const S1 = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const S2 = { id: 's2', name: 'North Plant', shortCode: 'NP', city: 'Thibodaux', country: 'US', timeZone: 'America/Chicago', status: 'active' };

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

@Component({ template: '' })
class Blank {}

/** The site ids asked of <target> (null = sent without siteId; with siteGate a request without one is refused 422 as the API does); every other GET in the table is answered from it. */
async function openRecording(url: string, permissions: string[], switcher: string, target: string, answer: unknown, table: Record<string, unknown> = {}, siteGate = true) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'safety', children: safetyRoutes }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  const session = TestBed.inject(Session);
  session.me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [S1, S2],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  session.siteId.set(switcher); // the shell's site switcher ('' = all of the person's sites)
  const asked: (string | null)[] = [];
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  const round = async () => {
    for (const r of http.match((x) => x.method === 'GET' && path(x) === target)) {
      const site = r.request.params.get('siteId');
      asked.push(site === null || site === '' ? null : site);
      if (site || !siteGate) r.flush(answer as object);
      else r.flush({ type: 'urn:wrenchwell:problem:validation', title: 'Invalid', status: 422, errors: { siteId: ['Choose the site.'] } }, { status: 422, statusText: 'Unprocessable' });
    }
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    await tick();
    h.detectChanges();
  };
  for (let i = 0; i < 8; i++) await round();
  await nav;
  for (let i = 0; i < 12; i++) await round();
  return { el: h.routeNativeElement as HTMLElement, h, http, asked };
}

const NO_PROC = { items: [{ assetId: 'a1', name: 'Press 3', tag: 'PRS-3', siteId: 's2', flaggedBy: 'u2', flaggedAt: '2026-11-10T15:00:00Z' }], count: 1 };
const WARNINGS = { items: [{ shownAt: '2026-11-12T15:00:00Z', userId: 'u3', userName: 'Lee Park', workOrderId: 'w1', documentId: 'd1', codes: ['not_authorized'],
  checkAt: 'assignment', acknowledged: false, overrideReason: null }] };
const PEOPLE = { '/api/v1/users': { items: [{ id: 'u2', fullName: 'Sam Ortiz' }] } };
const LIST = { items: [{ id: 'd1', identifier: 'LOTO-PRESS-3', title: 'Press 3', kind: 'energy_control_procedure', siteId: 's2', currentRevisionNo: 1, effectiveDate: '2026-11-10', status: 'current' }] };
const OWN = new Set(['s1', 's2']);

const siteOptions = (el: HTMLElement) => [...el.querySelectorAll('select[name="siteId"] option')].map((o) => text(o));

// ================================================================================================ D2

describe('R1g D2 Safety report pages default to the switcher site and never ask without one', () => {
  it('D2_NOPROC_GivenSwitcherOnNorthPlant_WhenOpened_ThenAskedForNorthPlantOnlyAndNoAllSitesOption', async () => {
    const o = await openRecording('/safety/no-procedure', ['assets.view'], 's2', '/api/v1/assets/no-procedure', NO_PROC, PEOPLE);
    expect(o.asked.length, 'the list is read on open').toBeGreaterThan(0);
    expect(o.asked[0], 'the first request carries the switcher\'s site').toBe('s2');
    expect(o.asked.filter((s) => s === null), 'no request without siteId (the API refuses it 422)').toEqual([]);
    expect(siteOptions(o.el), 'the "All my sites" option is removed (F645 reversed)').not.toContain('All my sites');
    expect(text(o.el.querySelector('tbody tr'))).toContain('PRS-3 Press 3');
  });

  it('D2_NOPROC_GivenSwitcherOnAllSites_WhenOpened_ThenNoRequestWithoutSiteId', async () => {
    const o = await openRecording('/safety/no-procedure', ['assets.view'], '', '/api/v1/assets/no-procedure', NO_PROC, PEOPLE);
    expect(o.asked.filter((s) => s === null), `no request without siteId; asked: ${JSON.stringify(o.asked)}`).toEqual([]);
    expect(o.asked.every((s) => s !== null && OWN.has(s)), 'any request names one of the person\'s own sites').toBe(true);
    expect(siteOptions(o.el)).not.toContain('All my sites');
  });

  it('D2_WARN_GivenSwitcherOnNorthPlant_WhenOpened_ThenAskedForNorthPlantOnlyAndNoAllSitesOption', async () => {
    const o = await openRecording('/safety/authorization-warnings', ['qualifications.view'], 's2', '/api/v1/qualifications/warnings', WARNINGS, { '/api/v1/procedures': LIST });
    expect(o.asked.length, 'the warnings are read on open').toBeGreaterThan(0);
    expect(o.asked[0], 'the first request carries the switcher\'s site').toBe('s2');
    expect(o.asked.filter((s) => s === null), 'no request without siteId (the API refuses it 422)').toEqual([]);
    expect(siteOptions(o.el), 'the "All my sites" option is removed (F645 reversed)').not.toContain('All my sites');
    expect(text(o.el.querySelector('tbody tr'))).toContain('Lee Park');
  });

  it('D2_WARN_GivenSwitcherOnAllSites_WhenOpened_ThenNoRequestWithoutSiteId', async () => {
    const o = await openRecording('/safety/authorization-warnings', ['qualifications.view'], '', '/api/v1/qualifications/warnings', WARNINGS, { '/api/v1/procedures': LIST });
    expect(o.asked.filter((s) => s === null), `no request without siteId; asked: ${JSON.stringify(o.asked)}`).toEqual([]);
    expect(o.asked.every((s) => s !== null && OWN.has(s)), 'any request names one of the person\'s own sites').toBe(true);
    expect(siteOptions(o.el)).not.toContain('All my sites');
  });
});

// ================================================================================================ D3

const REV1 = { id: 'r1', revisionNo: 1, state: 'approved', headerRecordId: 'h1', effectiveDate: '2026-11-10', approvedBy: 'u2', approvedByName: 'Sam Ortiz', createdBy: 'u2',
  minorEdit: false, revisionNote: null };
const VIEW = {
  id: 'd1', identifier: 'LOTO-PRESS-3', title: 'Press 3', kind: 'energy_control_procedure', siteId: 's2', status: 'current', currentRevisionNo: 1,
  revisions: [REV1], header: { identifier: 'LOTO-PRESS-3', form: 'structured' }, entries: [], links: [],
};
const HEADER = {
  id: 'h1', recordTypeCode: 'energy_control_procedure', recordTypeName: 'Energy control procedure (header)', siteId: 's2', assetId: null, title: 'LOTO-PRESS-3', status: 'approved',
  fields: { identifier: 'LOTO-PRESS-3', form: 'structured' }, recordVersion: 3, rowVersion: 7, closedAt: '2026-11-10T15:00:00Z', sealedRegulated: false, addenda: [], signatures: [],
  lockedAt: '2026-11-10T15:00:00Z', layoutVersion: 2,
  layout: { layoutVersion: 2, fields: [{ code: 'identifier', label: 'Procedure identifier', kind: 'text', required: true, maxLength: 40 }], entryKinds: [], statuses: [], lockOnSigning: true },
};

describe('R1g D3 the document status "current" is shown with its label', () => {
  it('D3_LIST_GivenStatusCurrent_WhenListed_ThenBadgeSaysCurrentNotTheRawCode', async () => {
    const o = await openRecording('/safety/procedures', ['documents.view'], 's2', '/api/v1/procedures', LIST, { '/api/v1/packs/notices': [] }, false);
    const cells = [...o.el.querySelectorAll('tbody tr td')].map(text);
    expect(cells.length, 'the procedure row is listed').toBeGreaterThan(0);
    const status = cells[cells.length - 1];
    expect(status, 'the Status column shows the label used for a current document').toBe('Current');
    expect(text(o.el.querySelector('tbody')), 'never the raw code').not.toMatch(/\bcurrent\b/);
  });

  it('D3_DETAIL_GivenStatusCurrent_WhenOpened_ThenStatusLineSaysCurrentNotTheRawCode', async () => {
    const o = await openRecording('/safety/procedures/d1', ['documents.view', 'pack_records.view'], 's2', '/api/v1/procedures/d1', VIEW, {
      '/api/v1/pack-records/h1': HEADER, '/api/v1/pack-records/types': [], '/api/v1/users': { items: [{ id: 'u2', fullName: 'Sam Ortiz' }] }, '/api/v1/packs/notices': [],
    }, false);
    const line = text(o.el.querySelector('.ww-pagehead .ww-sub'));
    expect(line, 'the status line is shown').not.toBe('');
    expect(line, 'the status line starts with the label of a current document').toMatch(/^Current\b/);
    expect(line, 'never the raw code').not.toMatch(/\bcurrent\b/);
  });
});
