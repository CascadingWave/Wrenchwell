import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 9 R5 (PEN-35, PEN-36; D16): the children of the lazy parent 'documents' of app.routes (loadChildren; the initial bundle is at its
 * budget). Static paths before ':id'. The leave guard is added here because app.routes only guards its own entries.
 */
export const documentRoutes: Routes = ([
  { path: '', pathMatch: 'full', redirectTo: 'controlled' },
  { path: 'controlled', title: 'Controlled documents - Wrenchwell', canActivate: [needs('documents.view')], loadComponent: () => import('./controlled').then((m) => m.ControlledListPage) },
  { path: 'controlled/new', title: 'Register a controlled document - Wrenchwell', canActivate: [needs('documents.create')], loadComponent: () => import('./controlled').then((m) => m.ControlledNewPage) },
  { path: ':id', title: 'Document - Wrenchwell', canActivate: [needs('documents.view')], loadComponent: () => import('./document-detail').then((m) => m.DocumentDetailPage) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return r.redirectTo ? r : { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}

/** Run 13 R1 (initial bundle budget): the default export app.routes loads (loadChildren without .then; the named export stays for the specs). */
export default documentRoutes;
