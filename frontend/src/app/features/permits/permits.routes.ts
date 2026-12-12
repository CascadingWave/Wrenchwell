import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 12 R2d (SAF-47 to SAF-53; spec R2 section 6; F536): the children of the ONE lazy parent 'permits' of app.routes (loadChildren; the
 * initial bundle is at its budget). 'new' and 'review' are declared before ':id', and ':id/print' before ':id', so neither reads as a permit
 * id. Every child has a title, its verb (work_orders.view; the review list reports.view, the API's permission) and the leave guard (forms
 * ask before unsaved changes are lost).
 */
const view = [needs('work_orders.view')];

export const permitRoutes: Routes = ([
  { path: '', pathMatch: 'full', title: 'Permit board - Wrenchwell', canActivate: view, loadComponent: () => import('./permit-board').then((m) => m.PermitBoardPage) },
  { path: 'new', title: 'New permit - Wrenchwell', canActivate: view, loadComponent: () => import('./permit-new').then((m) => m.PermitNewPage) },
  { path: 'review', title: 'Permit program review - Wrenchwell', canActivate: [needs('reports.view')], loadComponent: () => import('./permit-review').then((m) => m.PermitReviewPage) },
  { path: ':id/print', title: 'Permit print page - Wrenchwell', canActivate: view, loadComponent: () => import('./permit-print').then((m) => m.PermitPrintPage) },
  { path: ':id', title: 'Permit - Wrenchwell', canActivate: view, loadComponent: () => import('./permit-detail').then((m) => m.PermitDetailPage) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}

/** Run 13 R1 (initial bundle budget): the default export app.routes loads (loadChildren without .then; the named export stays for the specs). */
export default permitRoutes;
