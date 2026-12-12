import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 4 R7b automation routes (K142, K144): the children of the ONE lazy parent 'admin/automation' of app.routes (loadChildren; the initial
 * bundle is at its budget). 'rules/new' is declared before 'rules/:id' so it never reads as a rule with the id "new". Every route needs
 * automation.view (the parent's guard too); a new rule needs automation.create.
 */
const view = [needs('automation.view')];
const form = () => import('./aut-rule-form').then((m) => m.AutRuleForm);

export const automationRoutes: Routes = ([
  { path: '', pathMatch: 'full', title: 'Automation rules - Wrenchwell', canActivate: view, loadComponent: () => import('./aut-rule-list').then((m) => m.AutRuleList) },
  { path: 'rules/new', title: 'New automation rule - Wrenchwell', canActivate: [needs('automation.create')], loadComponent: form },
  { path: 'rules/:id', title: 'Automation rule - Wrenchwell', canActivate: view, loadComponent: form },
  { path: 'rules/:id/test', title: 'Test rule - Wrenchwell', canActivate: view, loadComponent: () => import('./aut-rule-test').then((m) => m.AutRuleTest) },
  { path: 'runs', title: 'Automation run log - Wrenchwell', canActivate: view, loadComponent: () => import('./aut-run-log').then((m) => m.AutRunLog) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
