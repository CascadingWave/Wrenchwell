import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { rq } from '../../core/strings/requests';
import { StateBanner } from '../../shell/ui';
import { RequestListItem, RequestPage, displayReference, shortDateTime } from './models';

/** Rows asked for at once (R2a has no paging screen; the triage queue of R2b pages properly). */
export const MINE_PAGE_SIZE = 100;

/**
 * My requests (/requests/mine; WRQ-01, PEN-31 AC1): GET /requests answers the caller's own requests (all in scope for a
 * caller with requests.triage; the R2b triage queue is the reviewer's screen). Newest first; reference, problem,
 * location, the requester-facing status label from the server, reported time and a safety marker in words.
 */
@Component({
  selector: 'ww-my-requests',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ n.requests }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (canCreate) { <div class="ww-actions"><a class="ww-btn ww-btn--primary" routerLink="/requests/new">{{ n.add }}</a></div> }</div>
    @if (error(); as e) {
      <ww-state [error]="e" [what]="s.what" (retry)="load()" />
    } @else if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ c.loading }}</div></div>
    } @else if (!rows().length) {
      <div class="ww-empty"><p>{{ s.empty }}</p></div>
    } @else {
      <div class="ww-tablewrap ww-tablewrap--scroll">
        <table class="ww-table">
          <caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr>
            <th scope="col">{{ s.colRef }}</th><th scope="col">{{ s.colWhat }}</th><th scope="col">{{ s.colWhere }}</th>
            <th scope="col">{{ s.colStatus }}</th><th scope="col">{{ s.colSubmitted }}</th>
          </tr></thead>
          <tbody>
            @for (r of rows(); track r.id) {
              <tr>
                <td class="ww-mono">{{ ref(r) }}</td>
                <td>{{ r.description ?? c.dash }}@if (r.safetyFlag) { <span class="ww-chip ww-chip--danger">{{ s.safety }}</span> }</td>
                <td>{{ r.locationLabel }}</td>
                <td><span class="ww-chip ww-chip--info">{{ r.statusLabel || r.status }}</span></td>
                <td>{{ when(r.submittedAt) }}</td>
              </tr>
            }
          </tbody>
        </table>
        <div class="ww-listfoot"><span>{{ countText() }}</span></div>
      </div>
    }
  `,
})
export class MyRequestsPage implements OnInit {
  readonly s = rq.mine;
  readonly c = rq.common;
  readonly n = rq.nav;
  private readonly api = inject(Api);
  readonly canCreate = inject(Session).can('requests.create');
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly page = signal<RequestPage | null>(null);
  readonly rows = computed(() => [...(this.page()?.items ?? [])].sort((a, b) => b.submittedAt.localeCompare(a.submittedAt)));
  readonly countText = computed(() => fmt(this.s.count, { shown: this.rows().length, total: this.page()?.total ?? 0 }));
  ref = (r: RequestListItem) => displayReference(r.referenceCode);
  when = (iso: string) => shortDateTime(iso);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      // R2b: mine=true keeps this the caller's own requests in every status (GET /requests is the triage queue for reviewers)
      this.page.set(await this.api.get<RequestPage>('/requests', { mine: true, pageSize: MINE_PAGE_SIZE }));
    } catch (x) {
      this.error.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }
}
