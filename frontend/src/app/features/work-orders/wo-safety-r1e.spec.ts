import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { ExecuteView, StartWarning } from './models-r4b';
import { WoSafety } from './wo-safety';

/**
 * Run 12 R1e (SAF-20, SAF-22, SAF-35-AC2; S8, S15): the work order safety panel shows a procedure's lockout item with its revision and
 * effective date (or the note that acknowledgment pins it), its print page link with the work order, the newer-revision banner the server
 * answers after acknowledgment, and the authorized-employee warnings a start answered (warnings only). Fixtures are synthetic.
 */

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

function mount(items: unknown[], startWarnings: StartWarning[] = []) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Toni Tech', email: 'tech@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions: ['work_orders.view', 'work_orders.execute'], sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const view = {
    id: 'wo1', number: 'WO-4100', title: 'Press guard', status: 'in_progress', siteId: 's1', siteTimeZone: 'America/Chicago', rowVersion: 3,
    safety: { items, permits: [], acknowledged: true, acknowledgedByName: 'Toni Tech', acknowledgedAt: '2026-11-12T15:00:00Z' },
  } as unknown as ExecuteView;
  const f = TestBed.createComponent(WoSafety);
  f.componentRef.setInput('view', view);
  f.componentRef.setInput('startWarnings', startWarnings);
  f.detectChanges();
  return f.nativeElement as HTMLElement;
}

describe('R1e work order safety panel: procedure revisions and start warnings', () => {
  it('SAF22_PANEL_GivenAPinnedProcedureWithANewerRevision_WhenShown_ThenRevisionEffectiveBannerAndPrintLink', () => {
    const el = mount([{ id: 'i1', kind: 'loto', text: 'LOTO-PRESS-3', required: true, documentId: 'd1', documentRevisionId: 'r2', revisionNo: 2, effectiveDate: '2026-11-10',
      newerRevisionExists: true, banner: 'A newer revision (3, effective 2026-11-12) has been approved' }]);
    expect(text(el.querySelector('[data-testid="loto-revision"]'))).toBe('Procedure revision 2, effective 2026-11-10');
    expect(text(el.querySelector('[data-testid="loto-banner"]'))).toContain('A newer revision (3, effective 2026-11-12) has been approved');
    const a = el.querySelector('a[href*="/safety/procedures/d1/print"]') as HTMLAnchorElement;
    expect(a?.getAttribute('href')).toBe('/safety/procedures/d1/print?rev=2&workOrderId=wo1');
  });

  it('SAF20_PANEL_GivenAnUnpinnedProcedure_WhenShown_ThenTheAcknowledgmentPinsNote', () => {
    const el = mount([{ id: 'i1', kind: 'loto', text: 'LOTO-PRESS-3', required: true, documentId: 'd1', revisionNo: null, newerRevisionExists: false }]);
    expect(text(el.querySelector('[data-testid="loto-revision"]'))).toBe('Pinned to the revision in force when you acknowledge.');
    expect(el.querySelector('[data-testid="loto-banner"]')).toBeNull();
  });

  it('SAF35_PANEL_GivenStartWarnings_WhenShown_ThenEachMessageIsListedAndAHazardItemIsUnchanged', () => {
    const el = mount([{ id: 'i2', kind: 'hazard', text: 'Pinch point', required: true }],
      [{ code: 'not_authorized', userId: 'u-me', documentId: 'd1', identifier: 'LOTO-PRESS-3', message: 'Toni Tech is not recorded as authorized for LOTO-PRESS-3.' }]);
    expect(text(el.querySelector('[data-testid="start-warnings"]'))).toContain('Toni Tech is not recorded as authorized for LOTO-PRESS-3.');
    expect(el.querySelector('[data-testid="loto-revision"]'), 'a hazard item has no procedure line').toBeNull();
    expect(text(el)).toContain('Pinch point');
  });
});
