import { EnvironmentInjector, inject, runInInjectionContext } from '@angular/core';
import { CanActivateFn, Route, Routes, UrlTree } from '@angular/router';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 14 R1 (initial bundle budget): the console shells, their session guard and the operator strings load with the console (lazy
 * operator-core chunk), not with the staff app; the same shells and the same guard (operatorSignedIn) as before.
 */
const core = () => import('./operator-core');
const operatorGuard: CanActivateFn = (route, state) => {
  const injector = inject(EnvironmentInjector);
  return core().then((m) => runInInjectionContext(injector, () => m.operatorSignedIn(route, state) as Promise<boolean | UrlTree>));
};

/**
 * Operator console routes (ui-spec section 3, A19/A20): a separate area under /operator with its own sign-in, its own
 * shell variant (ww-operator) and its own session guard. Never mixed into the staff sidebar.
 */
export const operatorRoutes: Routes = [
  {
    path: 'operator/sign-in',
    loadComponent: () => core().then((m) => m.OperatorBareShell),
    children: [{ path: '', title: 'Operator sign-in - Wrenchwell', loadComponent: () => import('./sign-in').then((m) => m.OperatorSignInPage) }],
  },
  {
    path: 'operator',
    loadComponent: () => core().then((m) => m.OperatorShell),
    canActivate: [operatorGuard],
    children: ([
      { path: '', pathMatch: 'full', redirectTo: 'tenants' },
      { path: 'tenants', title: 'Tenants - Operator console', loadComponent: () => import('./tenants').then((m) => m.TenantListPage) },
      { path: 'tenants/new', title: 'Provision tenant - Operator console', loadComponent: () => import('./tenants').then((m) => m.TenantAddPage) },
      { path: 'tenants/:id', title: 'Tenant - Operator console', loadComponent: () => import('./tenants').then((m) => m.TenantDetailPage) },
      { path: 'accounts', title: 'Operator accounts - Operator console', loadComponent: () => import('./accounts').then((m) => m.OperatorListPage) },
      { path: 'accounts/new', title: 'Add operator - Operator console', loadComponent: () => import('./accounts').then((m) => m.OperatorFormPage) },
      { path: 'accounts/:id', title: 'Operator account - Operator console', loadComponent: () => import('./accounts').then((m) => m.OperatorFormPage) },
      { path: 'templates', title: 'Provisioning templates - Operator console', loadComponent: () => import('./templates').then((m) => m.TemplateListPage) },
      { path: 'templates/new', title: 'Provisioning template - Operator console', loadComponent: () => import('./templates').then((m) => m.TemplateFormPage) },
      { path: 'templates/:id', title: 'Provisioning template - Operator console', loadComponent: () => import('./templates').then((m) => m.TemplateFormPage) },
      { path: 'operations', title: 'Operations register - Operator console', loadComponent: () => import('./operations').then((m) => m.OpsRegisterPage) },
      // Run 6 R4b (PLT-32): sandbox organizations, created and reset (replaced) by the operator only
      { path: 'sandboxes', title: 'Sandboxes - Operator console', loadComponent: () => import('./sandboxes').then((m) => m.SandboxesPage) },
    ] as Routes).map(withLeaveGuard),
  },
];

/** UX1 review M1: the console's forms are tracked like the staff app's, so every console page asks before a route change. */
function withLeaveGuard(r: Route): Route {
  return r.redirectTo ? r : { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
