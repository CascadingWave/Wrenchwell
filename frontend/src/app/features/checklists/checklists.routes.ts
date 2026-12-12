import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 3 R4a routes, loaded lazily through loadChildren (the initial bundle is at its budget: the route table, its titles and
 * every string stay in this chunk). The leave guard is added here because app.routes only guards its own entries.
 * checklistRoutes are the children of /checklists; inspectionRoutes the children of /work-orders/:id/inspection.
 */
export const checklistRoutes: Routes = ([
  { path: '', pathMatch: 'full', redirectTo: 'templates' },
  { path: 'templates', title: 'Checklist templates - Wrenchwell', canActivate: [needs('checklists.view')], loadComponent: () => import('./chk-template-list').then((m) => m.ChecklistTemplateListPage) },
  // Run 9 R6 (PEN-44): the limit sets of number steps (organization-wide; checklists.administer)
  { path: 'limit-sets', title: 'Limit sets - Wrenchwell', canActivate: [needs('checklists.administer')], loadComponent: () => import('./chk-limit-sets').then((m) => m.LimitSetsPage) },
  { path: 'templates/new', title: 'New checklist template - Wrenchwell', canActivate: [needs('checklists.view')], loadComponent: () => import('./chk-template-editor').then((m) => m.ChecklistTemplateEditorPage) },
  // Run 9 R5 (PEN-34): a permit template and its versions
  { path: 'permit-templates/:id', title: 'Permit template - Wrenchwell', canActivate: [needs('checklists.view')], loadComponent: () => import('./chk-permit-template-detail').then((m) => m.PermitTemplateDetailPage) },
  { path: 'templates/:id', title: 'Checklist template - Wrenchwell', canActivate: [needs('checklists.view')], loadComponent: () => import('./chk-template-editor').then((m) => m.ChecklistTemplateEditorPage) },
] as Routes).map(guarded);

export const inspectionRoutes: Routes = ([
  { path: ':recordId', title: 'Inspection record - Wrenchwell', canActivate: [needs('checklists.view')], loadComponent: () => import('./chk-inspection-record').then((m) => m.InspectionRecordPage) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return r.redirectTo ? r : { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
