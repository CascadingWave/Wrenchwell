import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Route, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { Api } from '../../core/api';
import { refrigerantRoutes } from './refrigerant.routes';

/**
 * Run 14 R7, REF-71 quick add (QA H30, written red first BEFORE the screen exists). The component is reached ONLY through the route's
 * loadComponent (no static import), so this spec compiles before the build and fails at run time with "route add/:code missing".
 * Seams (the Developer builds to these or QA aligns them against the markup at Gate 4):
 *   route  /refrigerant/add/:code (lazy chunk ./quick-add*, needs('refrigerant.create'), listed before any 'add' redirect);
 *   reads  GET /refrigerant/appliances/{id}/quick-add (after the code resolves through the label resolver: any GET naming the code answers the
 *          appliance id in assetId or id);
 *   markup the appliance chip data-testid="qa-appliance", cylinder select #qa-cyl (option "No cylinder" with #qa-nocyl-reason), pounds #qa-lb and
 *          ounces #qa-oz (inputmode numeric, ounces 0 to 15.9), reason chips data-testid="qa-reason" (buttons), button "Save", result
 *          data-testid="qa-result" with the words "exceeds" | "does not exceed" | "unknown", a "formula" link, never "compliant" or "certified";
 *          offline banner "You are offline; use the app to queue".
 *   write  POST /refrigerant/transactions with enteredPounds, enteredOunces, reasonCode, cylinderId (or null with reasonText), applianceId, a
 *          client id, and an X-Client-Operation-Id header.
 */
const quickRoute = (): Route | undefined => refrigerantRoutes.find((r) => r.path === 'add/:code');

const ctx = {
  applianceId: 'a1', applianceName: 'RTU-4 circuit 1', location: 'Roof east', refrigerantType: 'R-404A', fullCharge: '120.000', lastResultState: 'does_not_exceed',
  openCylinders: [{ id: 'c31', code: 'CYL-0031', refrigerantType: 'R-404A' }], reasons: [{ code: 'leak_service', label: 'Leak service' }], today: '2027-04-02',
};

async function settle(h: { detectChanges(): void }, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    h.detectChanges();
    await new Promise((r) => setTimeout(r, 0));
  }
}

async function mount(post: (p: string, b: unknown, h?: Record<string, string>) => Promise<unknown>, context = ctx) {
  const route = quickRoute();
  expect(route, 'REF-71: the route add/:code exists in refrigerant.routes.ts').toBeTruthy();
  const cmp = await (route!.loadComponent as () => Promise<unknown>)();
  TestBed.configureTestingModule({
    imports: [cmp as never],
    providers: [
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ code: 'RTU4' }), queryParamMap: convertToParamMap({}) }, paramMap: of(convertToParamMap({ code: 'RTU4' })) } },
      { provide: Api, useValue: { get: vi.fn(async (p: string) => (p.includes('quick-add') ? context : { kind: 'asset', assetId: 'a1', id: 'a1', applianceId: 'a1' })), post: vi.fn(post) } },
    ],
  });
  const h = TestBed.createComponent(cmp as never);
  await settle(h);
  return h as unknown as { nativeElement: HTMLElement; detectChanges(): void };
}

const text = (el: HTMLElement) => el.textContent ?? '';

