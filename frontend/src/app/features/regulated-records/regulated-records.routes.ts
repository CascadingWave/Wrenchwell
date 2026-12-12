import { Routes } from '@angular/router';
import { needs, signedIn } from '../../core/session';

/**
 * Run 15 R1 (REC-01, spec 4.1): the children of the ONE lazy parent 'regulated-records' of app.routes (loadChildren of this file's default
 * export, no permission guard on the parent: each child carries its own verb; the initial bundle is at its budget). The settings screen is a
 * loadComponent route (its own chunk); later Pack D rounds add their screens here.
 */
export const regulatedRecordsRoutes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'settings' },
  { path: 'settings', title: 'Regulated records settings - Wrenchwell', canActivate: [needs('configuration.view')],
    loadComponent: () => import('./rr-settings').then((m) => m.RegulatedRecordsSettingsPage) },
  // Run 15 R2 (F1602, C2; REC-20): the credential requests (users.administer), list and detail, one lazy chunk
  { path: 'credential-requests', title: 'Credential requests - Wrenchwell', canActivate: [needs('users.administer')],
    loadComponent: () => import('./credential-requests').then((m) => m.CredentialRequestListPage) },
  { path: 'credential-requests/:id', title: 'Credential request - Wrenchwell', canActivate: [needs('users.administer')],
    loadComponent: () => import('./credential-requests').then((m) => m.CredentialRequestDetailPage) },
  // Run 15 R3 (REC-33, REC-34, REC-35, REC-40; E4, E5, E6, E10): signing locks, authenticator checks, access review, signed-record search (one lazy chunk)
  { path: 'signing-locks', title: 'Signing locks - Wrenchwell', canActivate: [needs('users.administer')],
    loadComponent: () => import('./rr-r3-pages').then((m) => m.SigningLocksPage) },
  { path: 'signing-locks/:id', title: 'Signing lock - Wrenchwell', canActivate: [needs('users.administer')],
    loadComponent: () => import('./rr-r3-pages').then((m) => m.SigningLockDetailPage) },
  { path: 'credential-checks', title: 'Authenticator checks - Wrenchwell', canActivate: [needs('users.administer')],
    loadComponent: () => import('./rr-r3-pages').then((m) => m.CredentialChecksPage) },
  { path: 'access-review', title: 'Access review - Wrenchwell', canActivate: [needs('users.administer')],
    loadComponent: () => import('./rr-r3-pages').then((m) => m.AccessReviewPage) },
  { path: 'signatures', title: 'Find signed records - Wrenchwell', canActivate: [needs('reports.view')],
    loadComponent: () => import('./rr-r3-pages').then((m) => m.SignatureSearchPage) },
  // Run 15 R4 (REC-48, D2): each signed-in person's own policies to acknowledge (no verb: the server answers the caller's own list)
  { path: 'policies', title: 'My policies to acknowledge - Wrenchwell', canActivate: [signedIn],
    loadComponent: () => import('./rr-r4-pages').then((m) => m.PolicyAcknowledgmentsPage) },
];

/** The default export app.routes loads (loadChildren without .then; the named export stays for the specs). */
export default regulatedRecordsRoutes;
