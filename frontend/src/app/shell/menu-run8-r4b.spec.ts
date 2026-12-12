import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { Session } from '../core/session';
import { MENU, SideMenu, activeItem } from './menu';
import { Preferences } from './preferences';
import { Toast } from './toast';

/**
 * Run 8 R4b (QA, red first; MR8-21, K8-50): the devices items are ADDED to the existing Admin group (no new group id, so the group-id specs
 * stay untouched), in the order of the screen design's shell (design/ui-spec/assets/shell.js line 139: Devices, Mobile settings, Held entries,
 * after the earlier admin items). Permissions: Devices and Held entries devices.view (K8-50: the quarantine list is devices.view as the server
 * is); Mobile settings devices.administer (QA reading of the BUILT server: GET /devices/settings requires devices.administer
 * (DeviceEndpoints.cs), so a devices.view link would open a refused page; the mockup's "view needs devices.view" is superseded - flagged).
 * Active item (mockups' data-active): the device page highlights Devices; push settings highlights Mobile settings; conflicts highlights
 * its own item. K8-62(1): a 4th Admin item "Sync conflicts" (/admin/devices/conflicts, work_orders.edit) so a planner (work_orders.edit, no
 * devices.*) has a menu path to conflicts (the mockup's data-active "Held entries" never reached them).
 * Count specs that pin the admin/total menu size (menu-run4-r6b, -r7b, -r8) are amended as DISCLOSED edits (+4, Run 8 K8-50/K8-62).
 */
@Component({ template: '' })
class Blank {}

const DEVICE_ITEMS: [string, string, string][] = [
  ['Devices', '/admin/devices', 'devices.view'],
  ['Mobile settings', '/admin/devices/settings', 'devices.administer'],
  ['Held entries', '/admin/devices/quarantine', 'devices.view'],
  ['Sync conflicts', '/admin/devices/conflicts', 'work_orders.edit'],
];

const admin = () => MENU.find((g) => (g.id as string) === 'admin')!;
const all = () => MENU.flatMap((g) => g.items.map((i) => ({ ...i, group: g.id as string })));

describe('MENU, Run 8 R4b devices items (K8-50)', () => {
  it('R8R4B_MENU_GivenTheAdminGroup_WhenRead_ThenTheFourDeviceItemsAreItsLastItemsInTheShellOrder', () => {
    // Run 9 R6-FIX (disclosed amendment, register K755): after the rebase the merged Administration group ends with Run 8's four device items
    // followed by Run 9's three items (Clock version changes, Calculations, Review templates); the device items are the four right after
    // Automation, in the shell order (was: the last four items of the group)
    const items = admin().items;
    const at = items.findIndex((i) => i.route === '/admin/automation');
    expect(at, 'Automation is in Administration').toBeGreaterThanOrEqual(0);
    const tail = items.slice(at + 1, at + 5).map((i) => [i.label, i.route, i.permission]);
    expect(tail).toEqual(DEVICE_ITEMS);
  });

  it('R8R4B_MENU_GivenTheMenu_WhenRead_ThenNoNewGroupRoutesUniqueAndEachDeviceRouteOnce', () => {
    expect(MENU.map((g) => g.id), 'no new group (K8-50)').toEqual(['requests', 'work_orders', 'assets', 'scheduling', 'parts', 'reports', 'admin']);
    const routes = all().map((i) => i.route);
    expect(new Set(routes).size).toBe(routes.length);
    expect(all().filter((i) => i.route.startsWith('/admin/devices')).map((i) => i.group)).toEqual(['admin', 'admin', 'admin', 'admin']);
    expect(all().some((i) => i.route.startsWith('/devices')), 'no /devices prefix item (conflicts folded into admin/devices)').toBe(false);
  });

  it('R8R4B_MENU_GivenDeviceUrls_WhenActiveItemIsResolved_ThenTheMockupsDataActive', () => {
    expect(activeItem('/admin/devices')?.label).toBe('Devices');
    expect(activeItem('/admin/devices/d1')?.label, 'scr-dev-detail data-active="Devices"').toBe('Devices');
    expect(activeItem('/admin/devices/settings')?.label).toBe('Mobile settings');
    expect(activeItem('/admin/devices/push-settings')?.label, 'scr-dev-push-settings data-active="Mobile settings"').toBe('Mobile settings');
    expect(activeItem('/admin/devices/quarantine')?.label).toBe('Held entries');
    expect(activeItem('/admin/devices/conflicts')?.label, 'K8-62(1): its own item').toBe('Sync conflicts');
    // earlier admin items keep theirs
    expect(activeItem('/admin/automation')?.label).toBe('Automation');
    expect(activeItem('/admin/users')?.route).toBe('/admin/users');
  });
});

