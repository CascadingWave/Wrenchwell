import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 8 R4b (K8-50, MR8-21-AC3/AC4): the children of the ONE lazy parent 'admin/devices' of app.routes (loadChildren; the initial bundle is at
 * its budget). The parent carries no guard because conflicts is work_orders.edit (a planner holds no devices.*); every child has its own:
 * the registry, a device page and the held-entries LIST devices.view (deciding needs devices.administer, checked on the page and by the
 * server), the settings pages devices.administer (the server's GET needs it). The literal paths come before ':id'.
 */
const view = [needs('devices.view')];
const administer = [needs('devices.administer')];

export const deviceRoutes: Routes = ([
  { path: '', pathMatch: 'full', title: 'Devices - Wrenchwell', canActivate: view, loadComponent: () => import('./dev-list').then((m) => m.DevList) },
  { path: 'quarantine', title: 'Held entries - Wrenchwell', canActivate: view, loadComponent: () => import('./dev-quarantine').then((m) => m.DevQuarantine) },
  { path: 'settings', title: 'Mobile settings - Wrenchwell', canActivate: administer, loadComponent: () => import('./dev-settings').then((m) => m.DevSettings) },
  { path: 'push-settings', title: 'Push settings - Wrenchwell', canActivate: administer, loadComponent: () => import('./dev-push-settings').then((m) => m.DevPushSettings) },
  { path: 'conflicts', title: 'Sync conflicts - Wrenchwell', canActivate: [needs('work_orders.edit')], loadComponent: () => import('./dev-conflicts').then((m) => m.DevConflicts) },
  { path: ':id', title: 'Device - Wrenchwell', canActivate: view, loadComponent: () => import('./dev-detail').then((m) => m.DevDetail) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
