import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 14 R1 (REF-01 to REF-10; spec R1 sections 4.2 and 6): the children of the ONE lazy parent 'refrigerant' of app.routes (loadChildren of
 * this file's default export, no permission guard on the parent: each child carries its own verb; the initial bundle is at its budget). The
 * notice route carries data.noticeCode (the refrigerant applicability notice, the shared ww-pack-notice); every child has a title, its verb
 * and the leave guard (the post form asks before unsaved input is lost).
 */
const pages = () => import('./refrigerant-pages');
const cylinders = () => import('./cylinders');
const r3 = () => import('./refrigerant-r3');
const r4 = () => import('./exceedances');
const r5 = () => import('./refrigerant-r5');

export const refrigerantRoutes: Routes = ([
  { path: '', pathMatch: 'full', redirectTo: 'appliances' },
  { path: 'notice', title: 'Refrigerant applicability notice - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => pages().then((m) => m.RefrigerantNoticePage),
    data: { noticeCode: 'refrigerant_applicability' } },
  { path: 'appliances', title: 'Refrigerant appliances - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => pages().then((m) => m.ApplianceListPage) },
  { path: 'appliances/:id', title: 'Refrigerant appliance - Wrenchwell', canActivate: [needs('refrigerant.view')],
    loadComponent: () => import('./appliance-detail').then((m) => m.ApplianceDetailPage) },
  { path: 'post', title: 'Post a refrigerant transaction - Wrenchwell', canActivate: [needs('refrigerant.create')],
    loadComponent: () => import('./post-transaction').then((m) => m.PostTransactionPage) },
  { path: 'provisional', title: 'Provisional clocks - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => pages().then((m) => m.ProvisionalPage) },
  // Run 14 R2 (spec R2 sections 5 and 8): the transaction detail, the cylinder register, the settings; 'add' is the R2 name of the post form
  // Run 14 R7 (REF-71): add/:code is listed BEFORE the add redirect, and the redirect is pathMatch full (a prefix redirect swallowed add/:code)
  { path: 'add/:code', title: 'Add refrigerant - Wrenchwell', canActivate: [needs('refrigerant.create')], loadComponent: () => import('./quick-add').then((m) => m.QuickAddPage) },
  { path: 'add', pathMatch: 'full', redirectTo: 'post' },
  { path: 'transactions/:id', title: 'Refrigerant transaction - Wrenchwell', canActivate: [needs('refrigerant.view')],
    loadComponent: () => import('./transaction-detail').then((m) => m.TransactionDetailPage) },
  { path: 'cylinders', title: 'Refrigerant cylinders - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => cylinders().then((m) => m.CylinderListPage) },
  { path: 'cylinders/:id', title: 'Refrigerant cylinder - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => cylinders().then((m) => m.CylinderDetailPage) },
  // Run 14 R3 (spec R3 section 8 screens 2, 3, 5, 7): lazy chunks of refrigerant-r3 (the initial bundle is at its budget)
  { path: 'appliances/:id/results', title: 'Refrigerant results history - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => r3().then((m) => m.ApplianceResultsPage) },
  { path: 'appliances/:id/clocks', title: 'Refrigerant clocks - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => r3().then((m) => m.ApplianceClocksPage) },
  { path: 'restated', title: 'Restated refrigerant results - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => r3().then((m) => m.RestatedPage) },
  { path: 'self-test', title: 'Calculation self-test - Wrenchwell', canActivate: [needs('calculations.administer')], loadComponent: () => r3().then((m) => m.SelfTestPage) },
  // Run 14 R4 (spec R4 section 8): the exceedance chain screens, one lazy chunk (exceedances.ts)
  { path: 'exceedances', title: 'Refrigerant exceedances - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => r4().then((m) => m.ExceedanceListPage) },
  { path: 'exceedances/:id', title: 'Refrigerant exceedance - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => r4().then((m) => m.ExceedanceDetailPage) },
  { path: 'confirm-tasks', title: 'Possible exceedances to confirm - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => r4().then((m) => m.ConfirmTasksPage) },
  { path: 'extension-requests/:id', title: 'Refrigerant extension request - Wrenchwell', canActivate: [needs('refrigerant.view')],
    loadComponent: () => r4().then((m) => m.ExtensionRequestPage) },
  { path: 'settings', title: 'Refrigerant settings - Wrenchwell', canActivate: [needs('refrigerant.view')],
    loadComponent: () => import('./refrigerant-settings').then((m) => m.RefrigerantSettingsPage) },
  // Run 14 R5 (spec R5 section 6): the inspection schedule, leak inspection, leak detection, plans, chronic leakers, EPA packages and the
  // retirement record, one lazy chunk (refrigerant-r5.ts); each child names its verb (the server decides every rule)
  { path: 'appliances/:id/inspections', title: 'Leak inspection schedule - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => r5().then((m) => m.InspectionPanelPage) },
  { path: 'appliances/:id/inspections/start', title: 'Start the inspection schedule - Wrenchwell', canActivate: [needs('refrigerant.approve')],
    loadComponent: () => r5().then((m) => m.InspectionStartPage) },
  { path: 'appliances/:id/inspections/release', title: 'Release the inspection schedule - Wrenchwell', canActivate: [needs('refrigerant.view')],
    loadComponent: () => r5().then((m) => m.InspectionReleasePage) },
  { path: 'inspections/new', title: 'Record a leak inspection - Wrenchwell', canActivate: [needs('refrigerant.create')], loadComponent: () => r5().then((m) => m.LeakInspectionPage) },
  { path: 'ald', title: 'Automatic leak detection - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => r5().then((m) => m.AldListPage) },
  { path: 'ald/:id', title: 'Leak detection unit - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => r5().then((m) => m.AldDetailPage) },
  { path: 'ald/:id/alerts/new', title: 'Record a leak detection alert - Wrenchwell', canActivate: [needs('refrigerant.create')], loadComponent: () => r5().then((m) => m.AldAlertNewPage) },
  { path: 'plans', title: 'Plans and requests - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => r5().then((m) => m.PlansPage) },
  { path: 'plans/:id', title: 'Plan or request - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => r5().then((m) => m.PlanDetailPage) },
  { path: 'chronic-leakers', title: 'Chronic leakers - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => r5().then((m) => m.ChronicLeakersPage) },
  { path: 'epa', title: 'EPA packages and submissions - Wrenchwell', canActivate: [needs('refrigerant.view')], loadComponent: () => r5().then((m) => m.EpaPage) },
  { path: 'appliances/:id/retirement', title: 'Retirement and disposal record - Wrenchwell', canActivate: [needs('refrigerant.create')],
    loadComponent: () => r5().then((m) => m.RetirementPage) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return r.redirectTo ? r : { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}

/** The default export app.routes loads (loadChildren without .then; the named export stays for the specs). */
export default refrigerantRoutes;