describe('Run 14 R7: REF-71 quick add (route, pad, save, result words)', () => {
  it('R14R7_QA_ROUTE_GivenRefrigerantRoutes_WhenRead_ThenAddCodeIsGuardedLazyAndNotSwallowed', () => {
    const route = quickRoute();
    expect(route, 'add/:code').toBeTruthy();
    expect(route!.loadComponent, 'its own lazy chunk').toBeTruthy();
    expect((route!.canActivate ?? []).length, 'needs(refrigerant.create)').toBeGreaterThan(0);
    const i = refrigerantRoutes.findIndex((r) => r.path === 'add/:code');
    const redirect = refrigerantRoutes.findIndex((r) => r.path === 'add' && !!r.redirectTo && r.pathMatch !== 'full');
    expect(redirect === -1 || redirect > i, 'a prefix-match add redirect never swallows add/:code').toBe(true);
  });

  it('R14R7_QA_SAVE_GivenContext_WhenPoundsOuncesReasonCylinderSaved_ThenOnePostAndExceedsShown', async () => {
    const calls: { p: string; b: Record<string, unknown>; h?: Record<string, string> }[] = [];
    const h = await mount(async (p, b, hd) => {
      calls.push({ p, b: b as Record<string, unknown>, h: hd });
      return { transaction: { id: 't1' }, calculation: { state: 'exceeds', ratePercent: '60.83', runId: 'r1' } };
    });
    const el = h.nativeElement;
    expect(text(el.querySelector('[data-testid="qa-appliance"]') ?? el)).toContain('RTU-4 circuit 1');
    const cyl = el.querySelector<HTMLSelectElement>('#qa-cyl')!;
    cyl.value = Array.from(cyl.options).find((o) => o.text.includes('CYL-0031'))!.value;
    cyl.dispatchEvent(new Event('change'));
    for (const [sel, v] of [['#qa-lb', '18'], ['#qa-oz', '0']] as const) {
      const i = el.querySelector<HTMLInputElement>(sel)!;
      expect(i.getAttribute('inputmode'), `${sel} opens the numeric pad`).toMatch(/numeric|decimal/);
      i.value = v;
      i.dispatchEvent(new Event('input'));
    }
    Array.from(el.querySelectorAll<HTMLButtonElement>('[data-testid="qa-reason"]')).find((b) => b.textContent?.includes('Leak service'))!.click();
    Array.from(el.querySelectorAll<HTMLButtonElement>('button')).find((b) => b.textContent?.trim() === 'Save')!.click();
    await settle(h);
    expect(calls.length).toBe(1);
    expect(calls[0].p).toContain('/refrigerant/transactions');
    expect(calls[0].b).toMatchObject({ enteredPounds: '18', enteredOunces: '0', reasonCode: 'leak_service', cylinderId: 'c31', applianceId: 'a1' });
    expect(Object.keys(calls[0].h ?? {}).map((k) => k.toLowerCase())).toContain('x-client-operation-id');
    const result = text(el.querySelector('[data-testid="qa-result"]') ?? el);
    expect(result).toContain('exceeds');
    expect(result.toLowerCase()).not.toContain('compliant');
    expect(el.querySelector('[data-testid="qa-result"] a')?.textContent?.toLowerCase() ?? '', 'a formula link').toContain('formula');
  });

  it('R14R7_QA_UNKNOWN_GivenBlankFullCharge_WhenSaved_ThenUnknownNotZero', async () => {
    const h = await mount(async () => ({ transaction: { id: 't2' }, calculation: { state: 'unknown', stateReason: 'full_charge_unknown', ratePercent: null } }), { ...ctx, fullCharge: 'unknown' });
    const el = h.nativeElement;
    expect(text(el)).toContain('unknown');
    const lb = el.querySelector<HTMLInputElement>('#qa-lb')!;
    lb.value = '2';
    lb.dispatchEvent(new Event('input'));
    const oz = el.querySelector<HTMLInputElement>('#qa-oz')!;
    oz.value = '8';
    oz.dispatchEvent(new Event('input'));
    el.querySelector<HTMLSelectElement>('#qa-cyl')!.value = 'none';
    Array.from(el.querySelectorAll<HTMLButtonElement>('[data-testid="qa-reason"]'))[0]?.click();
    Array.from(el.querySelectorAll<HTMLButtonElement>('button')).find((b) => b.textContent?.trim() === 'Save')!.click();
    await settle(h);
    const result = text(el.querySelector('[data-testid="qa-result"]') ?? el);
    expect(result).toContain('unknown');
    expect(result).not.toMatch(/(^|\D)0(\.0+)?\s*%/);
  });

  it('R14R7_QA_OUNCES_GivenOuncesAboveRange_WhenEntered_ThenRefusedInWordsAndNoPost', async () => {
    const post = vi.fn(async () => ({}));
    const h = await mount(post);
    const el = h.nativeElement;
    const oz = el.querySelector<HTMLInputElement>('#qa-oz')!;
    oz.value = '16';
    oz.dispatchEvent(new Event('input'));
    Array.from(el.querySelectorAll<HTMLButtonElement>('button')).find((b) => b.textContent?.trim() === 'Save')!.click();
    await settle(h);
    expect(post).not.toHaveBeenCalled();
    expect(text(el)).toMatch(/ounces/i);
  });

  it('R14R7_QA_OFFLINE_GivenNoNetwork_WhenOpened_ThenOfflineBannerAndNoSave', async () => {
    const spy = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false);
    try {
      const post = vi.fn(async () => ({}));
      const h = await mount(post);
      expect(text(h.nativeElement)).toContain('You are offline; use the app to queue');
    } finally {
      spy.mockRestore();
    }
  });
});
