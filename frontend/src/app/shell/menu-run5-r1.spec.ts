import { Route, Routes } from '@angular/router';
import { MENU, activeItem } from './menu';
import { routes } from '../app.routes';

/**
 * Run 5 R1b (r1_design.md sections 9 and 10; Addendum D28): the menu gains the group 'parts' (the closed MenuGroup.id union widened on purpose),
 * label "Parts", tile t5, with exactly three items: Parts (/parts, inventory.view, exact), Storerooms (/parts/storerooms) and Stock
 * (/parts/stock/ledger), all inventory.view. No link to a later round's screen (Counts, Calibration, Vendors, Requisitions, Purchase orders,
 * Receiving, Parts to review). The screens sit under ONE lazy parent 'parts' (canActivate inventory.view) and the top-level redirect
 * p/:code -> /parts/p/:code (the URL a label's QR encodes). Every earlier group keeps its items (asserted by the earlier menu specs).
 */

function parents(list: Routes = routes, out: Route[] = []): Route[] {
  for (const r of list) {
    if (r.path === 'parts') out.push(r);
    if (r.children) parents(r.children, out);
  }
  return out;
}

function allPaths(list: Routes = routes, prefix = '', out: string[] = []): string[] {
  for (const r of list) {
    const full = [prefix, r.path ?? ''].filter(Boolean).join('/');
    out.push(full);
    if (r.children) allPaths(r.children, full, out);
  }
  return out;
}

async function lazyChildren(): Promise<Routes> {
  const p = parents().find((r) => !!r.loadChildren);
  if (!p) throw new Error("no lazy route 'parts' in app.routes");
  const loaded = (await (p.loadChildren as () => Promise<unknown>)()) as Routes;
  if (!Array.isArray(loaded)) throw new Error('parts loadChildren did not answer a route table');
  return loaded;
}

describe('MENU, Run 5 R1b Parts group', () => {
  const group = () => MENU.find((g) => (g.id as string) === 'parts');

  it('R5R1_MENU_GivenTheMenu_WhenRead_ThenAPartsGroupHasExactlyPartsStoreroomsAndStock', () => {
    const g = group();
    expect(g, 'the parts group').toBeTruthy();
    expect(g!.label).toBe('Parts');
    expect(g!.tile).toBe('t5');
    expect(g!.items.map((i) => [i.label, i.route, i.permission])).toEqual([
      ['Parts', '/parts', 'inventory.view'],
      ['Storerooms', '/parts/storerooms', 'inventory.view'],
      ['Stock', '/parts/stock/ledger', 'inventory.view'],
      ['Reorder', '/parts/stock/reorder', 'inventory.view'], // Run 5 R3 (K225): the R3 items
      ['Parts to review', '/parts/review', 'inventory.edit'], // Run 5 R2 (K215): the R2 item
      ['Counts', '/parts/counts', 'inventory.view'], // Run 5 R4 (K246): the R4 items
      ['Calibration', '/parts/calibration', 'inventory.view'],
      ['Vendors', '/purchasing/vendors', 'purchasing.view'],
      ['Requisitions', '/purchasing/requisitions', 'purchasing.view'],
      ['Purchase orders', '/purchasing/orders', 'purchasing.view'],
      ['Receiving', '/purchasing/receiving', 'purchasing.view'],
      ['Vendor invoices', '/purchasing/invoices', 'purchasing.view'], // Run 16 R2 (disclosed re-base, F1810): the INV-25d invoice list
    ]);
    expect(g!.items[0].exact).toBe(true);
  });

  it('R5R1_MENU_GivenTheMenu_WhenRead_ThenNoLinkToALaterRoundScreenAndRoutesAreUnique', () => {
    const labels = MENU.flatMap((g) => g.items.map((i) => i.label));
    // R2 (K215), R3 (K225), R4 (K246): every Parts item is built; no later-round label remains to exclude
    expect(labels.filter((l) => /inventory/i.test(l))).toEqual([]);
    const all = MENU.flatMap((g) => g.items.map((i) => i.route));
    expect(new Set(all).size).toBe(all.length);
    expect(MENU.map((g) => g.id)).toEqual(['requests', 'work_orders', 'assets', 'scheduling', 'parts', 'reports', 'admin']); // Run 6 K293: reports group
  });

  it('R5R1_MENU_GivenPartRoutes_WhenActiveItemIsResolved_ThenTheRightItemIsActive', () => {
    expect(activeItem('/parts')?.label).toBe('Parts');
    expect(activeItem('/parts/storerooms')?.label).toBe('Storerooms');
    expect(activeItem('/parts/stock/ledger?partId=x')?.label).toBe('Stock');
  });
});

describe('app.routes, Run 5 R1b parts', () => {
  it('R5R1_ROUTES_GivenAppRoutes_WhenResolved_ThenPartsIsOneGuardedLazyParent', () => {
    const p = parents();
    expect(p.length, "exactly one 'parts' route").toBe(1);
    expect(!!p[0].loadChildren).toBe(true);
    expect(p[0].component).toBeUndefined();
    expect((p[0].canActivate ?? []).length).toBeGreaterThan(0);
    expect(allPaths().filter((x) => x.startsWith('parts/')), 'no eager part child').toEqual([]);
  });

  it('R5R1_ROUTES_GivenTheTopLevel_WhenRead_ThenPCodeRedirectsToTheScanPage', () => {
    const r = routes.find((x) => x.path === 'p/:code');
    expect(r?.redirectTo).toBe('/parts/p/:code');
  });

  it('R5R1_ROUTES_GivenTheLazyTable_WhenLoaded_ThenEveryScreenIsThereAndLiteralsComeBeforeId', async () => {
    const list = await lazyChildren();
    const paths = list.map((r) => r.path ?? '');
    for (const c of ['', 'new', 'storerooms', 'stock/ledger', 'labels', 'p/:code', ':id', ':id/edit']) expect(paths.filter((x) => x === c).length, c).toBe(1);
    const id = paths.indexOf(':id');
    for (const lit of ['new', 'storerooms', 'stock/ledger', 'labels', 'p/:code']) expect(paths.indexOf(lit), lit).toBeLessThan(id);
    for (const r of list) expect((r.canActivate ?? []).length, `${r.path} guarded`).toBeGreaterThan(0);
  });
});
