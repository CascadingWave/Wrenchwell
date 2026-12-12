import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { ReportsAccess } from './reports-access';

/**
 * Run 6 R3b route guards of the reporting children (lazy; never imported by an eager file). Every guard reads the SERVER's decision
 * (GET /reports/access); the API refuses on its own whatever a guard lets through.
 */

/** Dashboards (RPT-19, RPT-22): the server's dashboards decision. */
export const dashboardsGuard: CanActivateFn = async () => {
  const v = await inject(ReportsAccess).load();
  return v?.dashboards ? true : inject(Router).createUrlTree(['/denied']);
};

/** Saved reports (RPT-02, K321): any reports decision (a report shared with the person is listed; a run still needs the server's A11 rule). */
export const reportsViewGuard: CanActivateFn = async () => {
  const router = inject(Router);
  const v = await inject(ReportsAccess).load();
  return v && (v.dashboards || v.catalog) ? true : router.createUrlTree(['/denied']);
};

/** Operations overview (RPT-20, K317): refused only when the server says operations false (the page shows the server's 403 otherwise). */
export const operationsGuard: CanActivateFn = async () => {
  const router = inject(Router);
  const v = await inject(ReportsAccess).load();
  return v && v.operations !== false && (v.dashboards || v.catalog) ? true : router.createUrlTree(['/denied']);
};
