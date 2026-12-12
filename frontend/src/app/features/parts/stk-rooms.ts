import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { Router } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { WoDialog } from '../work-orders/dialog';
import { INVENTORY_FORMS, LocationView, OpAttempt, PrtStatus, fieldErrors, itemsOf, messageOf, qty } from './parts-models';
import { prt } from './parts-strings';
import { FieldsFlags } from '../locations/fields-flags'; // Run 9 R4 (PEN-40-AC3): storeroom fields and flags

type Ask = { kind: 'room' } | { kind: 'bin'; room: LocationView } | { kind: 'edit'; loc: LocationView } | { kind: 'close'; loc: LocationView };
type Errors = Partial<Record<'siteId' | 'code' | 'name' | 'description' | 'reason', string>>;

/**
 * scr-stk-rooms (/parts/storerooms; INV-09, INV-10): the storerooms of the caller's sites, each with its bins (code, name, status, stock on
 * hand across units, from the server). New storeroom and New bin need inventory.create (the server adds bin MAIN to a new storeroom); Edit,
 * Close (a reason; final, refused while stock or open reservations remain: the server's message and the parts still held are shown) and Make
 * default need inventory.edit; the server checks the site. Forms: stk-room (add and edit) and stk-close. Every write carries
 * X-Client-Operation-Id.
 */
