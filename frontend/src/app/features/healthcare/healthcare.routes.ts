import { Routes } from '@angular/router';
import { needs } from '../../core/session';

/**
 * Run 13b R1 (HCF-06; F1520): the children of the ONE lazy parent 'healthcare' of app.routes (loadChildren of this file's default export, no
 * permission guard on the parent: each child carries its own verb; the initial bundle is at its budget). The notice route carries
 * data.noticeCode (the Healthcare applicability notice, the shared ww-pack-notice). Later rounds add their screens here.
 */
const pages = () => import('./healthcare-pages');
const imp = () => import('./impairments');

export const healthcareRoutes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'notice' },
  { path: 'notice', title: 'Healthcare applicability notice - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => pages().then((m) => m.HealthcareNoticePage),
    data: { noticeCode: 'healthcare_applicability' } },
  // Run 13b R2 (HCF-19 to HCF-28): the impairment board, history, open form and record (one lazy chunk, impairments.ts)
  { path: 'impairments', title: 'Fire protection impairments - Wrenchwell', canActivate: [needs('healthcare.view')], loadComponent: () => imp().then((m) => m.ImpairmentBoardPage) },
  { path: 'impairments/history', title: 'Impairment history - Wrenchwell', canActivate: [needs('healthcare.view')], loadComponent: () => imp().then((m) => m.ImpairmentBoardPage),
    data: { history: true } },
  { path: 'impairments/new', title: 'Open an impairment - Wrenchwell', canActivate: [needs('healthcare.create')], loadComponent: () => imp().then((m) => m.ImpairmentNewPage) },
  { path: 'doors', title: 'Set door flags - Wrenchwell', canActivate: [needs('assets.edit')], loadComponent: () => import('./doors').then((m) => m.HealthcareDoorsPage) }, // Run 13b R3 (HCF-33)
  { path: 'impairments/:id', title: 'Fire protection impairment - Wrenchwell', canActivate: [needs('healthcare.view')], loadComponent: () => imp().then((m) => m.ImpairmentDetailPage) },
];

/** The default export app.routes loads (loadChildren without .then; the named export stays for the specs). */
export default healthcareRoutes;
