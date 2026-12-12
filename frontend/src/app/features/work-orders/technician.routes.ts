import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 3 R4b technician routes (scr-wom-my-work at /work/my, scr-wom-execute at /work/:id; WorkOrders spec 9.1), the children
 * of /work loaded through loadChildren so the table, its titles and every string stay out of the initial bundle (it is at its
 * budget). The leave guard is added here because app.routes only guards its own entries. Both read with work_orders.view;
 * the API decides what the person may change (execute, pick, sign).
 */
export const technicianRoutes: Routes = ([
  { path: 'my', title: 'My work - Wrenchwell', canActivate: [needs('work_orders.view')], loadComponent: () => import('./wo-my-work').then((m) => m.WorkOrderMyWorkPage) },
  // R6a MOB-24 / WOM-28 (contract F99, F100): the closeout bottom sheet, lazy (Mark complete on the execute screen opens it)
  { path: ':id/closeout', title: 'Complete work order - Wrenchwell', canActivate: [needs('work_orders.view')], loadComponent: () => import('./wo-closeout').then((m) => m.WorkOrderCloseoutPage) },
  { path: ':id', title: 'Do the work - Wrenchwell', canActivate: [needs('work_orders.view')], loadComponent: () => import('./wo-execute').then((m) => m.WorkOrderExecutePage) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
