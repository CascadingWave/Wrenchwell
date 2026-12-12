import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { WizardFrame } from '../../shell/wizard/wizard-frame';
import { StepState, WizardStep } from '../../shell/wizard/step-indicator';
import { PM_IMPORT_FORM } from './form-keys';
import { downloadCsv } from './pm-csv';
import { PmImportReport, problemErrors, refusalOf } from './pm-models';
import { pm } from './strings';
import { pm7 } from './strings-r7';

/**
 * scr-pm-import (/scheduling/pm/import; PMS-18; spec 7.12; K61) on the shared wizard frame (shell/wizard, the asset import precedent):
 * steps Choose file / Preview / Commit (the brief's labels; the mockup draws Upload / Preview / Committing / Done). Step 1 takes one CSV
 * (accept .csv) and offers "Download template" (GET import/template, the server's header). "Preview" posts the file as multipart (field
 * "file") to import/preview: a dry run that writes nothing but the batch row; the preview shows the counts (rows, creates, updates,
 * pending approval, unchanged) and each bad row with its line and reason. Commit is all or nothing (K61): while any row has an error it is
 * disabled with the reason beside it (the mockup's "commit only the valid rows" is not offered). Commit posts import/{batchId}/commit and
 * shows what was created (as Draft), updated, and the rows now pending approval. A second commit of the same batch answers 409 and the
 * message is shown (no retry). Cancel asks in the app dialog once a file is chosen (the frame's leave question).
 */
