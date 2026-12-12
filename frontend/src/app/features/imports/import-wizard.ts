import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, signal, viewChild } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, ParamMap, Router, RouterLink } from '@angular/router';
import { combineLatest } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { imp } from '../../core/strings/imports';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StatusBadge } from '../../shell/table/status-badge';
import { StateBanner } from '../../shell/ui';
import { WizardFrame } from '../../shell/wizard/wizard-frame';
import { Pager } from '../records/common';
import { headerCells, normalizeHeader } from '../reports/header-map';
import { impR7 } from './imports-strings-r7';
import {
  ImportBatchDetail, ImportRowPage, ImportTemplateView, downloadFile, draftStep, fileBase64, importStepStates, isUncommitted, kindLabel, maxStep,
  messageText, outcomeLabel, outcomeTone,
} from './models';

type Tone = 'success' | 'warning' | 'danger' | 'info' | 'neutral';

/** The detail of a refusal: the problem's, else a top-level detail of the body. */
function detailText(e: ApiError): string {
  const body = (e.body && typeof e.body === 'object' ? e.body : {}) as Record<string, unknown>;
  return e.problem?.detail || (typeof body['detail'] === 'string' ? (body['detail'] as string) : '');
}

/** Navigation state passed between the wizard's step routes (never in the URL; nothing secret in it). */
interface WizardNavState {
  /** The upload answer (it carries the duplicate-file warnings, which the batch read does not repeat). */
  batch?: ImportBatchDetail;
  /** Set on a step change inside the wizard: focus moves to the step heading even when the page is new. */
  wzFocus?: boolean;
}

/**
 * scr-wiz-import / scr-ast-import-wizard (SCR-WIZ-001, SCR-AST-017, AST-08) on the shared wizard frame (UX1 Round B;
 * UI Standard v2 section 10, steps per 10.9: 1 Choose template, 2 Upload CSV, 3 Choose mode, 4 Dry run, 5 Commit batch).
 *
 * Every step has its own route (10.7): /imports/new (step 1) and /imports/new/step/1..2 before a batch exists (the
 * template is kept in the query `kind`), then /imports/:id/step/1..5 once the file is staged (the upload opens
 * /imports/:id/step/3). A refresh keeps the place: the state comes from the server batch (validated may show steps 1-4,
 * dry_run_done 1-5; a step further on opens the first step that is not Done; a committed, rejected, undone or discarded
 * batch opens its record). The staged batch is the draft (10.4): it is on the server from the upload on, so Cancel
 * leaves it in the import list. Next checks the current step only (10.3); Back never discards entries.
 */
