import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivePacks, MENU, MenuItem, itemAllowed } from '../../shell/menu';
import { leaveGuard } from '../../shell/dirty';
import { packAdopt, ref } from '../../core/strings/refrigerant';
import { ageDays, toPounds } from './refrigerant-models';
import { quantityLine } from './post-transaction';
import { adoptedLine, newerVersions } from '../config/pack-adopt';
import refrigerantRoutes from './refrigerant.routes';

/**
 * Run 14 R1 (REF-01 to REF-10; spec R1 sections 4.5 and 6; F1313): the exact quantity helper of the post form, the menu visibility rule of
 * the Refrigerant item (refrigerant.view AND the pack on for the person), the lazy route table and the wording rule of the strings.
 */
describe('Run 14 R1 refrigerant: exact quantity (spec 4.5)', () => {
  it('R14R1_QTY_GivenPoundsAndWholeOunces_WhenConverted_ThenTheResultIsExact', () => {
    expect(toPounds('12', '8')).toEqual({ ok: true, pounds: '12.5', exact: '12.5', problem: null });
    expect(toPounds('0', '1').pounds).toBe('0.0625');
    expect(toPounds('', '15').pounds).toBe('0.9375');
    expect(toPounds('3.1234', '').pounds).toBe('3.1234');
    expect(toPounds('1.5', '4').pounds).toBe('1.75');
    expect(toPounds('100', '0').pounds).toBe('100');
  });

  it('R14R1_QTY_GivenHalfAnOunce_WhenConverted_ThenItIsRefusedAsTheServerRefuses', () => {
    const q = toPounds('0', '0.5');
    expect(q.ok).toBe(false);
    expect(q.problem).toBe('quantity_not_exact');
    expect(q.exact).toBe('0.03125');
    expect(toPounds('1.12345', '').problem).toBe('quantity_not_exact');
  });

  it('R14R1_QTY_GivenZeroSixteenOuncesOrText_WhenConverted_ThenEachIsRefusedWithItsCode', () => {
    expect(toPounds('0', '0').problem).toBe('quantity_invalid');
    expect(toPounds('', '').problem).toBe('quantity_invalid');
    expect(toPounds('1', '16').problem).toBe('ounces_out_of_range');
    expect(toPounds('-1', '').problem).toBe('number_invalid');
    expect(toPounds('12 lb', '').problem).toBe('number_invalid');
    expect(toPounds('1e3', '').problem).toBe('number_invalid');
  });

  it('R14R1_QTY_GivenTheForm_WhenTyped_ThenTheLiveLineShowsTheExactResultOrTheRefusal', () => {
    expect(quantityLine('12', '8')).toEqual({ text: '12 lb 8 oz = 12.5 lb', error: false });
    expect(quantityLine('2.25', '')).toEqual({ text: '2.25 lb', error: false });
    expect(quantityLine('', '')).toEqual({ text: '', error: false });
    const half = quantityLine('0', '0.5');
    expect(half.error).toBe(true);
    expect(half.text).toContain('0.03125');
  });

  it('R14R1_AGE_GivenAStartDate_WhenRead_ThenTheAgeIsWholeDays', () => {
    expect(ageDays('2026-11-20', Date.UTC(2026, 10, 24, 15))).toBe(4);
    expect(ageDays(null)).toBeNull();
  });
});

describe('Run 14 R1 refrigerant: menu visibility (F1313)', () => {
  const item = (): MenuItem => MENU.flatMap((g) => g.items).find((i) => i.route === '/refrigerant')!;

  it('R14R1_MENU_GivenTheMenu_WhenRead_ThenTheOneRefrigerantItemNamesItsVerbAndItsPack', () => {
    const all = MENU.flatMap((g) => g.items).filter((i) => i.label === 'Refrigerant');
    expect(all.length).toBe(1);
    expect(item()).toEqual(expect.objectContaining({ permission: 'refrigerant.view', packCode: 'hvac_refrigerant' }));
    expect(MENU.find((g) => g.id === 'assets')!.items).toContain(item());
  });

  it('R14R1_MENU_GivenTheVerbAndThePack_WhenChecked_ThenTheItemShowsOnlyWithBoth', () => {
    const can = new Set(['refrigerant.view']);
    expect(itemAllowed(item(), can, new Set(['hvac_refrigerant']))).toBe(true);
    expect(itemAllowed(item(), can, new Set(['fleet'])), 'pack off').toBe(false);
    expect(itemAllowed(item(), can), 'active packs not read').toBe(false);
    expect(itemAllowed(item(), new Set(), new Set(['hvac_refrigerant'])), 'no verb').toBe(false);
    const fleet = MENU.flatMap((g) => g.items).find((i) => i.route === '/fleet')!;
    expect(itemAllowed(fleet, new Set(['fleet.view'])), 'an item without packCode behaves as before').toBe(true);
  });

  it('R14R1_MENU_GivenTwoSites_WhenTheActivePacksAreRead_ThenEachSiteIsAskedAndTheCodesAreJoined', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    const http = TestBed.inject(HttpTestingController);
    const packs = TestBed.inject(ActivePacks);
    packs.load('u1', ['s1', 's2']);
    const reqs = http.match((r) => r.url === '/api/v1/packs/active');
    expect(reqs.map((r) => r.request.params.get('siteId'))).toEqual(['s1', 's2']);
    reqs[0].flush({ siteId: 's1', items: ['hvac_refrigerant'] });
    reqs[1].flush({ message: 'not found' }, { status: 404, statusText: 'Not Found' });
    for (let i = 0; i < 5; i++) await new Promise((r) => setTimeout(r, 0));
    expect([...packs.codes()]).toEqual(['hvac_refrigerant']);
    packs.load('u1', ['s1', 's2']);
    expect(http.match((r) => r.url === '/api/v1/packs/active').length, 'the same person and sites are not asked again').toBe(0);
    http.verify();
  });
});

