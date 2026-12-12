import { Routes } from '@angular/router';
import { needs } from '../../core/session';

/** Round R5 meter routes: children of the staff shell. The Meters section itself lives on the asset record. */
export const meterRoutes: Routes = [
  { path: 'assets/:id/meters/:meterId', title: 'Meter history - Wrenchwell', canActivate: [needs('meters.view')], loadComponent: () => import('./meter-history').then((m) => m.MeterHistoryPage) },
];
