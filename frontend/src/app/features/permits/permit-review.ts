import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { prm } from '../../core/strings/prm';
import { StateBanner } from '../../shell/ui';
import { EmptyState } from '../../shell/table/empty-state';
import { siteTime } from '../work-orders/models';
import { itemsOf } from '../pack-records/pack-models';
import { PermitNav } from './permit-nav';
import { PermitReviewRow, PermitTemplateRow, permitSite, zoneOf } from './permit-models';

/** The pack record type of a program review (S18, F544); its records live on the existing pack record screens. */
export const REVIEW_TYPE = 'permit_program_review';

/**
 * Run 12 R2d (SAF-49; S18, F544, F684; spec R2 section 6): scr-prm-review (/permits/review, reports.view). The program review list of ONE site
 * (D2, never asked without siteId): issued permits of templates with a program review, filtered by permit, issue dates and "only permits not
 * yet reviewed" (needsReview, on by default): permit (to the detail), subject, issued, cancelled by, problems noted, why it is listed, the
 * review due date and the CLOSED review record that reviewed it (to the pack record). The review records themselves are created and opened
 * on the existing pack record screens (/records/pack/permit_program_review); the system never creates one (F684).
 */
@Component({
  selector: 'ww-permit-review',
  imports: [RouterLink, StateBanner, EmptyState, PermitNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.pr-filters{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end}.pr-filters > .ww-field{flex:1 1 160px;min-width:0}
    .pr-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}.pr-problems{white-space:pre-wrap;overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/permits">{{ c.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="pr-actions">
        @if (canRecords) { <a class="ww-btn" [routerLink]="['/records/pack', reviewType]" data-testid="prm-review-records">{{ s.records }}</a> }
        @if (canCreate) { <a class="ww-btn ww-btn--primary" [routerLink]="['/records/pack', reviewType, 'new']" data-testid="prm-review-new">{{ s.newRecord }}</a> }
      </div></div>
    <ww-permit-nav />
    <form role="search" class="ww-form pr-filters" [attr.aria-label]="c.filter" (submit)="$event.preventDefault(); search()" novalidate>
      <div class="ww-field"><label for="pr-site">{{ c.site }}</label>
        <select class="ww-select" id="pr-site" name="siteId" (change)="siteId.set($any($event.target).value)">
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
        </select></div>
      <div class="ww-field"><label for="pr-template">{{ c.template }}</label>
        <select class="ww-select" id="pr-template" name="templateId" (change)="templateId.set($any($event.target).value)">
          <option value="" [selected]="!templateId()">{{ c.anyTemplate }}</option>
          @for (t of templates(); track t.id) { <option [value]="t.id" [selected]="templateId() === t.id">{{ t.name }}</option> }
        </select></div>
      <div class="ww-field"><label for="pr-from">{{ s.from }}</label><input class="ww-input" id="pr-from" name="from" type="date" [value]="from()" (input)="from.set($any($event.target).value)" /></div>
      <div class="ww-field" [class.is-invalid]="!!rangeError()"><label for="pr-to">{{ s.to }}</label>
        <input class="ww-input" id="pr-to" name="to" type="date" [value]="to()" [attr.aria-invalid]="rangeError() ? 'true' : 'false'" [attr.aria-describedby]="rangeError() ? 'pr-to-e' : null" (input)="to.set($any($event.target).value)" />
        @if (rangeError()) { <span class="ww-error" id="pr-to-e">{{ rangeError() }}</span> }</div>
      <div class="ww-check"><input type="checkbox" id="pr-needs" name="needsReview" [checked]="needsReview()" (change)="needsReview.set($any($event.target).checked)" /><label for="pr-needs">{{ s.needsReview }}</label></div>
      <div><button type="submit" class="ww-btn">{{ c.filter }}</button></div>
    </form>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!siteId()) { <ww-empty-state [title]="s.none" [body]="s.noSite" /> }
      @else if (!list.length) { <ww-empty-state [title]="s.none" [body]="s.noneBody" /> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.permit }}</th><th scope="col">{{ s.subject }}</th><th scope="col">{{ s.issued }}</th><th scope="col">{{ s.cancelledBy }}</th>
            <th scope="col">{{ s.problems }}</th><th scope="col">{{ s.because }}</th><th scope="col">{{ s.due }}</th><th scope="col">{{ s.reviewedIn }}</th></tr></thead>
          <tbody>@for (r of list; track r.permitId) {
            <tr><td><a class="ww-rec" [routerLink]="['/permits', r.permitId]">{{ r.permitNumber || r.templateName }}</a><br /><span class="ww-muted">{{ r.templateName }}</span></td>
              <td>{{ r.subjectName ?? c.dash }}</td><td>{{ at(r.issuedAt) }}</td><td>{{ r.cancelledByName ?? c.dash }}</td>
              <td class="pr-problems">{{ r.problemsNoted ? (r.problemsText || c.yes) : c.no }}</td><td>{{ because(r.listedBecause) }}</td><td>{{ r.reviewDue ?? c.dash }}</td>
              <td>@if (r.reviewedInRecordId) { <a class="ww-rec" [routerLink]="['/records/pack', reviewType, r.reviewedInRecordId]">{{ r.reviewedInTitle || s.openRecord }}</a>@if (r.reviewedOn) { <br /><span class="ww-muted">{{ r.reviewedOn }}</span> } }
                @else { {{ c.dash }} }</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class PermitReviewPage implements OnInit {
  readonly s = prm.review;
  readonly c = prm.common;
  readonly reviewType = REVIEW_TYPE;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly canRecords = this.session.can('pack_records.view');
  readonly canCreate = this.session.can('pack_records.create');
  readonly siteId = signal(permitSite(this.session));
  readonly templateId = signal('');
  readonly from = signal('');
  readonly to = signal('');
  readonly needsReview = signal(true);
  readonly rangeError = signal<string | null>(null);
  readonly rows = signal<PermitReviewRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly templates = signal<PermitTemplateRow[]>([]);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  at = (iso: string | null | undefined) => (iso ? siteTime(iso, zoneOf(this.session, this.siteId())) : this.c.dash);
  because = (b: string) => this.s.reasons[b] ?? b;

  ngOnInit(): void {
    this.api.get<unknown>('/checklists/permit-templates').then((b) => this.templates.set(itemsOf<PermitTemplateRow>(b))).catch(() => undefined);
    void this.load();
  }

  search(): void {
    if (this.from() && this.to() && this.to() < this.from()) {
      this.rangeError.set(this.s.rangeInvalid);
      return;
    }
    this.rangeError.set(null);
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.rows.set(null);
    if (!this.siteId()) {
      this.rows.set([]); // no site of the person's own: never asked without one
      return;
    }
    try {
      this.rows.set(itemsOf<PermitReviewRow>(await this.api.get<unknown>('/permits/review-list', {
        siteId: this.siteId(), templateId: this.templateId() || null, from: this.from() || null, to: this.to() || null, needsReview: this.needsReview() ? true : null,
      })));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}
