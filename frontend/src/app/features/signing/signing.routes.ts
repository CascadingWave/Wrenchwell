import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 9 R3 routes (PEN-19 to PEN-28; Functional Spec Pack enablement R3 section 6): the children of the lazy parents of app.routes
 * (loadChildren; the initial bundle is at its budget). Each child repeats its parent's guard or a stricter one; 'new' is declared before ':id'.
 * - 'audit/signatures' (audit.view, D38): ':kind/:id' the verify and as-signed screen.
 * - 'admin/signing' (pack_records.view, K525): 'slots' (pack_records.view), 'step-up' (pack_records.administer, K523).
 * - 'admin/people/sign-only' (users.view): '' list, 'new' (users.administer), ':id' (users.view).
 * - 'records/certifications' (pack_records.view): '' list (New needs pack_records.sign), ':id' detail.
 */
export const signatureAuditRoutes: Routes = ([
  { path: ':kind/:id', title: 'Signature - Wrenchwell', canActivate: [needs('audit.view')], loadComponent: () => import('./sig-verify').then((m) => m.SigVerifyPage) },
] as Routes).map(guarded);

export const signingAdminRoutes: Routes = ([
  { path: '', pathMatch: 'full', redirectTo: 'slots' },
  { path: 'slots', title: 'Signature slots - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => import('./sig-admin').then((m) => m.SlotRulesPage) },
  { path: 'step-up', title: 'Step-up settings - Wrenchwell', canActivate: [needs('pack_records.administer')], loadComponent: () => import('./sig-admin').then((m) => m.StepUpPage) },
] as Routes).map(guarded);

export const signOnlyRoutes: Routes = ([
  { path: '', pathMatch: 'full', title: 'Sign-only accounts - Wrenchwell', canActivate: [needs('users.view')], loadComponent: () => import('./sign-only').then((m) => m.SignOnlyListPage) },
  { path: 'new', title: 'New sign-only account - Wrenchwell', canActivate: [needs('users.administer')], loadComponent: () => import('./sign-only').then((m) => m.SignOnlyDetailPage) },
  { path: ':id', title: 'Sign-only account - Wrenchwell', canActivate: [needs('users.view')], loadComponent: () => import('./sign-only').then((m) => m.SignOnlyDetailPage) },
] as Routes).map(guarded);

export const certificationRoutes: Routes = ([
  { path: '', pathMatch: 'full', title: 'Certifications - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => import('./certifications').then((m) => m.CertListPage) },
  { path: ':id', title: 'Certification - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => import('./certifications').then((m) => m.CertDetailPage) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return r.redirectTo ? r : { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
