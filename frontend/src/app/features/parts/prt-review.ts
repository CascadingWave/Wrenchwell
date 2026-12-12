import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { WoDialog } from '../work-orders/dialog';
import { PartPick } from './part-pick';
import { INVENTORY_FORMS, OpAttempt, UnitView, fieldErrors, itemsOf, messageOf, qty } from './parts-models';
import { PickedPart, ReviewRow } from './parts-r2-models';
import { prt } from './parts-strings';
import { prt2 } from './parts-r2-strings';

type Tab = 'open' | 'decided';
type Ask = { kind: 'link' | 'create' | 'dismiss'; row: ReviewRow };

/**
 * scr-prt-review (/parts/review; INV-17, WOM-22; Functional Spec Inventory v1 section 5.7; Addendum D12, A1): the work order lines typed
 * without a catalogue part. Tabs Open and Decided (GET /inventory/review?state=). Per open line: Link to part (prt-review-link, the part
 * typeahead), Create part (prt-review-create, a small part form, then linked) and Dismiss (prt-review-dismiss, a reason is required). A line
 * on a safety-critical asset carries the chip "Critical asset"; the server refuses its decision by the person who entered it
 * (409 approval_by_requester, shown verbatim). Linking posts no issue. Every decision carries X-Client-Operation-Id.
 */
