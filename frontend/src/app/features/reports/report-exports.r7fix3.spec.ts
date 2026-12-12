import { TestBed } from '@angular/core/testing';
import { Session } from '../../core/session';
import { whenIn } from '../records/common';
import { ACCESS_ADMIN, Access, open, seen, step, text } from './reports-spec-kit';
import { CATALOG_URL, catalog } from './reports-spec-kit-r3';

/**
 * Run 7 Gate 4 fix loop, item 41 part (QA qa19, red first). report-exports.ts reads the organization zone once at construction
 * (orgZone() into a private field); the review asks for a computed signal over Session.me, so a session whose organization
 * defaultTimeZone changes after the screen is built shows "Available until" in the NEW zone. The spec kit signs in America/Chicago;
 * the test then sets the session's organization to Asia/Tokyo (a zone whose rendering of EXPIRES differs from Chicago's).
 */

afterEach(() => { seen.length = 0; });

const EXPORTS_URL = '/api/v1/reports/exports';
const ACCESS_EXPORT = { ...ACCESS_ADMIN, exportCsv: true } as Access;
const EXPIRES = '2026-12-11T14:10:00Z';

const ready = () => ({
  id: 'x3', state: 'ready', reportKind: 'catalog', reportCode: 'RW-WO-01', savedReportId: null, title: 'Overdue work orders', rowCount: 11000,
  requestedAt: '2026-11-11T14:00:00Z', finishedAt: '2026-11-11T14:10:00Z', expiresAt: EXPIRES, failureCode: null, message: null, fileLink: '/api/v1/reports/exports/x3/file',
});

const mineRow = (el: HTMLElement) => {
  const t = [...el.querySelectorAll('table')].find((x) => text(x.querySelector('caption')) === 'My exports');
  expect(t, 'My exports').toBeTruthy();
  return text(t!.querySelector('tbody tr'));
};

describe('FIX3_41 My exports: the organization zone follows the session (computed)', () => {
  it('FIX3_41 GivenMyExportsShown_WhenTheSessionOrganizationZoneChanges_ThenAvailableUntilFollowsTheNewZone', async () => {
    const o = await open('/reports/catalog', { [CATALOG_URL]: catalog(), [EXPORTS_URL]: [ready()] }, undefined, ACCESS_EXPORT);
    expect(mineRow(o.el), 'precondition: the Chicago text first').toContain(`Available until ${whenIn(EXPIRES, 'America/Chicago')}`);
    expect(whenIn(EXPIRES, 'Asia/Tokyo'), 'precondition: the two zones render differently').not.toBe(whenIn(EXPIRES, 'America/Chicago'));

    const session = TestBed.inject(Session);
    const me = session.me()!;
    session.me.set({ ...me, organization: { ...me.organization, defaultTimeZone: 'Asia/Tokyo' } });
    await step(o);

    expect(mineRow(o.el)).toContain(`Available until ${whenIn(EXPIRES, 'Asia/Tokyo')}`);
  });

  it('FIX3_41 sibling GivenNoZoneChange_WhenMyExportsShown_ThenChicagoTextStays (pin)', async () => {
    const o = await open('/reports/catalog', { [CATALOG_URL]: catalog(), [EXPORTS_URL]: [ready()] }, undefined, ACCESS_EXPORT);
    await step(o);
    expect(mineRow(o.el)).toContain(`Available until ${whenIn(EXPIRES, 'America/Chicago')}`);
  });
});
