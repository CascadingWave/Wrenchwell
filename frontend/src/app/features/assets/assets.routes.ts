import { Routes } from '@angular/router';
import { needs } from '../../core/session';
import { ast } from '../../core/strings/assets';

/**
 * Round R4 asset routes: children of the staff shell. Static paths come before 'assets/:id'. The add screens are
 * guarded by view permission and show their own denied state, so a role without create sees why (ui-spec section 5).
 */
export const assetRoutes: Routes = [
  { path: 'assets', title: 'Assets - Wrenchwell', canActivate: [needs('assets.view')], loadComponent: () => import('./asset-list').then((m) => m.AssetListPage) },
  { path: 'assets/new', title: 'Add asset - Wrenchwell', canActivate: [needs('assets.view')], loadComponent: () => import('./asset-add').then((m) => m.AssetAddPage) },
  { path: 'assets/transfers', title: 'Transfers - Wrenchwell', canActivate: [needs('transfers.view')], loadComponent: () => import('./transfers').then((m) => m.TransferListPage) },
  { path: 'assets/transfers/new', title: 'Request transfer - Wrenchwell', canActivate: [needs('transfers.view')], loadComponent: () => import('./transfers').then((m) => m.TransferAddPage) },
  { path: 'assets/transfers/:id', title: 'Transfer - Wrenchwell', canActivate: [needs('transfers.view')], loadComponent: () => import('./transfers').then((m) => m.TransferDetailPage) },
  // Round E custody (AST-30, INV-29): static paths before 'assets/:id'; the list also serves the Tools view (?tools=1)
  { path: 'assets/custody', title: 'Custody - Wrenchwell', canActivate: [needs('custody.view')], loadComponent: () => import('./custody-list').then((m) => m.CustodyListPage) },
  { path: 'assets/custody/check-out', title: 'Check out an asset - Wrenchwell', canActivate: [needs('custody.create')], loadComponent: () => import('./custody-checkout').then((m) => m.CustodyCheckOutPage) },
  { path: 'assets/custody/check-in', title: 'Check in an asset - Wrenchwell', canActivate: [needs('custody.view')], loadComponent: () => import('./custody-checkin').then((m) => m.CustodyCheckInPage) },
  { path: 'assets/custody/:id/check-in', title: 'Check in an asset - Wrenchwell', canActivate: [needs('custody.view')], loadComponent: () => import('./custody-checkin').then((m) => m.CustodyCheckInPage) },
  { path: 'assets/data-quality', title: 'Data-quality items - Wrenchwell', canActivate: [needs('data_quality.view')], loadComponent: () => import('./data-quality').then((m) => m.DataQualityPageView) },
  { path: 'assets/restrictions', title: 'Restricted editing - Wrenchwell', canActivate: [needs('assets.view')], loadComponent: () => import('./restrictions').then((m) => m.RestrictionsPage) },
  { path: 'assets/idle', title: 'Idle assets - Wrenchwell', canActivate: [needs('assets.view')], loadComponent: () => import('./holds-list').then((m) => m.IdleAssetsPage) }, // Run 9 R5 (PEN-38)
  { path: 'assets/:id/timeline', title: 'Timeline - Wrenchwell', canActivate: [needs('assets.view')], data: { subject: 'asset' }, loadComponent: () => import('./timeline').then((m) => m.TimelinePageView) },
  { path: 'assets/:id', title: 'Asset - Wrenchwell', canActivate: [needs('assets.view')], loadComponent: () => import('./asset-detail').then((m) => m.AssetDetailPage) },
  { path: 'locations/:id/timeline', title: 'Timeline - Wrenchwell', canActivate: [needs('assets.view')], data: { subject: 'location' }, loadComponent: () => import('./timeline').then((m) => m.TimelinePageView) },
];

/** Sidebar links of the Assets group, each shown only with its view permission. */
export const ASSET_NAV = [
  { label: ast.nav.assets, link: '/assets', permission: 'assets.view', exact: true },
  { label: ast.nav.transfers, link: '/assets/transfers', permission: 'transfers.view', exact: false },
  // Run 4 R1c: inline (same words as core/strings/custody nav.custody), so the custody string table stays out of the initial bundle
  { label: 'Custody', link: '/assets/custody', permission: 'custody.view', exact: false },
  { label: ast.nav.dataQuality, link: '/assets/data-quality', permission: 'data_quality.view', exact: false },
];