class FakePreferences {
  readonly store = signal<Record<string, unknown>>({});
  readonly set = vi.fn((key: string, value: unknown) => this.store.update((s) => ({ ...s, [key]: value })));
  readonly load = vi.fn(async () => undefined);
  get<T>(key: string, fallback: T): T {
    const v = this.store()[key];
    return v === undefined ? fallback : (v as T);
  }
}

const settle = async () => { for (let i = 0; i < 6; i++) await new Promise((r) => setTimeout(r, 0)); };

describe('SideMenu, Run 8 R4b devices links (MR8-21-AC3)', () => {
  let f: ComponentFixture<SideMenu>;
  let el: HTMLElement;

  async function open(permissions: string[]): Promise<void> {
    const prefs = new FakePreferences();
    prefs.store.set({ 'menu.groups': MENU.map((g) => g.id) });
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: '**', component: Blank }]),
        { provide: Preferences, useValue: prefs }, { provide: Toast, useValue: { show: vi.fn() } }],
    });
    const http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).me.set({
      user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
      permissions, sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    });
    await TestBed.inject(Router).navigateByUrl('/');
    f = TestBed.createComponent(SideMenu);
    el = f.nativeElement;
    document.body.appendChild(el);
    f.detectChanges();
    for (let i = 0; i < 4; i++) {
      await settle();
      for (const r of http.match((x) => x.url === '/api/v1/me/recents')) r.flush({ items: [] });
      for (const r of http.match((x) => x.url.split('?')[0] === '/api/v1/reports/access')) {
        r.flush({ dashboards: false, catalog: false, draftKpi: false, approveKpi: false, editTargets: false, export: false, viewCosts: 'none' });
      }
      f.detectChanges();
    }
  }

  afterEach(() => el?.remove());
  const deviceLinks = () => [...el.querySelectorAll('a[href^="/admin/devices"]')].map((a) => a.getAttribute('href'));

  it('R8R4B_MENU_GivenAnAdministrator_WhenRendered_ThenTheFourDeviceLinksInOrder', async () => {
    await open(['devices.view', 'devices.administer', 'work_orders.edit', 'users.view']);
    expect(deviceLinks()).toEqual(DEVICE_ITEMS.map(([, r]) => r));
  });

  it('R8R4B_MENU_GivenDevicesViewOnly_WhenRendered_ThenDevicesAndHeldEntriesButNoMobileSettings', async () => {
    await open(['devices.view']);
    expect(deviceLinks()).toEqual(['/admin/devices', '/admin/devices/quarantine']);
  });

  it('R8R4B_MENU_GivenATechnician_WhenRendered_ThenNoDeviceLink (MR8-21-AC3)', async () => {
    await open(['work_orders.view', 'work_orders.execute']);
    expect(deviceLinks(), 'technician').toEqual([]);
  });

  it('R8R4B_MENU_GivenAPlanner_WhenRendered_ThenOnlySyncConflicts (MR8-21-AC3, K8-62(1))', async () => {
    await open(['work_orders.view', 'work_orders.edit', 'scheduling.view']);
    expect(deviceLinks(), 'planner: a menu path to conflicts, no registry').toEqual(['/admin/devices/conflicts']);
  });
});
