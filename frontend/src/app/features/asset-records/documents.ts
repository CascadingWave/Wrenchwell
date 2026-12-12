import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { rec } from '../../core/strings/asset-records';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { ConfirmDialog, StateBanner } from '../../shell/ui';
import { FormErrors, routeError } from '../config/common';
import { shortHash, whenIn } from '../records/common';
import {
  AssetDocumentsView, DocumentDraft, DocumentRow, currentHash, fileType, revisionText, sizeText, typesText, validateDocument, validateUpload,
} from './models';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FriendlyPipe } from '../../shell/when';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';

/** CO-I (Run 3 R7b): each form key is one constant, used by the template and by the unsaved-changes clear. */
const DOCUMENT_ADD_FORM = 'document-add';
const DOCUMENT_REVISE_FORM = 'document-revise';

type Mode = { kind: 'none' } | { kind: 'add' } | { kind: 'revise'; doc: DocumentRow };

function emptyDraft(): DocumentDraft {
  return { title: '', categoryValueId: '', description: '', revisionNote: '', effectiveDate: '' };
}

/**
 * Documents section of scr-ast-asset-detail (AST-19): title, type, revision ("Rev 2 (Rev 1 readable)"), file hash and
 * offline flag per the mockup; the revision history with a download per revision; Add document, Add revision and
 * Archive (never delete). Downloads are attachments; offline, the section says so instead of failing (S4).
 */
