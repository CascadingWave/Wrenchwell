import { Route, Routes } from '@angular/router';
import { leaveGuard } from '../../shell/dirty';
import { catalogGuard } from './reports-access';
import { dashboardsGuard, operationsGuard, reportsViewGuard } from './reports-guards';

/**
 * Run 6 R1b reporting routes (R3b adds dashboards, the operations page, the catalog, viewer and print view, the builder, saved reports, alerts and
 * the imports and exports catalog): the children of the ONE lazy parent 'reports' of app.routes (loadChildren, guarded there by reports.view; the
 * initial bundle is at its budget). Every KPI screen also needs the server's catalog decision (A11, catalogGuard). Literal segments
 * (kpi/settings, kpi/targets) come before kpi/:code. Every child is behind the leave guard (UX1 9.10). No reports strings here (lazy only).
 */
const catalog = [catalogGuard];

export const REPORTS_ROUTES: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'kpi' },
  ...([
    { path: 'kpi', title: 'KPI library - Wrenchwell', canActivate: catalog, loadComponent: () => import('./kpi-library').then((m) => m.KpiLibraryPage) },
    { path: 'kpi/settings', title: 'Report settings - Wrenchwell', canActivate: catalog, loadComponent: () => import('./kpi-settings').then((m) => m.KpiSettingsPage) },
    { path: 'kpi/targets', title: 'KPI targets - Wrenchwell', canActivate: catalog, loadComponent: () => import('./kpi-targets').then((m) => m.KpiTargetsPage) },
    { path: 'kpi/:code/versions', title: 'KPI version - Wrenchwell', canActivate: catalog, loadComponent: () => import('./kpi-version').then((m) => m.KpiVersionPage) },
    { path: 'kpi/:code/trend', title: 'KPI trend - Wrenchwell', canActivate: catalog, loadComponent: () => import('./kpi-trend').then((m) => m.KpiTrendPage) },
    // Run 6 R2b (RPT-27, RPT-18, RPT-15): budgets (the page also needs the server's budgets decision, K304), the data-quality dashboard and the
    // compliance reports (the list before the code parameter)
    { path: 'budgets', title: 'Budgets - Wrenchwell', canActivate: catalog, loadComponent: () => import('./budgets').then((m) => m.BudgetsPage) },
    { path: 'data-quality', title: 'Data quality - Wrenchwell', canActivate: catalog, loadComponent: () => import('./data-quality-dashboard').then((m) => m.DataQualityDashboardPage) },
    { path: 'compliance', title: 'Compliance reports - Wrenchwell', canActivate: catalog, loadComponent: () => import('./compliance').then((m) => m.CompliancePage) },
    { path: 'compliance/:code', title: 'Compliance report - Wrenchwell', canActivate: catalog, loadComponent: () => import('./compliance').then((m) => m.ComplianceReportPage) },
    // Run 6 R3b (RPT-19, 20, 22, 01, 02, 23, 04, PLT-31): literal segments before parameters; the catalog screens ask the catalog decision (A11)
    { path: 'dashboards', title: 'Dashboards - Wrenchwell', canActivate: [dashboardsGuard], loadComponent: () => import('./dashboards').then((m) => m.DashboardsPage) },
    { path: 'dashboards/:id', title: 'Dashboard - Wrenchwell', canActivate: [dashboardsGuard], loadComponent: () => import('./dashboards').then((m) => m.DashboardViewPage) },
    { path: 'dashboards/:id/edit', title: 'Edit dashboard - Wrenchwell', canActivate: [dashboardsGuard], loadComponent: () => import('./dashboard-edit').then((m) => m.DashboardEditPage) },
    { path: 'operations', title: 'Operations overview - Wrenchwell', canActivate: [operationsGuard], loadComponent: () => import('./ops-leader').then((m) => m.OpsLeaderPage) },
    { path: 'catalog', title: 'Report catalog - Wrenchwell', canActivate: catalog, loadComponent: () => import('./catalog').then((m) => m.CatalogPage) },
    { path: 'catalog/:code', title: 'Report - Wrenchwell', canActivate: catalog, loadComponent: () => import('./viewer').then((m) => m.ReportViewerPage) },
    { path: 'catalog/:code/print', title: 'Print view - Wrenchwell', canActivate: catalog, loadComponent: () => import('./viewer').then((m) => m.ReportPrintPage) },
    { path: 'builder', title: 'Report builder - Wrenchwell', canActivate: catalog, loadComponent: () => import('./builder').then((m) => m.ReportBuilderPage) },
    { path: 'saved', title: 'Saved reports - Wrenchwell', canActivate: [reportsViewGuard], loadComponent: () => import('./saved').then((m) => m.SavedReportsPage) },
    { path: 'saved/:id', title: 'Saved report - Wrenchwell', canActivate: [reportsViewGuard], loadComponent: () => import('./saved').then((m) => m.SavedRunPage) },
    { path: 'alerts', title: 'KPI alerts - Wrenchwell', canActivate: [reportsViewGuard], loadComponent: () => import('./alerts').then((m) => m.KpiAlertsPage) },
    { path: 'imports-exports', title: 'Imports and exports - Wrenchwell', canActivate: [reportsViewGuard], loadComponent: () => import('./imports-exports').then((m) => m.ImportsExportsPage) },
    // Run 6 R4b (RPT-03, RPT-21, RPT-17, PLT-29, PLT-30, PLT-54): schedules (literal segments new and deliveries before :id), the delivery a
    // message links to (ReportingDeliveryLinks), the executive summary print view, audit packets, the API page, webhooks and the onboarding
    { path: 'imports-exports/onboarding', title: 'Set up your starting data - Wrenchwell', canActivate: [reportsViewGuard], loadComponent: () => import('./onboarding').then((m) => m.OnboardingPage) },
    { path: 'schedules', title: 'Report schedules - Wrenchwell', canActivate: [reportsViewGuard], loadComponent: () => import('./schedules').then((m) => m.SchedulesPage) },
    { path: 'schedules/new', title: 'New report schedule - Wrenchwell', canActivate: [reportsViewGuard], loadComponent: () => import('./schedules').then((m) => m.ScheduleFormPage) },
    { path: 'schedules/deliveries', title: 'Delivery log - Wrenchwell', canActivate: [reportsViewGuard], loadComponent: () => import('./schedules').then((m) => m.DeliveriesPage) },
    { path: 'schedules/deliveries/:id', title: 'Delivery - Wrenchwell', canActivate: [reportsViewGuard], loadComponent: () => import('./schedules').then((m) => m.DeliveryPage) },
    { path: 'schedules/:id', title: 'Report schedule - Wrenchwell', canActivate: [reportsViewGuard], loadComponent: () => import('./schedules').then((m) => m.ScheduleViewPage) },
    { path: 'exec-summary', title: 'Monthly executive summary - Wrenchwell', canActivate: [reportsViewGuard], loadComponent: () => import('./exec-summary').then((m) => m.ExecSummaryPage) },
    { path: 'packets', title: 'Audit packets - Wrenchwell', canActivate: [reportsViewGuard], loadComponent: () => import('./packets').then((m) => m.PacketsPage) },
    { path: 'api', title: 'API - Wrenchwell', canActivate: [reportsViewGuard], loadComponent: () => import('./api-docs').then((m) => m.ApiDocsPage) },
    { path: 'webhooks', title: 'Webhooks and events - Wrenchwell', canActivate: [reportsViewGuard], loadComponent: () => import('./webhooks').then((m) => m.WebhooksPage) },
  ] as Routes).map(guarded),
];

function guarded(r: Route): Route {
  return { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}