@Component({
  selector: 'ww-stk-rooms',
  imports: [StateBanner, WoDialog, PrtStatus, FieldsFlags],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .stk-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0}
    .stk-room{margin-bottom:var(--ww-s4)}.stk-roomhead{display:flex;flex-wrap:wrap;justify-content:space-between;gap:var(--ww-s3);align-items:flex-start}
    .stk-roomhead h2{margin:0;font-size:1.125rem}.stk-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.parts }}</li><li aria-current="page">{{ c.storerooms }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction">
        <button type="button" class="ww-btn ww-btn--primary" [disabled]="!canCreate" [attr.aria-describedby]="canCreate ? null : 'stk-new-why'" (click)="open({ kind: 'room' })">{{ s.newRoom }}</button>
        @if (!canCreate) { <p class="stk-why" id="stk-new-why">{{ s.createWhy }}</p> }
      </div>
    </div>
    @if (actionError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (all(); as list) {
      @if (storerooms().length) {
        <label class="ww-check" for="stk-closed"><input type="checkbox" id="stk-closed" data-ww-nodirty [checked]="showClosed()" (change)="showClosed.set($any($event.target).checked)"> {{ s.showClosed }}</label>
        @for (r of storerooms(); track r.id) {
          <section class="ww-card stk-room" [attr.aria-labelledby]="'stk-room-' + r.id">
            <div class="stk-roomhead">
              <div><h2 [id]="'stk-room-' + r.id"><span class="ww-mono">{{ r.code }}</span> {{ r.name }}</h2>
                <p class="ww-sub">{{ siteName(r.siteId) }} <ww-prt-status [status]="r.status" />
                  @if (r.isDefault) { <span class="ww-chip ww-chip--info">{{ s.isDefault }}</span> }
                  {{ fmtText(s.bins, { n: r.binCount }) }}</p>
                @if (r.description) { <p>{{ r.description }}</p> }</div>
              <div class="stk-acts">
                <button type="button" class="ww-btn" [attr.aria-expanded]="panel() === r.id" [attr.aria-label]="'Fields and flags: ' + r.code" (click)="togglePanel(r.id)">Fields and flags</button>
              </div>
              @if (r.status === 'active') {
                <div class="stk-acts">
                  @if (canCreate) { <button type="button" class="ww-btn" (click)="open({ kind: 'bin', room: r })">{{ s.newBin }}</button> }
                  @if (canEdit) {
                    @if (!r.isDefault) { <button type="button" class="ww-btn" (click)="makeDefault(r)">{{ s.makeDefault }}</button> }
                    <button type="button" class="ww-btn" [attr.aria-label]="fmtText(s.editLoc, { code: r.code })" (click)="open({ kind: 'edit', loc: r })">{{ s.edit }}</button>
                    <button type="button" class="ww-btn ww-btn--danger" (click)="open({ kind: 'close', loc: r })">{{ s.close }}</button>
                  }
                  @if (binsOf(r.id).length) { <button type="button" class="ww-btn" (click)="printBins(r.id)">{{ s.printBins }}</button> }
                </div>
              }
            </div>
            @if (panel() === r.id) { <ww-fields-flags [base]="'/stock-locations/' + r.id" [canEdit]="canEdit && r.status === 'active'" [level]="3" /> }
            @if (binsOf(r.id).length) {
              <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ fmtText(s.binList, { room: r.code }) }}</caption>
                <thead><tr><th scope="col">{{ s.code }}</th><th scope="col">{{ s.name }}</th><th scope="col">{{ l.statusCol }}</th><th scope="col" class="ww-r">{{ l.onHand }}</th><th scope="col"><span class="ww-sr">{{ l.statusCol }}</span></th></tr></thead>
                <tbody>@for (b of binsOf(r.id); track b.id) {
                  <tr><td class="ww-mono">{{ b.code }}</td><td>{{ b.name ?? c.dash }}</td><td><ww-prt-status [status]="b.status" /></td><td class="ww-r ww-num">{{ q(b.onHandUnits) }}</td>
                    <td>@if (canEdit && b.status === 'active') {
                      <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(s.editLoc, { code: b.code })" (click)="open({ kind: 'edit', loc: b })">{{ s.edit }}</button>
                      <button type="button" class="ww-btn ww-btn-sm" (click)="open({ kind: 'close', loc: b })">{{ s.close }}</button> }</td></tr>
                }</tbody></table></div>
            }
          </section>
        }
      } @else {
        <div class="ww-empty"><svg class="ww-ico ww-ico--lg" aria-hidden="true" focusable="false"><use href="#i-building"></use></svg><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
      }
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }

    @if (asking(); as a) {
      @if (a.kind === 'close') {
        <ww-wo-dialog [heading]="fmtText(s.closeTitle, { code: a.loc.code })" [intro]="s.closeIntro" (dismissed)="dismiss(f.close)">
          <form class="ww-form" [attr.data-ww-form]="f.close" (submit)="$event.preventDefault(); close(a.loc)" novalidate>
            <div class="ww-field" [class.is-invalid]="!!errors().reason"><label for="stk-close-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="stk-close-reason" name="reason" rows="3" maxlength="520" [value]="reason()" (input)="reason.set($any($event.target).value)"
                [attr.aria-invalid]="errors().reason ? 'true' : null" [attr.aria-describedby]="errors().reason ? 'stk-close-reason-h stk-close-reason-e' : 'stk-close-reason-h'"></textarea>
              <span class="ww-hint" id="stk-close-reason-h">{{ c.reasonHint }}</span>
              @if (errors().reason; as m) { <span class="ww-error" id="stk-close-reason-e">{{ m }}</span> }</div>
            @if (dialogError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.closeFailed }}</h2><p>{{ m }}</p>
              @if (holding().length) { <p>{{ s.holding }}</p><ul>@for (h of holding(); track h.partNumber) { <li>{{ h.partNumber }}: {{ q(h.onHand) }}</li> }</ul> }</div></div> }
            <div class="ww-formfoot">
              <button type="button" class="ww-btn" (click)="dismiss(f.close)">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ s.close }}</button>
            </div>
          </form>
        </ww-wo-dialog>
      } @else {
        <ww-wo-dialog [heading]="heading(a)" (dismissed)="dismiss(f.room)">
          <form class="ww-form" [attr.data-ww-form]="f.room" (submit)="$event.preventDefault(); save(a)" novalidate>
            @let e = errors();
            @if (a.kind === 'room') {
              @if (sites().length > 1) {
                <div class="ww-field" [class.is-invalid]="!!e.siteId"><label for="stk-site">{{ s.site }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="stk-site" name="siteId" (change)="site.set($any($event.target).value)"
                    [attr.aria-invalid]="e.siteId ? 'true' : null" [attr.aria-describedby]="e.siteId ? 'stk-site-e' : null">
                    <option value="" [selected]="!site()">{{ s.chooseSite }}</option>
                    @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="site() === x.id">{{ x.name }}</option> }
                  </select>
                  @if (e.siteId) { <span class="ww-error" id="stk-site-e">{{ e.siteId }}</span> }</div>
              } @else if (sites().length === 1) { <p>{{ s.site }}: {{ sites()[0].name }}</p> }
              @else if (e.siteId) { <p class="ww-error" role="alert">{{ e.siteId }}</p> }
            }
            <div class="ww-field" [class.is-invalid]="!!e.code"><label for="stk-code">{{ s.code }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input ww-mono" id="stk-code" name="code" maxlength="30" [value]="code()" (input)="code.set($any($event.target).value)"
                [attr.aria-invalid]="e.code ? 'true' : null" [attr.aria-describedby]="e.code ? 'stk-code-h stk-code-e' : 'stk-code-h'">
              <span class="ww-hint" id="stk-code-h">{{ s.codeHint }}</span>
              @if (e.code) { <span class="ww-error" id="stk-code-e">{{ e.code }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!e.name"><label for="stk-name">{{ s.name }} <span class="ww-req">{{ isRoom(a) ? c.req : c.opt }}</span></label>
              <input class="ww-input" id="stk-name" name="name" maxlength="140" [value]="name()" (input)="name.set($any($event.target).value)"
                [attr.aria-invalid]="e.name ? 'true' : null" [attr.aria-describedby]="e.name ? 'stk-name-e' : null">
              @if (e.name) { <span class="ww-error" id="stk-name-e">{{ e.name }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!e.description"><label for="stk-desc">{{ s.description }} <span class="ww-req">{{ c.opt }}</span></label>
              <textarea class="ww-textarea" id="stk-desc" name="description" rows="2" maxlength="520" [value]="description()" (input)="description.set($any($event.target).value)"
                [attr.aria-invalid]="e.description ? 'true' : null" [attr.aria-describedby]="e.description ? 'stk-desc-e' : null"></textarea>
              @if (e.description) { <span class="ww-error" id="stk-desc-e">{{ e.description }}</span> }</div>
            @if (dialogError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.saveFailed }}</h2><p>{{ m }}</p></div></div> }
            <div class="ww-formfoot">
              <button type="button" class="ww-btn" (click)="dismiss(f.room)">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ c.save }}</button>
            </div>
          </form>
        </ww-wo-dialog>
      }
    }
  `,
})
export class StkRooms implements OnInit {
  readonly s = prt.rooms;
  readonly l = prt.list;
  readonly c = prt.common;
  readonly f = INVENTORY_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly session = inject(Session);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly router = inject(Router);
  readonly canCreate = this.session.can('inventory.create');
  readonly canEdit = this.session.can('inventory.edit');
  private readonly attempt = new OpAttempt();

  readonly all = signal<LocationView[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly showClosed = signal(false);
  /** Run 9 R4 (PEN-40-AC3): the storeroom whose Fields and Flags cards are open. */
  readonly panel = signal<string | null>(null);
  readonly asking = signal<Ask | null>(null);
  readonly busy = signal(false);
  readonly errors = signal<Errors>({});
  readonly dialogError = signal<string | null>(null);
  readonly holding = signal<{ partNumber: string; onHand: number }[]>([]);
  readonly site = signal('');
  readonly code = signal('');
  readonly name = signal('');
  readonly description = signal('');
  readonly reason = signal('');

  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly storerooms = computed(() => (this.all() ?? []).filter((l) => l.kind === 'storeroom' && (this.showClosed() || l.status === 'active')));

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.all.set(itemsOf<LocationView>(await this.api.get<unknown>('/inventory/locations', { status: 'all' })));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  togglePanel(id: string): void {
    this.panel.update((p) => (p === id ? null : id));
  }

  binsOf(roomId: string): LocationView[] {
    return (this.all() ?? []).filter((l) => l.kind === 'bin' && l.parentId === roomId && (this.showClosed() || l.status === 'active'));
  }

  siteName(id: string): string {
    return this.sites().find((x) => x.id === id)?.name ?? '';
  }

  isRoom(a: Ask): boolean {
    return a.kind === 'room' || (a.kind === 'edit' && a.loc.kind === 'storeroom');
  }

  heading(a: Ask): string {
    if (a.kind === 'room') return this.s.roomTitle;
    if (a.kind === 'bin') return fmt(this.s.binTitle, { room: a.room.code });
    return a.kind === 'edit' ? fmt(this.s.editTitle, { code: a.loc.code }) : '';
  }

  open(a: Ask): void {
    this.errors.set({});
    this.dialogError.set(null);
    this.actionError.set(null);
    this.holding.set([]);
    this.reason.set('');
    const loc = a.kind === 'edit' ? a.loc : null;
    this.code.set(loc?.code ?? '');
    this.name.set(loc?.name ?? '');
    this.description.set(loc?.description ?? '');
    const mine = this.sites();
    this.site.set(this.session.siteId() || (mine.length === 1 ? mine[0].id : ''));
    this.asking.set(a);
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.asking.set(null);
  }

  async save(a: Ask): Promise<void> {
    if (this.busy() || a.kind === 'close') return;
    const e: Errors = {};
    const code = this.code().trim();
    if (!code || /\s/.test(code) || code.length > 24) e.code = this.s.codeRequired;
    if (this.isRoom(a) && !this.name().trim()) e.name = this.s.nameRequired;
    if (a.kind === 'room' && !this.site()) e.siteId = this.s.siteRequired;
    this.errors.set(e);
    if (Object.keys(e).length) return;
    const body = a.kind === 'edit'
      ? { kind: a.loc.kind, siteId: a.loc.siteId, parentId: a.loc.parentId, code, name: this.name().trim() || null, description: this.description().trim() || null, rowVersion: a.loc.rowVersion }
      : { kind: a.kind === 'room' ? 'storeroom' : 'bin', siteId: a.kind === 'room' ? this.site() : null, parentId: a.kind === 'bin' ? a.room.id : null, code,
          name: this.name().trim() || null, description: this.description().trim() || null };
    this.busy.set(true);
    this.dialogError.set(null);
    try {
      const op = this.attempt.op(body);
      const saved = a.kind === 'edit' ? await this.op.put<LocationView>(`/inventory/locations/${a.loc.id}`, body, op) : await this.op.post<LocationView>('/inventory/locations', body, op);
      this.attempt.done();
      this.dirty.clear(this.f.room);
      this.asking.set(null);
      this.toast.show(fmt(a.kind === 'edit' ? this.s.saved : this.s.created, { code: saved?.code ?? code }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x) as Errors;
      if (Object.keys(fe).length) this.errors.set(fe);
      else this.dialogError.set(messageOf(x, this.s.saveFailed));
    } finally {
      this.busy.set(false);
    }
  }

  async close(loc: LocationView): Promise<void> {
    if (this.busy()) return;
    const reason = this.reason().trim();
    if (reason.length < 3 || reason.length > 500) {
      this.errors.set({ reason: this.c.reasonRequired });
      return;
    }
    this.errors.set({});
    const body = { reason };
    this.busy.set(true);
    this.dialogError.set(null);
    this.holding.set([]);
    try {
      await this.op.post(`/inventory/locations/${loc.id}/close`, body, this.attempt.op({ id: loc.id, ...body }));
      this.attempt.done();
      this.dirty.clear(this.f.close);
      this.asking.set(null);
      this.toast.show(fmt(this.s.closed, { code: loc.code }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const b = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
      if (Array.isArray(b['parts'])) this.holding.set(b['parts'] as { partNumber: string; onHand: number }[]);
      const fe = fieldErrors(x) as Errors;
      if (fe.reason) this.errors.set(fe);
      else this.dialogError.set(messageOf(x, this.s.closeFailed));
    } finally {
      this.busy.set(false);
    }
  }

  async makeDefault(r: LocationView): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      await this.op.post(`/inventory/locations/${r.id}/make-default`, {}, this.attempt.op({ id: r.id, makeDefault: true }));
      this.attempt.done();
      this.toast.show(fmt(this.s.defaulted, { code: r.code }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.actionError.set(messageOf(x, this.s.saveFailed));
    } finally {
      this.busy.set(false);
    }
  }

  printBins(roomId: string): void {
    void this.router.navigate(['/parts/labels'], { queryParams: { binIds: this.binsOf(roomId).filter((b) => b.status === 'active').map((b) => b.id).join(',') } });
  }

  q = (n: number | null | undefined) => qty(n);
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
}
