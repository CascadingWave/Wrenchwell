import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 4 R1c clock template routes, the children of /clocks loaded lazily through loadChildren (the initial bundle is at its budget:
 * titles and strings stay in this chunk). The leave guard is added here because app.routes only guards its own entries.
 */
export const clockRoutes: Routes = ([
  { path: '', pathMatch: 'full', redirectTo: 'templates' },
  { path: 'templates', title: 'Clock templates - Wrenchwell', canActivate: [needs('clocks.view')], loadComponent: () => import('./clk-template-list').then((m) => m.ClkTemplateList) },
  { path: 'templates/new', title: 'New clock template - Wrenchwell', canActivate: [needs('clocks.view')], loadComponent: () => import('./clk-template-form').then((m) => m.ClkTemplateForm) },
  { path: 'templates/:id', title: 'Clock template - Wrenchwell', canActivate: [needs('clocks.view')], loadComponent: () => import('./clk-template-form').then((m) => m.ClkTemplateForm) },
  // Run 9 R1 (PEN-05): the version change proposals (Approve and Reject need clocks.administer; the page needs clocks.view, like its menu item)
  { path: 'version-changes', title: 'Clock version changes - Wrenchwell', canActivate: [needs('clocks.view')], loadComponent: () => import('./clk-version-changes').then((m) => m.ClkVersionChanges) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return r.redirectTo ? r : { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
