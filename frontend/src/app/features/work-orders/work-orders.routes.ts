import { Routes } from '@angular/router';
import { needs } from '../../core/session';

/**
 * Run 3 R1a work order routes: children of the staff shell (the leave guard is added by app.routes). Static paths come
 * before 'work-orders/:id'. The add screen is guarded by view permission and shows its own denied state, so a role
 * without create sees why (ui-spec section 5). The two settings screens are readable with work_orders.view; their
 * changes need work_orders.administer (the screens disable the actions with the reason).
 */
/** The one guard every work order route uses (one shared array keeps the eager route table small: the initial bundle is at its budget). */
const view = [needs('work_orders.view')];

export const workOrderRoutes: Routes = [
  { path: 'work-orders', title: 'Work orders - Wrenchwell', canActivate: view, loadComponent: () => import('./wo-list').then((m) => m.WorkOrderListPage) },
  { path: 'work-orders/new', title: 'Add work order - Wrenchwell', canActivate: view, loadComponent: () => import('./wo-add').then((m) => m.WorkOrderAddPage) },
  // R3b WOM-34 / WOM-09 (F51): the approvals list (readable with view; deciding needs approve) and the assign page
  { path: 'work-orders/approvals', title: 'Approvals - Wrenchwell', canActivate: view, loadComponent: () => import('./wo-approvals').then((m) => m.WorkOrderApprovalsPage) },
  // R7a (F123, F130, F127): bulk actions (its page title is set by the lazy page: the eager table is at its budget), the history import (the R5a wizard; template work_orders) and the QR deep link /w/:code, all lazy
  { path: 'work-orders/bulk', canActivate: view, loadComponent: () => import('./wo-bulk').then((m) => m.WorkOrderBulkPage) },
  { path: 'work-orders/import', title: 'Import history - Wrenchwell', canActivate: view, loadComponent: () => import('../imports/import-wizard').then((m) => m.ImportWizardPage) },
  { path: 'w/:code', canActivate: view, loadComponent: () => import('./wo-landing').then((m) => m.WorkOrderLandingPage) },
  { path: 'work-orders/:id/assign', title: 'Assign work order - Wrenchwell', canActivate: view, loadComponent: () => import('./wo-assign').then((m) => m.WorkOrderAssignPage) },
  // R6a WOM-28/29, MOB-24 (contract F100): the closeout (complete mode) and verify screens, lazy; the API decides who may act
  { path: 'work-orders/:id/closeout', title: 'Complete work order - Wrenchwell', canActivate: view, loadComponent: () => import('./wo-closeout').then((m) => m.WorkOrderCloseoutPage) },
  { path: 'work-orders/:id/verify', title: 'Verify work order - Wrenchwell', canActivate: view, loadComponent: () => import('./wo-verify').then((m) => m.WorkOrderVerifyPage) },
  // R6b WOM-30/31 (F105, F108, F112): scr-wom-closeout addendum and reopen modes (one lazy component) and the print view, lazy
  { path: 'work-orders/:id/addendum', title: 'Add addendum - Wrenchwell', canActivate: view, loadComponent: () => import('./wo-addendum').then((m) => m.WorkOrderAddendumPage) },
  { path: 'work-orders/:id/reopen', title: 'Reopen work order - Wrenchwell', canActivate: view, loadComponent: () => import('./wo-addendum').then((m) => m.WorkOrderAddendumPage) },
  { path: 'work-orders/:id/print', title: 'Print work order - Wrenchwell', canActivate: view, loadComponent: () => import('./wo-print').then((m) => m.WorkOrderPrintPage) },
  { path: 'work-orders/:id', title: 'Work order - Wrenchwell', canActivate: view, loadComponent: () => import('./wo-detail').then((m) => m.WorkOrderDetailPage) },
  { path: 'admin/work-order-types', title: 'Work order types - Wrenchwell', canActivate: view, loadComponent: () => import('./wo-types').then((m) => m.WorkOrderTypesPage) },
  // R1b WOM-06: readable with work_orders.view (the API's GET); edits need work_orders.administer
  { path: 'admin/work-order-priorities', title: 'Priorities - Wrenchwell', canActivate: view, loadComponent: () => import('./wo-priorities').then((m) => m.WorkOrderPrioritiesPage) },
  { path: 'admin/work-order-reasons', title: 'Hold, cancel and decline reasons - Wrenchwell', canActivate: view, loadComponent: () => import('./wo-reasons').then((m) => m.WorkOrderReasonsPage) },
];
