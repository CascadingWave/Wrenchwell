import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 9 R2 pack record routes (PEN-13, PEN-14; Functional Spec Pack enablement R2 section 6): the children of the ONE lazy parent
 * 'records/pack' of app.routes (loadChildren; the initial bundle is at its budget). ':typeCode/new' is declared before ':typeCode/:id' so it
 * never reads as a record with the id "new". Every route needs pack_records.view (the parent's guard too); a new record needs
 * pack_records.create (the API's permission for the create). The actions on the detail are offered by verb.
 */
const view = [needs('pack_records.view')];
const pages = () => import('./pack-pages');

export const packRecordRoutes: Routes = ([
  { path: '', pathMatch: 'full', title: 'Pack records - Wrenchwell', canActivate: view, loadComponent: () => pages().then((m) => m.PackTypesPage) },
  // Run 13 R3 (FLT-38): the printable report and summary of a record (lazy; declared before ':typeCode/:id' so "print" is never read as a record id)
  { path: ':id/print', title: 'Print pack record - Wrenchwell', canActivate: view, data: { mode: 'print' },
    loadComponent: () => import('./pack-record-print').then((m) => m.PackRecordPrintPage) },
  { path: ':id/summary', title: 'Pack record summary - Wrenchwell', canActivate: view, data: { mode: 'summary' },
    loadComponent: () => import('./pack-record-print').then((m) => m.PackRecordPrintPage) },
  { path: ':typeCode', title: 'Pack records - Wrenchwell', canActivate: view, loadComponent: () => pages().then((m) => m.PackListPage) },
  { path: ':typeCode/new', title: 'New pack record - Wrenchwell', canActivate: [needs('pack_records.create')], loadComponent: () => pages().then((m) => m.PackNewPage) },
  { path: ':typeCode/:id', title: 'Pack record - Wrenchwell', canActivate: view, loadComponent: () => import('./pack-detail').then((m) => m.PackDetailPage) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
