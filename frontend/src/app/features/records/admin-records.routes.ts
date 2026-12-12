import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 9 R2 (PEN-15-AC4; Functional Spec Pack enablement R2 section 6): the children of the ONE lazy parent 'admin/records' of app.routes
 * (loadChildren; the initial bundle is at its budget): the retention acknowledgments report (records.view, the API's permission too).
 */
export const adminRecordRoutes: Routes = ([
  { path: '', pathMatch: 'full', redirectTo: 'acknowledgments' },
  { path: 'acknowledgments', title: 'Retention acknowledgments - Wrenchwell', canActivate: [needs('records.view')], loadComponent: () => import('./acknowledgments').then((m) => m.AcknowledgmentsPage) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return r.redirectTo ? r : { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
