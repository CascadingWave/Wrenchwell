import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, Routes, provideRouter } from '@angular/router';
import { Session } from '../core/session';
import { Preferences } from './preferences';
import { Toast } from './toast';
import { ActivePacks, MENU, SideMenu } from './menu';

/**
 * UX1 Round A: the one menu definition and the side menu (UI Standard v2 rules 9.1 and 9.7; contract "shell/menu.ts"):
 * permission filtering, collapsible groups (only the active group open on first load, toggles saved as menu.groups),
 * aria-current="page" + is-active on the active link, the narrow rail (aria-label and tooltip per link), stars with
 * aria-pressed, a Favorites list (menu.favorites) with Undo on removal, and a Recent list from GET /me/recents.
 *
 * contract assumptions: the rail tooltip is an element with role="tooltip" holding the label; links of a closed group are
 * not rendered or are hidden (the tests open every group before counting links); a recent asset links to /assets/<id>.
 */
@Component({ template: '' })
class Blank {}

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

class FakePreferences {
  readonly store = signal<Record<string, unknown>>({});
  readonly set = vi.fn((key: string, value: unknown) => this.store.update((s) => ({ ...s, [key]: value })));
  readonly load = vi.fn(async () => undefined);
  get<T>(key: string, fallback: T): T {
    const v = this.store()[key];
    return v === undefined ? fallback : (v as T);
  }
}

const allItems = () => MENU.flatMap((g) => g.items);
const allPermissions = () => [...new Set(allItems().map((i) => i.permission).filter((p) => p !== ''))];
const assetsGroup = () => MENU.find((g) => g.id === 'assets')!;
const adminGroup = () => MENU.find((g) => g.id === 'admin')!;
const assetList = () => assetsGroup().items.find((i) => i.route === '/assets') ?? assetsGroup().items[0];