@Component({
  selector: 'ww-import-wizard',
  imports: [FormsModule, RouterLink, StateBanner, Pager, WizardFrame, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  // the frame sits in .ww-formfoot so the Run 1 and UX1 E2E find its action bar ("Next" in .ww-formfoot); shown as a block
  styles: ['.imp-wz{display:block}'],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ c.assets }}</a></li><li><a routerLink="/imports">{{ c.imports }}</a></li>
      <li aria-current="page">{{ batch()?.batchNumber ?? s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    } @else if (notFound()) {
      <div class="ww-empty"><h2>{{ s.notFound }}</h2><p>{{ s.notFoundBody }}</p>
        <div class="ww-actions" style="justify-content:center"><a class="ww-btn" routerLink="/imports">{{ d.backToList }}</a></div></div>
    } @else if (loadError(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else {
        <ww-state [error]="e" [what]="s.what" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="reload()" />
      }
    } @else if (denied()) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      <div class="ww-formfoot imp-wz">
        <ww-wizard-frame [steps]="steps()" [stepsLabel]="stepsLabel" [current]="1" [primaryDisabledReason]="s.deniedWhy" (cancelled)="leave()">
          <h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ s.step1Title }}</h2>
        </ww-wizard-frame>
      </div>
    } @else {
      <div class="ww-formfoot imp-wz">
        <ww-wizard-frame [steps]="steps()" [stepsLabel]="stepsLabel" [current]="step()" [primaryLabel]="step() === 5 ? s.commit : c.next" [dirty]="entered()" [recordName]="recordName()"
          [primaryDisabledReason]="primaryWhy()" [errors]="errors()" [busy]="busy() || uploading() || committing()"
          [draftable]="!!batch()" (keptDraft)="leave()" (next)="next()" (back)="back()" (cancelled)="discardAndLeave()" (stepSelect)="goStep($event + 1)">
          @if (committing()) {
            <h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ s.step5Title }}</h2>
            <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
              <div><h3>{{ s.progressTitle }}</h3><p>{{ progressText() }}</p></div></div>
            <div class="ww-card" role="status"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.applying }}</div></div>
          } @else {
            <ww-state [error]="actionError()" [what]="s.what" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" [retryable]="false" />
            @if (fileErrors().length) {
              <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
                <div><h2>{{ s.fixTitle }}</h2><p>{{ fixText() }}</p></div></div>
            }
            @switch (step()) {
              @case (1) {
                <div class="ww-card"><h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ s.step1Title }}</h2>
                  <form data-ww-form="import-step1" class="ww-form" (ngSubmit)="next()">
                    <div class="ww-field" [class.is-invalid]="!!fieldError()"><label for="w1-tpl">{{ s.template }} <span class="ww-req">{{ c.req }}</span></label>
                      <select class="ww-select" id="w1-tpl" name="tpl" [ngModel]="kind()" (ngModelChange)="chooseKind($event)" [disabled]="!!batch()"
                        [attr.aria-invalid]="fieldError() ? 'true' : null" [attr.aria-describedby]="fieldError() ? 'w1-e w1-h' : 'w1-h'">
                        <option value="">{{ s.chooseTemplate }}</option>
                        @for (t of templateOptions(); track t.kind) { <option [value]="t.kind">{{ kindLabel(t.kind) }}</option> }
                      </select>
                      @if (fieldError()) { <span class="ww-error" id="w1-e">{{ fieldError() }}</span> }
                      <span class="ww-hint" id="w1-h">{{ batch() ? templateFixed() : s.templateHint }}</span></div>
                  </form>
                  <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.templates }}</caption>
                    <thead><tr><th scope="col">{{ s.templateCol }}</th><th scope="col">{{ s.required }}</th><th scope="col">{{ s.order }}</th><th scope="col"><span class="ww-sr">{{ s.download }}</span></th></tr></thead>
                    <tbody>@for (t of templates(); track t.kind) {
                      <tr><td>{{ kindLabel(t.kind) }}</td><td>{{ requiredText(t) }}</td><td>{{ orderText(t) }}</td>
                        <td><button type="button" class="ww-btn" [attr.aria-label]="downloadLabel(t)" (click)="downloadTemplate(t)">{{ s.download }}</button></td></tr>
                    }</tbody></table></div>
                </div>
              }
              @case (2) {
                <div class="ww-card"><h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ s.step2Title }}</h2>
                  @if (batch(); as b) {
                    <p>{{ fileFixed(b) }}</p>
                  } @else {
                    <form data-ww-form="import-step2" class="ww-form" (ngSubmit)="next()">
                      <div class="ww-field" [class.is-invalid]="fileErrors().length > 0"><label for="w2-file">{{ s.file }} <span class="ww-req">{{ c.req }}</span></label>
                        <input class="ww-input" id="w2-file" type="file" accept=".csv,text/csv" (change)="chooseFile($event)"
                          [attr.aria-invalid]="fileErrors().length ? 'true' : null" [attr.aria-describedby]="fileErrors().length ? 'w2-e w2-h' : 'w2-h'" />
                        @if (fileErrors().length) { <span class="ww-error" id="w2-e">{{ fileErrors().join(' ') }}</span> }
                        <span class="ww-hint" id="w2-h">{{ s.fileHint }}</span></div>
                      <!-- Run 7 R3 (ONB-R7-5): the header row of the chosen file against the template; the mapping lives inside this form -->
                      @if (mapState() === 'fits') {
                        <p class="ww-hint" id="w2-map" role="status">{{ r7.notNeeded }}</p>
                      } @else if (mapState() === 'map') {
                        <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
                          <div><h3>{{ r7.mapTitle }}</h3><p>{{ r7.mapIntro }}</p></div></div>
                        <div class="ww-tablewrap"><table class="ww-table"><caption>{{ r7.caption }}</caption>
                          <thead><tr><th scope="col">{{ r7.fileCol }}</th><th scope="col">{{ r7.templateCol }}</th></tr></thead>
                          <tbody>@for (h of headers(); track $index; let i = $index) { @if (!skipped(h)) {
                            <tr><th scope="row">{{ h }}</th>
                              <td><select class="ww-select" [id]="'w2-map-' + i" [name]="'map' + i" [attr.aria-label]="selectFor(h)"
                                (change)="mapTo(i, $any($event.target).value)">
                                <option value="" [selected]="!mapping()[i]">{{ r7.ignore }}</option>
                                @for (col of templateColumns(); track col.name) { <option [value]="col.name" [selected]="mapping()[i] === col.name">{{ col.name }}</option> }
                              </select></td></tr>
                          } }</tbody></table></div>
                      }
                    </form>
                    @if (uploading()) { <div role="status" class="ww-loading">{{ s.uploading }}</div> }
                  }
                </div>
              }
              @case (3) {
                <div class="ww-card"><h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ s.step3Title }}</h2>
                  <!-- the upload opens this step, so the staged-batch confirmation is shown here (R5 live run) -->
                  @if (batch(); as b) { <p role="status">{{ uploadedText(b) }}</p> }
                  @if (warnings().length) {
                    <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
                      <div><h3>{{ s.warningsTitle }}</h3><ul>@for (w of warnings(); track w) { <li>{{ w }}</li> }</ul></div></div>
                  }
                  <form data-ww-form="import-step3" class="ww-form" (ngSubmit)="next()">
                    <fieldset class="ww-fieldset"><legend class="ww-sr">{{ s.step3 }}</legend>
                      <div class="ww-radio"><input type="radio" name="mode" id="w3-c" value="create_only" [ngModel]="mode()" (ngModelChange)="mode.set($event)"><label for="w3-c">{{ s.modeCreate }}</label></div>
                      <div class="ww-radio"><input type="radio" name="mode" id="w3-u" value="update" [ngModel]="mode()" (ngModelChange)="mode.set($event)"><label for="w3-u">{{ s.modeUpdate }}</label></div>
                      <div class="ww-check"><input type="checkbox" id="w3-skip" name="skip" [ngModel]="skip()" (ngModelChange)="skip.set($event)"><label for="w3-skip">{{ s.skip }}</label></div>
                    </fieldset>
                  </form>
                  <p class="ww-hint">{{ s.modeHint }}</p>
                  <p class="ww-hint">{{ draftKept() }}</p>
                </div>
              }
              @case (4) {
                <div class="ww-card"><h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ s.step4Title }}</h2>
                  <p>{{ s.dryIntro }}</p>
                  <div class="ww-actions"><span><button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="dryRun()">{{ s.runDry }}</button></span></div>
                  @if (busy()) { <div role="status" class="ww-loading">{{ s.running }}</div> }
                  @if (dryDone() && batch(); as b) {
                    <p role="status">{{ drySummary(b) }}</p>
                    @if (rows(); as r) {
                      <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.resultCaption }}</caption>
                        <thead><tr><th scope="col">{{ s.row }}</th><th scope="col">{{ s.outcome }}</th><th scope="col">{{ s.message }}</th></tr></thead>
                        <tbody>@for (row of r.items; track row.rowNumber) {
                          <tr><td>{{ row.rowNumber }}</td><td><ww-status-badge [label]="outcomeLabel(row.outcome)" [tone]="tone(outcomeTone(row.outcome))" /></td>
                            <td>{{ messageText(row.messages) }}</td></tr>
                        }</tbody></table>
                        <!-- the pager only when there is more than one page: inside the frame its "Next" would sit beside the wizard's Next -->
                        @if (r.total > rowSize) { <ww-pager [total]="r.total" [size]="rowSize" [page]="rowPage()" (pageChange)="goRows($event)" /> }</div>
                    }
                    @if (b.hasErrorFile) { <div class="ww-actions" style="margin-top:12px"><button type="button" class="ww-btn" (click)="downloadErrors()">{{ c.downloadErrors }}</button></div> }
                  }
                  <p class="ww-hint">{{ draftKept() }}</p>
                </div>
              }
              @case (5) {
                <div class="ww-card"><h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ s.step5Title }}</h2>
                  @if (batch(); as b) {
                    <div class="wz-summary" role="group" [attr.aria-label]="s.summary">
                      <section class="wz-sumsec"><div class="wz-sumhead"><h3>1. {{ s.step1 }}</h3>
                        <a class="wz-change" [routerLink]="stepLink(1)" [queryParams]="stepQuery(1)" [attr.aria-label]="changeLabel(1)">{{ s.change }}</a></div>
                        <dl><dt>{{ s.sumTemplate }}</dt><dd>{{ kindLabel(b.kind) }}</dd></dl></section>
                      <section class="wz-sumsec"><div class="wz-sumhead"><h3>2. {{ s.step2 }}</h3>
                        <a class="wz-change" [routerLink]="stepLink(2)" [queryParams]="stepQuery(2)" [attr.aria-label]="changeLabel(2)">{{ s.change }}</a></div>
                        <dl><dt>{{ s.sumFile }}</dt><dd>{{ sumFile(b) }}</dd><dt>{{ s.sumBatch }}</dt><dd>{{ b.batchNumber }}</dd></dl></section>
                      <section class="wz-sumsec"><div class="wz-sumhead"><h3>3. {{ s.step3 }}</h3>
                        <a class="wz-change" [routerLink]="stepLink(3)" [queryParams]="stepQuery(3)" [attr.aria-label]="changeLabel(3)">{{ s.change }}</a></div>
                        <dl><dt>{{ s.sumMode }}</dt><dd>{{ modeLabel(mode()) }}</dd><dt>{{ s.sumSkip }}</dt><dd>{{ skip() ? s.on : s.off }}</dd></dl></section>
                      <section class="wz-sumsec"><div class="wz-sumhead"><h3>4. {{ s.step4 }}</h3>
                        <a class="wz-change" [routerLink]="stepLink(4)" [queryParams]="stepQuery(4)" [attr.aria-label]="changeLabel(4)">{{ s.change }}</a></div>
                        <dl><dt>{{ s.sumResult }}</dt><dd>{{ sumResult(b) }}</dd></dl></section>
                    </div>
                    <p class="wz-willhappen"><span>{{ commitText() }}</span></p>
                  }
                </div>
              }
            }
          }
        </ww-wizard-frame>
      </div>
    }
  `,
})
export class ImportWizardPage {
  /** A3: the step list's accessible name. */
  readonly stepsLabel = imp.wizard.stepsLabel;
  private readonly frame = viewChild(WizardFrame);
  readonly s = imp.wizard;
  readonly c = imp.common;
  readonly d = imp.detail;
  readonly labels = [imp.wizard.step1, imp.wizard.step2, imp.wizard.step3, imp.wizard.step4, imp.wizard.step5];
  readonly rowSize = 25;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly tracker = inject(DirtyTracker);
  private readonly saved = inject(Saved);

  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly notFound = signal(false);
  readonly templates = signal<ImportTemplateView[] | null>(null);
  readonly importable = computed(() => (this.templates() ?? []).filter((t) => t.canImport));
  readonly denied = computed(() => !this.loading() && !this.batch() && this.importable().length === 0);
  /** The select offers the importable templates; a staged batch shows its own (read only). */
  readonly templateOptions = computed(() => (this.batch() ? (this.templates() ?? []).filter((t) => t.kind === this.batch()!.kind) : this.importable()));
  readonly step = signal(1);
  readonly kind = signal('');
  readonly file = signal<File | null>(null);
  readonly batch = signal<ImportBatchDetail | null>(null);
  readonly warnings = signal<string[]>([]);
  readonly mode = signal('create_only');
  readonly skip = signal(false);
  private dryFor = '';
  readonly dryDone = signal(false);
  readonly rows = signal<ImportRowPage | null>(null);
  readonly rowPage = signal(1);
  readonly fieldError = signal<string | null>(null);
  readonly fileErrors = signal<string[]>([]);
  readonly errors = signal<string[]>([]);
  readonly actionError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly uploading = signal(false);
  readonly committing = signal(false);
  private seq = 0;
  private last: { params: ParamMap; query: ParamMap } | null = null;

  readonly steps = computed(() => importStepStates(this.labels, this.denied() ? 1 : this.step(), this.errors().length > 0 || this.fileErrors().length > 0));
  /** Anything entered: a template, a file or a staged batch (Cancel then asks in the app dialog, 10.3). */
  readonly entered = computed(() => !!this.kind() || !!this.file() || !!this.batch());
  readonly recordName = computed(() => (this.batch() ? fmt(imp.wizard.recordNamed, { batch: this.batch()!.batchNumber }) : imp.wizard.recordNew));
  /** 10.7: a role that cannot commit never reaches the last step with an enabled button (9.4: the reason beside it). */
  readonly primaryWhy = computed(() => {
    if (this.step() === 5 && this.batch() && !this.batch()!.canRun) return imp.wizard.commitWhy;
    if (this.step() === 2 && !this.batch() && this.mapState() === 'map') return this.mapWhy();
    return '';
  });

  // ---------- Run 7 R3 (ONB-R7-5): column mapping of the chosen file (browser side; the server checks the map again) ----------
  readonly r7 = impR7;
  /** The header row of the chosen file (null until read). */
  readonly headers = signal<string[] | null>(null);
  /** The template column each header fills ('' = ignored), by header position. */
  readonly mapping = signal<string[]>([]);
  readonly template = computed(() => (this.templates() ?? []).find((t) => t.kind === this.kind()) ?? null);
  readonly templateColumns = computed(() => this.template()?.columns ?? []);
  /** none: no header row read; fits: every header names a column once and every required column is present (no map is sent); map: the table. */
  readonly mapState = computed<'none' | 'fits' | 'map'>(() => {
    const h = this.headers();
    if (!h || !h.length || !this.template()) return 'none';
    // review fix round 2 (35): a header fits only as the server reads it (ImportPlan.CheckHeader: trimmed, lower case, name or alias);
    // a looser match is pre-filled in the table but the map is sent
    const exact = h.filter((x) => !this.skipped(x)).map((x) => this.exact(x));
    const fits = exact.every((x) => !!x) && new Set(exact).size === exact.length
      && this.templateColumns().filter((c) => c.required).every((c) => exact.includes(c.name));
    return fits ? 'fits' : 'map';
  });
  /** The reason Next is blocked while mapping, else ''. */
  readonly mapWhy = computed(() => {
    // review fix round 2 (36): the server still reads an unmapped header named like a template column, so it cannot be ignored
    const h = this.headers() ?? [];
    const m = this.mapping();
    // code review round 1 (5): the map is keyed by the header as written, so two columns with the same header cannot be told apart;
    // round 2 (7): compared as the server reads headers (trimmed, any case), and only when one of them is used (mapped, or read by the
    // server as a template column); two unused columns with one name are ignored by the server and pass
    const groups = new Map<string, number[]>();
    h.forEach((y, i) => {
      if (this.skipped(y)) return;
      const k = y.trim().toLowerCase();
      groups.set(k, [...(groups.get(k) ?? []), i]);
    });
    for (const idx of groups.values()) {
      if (idx.length > 1 && idx.some((i) => !!m[i] || !!this.exact(h[i]))) return fmt(impR7.sameHeader, { header: h[idx[1]].trim() });
    }
    if (h.some((x, i) => !this.skipped(x) && !m[i] && !!this.exact(x))) return impR7.ignoreBlocked;
    const used = this.mapping().filter((x) => !!x);
    const twice = used.find((x, i) => used.indexOf(x) !== i);
    if (twice) return fmt(impR7.twice, { column: twice });
    const missing = this.templateColumns().filter((c) => c.required && !used.includes(c.name)).map((c) => c.name);
    return missing.length ? fmt(impR7.missing, { list: missing.join(', ') }) : '';
  });
  selectFor = (h: string) => fmt(impR7.selectFor, { header: h });

  /** The column the SERVER reads a header as (trimmed, lower case: a column name or an alias), or '' (review fix round 2, 35). */
  private exact(header: string): string {
    const k = header.replace(/^﻿/, '').trim().toLowerCase();
    if (!k) return '';
    const cols = this.templateColumns();
    return (cols.find((c) => c.name.toLowerCase() === k) ?? cols.find((c) => (c.aliases ?? []).some((a) => a.trim().toLowerCase() === k)))?.name ?? '';
  }

  /** The error file's own columns (row_number, error): the server skips them, so they are no rows of the mapping (review fix round 2, 36). */
  skipped = (header: string) => ['row_number', 'error'].includes(header.replace(/^﻿/, '').trim().toLowerCase());

  /** The pre-filled column of a header (its loosely normalised name, or an alias the template view carries), or ''. */
  private suggest(header: string): string {
    if (this.skipped(header)) return '';
    const k = normalizeHeader(header);
    if (!k) return '';
    const cols = this.templateColumns();
    return (cols.find((c) => normalizeHeader(c.name) === k) ?? cols.find((c) => (c.aliases ?? []).some((a) => normalizeHeader(a) === k)))?.name ?? '';
  }

  mapTo(i: number, column: string): void {
    const next = [...this.mapping()];
    next[i] = column;
    this.mapping.set(next);
  }

  /** The upload's columnMap: { header as written: template column } for every header not ignored; undefined when no mapping is needed. */
  private columnMap(): Record<string, string> | undefined {
    if (this.mapState() !== 'map') return undefined;
    const h = this.headers() ?? [];
    const out: Record<string, string> = {};
    this.mapping().forEach((col, i) => {
      if (col && h[i] !== undefined && !this.skipped(h[i])) out[h[i]] = col;
    });
    return out;
  }

  private headerRead: Promise<void> | null = null;

  private async readHeaders(file: File | null): Promise<void> {
    this.headers.set(null);
    this.mapping.set([]);
    if (!file) return;
    let head: string[] = [];
    try {
      head = headerCells(await file.slice(0, 64 * 1024).text());
    } catch {
      head = []; // unreadable in the browser: the server's check decides
    }
    if (this.file() !== file) return;
    this.mapping.set(head.map((x) => this.suggest(x)));
    this.headers.set(head);
  }

  kindLabel = kindLabel;
  outcomeLabel = outcomeLabel;
  outcomeTone = outcomeTone;
  messageText = messageText;
  tone = (t: string) => t as Tone;
  modeLabel = (m: string) => imp.modes[m] ?? m;
  requiredText = (t: ImportTemplateView) => t.columns.filter((x) => x.required).map((x) => x.name).join(', ');
  orderText = (t: ImportTemplateView) => fmt(t.kind === 'locations' ? imp.wizard.parentsFirst : imp.wizard.orderValue, { order: t.importOrder });
  downloadLabel = (t: ImportTemplateView) => fmt(imp.wizard.downloadNamed, { kind: kindLabel(t.kind) });
  uploadedText = (b: ImportBatchDetail) => fmt(imp.wizard.uploaded, { name: b.fileName, rows: b.rowsTotal, batch: b.batchNumber });
  fileFixed = (b: ImportBatchDetail) => fmt(imp.wizard.fileFixed, { name: b.fileName, rows: b.rowsTotal, batch: b.batchNumber });
  templateFixed = () => fmt(imp.wizard.templateFixed, { batch: this.batch()?.batchNumber ?? '' });
  draftKept = () => fmt(imp.wizard.draftKept, { batch: this.batch()?.batchNumber ?? '' });
  fixText = () => fmt(imp.wizard.fixBody, { count: this.fileErrors().length });
  progressText = () => fmt(imp.wizard.progressBody, { batch: this.batch()?.batchNumber ?? '', rows: this.batch()?.rowsTotal ?? 0 });
  changeLabel = (n: number) => fmt(imp.wizard.changeNamed, { n, label: this.labels[n - 1] });
  sumFile = (b: ImportBatchDetail) => fmt(imp.wizard.sumFileValue, { name: b.fileName, rows: b.rowsTotal });
  sumResult = (b: ImportBatchDetail) => fmt(imp.wizard.sumResultValue, { valid: b.rowsTotal - b.counts.errors, bad: b.counts.errors });
  drySummary = (b: ImportBatchDetail) =>
    fmt(imp.wizard.drySummary, { created: b.counts.created, updated: b.counts.updated, unchanged: b.counts.unchanged, errors: b.counts.errors });

  constructor() {
    const sub = combineLatest([this.route.paramMap, this.route.queryParamMap]).subscribe(([params, query]) => {
      this.last = { params, query };
      void this.sync(params, query);
    });
    inject(DestroyRef).onDestroy(() => sub.unsubscribe());
  }

  commitText(): string {
    const b = this.batch();
    if (!b) return '';
    const bad = b.counts.errors;
    const valid = b.rowsTotal - bad;
    if (this.skip()) return fmt(imp.wizard.commitSummarySkip, { valid, bad });
    return fmt(imp.wizard.commitSummaryAll, { valid, bad, outcome: bad === 0 ? imp.wizard.commitAllOk : imp.wizard.commitNothing });
  }

  reload(): void {
    this.templates.set(null);
    if (this.last) void this.sync(this.last.params, this.last.query);
  }

  /** Builds the step from the route and the server batch, so a refresh, browser Back or a Resume link keeps the place. */
  private async sync(params: ParamMap, query: ParamMap): Promise<void> {
    const seq = ++this.seq;
    const id = params.get('id');
    const wanted = Math.trunc(Number(params.get('step') ?? '1')) || 1;
    const nav = (this.router.currentNavigation()?.extras.state ?? {}) as WizardNavState;
    this.errors.set([]);
    this.fieldError.set(null);
    this.actionError.set(null);
    if (!this.templates() || (id && this.batch()?.id !== id)) this.loading.set(true);
    try {
      if (!this.templates()) this.templates.set(await this.api.get<ImportTemplateView[]>('/imports/templates'));
      if (id) {
        if (this.batch()?.id !== id) {
          const fresh = nav.batch?.id === id ? nav.batch : await this.api.get<ImportBatchDetail>(`/imports/${id}`);
          if (seq !== this.seq) return;
          this.adopt(fresh, nav.batch?.id === id ? (nav.batch.warnings ?? []) : []);
        }
      } else if (this.batch()) {
        this.batch.set(null);
      }
    } catch (x) {
      if (seq !== this.seq) return;
      const e = x as ApiError;
      if (e.kind === 'not-found') this.notFound.set(true);
      else this.loadError.set(e);
      this.loading.set(false);
      return;
    }
    if (seq !== this.seq) return;
    this.loading.set(false);
    this.loadError.set(null);
    this.notFound.set(false);

    const b = this.batch();
    if (b && !isUncommitted(b.status)) {
      // a committed, rejected, undone or discarded batch is a record, not a draft: its page
      await this.router.navigate(['/imports', b.id], { replaceUrl: true });
      return;
    }
    if (!b) {
      const k = query.get('kind');
      if (k && this.importable().some((t) => t.kind === k)) this.kind.set(k);
      else if (k) this.kind.set('');
    }
    // mode and skip: from the route (Back and refresh keep them), else the batch's dry run, else the defaults
    if (b) {
      const m = query.get('mode');
      if (m === 'create_only' || m === 'update') this.mode.set(m);
      else if (b.status === 'dry_run_done') this.mode.set(b.mode);
      if (query.has('skip')) this.skip.set(query.get('skip') === '1');
      else if (b.status === 'dry_run_done') this.skip.set(b.skipBadRows);
    }
    const allowed = maxStep(b?.status ?? null, !!this.kind());
    if (wanted < 1 || wanted > allowed) {
      const to = b ? draftStep(b.status) : this.kind() ? 2 : 1;
      if (to !== wanted) {
        await this.router.navigate(this.stepLink(to), { queryParams: this.stepQuery(to), replaceUrl: true });
        return;
      }
    }
    this.step.set(wanted);
    if (wanted === 4) {
      if (b && b.status === 'dry_run_done' && this.dryFor === '') this.dryFor = this.key(b.id, b.mode, b.skipBadRows);
      const same = this.dryFor === this.runKey();
      this.dryDone.set(same);
      if (same && !this.rows()) void this.loadRows();
      if (!same) this.rows.set(null);
    }
    if (nav.wzFocus) setTimeout(() => this.frame()?.arrive()); // A3: the step is announced and its heading focused
  }

  private adopt(b: ImportBatchDetail, warnings: string[]): void {
    this.batch.set(b);
    this.kind.set(b.kind);
    this.warnings.set(warnings);
    this.file.set(null);
    this.rows.set(null);
    this.dryFor = b.status === 'dry_run_done' ? this.key(b.id, b.mode, b.skipBadRows) : '';
    this.dryDone.set(false);
  }

  /** The route of a step: /imports/new/step/n before a batch exists, /imports/:id/step/n after. */
  stepLink(n: number): (string | number)[] {
    const b = this.batch();
    if (b) return ['/imports', b.id, 'step', n];
    return n === 1 ? ['/imports/new'] : ['/imports/new/step', n];
  }

  /** The query a step keeps: the template before upload; a non-default mode or skip from step 3 on. */
  stepQuery(n: number): Record<string, string> {
    if (!this.batch()) return this.kind() ? { kind: this.kind() } : {};
    const q: Record<string, string> = {};
    if (n >= 3 && this.mode() !== 'create_only') q['mode'] = this.mode();
    if (n >= 3 && this.skip()) q['skip'] = '1';
    return q;
  }

  /** Moves to a step route; the wizard's own entries are not "unsaved changes" for the route guard (they are in the route or on the server). */
  async goStep(n: number): Promise<void> {
    if (n < 1 || n > 5) return;
    this.tracker.clear();
    await this.router.navigate(this.stepLink(n), { queryParams: this.stepQuery(n), state: { wzFocus: true } satisfies WizardNavState });
  }

  chooseKind(kind: string): void {
    this.kind.set(kind);
    const h = this.headers(); // review fix round 2 (36): the mapping is suggested again for the new template (no stale names)
    if (h) this.mapping.set(h.map((x) => this.suggest(x)));
    this.fieldError.set(null);
    this.errors.set([]);
  }

  chooseFile(ev: Event): void {
    const input = ev.target as HTMLInputElement;
    this.file.set(input.files?.[0] ?? null);
    this.fileErrors.set([]);
    this.errors.set([]);
    this.headerRead = this.readHeaders(this.file());
  }

  /** Next checks only the current step (10.3): errors at the field and in the frame's summary. */
  async next(): Promise<void> {
    this.actionError.set(null);
    this.fieldError.set(null);
    this.errors.set([]);
    switch (this.step()) {
      case 1:
        if (!this.kind()) {
          this.fieldError.set(imp.wizard.chooseTemplate);
          this.errors.set([fmt(imp.wizard.fieldError, { field: imp.wizard.template, message: imp.wizard.chooseTemplate })]);
          return;
        }
        await this.goStep(2);
        return;
      case 2:
        if (this.batch()) await this.goStep(3);
        else {
          await this.headerRead; // a Next right after choosing the file waits for its header row (the mapping may block the upload)
          if (!this.primaryWhy()) await this.upload();
        }
        return;
      case 3:
        await this.goStep(4);
        return;
      case 4:
        if (!this.dryDone()) {
          this.errors.set([imp.wizard.dryNeeded]);
          return;
        }
        await this.goStep(5);
        return;
      case 5:
        await this.commit();
        return;
    }
  }

  async back(): Promise<void> {
    await this.goStep(Math.max(1, this.step() - 1));
  }

  /** Cancel (after the app dialog when anything was entered): the import list. A staged batch stays there as a draft. */
  async leave(): Promise<void> {
    this.tracker.clear();
    await this.router.navigate(['/imports']);
  }

  /** Cancel, then Leave and discard (Standard 10.3): an uploaded, uncommitted batch is discarded on the server first. */
  async discardAndLeave(): Promise<void> {
    const b = this.batch();
    if (b && (b.status === 'validated' || b.status === 'dry_run_done')) {
      try {
        await this.api.post(`/imports/${b.id}/discard`, { rowVersion: b.rowVersion });
      } catch {
        // the draft stays listed (and expires with its lifetime); leaving is never blocked
      }
    }
    await this.leave();
  }

  private runKey(): string {
    return this.key(this.batch()?.id ?? '', this.mode(), this.skip());
  }

  private key(id: string, mode: string, skip: boolean): string {
    return `${id}|${mode}|${skip}`;
  }

  /** Step 2: the server checks and stages the file; the batch's own step 3 opens (the draft exists from here on). */
  async upload(): Promise<void> {
    const file = this.file();
    const refuse = (message: string) => {
      this.fieldError.set(null);
      this.fileErrors.set([message]);
      setTimeout(() => document.getElementById('w2-file')?.focus());
    };
    if (!file) return refuse(imp.wizard.chooseFile);
    if (!file.name.toLowerCase().endsWith('.csv')) return refuse(imp.wizard.notCsv);
    this.uploading.set(true);
    this.fileErrors.set([]);
    try {
      const contentBase64 = await fileBase64(file);
      const columnMap = this.columnMap();
      const b = await this.api.post<ImportBatchDetail>('/imports', { kind: this.kind(), fileName: file.name, contentBase64, ...(columnMap ? { columnMap } : {}) });
      this.tracker.clear();
      await this.router.navigate(['/imports', b.id, 'step', 3], { state: { batch: b, wzFocus: true } satisfies WizardNavState });
    } catch (x) {
      const e = x as ApiError;
      // Run 7 R3 (ONB-R7-7): errors.file (the one refusal shape), else the server's detail (older shape, column_map_invalid); never a generic text over a detail
      if (e.kind === 'validation') refuse(Object.values(e.problem?.errors ?? {}).flat().join(' ') || detailText(e) || impR7.refused);
      else this.actionError.set(e);
    } finally {
      this.uploading.set(false);
    }
  }

  async dryRun(): Promise<void> {
    const b = this.batch();
    if (!b) return;
    this.busy.set(true);
    this.actionError.set(null);
    this.errors.set([]);
    try {
      this.batch.set(await this.api.post<ImportBatchDetail>(`/imports/${b.id}/dry-run`, { mode: this.mode(), skipBadRows: this.skip(), rowVersion: b.rowVersion }));
      this.dryFor = this.runKey();
      this.dryDone.set(true);
      this.rowPage.set(1);
      await this.loadRows();
    } catch (x) {
      this.actionError.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }

  goRows(n: number): void {
    this.rowPage.set(n);
    void this.loadRows();
  }

  private async loadRows(): Promise<void> {
    const b = this.batch();
    if (!b) return;
    try {
      this.rows.set(await this.api.get<ImportRowPage>(`/imports/${b.id}/rows`, { page: this.rowPage(), pageSize: this.rowSize }));
    } catch (x) {
      this.actionError.set(x as ApiError);
    }
  }

  /** Commit batch: the batch record opens with the confirmation (record number, what happens next). */
  async commit(): Promise<void> {
    const b = this.batch();
    if (!b || this.primaryWhy()) return;
    this.committing.set(true);
    this.actionError.set(null);
    try {
      const done = await this.api.post<ImportBatchDetail>(`/imports/${b.id}/commit`, { mode: this.mode(), skipBadRows: this.skip(), rowVersion: b.rowVersion });
      this.saved.saved(fmt(imp.wizard.committedToast, { batch: done.batchNumber }));
      await this.router.navigate(['/imports', done.id], { state: { committed: true } });
    } catch (x) {
      this.actionError.set(x as ApiError);
    } finally {
      this.committing.set(false);
    }
  }

  async downloadTemplate(t: ImportTemplateView): Promise<void> {
    this.actionError.set(null);
    try {
      await downloadFile(this.http, `/imports/templates/${t.kind}/csv`, `${t.kind}-template.csv`);
    } catch (x) {
      this.actionError.set(x as ApiError);
    }
  }

  async downloadErrors(): Promise<void> {
    const b = this.batch();
    if (!b) return;
    try {
      await downloadFile(this.http, `/imports/${b.id}/error-file`, `${b.batchNumber}-errors.csv`);
    } catch (x) {
      this.actionError.set(x as ApiError);
    }
  }
}
