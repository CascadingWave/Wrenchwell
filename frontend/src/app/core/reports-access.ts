import { Injectable, inject, signal } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { Api } from './api';
import { Session } from './session';

/** ReportAccessView (GET /api/v1/reports/access; the SERVER's decision, never re-derived from permission keys on the client). */
export interface ReportAccessView {
  dashboards: boolean;
  catalog: boolean;
  draftKpi: boolean;
  approveKpi: boolean;
  editTargets: boolean;
  export: boolean;
  viewCosts: 'all' | 'some' | 'none';
  /** reports.administer (snapshot recompute); absent from an older server. */
  recompute?: boolean;
  /** reports.export for the CSV routes (R3); absent from an older server. */
  exportCsv?: boolean;
  /** Run 6 R2 (K304, K309): reports.administer AND cost access; absent from an older server. */
  budgets?: boolean;
  /** Run 6 R3 (K320): the operations-page rule, reports.create (builder, custom dashboards) and reports.edit (alerts); absent from an older server. */
  operations?: boolean;
  create?: boolean;
  alerts?: boolean;
}

/**
 * Run 6 R1b (RPT-05, A11): the reports access decision. Asked once per sign-in (organization, person and permission set); no request at all
 * without reports.view (no 403 in the failed-request counter); a refused or failed answer is null (the menu hides the group, nothing throws).
 * Eager on purpose (the menu reads it), so it stays tiny and imports no reports strings.
 */
@Injectable({ providedIn: 'root' })
export class ReportsAccess {
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly view = signal<ReportAccessView | null>(null);
  private key: string | null = null;
  private pending: Promise<ReportAccessView | null> | null = null;

  load(): Promise<ReportAccessView | null> {
    const me = this.session.me();
    if (!me || !this.session.can('reports.view')) {
      this.key = null;
      this.pending = null;
      this.view.set(null);
      return Promise.resolve(null);
    }
    const key = `${me.organization.id}/${me.user.id}/${[...me.permissions].sort().join(',')}`;
    if (this.key === key && this.pending) return this.pending;
    this.key = key;
    const p: Promise<ReportAccessView | null> = this.api.get<ReportAccessView>('/reports/access').then(
      (v) => {
        if (this.pending === p) this.view.set(v);
        return v;
      },
      () => {
        if (this.pending === p) {
          this.view.set(null);
          this.pending = null;
          this.key = null;
        }
        return null;
      },
    );
    this.pending = p;
    return p;
  }
}

/** Child guard of the KPI screens (A11): the server's catalog decision; otherwise the denied page (no library read). */
export const catalogGuard: CanActivateFn = async () => {
  const access = inject(ReportsAccess);
  const router = inject(Router);
  const v = await access.load();
  return v?.catalog ? true : router.createUrlTree(['/denied']);
};

/** Whether a menu group is shown by the reports decision (only the 'reports' group depends on it). Run 6 R3 (K321): dashboards or catalog. */
export function reportsGroupShown(groupId: string, access: ReportsAccess): boolean {
  const v = access.view();
  return groupId !== 'reports' || v?.catalog === true || v?.dashboards === true;
}

/** Run 6 R3 (K321, A11): inside the reports group, Dashboards follows the server's dashboards decision and every other item its catalog decision. */
export function reportsItemShown(route: string, access: ReportsAccess): boolean {
  if (!route.startsWith('/reports/')) return true;
  const v = access.view();
  return route === '/reports/dashboards' ? v?.dashboards === true : v?.catalog === true;
}
