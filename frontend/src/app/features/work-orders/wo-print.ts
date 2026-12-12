import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { tec } from '../../core/strings/technician';
import { wo } from '../../core/strings/work-orders';
import { w6b } from '../../core/strings/work-orders-r6b';
import { StateBanner } from '../../shell/ui';
import { OrderSteps } from '../checklists/models';
import { CommentView } from '../comments/models-r5b';
import { WorkOrderView, levelText, siteTime, statusText } from './models';
import { ExecuteView, SignatureView } from './models-r4b';
import { itemsOf } from './models-r5a';
import { CloseoutView, CostView, costOf, costRows, findingText } from './models-r6a';
import { w5 } from '../../core/strings/work-orders-r5a';
import { w7 } from '../../core/strings/work-orders-r7a';
import { NOT_TRACKED, PartLine, TimeEntryView, costText, timeViewOf } from './models-r5a';
import { printMark, woDeepLink } from './models-r7a';
import { WoQr } from './wo-qr';
import { ADDENDA_HEADING, AddendumView, COMMENTS_AFTER_CLOSING, COMMENT_LABEL, addendumLine } from './models-r6b';

const w5p = w5.parts;

type PrintSignature = SignatureView & { state?: string | null; supersededAt?: string | null };

/**
 * scr-wom-print (/work-orders/:id/print; Closeout spec 9.2 rule 10; contract F112; WOM-64 AC4): a black and white sheet whose controls
 * do not print. On a Closed order the sealed record is one block (data-ww-sealed: the record, the procedure revision acknowledged, the
 * closeout, the signature record with each meaning, and the frozen cost with work_orders.view_costs); the addenda follow under
 * "Addenda", each labelled "Addendum", and the comments added after closing under "Comments after closing - not a correction", each
 * labelled "Comment (not an addendum)". Neither is inside the sealed block. An order that is not Closed prints its working sheet.
 */
