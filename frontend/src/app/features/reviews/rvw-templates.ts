import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { rvw } from '../../core/strings/reviews';
import { StatusBadge } from '../../shell/table/status-badge';
import { StateBanner } from '../../shell/ui';
import { ReviewTemplate, itemsOf, roleOf, subjectWord } from './models';

/**
 * scr-rvw-template-list (/reviews/templates; PEN-10; reviews.administer): the review templates of the organization with their code and
 * name, the role that reviews, the clock template that counts the due date, the records they apply to, their options and state.
 */
@Component({
  selector: 'ww-rvw-templates',
  imports: [RouterLink, StatusBadge, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.crumb }}</li><li><a routerLink="/reviews">{{ list }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (items(); as all) {
      @if (!all.length) { <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.title }}</caption>
          <thead><tr><th scope="col">{{ s.code }}</th><th scope="col">{{ s.name }}</th><th scope="col">{{ s.role }}</th><th scope="col">{{ s.clockTemplate }}</th>
            <th scope="col">{{ s.subjects }}</th><th scope="col">{{ s.options }}</th><th scope="col">{{ s.state }}</th></tr></thead>
          <tbody>@for (t of all; track t.id) {
            <tr><td> {{ t.code }}</td><td> {{ t.name }}</td><td> {{ role(t) }}</td><td> {{ t.clockTemplateCode }}</td><td> {{ subjects(t) }}</td><td> {{ options(t) }}</td>
              <td><ww-status-badge [label]="t.status === 'retired' ? s.retired : s.active" [tone]="t.status === 'retired' ? 'neutral' : 'success'" /></td></tr>
          }</tbody></table></div>
        <div class="ww-listfoot"><span role="status">{{ all.length === 1 ? s.countOne : count(all.length) }}</span></div>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loading }}</div></div>
    }
  `,
})
export class RvwTemplates implements OnInit {
  readonly s = rvw.templates;
  readonly list = rvw.list.title;
  private readonly api = inject(Api);
  private readonly title = inject(Title);
  readonly items = signal<ReviewTemplate[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  role = roleOf;
  subjects = (t: ReviewTemplate) => (t.subjectKinds ?? []).map(subjectWord).join(', ') || rvw.common.dash;
  options = (t: ReviewTemplate) => [t.batchAllowed ? this.s.batch : '', t.signatureRequired ? this.s.signature : ''].filter(Boolean).join(', ') || rvw.common.dash;
  count = (n: number) => fmt(this.s.count, { count: n });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.items.set(itemsOf(await this.api.get<ReviewTemplate[] | { items: ReviewTemplate[] }>('/reviews/templates')));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }
}
