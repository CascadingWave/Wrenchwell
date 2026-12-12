import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 9 R1 review task routes (PEN-10): the children of the ONE lazy parent 'reviews' of app.routes (loadChildren; the initial bundle is at
 * its budget). 'templates' is declared before ':id' so it never reads as a task with the id "templates". The queue and a task need
 * reviews.view (the parent's guard too); the template list needs reviews.administer (its menu item asks the same).
 */
const view = [needs('reviews.view')];

export const reviewRoutes: Routes = ([
  { path: '', pathMatch: 'full', title: 'Review tasks - Wrenchwell', canActivate: view, loadComponent: () => import('./rvw-list').then((m) => m.RvwList) },
  { path: 'templates', title: 'Review templates - Wrenchwell', canActivate: [needs('reviews.administer')], loadComponent: () => import('./rvw-templates').then((m) => m.RvwTemplates) },
  { path: ':id', title: 'Review task - Wrenchwell', canActivate: view, loadComponent: () => import('./rvw-detail').then((m) => m.RvwDetail) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}

/** Run 13 R1 (initial bundle budget): the default export app.routes loads (loadChildren without .then; the named export stays for the specs). */
export default reviewRoutes;
