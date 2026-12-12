import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { rec } from '../../core/strings/asset-records';
import { StateBanner } from '../../shell/ui';
import { FormErrors, routeError } from '../config/common';
import { AssetWarrantiesView, WarrantyDraft, WarrantyRow, validateWarranty, warrantyBody, warrantyTone } from './models';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';

/**
 * Warranties section of scr-ast-asset-detail (AST-21): provider, start, end, lead time and status per the mockup,
 * with terms and linked documents; several per asset; an expired warranty stays, labelled expired. Add warranty
 * pre-fills the lead time from rule data; the expiry alert is sent by the daily job, once.
 */
@Component({
  selector: 'ww-asset-warranties',
  imports: [FormsModule, StateBanner, SortHeader, StatusBadge, ListFoot, EmptyState],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-card" id="t-warranties">
      <h2 id="t-warranties-h" tabindex="-1">{{ s.title }}</h2>
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      <ww-state [error]="actionError()" [what]="s.what" [retryable]="false" />
      @if (loadError()) {
        <ww-state [error]="loadError()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
      } @else if (view(); as v) {
        @if (v.items.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th wwSort="provider" [state]="sort" [label]="s.colProvider"></th><th wwSort="start" [state]="sort" [label]="s.colStart"></th><th wwSort="end" [state]="sort" [label]="s.colEnd"></th><th wwSort="lead" [state]="sort" [label]="s.colLead"></th>
              <th wwSort="status" [state]="sort" [label]="s.colStatus"></th><th scope="col">{{ s.colTerms }}</th><th scope="col">{{ s.colDocs }}</th></tr></thead>
            <tbody>@for (w of sorted(v.items); track w.id) {
              <tr><td>{{ w.provider }}</td><td>{{ w.startDate }}</td><td>{{ w.endDate }}</td>
                <td class="ww-num">{{ w.alertLeadDays }} <span class="ww-hint">{{ fmt(s.alertFrom, { date: w.alertFrom }) }}</span></td>
                <td><ww-status-badge data-testid="warranty-status" [label]="state(w)" [tone]="tone(w.status)" /></td>
                <td>{{ w.terms ?? c.dash }}</td><td>{{ docs(w) }}</td></tr>
            }</tbody></table></div>
          <ww-list-foot [shown]="v.items.length" [total]="v.items.length" [noun]="s.noun" [showZone]="false" />
          <p class="ww-hint">{{ s.expiredNote }}</p>
        } @else {
          <ww-empty-state [title]="s.empty" [body]="s.emptyBody" />
        }
        @if (adding()) {
          @let e = form.err();
          <form data-ww-form="warranties-submit" class="ww-form" (submit)="$event.preventDefault(); submit()" novalidate [attr.aria-label]="s.formTitle">
            <h3 id="war-form-h" tabindex="-1">{{ s.formTitle }}</h3>
            @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ c.fixBelow }}</p></div></div> }
            <div class="ww-grid2">
              <div class="ww-field" [class.is-invalid]="e['provider']"><label for="war-prov">{{ s.provider }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="war-prov" name="war-prov" type="text" maxlength="200" [(ngModel)]="draft.provider" [attr.aria-invalid]="!!e['provider']" aria-describedby="war-prov-e" />
                @if (e['provider']) { <span class="ww-error" id="war-prov-e">{{ e['provider'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e['alertLeadDays']"><label for="war-lead">{{ s.lead }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="war-lead" name="war-lead" type="text" inputmode="numeric" [(ngModel)]="draft.alertLeadDays" [attr.aria-invalid]="!!e['alertLeadDays']" aria-describedby="war-lead-h war-lead-e" />
                <span class="ww-hint" id="war-lead-h">{{ fmt(s.leadHint, { days: v.defaultLeadDays, citation: v.defaultLeadDaysCitation }) }}</span>
                @if (e['alertLeadDays']) { <span class="ww-error" id="war-lead-e">{{ e['alertLeadDays'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e['startDate']"><label for="war-start">{{ s.start }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="war-start" name="war-start" type="date" [(ngModel)]="draft.startDate" [attr.aria-invalid]="!!e['startDate']" aria-describedby="war-start-e" />
                @if (e['startDate']) { <span class="ww-error" id="war-start-e">{{ e['startDate'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e['endDate']"><label for="war-end">{{ s.end }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="war-end" name="war-end" type="date" [(ngModel)]="draft.endDate" [attr.aria-invalid]="!!e['endDate']" aria-describedby="war-end-e" />
                @if (e['endDate']) { <span class="ww-error" id="war-end-e">{{ e['endDate'] }}</span> }</div>
            </div>
            <div class="ww-field" [class.is-invalid]="e['terms']"><label for="war-terms">{{ s.terms }} <span class="ww-req">{{ c.opt }}</span></label>
              <textarea class="ww-textarea" id="war-terms" name="war-terms" maxlength="4000" [(ngModel)]="draft.terms" aria-describedby="war-terms-e"></textarea>
              @if (e['terms']) { <span class="ww-error" id="war-terms-e">{{ e['terms'] }}</span> }</div>
            <fieldset class="ww-field" [class.is-invalid]="e['documentIds']" aria-describedby="war-docs-h war-docs-e"><legend>{{ s.documents }} <span class="ww-req">{{ c.opt }}</span></legend>
              @for (d of v.documentChoices; track d.documentId) {
                <div class="ww-check"><input type="checkbox" [id]="'war-doc-' + d.documentId" [checked]="draft.documentIds.includes(d.documentId)" (change)="toggleDoc(d.documentId)" />
                  <label [for]="'war-doc-' + d.documentId">{{ d.title }}</label></div>
              } @empty { <p class="ww-muted">{{ s.noDocuments }}</p> }
              <span class="ww-hint" id="war-docs-h">{{ s.documentsHint }}</span>
              @if (e['documentIds']) { <span class="ww-error" id="war-docs-e">{{ e['documentIds'] }}</span> }
            </fieldset>
            @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
            <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.add }}</button>
              <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button></div>
          </form>
        } @else if (v.canAdd) {
          <div class="ww-actions"><button type="button" class="ww-btn" (click)="start(v)">{{ s.add }}</button></div>
        } @else if (v.readOnlyReason) {
          <div class="ww-actions"><span><button type="button" class="ww-btn" disabled aria-describedby="war-why">{{ s.add }}</button>
            <span class="ww-btn-why" id="war-why">{{ v.readOnlyReason }}</span></span></div>
        }
      } @else {
        <div class="ww-loading" role="status">{{ s.loading }}</div>
      }
    </div>
  `,
})
export class AssetWarranties implements OnInit {
  readonly s = rec.warranties;
  readonly c = rec.common;
  readonly fmt = fmt;
  private readonly api = inject(Api);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  /** UX1 rule 9.3: loaded whole, sorted in the browser (Run 1 order until a header is chosen); dates are business dates. */
  readonly sort = new SortState('');
  sorted = (items: WarrantyRow[]) => this.sort.apply(items, {
    provider: (w) => w.provider, start: (w) => w.startDate, end: (w) => w.endDate, lead: (w) => w.alertLeadDays, status: (w) => this.state(w),
  });
  readonly assetId = input.required<string>();
  readonly view = signal<AssetWarrantiesView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly adding = signal(false);
  readonly form = new FormErrors();
  draft: WarrantyDraft = { provider: '', startDate: '', endDate: '', terms: '', alertLeadDays: '', documentIds: [] };

  tone = warrantyTone;
  state = (w: WarrantyRow) => rec.warranties.states[w.status] ?? w.status;
  docs = (w: WarrantyRow) => (w.documents.length ? w.documents.map((d) => d.title).join(', ') : rec.common.dash);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.view.set(await this.api.get<AssetWarrantiesView>(`/assets/${this.assetId()}/warranties`));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  async start(v: AssetWarrantiesView): Promise<void> {
    this.notice.set(null);
    this.form.clear();
    // documents added in the Documents section during this visit must be offered too: refresh the choices (R5 live run)
    await this.load();
    const fresh = this.view() ?? v;
    this.draft = { provider: '', startDate: '', endDate: '', terms: '', alertLeadDays: String(fresh.defaultLeadDays), documentIds: [] };
    this.adding.set(true);
    setTimeout(() => document.getElementById('war-form-h')?.focus());
  }

  cancel(): void {
    this.dirty.saved(); // review M2: only the form just used
    this.adding.set(false);
  }

  toggleDoc(id: string): void {
    this.draft.documentIds = this.draft.documentIds.includes(id) ? this.draft.documentIds.filter((x) => x !== id) : [...this.draft.documentIds, id];
  }

  async submit(): Promise<void> {
    this.actionError.set(null);
    if (this.form.set(validateWarranty(this.draft))) return this.focusError();
    this.busy.set(true);
    try {
      await this.api.post<WarrantyRow>(`/assets/${this.assetId()}/warranties`, warrantyBody(this.draft));
      this.saved.saved(fmt(rec.warranties.savedToast, { provider: this.draft.provider.trim() })); // the Run 1 inline confirmation stays (Run 1 E2E asserts it)
      this.adding.set(false);
      await this.load();
      this.notice.set(rec.warranties.added);
      setTimeout(() => document.getElementById('t-warranties-h')?.focus());
    } catch (x) {
      routeError(x, this.form, this.actionError);
      if (Object.keys(this.form.err()).length) this.focusError();
    } finally {
      this.busy.set(false);
    }
  }

  private focusError(): void {
    setTimeout(() => (document.querySelector<HTMLElement>('#t-warranties .ww-field.is-invalid input, #t-warranties .ww-field.is-invalid textarea') ?? document.getElementById('war-form-h'))?.focus());
  }
}
