import { Route, Routes } from '@angular/router';
import { needs } from '../../core/session';
import { leaveGuard } from '../../shell/dirty';

/**
 * Run 13 R1 (FLT-08, FLT-12; spec R1 section 6; F1227): the children of the ONE lazy parent 'fleet' of app.routes (loadChildren, no
 * permission guard on the parent: each child carries its own verb, so a person with assets.view alone still reaches the notice; the initial
 * bundle is at its budget). The notice route carries data.noticeCode (the Fleet applicability notice, the shared ww-pack-notice); every
 * child has a title, its verb and the leave guard. Later rounds add the vehicle file and the DVIR screens here.
 */
const pages = () => import('./fleet-pages');
/** Run 13 R2 (spec R2 section 6): the driver screens and the shop and admin screens, one lazy chunk each (budget). */
const driver = () => import('./dvir-driver');
const shop = () => import('./dvir-shop');
/** Run 13 R4 (FLT-51, FLT-52; spec R4 section 6): the fleet board and the files in retention, one lazy chunk (budget). */
const board = () => import('./fleet-board');

export const fleetRoutes: Routes = ([
  { path: '', pathMatch: 'full', redirectTo: 'vehicles' },
  { path: 'notice', title: 'Fleet applicability notice - Wrenchwell', canActivate: [needs('assets.view')], loadComponent: () => pages().then((m) => m.FleetNoticePage),
    data: { noticeCode: 'fleet_applicability' } },
  { path: 'vehicles', title: 'Fleet vehicles - Wrenchwell', canActivate: [needs('fleet.view')], loadComponent: () => pages().then((m) => m.FleetVehiclesPage) },
  // Run 13 R2 (FL8, RS-2): the driver routes carry checklists.execute (the Operator and Driver role is not widened); the shop routes
  // pack_records.view (recording a certification needs pack_records.sign, the server decides); the settings fleet.view (changes fleet.administer)
  { path: 'start/:assetId', title: 'Start a report - Wrenchwell', canActivate: [needs('checklists.execute')], loadComponent: () => driver().then((m) => m.FleetStartPage) },
  { path: 'dvir/new/:assetId', title: 'New inspection report - Wrenchwell', canActivate: [needs('checklists.execute')], loadComponent: () => driver().then((m) => m.DvirNewPage) },
  { path: 'dvir/mine', title: 'My reports today - Wrenchwell', canActivate: [needs('checklists.execute')], loadComponent: () => driver().then((m) => m.DvirMinePage) },
  { path: 'dvir', pathMatch: 'full', title: 'Inspection reports - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => shop().then((m) => m.DvirShopListPage) },
  { path: 'dvir/:id/certify', title: 'Certify repairs - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => shop().then((m) => m.DvirCertifyPage) },
  { path: 'dvir/:id', title: 'Inspection report - Wrenchwell', canActivate: [needs('checklists.execute')], loadComponent: () => driver().then((m) => m.DvirDriverPage) },
  { path: 'settings', title: 'Fleet settings - Wrenchwell', canActivate: [needs('fleet.view')], loadComponent: () => shop().then((m) => m.FleetSettingsPage) },
  // Run 13 R4 (contract 8): the report definition codes are the Fleet pack's data (named here at the route, as the notice code is)
  { path: 'board', title: 'Fleet board - Wrenchwell', canActivate: [needs('reports.view')], loadComponent: () => board().then((m) => m.FleetBoardPage),
    data: { reportCode: 'fleet_board' } },
  { path: 'files-in-retention', title: 'Files in retention - Wrenchwell', canActivate: [needs('reports.view')],
    loadComponent: () => board().then((m) => m.FleetFilesInRetentionPage), data: { reportCode: 'fleet_files_in_retention' } },
] as Routes).map(guarded);

function guarded(r: Route): Route {
  return r.redirectTo ? r : { ...r, canDeactivate: [...(r.canDeactivate ?? []), leaveGuard] };
}

/** Run 13 R1 (initial bundle budget): the default export app.routes loads (loadChildren without .then; the named export stays for the specs). */
export default fleetRoutes;