@Component({
  selector: 'ww-pm-import',
  imports: [RouterLink, WizardFrame],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .pi-wz{display:block}
    .pi-counts{display:grid;grid-template-columns:max-content auto;gap:var(--ww-s1) var(--ww-s4);margin:var(--ww-s3) 0}
    .pi-counts dt{color:var(--ww-mid)}
    .pi-counts dd{margin:0;font-weight:600}
    .pi-tools{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center}
    @media (max-width:480px){.pi-counts{grid-template-columns:1fr}}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li> {{ c.crumb }}</li><li><a routerLink="/scheduling/pm">{{ c.list }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (!canCreate) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
    } @else {
      <div class="pi-wz">
        <ww-wizard-frame [steps]="steps()" [stepsLabel]="s.stepsLabel" [current]="step()" [primaryLabel]="primaryLabel()" [dirty]="dirty()"
          [primaryDisabledReason]="primaryWhy()" [busy]="busy()" [backAllowed]="step() === 2" (next)="next()" (back)="back()" (cancelled)="leave()"
          (stepSelect)="goStep($event + 1)">
          @if (failure(); as f) {
            <div class="ww-banner ww-banner--error" role="alert" id="pi-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><h2>{{ failureTitle() }}</h2><p>{{ f }}</p></div></div>
          }
          <form class="ww-form" [attr.data-ww-form]="key" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); next()" novalidate>
            @switch (step()) {
              @case (1) {
                <div class="ww-card"><h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ s.step1 }}</h2>
                  <div class="ww-field" [class.is-invalid]="!!fileError()"><label for="pi-file">{{ s.file }} <span class="ww-req">{{ c.req }}</span></label>
                    <input class="ww-input" id="pi-file" type="file" accept=".csv,text/csv" (change)="pick($any($event.target).files)"
                      [attr.aria-invalid]="fileError() ? 'true' : null" [attr.aria-describedby]="fileError() ? 'pi-file-e pi-file-h' : 'pi-file-h'" />
                    @if (fileError(); as fe) { <span class="ww-error" id="pi-file-e">{{ fe }}</span> }
                    <span class="ww-hint" id="pi-file-h">{{ s.fileHint }}</span>
                    @if (file(); as f) { <span class="ww-hint" role="status">{{ chosenText(f.name) }}</span> }</div>
                  <p class="ww-hint">{{ s.regulatedNote }}</p>
                  <div class="pi-tools"><button type="button" class="ww-btn" [disabled]="busy()" (click)="template()">{{ s.template }}</button></div>
                  @if (busy()) { <p class="ww-loading" role="status">{{ s.previewing }}</p> }
                </div>
              }
              @case (2) {
                @if (report(); as r) {
                  <div class="ww-card"><h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ previewTitle() }}</h2>
                    @if (r.errors.length) {
                      <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
                        <div><h3>{{ errorsTitle(r.errors.length) }}</h3><p> {{ s.errorsBody }}</p></div></div>
                    } @else {
                      <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
                        <div><h3>{{ readyTitle(r.rows) }}</h3><p> {{ s.nothingSaved }}</p></div></div>
                    }
                    <dl class="pi-counts">
                      <dt> {{ s.rows }}</dt><dd> {{ r.rows }}</dd>
                      <dt> {{ s.creates }}</dt><dd> {{ r.creates }}</dd>
                      <dt> {{ s.updates }}</dt><dd> {{ r.updates }}</dd>
                      <dt> {{ s.proposals }}</dt><dd> {{ r.proposals }}</dd>
                      <dt> {{ s.unchanged }}</dt><dd> {{ r.unchanged }}</dd>
                      <dt> {{ s.errors }}</dt><dd> {{ r.errors.length }}</dd>
                    </dl>
                    @if (r.errors.length) {
                      <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.errorsCaption }}</caption>
                        <thead><tr><th scope="col">{{ s.line }}</th><th scope="col">{{ s.field }}</th><th scope="col">{{ s.reason }}</th></tr></thead>
                        <tbody>@for (x of r.errors; track $index) {
                          <tr><td> {{ x.line }}</td><td> {{ x.field ?? c.dash }}</td><td> {{ x.reason }}</td></tr>
                        }</tbody></table></div>
                      <!-- Run 7 R3 (ONB-R7-7): the batch's error file (each bad row with its reason) -->
                      <div class="pi-tools"><button type="button" class="ww-btn" [disabled]="busy()" (click)="errorFile(r.batchId)">{{ s7.errorFile }}</button></div>
                    }
                    @if (busy() && !preparingErrors()) { <p class="ww-loading" role="status">{{ s.committing }}</p> }
                    @if (preparingErrors()) { <p class="ww-loading" role="status">{{ s7.errorFilePreparing }}</p> }
                  </div>
                }
              }
              @case (3) {
                <div class="ww-card"><h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ s.step3 }}</h2>
                  @if (result(); as r) {
                    <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
                      <div><h3>{{ s.doneTitle }}</h3><p> {{ doneText(r) }}</p></div></div>
                    <h3>{{ s.pendingTitle }}</h3>
                    @if (pending().length) {
                      <p class="ww-hint">{{ s.pendingBody }}</p>
                      <ul>@for (x of pending(); track $index) { <li> {{ x }}</li> }</ul>
                    } @else { <p class="ww-muted">{{ s.noPending }}</p> }
                  }
                </div>
              }
            }
          </form>
        </ww-wizard-frame>
      </div>
    }
  `,
})
export class PmImport implements OnInit {
  readonly s = pm.imp;
  readonly s7 = pm7;
  readonly c = pm.common;
  readonly key = PM_IMPORT_FORM;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly title = inject(Title);
  private readonly tracker = inject(DirtyTracker);
  readonly canCreate = inject(Session).can('scheduling.create');

  readonly step = signal(1);
  readonly file = signal<File | null>(null);
  readonly fileError = signal<string | null>(null);
  readonly report = signal<PmImportReport | null>(null);
  readonly result = signal<PmImportReport | null>(null);
  readonly failure = signal<string | null>(null);
  readonly failureTitle = signal<string>(pm.imp.commitFailed);
  /** The batch can no longer be committed from this page (the server answered 409). */
  readonly closed = signal<string | null>(null);
  readonly busy = signal(false);
  /** Gate 4 item 41: the error file download is running (its own status text). */
  readonly preparingErrors = signal(false);

  /** A file is chosen and not yet committed: Cancel asks first. */
  readonly dirty = computed(() => !!this.file() && this.step() !== 3);
  readonly pending = computed(() => this.result()?.pendingApproval ?? []);
  readonly steps = computed<WizardStep[]>(() => {
    const n = this.step();
    const hasErrors = !!this.report()?.errors.length;
    const st = (i: number): StepState => (i < n ? 'done' : i === n ? (i === 2 && hasErrors ? 'attention' : 'current') : 'upcoming');
    return [{ label: this.s.step1, state: st(1) }, { label: this.s.step2, state: st(2) }, { label: this.s.step3, state: st(3) }];
  });
  readonly primaryLabel = computed(() => {
    if (this.step() === 1) return this.s.preview;
    if (this.step() === 2) {
      const rows = this.report()?.rows ?? 0;
      return rows === 1 ? this.s.commitOne : fmt(this.s.commit, { count: rows });
    }
    return this.s.openList;
  });
  readonly primaryWhy = computed(() => {
    if (this.step() !== 2) return '';
    if (this.closed()) return this.closed()!;
    return this.report()?.errors.length ? this.s.commitWhy : '';
  });
  readonly previewTitle = computed(() => fmt(this.s.previewTitle, { name: this.file()?.name ?? '' }));

  chosenText = (name: string) => fmt(this.s.chosen, { name });
  errorsTitle = (n: number) => (n === 1 ? this.s.errorsOne : fmt(this.s.errorsTitle, { count: n }));
  readyTitle = (n: number) => (n === 1 ? this.s.readyOne : fmt(this.s.readyTitle, { count: n }));
  doneText = (r: PmImportReport) => fmt(this.s.doneBody, { creates: r.creates, updates: r.updates, unchanged: r.unchanged });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
  }

  pick(files: FileList | File[] | null | undefined): void {
    const f = files && files.length ? files[0] : null;
    this.file.set(f);
    this.fileError.set(null);
    this.failure.set(null);
    // a new file needs a new preview: the earlier batch is not committed from here
    this.report.set(null);
    this.closed.set(null);
  }

  next(): void {
    if (this.busy()) return;
    if (this.step() === 1) void this.preview();
    else if (this.step() === 2) void this.commit();
    else this.leave();
  }

  back(): void {
    if (this.step() !== 2 || this.busy()) return;
    this.failure.set(null);
    this.step.set(1);
  }

  goStep(n: number): void {
    if (n === 1 && this.step() === 2) this.back();
  }

  /** PMS-18 AC1: the dry run (writes nothing but the batch row). */
  private async preview(): Promise<void> {
    const f = this.file();
    if (!f) {
      this.fileError.set(this.s.fileRequired);
      setTimeout(() => document.getElementById('pi-file')?.focus());
      return;
    }
    const body = new FormData();
    body.append('file', f, f.name);
    this.busy.set(true);
    this.failure.set(null);
    this.fileError.set(null);
    try {
      const r = await this.api.post<PmImportReport>('/scheduling/pm/import/preview', body);
      this.report.set({ ...r, errors: r.errors ?? [] });
      this.closed.set(null);
      this.step.set(2);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = problemErrors(x);
      // Run 7 R3 (ONB-R7-7): a size refusal without errors (import_too_large, import_file_too_large) shows its detail under the file field too
      const sizeDetail = x.status === 422 && !Object.keys(fe).length && /^import_(file_)?too_large$/.test(refusalOf(x).code) ? refusalOf(x).detail : '';
      if (fe['file'] || sizeDetail) {
        this.fileError.set(fe['file'] || sizeDetail);
        setTimeout(() => document.getElementById('pi-file')?.focus());
      } else {
        this.showFailure(this.s.previewFailed, Object.values(fe)[0] || refusalOf(x).detail || x.message);
      }
    } finally {
      this.busy.set(false);
    }
  }

  /** PMS-18 AC2: all or nothing; only offered while the preview has no errors. */
  private async commit(): Promise<void> {
    const r = this.report();
    if (!r || r.errors.length || this.closed()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const done = await this.api.post<PmImportReport>(`/scheduling/pm/import/${r.batchId}/commit`, {});
      this.result.set(done);
      this.tracker.clear(PM_IMPORT_FORM);
      this.step.set(3);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const detail = refusalOf(x).detail || Object.values(problemErrors(x))[0] || x.message;
      if (x.status === 409) this.closed.set(detail);
      this.showFailure(this.s.commitFailed, detail);
    } finally {
      this.busy.set(false);
    }
  }

  private showFailure(title: string, detail: string): void {
    this.failureTitle.set(title);
    this.failure.set(detail);
    setTimeout(() => document.getElementById('pi-fail')?.focus());
  }

  async template(): Promise<void> {
    if (this.busy()) return;
    this.failure.set(null);
    try {
      await downloadCsv(this.http, '/scheduling/pm/import/template', {}, 'pm-import-template.csv');
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.showFailure(this.s.templateFailed, x.problem?.detail ?? x.message);
    }
  }

  /** ONB-R7-7: GET import/{batchId}/error-file through the API client (a refusal is shown on the page). */
  async errorFile(batchId: string): Promise<void> {
    if (this.busy()) return;
    this.failure.set(null);
    this.busy.set(true); // review fix round 2 (38): one download at a time, the button disabled meanwhile
    this.preparingErrors.set(true); // Gate 4 item 41: its own status text, not the commit text
    try {
      await downloadCsv(this.http, `/scheduling/pm/import/${encodeURIComponent(batchId)}/error-file`, {}, 'pm-import-errors.csv');
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.showFailure(pm7.errorFileFailed, x.problem?.detail ?? x.message);
    } finally {
      this.busy.set(false);
      this.preparingErrors.set(false);
    }
  }

  leave(): void {
    this.tracker.clear(PM_IMPORT_FORM);
    void this.router.navigate(['/scheduling/pm']);
  }
}
