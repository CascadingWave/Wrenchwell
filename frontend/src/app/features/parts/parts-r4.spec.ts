import { imp } from '../../core/strings/imports';
import { MENU } from '../../shell/menu';
import { pur } from '../purchasing/pur-strings';
import { INVENTORY_FORMS, qtyIn } from './parts-models';
import { partRoutes } from './parts.routes';
// Run 6 K310: byNextDue is removed (CO-R6-5: the calibration list keeps the server's order), so it is no longer imported
import {
  CountLineView, CountReviewLine, CountSheetView, actionState, claimFree, counterLine, countProgress, exportHref, instrumentsOf, isSystemKey, lineForCode, needsWaive,
  parseCount, pointErrors, pointResult, readReview,
} from './parts-r4-models';
import { p4 } from './parts-r4-strings';

/**
 * Run 5 R4b, the pure logic of the counts and calibration screens (r4_design.md sections 4 and 5; K227-K241): the counter never sees a system
 * quantity (K230: the counter view drops snapshot, expected and variance even if a response carried them; a submitted review without them is
 * read by a counter, so the decisions are disabled with "approver_is_counter"), counted quantities parse to 4 decimals, a code finds its line,
 * the waive note rule, the calibration point checks, the instrument order by next due, the export links, the copy rule (never "compliant" or
 * "certified"), the exact step headings and copy, the form keys, the menu entries, the routes and the import template labels.
 */

const LINE = (o: Partial<CountLineView> = {}): CountLineView => ({
  id: 'l1', partId: 'p1', partNumber: 'SK-20', description: 'Bearing', unitCode: 'EA', binId: 'b1', binCode: 'A-03-2', round: 1, recountsLineId: null, current: true,
  countedQuantity: null, countedByName: null, countedAt: null, recountRequested: false, posted: false, ...o,
});
const RLINE = (o: Partial<CountReviewLine> = {}): CountReviewLine => ({
  id: 'l1', partId: 'p1', partNumber: 'SK-20', description: 'Bearing', unitCode: 'EA', binId: 'b1', binCode: 'A-03-2', round: 1, current: true, snapshotQuantity: 137,
  countedQuantity: 136, countedByName: 'Robin Storeroom', expectedQuantity: 137, varianceQuantity: -1, overThreshold: false, recountRequested: false, adjustTransactionId: null, ...o,
});
const SHEET = (o: Partial<CountSheetView> = {}): CountSheetView => ({
  id: 's1', number: 'CNT-000001', state: 'submitted', tier: 'adhoc', periodKey: null, blind: true, storeroomId: 'r1', storeroomCode: 'MAIN-ST', siteId: 'site1',
  scheduledDate: '2026-11-08', note: null, plannedActorKind: 'human', plannedByName: null, createdAt: '2026-11-08T08:00:00Z', startedAt: null, startedByName: null,
  submittedAt: null, submittedByName: null, approvedAt: null, approvedByName: null, waiveNote: null, rejectedAt: null, rejectedByName: null, rejectedReason: null,
  postedAt: null, postedByName: null, cancelledAt: null, cancelledByName: null, cancelledReason: null, callerCounted: false, lines: [LINE({ countedQuantity: 136 })],
  allowedActions: ['approve', 'reject', 'cancel'], rowVersion: 1, ...o,
});

const strings = (o: unknown): string[] =>
  typeof o === 'string' ? [o] : Array.isArray(o) ? o.flatMap(strings) : o && typeof o === 'object' ? Object.values(o).flatMap(strings) : [];

