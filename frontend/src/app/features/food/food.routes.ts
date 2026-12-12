import { Routes } from '@angular/router';
import { needs } from '../../core/session';

/**
 * Run 15 R5 (FDA-01, FDA-11; spec 4.9): the children of the ONE lazy parent 'food' of app.routes (loadChildren of this file's default export, no
 * permission guard on the parent: each child carries its own verb; the initial bundle is at its budget). 'broken-parts/new' is declared before
 * 'broken-parts/:id'. Later rounds add their screens here.
 */
const pages = () => import('./food-pages');
const broken = () => import('./broken-parts');

export const foodRoutes: Routes = [
  { path: '', pathMatch: 'full', title: 'Food - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => pages().then((m) => m.FoodHomePage) },
  { path: 'notice', title: 'Food applicability notice - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => pages().then((m) => m.FoodNoticePage),
    data: { noticeCode: 'food_applicability' } },
  { path: 'broken-parts', title: 'Broken and missing parts - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => broken().then((m) => m.BrokenPartListPage) },
  { path: 'broken-parts/new', title: 'Record a broken or missing part - Wrenchwell', canActivate: [needs('pack_records.create')],
    loadComponent: () => broken().then((m) => m.BrokenPartNewPage) },
  // Run 15 R6 (FDA-15, FDA-26): the protected Food settings (food.view; a change needs configuration.edit, the server decides)
  { path: 'settings', title: 'Food settings - Wrenchwell', canActivate: [needs('food.view')], loadComponent: () => import('./food-settings').then((m) => m.FoodSettingsPage) },
  // Run 15 R7 (FDA-36): the Food review tasks (reviews.view; recording a review needs pack_records.create, the server decides the site)
  { path: 'reviews', title: 'Food review tasks - Wrenchwell', canActivate: [needs('reviews.view')], loadComponent: () => import('./food-reviews').then((m) => m.FoodReviewTasksPage) },
  // Run 15 R8 (FDA-55): the Food floor list (food.view; read only, each item opens its own screen)
  { path: 'floor', title: 'Food floor list - Wrenchwell', canActivate: [needs('food.view')], loadComponent: () => import('./food-floor').then((m) => m.FoodFloorPage) },
  { path: 'broken-parts/:id', title: 'Broken or missing part - Wrenchwell', canActivate: [needs('pack_records.view')], loadComponent: () => broken().then((m) => m.BrokenPartDetailPage) },
];

/** The default export app.routes loads (loadChildren without .then; the named export stays for the specs). */
export default foodRoutes;
