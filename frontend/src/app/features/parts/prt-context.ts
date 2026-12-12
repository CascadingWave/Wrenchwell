import { ChangeDetectionStrategy, Component, ElementRef, inject, input, output, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { OpApi } from '../work-orders/op-api';
import { WoDialog } from '../work-orders/dialog';
import { PartPick } from './part-pick';
import { INVENTORY_FORMS, OpAttempt, PartView, fieldErrors, messageOf } from './parts-models';
import { AlternateRow, AttachmentRow, PartContextView, PickedPart, SdsUseArea, SuitabilityRow, attachmentUrl } from './parts-r2-models';
import { prt2 } from './parts-r2-strings';
import { s6 } from '../../core/strings/safety-r6';

type Ask = 'alternate' | 'suitability' | 'attachment' | 'sds';

/** Run 12 R6 (SAF-64, K-SDS2): the revision label limit of a safety data sheet. */
const SDS_REVISION_MAX = 40;

/**
 * The part detail tabs "Alternates and suitability" and "Attachments" (scr-prt-detail / scr-prt-form sections; INV-02, INV-03, INV-04;
 * Addendum D8, D9). The context comes from GET /parts/{id}/context (owned by the detail page, passed in). Alternates: Add alternate
 * (prt-alternate: the part typeahead, direction, note), Approve (disabled with the server's approveBlockedReason when the two-person rule
 * stops the caller), Remove. Suitability: Set suitability per asset class (prt-suitability), Clear. Attachments: Upload attachment
 * (prt-attachment: file, kind photo, sds or other, title; a new SDS supersedes the current one), Remove; an SDS row says Current or
 * Superseded. Writes need inventory.edit on all sites (the server decides) and carry X-Client-Operation-Id. No delete: remove and clear.
 */
@Component({
  selector: 'ww-prt-context',
  imports: [RouterLink, WoDialog, PartPick],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .pc-sec{margin-top:var(--ww-s4)}.pc-sec h2{font-size:1.0625rem}
    .pc-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start}
    .pc-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:280px}
    .pc-dlg{min-width:0;max-width:100%}
    .pc-dlg .ww-input,.pc-dlg .ww-select,.pc-dlg .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    .pc-radios{border:0;padding:0;margin:0 0 var(--ww-s3)}.pc-radios legend{font-weight:600;margin-bottom:var(--ww-s1)}
    td{overflow-wrap:anywhere}
    .pc-areas{list-style:none;margin:0 0 var(--ww-s3);padding:0}.pc-areas li{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center;padding:var(--ww-s1) 0;overflow-wrap:anywhere}
  `],
  template: `
    @if (rowError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ x.failed }}</h2><p>{{ f }}</p></div></div> }
    @if (!canEdit) { <p class="ww-hint">{{ editWhy }}</p> }
    @if (tab() === 'alternates') {
      <section class="pc-sec" aria-labelledby="pc-alt-h"><h2 id="pc-alt-h">{{ x.alternates }}</h2><p class="ww-hint">{{ x.alternatesIntro }}</p>
        @if (ctx()?.alternates?.length) {
          <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ x.alternatesCaption }}</caption>
            <thead><tr><th scope="col">{{ x.part }}</th><th scope="col">{{ x.direction }}</th><th scope="col">{{ x.approval }}</th><th scope="col">{{ x.note }}</th><th scope="col">{{ x.actions }}</th></tr></thead>
            <tbody>@for (a of ctx()!.alternates; track a.id) {
              <tr><td><a class="ww-rec ww-mono" [routerLink]="['/parts', a.partId]">@if (a.retired) { <s>{{ a.partNumber }}</s> } @else { {{ a.partNumber }} }</a>
                  @if (a.retired) { <span class="ww-chip ww-chip--neutral">{{ x.retired }}</span> }</td>
                <td>{{ x.directions[a.direction] ?? a.direction }}</td>
                <td>@if (a.approved) { <span class="ww-chip ww-chip--success">{{ a.approvedByName ? fmtText(x.approvedBy, { name: a.approvedByName }) : x.approved }}</span> }
                  @else { <span class="ww-chip ww-chip--warning">{{ x.needsApproval }}</span> }</td>
                <td>{{ a.note ?? c.dash }}</td>
                <td>@if (canEdit) { <div class="pc-acts">
                  @if (!a.approved) {
                    <div><button type="button" class="ww-btn ww-btn-sm" [disabled]="busy() || !a.canApprove" [attr.aria-label]="fmtText(x.approveName, { part: a.partNumber })"
                      [attr.aria-describedby]="!a.canApprove && a.approveBlockedReason ? 'pc-why-' + a.id : null" (click)="approve(a)">{{ x.approve }}</button>
                      @if (!a.canApprove && a.approveBlockedReason) { <p class="pc-why" [id]="'pc-why-' + a.id">{{ a.approveBlockedReason }}</p> }</div>
                  }
                  <div><button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="fmtText(x.removeName, { part: a.partNumber })" (click)="removeAlternate(a)">{{ x.remove }}</button></div>
                </div> }</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ x.noAlternates }}</p> }
        @if (canEdit && part().status === 'active') { <button type="button" class="ww-btn" (click)="open('alternate')">{{ x.addAlternate }}</button> }
      </section>
      <section class="pc-sec" aria-labelledby="pc-suit-h"><h2 id="pc-suit-h">{{ x.suitability }}</h2>
        @if (ctx()?.suitability?.length) {
          <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ x.suitabilityCaption }}</caption>
            <thead><tr><th scope="col">{{ x.assetClass }}</th><th scope="col">{{ x.suitable }}</th><th scope="col"><span class="ww-sr">{{ x.clear }}</span></th></tr></thead>
            <tbody>@for (s of ctx()!.suitability; track s.id) {
              <tr><td>{{ s.assetClassName }}</td><td>@if (s.suitable) { <span class="ww-chip ww-chip--success">{{ x.suitable }}</span> } @else { <span class="ww-chip ww-chip--danger">{{ x.notSuitable }}</span> }</td>
                <td>@if (canEdit) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="fmtText(x.clearName, { cls: s.assetClassName })" (click)="clearSuitability(s)">{{ x.clear }}</button> }</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ x.noSuitability }}</p> }
        @if (canEdit) { <button type="button" class="ww-btn" (click)="open('suitability')">{{ x.setSuitability }}</button> }
      </section>
    } @else {
      <section class="pc-sec" aria-labelledby="pc-att-h"><h2 id="pc-att-h">{{ x.attachments }}</h2>
        @if (ctx()?.attachments?.length) {
          <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ x.attachmentsCaption }}</caption>
            <thead><tr><th scope="col">{{ x.title }}</th><th scope="col">{{ x.kind }}</th><th scope="col">{{ x.status }}</th><th scope="col">{{ x.added }}</th><th scope="col">{{ x.actions }}</th></tr></thead>
            <tbody>@for (a of ctx()!.attachments; track a.id) {
              <tr><td>@if (a.held) { {{ a.title || x.untitled }} <span class="ww-hint">{{ x.held }}</span> }
                  @else { <a [href]="url(a)" target="_blank" rel="noopener" [attr.aria-label]="fmtText(x.openName, { title: a.title || x.kinds[a.kind] })">{{ a.title || x.untitled }}</a> }</td>
                <td>{{ x.kinds[a.kind] ?? a.kind }}</td>
                <td>@if (a.kind === 'sds') { <span [class]="'ww-chip ww-chip--' + (a.superseded ? 'neutral' : 'success')">{{ a.superseded ? x.superseded : x.current }}</span>
                    <!-- Run 12 R6 (SAF-64): the sheet's revision label and date received -->
                    <br /><span class="ww-hint" data-testid="sds-revision">{{ sheetLine(a) }}</span> } @else { {{ c.dash }} }</td>
                <td>{{ when(a.addedAt) }}@if (a.addedByName) { , {{ a.addedByName }} }</td>
                <td><div class="pc-acts">
                  @if (a.kind === 'sds' && !a.superseded && canSds) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="fmtText(r6.detailsName, { title: a.title || x.kinds[a.kind] })" (click)="openSds(a)">{{ r6.details }}</button> }
                  @if (canEdit) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="fmtText(x.removeName, { part: a.title || x.kinds[a.kind] })" (click)="removeAttachment(a)">{{ x.remove }}</button> }
                </div></td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ x.noAttachments }}</p> }
        @if (canEdit) { <button type="button" class="ww-btn" (click)="open('attachment')">{{ x.upload }}</button> }
      </section>
      <!-- Run 12 R6 (SAF-64, K-SDS3, F1006): the areas where the chemical is used (the area sheet list reads them); PUT replaces the set -->
      @if (ctx()?.sdsUseAreas && (part().hazardous || hasSheet())) {
        <section class="pc-sec" aria-labelledby="pc-areas-h" data-testid="sds-use-areas"><h2 id="pc-areas-h">{{ r6.areasTitle }}</h2><p class="ww-hint">{{ r6.areasIntro }}</p>
          @if (areasError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ x.failed }}</h2><p>{{ m }}</p></div></div> }
          @if (areas().length) {
            <ul class="pc-areas">@for (ar of areas(); track ar.id) {
              <li><a class="ww-rec" [routerLink]="['/parts/sds/areas', ar.id]">{{ ar.name }}</a>
                @if (canSds) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="fmtText(r6.removeAreaName, { name: ar.name })" (click)="removeArea(ar)">{{ r6.removeArea }}</button> }</li>
            }</ul>
          } @else { <p class="ww-muted">{{ r6.areasNone }}</p> }
          @if (canSds) {
            <!-- a form of its own (data-ww-form): an unsaved change of the set asks before the page is left (A5) -->
            <form #areasForm class="ww-form" data-ww-form="part-sds-areas" (submit)="$event.preventDefault(); saveAreas()" novalidate>
            <div class="ww-field"><label for="pc-area-q">{{ r6.areaSearch }}</label>
              <input class="ww-input" id="pc-area-q" name="areaSearch" type="search" maxlength="100" aria-describedby="pc-area-q-h" [value]="areaQuery()" (input)="searchAreas($any($event.target).value)" />
              <span class="ww-hint" id="pc-area-q-h">{{ r6.areaSearchHint }}</span></div>
            @if (areaHits(); as hits) {
              @if (hits.length) {
                <ul class="pc-areas">@for (h of hits; track h.id) {
                  <li>{{ h.name }} <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(r6.addAreaName, { name: h.name })" (click)="addArea(h)">{{ r6.addArea }}</button></li>
                }</ul>
              } @else { <p class="ww-muted">{{ r6.noMatch }}</p> }
            }
            @if (areasDirty()) { <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ r6.saveAreas }}</button></div> }
            </form>
          }
        </section>
      }
    }

    @if (asking(); as a) {
      @switch (a) {
        @case ('alternate') {
          <ww-wo-dialog [heading]="fmtText(x.alternateTitle, { part: part().partNumber })" (dismissed)="dismiss(f.alternate)">
            <form class="ww-form pc-dlg" [attr.data-ww-form]="f.alternate" (submit)="$event.preventDefault(); addAlternate()" novalidate>
              @if (dlgError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ x.failed }}</h2><p>{{ m }}</p></div></div> }
              <ww-part-pick inputId="pc-alt-part" [label]="x.alternatePart" [required]="true" [exclude]="[part().id]" [error]="errs()['alternatePartId'] ?? null" (chosen)="picked.set($event)" />
              <div class="ww-field"><label for="pc-alt-dir">{{ x.directionField }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="pc-alt-dir" name="direction" (change)="direction.set($any($event.target).value)">
                  <option value="both" [selected]="direction() === 'both'">{{ x.directions['both'] }}</option>
                  <option value="one_way" [selected]="direction() === 'one_way'">{{ x.directions['one_way'] }}</option>
                </select></div>
              <div class="ww-field"><label for="pc-alt-note">{{ x.note }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="pc-alt-note" name="note" maxlength="300" [value]="noteText()" (input)="noteText.set($any($event.target).value)"></div>
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.alternate)">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ x.addAlternate }}</button></div>
            </form>
          </ww-wo-dialog>
        }
        @case ('suitability') {
          <ww-wo-dialog [heading]="fmtText(x.suitabilityTitle, { part: part().partNumber })" (dismissed)="dismiss(f.suitability)">
            <form class="ww-form pc-dlg" [attr.data-ww-form]="f.suitability" (submit)="$event.preventDefault(); setSuitability()" novalidate>
              @if (dlgError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ x.failed }}</h2><p>{{ m }}</p></div></div> }
              <div class="ww-field" [class.is-invalid]="!!errs()['assetClassId']"><label for="pc-cls">{{ x.assetClass }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="pc-cls" name="assetClassId" (change)="cls.set($any($event.target).value)"
                  [attr.aria-invalid]="errs()['assetClassId'] ? 'true' : null" [attr.aria-describedby]="errs()['assetClassId'] ? 'pc-cls-e' : null">
                  <option value="" [selected]="!cls()">{{ x.chooseClass }}</option>
                  @for (k of classes(); track k.id) { <option [value]="k.id" [selected]="cls() === k.id">{{ k.name }}</option> }
                </select>
                @if (errs()['assetClassId']) { <span class="ww-error" id="pc-cls-e">{{ errs()['assetClassId'] }}</span> }</div>
              <fieldset class="pc-radios"><legend>{{ x.suitable }} <span class="ww-req">{{ c.req }}</span></legend>
                <label class="ww-radio" for="pc-suit-yes"><input type="radio" id="pc-suit-yes" name="suitable" [checked]="suitable()" (change)="suitable.set(true)"> {{ x.suitable }}</label>
                <label class="ww-radio" for="pc-suit-no"><input type="radio" id="pc-suit-no" name="suitable" [checked]="!suitable()" (change)="suitable.set(false)"> {{ x.notSuitable }}</label>
              </fieldset>
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.suitability)">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ x.setSuitability }}</button></div>
            </form>
          </ww-wo-dialog>
        }
        @case ('sds') {
          <ww-wo-dialog [heading]="r6.detailsTitle" (dismissed)="dismiss(sdsKey)">
            <form class="ww-form pc-dlg" [attr.data-ww-form]="sdsKey" (submit)="$event.preventDefault(); saveSds()" novalidate>
              @if (dlgError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ x.failed }}</h2><p>{{ m }}</p></div></div> }
              <div class="ww-field" [class.is-invalid]="!!errs()['revisionLabel']"><label for="pc-sds-rev">{{ r6.revisionLabel }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="pc-sds-rev" name="revisionLabel" [attr.maxlength]="revisionMax" [value]="sdsRevision()" (input)="sdsRevision.set($any($event.target).value)"
                  [attr.aria-invalid]="errs()['revisionLabel'] ? 'true' : null" [attr.aria-describedby]="'pc-sds-rev-h' + (errs()['revisionLabel'] ? ' pc-sds-rev-e' : '')">
                <span class="ww-hint" id="pc-sds-rev-h">{{ r6.revisionHint }}</span>
                @if (errs()['revisionLabel']) { <span class="ww-error" id="pc-sds-rev-e">{{ errs()['revisionLabel'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!errs()['receivedOn']"><label for="pc-sds-rec">{{ r6.receivedOn }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="pc-sds-rec" name="receivedOn" type="date" [value]="sdsReceived()" (input)="sdsReceived.set($any($event.target).value)"
                  [attr.aria-invalid]="errs()['receivedOn'] ? 'true' : null" [attr.aria-describedby]="errs()['receivedOn'] ? 'pc-sds-rec-e' : null">
                @if (errs()['receivedOn']) { <span class="ww-error" id="pc-sds-rec-e">{{ errs()['receivedOn'] }}</span> }</div>
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(sdsKey)">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ r6.save }}</button></div>
            </form>
          </ww-wo-dialog>
        }
        @case ('attachment') {
          <ww-wo-dialog [heading]="fmtText(x.uploadTitle, { part: part().partNumber })" [intro]="x.uploadIntro" (dismissed)="dismiss(f.attachment)">
            <form class="ww-form pc-dlg" [attr.data-ww-form]="f.attachment" (submit)="$event.preventDefault(); upload()" novalidate>
              @if (dlgError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ x.failed }}</h2><p>{{ m }}</p></div></div> }
              <div class="ww-field" [class.is-invalid]="!!errs()['file']"><label for="pc-file">{{ x.file }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="pc-file" name="file" type="file" (change)="file.set($any($event.target).files?.[0] ?? null)"
                  [attr.aria-invalid]="errs()['file'] ? 'true' : null" [attr.aria-describedby]="errs()['file'] ? 'pc-file-e' : null">
                @if (errs()['file']) { <span class="ww-error" id="pc-file-e">{{ errs()['file'] }}</span> }</div>
              <fieldset class="pc-radios"><legend>{{ x.kindField }} <span class="ww-req">{{ c.req }}</span></legend>
                @for (k of kinds; track k) {
                  <label class="ww-radio" [for]="'pc-kind-' + k"><input type="radio" [id]="'pc-kind-' + k" name="kind" [value]="k" [checked]="kind() === k" (change)="kind.set(k)"> {{ x.kinds[k] }}</label>
                }
              </fieldset>
              <div class="ww-field"><label for="pc-title">{{ x.title }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="pc-title" name="title" maxlength="200" [value]="titleText()" (input)="titleText.set($any($event.target).value)"></div>
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.attachment)">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ x.upload }}</button></div>
            </form>
          </ww-wo-dialog>
        }
      }
    }
  `,
})
export class PrtContext {
  readonly part = input.required<PartView>();
  readonly ctx = input<PartContextView | null>(null);
  readonly tab = input<'alternates' | 'attachments'>('alternates');
  /** A write changed the context: the answer when the server sent one, else null (the page reads it again). */
  readonly changed = output<PartContextView | null>();

  readonly x = prt2.context;
  readonly c = prt2.common;
  readonly f = INVENTORY_FORMS;
  readonly kinds = ['photo', 'sds', 'other'];
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  /** Alternates, suitability and attachments are organization-wide writes (OnAllSites): inventory.edit at every site. */
  readonly canEdit = this.session.canOnAllSites('inventory.edit');
  readonly editWhy = this.session.can('inventory.edit') ? prt2.context.editAllSitesWhy : prt2.context.editWhy;
  private readonly attempt = new OpAttempt();

  readonly asking = signal<Ask | null>(null);
  readonly busy = signal(false);
  readonly rowError = signal<string | null>(null);
  readonly dlgError = signal<string | null>(null);
  readonly errs = signal<Record<string, string>>({});
  readonly picked = signal<PickedPart | null>(null);
  readonly direction = signal('both');
  readonly noteText = signal('');
  readonly classes = signal<{ id: string; name: string }[]>([]);
  readonly cls = signal('');
  readonly suitable = signal(true);
  readonly file = signal<File | null>(null);
  readonly kind = signal('sds');
  readonly titleText = signal('');

  // Run 12 R6 (SAF-64; K-SDS2, K-SDS3; F930: the SDS writes need inventory.edit, the server checks the site of each area)
  readonly r6 = s6.sds;
  readonly sdsKey = 'part-sds-details';
  readonly revisionMax = SDS_REVISION_MAX;
  readonly canSds = this.session.can('inventory.edit');
  readonly sdsFor = signal<AttachmentRow | null>(null);
  readonly sdsRevision = signal('');
  readonly sdsReceived = signal('');
  /** The use areas being edited (null: the recorded set, unchanged); the search and its matches. */
  readonly editedAreas = signal<SdsUseArea[] | null>(null);
  readonly areas = () => this.editedAreas() ?? this.ctx()?.sdsUseAreas ?? [];
  readonly areasDirty = () => this.editedAreas() !== null;
  readonly areaQuery = signal('');
  readonly areaHits = signal<SdsUseArea[] | null>(null);
  readonly areasError = signal<string | null>(null);
  private readonly areasAttempt = new OpAttempt();
  hasSheet = () => (this.ctx()?.attachments ?? []).some((a) => a.kind === 'sds');
  sheetLine = (a: AttachmentRow) => (a.revisionLabel
    ? fmt(a.receivedOn ? this.r6.sheetLine : this.r6.sheetLineNoDate, { rev: a.revisionLabel, date: a.receivedOn ?? '' })
    : this.r6.notRecorded);

  openSds(a: AttachmentRow): void {
    this.errs.set({});
    this.dlgError.set(null);
    this.sdsFor.set(a);
    this.sdsRevision.set(a.revisionLabel ?? '');
    this.sdsReceived.set(a.receivedOn ?? '');
    this.asking.set('sds');
  }

  /** PATCH /parts/{id}/attachments/{attId}/sds-details { revisionLabel, receivedOn } (422 fields_invalid at the field it names). */
  async saveSds(): Promise<void> {
    const a = this.sdsFor();
    if (!a) return;
    const e: Record<string, string> = {};
    const rev = this.sdsRevision().trim();
    if (!rev) e['revisionLabel'] = this.r6.revisionRequired;
    else if (rev.length > SDS_REVISION_MAX) e['revisionLabel'] = this.r6.revisionLong;
    if (!this.sdsReceived()) e['receivedOn'] = this.r6.receivedRequired;
    this.errs.set(e);
    if (Object.keys(e).length || this.busy()) return;
    this.busy.set(true);
    this.dlgError.set(null);
    try {
      await this.api.patch(`/parts/${this.part().id}/attachments/${a.id}/sds-details`, { revisionLabel: rev, receivedOn: this.sdsReceived() });
      this.dirty.clear(this.sdsKey);
      this.asking.set(null);
      this.toast.show(this.r6.detailsSaved);
      this.changed.emit(null);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrors(x);
      if (Object.keys(fe).length) this.errs.set(fe);
      this.dlgError.set(messageOf(x, this.x.failed));
    } finally {
      this.busy.set(false);
    }
  }

  /** The areas matching the typed name (GET /locations?q=; two letters at least), the ones already chosen left out. */
  async searchAreas(q: string): Promise<void> {
    this.areaQuery.set(q);
    const t = q.trim();
    if (t.length < 2) {
      this.areaHits.set(null);
      return;
    }
    try {
      const b = await this.api.get<unknown>('/locations', { q: t, pageSize: 20 });
      if (this.areaQuery() !== q) return;
      const list = (Array.isArray(b) ? b : ((b as { items?: unknown[] })?.items ?? [])) as { id?: unknown; name?: unknown }[];
      const chosen = new Set(this.areas().map((x) => x.id));
      this.areaHits.set(list.filter((x) => typeof x.id === 'string' && typeof x.name === 'string' && !chosen.has(x.id as string))
        .map((x) => ({ id: x.id as string, name: x.name as string })));
    } catch {
      this.areaHits.set([]);
    }
  }

  private readonly areasForm = viewChild<ElementRef<HTMLFormElement>>('areasForm');

  /** The set changed without typing (Add, Remove): the form is marked changed for the leave guard as typing would mark it. */
  private touchAreas(): void {
    this.areasForm()?.nativeElement.dispatchEvent(new Event('change', { bubbles: true }));
  }

  addArea(a: SdsUseArea): void {
    this.touchAreas();
    this.editedAreas.set([...this.areas(), a]);
    this.areaHits.set((this.areaHits() ?? []).filter((x) => x.id !== a.id));
  }

  removeArea(a: SdsUseArea): void {
    this.touchAreas();
    this.editedAreas.set(this.areas().filter((x) => x.id !== a.id));
  }

  /** PUT /parts/{id}/sds-use-areas { locationNodeIds } with a client operation id; a refusal keeps the edited set for another try. */
  async saveAreas(): Promise<void> {
    if (this.busy()) return;
    const body = { locationNodeIds: this.areas().map((x) => x.id) };
    this.busy.set(true);
    this.areasError.set(null);
    try {
      await this.op.put(`/parts/${this.part().id}/sds-use-areas`, body, this.areasAttempt.op(body));
      this.areasAttempt.done();
      this.dirty.clear('part-sds-areas');
      this.toast.show(this.r6.areasSaved);
      this.changed.emit(null);
      this.editedAreas.set(null);
      this.areaQuery.set('');
      this.areaHits.set(null);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.areasAttempt.done(x);
      this.areasError.set(messageOf(x, this.x.failed));
    } finally {
      this.busy.set(false);
    }
  }

  open(a: Ask): void {
    this.errs.set({});
    this.dlgError.set(null);
    this.rowError.set(null);
    this.picked.set(null);
    this.direction.set('both');
    this.noteText.set('');
    this.cls.set('');
    this.suitable.set(true);
    this.file.set(null);
    this.kind.set(this.part().hazardous ? 'sds' : 'photo');
    this.titleText.set('');
    if (a === 'suitability' && !this.classes().length) {
      void this.api.get<{ id: string; name: string }[]>('/asset-classes/selectable').then((b) => this.classes.set(Array.isArray(b) ? b : []), () => undefined);
    }
    this.asking.set(a);
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.asking.set(null);
  }

  private emit(res: unknown): void {
    this.changed.emit(res && typeof res === 'object' && 'alternates' in (res as object) ? (res as PartContextView) : null);
  }

  /** A dialog write: field errors at their fields, the server message otherwise. */
  private async dialogWrite(key: string, call: (op: string) => Promise<unknown>, opBody: unknown, done: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.dlgError.set(null);
    try {
      const res = await call(this.attempt.op(opBody));
      this.attempt.done();
      this.dirty.clear(key);
      this.asking.set(null);
      this.toast.show(done);
      this.emit(res);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      if (Object.keys(fe).length) this.errs.set(fe);
      this.dlgError.set(messageOf(x, this.x.failed));
    } finally {
      this.busy.set(false);
    }
  }

  private async rowWrite(url: string, done: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.rowError.set(null);
    try {
      const res = await this.op.post<unknown>(url, {}, this.attempt.op({ url }));
      this.attempt.done();
      this.toast.show(done);
      this.emit(res);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.rowError.set(messageOf(x, this.x.failed));
    } finally {
      this.busy.set(false);
    }
  }

  async addAlternate(): Promise<void> {
    const p = this.picked();
    if (!p) {
      this.errs.set({ alternatePartId: this.x.partRequired });
      return;
    }
    const body = { alternatePartId: p.id, direction: this.direction(), note: this.noteText().trim() || null };
    await this.dialogWrite(this.f.alternate, (op) => this.op.post(`/parts/${this.part().id}/alternates`, body, op), body, fmt(this.x.alternateDone, { part: p.partNumber }));
  }

  async approve(a: AlternateRow): Promise<void> {
    await this.rowWrite(`/parts/${this.part().id}/alternates/${a.id}/approve`, fmt(this.x.approvedDone, { part: a.partNumber }));
  }

  async removeAlternate(a: AlternateRow): Promise<void> {
    await this.rowWrite(`/parts/${this.part().id}/alternates/${a.id}/remove`, fmt(this.x.removedDone, { part: a.partNumber }));
  }

  async setSuitability(): Promise<void> {
    if (!this.cls()) {
      this.errs.set({ assetClassId: this.x.classRequired });
      return;
    }
    const body = { assetClassId: this.cls(), suitable: this.suitable() };
    const name = this.classes().find((k) => k.id === body.assetClassId)?.name ?? '';
    await this.dialogWrite(this.f.suitability, (op) => this.op.put(`/parts/${this.part().id}/suitability`, body, op), body, fmt(this.x.suitabilityDone, { cls: name }));
  }

  async clearSuitability(s: SuitabilityRow): Promise<void> {
    await this.rowWrite(`/parts/${this.part().id}/suitability/${s.id}/clear`, fmt(this.x.clearedDone, { cls: s.assetClassName }));
  }

  async upload(): Promise<void> {
    const file = this.file();
    if (!file) {
      this.errs.set({ file: this.x.fileRequired });
      return;
    }
    const fields: Record<string, string> = { kind: this.kind(), title: this.titleText().trim() };
    await this.dialogWrite(this.f.attachment, (op) => this.op.uploadWith(`/parts/${this.part().id}/attachments`, file, fields, op),
      { name: file.name, size: file.size, lastModified: file.lastModified, ...fields }, this.x.uploaded);
  }

  async removeAttachment(a: AttachmentRow): Promise<void> {
    await this.rowWrite(`/parts/${this.part().id}/attachments/${a.id}/remove`, this.x.removedAttachment);
  }

  url = (a: AttachmentRow) => attachmentUrl(this.part().id, a.id);
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
  when = (iso: string) => {
    const zone = this.session.me()?.organization.defaultTimeZone ?? 'UTC';
    const t = new Date(iso);
    return Number.isNaN(t.getTime()) ? iso : `${t.toLocaleString('en-US', { dateStyle: 'medium', timeStyle: 'short', timeZone: zone })} (${zone})`;
  };
}
