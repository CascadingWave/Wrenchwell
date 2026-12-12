import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeUrl } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MatDialog, MatDialogModule } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { lbl } from '../../core/strings/labels';
import { ConfirmDialog, ConfirmData, StateBanner } from '../../shell/ui';
import { LabelCandidate, LabelCandidates, LabelFormat, LabelPreview, LabelPrintRow, PrintResult, deviceId, download, printHtml, svgDataUri } from './models';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { lblR7 } from './labels-strings-r7';

/** Run 7 R3 (ONB-R7-3): POST /labels/locations/preview (LocationLabelPreview) and /labels/locations/print (LocationLabelPrintResult). */
interface LocationLabel { locationId: string; name: string; path: string; shortCode: string | null; payload: string | null; codeSvg: string | null }
interface LocationSkipped { locationId: string; name: string; reason: string }
interface LocationPreview { labels: LocationLabel[]; skipped: LocationSkipped[]; notice: string | null }
interface LocationPrintResult { output?: 'html' | 'zpl'; contentType: string; fileName: string; content: string; printed?: number; skipped?: LocationSkipped[] }

/**
 * scr-ast-label-print (SCR-AST-014; AST-24 S1/S2, PLT-38): select assets (from the asset list, the asset detail or a
 * location subtree), choose a format, preview, then print or reprint with a reason. Printing writes one label print
 * record and one audit event per asset on the server and returns print-ready HTML (or ZPL for a label printer).
 */