@Component({
  selector: 'ww-wo-print',
  imports: [RouterLink, StateBanner, WoQr],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0;max-width:900px}
    h1,h2,h3,p,li,dd,td{overflow-wrap:anywhere}
    .ww-pr-list{list-style:none;margin:0;padding:0}
    .ww-pr-list>li{border-top:1px solid var(--ww-border);padding:var(--ww-s2) 0}
    .ww-pr-list>li:first-child{border-top:0}
    .ww-pr-label{font-weight:700;margin-right:var(--ww-s1)}
    .ww-pr-sheet section{margin:0 0 var(--ww-s4)}
    .ww-pr-head{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-start;justify-content:space-between}
    .ww-pr-head>div{min-width:0;flex:1 1 180px}
    .ww-pr-head>.ww-pr-qr{flex:0 0 auto;--ww-qr-size:96px;max-width:140px}
    .ww-pr-mark{display:inline-block;border:2px solid currentColor;padding:var(--ww-s1) var(--ww-s2);font-weight:700;margin:0 0 var(--ww-s3)}
    @media print{.ww-noprint{display:none !important}.ww-pr-sheet .ww-card{box-shadow:none;border:1px solid #000}}
  `],
  template: `
    <nav class="ww-crumbs ww-noprint" aria-label="Breadcrumb"><ol><li><a routerLink="/work-orders">{{ wl }}</a></li>
      <li>@if (w(); as v) { <a [routerLink]="['/work-orders', v.id]">{{ v.number }}</a> }</li><li aria-current="page">{{ p.crumb }}</li></ol></nav>
    @if (loadError(); as e) {
      <h1 id="page-h" tabindex="-1">{{ p.loadTitle }}</h1>
      <ww-state [error]="e" [what]="p.what" (retry)="load()" />
    } @else if (w(); as v) {
      <h1 id="page-h" tabindex="-1">{{ v.number }} {{ v.title }}</h1>
      <div class="ww-actions ww-noprint"><button type="button" class="ww-btn ww-btn--primary" (click)="print()">{{ p.print }}</button>
        <a class="ww-btn" [routerLink]="['/work-orders', v.id]">{{ p.back }}</a></div>
      <div class="ww-pr-sheet">
        <!-- R7a F125: an open order prints as a working copy, never mistaken for the sealed record -->
        @if (mark(); as m) { <p class="ww-pr-mark">{{ m }}</p> }
        @if (closed()) {
          <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
            <div><h2>{{ p.sealedTitle }}</h2><p>{{ p.sealedBody }}</p></div></div>
        }
        <section class="ww-card" [attr.data-ww-sealed]="closed() ? '' : null" [attr.aria-label]="closed() ? p.sealedRecord : p.record">
          <div class="ww-pr-head"><div><h2>{{ closed() ? p.sealedRecord : p.record }}</h2></div>
            <div class="ww-pr-qr"><ww-wo-qr [text]="link(v)" [number]="v.number" /><p class="ww-hint">{{ r7.qrHint }}</p></div></div>
          <dl class="ww-kv">
            <dt>{{ p.status }}</dt><dd>{{ statusName(v) }}</dd>
            <dt>{{ p.type }}</dt><dd>{{ v.typeLabel }} ({{ level(v.closeoutLevel) }})</dd>
            <dt>{{ p.priority }}</dt><dd>{{ v.priorityLabel }}</dd>
            <dt>{{ p.assets }}</dt><dd>{{ assets(v) || c.dash }}</dd>
            <dt>{{ p.location }}</dt><dd>{{ v.siteName }} / {{ v.locationPath || v.locationName }}</dd>
            <dt>{{ p.assigned }}</dt><dd>{{ assigned(v) || c.dash }}</dd>
            <dt>{{ p.problem }}</dt><dd>{{ v.description || c.dash }}</dd>
          </dl>
          <h3>{{ p.procedure }}</h3>
          @if (procedures().length) {
            <ul>@for (x of procedures(); track $index) { <li>{{ x }}</li> }</ul>
            <p>{{ ackLine() }}</p>
          } @else { <p>{{ p.procedureNone }}</p> }
          <h3>{{ p.steps }}</h3>
          @if (steps().length) {
            <table class="ww-table"><caption class="ww-sr">{{ p.steps }}</caption>
              <thead><tr><th scope="col">#</th><th scope="col">{{ p.step }}</th><th scope="col">{{ p.result }}</th></tr></thead>
              <tbody>@for (x of steps(); track x.id) { <tr><td>{{ x.sequence }}</td><td>{{ x.label }}</td><td>{{ x.value }}</td></tr> }</tbody></table>
          } @else { <p>{{ p.noSteps }}</p> }
          <h3>{{ r7.time }}</h3>
          @if (timeRows().length) {
            <table class="ww-table"><caption class="ww-sr">{{ r7.time }}</caption>
              <thead><tr><th scope="col">{{ r7.person }}</th><th scope="col">{{ r7.date }}</th><th scope="col">{{ r7.hours }}</th></tr></thead>
              <tbody>@for (t of timeRows(); track t.id) { <tr><td>{{ t.userName || c.dash }}</td><td>{{ entryDate(t) }}</td><td>{{ hoursText(t.hours) }}</td></tr> }</tbody></table>
          } @else { <p>{{ r7.timeNone }}</p> }
          <h3>{{ r7.parts }}</h3>
          @if (partRows().length) {
            <table class="ww-table"><caption class="ww-sr">{{ r7.parts }}</caption>
              <thead><tr><th scope="col">{{ r7.part }}</th><th scope="col">{{ r7.quantity }}</th><th scope="col">{{ r7.availability }}</th><th scope="col">{{ r7.unitCost }}</th>
                <th scope="col">{{ r7.state }}</th></tr></thead>
              <tbody>@for (l of partRows(); track l.id) {
                <tr><td>{{ l.description }}@if (l.itemRef) { ({{ l.itemRef }}) }</td><td>{{ l.quantity }} {{ l.unit ?? '' }}</td><td>{{ notTracked }}</td>
                  <td>{{ l.costText || unitCost(l.unitCostUsd) }}</td><td>{{ partState(l.state) }}</td></tr>
              }</tbody></table>
          } @else { <p>{{ r7.partsNone }}</p> }
          @if (round(); as r) {
            <h3>{{ p.closeout }}</h3>
            <dl class="ww-kv">
              @if (r.finding) { <dt>{{ p.finding }}</dt><dd>{{ finding(r.finding) }}</dd> }
              @if (r.whatWasDone) { <dt>{{ p.whatWasDone }}</dt><dd>{{ r.whatWasDone }}</dd> }
            </dl>
          }
          <h3>{{ p.signatures }}</h3>
          @if (signatures().length) {
            <table class="ww-table"><caption class="ww-sr">{{ p.signatures }}</caption>
              <thead><tr><th scope="col">{{ p.signer }}</th><th scope="col">{{ p.meaning }}</th><th scope="col">{{ p.signedAt }}</th><th scope="col">{{ p.state }}</th></tr></thead>
              <tbody>@for (sg of signatures(); track sg.id) {
                <tr><td>{{ sg.signerName }}</td><td>{{ sg.meaning || c.dash }}</td><td>{{ time(sg.signedAt) }}</td><td>{{ sg.state === 'superseded' ? p.superseded : p.valid }}</td></tr>
              }</tbody></table>
          } @else if (closed()) { <p>{{ p.noSignatures }}</p> } @else { <p>{{ p.signOff }}</p> }
          @if (cost(); as k) {
            <h3>{{ p.cost }}</h3>
            @if (k.frozen) {
              <dl class="ww-kv">@for (row of costRowsOf(k); track row.label) { <dt>{{ row.label }}</dt><dd>{{ row.amount }} @if (row.note) { ({{ row.note }}) }</dd> }</dl>
            } @else { <p>{{ p.costNone }}</p> }
          }
        </section>

        @if (closed() || addenda().length) {
          <section class="ww-card" aria-labelledby="pr-ad-h">
            <h2 id="pr-ad-h">{{ addendaHeading }}</h2>
            @if (addenda().length) {
              <ol class="ww-pr-list">@for (a of addenda(); track a.id) { <li>{{ line(a) }}</li> }</ol>
            } @else { <p>{{ s.addenda.none }}</p> }
          </section>
        }
        @if (closed()) {
          <section class="ww-card" aria-labelledby="pr-cm-h">
            <h2 id="pr-cm-h">{{ commentsHeading }}</h2>
            @if (afterClose().length) {
              <ol class="ww-pr-list">
                @for (m of afterClose(); track m.id) {
                  <li><p><span class="ww-pr-label">{{ commentLabel }}</span> {{ m.authorName || m.author }}, <time [attr.datetime]="m.postedAt">{{ time(m.postedAt) }}</time></p>
                    <p>{{ m.body }}</p></li>
                }
              </ol>
            } @else { <p>{{ s.comments.none }}</p> }
          </section>
        }
        <p class="ww-asof">{{ printedLine() }}</p>
      </div>
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ c.loading }}</div></div>
    }
  `,
})
export class WorkOrderPrintPage implements OnInit {
  readonly s = w6b;
  readonly p = w6b.print;
  readonly c = tec.common;
  readonly wl = wo.list.title;
  readonly r7 = w7.print;
  readonly notTracked = NOT_TRACKED;
  readonly addendaHeading = ADDENDA_HEADING;
  readonly commentsHeading = COMMENTS_AFTER_CLOSING;
  readonly commentLabel = COMMENT_LABEL;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);

  readonly w = signal<ExecuteView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly addenda = signal<AddendumView[]>([]);
  readonly afterClose = signal<CommentView[]>([]);
  readonly signatures = signal<PrintSignature[]>([]);
  readonly steps = signal<{ id: string; sequence: number; label: string; value: string }[]>([]);
  readonly round = signal<{ finding?: string | null; whatWasDone?: string | null } | null>(null);
  readonly cost = signal<CostView | null>(null);
  /** R7a F125: the time entries and part lines, in the words the detail uses ("Not tracked", "Not available"). */
  readonly timeRows = signal<TimeEntryView[]>([]);
  readonly partRows = signal<PartLine[]>([]);
  readonly mark = computed(() => printMark(this.w()?.status ?? 'closed'));
  /** F125: workorders.workorder.printed is written once per open of the print view. */
  private printedSent = false;
  private readonly printedAt = signal(new Date().toISOString());

  readonly closed = computed(() => this.w()?.status === 'closed');
  readonly procedures = computed(() => (this.w()?.safety?.items ?? []).filter((x) => x.documentRevisionLabel || x.documentRevisionId)
    .map((x) => `${x.text}${x.documentRevisionLabel ? ` (${x.documentRevisionLabel})` : ''}`));
  readonly ackLine = computed(() => {
    const sf = this.w()?.safety;
    return sf?.acknowledged ? fmt(this.p.acknowledged, { who: sf.acknowledgedByName ?? '', time: this.time(sf.acknowledgedAt ?? null) }) : this.p.notAcknowledged;
  });
  readonly printedLine = computed(() => fmt(this.p.printed, { time: this.time(this.printedAt()), zone: this.w()?.siteTimeZone ?? '', who: this.session.me()?.user.name ?? '' }));

  statusName = (v: WorkOrderView) => statusText(v.status, v.statusLabel);
  level = (code: string) => levelText(code);
  time = (iso: string | null | undefined) => siteTime(iso ?? null, this.w()?.siteTimeZone ?? 'UTC');
  line = (a: AddendumView) => addendumLine(a);
  finding = (f: string) => findingText(f);
  costRowsOf = (k: CostView) => costRows(k);
  assets = (v: WorkOrderView) => (v.assets ?? []).map((a) => [a.tag, a.name].filter(Boolean).join(' ')).join('; ');
  link = (v: WorkOrderView) => woDeepLink(location.origin, v.qrCode);
  unitCost = (n: number | null | undefined) => costText(n);
  hoursText = (h: number | null | undefined) => (h === null || h === undefined ? this.c.dash : fmt(this.r7.hoursValue, { hours: h }));
  entryDate = (t: TimeEntryView) => this.time(t.occurredAt ?? t.startedAt ?? t.recordedAt ?? null);
  partState = (st: string) => (st === 'used' ? w5p.used : st === 'not_used' ? this.r7.notUsed : w5p.planned);
  assigned = (v: WorkOrderView) => (v.assignees ?? []).map((a) => a.name).join(', ');

  ngOnInit(): void {
    void this.load();
  }

  print(): void {
    window.print();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    const id = this.route.snapshot.paramMap.get('id') ?? '';
    const base = `/work-orders/${id}`;
    try {
      const v = await this.api.get<ExecuteView>(base);
      const closed = v.status === 'closed';
      await Promise.all([
        this.api.get<unknown>(`${base}/addenda`).then((b) => this.addenda.set(itemsOf<AddendumView>(b).sort((x, y) => x.seq - y.seq)), () => this.addenda.set([])),
        this.api.get<unknown>(`${base}/signatures`).then((b) => this.signatures.set(itemsOf<PrintSignature>(b)), () => this.signatures.set([])),
        this.api.get<OrderSteps>(`${base}/steps`).then((st) => this.steps.set((st.groups ?? []).flatMap((g) => g.steps ?? []).map((x) => ({
          id: x.id, sequence: x.sequence, label: x.label,
          value: x.valueText ?? (x.valueNumber !== null && x.valueNumber !== undefined ? `${x.valueNumber}${x.unit ? ' ' + x.unit : ''}` : x.choiceValue ?? x.result ?? ''),
        }))), () => this.steps.set([])),
        this.api.get<CloseoutView>(`${base}/closeout`).then((co) => this.round.set(co.current ?? (co.rounds ?? [])[(co.rounds ?? []).length - 1] ?? null), () => this.round.set(null)),
        closed ? this.api.get<unknown>(`${base}/comments`).then((b) => {
          const items = Array.isArray(b) ? b : ((b as { items?: unknown[] } | null)?.items ?? []);
          this.afterClose.set((items as CommentView[]).filter((m) => m.afterSeal === true && m.status !== 'hidden'));
        }, () => this.afterClose.set([])) : Promise.resolve(this.afterClose.set([])),
        this.api.get<unknown>(`${base}/time`).then((b) => this.timeRows.set(timeViewOf(b).entries), () => this.timeRows.set([])),
        this.api.get<unknown>(`${base}/part-lines`).then((b) => this.partRows.set(itemsOf<PartLine>(b)), () => this.partRows.set([])),
        this.session.can('work_orders.view_costs') ? this.api.get<unknown>(`${base}/cost`).then((b) => this.cost.set(costOf(b)), () => this.cost.set(null)) : Promise.resolve(),
      ]);
      this.printedAt.set(new Date().toISOString());
      this.w.set(v);
      if (!this.printedSent) {
        this.printedSent = true;
        this.api.post(`${base}/printed`, {}).catch(() => undefined); // the print view's audit event (F125); the sheet shows either way
      }
      setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }
}
