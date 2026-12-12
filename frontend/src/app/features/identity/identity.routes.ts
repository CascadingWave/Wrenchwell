import { hasHashToken } from '../../core/link-token';
import { Routes } from '@angular/router';
import { needs } from '../../core/session';
import { idnNav } from '../../core/strings/identity-nav';

/** Round R6c identity and access routes: children of the staff shell ("new" before ":id"). */
export const identityStaffRoutes: Routes = [
  { path: 'admin/service-accounts', title: 'Service accounts - Wrenchwell', canActivate: [needs('service_accounts.view')], loadComponent: () => import('./service-accounts').then((m) => m.ServiceAccountListPage) },
  { path: 'admin/service-accounts/new', title: 'Add service account - Wrenchwell', canActivate: [needs('service_accounts.create')], loadComponent: () => import('./service-accounts').then((m) => m.ServiceAccountFormPage) },
  { path: 'admin/service-accounts/:id', title: 'Service account - Wrenchwell', canActivate: [needs('service_accounts.view')], loadComponent: () => import('./service-accounts').then((m) => m.ServiceAccountFormPage) },
  { path: 'admin/teams', title: 'Teams - Wrenchwell', canActivate: [needs('teams.view')], loadComponent: () => import('./teams').then((m) => m.TeamListPage) },
  { path: 'admin/teams/new', title: 'Add team - Wrenchwell', canActivate: [needs('teams.create')], loadComponent: () => import('./teams').then((m) => m.TeamFormPage) },
  { path: 'admin/teams/:id', title: 'Team - Wrenchwell', canActivate: [needs('teams.view')], loadComponent: () => import('./teams').then((m) => m.TeamFormPage) },
  { path: 'admin/qualification-types', title: 'Qualification types - Wrenchwell', canActivate: [needs('qualifications.view')], loadComponent: () => import('./qualification-types').then((m) => m.QualificationTypesPage) },
  // delegations: any signed-in person (the staff shell guard); the API filters to the person's own unless delegations.view
  { path: 'admin/delegations', title: 'Delegations - Wrenchwell', loadComponent: () => import('./delegations').then((m) => m.DelegationListPage) },
  { path: 'admin/delegations/new', title: 'Add delegation - Wrenchwell', loadComponent: () => import('./delegations').then((m) => m.DelegationFormPage) },
  { path: 'admin/delegations/:id', title: 'Delegation - Wrenchwell', loadComponent: () => import('./delegations').then((m) => m.DelegationFormPage) },
];

/** Public password reset routes (PLT-21), children of the bare shell: request, and completion with the token in the path. */
export const identityPublicRoutes: Routes = [
  // C-16: /password-reset#<token> opens the completion page (the fragment never reaches a server); otherwise the request page
  { path: '', canMatch: [() => hasHashToken()], title: 'Set new password - Wrenchwell', loadComponent: () => import('./password-reset').then((m) => m.PasswordResetCompletePage) },
  { path: '', title: 'Reset password - Wrenchwell', loadComponent: () => import('./password-reset').then((m) => m.PasswordResetRequestPage) },
  { path: ':token', title: 'Set new password - Wrenchwell', loadComponent: () => import('./password-reset').then((m) => m.PasswordResetCompletePage) },
];

/** Admin sidebar entries added by R6c; an empty permission means any signed-in person. */
export const IDENTITY_NAV = [
  { label: idnNav.teams, link: '/admin/teams', permission: 'teams.view' },
  { label: idnNav.qualificationTypes, link: '/admin/qualification-types', permission: 'qualifications.view' },
  { label: idnNav.serviceAccounts, link: '/admin/service-accounts', permission: 'service_accounts.view' },
  { label: idnNav.delegations, link: '/admin/delegations', permission: '' },
];