describe('Run 14 R1 refrigerant: lazy routes and strings (spec section 6)', () => {
  it('R14R1_ROUTES_GivenTheChildren_WhenRead_ThenEachHasATitleItsVerbAndTheLeaveGuard', () => {
    const pages = refrigerantRoutes.filter((r) => !r.redirectTo);
    // Run 14 R5 (disclosed amendment, F1450): the R3-R5 screens add children; the R1 and R2 screens stay, and EVERY child (now about 29) meets the checks below
    // Run 14 R6 (Orchestrator R5 delta finding 2, disclosed): the FULL child list is pinned in order (a dropped or added screen fails here); R6 adds no child
    // Run 14 R7 (disclosed amendment, REF-71): add/:code (quick add) joins the pinned list after 'provisional' (the 'add' redirect has no component and is filtered out)
    expect(pages.map((r) => r.path)).toEqual([
      'notice', 'appliances', 'appliances/:id', 'post', 'provisional', 'add/:code', 'transactions/:id', 'cylinders', 'cylinders/:id', 'appliances/:id/results', 'appliances/:id/clocks',
      'restated', 'self-test', 'exceedances', 'exceedances/:id', 'confirm-tasks', 'extension-requests/:id', 'settings', 'appliances/:id/inspections',
      'appliances/:id/inspections/start', 'appliances/:id/inspections/release', 'inspections/new', 'ald', 'ald/:id', 'ald/:id/alerts/new', 'plans', 'plans/:id',
      'chronic-leakers', 'epa', 'appliances/:id/retirement',
    ]);
    for (const r of pages) {
      expect(String(r.title)).toMatch(/ - Wrenchwell$/);
      expect(r.canActivate?.length, `guard of ${r.path}`).toBe(1);
      expect(r.canDeactivate ?? []).toContain(leaveGuard);
      expect(r.loadComponent, `lazy ${r.path}`).toBeTruthy();
    }
    expect(refrigerantRoutes.find((r) => r.path === 'notice')!.data).toEqual({ noticeCode: 'refrigerant_applicability' });
  });

  it('R14R1_STRINGS_GivenEveryString_WhenRead_ThenNoneSaysCompliantCertifiedOrApprovedByEpa', () => {
    const text = JSON.stringify([ref, packAdopt]).toLowerCase();
    for (const w of ['compliant', 'compliance', 'certified', 'approved by epa', ' applies']) expect(text, w).not.toContain(w);
  });

  it('R14R1_ADOPT_GivenContentVersions_WhenFiltered_ThenOnlyVersionsNotInForceAndNotOlderAreOffered', () => {
    const v = (id: string, status: string, effectiveFrom: string) =>
      ({ id, version: id, status, effectiveFrom, sourceCitation: null, effectiveTo: null, releasedOn: null, contentsSummary: null });
    const list = [v('1', 'superseded', '2026-01-01'), v('2', 'active', '2026-06-01'), v('3', 'available', '2026-12-01')];
    expect(newerVersions(list).map((x) => x.id)).toEqual(['3']);
  });

  it('R14R1_ADOPT_GivenTheAdoptAnswer_WhenSaved_ThenTheLineNamesWhatWasAppliedAndWhatIsNotYet', () => {
    expect(adoptedLine({ packId: 'p', scope: 'organization', siteId: null, from: '1.0.0', to: '1.1.0', applied: ['rule_values'], notYetApplied: ['gwp_by_type'] }))
      .toBe('The newer content was adopted. Applied: rule_values. Not yet applied by this build: gwp_by_type.');
    expect(adoptedLine(null)).toBe('The newer content was adopted.');
  });
});