@Component({
  selector: 'ww-prt-review',
  imports: [RouterLink, StateBanner, WoDialog, PartPick],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .prt-tabs{display:flex;flex-wrap:wrap;border-bottom:1px solid var(--ww-border);margin:var(--ww-s4) 0}
    .prt-tabs button{background:none;border:0;border-bottom:3px solid transparent;min-height:44px;padding:0 var(--ww-s4);font:inherit;color:var(--ww-ink);cursor:pointer}
    .prt-tabs button[aria-selected="true"]{border-bottom-color:var(--ww-brand-dark);font-weight:600;color:var(--ww-brand-dark)}
    .prt-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}
    .prt-dlg{min-width:0;max-width:100%}
    .prt-dlg .ww-input,.prt-dlg .ww-select,.prt-dlg .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/parts">{{ s.crumb }}</a></li><li aria-current="page">{{ r.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ r.title }}</h1><p class="ww-sub">{{ r.intro }}</p></div></div>
    <div class="prt-tabs" role="tablist" [attr.aria-label]="r.title">
      <button type="button" role="tab" id="rv-tab-open" aria-controls="rv-panel" [attr.aria-selected]="tab() === 'open'" (click)="go('open')">{{ r.tabs.open }}</button>
      <button type="button" role="tab" id="rv-tab-decided" aria-controls="rv-panel" [attr.aria-selected]="tab() === 'decided'" (click)="go('decided')">{{ r.tabs.decided }}</button>
    </div>
    <div id="rv-panel" role="tabpanel" [attr.aria-labelledby]="'rv-tab-' + tab()">
      @if (note(); as n) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ n }}</p></div> }
      @if (loadError(); as e) { <ww-state [error]="e" [what]="r.what" (retry)="load()" /> }
      @else if (rows(); as list) {
        @if (list.length) {
          <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ r.caption }}</caption>
            <thead><tr><th scope="col">{{ r.order }}</th><th scope="col">{{ r.description }}</th><th scope="col" class="ww-r">{{ r.quantity }}</th><th scope="col">{{ r.asset }}</th>
              <th scope="col">{{ r.entered }}</th>@if (tab() === 'open') { <th scope="col">{{ r.actions }}</th> } @else { <th scope="col">{{ r.outcome }}</th> }</tr></thead>
            <tbody>@for (x of list; track x.lineId) {
              <tr><td><a class="ww-rec ww-mono" [routerLink]="['/work-orders', x.workOrderId]">{{ x.number }}</a></td><td>{{ x.description }}</td>
                <td class="ww-r ww-num">{{ q(x.quantity) }} {{ x.unit ?? '' }}</td>
                <td>{{ x.assetLabel ?? c.dash }} @if (x.critical) { <span class="ww-chip ww-chip--danger">{{ r.critical }}</span> }</td>
                <td>{{ x.enteredByName ?? c.dash }}, {{ age(x.ageDays) }}</td>
                @if (tab() === 'open') {
                  <td><div class="prt-acts">
                    <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="name(r.linkName, x)" (click)="open('link', x)">{{ r.link }}</button>
                    @if (canCreate) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="name(r.createName, x)" (click)="open('create', x)">{{ r.create }}</button> }
                    <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="name(r.dismissName, x)" (click)="open('dismiss', x)">{{ r.dismiss }}</button>
                  </div></td>
                } @else { <td>{{ stateWord(x.reviewState) }}</td> }
              </tr>
            }</tbody></table></div>
          <p class="ww-hint">{{ list.length === 1 ? r.showingOne : fmtText(r.showing, { n: list.length }) }}</p>
        } @else {
          <div class="ww-empty"><h2>{{ tab() === 'open' ? r.empty : r.emptyDecided }}</h2>@if (tab() === 'open') { <p>{{ r.emptyBody }}</p> }</div>
        }
      } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    </div>

    @if (asking(); as a) {
      @switch (a.kind) {
        @case ('link') {
          <ww-wo-dialog [heading]="fmtText(r.linkTitle, { line: a.row.description })" [intro]="r.linkIntro" (dismissed)="dismiss(f.reviewLink)">
            <form class="ww-form prt-dlg" [attr.data-ww-form]="f.reviewLink" (submit)="$event.preventDefault(); link(a.row)" novalidate>
              @if (failure(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ r.failed }}</h2><p>{{ m }}</p></div></div> }
              <ww-part-pick inputId="rv-part" [required]="true" [error]="errs()['partId'] ?? null" (chosen)="picked.set($event)" />
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.reviewLink)">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ r.linkSave }}</button></div>
            </form>
          </ww-wo-dialog>
        }
        @case ('create') {
          <ww-wo-dialog [heading]="fmtText(r.createTitle, { line: a.row.description })" (dismissed)="dismiss(f.reviewCreate)">
            <form class="ww-form prt-dlg" [attr.data-ww-form]="f.reviewCreate" (submit)="$event.preventDefault(); create(a.row)" novalidate>
              @if (failure(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ r.failed }}</h2><p>{{ m }}</p></div></div> }
              @let e = errs();
              <div class="ww-field" [class.is-invalid]="!!e['partNumber']"><label for="rv-pn">{{ r.partNumber }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input ww-mono" id="rv-pn" name="partNumber" maxlength="64" [value]="pn()" (input)="pn.set($any($event.target).value)"
                  [attr.aria-invalid]="e['partNumber'] ? 'true' : null" [attr.aria-describedby]="e['partNumber'] ? 'rv-pn-e' : null">
                @if (e['partNumber']) { <span class="ww-error" id="rv-pn-e">{{ e['partNumber'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['description']"><label for="rv-pd">{{ r.partDescription }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="rv-pd" name="description" maxlength="200" [value]="pd()" (input)="pd.set($any($event.target).value)"
                  [attr.aria-invalid]="e['description'] ? 'true' : null" [attr.aria-describedby]="e['description'] ? 'rv-pd-e' : null">
                @if (e['description']) { <span class="ww-error" id="rv-pd-e">{{ e['description'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['baseUnitId']"><label for="rv-pu">{{ r.unit }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="rv-pu" name="baseUnitId" (change)="pu.set($any($event.target).value)"
                  [attr.aria-invalid]="e['baseUnitId'] ? 'true' : null" [attr.aria-describedby]="e['baseUnitId'] ? 'rv-pu-e' : null">
                  <option value="" [selected]="!pu()">{{ r.chooseUnit }}</option>
                  @for (u of units(); track u.id) { <option [value]="u.id" [selected]="pu() === u.id">{{ u.code }} - {{ u.name }}</option> }
                </select>
                @if (e['baseUnitId']) { <span class="ww-error" id="rv-pu-e">{{ e['baseUnitId'] }}</span> }</div>
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.reviewCreate)">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ r.createSave }}</button></div>
            </form>
          </ww-wo-dialog>
        }
        @case ('dismiss') {
          <ww-wo-dialog [heading]="fmtText(r.dismissTitle, { line: a.row.description })" [intro]="r.dismissIntro" (dismissed)="dismiss(f.reviewDismiss)">
            <form class="ww-form prt-dlg" [attr.data-ww-form]="f.reviewDismiss" (submit)="$event.preventDefault(); dismissLine(a.row)" novalidate>
              @if (failure(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ r.failed }}</h2><p>{{ m }}</p></div></div> }
              <div class="ww-field" [class.is-invalid]="!!errs()['reason']"><label for="rv-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-textarea" id="rv-reason" name="reason" rows="3" maxlength="520" [value]="reason()" (input)="reason.set($any($event.target).value)"
                  [attr.aria-invalid]="errs()['reason'] ? 'true' : null" [attr.aria-describedby]="errs()['reason'] ? 'rv-reason-e' : null"></textarea>
                @if (errs()['reason']) { <span class="ww-error" id="rv-reason-e">{{ errs()['reason'] }}</span> }</div>
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.reviewDismiss)">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ r.dismissSave }}</button></div>
            </form>
          </ww-wo-dialog>
        }
      }
    }
  `,
})
export class PrtReview implements OnInit {
  readonly r = prt2.review;
  readonly c = prt2.common;
  readonly s = { crumb: prt.common.parts };
  readonly f = INVENTORY_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly session = inject(Session);
  readonly canCreate = this.session.can('inventory.create');
  private readonly attempt = new OpAttempt();

  readonly tab = signal<Tab>('open');
  readonly rows = signal<ReviewRow[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly note = signal<string | null>(null);
  readonly asking = signal<Ask | null>(null);
  readonly busy = signal(false);
  readonly failure = signal<string | null>(null);
  readonly errs = signal<Record<string, string>>({});
  readonly picked = signal<PickedPart | null>(null);
  readonly reason = signal('');
  readonly pn = signal('');
  readonly pd = signal('');
  readonly pu = signal('');
  readonly units = signal<UnitView[]>([]);

  ngOnInit(): void {
    this.title.setTitle(this.r.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.rows.set(null);
    try {
      this.rows.set(itemsOf<ReviewRow>(await this.api.get<unknown>('/inventory/review', { state: this.tab() })));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  go(t: Tab): void {
    this.tab.set(t);
    this.note.set(null);
    void this.load();
  }

  open(kind: Ask['kind'], row: ReviewRow): void {
    this.failure.set(null);
    this.errs.set({});
    this.picked.set(null);
    this.reason.set('');
    this.note.set(null);
    if (kind === 'create') {
      this.pn.set('');
      this.pd.set(row.description.slice(0, 200));
      this.pu.set('');
      if (!this.units().length) void this.api.get<unknown>('/inventory/units').then((b) => this.units.set(itemsOf<UnitView>(b).filter((u) => u.active)), () => undefined);
    }
    this.asking.set({ kind, row });
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.asking.set(null);
  }

  async link(row: ReviewRow): Promise<void> {
    const p = this.picked();
    if (!p) {
      this.errs.set({ partId: this.r.partRequired });
      return;
    }
    await this.decide(this.f.reviewLink, `/inventory/review/${row.lineId}/link`, { partId: p.id, reason: null }, fmt(this.r.linked, { line: row.description }));
  }

  async create(row: ReviewRow): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.pn().trim()) e['partNumber'] = this.r.partNumberRequired;
    if (!this.pd().trim()) e['description'] = this.r.descriptionRequired;
    if (!this.pu()) e['baseUnitId'] = this.r.unitRequired;
    this.errs.set(e);
    if (Object.keys(e).length) return;
    const part = { partNumber: this.pn().trim(), description: this.pd().trim(), manufacturer: null, manufacturerPartNumber: null, categoryId: null, baseUnitId: this.pu(),
      hazardous: false, shelfLifeDays: null, countTier: null, rowVersion: null };
    await this.decide(this.f.reviewCreate, `/inventory/review/${row.lineId}/create-part`, { part, reason: null }, fmt(this.r.created, { line: row.description }));
  }

  /** Dismiss: a reason of 3 to 500 characters is required before anything is sent. */
  async dismissLine(row: ReviewRow): Promise<void> {
    const reason = this.reason().trim();
    if (reason.length < 3 || reason.length > 500) {
      this.errs.set({ reason: this.c.reasonRequired });
      setTimeout(() => document.getElementById('rv-reason')?.focus());
      return;
    }
    this.errs.set({});
    await this.decide(this.f.reviewDismiss, `/inventory/review/${row.lineId}/dismiss`, { reason }, fmt(this.r.dismissed, { line: row.description }));
  }

  private async decide(key: string, url: string, body: unknown, done: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.op.post(url, body, this.attempt.op({ url, body }));
      this.attempt.done();
      this.dirty.clear(key);
      this.asking.set(null);
      this.toast.show(done);
      this.note.set(done);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      const part: Record<string, string> = {};
      for (const [k, v] of Object.entries(fe)) part[k.replace(/^part\./, '')] = v;
      if (Object.keys(part).length) this.errs.set(part);
      this.failure.set(messageOf(x, this.r.failed));
    } finally {
      this.busy.set(false);
    }
  }

  q = (n: number) => qty(n);
  age = (d: number) => (d <= 0 ? this.r.today : fmt(this.r.age, { n: d }));
  name = (t: string, x: ReviewRow) => fmt(t, { line: `${x.number} ${x.description}` });
  stateWord = (s: string) => this.r.states[s] ?? s;
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
}
