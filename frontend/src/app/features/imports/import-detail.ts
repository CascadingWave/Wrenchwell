import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { imp } from '../../core/strings/imports';
import { impR7 } from './imports-strings-r7';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { Pager, shortHash, whenIn } from '../records/common';
import {
  ImportBatchDetail, ImportRowPage, ImportRowView, UndoCheck, downloadFile, draftStep, isUncommitted, kindLabel, messageText, outcomeLabel, outcomeTone, rawText,
  recordLink, statusLabel, statusTone,
} from './models';

const OUTCOMES = ['created', 'updated', 'unchanged', 'error', 'skipped', 'pending'];

/**
 * scr-ast-import-detail (SCR-AST-018, AST-08): the batch, its rows with outcome and messages per column, the error
 * report and source file, and undo (administrators only; refused with the reason once anything created was used).
 */
@Component({
  selector: 'ww-import-detail',
  imports: [FormsModule, RouterLink, StateBanner, Pager],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ c.assets }}</a></li><li><a routerLink="/imports">{{ c.imports }}</a></li>
      <li aria-current="page">{{ batch()?.batchNumber ?? c.dash }}</li></ol></nav>
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    } @else if (error()?.kind === 'not-found') {
      <div class="ww-empty"><h1 id="page-h" tabindex="-1">{{ s.notFound }}</h1><p>{{ s.notFoundBody }}</p>
        <div class="ww-actions" style="justify-content:center"><a class="ww-btn" routerLink="/imports">{{ s.backToList }}</a></div></div>
    } @else if (error(); as e) {
      <ww-state [error]="e" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
    } @else if (batch(); as b) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ title(b) }}</h1><p class="ww-sub">{{ s.intro }}</p>
        @if (b.status === 'committed' && !b.canUndo) { <p class="ww-hint">{{ s.roleNote }}</p> }</div></div>
      @if (committedNow() && b.status === 'committed') {
        <!-- UX1 Round B: the confirmation after Commit batch (Standard 10.6): record number, what happens next -->
        <div class="wz-confirm" role="status">
          <h2>{{ s.committedTitle }} <span class="wz-recno">{{ b.batchNumber }}</span></h2>
          <p>{{ committedText(b) }}</p>
          <h3>{{ s.nextTitle }}</h3>
          <ul><li>{{ s.next1 }}</li><li>{{ s.next2 }}</li></ul>
        </div>
      }
      @if (draft(b); as step) {
        <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
          <div><p>{{ draftNote(b) }}</p>
            <div class="ww-actions"><a class="ww-btn ww-btn--primary" [routerLink]="['/imports', b.id, 'step', step]">{{ s.resume }}</a></div></div></div>
      }
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
      @if (b.canUndo && check() && !check()!.canUndo) {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
          <div><h2>{{ s.lockedTitle }}</h2><p>{{ check()!.reason }}</p></div></div>
      }
      <div class="ww-card"><h2>{{ s.card }}</h2>
        <dl class="ww-kv">
          <dt>{{ s.number }}</dt><dd>{{ b.batchNumber }}</dd>
          <dt>{{ s.kind }}</dt><dd>{{ kindText(b) }}</dd>
          <dt>{{ s.file }}</dt><dd>{{ fileText(b) }}</dd>
          <dt>{{ s.mode }}</dt><dd>{{ modeText(b) }}</dd>
          <dt>{{ s.status }}</dt><dd><span [class]="'ww-chip ww-chip--' + statusTone(b.status)">{{ statusLabel(b.status) }}</span></dd>
          <dt>{{ s.uploadedBy }}</dt><dd>{{ uploadedText(b) }}</dd>
          <dt>{{ s.committed }}</dt><dd>{{ b.committedAt ? at(b.committedAt) : c.dash }}</dd>
          <dt>{{ s.counts }}</dt><dd>{{ countsText(b) }}</dd>
          @if (b.duplicateOfBatch) { <dt>{{ s.duplicate }}</dt><dd>{{ b.duplicateOfBatch }}</dd> }
          <dt>{{ s.version }}</dt><dd><span class="ww-num">{{ b.rowVersion }}</span></dd>
        </dl>
        <p class="ww-hint">{{ zoneNote(b.timeZone) }}</p>
      </div>
      @if (mappedPairs(b); as pairs) {
        <!-- Run 7 R3 (ONB-R7-5): the column map the batch was uploaded with -->
        <section class="ww-card" aria-labelledby="imp-map-h"><h2 id="imp-map-h">{{ r7.mappedTitle }}</h2>
          <dl class="ww-kv">@for (x of pairs; track x[0]) { <dt>{{ x[0] }}</dt><dd>{{ x[1] }}</dd> }</dl></section>
      }
      <div class="ww-actions">
        @if (b.hasErrorFile) { <button type="button" class="ww-btn" (click)="download('error-file', b.batchNumber + '-errors.csv')">{{ c.downloadErrors }}</button> }
        <button type="button" class="ww-btn" (click)="download('source-file', b.fileName)">{{ c.downloadSource }}</button>
        @if (b.canUndo) {
          @if (check() && !check()!.canUndo) {
            <span><button class="ww-btn ww-btn--danger" type="button" disabled aria-describedby="undo-why">{{ s.undo }}</button>
              <span class="ww-btn-why" id="undo-why">{{ lockedWhy() }}</span></span>
          } @else {
            <span><button class="ww-btn ww-btn--danger" type="button" [disabled]="busy() || !check()" (click)="undo(b)">{{ s.undo }}</button></span>
          }
        }
      </div>
      <div class="ww-card"><h3>{{ s.rows }}</h3>
        <form class="ww-filters" role="search" [attr.aria-label]="s.filterLabel" (ngSubmit)="applyFilter()">
          <div class="ww-field"><label for="rout">{{ s.outcome }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="rout" name="rout" [(ngModel)]="outcome"><option value="">{{ c.any }}</option>
              @for (o of outcomes; track o) { <option [value]="o">{{ outcomeLabel(o) }}</option> }</select></div>
          <button class="ww-btn" type="submit">{{ c.apply }}</button>
        </form>
        @if (rows(); as r) {
          @if (r.items.length === 0) { <p class="ww-empty">{{ s.noRows }}</p> } @else {
            <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
              <thead><tr><th scope="col">{{ s.row }}</th><th scope="col">{{ s.raw }}</th><th scope="col">{{ s.outcomeCol }}</th><th scope="col">{{ s.messages }}</th><th scope="col">{{ s.record }}</th></tr></thead>
              <tbody>@for (row of r.items; track row.rowNumber) {
                <tr><td>{{ row.rowNumber }}</td><td>{{ rawText(row.rawValues) }}</td>
                  <td><span [class]="'ww-chip ww-chip--' + outcomeTone(row.outcome)">{{ outcomeLabel(row.outcome) }}</span></td>
                  <td>{{ messageText(row.messages) }}</td>
                  <td>@if (link(row); as l) { <a class="ww-rec" [routerLink]="l" [attr.aria-label]="recordLabel(row)">{{ row.externalKey ?? c.dash }}</a> } @else { {{ c.dash }} }</td></tr>
              }</tbody></table>
              <ww-pager [total]="r.total" [size]="rowSize" [page]="rowPage()" (pageChange)="goRows($event)" /></div>
          }
        }
      </div>
    }
  `,
})
export class ImportDetailPage implements OnInit {
  readonly s = imp.detail;
  readonly r7 = impR7;
  /** Run 7 R3 (ONB-R7-5): the header to template column pairs, or null when the batch was uploaded without a map. */
  mappedPairs = (b: ImportBatchDetail): [string, string][] | null => (b.columnMap && Object.keys(b.columnMap).length ? Object.entries(b.columnMap) : null);
  readonly c = imp.common;
  readonly outcomes = OUTCOMES;
  readonly rowSize = 25;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly dialog = inject(MatDialog);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  readonly batch = signal<ImportBatchDetail | null>(null);
  readonly rows = signal<ImportRowPage | null>(null);
  readonly check = signal<UndoCheck | null>(null);
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly rowPage = signal(1);
  /** Set when the wizard's Commit batch opened this page (navigation state, never the URL). */
  readonly committedNow = signal(!!(inject(Router).currentNavigation()?.extras.state as { committed?: boolean } | undefined)?.committed);
  outcome = '';

  statusLabel = statusLabel;
  statusTone = statusTone;
  outcomeLabel = outcomeLabel;
  outcomeTone = outcomeTone;
  messageText = messageText;
  rawText = rawText;
  link = recordLink;
  at = (v: string) => whenIn(v, this.batch()?.timeZone ?? 'UTC');
  title = (b: ImportBatchDetail) => fmt(imp.detail.title, { batch: b.batchNumber });
  kindText = (b: ImportBatchDetail) => fmt(imp.detail.kindValue, { kind: kindLabel(b.kind), version: b.templateVersion });
  fileText = (b: ImportBatchDetail) => fmt(imp.detail.fileValue, { name: b.fileName, size: Math.max(1, Math.round(b.fileSizeBytes / 1024)), hash: shortHash(b.fileHash) });
  modeText = (b: ImportBatchDetail) => fmt(imp.detail.modeValue, { mode: imp.modes[b.mode] ?? b.mode, skip: b.skipBadRows ? imp.common.yes : imp.common.no });
  uploadedText = (b: ImportBatchDetail) => fmt(imp.detail.uploadedValue, { name: b.uploadedByName, when: this.at(b.uploadedAt) });
  countsText = (b: ImportBatchDetail) =>
    fmt(imp.detail.countsValue, { created: b.counts.created, updated: b.counts.updated, unchanged: b.counts.unchanged, errors: b.counts.errors + b.counts.skipped });
  zoneNote = (zone: string) => fmt(imp.common.zoneNote, { zone });
  lockedWhy = () => fmt(imp.detail.lockedWhy, { reason: this.check()?.reason ?? '' });
  recordLabel = (row: ImportRowView) => fmt(imp.detail.openRecord, { row: row.rowNumber });
  committedText = (b: ImportBatchDetail) =>
    fmt(imp.detail.committedBody, { created: b.counts.created, updated: b.counts.updated, unchanged: b.counts.unchanged, errors: b.counts.errors + b.counts.skipped });
  /** An uncommitted batch (only its owner can read it) resumes in the wizard at the first step that is not Done. */
  draft = (b: ImportBatchDetail) => (isUncommitted(b.status) ? draftStep(b.status) : null);
  draftNote = (b: ImportBatchDetail) => fmt(imp.detail.draftNote, { draft: fmt(imp.list.draft, { step: draftStep(b.status), of: 5 }) });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const b = await this.api.get<ImportBatchDetail>(`/imports/${this.id}`);
      this.batch.set(b);
      await this.loadRows();
      this.check.set(null);
      if (b.canUndo) void this.loadCheck();
    } catch (x) {
      this.batch.set(null);
      this.error.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  /** The undo check reads every created record, so it loads after the page (it never blocks the batch view). */
  private async loadCheck(): Promise<void> {
    try {
      this.check.set(await this.api.get<UndoCheck>(`/imports/${this.id}/undo-check`));
    } catch (x) {
      this.actionError.set(x as ApiError);
    }
  }

  applyFilter(): void {
    this.rowPage.set(1);
    void this.loadRows();
  }

  goRows(n: number): void {
    this.rowPage.set(n);
    void this.loadRows();
  }

  private async loadRows(): Promise<void> {
    this.rows.set(await this.api.get<ImportRowPage>(`/imports/${this.id}/rows`, { outcome: this.outcome || null, page: this.rowPage(), pageSize: this.rowSize }));
  }

  async download(which: 'error-file' | 'source-file', fallback: string): Promise<void> {
    this.actionError.set(null);
    try {
      await downloadFile(this.http, `/imports/${this.id}/${which}`, fallback);
    } catch (x) {
      this.actionError.set(x as ApiError);
    }
  }

  /** C3 tier 3: the dialog names the effect and the number of records; a reason is required. */
  async undo(b: ImportBatchDetail): Promise<void> {
    const data: ConfirmData = {
      title: fmt(imp.detail.undoTitle, { batch: b.batchNumber }), body: fmt(imp.detail.undoBody, { count: this.check()?.recordsToUndo ?? b.counts.created }),
      confirmLabel: imp.detail.undo, danger: true, reasonLabel: imp.detail.undoReason,
    };
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '560px' }).afterClosed());
    if (typeof reason !== 'string' || !reason.trim()) return;
    this.busy.set(true);
    this.actionError.set(null);
    this.notice.set(null);
    try {
      const done = await this.api.post<ImportBatchDetail>(`/imports/${b.id}/undo`, { reason: reason.trim(), rowVersion: b.rowVersion });
      this.notice.set(fmt(imp.detail.undone, { batch: done.batchNumber }));
      await this.load();
    } catch (x) {
      this.actionError.set(x as ApiError);
      await this.loadCheck();
    } finally {
      this.busy.set(false);
    }
  }
}
