import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { food } from '../../core/strings/food';
import { StateBanner } from '../../shell/ui';
import { CLIENT_OPERATION_HEADER, isRetryableFailure, uuidv7 } from '../work-orders/client-id';
import { FoodRecordAnswer, foodR7Text, isFoodReviewTask, reviewOutcomeText } from './food-r7-models';

/** A row of GET /reviews/tasks as this page reads it. */
interface FoodTask {
  id: string; templateCode?: string; templateName?: string; siteId?: string; subjectKind: string; subjectId?: string | null; recordLabel?: string | null;
  state: string; late: boolean; dueLocalDate?: string | null; siteTzId?: string | null; outcome?: string | null; assigneeRoleName?: string | null;
}

type Tab = 'open' | 'done';

/**
 * Run 15 R7 (FDA-36; spec 4.6): the Food review tasks (/food/reviews; reviews.view). The review queue (GET /reviews/tasks?state=) filtered to the
 * Food templates (food.review_*). A task is completed by its signed review record, never by Complete: "Record the review"
 * (pack_records.create; POST /food/review-tasks/{id}/record with X-Client-Operation-Id, replay gives the same record) opens the
 * records review record, which is then signed in slot 1 on the pack record screen. Done tasks show the outcome in words.
 */
@Component({
  selector: 'ww-food-reviews',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.fr-tabs{display:flex;flex-wrap:wrap;gap:var(--ww-s2);margin:0 0 var(--ww-s3)} td{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/food">{{ c.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <div class="fr-tabs" role="group" [attr.aria-label]="s.state">
      <button type="button" class="ww-btn" [class.ww-btn--primary]="tab() === 'open'" [attr.aria-pressed]="tab() === 'open'" (click)="choose('open')">{{ s.openState }}</button>
      <button type="button" class="ww-btn" [class.ww-btn--primary]="tab() === 'done'" [attr.aria-pressed]="tab() === 'done'" (click)="choose('done')">{{ s.doneState }}</button>
    </div>
    @if (notice(); as n) { <p class="ww-error" role="alert">{{ n }}</p> }
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (items(); as list) {
      @if (!list.length) { <div class="ww-empty"><h2>{{ s.empty }}</h2></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.record }}</th><th scope="col">{{ s.review }}</th><th scope="col">{{ s.due }}</th><th scope="col">{{ s.state }}</th>
            @if (tab() === 'done') { <th scope="col">{{ s.outcome }}</th> }<th scope="col">{{ s.actions }}</th></tr></thead>
          <tbody>@for (t of list; track t.id) {
            <tr><td><a [routerLink]="['/reviews', t.id]">{{ label(t) }}</a></td><td>{{ t.templateName ?? c.dash }}</td><td>{{ t.dueLocalDate ?? c.dash }}</td>
              <td>{{ stateText(t) }}</td>
              @if (tab() === 'done') { <td>{{ outcome(t.outcome) }}</td> }
              <td>@if (t.state === 'open') {
                <button type="button" class="ww-btn ww-btn-sm ww-btn--primary" [disabled]="!canCreate || !!busy()" [attr.aria-describedby]="canCreate ? null : 'fr-why'"
                  (click)="recordReview(t)">{{ busy() === t.id ? s.recording : s.recordReview }}</button>
              }</td></tr>
          }</tbody></table></div>
        @if (!canCreate) { <p class="ww-hint" id="fr-why">{{ s.needCreate }}</p> }
      }
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
  `,
})
export class FoodReviewTasksPage implements OnInit {
  readonly s = food.r7.reviews;
  readonly c = food.common;
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  readonly canCreate = inject(Session).can('pack_records.create');
  readonly tab = signal<Tab>('open');
  readonly items = signal<FoodTask[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal<string | null>(null);
  /** One operation id per task (kept after no answer, so the retry answers the same record). */
  private readonly ops = new Map<string, string>();
  private seq = 0;

  outcome = reviewOutcomeText;
  label = (t: FoodTask) => t.recordLabel ?? (t.subjectId ? `${t.subjectKind.replace(/_/g, ' ')} ${t.subjectId.slice(0, 8)}` : t.subjectKind);
  stateText = (t: FoodTask) => (t.state === 'open' ? (t.late ? this.s.late : this.s.openState) : this.s.doneState);

  ngOnInit(): void {
    void this.load();
  }

  choose(t: Tab): void {
    if (t === this.tab() && this.items()) return;
    this.tab.set(t);
    void this.load();
  }

  async load(): Promise<void> {
    const mine = ++this.seq;
    this.error.set(null);
    this.items.set(null);
    try {
      const b = await this.api.get<FoodTask[] | { items?: FoodTask[] }>('/reviews/tasks', { state: this.tab() });
      const all = Array.isArray(b) ? b : (b?.items ?? []);
      if (mine === this.seq) this.items.set(all.filter(isFoodReviewTask));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (mine === this.seq) this.error.set(x);
    }
  }

  async recordReview(t: FoodTask): Promise<void> {
    if (this.busy() || !this.canCreate) return;
    this.busy.set(t.id);
    this.notice.set(null);
    let op = this.ops.get(t.id);
    if (!op) this.ops.set(t.id, (op = uuidv7()));
    try {
      const r = await this.api.post<FoodRecordAnswer>(`/food/review-tasks/${t.id}/record`, {}, { [CLIENT_OPERATION_HEADER]: op });
      this.ops.delete(t.id);
      await this.router.navigate(['/records/pack', r.recordTypeCode || 'fda_record_review', r.id]);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.ops.delete(t.id);
      this.notice.set(isRetryableFailure(x) ? this.s.notSaved : fmt('{a} {b}', { a: this.s.failed, b: foodR7Text(x) ?? x.problem?.detail ?? '' }).trim());
    } finally {
      this.busy.set(null);
    }
  }
}
