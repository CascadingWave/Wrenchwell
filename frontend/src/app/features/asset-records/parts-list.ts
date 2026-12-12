import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, ApiError } from '../../core/api';
import { rec } from '../../core/strings/asset-records';
import { StateBanner } from '../../shell/ui';
import { FormErrors, routeError } from '../config/common';
import { AssetBomView, BomDraft, BomLineRow, validateBom } from './models';
import { fmt } from '../../core/i18n';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { RouterLink } from '@angular/router';
import { PartPick } from '../parts/part-pick';
import { PickedPart } from '../parts/parts-r2-models';

/**
 * Parts list section of scr-ast-asset-detail (AST-20): part description, quantity and part link per the mockup. Run 5 R2b (INV-06):
 * "Link to part" per line (the part typeahead, POST /assets/{id}/bom/{lineId}/link); a linked line opens its part, an unlinked one
 * shows "none yet".
 */
@Component({
  selector: 'ww-asset-parts-list',
  imports: [FormsModule, RouterLink, StateBanner, SortHeader, ListFoot, EmptyState, PartPick],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-card" id="t-partslist">
      <h2 id="t-partslist-h" tabindex="-1">{{ s.title }}</h2>
      <p class="ww-hint" data-testid="parts-placeholder">{{ s.placeholder }}</p>
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      <ww-state [error]="actionError()" [what]="s.what" [retryable]="false" />
      @if (loadError()) {
        <ww-state [error]="loadError()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
      } @else if (view(); as v) {
        @if (v.items.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th wwSort="description" [state]="sort" [label]="s.colDescription"></th><th wwSort="quantity" [state]="sort" [label]="s.colQuantity"></th><th scope="col">{{ s.colLink }}</th><th scope="col">{{ s.colNote }}</th></tr></thead>
            <tbody>@for (l of sorted(v.items); track l.id) {
              <tr><td>{{ l.partDescription }}</td><td class="ww-num">{{ l.quantity }}</td>
                <td>@if (l.partId) { <a class="ww-rec" [routerLink]="['/parts', l.partId]" [attr.aria-label]="name(s.linkedName, l)">{{ $any(l).partNumber ?? s.linked }}</a> } @else { <span class="ww-muted">{{ s.noneYet }}</span> }
                  @if (v.canAdd && linking() !== l.id) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="name(s.linkName, l)" (click)="startLink(l)">{{ s.link }}</button> }</td>
                <td>{{ l.note ?? c.dash }}</td></tr>
              @if (linking() === l.id) {
                <tr><td colspan="4">
                  <form data-ww-form="parts-list-link" class="ww-form" (submit)="$event.preventDefault(); link(l)" novalidate [attr.aria-label]="name(s.linkTitle, l)">
                    @if (linkError(); as le) { <p class="ww-error" role="alert">{{ le }}</p> }
                    <ww-part-pick inputId="bom-link-part" [required]="true" [reqText]="c.req" [optText]="c.opt" [error]="linkFieldError()" (chosen)="linkPart.set($event)" />
                    <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.linkSave }}</button>
                      <button class="ww-btn" type="button" (click)="linking.set(null)">{{ c.cancel }}</button></div>
                  </form></td></tr>
              }
            }</tbody></table></div>
          <ww-list-foot [shown]="v.items.length" [total]="v.items.length" [noun]="s.noun" [showZone]="false" />
        } @else {
          <ww-empty-state [title]="s.empty" [body]="s.emptyBody" />
        }
        @if (adding()) {
          @let e = form.err();
          <form data-ww-form="parts-list-submit" class="ww-form" (submit)="$event.preventDefault(); submit()" novalidate [attr.aria-label]="s.formTitle">
            <h3 id="bom-form-h" tabindex="-1">{{ s.formTitle }}</h3>
            @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ c.fixBelow }}</p></div></div> }
            <div class="ww-grid2">
              <div class="ww-field" [class.is-invalid]="e['partDescription']"><label for="bom-desc">{{ s.description }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="bom-desc" name="bom-desc" type="text" maxlength="300" [(ngModel)]="draft.partDescription" [attr.aria-invalid]="!!e['partDescription']" aria-describedby="bom-desc-e" />
                @if (e['partDescription']) { <span class="ww-error" id="bom-desc-e">{{ e['partDescription'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e['quantity']"><label for="bom-qty">{{ s.quantity }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="bom-qty" name="bom-qty" type="text" inputmode="decimal" [(ngModel)]="draft.quantity" [attr.aria-invalid]="!!e['quantity']" aria-describedby="bom-qty-e" />
                @if (e['quantity']) { <span class="ww-error" id="bom-qty-e">{{ e['quantity'] }}</span> }</div>
            </div>
            <div class="ww-field" [class.is-invalid]="e['note']"><label for="bom-note">{{ s.note }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="bom-note" name="bom-note" type="text" maxlength="500" [(ngModel)]="draft.note" aria-describedby="bom-note-e" />
              @if (e['note']) { <span class="ww-error" id="bom-note-e">{{ e['note'] }}</span> }</div>
            @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
            <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.add }}</button>
              <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button></div>
          </form>
        } @else if (v.canAdd) {
          <div class="ww-actions"><button type="button" class="ww-btn" (click)="start()">{{ s.add }}</button></div>
        } @else if (v.readOnlyReason) {
          <div class="ww-actions"><span><button type="button" class="ww-btn" disabled aria-describedby="bom-why">{{ s.add }}</button>
            <span class="ww-btn-why" id="bom-why">{{ v.readOnlyReason }}</span></span></div>
        }
      } @else {
        <div class="ww-loading" role="status">{{ s.loading }}</div>
      }
    </div>
  `,
})
export class AssetPartsList implements OnInit {
  readonly s = rec.parts;
  readonly c = rec.common;
  private readonly api = inject(Api);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  /** UX1 rule 9.3: loaded whole, sorted in the browser (Run 1 order until a header is chosen). */
  readonly sort = new SortState('');
  sorted = (items: BomLineRow[]) => this.sort.apply(items, { description: (l) => l.partDescription, quantity: (l) => l.quantity });
  readonly assetId = input.required<string>();
  readonly view = signal<AssetBomView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly adding = signal(false);
  readonly form = new FormErrors();
  draft: BomDraft = { partDescription: '', quantity: '', note: '' };
  /** Run 5 R2b: the line whose Link to part form is open. */
  readonly linking = signal<string | null>(null);
  readonly linkPart = signal<PickedPart | null>(null);
  readonly linkError = signal<string | null>(null);
  readonly linkFieldError = signal<string | null>(null);
  name = (t: string, l: BomLineRow) => fmt(t, { description: l.partDescription });

  startLink(l: BomLineRow): void {
    this.notice.set(null);
    this.linkPart.set(null);
    this.linkError.set(null);
    this.linkFieldError.set(null);
    this.linking.set(l.id);
    setTimeout(() => document.getElementById('bom-link-part')?.focus());
  }

  async link(l: BomLineRow): Promise<void> {
    const p = this.linkPart();
    if (!p) {
      this.linkFieldError.set(this.s.linkRequired);
      return;
    }
    this.busy.set(true);
    this.linkError.set(null);
    try {
      await this.api.post(`/assets/${this.assetId()}/bom/${l.id}/link`, { partId: p.id });
      this.dirty.saved();
      this.linking.set(null);
      await this.load();
      this.notice.set(fmt(this.s.linkDone, { description: l.partDescription, part: p.partNumber }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.linkError.set(x.problem?.detail || this.s.linkFailed);
    } finally {
      this.busy.set(false);
    }
  }

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.view.set(await this.api.get<AssetBomView>(`/assets/${this.assetId()}/bom`));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  start(): void {
    this.notice.set(null);
    this.form.clear();
    this.draft = { partDescription: '', quantity: '', note: '' };
    this.adding.set(true);
    setTimeout(() => document.getElementById('bom-form-h')?.focus());
  }

  cancel(): void {
    this.dirty.saved(); // review M2: only the form just used
    this.adding.set(false);
  }

  async submit(): Promise<void> {
    this.actionError.set(null);
    if (this.form.set(validateBom(this.draft))) return this.focusError();
    this.busy.set(true);
    try {
      await this.api.post<BomLineRow>(`/assets/${this.assetId()}/bom`, {
        partDescription: this.draft.partDescription.trim(), quantity: Number(this.draft.quantity.trim()), note: this.draft.note.trim() || null,
      });
      this.saved.saved(fmt(rec.parts.savedToast, { description: this.draft.partDescription.trim() })); // the Run 1 inline confirmation stays (Run 1 E2E asserts it)
      this.adding.set(false);
      await this.load();
      this.notice.set(rec.parts.added);
      setTimeout(() => document.getElementById('t-partslist-h')?.focus());
    } catch (x) {
      routeError(x, this.form, this.actionError);
      if (Object.keys(this.form.err()).length) this.focusError();
    } finally {
      this.busy.set(false);
    }
  }

  private focusError(): void {
    setTimeout(() => (document.querySelector<HTMLElement>('#t-partslist .ww-field.is-invalid input') ?? document.getElementById('bom-form-h'))?.focus());
  }
}
