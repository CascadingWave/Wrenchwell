import { Route, Routes } from '@angular/router';
import { needs, signedIn } from './core/session';
import { BareShell, StaffShell } from './shell/staff-shell';
import { leaveGuard } from './shell/dirty';
import { configRoutes } from './features/config/config.routes';
import { operatorRoutes } from './features/operator/operator.routes';
import { notificationRoutes } from './features/notifications/notifications.routes';
import { locationRoutes } from './features/locations/locations.routes'; // R4 locations, classes, criticality
import { assetRoutes } from './features/assets/assets.routes';
import { meterRoutes } from './features/meters/meters.routes'; // R5 meters
// R5a imports start
import { importRoutes } from './features/imports/imports.routes';
// R5a imports end
import { labelStaffRoutes, labelTopRoutes } from './features/labels/labels.routes'; // R5b labels, scan, badge sign-in
// R6c identity start
import { identityPublicRoutes, identityStaffRoutes } from './features/identity/identity.routes';
// R6c identity end
import { workOrderRoutes } from './features/work-orders/work-orders.routes'; // Run 3 R1a work orders
import { requestPublicRoutes, requestStaffRoutes } from './features/requests/requests.routes'; // Run 3 R2a requests

export const routes: Routes = [
  ...operatorRoutes,
  ...labelTopRoutes, // R5b: /assets/scan and /a/:code (phone shell), /badge (public)
  {
    path: 'sign-in',
    component: BareShell,
    children: [{ path: '', title: 'Sign in - Wrenchwell', loadComponent: () => import('./features/auth/sign-in').then((m) => m.SignInPage) }],
  },
  // C-16: new links are /invitation#<token>; the path form stays for links issued before Run 2
  {
    path: 'invitation',
    component: BareShell,
    children: [{ path: '', title: 'Accept invitation - Wrenchwell', loadComponent: () => import('./features/auth/sign-in').then((m) => m.InvitationPage) }],
  },
  {
    path: 'invitation/:token',
    component: BareShell,
    children: [{ path: '', title: 'Accept invitation - Wrenchwell', loadComponent: () => import('./features/auth/sign-in').then((m) => m.InvitationPage) }],
  },
  // R6c identity start (public password reset, bare shell)
  { path: 'password-reset', component: BareShell, children: identityPublicRoutes },
  // R6c identity end
  ...requestPublicRoutes, // Run 3 R2a: public request pages /r/* (bare shell, no session)
  // Run 5 R1b: a part or bin label's QR encodes /p/<code>; the scan page is /parts/p/:code (staff shell, inventory.view)
  { path: 'p/:code', redirectTo: '/parts/p/:code' },
  {
    path: '',
    component: StaffShell,
    canActivate: [signedIn],
    children: ([
      // Run 6 R3b (D28, RPT-19, K320): Home is a small lazy switch (the role dashboard with reports.view, else the card page); the card page stays at home/links
      { path: '', pathMatch: 'full', title: 'Home - Wrenchwell', loadComponent: () => import('./features/reports/home-switch').then((m) => m.HomeSwitch) },
      { path: 'home/links', title: 'Home (links) - Wrenchwell', loadComponent: () => import('./features/admin/users').then((m) => m.HomePage) },
      { path: 'account', title: 'My account - Wrenchwell', loadComponent: () => import('./features/auth/account').then((m) => m.AccountPage) },
      { path: 'admin/users', title: 'Users - Wrenchwell', canActivate: [needs('users.view')], loadComponent: () => import('./features/admin/users').then((m) => m.UserListPage) },
      { path: 'admin/users/new', title: 'Invite user - Wrenchwell', canActivate: [needs('users.create')], loadComponent: () => import('./features/admin/users').then((m) => m.UserAddPage) },
      { path: 'admin/users/:id', title: 'User - Wrenchwell', canActivate: [needs('users.view')], loadComponent: () => import('./features/admin/users').then((m) => m.UserDetailPage) },
      { path: 'admin/roles', title: 'Roles - Wrenchwell', canActivate: [needs('roles.view')], loadComponent: () => import('./features/admin/roles').then((m) => m.RoleListPage) },
      { path: 'admin/roles/new', title: 'Add role - Wrenchwell', canActivate: [needs('roles.create')], loadComponent: () => import('./features/admin/roles').then((m) => m.RoleFormPage) },
      { path: 'admin/roles/:id', title: 'Role - Wrenchwell', canActivate: [needs('roles.view')], loadComponent: () => import('./features/admin/roles').then((m) => m.RoleFormPage) },
      { path: 'audit/events', title: 'Audit trail - Wrenchwell', canActivate: [needs('audit.view')], loadComponent: () => import('./features/audit/audit').then((m) => m.AuditEventListPage) },
      { path: 'audit/events/:id', title: 'Audit event - Wrenchwell', canActivate: [needs('audit.view')], loadComponent: () => import('./features/audit/audit').then((m) => m.AuditEventDetailPage) },
      { path: 'audit/security', title: 'Security events - Wrenchwell', canActivate: [needs('audit.view')], loadComponent: () => import('./features/audit/audit').then((m) => m.SecurityEventsPage) },
      { path: 'audit/chain', title: 'Audit chain verification - Wrenchwell', canActivate: [needs('audit.view')], loadComponent: () => import('./features/audit/audit').then((m) => m.SealListPage) },
      { path: 'records/retention', title: 'Retention policies - Wrenchwell', canActivate: [needs('records.view')], loadComponent: () => import('./features/records/retention').then((m) => m.PolicyListPage) },
      { path: 'records/retention/:id', title: 'Retention policy - Wrenchwell', canActivate: [needs('records.view')], loadComponent: () => import('./features/records/retention').then((m) => m.PolicyDetailPage) },
      { path: 'records/status', title: 'Retention status - Wrenchwell', canActivate: [needs('records.view')], loadComponent: () => import('./features/records/retention').then((m) => m.StampListPage) },
      { path: 'records/holds', title: 'Legal holds - Wrenchwell', canActivate: [needs('records.view')], loadComponent: () => import('./features/records/holds').then((m) => m.HoldListPage) },
      { path: 'records/holds/new', title: 'Place legal hold - Wrenchwell', canActivate: [needs('records.administer')], loadComponent: () => import('./features/records/holds').then((m) => m.HoldFormPage) },
      { path: 'records/holds/:id', title: 'Legal hold - Wrenchwell', canActivate: [needs('records.view')], loadComponent: () => import('./features/records/holds').then((m) => m.HoldFormPage) },
      { path: 'records/purge', title: 'Purge policies - Wrenchwell', canActivate: [needs('records.view')], loadComponent: () => import('./features/records/purge').then((m) => m.PurgeListPage) },
      { path: 'records/purge/new', title: 'New purge policy - Wrenchwell', canActivate: [needs('records.administer')], loadComponent: () => import('./features/records/purge').then((m) => m.PurgeAddPage) },
      { path: 'records/purge/:id', title: 'Purge policy - Wrenchwell', canActivate: [needs('records.view')], loadComponent: () => import('./features/records/purge').then((m) => m.PurgeDetailPage) },
      { path: 'records/exports', title: 'Exports - Wrenchwell', canActivate: [needs('records.export')], loadComponent: () => import('./features/records/exports').then((m) => m.ExportListPage) },
      { path: 'records/exports/new', title: 'Request export - Wrenchwell', canActivate: [needs('records.export')], loadComponent: () => import('./features/records/exports').then((m) => m.ExportAddPage) },
      ...locationRoutes,
      ...configRoutes,
      ...notificationRoutes,
      ...labelStaffRoutes, // R5b: /assets/labels (before assets/:id)
      ...assetRoutes,
      ...meterRoutes, // R5 meters
      ...importRoutes, // R5a imports
      // R6c identity start
      ...identityStaffRoutes,
      // R6c identity end
      // Run 3 R4a (lazy route tables: the initial bundle is at its budget)
      { path: 'work-orders/:id/inspection', loadChildren: () => import('./features/checklists/checklists.routes').then((m) => m.inspectionRoutes) },
      { path: 'checklists', loadChildren: () => import('./features/checklists/checklists.routes').then((m) => m.checklistRoutes) },
      // Run 3 R4b technician screens /work/my and /work/:id (lazy route table, same reason)
      { path: 'work', loadChildren: () => import('./features/work-orders/technician.routes').then((m) => m.technicianRoutes) },
      ...workOrderRoutes, // Run 3 R1a work orders
      ...requestStaffRoutes, // Run 3 R2a requests
      // Run 4 R1c clock templates and scheduling (lazy route tables: the initial bundle is at its budget)
      { path: 'clocks', loadChildren: () => import('./features/clocks/clocks.routes').then((m) => m.clockRoutes) },
      { path: 'sites', loadChildren: () => import('./features/scheduling/scheduling.routes').then((m) => m.siteRoutes) },
      { path: 'scheduling', loadChildren: () => import('./features/scheduling/scheduling.routes').then((m) => m.schedulingRoutes) },
      { path: 'planning', loadChildren: () => import('./features/scheduling/scheduling.routes').then((m) => m.planningRoutes) },
      // Run 4 R7b (K142, K144): the automation screens under ONE lazy parent (the initial bundle is at its budget)
      { path: 'admin/automation', canActivate: [needs('automation.view')], loadChildren: () => import('./features/automation/automation.routes').then((m) => m.automationRoutes) },
      // Run 4 R8 (K151): the project screens under ONE lazy parent (the initial bundle is at its budget)
      { path: 'projects', canActivate: [needs('projects.view')], loadChildren: () => import('./features/projects/projects.routes').then((m) => m.projectRoutes) },
      // Run 5 R1b (Addendum D28; r1_design.md section 10): the parts and stock screens under ONE lazy parent (the initial bundle is at its budget)
      { path: 'parts', canActivate: [needs('inventory.view')], loadChildren: () => import('./features/parts/parts.routes').then((m) => m.partRoutes) },
      { path: 'purchasing', canActivate: [needs('purchasing.view')], loadChildren: () => import('./features/purchasing/purchasing.routes').then((m) => m.purchasingRoutes) }, // Run 5 R3b
      // Run 6 R1b (K293): the reporting screens under ONE lazy parent (the initial bundle is at its budget); each child also asks the server's catalog decision
      { path: 'reports', canActivate: [needs('reports.view')], loadChildren: () => import('./features/reports/reports.routes').then((m) => m.REPORTS_ROUTES) },
      // Run 8 R4b (K8-50, MR8-21-AC4): the device screens under ONE lazy parent (the initial bundle is at its budget). No parent guard: each child
      // carries its own (the registry devices.view, conflicts work_orders.edit - a planner reaches conflicts without devices.*)
      { path: 'admin/devices', loadChildren: () => import('./features/devices/devices.routes').then((m) => m.deviceRoutes) },
      // Run 9 R1 (PEN-06, PEN-08; PEN-10): the calculation screens and the review task screens, each under ONE lazy parent (the initial bundle is at its budget)
      { path: 'admin/calculations', canActivate: [needs('calculations.view')], loadChildren: () => import('./features/calculations/calculations.routes').then((m) => m.calculationRoutes) },
      { path: 'reviews', canActivate: [needs('reviews.view')], loadChildren: () => import('./features/reviews/reviews.routes') },
      // Run 9 R2 (PEN-13 to PEN-15): the pack record screens and the retention acknowledgments report, each under ONE lazy parent (the initial bundle is at its budget)
      { path: 'records/pack', canActivate: [needs('pack_records.view')], loadChildren: () => import('./features/pack-records/pack.routes').then((m) => m.packRecordRoutes) },
      { path: 'admin/records', canActivate: [needs('records.view')], loadChildren: () => import('./features/records/admin-records.routes').then((m) => m.adminRecordRoutes) },
      // Run 9 R3 (PEN-19 to PEN-28): signature verification, signing administration, sign-only accounts and certifications, one lazy parent each (budget)
      { path: 'audit/signatures', canActivate: [needs('audit.view')], loadChildren: () => import('./features/signing/signing.routes').then((m) => m.signatureAuditRoutes) },
      { path: 'admin/signing', canActivate: [needs('pack_records.view')], loadChildren: () => import('./features/signing/signing.routes').then((m) => m.signingAdminRoutes) },
      { path: 'admin/people/sign-only', canActivate: [needs('users.view')], loadChildren: () => import('./features/signing/signing.routes').then((m) => m.signOnlyRoutes) },
      { path: 'records/certifications', canActivate: [needs('pack_records.view')], loadChildren: () => import('./features/signing/signing.routes').then((m) => m.certificationRoutes) },
      // Run 9 R4 (PEN-29, PEN-30, PEN-32, PEN-33): qualified-on, qualification requirements, visibility rules, external accounts, one lazy parent each (budget)
      { path: 'admin/identity/qualified-on', canActivate: [needs('qualifications.view')], loadChildren: () => import('./features/identity/people-r4.routes').then((m) => m.qualifiedOnRoutes) },
      { path: 'admin/identity/qualification-requirements', canActivate: [needs('qualifications.view')], loadChildren: () => import('./features/identity/people-r4.routes').then((m) => m.qualRequirementRoutes) },
      { path: 'admin/identity/visibility-rules', canActivate: [needs('roles.view')], loadChildren: () => import('./features/identity/people-r4.routes').then((m) => m.visibilityRuleRoutes) },
      { path: 'admin/identity/external-accounts', canActivate: [needs('users.view')], loadChildren: () => import('./features/identity/people-r4.routes').then((m) => m.externalAccountRoutes) },
      // Run 9 R5 (PEN-34 to PEN-38): holds and documents, one lazy parent each (budget)
      { path: 'holds', canActivate: [needs('assets.view')], loadChildren: () => import('./features/assets/holds.routes').then((m) => m.holdRoutes) },
      { path: 'documents', canActivate: [needs('documents.view')], loadChildren: () => import('./features/documents/documents.routes') },
      // Run 12 R1b (F514, F536): every Safety screen under ONE lazy parent 'safety' (the initial bundle is at its budget); procedure and lockout routes carry data.noticeCode
      { path: 'safety', loadChildren: () => import('./features/safety/safety.routes') },
      // Run 12 R2d (F536): every permit screen under ONE lazy parent 'permits' (the initial bundle is at its budget)
      { path: 'permits', loadChildren: () => import('./features/permits/permits.routes') },
      // Run 13 R1 (budget): fleet, safety, permits, documents and reviews load their routes file's default export (no .then; same routes)
      // Run 13 R1 (FLT-08, FLT-12; F1227): every Fleet screen under ONE lazy parent 'fleet' with no permission guard (each child has its verb; budget)
      { path: 'fleet', loadChildren: () => import('./features/fleet/fleet.routes') },
      // Run 14 R1 (REF-01 to REF-10): every Refrigerant screen under ONE lazy parent 'refrigerant' with no permission guard (each child has its verb; budget)
      { path: 'refrigerant', loadChildren: () => import('./features/refrigerant/refrigerant.routes') },
      // Run 13b R1 (HCF-06, F1520): every Healthcare screen under ONE lazy parent 'healthcare' with no permission guard (each child has its verb; budget)
      { path: 'healthcare', loadChildren: () => import('./features/healthcare/healthcare.routes') },
      // Run 15 R5 (FDA-01, spec 4.9): every Food screen under ONE lazy parent 'food' with no permission guard (each child has its verb; budget)
      { path: 'food', loadChildren: () => import('./features/food/food.routes') },
      // Run 15 R1 (REC-01): the Regulated records screens under ONE lazy parent 'regulated-records' with no permission guard (each child has its verb; budget)
      { path: 'regulated-records', loadChildren: () => import('./features/regulated-records/regulated-records.routes') },
      // Run 12 R1e (F634): the Safety admin screens (training record page, role templates) under ONE lazy 'admin' parent after every other admin route
      { path: 'admin', loadChildren: () => import('./features/safety/safety-admin.routes').then((m) => m.safetyAdminRoutes) },
      { path: 'denied', title: 'Not permitted - Wrenchwell', loadComponent: () => import('./features/admin/users').then((m) => m.DeniedPage) },
    ] as Routes).map(withLeaveGuard),
  },
  { path: '**', redirectTo: '' },
];

/** UX1 rule 9.10: every staff page asks before a route change loses unsaved changes (one guard, every child route). */
function withLeaveGuard(r: Route): Route {
  return { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
