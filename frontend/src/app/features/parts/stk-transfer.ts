import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { WoDialog } from '../work-orders/dialog';
import { PartPick } from './part-pick';
import { INVENTORY_FORMS, ListValue, LocationView, OpAttempt, decimal, fieldErrors, inventoryLists, itemsOf, messageOf, qty } from './parts-models';
import { PickedPart, TransferView, receiveState } from './parts-r2-models';
import { prt } from './parts-strings';
import { prt2 } from './parts-r2-strings';
import { MatDialog } from '@angular/material/dialog';
import { withWarningReason } from './part-check-warning';

interface LineRow { key: string; lineId: string | null; partId: string; partLabel: string; fromBinId: string; toBinId: string; quantity: string }
interface ReceiveRow { lineId: string; label: string; unit: string; shipped: number; received: string; reason: string }

let seq = 0;
const nextKey = () => `tl${++seq}`;

/**
 * scr-stk-transfer-form (/parts/stock/transfers/new and /parts/stock/transfers/:id; INV-13, INV-10, INV-11; Functional Spec Inventory v1 section 10).
 * Draft (form stk-transfer: From storeroom, To storeroom, Reference, Note and the lines Part / From bin / To bin / Quantity; Save draft, Ship
 * transfer), In transit (Receive at destination: the receive dialog stk-transfer-receive with the received quantity per line and a shortfall
 * reason; Cancel transfer: stk-transfer-cancel with a reason), Received and Cancelled (read only). The actions come from the server
 * (allowedActions); Receive is disabled with "Needs transfer permission at the destination site" (or the server's reason) unless the caller
 * holds inventory.transfer at the destination (and at the source across sites): the server decides per site. Ship, receive and cancel carry
 * X-Client-Operation-Id.
 */
