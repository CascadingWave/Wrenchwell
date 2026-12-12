import { Routes } from '@angular/router';
import { needs } from '../../core/session';

/** Round R3 notifications and platform operations: children of the staff shell (signed in by the parent route). */
export const notificationRoutes: Routes = [
  { path: 'notifications', title: 'Notifications - Wrenchwell', loadComponent: () => import('./inbox').then((m) => m.InboxPage) },
  { path: 'account/notifications', title: 'Notification preferences - Wrenchwell', loadComponent: () => import('./preferences').then((m) => m.PreferencesPage) },
  { path: 'admin/notifications/delivery', title: 'Delivery log - Wrenchwell', canActivate: [needs('notifications.view')], loadComponent: () => import('./delivery').then((m) => m.DeliveryLogPage) },
  { path: 'admin/jobs', title: 'Background jobs - Wrenchwell', canActivate: [needs('organization.view')], loadComponent: () => import('./jobs').then((m) => m.JobsPage) },
  { path: 'about', title: 'About - Wrenchwell', loadComponent: () => import('./about').then((m) => m.AboutPage) },
];
