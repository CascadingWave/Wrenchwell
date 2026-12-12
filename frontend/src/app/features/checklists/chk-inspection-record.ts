import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { chk } from '../../core/strings/checklists';
import { StateBanner } from '../../shell/ui';
import { InspectionRecordView, Reading, browserZone, inspectionResultLabel, zonedTime } from './models';

/**
 * scr-chk-inspection-record (/work-orders/:id/inspection/:recordId; WOM-48, spec 9 and 13): the read view of one inspection
 * record - inspection date and time (occurred-at, with the zone), recorded-at, equipment identifier as it was at the time,
 * inspector name, what was inspected, result (Pass, Fail or Flagged; never a compliance statement), the readings as typed
 * with their unit and range, the Superseded marker with the link to the later record, and the work order link. No edit or
 * delete control exists; Print uses a print stylesheet (the app chrome and the buttons are hidden). Readable at 320 px.
 */
@Component({
  selector: 'ww-chk-inspection-record',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0;max-width:100%}
    h1,dd,td{overflow-wrap:anywhere}
    .ww-chk-rec .ww-kv{margin-bottom:var(--ww-s4)}
    @media (max-width:480px){.ww-chk-rec .ww-kv{grid-template-columns:1fr}.ww-chk-rec .ww-kv dd{margin-bottom:var(--ww-s2)}}
    @media print{
      .ww-chk-noprint{display:none!important}
      .ww-chk-rec .ww-tablewrap{overflow:visible}
      .ww-chk-rec table{width:100%;border-collapse:collapse}
      .ww-chk-rec th,.ww-chk-rec td{border:1px solid #000;padding:2mm}
      .ww-chk-rec .ww-banner{border:1.5pt solid #000;background:#fff!important;color:#000!important}
    }
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/work-orders">{{ wo }}</a></li>
      <li><a [routerLink]="['/work-orders', workOrderId()]">{{ number() || r.workOrder }}</a></li><li aria-current="page">{{ r.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ r.title }}</h1><p class="ww-sub">{{ r.intro }}</p></div></div>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') {
        <div class="ww-empty"><h2>{{ r.notFound }}</h2></div>
      } @else if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ r.deniedTitle }}</h2><p>{{ r.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="r.what" (retry)="load()" /> }
    } @else if (rec(); as x) {
      <div class="ww-chk-rec">
        @if (x.state === 'superseded') {
          <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
            <div><h2>{{ r.supersededTitle }}</h2><p>{{ r.supersededBody }}</p>
              @if (x.supersededBy) { <p class="ww-chk-noprint"><a [routerLink]="['/work-orders', workOrderId(), 'inspection', x.supersededBy]">{{ r.openLater }}</a></p> }</div></div>
        }
        <dl class="ww-kv">
          <dt>{{ r.occurred }}</dt><dd>{{ time(x.occurredAt) }}</dd>
          <dt>{{ r.recorded }}</dt><dd>{{ recordedText(x) }}</dd>
          <dt>{{ r.equipment }}</dt><dd>@if (x.assetName) { <span>{{ x.assetName }}</span><br /> }<span>{{ x.equipmentIdentifier }}</span> <span class="ww-hint">{{ equipmentNote() }}</span></dd>
          <dt>{{ r.inspector }}</dt><dd>{{ x.inspectorName }}</dd>
          @if (x.description) { <dt>{{ r.description }}</dt><dd>{{ x.description }}</dd> }
          <dt>{{ r.result }}</dt><dd><strong>{{ result(x.result) }}</strong></dd>
          <dt>{{ r.state }}</dt><dd>{{ stateText(x.state) }}</dd>
          <dt>{{ r.workOrder }}</dt><dd><a [routerLink]="['/work-orders', workOrderId()]" [attr.aria-label]="openWo()">{{ number() || r.workOrder }}</a></dd>
        </dl>
        <h2>{{ r.readings }}</h2>
        @if (x.readings?.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ r.readings }}</caption>
            <thead><tr><th scope="col">{{ r.colReading }}</th><th scope="col">{{ r.colValue }}</th><th scope="col">{{ r.colUnit }}</th><th scope="col">{{ r.colRange }}</th><th scope="col">{{ r.colIn }}</th></tr></thead>
            <tbody>@for (g of x.readings ?? []; track $index) {
              <tr><td>{{ g.label }}</td><td>{{ value(g) }}</td><td>{{ g.unit ?? c.dash }}</td><td>{{ range(g) }}</td>
                <td>@if (g.inTolerance === false) { <span class="ww-chip ww-chip--warning">{{ r.outside }}</span> } @else if (g.inTolerance === true) { {{ c.yes }} } @else { {{ c.dash }} }</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ r.noReadings }}</p> }
        <p class="ww-hint">{{ zoneText }}</p>
        <div class="ww-formfoot ww-chk-noprint"><button type="button" class="ww-btn" (click)="print()">{{ r.print }}</button></div>
      </div>
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ c.loading }}</div></div>
    }
  `,
})
export class InspectionRecordPage implements OnInit {
  readonly r = chk.record;
  readonly c = chk.common;
  readonly wo = chk.list.crumbWo;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  readonly workOrderId = signal('');
  readonly recordId = signal('');
  readonly number = signal('');
  readonly zone = signal(browserZone());
  readonly rec = signal<InspectionRecordView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  zoneText = '';

  result = (code: string) => inspectionResultLabel(code);
  stateText = (s: string | null | undefined) => (s ? (this.r.states[s] ?? s) : this.r.states['recorded']);
  time = (iso: string | null | undefined) => zonedTime(iso, this.zone());
  recordedText = (x: InspectionRecordView) => (x.recordedAt ? fmt(this.r.recordedNote, { time: this.time(x.recordedAt) }) : this.c.dash);
  equipmentNote = () => this.r.equipmentNote;
  openWo = () => fmt(this.r.openWo, { number: this.number() });

  ngOnInit(): void {
    // the work order id is a param of the parent route (/work-orders/:id/inspection), the record id of this one
    const parent = this.route.parent;
    this.workOrderId.set(parent?.snapshot.paramMap.get('id') ?? '');
    const sub = this.route.paramMap.subscribe((p) => {
      this.recordId.set(p.get('recordId') ?? '');
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.rec.set(null);
    const id = this.workOrderId();
    try {
      const [rec, order] = await Promise.all([
        this.api.get<InspectionRecordView>(`/work-orders/${id}/inspection-records/${this.recordId()}`),
        this.api.get<{ number: string; siteTimeZone?: string }>(`/work-orders/${id}`).catch(() => null),
      ]);
      this.number.set(rec.workOrderNumber ?? order?.number ?? '');
      this.zone.set(rec.siteTimeZone || order?.siteTimeZone || browserZone());
      this.zoneText = fmt(this.c.zone, { zone: this.zone() });
      this.rec.set(rec);
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  /** The reading exactly as typed (value_text); the number only when no text was kept. */
  value(g: Reading): string {
    if (g.valueText !== null && g.valueText !== undefined && g.valueText !== '') return g.valueText;
    return g.valueNumber === null || g.valueNumber === undefined ? this.c.dash : String(g.valueNumber);
  }

  range(g: Reading): string {
    const min = g.toleranceMin;
    const max = g.toleranceMax;
    const has = (n: number | null | undefined) => n !== null && n !== undefined;
    if (has(min) && has(max)) return fmt(this.r.range, { min, max });
    if (has(min)) return fmt(this.r.rangeMin, { min });
    if (has(max)) return fmt(this.r.rangeMax, { max });
    return this.c.dash;
  }

  print(): void {
    window.print();
  }
}
