import { Routes } from '@angular/router';
import { needs } from '../../core/session';

/** Round R3 routes (configuration, organization settings, sites, single sign-on): children of the staff shell. */
export const configRoutes: Routes = [
  { path: 'admin/settings', title: 'Organization settings - Wrenchwell', canActivate: [needs('organization.view')], loadComponent: () => import('./settings').then((m) => m.SettingsPage) },
  { path: 'admin/settings/templates', title: 'Notification templates - Wrenchwell', canActivate: [needs('notifications.view')], loadComponent: () => import('./settings').then((m) => m.TemplatesPage) },
  { path: 'admin/settings/changes', pathMatch: 'full', redirectTo: '/admin/config-changes' },
  { path: 'admin/config-changes', title: 'Configuration change log - Wrenchwell', canActivate: [needs('configuration.view')], loadComponent: () => import('./config-changes').then((m) => m.ConfigChangeListPage) },
  { path: 'admin/packs', title: 'Pack switches - Wrenchwell', canActivate: [needs('configuration.view')], loadComponent: () => import('./packs').then((m) => m.PackSwitchesPage) },
  { path: 'admin/packs/content', title: 'Pack content versions - Wrenchwell', canActivate: [needs('configuration.view')], loadComponent: () => import('./packs').then((m) => m.PackContentPage) },
  { path: 'admin/lists', title: 'Configuration lists - Wrenchwell', canActivate: [needs('configuration.view')], loadComponent: () => import('./lists').then((m) => m.ConfigListsPage) },
  { path: 'admin/custom-fields', title: 'Custom fields - Wrenchwell', canActivate: [needs('configuration.view')], loadComponent: () => import('./custom-fields').then((m) => m.CustomFieldsPage) },
  { path: 'admin/numbering', title: 'Numbering sequences - Wrenchwell', canActivate: [needs('configuration.view')], loadComponent: () => import('./numbering').then((m) => m.NumberingPage) },
  { path: 'admin/sso', title: 'Single sign-on providers - Wrenchwell', canActivate: [needs('organization.view')], loadComponent: () => import('./sso').then((m) => m.SsoProvidersPage) },
  { path: 'admin/sites', title: 'Sites - Wrenchwell', canActivate: [needs('sites.view')], loadComponent: () => import('./sites').then((m) => m.SiteListPage) },
  { path: 'admin/sites/new', title: 'Add site - Wrenchwell', canActivate: [needs('sites.create')], loadComponent: () => import('./sites').then((m) => m.SiteAddPage) },
  { path: 'admin/sites/:id', title: 'Site - Wrenchwell', canActivate: [needs('sites.view')], loadComponent: () => import('./sites').then((m) => m.SiteDetailPage) },
];
