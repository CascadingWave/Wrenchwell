import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 9 R1 calculation routes (PEN-06, PEN-08): the children of the ONE lazy parent 'admin/calculations' of app.routes (loadChildren; the
 * initial bundle is at its budget). 'sets/new' is declared before 'sets/:id' so it never reads as a set with the id "new". Every route needs
 * calculations.view (the parent's guard too); a new set needs calculations.edit (the API's permission for drafting one).
 */
const view = [needs('calculations.view')];
const set = () => import('./calc-set').then((m) => m.CalcSet);

export const calculationRoutes: Routes = ([
  { path: '', pathMatch: 'full', title: 'Calculations - Wrenchwell', canActivate: view, loadComponent: () => import('./calc-list').then((m) => m.CalcList) },
  { path: 'sets/new', title: 'New parameter set - Wrenchwell', canActivate: [needs('calculations.edit')], loadComponent: set },
  { path: 'sets/:id', title: 'Parameter set - Wrenchwell', canActivate: view, loadComponent: set },
  { path: 'runs/:id', title: 'Calculation run - Wrenchwell', canActivate: view, loadComponent: () => import('./calc-run').then((m) => m.CalcRunDetail) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
