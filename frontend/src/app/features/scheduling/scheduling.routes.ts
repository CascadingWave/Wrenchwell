import { inject } from '@angular/core';
import { CanActivateFn, Route, Router, Routes } from '@angular/router';
import { Session, needs } from '../../core/session';
import { BOARD_VERBS } from '../../shell/menu';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 4 R1c scheduling routes (PLN-08, PLN-09), loaded lazily through loadChildren under three prefixes (the initial bundle is at its
 * budget): /sites/:siteId/time-zone, /scheduling/time-zone (with a site picker) and /planning/calendar-exclusions.
 */
const tz = () => import('./pln-site-timezone').then((m) => m.PlnSiteTimezone);
const view = [needs('scheduling.view')];

/** Run 7 CO-R7-16 (D2): the board and the backlog API need a board verb besides scheduling.view (PlanningBoard.EnsureBoardReaderAsync). */
const boardVerb: CanActivateFn = () => {
  const session = inject(Session);
  return BOARD_VERBS.some((p) => session.can(p)) || inject(Router).createUrlTree(['/denied']);
};
const board = [...view, boardVerb];

export const siteRoutes: Routes = ([
  { path: ':siteId/time-zone', title: 'Site time zone - Wrenchwell', canActivate: view, loadComponent: tz },
] as Routes).map(guarded);

/**
 * Run 4 R2b PM screens (Functional Spec PM 10): every route lazy; 'pm/changes' is declared before 'pm/:id' so it never reads as a PM
 * with the id "changes".
 */
const review = () => import('./pm-change-review').then((m) => m.PmChangeReview);
const pmForm = () => import('./pm-form').then((m) => m.PmForm);
const routeForm = () => import('./pm-route-form').then((m) => m.PmRouteForm);

export const schedulingRoutes: Routes = ([
  { path: 'time-zone', title: 'Site time zone - Wrenchwell', canActivate: view, loadComponent: tz },
  { path: 'pm', title: 'PM schedules - Wrenchwell', canActivate: view, loadComponent: () => import('./pm-list').then((m) => m.PmList) },
  { path: 'pm/new', title: 'PM schedule - Wrenchwell', canActivate: [needs('scheduling.create')], loadComponent: pmForm },
  { path: 'pm/changes', title: 'PM changes - Wrenchwell', canActivate: view, loadComponent: review },
  { path: 'pm/changes/:id', title: 'Review PM change - Wrenchwell', canActivate: view, loadComponent: review },
  // Run 4 R3b: declared before 'pm/:id' so neither reads as a PM with the id "lookahead" or "compliance"
  { path: 'pm/lookahead', title: 'PM look-ahead - Wrenchwell', canActivate: view, loadComponent: () => import('./pm-lookahead').then((m) => m.PmLookahead) },
  { path: 'pm/compliance', title: 'PM compliance - Wrenchwell', canActivate: view, loadComponent: () => import('./pm-compliance').then((m) => m.PmCompliance) },
  // Run 4 R4b (scr-pm-import, PMS-18): declared before 'pm/:id' so it never reads as a PM with the id "import"
  { path: 'pm/import', title: 'Import PM schedules - Wrenchwell', canActivate: [needs('scheduling.create')], loadComponent: () => import('./pm-import').then((m) => m.PmImport) },
  { path: 'pm/:id/edit', title: 'PM schedule - Wrenchwell', canActivate: view, loadComponent: pmForm },
  { path: 'pm/:id', title: 'PM schedule - Wrenchwell', canActivate: view, loadComponent: () => import('./pm-detail').then((m) => m.PmDetail) },
  // Run 4 R5b (K87): the inspection tracker, the pre-use submit screen and the route form; the literal segments ('preuse', 'new') are
  // declared before the parameter routes so neither reads as an id
  { path: 'inspections', title: 'Inspections - Wrenchwell', canActivate: view, loadComponent: () => import('./ins-list').then((m) => m.InsList) },
  { path: 'inspections/preuse/:cycleId', title: 'Pre-use check - Wrenchwell', canActivate: view, loadComponent: () => import('./ins-preuse').then((m) => m.InsPreuse) },
  { path: 'inspections/:id', title: 'Inspection - Wrenchwell', canActivate: view, loadComponent: () => import('./ins-detail').then((m) => m.InsDetail) },
  { path: 'routes/new', title: 'Route - Wrenchwell', canActivate: [needs('scheduling.create')], loadComponent: routeForm },
  { path: 'routes/:id', title: 'Route - Wrenchwell', canActivate: view, loadComponent: routeForm },
  // Run 4 R6a (K107): the schedule board (its @angular/cdk/drag-drop import stays in this lazy chunk), the Schedule-to dialog's route
  // (scheduling.move), availability and the frozen-week screen
  { path: 'board', title: 'Schedule board - Wrenchwell', canActivate: board, loadComponent: () => import('./pln-board').then((m) => m.PlnBoard) },
  { path: 'schedule/:workOrderId', title: 'Schedule to - Wrenchwell', canActivate: [needs('scheduling.move')], loadComponent: () => import('./pln-schedule').then((m) => m.PlnSchedule) },
  { path: 'availability', title: 'Availability - Wrenchwell', canActivate: view, loadComponent: () => import('./pln-availability').then((m) => m.PlnAvailability) },
  { path: 'freeze', title: 'Frozen week - Wrenchwell', canActivate: view, loadComponent: () => import('./pln-freeze').then((m) => m.PlnFreeze) },
  // Run 4 R6b (K118, K120, K123): the backlog and the print view, lazy like every scheduling screen
  { path: 'backlog', title: 'Backlog - Wrenchwell', canActivate: board, loadComponent: () => import('./pln-backlog').then((m) => m.PlnBacklog) },
  { path: 'print', title: 'Print schedule - Wrenchwell', canActivate: view, loadComponent: () => import('./pln-print').then((m) => m.PlnPrint) },
  { path: 'my-day', redirectTo: '/work/my' }, // K130: the Scheduling menu's My day opens the Run 3 /work/my page (extended in R6b)
] as Routes).map(guarded);

export const planningRoutes: Routes = ([
  { path: 'calendar-exclusions', title: 'Site calendar exceptions - Wrenchwell', canActivate: view, loadComponent: () => import('./pln-calendar-exclusions').then((m) => m.PlnCalendarExclusions) },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
