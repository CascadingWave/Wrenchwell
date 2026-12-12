import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Session } from '../../core/session';
import { rpt } from './reports-strings';
import { rpt4 } from './reports-strings-r4';

/**
 * scr-api-docs "API" (/reports/api; PLT-29-AC1/AC3/AC5/AC8, RPT-24-AC2): static text, the same for every role (no tier or plan): the base
 * path, how a key authenticates (the X-Api-Key header; keys never see costs), the version policy (additive within v1, Deprecation and Sunset
 * headers, /api/v2 a new prefix), the read endpoints with their scopes, the OpenAPI document (GET /api/v1/openapi.json) and the webhooks page.
 */
@Component({
  selector: 'ww-rpt-api-docs',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`td{overflow-wrap:anywhere}code{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-actions"><a class="ww-btn" routerLink="/reports/webhooks">{{ s.webhooks }}</a></div>
    </div>
    <p>{{ s.base }} <code>/api/v1</code>.</p>
    <section class="ww-card" aria-labelledby="api-auth-h">
      <h2 id="api-auth-h">{{ s.auth }}</h2>
      <p>{{ s.authBody }}</p>
      <p><strong>{{ s.costs }}</strong></p>
      @if (accounts()) { <p><a routerLink="/admin/service-accounts">{{ s.accounts }}</a></p> }
    </section>
    <section class="ww-card" aria-labelledby="api-pol-h">
      <h2 id="api-pol-h">{{ s.policy }}</h2>
      <ul><li>{{ s.p1 }}</li><li>{{ s.p2 }}</li><li>{{ s.p3 }}</li><li>{{ s.p4 }}</li></ul>
    </section>
    <section aria-labelledby="api-reads-h">
      <h2 id="api-reads-h">{{ s.reads }}</h2>
      <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
        <thead><tr><th scope="col">{{ s.path }}</th><th scope="col">{{ s.returns }}</th><th scope="col">{{ s.scope }}</th><th scope="col">{{ s.costCol }}</th></tr></thead>
        <tbody>
          @for (r of s.rows; track r[0]) {
            <tr><td><code>{{ r[0] }}</code></td><td>{{ r[1] }}</td><td>{{ r[2] }}</td><td>{{ r[0].includes('/kpis') ? s.costAbsent : s.never }}</td></tr>
          }
        </tbody></table></div>
    </section>
    <p class="ww-actions">
      <a class="ww-btn ww-btn--primary" href="/api/v1/openapi.json" download="openapi.v1.json">{{ s.openapi }}</a>
      <a class="ww-btn" routerLink="/reports/webhooks">{{ s.webhooks }}</a>
    </p>
  `,
})
export class ApiDocsPage {
  readonly c = rpt.common;
  readonly s = rpt4.api;
  private readonly session = inject(Session);
  readonly accounts = computed(() => this.session.can('service_accounts.view'));
}
