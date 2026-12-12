import { Route, Routes } from '@angular/router';
import { needs, needsOnAllSites } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 5 R1b parts and stock routes (r1_design.md sections 9 and 10; Addendum D28): the children of the ONE lazy parent 'parts' of app.routes
 * (loadChildren, guarded there by inventory.view; the initial bundle is at its budget). Literal segments (new, storerooms, stock/ledger,
 * stock/transfers (Run 5 R2b), review (R2b, inventory.edit), labels, p/:code) are declared before ':id' so none reads as a part id. A new part needs inventory.create, an edit inventory.edit.
 */
const view = [needs('inventory.view')];
const form = () => import('./prt-form').then((m) => m.PrtForm);
const transfer = () => import('./stk-transfer').then((m) => m.StkTransfer);
const calibration = () => import('./cal-record').then((m) => m.CalRecord);

export const partRoutes: Routes = ([
  { path: '', pathMatch: 'full', title: 'Parts - Wrenchwell', canActivate: view, loadComponent: () => import('./prt-list').then((m) => m.PrtList) },
  { path: 'new', title: 'New part - Wrenchwell', canActivate: [needsOnAllSites('inventory.create')], loadComponent: form },
  { path: 'storerooms', title: 'Storerooms - Wrenchwell', canActivate: view, loadComponent: () => import('./stk-rooms').then((m) => m.StkRooms) },
  { path: 'stock/ledger', title: 'Stock - Wrenchwell', canActivate: view, loadComponent: () => import('./stk-ledger').then((m) => m.StkLedger) },
  { path: 'stock/reorder', title: 'Reorder - Wrenchwell', canActivate: view, loadComponent: () => import('./stk-reorder').then((m) => m.StkReorder) }, // Run 5 R3b (INV-20)
  // Run 5 R4b: counts (INV-28) and calibration (INV-30); each before ':id'
  { path: 'counts', title: 'Counts - Wrenchwell', canActivate: view, loadComponent: () => import('./cnt-list').then((m) => m.CntList) },
  { path: 'counts/new/step/:n', title: 'Cycle count - Wrenchwell', canActivate: [needs('inventory.count')], loadComponent: () => import('./cnt-wizard').then((m) => m.CntWizard) },
  { path: 'counts/:id/review', title: 'Review count - Wrenchwell', canActivate: view, loadComponent: () => import('./cnt-review').then((m) => m.CntReview) },
  { path: 'calibration', title: 'Calibration - Wrenchwell', canActivate: view, loadComponent: () => import('./cal-list').then((m) => m.CalList) },
  { path: 'calibration/new', title: 'Record calibration - Wrenchwell', canActivate: [needs('inventory.create')], loadComponent: calibration },
  { path: 'calibration/:id', title: 'Calibration record - Wrenchwell', canActivate: view, loadComponent: calibration },
  { path: 'stock/transfers', title: 'Transfers - Wrenchwell', canActivate: view, loadComponent: () => import('./stk-transfers').then((m) => m.StkTransfers) },
  { path: 'stock/transfers/new', title: 'New transfer - Wrenchwell', canActivate: [needs('inventory.transfer')], loadComponent: transfer },
  { path: 'stock/transfers/:id', title: 'Transfer - Wrenchwell', canActivate: view, loadComponent: transfer },
  { path: 'checks', title: 'Part checks - Wrenchwell', canActivate: [needs('inventory.administer')], loadComponent: () => import('./prt-checks').then((m) => m.PrtChecks) }, // Run 9 R6 (PEN-46)
  { path: 'review', title: 'Parts to review - Wrenchwell', canActivate: [needs('inventory.edit')], loadComponent: () => import('./prt-review').then((m) => m.PrtReview) },
  { path: 'labels', title: 'Labels - Wrenchwell', canActivate: view, loadComponent: () => import('./prt-label').then((m) => m.PrtLabel) },
  { path: 'p/:code', title: 'Scan result - Wrenchwell', canActivate: view, loadComponent: () => import('./prt-scan').then((m) => m.PrtScan) },
  // Run 12 R6 (SAF-64 AC3, K-SDS6): an area's safety data sheets and their print (inventory.view; before ':id')
  { path: 'sds/areas/:id', title: 'Area safety data sheets - Wrenchwell', canActivate: view, loadComponent: () => import('./sds-area').then((m) => m.SdsAreaPage) },
  { path: ':id', title: 'Part - Wrenchwell', canActivate: view, loadComponent: () => import('./prt-detail').then((m) => m.PrtDetail) },
  { path: ':id/edit', title: 'Edit part - Wrenchwell', canActivate: [needsOnAllSites('inventory.edit')], loadComponent: form },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