describe('Run 5 R4b counts and calibration logic', () => {
  it('R5R4_CNT_GivenALineWithSystemQuantities_WhenShownToTheCounter_ThenOnlyCountedValuesRemain', () => {
    const v = counterLine(RLINE());
    expect(Object.keys(v).filter(isSystemKey)).toEqual([]);
    expect(v.countedQuantity).toBe(136);
    expect(['snapshotQuantity', 'expectedQuantity', 'variance', 'systemQuantity'].every(isSystemKey)).toBe(true);
    expect(isSystemKey('countedQuantity')).toBe(false);
  });

  it('R5R4_CNT_GivenTheReviewAnswer_WhenReadForACounterOrAnApprover_ThenOnlyTheApproverGetsVariancesAndDecisions', () => {
    const counter = SHEET({ callerCounted: true, allowedActions: ['cancel'] });
    expect(readReview(counter)).toEqual({ sheet: counter, reviewLines: null, recountOverThreshold: false });
    expect(actionState(counter, 'approve')).toEqual({ enabled: false, why: p4.review.reasons['approver_is_counter'] });
    const approver = { sheet: SHEET(), reviewLines: [RLINE()], variancePercentRule: 2, varianceValueUsdRule: 100, recountOverThreshold: true };
    const r = readReview(approver);
    expect([r.reviewLines?.length, r.recountOverThreshold]).toEqual([1, true]);
    expect(actionState(r.sheet, 'approve')).toEqual({ enabled: true, why: null });
    expect(actionState(SHEET({ allowedActions: [] }), 'approve').why).toBe(p4.review.reasons['missing_count_permission']);
  });

  it('R5R4_QTY_GivenAQuantityAndItsUnitScale_WhenFormatted_ThenNoTrailingZerosBeyondTheUnit', () => {
    expect([qtyIn(137, 0), qtyIn(136, 0), qtyIn(-1, 0)]).toEqual(['137', '136', '-1']);
    expect([qtyIn(18.927, 3), qtyIn(18.927, 4), qtyIn(2.5, 2), qtyIn(12, null)]).toEqual(['18.927', '18.927', '2.5', '12']);
    expect([qtyIn(1.23456, null), qtyIn(null, 0)]).toEqual(['1.2346', '-']);
  });

  it('R5R4_CNT_GivenTypedQuantities_WhenParsed_ThenZeroOrMoreWithAtMostFourDecimals', () => {
    expect([parseCount('136'), parseCount('0'), parseCount('12.5000'), parseCount(' ')]).toEqual([136, 0, 12.5, null]);
    expect([parseCount('-1'), parseCount('1.23456'), parseCount('abc')]).toEqual(['bad', 'bad', 'bad']);
    expect(countProgress([LINE({ countedQuantity: 0 }), LINE({ id: 'l2' })])).toEqual({ done: 1, total: 2 });
  });

  it('R5R4_CNT_GivenAScannedCode_WhenLookedUp_ThenTheBinOrPartLineIsFound', () => {
    const lines = [LINE(), LINE({ id: 'l2', partNumber: 'HYD-46', binCode: 'A-03-3' })];
    expect(lineForCode(lines, 'a-03-3')?.id).toBe('l2');
    expect(lineForCode(lines, 'SK-20')?.id).toBe('l1');
    expect(lineForCode(lines, 'GSK-4410')).toBeNull();
  });

  it('R5R4_CNT_GivenAnOverThresholdLine_WhenTheRuleAsksForARecount_ThenAWaiveNoteIsAsked', () => {
    expect(needsWaive([RLINE({ overThreshold: true })], true)).toBe(true);
    expect(needsWaive([RLINE({ overThreshold: true })], false)).toBe(false);
    expect(needsWaive([RLINE({ overThreshold: true, recountRequested: true })], true)).toBe(false);
    expect(needsWaive([RLINE({ overThreshold: true, current: false })], true)).toBe(false);
    expect(needsWaive([RLINE()], true)).toBe(false);
  });

  it('R5R4_CAL_GivenReadings_WhenChecked_ThenNumbersUnitAndNonNegativeTolerances', () => {
    expect(pointErrors({ nominal: '10', unit: 'bar', asFound: '10.01', asLeft: '', tolPlus: '0.05', tolMinus: '0.05' })).toEqual({});
    expect(pointErrors({ nominal: 'x', unit: ' ', asFound: '', asLeft: 'y', tolPlus: '-1', tolMinus: '' }))
      .toEqual({ nominal: 'number', unit: 'unit', asFound: 'number', asLeft: 'number', tolPlus: 'tol', tolMinus: 'tol' });
  });

  it('R5R4_CAL_GivenListRows_WhenSortedAndOffered_ThenNeverCalibratedFirstAndOneInstrumentPerAsset', () => {
    const row = (assetId: string, rowKind: string, nextDue: string | null) => ({ id: assetId + rowKind, rowKind, number: null, state: null, assetId, assetName: 'Gauge ' + assetId,
      assetTag: 'PG-' + assetId, siteId: 's1', siteName: 'North Plant', className: null, performedOn: null, result: null, nextDue, status: 'current', followUpWorkOrderId: null });
    const rows = [row('a', 'record', '2027-05-01'), row('b', 'instrument', null), row('c', 'record', '2026-10-01'), row('a', 'record', '2026-05-01')];
    // Run 6 K310: the client by-next-due sort is gone (CO-R6-5, K306: the server orders the calibration list; parts-r4-co5.spec.ts proves it)
    expect(instrumentsOf(rows)).toEqual([{ assetId: 'a', label: 'PG-a Gauge a' }, { assetId: 'b', label: 'PG-b Gauge b' }, { assetId: 'c', label: 'PG-c Gauge c' }]);
    expect([pointResult({ foundInTolerance: true, leftInTolerance: null }), pointResult({ foundInTolerance: false, leftInTolerance: true }),
      pointResult({ foundInTolerance: false, leftInTolerance: null })]).toEqual(['In tolerance', 'Out as found, in tolerance as left', 'Out of tolerance']);
  });

  it('R5R4_EXP_GivenFilters_WhenTheExportLinkIsBuilt_ThenEmptyValuesAreDropped', () => {
    expect(exportHref('/inventory/counts/export.csv', { state: 'posted', storeroomId: '', mine: false })).toBe('/api/v1/inventory/counts/export.csv?state=posted');
    expect(exportHref('/inventory/parts/export.csv')).toBe('/api/v1/inventory/parts/export.csv');
  });

  it('R5R4_COPY_GivenTheStrings_WhenRead_ThenTheExactCopyAndNoComplianceClaim', () => {
    expect(p4.wizard.blindCopy).toBe('Blind count: the expected quantity is hidden.');
    expect(p4.wizard.emptyBin).toBe('Enter 0 if the bin is empty.');
    expect(p4.wizard.steps.map((n, i) => `Step ${i + 1} of 4: ${n}`)).toEqual(
      ['Step 1 of 4: Choose the count', 'Step 2 of 4: Count by scan', 'Step 3 of 4: Review variances', 'Step 4 of 4: Submit for approval']);
    expect([p4.wizard.submit, p4.review.approve, p4.review.post, p4.review.system]).toEqual(['Submit counts', 'Approve variances', 'Post count', 'System quantity']);
    expect([p4.record.record, p4.record.saveDraft, p4.record.approve, p4.asset.instrument]).toEqual(['Record calibration', 'Save draft', 'Approve and seal', 'Measuring instrument']);
    expect(claimFree(strings(p4))).toBe(true);
    expect(claimFree(['The gauge is certified'])).toBe(false);
    expect(pur.common.exportCsv).toBe('Export CSV');
  });

  it('R5R4_FORMS_GivenInventoryForms_WhenRead_ThenTheR4KeysAreThereAndUnique', () => {
    const v = Object.values(INVENTORY_FORMS);
    for (const k of ['cnt-wizard', 'cnt-review', 'cnt-reject', 'cnt-cancel', 'cal-record', 'ast-instrument']) expect(v, k).toContain(k);
    expect(new Set(v).size).toBe(v.length);
  });

  it('R5R4_MENU_GivenTheMenu_WhenRead_ThenThePartsGroupHasCountsAndCalibration', () => {
    const items = MENU.find((g) => (g.id as string) === 'parts')!.items.map((i) => [i.label, i.route, i.permission]);
    expect(items).toContainEqual(['Counts', '/parts/counts', 'inventory.view']);
    expect(items).toContainEqual(['Calibration', '/parts/calibration', 'inventory.view']);
  });

  it('R5R4_ROUTES_GivenThePartsRoutes_WhenRead_ThenCountsAndCalibrationComeBeforeThePartId', () => {
    const paths = partRoutes.map((r) => r.path);
    for (const p of ['counts', 'counts/new/step/:n', 'counts/:id/review', 'calibration', 'calibration/new', 'calibration/:id']) {
      expect(paths, p).toContain(p);
      expect(paths.indexOf(p), `${p} before ':id'`).toBeLessThan(paths.indexOf(':id'));
    }
  });

  it('R5R4_IMP_GivenTheImportKinds_WhenRead_ThenTheInventoryTemplatesHaveLabels', () => {
    expect([imp.kinds['parts'], imp.kinds['stock_levels'], imp.kinds['vendors']]).toEqual(['Parts', 'Stock levels', 'Vendors']);
  });
});
