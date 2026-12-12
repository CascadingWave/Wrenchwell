import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PolicyDetailPage } from './retention';

/**
 * Run 12 R6b fix slice (QA28): R6-D4 / F1018 on the retention policy page of a pack permit record type (the shipped permit cse_entry type,
 * table app.work_order_permit, pack safety_permits). F1018 answers its signature levels 200 (the levels or an empty list), so the page asks
 * them at the type's code and shows no error: with an empty list the panel says "No signature level rows." and no alert is on the page; with
 * a level row the row is listed (sibling). The server side (200, never 404, no other organization's rows) is INT Run12 R6bFixTests; these
 * are screen guards (the page code is unchanged by F1018; they are expected green before and after the fix).
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

@Component({ template: '' })
class Blank {}

const CODE = 'safety_permits_permit_cse_entry';
const RT = {
  id: 'rt-cse', code: CODE, name: 'Confined space entry permit', owningModule: 'permits', tableName: 'app.work_order_permit', triggerEvent: 'closed',
  purgeSupported: false, description: 'Permit records', regulated: true, packCode: 'safety_permits', levelNow: 'simple',
  floorValue: 12, floorUnit: 'month', floorCitation: 'Test source', acknowledgment: null,
};
const LEVELS = `/api/v1/records/record-types/${CODE}/signature-levels`;

async function open(levels: unknown) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'records/retention/:id', component: PolicyDetailPage }, { path: '**', component: Blank }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(['records.view', 'records.administer']);
  const table: Record<string, unknown> = { '/api/v1/records/record-types': [RT], '/api/v1/records/policies': [], '/api/v1/records/proposals': [], [LEVELS]: levels };
  const asked: string[] = [];
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/records/retention/rt-cse');
  for (let round = 0; round < 3; round++) {
    for (let i = 0; i < 8; i++) {
      for (const r of http.match((x) => x.method === 'GET')) {
        asked.push(path(r.request));
        if (path(r.request) in table) r.flush(table[path(r.request)] as object);
      }
      await tick();
    }
    if (round === 0) await nav;
    for (let i = 0; i < 6; i++) {
      await tick();
      h.detectChanges();
    }
  }
  return { el: h.routeNativeElement as HTMLElement, asked };
}

describe('Run 12 R6b: the retention page of a pack permit type reads its signature levels without error (R6-D4, F1018)', () => {
  it('R6B_D4_GivenThePermitType_WhenThePageOpens_ThenTheLevelsAreAskedAtItsCodeAndNoErrorShows', async () => {
    const { el, asked } = await open({ items: [] });
    expect(asked).toContain(LEVELS);
    const panel = el.querySelector('[data-testid="signature-level-panel"]');
    expect(panel, 'the signature level panel of a pack-coded type').not.toBeNull();
    expect(text(panel)).toContain('No signature level rows.');
    expect(el.querySelector('[role="alert"]'), 'no error on the page').toBeNull();
  });

  it('R6B_D4_SIBLING_GivenALevelRow_WhenThePageOpens_ThenTheRowIsListed', async () => {
    const row = { id: 'lv1', recordTypeCode: CODE, level: 'simple', effectiveFrom: '2027-01-01', reason: 'QA28 level row', proposedBy: 'u-2', proposedByName: 'Ada Lane',
      proposedAt: '2027-01-01T15:00:00Z', approvedBy: 'u-3', approvedByName: 'Avery Admin', approvedAt: '2027-01-02T15:00:00Z' };
    const { el } = await open({ items: [row] });
    const panel = el.querySelector('[data-testid="signature-level-panel"]');
    expect(text(panel)).toContain('2027-01-01');
    expect(text(panel)).toContain('Ada Lane');
    expect(el.querySelector('[role="alert"]')).toBeNull();
  });
});
