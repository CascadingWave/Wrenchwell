import { Routes } from '@angular/router';
import { needs } from '../../core/session';

/**
 * Round R4 structure routes (children of the staff shell): the location tree (AST-01), location types, asset classes,
 * criticality. The literal /assets/... paths are listed before any /assets/:id route so they win the match.
 */
export const locationRoutes: Routes = [
  { path: 'locations', title: 'Locations - Wrenchwell', canActivate: [needs('locations.view')], loadComponent: () => import('./locations').then((m) => m.LocationListPage) },
  { path: 'locations/new', title: 'Add location - Wrenchwell', canActivate: [needs('locations.create')], loadComponent: () => import('./locations').then((m) => m.LocationAddPage) },
  // Run 7 R3 (ONB-R7-3): the location mode of the label print page; declared before locations/:id so "labels" is never read as an id
  {
    path: 'locations/labels', title: 'Location labels - Wrenchwell', canActivate: [needs('labels.create')], data: { labelMode: 'locations' },
    loadComponent: () => import('../labels/label-print').then((m) => m.LabelPrintPage),
  },
  { path: 'locations/:id', title: 'Location - Wrenchwell', canActivate: [needs('locations.view')], loadComponent: () => import('./locations').then((m) => m.LocationDetailPage) },
  { path: 'assets/location-types', title: 'Location types - Wrenchwell', canActivate: [needs('locations.view')], loadComponent: () => import('./reference').then((m) => m.LocationTypesPage) },
  { path: 'assets/criticality', title: 'Criticality scale - Wrenchwell', canActivate: [needs('asset_classes.view')], loadComponent: () => import('./reference').then((m) => m.CriticalityPage) },
  { path: 'assets/classes', title: 'Asset classes - Wrenchwell', canActivate: [needs('asset_classes.view')], loadComponent: () => import('./classes').then((m) => m.ClassListPage) },
  { path: 'assets/classes/new', title: 'Add asset class - Wrenchwell', canActivate: [needs('asset_classes.create')], loadComponent: () => import('./classes').then((m) => m.ClassFormPage) },
  { path: 'assets/classes/:id', title: 'Asset class - Wrenchwell', canActivate: [needs('asset_classes.view')], loadComponent: () => import('./classes').then((m) => m.ClassFormPage) },
];
