import { Routes } from '@angular/router';
import { needs } from '../../core/session';
import { BareShell } from '../../shell/staff-shell';

/**
 * Round R5b routes. Top-level (before the staff shell): the phone scan screens in the bare phone shell
 * (/assets/scan and /a/:code, the URL a QR label encodes; signed out, the guard keeps the target and returns after
 * sign-in, AST-24 S6) and the public badge sign-in (/badge). Staff-shell children: the label print screen.
 */
export const labelTopRoutes: Routes = [
  {
    path: 'assets/scan',
    loadComponent: () => import('./scan').then((m) => m.PhoneShell),
    canActivate: [needs('assets.view')],
    children: [{ path: '', title: 'Scan label - Wrenchwell', loadComponent: () => import('./scan').then((m) => m.ScanPage) }],
  },
  {
    path: 'a/:code',
    loadComponent: () => import('./scan').then((m) => m.PhoneShell),
    canActivate: [needs('assets.view')],
    children: [{ path: '', title: 'Scan label - Wrenchwell', loadComponent: () => import('./scan').then((m) => m.ScanPage) }],
  },
  {
    path: 'badge',
    component: BareShell,
    children: [{ path: '', title: 'Badge sign-in - Wrenchwell', loadComponent: () => import('./badge').then((m) => m.BadgeSignInPage) }],
  },
];

export const labelStaffRoutes: Routes = [
  { path: 'assets/labels', title: 'Print labels - Wrenchwell', canActivate: [needs('labels.view')], loadComponent: () => import('./label-print').then((m) => m.LabelPrintPage) },
];
