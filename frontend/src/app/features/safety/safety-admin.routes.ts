import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 12 R1e (SAF-24, SAF-34; spec R1 section 6; F634): the Safety screens that live with the administration screens, under ONE lazy
 * parent 'admin' declared after every other admin route of app.routes (the initial bundle is at its budget; an admin path no other route
 * matches reaches these children and otherwise falls through). Each child carries its own verb, title and the leave guard.
 */
const admin = () => import('./safety-admin');

export const safetyAdminRoutes: Routes = ([
  { path: 'identity/qualifications/:id/print', title: 'Training record - Wrenchwell', canActivate: [needs('qualifications.view')],
    loadComponent: () => admin().then((m) => m.TrainingRecordPage) },
  { path: 'access/role-templates', title: 'Role templates - Wrenchwell', canActivate: [needs('roles.view')], loadComponent: () => admin().then((m) => m.RoleTemplatesPage) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
