import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 12 R1b/R1e (SAF-12 AC3; SAF-16, SAF-17, SAF-21, SAF-22, SAF-35; spec R1 section 6; F514, F536, F584): the children of the ONE lazy
 * parent 'safety' of app.routes (loadChildren; the initial bundle is at its budget). Every route under procedures and lockout carries
 * data.noticeCode (the applicability notice shown on the screen; a structural test checks each route object). 'procedures/:id/print' is
 * declared before 'procedures/:id'. A new procedure is a form on the library (no route of its own). Every child has a title, its verb and
 * the leave guard (forms ask before unsaved changes are lost). Run 12 R3 (F744): inspections (the register) and inspections/:id/certificate.
 * Run 12 R5: lockout (open records), lockout/skipped, lockout/exchange, lockout/exchange/:id and lockout/:id.
 */
const NOTICE = 'energy_control_applicability';
const procedures = () => import('./procedures');
const detail = () => import('./procedure-detail');
const lists = () => import('./safety-lists');
const inspections = () => import('./inspections');
const lockout = () => import('./lockout');
const exchange = () => import('./lockout-exchange');

export const safetyRoutes: Routes = ([
  { path: '', pathMatch: 'full', redirectTo: 'procedures' },
  { path: 'procedures', title: 'Procedures - Wrenchwell', canActivate: [needs('documents.view')], loadComponent: () => procedures().then((m) => m.ProcedureListPage),
    data: { noticeCode: NOTICE } },
  { path: 'procedures/:id/print', title: 'Procedure print page - Wrenchwell', canActivate: [needs('documents.view')],
    loadComponent: () => import('./procedure-print').then((m) => m.ProcedurePrintPage), data: { noticeCode: NOTICE } },
  { path: 'procedures/:id', title: 'Procedure - Wrenchwell', canActivate: [needs('documents.view')], loadComponent: () => detail().then((m) => m.ProcedureDetailPage),
    data: { noticeCode: NOTICE } },
  // Run 12 R5 (SAF-37 to SAF-44; F514, F727): the lockout screens under the lazy safety tree (no shell menu item; the Safety sub-nav entry).
  // lockout/skipped and lockout/exchange are declared before lockout/:id; every lockout route carries data.noticeCode.
  { path: 'lockout', title: 'Lockout records - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => lockout().then((m) => m.LockoutListPage),
    data: { noticeCode: NOTICE } },
  { path: 'lockout/skipped', title: 'Skipped lockout steps - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => lockout().then((m) => m.LockoutSkippedPage),
    data: { noticeCode: NOTICE } },
  { path: 'lockout/exchange', title: 'Procedure exchanges - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => exchange().then((m) => m.ExchangeListPage),
    data: { noticeCode: NOTICE } },
  { path: 'lockout/exchange/:id', title: 'Procedure exchange - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => exchange().then((m) => m.ExchangeDetailPage),
    data: { noticeCode: NOTICE } },
  { path: 'lockout/:id', title: 'Lockout record - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => import('./lockout-detail').then((m) => m.LockoutDetailPage),
    data: { noticeCode: NOTICE } },
  // Run 12 R3 (SAF-32-AC4, SAF-33; F727, F744): the inspection register (a Safety sub-nav entry, no shell menu item) and the certificate page
  { path: 'inspections/:id/certificate', title: 'Inspection certificate - Wrenchwell', canActivate: [needs('pack_records.view')],
    loadComponent: () => inspections().then((m) => m.InspectionCertificatePage), data: { noticeCode: NOTICE } },
  { path: 'inspections', title: 'Inspections - Wrenchwell', canActivate: [needs('reports.view')], loadComponent: () => inspections().then((m) => m.InspectionRegisterPage),
    data: { noticeCode: NOTICE } },
  { path: 'no-procedure', title: 'Assets without a procedure - Wrenchwell', canActivate: [needs('assets.view')], loadComponent: () => lists().then((m) => m.NoProcedurePage) },
  { path: 'retraining', title: 'Retraining - Wrenchwell', canActivate: [needs('qualifications.view')], loadComponent: () => lists().then((m) => m.RetrainingPage) },
  { path: 'authorization-warnings', title: 'Authorization warnings - Wrenchwell', canActivate: [needs('qualifications.view')],
    loadComponent: () => lists().then((m) => m.AuthorizationWarningsPage) },
  // Run 12 R6 (D13, Z10; F514, F536, F922): the incident log and the safety and compliance page live inside the lazy safety tree as
  // redirects to the generic pack record list of the incident type and to the home dashboard (which answers the pack page to a Safety
  // Coordinator); no component, no shell menu item; the incidents pack ships no applicability notice
  { path: 'incidents', pathMatch: 'full', redirectTo: '/records/pack/safety_incident' },
  { path: 'dashboard', pathMatch: 'full', redirectTo: '/' },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return r.redirectTo ? r : { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}

/** Run 13 R1 (initial bundle budget): the default export app.routes loads (loadChildren without .then; the named export stays for the specs). */
export default safetyRoutes;
