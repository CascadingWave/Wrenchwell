import { Routes } from '@angular/router';
import { needs } from '../../core/session';
import { impNav } from '../../core/strings/imports-nav';

/**
 * Round R5a import routes (children of the staff shell). The wizard is guarded by view permission and shows its own
 * denied state, so a role without imports.create sees why (ui-spec section 5).
 * UX1 Round B (Standard 10.7): every wizard step has its own route. /imports/new is step 1 (the URL stays /imports/new,
 * as the UX1 E2E expects) and /imports/new/step/1..2 come before a batch exists; /imports/:id/step/1..5 once the file is
 * staged. /imports/:id stays the batch record.
 */
export const importRoutes: Routes = [
  { path: 'imports', title: 'Imports - Wrenchwell', canActivate: [needs('imports.view')], loadComponent: () => import('./import-list').then((m) => m.ImportListPage) },
  { path: 'imports/new', title: 'Import wizard - Wrenchwell', canActivate: [needs('imports.view')], loadComponent: () => import('./import-wizard').then((m) => m.ImportWizardPage) },
  { path: 'imports/new/step/:step', title: 'Import wizard - Wrenchwell', canActivate: [needs('imports.view')], loadComponent: () => import('./import-wizard').then((m) => m.ImportWizardPage) },
  { path: 'imports/:id/step/:step', title: 'Import wizard - Wrenchwell', canActivate: [needs('imports.view')], loadComponent: () => import('./import-wizard').then((m) => m.ImportWizardPage) },
  { path: 'imports/:id', title: 'Import batch - Wrenchwell', canActivate: [needs('imports.view')], loadComponent: () => import('./import-detail').then((m) => m.ImportDetailPage) },
];

/** Sidebar link of the Assets group (shown with imports.view). */
export const IMPORT_NAV = [{ label: impNav.imports, link: '/imports', permission: 'imports.view' }];
