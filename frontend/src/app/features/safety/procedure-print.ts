import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { saf } from '../../core/strings/safety';
import { StateBanner } from '../../shell/ui';
import { ExactPipe, friendly } from '../../shell/when';
import { labelOf } from '../pack-records/pack-models';
import { PackNoticeComponent } from './pack-notice';
import { NOTICE_CODE, ProcedurePrint, ProcedureView, newestRevision } from './safety-models';

/**
 * Run 12 R1e (SAF-22; spec R1 section 6): scr-saf-procedure-print (/safety/procedures/:id/print?rev=N[&workOrderId=], documents.view). The
 * read-only sheet of one revision as the server prints it (GET /documents/{id}/revisions/{n}/print, audited printed): identifier, title,
 * revision and effective date, the newer-revision banner, the energy sources and isolation points, the sections; Print and Download PDF
 * (the audited export). Without ?rev the newest revision is shown. One column at phone width (tables scroll inside their wrapper).
 */
@Component({
  selector: 'ww-safety-procedure-print',
  imports: [RouterLink, StateBanner, ExactPipe, PackNoticeComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    .pp-head{display:flex;flex-wrap:wrap;gap:var(--ww-s2);justify-content:space-between;align-items:flex-start}
    .pp-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}
    .pp-sec{margin:0 0 var(--ww-s3)}.pp-sec h3{margin:0 0 var(--ww-s1)}.pp-sec p{white-space:pre-wrap;overflow-wrap:anywhere;margin:0}
    @media print{.pp-actions,.ww-crumbs{display:none}}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/safety/procedures">{{ p.procedures }}</a></li>
      <li><a [routerLink]="['/safety/procedures', id]">{{ sheet()?.identifier ?? p.procedure }}</a></li><li aria-current="page">{{ p.print }}</li></ol></nav>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (sheet(); as x) {
      <div class="pp-head">
        <div><h1 id="page-h" tabindex="-1">{{ x.identifier }}: {{ x.title }}</h1>
          <p class="ww-sub" data-testid="print-revision">{{ revisionLine(x) }} - {{ x.effectiveDate ? effectiveLine(x.effectiveDate) : s.notEffective }}</p></div>
        <div class="pp-actions">
          <button type="button" class="ww-btn" (click)="printNow()">{{ s.printNow }}</button>
          <a class="ww-btn" [href]="exportUrl(x)" download>{{ s.exportPdf }}</a>
          <a class="ww-btn" [routerLink]="['/safety/procedures', id]">{{ s.back }}</a>
        </div>
      </div>
      <ww-pack-notice [noticeCode]="notice" />
      @if (x.banner) { <div class="ww-banner ww-banner--warning" role="status" data-testid="print-banner"><span class="ww-banner-ico" aria-hidden="true">!</span><p>{{ x.banner }}</p></div> }
      <section class="ww-card" aria-labelledby="pp-es"><h2 id="pp-es">{{ s.energySources }}</h2>
        @if (x.energySources.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.energySources }}</caption>
            <thead><tr>@for (k of cols(x.energySources, 'energy_source'); track k.code) { <th scope="col">{{ k.label }}</th> }</tr></thead>
            <tbody>@for (r of x.energySources; track $index) { <tr>@for (k of cols(x.energySources, 'energy_source'); track k.code) { <td>{{ r[k.code] ?? c.dash }}</td> }</tr> }</tbody>
          </table></div>
        } @else { <p class="ww-muted">{{ d.entriesNone }}</p> }
      </section>
      <section class="ww-card" aria-labelledby="pp-ip"><h2 id="pp-ip">{{ s.isolationPoints }}</h2>
        @if (x.isolationPoints.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.isolationPoints }}</caption>
            <thead><tr>@for (k of cols(x.isolationPoints, 'isolation_point'); track k.code) { <th scope="col">{{ k.label }}</th> }</tr></thead>
            <tbody>@for (r of x.isolationPoints; track $index) { <tr>@for (k of cols(x.isolationPoints, 'isolation_point'); track k.code) { <td>{{ r[k.code] ?? c.dash }}</td> }</tr> }</tbody>
          </table></div>
        } @else { <p class="ww-muted">{{ d.entriesNone }}</p> }
      </section>
      <section class="ww-card" aria-labelledby="pp-sc"><h2 id="pp-sc">{{ s.sections }}</h2>
        @for (k of sectionKeys(); track k) {
          <div class="pp-sec"><h3>{{ sectionLabel(k) }}</h3><p>{{ x.sections[k] || c.dash }}</p></div>
        } @empty { <p class="ww-muted">{{ d.sectionsNone }}</p> }
      </section>
      <p class="ww-hint"><time [attr.datetime]="x.printedAt" [title]="x.printedAt | exact">{{ printedLine(x) }}</time></p>
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ProcedurePrintPage implements OnInit {
  readonly p = saf.pages;
  readonly s = saf.print;
  readonly d = saf.detail;
  readonly c = saf.common;
  readonly notice = NOTICE_CODE;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  id = '';
  private rev: number | null = null;
  private workOrderId: string | null = null;
  readonly sheet = signal<ProcedurePrint | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly sectionKeys = computed(() => {
    const x = this.sheet();
    if (!x) return [];
    // Run 12 R1f (F629, F630): the order of the header layout's fields (the print answer carries the header record's own layout)
    const order = (x.layout?.fields ?? []).map((f) => f.code);
    const keys = Object.keys(x.sections ?? {});
    return [...order.filter((k) => keys.includes(k)), ...keys.filter((k) => !order.includes(k))];
  });
  revisionLine = (x: ProcedurePrint) => fmt(this.s.revision, { n: x.revisionNo });
  effectiveLine = (date: string) => fmt(this.s.effective, { date });
  printedLine = (x: ProcedurePrint) => fmt(this.s.printedAt, { time: friendly(x.printedAt) });
  exportUrl = (x: ProcedurePrint) => `/api/v1/documents/${x.documentId}/revisions/${x.revisionNo}/export`;
  sectionLabel = (k: string) => {
    const f = this.sheet()?.layout?.fields?.find((y) => y.code === k);
    return f?.label ? f.label.replace(/ \(written by your safety person\)$/, '') : labelOf(k);
  };

  /** The columns of an entry table: the layout's entry kind fields in order, then any other key the rows carry. */
  cols(rows: Record<string, string | null>[], kind: string): { code: string; label: string }[] {
    const known = this.sheet()?.layout?.entryKinds?.find((k) => k.code === kind)?.fields ?? [];
    const keys = new Set(rows.flatMap((r) => Object.keys(r)));
    const out = known.filter((f) => keys.has(f.code)).map((f) => ({ code: f.code, label: f.label || labelOf(f.code) }));
    for (const k of keys) if (!out.some((o) => o.code === k)) out.push({ code: k, label: labelOf(k) });
    return out;
  }

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((pm) => {
      this.id = pm.get('id') ?? '';
      const q = this.route.snapshot.queryParamMap;
      const rev = Number(q.get('rev'));
      this.rev = Number.isInteger(rev) && rev > 0 ? rev : null;
      this.workOrderId = q.get('workOrderId');
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.sheet.set(null);
    try {
      let n = this.rev;
      if (n === null) n = newestRevision(await this.api.get<ProcedureView>(`/procedures/${this.id}`))?.revisionNo ?? 1;
      this.sheet.set(await this.api.get<ProcedurePrint>(`/documents/${this.id}/revisions/${n}/print`, { workOrderId: this.workOrderId }));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  printNow(): void {
    window.print();
  }
}
