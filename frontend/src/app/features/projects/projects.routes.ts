import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 4 R8 project routes (K151): the children of the ONE lazy parent 'projects' of app.routes (loadChildren; the initial bundle is at its
 * budget). 'new' is declared before ':id' so it never reads as a project with the id "new". Every route needs projects.view (the parent's
 * guard too); a new project needs projects.create, an edit projects.edit.
 */
const view = [needs('projects.view')];
const form = () => import('./prj-form').then((m) => m.PrjForm);

export const projectRoutes: Routes = ([
  { path: '', pathMatch: 'full', title: 'Projects - Wrenchwell', canActivate: view, loadComponent: () => import('./prj-list').then((m) => m.PrjList) },
  { path: 'new', title: 'New project - Wrenchwell', canActivate: [needs('projects.create')], loadComponent: form },
  { path: ':id', title: 'Project - Wrenchwell', canActivate: view, loadComponent: () => import('./prj-detail').then((m) => m.PrjDetail) },
  { path: ':id/edit', title: 'Edit project - Wrenchwell', canActivate: [needs('projects.edit')], loadComponent: form },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
