import { whenIn } from '../records/common';
import { ACCESS_ADMIN, Access, open, seen, text } from './reports-spec-kit';
import { CATALOG_URL, catalog } from './reports-spec-kit-r3';

/**
 * Run 7 review fix round 2, item 38 part 2 (QA qa14, red first). report-exports.ts untilText ("Available until {date}") formats the expiry
 * with the organization time zone helper whenIn (features/records/common.ts) instead of a hard-coded America/Chicago Intl date. The spec
 * kit signs in an organization whose defaultTimeZone is America/Chicago, so the expected text is whenIn(expiresAt, 'America/Chicago')
 * ("2026-12-11 08:10 CST"); today the screen shows "Dec 11, 2026".
 */

afterEach(() => { seen.length = 0; });

const EXPORTS_URL = '/api/v1/reports/exports';
const ACCESS_EXPORT = { ...ACCESS_ADMIN, exportCsv: true } as Access;
const EXPIRES = '2026-12-11T14:10:00Z';

const ready = () => ({
  id: 'x2', state: 'ready', reportKind: 'catalog', reportCode: 'RW-WO-01', savedReportId: null, title: 'Overdue work orders', rowCount: 11000,
  requestedAt: '2026-11-11T14:00:00Z', finishedAt: '2026-11-11T14:10:00Z', expiresAt: EXPIRES, failureCode: null, message: null, fileLink: '/api/v1/reports/exports/x2/file',
});

describe('FIX2_38 My exports: Available until in the organization zone (whenIn)', () => {
  it('FIX2_38 GivenAReadyExport_WhenMyExportsShows_ThenAvailableUntilUsesWhenInWithTheOrganizationZone', async () => {
    const o = await open('/reports/catalog', { [CATALOG_URL]: catalog(), [EXPORTS_URL]: [ready()] }, undefined, ACCESS_EXPORT);
    const t = [...o.el.querySelectorAll('table')].find((x) => text(x.querySelector('caption')) === 'My exports');
    expect(t, 'My exports').toBeTruthy();
    const row = text(t!.querySelector('tbody tr'));
    expect(row).toContain(`Available until ${whenIn(EXPIRES, 'America/Chicago')}`);
  });

  it('FIX2_38 sibling GivenAQueuedExport_WhenMyExportsShows_ThenNoAvailableUntil (pin)', async () => {
    const o = await open('/reports/catalog', { [CATALOG_URL]: catalog(), [EXPORTS_URL]: [{ ...ready(), state: 'queued', expiresAt: null, fileLink: null }] }, undefined, ACCESS_EXPORT);
    expect(text(o.el)).not.toContain('Available until');
  });
});
