import { Routes } from '@angular/router';
import { needs } from '../../core/session';

/** Run 9 R5 (PEN-37-AC4): the children of the lazy parent 'holds' of app.routes (loadChildren; the initial bundle is at its budget). */
export const holdRoutes: Routes = [
  { path: '', pathMatch: 'full', title: 'Holds - Wrenchwell', canActivate: [needs('assets.view')], loadComponent: () => import('./holds-list').then((m) => m.HoldsListPage) },
];