@Component({
  selector: 'ww-asset-documents',
  imports: [FormsModule, StateBanner, SortHeader, StatusBadge, ListFoot, EmptyState, FriendlyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-card" id="t-documents">
      <h2 id="t-documents-h" tabindex="-1">{{ s.title }}</h2>
      @if (offline()) { <div class="ww-banner ww-banner--unavailable" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><p>{{ s.offline }}</p></div> }
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      <ww-state [error]="actionError()" [what]="s.what" [retryable]="false" />
      @if (loadError()) {
        <ww-state [error]="loadError()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
      } @else if (view(); as v) {
        @if (v.items.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th wwSort="title" [state]="sort" [label]="s.colTitle"></th><th wwSort="type" [state]="sort" [label]="s.colType"></th><th wwSort="category" [state]="sort" [label]="s.colCategory"></th><th wwSort="revision" [state]="sort" [label]="s.colRevision"></th>
              <th scope="col">{{ s.colHash }}</th><th wwSort="offline" [state]="sort" [label]="s.colOffline"></th><th wwSort="status" [state]="sort" [label]="s.colStatus"></th><th scope="col"><span class="ww-sr">{{ s.download }}</span></th></tr></thead>
            <tbody>@for (d of sorted(v.items); track d.id) {
              <tr>
                <td><button type="button" class="ww-btn--text ww-rec" [attr.aria-expanded]="open() === d.id" [attr.aria-controls]="'dh-' + d.id"
                  [attr.aria-label]="open() === d.id ? fmt(s.hideHistory, { title: d.title }) : fmt(s.showHistory, { title: d.title })" (click)="toggle(d.id)">{{ d.title }}</button></td>
                <td>{{ type(d) }}</td><td>{{ d.categoryLabel }}</td><td data-testid="doc-revision">{{ revision(d) }}</td>
                <td><span class="ww-mono" [attr.title]="hash(d)">{{ short(hash(d)) }}</span></td><td>{{ d.offlineWanted ? c.yes : c.no }}</td>
                <td><ww-status-badge [label]="d.status === 'archived' ? s.archived : s.currentState" [tone]="d.status === 'archived' ? 'neutral' : 'success'" /></td>
                <td class="ww-actions">
                  @if (v.permissions.canRevise && d.status !== 'archived') {
                    <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="fmt(s.reviseTitle, { title: d.title })" (click)="start({ kind: 'revise', doc: d })">{{ s.addRevision }}</button>
                    <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="fmt(s.archiveTitle, { title: d.title })" (click)="archive(d)">{{ s.archive }}</button>
                  }
                </td>
              </tr>
              @if (open() === d.id) {
                <tr [id]="'dh-' + d.id"><td colspan="8">
                  <div class="ww-tablewrap"><table class="ww-table"><caption>{{ fmt(s.historyCaption, { title: d.title }) }}</caption>
                    <thead><tr><th scope="col">{{ s.colRevNo }}</th><th scope="col">{{ s.colFile }}</th><th scope="col">{{ s.colSize }}</th><th scope="col">{{ s.colHash }}</th>
                      <th scope="col">{{ s.colNote }}</th><th scope="col">{{ s.colEffective }}</th><th scope="col">{{ s.colUploaded }}</th><th scope="col">{{ s.colBy }}</th><th scope="col">{{ s.download }}</th></tr></thead>
                    <tbody>@for (r of d.revisions; track r.id) {
                      <tr><td>{{ r.revisionNo }} @if (r.current) { <ww-status-badge [label]="c.current" tone="success" /> } @else if (r.supersededAt) { <span class="ww-hint">{{ fmt(s.superseded, { when: when(r.supersededAt) }) }}</span> }</td>
                        <td>{{ r.fileName }}</td><td class="ww-num">{{ size(r.sizeBytes) }}</td><td><span class="ww-mono" [attr.title]="r.sha256">{{ short(r.sha256) }}</span></td>
                        <td>{{ r.revisionNote ?? c.dash }}</td><td>{{ r.effectiveDate ?? c.dash }}</td><td><time [attr.datetime]="r.uploadedAt" [title]="when(r.uploadedAt)">{{ r.uploadedAt | friendly }}</time></td><td>{{ r.uploadedByName }}</td>
                        <td><a class="ww-rec" [href]="fileUrl(d, r.revisionNo)" download [attr.aria-label]="fmt(s.downloadNamed, { n: r.revisionNo, title: d.title })" (click)="guardOffline($event)">{{ s.download }}</a></td></tr>
                    }</tbody></table></div>
                </td></tr>
              }
            }</tbody></table></div>
          <ww-list-foot [shown]="v.items.length" [total]="v.items.length" [noun]="s.noun" [showZone]="false" />
        } @else {
          <ww-empty-state [title]="s.empty" [body]="s.emptyBody" />
        }
        <p class="ww-hint">{{ rulesText(v) }} {{ s.noDelete }}</p>

        @switch (mode().kind) {
          @case ('add') {
            @let e = form.err();
            <form [attr.data-ww-form]="addKey" class="ww-form" (submit)="$event.preventDefault(); submitAdd(v)" novalidate [attr.aria-label]="s.formTitle">
              <h3 id="doc-form-h" tabindex="-1">{{ s.formTitle }}</h3>
              @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert" id="doc-sum"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ c.fixBelow }}</p></div></div> }
              <div class="ww-field" [class.is-invalid]="e['title']"><label for="doc-title">{{ s.docTitle }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="doc-title" name="doc-title" type="text" maxlength="200" [(ngModel)]="draft.title" [attr.aria-invalid]="!!e['title']" aria-describedby="doc-title-e" />
                @if (e['title']) { <span class="ww-error" id="doc-title-e">{{ e['title'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e['categoryValueId']"><label for="doc-cat">{{ s.category }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="doc-cat" name="doc-cat" [(ngModel)]="draft.categoryValueId" [attr.aria-invalid]="!!e['categoryValueId']" aria-describedby="doc-cat-e">
                  <option value="">{{ s.chooseCategory }}</option>
                  @for (cat of v.categories; track cat.id) { @if (cat.active) { <option [value]="cat.id">{{ cat.label }}</option> } }
                </select>
                @if (e['categoryValueId']) { <span class="ww-error" id="doc-cat-e">{{ e['categoryValueId'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e['file']"><label for="doc-file">{{ s.file }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="doc-file" name="doc-file" type="file" [attr.accept]="v.rules.extensions.join(',')" (change)="pick($event)" [attr.aria-invalid]="!!e['file']" aria-describedby="doc-file-h doc-file-e" />
                <span class="ww-hint" id="doc-file-h">{{ fileHint(v) }}</span>
                @if (e['file']) { <span class="ww-error" id="doc-file-e">{{ e['file'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e['description']"><label for="doc-desc">{{ s.description }} <span class="ww-req">{{ c.opt }}</span></label>
                <textarea class="ww-textarea" id="doc-desc" name="doc-desc" maxlength="2000" [(ngModel)]="draft.description" aria-describedby="doc-desc-e"></textarea>
                @if (e['description']) { <span class="ww-error" id="doc-desc-e">{{ e['description'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e['revisionNote']"><label for="doc-note">{{ s.revisionNote }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="doc-note" name="doc-note" type="text" maxlength="500" [(ngModel)]="draft.revisionNote" aria-describedby="doc-note-e" />
                @if (e['revisionNote']) { <span class="ww-error" id="doc-note-e">{{ e['revisionNote'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e['effectiveDate']"><label for="doc-eff">{{ s.effectiveDate }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="doc-eff" name="doc-eff" type="date" [(ngModel)]="draft.effectiveDate" aria-describedby="doc-eff-e" />
                @if (e['effectiveDate']) { <span class="ww-error" id="doc-eff-e">{{ e['effectiveDate'] }}</span> }</div>
              @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
              <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.add }}</button>
                <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button></div>
            </form>
          }
          @case ('revise') {
            @let e = form.err();
            @let rd = reviseDoc()!;
            <form [attr.data-ww-form]="reviseKey" class="ww-form" (submit)="$event.preventDefault(); submitRevision(v, rd)" novalidate [attr.aria-label]="fmt(s.reviseTitle, { title: rd.title })">
              <h3 id="doc-form-h" tabindex="-1">{{ fmt(s.reviseTitle, { title: rd.title }) }}</h3>
              <p class="ww-hint">{{ fmt(s.reviseIntro, { current: rd.currentRevisionNo ?? 0 }) }}</p>
              <div class="ww-field" [class.is-invalid]="e['file']"><label for="rev-file">{{ s.file }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="rev-file" name="rev-file" type="file" [attr.accept]="v.rules.extensions.join(',')" (change)="pick($event)" [attr.aria-invalid]="!!e['file']" aria-describedby="rev-file-h rev-file-e" />
                <span class="ww-hint" id="rev-file-h">{{ fileHint(v) }}</span>
                @if (e['file']) { <span class="ww-error" id="rev-file-e">{{ e['file'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e['revisionNote']"><label for="rev-note">{{ s.revisionNote }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="rev-note" name="rev-note" type="text" maxlength="500" [(ngModel)]="draft.revisionNote" aria-describedby="rev-note-e" />
                @if (e['revisionNote']) { <span class="ww-error" id="rev-note-e">{{ e['revisionNote'] }}</span> }</div>
              <div class="ww-field"><label for="rev-eff">{{ s.effectiveDate }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="rev-eff" name="rev-eff" type="date" [(ngModel)]="draft.effectiveDate" /></div>
              @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
              <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.addRevision }}</button>
                <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button></div>
            </form>
          }
          @default {
            @if (v.permissions.canAdd) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="start({ kind: 'add' })">{{ s.add }}</button></div> }
            @else if (v.permissions.readOnlyReason) {
              <div class="ww-actions"><span><button type="button" class="ww-btn" disabled aria-describedby="doc-why">{{ s.add }}</button>
                <span class="ww-btn-why" id="doc-why">{{ v.permissions.readOnlyReason }}</span></span></div>
            }
          }
        }
      } @else {
        <div class="ww-loading" role="status">{{ s.loading }}</div>
      }
    </div>
  `,
})
export class AssetDocuments implements OnInit {
  readonly s = rec.docs;
  readonly addKey = DOCUMENT_ADD_FORM;
  readonly reviseKey = DOCUMENT_REVISE_FORM;
  readonly c = rec.common;
  readonly fmt = fmt;
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  /** UX1 rule 9.3: loaded whole, sorted in the browser (Run 1 order until a header is chosen). */
  readonly sort = new SortState('');
  sorted = (items: DocumentRow[]) => this.sort.apply(items, {
    title: (d) => d.title, type: (d) => fileType(d), category: (d) => d.categoryLabel, revision: (d) => d.currentRevisionNo, offline: (d) => d.offlineWanted,
    status: (d) => (d.status === 'archived' ? rec.docs.archived : rec.docs.currentState),
  });
  readonly assetId = input.required<string>();
  readonly zone = input('UTC');
  readonly view = signal<AssetDocumentsView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly offline = signal(false);
  readonly busy = signal(false);
  readonly open = signal<string | null>(null);
  readonly mode = signal<Mode>({ kind: 'none' });
  readonly form = new FormErrors();
  draft = emptyDraft();
  file: File | null = null;

  type = fileType;
  revision = revisionText;
  hash = currentHash;
  short = shortHash;
  size = sizeText;
  when = (v: string | null) => whenIn(v, this.zone());
  fileUrl = (d: DocumentRow, n: number) => `/api/v1/documents/${d.id}/revisions/${n}/file`;
  rulesText = (v: AssetDocumentsView) => fmt(rec.docs.rules, { types: typesText(v.rules), size: sizeText(v.rules.maxBytes), citation: v.rules.citation });
  fileHint = (v: AssetDocumentsView) => fmt(rec.docs.fileHint, { types: typesText(v.rules), size: sizeText(v.rules.maxBytes) });
  reviseDoc = () => {
    const m = this.mode();
    return m.kind === 'revise' ? m.doc : null;
  };

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.view.set(await this.api.get<AssetDocumentsView>(`/assets/${this.assetId()}/documents`));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  toggle(id: string): void {
    this.open.set(this.open() === id ? null : id);
  }

  start(m: Mode): void {
    // OF1: the Add and Revise forms have stable keys; the form being left takes its unsaved state with it (review M4)
    const left = this.mode().kind;
    if (left === 'add') this.dirty.clear(DOCUMENT_ADD_FORM);
    else if (left === 'revise') this.dirty.clear(DOCUMENT_REVISE_FORM);
    this.notice.set(null);
    this.actionError.set(null);
    this.form.clear();
    this.draft = emptyDraft();
    this.file = null;
    this.mode.set(m);
    setTimeout(() => document.getElementById('doc-form-h')?.focus());
  }

  cancel(): void {
    this.dirty.saved(); // review M2: only the form just used
    this.mode.set({ kind: 'none' });
    this.form.clear();
  }

  pick(ev: Event): void {
    this.file = (ev.target as HTMLInputElement).files?.[0] ?? null;
  }

  /** S4: offline, a document does not open; the section says so instead of a failed download. */
  guardOffline(ev: Event): void {
    if (typeof navigator !== 'undefined' && navigator.onLine === false) {
      ev.preventDefault();
      this.offline.set(true);
    } else this.offline.set(false);
  }

  async submitAdd(v: AssetDocumentsView): Promise<void> {
    if (this.form.set(validateDocument(this.draft, this.file, v.rules))) return this.focusError();
    const fd = new FormData();
    fd.append('title', this.draft.title.trim());
    fd.append('categoryValueId', this.draft.categoryValueId);
    if (this.draft.description.trim()) fd.append('description', this.draft.description.trim());
    if (this.draft.revisionNote.trim()) fd.append('revisionNote', this.draft.revisionNote.trim());
    if (this.draft.effectiveDate) fd.append('effectiveDate', this.draft.effectiveDate);
    fd.append('file', this.file!, this.file!.name);
    await this.send(() => this.api.post<DocumentRow>(`/assets/${this.assetId()}/documents`, fd), rec.docs.added, fmt(rec.docs.savedToast, { title: this.draft.title.trim() }));
  }

  async submitRevision(v: AssetDocumentsView, d: DocumentRow): Promise<void> {
    const f = validateUpload(this.file, v.rules);
    const e: Record<string, string> = f ? { file: f } : {};
    if (this.draft.revisionNote.trim().length > 500) e['revisionNote'] = fmt(rec.docs.tooLong, { max: 500 });
    if (this.form.set(e)) return this.focusError();
    const fd = new FormData();
    fd.append('rowVersion', String(d.rowVersion));
    if (this.draft.revisionNote.trim()) fd.append('revisionNote', this.draft.revisionNote.trim());
    if (this.draft.effectiveDate) fd.append('effectiveDate', this.draft.effectiveDate);
    fd.append('file', this.file!, this.file!.name);
    const n = (d.currentRevisionNo ?? 0) + 1;
    await this.send(() => this.api.post<DocumentRow>(`/documents/${d.id}/revisions`, fd), fmt(rec.docs.revised, { n }), fmt(rec.docs.revisionToast, { n, title: d.title }));
  }

  /** Archive (never delete) through the one reusable confirm dialog with a required reason (Standards Guide C3). */
  async archive(d: DocumentRow): Promise<void> {
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, {
      data: { title: fmt(rec.docs.archiveTitle, { title: d.title }), body: rec.docs.archiveBody, records: [d.title], confirmLabel: rec.docs.archive, danger: true, reasonLabel: rec.docs.archiveReason },
      width: '520px',
    }).afterClosed());
    if (typeof reason !== 'string') return;
    await this.send(() => this.api.post<DocumentRow>(`/documents/${d.id}/archive`, { reason, rowVersion: d.rowVersion }), rec.docs.archivedDone);
  }

  /** A form save confirms with Saved (toast, clears unsaved changes) and keeps the Run 1 inline confirmation (Run 1 E2E asserts it). */
  private async send(call: () => Promise<DocumentRow>, done: string, savedToast?: string): Promise<void> {
    this.busy.set(true);
    this.actionError.set(null);
    try {
      const row = await call();
      if (savedToast) this.saved.saved(savedToast);
      this.mode.set({ kind: 'none' });
      this.form.clear();
      await this.load();
      this.open.set(row.id);
      this.notice.set(done);
      setTimeout(() => document.getElementById('t-documents-h')?.focus());
    } catch (x) {
      routeError(x, this.form, this.actionError);
      if (Object.keys(this.form.err()).length) this.focusError();
    } finally {
      this.busy.set(false);
    }
  }

  private focusError(): void {
    setTimeout(() => (document.querySelector<HTMLElement>('#t-documents .ww-field.is-invalid input, #t-documents .ww-field.is-invalid select') ?? document.getElementById('doc-form-h'))?.focus());
  }
}