@Component({
  selector: 'ww-label-print',
  imports: [FormsModule, NgTemplateOutlet, RouterLink, StateBanner, MatDialogModule, SortHeader, ListFoot, EmptyState, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (isLoc) {
      <!-- Run 7 R3 (ONB-R7-3): the location mode (/locations/labels); one format form shared with the asset mode (fmtForm below) -->
      <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/locations">{{ l7.crumbLocations }}</a></li><li aria-current="page">{{ l7.crumb }}</li></ol></nav>
    } @else {
      <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ p.crumbAssets }}</a></li><li aria-current="page">{{ p.crumb }}</li></ol></nav>
    }
    <div class="ww-pagehead"><div><h1>{{ isLoc ? l7.title : p.title }}</h1><p class="ww-sub">{{ isLoc ? l7.intro : p.intro }}</p></div>
      @if (isLoc && !loading() && !loadError() && locIds.length) {
        <div class="ww-mainaction"><button class="ww-btn ww-btn--primary" type="button" [disabled]="busy() || !canPrint || !formatId()" (click)="printLocations()">{{ p.printBtn }}</button></div>
      }
      @if (!isLoc && !loading() && !loadError() && candidates().length) {
        <div class="ww-mainaction"><button class="ww-btn ww-btn--primary" type="button" [disabled]="busy() || !canPrint || !selected().size || reprintCount() > 0" (click)="print(null)"
            [attr.aria-describedby]="printWhy() ? 'print-why' : null">{{ p.printBtn }}</button>
          @if (printWhy()) { <span class="ww-btn-why" id="print-why">{{ printWhy() }}</span> }</div>
      }
    </div>
    @if (!isLoc) { <p><span class="ww-chip ww-chip--info">{{ p.roleChip }}</span> {{ p.roleNote }}</p> }
    @if (!canPrint) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ p.deniedTitle }}</h2><p>{{ p.deniedBody }}</p></div></div>
    }
    <ww-state [error]="loadError()" [what]="p.what" [whatData]="p.whatData" [unavailableTitle]="p.unavailableTitle" [unavailableBody]="p.unavailableBody" (retry)="load()" />
    @if (notice()) { <div class="ww-banner ww-banner--success" role="status" id="lbl-notice" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
    @if (actionError(); as e) {
      @if (e.kind === 'validation') {
        <div class="ww-banner ww-banner--error" role="alert" id="lbl-error" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ p.errorTitle }}</h2><p>@for (m of messages(e); track m) { {{ m }} } {{ p.errorBody }}</p></div></div>
      } @else {
        <ww-state [error]="e" [what]="p.what" [retryable]="false" />
      }
    }

    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ c.loading }}</div></div>
    } @else if (!loadError() && isLoc) {
      @if (!locIds.length) {
        <ww-empty-state [title]="l7.emptyTitle" [body]="l7.emptyBody"><a class="ww-btn" routerLink="/locations">{{ l7.openList }}</a></ww-empty-state>
      } @else {
        <div class="ww-card"><h2>{{ l7.step1 }}</h2><p>{{ selectedText() }}</p></div>
        <div class="ww-card"><h2>{{ p.step2 }}</h2><ng-container *ngTemplateOutlet="fmtForm" /></div>
        <div class="ww-card"><h2 id="lbl-preview-h" tabindex="-1">{{ p.step3 }}</h2>
          @if (locPreview(); as pv) {
            @if (pv.notice) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><p>{{ pv.notice }}</p></div></div> }
            <div class="ww-sheet" data-testid="label-preview">
              @for (l of pv.labels; track l.locationId) {
                <div class="ww-label-tile">
                  @if (l.codeSvg) { <img [src]="codeImage(l.codeSvg)" [alt]="locCodeAlt(l)" width="84" height="84" style="width:84px;height:84px;object-fit:contain" /> } @else { <span></span> }
                  <div>@if (l.shortCode) { <div class="ww-lt-code">{{ l.shortCode }}</div> }<div class="ww-lt-name">{{ l.name }}</div><div class="ww-lt-name">{{ l.path }}</div></div>
                </div>
              }
            </div>
            @if (pv.skipped.length) {
              <div><h3>{{ l7.notPrinted }}</h3><ul>@for (x of pv.skipped; track x.locationId) { <li>{{ skippedText(x) }}</li> }</ul></div>
            }
            <p class="ww-hint">{{ l7.previewHint }}</p>
          } @else { <p class="ww-muted">{{ l7.previewEmpty }}</p> }
        </div>
        <div class="ww-actions">
          <span><button class="ww-btn" type="button" [disabled]="busy() || !formatId()" (click)="previewLocations()">{{ p.previewBtn }}</button></span>
          <span><button class="ww-btn" type="button" [disabled]="busy() || !formatId()" (click)="alignment()">{{ p.alignment }}</button></span>
        </div>
      }
    } @else if (!loadError()) {
      @if (!candidates().length) {
        <ww-empty-state [title]="p.emptyTitle" [body]="p.emptyBody"><a class="ww-btn" routerLink="/assets">{{ p.openList }}</a></ww-empty-state>
      } @else {
        <div class="ww-card"><h2>{{ p.step1 }}</h2>
          @if (truncatedText()) { <p class="ww-hint">{{ truncatedText() }}</p> }
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ p.selectCaption }}</caption>
            <thead><tr><th scope="col"><input type="checkbox" [checked]="allSelected()" (change)="toggleAll()" [attr.aria-label]="p.selectAll" /></th>
              <th wwSort="tag" [state]="pickSort" [label]="p.tag"></th><th wwSort="name" [state]="pickSort" [label]="p.name"></th><th wwSort="location" [state]="pickSort" [label]="p.location"></th><th wwSort="lastTag" [state]="pickSort" [label]="p.lastTag"></th></tr></thead>
            <tbody>@for (a of pickRows(); track a.assetId) {
              <tr><td><input type="checkbox" [checked]="selected().has(a.assetId)" (change)="toggle(a.assetId)" [attr.aria-label]="selectLabel(a)" /></td>
                <td>{{ a.tag }}</td><td>{{ a.name }}@if (a.status === 'retired' || a.status === 'disposed') { <span class="ww-chip ww-chip--neutral">{{ p.retired }}</span> }</td>
                <td>{{ a.locationPath }}</td>
                <td>{{ a.lastPrintedTag ?? c.dash }} @if (a.reprintRecommended) { <span class="ww-chip ww-chip--warning">{{ p.reprintRecommended }}</span> }</td></tr>
            }</tbody></table></div>
          <ww-list-foot [shown]="candidates().length" [total]="total()" [noun]="p.noun" [showZone]="false" /></div>

        <div class="ww-card"><h2>{{ p.step2 }}</h2><ng-container *ngTemplateOutlet="fmtForm" /></div>

        <div class="ww-card"><h2 id="lbl-preview-h" tabindex="-1">{{ p.step3 }}</h2>
          @if (previewed(); as pv) {
            <div class="ww-sheet" data-testid="label-preview">
              @for (l of pv.labels; track l.assetId) {
                <div class="ww-label-tile">
                  <img [src]="codeImage(l.codeSvg)" [alt]="codeAlt(pv, l.shortCode)" width="84" height="84" style="width:84px;height:84px;object-fit:contain" />
                  <div><div class="ww-lt-code">{{ l.shortCode }}</div><div class="ww-lt-name">{{ l.tag }} - {{ l.name }}</div><div class="ww-lt-name">{{ l.locationPath }}</div>
                    <div class="ww-lt-name">@if (pv.branding.logoDataUri) { <img [src]="logo(pv.branding.logoDataUri)" alt="" style="height:14px;vertical-align:middle" /> }
                      {{ pv.branding.licenseeName }}@if (l.reprintRecommended) { - <strong>{{ p.reprintRecommended }}</strong> }</div></div>
                </div>
              }
            </div>
            <p class="ww-hint">{{ p.previewHint }}</p>
          } @else { <p class="ww-muted">{{ p.previewEmpty }}</p> }
        </div>

        <div class="ww-actions">
          <span><button class="ww-btn" type="button" [disabled]="busy() || !selected().size" (click)="preview()">{{ p.previewBtn }}</button></span>
          <span><button class="ww-btn" type="button" [disabled]="busy() || !formatId()" (click)="alignment()">{{ p.alignment }}</button></span>
          <span><button class="ww-btn" type="button" [disabled]="busy() || !canPrint || !selected().size" (click)="reprint()">{{ p.reprintBtn }}</button></span>
        </div>

        <div class="ww-card"><h3>{{ p.recordsTitle }}</h3>
          @if (records().length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ p.recordsCaption }}</caption>
              <thead><tr><th wwSort="printedAt" [state]="recSort" [label]="p.printedAt"></th><th wwSort="by" [state]="recSort" [label]="p.by"></th><th wwSort="format" [state]="recSort" [label]="p.formatCol"></th><th wwSort="code" [state]="recSort" [label]="p.code"></th>
                <th wwSort="tag" [state]="recSort" [label]="p.tagAtPrint"></th><th scope="col">{{ p.reasonCol }}</th></tr></thead>
              <tbody>@for (r of recordRows(); track r.id) {
                <tr><td><time [attr.datetime]="r.printedAt" [title]="r.printedAt | exact">{{ r.printedAt | friendly }}</time></td><td>{{ r.printedBy }}</td><td>{{ r.formatName }}</td><td><span class="ww-mono">{{ r.codePrinted }}</span></td>
                  <td>{{ r.tagPrinted }} @if (r.reprintRecommended) { <span class="ww-chip ww-chip--warning">{{ p.reprintRecommended }}</span> }</td><td>{{ r.reprintReason ?? p.firstPrint }}</td></tr>
              }</tbody></table></div>
            <ww-list-foot [shown]="records().length" [total]="records().length" [noun]="p.recordsNoun" />
          } @else { <p class="ww-muted">{{ p.noRecords }}</p> }
        </div>
      }
    }
    <ng-template #fmtForm>
          <form class="ww-form" (ngSubmit)="isLoc ? previewLocations() : preview()" novalidate data-ww-nodirty>
            <div class="ww-field"><label for="f-fmt">{{ p.format }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="f-fmt" name="fmt" aria-describedby="f-fmt-h" [ngModel]="formatId()" (ngModelChange)="pickFormat($event)">
                @for (f of formats(); track f.id) { <option [value]="f.id">{{ f.name }}</option> }</select>
              <span class="ww-hint" id="f-fmt-h">{{ p.formatHint }}</span></div>
            <div class="ww-field"><label for="f-copies">{{ p.copies }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="f-copies" name="copies" type="number" min="1" [attr.max]="isLoc ? 20 : 99" [(ngModel)]="copies" aria-describedby="f-copies-h" />
              <span class="ww-hint" id="f-copies-h">{{ isLoc ? l7.copiesHint : p.copiesHint }}</span></div>
            @if (format()?.kind === 'label_printer') {
              <fieldset class="ww-field"><legend>{{ p.output }}</legend>
                <div class="ww-check"><input type="radio" id="o-html" name="output" value="html" [(ngModel)]="output" /><label for="o-html">{{ p.outputHtml }}</label></div>
                <div class="ww-check"><input type="radio" id="o-zpl" name="output" value="zpl" [(ngModel)]="output" /><label for="o-zpl">{{ p.outputZpl }}</label></div>
                <span class="ww-hint">{{ p.outputHint }}</span></fieldset>
            }
          </form>
    </ng-template>
  `,
})
export class LabelPrintPage implements OnInit {
  readonly p = lbl.print;
  readonly c = lbl.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  // ---------- Run 7 R3 (ONB-R7-3): the location mode (route data labelMode 'locations'; ids from ?ids=, in the order picked) ----------
  readonly l7 = lblR7;
  readonly isLoc = this.route.snapshot.data['labelMode'] === 'locations';
  readonly locIds = (this.route.snapshot.queryParamMap.get('ids') ?? '').split(',').map((x) => x.trim()).filter((x) => !!x);
  readonly locPreview = signal<LocationPreview | null>(null);
  selectedText = () => (this.locIds.length === 1 ? lblR7.selectedOne : fmt(lblR7.selected, { n: this.locIds.length }));
  skippedText = (x: LocationSkipped) => fmt(lblR7.skipped, { name: x.name, reason: x.reason });
  locCodeAlt = (l: LocationLabel) => fmt(this.format()?.codeKind === 'code128' ? this.p.barFor : this.p.qrFor, { code: l.shortCode ?? l.name });
  private readonly dialog = inject(MatDialog);
  private readonly sanitizer = inject(DomSanitizer);
  readonly canPrint = inject(Session).can('labels.create');
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly candidates = signal<LabelCandidate[]>([]);
  readonly total = signal(0);
  readonly truncated = signal(false);
  readonly selected = signal<Set<string>>(new Set());
  readonly formats = signal<LabelFormat[]>([]);
  readonly formatId = signal('');
  readonly previewed = signal<LabelPreview | null>(null);
  readonly records = signal<LabelPrintRow[]>([]);
  readonly format = computed(() => this.formats().find((f) => f.id === this.formatId()) ?? null);
  readonly allSelected = computed(() => this.candidates().length > 0 && this.selected().size === this.candidates().length);
  // UX1 rule 9.3: both tables are loaded whole and sort in the browser (Run 1 order until a header is chosen)
  readonly pickSort = new SortState('');
  readonly recSort = new SortState('');
  readonly pickRows = computed(() => this.pickSort.apply(this.candidates(), {
    tag: (a) => a.tag, name: (a) => a.name, location: (a) => a.locationPath, lastTag: (a) => a.lastPrintedTag,
  }));
  readonly recordRows = computed(() => this.recSort.apply(this.records(), {
    printedAt: (r) => r.printedAt, by: (r) => r.printedBy, format: (r) => r.formatName, code: (r) => r.codePrinted, tag: (r) => r.tagPrinted,
  }));
  readonly reprintCount = computed(() => this.candidates().filter((a) => this.selected().has(a.assetId) && a.lastPrintedTag !== null).length);
  copies = 1;
  output: 'html' | 'zpl' = 'html';
  private readonly images = new Map<string, SafeUrl>();

  async ngOnInit(): Promise<void> {
    await this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.loadError.set(null);
    const q = this.route.snapshot.queryParamMap;
    if (this.isLoc) {
      try {
        const formats = await this.api.get<LabelFormat[]>('/labels/formats');
        this.formats.set(formats);
        if (!this.formatId() && formats.length) this.formatId.set(formats[0].id);
      } catch (e) {
        this.loadError.set(e as ApiError);
      } finally {
        this.loading.set(false);
      }
      return;
    }
    try {
      const [formats, cands] = await Promise.all([
        this.api.get<LabelFormat[]>('/labels/formats'),
        q.get('assetIds') || q.get('locationId')
          ? this.api.get<LabelCandidates>('/labels/candidates', { assetIds: q.get('assetIds'), locationId: q.get('locationId'), includeBelow: true })
          : Promise.resolve<LabelCandidates>({ items: [], total: 0, truncated: false }),
      ]);
      this.formats.set(formats);
      if (!this.formatId() && formats.length) this.formatId.set(formats[0].id);
      this.candidates.set(cands.items);
      this.total.set(cands.total);
      this.truncated.set(cands.truncated);
      this.selected.set(new Set(cands.items.map((a) => a.assetId)));
      await this.loadRecords();
    } catch (e) {
      this.loadError.set(e as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  private async loadRecords(): Promise<void> {
    const ids = [...this.selected()];
    this.records.set(ids.length ? await this.api.get<LabelPrintRow[]>('/labels/records', { assetIds: ids.join(',') }) : []);
  }

  selectLabel = (a: LabelCandidate) => fmt(this.p.select, { tag: a.tag });
  truncatedText = () => (this.truncated() ? fmt(this.p.truncated, { count: this.candidates().length, total: this.total() }) : '');
  printWhy = () => (!this.canPrint ? this.p.printDenied : this.reprintCount() > 0 ? fmt(this.p.reprintNeeded, { count: this.reprintCount() }) : '');
  codeAlt = (pv: LabelPreview, code: string) => fmt(pv.format.codeKind === 'qr' ? this.p.qrFor : this.p.barFor, { code });

  codeImage(svg: string): SafeUrl {
    let url = this.images.get(svg);
    if (!url) {
      // the SVG is generated by the server from the short code and shown as an image: nothing in it can run
      url = this.sanitizer.bypassSecurityTrustUrl(svgDataUri(svg));
      this.images.set(svg, url);
    }

    return url;
  }

  logo(dataUri: string): SafeUrl {
    return this.sanitizer.bypassSecurityTrustUrl(dataUri);
  }

  toggle(id: string): void {
    const next = new Set(this.selected());
    if (next.has(id)) next.delete(id);
    else next.add(id);
    this.selected.set(next);
    this.previewed.set(null);
  }

  toggleAll(): void {
    this.selected.set(this.allSelected() ? new Set() : new Set(this.candidates().map((a) => a.assetId)));
    this.previewed.set(null);
  }

  pickFormat(id: string): void {
    this.formatId.set(id);
    this.output = 'html';
    this.previewed.set(null);
    this.locPreview.set(null);
  }

  messages(e: ApiError): string[] {
    const fields = Object.values(e.fieldErrors());
    // the location mode also shows a refusal's detail when it names no field (labels_none_selected)
    if (this.isLoc && !fields.length && e.problem?.detail) return [e.problem.detail];
    return fields;
  }

  async previewLocations(): Promise<void> {
    await this.run(async () => {
      const pv = await this.api.post<LocationPreview>('/labels/locations/preview', { locationIds: this.locIds, formatId: this.formatId() });
      this.locPreview.set({ ...pv, labels: pv.labels ?? [], skipped: pv.skipped ?? [] });
      setTimeout(() => document.getElementById('lbl-preview-h')?.focus(), 0);
    });
  }

  async printLocations(): Promise<void> {
    await this.run(async () => {
      const output = this.format()?.kind === 'label_printer' ? this.output : 'html';
      const copies = Math.min(20, Math.max(1, Math.trunc(Number(this.copies)) || 1));
      const r = await this.api.post<LocationPrintResult>('/labels/locations/print', { locationIds: this.locIds, formatId: this.formatId(), copies, output });
      if ((r.output ?? output) === 'zpl') download(r.fileName, r.content, r.contentType);
      else printHtml(r.content);
      const n = typeof r.printed === 'number' ? r.printed : this.locIds.length - (r.skipped?.length ?? 0);
      this.notice.set(n === 1 ? lblR7.sentOne : fmt(lblR7.sent, { n }));
      setTimeout(() => document.getElementById('lbl-notice')?.focus(), 0);
    });
  }

  private selection() {
    return { assetIds: this.candidates().filter((a) => this.selected().has(a.assetId)).map((a) => a.assetId) };
  }

  async preview(): Promise<void> {
    await this.run(async () => {
      this.previewed.set(await this.api.post<LabelPreview>('/labels/preview', { selection: this.selection(), formatId: this.formatId() }));
      setTimeout(() => document.getElementById('lbl-preview-h')?.focus(), 0);
    });
  }

  async alignment(): Promise<void> {
    await this.run(async () => printHtml((await this.api.get<{ content: string }>(`/labels/alignment/${this.formatId()}`)).content));
  }

  async reprint(): Promise<void> {
    const data: ConfirmData = { title: this.p.reprintTitle, body: this.p.reprintBody, confirmLabel: this.p.reprint, reasonLabel: this.p.reason,
      records: this.candidates().filter((a) => this.selected().has(a.assetId)).map((a) => `${a.tag} - ${a.name}`) };
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (typeof reason === 'string') await this.print(reason);
  }

  async print(reason: string | null): Promise<void> {
    await this.run(async () => {
      const r = await this.api.post<PrintResult>('/labels/print', {
        selection: this.selection(), formatId: this.formatId(), copies: Number(this.copies) || 1, reprintReason: reason,
        output: this.format()?.kind === 'label_printer' ? this.output : 'html', deviceId: deviceId(), clientTime: new Date().toISOString(),
      });
      if (r.output === 'zpl') {
        download(r.fileName, r.content, r.contentType);
        this.notice.set(fmt(this.p.zplSaved, { name: r.fileName, count: r.recordIds.length }));
      } else {
        printHtml(r.content);
        this.notice.set(fmt(this.p.printed, { count: r.recordIds.length }));
      }

      await this.load();
      setTimeout(() => document.getElementById('lbl-notice')?.focus(), 0);
    });
  }

  private async run(work: () => Promise<void>): Promise<void> {
    this.busy.set(true);
    this.actionError.set(null);
    this.notice.set(null);
    try {
      await work();
    } catch (e) {
      this.actionError.set(e as ApiError);
      setTimeout(() => document.getElementById('lbl-error')?.focus(), 0);
    } finally {
      this.busy.set(false);
    }
  }
}