@Component({
  selector: 'ww-stk-transfer',
  imports: [RouterLink, StateBanner, WoDialog, PartPick],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .stk-tr{min-width:0;max-width:100%}
    .stk-tr .ww-input,.stk-tr .ww-select,.stk-tr .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    .stk-row{display:flex;flex-wrap:wrap;gap:var(--ww-s3)}.stk-row > .ww-field{flex:1 1 200px;min-width:0}
    .stk-line{border:1px solid var(--ww-border);border-radius:8px;padding:var(--ww-s3);margin:0 0 var(--ww-s3);min-width:0}
    .stk-line legend{font-weight:600}
    .stk-line .stk-row > .ww-field{flex:1 1 160px}
    .stk-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:360px}
    .stk-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start;margin-top:var(--ww-s3)}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/parts">{{ pc.parts }}</a></li><li><a routerLink="/parts/stock/transfers">{{ tl.title }}</a></li>
      <li aria-current="page">{{ v()?.number ?? t.titleNew }}</li></ol></nav>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ t.notFound }}</h1><p class="ww-sub">{{ t.notFoundBody }}</p></div></div> }
      @else { <ww-state [error]="e" [what]="t.what" (retry)="load()" /> }
    } @else if (ready()) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ v() ? fmtText(t.title, { number: v()!.number }) : t.titleNew }}</h1>
        <p class="ww-sub">{{ t.intro }}</p>
        @if (v(); as tv) { <p class="ww-sub">{{ fmtText(t.state, { state: tl.states[tv.state] ?? tv.state }) }} @if (tv.aged) { <span class="ww-chip ww-chip--warning">{{ t.agedChip }}</span> }</p> }</div></div>
      @if (v()?.state === 'in_transit') { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><p>{{ t.inTransit }}</p></div> }
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ failTitle() }}</h2><p>{{ f }}</p></div></div> }

      @if (editable()) {
        <form class="ww-form stk-tr" [attr.data-ww-form]="f.transfer" [attr.aria-label]="t.formLabel" (submit)="$event.preventDefault(); save(false)" novalidate>
          @let e = errs();
          <div class="stk-row">
            <div class="ww-field" [class.is-invalid]="!!e['fromStoreroomId']"><label for="tr-from">{{ t.fromRoom }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="tr-from" name="fromStoreroomId" (change)="setRoom('from', $any($event.target).value)"
                [attr.aria-invalid]="e['fromStoreroomId'] ? 'true' : null" [attr.aria-describedby]="e['fromStoreroomId'] ? 'tr-from-e' : null">
                <option value="" [selected]="!from()">{{ t.chooseRoom }}</option>
                @for (r of rooms(); track r.id) { <option [value]="r.id" [selected]="from() === r.id">{{ roomLabel(r) }}</option> }
              </select>
              @if (e['fromStoreroomId']) { <span class="ww-error" id="tr-from-e">{{ e['fromStoreroomId'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!e['toStoreroomId']"><label for="tr-to">{{ t.toRoom }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="tr-to" name="toStoreroomId" (change)="setRoom('to', $any($event.target).value)"
                [attr.aria-invalid]="e['toStoreroomId'] ? 'true' : null" [attr.aria-describedby]="e['toStoreroomId'] ? 'tr-to-e' : null">
                <option value="" [selected]="!to()">{{ t.chooseRoom }}</option>
                @for (r of rooms(); track r.id) { <option [value]="r.id" [selected]="to() === r.id">{{ roomLabel(r) }}</option> }
              </select>
              @if (e['toStoreroomId']) { <span class="ww-error" id="tr-to-e">{{ e['toStoreroomId'] }}</span> }</div>
          </div>
          <div class="stk-row">
            <div class="ww-field"><label for="tr-ref">{{ t.reference }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="tr-ref" name="reference" maxlength="120" [value]="reference()" (input)="reference.set($any($event.target).value)"></div>
            <div class="ww-field"><label for="tr-note">{{ t.note }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="tr-note" name="note" maxlength="500" [value]="note()" (input)="note.set($any($event.target).value)"></div>
          </div>
          <h2>{{ t.linesTitle }}</h2>
          @for (l of lines(); track l.key; let i = $index) {
            <fieldset class="stk-line"><legend>{{ fmtText(t.line, { n: i + 1 }) }}</legend>
              @if (l.partId && l.lineId) { <p><span class="ww-hint">{{ t.part }}:</span> {{ l.partLabel }}</p> }
              @else { <ww-part-pick [inputId]="'tr-part-' + l.key" [label]="t.part" [required]="true" [error]="e[l.key + '.partId'] ?? null" (chosen)="pickPart(l.key, $event)" /> }
              <div class="stk-row">
                <div class="ww-field" [class.is-invalid]="!!e[l.key + '.fromBinId']"><label [for]="'tr-fb-' + l.key">{{ t.fromBin }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" [id]="'tr-fb-' + l.key" name="fromBinId" (change)="setLine(l.key, 'fromBinId', $any($event.target).value)"
                    [attr.aria-invalid]="e[l.key + '.fromBinId'] ? 'true' : null" [attr.aria-describedby]="e[l.key + '.fromBinId'] ? 'tr-fb-e-' + l.key : null">
                    <option value="" [selected]="!l.fromBinId">{{ t.chooseBin }}</option>
                    @for (b of binsOf(from()); track b.id) { <option [value]="b.id" [selected]="l.fromBinId === b.id">{{ b.code }}</option> }
                  </select>
                  @if (e[l.key + '.fromBinId']) { <span class="ww-error" [id]="'tr-fb-e-' + l.key">{{ e[l.key + '.fromBinId'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="!!e[l.key + '.toBinId']"><label [for]="'tr-tb-' + l.key">{{ t.toBin }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" [id]="'tr-tb-' + l.key" name="toBinId" (change)="setLine(l.key, 'toBinId', $any($event.target).value)"
                    [attr.aria-invalid]="e[l.key + '.toBinId'] ? 'true' : null" [attr.aria-describedby]="e[l.key + '.toBinId'] ? 'tr-tb-e-' + l.key : null">
                    <option value="" [selected]="!l.toBinId">{{ t.chooseBin }}</option>
                    @for (b of binsOf(to()); track b.id) { <option [value]="b.id" [selected]="l.toBinId === b.id">{{ b.code }}</option> }
                  </select>
                  @if (e[l.key + '.toBinId']) { <span class="ww-error" [id]="'tr-tb-e-' + l.key">{{ e[l.key + '.toBinId'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="!!e[l.key + '.quantity']"><label [for]="'tr-q-' + l.key">{{ t.quantity }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input ww-num" [id]="'tr-q-' + l.key" name="quantity" inputmode="decimal" [value]="l.quantity" (input)="setLine(l.key, 'quantity', $any($event.target).value)"
                    [attr.aria-invalid]="e[l.key + '.quantity'] ? 'true' : null" [attr.aria-describedby]="e[l.key + '.quantity'] ? 'tr-q-e-' + l.key : null">
                  @if (e[l.key + '.quantity']) { <span class="ww-error" [id]="'tr-q-e-' + l.key">{{ e[l.key + '.quantity'] }}</span> }</div>
              </div>
              <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(t.removeLineName, { n: i + 1 })" (click)="removeLine(l.key)">{{ t.removeLine }}</button>
            </fieldset>
          }
          @if (e['lines']) { <p class="ww-error" role="alert">{{ e['lines'] }}</p> }
          <button type="button" class="ww-btn" id="tr-add-line" (click)="addLine()">{{ t.addLine }}</button>
          <div class="stk-acts">
            <button type="submit" class="ww-btn" [disabled]="busy()">{{ t.save }}</button>
            @if (!v() || v()!.allowedActions.includes('ship')) { <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="save(true)">{{ t.ship }}</button> }
            @if (v()?.allowedActions?.includes('cancel')) { <button type="button" class="ww-btn ww-btn--danger" [disabled]="busy()" (click)="openCancel()">{{ t.cancel }}</button> }
          </div>
        </form>
      } @else if (v(); as tv) {
        <dl class="stk-row"><div><dt class="ww-hint">{{ t.fromRoom }}</dt><dd class="ww-mono">{{ tv.fromStoreroomCode }}</dd></div><div><dt class="ww-hint">{{ t.toRoom }}</dt><dd class="ww-mono">{{ tv.toStoreroomCode }}</dd></div>
          @if (tv.reference) { <div><dt class="ww-hint">{{ t.reference }}</dt><dd>{{ tv.reference }}</dd></div> }
          @if (tv.note) { <div><dt class="ww-hint">{{ t.note }}</dt><dd>{{ tv.note }}</dd></div> }</dl>
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ t.caption }}</caption>
          <thead><tr><th scope="col">{{ t.part }}</th><th scope="col">{{ t.fromBin }}</th><th scope="col">{{ t.toBin }}</th><th scope="col" class="ww-r">{{ t.shippedCol }}</th>
            <th scope="col" class="ww-r">{{ t.receivedCol }}</th><th scope="col" class="ww-r">{{ t.shortfallCol }}</th></tr></thead>
          <tbody>@for (l of tv.lines; track l.id) {
            <tr><td><a class="ww-rec ww-mono" [routerLink]="['/parts', l.partId]">{{ l.partNumber }}</a> {{ l.description }}</td><td class="ww-mono">{{ l.fromBinCode }}</td><td class="ww-mono">{{ l.toBinCode }}</td>
              <td class="ww-r ww-num">{{ q(l.quantityShipped) }} {{ l.unitCode }}</td><td class="ww-r ww-num">{{ l.quantityReceived === null ? c.dash : q(l.quantityReceived) }}</td>
              <td class="ww-r">{{ l.shortfall ? q(l.shortfall) + (l.shortfallReason ? ' (' + l.shortfallReason + ')' : '') : c.dash }}</td></tr>
          }</tbody></table></div>
        <div class="stk-acts">
          @let rs = receive();
          @if (rs.show) {
            <div><button type="button" class="ww-btn ww-btn--primary" [disabled]="!rs.enabled || busy()" [attr.aria-describedby]="rs.why ? 'tr-rcv-why' : null" (click)="openReceive()">{{ t.receive }}</button>
              @if (rs.why) { <p class="stk-why" id="tr-rcv-why">{{ rs.why }}</p> }</div>
          }
          @if (tv.allowedActions.includes('cancel')) { <div><button type="button" class="ww-btn ww-btn--danger" [disabled]="busy()" (click)="openCancel()">{{ t.cancel }}</button></div> }
          <div><a class="ww-btn" routerLink="/parts/stock/transfers">{{ t.back }}</a></div>
        </div>
      }

      @if (receiving()) {
        <ww-wo-dialog [heading]="fmtText(t.receiveTitle, { number: v()?.number ?? '' })" [intro]="t.receiveIntro" (dismissed)="closeDlg(f.transferReceive)">
          <form class="ww-form stk-tr" [attr.data-ww-form]="f.transferReceive" (submit)="$event.preventDefault(); doReceive()" novalidate>
            @if (dlgFailure(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ t.receiveFailed }}</h2><p>{{ m }}</p></div></div> }
            @let re = errs();
            @for (r of rcv(); track r.lineId) {
              <fieldset class="stk-line"><legend>{{ fmtText(t.receivedLine, { part: r.label, q: q(r.shipped) }) }}</legend>
                <div class="ww-field" [class.is-invalid]="!!re[r.lineId + '.received']"><label [for]="'tr-rq-' + r.lineId">{{ fmtText(t.received, { unit: r.unit }) }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input ww-num" [id]="'tr-rq-' + r.lineId" name="quantityReceived" inputmode="decimal" [value]="r.received" (input)="setRcv(r.lineId, 'received', $any($event.target).value)"
                    [attr.aria-invalid]="re[r.lineId + '.received'] ? 'true' : null" [attr.aria-describedby]="re[r.lineId + '.received'] ? 'tr-rq-e-' + r.lineId : null">
                  @if (re[r.lineId + '.received']) { <span class="ww-error" [id]="'tr-rq-e-' + r.lineId">{{ re[r.lineId + '.received'] }}</span> }</div>
                @if (isShort(r)) {
                  <div class="ww-field" [class.is-invalid]="!!re[r.lineId + '.reason']"><label [for]="'tr-rr-' + r.lineId">{{ t.shortfallReason }} <span class="ww-req">{{ c.req }}</span></label>
                    <select class="ww-select" [id]="'tr-rr-' + r.lineId" name="shortfallReasonCodeId" (change)="setRcv(r.lineId, 'reason', $any($event.target).value)"
                      [attr.aria-invalid]="re[r.lineId + '.reason'] ? 'true' : null" [attr.aria-describedby]="re[r.lineId + '.reason'] ? 'tr-rr-e-' + r.lineId : null">
                      <option value="" [selected]="!r.reason">{{ t.chooseReason }}</option>
                      @for (x of reasons(); track x.id) { <option [value]="x.id" [selected]="r.reason === x.id">{{ x.label }}</option> }
                    </select>
                    @if (re[r.lineId + '.reason']) { <span class="ww-error" [id]="'tr-rr-e-' + r.lineId">{{ re[r.lineId + '.reason'] }}</span> }</div>
                }
              </fieldset>
            }
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="closeDlg(f.transferReceive)">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ t.receiveSave }}</button></div>
          </form>
        </ww-wo-dialog>
      }

      @if (cancelling()) {
        <ww-wo-dialog [heading]="fmtText(t.cancelTitle, { number: v()?.number ?? '' })" [intro]="t.cancelIntro" (dismissed)="closeDlg(f.transferCancel)">
          <form class="ww-form stk-tr" [attr.data-ww-form]="f.transferCancel" (submit)="$event.preventDefault(); doCancel()" novalidate>
            @if (dlgFailure(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ t.cancelFailed }}</h2><p>{{ m }}</p></div></div> }
            <div class="ww-field" [class.is-invalid]="!!errs()['reason']"><label for="tr-cr">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="tr-cr" name="reason" rows="3" maxlength="520" [value]="cancelReason()" (input)="cancelReason.set($any($event.target).value)"
                [attr.aria-invalid]="errs()['reason'] ? 'true' : null" [attr.aria-describedby]="errs()['reason'] ? 'tr-cr-e' : null"></textarea>
              @if (errs()['reason']) { <span class="ww-error" id="tr-cr-e">{{ errs()['reason'] }}</span> }</div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="closeDlg(f.transferCancel)">{{ t.keep }}</button>
              <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ t.cancelSave }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
  `,
})
export class StkTransfer implements OnInit {
  readonly t = prt2.transfer;
  readonly tl = prt2.transfers;
  readonly c = prt2.common;
  readonly pc = prt.common;
  readonly f = INVENTORY_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly pcDialog = inject(MatDialog); // Run 9 R6 (PEN-46): the part check warning dialog
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly router = inject(Router);
  private readonly title = inject(Title);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id');
  readonly canTransfer = this.session.can('inventory.transfer');
  private readonly attempt = new OpAttempt();

  readonly v = signal<TransferView | null>(null);
  readonly ready = signal(false);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly failTitle = signal<string>(prt2.transfer.failed);
  readonly busy = signal(false);
  readonly errs = signal<Record<string, string>>({});
  readonly rooms = signal<LocationView[]>([]);
  readonly bins = signal<Record<string, LocationView[]>>({});
  readonly reasons = signal<ListValue[]>([]);
  readonly from = signal('');
  readonly to = signal('');
  readonly reference = signal('');
  readonly note = signal('');
  readonly lines = signal<LineRow[]>([]);
  readonly receiving = signal(false);
  readonly cancelling = signal(false);
  readonly dlgFailure = signal<string | null>(null);
  readonly rcv = signal<ReceiveRow[]>([]);
  readonly cancelReason = signal('');

  readonly editable = computed(() => {
    const tv = this.v();
    return tv ? tv.state === 'draft' && tv.allowedActions.includes('edit') : this.canTransfer;
  });
  readonly receive = computed(() => {
    const tv = this.v();
    return tv ? receiveState(tv, this.canTransfer, this.t.receiveWhy) : { show: false, enabled: false, why: null };
  });

  ngOnInit(): void {
    this.title.setTitle(this.t.pageTitle);
    void this.api.get<unknown>('/inventory/locations', { kind: 'storeroom' }).then((b) => this.rooms.set(itemsOf<LocationView>(b).filter((r) => r.kind === 'storeroom' && r.status === 'active')), () => undefined);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    if (!this.id) {
      this.lines.set([this.blank()]);
      this.ready.set(true);
      return;
    }
    try {
      this.show(await this.api.get<TransferView>(`/inventory/transfers/${this.id}`));
      this.ready.set(true);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  private show(tv: TransferView): void {
    this.v.set(tv);
    this.from.set(tv.fromStoreroomId);
    this.to.set(tv.toStoreroomId);
    this.reference.set(tv.reference ?? '');
    this.note.set(tv.note ?? '');
    this.lines.set(tv.lines.map((l) => ({ key: nextKey(), lineId: l.id, partId: l.partId, partLabel: `${l.partNumber} ${l.description}`, fromBinId: l.fromBinId, toBinId: l.toBinId,
      quantity: String(l.quantityShipped) })));
    void this.loadBins(tv.fromStoreroomId);
    void this.loadBins(tv.toStoreroomId);
  }

  private blank(): LineRow {
    return { key: nextKey(), lineId: null, partId: '', partLabel: '', fromBinId: '', toBinId: '', quantity: '' };
  }

  private async loadBins(roomId: string): Promise<void> {
    if (!roomId || this.bins()[roomId]) return;
    try {
      const rows = itemsOf<LocationView>(await this.api.get<unknown>('/inventory/locations', { kind: 'bin', parentId: roomId }));
      this.bins.set({ ...this.bins(), [roomId]: rows.filter((b) => b.kind === 'bin' && b.status === 'active') });
    } catch {
      this.bins.set({ ...this.bins(), [roomId]: [] });
    }
  }

  binsOf = (roomId: string) => this.bins()[roomId] ?? [];
  roomLabel = (r: LocationView) => `${r.code}${r.name ? ' ' + r.name : ''}`;

  setRoom(which: 'from' | 'to', id: string): void {
    (which === 'from' ? this.from : this.to).set(id);
    const k = which === 'from' ? 'fromBinId' : 'toBinId';
    this.lines.set(this.lines().map((l) => ({ ...l, [k]: '' })));
    void this.loadBins(id);
  }

  addLine(): void {
    const l = this.blank();
    this.lines.set([...this.lines(), l]);
    setTimeout(() => document.getElementById(`tr-part-${l.key}`)?.focus());
  }

  removeLine(key: string): void {
    this.lines.set(this.lines().filter((l) => l.key !== key));
    setTimeout(() => document.getElementById('tr-add-line')?.focus());
  }

  pickPart(key: string, p: PickedPart | null): void {
    this.lines.set(this.lines().map((l) => (l.key === key ? { ...l, partId: p?.id ?? '', partLabel: p ? `${p.partNumber} ${p.description}` : '' } : l)));
  }

  setLine(key: string, field: 'fromBinId' | 'toBinId' | 'quantity', value: string): void {
    this.lines.set(this.lines().map((l) => (l.key === key ? { ...l, [field]: value } : l)));
  }

  private validate(): Record<string, string> {
    const e: Record<string, string> = {};
    if (!this.from()) e['fromStoreroomId'] = this.t.roomRequired;
    if (!this.to()) e['toStoreroomId'] = this.t.roomRequired;
    if (!this.lines().length) e['lines'] = this.t.noLines;
    for (const l of this.lines()) {
      if (!l.partId) e[`${l.key}.partId`] = this.t.partRequired;
      if (!l.fromBinId) e[`${l.key}.fromBinId`] = this.t.binRequired;
      if (!l.toBinId) e[`${l.key}.toBinId`] = this.t.binRequired;
      if (l.fromBinId && l.fromBinId === l.toBinId) e[`${l.key}.toBinId`] = this.t.sameBin;
      const n = decimal(l.quantity);
      if (n === null || n === 'bad' || n <= 0) e[`${l.key}.quantity`] = this.t.quantityBad;
    }
    return e;
  }

  /** Save draft (POST create or PUT edit); with ship, the saved draft is then shipped. */
  async save(ship: boolean): Promise<void> {
    if (this.busy()) return;
    const e = this.validate();
    this.errs.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => (document.querySelector(`form[data-ww-form="${this.f.transfer}"] [aria-invalid="true"]`) as HTMLElement | null)?.focus());
      return;
    }
    const body = {
      fromStoreroomId: this.from(), toStoreroomId: this.to(), reference: this.reference().trim() || null, note: this.note().trim() || null,
      lines: this.lines().map((l) => ({ lineId: l.lineId, partId: l.partId, fromBinId: l.fromBinId, toBinId: l.toBinId, quantity: decimal(l.quantity) as number })),
      rowVersion: this.v()?.rowVersion ?? null,
    };
    this.busy.set(true);
    this.failure.set(null);
    this.failTitle.set(this.t.failed);
    let saved: TransferView | null = null;
    try {
      const cur = this.v();
      saved = cur ? await this.api.put<TransferView>(`/inventory/transfers/${cur.id}`, body) : await this.api.post<TransferView>('/inventory/transfers', body);
      this.dirty.clear(this.f.transfer);
      if (!ship) this.toast.show(fmt(this.t.saved, { number: saved.number }));
      this.show(saved);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrors(x);
      if (Object.keys(fe).length) this.errs.set(fe);
      this.failure.set(x.status === 412 ? prt.form.conflict : messageOf(x, this.t.failed));
      this.busy.set(false);
      return;
    }
    if (ship) {
      try {
        const res = await this.op.post<TransferView>(`/inventory/transfers/${saved.id}/ship`, {}, this.attempt.op({ ship: saved.id }));
        this.attempt.done();
        this.toast.show(fmt(this.t.shippedDone, { number: saved.number }));
        if (res && typeof res === 'object' && 'state' in res) this.show(res);
        else await this.reload(saved.id);
      } catch (x) {
        if (!(x instanceof ApiError)) throw x;
        this.attempt.done(x);
        this.failTitle.set(this.t.shipFailed);
        this.failure.set(messageOf(x, this.t.shipFailed));
      }
    }
    this.busy.set(false);
    if (!this.id) void this.router.navigate(['/parts/stock/transfers', saved.id], { replaceUrl: true });
  }

  private async reload(id: string): Promise<void> {
    try {
      this.show(await this.api.get<TransferView>(`/inventory/transfers/${id}`));
    } catch {
      /* the page keeps the last answer */
    }
  }

  openReceive(): void {
    const tv = this.v();
    if (!tv || !this.receive().enabled) return;
    this.errs.set({});
    this.dlgFailure.set(null);
    this.rcv.set(tv.lines.map((l) => ({ lineId: l.id, label: l.partNumber, unit: l.unitCode, shipped: l.quantityShipped, received: String(l.quantityShipped), reason: '' })));
    if (!this.reasons().length) void inventoryLists(this.api).then((ls) => this.reasons.set(ls.reasons));
    this.receiving.set(true);
  }

  setRcv(lineId: string, field: 'received' | 'reason', value: string): void {
    this.rcv.set(this.rcv().map((r) => (r.lineId === lineId ? { ...r, [field]: value } : r)));
  }

  isShort = (r: ReceiveRow) => {
    const n = decimal(r.received);
    return typeof n === 'number' && n < r.shipped;
  };

  async doReceive(): Promise<void> {
    const tv = this.v();
    if (!tv || this.busy()) return;
    const e: Record<string, string> = {};
    for (const r of this.rcv()) {
      const n = decimal(r.received);
      if (n === null || n === 'bad' || n < 0 || n > r.shipped) e[`${r.lineId}.received`] = this.t.receivedBad;
      else if (n < r.shipped && !r.reason) e[`${r.lineId}.reason`] = this.t.shortfallRequired;
    }
    this.errs.set(e);
    if (Object.keys(e).length) return;
    const body = { lines: this.rcv().map((r) => ({ lineId: r.lineId, quantityReceived: decimal(r.received) as number, shortfallReasonCodeId: this.isShort(r) ? r.reason : null })) };
    await this.dialogWrite(`/inventory/transfers/${tv.id}/receive`, body, this.f.transferReceive, this.t.receiveFailed, fmt(this.t.receivedDone, { number: tv.number }));
  }

  openCancel(): void {
    this.errs.set({});
    this.dlgFailure.set(null);
    this.cancelReason.set('');
    this.cancelling.set(true);
  }

  async doCancel(): Promise<void> {
    const tv = this.v();
    if (!tv || this.busy()) return;
    const reason = this.cancelReason().trim();
    if (reason.length < 3 || reason.length > 500) {
      this.errs.set({ reason: this.c.reasonRequired });
      return;
    }
    await this.dialogWrite(`/inventory/transfers/${tv.id}/cancel`, { reason }, this.f.transferCancel, this.t.cancelFailed, fmt(this.t.cancelledDone, { number: tv.number }));
  }

  private async dialogWrite(url: string, body: unknown, key: string, failed: string, done: string): Promise<void> {
    this.busy.set(true);
    this.dlgFailure.set(null);
    try {
      // Run 9 R6 (PEN-46): a transfer receipt into food-contact storage may warn (warning_reason_required); the reason is asked and sent again
      const res = await withWarningReason(this.pcDialog, (warningReason) => {
        const b = warningReason ? { ...(body as object), warningReason } : body;
        return this.op.post<TransferView>(url, b, this.attempt.op({ url, body: b }));
      });
      this.attempt.done();
      this.closeDlg(key);
      this.toast.show(done);
      if (res && typeof res === 'object' && 'state' in res) this.show(res);
      else await this.reload(this.v()!.id);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.dlgFailure.set(messageOf(x, failed));
    } finally {
      this.busy.set(false);
    }
  }

  closeDlg(key: string): void {
    this.dirty.clear(key);
    this.receiving.set(false);
    this.cancelling.set(false);
  }

  q = (n: number) => qty(n);
  fmtText = (s: string, v: Record<string, string | number | null | undefined>) => fmt(s, v);
}
