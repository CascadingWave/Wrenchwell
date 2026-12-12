import { Routes } from '@angular/router';
import { needs } from '../../core/session';
import { BareShell } from '../../shell/staff-shell';

/**
 * Run 3 R2a request routes.
 * Public (top level, outside the staff shell; BareShell: no menu, no session, no auth guard, no third-party script or
 * font): /r/confirm and /r/status (literal, before the token route), /r/:token (scr-wrq-public-form) and /r/:token/sent
 * (scr-wrq-public-confirm after sending).
 * Staff (children of the staff shell; the leave guard is added by app.routes): /requests/new (scr-wrq-staff-add; guarded
 * by requests.create, PEN-31: Operator and Driver submit at their site), /requests/mine (own list; requests.view), and
 * /settings/requests/intake (scr-wrq-intake-admin; requests.administer, which the API asks for reading too).
 * R2b: /requests (scr-wrq-queue), /requests/:id (scr-wrq-detail, read view), /admin/requests/categories[/new|/:id]
 * (scr-wrq-category-list and -form) and /admin/requests/routing (site default queue and routing rules).
 * R3a: /requests/:id/convert (scr-wrq-convert; requests.triage, lazily loaded, no menu entry).
 */
export const requestPublicRoutes: Routes = [
  {
    path: 'r',
    component: BareShell,
    children: [
      { path: 'confirm', title: 'Confirm your email - Wrenchwell', loadComponent: () => import('./public').then((m) => m.PublicConfirmPage) },
      { path: 'status', title: 'Request status - Wrenchwell', loadComponent: () => import('./public').then((m) => m.PublicStatusPage) },
      { path: ':token/sent', title: 'Report received - Wrenchwell', loadComponent: () => import('./public').then((m) => m.PublicSentPage) },
      { path: ':token', title: 'Report a problem - Wrenchwell', loadComponent: () => import('./public').then((m) => m.PublicFormPage) },
    ],
  },
];

export const requestStaffRoutes: Routes = [
  // R2b: the queue (scr-wrq-queue); static request paths come before requests/:id
  { path: 'requests', pathMatch: 'full', title: 'Requests - Wrenchwell', canActivate: [needs('requests.view')], loadComponent: () => import('./queue').then((m) => m.RequestQueuePage) },
  { path: 'requests/new', title: 'Add a request - Wrenchwell', canActivate: [needs('requests.create')], loadComponent: () => import('./staff-add').then((m) => m.RequestAddPage) },
  { path: 'requests/mine', title: 'My requests - Wrenchwell', canActivate: [needs('requests.view')], loadComponent: () => import('./my-requests').then((m) => m.MyRequestsPage) },
  // R3a: scr-wrq-convert (WRQ-13, WOM-01 AC1); the page also checks work_orders.create and shows its own denied state
  { path: 'requests/:id/convert', title: 'Convert to work order - Wrenchwell', canActivate: [needs('requests.triage')], loadComponent: () => import('./convert').then((m) => m.RequestConvertPage) },
  { path: 'requests/:id', title: 'Request - Wrenchwell', canActivate: [needs('requests.view')], loadComponent: () => import('./detail').then((m) => m.RequestDetailPage) },
  { path: 'settings/requests/intake', title: 'Public request link - Wrenchwell', canActivate: [needs('requests.administer')], loadComponent: () => import('./intake-admin').then((m) => m.IntakeAdminPage) },
  // R2b: categories (read by reviewers, changed with requests.administer: the form shows its own denied state) and routing
  { path: 'admin/requests/categories', title: 'Request categories - Wrenchwell', canActivate: [needs('requests.triage')], loadComponent: () => import('./categories').then((m) => m.CategoryListPage) },
  { path: 'admin/requests/categories/new', title: 'Add category - Wrenchwell', canActivate: [needs('requests.administer')], loadComponent: () => import('./categories').then((m) => m.CategoryFormPage) },
  { path: 'admin/requests/categories/:id', title: 'Request category - Wrenchwell', canActivate: [needs('requests.triage')], loadComponent: () => import('./categories').then((m) => m.CategoryFormPage) },
  { path: 'admin/requests/routing', title: 'Request routing - Wrenchwell', canActivate: [needs('requests.administer')], loadComponent: () => import('./routing').then((m) => m.RequestRoutingPage) },
];
