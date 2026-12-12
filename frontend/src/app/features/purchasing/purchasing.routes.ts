import { Route, Routes } from '@angular/router';
import { needs, needsOnAllSites } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 5 R3b purchasing routes (r3_design.md section 5): the children of the ONE lazy parent 'purchasing' of app.routes (loadChildren, guarded
 * there by purchasing.view; the initial bundle is at its budget). Literal segments (new, approve, edit, print, receiving/new/step/:n) are
 * declared before ':id'. The server checks every write again per site.
 */
const view = [needs('purchasing.view')];
const vendorForm = () => import('./ven-form').then((m) => m.VenForm);
const reqForm = () => import('./req-form').then((m) => m.ReqForm);
const wizard = () => import('./rcv-wizard').then((m) => m.RcvWizard);

export const purchasingRoutes: Routes = ([
  { path: '', pathMatch: 'full', redirectTo: 'requisitions' },
  { path: 'vendors', title: 'Vendors - Wrenchwell', canActivate: view, loadComponent: () => import('./ven-list').then((m) => m.VenList) },
  { path: 'vendors/new', title: 'New vendor - Wrenchwell', canActivate: [needsOnAllSites('purchasing.create')], loadComponent: vendorForm },
  { path: 'vendors/:id/edit', title: 'Edit vendor - Wrenchwell', canActivate: [needsOnAllSites('purchasing.edit')], loadComponent: vendorForm },
  { path: 'vendors/:id', title: 'Vendor - Wrenchwell', canActivate: view, loadComponent: () => import('./ven-detail').then((m) => m.VenDetail) },
  { path: 'requisitions', title: 'Requisitions - Wrenchwell', canActivate: view, loadComponent: () => import('./req-list').then((m) => m.ReqList) },
  { path: 'requisitions/new', title: 'New requisition - Wrenchwell', canActivate: [needs('purchasing.create')], loadComponent: reqForm },
  { path: 'requisitions/:id/approve', title: 'Approve requisition - Wrenchwell', canActivate: view, loadComponent: () => import('./req-approve').then((m) => m.ReqApprove) },
  { path: 'requisitions/:id', title: 'Requisition - Wrenchwell', canActivate: view, loadComponent: reqForm },
  { path: 'orders', title: 'Purchase orders - Wrenchwell', canActivate: view, loadComponent: () => import('./po-list').then((m) => m.PoList) },
  // Run 16 R2 (INV-25d): the record form (purchasing.order; the server checks the site) and the cross-order invoice list
  { path: 'orders/:id/invoices/new', title: 'Record invoice - Wrenchwell', canActivate: [needs('purchasing.order')], loadComponent: () => import('./po-invoice').then((m) => m.PoInvoice) },
  { path: 'invoices', title: 'Vendor invoices - Wrenchwell', canActivate: view, loadComponent: () => import('./inv-list').then((m) => m.InvList) },
  { path: 'orders/:id/edit', title: 'Edit purchase order - Wrenchwell', canActivate: [needs('purchasing.order')], loadComponent: () => import('./po-form').then((m) => m.PoForm) },
  { path: 'orders/:id/print', title: 'Print view - Wrenchwell', canActivate: view, loadComponent: () => import('./po-print').then((m) => m.PoPrint) },
  { path: 'orders/:id', title: 'Purchase order - Wrenchwell', canActivate: view, loadComponent: () => import('./po-detail').then((m) => m.PoDetail) },
  { path: 'receiving', title: 'Receiving - Wrenchwell', canActivate: view, loadComponent: () => import('./rcv-list').then((m) => m.RcvList) },
  { path: 'receiving/new', pathMatch: 'full', redirectTo: 'receiving/new/step/1' },
  { path: 'receiving/new/step/:n', title: 'Receive - Wrenchwell', canActivate: [needs('purchasing.receive')], loadComponent: wizard },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return r.redirectTo ? r : { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
