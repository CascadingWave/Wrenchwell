import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { MainAction } from '../../shell/table/main-action';
import { StatusBadge } from '../../shell/table/status-badge';
import { StateBanner } from '../../shell/ui';
import { ClockTemplateSummary, capText, ruleText } from './models';
import { clk } from './strings';

/**
 * scr-clk-template-list (/clocks/templates; PMS-20, PEN-01; Developer ruling R1c-1): the clock templates of the organization with the
 * mockup's columns Template (name, code under it) / Rule / Cap / Version / Status (Active or Retired, plus the Regulated chip). "Show
 * retired" asks the server for retired templates too (includeRetired=true). "Add template" needs clocks.administer; without it the main
 * action is disabled with the reason beside it (PEN-01-AC13).
 */
@Component({
  selector: 'ww-clk-template-list',
  imports: [RouterLink, MainAction, StatusBadge, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <ww-main-action [label]="s.add" [link]="canAdminister ? '/clocks/templates/new' : null" [disabledReason]="canAdminister ? '' : s.addWhy" />
    </div>
    <p class="ww-hint">{{ s.hint }}</p>
    <div class="ww-field"><div class="ww-check">
      <input type="checkbox" id="clk-retired" [checked]="retired()" (change)="toggleRetired($any($event.target).checked)" />
      <label for="clk-retired">{{ s.showRetired }}</label>
    </div></div>
    @if (error(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (items(); as list) {
      @if (!list.length) {
        <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.title }}</caption>
          <thead><tr><th scope="col">{{ s.template }}</th><th scope="col">{{ s.rule }}</th><th scope="col">{{ s.cap }}</th><th scope="col">{{ s.version }}</th><th scope="col">{{ s.status }}</th></tr></thead>
          <tbody>@for (t of list; track t.id) {
            <tr><td><a [routerLink]="['/clocks/templates', t.id]">{{ t.name }}</a><br><span class="ww-muted">{{ t.code }}</span></td>
              <td> {{ rule(t) }}</td><td> {{ cap(t) }}</td><td> v{{ t.currentVersion }} </td>
              <td>@if (t.state === 'retired') { <ww-status-badge [label]="s.retired" tone="neutral" /> } @else { <ww-status-badge [label]="s.active" tone="success" /> }
                @if (t.regulated) { <span class="ww-chip ww-chip--warning">{{ s.regulated }}</span> }</td></tr>
          }</tbody></table>
          <div class="ww-listfoot"><span role="status">{{ countText(list.length) }}</span></div></div>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loading }}</div></div>
    }
  `,
})
export class ClkTemplateList implements OnInit {
  readonly s = clk.list;
  readonly c = clk.common;
  private readonly api = inject(Api);
  private readonly title = inject(Title);
  readonly canAdminister = inject(Session).can('clocks.administer');
  readonly retired = signal(false);
  readonly items = signal<ClockTemplateSummary[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  rule = ruleText;
  cap = (t: ClockTemplateSummary) => capText(t.capDays);
  countText = (n: number) => (n === 1 ? this.s.countOne : fmt(this.s.count, { count: n }));

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  toggleRetired(on: boolean): void {
    this.retired.set(on);
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const r = await this.api.get<{ items: ClockTemplateSummary[] }>('/clocks/templates', { includeRetired: this.retired() ? true : null });
      this.items.set(r.items ?? []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }
}
