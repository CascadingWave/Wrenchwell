import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 9 R4 routes (PEN-29, PEN-30, PEN-32, PEN-33; Functional Spec Pack enablement R4 section 6): the children of the lazy parents of
 * app.routes (loadChildren; the initial bundle is at its budget). Each child repeats its parent's guard or a stricter one; 'new' before ':id'.
 * - 'admin/identity/qualified-on' (qualifications.view): '' the by-scope list.
 * - 'admin/identity/qualification-requirements' (qualifications.view): '' list, 'new' (qualifications.administer), ':id'.
 * - 'admin/identity/visibility-rules' (roles.view): '' list, 'new' (roles.administer), ':id'.
 * - 'admin/identity/external-accounts' (users.view): '' list, 'new' (users.administer), ':id'.
 */
export const qualifiedOnRoutes: Routes = ([
  { path: '', pathMatch: 'full', title: 'Qualified on - Wrenchwell', canActivate: [needs('qualifications.view')], loadComponent: () => import('./qualified-on').then((m) => m.QualifiedOnPage) },
] as Routes).map(guarded);

export const qualRequirementRoutes: Routes = ([
  { path: '', pathMatch: 'full', title: 'Qualification requirements - Wrenchwell', canActivate: [needs('qualifications.view')], loadComponent: () => import('./qual-requirements').then((m) => m.QualRequirementListPage) },
  { path: 'new', title: 'New requirement - Wrenchwell', canActivate: [needs('qualifications.administer')], loadComponent: () => import('./qual-requirements').then((m) => m.QualRequirementPage) },
  { path: ':id', title: 'Qualification requirement - Wrenchwell', canActivate: [needs('qualifications.view')], loadComponent: () => import('./qual-requirements').then((m) => m.QualRequirementPage) },
] as Routes).map(guarded);

export const visibilityRuleRoutes: Routes = ([
  { path: '', pathMatch: 'full', title: 'Visibility rules - Wrenchwell', canActivate: [needs('roles.view')], loadComponent: () => import('./visibility-rules').then((m) => m.VisibilityRuleListPage) },
  { path: 'new', title: 'New visibility rule - Wrenchwell', canActivate: [needs('roles.administer')], loadComponent: () => import('./visibility-rules').then((m) => m.VisibilityRulePage) },
  { path: ':id', title: 'Visibility rule - Wrenchwell', canActivate: [needs('roles.view')], loadComponent: () => import('./visibility-rules').then((m) => m.VisibilityRulePage) },
] as Routes).map(guarded);

export const externalAccountRoutes: Routes = ([
  { path: '', pathMatch: 'full', title: 'External accounts - Wrenchwell', canActivate: [needs('users.view')], loadComponent: () => import('./external-accounts').then((m) => m.ExternalListPage) },
  { path: 'new', title: 'New external account - Wrenchwell', canActivate: [needs('users.administer')], loadComponent: () => import('./external-accounts').then((m) => m.ExternalDetailPage) },
  { path: ':id', title: 'External account - Wrenchwell', canActivate: [needs('users.view')], loadComponent: () => import('./external-accounts').then((m) => m.ExternalDetailPage) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return r.redirectTo ? r : { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