function routes(): Routes {
  const paths = new Set(allItems().map((i) => i.route.replace(/^\//, '').split('?')[0]));
  return [...paths].map((path) => ({ path, component: Blank })).concat([{ path: 'assets/:id', component: Blank }, { path: '**', component: Blank }]);
}

async function settle(): Promise<void> {
  for (let i = 0; i < 5; i++) await new Promise((r) => setTimeout(r, 0));
}

describe('MENU definition (Standard 9.1)', () => {
  it('has the Assets (tile t3) and Admin (tile t1) groups, each item with label, route, icon and permission', () => {
    expect(MENU.map((g) => g.id)).toEqual(expect.arrayContaining(['assets', 'admin']));
    expect(assetsGroup().tile).toBe('t3');
    expect(adminGroup().tile).toBe('t1');
    for (const item of allItems()) {
      expect(item.label.length).toBeGreaterThan(0);
      expect(item.route.startsWith('/')).toBe(true);
      expect(item.icon.length).toBeGreaterThan(0);
      expect(typeof item.permission).toBe('string');
    }
  });

  it('keeps every Run 1 link (label and route), with Records links under Admin', () => {
    const routesInMenu = allItems().map((i) => i.route);
    for (const r of ['/assets', '/assets/transfers', '/assets/data-quality', '/imports', '/admin/teams', '/admin/delegations']) expect(routesInMenu).toContain(r);
    const adminRoutes = adminGroup().items.map((i) => i.route);
    expect(adminRoutes.some((r) => r.startsWith('/records'))).toBe(true);
    expect(assetsGroup().items.some((i) => i.route.startsWith('/records'))).toBe(false);
  });
});

describe('MENU definition, Run 3 R1a work orders (Standard 9.1)', () => {
  it('has the Work orders group (tile t2) with Work orders at /work-orders shown with work_orders.view', () => {
    const g = MENU.find((x) => x.id === 'work_orders')!;
    expect(g).toBeTruthy();
    expect(g.label).toBe('Work orders');
    expect(g.tile).toBe('t2');
    expect(g.items).toContainEqual(expect.objectContaining({ label: 'Work orders', route: '/work-orders', permission: 'work_orders.view' }));
  });

  it('adds Work order types and Work order reasons under Admin (menu label kept free of the words Hold and Cancel so existing Cancel and hold selectors stay unique), shown with work_orders.view', () => {
    const admin = adminGroup().items;
    expect(admin).toContainEqual(expect.objectContaining({ label: 'Work order types', route: '/admin/work-order-types', permission: 'work_orders.view' }));
    expect(admin).toContainEqual(expect.objectContaining({ label: 'Work order reasons', route: '/admin/work-order-reasons', permission: 'work_orders.view' }));
  });
});

describe('SideMenu (Standard 9.1, 9.7)', () => {
  let http: HttpTestingController;
  let prefs: FakePreferences;
  let toast: { show: ReturnType<typeof vi.fn> };
  let f: ComponentFixture<SideMenu>;
  let el: HTMLElement;

  async function open(permissions: string[], stored: Record<string, unknown> = {}, url = '/assets', recents: unknown[] = []): Promise<void> {
    prefs = new FakePreferences();
    prefs.store.set(stored);
    toast = { show: vi.fn() };
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(), provideHttpClientTesting(), provideRouter(routes()),
        { provide: Preferences, useValue: prefs }, { provide: Toast, useValue: toast },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).me.set({
      user: { id: 'u-me', name: 'Pat Planner', email: 'pat@acme.test' }, organization: ORG, permissions, sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    });
    await TestBed.inject(Router).navigateByUrl(url);
    f = TestBed.createComponent(SideMenu);
    el = f.nativeElement;
    document.body.appendChild(el);
    f.detectChanges();
    await settle();
    for (const r of http.match((x) => x.url === '/api/v1/me/recents')) r.flush({ items: recents });
    // Run 6 K293: reports group (the server's access decision; catalog true so the group shows with reports.view)
    for (const r of http.match((x) => x.url.split('?')[0] === '/api/v1/reports/access')) {
      r.flush({ dashboards: true, catalog: true, draftKpi: true, approveKpi: true, editTargets: true, export: true, viewCosts: 'all' });
    }
    // Run 14 R1 (disclosed amendment, F1313): every pack a menu item names is on here (an item with packCode shows only where its pack is on)
    TestBed.inject(ActivePacks).codes.set(new Set(allItems().map((i) => i.packCode ?? '').filter((c) => c)));
    await settle();
    f.detectChanges();
  }

  afterEach(() => el?.remove());

  const header = (label: string) => [...el.querySelectorAll('button[aria-expanded]')].find((b) => b.textContent?.includes(label)) as HTMLButtonElement | undefined;
  const links = (route: string) => [...el.querySelectorAll(`a[href="${route}"]`)] as HTMLAnchorElement[];
  // Developer, UX1 F22: the star is named by its text "Favorite: <label>" (mockup) and aria-pressed carries pinned or not
  const star = (name: string, pressed?: boolean) => [...el.querySelectorAll('button[aria-pressed]')].find((b) => b.textContent?.trim() === name && (pressed === undefined || b.getAttribute('aria-pressed') === String(pressed))) as HTMLButtonElement | undefined;
  const hrefs = () => new Set([...el.querySelectorAll('a[href]')].map((a) => a.getAttribute('href')!));

  it('shows only items whose permission the person holds (empty permission = everyone); a group with no visible item is not shown', async () => {
    const only = assetList().permission;
    await open([only], { 'menu.groups': MENU.map((g) => g.id) });
    const expected = new Set(allItems().filter((i) => i.permission === '' || i.permission === only).map((i) => i.route));
    expect(hrefs()).toEqual(expected);
    for (const g of MENU) {
      const visible = g.items.some((i) => i.permission === '' || i.permission === only);
      expect(!!header(g.label)).toBe(visible);
    }
  });

  it('with every permission, every MENU route is shown once', async () => {
    await open(allPermissions(), { 'menu.groups': MENU.map((g) => g.id) });
    expect(hrefs()).toEqual(new Set(allItems().map((i) => i.route)));
  });

  it('first load without stored menu.groups: only the group holding the active route is open', async () => {
    await open(allPermissions(), {}, assetList().route);
    expect(header(assetsGroup().label)!.getAttribute('aria-expanded')).toBe('true');
    expect(header(adminGroup().label)!.getAttribute('aria-expanded')).toBe('false');
  });

  it('Developer F23: on a page outside every group (Home) with nothing stored, every group is open', async () => {
    await open(allPermissions(), {}, '/');
    for (const g of MENU) expect(header(g.label)!.getAttribute('aria-expanded')).toBe('true');
  });
  it('Developer F23b: with nothing stored, navigating later only adds the group of the new page; none closes by itself', async () => {
    await open(allPermissions(), {}, '/');
    await TestBed.inject(Router).navigateByUrl(adminGroup().items[0].route);
    await settle();
    f.detectChanges();
    for (const g of MENU) expect(header(g.label)!.getAttribute('aria-expanded')).toBe('true');
    expect(prefs.set).not.toHaveBeenCalledWith('menu.groups', expect.anything());
  });

  it('group headers are buttons; toggling one updates aria-expanded and saves menu.groups', async () => {
    await open(allPermissions(), {}, assetList().route);
    const admin = header(adminGroup().label)!;
    expect(admin.tagName).toBe('BUTTON');
    admin.click();
    f.detectChanges();
    expect(header(adminGroup().label)!.getAttribute('aria-expanded')).toBe('true');
    expect(prefs.set).toHaveBeenCalledWith('menu.groups', expect.arrayContaining(['assets', 'admin']));

    header(assetsGroup().label)!.click();
    f.detectChanges();
    expect(header(assetsGroup().label)!.getAttribute('aria-expanded')).toBe('false');
    const last = prefs.set.mock.calls.filter((c) => c[0] === 'menu.groups').at(-1)![1] as string[];
    expect(last).toContain('admin');
    expect(last).not.toContain('assets');
  });

  it('the active link carries aria-current="page" and is-active; others do not', async () => {
    await open(allPermissions(), { 'menu.groups': MENU.map((g) => g.id) }, assetList().route);
    const active = links(assetList().route)[0];
    expect(active.getAttribute('aria-current')).toBe('page');
    expect(active.classList.contains('is-active')).toBe(true);
    const other = allItems().find((i) => i.route !== assetList().route)!;
    expect(links(other.route)[0].hasAttribute('aria-current')).toBe(false);
    expect(links(other.route)[0].classList.contains('is-active')).toBe(false);
  });

  it('narrow rail (menu.narrow): each link has aria-label = its label and a tooltip with the label', async () => {
    await open(allPermissions(), { 'menu.narrow': true, 'menu.groups': MENU.map((g) => g.id) });
    for (const item of allItems()) {
      const a = links(item.route)[0];
      expect(a).toBeTruthy();
      expect(a.getAttribute('aria-label')).toBe(item.label);
    }
    const tips = [...el.querySelectorAll('[role="tooltip"]')].map((t) => t.textContent?.trim());
    for (const item of allItems()) expect(tips).toContain(item.label);
  });

  it('each item has a star with aria-pressed and the accessible name "Favorite: <label>"', async () => {
    await open(allPermissions(), { 'menu.groups': MENU.map((g) => g.id) });
    for (const item of allItems()) {
      const s = star(`Favorite: ${item.label}`, false);
      expect(s).toBeTruthy();
      expect(s!.getAttribute('aria-pressed')).toBe('false');
    }
  });

  it('starring an item saves menu.favorites and shows it in the Favorites list at the top', async () => {
    const item = assetList();
    await open(allPermissions(), { 'menu.groups': MENU.map((g) => g.id) });
    const before = links(item.route).length;
    star(`Favorite: ${item.label}`, false)!.click();
    f.detectChanges();
    expect(prefs.set).toHaveBeenCalledWith('menu.favorites', [item.route]);
    const pressed = star(`Favorite: ${item.label}`, true);
    expect(pressed).toBeTruthy();
    expect(pressed!.getAttribute('aria-pressed')).toBe('true');
    expect(el.textContent).toContain('Favorites');
    expect(links(item.route).length).toBe(before + 1);
    // the Favorites list comes before the groups
    const favLink = links(item.route)[0];
    const firstHeader = header(MENU[0].label)!;
    expect(favLink.compareDocumentPosition(firstHeader) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('removing a favorite saves the shorter list and offers Undo through Toast, which restores it at the same position', async () => {
    const items = allItems().slice(0, 3);
    const favorites = items.map((i) => i.route);
    await open(allPermissions(), { 'menu.groups': MENU.map((g) => g.id), 'menu.favorites': favorites });
    expect(el.textContent).toContain('Favorites');
    const target = items[1];
    const s = star(`Favorite: ${target.label}`, true)!;
    expect(s.getAttribute('aria-pressed')).toBe('true');
    s.click();
    f.detectChanges();
    expect(prefs.set).toHaveBeenLastCalledWith('menu.favorites', [favorites[0], favorites[2]]);
    expect(toast.show).toHaveBeenCalledTimes(1);
    const [message, undo] = toast.show.mock.calls[0] as [string, () => void | Promise<void>];
    expect(message).toContain(target.label);
    expect(typeof undo).toBe('function');
    await undo();
    f.detectChanges();
    expect(prefs.set).toHaveBeenLastCalledWith('menu.favorites', favorites);
    expect(star(`Favorite: ${target.label}`, true)).toBeTruthy();
  });

  it('a favorite the person may no longer open is not shown', async () => {
    const restricted = allItems().find((i) => i.permission !== '' && i.permission !== assetList().permission)!;
    await open([assetList().permission], { 'menu.favorites': [restricted.route, assetList().route] });
    expect(links(restricted.route).length).toBe(0);
    expect(links(assetList().route).length).toBeGreaterThan(0);
  });

  it('shows a Recent list from GET /me/recents under Favorites', async () => {
    await open(allPermissions(), { 'menu.favorites': [assetList().route] }, '/assets', [
      { kind: 'asset', id: 'a1', title: 'CWP-01 Chilled water pump', meta: 'Main Plant / Room 1' },
    ]);
    expect(el.textContent).toContain('Recent');
    const recent = links('/assets/a1')[0];
    expect(recent).toBeTruthy();
    expect(recent.textContent).toContain('CWP-01 Chilled water pump');
    const fav = links(assetList().route)[0];
    expect(fav.compareDocumentPosition(recent) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });
});
