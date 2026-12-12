import { Route } from '@angular/router';
import { MENU } from '../../shell/menu';
import { WOM_FORM_KEYS } from '../work-orders/form-keys';
import { WRQ_FORM_KEYS } from './form-keys';
import { requestPublicRoutes, requestStaffRoutes } from './requests.routes';

/**
 * Run 3 R3a (QA, red first; R3a contract "Frontend"): route and form-key definitions of the round. Only existing exports are
 * imported, so this file compiles before the round; it is red until the builder adds the route and keys.
 * - scr-wrq-convert is a lazily loaded page at /requests/:id/convert, guarded (a permission guard on canActivate).
 * - The form keys of the round: "wrq-convert" (scr-wrq-convert) and "wrq-public-reply" (scr-wrq-public-status Reply, the
 *   mockup's data-ww-form); request and work order keys stay unique.
 * - The initial bundle is at its budget: the round adds no menu entry (no route of the menu points at a convert page) and the
 *   public status route stays lazily loaded.
 */
const staff = (path: string): Route | undefined => requestStaffRoutes.find((r) => r.path === path);

describe('request routes, Run 3 R3a', () => {
  it('has the convert page at requests/:id/convert, lazily loaded and guarded', () => {
    const convert = staff('requests/:id/convert');
    expect(convert).toBeTruthy();
    expect(typeof convert!.loadComponent).toBe('function');
    expect(convert!.component).toBeUndefined();
    expect(convert!.canActivate?.length ?? 0).toBeGreaterThan(0);
    expect(convert!.title).toMatch(/Convert/);
  });

  it('keeps the request detail route and the public status page lazily loaded', () => {
    expect(typeof staff('requests/:id')?.loadComponent).toBe('function');
    const status = requestPublicRoutes[0].children?.find((r) => r.path === 'status');
    expect(typeof status?.loadComponent).toBe('function');
  });

  it('adds no menu entry for the round (budget: no route to a convert page in the menu)', () => {
    expect(MENU.flatMap((g) => g.items).some((i) => /convert/.test(i.route))).toBe(false);
  });
});

describe('form keys, Run 3 R3a', () => {
  it('adds wrq-convert and wrq-public-reply and keeps all keys unique', () => {
    expect(WRQ_FORM_KEYS).toContain('wrq-convert');
    expect(WRQ_FORM_KEYS).toContain('wrq-public-reply');
    const all = [...WRQ_FORM_KEYS, ...WOM_FORM_KEYS];
    expect(new Set(all).size).toBe(all.length);
  });
});
